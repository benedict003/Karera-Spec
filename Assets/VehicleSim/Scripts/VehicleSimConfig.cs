using System;
using UnityEngine;

namespace VehicleSim
{
    /// <summary>Wheel indices matching Section 0: 0=FL, 1=FR, 2=RL, 3=RR.</summary>
    public static class WheelIndex
    {
        public const int FL = 0;
        public const int FR = 1;
        public const int RL = 2;
        public const int RR = 3;
        public const int Count = 4;

        public static readonly string[] Names = { "FL", "FR", "RL", "RR" };
    }

    /// <summary>Raw and assist-modified driver inputs for one physics tick.</summary>
    [Serializable]
    public struct VehicleInputCommand
    {
        [Range(0f, 1f)] public float throttle;
        [Range(0f, 1f)] public float brake;
        [Range(-1f, 1f)] public float steer;
        public bool handbrake;
        public int shift; // -1 = down, 0 = none, +1 = up
        // Raw driver throttle before TCS/ESC cuts. Auto-shift uses this so an
        // assist cut does not trigger an upshift/downshift hunt.
        public float driverThrottle;
    }

    /// <summary>Per-wheel simulation state (Sections 0, 2, 3, 4, 6, 8, 10).</summary>
    [Serializable]
    public struct WheelSimState
    {
        public Vector3 mountLocalPos;
        public float radius;

        // Suspension (Section 2)
        public bool hasSampled;
        public bool grounded;
        public float compression;     // x [m], clamped [0, L_max]
        public float prevCompression; // x_prev [m]
        public float compressionVel;  // xdot [m/s]
        public float overshoot;       // [m] beyond L_max
        public float fz;              // normal load [N] after ARB
        public float staticLoadN;     // Fz0 for load sensitivity
        public float hitDistance;     // [m]
        public Vector3 hitPoint;
        public Vector3 hitNormal;

        // Surface (Section 10)
        public bool surfaceInitialized;
        public VehicleSimSurfaceType surface;
        public float surfaceGrip;             // smoothed grip multiplier
        public float surfaceGripEffective;    // grip after rain / aquaplaning
        public float kappaPeakMult;
        public float alphaPeakMult;
        public float rollingResistanceCoeff;
        public float kappaPeakEffective;
        public float alphaPeakEffective;

        // Steering (Section 8)
        public float steerAngleRad;   // delta [rad]

        // Wheel dynamics & tires (Sections 3 & 4)
        public float omega;           // [rad/s]
        public float driveTorque;     // T_drive [N*m] from drivetrain
        public float kappaRaw;        // instantaneous slip ratio
        public float kappaF;          // relaxation-filtered slip ratio
        public float alphaRaw;        // instantaneous slip angle [rad]
        public float alphaF;          // relaxation-filtered slip angle [rad]
        public float vLong;           // [m/s] contact longitudinal velocity
        public float vLat;            // [m/s] contact lateral velocity
        public float fx;              // longitudinal force [N]
        public float fy;              // lateral force [N]
        public Vector3 wheelForward;  // ground-projected wheel forward
        public Vector3 wheelRight;    // ground-projected wheel right
        public float brakeTorque;     // T_brake [N*m] applied this tick
        public float absPressure;     // 0..1
    }

    public enum DriveLayout { RWD, FWD, AWD }
    public enum DiffType { Open, Lsd, Locked }

    /// <summary>
    /// SI-unit vehicle parameters. Defaults are the 1400 kg, 300 hp RWD
    /// validation baseline from Section 13. Call ScaleForWorld(L) once when a
    /// miniature world model needs dimensionally scaled values.
    /// </summary>
    [Serializable]
    public class VehicleSimConfig
    {
        [Header("Chassis (Section 0 & 13)")]
        public float massKg = 1400f;
        public float wheelbaseM = 2.65f;
        public float trackWidthM = 1.56f;
        public float wheelRadiusM = 0.33f;
        public Vector3 centerOfMassLocal = new Vector3(0f, -0.04f, 0f);
        public Vector3 inertiaTensor = new Vector3(2400f, 2700f, 650f);
        public float mountHeightLocal = 0f;
        [Tooltip("Static front axle load fraction. Used for Fz0 and per-wheel load split.")]
        [Range(0.3f, 0.7f)] public float frontWeightBias = 0.52f;

