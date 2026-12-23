using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Steps 4 &amp; 5 (Section 2): raycast suspension with asymmetric
    /// bump/rebound damping, bump stops, and per-axle anti-roll bars. Also
    /// resolves the touched surface and smooths its grip over ~0.1 s (Section 10).
    /// No WheelCollider.
    /// </summary>
    public class VehicleSimSuspension : MonoBehaviour
    {
        public LayerMask groundLayers = ~0;

        readonly RaycastHit[] _hitBuffer = new RaycastHit[16];

        /// <summary>Step 4: raycast -> compression, compression speed, Fz, surface.</summary>
        public void StepSuspension(Transform bodyTransform, Rigidbody ownerRb, float dt,
                                   VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (bodyTransform == null || cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;

            float safeDt = Mathf.Max(1e-6f, dt);
            float lMax = Mathf.Max(0.01f, cfg.maxTravelM);
            Vector3 downDir = -bodyTransform.up;
            float blend = cfg.surfaceBlendTimeSec > 1e-5f
                ? 1f - Mathf.Exp(-safeDt / cfg.surfaceBlendTimeSec)
                : 1f;

            for (int i = 0; i < WheelIndex.Count; i++)
            {
                ref WheelSimState w = ref wheels[i];
                w.prevCompression = w.compression;

                float radius = Mathf.Max(0.01f, w.radius);
                float rayLen = lMax + radius;
                Vector3 mountWorld = bodyTransform.TransformPoint(w.mountLocalPos);

                if (TryRaycastGround(mountWorld, downDir, rayLen, bodyTransform, ownerRb, out RaycastHit hit))
                {
                    w.grounded = true;
                    w.hitDistance = hit.distance;
                    w.hitPoint = hit.point;
                    w.hitNormal = hit.normal.sqrMagnitude > 1e-6f ? hit.normal.normalized : bodyTransform.up;

                    float rawCompression = lMax - (hit.distance - radius);
                    w.compression = Mathf.Clamp(rawCompression, 0f, lMax);
                    w.overshoot = Mathf.Max(0f, rawCompression - lMax);
                    if (!w.hasSampled)
                    {
                        w.prevCompression = w.compression;
                        w.hasSampled = true;
                    }
                    // Compression speed from the mount's actual velocity along
                    // the suspension axis, not the raw hit-distance delta: a
                    // step in the surface under the ray must not inject h/dt
                    // into the damper (that launched the car off junction
                    // lips), while a real landing still compresses at the
                    // body's true speed.
                    Vector3 mountVel = ownerRb != null ? ownerRb.GetPointVelocity(mountWorld) : Vector3.zero;
                    w.compressionVel = Mathf.Clamp(Vector3.Dot(mountVel, downDir), -6f, 6f);

                    float c = w.compressionVel > 0f ? cfg.bumpDamper : cfg.reboundDamper;
                    float fz = Mathf.Max(0f, cfg.springStiffness * w.compression + c * w.compressionVel);
                    if (w.compression >= lMax && w.overshoot > 0f)
                        fz += cfg.bumpStopStiffness * w.overshoot;

                    w.fz = Mathf.Clamp(VehicleSimMath.SanitizeFinite(fz), 0f, cfg.maxForcePerWheelN);

                    // Section 10: resolve and smooth surface parameters.
                    VehicleSimSurfaceType st = VehicleSimSurface.Resolve(hit.collider);
                    VehicleSimSurfaceParams sp = VehicleSimSurface.Get(st);
                    w.surface = st;
                    if (!w.surfaceInitialized)
                    {
                        w.surfaceGrip = sp.GripMult;
                        w.kappaPeakMult = sp.KappaPeakMult;
                        w.alphaPeakMult = sp.AlphaPeakMult;
                        w.rollingResistanceCoeff = sp.RollingResistanceCoeff;
                        w.surfaceInitialized = true;
                    }
                    else
                    {
                        w.surfaceGrip = Mathf.Lerp(w.surfaceGrip, sp.GripMult, blend);
                        w.kappaPeakMult = Mathf.Lerp(w.kappaPeakMult, sp.KappaPeakMult, blend);
                        w.alphaPeakMult = Mathf.Lerp(w.alphaPeakMult, sp.AlphaPeakMult, blend);
                        w.rollingResistanceCoeff = Mathf.Lerp(w.rollingResistanceCoeff, sp.RollingResistanceCoeff, blend);
                    }
                }
                else
                {
                    w.hasSampled = true;
                    w.grounded = false;
                    w.hitDistance = rayLen;
                    w.hitPoint = mountWorld + downDir * rayLen;
                    w.hitNormal = bodyTransform.up;
                    w.compression = 0f;
                    w.overshoot = 0f;
                    w.compressionVel = 0f;
                    w.fz = 0f;
                }
            }
        }

        /// <summary>Step 5: anti-roll bars adjust Fz per axle.</summary>
        public void StepAntiRollBars(VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;
            ApplyAxleArb(ref wheels[WheelIndex.FL], ref wheels[WheelIndex.FR], cfg.antiRollFront, cfg.maxForcePerWheelN);
            ApplyAxleArb(ref wheels[WheelIndex.RL], ref wheels[WheelIndex.RR], cfg.antiRollRear, cfg.maxForcePerWheelN);
        }

        static void ApplyAxleArb(ref WheelSimState left, ref WheelSimState right, float kArb, float maxForce)
        {
            if (!left.grounded || !right.grounded) return;
            float fArb = VehicleSimMath.SanitizeFinite(kArb * (left.compression - right.compression));
            left.fz = Mathf.Clamp(left.fz + fArb, 0f, maxForce);
            right.fz = Mathf.Clamp(right.fz - fArb, 0f, maxForce);
        }

        /// <summary>Applies each grounded wheel's normal load along the surface normal at the contact point.</summary>
        public void ApplySuspensionForces(Rigidbody rb, WheelSimState[] wheels, float maxForce)
        {
            if (rb == null || wheels == null) return;
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                ref readonly WheelSimState w = ref wheels[i];
                if (!w.grounded || w.fz <= 0f) continue;
                float fz = Mathf.Clamp(VehicleSimMath.SanitizeFinite(w.fz), 0f, maxForce);
                Vector3 force = VehicleSimMath.SanitizeFinite(w.hitNormal * fz);
                Vector3 pos = VehicleSimMath.SanitizeFinite(w.hitPoint);
                rb.AddForceAtPosition(force, pos, ForceMode.Force);
            }
        }

        bool TryRaycastGround(Vector3 origin, Vector3 dir, float maxDistance,
                              Transform ownerRoot, Rigidbody ownerRb, out RaycastHit bestHit)
        {
            bestHit = default;
            int count = Physics.RaycastNonAlloc(origin, dir, _hitBuffer, maxDistance, groundLayers, QueryTriggerInteraction.Ignore);
            if (count <= 0) return false;

            bool found = false;
            float bestDist = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit candidate = _hitBuffer[i];
                Collider col = candidate.collider;
                if (col == null) continue;
                if (ownerRb != null && col.attachedRigidbody == ownerRb) continue;
                if (ownerRoot != null && col.transform.IsChildOf(ownerRoot)) continue;
                // Walls / near-vertical faces are not ground: a junction lip's
                // vertical face has a mostly-horizontal normal and would
                // otherwise inject sideways force and a bogus tire frame.
                if (candidate.normal.y < 0.35f) continue;
                if (candidate.distance < bestDist)
                {
                    bestDist = candidate.distance;
                    bestHit = candidate;
                    found = true;
                }
            }
            return found;
        }
    }
}
