using System.Text;
using UnityEngine;
using VehicleSim;

namespace KareraSpec
{
    /// <summary>
    /// KareraSpec vehicle facade over the rigidbody VehicleSim simulator.
    /// There are no WheelColliders: VehicleSimBody runs raycast suspension,
    /// Pacejka combined-slip tires, drivetrain, brakes/ABS, aero, TCS/ESC,
    /// surfaces/weather and rewind, one script per subsystem. This class keeps
    /// the game-facing API (input, nitro, reverse, visuals, impacts, telemetry)
    /// and maps CarDef/Tuning into a scaled VehicleSimConfig.
    ///
    /// Wheel order everywhere: 0 = FL, 1 = FR, 2 = RL, 3 = RR.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class VehicleController : MonoBehaviour
    {
        [Header("Wheels (FL, FR, RL, RR)")]
        public Transform[] steerPivots;
        public Transform[] spinPivots;
        public Transform[] exhaustTips;
        public Transform[] wheelMeshes;
        public Transform visualRoot;

        [Header("Legacy / compatibility fields")]
        public float wheelRadiusM = 0.32f;
        public float massKg = 1400f;
        public float worldScale = 1f;
        public Drivetrain drive = Drivetrain.Rear;
        public VehicleConfig config = new VehicleConfig();
        public bool ControlsEnabled = true;

        public enum Drivetrain { Front, Rear, All }

        public Rigidbody Rb { get; private set; }
        public VehicleSimBody Sim { get; private set; }
        public VehicleSimConfig SimConfig => Sim != null ? Sim.config : null;
        public VehicleSimPerformanceIndex.Class PerformanceClass { get; private set; }
        public float PerformanceIndex { get; private set; }

        // Telemetry.
        public float SpeedMs => Rb != null ? Rb.linearVelocity.magnitude : 0f;
        public float SpeedKmh => SpeedMs * 3.6f;
        public float DisplaySpeedKmh => worldScale > 0.001f ? SpeedKmh / worldScale : SpeedKmh;
        public float DisplayMaxSpeedKmh
        {
            get
            {
                float maxMs = _topSpeedLimit + _nitroBoostSpeed;
                float scale = worldScale > 0.001f ? worldScale : 1f;
                return Mathf.Ceil(maxMs / scale * 3.6f / 20f) * 20f;
            }
        }
        public float BaseTopSpeedMs => _baseTopSpeedMs;
        public string CarId { get; private set; } = "";
        public float IdleRpm => SimConfig != null ? SimConfig.idleRpm : 900f;
        public float RedlineRpm => SimConfig != null ? SimConfig.redlineRpm : 6500f;
        public int GearIndex => Sim != null && Sim.DrivetrainSubsystem != null ? Sim.DrivetrainSubsystem.Gear : 1;
        public float Rpm01
        {
            get
            {
                float red = Mathf.Max(1f, RedlineRpm);
                return Mathf.Clamp01(EngineRpmLive / red);
            }
        }
        public float EngineRpmLive => Sim != null && Sim.DrivetrainSubsystem != null ? Sim.DrivetrainSubsystem.EngineRpm : 0f;
        public float ThrottleInput => _throttle;
        public int NitroChargesLeft => _nitroCharges;
        public bool NitroActive => _nitroTime > 0f;
        public int NitroMaxCharges => _maxNitroCharges;
        public float NitroCharge01 => _nitroTime > 0f ? Mathf.Clamp01(_nitroTime / 4f) : 0f;
        public bool AbsOn => _input == null || _input.AbsOn;
        public bool TcsOn => _input == null || _input.TcsOn;
        public bool StabilityOn => _input == null || _input.StabilityOn;
        public bool ManualGears => _input != null && _input.ManualGears;
        public bool IsReversing => _reversing;
        public bool AbsActiveLast => Sim != null && Sim.AssistsSubsystem != null && Sim.AssistsSubsystem.AbsActive;
        public bool TcsActiveLast => Sim != null && Sim.AssistsSubsystem != null && Sim.AssistsSubsystem.TcsActive;
        public bool StreetMode => true;

        public readonly bool[] WheelGrounded = new bool[4];
        public readonly float[] WheelForwardSlip = new float[4];
        public readonly float[] WheelSidewaysSlip = new float[4];
        public readonly float[] SuspensionTravel = new float[4];
        public readonly SurfaceType[] WheelSurfaces = { SurfaceType.DryAsphalt, SurfaceType.DryAsphalt, SurfaceType.DryAsphalt, SurfaceType.DryAsphalt };
        // Wading telemetry from FullMap rivers/lakes (0 when not touching water).
        public float WadingDepthM { get; private set; }
        public float WadingFlowX { get; private set; }
        public float WadingFlowZ { get; private set; }
        public float WadingSlope { get; private set; }
        public float WadingCurrentMs { get; private set; }
        public bool WadingDeep => WadingDepthM > TrackBuilder.FmWaterFordDepthM;
        public float WadingThrottleCut { get; private set; }
        // Spec 10 authoritative per-wheel surface straight from the sim (the
        // legacy SurfaceType table above is kept only for compatibility).
        public readonly VehicleSimSurfaceType[] WheelSurfaceSim = { VehicleSimSurfaceType.DryAsphalt, VehicleSimSurfaceType.DryAsphalt, VehicleSimSurfaceType.DryAsphalt, VehicleSimSurfaceType.DryAsphalt };
        float _rewindAccum = 0.06f; // hold-Z rewind throttle (armed)
        public readonly float[] WheelLoadN = new float[4];
        public readonly Vector3[] WheelContactPoint = new Vector3[4];
        public readonly Vector3[] WheelContactNormal = new Vector3[4];
        public readonly float[] WheelSteerAngleDeg = new float[4];
        public readonly float[] WheelOmega = new float[4];

        VehicleInput _input;
        VehicleImpactFX _impactFx;
        ChaseCamera _chaseCam;
        float _impactJiggle;
        float _throttle;
        float _topSpeedLimit = 61f, _baseTopSpeedMs = 61f, _nitroBoostSpeed;
        int _maxNitroCharges = 3, _nitroCharges = 3;
        float _nitroTime;
        bool _configured;
        bool _reversing;
        int _pendingShift;
        float _slowAmount, _slowRate;
        float _railContactTimer;
        Vector3 _railPendingDeltaV;
        Vector3 _bounceNormal;
        float _bounceClosing;
        float _bounceTime;
        bool _bouncePending;

        readonly float[] _spinDeg = new float[4];
        readonly float[] _visualSpinVel = new float[4];
        readonly float[] _visualSteer = new float[4];
        readonly float[] _visualComp = new float[4];
        readonly float[] _restComp = new float[4];
        readonly Vector3[] _authoredWheelLocal = new Vector3[4];
        bool _hasAuthoredWheels;

        void EnsureComponents()
        {
            if (_input == null) _input = GetComponent<VehicleInput>() ?? gameObject.AddComponent<VehicleInput>();
            if (GetComponent<VehicleTelemetry>() == null) gameObject.AddComponent<VehicleTelemetry>();
            if (GetComponent<VehicleSmoke>() == null) gameObject.AddComponent<VehicleSmoke>();
            if (GetComponent<VehicleExhaustSmoke>() == null) gameObject.AddComponent<VehicleExhaustSmoke>();
            if (GetComponent<VehicleSkidMarks>() == null) gameObject.AddComponent<VehicleSkidMarks>();
            if (_impactFx == null) _impactFx = GetComponent<VehicleImpactFX>() ?? gameObject.AddComponent<VehicleImpactFX>();
        }

        void EnsureSim()
        {
            if (Rb == null) Rb = GetComponent<Rigidbody>();
            if (Sim == null) Sim = GetComponent<VehicleSimBody>() ?? gameObject.AddComponent<VehicleSimBody>();
            Sim.autoStep = false;
            Sim.enforceFixedTimestep = true;
        }

        void Awake()
        {
            EnsureComponents();
            EnsureSim();
            ApplyDefaultSim();
        }

        void Start()
        {
            EnsureComponents();
            EnsureSim();
            if (!_configured) ApplyDefaultSim();
        }

        void ApplyDefaultSim()
        {
            float L = Mathf.Max(0.05f, worldScale);
            VehicleSimConfig cfg = VehicleSimCarAdapter.BuildDefault(L, wheelRadiusM, out var metrics);
            if (cfg.mountHeightLocal <= 0.001f) cfg.mountHeightLocal = wheelRadiusM + (cfg.maxTravelM - _restComp[0]);
            float scale = Mathf.Max(0.05f, worldScale);
            Sim.Configure(cfg);
            Sim.autoStep = false;
            massKg = cfg.massKg;
            _topSpeedLimit = 62f * scale;
            _nitroBoostSpeed = 9f * scale;
            _baseTopSpeedMs = 62f;
            _maxNitroCharges = _nitroCharges = 3;
            InitRestCompression();
            UpdatePerformance(metrics);
            _configured = true;
        }

        /// <summary>Applies a catalogue car + tuning into the VehicleSim config.</summary>
        public void ApplyDef(CarDef def, Tuning tuning)
        {
            if (def == null) { ApplyDefaultSim(); return; }
            EnsureComponents();
            EnsureSim();
            tuning = tuning ?? new Tuning();
            CarId = def.id ?? "";
            float L = Mathf.Max(0.05f, worldScale);

            // Pivots are authored in full-size model units under visualRoot.
            float fullRadius = wheelRadiusM > 0.01f ? wheelRadiusM / L : VehicleSimCarAdapter.DefaultWheelRadiusM;
            if (Mathf.Abs(fullRadius - 0.33f) > 0.25f) fullRadius = VehicleSimCarAdapter.DefaultWheelRadiusM;
            float fullWb = 2.65f, fullTrack = 1.56f;
            if (steerPivots != null && steerPivots.Length >= 4 &&
                steerPivots[0] != null && steerPivots[1] != null && steerPivots[2] != null && steerPivots[3] != null)
            {
                Vector3 fl = steerPivots[0].localPosition;
                Vector3 fr = steerPivots[1].localPosition;
                Vector3 rl = steerPivots[2].localPosition;
                Vector3 rr = steerPivots[3].localPosition;
                float wb = Mathf.Abs(0.5f * (fl.z + fr.z - rl.z - rr.z));
                float tr = Mathf.Abs(0.5f * (fr.x + rr.x - fl.x - rl.x));
                if (wb > 0.8f && wb < 5f) fullWb = wb;
                if (tr > 0.6f && tr < 3f) fullTrack = tr;
            }

            // Keep the authored (asymmetric) wheel positions so the wheels stay
            // centred in their body arches instead of being forced onto the
            // sim's symmetric mount X/Z (which shifted them ~7 cm out of place).
            _hasAuthoredWheels = false;
            if (steerPivots != null && steerPivots.Length >= 4 &&
                steerPivots[0] != null && steerPivots[1] != null && steerPivots[2] != null && steerPivots[3] != null)
            {
                for (int i = 0; i < 4; i++) _authoredWheelLocal[i] = steerPivots[i].localPosition;
                _hasAuthoredWheels = true;
            }

            VehicleSimConfig cfg = VehicleSimCarAdapter.Build(def, tuning, fullRadius, fullWb, fullTrack, L, out var metrics);
            Sim.Configure(cfg);
            Sim.autoStep = false;

            drive = def.drive == "f" ? Drivetrain.Front : def.drive == "a" ? Drivetrain.All : Drivetrain.Rear;
            massKg = cfg.massKg;
            _topSpeedLimit = def.topSpeed * tuning.TopSpeedMult * L;
            _nitroBoostSpeed = def.nitroBoost * L;
            _baseTopSpeedMs = def.topSpeed;
            _maxNitroCharges = Mathf.Max(0, def.nitroCharges);
            _nitroCharges = _maxNitroCharges;
            _nitroTime = 0f;

            // Keep the legacy config populated for any editor/tooling readers.
            config.brakeDecel = def.brake * 0.55f * L;
            config.peakSlipRad = cfg.alphaPeakRad;
            config.frontWeightBias = cfg.frontWeightBias;
            config.antiRollFront = cfg.antiRollFront;
            config.antiRollRear = cfg.antiRollRear;

            InitRestCompression();
            UpdatePerformance(metrics);
            _configured = true;
        }

        void InitRestCompression()
        {
            VehicleSimConfig cfg = SimConfig;
            if (cfg == null) return;
            float g = Mathf.Abs(Physics.gravity.y);
            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                float bias = front ? cfg.frontWeightBias : 1f - cfg.frontWeightBias;
                float cornerMass = cfg.massKg * bias * 0.5f;
                _restComp[i] = Mathf.Clamp(cornerMass * g / Mathf.Max(1f, cfg.springStiffness), 0f, cfg.maxTravelM);
                _visualComp[i] = _restComp[i];
            }
        }

