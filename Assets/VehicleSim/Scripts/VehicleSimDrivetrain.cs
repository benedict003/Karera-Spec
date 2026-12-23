using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 6 (Section 5): Drivetrain — engine torque curve & inertia,
    /// slipping/locking clutch, gearbox with shift torque cut & hysteresis,
    /// and Open / LSD / Locked / AWD differentials.
    /// </summary>
    public class VehicleSimDrivetrain : MonoBehaviour
    {
        public int Gear { get; private set; } = 1; // -1 = R, 0 = N, 1..N = forward
        public float EngineOmega { get; private set; } // [rad/s]
        public float EngineRpm => EngineOmega * (60f / (2f * Mathf.PI));
        public float EngineTorqueNm { get; private set; }
        public float ClutchTorqueNm { get; private set; }
        public float ClutchEngagement { get; private set; }
        public float GearboxOutputTorqueNm { get; private set; }
        public bool IsShifting => _shiftTimer > 0f;

        float _shiftTimer;
        float _shiftCooldown;
        int _gearCount = 6;

        public int GearCount => _gearCount;

        public void ResetState(VehicleSimConfig cfg)
        {
            Gear = 1;
            _gearCount = cfg != null && cfg.gearRatios != null && cfg.gearRatios.Length > 0 ? cfg.gearRatios.Length : 1;
            float idle = cfg != null ? cfg.idleRpm : 900f;
            EngineOmega = idle * (2f * Mathf.PI / 60f);
            EngineTorqueNm = 0f;
            ClutchTorqueNm = 0f;
            ClutchEngagement = 0f;
            GearboxOutputTorqueNm = 0f;
            _shiftTimer = 0f;
            _shiftCooldown = 0f;
        }

        /// <summary>Restores gear and engine speed from a rewind snapshot.</summary>
        public void RestoreState(int gear, float engineOmega)
        {
            Gear = Mathf.Clamp(gear, -1, _gearCount);
            EngineOmega = Mathf.Max(0f, VehicleSimMath.SanitizeFinite(engineOmega));
            EngineTorqueNm = 0f;
            ClutchTorqueNm = 0f;
            GearboxOutputTorqueNm = 0f;
            _shiftTimer = 0f;
            _shiftCooldown = 0.2f;
        }

        /// <summary>
        /// Section 5.1: Normalized/scaled engine torque curve [N*m].
        /// Returns 0 at or above redline (rev limiter).
        /// </summary>
        public static float EvaluateTorqueCurve(float rpm, VehicleSimConfig cfg)
        {
            if (cfg == null || rpm >= cfg.redlineRpm) return 0f;

            float idle = Mathf.Max(400f, cfg.idleRpm);
            float peakT = Mathf.Max(idle + 200f, cfg.peakTorqueRpm);
            float peakP = Mathf.Max(peakT + 200f, cfg.peakPowerRpm);
            float red = Mathf.Max(peakP + 100f, cfg.redlineRpm);

            const float idleFactor = 0.55f;
            const float peakPowerFactor = 0.925f; // 350 Nm * 0.925 @ 6600 RPM = 223.7 kW (300 hp)
            const float redlineFactor = 0.83f;

            float factor;
            if (rpm <= idle)
                factor = idleFactor;
            else if (rpm < peakT)
                factor = Mathf.Lerp(idleFactor, 1f, Mathf.SmoothStep(0f, 1f, (rpm - idle) / (peakT - idle)));
            else if (rpm < peakP)
                factor = Mathf.Lerp(1f, peakPowerFactor, Mathf.SmoothStep(0f, 1f, (rpm - peakT) / (peakP - peakT)));
            else
                factor = Mathf.Lerp(peakPowerFactor, redlineFactor, Mathf.SmoothStep(0f, 1f, (rpm - peakP) / (red - peakP)));

            return Mathf.Max(0f, cfg.peakTorqueNm * factor);
        }

        public static float GetGearRatio(int gear, VehicleSimConfig cfg)
        {
            if (cfg == null || gear == 0) return 0f;
            if (gear < 0) return cfg.reverseRatio;
            if (cfg.gearRatios == null || cfg.gearRatios.Length == 0) return 1f;
            int idx = Mathf.Clamp(gear - 1, 0, cfg.gearRatios.Length - 1);
            return cfg.gearRatios[idx];
        }

        /// <summary>
        /// Step 6: Advances engine, clutch, gearbox, and differentials for dt,
        /// writing driveTorque [N*m] onto each WheelSimState.
        /// </summary>
        public void StepDrivetrain(VehicleInputCommand cmd, float dt,
                                   VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;

            float safeDt = Mathf.Max(1e-6f, dt);
            int gearCount = cfg.gearRatios != null && cfg.gearRatios.Length > 0 ? cfg.gearRatios.Length : 1;
            float idleOmega = cfg.idleRpm * (2f * Mathf.PI / 60f);
            float redlineOmega = cfg.redlineRpm * (2f * Mathf.PI / 60f);
            if (EngineOmega <= 1f) EngineOmega = idleOmega;

            _shiftTimer = Mathf.Max(0f, _shiftTimer - safeDt);
            _shiftCooldown = Mathf.Max(0f, _shiftCooldown - safeDt);

            // 5.3 Gearbox shift handling (manual request or automatic with hysteresis)
            UpdateGearSelection(cmd, gearCount, cfg);

            float totalRatio = GetGearRatio(Gear, cfg) * cfg.finalDrive;
            float wheelAvgOmega = ComputeDrivenAvgOmega(cfg.driveLayout, wheels);
            float omegaIn = wheelAvgOmega * totalRatio;

            // 5.1 Engine torque (cut throttle during shift torque-cut window)
            float effectiveThrottle = _shiftTimer > 0f ? 0f : Mathf.Clamp01(cmd.throttle);
            float rpm = EngineRpm;
            float tEngine;
            if (rpm >= cfg.redlineRpm)
            {
                tEngine = 0f;
            }
            else if (effectiveThrottle > 0.01f)
            {
                tEngine = EvaluateTorqueCurve(rpm, cfg) * effectiveThrottle * Mathf.Max(0f, cfg.nitroTorqueMultiplier);
            }
            else
            {
                tEngine = rpm > cfg.idleRpm
                    ? -cfg.engineBrakeTorqueNm * Mathf.Clamp01(rpm / Mathf.Max(1f, cfg.redlineRpm))
                    : Mathf.Clamp((cfg.idleRpm - rpm) * 0.25f, 0f, 60f);
            }
            EngineTorqueNm = VehicleSimMath.SanitizeFinite(tEngine);

            // 5.2 Clutch engagement, slip, and lock
            float engage;
            if (Gear == 0 || _shiftTimer > 0f)
            {
                engage = 0f;
            }
            else if (cmd.throttle <= 0.02f && Mathf.Abs(omegaIn) < idleOmega * 0.85f)
            {
                // Disengage near standstill when off throttle to prevent idle creep/stall.
                engage = 0f;
            }
            else if (Mathf.Abs(omegaIn) >= idleOmega * 1.35f)
            {
                engage = 1f;
            }
            else
            {
                float launchSpan = Mathf.Max(300f, cfg.clutchLaunchRpm - cfg.idleRpm);
                float u = Mathf.Clamp01((rpm - cfg.idleRpm) / launchSpan);
                engage = Mathf.Lerp(0.05f, 1f, u * u);
            }
            ClutchEngagement = engage;

            float tCmax = Mathf.Max(0f, cfg.clutchMaxTorque * engage);
            float inertia = Mathf.Max(1e-5f, cfg.engineInertia);
            float tClutch;

            if (engage <= 0.001f)
            {
                tClutch = 0f;
                EngineOmega += (EngineTorqueNm / inertia) * safeDt;
            }
            else if (engage >= 0.99f && Mathf.Abs(EngineOmega - omegaIn) <= 2.0f && Mathf.Abs(EngineTorqueNm) <= tCmax)
            {
                // Locked clutch: wheel speed and engine speed move together without spring chatter.
                tClutch = Mathf.Clamp(EngineTorqueNm, -tCmax, tCmax);
                EngineOmega = Mathf.Max(0f, omegaIn);
            }
            else
            {
                // Slipping clutch. Reflect the driven wheels' inertia to the
                // engine side and cap the spring torque at the value that would
                // close the speed difference in this tick. Without this cap the
                // stiff spring overshoots and chatters at launch.
                int drivenCount = cfg.driveLayout == DriveLayout.AWD ? 4 : 2;
                float wheelIw = Mathf.Max(1e-5f, cfg.wheelInertia);
                float ratio2 = Mathf.Max(0.01f, totalRatio * totalRatio);
                float radius = Mathf.Max(0.01f, cfg.wheelRadiusM);
                // Include the vehicle mass reflected through the gearing, not only
                // the free wheel inertia. Otherwise the clutch locks before tire
                // force can build and the launch falls flat.
                float iRef = Mathf.Max(1e-7f, (drivenCount * wheelIw + cfg.massKg * radius * radius) / ratio2);
                float iEq = 1f / (1f / inertia + 1f / iRef);
                float dOmega = EngineOmega - omegaIn;
                float tCapture = Mathf.Abs(dOmega) * iEq / safeDt;
                float tLimit = Mathf.Min(tCmax, tCapture);
                tClutch = Mathf.Clamp(cfg.clutchStiffness * dOmega, -tLimit, tLimit);
                EngineOmega += ((EngineTorqueNm - tClutch) / inertia) * safeDt;
            }

            EngineOmega = Mathf.Clamp(VehicleSimMath.SanitizeFinite(EngineOmega, idleOmega), 0f, redlineOmega * 1.1f);
            ClutchTorqueNm = VehicleSimMath.SanitizeFinite(tClutch);

            // 5.3 Gearbox output torque
            float tOut = (_shiftTimer > 0f || Gear == 0)
                ? 0f
                : ClutchTorqueNm * totalRatio * cfg.drivetrainEfficiency;
            GearboxOutputTorqueNm = VehicleSimMath.SanitizeFinite(tOut);

            // 5.4 Differentials -> drive torque per wheel
            for (int i = 0; i < WheelIndex.Count; i++)
                wheels[i].driveTorque = 0f;

            DistributeDriveTorque(GearboxOutputTorqueNm, cfg, wheels);
        }

        void UpdateGearSelection(VehicleInputCommand cmd, int gearCount, VehicleSimConfig cfg)
        {
            if (cmd.shift != 0)
            {
                int target = Mathf.Clamp(Gear + cmd.shift, -1, gearCount);
                if (target != Gear)
                {
                    Gear = target;
                    _shiftTimer = cfg.shiftTimeSec;
                    _shiftCooldown = cfg.shiftCooldownSec;
                }
                return;
            }

            if (!cfg.autoShift || Gear <= 0 || _shiftTimer > 0f || _shiftCooldown > 0f)
                return;

            float rpm = EngineRpm;
            // Shift on driver demand, not on the TCS/ESC-cut throttle.
            float shiftThrottle = Mathf.Clamp01(Mathf.Max(cmd.driverThrottle, cmd.throttle));
            float upRpm = Mathf.Lerp(cfg.idleRpm + (cfg.redlineRpm - cfg.idleRpm) * 0.36f,
                                     cfg.redlineRpm - 250f, shiftThrottle);
            float downRpm = Mathf.Lerp(cfg.idleRpm + 700f, cfg.peakTorqueRpm * 0.78f,
                                       shiftThrottle);

            if (Gear < gearCount && rpm > upRpm && shiftThrottle > 0.01f)
            {
                Gear++;
                _shiftTimer = cfg.shiftTimeSec;
                _shiftCooldown = cfg.shiftCooldownSec;
            }
            else if (Gear > 1 && rpm < downRpm)
            {
                float curRatio = GetGearRatio(Gear, cfg);
                float nextRatio = GetGearRatio(Gear - 1, cfg);
                float projectedRpm = curRatio > 1e-4f ? rpm * (nextRatio / curRatio) : rpm;
                if (projectedRpm < cfg.redlineRpm - 300f)
                {
                    Gear--;
                    _shiftTimer = cfg.shiftTimeSec;
                    _shiftCooldown = cfg.shiftCooldownSec;
                }
            }
        }

        static float ComputeDrivenAvgOmega(DriveLayout layout, WheelSimState[] wheels)
        {
            switch (layout)
            {
                case DriveLayout.FWD:
                    return 0.5f * (wheels[WheelIndex.FL].omega + wheels[WheelIndex.FR].omega);
                case DriveLayout.AWD:
                    return 0.25f * (wheels[WheelIndex.FL].omega + wheels[WheelIndex.FR].omega +
                                    wheels[WheelIndex.RL].omega + wheels[WheelIndex.RR].omega);
                default: // RWD
                    return 0.5f * (wheels[WheelIndex.RL].omega + wheels[WheelIndex.RR].omega);
            }
        }

        public static void DistributeDriveTorque(float tOut, VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (cfg.driveLayout == DriveLayout.RWD)
            {
                ApplyAxleDiff(tOut, cfg.rearDiffType, ref wheels[WheelIndex.RL], ref wheels[WheelIndex.RR], cfg);
            }
            else if (cfg.driveLayout == DriveLayout.FWD)
            {
                ApplyAxleDiff(tOut, cfg.frontDiffType, ref wheels[WheelIndex.FL], ref wheels[WheelIndex.FR], cfg);
            }
            else // AWD
            {
                float frontAvg = 0.5f * (wheels[WheelIndex.FL].omega + wheels[WheelIndex.FR].omega);
                float rearAvg = 0.5f * (wheels[WheelIndex.RL].omega + wheels[WheelIndex.RR].omega);
                float split = Mathf.Clamp01(cfg.awdFrontSplit);
                float tFront = split * tOut;
                float tRear = (1f - split) * tOut;

                if (cfg.centerLsdMaxBias > 0f)
                {
                    float dOmega = frontAvg - rearAvg;
                    float lockTorque = cfg.centerLsdPowerLock * Mathf.Abs(tOut);
                    float maxBias = Mathf.Abs(tOut) * cfg.centerLsdMaxBias;
                    float signSmooth = Mathf.Clamp(dOmega / 0.5f, -1f, 1f);
                    float dT = Mathf.Clamp(lockTorque * signSmooth, -maxBias, maxBias);
                    tFront -= dT;
                    tRear += dT;
                }

                ApplyAxleDiff(tFront, cfg.frontDiffType, ref wheels[WheelIndex.FL], ref wheels[WheelIndex.FR], cfg);
                ApplyAxleDiff(tRear, cfg.rearDiffType, ref wheels[WheelIndex.RL], ref wheels[WheelIndex.RR], cfg);
            }
        }

        public static void ApplyAxleDiff(float totalTorque, DiffType diffType,
                                         ref WheelSimState left, ref WheelSimState right,
                                         VehicleSimConfig cfg)
        {
            float halfT = 0.5f * totalTorque;
            if (diffType != DiffType.Lsd)
            {
                left.driveTorque = VehicleSimMath.SanitizeFinite(halfT);
                right.driveTorque = VehicleSimMath.SanitizeFinite(halfT);
                return;
            }

            // Section 5.4 LSD (torque-bias): shifts torque to the slower wheel.
            float dOmega = left.omega - right.omega;
            float lockFactor = totalTorque > 0f ? cfg.lsdPowerLock : cfg.lsdCoastLock;
            float lockTorque = cfg.lsdPreloadNm + lockFactor * Mathf.Abs(totalTorque);
            float maxBias = Mathf.Abs(totalTorque) * Mathf.Clamp01(cfg.lsdMaxBias);
            float signSmooth = Mathf.Clamp(dOmega / 0.5f, -1f, 1f);
            float deltaT = Mathf.Clamp(lockTorque * signSmooth, -maxBias, maxBias);

            left.driveTorque = VehicleSimMath.SanitizeFinite(halfT - deltaT);
            right.driveTorque = VehicleSimMath.SanitizeFinite(halfT + deltaT);
        }

        /// <summary>
        /// Enforces equal wheel speeds on any axle configured as DiffType.Locked.
        /// </summary>
        public static void EnforceLockedDifferentials(VehicleSimConfig cfg, WheelSimState[] wheels)
        {
            if (cfg == null || wheels == null) return;
            if ((cfg.driveLayout == DriveLayout.FWD || cfg.driveLayout == DriveLayout.AWD)
                && cfg.frontDiffType == DiffType.Locked)
            {
                float avg = 0.5f * (wheels[WheelIndex.FL].omega + wheels[WheelIndex.FR].omega);
                wheels[WheelIndex.FL].omega = avg;
                wheels[WheelIndex.FR].omega = avg;
            }
            if ((cfg.driveLayout == DriveLayout.RWD || cfg.driveLayout == DriveLayout.AWD)
                && cfg.rearDiffType == DiffType.Locked)
            {
                float avg = 0.5f * (wheels[WheelIndex.RL].omega + wheels[WheelIndex.RR].omega);
                wheels[WheelIndex.RL].omega = avg;
                wheels[WheelIndex.RR].omega = avg;
            }
        }
    }
}
