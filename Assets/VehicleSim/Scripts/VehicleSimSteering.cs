using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 3 (Section 8): Speed-sensitive, rate-limited steering with Ackermann geometry.
    /// </summary>
    public class VehicleSimSteering : MonoBehaviour
    {
        /// <summary>Current centerline steer angle delta [rad].</summary>
        public float CurrentCenterSteerRad { get; private set; }

        public void ResetState()
        {
            CurrentCenterSteerRad = 0f;
        }

        /// <summary>Restores the center steer angle from a rewind snapshot.</summary>
        public void RestoreState(float centerSteerRad)
        {
            CurrentCenterSteerRad = Mathf.Clamp(VehicleSimMath.SanitizeFinite(centerSteerRad), -1.2f, 1.2f);
        }

        /// <summary>
        /// Updates front wheel steer angles (FL, FR) and zeroes rear wheel steer angles (RL, RR).
        /// </summary>
        public void StepSteering(float steerInput, float forwardSpeedMs, float dt,
                                 VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;

            float absSpeed = Mathf.Abs(VehicleSimMath.SanitizeFinite(forwardSpeedMs));
            float tSpeed = cfg.steerSpeedRefMs > 1e-4f ? Mathf.Clamp01(absSpeed / cfg.steerSpeedRefMs) : 0f;

            float deltaLow = cfg.maxSteerLowDeg * Mathf.Deg2Rad;
            float deltaHigh = cfg.maxSteerHighDeg * Mathf.Deg2Rad;
            float deltaMax = Mathf.Lerp(deltaLow, deltaHigh, tSpeed);

            float deltaTarget = Mathf.Clamp(steerInput, -1f, 1f) * deltaMax;
            float rateRad = Mathf.Max(0f, cfg.steerRateDegPerSec) * Mathf.Deg2Rad;
            CurrentCenterSteerRad = Mathf.MoveTowards(CurrentCenterSteerRad, deltaTarget, rateRad * dt);
            CurrentCenterSteerRad = VehicleSimMath.SanitizeFinite(CurrentCenterSteerRad);

            ComputeAckermannAngles(CurrentCenterSteerRad, cfg.wheelbaseM, cfg.trackWidthM, cfg.ackermann,
                out float flRad, out float frRad);

            wheels[WheelIndex.FL].steerAngleRad = flRad;
            wheels[WheelIndex.FR].steerAngleRad = frRad;
            wheels[WheelIndex.RL].steerAngleRad = 0f;
            wheels[WheelIndex.RR].steerAngleRad = 0f;
        }

        /// <summary>
        /// Computes Ackermann inner/outer wheel angles blended from parallel (0) to full Ackermann (1).
        /// Positive delta turns right (+X in Unity vehicle frame).
        /// </summary>
        public static void ComputeAckermannAngles(float deltaRad, float wheelbaseM, float trackWidthM,
                                                  float ackermann01, out float flRad, out float frRad)
        {
            float absDelta = Mathf.Abs(deltaRad);
            if (absDelta < 1e-5f || wheelbaseM <= 1e-4f)
            {
                flRad = deltaRad;
                frRad = deltaRad;
                return;
            }

            float sign = Mathf.Sign(deltaRad);
            float turnRadius = wheelbaseM / Mathf.Tan(absDelta);
            float halfTrack = trackWidthM * 0.5f;

            // Clamp inner radius denominator so an extreme steer angle never flips sign.
            float innerDenom = Mathf.Max(0.05f, turnRadius - halfTrack);
            float outerDenom = turnRadius + halfTrack;

            float deltaInner = Mathf.Atan(wheelbaseM / innerDenom) * sign;
            float deltaOuter = Mathf.Atan(wheelbaseM / outerDenom) * sign;

            float blend = Mathf.Clamp01(ackermann01);
            float inner = Mathf.Lerp(deltaRad, deltaInner, blend);
            float outer = Mathf.Lerp(deltaRad, deltaOuter, blend);

            if (deltaRad > 0f)
            {
                // Turning right: FR is inner, FL is outer.
                flRad = outer;
                frRad = inner;
            }
            else
            {
                // Turning left: FL is inner, FR is outer.
                flRad = inner;
                frRad = outer;
            }
        }
    }
}
