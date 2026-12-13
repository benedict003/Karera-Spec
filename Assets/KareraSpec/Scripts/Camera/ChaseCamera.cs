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
        // Forza-style default chase framing (FH5 default chase ~48.5deg vFOV,
        // ~1.8m high, a few metres behind; FM 53deg): low and close, then
        // speed effects drop/pull back from there.
        public Vector3 offset = new Vector3(0f, 1.75f, -6.9f);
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
        // Sense-of-speed state (Forza-style): dynamic FOV + lower/pull-back
        // framing + buffet shake + streak particles, all driven by speed.
        Camera _cam;
        VehicleController _controller;
        Rigidbody _targetRb;
        float _baseFov = 60f;
        float _speed01;   // camera framing / FOV factor (only above 250 km/h)
        float _speedFx01; // wind + streak FX factor (keeps the original onset)
        ParticleSystem _speedLines;
        ParticleSystem.EmissionModule _speedEmission;

        /// <summary>Impact camera shake (0..1), decays over ~0.7 s. Called by VehicleController on hits.</summary>
        public void AddTrauma(float amount)
        {
            _trauma = Mathf.Clamp01(_trauma + amount);
        }

        public void SetTarget(Transform t)
        {
            target = t;
            _controller = t != null ? t.GetComponent<VehicleController>() : null;
            _targetRb = t != null ? t.GetComponent<Rigidbody>() : null;
            _speed01 = 0f;
            _speedFx01 = 0f;
            _hasSmooth = false; // snap on (re)target: grid spawns, respawns, car swaps
            if (t != null && mode == CamMode.Chase) SnapToTarget();
        }

        void Awake()
        {
            _cam = GetComponent<Camera>();
            // Forza-default chase FOV (~50deg vertical; FH5 48.5, FM 53),
            // forced so scene-serialized values cannot override it.
            offset = new Vector3(0f, 1.75f, -6.9f);
            _baseFov = 50f;
            if (_cam != null) _cam.fieldOfView = _baseFov;
            BuildSpeedLines();
        }

        void BuildSpeedLines()
        {
            var go = new GameObject("SpeedLines");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            _speedLines = ps;
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.duration = 1f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.14f, 0.2f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.55f);
            main.startColor = new Color(1f, 1f, 1f, 0.18f);
            main.maxParticles = 160;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            _speedEmission = ps.emission;
            _speedEmission.rateOverTime = 0f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 8.5f;
            shape.radiusThickness = 0.35f;
            shape.position = new Vector3(0f, 0f, 19f);
            shape.rotation = Vector3.zero;
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = 0f;
            vel.y = 0f;
            vel.z = -60f; // streaks rush toward the camera, dying ~8m ahead
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = 1f;
            renderer.velocityScale = 0.035f;
            var tex = MakeStreakTexture();
            var mat = new Material(Shader.Find("Sprites/Default"));
            MatUtil.SetMainTex(mat, tex);
            renderer.material = mat;
            ps.Play();
        }

        static Texture2D MakeStreakTexture()
        {
            var tex = new Texture2D(64, 8, TextureFormat.RGBA32, false);
            for (int x = 0; x < 64; x++)
            {
                float u = x / 63f;
                float au = Mathf.Pow(Mathf.Sin(u * Mathf.PI), 1.5f);
                for (int y = 0; y < 8; y++)
                {
                    float v = y / 7f;
                    float av = Mathf.Sin(v * Mathf.PI);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, au * av * 0.9f));
                }
            }
            tex.Apply();
            return tex;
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
            // Never let the smoothed height lag below the car (crests
            // dipped the camera under the terrain).
            float baseY = Mathf.Max(_smoothY, target.position.y);
            Vector3 basePos = new Vector3(target.position.x, baseY, target.position.z);
            // Sense of speed: with speed the camera drops lower and pulls
            // back (peripheral ground rushes faster, car feels quicker).
            Vector3 effOffset = new Vector3(offset.x,
                Mathf.Lerp(offset.y, 1.45f, _speed01 * 0.25f),
                Mathf.Lerp(offset.z, -8.6f, _speed01 * 0.25f)); // speed zoom/pull-back cut 75%
            return basePos + yawOnly * effOffset;
        }

        void SnapToTarget()
        {
            if (target == null) return;
            _smoothYawDeg = YawDegOf(target);
            _smoothY = target.position.y;
            _velPos = Vector3.zero;
            _velLook = Vector3.zero;
            _velY = 0f;
            _speed01 = 0f;
            _speedFx01 = 0f;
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
                if (_cam != null) _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, _baseFov, 1f - Mathf.Exp(-4f * dt));
                if (_speedLines != null) _speedEmission.rateOverTime = 0f;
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

            // Sense of speed: NO camera zoom-out at normal racing speeds.
            // The FOV widen / pull-back / lower framing only ramps in above
            // 250 km/h (69.4 m/s) for top-speed runs. Smoothed so it never
            // pumps.
            float spdMs = _controller != null ? _controller.SpeedMs
                : (_targetRb != null ? _targetRb.linearVelocity.magnitude : 0f);
            float speedT = Mathf.Clamp01((spdMs - 69.4f) / 19.4f); // 250 -> 320 km/h
            float speedTarget = speedT * speedT * (3f - 2f * speedT);
            float speedRate = speedTarget > _speed01 ? 3f : 2f;
            _speed01 = Mathf.MoveTowards(_speed01, speedTarget, speedRate * dt);
            // Wind/streak FX keep their original onset (~80 km/h): they are
            // not camera zoom and the user only asked to stop the zoom-out.
            float fxT = Mathf.Clamp01((spdMs - 22.2f) / 20f);
            float fxTarget = fxT * fxT * (3f - 2f * fxT);
            _speedFx01 = Mathf.MoveTowards(_speedFx01, fxTarget, (fxTarget > _speedFx01 ? 3f : 2f) * dt);
            if (_cam != null)
            {
                float fovTarget = _baseFov + 2.75f * _speed01; // speed FOV kick only above 250 km/h
                _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, fovTarget, 1f - Mathf.Exp(-4f * dt));
            }
            if (_speedLines != null) _speedEmission.rateOverTime = 90f * _speedFx01;
            Vector3 desiredPos = DesiredChasePos();
            transform.position = Vector3.SmoothDamp(transform.position, desiredPos, ref _velPos, 0.16f, Mathf.Infinity, dt);

            Vector3 lookTarget = new Vector3(target.position.x, Mathf.Max(_smoothY, target.position.y) + 1.1f, target.position.z);
            _lookSmooth = Vector3.SmoothDamp(_lookSmooth, lookTarget, ref _velLook, 0.12f, Mathf.Infinity, dt);
            transform.LookAt(_lookSmooth);
            // Impact trauma shake (decays ~0.7 s), applied after the smoothed framing.
            if (_trauma > 0.003f)
            {
                float sh = _trauma * _trauma;
                float t = Time.time;
                transform.position += (transform.right * Mathf.Sin(t * 61.7f) + transform.up * Mathf.Sin(t * 53.3f + 1.7f)) * (0.016f * sh);
                transform.Rotate(Mathf.Sin(t * 71.3f) * 0.11f * sh, 0f, Mathf.Sin(t * 67.9f + 2.1f) * 0.14f * sh); // impact shake -90%
                _trauma = Mathf.Max(0f, _trauma - dt * 1.5f);
            }
            // Wind buffet at speed: tiny high-frequency vibration that
            // grows with the speed factor (kept subtle to avoid fighting
            // the steering visually).
            if (_speedFx01 > 0.02f)
            {
                float t = Time.time;
                float amp = 0.0015f * _speedFx01 * _speedFx01; // buffet -90%
                transform.position += (transform.right * Mathf.Sin(t * 47f + 1.3f) + transform.up * Mathf.Sin(t * 39f)) * amp;
                transform.Rotate(Mathf.Sin(t * 53f) * 0.004f * _speedFx01, 0f, Mathf.Sin(t * 44f + 0.7f) * 0.006f * _speedFx01);
            }
        }
    }
}
