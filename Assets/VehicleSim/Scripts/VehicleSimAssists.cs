using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Steps 2 &amp; 10 (Sections 6 &amp; 9): driver assists.
    /// TCS cuts throttle from driven-wheel slip; ABS modulates per-wheel brake
    /// pressure; ESC uses the yaw-rate bicycle model to brake the outer front
    /// (oversteer) or inner rear (understeer) wheel with a dead band and rate limit.
    /// </summary>
    public class VehicleSimAssists : MonoBehaviour
    {
        public bool tcsEnabled = true;
        public bool absEnabled = true;
        public bool escEnabled = true;

        public float TcsThrottleMultiplier { get; private set; } = 1f;
        public float EscThrottleMultiplier { get; private set; } = 1f;
        public float ThrottleMultiplier => TcsThrottleMultiplier * EscThrottleMultiplier;
        public bool AbsActive { get; private set; }
        public bool TcsActive { get; private set; }
        public bool EscActive { get; private set; }
        public float YawRateActual { get; private set; }
        public float YawRateDesired { get; private set; }
        public int EscBrakeWheel { get; private set; } = -1;

        public readonly float[] AbsPressure = { 1f, 1f, 1f, 1f };
        public readonly float[] EscWheelBrakeTorque = new float[WheelIndex.Count];

        public void ResetState()
        {
            TcsThrottleMultiplier = 1f;
            EscThrottleMultiplier = 1f;
            AbsActive = false;
            TcsActive = false;
            EscActive = false;
            YawRateActual = 0f;
            YawRateDesired = 0f;
            EscBrakeWheel = -1;
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                AbsPressure[i] = 1f;
                EscWheelBrakeTorque[i] = 0f;
            }
        }

        /// <summary>Step 2: apply TCS throttle cut and ESC throttle cut from the last measurement.</summary>
        public VehicleInputCommand ApplyAssistInputs(VehicleInputCommand raw)
        {
            VehicleInputCommand cmd = raw;
            cmd.driverThrottle = raw.throttle;
            float mult = 1f;
            if (tcsEnabled) mult *= TcsThrottleMultiplier;
            if (escEnabled) mult *= EscThrottleMultiplier;
            cmd.throttle = Mathf.Clamp01(cmd.throttle * mult);
            return cmd;
        }

        /// <summary>Step 10: update ABS pressure, TCS throttle state, and ESC wheel brakes for next tick.</summary>
        public void StepAssistsTelemetry(VehicleInputCommand cmd, float dt,
                                         VehicleSimConfig cfg, WheelSimState[] wheels, Rigidbody rb = null)
        {
            if (cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;
            float safeDt = Mathf.Max(1e-6f, dt);
            bool anyAbs = false;

            // Section 6 ABS: per-wheel brake pressure.
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                ref WheelSimState w = ref wheels[i];
                if (!absEnabled || cmd.brake <= 0.02f || !w.grounded || Mathf.Abs(w.vLong) < cfg.absMinSpeedMs)
                {
                    AbsPressure[i] = Mathf.MoveTowards(AbsPressure[i], 1f, cfg.absRecoverRate * safeDt);
                    if (AbsPressure[i] > 0.999f) AbsPressure[i] = 1f;
                    w.absPressure = AbsPressure[i];
                    continue;
                }

                float kappa = Mathf.Min(w.kappaRaw, w.kappaF);
                if (kappa < -cfg.absSlipThreshold)
                {
                    AbsPressure[i] = Mathf.Max(cfg.absMinPressure, AbsPressure[i] - cfg.absReleaseRate * safeDt);
                    anyAbs = true;
                }
                else
                {
                    AbsPressure[i] = Mathf.Min(1f, AbsPressure[i] + cfg.absRecoverRate * safeDt);
                    if (AbsPressure[i] < 0.999f) anyAbs = true;
                }
                w.absPressure = AbsPressure[i];
            }
            AbsActive = anyAbs;

            // Section 9 TCS: max slip over driven wheels.
            if (!tcsEnabled)
            {
                TcsThrottleMultiplier = 1f;
                TcsActive = false;
            }
            else
            {
                float maxSlip = 0f;
                bool anyDrivenGrounded = false;
                for (int i = 0; i < WheelIndex.Count; i++)
                {
                    if (!IsDriven(i, cfg.driveLayout)) continue;
                    if (!wheels[i].grounded) continue;
                    anyDrivenGrounded = true;
                    maxSlip = Mathf.Max(maxSlip, Mathf.Max(wheels[i].kappaF, wheels[i].kappaRaw * 0.5f));
                }

                float target = 1f;
                if (anyDrivenGrounded && maxSlip > cfg.tcsSlipThreshold)
                    target = Mathf.Clamp(1f - cfg.tcsGain * (maxSlip - cfg.tcsSlipThreshold), cfg.tcsMinThrottle, 1f);

                if (target < TcsThrottleMultiplier)
                    TcsThrottleMultiplier = target; // fast cut
                else
                    TcsThrottleMultiplier = Mathf.MoveTowards(TcsThrottleMultiplier, 1f, cfg.tcsRecoverRate * safeDt);
                TcsActive = TcsThrottleMultiplier < 0.999f;
            }

            // Section 9 ESC: yaw-rate bicycle model.
            YawRateActual = rb != null ? rb.angularVelocity.y : 0f;
            float v = rb != null ? Vector3.Dot(rb.linearVelocity, transform.forward) : 0f;
            float delta = 0.5f * (wheels[WheelIndex.FL].steerAngleRad + wheels[WheelIndex.FR].steerAngleRad);
            float vAbs = Mathf.Abs(v);
            float desired = v * delta / Mathf.Max(0.1f, cfg.wheelbaseM * (1f + cfg.escUndersteerGradient * vAbs * vAbs));
            YawRateDesired = VehicleSimMath.SanitizeFinite(desired);

            int brakeWheel = -1;
            float targetBrake = 0f;
            bool active = false;
            // Handbrake is exempt from ESC: the driver is deliberately
            // breaking rear traction, and yaw correction would cancel the slide.
            if (escEnabled && !cmd.handbrake && vAbs > cfg.escMinSpeedMs)
            {
                float err = YawRateActual - YawRateDesired;
                float tol = Mathf.Max(0f, cfg.escYawTolerance);
                float absActual = Mathf.Abs(YawRateActual);
                float absDesired = Mathf.Abs(YawRateDesired);
                bool oversteer = absActual > absDesired + tol;
                bool understeer = absActual < absDesired - tol;

                if (oversteer || understeer)
                {
                    active = true;
                    float turnSign = Mathf.Sign(absDesired > 1e-4f ? YawRateDesired : (absActual > 1e-4f ? YawRateActual : delta));
                    if (turnSign >= 0f)
                    {
                        // Right turn: outer front is FL (0), inner rear is RR (3).
                        brakeWheel = oversteer ? WheelIndex.FL : WheelIndex.RR;
                    }
                    else
                    {
                        // Left turn: outer front is FR (1), inner rear is RL (2).
                        brakeWheel = oversteer ? WheelIndex.FR : WheelIndex.RL;
                    }
                    targetBrake = Mathf.Clamp(cfg.escYawGain * Mathf.Abs(err) * cfg.escMaxBrakeTorqueNm,
                                              0f, cfg.escMaxBrakeTorqueNm);
                }
            }

            // Rate limit every wheel's ESC brake so the assist cannot buzz.
            float maxStep = Mathf.Max(0f, cfg.escBrakeRateNmPerSec) * safeDt;
            bool anyEscTorque = false;
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                float target = i == brakeWheel ? targetBrake : 0f;
                EscWheelBrakeTorque[i] = Mathf.MoveTowards(EscWheelBrakeTorque[i], target, maxStep);
                if (EscWheelBrakeTorque[i] > 1f) anyEscTorque = true;
            }

            if (active)
                EscThrottleMultiplier = Mathf.Clamp01(1f - cfg.escThrottleCut);
            else
                EscThrottleMultiplier = Mathf.MoveTowards(EscThrottleMultiplier, 1f, 2f * safeDt);

            EscBrakeWheel = brakeWheel;
            EscActive = active || anyEscTorque;
        }

        static bool IsDriven(int i, DriveLayout layout)
        {
            bool front = i < 2;
            if (layout == DriveLayout.AWD) return true;
            if (layout == DriveLayout.FWD) return front;
            return !front;
        }
    }
}
