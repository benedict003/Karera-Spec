using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Tyre smoke: one world-space ParticleSystem per wheel, emitted in
    /// proportion to lateral/longitudinal slip (drift, burnout, lockup).
    /// Particles are left behind in world space so they trail the car.
    /// </summary>
    public class VehicleSmoke : MonoBehaviour
    {
        public VehicleController controller;

        ParticleSystem[] _systems = new ParticleSystem[4];
        bool _built;
        static Texture2D _softTex;

        static Texture2D SoftTexture()
        {
            if (_softTex != null) return _softTex;
            var t = new Texture2D(64, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    float dx = x - 31.5f, dy = y - 31.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) / 31.5f;
                    float a = Mathf.Clamp01(1f - d);
                    px[y * 64 + x] = new Color32(255, 255, 255, (byte)(a * a * 255f));
                }
            t.SetPixels32(px);
            t.Apply();
            _softTex = t;
            return t;
        }

        void Awake()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
        }

        void BuildEmitters()
        {
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
            for (int i = 0; i < 4; i++)
            {
                var go = new GameObject($"TyreSmoke{i}");
                go.transform.SetParent(controller.steerPivots[i], false);
                go.transform.localPosition = new Vector3(0f, -0.18f, 0f);
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.duration = 2f;
                main.loop = true;
                main.prewarm = false;
                main.playOnAwake = false;
                main.maxParticles = 90;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.7f, 1.5f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 1.0f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.55f, 0.85f);
                main.gravityModifier = -0.12f; // slight rise/buoyancy
                main.startColor = new Color(0.78f, 0.78f, 0.78f, 0.18f);
                var em = ps.emission;
                em.enabled = true;
                em.rateOverTime = 0f;
                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.radius = 0.20f;
                shape.randomDirectionAmount = 0.6f;
                var col = ps.colorOverLifetime;
                col.enabled = true;
                col.color = new ParticleSystem.MinMaxGradient(new Gradient
                {
                    colorKeys = new[] { new GradientColorKey(new Color(0.78f, 0.78f, 0.78f), 0f), new GradientColorKey(new Color(0.72f, 0.72f, 0.72f), 1f) },
                    alphaKeys = new[] { new GradientAlphaKey(0.18f, 0f), new GradientAlphaKey(0.10f, 0.55f), new GradientAlphaKey(0f, 1f) },
                });
                var size = ps.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.6f), new Keyframe(1f, 2.0f)));
                var rend = go.GetComponent<ParticleSystemRenderer>();
                // Prefer the baked material asset (its shader is then included in player
                // builds; a runtime Shader.Find material gets stripped and renders nothing).
                var baked = Resources.Load<Material>("Materials/Smoke");
                Material mat;
                if (baked != null) mat = baked;
                else
                {
                    mat = new Material(shader);
                    MatUtil.SetMainTex(mat, SoftTexture());
                    if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                    if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
                    if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                    mat.renderQueue = 3000;
                    mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                }
                rend.sharedMaterial = mat;
                rend.renderMode = ParticleSystemRenderMode.Billboard;
                rend.sortingOrder = 20;
                _systems[i] = ps;
            }
        }

        void Update()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
            if (controller == null) return;
            if (!_built)
            {
                if (controller.steerPivots == null || controller.steerPivots.Length < 4) return;
                BuildEmitters();
                _built = true;
            }
            for (int i = 0; i < 4; i++)
            {
                var ps = _systems[i];
                if (ps == null) continue;
                float intensity = 0f;
                if (controller.WheelGrounded[i])
                {
                    float lat = Mathf.Abs(controller.WheelSidewaysSlip[i]);
                    float lon = Mathf.Abs(controller.WheelForwardSlip[i]);
                    intensity = Mathf.Clamp01((lat - 0.07f) / 0.22f);
                    if (lon > 0.18f) intensity = Mathf.Max(intensity, Mathf.Clamp01((lon - 0.18f) / 0.45f));
                }
                var em = ps.emission;
                em.rateOverTime = intensity * (i >= 2 ? 80f : 35f);
                if (intensity > 0.02f && !ps.isPlaying) ps.Play();
            }
        }
    }
}
