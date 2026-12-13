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

            // Corner speed from the tightest curvature in the next ~45 m.
            float worst = 0f;
            float curvAhead = 0f;
            for (int k = 1; k <= 3; k++)
            {
                var fr = Track.FrameAt(Distance + 12f * k);
                if (k == 1) curvAhead = fr.Curvature;
                if (Mathf.Abs(fr.Curvature) > Mathf.Abs(worst)) worst = fr.Curvature;
            }
            var here = Track.FrameAt(Distance);
            float gripA = Mathf.Max(Def != null ? Def.grip : 1f, 0.5f) * 1.20f; // matches player tyre +20% mu
            float cornerSpeed = Mathf.Abs(worst) > 0.001f
                ? Mathf.Sqrt(gripA * 11f / Mathf.Abs(worst))
                : float.MaxValue;
            float top = (Def != null ? Def.topSpeed : 60f) * Skill;
            float target = Mathf.Min(top, cornerSpeed);
            target = Mathf.Max(target, 9f);

            float accel = Def != null ? Def.accel * 0.8f : 7f;
            float brake = (Def != null ? Def.brake : 24f) * 0.8f;
            Speed = Speed < target
                ? Mathf.Min(target, Speed + accel * dt)
                : Mathf.Max(target, Speed - brake * dt);

            Distance += Speed * dt;
            // Sprint: park at the finish (B) instead of wrapping to the start.
            if (Track.IsSprint && Distance >= Track.Length) { Distance = Track.Length; Speed = 0f; }

            // Racing line: lean into the corner (curvature sign = inside), plus a slow weave for life.
            float hw = here.HalfWidth;
            float targetLane = Mathf.Clamp(curvAhead * 260f, -1f, 1f) * 0.5f * hw * Track.Def.aiLine
                               + Mathf.Sin(Distance * 0.008f + _phase) * 1.1f;
            targetLane = Mathf.Clamp(targetLane, -hw * 0.72f, hw * 0.72f);
            Lane = Mathf.Lerp(Lane, targetLane, 1f - Mathf.Exp(-1.2f * dt));

            Place(dt);
        }

        void Place(float dt)
        {
            var fr = Track.FrameAt(Distance);
            Vector3 pos = fr.Position + fr.Right * Lane;
            pos.y += 0.02f;
            Built.Root.transform.position = pos;
            Built.Root.transform.rotation = Quaternion.LookRotation(fr.Forward, Vector3.up);

            if (dt > 0f && Built.WheelRadius > 0.01f)
                _spinDeg += Speed / Built.WheelRadius * Mathf.Rad2Deg * dt;
            float steer = Mathf.Clamp(Mathf.Atan(_wheelbase * fr.Curvature) * Mathf.Rad2Deg, -32f, 32f);
            for (int i = 0; i < 4; i++)
                Built.SetWheelVisual(i, i < 2 ? steer : 0f, _spinDeg);
        }
    }
}