        void UpdatePerformance(VehicleSimPerformanceIndex.Metrics metrics)
        {
            PerformanceIndex = VehicleSimPerformanceIndex.Compute(metrics);
            PerformanceClass = VehicleSimPerformanceIndex.Classify(PerformanceIndex);
        }

        public void ConfigureWheels()
        {
            EnsureSim();
            if (SimConfig == null || !_configured) ApplyDefaultSim();
            if (Sim != null) { Sim.ConfigureRigidbody(); InitRestCompression(); }
        }

        public void ResetRaceState()
        {
            EnsureComponents();
            EnsureSim();
            Sim.ResetWheelStates();
            Sim.autoStep = false;
            _nitroCharges = _maxNitroCharges;
            _nitroTime = 0f;
            _reversing = false;
            _pendingShift = 0;
            _throttle = 0f;
            _railContactTimer = 0f;
            _railPendingDeltaV = Vector3.zero;
            _slowAmount = 0f; _slowRate = 0f;
            _bouncePending = false;
            for (int i = 0; i < _spinDeg.Length; i++) { _spinDeg[i] = 0f; _visualSpinVel[i] = 0f; _visualSteer[i] = 0f; }
            ClearTelemetry();
        }

        public void ResetDynamicState()
        {
            EnsureComponents();
            EnsureSim();
            _slowAmount = 0f; _slowRate = 0f;
            _railContactTimer = 0f; _railPendingDeltaV = Vector3.zero;
            _bouncePending = false;
            _reversing = false;
            _throttle = 0f;
            _nitroTime = 0f;
            if (Sim != null) { Sim.ResetWheelStates(); Sim.autoStep = false; }
            ClearTelemetry();
        }

