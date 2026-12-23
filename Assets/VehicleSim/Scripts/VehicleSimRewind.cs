using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 9 rewind: ring buffer storing position, rotation, velocity,
    /// angular velocity, each wheel omega, gear and steer every 0.1 s for 15 s.
    /// </summary>
    public class VehicleSimRewind : MonoBehaviour
    {
        struct Snapshot
        {
            public bool valid;
            public double time;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 velocity;
            public Vector3 angularVelocity;
            public float omega0, omega1, omega2, omega3;
            public int gear;
            public float engineOmega;
            public float steerRad;
        }

        Snapshot[] _buffer = new Snapshot[0];
        int _head;
        int _count;
        double _time;
        float _sinceRecord;
        bool _hasRecorded;

        public float IntervalSec => _intervalSec;
        public float DurationSec => _durationSec;
        public int Capacity => _buffer.Length;
        public int Count => _count;
        public double CurrentTime => _time;

        float _intervalSec = 0.1f;
        float _durationSec = 15f;

        public void Configure(VehicleSimConfig cfg)
        {
            _intervalSec = Mathf.Max(0.01f, cfg != null ? cfg.rewindIntervalSec : 0.1f);
            _durationSec = Mathf.Max(_intervalSec, cfg != null ? cfg.rewindDurationSec : 15f);
            Clear();
        }

        public void Clear()
        {
            int cap = Mathf.Max(2, Mathf.CeilToInt(_durationSec / _intervalSec) + 2);
            if (_buffer.Length != cap) _buffer = new Snapshot[cap];
            else for (int i = 0; i < _buffer.Length; i++) _buffer[i] = default;
            _head = 0;
            _count = 0;
            _time = 0.0;
            _sinceRecord = 0f;
            _hasRecorded = false;
        }

        /// <summary>Record at most one snapshot per interval (called at Step 10).</summary>
        public void Record(VehicleSimBody body, float dt)
        {
            if (body == null || body.Rb == null) return;
            if (_buffer.Length == 0) Configure(body.config);
            _time += dt;
            _sinceRecord += dt;
            if (_hasRecorded && _sinceRecord < _intervalSec) return;
            _sinceRecord = 0f;
            _hasRecorded = true;

            WheelSimState[] w = body.Wheels;
            var snap = new Snapshot
            {
                valid = true,
                time = _time,
                position = body.Rb.position,
                rotation = body.Rb.rotation,
                velocity = body.Rb.linearVelocity,
                angularVelocity = body.Rb.angularVelocity,
                omega0 = w[WheelIndex.FL].omega,
                omega1 = w[WheelIndex.FR].omega,
                omega2 = w[WheelIndex.RL].omega,
                omega3 = w[WheelIndex.RR].omega,
                gear = body.DrivetrainSubsystem != null ? body.DrivetrainSubsystem.Gear : 1,
                engineOmega = body.DrivetrainSubsystem != null ? body.DrivetrainSubsystem.EngineOmega : 0f,
                steerRad = body.SteeringSubsystem != null ? body.SteeringSubsystem.CurrentCenterSteerRad : 0f,
            };
            _buffer[_head] = snap;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length) _count++;
        }

        /// <summary>
        /// Restores the newest snapshot at least secondsBack old (clamped to the
        /// buffered history). Returns false when no history exists.
        /// </summary>
        public bool TryRestore(VehicleSimBody body, float secondsBack)
        {
            if (body == null || body.Rb == null || _count == 0) return false;
            double target = _time - Mathf.Max(0f, secondsBack);
            int best = -1;
            double bestTime = double.NegativeInfinity;
            double oldest = double.PositiveInfinity;
            int oldestIdx = -1;

            for (int n = 0; n < _count; n++)
            {
                int idx = (_head - 1 - n + _buffer.Length * 2) % _buffer.Length;
                if (!_buffer[idx].valid) continue;
                double t = _buffer[idx].time;
                if (t < oldest) { oldest = t; oldestIdx = idx; }
                if (t <= target + 1e-6 && t > bestTime) { bestTime = t; best = idx; }
            }
            if (best < 0) best = oldestIdx;
            if (best < 0) return false;

            Snapshot s = _buffer[best];
            Rigidbody rb = body.Rb;
            rb.position = s.position;
            rb.rotation = s.rotation;
            body.transform.SetPositionAndRotation(s.position, s.rotation);
            rb.linearVelocity = s.velocity;
            rb.angularVelocity = s.angularVelocity;

            WheelSimState[] w = body.Wheels;
            w[WheelIndex.FL].omega = s.omega0;
            w[WheelIndex.FR].omega = s.omega1;
            w[WheelIndex.RL].omega = s.omega2;
            w[WheelIndex.RR].omega = s.omega3;
            for (int i = 0; i < WheelIndex.Count; i++)
            {
                w[i].kappaF = 0f;
                w[i].alphaF = 0f;
                w[i].kappaRaw = 0f;
                w[i].alphaRaw = 0f;
                w[i].absPressure = 1f;
            }

            if (body.DrivetrainSubsystem != null)
                body.DrivetrainSubsystem.RestoreState(s.gear, s.engineOmega);
            if (body.SteeringSubsystem != null)
                body.SteeringSubsystem.RestoreState(s.steerRad);
            if (body.AssistsSubsystem != null)
                body.AssistsSubsystem.ResetState();

            _time = s.time;
            _sinceRecord = 0f;
            Physics.SyncTransforms();
            return true;
        }
    }
}
