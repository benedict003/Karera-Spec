using UnityEngine;
using VehicleSim;

namespace KareraSpec
{
    /// <summary>
    /// Maps a KareraSpec catalogue CarDef + Tuning into a full-size SI
    /// VehicleSimConfig, then (optionally) scales it for the miniature world.
    /// Keeps VehicleController free of catalogue details.
    /// </summary>
    public static class VehicleSimCarAdapter
    {
        public const float DefaultMassKg = 1400f;
        public const float DefaultWheelRadiusM = 0.33f;

        public static VehicleSimConfig Build(CarDef def, Tuning tuning, float fullWheelRadiusM,
                                             float fullWheelbaseM, float fullTrackM,
                                             float worldScale, out VehicleSimPerformanceIndex.Metrics metrics)
        {
            tuning = tuning ?? new Tuning();
            float massFull = def != null ? Mathf.Max(300f, def.mass * tuning.MassMult) : DefaultMassKg;
            float radiusFull = fullWheelRadiusM > 0.05f ? fullWheelRadiusM : DefaultWheelRadiusM;
            float wbFull = fullWheelbaseM > 0.5f ? fullWheelbaseM : 2.65f;
            float trFull = fullTrackM > 0.5f ? fullTrackM : 1.56f;

            var cfg = new VehicleSimConfig();
            cfg.massKg = massFull;
            cfg.wheelbaseM = wbFull;
            cfg.trackWidthM = trFull;
            cfg.wheelRadiusM = radiusFull;
            cfg.maxTravelM = 0.25f * Mathf.Clamp(massFull / DefaultMassKg, 0.8f, 1.25f);
            cfg.springStiffness = 40000f * (massFull / DefaultMassKg);
            float cornerMass = massFull * 0.25f;
            float cCrit = 2f * Mathf.Sqrt(cfg.springStiffness * cornerMass);
            cfg.bumpDamper = 0.40f * cCrit;
            cfg.reboundDamper = 0.60f * cCrit;
            cfg.bumpStopStiffness = 60000f * (massFull / DefaultMassKg);

            // Geometry: root origin sits on the ground, so mounts sit at the
            // rest wheel-centre height plus remaining suspension travel.
            float staticComp = cornerMass * Mathf.Abs(Physics.gravity.y) / cfg.springStiffness;
            cfg.mountHeightLocal = radiusFull + Mathf.Max(0f, cfg.maxTravelM - staticComp);
            cfg.centerOfMassLocal = new Vector3(0f, 0.30f, 0.04f * (wbFull / 2.65f));
            cfg.inertiaTensor = new Vector3(massFull * 1.45f, massFull * 1.75f, massFull * 0.45f);

            string drv = def != null && def.drive != null ? def.drive.Trim().ToLowerInvariant() : "r";
            cfg.driveLayout = drv.StartsWith("f") ? DriveLayout.FWD : drv.StartsWith("a") ? DriveLayout.AWD : DriveLayout.RWD;
            cfg.frontWeightBias = cfg.driveLayout == DriveLayout.FWD ? 0.58f : cfg.driveLayout == DriveLayout.AWD ? 0.53f : 0.50f;

            string profile = def != null && def.profile != null ? def.profile.ToLowerInvariant() : "road";
            float massScale = massFull / DefaultMassKg;
            cfg.antiRollFront = 12000f * massScale * (cfg.driveLayout == DriveLayout.FWD ? 0.85f : 1f);
            cfg.antiRollRear = 8000f * massScale * (cfg.driveLayout == DriveLayout.FWD ? 1.55f : profile == "drift" ? 0.82f : 1f);

            cfg.maxSteerLowDeg = profile == "drift" ? 36f : profile == "rally" ? 38f : profile == "muscle" ? 28f : profile == "everyday" ? 32f : 34f;
            cfg.maxSteerHighDeg = 5.5f;
            cfg.steerSpeedRefMs = 35f;
            cfg.steerRateDegPerSec = 260f;
            cfg.ackermann = 0.45f;

            // Engine and gearbox.
            cfg.idleRpm = def != null && def.idleRpm > 0 ? def.idleRpm : 900f;
            cfg.redlineRpm = def != null && def.redlineRpm > 0 ? def.redlineRpm : 6500f;
            cfg.peakTorqueRpm = def != null && def.peakTorqueRpm > cfg.idleRpm ? def.peakTorqueRpm : cfg.redlineRpm * 0.68f;
            cfg.peakPowerRpm = def != null && def.peakPowerRpm > cfg.peakTorqueRpm ? def.peakPowerRpm : cfg.redlineRpm * 0.86f;
            if (cfg.peakPowerRpm <= cfg.peakTorqueRpm + 100f) cfg.peakPowerRpm = cfg.peakTorqueRpm + 100f;
            if (cfg.peakPowerRpm > cfg.redlineRpm - 100f) cfg.peakPowerRpm = Mathf.Max(cfg.peakTorqueRpm + 100f, cfg.redlineRpm - 100f);

            float stockFinal = def != null && def.finalDrive > 0f ? def.finalDrive
                : cfg.driveLayout == DriveLayout.FWD ? 4.1f : cfg.driveLayout == DriveLayout.AWD ? 3.7f : 3.9f;
            cfg.finalDrive = stockFinal * Mathf.Clamp(tuning.FinalDriveMult, 0.6f, 1.5f);
            cfg.gearRatios = def != null && def.gearRatios != null && def.gearRatios.Length >= 2
                ? (float[])def.gearRatios.Clone()
                : DeriveGearRatios(def != null ? def.topSpeed : 62f, radiusFull, stockFinal, cfg.redlineRpm);
            // Forza-style gear tune: each gear ratio can be moved on its own.
            for (int i = 0; i < cfg.gearRatios.Length; i++)
                cfg.gearRatios[i] = Mathf.Clamp(cfg.gearRatios[i] * tuning.GearMult(i), 0.30f, 6f);
            cfg.reverseRatio = -Mathf.Max(2.6f, cfg.gearRatios[0] * 0.92f);
            cfg.autoShift = true;
            cfg.shiftTimeSec = 0.20f;
            cfg.shiftCooldownSec = 0.55f;
            cfg.drivetrainEfficiency = 0.90f;

            float peakTorque = def != null && def.engineTorque > 0f
                ? def.engineTorque
                : Mathf.Clamp((def != null ? def.accel : 9f) * massFull * radiusFull / Mathf.Max(1f, cfg.gearRatios[0] * stockFinal) * 1.05f, 120f, 750f);
            cfg.peakTorqueNm = peakTorque * tuning.AccelMult;
            cfg.engineInertia = Mathf.Clamp(0.22f + 0.08f * (peakTorque / 350f), 0.18f, 0.60f);
            cfg.engineBrakeTorqueNm = peakTorque * 0.24f;
            cfg.clutchMaxTorque = cfg.peakTorqueNm * 1.75f;
            cfg.clutchStiffness = 22f * Mathf.Clamp(cfg.peakTorqueNm / 350f, 0.5f, 2f);
            cfg.clutchLaunchRpm = Mathf.Lerp(cfg.idleRpm, cfg.peakTorqueRpm, 0.55f);

            cfg.rearDiffType = cfg.driveLayout == DriveLayout.FWD ? DiffType.Open
                : profile == "everyday" ? DiffType.Open : DiffType.Lsd;
            cfg.frontDiffType = cfg.driveLayout == DriveLayout.AWD ? DiffType.Lsd : DiffType.Open;
            cfg.awdFrontSplit = 0.40f;
            cfg.lsdPreloadNm = massFull * 0.03f;
            cfg.lsdPowerLock = profile == "drift" ? 0.65f : 0.45f;
            cfg.lsdCoastLock = 0.20f;
            cfg.lsdMaxBias = profile == "drift" ? 0.45f : 0.35f;

            // Tires, brakes, aero.
            cfg.mu0 = Mathf.Clamp(1.05f * (def != null ? def.grip : 1.05f) * tuning.GripMult, 0.65f, 1.55f);
            cfg.surfaceGrip = 1f;
            cfg.loadSensitivity = 0.08f;
            cfg.kappaPeak = Mathf.Clamp(def != null && def.peakSlip > 0.05f ? def.peakSlip : 0.12f, 0.08f, 0.24f);
            cfg.alphaPeakRad = profile == "drift" ? 0.16f : 0.14f;
            cfg.wheelInertia = 1.5f * Mathf.Clamp(massFull / DefaultMassKg, 0.7f, 1.3f);
            cfg.vMinMs = 2.5f;
            cfg.sigmaKappaM = 0.22f;
            cfg.sigmaAlphaM = 0.55f;
            cfg.lowSpeedBlendMs = 3.0f;
            cfg.rollingResistanceCoeff = 0.012f;

            float brakeDecel = def != null ? Mathf.Max(7f, def.brake * 0.55f) : 14f;
            cfg.maxBrakeTorqueNm = massFull * radiusFull * brakeDecel;
            cfg.brakeBias = 0.65f;
            cfg.handbrakeTorqueNm = massFull * radiusFull * 5.0f;
            cfg.absSlipThreshold = 0.13f;
            cfg.absReleaseRate = 12f;
            cfg.absRecoverRate = 6.5f;
            cfg.absMinPressure = 0.15f;
            cfg.absMinSpeedMs = 3f;

            cfg.airDensity = 1.225f;
            cfg.frontalAreaM2 = 2.20f * Mathf.Pow(Mathf.Max(0.5f, massFull / DefaultMassKg), 2f / 3f);
            float aeroDrag = def != null && def.aeroDrag > 0f ? def.aeroDrag : 0.00032f;
            cfg.dragCoeff = Mathf.Clamp(aeroDrag * massFull / (0.5f * cfg.airDensity * cfg.frontalAreaM2), 0.16f, 0.95f);
            cfg.liftCoeff = Mathf.Clamp(def != null ? def.downforce : 0.2f, 0f, 1.2f);
            cfg.aeroFrontBalance = cfg.driveLayout == DriveLayout.FWD ? 0.52f : 0.45f;

            // Assists: ESC understeer gradient from the catalogue when present.
            cfg.escUndersteerGradient = Mathf.Clamp(def != null ? def.understeerK : 0.0015f, 0.0003f, 0.006f);
            cfg.escYawTolerance = 0.06f;
            cfg.escYawGain = 0.70f;
            cfg.escMaxBrakeTorqueNm = massFull * radiusFull * 4.0f;
            cfg.escBrakeRateNmPerSec = massFull * radiusFull * 14f;
            cfg.escMinSpeedMs = 5f;
            cfg.tcsSlipThreshold = 0.16f;
            cfg.tcsGain = 0.9f;
            cfg.tcsMinThrottle = 0.20f;
            cfg.tcsRecoverRate = 4f;

            // Section 12 metrics at full size.
            float peakPowerW = 0f;
            for (float rpm = cfg.idleRpm; rpm < cfg.redlineRpm; rpm += 50f)
            {
                float t = VehicleSimDrivetrain.EvaluateTorqueCurve(rpm, cfg);
                float w = t * rpm * (2f * Mathf.PI / 60f);
                if (w > peakPowerW) peakPowerW = w;
            }
            float topKmh = (def != null ? def.topSpeed : 62f) * 3.6f * tuning.TopSpeedMult;
            float zero100 = Mathf.Clamp((100f / 3.6f) / Mathf.Max(1.5f, (def != null ? def.accel : 8f) * 0.55f), 2.5f, 18f);
            metrics = new VehicleSimPerformanceIndex.Metrics
            {
                powerHp = peakPowerW / 745.7f,
                massKg = massFull,
                topSpeedKmh = topKmh,
                lateralG = cfg.mu0 * 0.90f,
                zeroTo100Sec = zero100,
                brakeG = brakeDecel / Mathf.Abs(Physics.gravity.y),
            };

            if (worldScale > 0.001f && Mathf.Abs(worldScale - 1f) > 1e-4f)
                cfg.ScaleForWorld(worldScale);
            return cfg;
        }

        static float[] DeriveGearRatios(float topSpeedMs, float wheelRadiusM, float stockFinal, float redlineRpm)
        {
            float[] topFrac = { 0.32f, 0.48f, 0.64f, 0.78f, 0.90f, 1.0f };
            var ratios = new float[6];
            for (int i = 0; i < 6; i++)
            {
                float vTop = Mathf.Max(topSpeedMs * topFrac[i], 1f);
                float wheelRpm = vTop / (2f * Mathf.PI * wheelRadiusM) * 60f;
                ratios[i] = Mathf.Max(0.3f, redlineRpm / Mathf.Max(wheelRpm * stockFinal, 1f));
            }
            return ratios;
        }

        /// <summary>Full legacy-compatible config for scenes that do not call ApplyDef.</summary>
        public static VehicleSimConfig BuildDefault(float worldScale, float scaledWheelRadiusM, out VehicleSimPerformanceIndex.Metrics metrics)
        {
            float L = Mathf.Max(0.05f, worldScale);
            float fullR = scaledWheelRadiusM > 0.01f ? scaledWheelRadiusM / L : DefaultWheelRadiusM;
            return Build(null, new Tuning(), fullR, 2.65f, 1.56f, worldScale, out metrics);
        }
    }
}
