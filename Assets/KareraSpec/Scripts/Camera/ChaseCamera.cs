using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Chase camera that rides on the car's smoothed heading only.
    /// It deliberately ignores body pitch/roll (suspension squat under
    /// throttle, dive under braking) and smooths position, height and look
    /// target with critically-damped SmoothDamp — no bobbing or judder.
    /// Podium mode is a slow orbit for menu/garage.
    /// </summary>
    public class ChaseCamera : MonoBehaviour
    {
        public enum CamMode { Chase, PodiumOrbit }

        public Transform target;
        public Vector3 offset = new Vector3(0f, 3.2f, -8.5f);
        public float positionDamp = 6f;   // legacy field (kept for scene compatibility)
        public float lookDamp = 10f;      // legacy field
        public CamMode mode = CamMode.Chase;
        public float orbitRadius = 7.5f;
        public float orbitHeight = 2.4f;
        public float orbitSpeedDeg = 10f;

        Vector3 _velPos;
        Vector3 _velLook;
        Vector3 _lookSmooth;
        float _velY;
        float _smoothYawDeg;
        float _smoothY;
        float _orbitAngle;
        float _trauma;
        bool _hasSmooth;

        /// <summary>Impact camera shake (0..1), decays over ~0.7 s. Called by VehicleController on hits.</summary>
        public void AddTrauma(float amount)
        {
            _trauma = Mathf.Clamp01(_trauma + amount);
        }

        public void SetTarget(Transform t)
        {
            target = t;
            _hasSmooth = false; // snap on (re)target: grid spawns, respawns, car swaps
            if (t != null && mode == CamMode.Chase) SnapToTarget();
        }

        static float YawDegOf(Transform t)
        {
            Vector3 f = t.forward;
            f.y = 0f;
            return f.sqrMagnitude < 0.0001f ? 0f : Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        Vector3 DesiredChasePos()
        {
            Quaternion yawOnly = Quaternion.Euler(0f, _smoothYawDeg, 0f);
            Vector3 basePos = new Vector3(target.position.x, _smoothY, target.position.z);
            return basePos + yawOnly * offset;
        }

        void SnapToTarget()
        {
            if (target == null) return;
            _smoothYawDeg = YawDegOf(target);
            _smoothY = target.position.y;
            _velPos = Vector3.zero;
            _velLook = Vector3.zero;
            _velY = 0f;
            Vector3 lookTarget = mode == CamMode.PodiumOrbit
                ? target.position + Vector3.up * 0.8f
                : target.position + Vector3.up * 1.1f;
            _lookSmooth = lookTarget;
            transform.position = DesiredChasePos();
            transform.LookAt(lookTarget);
            _hasSmooth = true;
        }

        void LateUpdate()
        {
            if (target == null) return;
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);

            if (mode == CamMode.PodiumOrbit)
            {
                if (!_hasSmooth) { SnapToTarget(); return; }
                _orbitAngle += orbitSpeedDeg * Time.deltaTime;
                float a = _orbitAngle * Mathf.Deg2Rad;
                Vector3 desired = target.position + new Vector3(Mathf.Sin(a) * orbitRadius, orbitHeight, Mathf.Cos(a) * orbitRadius);
                transform.position = Vector3.SmoothDamp(transform.position, desired, ref _velPos, 0.25f, Mathf.Infinity, dt);
                _lookSmooth = Vector3.SmoothDamp(_lookSmooth, target.position + Vector3.up * 0.8f, ref _velLook, 0.15f, Mathf.Infinity, dt);
                transform.LookAt(_lookSmooth);
                return;
            }

            // Teleport/respawn recovery: if the car jumped far away, snap instead of swooping.
            if (!_hasSmooth || Vector3.Distance(transform.position, target.position) > 40f)
            {
                SnapToTarget();
                return;
            }

            // Smoothed heading (yaw only — pitch/roll from suspension are ignored).
            float targetYaw = YawDegOf(target);
            float yawBlend = 1f - Mathf.Exp(-7f * Time.deltaTime);
            _smoothYawDeg += Mathf.DeltaAngle(_smoothYawDeg, targetYaw) * yawBlend;

            // Smoothed height (filters suspension bob).
            _smoothY = Mathf.SmoothDamp(_smoothY, target.position.y, ref _velY, 0.35f, Mathf.Infinity, dt);

            Vector3 desiredPos = DesiredChasePos();
            transform.position = Vector3.SmoothDamp(transform.position, desiredPos, ref _velPos, 0.16f, Mathf.Infinity, dt);

            Vector3 lookTarget = new Vector3(target.position.x, _smoothY + 1.1f, target.position.z);
            _lookSmooth = Vector3.SmoothDamp(_lookSmooth, lookTarget, ref _velLook, 0.12f, Mathf.Infinity, dt);
            transform.LookAt(_lookSmooth);
            // Impact trauma shake (decays ~0.7 s), applied after the smoothed framing.
            if (_trauma > 0.003f)
            {
                float sh = _trauma * _trauma;
                float t = Time.time;
                transform.position += (transform.right * Mathf.Sin(t * 61.7f) + transform.up * Mathf.Sin(t * 53.3f + 1.7f)) * (0.16f * sh);
                transform.Rotate(Mathf.Sin(t * 71.3f) * 1.1f * sh, 0f, Mathf.Sin(t * 67.9f + 2.1f) * 1.4f * sh);
                _trauma = Mathf.Max(0f, _trauma - dt * 1.5f);
            }
        }
    }
}
