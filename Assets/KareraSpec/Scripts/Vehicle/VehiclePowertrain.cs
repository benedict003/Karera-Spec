using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Engine + transmission + drivetrain distribution.
    /// Engine RPM is derived from driven-wheel RPM (wheel rpm x gear x final drive),
    /// torque follows a simple peaky curve, full throttle at standstill is smoothed
    /// by a launch/clutch ramp, and engine braking applies when coasting.
    /// Driven-wheel torque uses SI units throughout (N·m at the wheels).
    /// </summary>
    public class VehiclePowertrain : MonoBehaviour
    {
        public float EngineTorqueNm = 260f;   // peak flywheel torque
        public float FinalDrive = 3.9f;
        public float[] GearRatios = { 3.4f, 2.2f, 1.65f, 1.3f, 1.05f, 0.9f };
        public int RedlineRpm = 6500;
        public int IdleRpm = 900;
        public float EngineBrakeScale = 0.35f;

        public int Gear { get; private set; } = 1;
        public float Rpm01 { get; private set; }
        public float EngineRpm { get; private set; }
        public float TorqueCurve01 { get; private set; }

        float _throttleTime;
        // World scale the powertrain was configured for (1 = full size).
        // Torque scales by L^4 so wheel force / mass stays constant:
        // a = T/(r*m) = L^4/(L*L^3) - accelerations, traction-cap margins and
        // engine braking feel identical at any scale (Docs/ScaleAudit.md).
        float _speedScale = 1f;
        float _torqueScale = 1f;

        public void ConfigureFrom(CarDef def, Tuning tuning, float wheelRadiusM, float speedScale = 1f)
        {
            if (def == null) return;
            tuning = tuning ?? new Tuning();
            _speedScale = Mathf.Clamp(speedScale, 0.05f, 4f);
            _torqueScale = _speedScale * _speedScale * _speedScale * _speedScale;
            RedlineRpm = def.redlineRpm > 0 ? def.redlineRpm : 6500;
            IdleRpm = def.idleRpm > 0 ? def.idleRpm : 900;
            float stockFinal = StockFinalDrive(def);
            // Gearbox spread: gears top out at fractions of the car's top speed
            // at redline. Ratios are derived against the STOCK final drive -
            // the gearbox belongs to the car - and the final-drive tune is
            // applied afterwards, so it really trades top speed for torque
            // (deriving against the tuned value would cancel it out exactly).
            // At world scale both the top speed and the wheel radius scale by
            // L, so the ratios (v/r) are unchanged and the engine still hits
            // redline in top gear at the scaled top speed.
            float[] topFrac = { 0.32f, 0.48f, 0.64f, 0.78f, 0.90f, 1.0f };
            GearRatios = new float[6];
            for (int i = 0; i < 6; i++)
            {
                float vTop = Mathf.Max(def.topSpeed * _speedScale * topFrac[i], 1f);
                float wheelRpmAtTop = vTop / (2f * Mathf.PI * wheelRadiusM) * 60f;
                GearRatios[i] = Mathf.Max(0.3f, RedlineRpm / Mathf.Max(wheelRpmAtTop * stockFinal, 1f));
            }
            FinalDrive = stockFinal * Mathf.Clamp(tuning.FinalDriveMult, 0.6f, 1.6f);
            float massKg = def.mass * tuning.MassMult * _speedScale * _speedScale * _speedScale;
            EngineTorqueNm = def.engineTorque > 0f
                ? def.engineTorque * tuning.AccelMult * _torqueScale // stock-spec peak torque (e.g. AE86 4A-GE 149 Nm), scaled
                : Mathf.Clamp(def.accel * tuning.AccelMult * massKg * wheelRadiusM
                    / (GearRatios[0] * stockFinal) * 1.05f, 120f * _torqueScale, 750f * _torqueScale);
            Reset();
        }

        /// <summary>The car's own (stock) final drive, before tuning.</summary>
        public static float StockFinalDrive(CarDef def)
        {
            if (def == null) return 3.9f;
            return def.finalDrive > 0f ? def.finalDrive
                : def.drive == "f" ? 4.1f : def.drive == "a" ? 3.7f : 3.9f;
        }

        public void Reset()
        {
            Gear = 1;
            Rpm01 = 0f;
            EngineRpm = 0f;
            TorqueCurve01 = 0f;
            _throttleTime = 0f;
        }

        /// <summary>
        /// Advances gearbox/engine for one FixedUpdate and returns total wheel torque (N·m)
        /// before the controller's traction cap / ESC cut. Braking/reverse handled by controller.
        /// </summary>
        public float Step(float dt, float throttle, float avgWheelRpm, float speed,
                          bool manual, int shiftRequest, bool nitroActive, bool reversing)
        {
            if (manual && shiftRequest != 0)
                Gear = Mathf.Clamp(Gear + shiftRequest, 1, 6);

            float ratio = GearRatios[Mathf.Clamp(Gear - 1, 0, GearRatios.Length - 1)];
            EngineRpm = avgWheelRpm * ratio * FinalDrive;
            float effRpm = avgWheelRpm > 1f ? EngineRpm : IdleRpm;
            Rpm01 = Mathf.Clamp01(effRpm / Mathf.Max(RedlineRpm, 1));

            if (!manual)
            {
                if (Rpm01 > 0.88f && Gear < 6) Gear++;
                else if (Rpm01 < 0.35f && Gear > 1 && speed > 2f * _speedScale) Gear--;
                ratio = GearRatios[Mathf.Clamp(Gear - 1, 0, GearRatios.Length - 1)];
            }

            float curve = 0.35f + 0.65f * Mathf.Sin(Mathf.PI * Mathf.Pow(Rpm01, 0.8f));
            if ((manual && Rpm01 > 0.97f) || (Rpm01 > 0.99f && Gear >= 6)) curve = 0.12f; // rev limiter
            TorqueCurve01 = curve;

            _throttleTime = throttle > 0f ? _throttleTime + dt : Mathf.Max(0f, _throttleTime - dt * 3f);
            float launchScale = speed < 2.5f * _speedScale ? Mathf.Clamp01(0.55f + 0.45f * (_throttleTime / 0.4f)) : 1f;

            float tq = throttle * EngineTorqueNm * curve * launchScale * ratio * FinalDrive * (nitroActive ? 1.4f : 1f);
            if (throttle <= 0f && speed > 0.5f * _speedScale && !reversing)
            {
                // Engine braking when coasting: rpm-proportional retarding torque at the wheels.
                float brakeNm = (20f + 80f * Rpm01) * ratio * FinalDrive * EngineBrakeScale * _torqueScale;
                tq = -brakeNm * Mathf.Clamp01(speed / (4f * _speedScale));
            }
            return tq;
        }
    }
}
