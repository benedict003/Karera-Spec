using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Stock exhaust smoke (replaces the Phase 6 flame): soft grey puffs from
    /// the car's original single exhaust tip (left rear; FBX models use their
    /// own baked tip, procedural cars a small stock pipe). No fire. Uses the
    /// baked Resources/Materials/Smoke material like VehicleSmoke. Emission
    /// follows throttle/RPM (idle wisps, denser under load, more on nitro).
    /// Lazy init (Start + Update retry) because CarVisualFactory wires
    /// exhaustTips after EnsureComponents creates this component. No
    /// per-frame allocations: module structs are cached per system.
    /// </summary>
    public class VehicleExhaustSmoke : MonoBehaviour
    {
        public float IdleRate = 5f;
        public float ThrottleRate = 26f;
        public float RpmRate = 18f;
        public float NitroRateMul = 1.6f;

        VehicleController _ctrl;
        ParticleSystem[] _systems;
        bool _initFailed;
        float _intensity;

        void Start() { InitSystems(); }

        void InitSystems()
        {
            if (_systems != null) return;
            _ctrl = _ctrl != null ? _ctrl : GetComponent<VehicleController>();
            var tips = _ctrl != null ? _ctrl.exhaustTips : null;
            if (tips == null || tips.Length == 0) return; // retry next Update

            var smokeMat = Resources.Load<Material>("Materials/Smoke");
            if (smokeMat == null) { Debug.LogWarning("VehicleExhaustSmoke: Smoke material missing"); enabled = false; return; }

            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(new Color(0.62f, 0.62f, 0.62f), 0f), new GradientColorKey(new Color(0.75f, 0.75f, 0.75f), 1f) },
                new[] { new GradientAlphaKey(0.34f, 0f), new GradientAlphaKey(0.0f, 1f) });

            _systems = new ParticleSystem[tips.Length];
            int created = 0;
            for (int i = 0; i < tips.Length; i++)
            {
                if (tips[i] == null) continue;
                var go = new GameObject("ExhaustSmokeEmitter");
                go.transform.SetParent(tips[i], false);
                go.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // cone +Z -> car rear (-Z)
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.loop = true;
                main.playOnAwake = false;
                main.duration = 1f;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.15f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(1.2f, 2.6f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.22f);
                main.startColor = new ParticleSystem.MinMaxGradient(grad);
                main.maxParticles = 96;
                var sol = ps.sizeOverLifetime;
                sol.enabled = true;
                var sizeCurve = new ParticleSystem.MinMaxCurve(1f);
                sizeCurve.mode = ParticleSystemCurveMode.Curve;
                sizeCurve.curve = new AnimationCurve(new Keyframe(0f, 0.55f), new Keyframe(1f, 2.1f));
                sol.x = sizeCurve;
                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = 0f;
                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Cone;
                shape.angle = 14f;
                shape.radius = 0.02f;
                var rend = go.GetComponent<ParticleSystemRenderer>();
                rend.sharedMaterial = smokeMat;
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _systems[i] = ps;
                created++;
                ps.Play();
            }
            // No tip usable yet (slots still null): stay retryable.
            if (created == 0) _systems = null;
            else _initFailed = true;
        }

        void Update()
        {
            if (_systems == null && !_initFailed) InitSystems();
            if (_ctrl == null || _systems == null) return;

            float target = 0f;
            if (_ctrl.ControlsEnabled && !_ctrl.IsReversing)
            {
                float rpmPart = Mathf.Clamp01((_ctrl.Rpm01 - 0.35f) / 0.55f);
                target = Mathf.Clamp01(_ctrl.ThrottleInput * 0.65f + rpmPart * 0.5f);
                if (_ctrl.NitroActive) target = 1f;
            }
            float k = target > _intensity ? 1f - Mathf.Exp(-6f * Time.deltaTime) : 1f - Mathf.Exp(-3.5f * Time.deltaTime);
            _intensity += (target - _intensity) * k;

            float rate = IdleRate + _intensity * (ThrottleRate + RpmRate * _ctrl.Rpm01);
            if (_ctrl.NitroActive) rate *= NitroRateMul;
            if (!_ctrl.ControlsEnabled) rate = 0f;

            for (int i = 0; i < _systems.Length; i++)
            {
                var ps = _systems[i];
                if (ps == null) continue;
                var em = ps.emission;
                em.rateOverTime = rate;
            }
        }
    }
}
