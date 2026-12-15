using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Spline-following AI car (the Unity twin of the web lane-space bots):
    /// distance-based, brakes for curvature ahead, drifts toward the inside
    /// of corners, visual-only body (no physics — no pile-ups, always on line).
    /// </summary>
    public class BotDriver : MonoBehaviour
    {
        public TrackProfile Track;
        public TrackBuilder Builder; // set by GameManager; Full Map lifted-surface query
        public BuiltCar Built;
        public CarDef Def;
        public string DriverName;
        public float Skill = 0.92f;      // fraction of def.topSpeed
        public float Distance;           // unwrapped metres from the start line (negative = behind it)
        public float Speed;
        public float Lane;               // lateral offset metres (signed, + = right of centreline)

        float _phase;
        float _spinDeg;
        float _wheelbase = 2.7f;

        public float RaceDistance => Distance;

        public void Init(TrackProfile track, BuiltCar built, CarDef def, string driverName, float startDistance, float skill, float phase)
        {
            Track = track;
            Built = built;
            Def = def;
            DriverName = driverName;
            Distance = startDistance;
            Skill = skill;
            _phase = phase;
            Lane = Mathf.Sin(phase) * 1.5f;
            if (built != null && built.WheelPositions != null && built.WheelPositions.Length >= 4)
                _wheelbase = Mathf.Abs(built.WheelPositions[0].z - built.WheelPositions[2].z);
            Speed = 0f;
            Place(0f);
        }

        void Update()
        {
            if (Track == null || Built == null || Built.Root == null) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            var here = Track.FrameAt(Distance);
            float accel = Def != null ? Def.accel * 0.8f : 7f;
            float brake = (Def != null ? Def.brake : 24f) * 0.8f;
            float gripA = Mathf.Max(Def != null ? Def.grip : 1f, 0.5f) * 1.20f; // matches player tyre +20% mu
            float top = (Def != null ? Def.topSpeed : 60f) * Skill;

            // Braking-aware target speed: scan the curvature profile ahead
            // (every ~2 m out to braking distance + margin) and for each
            // candidate corner require v^2 <= vCorner^2 + 2*brake*d. This
            // replaces the old 3-sample/36 m check, which let bots arrive at
            // junctions far too hot and then accelerate again mid-apex.
            float target = top;
            int ci = Mathf.RoundToInt(Track.Wrap(Distance) / Track.Ds);
            float look = Mathf.Clamp(Speed * Speed / (2f * Mathf.Max(brake, 0.01f)) + 15f, 30f, 160f);
            int stepsAhead = Mathf.Min(80, Mathf.CeilToInt(look / Track.Ds));
            for (int k = 2; k <= stepsAhead; k += 2)
            {
                int idx = Track.IsSprint ? Mathf.Clamp(ci + k, 0, Track.Count - 1)
                                         : ((ci + k) % Track.Count + Track.Count) % Track.Count;
                float c = Track.Curvature[idx];
                if (Mathf.Abs(c) < 0.001f) continue;
                float vCorner = Mathf.Sqrt(gripA * 11f / Mathf.Abs(c));
                float d = k * Track.Ds;
                float vReq = Mathf.Sqrt(vCorner * vCorner + 2f * brake * d);
                if (vReq < target) target = vReq;
                if (Track.IsSprint && ci + k >= Track.Count - 1) break;
            }
            target = Mathf.Max(target, 4f);

            Speed = Speed < target
                ? Mathf.Min(target, Speed + accel * dt)
                : Mathf.Max(target, Speed - brake * dt);

            Distance += Speed * dt;
            // Sprint: park at the finish (B) instead of wrapping to the start.
            if (Track.IsSprint && Distance >= Track.Length) { Distance = Track.Length; Speed = 0f; }

            // Racing line: lean into the corner (curvature sign = inside), plus a slow weave for life.
            // Curvature is read at a speed-dependent lookahead; the lean gain
            // saturates near R~70 m (not the old binary R260) and lateral
            // motion is rate-limited so the car is already settled at turn-in.
            float hw = here.HalfWidth;
            float laneLook = Mathf.Clamp(Speed * 0.8f, 10f, 40f);
            int li = Track.IsSprint ? Mathf.Clamp(ci + Mathf.RoundToInt(laneLook / Track.Ds), 0, Track.Count - 1)
                                    : ((ci + Mathf.RoundToInt(laneLook / Track.Ds)) % Track.Count + Track.Count) % Track.Count;
            float curvAhead = Track.Curvature[li];
            float weaveAmp = 1.1f * (1f - Mathf.Clamp01(Mathf.Abs(curvAhead) * 30f) * 0.8f);
            float targetLane = Mathf.Clamp(curvAhead * 70f, -1f, 1f) * 0.5f * hw * Track.Def.aiLine
                               + Mathf.Sin(Distance * 0.008f + _phase) * weaveAmp;
            targetLane = Mathf.Clamp(targetLane, -hw * 0.60f, hw * 0.60f); // centre offset: + car half-width (~0.9 m) must stay on the asphalt (was 0.72: tyres off-edge on narrow roads)
            float laneBefore = Lane;
            Lane = Mathf.Lerp(Lane, targetLane, 1f - Mathf.Exp(-1.2f * dt));
            float maxLatStep = 1.2f * dt;
            Lane = laneBefore + Mathf.Clamp(Lane - laneBefore, -maxLatStep, maxLatStep);

            Place(dt);
        }

        void Place(float dt)
        {
            var fr = Track.FrameAt(Distance);
            Vector3 pos = fr.Position + fr.Right * Lane;
            // Sit on the banked surface at this lane offset, roll with the
            // superelevation, and yaw along the offset path tangent (sampled
            // one wheelbase either side) instead of the centreline heading.
            pos.y += 0.02f - Lane * fr.BankSlope;
            // Full Map: ride the LIFTED road mesh, not the bare profile Y
            // (bots have no physics; an unlifted profile sinks them visibly
            // into the road wherever the terrain lift fires).
            if (Builder != null && Builder.IsFullMapTrack)
                pos.y = Builder.FullMapLiftedY(pos.x, pos.z, pos.y);
            var frA = Track.FrameAt(Distance - _wheelbase * 0.5f);
            var frB = Track.FrameAt(Distance + _wheelbase * 0.5f);
            var pA = frA.Position + frA.Right * Lane; pA.y -= Lane * frA.BankSlope;
            var pB = frB.Position + frB.Right * Lane; pB.y -= Lane * frB.BankSlope;
            Vector3 fwd = pB - pA;
            if (fwd.sqrMagnitude < 1e-4f) fwd = fr.Forward;
            var surfUp = Vector3.up + fr.Right * fr.BankSlope;
            Built.Root.transform.position = pos;
            Built.Root.transform.rotation = Quaternion.LookRotation(fwd, surfUp);

            if (dt > 0f && Built.WheelRadius > 0.01f)
                _spinDeg += Speed / Built.WheelRadius * Mathf.Rad2Deg * dt;
            float steer = Mathf.Clamp(Mathf.Atan(_wheelbase * fr.Curvature) * Mathf.Rad2Deg, -32f, 32f);
            for (int i = 0; i < 4; i++)
                Built.SetWheelVisual(i, i < 2 ? steer : 0f, _spinDeg);
        }
    }
}
