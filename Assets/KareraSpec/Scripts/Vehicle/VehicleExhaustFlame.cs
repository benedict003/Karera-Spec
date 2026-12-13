using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Phase 6 exhaust flame: one world-space ParticleSystem per exhaust tip
    /// (anchors from CarVisualFactory), driven by throttle/RPM/nitro with a
    /// liftoff backfire pop. Uses the baked Resources/Materials/Flame asset
    /// (additive) like VehicleSmoke uses its baked Smoke material — a runtime
    /// Shader.Find material can be stripped in player builds. All state is
    /// cached at Awake; Update only writes scalars (no allocations).
    /// </summary>
    public class VehicleExhaustFlame : MonoBehaviour
    {
        public float BaseRate = 45f;
        public float NitroRate = 95f;
        public float BackfireRateMul = 2.2f;

        VehicleController _ctrl;
        ParticleSystem[] _systems;
        bool _initFailed;
        float _intensity;
        float _prevThrottle;
        float _popTimer;

        void Start() { InitSystems(); }

        void InitSystems()
        {
            if (_systems != null) return;
            _ctrl = _ctrl != null ? _ctrl : GetComponent<VehicleController>();
            var tips = _ctrl != null ? _ctrl.exhaustTips : null;
            // exhaustTips is wired by CarVisualFactory AFTER the controller
            // (and this component, via EnsureComponents) is created, so a
            // null here just means "retry next Update", not "give up".
            if (tips == null || tips.Length == 0) return;

            var flameMat = Resources.Load<Material>("Materials/Flame");
            if (flameMat == null)
            {
                // Fallback: clone the baked smoke material and make it additive.
                var smoke = Resources.Load<Material>("Materials/Smoke");
                if (smoke != null)
                {
                    flameMat = new Material(smoke) { name = "FlameFallback" };
                    if (flameMat.HasProperty("_SrcBlend")) flameMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    if (flameMat.HasProperty("_DstBlend")) flameMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                }
            }
            if (flameMat == null) { Debug.LogWarning("VehicleExhaustFlame: no flame/smoke material found"); enabled = false; return; }
            _initFailed = true;
            if (flameMat.HasProperty("_SrcBlend") && flameMat.HasProperty("_DstBlend"))
                Debug.Log($"VehicleExhaustFlame: material={flameMat.name} srcBlend={flameMat.GetFloat("_SrcBlend")} dstBlend={flameMat.GetFloat("_DstBlend")} queue={flameMat.renderQueue}");

            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 0.85f, 0.45f), 0f),
                    new GradientColorKey(new Color(1f, 0.45f, 0.10f), 0.35f),
                    new GradientColorKey(new Color(0.80f, 0.12f, 0.02f), 1f),
                },
                new[]
                {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(0.85f, 0.30f),
                    new GradientAlphaKey(0f, 1f),
                });

            _systems = new ParticleSystem[tips.Length];
            for (int i = 0; i < tips.Length; i++)
            {
                if (tips[i] == null) continue;
                var go = new GameObject("FlameEmitter");
                go.transform.SetParent(tips[i], false);
                go.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // cone +Z -> car rear (-Z)
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.loop = true;
                main.playOnAwake = false;
                main.duration = 1f;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(2.5f, 5.5f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.14f, 0.30f);
                main.startColor = new ParticleSystem.MinMaxGradient(grad);
                main.maxParticles = 64;
                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = 0f;
                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Cone;
                shape.angle = 18f;
                shape.radius = 0.03f;
                var rend = go.GetComponent<ParticleSystemRenderer>();
                rend.material = flameMat;
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _systems[i] = ps;
                ps.Play();
            }
        }

        void Update()
        {
            if (_systems == null && !_initFailed) InitSystems();
            if (_ctrl == null || _systems == null) return;
            float throttle = _ctrl.ThrottleInput;
            float rpm01 = _ctrl.Rpm01;

            // Backfire pop on throttle liftoff at revs.
            if (_prevThrottle > 0.5f && throttle < 0.1f && rpm01 > 0.5f) _popTimer = 0.12f;
            _prevThrottle = throttle;
            if (_popTimer > 0f) _popTimer -= Time.deltaTime;

            float target = 0f;
            if (_ctrl.ControlsEnabled && !_ctrl.IsReversing)
            {
                float rpmPart = Mathf.Clamp01((rpm01 - 0.55f) / 0.4f);
                rpmPart = rpmPart * rpmPart * (3f - 2f * rpmPart);
                target = _ctrl.NitroActive ? 1f : Mathf.Clamp01(throttle * 0.45f + rpmPart * 0.55f);
            }
            float k = target > _intensity ? 1f - Mathf.Exp(-10f * Time.deltaTime) : 1f - Mathf.Exp(-5f * Time.deltaTime);
            _intensity += (target - _intensity) * k;

            float t = Time.time;
            float flicker = 1f + 0.18f * Mathf.Sin(t * 47f) * Mathf.Sin(t * 31f + 1.3f);
            bool nitro = _ctrl.NitroActive;
            float rate = _intensity * flicker * (nitro ? NitroRate : BaseRate);
            float sizeMul = 0.7f + 0.6f * _intensity;
            float speedMul = 0.6f + 0.7f * _intensity;
            if (_popTimer > 0f) { rate *= BackfireRateMul; sizeMul *= 1.8f; }
            if (_intensity < 0.02f && _popTimer <= 0f) rate = 0f;

            for (int i = 0; i < _systems.Length; i++)
            {
                var ps = _systems[i];
                if (ps == null) continue;
                var em = ps.emission;
                em.rateOverTime = rate;
                var main = ps.main;
                main.startSizeMultiplier = sizeMul * flicker;
                main.startSpeedMultiplier = speedMul;
            }
        }
    }
}