        [Header("Suspension (Section 2)")]
        public float springStiffness = 40000f; // k [N/m]
        public float bumpDamper = 3000f;       // c_bump [N*s/m]
        public float reboundDamper = 4500f;    // c_rebound [N*s/m]
        public float maxTravelM = 0.25f;       // L_max [m]
        public float bumpStopStiffness = 120000f; // k_bumpstop [N/m]

        [Header("Anti-Roll Bars (Section 2)")]
        public float antiRollFront = 12000f;   // k_arb front [N/m]
        public float antiRollRear = 8000f;     // k_arb rear [N/m]

        [Header("Steering (Section 8)")]
        public float maxSteerLowDeg = 35f;     // delta_low [deg]
        public float maxSteerHighDeg = 5f;     // delta_high [deg]
        public float steerSpeedRefMs = 35f;    // v_ref [m/s]
        public float steerRateDegPerSec = 180f;
        [Range(0f, 1f)] public float ackermann = 1f;

        [Header("Drivetrain - Engine & Clutch (Section 5.1-5.2)")]
        public float peakTorqueNm = 350f;      // ~300 hp (223.7 kW) @ 6600 RPM
        public float engineBrakeTorqueNm = 85f; // T_brake_engine at redline
        public float idleRpm = 900f;
        public float peakTorqueRpm = 5000f;
        public float peakPowerRpm = 6600f;
        public float redlineRpm = 7200f;
        public float engineInertia = 0.30f;    // I_e [kg*m^2]
        public float clutchStiffness = 22f;    // k_c [N*m/(rad/s)]
        public float clutchMaxTorque = 580f;   // T_cmax [N*m]
        public float clutchLaunchRpm = 3000f;  // smooth launch ramp end
        public float nitroTorqueMultiplier = 1f; // >1 while nitro is burning

        [Header("Drivetrain - Gearbox & Diff (Section 5.3-5.4)")]
        public DriveLayout driveLayout = DriveLayout.RWD;
        public bool autoShift = true;
        public float finalDrive = 3.70f;
        public float reverseRatio = -3.38f;
        public float[] gearRatios = { 3.62f, 2.19f, 1.54f, 1.19f, 0.97f, 0.84f };
        [Range(0.5f, 1f)] public float drivetrainEfficiency = 0.90f;
        public float shiftTimeSec = 0.20f;
        public float shiftCooldownSec = 0.50f;
        public DiffType rearDiffType = DiffType.Lsd;
        public DiffType frontDiffType = DiffType.Open;
        [Range(0f, 1f)] public float awdFrontSplit = 0.35f;
        public float lsdPreloadNm = 40f;
        [Range(0f, 1f)] public float lsdPowerLock = 0.45f;
        [Range(0f, 1f)] public float lsdCoastLock = 0.25f;
        [Range(0f, 0.5f)] public float lsdMaxBias = 0.35f;
        public float centerLsdPowerLock = 0.35f;
        public float centerLsdMaxBias = 0.25f;

        [Header("Tires & Wheel Rotation (Section 3 & 4)")]
        public float wheelInertia = 1.5f;      // I_w [kg*m^2]
        public float mu0 = 1.14f;              // base peak tire friction on asphalt
        public float surfaceGrip = 1.0f;       // global multiplier (tuning)
        public float loadSensitivity = 0.08f;  // grip drop with Fz / Fz0
        public float kappaPeak = 0.12f;        // peak slip ratio
        public float alphaPeakRad = 0.14f;     // peak slip angle (~8 deg)
        public float pacejkaB = 1.8f;
        public float pacejkaC = 1.5f;
        public float pacejkaE = 0.3f;
        public float vMinMs = 2.5f;            // slip denominator floor [m/s]
        public float sigmaKappaM = 0.22f;      // longitudinal relaxation length [m]
        public float sigmaAlphaM = 0.55f;      // lateral relaxation length [m]
        public float lowSpeedBlendMs = 3.0f;   // low-speed static blend threshold [m/s]
        public float rollingResistanceCoeff = 0.012f; // dry asphalt C_rr fallback

