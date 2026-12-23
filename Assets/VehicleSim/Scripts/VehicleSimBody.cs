using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 0 &amp; 1 coordinator on the chassis Rigidbody (no WheelCollider).
    /// Runs physics at dt = 1/240 and orchestrates subsystems in the strict
    /// Section 1 per-tick order. Set autoStep=false when an owner (the game's
    /// VehicleController) needs to feed input and run the tick itself.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class VehicleSimBody : MonoBehaviour
    {
        public VehicleSimConfig config = new VehicleSimConfig();
        public bool enforceFixedTimestep = true;
        public bool autoStep = true;

        public Rigidbody Rb { get; private set; }
        public VehicleSimInput InputSubsystem { get; private set; }
        public VehicleSimAssists AssistsSubsystem { get; private set; }
        public VehicleSimSteering SteeringSubsystem { get; private set; }
        public VehicleSimSuspension SuspensionSubsystem { get; private set; }
        public VehicleSimDrivetrain DrivetrainSubsystem { get; private set; }
        public VehicleSimTires TiresSubsystem { get; private set; }
        public VehicleSimBrakes BrakesSubsystem { get; private set; }
        public VehicleSimAero AeroSubsystem { get; private set; }
        public VehicleSimRewind RewindSubsystem { get; private set; }

        public WheelSimState[] Wheels => _wheels;
        public VehicleInputCommand LastInput { get; private set; }
        public VehicleInputCommand LastAssistedInput { get; private set; }
        public float TotalNormalLoadN { get; private set; }

        readonly WheelSimState[] _wheels = new WheelSimState[WheelIndex.Count];

        void Awake()
        {
            Initialize();
        }

        /// <summary>Ensures required subsystems exist and applies the 240 Hz tick.</summary>
        public void Initialize()
        {
            Rb = GetComponent<Rigidbody>();
            InputSubsystem = GetComponent<VehicleSimInput>() ?? gameObject.AddComponent<VehicleSimInput>();
            AssistsSubsystem = GetComponent<VehicleSimAssists>() ?? gameObject.AddComponent<VehicleSimAssists>();
            SteeringSubsystem = GetComponent<VehicleSimSteering>() ?? gameObject.AddComponent<VehicleSimSteering>();
            SuspensionSubsystem = GetComponent<VehicleSimSuspension>() ?? gameObject.AddComponent<VehicleSimSuspension>();
            DrivetrainSubsystem = GetComponent<VehicleSimDrivetrain>() ?? gameObject.AddComponent<VehicleSimDrivetrain>();
            TiresSubsystem = GetComponent<VehicleSimTires>() ?? gameObject.AddComponent<VehicleSimTires>();
            BrakesSubsystem = GetComponent<VehicleSimBrakes>() ?? gameObject.AddComponent<VehicleSimBrakes>();
            AeroSubsystem = GetComponent<VehicleSimAero>() ?? gameObject.AddComponent<VehicleSimAero>();
            RewindSubsystem = GetComponent<VehicleSimRewind>() ?? gameObject.AddComponent<VehicleSimRewind>();

            if (enforceFixedTimestep)
                Time.fixedDeltaTime = Mathf.Clamp(config.physicsDt, 1f / 480f, 1f / 60f);

            ConfigureRigidbody();
            ResetWheelStates();
        }

        /// <summary>Applies a fully built config and resets all subsystem state.</summary>
        public void Configure(VehicleSimConfig newConfig)
        {
            if (newConfig != null) config = newConfig;
            Initialize();
            ConfigureRigidbody();
            ResetWheelStates();
        }

        public void ConfigureRigidbody()
        {
            if (Rb == null) Rb = GetComponent<Rigidbody>();
            Rb.mass = Mathf.Max(0.1f, config.massKg);
            Rb.automaticCenterOfMass = false;
            Rb.automaticInertiaTensor = false;
            Rb.centerOfMass = config.centerOfMassLocal;
            Rb.inertiaTensor = new Vector3(
                Mathf.Max(0.001f, config.inertiaTensor.x),
                Mathf.Max(0.001f, config.inertiaTensor.y),
                Mathf.Max(0.001f, config.inertiaTensor.z));
            Rb.inertiaTensorRotation = Quaternion.identity;
            Rb.solverIterations = Mathf.Max(1, config.solverIterations);
            Rb.solverVelocityIterations = Mathf.Max(1, config.solverVelocityIterations);
            Rb.maxAngularVelocity = Mathf.Max(10f, 12f / Mathf.Max(0.05f, config.worldScale));
            Rb.interpolation = RigidbodyInterpolation.Interpolate;
            Rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            // Default is 10 m/s: an overlap with a road lip would eject the car
            // violently. 2 m/s resolves gently instead.
            Rb.maxDepenetrationVelocity = 2f;
        }

        public void ResetWheelStates()
        {
            float g = Mathf.Max(0.1f, Mathf.Abs(Physics.gravity.y));
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                bool front = i < 2;
                float bias = front ? config.frontWeightBias : 1f - config.frontWeightBias;
                float cornerMass = config.massKg * Mathf.Clamp01(bias) * 0.5f;
                _wheels[i] = new WheelSimState
                {
                    mountLocalPos = config.GetMountLocalPosition(i),
                    radius = config.wheelRadiusM,
                    absPressure = 1f,
                    hitNormal = transform.up,
                    staticLoadN = cornerMass * g,
                    surface = VehicleSimSurfaceType.DryAsphalt,
                    surfaceGrip = 1f,
                    kappaPeakMult = 1f,
                    alphaPeakMult = 1f,
                    rollingResistanceCoeff = config.rollingResistanceCoeff,
                    surfaceGripEffective = 1f,
                    kappaPeakEffective = config.kappaPeak,
                    alphaPeakEffective = config.alphaPeakRad,
                };
            }
            TotalNormalLoadN = 0f;
            if (AssistsSubsystem != null) AssistsSubsystem.ResetState();
            if (SteeringSubsystem != null) SteeringSubsystem.ResetState();
            if (DrivetrainSubsystem != null) DrivetrainSubsystem.ResetState(config);
            if (AeroSubsystem != null) AeroSubsystem.ResetState();
            if (RewindSubsystem != null) RewindSubsystem.Configure(config);
        }

        void FixedUpdate()
        {
            if (autoStep) StepPhysics(Time.fixedDeltaTime);
        }

        /// <summary>Executes one physics tick in the exact Section 1 order.</summary>
        public void StepPhysics(float dt)
        {
            if (Rb == null) Initialize();
            float safeDt = Mathf.Clamp(dt, 1f / 1000f, 1f / 30f);

            // 1. Read input -> throttle, brake, steer, handbrake, shift.
            VehicleInputCommand raw = InputSubsystem.ReadInput();
            LastInput = raw;

            // 2. Apply assist inputs (TCS throttle cut, ABS brake release, ESC wheel brakes).
            VehicleInputCommand assisted = AssistsSubsystem.ApplyAssistInputs(raw);
            LastAssistedInput = assisted;

            // 3. Update steering angles (speed-sensitive, rate-limited, Ackermann).
            float forwardSpeed = Vector3.Dot(Rb.linearVelocity, transform.forward);
            SteeringSubsystem.StepSteering(assisted.steer, forwardSpeed, safeDt, config, _wheels);

            // 4. For each wheel: raycast -> suspension compression and force -> load Fz.
            SuspensionSubsystem.StepSuspension(transform, Rb, safeDt, config, _wheels);

            // 5. Anti-roll bars adjust Fz, then normal forces act at the contacts.
            SuspensionSubsystem.StepAntiRollBars(config, _wheels);
            SuspensionSubsystem.ApplySuspensionForces(Rb, _wheels, config.maxForcePerWheelN);

            // 6. Drivetrain: engine, clutch, gearbox, differential -> drive torque per wheel.
            DrivetrainSubsystem.StepDrivetrain(assisted, safeDt, config, _wheels);

            // 7. For each wheel: tire forces from slip -> apply to body, integrate wheel omega.
            TiresSubsystem.StepTires(transform, Rb, assisted, safeDt, config, _wheels);
            VehicleSimDrivetrain.EnforceLockedDifferentials(config, _wheels);

            // 8. Brakes act on omega.
            BrakesSubsystem.StepBrakes(assisted, safeDt, config, AssistsSubsystem, _wheels);
            VehicleSimDrivetrain.EnforceLockedDifferentials(config, _wheels);

            // 9. Aero, rolling resistance, engine braking (engine braking is in Step 6).
            AeroSubsystem.StepAeroAndRollingResistance(transform, Rb, config, _wheels);

            // 10. Telemetry and assist measurements for next tick, then rewind record.
            AssistsSubsystem.StepAssistsTelemetry(assisted, safeDt, config, _wheels, Rb);
            float loadSum = 0f;
            for (int i = 0; i < WheelIndex.Count; i++)
                loadSum += _wheels[i].fz;
            TotalNormalLoadN = VehicleSimMath.SanitizeFinite(loadSum);

            SanitizeBodyState();
            if (RewindSubsystem != null) RewindSubsystem.Record(this, safeDt);
        }

        /// <summary>Section 14: clamp every body/wheel state to finite values each tick.</summary>
        public void SanitizeBodyState()
        {
            if (Rb != null)
            {
                if (!VehicleSimMath.IsFinite(Rb.linearVelocity)) Rb.linearVelocity = Vector3.zero;
                if (!VehicleSimMath.IsFinite(Rb.angularVelocity)) Rb.angularVelocity = Vector3.zero;
                if (!VehicleSimMath.IsFinite(Rb.position))
                    Rb.position = transform.position;
                if (!VehicleSimMath.IsFinite(Rb.rotation)) Rb.rotation = transform.rotation;
            }
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                _wheels[i].omega = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].omega), -450f, 450f);
                _wheels[i].fz = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].fz), 0f, config.maxForcePerWheelN);
                _wheels[i].fx = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].fx), -config.maxForcePerWheelN, config.maxForcePerWheelN);
                _wheels[i].fy = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].fy), -config.maxForcePerWheelN, config.maxForcePerWheelN);
                _wheels[i].compression = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].compression), 0f, Mathf.Max(0.01f, config.maxTravelM));
                _wheels[i].compressionVel = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].compressionVel), -100f, 100f);
                _wheels[i].kappaRaw = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].kappaRaw), -20f, 20f);
                _wheels[i].alphaRaw = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].alphaRaw), -1.6f, 1.6f);
                _wheels[i].kappaF = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].kappaF), -20f, 20f);
                _wheels[i].alphaF = Mathf.Clamp(VehicleSimMath.SanitizeFinite(_wheels[i].alphaF), -1.6f, 1.6f);
            }
        }

        /// <summary>Rewinds the whole vehicle state to secondsBack ago (Section 9).</summary>
        public bool TryRestoreRewind(float secondsBack)
        {
            return RewindSubsystem != null && RewindSubsystem.TryRestore(this, secondsBack);
        }

        public void ResetRewind()
        {
            if (RewindSubsystem != null) RewindSubsystem.Clear();
        }

        void OnDrawGizmosSelected()
        {
            if (config == null) return;
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                Vector3 mountLocal = Application.isPlaying ? _wheels[i].mountLocalPos : config.GetMountLocalPosition(i);
                Vector3 mountWorld = transform.TransformPoint(mountLocal);
                float comp = Application.isPlaying ? _wheels[i].compression : config.maxTravelM * 0.35f;
                float radius = Application.isPlaying ? _wheels[i].radius : config.wheelRadiusM;
                Vector3 wheelCenter = mountWorld - transform.up * (config.maxTravelM - comp);

                Gizmos.color = Color.yellow;
                Gizmos.DrawLine(mountWorld, mountWorld - transform.up * (config.maxTravelM + radius));

                Gizmos.color = Application.isPlaying && _wheels[i].grounded ? Color.green : Color.red;
                Gizmos.DrawWireSphere(wheelCenter, radius);

                if (Application.isPlaying && _wheels[i].grounded)
                {
                    Gizmos.color = Color.cyan;
                    Gizmos.DrawLine(_wheels[i].hitPoint, _wheels[i].hitPoint + _wheels[i].hitNormal * (_wheels[i].fz * 0.0001f));
                }
            }
        }
    }
}