        void ClearTelemetry()
        {
            for (int i = 0; i < 4; i++)
            {
                WheelGrounded[i] = false;
                WheelForwardSlip[i] = 0f;
                WheelSidewaysSlip[i] = 0f;
                WheelLoadN[i] = 0f;
                WheelContactPoint[i] = Vector3.zero;
                WheelContactNormal[i] = Vector3.up;
                WheelSteerAngleDeg[i] = 0f;
                WheelOmega[i] = 0f;
            }
            WadingDepthM = 0f; WadingFlowX = 0f; WadingFlowZ = 0f;
            WadingSlope = 0f; WadingCurrentMs = 0f; WadingThrottleCut = 0f;
        }

        public void PlayImpactFX(Vector3 point, Vector3 normal, float intensity)
        {
            EnsureComponents();
            if (_impactFx != null) _impactFx.PlayImpact(point, normal, intensity);
            _impactJiggle = Mathf.Min(1.2f, _impactJiggle + intensity * 0.7f);
            if (_chaseCam == null && Camera.main != null) _chaseCam = Camera.main.GetComponent<ChaseCamera>();
            if (_chaseCam != null) _chaseCam.AddTrauma(0.4f * intensity);
        }

        /// <summary>Sheds speed smoothly over duration seconds (tree/rock hits).</summary>
        public void ApplySlowdown(float totalMps, float duration)
        {
            totalMps *= Mathf.Max(0.05f, worldScale);
            _slowAmount += totalMps;
            _slowRate = Mathf.Max(_slowRate, totalMps / Mathf.Max(duration, 0.01f));
        }