        [Header("Brakes & ABS (Section 4 & 6)")]
        public float maxBrakeTorqueNm = 7200f;  // total vehicle brake capacity
        [Range(0.3f, 0.85f)] public float brakeBias = 0.65f; // front fraction
        public float handbrakeTorqueNm = 2400f; // T_hb per rear wheel
        public float absSlipThreshold = 0.13f;  // triggers when kappa < -absSlipThreshold
        public float absReleaseRate = 12.0f;    // pressure drop rate (1/s) -> ~13-15 Hz
        public float absRecoverRate = 6.5f;     // pressure recovery rate (1/s)
        [Range(0f, 0.5f)] public float absMinPressure = 0.15f;
        public float absMinSpeedMs = 3.0f;      // release ABS below ~3 m/s to come to full stop

        [Header("Aerodynamics (Section 7)")]
        public float airDensity = 1.225f;       // rho [kg/m^3]
        public float dragCoeff = 0.32f;         // Cd
        public float liftCoeff = 0.30f;         // Cl (downforce)
        public float frontalAreaM2 = 2.20f;     // A [m^2]
        [Range(0f, 1f)] public float aeroFrontBalance = 0.45f; // front downforce fraction

        [Header("Surfaces & Weather (Section 10)")]
        [Range(0f, 1f)] public float wetness = 0f;       // 0 dry, 1 heavy rain
        public float waterDepthM = 0f;                   // standing water depth [m]
        public float aquaplaningCriticalSpeedMs = 22f;   // grip starts falling above this
        [Range(0f, 1f)] public float aquaplaningGripLoss = 0.75f;
        public float aquaplaningDepthRefM = 0.01f;
        public float surfaceBlendTimeSec = 0.1f;

        [Header("Assists (Section 9)")]
        public float tcsSlipThreshold = 0.16f;
        public float tcsGain = 0.9f;
        [Range(0f, 1f)] public float tcsMinThrottle = 0.20f;
        public float tcsRecoverRate = 4.0f;
        public float escYawTolerance = 0.06f;
        public float escYawGain = 0.70f;
        public float escMaxBrakeTorqueNm = 1800f;
        public float escBrakeRateNmPerSec = 6000f;
        [Range(0f, 1f)] public float escThrottleCut = 0.5f;
        public float escUndersteerGradient = 0.0018f;
        public float escMinSpeedMs = 5f;

        [Header("Rewind (Section 9)")]
        public float rewindIntervalSec = 0.1f;
        public float rewindDurationSec = 15f;

        [Header("Simulation (Section 0 & 14)")]
        public float physicsDt = 1f / 240f;
        public int solverIterations = 12;
        public int solverVelocityIterations = 4;
        public float maxForcePerWheelN = 100000f;

        public Vector3 GetMountLocalPosition(int wheelIndex)
        {
            float halfTrack = trackWidthM * 0.5f;
            float halfWb = wheelbaseM * 0.5f;
            switch (wheelIndex)
            {
                case WheelIndex.FL: return new Vector3(-halfTrack, mountHeightLocal, halfWb);
                case WheelIndex.FR: return new Vector3(halfTrack, mountHeightLocal, halfWb);
                case WheelIndex.RL: return new Vector3(-halfTrack, mountHeightLocal, -halfWb);
                case WheelIndex.RR: return new Vector3(halfTrack, mountHeightLocal, -halfWb);
                default: return Vector3.zero;
            }
        }

