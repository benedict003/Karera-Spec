using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Engine + transmission + drivetrain distribution.
    /// Engine RPM is derived from driven-wheel RPM (wheel rpm x gear x final drive),
    /// torque follows a torque curve anchored on the car's peak-torque and
    /// peak-power rpm, the drivetrain loses a fixed fraction (efficiency), shifts
    /// take time (torque cut), and engine braking follows crank friction when
    /// coasting. Driven-wheel torque uses SI units throughout (N·m at the wheels).
    /// </summary>
    public class VehiclePowertrain : MonoBehaviour
    {
        public float EngineTorqueNm = 260f;   // peak flywheel torque (already world-scaled)
        public float PeakTorqueRpm = 5200f;    // rpm of EngineTorqueNm
        public float PeakPowerRpm = 6600f;     // rpm of maximum power
        public float FinalDrive = 3.9f;
        public float[] GearRatios = { 3.4f, 2.2f, 1.65f, 1.3f, 1.05f, 0.9f };
        public int RedlineRpm = 6500;
        public int IdleRpm = 900;
        public float EngineBrakeScale = 1f;    // multiplier on crank-friction engine braking
        public float DrivetrainEfficiency = 0.88f; // gearbox x final drive losses
        public float ShiftTimeUp = 0.22f;      // powershift upshift, s
        public float ShiftTimeDown = 0.35f;    // downshift (rev-match window), s
        public float ShiftDwell = 0.55f;       // minimum time between shifts, s

        public int Gear { get; private set; } = 1;
        public int GearCount => GearRatios != null && GearRatios.Length > 0 ? GearRatios.Length : 6;
        public float Rpm01 { get; private set; }
        public float EngineRpm { get; private set; }
        public float TorqueCurve01 { get; private set; }
        public bool Shifting => _shiftTimer > 0f;
        /// <summary>Catalogue top speed in world m/s (already scaled by world scale).</summary>
        public float TopSpeedMs { get; private set; }

        float _throttleTime;
        float _shiftTimer;
        float _dwellTimer;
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
            TopSpeedMs = def.topSpeed * _speedScale;
            // rpm anchors: the peak-torque point is where power keeps climbing;
            // the peak-power point is where torque has fallen by the power law.
            // Fallbacks keep the curve sane for catalogue cars without full data.
            PeakTorqueRpm = def.peakTorqueRpm > 0f ? def.peakTorqueRpm : RedlineRpm * 0.68f;
            PeakPowerRpm = def.peakPowerRpm > 0f ? def.peakPowerRpm : RedlineRpm * 0.86f;
            if (PeakPowerRpm <= PeakTorqueRpm + 100f) PeakPowerRpm = PeakTorqueRpm + 100f;

            float stockFinal = StockFinalDrive(def);
            // Gearbox: use the car's real ratios when the catalogue has them;
            // otherwise derive a 6-speed spread from the car's top speed at
            // redline (ratios against the STOCK final drive - the gearbox
            // belongs to the car - with the final-drive tune applied after, so
            // it really trades top speed for torque). At world scale top speed
            // and wheel radius both scale by L so the ratios (v/r) are
            // unchanged and the engine still hits redline in top gear.
            if (def.gearRatios != null && def.gearRatios.Length >= 2)
            {
                GearRatios = (float[])def.gearRatios.Clone();
                for (int i = 0; i < GearRatios.Length; i++)
                    GearRatios[i] = Mathf.Clamp(GearRatios[i] * tuning.GearMult(i), 0.30f, 6f);
            }
            else
            {
                float[] topFrac = { 0.32f, 0.48f, 0.64f, 0.78f, 0.90f, 1.0f };
                GearRatios = new float[6];
                for (int i = 0; i < 6; i++)
                {
                    float vTop = Mathf.Max(TopSpeedMs * topFrac[i], 1f);
                    float wheelRpmAtTop = vTop / (2f * Mathf.PI * wheelRadiusM) * 60f;
                    GearRatios[i] = Mathf.Max(0.3f, RedlineRpm / Mathf.Max(wheelRpmAtTop * stockFinal, 1f));
                }
            }
            FinalDrive = stockFinal * Mathf.Clamp(tuning.FinalDriveMult, 0.6f, 1.5f);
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
            _shiftTimer = 0f;
            _dwellTimer = 0f;
        }

        /// <summary>
        /// Normalized engine torque curve (1.0 = peak torque). Anchored on
        /// idle (~0.55), peak torque (1.0), peak power (T = Tpk*rpmT/rpmP by
        /// P = T*w) and redline (~0.9 of the peak-power value), smoothstepped
        /// between anchors and cut above the redline (rev limiter).
        /// </summary>
        float TorqueCurve(float rpm)
        {
            const float tIdle = 0.55f;
            float tPower = Mathf.Clamp(PeakTorqueRpm / Mathf.Max(PeakPowerRpm, PeakTorqueRpm + 1f), 0.45f, 0.92f);
            float tRed = tPower * 0.90f;
            if (rpm <= IdleRpm) return tIdle;
            if (rpm < PeakTorqueRpm)
                return Mathf.Lerp(tIdle, 1f, Mathf.SmoothStep(0f, 1f, (rpm - IdleRpm) / Mathf.Max(1f, PeakTorqueRpm - IdleRpm)));
            if (rpm < PeakPowerRpm)
                return Mathf.Lerp(1f, tPower, Mathf.SmoothStep(0f, 1f, (rpm - PeakTorqueRpm) / Mathf.Max(1f, PeakPowerRpm - PeakTorqueRpm)));
            if (rpm < RedlineRpm)
                return Mathf.Lerp(tPower, tRed, Mathf.SmoothStep(0f, 1f, (rpm - PeakPowerRpm) / Mathf.Max(1f, RedlineRpm - PeakPowerRpm)));
            return tRed * Mathf.Clamp01(1f - (rpm - RedlineRpm) / 400f); // limiter tail
        }

        void BeginShift(int target, bool up)
        {
            Gear = Mathf.Clamp(target, 1, GearCount);
            _shiftTimer = up ? ShiftTimeUp : ShiftTimeDown;
            _dwellTimer = ShiftDwell;
        }

        /// <summary>
        /// Advances gearbox/engine for one FixedUpdate and returns total wheel torque (N·m)
        /// before the controller's traction cap / ESC cut. Braking/reverse handled by controller.
        /// </summary>
        public float Step(float dt, float throttle, float avgWheelRpm, float speed,
                          bool manual, int shiftRequest, bool nitroActive, bool reversing)
        {
            int gearCount = GearCount;
            _dwellTimer = Mathf.Max(0f, _dwellTimer - dt);

            // Shift in progress: torque is cut while the gears swap (the engine
            // rpm display follows the target gear - a downshift reads as a blip).
            if (_shiftTimer > 0f)
            {
                _shiftTimer -= dt;
                float r = GearRatios[Mathf.Clamp(Gear - 1, 0, gearCount - 1)];
                EngineRpm = avgWheelRpm * r * FinalDrive;
                Rpm01 = Mathf.Clamp01(Mathf.Max(EngineRpm, IdleRpm) / Mathf.Max(RedlineRpm, 1));
                TorqueCurve01 = 0f;
                return 0f;
            }
            if (manual && shiftRequest != 0 && _dwellTimer <= 0f)
            {
                int target = Mathf.Clamp(Gear + shiftRequest, 1, gearCount);
                if (target != Gear)
                {
                    BeginShift(target, shiftRequest > 0);
                    float r = GearRatios[Mathf.Clamp(Gear - 1, 0, gearCount - 1)];
                    EngineRpm = avgWheelRpm * r * FinalDrive;
                    Rpm01 = Mathf.Clamp01(Mathf.Max(EngineRpm, IdleRpm) / Mathf.Max(RedlineRpm, 1));
                    TorqueCurve01 = 0f;
                    return 0f; // torque cut during the gear swap
                }
            }

            float ratio = GearRatios[Mathf.Clamp(Gear - 1, 0, gearCount - 1)];
            EngineRpm = avgWheelRpm * ratio * FinalDrive;
            float effRpm = avgWheelRpm > 1f ? EngineRpm : IdleRpm;
            Rpm01 = Mathf.Clamp01(effRpm / Mathf.Max(RedlineRpm, 1));

            // Automatic shift map (hysteresis + dwell lock-out + kickdown),
            // skipped while reversing. The downshift threshold must sit well
            // below the rpm the engine lands on after an upshift
            // (upRpm / gear gap ~ 0.56x upRpm in 1st), otherwise the box
            // hunts 1-2-1 forever and the torque cut never lets the car
            // accelerate. Downshifts are also blocked when the lower gear
            // would over-rev.
            if (!manual && !reversing && _dwellTimer <= 0f)
            {
                float upRpm = Mathf.Lerp(2200f, RedlineRpm - 150f, Mathf.Clamp01(throttle));
                float downRpm = upRpm * 0.40f;
                float ratioDown = Gear > 1 ? GearRatios[Gear - 2] : ratio;
                float rpmAfterDown = EngineRpm * (ratioDown / Mathf.Max(ratio, 0.01f));
                bool canDown = Gear > 1 && speed > 2f * _speedScale && rpmAfterDown < RedlineRpm * 0.95f;
                bool kickdown = throttle > 0.85f && effRpm < PeakTorqueRpm * 0.55f && canDown;
                if (kickdown)
                    BeginShift(Gear - 1, false);
                else if (effRpm > upRpm && Gear < gearCount)
                    BeginShift(Gear + 1, true);
                else if (effRpm < downRpm && canDown)
                    BeginShift(Gear - 1, false);
                if (_shiftTimer > 0f)
                {
                    _shiftTimer -= dt;
                    float r = GearRatios[Mathf.Clamp(Gear - 1, 0, gearCount - 1)];
                    EngineRpm = avgWheelRpm * r * FinalDrive;
                    Rpm01 = Mathf.Clamp01(Mathf.Max(EngineRpm, IdleRpm) / Mathf.Max(RedlineRpm, 1));
                    TorqueCurve01 = 0f;
                    return 0f;
                }
            }

            float curve = TorqueCurve(effRpm);
            if (effRpm >= RedlineRpm) curve = Mathf.Min(curve, 0.08f); // limiter fuel cut
            TorqueCurve01 = curve;

            _throttleTime = throttle > 0f ? _throttleTime + dt : Mathf.Max(0f, _throttleTime - dt * 3f);
            float launchScale = speed < 2.5f * _speedScale ? Mathf.Clamp01(0.55f + 0.45f * (_throttleTime / 0.4f)) : 1f;

            float tq = throttle * EngineTorqueNm * curve * launchScale * ratio * FinalDrive * DrivetrainEfficiency
                       * (nitroActive ? 1.4f : 1f);
            if (throttle <= 0f && speed > 0.5f * _speedScale && !reversing)
            {
                // Engine braking when coasting: crank friction grows with rpm
                // (~10 Nm + 0.025 Nm per rad/s -> ~30 Nm at redline).
                float omega = effRpm * Mathf.PI / 30f;
                float frictionNm = (10f + 0.025f * omega) * EngineBrakeScale;
                float brakeNm = frictionNm * ratio * FinalDrive * _torqueScale;
                tq = -brakeNm * Mathf.Clamp01(speed / (4f * _speedScale));
            }
            return tq;
        }
    }
}