        void OnCollisionEnter(Collision col)
        {
            if (!ControlsEnabled || col.contacts.Length == 0) return;
            Vector3 normal = col.contacts[0].normal;
            float approach = -Vector3.Dot(col.relativeVelocity, normal);
            float L = Mathf.Max(0.05f, worldScale);
            if (approach >= 2.5f * L)
                PlayImpactFX(col.contacts[0].point, normal, Mathf.Clamp(approach / (16f * L), 0.25f, 1.4f));

            if (col.collider.GetComponentInParent<GuardRail>() != null)
            {
                Vector3 vPre = Rb.linearVelocity;
                Vector3 nBest = Vector3.zero;
                float closeBest = 0f;
                for (int i = 0; i < col.contacts.Length; i++)
                {
                    var c = col.contacts[i];
                    if (c.normal.y > 0.65f) continue;
                    float close = Mathf.Max(-Vector3.Dot(vPre, c.normal), -Vector3.Dot(col.relativeVelocity, c.normal));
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
                        float dv = Mathf.Min(vt, 0.38f * 1.06f * closeBest);
                        if (dv > 0.05f) _railPendingDeltaV += -(vtVec / vt) * dv;
                    }
                }
                _railContactTimer = 0.08f;
                return;
            }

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
            if (tag == "SurfaceGrass" || tag == "SurfaceDirt" || tag == "SurfaceDry" || tag == "SurfaceWet") return;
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
            if (col.collider.GetComponentInParent<GuardRail>() != null) _railContactTimer = 0.08f;
        }

        void Update()
        {
            EnsureComponents();
            // Spec 9 rewind in-game: hold Z to scrub the car back through its
            // own 15 s / 0.1 s-snapshot history at ~2x speed (one 0.14 s
            // restore every 0.06 s of wall time). R stays return-to-road.
            if (ControlsEnabled && Rb != null && !Rb.isKinematic && Sim != null && Input.GetKey(KeyCode.Z))
            {
                _rewindAccum += Time.deltaTime;
                if (_rewindAccum >= 0.06f)
                {
                    _rewindAccum = 0f;
                    Sim.TryRestoreRewind(0.14f);
                }
            }
            else
            {
                _rewindAccum = 0.06f; // armed so the first frame of a hold rewinds immediately
            }
            if (_input != null && _input.GearShiftRequest != 0)
            {
                _pendingShift = _input.GearShiftRequest;
                _input.GearShiftRequest = 0;
            }
        }

        void ApplyPreStepForces(float dt)
        {
            if (Rb == null) return;
            if (_railPendingDeltaV.sqrMagnitude > 1e-8f)
            {
                Rb.AddForce(_railPendingDeltaV * massKg, ForceMode.Impulse);
                _railPendingDeltaV = Vector3.zero;
            }
            if (_railContactTimer > 0f)
            {
                _railContactTimer -= dt;
                Vector3 hv = Rb.linearVelocity; hv.y = 0f;
                float spd = hv.magnitude;
                if (spd > 0.25f)
                {
                    float scrapeDecel = 0.34f * (8.5f * Mathf.Max(0.05f, worldScale) + 0.18f * spd);
                    Rb.AddForce(-(hv / spd) * scrapeDecel, ForceMode.Acceleration);
                }
            }
            if (_bouncePending)
            {
                _bouncePending = false;
                if (Time.time - _bounceTime <= 0.12f)
                {
                    Vector3 v = Rb.linearVelocity;
                    Vector3 vt = v - _bounceNormal * Vector3.Dot(v, _bounceNormal);
                    Rb.linearVelocity = vt * 0.85f - _bounceNormal * (_bounceClosing * 0.38f);
                    Rb.angularVelocity *= 0.75f;
                }
            }
            float speed = Rb.linearVelocity.magnitude;
            if (_slowAmount > 0.001f && speed > 0.05f)
            {
                float shed = Mathf.Min(_slowAmount, _slowRate * dt);
                Rb.AddForce(-Rb.linearVelocity.normalized * (massKg * _slowRate), ForceMode.Force);
                _slowAmount -= shed;
                if (_slowAmount <= 0.001f) { _slowAmount = 0f; _slowRate = 0f; }
            }
            ApplyWadingDrag();
        }

        // Shallow water is passable but heavy: quadratic hydrodynamic drag
        // grows with depth and speed (F = 0.5 * rho * Cd * A * |rel| * rel).
        // Deep water adds a throttle cut in StepSimulation. The river current
        // comes from the smoothed water-surface gradient (WadingCurrentMs).
        static float SmoothStep01(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / Mathf.Max(1e-5f, b - a));
            return t * t * (3f - 2f * t);
        }

        void UpdateWading()
        {
            var tb = TrackBuilder.ActiveFullMap;
            WadingThrottleCut = 0f;
            if (tb == null || !tb.FullMapWaterReady) { ClearWading(); return; }
            float maxD = 0f;
            TrackBuilder.FmWaterInfo deepest = default;
            bool any = false;
            for (int i = 0; i < 4; i++)
            {
                if (!WheelGrounded[i]) continue;
                Vector3 cp = WheelContactPoint[i];
                if (!tb.QueryFmWaterAt(cp.x, cp.z, out var info)) continue;
                float d = info.levelY - cp.y;
                if (d > maxD) { maxD = d; deepest = info; any = true; }
            }
            if (!any || maxD < 0.02f) { ClearWading(); return; }
            WadingDepthM = maxD;
            WadingFlowX = deepest.flowX; WadingFlowZ = deepest.flowZ;
            WadingSlope = deepest.slope;
            WadingCurrentMs = Mathf.Min(2.5f, 18f * Mathf.Sqrt(Mathf.Max(0f, deepest.slope)) * Mathf.Pow(maxD, 0.33f));
        }

        void ClearWading()
        {
            WadingDepthM = 0f; WadingFlowX = 0f; WadingFlowZ = 0f;
            WadingSlope = 0f; WadingCurrentMs = 0f;
        }

        void ApplyWadingDrag()
        {
            if (Rb == null || WadingDepthM <= 0.02f) return;
            float depth = WadingDepthM;
            float cd = 1f + 5f * SmoothStep01(0.55f, 0.80f, depth);
            float area = 1.75f * depth;
            Vector3 waterVel = new Vector3(WadingFlowX, 0f, WadingFlowZ) * WadingCurrentMs;
            Vector3 rel = waterVel - Rb.linearVelocity;
            rel.y = 0f;
            float relSpeed = rel.magnitude;
            if (relSpeed <= 0.01f) return;
            float forceMag = 0.5f * 1000f * cd * area * relSpeed * relSpeed;
            Rb.AddForce((rel / relSpeed) * forceMag, ForceMode.Force);
        }

        void FixedUpdate()
        {
            StepSimulation(Time.fixedDeltaTime);
        }

        /// <summary>
        /// Runs one game-facing physics tick (input, reverse, nitro, assists,
        /// VehicleSim step, telemetry). Public so batch tests can drive the
        /// complete facade in lockstep with Physics.Simulate.
        /// </summary>
        public void StepSimulation(float dt)
        {
            if (Sim == null || Rb == null) return;
            VehicleSimConfig cfg = Sim.config;
            if (cfg == null) return;

            // River/lake wading: depth comes from the previous tick's wheel
            // contacts (level minus actual terrain contact, so bridges are dry).
            UpdateWading();

            // Spec 10 weather: ramp this car's sim config toward the game-wide
            // rain state (GameManager.G toggles it). mu *= 1 - wetness*0.3 and
            // aquaplaning engage per water depth inside the tire model.
            if (!Mathf.Approximately(cfg.wetness, GameManager.RainWetness))
                cfg.wetness = Mathf.MoveTowards(cfg.wetness, GameManager.RainWetness, dt * 0.5f);

            bool controls = ControlsEnabled;
            bool canDrive = controls && !Rb.isKinematic;
            VehicleInputState state = _input != null ? _input.State : default;

            float throttle = canDrive ? Mathf.Clamp01(state.Throttle) : 0f;
            float brake = canDrive ? (state.FrontBrake ? 1f : 0f) : 1f;
            float steer = canDrive ? Mathf.Clamp(state.Steer, -1f, 1f) : 0f;
            bool handbrake = canDrive && (state.Handbrake || state.RearBrake);
            bool nitroKey = canDrive && state.Nitro;
            float L = Mathf.Max(0.05f, worldScale);

            // Reverse: hold S at rest (or rolling slowly forward) to select R.
            // Once in reverse, S becomes the accelerator and W cancels reverse.
            float localVz = transform.InverseTransformDirection(Rb.linearVelocity).z;
            bool sHeld = canDrive && state.FrontBrake && !state.Handbrake;
            if (_reversing)
            {
                if (!sHeld || throttle > 0.05f) _reversing = false;
            }
            else if (sHeld && localVz < 0.2f * L)
            {
                _reversing = true;
            }
            if (_reversing)
            {
                throttle = localVz > -9f * L ? 1f : 0f;
                brake = 0f;
            }

            // Deep water (> 0.72 m) stalls forward drive; reverse stays weakly
            // available so the driver can back out, and R still returns to road.
            if (WadingDepthM > 0.62f)
            {
                if (_reversing)
                {
                    WadingThrottleCut = 0f;
                    throttle *= 0.5f;
                }
                else
                {
                    float cut = SmoothStep01(0.62f, 0.78f, WadingDepthM);
                    WadingThrottleCut = cut;
                    throttle *= 1f - cut;
                }
            }

            // Nitro: one charge burns for 4 seconds and adds engine torque.
            if (nitroKey && WadingDepthM <= 0.62f && _nitroTime <= 0f && _nitroCharges > 0 && throttle > 0.05f)
            {
                _nitroCharges--;
                _nitroTime = 4f;
            }
            if (_nitroTime > 0f) _nitroTime = Mathf.Max(0f, _nitroTime - dt);
            cfg.nitroTorqueMultiplier = _nitroTime > 0f ? 1.35f : 1f;

            int shift = _pendingShift;
            _pendingShift = 0;
            if (_reversing && GearIndex > -1) shift = -1;
            else if (!_reversing && !ManualGears && GearIndex < 1) shift = 1;
            cfg.autoShift = !ManualGears;

            Sim.AssistsSubsystem.absEnabled = AbsOn;
            Sim.AssistsSubsystem.tcsEnabled = TcsOn;
            Sim.AssistsSubsystem.escEnabled = StabilityOn && !handbrake;

            Sim.InputSubsystem.useScriptedInput = true;
            Sim.InputSubsystem.scriptedCommand = new VehicleInputCommand
            {
                throttle = throttle,
                brake = brake,
                steer = steer,
                handbrake = handbrake,
                shift = shift,
            };
            _throttle = throttle;

            ApplyPreStepForces(dt);
            Sim.StepPhysics(dt);
            UpdateTelemetryFromSim();
        }

        void UpdateTelemetryFromSim()
        {
            if (Sim == null || Sim.Wheels == null) return;
            VehicleSimConfig cfg = Sim.config;
            for (int i = 0; i < 4; i++)
            {
                WheelSimState w = Sim.Wheels[i];
                WheelGrounded[i] = w.grounded;
                WheelForwardSlip[i] = w.kappaRaw;
                WheelSidewaysSlip[i] = w.alphaRaw;
                SuspensionTravel[i] = cfg != null ? Mathf.Max(0f, cfg.maxTravelM - w.compression) : 0f;
                WheelSurfaces[i] = w.grounded ? ToLegacySurface(w.surface) : SurfaceType.DryAsphalt;
                WheelSurfaceSim[i] = w.surface;
                WheelLoadN[i] = w.fz;
                WheelContactPoint[i] = w.hitPoint;
                WheelContactNormal[i] = w.hitNormal;
                WheelSteerAngleDeg[i] = w.steerAngleRad * Mathf.Rad2Deg;
                WheelOmega[i] = w.omega;
            }
        }

        static SurfaceType ToLegacySurface(VehicleSimSurfaceType t)
        {
            switch (t)
            {
                case VehicleSimSurfaceType.WetAsphalt: return SurfaceType.WetAsphalt;
                case VehicleSimSurfaceType.Gravel: return SurfaceType.Gravel;
                case VehicleSimSurfaceType.Dirt: return SurfaceType.Dirt;
                case VehicleSimSurfaceType.Grass: return SurfaceType.Grass;
                case VehicleSimSurfaceType.Mud: return SurfaceType.Mud;
                default: return SurfaceType.DryAsphalt;
            }
        }

        void LateUpdate()
        {
            if (Sim == null || SimConfig == null) return;
            if (visualRoot != null)
            {
                // Wheels are positioned independently from the physics contact
                // below, so an extra body drop double-counts the suspension and
                // pushes the arches onto the tires. (The old -0.1867*L constant
                // was tuned at 0.375x with WheelColliders.) Keep the body at its
                // authored height; only the impact jiggle offsets it.
                float bodyDropY = 0f;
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
                else
                {
                    visualRoot.localPosition = new Vector3(0f, bodyDropY, 0f);
                    visualRoot.localRotation = Quaternion.identity;
                }
            }

            if (steerPivots == null || steerPivots.Length < 4) return;
            VehicleSimConfig cfg = SimConfig;
            float dt = Time.deltaTime;
            for (int i = 0; i < 4; i++)
            {
                var pivot = steerPivots[i];
                if (pivot == null) continue;
                WheelSimState w = Sim.Wheels[i];

                _visualSpinVel[i] = Mathf.Lerp(_visualSpinVel[i], w.omega * Mathf.Rad2Deg, 1f - Mathf.Exp(-18f * dt));
                _spinDeg[i] = Mathf.Repeat(_spinDeg[i] + _visualSpinVel[i] * dt, 360f);
                _visualSteer[i] = Mathf.LerpAngle(_visualSteer[i], w.steerAngleRad * Mathf.Rad2Deg, 1f - Mathf.Exp(-18f * dt));

                float targetComp = w.grounded ? w.compression : _restComp[i];
                _visualComp[i] = Mathf.Lerp(_visualComp[i], targetComp, 1f - Mathf.Exp(-12f * dt));

                Vector3 mountLocal = cfg.GetMountLocalPosition(i);
                if (_hasAuthoredWheels)
                {
                    // Keep the wheel at its authored (asymmetric) X/Z so it stays
                    // centred in its body arch; only the Y follows suspension.
                    // The pivot is a child of visualRoot (which carries CarScale
                    // 0.85), so its authored local position is in model units:
                    // place it through the visualRoot frame, not the car root
                    // (the root frame put every wheel at 1/0.85 = 17.6 % wider
                    // track, outside the fenders). Suspension travel comes from
                    // the sim in world metres and is converted to model units.
                    Transform frame = visualRoot != null ? visualRoot : transform;
                    float frameScaleY = Mathf.Abs(frame.lossyScale.y) > 0.0001f ? Mathf.Abs(frame.lossyScale.y) : 1f;
                    float centerY = _authoredWheelLocal[i].y + (_visualComp[i] - _restComp[i]) / frameScaleY;
                    pivot.position = frame.TransformPoint(new Vector3(_authoredWheelLocal[i].x, centerY, _authoredWheelLocal[i].z));
                    pivot.rotation = frame.rotation * Quaternion.Euler(0f, _visualSteer[i], 0f);
                }
                else
                {
                    float centerY = mountLocal.y - Mathf.Max(0f, cfg.maxTravelM - _visualComp[i]);
                    pivot.position = transform.TransformPoint(new Vector3(mountLocal.x, centerY, mountLocal.z));
                    pivot.rotation = transform.rotation * Quaternion.Euler(0f, _visualSteer[i], 0f);
                }

                if (spinPivots != null && i < spinPivots.Length && spinPivots[i] != null)
                    spinPivots[i].localRotation = Quaternion.Euler(_spinDeg[i], 0f, 0f);

                if (wheelMeshes != null && i < wheelMeshes.Length && wheelMeshes[i] != null)
                {
                    wheelMeshes[i].position = pivot.position;
                    wheelMeshes[i].rotation = pivot.rotation * Quaternion.Euler(_spinDeg[i], 0f, 0f);
                }
            }
        }

        public string BuildTelemetryText()
        {
            var sb = new StringBuilder();
            float kmh = SpeedKmh;
            sb.AppendLine($"Speed {kmh:0} km/h ({kmh * 0.621f:0} mph)   Gear {GearIndex}   RPM {EngineRpmLive:0}");
            float steerAvg = 0.5f * (WheelSteerAngleDeg[0] + WheelSteerAngleDeg[1]);
            sb.AppendLine($"Throttle {_throttle:0.00}  Steer {steerAvg:0.0} deg  Yaw {(Rb != null ? Rb.angularVelocity.y * Mathf.Rad2Deg : 0f):0} deg/s");
            sb.AppendLine($"ABS {(AbsOn ? "on" : "off")}{(AbsActiveLast ? " *ACTIVE*" : "")}  TCS {(TcsOn ? "on" : "off")}{(TcsActiveLast ? " *ACTIVE*" : "")}  ESC {(StabilityOn ? "on" : "off")}{(Sim != null && Sim.AssistsSubsystem != null && Sim.AssistsSubsystem.EscActive ? " *ACTIVE*" : "")}");
            for (int i = 0; i < 4; i++)
            {
                string surf = WheelGrounded[i] ? VehicleSimSurface.Get(WheelSurfaceSim[i]).DisplayName : "AIR";
                sb.AppendLine($"{WheelIndex.Names[i]}: {surf}  slipLon {WheelForwardSlip[i]:0.00}  ang {WheelSidewaysSlip[i] * Mathf.Rad2Deg:0.0}deg  load {WheelLoadN[i]:0}N");
            }
            return sb.ToString();
        }
    }
}