        /// <summary>
        /// Scales this full-size configuration to a miniature world model.
        /// Lengths x L, mass x L^3, time x L (world speed x L), spring x L^2,
        /// engine torque x L^4, wheel/engine inertia x L^4 (keeps launch and
        /// wheel-slip dynamics at the 240 Hz tick the same as the full-size
        /// validation model), brake torque x L^5 (braking distance follows L),
        /// frontal area x L (top speed and downforce/load ratio follow L).
        /// Call once after building the config.
        /// </summary>
        public void ScaleForWorld(float scale)
        {
            float L = Mathf.Max(0.05f, scale);
            if (Mathf.Abs(L - 1f) < 1e-5f) { worldScale = 1f; return; }

            float L2 = L * L;
            float L3 = L2 * L;
            float L4 = L2 * L2;
            float L5 = L4 * L;

            massKg *= L3;
            wheelbaseM *= L;
            trackWidthM *= L;
            wheelRadiusM *= L;
            mountHeightLocal *= L;
            centerOfMassLocal *= L;
            inertiaTensor *= L5;

            maxTravelM *= L;
            springStiffness *= L2;
            // Keep the spec's 0.40 / 0.60 damping ratios at any world scale.
            float cornerMass = Mathf.Max(0.01f, massKg * 0.25f);
            float cCrit = 2f * Mathf.Sqrt(Mathf.Max(1f, springStiffness) * cornerMass);
            bumpDamper = cCrit * 0.40f;
            reboundDamper = cCrit * 0.60f;
            bumpStopStiffness *= L2;
            antiRollFront *= L2;
            antiRollRear *= L2;

            steerSpeedRefMs *= L;

            peakTorqueNm *= L4;
            engineBrakeTorqueNm *= L4;
            engineInertia *= L4;
            // k_c/I_e must keep the same numerical stiffness at every scale
            // (the 240 Hz tick does not scale), so k_c follows the inertia L^4.
            clutchStiffness *= L4;
            clutchMaxTorque *= L4;
            lsdPreloadNm *= L4;

            wheelInertia *= L4;
            vMinMs *= L;
            sigmaKappaM *= L;
            sigmaAlphaM *= L;
            lowSpeedBlendMs *= L;

            maxBrakeTorqueNm *= L5;
            // Handbrake must exceed rear tire reaction torque (which scales
            // L^4) to actually lock the rear wheels and initiate a slide.
            handbrakeTorqueNm *= L4;
            absMinSpeedMs *= L;

            frontalAreaM2 *= L;
            maxForcePerWheelN *= L3;

            aquaplaningCriticalSpeedMs *= L;
            waterDepthM *= L;
            aquaplaningDepthRefM *= L;
            escMaxBrakeTorqueNm *= L5;
            escBrakeRateNmPerSec *= L5;
            escMinSpeedMs *= L;

            worldScale = L;
        }

        [NonSerialized] public float worldScale = 1f;
    }

    public static class VehicleSimMath
    {
        public static float SanitizeFinite(float v, float fallback = 0f)
        {
            return float.IsNaN(v) || float.IsInfinity(v) ? fallback : v;
        }

        public static Vector3 SanitizeFinite(Vector3 v)
        {
            if (float.IsNaN(v.x) || float.IsInfinity(v.x) ||
                float.IsNaN(v.y) || float.IsInfinity(v.y) ||
                float.IsNaN(v.z) || float.IsInfinity(v.z))
                return Vector3.zero;
            return v;
        }

        public static bool IsFinite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsInfinity(v.x) ||
                     float.IsNaN(v.y) || float.IsInfinity(v.y) ||
                     float.IsNaN(v.z) || float.IsInfinity(v.z));
        }

        public static bool IsFinite(Quaternion q)
        {
            return !(float.IsNaN(q.x) || float.IsInfinity(q.x) ||
                     float.IsNaN(q.y) || float.IsInfinity(q.y) ||
                     float.IsNaN(q.z) || float.IsInfinity(q.z) ||
                     float.IsNaN(q.w) || float.IsInfinity(q.w));
        }
    }
}
