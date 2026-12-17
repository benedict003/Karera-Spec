using System.Text;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Karera Spec vehicle physics on Unity WheelColliders — the Unity-native
    /// twin of the web game's 4-wheel model. Coordinates the modular systems:
    /// VehicleInput (pedals/steering/assists toggles), VehiclePowertrain
    /// (engine/gearbox/drivetrain), VehicleSurface (per-wheel surface grip),
    /// VehicleTelemetry (debug overlay data). This controller owns suspension
    /// setup, friction curves, brakes/ABS, anti-roll bars, stability assist,
    /// nitro, and wheel visuals.
    ///
    /// Wheel order everywhere: 0 = FL, 1 = FR, 2 = RL, 3 = RR.
    /// Split pedals: S = front brake, Space/H = handbrake (rear tyres lock &amp; slide).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class VehicleController : MonoBehaviour
    {
        [Header("Wheels (FL, FR, RL, RR)")]
        public WheelCollider[] wheels;
        public Transform[] steerPivots;
        public Transform[] spinPivots;
        public Transform[] exhaustTips; // rear flame anchors (CarVisualFactory)
        public Transform[] wheelMeshes;
        public Transform visualRoot;
        public float wheelRadiusM = 0.32f;
        public float massKg = 900f;
        // World scale of this car (1 = full size). CarVisualFactory sets it to
        // its CarScale (0.2625) before ApplyDef so every physics constant
        // follows the visual size with dimensional consistency
        // (Docs/ScaleAudit.md):
        //   - speed limits / gear spread / drift speeds: x L   (car-lengths/s
        //     match a full-size car, and map travel times stay plausible)
        //   - mass: x L^3 (volume; keeps densities and contact loads sane)
        //   - spring rate / anti-roll: x L^2 (N/m dimension)
        //   - powertrain torque: x L^4 (force x lever = mass x accel x r)
        // Map geometry is untouched: only car-side constants scale, so OSM
        // road positions/lengths stay Google-Maps accurate.
        public float worldScale = 1f;
        public Drivetrain drive = Drivetrain.Rear;
        public VehicleConfig config = new VehicleConfig();

        public enum Drivetrain { Front, Rear, All }

        // Telemetry for HUD / debug overlay.
        public float SpeedKmh => rb != null ? rb.linearVelocity.magnitude * 3.6f : 0f;
        public float SpeedMs => rb != null ? rb.linearVelocity.magnitude : 0f;
        /// <summary>Dash speed: the car's own-scale speed (world speed / worldScale).
        /// The physics runs at scaled world speeds, but the speedo reads like the
        /// full-size car (219 km/h instead of 58) so the numbers are meaningful
        /// and precise to the car's speed in its own scale.</summary>
        public float DisplaySpeedKmh => worldScale > 0.001f ? SpeedKmh / worldScale : SpeedKmh;
        /// <summary>Full-scale maximum reachable speed in km/h (top speed + nitro) - the speedo dial range.</summary>
        public float DisplayMaxSpeedKmh
        {
            get
            {
                float maxMs = _topSpeedLimit + _nitroBoostSpeed;
                float scale = worldScale > 0.001f ? worldScale : 1f;
                return Mathf.Ceil(maxMs / scale * 3.6f / 20f) * 20f;
            }
        }
        public float BaseTopSpeedMs => _baseTopSpeedMs; // catalogue top speed (no tuning) — for speed-effect tiering
        public string CarId { get; private set; } = "";
        public float IdleRpm => _powertrain != null ? _powertrain.IdleRpm : 900f;
        public float RedlineRpm => _powertrain != null ? _powertrain.RedlineRpm : 6500f;
        public int GearIndex => _powertrain != null ? _powertrain.Gear : 1;
        public float Rpm01 => _powertrain != null ? _powertrain.Rpm01 : 0f;
        public float EngineRpmLive => _powertrain != null ? _powertrain.EngineRpm : 0f;
        public float ThrottleInput => _throttle;
        public int NitroChargesLeft => _nitroCharges;
        public bool NitroActive => _nitroTime > 0f;
        public int NitroMaxCharges => _maxNitroCharges;
        public float NitroCharge01 => _nitroTime > 0f ? Mathf.Clamp01(_nitroTime / 4f) : 0f; // remaining fraction of the active charge (4s burn)
        public bool ControlsEnabled = true;
        public bool AbsOn => _input == null || _input.AbsOn;
        public bool TcsOn => _input == null || _input.TcsOn;
        public bool StabilityOn => _input == null || _input.StabilityOn;
        public bool ManualGears => _input != null && _input.ManualGears;
        public bool IsReversing => _reversing;
        public bool AbsActiveLast { get; private set; }
        public bool TcsActiveLast { get; private set; }

        public readonly bool[] WheelGrounded = new bool[4];
        public readonly float[] WheelForwardSlip = new float[4];
        public readonly float[] WheelSidewaysSlip = new float[4];
        public readonly float[] SuspensionTravel = new float[4];
        public readonly SurfaceType[] WheelSurfaces = { SurfaceType.DryAsphalt, SurfaceType.DryAsphalt, SurfaceType.DryAsphalt, SurfaceType.DryAsphalt };
        public readonly float[] WheelLoadN = new float[4]; // filtered vertical load per wheel (N), sim telemetry

        Rigidbody rb;
        VehicleInput _input;
        VehiclePowertrain _powertrain;
        VehicleImpactFX _impactFx;
        ChaseCamera _chaseCam;
        float _impactJiggle;
        float _rpm01, _throttle;
        float _grip = 1f, _aeroDrag, _downforce, _topSpeedLimit = 61f, _baseTopSpeedMs = 61f, _nitroBoostSpeed;
        int _maxNitroCharges = 3, _nitroCharges = 3;
        float _nitroTime;
        bool _configured;
        bool _wheelOffsetsApplied;
        bool _reversing;
        int _pendingShift;
        readonly float[] _spinDeg = new float[4];
        readonly float[] _baseForward = { 1f, 1f, 1f, 1f };
        readonly float[] _baseSide = { 1f, 1f, 1f, 1f };
        readonly float[] _compression = new float[4];
        readonly float[] _springK = new float[4];
        readonly float[] _staticFz = new float[4];
        readonly float[] _fzF = new float[4];      // filtered wheel load (N)
        readonly float[] _alphaF = new float[4];   // relaxation-filtered slip angle (rad)
        readonly float[] _kappaF = new float[4];   // relaxation-filtered slip ratio
        readonly float[] _alphaRaw = new float[4];
        readonly float[] _dOmegaF = new float[2];  // filtered axle wheel-speed diff (rad/s), LSD
        readonly float[] _visualTravel = new float[4];
        readonly float[] _lastTravel = new float[4];
        readonly float[] _visualSteer = new float[4];
        readonly float[] _visualSpinVel = new float[4];
        float _betaFactor;
        float _betaRawFactor;
        float _betaFactorSmooth;
        float _counterSmooth;
        float _driftSpeed01;
        float _driftStat = 0.5f; // car's drift character (0 grippy .. 1 happy sideways)
        float _betaLockSmooth;
        float _driftTime;
        float _recoveryFactor;
        float _lockSmooth = -1f;
        float _handbrakeTimer;
        float _handbrakeAmount;
        float _handbrakeTapTimer;
        float _handbrakeHoldTime;
        float _holdRamp;
        bool _prevHandbrake;
        float _counterPushTimer;
        float _slowAmount;
        float _slowRate;
        float _stuckTimer;      // trying to move but barely moving (wedged on a solid prop)
        Vector3 _stuckAnchor;   // position when stuck accumulation started (launch-progress guard)
        float _unstickTimer;    // active reverse/forward escape pulse
        float _unstickCooldown;
        int _unstickDir;        // -1 = pulse backward (nose-in), +1 = pulse forward (backed-in)
        Vector3 _bounceNormal;  // queued wall bounce (applied next FixedUpdate)
        float _bounceClosing;
        float _bounceTime;
        bool _bouncePending;
        bool _counterSteering;
        // Guardrail scrape physics: contact timer set by collision callbacks,
        // queued Coulomb friction impulse from rail impacts.
        float _railContactTimer;
        Vector3 _railPendingDeltaV;

        void EnsureComponents()
        {
            if (_input == null) _input = GetComponent<VehicleInput>() ?? gameObject.AddComponent<VehicleInput>();
            if (_powertrain == null) _powertrain = GetComponent<VehiclePowertrain>() ?? gameObject.AddComponent<VehiclePowertrain>();
            if (GetComponent<VehicleTelemetry>() == null) gameObject.AddComponent<VehicleTelemetry>();
            if (GetComponent<VehicleSmoke>() == null) gameObject.AddComponent<VehicleSmoke>();
            if (GetComponent<VehicleExhaustSmoke>() == null) gameObject.AddComponent<VehicleExhaustSmoke>();
            if (GetComponent<VehicleSkidMarks>() == null) gameObject.AddComponent<VehicleSkidMarks>();
            if (_impactFx == null) _impactFx = GetComponent<VehicleImpactFX>() ?? gameObject.AddComponent<VehicleImpactFX>();
        }

        void Awake()
        {
            EnsureComponents();
            rb = GetComponent<Rigidbody>();
            rb.interpolation = RigidbodyInterpolation.Interpolate; // smooth transforms between physics steps (no judder)
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative; // no tunnelling through rocks/trees at speed
            rb.mass = massKg;
            rb.inertiaTensor = new Vector3(massKg * 1.7f, massKg * 1.05f, massKg * 1.7f);
            rb.centerOfMass = new Vector3(0f, -0.15f, 0f);
            if (wheels != null && wheels.Length == 4) ConfigureWheels();
        }

        void Start()
        {
            EnsureComponents();
            if (!_configured && wheels != null && wheels.Length == 4) ConfigureWheels();
        }

        /// <summary>Applies a catalogue car + tuning into config/powertrain. Factory calls this before ConfigureWheels.</summary>
        public void ApplyDef(CarDef def, Tuning tuning)
        {
            if (def == null) return;
            EnsureComponents();
            CarId = def.id ?? "";
            tuning = tuning ?? new Tuning();
            float L = Mathf.Max(0.05f, worldScale);
            massKg = def.mass * tuning.MassMult * L * L * L; // mass follows volume at world scale
            drive = def.drive == "f" ? Drivetrain.Front : def.drive == "a" ? Drivetrain.All : Drivetrain.Rear;
            // Global tyre grip: +32% peak grip (was +20%). The 2026-12-17
            // easier-driving pass adds cornering stability and more forgiving
            // edges so keyboard players can stay on the FullMap's real roads.
            _grip = Mathf.Max(0.5f, def.grip * tuning.GripMult) * 1.32f;
            _aeroDrag = def.aeroDrag;
            _downforce = def.downforce;
            // BaseTopSpeedMs stays the catalogue (full-size) value so
            // speed-effect tiering (engine audio character) is unchanged; the
            // actual limit follows the world scale.
            _baseTopSpeedMs = def.topSpeed;
            _topSpeedLimit = def.topSpeed * tuning.TopSpeedMult * L;
            _nitroBoostSpeed = def.nitroBoost * L;
            _maxNitroCharges = Mathf.Max(0, def.nitroCharges);
            _nitroCharges = _maxNitroCharges;
            // Drift character from the catalogue: how readily the rear lets go
            // and how hard it is to hold once sliding (see rear-grip shaping).
            _driftStat = Mathf.Clamp01(def.drift);

            config.brakeDecel = def.brake * 1.16f * L; // decel follows length so braking distance stays proportional
            config.peakSlipRad = def.peakSlip;
            config.cornerStiffness = def.cornerStiffness;
            config.frontWeightBias = def.drive == "f" ? 0.58f : def.drive == "a" ? 0.53f : 0.50f;
            config.maxSteerLowDeg = (def.profile == "drift" ? 34f : def.profile == "rally" ? 36f : def.profile == "muscle" ? 26f : def.profile == "everyday" ? 30f : 32f) + 2f;
            config.maxSteerHighDeg = 5.5f; // a little more lock at speed for easier bends
            config.steerResponseRate = (def.profile == "muscle" ? 2.6f : def.profile == "drift" ? 3.8f : 3.2f) * 1.30f;
            config.steerReturnRate = (def.profile == "drift" ? 5.0f : 4.2f) * 1.30f;
            config.forwardGripScale = def.profile == "rally" ? 0.95f : 1.0f;
            config.sidewaysGripScale = def.profile == "drift" ? 1.0f : 1.08f;
            _input.steerResponseRate = config.steerResponseRate;
            _input.steerReturnRate = config.steerReturnRate;

            _powertrain.ConfigureFrom(def, tuning, wheelRadiusM, L);
            if (rb != null)
            {
                rb.mass = massKg;
                rb.inertiaTensor = new Vector3(massKg * 1.7f, massKg * 1.05f, massKg * 1.7f);
            }
        }

        public void ResetRaceState()
        {
            EnsureComponents();
            _powertrain.Reset();
            _nitroCharges = _maxNitroCharges;
            _nitroTime = 0f;
            _reversing = false;
            _pendingShift = 0;
            steerVisSmooth = 0f;
            _betaLockSmooth = 0f;
            _betaRawFactor = 0f;
            _betaFactorSmooth = 0f;
            _counterSmooth = 0f;
            _driftSpeed01 = 0f;
            _driftTime = 0f;
            _recoveryFactor = 0f;
            _handbrakeTapTimer = 0f;
            _handbrakeHoldTime = 0f;
            _holdRamp = 0f;
            _prevHandbrake = false;
            _lockSmooth = -1f;
            for (int i = 0; i < _spinDeg.Length; i++) _spinDeg[i] = 0f;
            ClearTireFilters();
        }

        void ClearTireFilters()
        {
            for (int i = 0; i < 4; i++)
            {
                _alphaF[i] = 0f; _kappaF[i] = 0f; _fzF[i] = 0f; _alphaRaw[i] = 0f;
                WheelLoadN[i] = 0f;
            }
            _dOmegaF[0] = 0f; _dOmegaF[1] = 0f;
        }

        float steerVisSmooth; // kept for ResetRaceState compatibility; steering smoothing lives in VehicleInput

        /// <summary>Visual impact: sparks/dust/debris + thud at a point, camera trauma, body jiggle.</summary>
        public void PlayImpactFX(Vector3 point, Vector3 normal, float intensity)
        {
            EnsureComponents();
            if (_impactFx != null) _impactFx.PlayImpact(point, normal, intensity);
            _impactJiggle = Mathf.Min(1.2f, _impactJiggle + intensity * 0.7f);
            if (_chaseCam == null && Camera.main != null) _chaseCam = Camera.main.GetComponent<ChaseCamera>();
            if (_chaseCam != null) _chaseCam.AddTrauma(0.4f * intensity);
        }

        void OnCollisionEnter(Collision col)
        {
            if (!ControlsEnabled) return;
            if (col.contacts.Length == 0) return;
            // WheelCollider ground contacts dispatch here too (callbacks go
            // to behaviours on the rigidbody root), and their
            // relativeVelocity is the car's full travel speed — magnitude
            // alone fired full impact FX on every wheel touchdown over
            // crests and bumps (~40x/lap on a flat road: sparks/thud/shake
            // with nothing there). Gate on closing speed along the contact
            // normal instead: rolling wheel contacts approach at ~0, hard
            // landings register proportionally, and real obstacle hits
            // (normal facing the car) register at closing speed.
            Vector3 normal = col.contacts[0].normal;
            float approach = -Vector3.Dot(col.relativeVelocity, normal);
            // NOTE: no early return here — contacts[0] is often a wheel ground
            // contact (small approach) bundled with a wall contact, and the
            // bounce scan below must still run for those events.
            float L = Mathf.Max(0.05f, worldScale);
            if (approach >= 2.5f * L)
                PlayImpactFX(col.contacts[0].point, normal, Mathf.Clamp(approach / (16f * L), 0.25f, 1.4f));
            // Guardrails: slide surface (no hard wall ricochet / no snagging),
            // but real friction. Impact model: Coulomb friction impulse along
            // the contact tangent driven by the normal closing speed:
            //   Jn = m*(1+e)*vn ;  Jt = min(m*vt, mu*Jn)
            // so delta_vt = min(vt, mu*(1+e)*vn) with steel-guardrail
            // restitution e~0.06 and scrape friction mu~0.38. Continuous
            // contact friction is applied in FixedUpdate (OnCollisionStay).
            if (col.collider.GetComponentInParent<GuardRail>() != null)
            {
                Vector3 vPre = rb.linearVelocity;
                Vector3 nBest = Vector3.zero;
                float closeBest = 0f;
                for (int i = 0; i < col.contacts.Length; i++)
                {
                    var c = col.contacts[i];
                    if (c.normal.y > 0.65f) continue; // ground-like top contact
                    float closeCar = -Vector3.Dot(vPre, c.normal);
                    float closeRel = -Vector3.Dot(col.relativeVelocity, c.normal);
                    float close = Mathf.Max(closeCar, closeRel);
                    if (close > closeBest) { closeBest = close; nBest = c.normal; }
                }
                if (closeBest > 0.05f && nBest.sqrMagnitude > 0.5f)
                {
                    Vector3 hv = new Vector3(vPre.x, 0f, vPre.z);
                    Vector3 nH = new Vector3(nBest.x, 0f, nBest.z);
                    if (nH.sqrMagnitude < 1e-4f) nH = hv;
                    nH.Normalize();
                    Vector3 vtVec = hv - nH * Vector3.Dot(hv, nH);
                    float vt = vtVec.magnitude;
                    if (vt > 0.1f)
                    {
                        const float railRestitution = 0.06f;
                        const float railFrictionImpact = 0.38f;
                        float dv = Mathf.Min(vt, railFrictionImpact * (1f + railRestitution) * closeBest);
                        if (dv > 0.05f)
                        {
                            _railPendingDeltaV += -(vtVec / vt) * dv;
                            Debug.Log($"Guardrail impact friction: closing {closeBest * 3.6f:0} km/h, tangential -{dv * 3.6f:0} km/h");
                        }
                    }
                }
                _railContactTimer = 0.08f;
                return;
            }
            // Realistic wall bounce: queue a rebound off STATIC obstacles only
            // (houses, fences, poles, parked vehicles, buildings). Applied next
            // FixedUpdate (velocity changes inside physics callbacks are unsafe).
            // Use the STRONGEST wall-like contact (contacts[0] is often a wheel
            // ground contact) and the closing speed captured HERE — by next
            // FixedUpdate the solver has already zeroed the normal velocity, so
            // the rebound must be reconstructed from the stored closing speed:
            // reflected at restitution 0.38, tangential keeps 85% (scrape),
            // angular damped — the car ricochets off a wall/fence instead of
            // dead-stopping or wedging into it. Ground surfaces (up-facing
            // normals / Surface* tags), pushable rocks, trees (trigger-only
            // anyway) and dynamic vehicles are excluded.
            float bestApproach = 0f; Vector3 bounceNormal = default; bool hasBounce = false;
            for (int i = 0; i < col.contacts.Length; i++)
            {
                var c = col.contacts[i];
                if (c.normal.y > 0.65f) continue;
                float a = -Vector3.Dot(col.relativeVelocity, c.normal);
                if (a > bestApproach) { bestApproach = a; bounceNormal = c.normal; hasBounce = true; }
            }
            if (!hasBounce || bestApproach < 1.5f * L) return;
            string tag = col.collider.gameObject.tag;
            if (tag == "SurfaceGrass" || tag == "SurfaceDirt" || tag == "SurfaceDry") return;
            var otherRb = col.collider.attachedRigidbody;
            if (otherRb != null && !otherRb.isKinematic) return;
            if (otherRb != null && otherRb.GetComponent<VehicleController>() != null) return;
            if (col.collider.GetComponentInParent<RockPush>() != null) return;
            if (!_bouncePending || bestApproach > _bounceClosing)
            {
                _bounceNormal = bounceNormal;
                _bounceClosing = bestApproach;
                _bounceTime = Time.time;
                _bouncePending = true;
            }
        }

        void OnCollisionStay(Collision col)
        {
            if (!ControlsEnabled) return;
            if (col.collider.GetComponentInParent<GuardRail>() != null)
                _railContactTimer = 0.08f;
        }

        /// <summary>Clear all transient driving state (unstuck pulse/timers, queued
        /// slowdowns, drift/recovery factors, reverse flag, powertrain gear/RPM).
        /// Called on respawn so nothing from before the teleport (e.g. an active
        /// reverse unstuck pulse) resumes and drives the car back off the road.</summary>
        public void ResetDynamicState()
        {
            EnsureComponents();
            _unstickTimer = 0f;
            _unstickCooldown = 0f;
            _stuckTimer = 0f;
            _slowAmount = 0f;
            _slowRate = 0f;
            _railContactTimer = 0f;
            _railPendingDeltaV = Vector3.zero;
            _reversing = false;
            _throttle = 0f;
            _handbrakeAmount = 0f;
            _handbrakeTimer = 0f;
            _driftTime = 0f;
            _recoveryFactor = 0f;
            _counterSmooth = 0f;
            _counterPushTimer = 0f;
            ClearTireFilters();
            if (_powertrain != null) _powertrain.Reset();
            if (wheels != null)
            {
                foreach (var wc in wheels)
                {
                    if (wc == null) continue;
                    wc.motorTorque = 0f;
                    wc.brakeTorque = 0f;
                }
            }
        }

        /// <summary>Smoothly shed speed: decelerate by totalMps over duration seconds (queued/merged).
        /// Amounts are authored for a full-size car and scaled with the car so an impact sheds
        /// the same fraction of speed at any world scale.</summary>
        public void ApplySlowdown(float totalMps, float duration)
        {
            totalMps *= Mathf.Max(0.05f, worldScale);
            _slowAmount += totalMps;
            _slowRate = Mathf.Max(_slowRate, totalMps / Mathf.Max(duration, 0.01f));
        }

        public void ConfigureWheels()
        {
            if (wheels == null || wheels.Length != 4) return;
            EnsureComponents();
            float L = Mathf.Max(0.05f, worldScale);
            float suspDist = config.suspensionDistance * L;
            // Ride-comfort floor: at 0.2625x the pure proportional compression
            // (0.06 x L) would put the spring at ~4 Hz in absolute terms with a
            // very stiff N/m number for the tiny wheel - harsh over the real
            // road mesh. A floor keeps the natural frequency ~3 Hz (a firm
            // but comfortable car), and the overdamped ratio below kills the
            // wobble instead of letting it ring.
            float compression = Mathf.Max(config.springCompressionM * L, 0.022f);
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                bool isFront = i < 2;
                float bias = isFront ? config.frontWeightBias : 1f - config.frontWeightBias;
                float cornerMass = massKg * bias / 2f;
                float springK = cornerMass * 9.81f / compression;
                _springK[i] = springK;
                _staticFz[i] = cornerMass * 9.81f;
                float damper = 2f * Mathf.Sqrt(springK * cornerMass) * config.damperRatio;
                // Wheel (unsprung) mass follows volume too: Unity's 20 kg
                // default would outweigh the whole scaled car.
                wc.mass = Mathf.Clamp(20f * L * L * L, 0.25f, 20f);
                wc.radius = wheelRadiusM;
                wc.suspensionDistance = suspDist;
                wc.forceAppPointDistance = config.forceAppPointDistance;
                // Wheel damping is Nm*s/rad (inertia-like, L^5): the 0.25
                // default is tuned for a 20 kg / 0.32 m wheel and would act
                // like a welded brake on a tiny one.
                wc.wheelDampingRate = config.wheelDampingRate * Mathf.Pow(L, 5f);
                wc.suspensionSpring = new JointSpring
                {
                    spring = springK,
                    damper = damper,
                    targetPosition = config.springTargetPosition,
                };
                float fwdBase = _grip * config.forwardGripScale;
                // Per-axle balance: plant the driven axle laterally so throttle-on
                // cornering rotates predictably instead of snapping the tail out.
                float sideMult = isFront
                    ? (drive == Drivetrain.Front ? 1.08f : drive == Drivetrain.Rear ? 0.96f : 1.0f)
                    : (drive == Drivetrain.Rear ? 1.10f : drive == Drivetrain.Front ? 0.94f : 1.0f);
                float sideBase = config.cornerStiffness * _grip * config.sidewaysGripScale * sideMult;
                _baseForward[i] = fwdBase;
                _baseSide[i] = sideBase;
                _visualTravel[i] = _lastTravel[i] = suspDist * 0.5f;
                wc.forwardFriction = new WheelFrictionCurve
                {
                    extremumSlip = 0.15f, extremumValue = fwdBase,
                    asymptoteSlip = 0.5f, asymptoteValue = 0.72f * fwdBase, stiffness = 1.0f,
                };
                wc.sidewaysFriction = new WheelFrictionCurve
                {
                    extremumSlip = config.peakSlipRad, extremumValue = sideBase,
                    asymptoteSlip = config.peakSlipRad + 0.45f, asymptoteValue = 0.62f * sideBase, stiffness = 1.0f,
                };
            }
            // Raise collider origins from the model wheel centres to the suspension top
            // mounts (one rest-travel above). The factory places them at the wheel centres,
            // and LateUpdate offsets the visual wheel DOWN from the origin by the travel —
            // with origins at the centres the tyre always sat one travel-distance below
            // the arch (0.12 m at rest, 0.28 m drooped = dangling/broken look).
            if (!_wheelOffsetsApplied)
            {
                float restTravel = (1f - config.springTargetPosition) * suspDist;
                foreach (var wc in wheels)
                    if (wc != null) wc.transform.localPosition += Vector3.up * restTravel;
                _wheelOffsetsApplied = true;
            }
            _configured = true;
        }

        void Update()
        {
            EnsureComponents();
            if (_input != null && _input.GearShiftRequest != 0)
            {
                _pendingShift = _input.GearShiftRequest;
                _input.GearShiftRequest = 0;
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

        /// <summary>Telemetry-only wheel measurement while controls are off (menu podium,
        /// countdown grid): keeps SuspensionTravel honest so the LateUpdate visuals park
        /// the wheels at their design position instead of a stale/airborne droop.</summary>
        void UpdateWheelTelemetryOnly()
        {
            if (wheels == null) return;
            float suspDist = config.suspensionDistance * Mathf.Max(0.05f, worldScale);
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                bool grounded = wc.GetGroundHit(out WheelHit hit);
                WheelGrounded[i] = grounded;
                SuspensionTravel[i] = grounded
                    ? Mathf.Clamp01((Vector3.Distance(wc.transform.position, hit.point) - wc.radius) / Mathf.Max(suspDist, 0.01f)) * suspDist
                    : suspDist;
                _compression[i] = suspDist - SuspensionTravel[i];
                if (grounded)
                {
                    WheelForwardSlip[i] = hit.forwardSlip;
                    WheelSidewaysSlip[i] = hit.sidewaysSlip;
                    WheelSurfaces[i] = VehicleSurface.Resolve(hit.collider);
                }
                else
                {
                    WheelForwardSlip[i] = 0f;
                    WheelSidewaysSlip[i] = 0f;
                    WheelSurfaces[i] = SurfaceType.DryAsphalt;
                }
            }
        }

        void FixedUpdate()
        {
            if (rb == null || wheels == null || wheels.Length < 4) return;
            EnsureComponents();
            if (!ControlsEnabled) { UpdateWheelTelemetryOnly(); ZeroControls(); return; }

            // Guardrail friction (Coulomb model): first the queued impact
            // friction impulse, then continuous scrape deceleration while the
            // car is in contact with a guardrail.
            if (_railPendingDeltaV.sqrMagnitude > 1e-8f)
            {
                rb.AddForce(_railPendingDeltaV * massKg, ForceMode.Impulse);
                _railPendingDeltaV = Vector3.zero;
            }
            if (_railContactTimer > 0f)
            {
                _railContactTimer -= Time.fixedDeltaTime;
                Vector3 hv = rb.linearVelocity; hv.y = 0f;
                float spd = hv.magnitude;
                if (spd > 0.25f)
                {
                    // Scrape friction force = mu * normal contact pressure.
                    // Effective pressure ~0.85g from the car leaning/steering
                    // into the rail, rising slightly with speed (curvature
                    // centripetal push): a = mu * (8.5 + 0.18*v) m/s^2
                    // (~2.9 m/s^2 at 10 m/s, ~4.7 m/s^2 at 50 m/s).
                    const float railMu = 0.34f;
                    float scrapeDecel = railMu * (8.5f + 0.18f * spd);
                    rb.AddForce(-(hv / spd) * scrapeDecel, ForceMode.Acceleration);
                }
            }

            // Apply queued wall bounce (see OnCollisionEnter): the solver has
            // already removed the normal velocity, so reconstruct the rebound
            // from the stored closing speed: tangential (current) keeps 85%,
            // normal rebounds at restitution 0.38 of the closing speed, angular
            // damped — a realistic ricochet off walls/fences/poles.
            if (_bouncePending)
            {
                _bouncePending = false;
                if (Time.time - _bounceTime > 0.12f) { /* stale (e.g. reset/teleport since) — drop it */ }
                else
                {
                    Vector3 v = rb.linearVelocity;
                    Vector3 vt = v - _bounceNormal * Vector3.Dot(v, _bounceNormal);
                    float rebound = _bounceClosing * 0.38f;
                    rb.linearVelocity = vt * 0.85f - _bounceNormal * rebound;
                    rb.angularVelocity *= 0.75f;
                    _stuckTimer = 0f;
                    Debug.Log($"Wall bounce: closing {_bounceClosing * 3.6f:0} km/h -> rebound {rebound * 3.6f:0} km/h");
                }
            }

            var inp = _input.State;
            float throttle = inp.Throttle;
            float frontPedal = inp.FrontBrake ? 1f : 0f;
            bool rearPedal = inp.RearBrake;
            bool handbrake = inp.Handbrake;
            bool stabilityOn = StabilityOn;
            // Handbrake engagement: fast bite to 60%, then a tap boost — for
            // ~0.3 s after the press the target is 92% (strong initiation for
            // drift flicks/donuts when tapping Space), settling to the 75%
            // plateau, then creeping up gradually the longer the hold lasts
            // (see hold ramp below) so a held handbrake progressively
            // deepens the drift at a controllable rate.
            // Donut tap at ANY speed (formerly <~40 mph only): longer,
            // stronger tap so a Space tap breaks the rear loose and holds
            // the slide whatever the speed.
            if (handbrake && !_prevHandbrake) _handbrakeTapTimer = 0.38f;
            _prevHandbrake = handbrake;
            _handbrakeTapTimer = Mathf.Max(0f, _handbrakeTapTimer - Time.fixedDeltaTime);
            bool hbTapping = handbrake && _handbrakeTapTimer > 0f;
            // Gradual drift build on a sustained hold: after the initial tap
            // bite (unchanged), the effective pull keeps creeping up —
            // plateau 0.75 -> 0.92 over ~0.9s at low speed, ~1.6s at pace —
            // so holding the handbrake progressively deepens the drift
            // instead of snapping to a fixed angle. Release decays the hold
            // clock 3x faster than it builds, so taps don't stack the ramp.
            if (handbrake) _handbrakeHoldTime += Time.fixedDeltaTime;
            else _handbrakeHoldTime = Mathf.Max(0f, _handbrakeHoldTime - Time.fixedDeltaTime * 3f);
            float rampDur = Mathf.Lerp(0.9f, 1.6f, _driftSpeed01);
            float rampTarget = handbrake ? Mathf.Clamp01((_handbrakeHoldTime - 0.35f) / rampDur) : 0f;
            float rampRate = rampTarget > _holdRamp ? 1.2f : 2.0f;
            _holdRamp = Mathf.MoveTowards(_holdRamp, rampTarget, rampRate * Time.fixedDeltaTime);
            // Less sensitive tap/plateau than before (0.95/.75+.17 -> 0.82/.70+.14):
            // gentler initial bite, same gradual hold build direction.
            float hbTarget = handbrake ? (hbTapping ? 0.82f : 0.70f + 0.14f * _holdRamp) : 0f;
            float hbRate;
            if (!handbrake) hbRate = 3f;
            else if (_handbrakeAmount < hbTarget) hbRate = _handbrakeAmount < 0.6f ? 10f : (hbTapping ? 5f : 0.30f);
            else hbRate = 1.4f; // settling from tap peak back to the held plateau
            _handbrakeAmount = Mathf.MoveTowards(_handbrakeAmount, hbTarget, hbRate * Time.fixedDeltaTime);

            // Hold the brake pedal at a standstill (or while rolling backward slowly) to reverse.
            float L = Mathf.Max(0.05f, worldScale);
            float localVz = transform.InverseTransformDirection(rb.linearVelocity).z;
            _reversing = inp.FrontBrake && !rearPedal && !handbrake && localVz < 3f * L && localVz > -9f * L;
            if (_reversing) { throttle = 0f; frontPedal = 0f; }

            // Nitro state.
            if (inp.Nitro && _nitroTime <= 0f && _nitroCharges > 0 && throttle > 0f)
            {
                _nitroCharges--;
                _nitroTime = 4f;
            }
            if (_nitroTime > 0f) _nitroTime -= Time.fixedDeltaTime;
            _throttle = throttle;

            float speed = rb.linearVelocity.magnitude;

            // Anti-stuck escape: trees/lamps/signs/cones are pass-through, but solid
            // roadside objects (houses, fences, parked vehicles, big rocks,
            // checkpoint poles) can wedge the car nose-in with the driver holding
            // throttle and going nowhere. After ~1.25 s of trying (<1.2 m/s, no
            // handbrake — donuts excluded — and not already rotating), fire a
            // 0.9 s escape pulse opposite the intent plus a separating impulse
            // (works even with no wheel grip, e.g. high-centred). Cooldown 2.5 s.
            _unstickCooldown = Mathf.Max(0f, _unstickCooldown - Time.fixedDeltaTime);
            bool tryingToMove = throttle > 0.1f || _reversing;
            if (_unstickTimer > 0f)
            {
                _unstickTimer -= Time.fixedDeltaTime;
                if (_unstickDir < 0) { _reversing = true; throttle = 0f; frontPedal = 0f; }
                else { _reversing = false; throttle = 0.65f; }
                _throttle = throttle;
            }
            else if (tryingToMove && !handbrake && speed < 0.6f * L
                     && Mathf.Abs(rb.angularVelocity.y) < 0.6f && _unstickCooldown <= 0f)
            {
                // Anchor-based accumulation: a car launching from rest still
                // translates >0.4 m quickly and resets the timer — only a truly
                // wedged car (throttle held, no translation) reaches a pulse.
                // (Previously speed<1.2 for 1.25s could false-trigger on slow
                // launches and throw the car BACKWARD off the line.)
                if (_stuckTimer <= 0f) _stuckAnchor = transform.position;
                if (Vector3.Distance(transform.position, _stuckAnchor) > 0.4f * L)
                {
                    _stuckTimer = 0f;
                    _stuckAnchor = transform.position;
                }
                else
                {
                    _stuckTimer += Time.fixedDeltaTime;
                    if (_stuckTimer > 1.6f)
                    {
                        _stuckTimer = 0f;
                        _unstickTimer = 0.9f;
                        _unstickCooldown = 2.5f;
                        _unstickDir = _reversing ? 1 : -1;
                        _slowAmount = 0f; _slowRate = 0f; // don't let a queued tree shed fight the escape
                        if (!rb.isKinematic)
                            rb.AddForce(transform.forward * (_unstickDir * massKg * 3f), ForceMode.Impulse);
                        Debug.Log($"Vehicle unstuck pulse (dir {_unstickDir}) at {transform.position}");
                    }
                }
            }
            else _stuckTimer = 0f;

            // Slide angle (beta) for stability assist + ESC cuts, computed before steering.
            // Raw beta is always computed (even with handbrake) so countersteer lock can use it.
            Vector3 localVelEarly = transform.InverseTransformDirection(rb.linearVelocity);
            float betaEarly = Mathf.Atan2(localVelEarly.x, Mathf.Max(Mathf.Abs(localVelEarly.z), 1f));
            float betaRawDeg = Mathf.Abs(betaEarly) * Mathf.Rad2Deg;
            // Arc-based lock angle: the front axle follows its own arc, so
            // when COUNTERSTEERING align the lock with the *front-axle*
            // velocity direction (front slip geometry atan2(vy +
            // a*yawRate, vx); equivalently path curvature kappa =
            // yawRate/(v*cos(beta)) in the bicycle arc equations) rather
            // than the CG slide angle. Blended by the smoothed
            // countersteer factor: steering into a drift keeps the CG
            // angle (arc lock there would feed back into faster rotation).
            // Filtered as before so physics-rate jitter cannot strobe.
            float betaLockTarget = betaRawDeg;
            if (wheels[0] != null)
            {
                Vector3 frontVel = rb.GetPointVelocity(wheels[0].transform.position);
                int frontCount = 1;
                if (wheels.Length > 1 && wheels[1] != null)
                {
                    frontVel += rb.GetPointVelocity(wheels[1].transform.position);
                    frontCount = 2;
                }
                Vector3 frontLocal = transform.InverseTransformDirection(frontVel / frontCount);
                float betaArcDeg = Mathf.Abs(Mathf.Atan2(frontLocal.x, Mathf.Max(Mathf.Abs(frontLocal.z), 1f))) * Mathf.Rad2Deg;
                betaLockTarget = Mathf.Lerp(betaRawDeg, betaArcDeg, _counterSmooth);
            }
            _betaLockSmooth = Mathf.Lerp(_betaLockSmooth, betaLockTarget, 1f - Mathf.Exp(-12f * Time.fixedDeltaTime));
            // Drift speed factor, FROZEN at 40 mph: speed is clamped to
            // 18 m/s so drift behaviour above 40 mph is identical to at
            // 40 mph (the donut-zone values). Below 40 it still scales
            // smoothly (beta span widens with speed toward the 40 mph
            // equilibrium). Every drift parameter below derives from this
            // clamped factor or is speed-constant.
            float driftSpeed = Mathf.Min(speed, 18f * L);
            float driftSpeed01 = Mathf.SmoothStep(6f * L, 30f * L, driftSpeed);
            _driftSpeed01 = driftSpeed01;
            float betaSpanRad = Mathf.Lerp(0.30f, 0.48f, driftSpeed01);
            float betaFactorRaw = Mathf.Clamp01((Mathf.Abs(betaEarly) - 0.12f) / betaSpanRad);
            _betaRawFactor = betaFactorRaw;
            // Smooth the slide factor (anti-stutter): raw beta steps at
            // physics rate and was driving ESC/grip shaping instantly.
            _betaFactorSmooth = Mathf.Lerp(_betaFactorSmooth, betaFactorRaw, 1f - Mathf.Exp(-10f * Time.fixedDeltaTime));
            float betaFactor = 0f;
            if (stabilityOn && !handbrake)
                betaFactor = _betaFactorSmooth;
            _betaFactor = betaFactor;
            _counterSteering = inp.Steer * rb.angularVelocity.y < -0.05f;
            // Smooth countersteer state (anti-stutter): assists that used
            // to toggle instantly with the boolean now ramp with this
            // factor (fast attack, slower release).
            float counterTarget = _counterSteering ? 1f : 0f;
            float counterRate = counterTarget > _counterSmooth ? 10f : 6f;
            _counterSmooth = Mathf.MoveTowards(_counterSmooth, counterTarget, counterRate * Time.fixedDeltaTime);
            // Long-drift recovery arming: sustained slide past ~0.8s arms it,
            // full by 1.2s; it only pays out while countersteering (driver-led).
            // Factor itself moves smoothly (fast attack, gentle release) so
            // assists don't snap off mid-catch and pendulum the car.
            // Fast/deep fast-track: at pace in a deep angle with high yaw the
            // catch window is well under 0.8s, so drift time accrues up to 3x
            // faster there (arms in ~0.3-0.4s); normal slides keep 0.8-1.2s.
            float yawAbs = Mathf.Abs(rb.angularVelocity.y);
            float severity = Mathf.SmoothStep(20f, 35f, betaRawDeg)
                           * Mathf.SmoothStep(14f, 22f, driftSpeed)
                           * Mathf.SmoothStep(0.45f, 0.95f, yawAbs);
            if (betaRawDeg > 12f) _driftTime += Time.fixedDeltaTime * (1f + 2f * severity);
            else if (betaRawDeg < 8f) _driftTime = 0f;
            float recTarget = Mathf.Clamp01((_driftTime - 0.8f) / 0.4f);
            float recRate = recTarget > _recoveryFactor ? (severity > 0.5f ? 5f : 2.5f) : 1.2f;
            _recoveryFactor = Mathf.MoveTowards(_recoveryFactor, recTarget, recRate * Time.fixedDeltaTime);
            // ESC grace window just after handbrake release so countersteering can recover the slide.
            if (handbrake) _handbrakeTimer = 1.2f;
            else _handbrakeTimer = Mathf.Max(0f, _handbrakeTimer - Time.fixedDeltaTime);
            // Held-handbrake plateau assist: once a hold passes the initial bite (~0.4 s),
            // fade in mild yaw damping so the slide stops escalating — taps (amount <= 0.65)
            // feel exactly as before, long holds stay controllable. Grip shaping still uses
            // _betaFactor (0 while handbrake held), so drift initiation is unchanged.
            float betaEscHold = 0f;
            if (handbrake && _handbrakeAmount > 0.65f && stabilityOn)
                betaEscHold = _betaFactorSmooth * 0.6f
                            * Mathf.Clamp01((_handbrakeAmount - 0.65f) / 0.1f);
            // Steering INTO the rotation = donut intent: don't let the plateau
            // damping fight a deliberate donut/drift hold.
            if (inp.Steer * rb.angularVelocity.y > 0.05f) betaEscHold *= 0.25f;
            float escBase = Mathf.Max(betaFactor, betaEscHold);
            // Grace after handbrake release is normally gentle (0.35x), but a
            // long-drift recovery in progress gets near-full damping back —
            // at speed in a deep angle the gentle grace couldn't catch it.
            float grace = 0.35f + 0.5f * _counterSmooth * Mathf.Clamp01((_recoveryFactor - 0.3f) / 0.4f);
            float escFactor = _handbrakeTimer > 0f ? escBase * grace : escBase;
            escFactor *= Mathf.Lerp(1f, 0.5f * (1f + 1.2f * _recoveryFactor), _counterSmooth); // step back smoothly while catching; long-drift recovery gets it back
            // Forza-style throttle tap while countersteering: brief W pulses push the car
            // straight (longitudinal drive force aligns velocity with heading). The push
            // is strongest on the tap and decays over ~0.8 s of continuous throttle, so
            // feathering works but holding W+counter forever does not auto-recover.
            bool counterThrottlePush = _counterSteering && throttle > 0.1f && betaRawDeg > 12f;
            if (counterThrottlePush) _counterPushTimer += Time.fixedDeltaTime;
            else _counterPushTimer = Mathf.Max(0f, _counterPushTimer - Time.fixedDeltaTime * 3f);
            counterThrottlePush = counterThrottlePush && (_counterPushTimer < 0.8f || _recoveryFactor > 0.5f);
            float pushFactor = counterThrottlePush ? 1f + 0.8f * Mathf.Exp(-_counterPushTimer / 0.8f) * _counterSmooth : 1f;

            // Speed-sensitive steering lock (falls off fast) + Ackermann split.
            // Extra lock while sliding gives countersteer room to catch the car.
            float lockDeg = Mathf.Max(config.maxSteerHighDeg, config.maxSteerLowDeg / (1f + driftSpeed * 0.115f));
            // Countersteer lock: allow steering angle comparable to the slide angle
            // (capped at full low-speed lock) so front tyres can align with velocity.
            // (+20% recovery: 0.85 -> 1.02 of slide angle.) Uses the filtered slide
            // angle with a smooth 10->18 deg ramp instead of a hard 14 deg threshold —
            // the threshold jump made steered front wheels flutter/wobble while spinning.
            float betaRamp = Mathf.SmoothStep(10f, 18f, _betaLockSmooth);
            if (betaRamp > 0f)
            {
                // -20% at normal angles (0.82x, trustier), ramping back to
                // 1.05x at deep angles (>25deg) where the front tyres must
                // align with velocity or the catch simply cannot happen.
                // At pace the base factor rises (0.82->0.92): front slip angle
                // must track the velocity direction more closely when the
                // slip velocity is high; low-speed feel stays at 0.82.
                float lockBase = Mathf.Lerp(0.82f, 0.92f, driftSpeed01);
                // +10% drift control: 10% more lock authority while
                // countersteering (catching the slide), blended by the
                // smoothed countersteer factor — deliberately NOT applied
                // steering into the rotation, where it would just spin
                // the car faster. Still bounded by betaCap.
                float lockFactor = Mathf.Lerp(lockBase, 1.05f, Mathf.SmoothStep(25f, 40f, _betaLockSmooth)) * (1f + 0.10f * _counterSmooth);
                // Deep-angle catch: while countersteering past the normal lock
                // cap, allow extra lock so the front tyres can actually align
                // with the velocity direction (beta beyond ~34deg).
                float betaCap = config.maxSteerLowDeg;
                betaCap += 12f * Mathf.SmoothStep(34f, 48f, _betaLockSmooth) * _counterSmooth;
                float betaLock = Mathf.Min(betaCap, _betaLockSmooth * lockFactor);
                lockDeg = Mathf.Max(lockDeg, Mathf.Lerp(lockDeg, betaLock, betaRamp));
            }
            _lockSmooth = _lockSmooth < 0f ? lockDeg
                : Mathf.Lerp(_lockSmooth, lockDeg, 1f - Mathf.Exp(-16f * Time.fixedDeltaTime));
            lockDeg = _lockSmooth;
            float steerAngle = inp.Steer * lockDeg;
            SetSteer(wheels[0], steerAngle * (1f + config.ackermann));
            SetSteer(wheels[1], steerAngle * (1f - config.ackermann));
            SetSteer(wheels[2], 0f);
            SetSteer(wheels[3], 0f);

            // Powertrain: engine torque / gearbox / launch smoothing / engine braking.
            float avgRpm = 0f; int driven = 0;
            for (int i = 0; i < 4; i++)
            {
                if (!IsDriven(i) || wheels[i] == null) continue;
                avgRpm += Mathf.Abs(wheels[i].rpm);
                driven++;
            }
            avgRpm = driven > 0 ? avgRpm / driven : 0f;
            float totalWheelTorque = _powertrain.Step(Time.fixedDeltaTime, throttle, avgRpm, speed,
                ManualGears, _pendingShift, NitroActive, _reversing);
            _pendingShift = 0;
            _rpm01 = _powertrain.Rpm01;

            if (_reversing)
            {
                totalWheelTorque = -_powertrain.EngineTorqueNm * _powertrain.FinalDrive * 1.4f;
            }
            else
            {
                float speedLimit = _topSpeedLimit + (NitroActive ? _nitroBoostSpeed : 0f);
                if (speed > speedLimit * 1.03f) totalWheelTorque = 0f;
                // ESC throttle cut while sliding (suspended during a countersteer throttle tap,
                // so the pulse actually reaches the wheels).
                if (stabilityOn && !handbrake && escFactor > 0.45f && !counterThrottlePush)
                    totalWheelTorque *= 1f - 0.65f * escFactor;
                // Longitudinal traction cap (see VehiclePowertrain docs).
                float drivenBias = drive == Drivetrain.Rear ? 0.62f : drive == Drivetrain.Front ? 0.55f : 0.95f;
                float gripForCap = _grip * Mathf.Clamp(1f + _downforce * (speed * speed) / 2500f, 1f, 1.8f);
                float capTorque = gripForCap * massKg * 9.81f * drivenBias * wheelRadiusM;
                if (counterThrottlePush) capTorque *= 1.15f; // throttle tap can push a little past the usual cap
                totalWheelTorque = Mathf.Min(totalWheelTorque, capTorque);
            }

            // Brake bias with per-axle traction caps (see notes): S = front (62%),
            // Space = rear only (38%), both = full demand, each axle capped to load x grip.
            // (Space also engages the handbrake, whose torque/grip effects dominate the rear.)
            // Per-axle surface grip (previous step's wheel surfaces) scales the caps,
            // so braking demand drops on dirt/grass instead of locking instantly.
            float frontAxleMax = _grip * massKg * 9.81f * 0.58f
                * (VehicleSurface.Get(WheelSurfaces[0]).GripMult + VehicleSurface.Get(WheelSurfaces[1]).GripMult) * 0.5f;
            float rearAxleMax = _grip * massKg * 9.81f * 0.42f
                * (VehicleSurface.Get(WheelSurfaces[2]).GripMult + VehicleSurface.Get(WheelSurfaces[3]).GripMult) * 0.5f;
            float frontBrakeForce = Mathf.Min(config.brakeDecel * massKg * 0.62f * frontPedal, frontAxleMax);
            float rearBrakeForce = Mathf.Min(config.brakeDecel * massKg * 0.38f * (rearPedal ? 1f : frontPedal), rearAxleMax);

            float frontShare = drive == Drivetrain.Front ? 1f : drive == Drivetrain.All ? 0.55f : 0f;
            float rearShare = drive == Drivetrain.Rear ? 1f : drive == Drivetrain.All ? 0.45f : 0f;

            // LSD bias per driven axle (clutch-type, torque-conserving): computed
            // once per step, applied per wheel below after the equal split.
            float lsdBiasF = ComputeLsdBias(0, frontShare * totalWheelTorque, throttle);
            float lsdBiasR = ComputeLsdBias(2, rearShare * totalWheelTorque, throttle);

            AbsActiveLast = false;
            TcsActiveLast = false;
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                bool isFront = i < 2;

                bool grounded = wc.GetGroundHit(out WheelHit hit);
                WheelGrounded[i] = grounded;
                float suspDist = config.suspensionDistance * L;
                float travelRemaining = grounded
                    ? Mathf.Clamp01((Vector3.Distance(wc.transform.position, hit.point) - wc.radius) / Mathf.Max(suspDist, 0.01f)) * suspDist
                    : suspDist;
                SuspensionTravel[i] = travelRemaining;
                _compression[i] = suspDist - travelRemaining;
                if (grounded)
                {
                    WheelForwardSlip[i] = hit.forwardSlip;
                    WheelSidewaysSlip[i] = hit.sidewaysSlip;
                    WheelSurfaces[i] = VehicleSurface.Resolve(hit.collider);
                }
                else
                {
                    WheelForwardSlip[i] = 0f;
                    WheelSidewaysSlip[i] = 0f;
                    WheelSurfaces[i] = SurfaceType.DryAsphalt;
                }

                // Sim tire layer inputs: filtered per-wheel load + relaxation-filtered slips.
                {
                    // True suspension load from the wheel hit (compression*springK
                    // overestimates ~2.6x because _compression includes the raised
                    // collider-origin offset — hit.force is the real Fz).
                    float fzRaw = grounded ? Mathf.Max(0f, hit.force) : 0f;
                    float aFz = 1f - Mathf.Exp(-Time.fixedDeltaTime / 0.04f);
                    _fzF[i] += (fzRaw - _fzF[i]) * aFz;
                    WheelLoadN[i] = _fzF[i];
                    float alphaRaw = 0f;
                    if (grounded)
                    {
                        Vector3 pv = rb.GetPointVelocity(wc.transform.position);
                        Vector3 lv = transform.InverseTransformDirection(pv);
                        alphaRaw = Mathf.Atan2(lv.x, Mathf.Max(Mathf.Abs(lv.z), 0.5f));
                    }
                    _alphaRaw[i] = alphaRaw;
                    float spdI = Mathf.Max(speed, 1f);
                    float sigA = 0.12f + 0.33f * Mathf.Exp(-Mathf.Abs(alphaRaw) / 0.10f);
                    float tauA = grounded ? sigA / spdI : 0.05f;
                    float tauK = grounded ? 0.30f / spdI : 0.05f;
                    _alphaF[i] += (alphaRaw - _alphaF[i]) * (1f - Mathf.Exp(-Time.fixedDeltaTime / Mathf.Max(tauA, 1e-4f)));
                    _kappaF[i] += (WheelForwardSlip[i] - _kappaF[i]) * (1f - Mathf.Exp(-Time.fixedDeltaTime / Mathf.Max(tauK, 1e-4f)));
                }

                float share = isFront ? frontShare / 2f : rearShare / 2f;
                float driveT = totalWheelTorque * share;
                // LSD: shift torque from the faster wheel to the slower (axle total conserved).
                {
                    float lsdBias = isFront ? lsdBiasF : lsdBiasR;
                    if (lsdBias != 0f && share > 0f)
                        driveT += (i % 2 == 0 ? -lsdBias : lsdBias) * 0.5f;
                    if (totalWheelTorque > 0f && driveT < 0f) driveT = 0f;
                }
                // Traction control: cut torque early, before the driven tyres saturate.
                if (TcsOn && driveT > 0 && grounded && hit.forwardSlip > 0.12f)
                {
                    // Easier driving: TCS bites earlier and cuts more torque.
                    driveT *= Mathf.Clamp01(1f - (hit.forwardSlip - 0.12f) * 2.2f) * 0.55f + 0.25f;
                    TcsActiveLast = true;
                }
                // While the handbrake is engaged the rear drive is mostly disengaged,
                // so the car rotates on momentum instead of fighting locked rears.
                if (!isFront) driveT *= 1f - 0.765f * _handbrakeAmount; // -10% handbrake effect
                wc.motorTorque = driveT;

                float brakeForce = isFront ? frontBrakeForce : rearBrakeForce;
                float brakeT = brakeForce * wheelRadiusM * 0.5f;
                float handT = !isFront ? 1200f * (massKg / 1200f) * _handbrakeAmount : 0f; // gentler lock torque (controllable hold)
                if (handbrake && !isFront) brakeT = Mathf.Max(brakeT, handT);
                float pedalT = Mathf.Max(0f, brakeT - handT);
                // ESC: while sliding, trim rear brake torque to restore rear lateral grip.
                if (!isFront && stabilityOn && !handbrake && escFactor > 0f)
                    pedalT *= 1f - 0.55f * escFactor;
                // ABS: release past the longitudinal slip peak (handbrake bypasses it, like a real lever).
                if (AbsOn && pedalT > 0 && grounded && hit.forwardSlip < -0.16f)
                {
                    pedalT *= 0.12f;
                    AbsActiveLast = true;
                }
                wc.brakeTorque = pedalT + handT;
            }

            UpdateFrictionCurves(speed);
            ApplyRollingResistance(speed);
            // Anti-roll stiffness is a spring rate (N/m): scale by L^2 so the
            // roll response matches the scaled mass and travel.
            ApplyAntiRoll(0, 1, config.antiRollFront * L * L);
            ApplyAntiRoll(2, 3, config.antiRollRear * L * L);

            // Smooth impact slowdown (e.g. tree hits): shed queued speed loss as a steady decel.
            if (_slowAmount > 0.001f && speed > 0.05f)
            {
                float shed = Mathf.Min(_slowAmount, _slowRate * Time.fixedDeltaTime);
                rb.AddForce(-rb.linearVelocity.normalized * (massKg * _slowRate), ForceMode.Force);
                _slowAmount -= shed;
                if (_slowAmount <= 0.001f) { _slowAmount = 0f; _slowRate = 0f; }
            }

            // Aero drag along velocity.
            if (_aeroDrag > 0f && speed > 0.5f)
            {
                Vector3 drag = -rb.linearVelocity.normalized * (_aeroDrag * speed * speed * massKg);
                rb.AddForce(drag, ForceMode.Force);
            }

            // Stability assist: yaw damping when sliding without drift intent, but with a
            // hard torque cap — at extreme yaw rates ESC alone cannot save the car, and
            // holding excess counter-lock will pendulum it into the opposite slide.
            // Recovery is therefore driver-limited, not automatic.
            if (stabilityOn && escFactor > 0f)
            {
                // Yaw-damping gain grows with speed (2.6 low -> 3.8 at pace;
                // exactly the old 3.2 at the mid-speed midpoint): at speed
                // the same yaw rate carries further, so damping must bite
                // sooner. The torque cap below still bounds authority.
                float dampGain = Mathf.Lerp(3.2f, 4.6f, driftSpeed01);
                float dampTorque = -rb.angularVelocity.y * dampGain * escFactor * pushFactor * rb.inertiaTensor.y;
                float maxEscTorque = massKg * (3.10f + 1.35f * _recoveryFactor * _counterSmooth); // easier-driving stability boost
                dampTorque = Mathf.Clamp(dampTorque, -maxEscTorque, maxEscTorque);
                rb.AddTorque(new Vector3(0f, dampTorque, 0f), ForceMode.Force);
            }

            // Handbrake yaw assist (donut initiation): while the handbrake is
            // bitten down, steer input also gets a direct yaw torque around
            // the locked rears at full donut authority at any speed (the
            // overshoot taper at pace below keeps it from spinning past a
            // catchable angle).
            // Assist source: handbrake bite for initiation, or armed recovery
            // while countersteering (keeps helping just after release, when
            // fast deep-angle catches actually happen).
            float assistAmt = Mathf.Max(_handbrakeAmount, _counterSmooth * _recoveryFactor * 0.935f); // recovery source +10%
            if (assistAmt > 0.3f && Mathf.Abs(inp.Steer) > 0.05f)
            {
                // Full donut authority at ANY speed (formerly faded
                // with speed above ~40 mph): initiation rotation is as
                // strong at pace as in the donut zone, at every speed.
                // (No overshoot taper at any speed — the former >=18 m/s
                // taper was the last above-40 difference; countersteer
                // recovery/ESC handles the catch.)
                float sf = 1.25f;
                float tq = inp.Steer * assistAmt * sf * massKg * 1.35f;
                tq = Mathf.Clamp(tq, -massKg * 2.6f, massKg * 2.6f);
                rb.AddTorque(new Vector3(0f, tq, 0f), ForceMode.Force);
            }
        }

        // Normalized Pacejka Magic Formula (D=1): shape only — used for relaxation
        // ratios and combined-slip utilization, not for absolute force (PhysX does force).
        static float PacejkaMF(float x, float B, float C, float E)
        {
            float bx = B * x;
            return Mathf.Sin(C * Mathf.Atan(bx - E * (bx - Mathf.Atan(bx))));
        }

        // Clutch-type LSD: returns signed torque to shift from the faster wheel
        // (left, axleBase) to the slower (right is +, left is - in the caller).
        // Bias = (0.28*|T_axle| + preload) * tanh(dOmega/3), capped at half the
        // axle torque -> max bias ratio ~3:1 (AE86 factory 1.5-way LSD-like).
        float ComputeLsdBias(int axleBase, float axleTorque, float throttle)
        {
            if (axleTorque <= 0f || wheels[axleBase] == null || wheels[axleBase + 1] == null) return 0f;
            float dOmegaRaw = (wheels[axleBase].rpm - wheels[axleBase + 1].rpm) * (Mathf.PI * 2f / 60f);
            int ai = axleBase / 2;
            float a = 1f - Mathf.Exp(-Time.fixedDeltaTime / 0.05f);
            _dOmegaF[ai] += (dOmegaRaw - _dOmegaF[ai]) * a;
            float preload = throttle > 0.1f ? 50f : 20f;
            float transfer = (0.28f * Mathf.Abs(axleTorque) + preload) * (float)System.Math.Tanh(_dOmegaF[ai] / 3f);
            return Mathf.Clamp(transfer, -0.5f * Mathf.Abs(axleTorque), 0.5f * Mathf.Abs(axleTorque));
        }

        void UpdateFrictionCurves(float speed)
        {
            float L = Mathf.Max(0.05f, worldScale);
            float df = Mathf.Clamp(1f + _downforce * (speed * speed) / 2500f, 1f, 1.8f);
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                var sd = VehicleSurface.Get(WheelSurfaces[i]);
                // Sim tire layer: load sensitivity (grip coefficient falls as load
                // rises) around the catalogue-tuned nominal peaks, so steady-state
                // feel is unchanged and weight transfer emerges through the curves.
                float fzN = _fzF[i] / Mathf.Max(_staticFz[i], 1f);
                float loadLat = Mathf.Clamp(Mathf.Pow(Mathf.Clamp(fzN, 0.3f, 3f), -0.15f), 0.75f, 1.25f);
                float loadLong = Mathf.Clamp(Mathf.Pow(Mathf.Clamp(fzN, 0.3f, 3f), -0.12f), 0.75f, 1.25f);
                float fwdExt = _baseForward[i] * sd.GripMult * loadLong;
                // Relaxation length: transient force lags slip via filtered/raw MF ratio.
                {
                    float kRaw = WheelForwardSlip[i];
                    if (Mathf.Abs(kRaw) > 0.02f)
                    {
                        float mfRaw = PacejkaMF(kRaw, 11.9f, 1.65f, 0.5f);
                        float mfFilt = PacejkaMF(_kappaF[i], 11.9f, 1.65f, 0.5f);
                        if (Mathf.Abs(mfRaw) > 0.05f) fwdExt *= Mathf.Clamp(mfFilt / mfRaw, 0.25f, 1.6f);
                    }
                }
                var fc = wc.forwardFriction;
                fc.extremumValue = fwdExt;
                fc.asymptoteValue = 0.72f * fwdExt;
                wc.forwardFriction = fc;
                float sideExt = _baseSide[i] * sd.GripMult * df * loadLat;
                {
                    float aRaw = _alphaRaw[i];
                    if (Mathf.Abs(aRaw) > 0.02f)
                    {
                        float mfRaw = PacejkaMF(aRaw, 8.0f, 1.65f, -1.2f);
                        float mfFilt = PacejkaMF(_alphaF[i], 8.0f, 1.65f, -1.2f);
                        if (Mathf.Abs(mfRaw) > 0.05f) sideExt *= Mathf.Clamp(mfFilt / mfRaw, 0.25f, 1.6f);
                    }
                    // Combined-slip residual: longitudinal utilization eats lateral
                    // budget (friction ellipse remainder), all wheels, floored.
                    float fxUtil = Mathf.Clamp01(Mathf.Abs(PacejkaMF(_kappaF[i], 11.9f, 1.65f, 0.5f)));
                    float latBudget = Mathf.Sqrt(Mathf.Clamp(1f - fxUtil * fxUtil, 0.1225f, 1f));
                    sideExt *= Mathf.Lerp(1f, latBudget, i < 2 ? 0.35f : 0.25f);
                }
                // Long-drift recovery: countersteering after a sustained slide
                // plants the front axle (front downforce grip boost) so the
                // catch rotates the car back instead of scrubbing wide.
                // Sqrt curve = tire load sensitivity (grip gains diminish with
                // load), so most of the benefit arrives early in the window.
                if (i < 2 && _counterSmooth > 0.01f)
                    sideExt *= 1f + 0.385f * Mathf.Sqrt(_recoveryFactor) * (0.7f + 0.6f * Mathf.Max(_betaFactor, _betaFactorSmooth)) * _counterSmooth; // front recovery boost +10% (0.35 -> 0.385)
                // Drift shaping: as slide angle builds, rear lateral grip falls off
                // progressively so the car holds a controllable angle (and recovers
                // smoothly as beta drops) instead of snapping grip on/off.
                if (i >= 2 && drive == Drivetrain.Rear && _betaFactor > 0.3f && speed > 7f * L)
                {
                    // Restore rear grip while catching the slide — stronger
                    // after a long drift (recovery factor armed past ~1s).
                    // Hold loss grows with speed (0.22 low -> 0.34 at pace):
                    // lateral demand scales with V^2, so a fast drift needs
                    // more rear falloff to settle at its deeper equilibrium
                    // angle instead of snapping straight or running wide.
                    float counterLoss = Mathf.Lerp(0.08f, 0.02f, _recoveryFactor);
                    float holdLoss = Mathf.Lerp(0.14f, 0.24f, _driftSpeed01);
                    // The car's drift stat scales how much rear grip it sheds:
                    // a planted car (drift ~0.35) keeps ~25% more grip, a
                    // sideways-happy one (0.62) loses ~13% more.
                    float driftScale = Mathf.Lerp(0.72f, 1.05f, _driftStat);
                    float rearLoss = Mathf.Lerp(holdLoss, counterLoss, _counterSmooth) * driftScale;
                    sideExt *= 1f - rearLoss * _betaFactor;
                }
                // Friction circle / wheel-speed gap: excess rear wheelspin
                // (slip ratio) consumes lateral capacity. Slip ratio for a
                // given wheel-speed excess falls as ground speed rises, which
                // is one reason power-over initiation gets harder at pace.
                if (i >= 2)
                {
                    float rearSpin = Mathf.Clamp01((WheelForwardSlip[i] - 0.15f) / 0.45f);
                    // Drift character also decides how much rear lateral grip
                    // wheelspin eats: planted cars keep more of it.
                    float spinLoss = Mathf.Lerp(0.10f, 0.22f, _driftStat);
                    if (rearSpin > 0f) sideExt *= 1f - spinLoss * rearSpin;
                }
                // Handbrake: rear lateral grip falls progressively (locked-wheel sliding),
                // which is what lets the car rotate and hold a drift angle on momentum.
                if (i >= 2 && _handbrakeAmount > 0.01f)
                {
                    // Rear grip loss: 0.42 at ANY speed — the value the old
                    // speed curve had at ~40 mph (18 m/s), now applied
                    // uniformly so the back slips as readily at pace as in
                    // the donut zone. Sustained-hold ramp: grip loss also
                    // creeps up (+18% at full hold) alongside the rising
                    // handbrake amount, so the angle builds gradually the
                    // longer Space is held.
                    float hbLoss = 0.42f * (1f + 0.18f * _holdRamp);
                    // Catching while still holding the handbrake: let an armed
                    // recovery partially restore rear lateral grip so the
                    // countersteer can actually settle the angle.
                    hbLoss *= 1f - 0.45f * _recoveryFactor * _counterSmooth;
                    sideExt *= 1f - hbLoss * _handbrakeAmount;
                }
                var sc = wc.sidewaysFriction;
                sc.extremumValue = sideExt;
                sc.asymptoteValue = 0.62f * sideExt;
                // Rear slip +10% while the handbrake is held (reduced from
                // +20%): stretch the rear sideways slip axis (normalized
                // to the 0.75 plateau, so any sustained hold gets the full
                // +10%) so the back tyres need ~10% more slip velocity for
                // the same lateral force. Front tyres unchanged; fades
                // back to 1.0 within ~0.3s of release as the handbrake
                // amount decays.
                if (i >= 2)
                {
                    float rearSlipScale = 1f + 0.10f * Mathf.Clamp01(_handbrakeAmount / 0.75f);
                    sc.extremumSlip = config.peakSlipRad * rearSlipScale;
                    sc.asymptoteSlip = (config.peakSlipRad + 0.45f) * rearSlipScale;
                }
                wc.sidewaysFriction = sc;
            }
        }

        void ApplyRollingResistance(float speed)
        {
            if (speed < 0.5f) return;
            float rrSum = 0f;
            int grounded = 0;
            for (int i = 0; i < 4; i++)
            {
                if (!WheelGrounded[i]) continue;
                rrSum += VehicleSurface.Get(WheelSurfaces[i]).RollingDragCoeff;
                grounded++;
            }
            if (grounded == 0) return; // airborne: no ground traction/drag
            float avgRr = rrSum / grounded;
            float forceMag = avgRr * massKg * 9.81f * (grounded / 4f) * Mathf.Clamp01(speed / 3f);
            rb.AddForce(-rb.linearVelocity.normalized * forceMag, ForceMode.Force);
        }

        void ApplyAntiRoll(int leftIdx, int rightIdx, float stiffness)
        {
            if (stiffness <= 0f) return;
            if (!WheelGrounded[leftIdx] || !WheelGrounded[rightIdx]) return;
            var wl = wheels[leftIdx];
            var wr = wheels[rightIdx];
            if (wl == null || wr == null) return;
            float diff = _compression[rightIdx] - _compression[leftIdx]; // >0 when right side compressed (body rolling right)
            rb.AddForceAtPosition(transform.up * (-diff * stiffness), wl.transform.position, ForceMode.Force);
            rb.AddForceAtPosition(transform.up * (diff * stiffness), wr.transform.position, ForceMode.Force);
        }

        void LateUpdate()
        {
            // Impact jiggle on the visual container only (physics untouched).
            // The container also carries a permanent -0.07 m body drop: the body
            // sits lower over the wheels (wheels closer to the body / filled
            // arches) while wheel pivots below are world-positioned every frame,
            // so tyres stay planted and colliders are unaffected.
            float L = Mathf.Max(0.05f, worldScale);
            if (visualRoot != null)
            {
                // -0.07 m was tuned at 0.375x; keep the same proportion to the car.
                float bodyDropY = -0.1867f * L;
                _impactJiggle *= Mathf.Exp(-5f * Time.deltaTime);
                if (_impactJiggle > 0.002f)
                {
                    float t = Time.time;
                    visualRoot.localPosition = new Vector3(
                        Mathf.Sin(t * 61f) * 0.03f,
                        bodyDropY + Mathf.Sin(t * 53f) * 0.02f,
                        Mathf.Cos(t * 47f) * 0.03f) * _impactJiggle + new Vector3(0f, bodyDropY * (1f - _impactJiggle), 0f);
                    visualRoot.localRotation = Quaternion.Euler(
                        Mathf.Sin(t * 59f) * 1.3f * _impactJiggle, 0f,
                        Mathf.Cos(t * 63f) * 1.3f * _impactJiggle);
                }
                else if (visualRoot.localPosition != new Vector3(0f, bodyDropY, 0f))
                {
                    visualRoot.localPosition = new Vector3(0f, bodyDropY, 0f);
                    visualRoot.localRotation = Quaternion.identity;
                }
            }
            if (wheels == null || wheels.Length < 4) return;
            for (int i = 0; i < 4; i++)
            {
                var wc = wheels[i];
                if (wc == null) continue;
                // Smooth visual spin/steer (physics-rate values strobe/wobble at render rate).
                _visualSpinVel[i] = Mathf.Lerp(_visualSpinVel[i], wc.rpm * 6f, 1f - Mathf.Exp(-18f * Time.deltaTime));
                _spinDeg[i] = Mathf.Repeat(_spinDeg[i] + _visualSpinVel[i] * Time.deltaTime, 360f);
                _visualSteer[i] = Mathf.Lerp(_visualSteer[i], wc.steerAngle, 1f - Mathf.Exp(-16f * Time.deltaTime));
                float steer = _visualSteer[i];
                if (steerPivots != null && spinPivots != null && i < steerPivots.Length && steerPivots[i] != null && spinPivots[i] != null)
                {
                    // Visual suspension travel, smoothed: grounded wheels sit on the
                    // contact patch, airborne wheels droop slightly past last contact.
                    // Smoothing (instead of snapping to each physics hit) kills judder/bounce.
                    // The visual travel is clamped near the rest position: following the
                    // full physics droop put the tyre centre ~0.34 m below the arch at
                    // speed/airborne, so wheels looked dangling/broken under the car.
                    float restTravel = (1f - config.springTargetPosition) * config.suspensionDistance * L;
                    float targetTravel;
                    if (wc.GetGroundHit(out var hit))
                    {
                        _lastTravel[i] = SuspensionTravel[i];
                        targetTravel = SuspensionTravel[i];
                    }
                    else
                    {
                        targetTravel = Mathf.Min(_lastTravel[i] + 0.04f * L, restTravel + 0.08f * L);
                    }
                    float blend = 1f - Mathf.Exp(-9f * Time.deltaTime);
                    _visualTravel[i] = Mathf.Lerp(_visualTravel[i], targetTravel, blend);
                    _visualTravel[i] = Mathf.Clamp(_visualTravel[i],
                        Mathf.Max(0.02f * L, restTravel - 0.09f * L), restTravel + 0.12f * L);
                    steerPivots[i].position = wc.transform.position - wc.transform.up * _visualTravel[i];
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

        public string BuildTelemetryText()
        {
            var sb = new StringBuilder();
            float kmh = SpeedKmh;
            sb.AppendLine($"Speed {kmh:0} km/h ({kmh * 0.621f:0} mph)   Gear {GearIndex}   RPM {EngineRpmLive:0}");
            float steerAvg = (wheels != null && wheels.Length >= 2 && wheels[0] != null && wheels[1] != null)
                ? (wheels[0].steerAngle + wheels[1].steerAngle) * 0.5f : 0f;
            sb.AppendLine($"Throttle {_throttle:0.00}  Steer {steerAvg:0.0} deg  Yaw {rb.angularVelocity.y * Mathf.Rad2Deg:0} deg/s");
            sb.AppendLine($"ABS {(AbsOn ? "on" : "off")}{(AbsActiveLast ? " *ACTIVE*" : "")}  TCS {(TcsOn ? "on" : "off")}{(TcsActiveLast ? " *ACTIVE*" : "")}  ESC {(StabilityOn ? "on" : "off")}");
            for (int i = 0; i < 4; i++)
            {
                string wname = i == 0 ? "FL" : i == 1 ? "FR" : i == 2 ? "RL" : "RR";
                string surf = WheelGrounded[i] ? VehicleSurface.Get(WheelSurfaces[i]).DisplayName : "AIR";
                sb.AppendLine($"{wname}: {surf}  fSlip {WheelForwardSlip[i]:0.00}  sSlip {WheelSidewaysSlip[i]:0.00}  susp {SuspensionTravel[i]:0.00} m");
            }
            return sb.ToString();
        }

        bool IsDriven(int i)
        {
            bool front = i < 2;
            return drive == Drivetrain.All || (drive == Drivetrain.Front && front) || (drive == Drivetrain.Rear && !front);
        }

        static void SetSteer(WheelCollider wc, float angle) { if (wc != null) wc.steerAngle = angle; }
    }
}
