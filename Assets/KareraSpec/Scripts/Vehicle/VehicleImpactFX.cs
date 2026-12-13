using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Visual/audio impact effects: spark, dust and debris particle bursts at the
    /// contact point (world-space, emissive trails left behind), plus a generated
    /// thud. Triggered by tree hits (TreeFall) and body collisions (controller).
    /// Reuses the baked Smoke material asset so its shader ships in player builds.
    /// </summary>
    public class VehicleImpactFX : MonoBehaviour
    {
        public VehicleController controller;

        ParticleSystem _sparks;
        ParticleSystem _dust;
        ParticleSystem _debris;
        AudioSource _audio;
        AudioClip _thudClip;
        bool _built;
        float _lastPlay = -9f;
        float _lastAudio = -9f;

        void Awake()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
        }

        ParticleSystem MakeBurst(string name, float lifetimeMin, float lifetimeMax, float speedMin, float speedMax,
                                 float sizeMin, float sizeMax, float gravity, int maxParticles, Material mat,
                                 ParticleSystemRenderMode renderMode, Mesh mesh = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.duration = 1.5f;
            main.loop = false;
            main.prewarm = false;
            main.playOnAwake = false;
            main.maxParticles = maxParticles;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifetimeMin, lifetimeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.gravityModifier = gravity;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.15f;
            shape.randomDirectionAmount = 0.85f;
            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.material = mat;
            rend.renderMode = renderMode;
            if (mesh != null) rend.mesh = mesh;
            rend.sortingOrder = 25;
            return ps;
        }

        void BuildSystems()
        {
            var softMat = Resources.Load<Material>("Materials/Smoke");
            if (softMat == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Sprites/Default");
                softMat = new Material(sh);
            }

            // Sparks: small, fast, bright orange-yellow.
            _sparks = MakeBurst("ImpactSparks", 0.25f, 0.6f, 2.5f, 6f, 0.06f, 0.16f, 0.6f, 160, softMat, ParticleSystemRenderMode.Billboard);
            var sparksMain = _sparks.main;
            sparksMain.startColor = new Color(1f, 0.82f, 0.45f, 1f);
            var scol = _sparks.colorOverLifetime;
            scol.enabled = true;
            scol.color = new ParticleSystem.MinMaxGradient(new Gradient
            {
                colorKeys = new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                alphaKeys = new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) },
            });

            // Dust: slow, large, soft, lingering.
            _dust = MakeBurst("ImpactDust", 0.7f, 1.3f, 0.6f, 1.8f, 0.5f, 0.9f, -0.05f, 160, softMat, ParticleSystemRenderMode.Billboard);
            var dustMain = _dust.main;
            dustMain.startColor = new Color(0.72f, 0.68f, 0.60f, 0.30f);
            var dcol = _dust.colorOverLifetime;
            dcol.enabled = true;
            dcol.color = new ParticleSystem.MinMaxGradient(new Gradient
            {
                colorKeys = new[] { new GradientColorKey(new Color(0.72f, 0.68f, 0.60f), 0f), new GradientColorKey(new Color(0.72f, 0.68f, 0.60f), 1f) },
                alphaKeys = new[] { new GradientAlphaKey(0.30f, 0f), new GradientAlphaKey(0.16f, 0.55f), new GradientAlphaKey(0f, 1f) },
            });
            var dsize = _dust.sizeOverLifetime;
            dsize.enabled = true;
            dsize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.6f), new Keyframe(1f, 2.0f)));

            // Debris chips: small tumbling boxes under gravity.
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var chipMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            var chipMat = MatUtil.Create(new Color(0.45f, 0.33f, 0.20f), 0f, 0.9f);
            _debris = MakeBurst("ImpactDebris", 0.5f, 1.1f, 2f, 5f, 0.06f, 0.16f, 1.2f, 120, chipMat, ParticleSystemRenderMode.Mesh, chipMesh);
            var debrisMain = _debris.main;
            debrisMain.startRotation = new ParticleSystem.MinMaxCurve(0f, 6.283f);

            // Thud: generated filtered-noise burst.
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _thudClip = MakeThudClip();
        }

        static AudioClip MakeThudClip()
        {
            const int rate = 22050;
            int n = Mathf.RoundToInt(rate * 0.28f);
            var data = new float[n];
            float lp = 0f;
            var rng = new System.Random(1234);
            for (int i = 0; i < n; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += 0.18f * (white - lp); // one-pole lowpass: woody thud, not hiss
                float env = Mathf.Exp(-i / (rate * 0.07f));
                float thump = Mathf.Sin(i * 2f * Mathf.PI * 55f / rate) * Mathf.Exp(-i / (rate * 0.05f)) * 0.8f;
                data[i] = Mathf.Clamp((lp * 1.6f + thump) * env, -1f, 1f);
            }
            var clip = AudioClip.Create("ImpactThud", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static void BurstAt(ParticleSystem ps, Vector3 point, int count)
        {
            if (ps == null) return;
            ps.transform.position = point;
            var em = ps.emission;
            em.SetBurst(0, new ParticleSystem.Burst(0f, count));
            ps.Play();
        }

        public void PlayImpact(Vector3 point, Vector3 normal, float intensity)
        {
            if (controller == null) controller = GetComponent<VehicleController>();
            if (!_built)
            {
                BuildSystems();
                _built = true;
            }
            if (Time.time - _lastPlay < 0.06f) return;
            _lastPlay = Time.time;
            intensity = Mathf.Clamp(intensity, 0.2f, 1.6f);
            BurstAt(_sparks, point, Mathf.RoundToInt(26 * intensity));
            BurstAt(_dust, point + normal * 0.2f, Mathf.RoundToInt(16 * intensity));
            BurstAt(_debris, point, Mathf.RoundToInt(14 * intensity));
            if (_audio != null && _thudClip != null && Time.time - _lastAudio > 0.08f)
            {
                _audio.pitch = Random.Range(0.88f, 1.1f);
                _audio.volume = Mathf.Clamp01(0.25f + 0.55f * intensity);
                _audio.PlayOneShot(_thudClip);
                _lastAudio = Time.time;
            }
        }
    }
}
