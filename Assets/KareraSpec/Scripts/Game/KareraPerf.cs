using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Dev diagnostics for stutter / performance work, enabled only by the
    /// `-perf` command line flag. When disabled (normal play) every entry
    /// point is a single static bool check, so it costs nothing.
    ///
    /// `-perf` adds PerfProbe (frame-time percentiles, hitch list, GC counts
    /// per 5 s window) and makes TrackBuilder record per-build costs
    /// (cell rebuild phases, grass rebuild, collider cook) as timestamped
    /// events, so each slow frame can be matched to the work that caused it.
    /// `-tour [seconds]` adds TourProbe: drives the player car along the
    /// FullMap road-trip route so streaming (LOD swaps, grass tiers) runs
    /// like a real drive, then quits.
    /// </summary>
    public static class KareraPerf
    {
        public static readonly bool Enabled =
            System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-perf") >= 0;

        public struct Event
        {
            public float t;
            public string text;
        }

        static readonly List<Event> _events = new List<Event>();

        public static void Add(string text)
        {
            if (!Enabled) return;
            _events.Add(new Event { t = Time.unscaledTime, text = text });
        }

        public static void Drain(List<Event> into)
        {
            for (int i = 0; i < _events.Count; i++) into.Add(_events[i]);
            _events.Clear();
        }

        /// <summary>Milliseconds timestamp on the same clock as Time.unscaledTime.</summary>
        public static double Now() => Time.realtimeSinceStartupAsDouble * 1000.0;
    }

    /// <summary>
    /// Frame-time recorder (`-perf`). Logs one PERF win line per 5 s window
    /// (avg/p50/p95/p99/max frame ms, hitch counts, GC collections, memory)
    /// plus the slowest frames of the window with the streaming event that
    /// ran during them.
    /// </summary>
    public class PerfProbe : MonoBehaviour
    {
        const float WindowSec = 5f;
        readonly List<float> _dts = new List<float>(4096);
        readonly List<KareraPerf.Event> _events = new List<KareraPerf.Event>(64);
        int _gc0, _gc1, _gc2;
        float _winStart = -1f;
        float _last = -1f;
        long _memStart;

        void Start()
        {
            _gc0 = GC.CollectionCount(0);
            _gc1 = GC.CollectionCount(1);
            _gc2 = GC.CollectionCount(2);
            _memStart = GC.GetTotalMemory(false);
            _winStart = Time.unscaledTime;
            _last = _winStart;
        }

        void Update()
        {
            float now = Time.unscaledTime;
            float dt = now - _last;
            _last = now;
            if (dt > 0f) _dts.Add(dt);
            if (now - _winStart >= WindowSec) LogWindow(now);
        }

        void LogWindow(float now)
        {
            int n = _dts.Count;
            float elapsed = Mathf.Max(now - _winStart, 0.001f);
            if (n > 0)
            {
                _dts.Sort();
                int over33 = 0, over50 = 0, over100 = 0;
                double sum = 0.0;
                for (int i = 0; i < n; i++)
                {
                    float d = _dts[i];
                    sum += d;
                    if (d > 0.0334f) over33++;
                    if (d > 0.050f) over50++;
                    if (d > 0.100f) over100++;
                }
                float p50 = _dts[n / 2] * 1000f;
                float p95 = _dts[Mathf.Min(n - 1, (int)(n * 0.95f))] * 1000f;
                float p99 = _dts[Mathf.Min(n - 1, (int)(n * 0.99f))] * 1000f;
                float max = _dts[n - 1] * 1000f;
                int g0 = GC.CollectionCount(0) - _gc0;
                int g1 = GC.CollectionCount(1) - _gc1;
                int g2 = GC.CollectionCount(2) - _gc2;
                long mem = GC.GetTotalMemory(false);
                Debug.Log($"PERF win t={_winStart:0.0}-{now:0.0} frames={n} fps={n / elapsed:0.0} " +
                          $"avg={sum / n * 1000.0:0.0} p50={p50:0.0} p95={p95:0.0} p99={p99:0.0} max={max:0.0} " +
                          $"over33={over33} over50={over50} over100={over100} gc={g0}/{g1}/{g2} " +
                          $"mem={(mem - _memStart) / 1048576.0:+0.0;-0.0;0.0}MB");
                _gc0 = GC.CollectionCount(0); _gc1 = GC.CollectionCount(1); _gc2 = GC.CollectionCount(2);
                _memStart = mem;
                // Slowest 3 frames with any streaming event that ran around them.
                for (int k = 0; k < 3 && n - 1 - k >= 0; k++)
                {
                    float d = _dts[n - 1 - k];
                    if (d < 0.0334f) break;
                    Debug.Log($"PERF slow winStart={_winStart:0.0} rank={k + 1} frameMs={d * 1000f:0.0}");
                }
            }
            KareraPerf.Drain(_events);
            for (int i = 0; i < _events.Count; i++)
                Debug.Log($"PERF ev t={_events[i].t:0.000} {_events[i].text}");
            _events.Clear();
            _dts.Clear();
            _winStart = now;
        }
    }

    /// <summary>
    /// `-tour [seconds]`: moves the player car along the FullMap road-trip
    /// route at a steady world speed (24 m/s) after the countdown, so LOD
    /// transitions and grass tier rebuilds happen like in a real drive. Logs
    /// PERF tour position lines and quits when the time is up.
    /// </summary>
    public class TourProbe : MonoBehaviour
    {
        GameManager _m;
        TrackProfile _profile;
        TrackBuilder _tb;
        Rigidbody _rb;
        VehicleController _ctrl;
        float _seconds = 60f;
        float _speed = 24f;
        float _s;
        float _t;
        bool _moving;
        float _waitStart = -1f;
        float _logT;

        public void Init(float seconds, float speed)
        {
            _seconds = Mathf.Max(5f, seconds);
            _speed = speed;
            enabled = true;
        }

        void Update()
        {
            if (_m == null) _m = GetComponent<GameManager>();
            if (_profile == null)
            {
                _profile = _m != null ? _m.CurrentProfile : null;
                _tb = _m != null ? _m.GetComponent<TrackBuilder>() : null;
                if (_profile == null || _tb == null) return;
            }
            if (!_moving)
            {
                // Wait for the countdown to finish and the near cells to settle
                // (at most 12 s after "Racing") so boot streaming is excluded.
                if (_m.PlayerRoot == null || _m.PlayerCtrl == null) return;
                if (_m.DebugStateName != "Racing") return;
                if (_waitStart < 0f)
                {
                    _waitStart = Time.unscaledTime;
                    _rb = _m.PlayerRoot.GetComponent<Rigidbody>();
                    _ctrl = _m.PlayerCtrl;
                    Vector3 p = _m.PlayerRoot.position;
                    float bestD = float.MaxValue, bestS = 0f;
                    for (int i = 0; i < _profile.Count; i += 2)
                    {
                        float dx = _profile.Points[i].x - p.x, dz = _profile.Points[i].z - p.z;
                        float d = dx * dx + dz * dz;
                        if (d < bestD) { bestD = d; bestS = i * _profile.Ds; }
                    }
                    _s = bestS;
                }
                if (_tb.FullMapNearPendingCells > 0 && Time.unscaledTime - _waitStart < 12f) return;
                _moving = true;
                _logT = 0f;
                Debug.Log($"PERF tour start s={_s:0.0} pos={_m.PlayerRoot.position.x:0.0},{_m.PlayerRoot.position.z:0.0} speed={_speed:0.0}");
            }
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            _t += dt;
            _s = _profile.Wrap(_s + _speed * dt);
            var fr = _profile.FrameAt(_s);
            var ahead = _profile.FrameAt(_s + 3f);
            Vector3 pos = fr.Position;
            pos.y = fr.Position.y + 0.06f;
            Vector3 fwd = ahead.Position - fr.Position;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = fr.ForwardXZ;
            var tr = _m.PlayerRoot;
            if (_rb != null) _rb.isKinematic = true;
            if (_ctrl != null) _ctrl.ControlsEnabled = false;
            tr.position = pos;
            tr.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up);
            _logT -= dt;
            if (_logT <= 0f)
            {
                _logT = 5f;
                Debug.Log($"PERF tour t={_t:0.0} s={_s:0.0} pos={pos.x:0.0},{pos.y:0.0},{pos.z:0.0} cell={_tb.FullMapLoadedCells} pending={_tb.FullMapPendingCells} nearPending={_tb.FullMapNearPendingCells}");
            }
            if (_t >= _seconds)
            {
                Debug.Log($"PERF tour done t={_t:0.0} s={_s:0.0}");
                enabled = false;
                Application.Quit();
            }
        }
    }
}
