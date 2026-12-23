using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 7 (Sections 3, 4 &amp; 10): Pacejka combined-slip tire
    /// model with slip relaxation, load sensitivity, low-speed static blending,
    /// per-wheel surface grip, rain/aquaplaning, friction-circle force
    /// application, and wheel spin integration.
    /// </summary>
    public class VehicleSimTires : MonoBehaviour
    {
        /// <summary>Magic Formula f(x) = sin(C*atan(Bx - E*(Bx - atan(Bx)))).</summary>
        public static float EvaluatePacejka(float s, float b, float c, float e)
        {
            float bx = b * s;
            float inner = bx - e * (bx - Mathf.Atan(bx));
            return VehicleSimMath.SanitizeFinite(Mathf.Sin(c * Mathf.Atan(inner)));
        }

        /// <summary>
        /// Section 10 effective grip: surface multiplier x rain x aquaplaning.
        /// Exposed for tests and telemetry.
        /// </summary>
        public static float ComputeEffectiveGrip(VehicleSimConfig cfg, WheelSimState w, float vLong)
        {
            if (cfg == null) return 1f;
            float grip = w.surfaceInitialized ? w.surfaceGrip : 1f;
            grip *= Mathf.Clamp01(1f - cfg.wetness * 0.3f);
            if (cfg.waterDepthM > 0f && cfg.aquaplaningCriticalSpeedMs > 0.1f)
            {
                float over = Mathf.Clamp01((Mathf.Abs(vLong) - cfg.aquaplaningCriticalSpeedMs) / cfg.aquaplaningCriticalSpeedMs);
                float depth = Mathf.Clamp01(cfg.waterDepthM / Mathf.Max(0.001f, cfg.aquaplaningDepthRefM));
                grip *= 1f - cfg.aquaplaningGripLoss * over * depth;
            }
            return Mathf.Max(0.05f, grip);
        }

        /// <summary>Step 7: compute slip, apply tire forces at contact points, integrate wheel omega.</summary>
        public void StepTires(Transform bodyTransform, Rigidbody rb, VehicleInputCommand cmd,
                              float dt, VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (bodyTransform == null || rb == null || cfg == null || wheels == null || wheels.Length < WheelIndex.Count)
                return;

            float safeDt = Mathf.Max(1e-6f, dt);
            float g = Mathf.Max(0.1f, Mathf.Abs(Physics.gravity.y));
            float defaultFz0 = Mathf.Max(1f, cfg.massKg * g * 0.25f);
            float iw = Mathf.Max(1e-5f, cfg.wheelInertia);
            float wheelShareMass = cfg.massKg * 0.25f;

            for (int i = 0; i < WheelIndex.Count; i++)
            {
                ref WheelSimState w = ref wheels[i];
                float radius = Mathf.Max(0.01f, w.radius);

                if (!w.grounded || w.fz <= 0f)
                {
                    w.fx = 0f;
                    w.fy = 0f;
                    w.vLong = Vector3.Dot(rb.GetPointVelocity(w.hitPoint), w.wheelForward.sqrMagnitude > 0.1f ? w.wheelForward : bodyTransform.forward);
                    w.vLat = 0f;
                    w.kappaRaw = 0f;
                    w.alphaRaw = 0f;
                    w.kappaF = Mathf.MoveTowards(w.kappaF, 0f, 10f * safeDt);
                    w.alphaF = Mathf.MoveTowards(w.alphaF, 0f, 10f * safeDt);
                    w.brakeTorque = 0f;

                    // Airborne wheel spins freely under drive torque.
                    float airAlpha = (w.driveTorque / iw) * safeDt;
                    w.omega = Mathf.Clamp(VehicleSimMath.SanitizeFinite(w.omega + airAlpha), -450f, 450f);
                    continue;
                }

                // 3.1 Wheel-frame velocities.
                float steerRad = w.steerAngleRad;
                Vector3 steerFwd = Quaternion.AngleAxis(steerRad * Mathf.Rad2Deg, bodyTransform.up) * bodyTransform.forward;
                Vector3 fwd = Vector3.ProjectOnPlane(steerFwd, w.hitNormal);
                if (fwd.sqrMagnitude < 1e-6f)
                    fwd = Vector3.ProjectOnPlane(bodyTransform.forward, w.hitNormal);
                fwd.Normalize();

                Vector3 right = Vector3.Cross(w.hitNormal, fwd);
                if (right.sqrMagnitude < 1e-6f)
                    right = Vector3.Cross(bodyTransform.up, fwd);
                right.Normalize();

                w.wheelForward = fwd;
                w.wheelRight = right;

                Vector3 v = rb.GetPointVelocity(w.hitPoint);
                float vLong = Vector3.Dot(v, fwd);
                float vLat = Vector3.Dot(v, right);
                w.vLong = VehicleSimMath.SanitizeFinite(vLong);
                w.vLat = VehicleSimMath.SanitizeFinite(vLat);

                // 3.2 Slip and relaxation length.
                float vRef = Mathf.Max(Mathf.Abs(vLong), Mathf.Max(0.25f, cfg.vMinMs));
                float kappa = (w.omega * radius - vLong) / vRef;
                float alpha = Mathf.Atan2(vLat, vRef);
                w.kappaRaw = VehicleSimMath.SanitizeFinite(kappa);
                w.alphaRaw = VehicleSimMath.SanitizeFinite(alpha);

                float kStep = Mathf.Clamp01((vRef / Mathf.Max(0.02f, cfg.sigmaKappaM)) * safeDt);
                float aStep = Mathf.Clamp01((vRef / Mathf.Max(0.02f, cfg.sigmaAlphaM)) * safeDt);
                w.kappaF = VehicleSimMath.SanitizeFinite(w.kappaF + kStep * (kappa - w.kappaF));
                w.alphaF = VehicleSimMath.SanitizeFinite(w.alphaF + aStep * (alpha - w.alphaF));

                // Section 10: effective surface grip, rain, aquaplaning.
                float grip = ComputeEffectiveGrip(cfg, w, vLong);
                w.surfaceGripEffective = grip;

                float kpMult = w.surfaceInitialized ? Mathf.Max(0.2f, w.kappaPeakMult) : 1f;
                float apMult = w.surfaceInitialized ? Mathf.Max(0.2f, w.alphaPeakMult) : 1f;
                float kappaPeak = Mathf.Max(0.01f, cfg.kappaPeak * kpMult);
                float alphaPeak = Mathf.Max(0.01f, cfg.alphaPeakRad * apMult);
                w.kappaPeakEffective = kappaPeak;
                w.alphaPeakEffective = alphaPeak;

                // 3.3 & 3.4 Pacejka combined slip (friction circle).
                float sx = w.kappaF / kappaPeak;
                float sy = w.alphaF / alphaPeak;
                float s = Mathf.Sqrt(sx * sx + sy * sy);

                float fz0 = w.staticLoadN > 1f ? w.staticLoadN : defaultFz0;
                float loadScale = Mathf.Clamp(1f - cfg.loadSensitivity * (w.fz / fz0 - 1f), 0.5f, 1.35f);
                float muEff = Mathf.Max(0.05f, cfg.mu0 * cfg.surfaceGrip * grip * loadScale);
                float fMax = Mathf.Clamp(muEff * w.fz, 0f, cfg.maxForcePerWheelN);

                float fx = 0f;
                float fy = 0f;
                if (s > 1e-6f)
                {
                    float fMag = fMax * EvaluatePacejka(s, cfg.pacejkaB, cfg.pacejkaC, cfg.pacejkaE);
                    fx = fMag * (sx / s);
                    fy = -fMag * (sy / s);
                }

                // 3.5 Low-speed regime.
                float lowThresh = Mathf.Max(0.25f, cfg.lowSpeedBlendMs);
                float blend = Mathf.Clamp01(Mathf.Abs(vLong) / lowThresh);
                float fyStatic = Mathf.Clamp(-vLat * wheelShareMass / safeDt, -fMax, fMax);
                fy = Mathf.Lerp(fyStatic, fy, blend);

                bool wheelBraked = cmd.brake > 0.05f || (cmd.handbrake && i >= WheelIndex.RL);
                if (wheelBraked)
                {
                    float fxStatic = Mathf.Clamp(-vLong * wheelShareMass / safeDt, -fMax, fMax);
                    fx = Mathf.Lerp(fxStatic, fx, blend);
                }
                else if (cmd.throttle <= 0.01f && Mathf.Abs(w.driveTorque) < Mathf.Max(0.2f, cfg.massKg * 0.005f)
                         && Mathf.Abs(vLong) < 0.25f * Mathf.Max(0.1f, cfg.worldScale))
                {
                    float parkBlend = Mathf.Clamp01(Mathf.Abs(vLong) / (0.25f * Mathf.Max(0.1f, cfg.worldScale)));
                    float fxStatic = Mathf.Clamp(-vLong * wheelShareMass / safeDt, -fMax, fMax);
                    fx = Mathf.Lerp(fxStatic, fx, parkBlend);
                }

                // Preserve the friction circle after low-speed blending.
                float fSq = fx * fx + fy * fy;
                if (fSq > fMax * fMax && fSq > 1e-8f)
                {
                    float scale = fMax / Mathf.Sqrt(fSq);
                    fx *= scale;
                    fy *= scale;
                }

                w.fx = Mathf.Clamp(VehicleSimMath.SanitizeFinite(fx), -cfg.maxForcePerWheelN, cfg.maxForcePerWheelN);
                w.fy = Mathf.Clamp(VehicleSimMath.SanitizeFinite(fy), -cfg.maxForcePerWheelN, cfg.maxForcePerWheelN);

                // 3.7 Apply at the ground contact point (below the COG -> pitch/roll).
                Vector3 tireForce = VehicleSimMath.SanitizeFinite(fwd * w.fx + right * w.fy);
                rb.AddForceAtPosition(tireForce, w.hitPoint, ForceMode.Force);

                // 4. Wheel rotation (drive and tire reaction; brakes act in Step 8).
                float dOmega = ((w.driveTorque - w.fx * radius) / iw) * safeDt;
                w.omega = Mathf.Clamp(VehicleSimMath.SanitizeFinite(w.omega + dOmega), -450f, 450f);
            }
        }
    }
}
