using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Delayed chase camera. The camera orbits the car on a FIXED-radius,
    /// fixed-height circle (so its distance never changes - no panning out or
    /// zooming), while its yaw follows the car with a short delay. While the
    /// car drifts, the camera aligns to the travel direction and lags behind
    /// the body rotation, so the car visibly points into the corner instead
    /// of sticking rigidly behind it. The menu/garage view is a static shot.
    /// </summary>
    public class ChaseCamera : MonoBehaviour
    {
        public enum CamMode { Chase, PodiumOrbit }

        public Transform target;
        // Chase framing: 1.95 m up and 4.1 m back. The rig deliberately does
        // NOT scale with the car: at 2.8 m / 0.7x the hatchback's rear plane
        // covered ~38% of the screen width at hFOV 100, which read as
        // "everything is too big". At 4.1 m / 0.64x it covers ~17% (rear
        // bumper 2.8 m away, 1.15 m body width, ~6.7 m visible width), so
        // the road ahead and the landscape dominate. The scene assets store
        // this same offset - keep the two in sync (see CameraVerify).
        public Vector3 offset = new Vector3(0f, 1.95f, -4.1f);
        public float positionDamp = 6f;   // legacy field (kept for scene compatibility)
        public float lookDamp = 10f;      // legacy field
        public CamMode mode = CamMode.Chase;
        // Menu hero framing (image-2 sketch: front view, angled): a closer,
        // lower front three-quarter shot. The car is yawed -32 deg at the
        // podium so its nose points screen-right toward the camera side.
        public float orbitRadius = 5.6f;   // menu showcase distance (was 8)
        public float orbitHeight = 1.45f;  // menu showcase height (was 1.7)
        public float orbitSpeedDeg = 10f; // legacy field: menu view no longer orbits
        // Wide Forza-style chase FOV. Quoted horizontally (the way players ask
        // for it) and converted to Unity's vertical field of view for the
        // current aspect: ~67.7 deg vertical at 16:9 for the requested 100.
        public float fovHorizontalDeg = 100f;
        // Look target sits at the car's roofline; from the higher camera this
        // pitches the view down gently so the car occupies the lower part of
        // the frame and the road ahead stays clear.
        const float LookHeight = 0.95f;      // hatchback roof at the 0.64 scale
        const float MenuLookHeight = 0.58f; // aim at the car's body centre, not its roof
        const float MenuFovDeg = 46f;       // tighter hero lens for the lobby showcase
        // Follow delay: exponential rate (1/s) of the camera's orbit yaw around
        // the car. ~0.3 s time constant - enough lag to read a drift angle.
        const float YawFollowRate = 3.5f;
        // Above this ground speed the camera aims along the direction of
        // travel so the car's slip angle during a drift is visible.
        const float TravelMinSpeed = 3f;
        const float TravelFullSpeed = 9f;
        // Subtle speed zoom-out: FOV widens a little between 65 and 300 km/h
        // (vertical degrees added on top of the base FOV, smoothstepped).
        const float ZoomStartKmh = 65f;
        const float ZoomEndKmh = 300f;
        const float ZoomOutFovDeg = 2.5f;
        float _baseFov = 58.7f;
        float _lastAspect;
        float _zoomFov;
        float _trauma;
        float _camYawDeg; // smoothed orbit yaw of the camera around the car
        // Wind/streak FX state (particles only - never move the camera).
        Camera _cam;
        VehicleController _controller;
        Rigidbody _targetRb;
        float _speedFx01;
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
            _speedFx01 = 0f;
            _zoomFov = 0f;
            if (t != null)
            {
                _camYawDeg = YawDegOf(t);
                Snap();
            }
        }

        /// <summary>Snap the camera behind the target's current heading (teleport/respawn).</summary>
        public void SnapToTarget()
        {
            if (target == null) return;
            _camYawDeg = YawDegOf(target);
            Snap();
        }

        void Awake()
        {
            _cam = GetComponent<Camera>();
            UpdateBaseFov();
            if (_cam != null) _cam.fieldOfView = mode == CamMode.Chase ? _baseFov : MenuFovDeg;
            BuildSpeedLines();
        }

        void UpdateBaseFov()
        {
            float aspect = _cam != null ? _cam.aspect : 16f / 9f;
            _lastAspect = aspect;
            // Horizontal request -> Unity's vertical FOV.
            _baseFov = 2f * Mathf.Atan(Mathf.Tan(fovHorizontalDeg * 0.5f * Mathf.Deg2Rad) / Mathf.Max(aspect, 0.1f)) * Mathf.Rad2Deg;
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

        Vector3 PodiumViewPos()
        {
            // Static front three-quarter showcase shot - no orbit, no easing.
            // Camera sits on world +Z; the car is yawed so we see its front
            // and right flank with the nose toward screen-right.
            // (orbitSpeedDeg is kept only for scene field compatibility.)
            return target.position + new Vector3(0f, orbitHeight, orbitRadius);
        }

        void Snap()
        {
            if (target == null) return;
            if (mode == CamMode.PodiumOrbit)
            {
                transform.position = PodiumViewPos();
                transform.LookAt(target.position + Vector3.up * MenuLookHeight);
            }
            else
            {
                Quaternion yawOnly = Quaternion.Euler(0f, _camYawDeg, 0f);
                transform.position = target.position + yawOnly * offset;
                transform.LookAt(target.position + Vector3.up * LookHeight);
            }
        }

        /// <summary>One delayed-follow step for the chase camera.</summary>
        void StepChase(float dt)
        {
            // Heading the camera settles behind: the direction of travel while
            // rolling (so a drifting car points into the corner visibly),
            // otherwise the body yaw (stationary / reversing).
            float targetYaw = YawDegOf(target);
            Vector3 vel = _targetRb != null ? _targetRb.linearVelocity : Vector3.zero;
            vel.y = 0f;
            float spd = vel.magnitude;
            if (spd > TravelMinSpeed && Vector3.Dot(vel, target.forward) > -0.5f * spd)
            {
                float velYaw = Mathf.Atan2(vel.x, vel.z) * Mathf.Rad2Deg;
                float w = Mathf.Clamp01((spd - TravelMinSpeed) / (TravelFullSpeed - TravelMinSpeed));
                targetYaw = Mathf.LerpAngle(targetYaw, velYaw, w);
            }
            // Delayed follow: yaw eases toward the target heading while the
            // camera stays on the fixed-radius, fixed-height circle around the
            // car - distance never changes, so it can never pan out/zoom away.
            float blend = 1f - Mathf.Exp(-YawFollowRate * dt);
            _camYawDeg = Mathf.LerpAngle(_camYawDeg, targetYaw, blend);
            Quaternion yawOnly = Quaternion.Euler(0f, _camYawDeg, 0f);
            transform.position = target.position + yawOnly * offset;
            transform.LookAt(target.position + Vector3.up * LookHeight);
        }

        void LateUpdate()
        {
            if (target == null) return;
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            if (_cam != null && Mathf.Abs(_cam.aspect - _lastAspect) > 0.01f) UpdateBaseFov();

            if (mode == CamMode.PodiumOrbit)
            {
                if (_cam != null) _cam.fieldOfView = MenuFovDeg;
                if (_speedLines != null) _speedEmission.rateOverTime = 0f;
                transform.position = PodiumViewPos();
                transform.LookAt(target.position + Vector3.up * MenuLookHeight);
                return;
            }

            StepChase(dt);

            float spdMs = _controller != null ? _controller.SpeedMs
                : (_targetRb != null ? _targetRb.linearVelocity.magnitude : 0f);

            // Subtle speed zoom-out (65 -> 300 km/h): the FOV eases out by a
            // couple of degrees - enough to feel faster, not enough to notice.
            float kmh = spdMs * 3.6f;
            float zoomT = Mathf.Clamp01((kmh - ZoomStartKmh) / (ZoomEndKmh - ZoomStartKmh));
            zoomT = zoomT * zoomT * (3f - 2f * zoomT);
            _zoomFov = Mathf.Lerp(_zoomFov, ZoomOutFovDeg * zoomT, 1f - Mathf.Exp(-2f * dt));
            if (_cam != null) _cam.fieldOfView = _baseFov + _zoomFov;

            // Speed streak particles only (they never move the camera).
            float fxT = Mathf.Clamp01((spdMs - 22.2f) / 20f);
            float fxTarget = fxT * fxT * (3f - 2f * fxT);
            _speedFx01 = Mathf.MoveTowards(_speedFx01, fxTarget, (fxTarget > _speedFx01 ? 3f : 2f) * dt);
            if (_speedLines != null) _speedEmission.rateOverTime = 90f * _speedFx01;

            // Impact trauma shake (decays ~0.7 s), applied after the framing.
            if (_trauma > 0.003f)
            {
                float sh = _trauma * _trauma;
                float t = Time.time;
                transform.position += (transform.right * Mathf.Sin(t * 61.7f) + transform.up * Mathf.Sin(t * 53.3f + 1.7f)) * (0.016f * sh);
                transform.Rotate(Mathf.Sin(t * 71.3f) * 0.11f * sh, 0f, Mathf.Sin(t * 67.9f + 2.1f) * 0.14f * sh);
                _trauma = Mathf.Max(0f, _trauma - dt * 1.5f);
            }
        }
    }
}
