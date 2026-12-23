using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 9 (Sections 3.6 &amp; 7): aerodynamic drag at the CoG,
    /// front/rear downforce along -up, and per-wheel rolling resistance using
    /// the touched surface's C_rr.
    /// </summary>
    public class VehicleSimAero : MonoBehaviour
    {
        public float LastDragForceN { get; private set; }
        public float LastDownforceN { get; private set; }
        public float LastRollingResistanceN { get; private set; }

        public void ResetState()
        {
            LastDragForceN = 0f;
            LastDownforceN = 0f;
            LastRollingResistanceN = 0f;
        }

        public void StepAeroAndRollingResistance(Transform bodyTransform, Rigidbody rb,
                                                 VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (bodyTransform == null || rb == null || cfg == null) return;

            Vector3 vel = rb.linearVelocity;
            float speedSq = vel.sqrMagnitude;
            float q = 0.5f * Mathf.Max(0f, cfg.airDensity) * Mathf.Max(0f, cfg.frontalAreaM2) * speedSq;

            // 7. Aerodynamic drag at the CoG.
            float fDrag = Mathf.Clamp(VehicleSimMath.SanitizeFinite(q * Mathf.Max(0f, cfg.dragCoeff)), 0f, 100000f);
            LastDragForceN = fDrag;
            if (fDrag > 1e-4f && speedSq > 1e-8f)
            {
                Vector3 dragDir = -vel / Mathf.Sqrt(speedSq);
                rb.AddForce(VehicleSimMath.SanitizeFinite(dragDir * fDrag), ForceMode.Force);
            }

            // 7. Downforce at front/rear axle points along -up.
            float fDown = Mathf.Clamp(VehicleSimMath.SanitizeFinite(q * Mathf.Max(0f, cfg.liftCoeff)), 0f, 100000f);
            LastDownforceN = fDown;
            if (fDown > 1e-4f)
            {
                float frontShare = Mathf.Clamp01(cfg.aeroFrontBalance);
                float halfWb = cfg.wheelbaseM * 0.5f;
                Vector3 downDir = -bodyTransform.up;
                Vector3 frontPt = bodyTransform.TransformPoint(new Vector3(0f, cfg.mountHeightLocal, halfWb));
                Vector3 rearPt = bodyTransform.TransformPoint(new Vector3(0f, cfg.mountHeightLocal, -halfWb));
                rb.AddForceAtPosition(VehicleSimMath.SanitizeFinite(downDir * (fDown * frontShare)), frontPt, ForceMode.Force);
                rb.AddForceAtPosition(VehicleSimMath.SanitizeFinite(downDir * (fDown * (1f - frontShare))), rearPt, ForceMode.Force);
            }

            // 3.6 Rolling resistance on grounded wheels, per surface C_rr.
            float rrSum = 0f;
            if (wheels != null)
            {
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    ref readonly WheelSimState w = ref wheels[i];
                    if (!w.grounded || w.fz <= 0f) continue;

                    float c_rr = w.surfaceInitialized && w.rollingResistanceCoeff > 0f
                        ? w.rollingResistanceCoeff
                        : cfg.rollingResistanceCoeff;
                    if (c_rr <= 0f) continue;

                    float signSmooth = Mathf.Clamp(w.vLong / 0.1f, -1f, 1f);
                    float fRr = VehicleSimMath.SanitizeFinite(-signSmooth * c_rr * w.fz);
                    rrSum += Mathf.Abs(fRr);
                    if (Mathf.Abs(fRr) > 1e-4f && w.wheelForward.sqrMagnitude > 0.5f)
                        rb.AddForceAtPosition(VehicleSimMath.SanitizeFinite(w.wheelForward * fRr), w.hitPoint, ForceMode.Force);
                }
            }
            LastRollingResistanceN = rrSum;
        }
    }
}
