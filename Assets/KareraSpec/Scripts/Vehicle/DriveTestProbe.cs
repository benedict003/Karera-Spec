using System.IO;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Scripted handling drive test for the built player (-driveTest command
    /// line flag). GameManager adds this component and starts Free Drive
    /// automatically; once controls are enabled it holds throttle, steering,
    /// handbrake and brake inputs through VehicleInput and logs DRIVETEST
    /// telemetry + a PASS/FAIL summary, then quits. Normal play never adds it.
    /// </summary>
    public class DriveTestProbe : MonoBehaviour
    {
        public GameManager Manager;

        const float EndTime = 9.2f;

        VehicleController _ctrl;
        VehicleInput _input;
        Rigidbody _rb;
        bool _active, _finished;
        float _t;
        float _logT;
        Vector3 _lastPos;
        bool _teleported;
        bool _brakeStopped;
        float _brakeMinSpeed = float.MaxValue;
        float _startSpeedKmh;
        float _brakeStartSpeed;
        float _brakeEndSpeed;

        // Per-phase stats: 0 straight, 1 right steer, 2 left steer,
        // 3 handbrake, 4 countersteer recovery, 5 brake.
        const int PhaseCount = 6;
        readonly float[] _maxRoll = new float[PhaseCount];
        readonly float[] _maxBeta = new float[PhaseCount];
        readonly float[] _maxYaw = new float[PhaseCount];
        readonly float[] _minUp = new float[PhaseCount];
        readonly float[] _groundSum = new float[PhaseCount];
        readonly int[] _samples = new int[PhaseCount];
        readonly float[] _speedStart = new float[PhaseCount];
        readonly float[] _speedEnd = new float[PhaseCount];
        readonly float[] _betaEnd = new float[PhaseCount];

        static readonly string[] PhaseNames =
            { "straight", "steer_right", "steer_left", "handbrake", "recover", "brake" };

        int PhaseAt(float t)
        {
            if (t < 3.0f) return 0;
            if (t < 3.9f) return 1;
            if (t < 4.8f) return 2;
            if (t < 5.7f) return 3;
            if (t < 7.0f) return 4;
            return 5;
        }

        StreamWriter _file;
        float _heartbeatT;

        void Start()
        {
            for (int i = 0; i < PhaseCount; i++) _minUp[i] = 1f;
            Application.runInBackground = true;
            try
            {
                string dir = Path.Combine(Application.dataPath, "../Logs");
                Directory.CreateDirectory(dir);
                _file = new StreamWriter(Path.Combine(dir, "drivetest-probe.log"), false) { AutoFlush = true };
                _file.WriteLine("[DRIVETESTPROBE] start args=" + string.Join(" ", System.Environment.GetCommandLineArgs()));
            }
            catch (System.Exception e) { Debug.LogWarning("[DRIVETESTPROBE] file log failed: " + e.Message); }
        }

        void OnDestroy()
        {
            if (_file != null) { _file.Flush(); _file.Dispose(); _file = null; }
        }

        void Write(string msg)
        {
            Debug.Log(msg);
            if (_file != null) _file.WriteLine(msg);
        }

        void ApplyPhase(int phase)
        {
            if (_input == null) return;
            _input.driveTestScripted = true;
            switch (phase)
            {
                case 0: // held throttle, straight
                    _input.driveTestThrottle = 0.75f; _input.driveTestSteerRaw = 0f;
                    _input.driveTestHandbrake = false; _input.driveTestFrontBrake = false; break;
                case 1: // throttle + steer right
                    _input.driveTestThrottle = 0.45f; _input.driveTestSteerRaw = 0.18f;
                    _input.driveTestHandbrake = false; _input.driveTestFrontBrake = false; break;
                case 2: // throttle + steer left
                    _input.driveTestThrottle = 0.45f; _input.driveTestSteerRaw = -0.18f;
                    _input.driveTestHandbrake = false; _input.driveTestFrontBrake = false; break;
                case 3: // handbrake slide initiation
                    _input.driveTestThrottle = 0.60f; _input.driveTestSteerRaw = 0.25f;
                    _input.driveTestHandbrake = true; _input.driveTestFrontBrake = false; break;
                case 4: // countersteer recovery
                    _input.driveTestThrottle = 0.35f; _input.driveTestSteerRaw = -0.30f;
                    _input.driveTestHandbrake = false; _input.driveTestFrontBrake = false; break;
                default: // full brake; once stopped, hold with handbrake
                    // (S also selects reverse at a standstill in this game).
                    _input.driveTestThrottle = 0f; _input.driveTestSteerRaw = 0f;
                    _input.driveTestHandbrake = _brakeStopped;
                    _input.driveTestFrontBrake = !_brakeStopped; break;
            }
        }

        void Update()
        {
            if (_finished) return;
            _heartbeatT -= Time.deltaTime;
            if (_heartbeatT <= 0f)
            {
                _heartbeatT = 1f;
                var c = _ctrl != null ? _ctrl : (Manager != null ? Manager.PlayerCtrl : null);
                Write($"[DRIVETESTPROBE] beat active={_active} t={_t:F2} mgr={(Manager != null)} ctrl={(c != null)} " +
                      $"controls={(c != null && c.ControlsEnabled)} gameState={(Manager != null ? Manager.DebugStateName : "?")} " +
                      $"dt={Time.deltaTime:F4} ts={Time.timeScale:F2} fin={_finished}");
            }
            if (!_active)
            {
                if (Manager == null) return;
                var pc = Manager.PlayerCtrl;
                if (pc == null || !pc.ControlsEnabled) return;
                _ctrl = pc;
                _input = _ctrl.GetComponent<VehicleInput>();
                _rb = _ctrl.GetComponent<Rigidbody>();
                Write($"[DRIVETESTPROBE] init input={(_input != null)} rb={(_rb != null)}");
                if (_input == null || _rb == null) { _ctrl = null; return; }
                _active = true;
                _t = 0f;
                _brakeStopped = false;
                _brakeMinSpeed = float.MaxValue;
                _startSpeedKmh = _ctrl.DisplaySpeedKmh;
                _lastPos = _ctrl.transform.position;
            }
            if (!_active) return;

            int phase = PhaseAt(_t);
            ApplyPhase(phase);

            var tr = _ctrl.transform;
            Vector3 lv = tr.InverseTransformDirection(_rb.linearVelocity);
            float betaDeg = Mathf.Atan2(lv.x, Mathf.Max(Mathf.Abs(lv.z), 0.01f)) * Mathf.Rad2Deg;
            float rollDeg = Mathf.Asin(Mathf.Clamp(tr.right.y, -1f, 1f)) * Mathf.Rad2Deg;
            float yawDeg = _rb.angularVelocity.y * Mathf.Rad2Deg;
            float upY = tr.up.y;
            int grounded = 0;
            for (int i = 0; i < 4; i++) if (_ctrl.WheelGrounded[i]) grounded++;
            float speedDisp = _ctrl.DisplaySpeedKmh;
            float speedWorld = _ctrl.SpeedKmh;

            if (_samples[phase] == 0) _speedStart[phase] = speedWorld;
            _speedEnd[phase] = speedWorld;
            _betaEnd[phase] = betaDeg;
            _maxRoll[phase] = Mathf.Max(_maxRoll[phase], Mathf.Abs(rollDeg));
            // Straight phase: ignore the standing-start launch transient and
            // measure slip/yaw once rolling (> 2 km/h world); minUp and wheel
            // contact still cover the whole phase.
            if (phase != 0 || speedWorld > 2.0f)
            {
                _maxBeta[phase] = Mathf.Max(_maxBeta[phase], Mathf.Abs(betaDeg));
                _maxYaw[phase] = Mathf.Max(_maxYaw[phase], Mathf.Abs(yawDeg));
            }
            if (phase == 5)
            {
                _brakeMinSpeed = Mathf.Min(_brakeMinSpeed, speedWorld);
                if (!_brakeStopped && speedWorld <= 0.3f) _brakeStopped = true;
            }
            _minUp[phase] = Mathf.Min(_minUp[phase], upY);
            _groundSum[phase] += grounded;
            _samples[phase]++;

            if (_logT <= 0f)
            {
                _logT = 0.25f;
                Write($"[DRIVETESTLOG] t={_t:F2} phase={PhaseNames[phase]} thr={_input.driveTestThrottle:F2} " +
                          $"steerRaw={_input.driveTestSteerRaw:F2} hb={(_input.driveTestHandbrake ? 1 : 0)} " +
                          $"kmh={speedDisp:F0} worldKmh={speedWorld:F1} gear={_ctrl.GearIndex} rpm={_ctrl.EngineRpmLive:F0} " +
                          $"beta={betaDeg:F1} roll={rollDeg:F1} yaw={yawDeg:F0} up={upY:F2} ground={grounded}/4 " +
                          $"pos={tr.position.x:F1},{tr.position.y:F1},{tr.position.z:F1}");
            }
            _logT -= Time.deltaTime;

            // Detect an automatic return-to-road teleport or physics jump.
            Vector3 pos = tr.position;
            float stepDist = Vector3.Distance(pos, _lastPos);
            if (stepDist > 2.5f && Time.deltaTime > 0.0001f)
            {
                _teleported = true;
                Write($"[DRIVETESTLOG] position jump {stepDist:F2} m at t={_t:F2} phase={PhaseNames[phase]}");
            }
            _lastPos = pos;

            _t += Time.deltaTime;
            if (_t >= EndTime)
            {
                _finished = true;
                _brakeStartSpeed = _speedStart[5];
                _brakeEndSpeed = _speedEnd[5];
                _input.driveTestThrottle = 0f;
                _input.driveTestSteerRaw = 0f;
                _input.driveTestHandbrake = false;
                _input.driveTestFrontBrake = false;
                _input.driveTestScripted = false;
                LogSummary();
                Write("[DRIVETESTPROBE] quitting");
                Application.Quit();
            }
        }

        void LogSummary()
        {
            Write("[DRIVETEST] ===== SUMMARY =====");
            for (int i = 0; i < PhaseCount; i++)
            {
                float avgG = _samples[i] > 0 ? _groundSum[i] / _samples[i] : 0f;
                Write($"[DRIVETEST] phase={PhaseNames[i]} samples={_samples[i]} speedWorldKmh={_speedStart[i]:F1}->{_speedEnd[i]:F1} " +
                          $"maxRoll={_maxRoll[i]:F1} maxBeta={_maxBeta[i]:F1} maxYaw={_maxYaw[i]:F0} minUp={_minUp[i]:F2} avgGround={avgG:F2}/4");
            }
            float straightGround = _samples[0] > 0 ? _groundSum[0] / _samples[0] : 0f;
            bool straightOk = straightGround >= 3.75f && _maxRoll[0] <= 10f && _minUp[0] >= 0.94f
                              && _maxBeta[0] <= 8f && (_speedEnd[0] - _speedStart[0]) > 1.5f;
            bool steerOk = _maxYaw[1] >= 8f && _maxYaw[2] >= 8f
                           && _minUp[1] >= 0.90f && _minUp[2] >= 0.90f
                           && (_groundSum[1] / Mathf.Max(1, _samples[1])) >= 3.0f
                           && (_groundSum[2] / Mathf.Max(1, _samples[2])) >= 3.0f;
            bool hbOk = _maxBeta[3] >= 6f && _minUp[3] >= 0.85f
                        && (_groundSum[3] / Mathf.Max(1, _samples[3])) >= 2.5f;
            bool recoverOk = _minUp[4] >= 0.85f
                             && (Mathf.Abs(_betaEnd[4]) <= Mathf.Max(6f, _maxBeta[3] * 0.75f) || _maxYaw[4] >= 5f);
            bool brakeOk = _brakeStopped && _brakeEndSpeed <= 0.6f && _minUp[5] >= 0.85f;
            bool noTeleport = !_teleported;
            bool pass = straightOk && steerOk && hbOk && recoverOk && brakeOk && noTeleport;
            Write($"[DRIVETEST] CHECK straight={straightOk} steer={steerOk} handbrake={hbOk} recover={recoverOk} " +
                      $"brake={brakeOk} (world km/h {_brakeStartSpeed:F1}->{_brakeEndSpeed:F1}, min {_brakeMinSpeed:F1}, stopped={_brakeStopped}) noTeleport={noTeleport}");
            Write($"[DRIVETEST] RESULT {(pass ? "PASS" : "FAIL")}");
        }
    }
}
