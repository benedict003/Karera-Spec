using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Karera Spec vehicle physics on Unity WheelColliders — the Unity-native
    /// twin of the web game's 4-wheel model (shared/src/freeDrive.ts):
    /// spring-damper suspension per wheel, Unity friction curves
    /// (extremum -> asymptote), motor/brake torque per wheel, per-wheel
    /// ABS/TCS modulation, split front/rear brake pedals
    /// (S = front, Space = rear, H = handbrake), aero drag + downforce,
    /// nitro charges, and assists (B ABS, C TCS, V stability).
    ///
    /// Wheel order everywhere: 0 = FL, 1 = FR, 2 = RL, 3 = RR.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class VehicleController : MonoBehaviour
    {
        [Header("Wheels (FL, FR, RL, RR)")]
        public WheelCollider[] wheels;
        public Transform[] steerPivots;
        public Transform[] spinPivots;
        public Transform[] wheelMeshes;
        public float wheelRadiusM = 0.32f;

        [Header("Car profile (applied from CarDef via ApplyDef)")]
        public float massKg = 900f;
        public float maxSteerLowSpeedDeg = 32f;
        public float maxSteerHighSpeedDeg = 4f;
        public float engineTorqueNm = 260f;
        public float finalDrive = 3.9f;
        public float[] gearRatios = { 3.4f, 2.2f, 1.65f, 1.3f, 1.05f, 0.9f };
        public float brakeDecel = 25f;
        public Drivetrain drive = Drivetrain.Rear;
        public float peakSlipRad = 0.16f;
        public float cornerStiffness = 1.05f;

        public enum Drivetrain { Front, Rear, All }

        // Telemetry for HUD / engine audio.
        public float SpeedKmh => rb != null ? rb.linearVelocity.magnitude * 3.6f : 0f;
        public float SpeedMs => rb != null ? rb.linearVelocity.magnitude : 0f;
        public int GearIndex => gear;
        public float Rpm01 => _rpm01;
        public float ThrottleInput => _throttle;
        public int NitroChargesLeft => _nitroCharges;
        public bool NitroActive => _nitroTime > 0f;
        public bool ControlsEnabled = true;
        public bool AbsOn => absOn;
        public bool TcsOn => tcsOn;
        public bool StabilityOn => stabilityOn;
        public bool ManualGears => manualGears;
        public bool IsReversing => _reversing;

        Rigidbody rb;
        int gear = 1;
        bool manualGears;
        bool absOn = true;
        bool tcsOn = true;
        bool stabilityOn = true;
        float steerVisSmooth;
        float _rpm01, _throttle;
        float _grip = 1f, _aeroDrag, _downforce, _topSpeedLimit = 61f, _nitroBoostSpeed;
        int _redlineRpm = 6500, _maxNitroCharges = 3, _nitroCharges = 3;
        float _nitroTime;
        bool _configured;
        bool _reversing;
        readonly float[] _spinDeg = new float[4];
        readonly float[] _baseSideExtremum = { 1f, 1f, 1f, 1f };

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            rb.interpolation = RigidbodyInterpolation.Interpolate; // smooth transforms between physics steps (no judder)
            rb.mass = massKg;
            rb.inertiaTensor = new Vector3(massKg * 1.7f, massKg * 1.05f, massKg * 1.7f);
            rb.centerOfMass = new Vector3(0f, -0.15f, 0f);
            if (wheels != null && wheels.Length == 4) ConfigureWheels();
        }

        void Start()
        {
            if (!_configured && wheels != null && wheels.Length == 4) ConfigureWheels();
        }

        /// <summary>Applies a catalogue car + tuning. Call before ConfigureWheels (factory does both).</summary>
        public void ApplyDef(CarDef def, Tuning tuning)
        {
            if (def == null) return;
            tuning = tuning ?? new Tuning();
            massKg = def.mass * tuning.MassMult;
            brakeDecel = def.brake;
            peakSlipRad = def.peakSlip;
            _grip = Mathf.Max(0.5f, def.grip * tuning.GripMult);
            cornerStiffness = def.cornerStiffness;
            _redlineRpm = def.redlineRpm > 0 ? def.redlineRpm : 6500;
            drive = def.drive == "f" ? Drivetrain.Front : def.drive == "a" ? Drivetrain.All : Drivetrain.Rear;
            _aeroDrag = def.aeroDrag;
            _downforce = def.downforce;
            _topSpeedLimit = def.topSpeed * tuning.TopSpeedMult;
            _nitroBoostSpeed = def.nitroBoost;
            _maxNitroCharges = Mathf.Max(0, def.nitroCharges);
            _nitroCharges = _maxNitroCharges;
            // Torque that reproduces the web car's launch acceleration in 1st gear.
            // (Kept near the traction cap below — excess torque just lights up the rear tyres.)
            engineTorqueNm = Mathf.Clamp(def.accel * tuning.AccelMult * massKg * wheelRadiusM
                / (gearRatios[0] * finalDrive) * 1.05f, 120f, 750f);
            if (rb != null)
            {
                rb.mass = massKg;
                rb.inertiaTensor = new Vector3(massKg * 1.7f, massKg * 1.05f, massKg * 1.7f);
            }
        }

        public void ResetRaceState()
        {
            gear = 1;
            _nitroCharges = _maxNitroCharges;
            _nitroTime = 0f;
            _reversing = false;
            _rpm01 = 0f;
            steerVisSmooth = 0f;
            for (int i = 0; i < _spinDeg.Length; i++) _spinDeg[i] = 0f;
        }

        public void ConfigureWheels()
        {
            if (wheels == null || wheels.Length != 4) return;
            float cornerMass = massKg / 4f;
            float springK = cornerMass * 9.81f / 0.09f;
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                wc.radius = wheelRadiusM;
                wc.suspensionDistance = 0.45f;
                wc.forceAppPointDistance = 0f;
                wc.wheelDampingRate = 0.25f;
                wc.suspensionSpring = new JointSpring { spring = springK, damper = 5200f, targetPosition = 0.5f };
                wc.forwardFriction = new WheelFrictionCurve
                {
                    extremumSlip = 0.15f, extremumValue = _grip,
                    asymptoteSlip = 0.5f, asymptoteValue = 0.72f * _grip, stiffness = 1.0f,
                };
                // Per-axle balance: plant the driven axle laterally so throttle-on
                // cornering rotates predictably instead of snapping the tail out.
                float sideMult = i >= 2
                    ? (drive == Drivetrain.Rear ? 1.10f : drive == Drivetrain.Front ? 0.94f : 1.0f)
                    : (drive == Drivetrain.Front ? 1.08f : drive == Drivetrain.Rear ? 0.96f : 1.0f);
                float sideExtremum = cornerStiffness * _grip * sideMult;
                _baseSideExtremum[i] = sideExtremum;
                wc.sidewaysFriction = new WheelFrictionCurve
                {
                    extremumSlip = peakSlipRad, extremumValue = sideExtremum,
                    asymptoteSlip = peakSlipRad + 0.45f, asymptoteValue = 0.62f * sideExtremum, stiffness = 1.0f,
                };
            }
            _configured = true;
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.T)) { manualGears = !manualGears; Debug.Log(manualGears ? "Manual gears (E/Q)" : "Automatic gears"); }
            if (Input.GetKeyDown(KeyCode.B)) { absOn = !absOn; Debug.Log(absOn ? "ABS on" : "ABS off"); }
            if (Input.GetKeyDown(KeyCode.C)) { tcsOn = !tcsOn; Debug.Log(tcsOn ? "TCS on" : "TCS off"); }
            if (Input.GetKeyDown(KeyCode.V)) { stabilityOn = !stabilityOn; Debug.Log(stabilityOn ? "Stability on" : "Stability off"); }
            if (manualGears)
            {
                if (Input.GetKeyDown(KeyCode.E) && gear < 6) gear++;
                if (Input.GetKeyDown(KeyCode.Q) && gear > 1) gear--;
            }
        }

        void ZeroControls()
        {
            if (wheels == null) return;
            foreach (var wc in wheels)
            {
                if (wc == null) continue;
                wc.motorTorque = 0f;
                wc.steerAngle = 0f;
                wc.brakeTorque = 1200f; // hold still while controls are off (grids / menus)
            }
            _throttle = 0f;
            _reversing = false;
        }

        void FixedUpdate()
        {
            if (rb == null || wheels == null || wheels.Length < 4) return;
            if (!ControlsEnabled) { ZeroControls(); return; }

            float throttle = Input.GetAxisRaw("Vertical") > 0 ? 1f : 0f;
            bool brakeInput = Input.GetKey(KeyCode.S) || Input.GetAxisRaw("Vertical") < 0;
            float frontPedal = brakeInput ? 1f : 0f;
            bool rearPedal = Input.GetKey(KeyCode.Space);
            bool handbrake = Input.GetKey(KeyCode.H);
            // Hold the brake pedal at a standstill (or while rolling backward slowly) to reverse.
            float localVz = transform.InverseTransformDirection(rb.linearVelocity).z;
            _reversing = brakeInput && !rearPedal && !handbrake && localVz < 3f && localVz > -9f;
            if (_reversing) { throttle = 0f; frontPedal = 0f; }
            float steerIn = Input.GetAxisRaw("Horizontal");
            bool nitroKey = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            // Nitro state.
            if (nitroKey && _nitroTime <= 0f && _nitroCharges > 0 && throttle > 0f)
            {
                _nitroCharges--;
                _nitroTime = 4f;
            }
            if (_nitroTime > 0f) _nitroTime -= Time.fixedDeltaTime;
            _throttle = throttle;

            float speed = rb.linearVelocity.magnitude;
            // Steering lock must fall off fast with speed: full lock at 20+ m/s
            // was demanding far more yaw than the tyres can deliver -> spin-outs.
            float lockDeg = Mathf.Max(maxSteerHighSpeedDeg, maxSteerLowSpeedDeg / (1f + speed * 0.14f));
            float steerAngle = steerIn * lockDeg;
            float steerSmooth = Mathf.Lerp(steerVisSmooth, steerAngle, 1f - Mathf.Exp(-10f * Time.fixedDeltaTime));
            steerVisSmooth = steerSmooth;
            SetSteer(wheels[0], steerSmooth * 1.12f);
            SetSteer(wheels[1], steerSmooth * 0.88f);
            SetSteer(wheels[2], 0f);
            SetSteer(wheels[3], 0f);

            // Downforce: lateral grip grows with speed^2 (capped).
            if (_downforce > 0.01f)
            {
                float df = Mathf.Clamp(1f + _downforce * (speed * speed) / 2500f, 1f, 1.8f);
                for (int i = 0; i < 4; i++)
                {
                    var wc = wheels[i];
                    if (wc == null) continue;
                    var curve = wc.sidewaysFriction;
                    curve.extremumValue = _baseSideExtremum[i] * df;
                    curve.asymptoteValue = 0.62f * curve.extremumValue;
                    wc.sidewaysFriction = curve;
                }
            }

            // Slide angle (beta) for stability assist + ESC throttle cut, computed before torque below.
            float betaFactor = 0f;
            if (stabilityOn && !handbrake)
            {
                Vector3 localVelEarly = transform.InverseTransformDirection(rb.linearVelocity);
                float betaEarly = Mathf.Atan2(localVelEarly.x, Mathf.Max(Mathf.Abs(localVelEarly.z), 1f));
                betaFactor = Mathf.Clamp01((Mathf.Abs(betaEarly) - 0.12f) / 0.35f);
            }

            // Gearbox: auto shifts by revs derived from average driven-wheel rpm.
            float avgRpm = 0f; int driven = 0;
            for (int i = 0; i < 4; i++)
            {
                if (!IsDriven(i) || wheels[i] == null) continue;
                avgRpm += Mathf.Abs(wheels[i].rpm);
                driven++;
            }
            avgRpm = driven > 0 ? avgRpm / driven : 0f;
            // avgRpm is WHEEL rpm; engine rpm = wheel rpm x gear ratio x final drive.
            float engineRpm = avgRpm * gearRatios[gear - 1] * finalDrive;
            float rpm01 = Mathf.Clamp01(engineRpm / Mathf.Max(_redlineRpm, 1));
            _rpm01 = rpm01;
            if (!manualGears)
            {
                if (rpm01 > 0.88f && gear < 6) gear++;
                else if (rpm01 < 0.35f && gear > 1 && speed > 2f) gear--;
            }
            float torqueCurve = 0.35f + 0.65f * Mathf.Sin(Mathf.PI * Mathf.Pow(Mathf.Clamp01(rpm01), 0.8f));
            if ((manualGears && rpm01 > 0.97f) || (_rpm01 > 0.99f && gear >= 6)) torqueCurve = 0.12f; // rev limiter

            float speedLimit = _topSpeedLimit + (NitroActive ? _nitroBoostSpeed : 0f);
            if (speed > speedLimit * 1.03f) torqueCurve = 0f;

            float frontShare = drive == Drivetrain.Front ? 1f : drive == Drivetrain.All ? 0.55f : 0f;
            float rearShare = drive == Drivetrain.Rear ? 1f : drive == Drivetrain.All ? 0.45f : 0f;
            float totalWheelTorque = throttle * engineTorqueNm * torqueCurve
                * gearRatios[gear - 1] * finalDrive * (NitroActive ? 1.4f : 1f);
            if (_reversing) totalWheelTorque = -engineTorqueNm * finalDrive * 1.4f;
            else
            {
                // Longitudinal traction cap: never demand more drive force than the
                // driven axle can put down — excess just saturates the tyre in a
                // combined-slip slide and spins the car. Internal ESC throttle cut
                // when the car is already sliding counts on top of this.
                if (stabilityOn && !handbrake && betaFactor > 0.45f)
                    totalWheelTorque *= 1f - 0.65f * betaFactor;
                float drivenBias = drive == Drivetrain.Rear ? 0.62f : drive == Drivetrain.Front ? 0.55f : 0.95f;
                float gripForCap = _grip * Mathf.Clamp(1f + _downforce * (speed * speed) / 2500f, 1f, 1.8f);
                float capTorque = gripForCap * massKg * 9.81f * drivenBias * wheelRadiusM;
                totalWheelTorque = Mathf.Min(totalWheelTorque, capTorque);
            }

            // Brake bias with per-axle traction caps. S = front axle (62% share),
            // Space = rear axle only (38% share) — previously rear-only demanded
            // 55% of a 25 m/s^2 demand (≈12 kN, ~3x rear tyre capacity), locking
            // the rears and spinning the car when held through a turn. Capping
            // each axle to its load x grip keeps the pedal near the limit instead
            // of saturating it (ABS still trims the remainder).
            float frontAxleMax = _grip * massKg * 9.81f * 0.58f;
            float rearAxleMax = _grip * massKg * 9.81f * 0.42f;
            float frontBrakeForce = Mathf.Min(brakeDecel * massKg * 0.62f * frontPedal, frontAxleMax);
            float rearBrakeForce = Mathf.Min(brakeDecel * massKg * 0.38f * (rearPedal ? 1f : frontPedal), rearAxleMax);

            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                bool isFront = i < 2;
                float share = isFront ? frontShare / 2f : rearShare / 2f;
                float driveT = totalWheelTorque * share;

                // Traction control: cut torque early, before the driven tyres saturate.
                if (tcsOn && driveT > 0 && wc.GetGroundHit(out var hit0) && hit0.forwardSlip > 0.18f)
                    driveT *= Mathf.Clamp01(1f - (hit0.forwardSlip - 0.18f) * 2.2f) * 0.7f + 0.3f;

                wc.motorTorque = driveT;

                float brakeForce = isFront ? frontBrakeForce : rearBrakeForce;
                float brakeT = brakeForce * wheelRadiusM * 0.5f;
                float handT = handbrake && !isFront ? 2200f * (massKg / 1200f) : 0f;
                if (handbrake && !isFront) brakeT = Mathf.Max(brakeT, handT);
                float pedalT = Mathf.Max(0f, brakeT - handT);
                // ESC: while sliding, trim rear brake torque to restore rear lateral grip
                // (the classic trail-braking spin guard). Handbrake is exempt — deliberate.
                if (!isFront && stabilityOn && !handbrake && betaFactor > 0f)
                    pedalT *= 1f - 0.55f * betaFactor;
                // ABS: release past the longitudinal slip peak (handbrake bypasses it, like a real lever).
                if (absOn && pedalT > 0 && wc.GetGroundHit(out var hit1) && hit1.forwardSlip < -0.22f)
                    pedalT *= 0.15f;
                wc.brakeTorque = pedalT + handT;
            }

            // Aero drag along velocity.
            if (_aeroDrag > 0f && speed > 0.5f)
            {
                Vector3 drag = -rb.linearVelocity.normalized * (_aeroDrag * speed * speed * massKg);
                rb.AddForce(drag, ForceMode.Force);
            }

            // Stability assist: early, strong yaw damping when sliding without drift intent.
            if (stabilityOn && !handbrake && betaFactor > 0f)
            {
                Vector3 damp = new Vector3(0f, -rb.angularVelocity.y * 3.2f * betaFactor, 0f);
                rb.AddTorque(damp * rb.inertiaTensor.y, ForceMode.Force);
            }
        }

        void LateUpdate()
        {
            if (wheels == null || wheels.Length < 4) return;
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                _spinDeg[i] += wc.rpm * 6f * Time.deltaTime;
                float steer = wc.steerAngle;
                if (steerPivots != null && spinPivots != null && i < steerPivots.Length && steerPivots[i] != null && spinPivots[i] != null)
                {
                    steerPivots[i].localRotation = Quaternion.Euler(0f, steer, 0f);
                    spinPivots[i].localRotation = Quaternion.Euler(_spinDeg[i], 0f, 0f);
                }
                else if (wheelMeshes != null && i < wheelMeshes.Length && wheelMeshes[i] != null)
                {
                    Transform mesh = wheelMeshes[i];
                    if (wc.GetGroundHit(out var hit)) mesh.position = hit.point + transform.up * wc.radius;
                    mesh.localRotation = Quaternion.Euler(_spinDeg[i], steer, 0f);
                }
            }
        }

        bool IsDriven(int i)
        {
            bool front = i < 2;
            return drive == Drivetrain.All || (drive == Drivetrain.Front && front) || (drive == Drivetrain.Rear && !front);
        }

        static void SetSteer(WheelCollider wc, float angle) { if (wc != null) wc.steerAngle = angle; }
    }
}
