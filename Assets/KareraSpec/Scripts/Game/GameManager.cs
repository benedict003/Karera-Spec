using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace KareraSpec
{
    /// <summary>
    /// Karera Spec game flow in a single scene: menu/garage on the podium
    /// (track hidden, like the web hub), countdown, spline race with bots,
    /// laps, positions and economy payouts, pause and results.
    /// Local profile (PlayerPrefs) with the web economy rules.
    /// </summary>
    public class GameManager : MonoBehaviour
    {
        enum State { Menu, Garage, Countdown, Racing, Paused, Finished }

        static readonly string[] BotNames = { "Mika", "Ren", "Sora", "Vale", "Noa" };
        static readonly Vector3 PodiumPos = new Vector3(500f, 0f, 500f);
        const float PodiumTopY = 0.80f;

        public ProfileData Profile { get; private set; }
        public int SelectedTrackIndex { get; private set; }
        public bool IsRaceMode { get; private set; } = true;
        public string GarageCarId { get; private set; } = "coupe";

        public VehicleController PlayerCtrl => _playerBuilt != null ? _playerBuilt.Controller : null;
        public Transform PlayerRoot => _playerBuilt != null && _playerBuilt.Root != null ? _playerBuilt.Root.transform : null;
        public bool IsFullMapWorld => _trackBuilder != null && _trackBuilder.IsFullMapTrack;
        public float PlayerRouteDistance => _playerDistance;
        public float RouteLengthM => CurrentProfile != null ? CurrentProfile.Length : 0f;
        public void PaintFullMapMinimap(Color32[] px, int size, float cx, float cz, float spanM)
        {
            if (_trackBuilder != null) _trackBuilder.PaintFullMapMinimap(px, size, cx, cz, spanM);
        }
        public bool PaintFullMapOverview(Color32[] px, int size, out float minX, out float minZ, out float spanM)
        {
            if (_trackBuilder != null)
                return _trackBuilder.PaintFullMapOverview(px, size, out minX, out minZ, out spanM);
            minX = -14000f; minZ = -14000f; spanM = 28000f;
            return false;
        }
        public readonly List<BotDriver> Bots = new List<BotDriver>();
        public TrackProfile CurrentProfile { get; private set; }

        public int PlayerPlace = 1;
        public int TotalRacers = 1;
        public int CurrentLap = 1;
        public int TotalLaps = 3;
        public float RaceTimeSec;
        public float LastLapSec;
        public float BestLapSecSession;

        TrackBuilder _trackBuilder;

        // Phase 2 lighting tunables (applied on race/menu transitions).
        public float SunIntensity = 1.3f;
        public float AmbientIntensity = 0.95f;
        public float SunWarmth = 0.7f; // 0 = white sun, 1 = full golden tint
        Light _sunLight;

        // Phase 3 post-processing tunables (ACES grade + vignette; bloom is
        // strong-GPU only). Applied once at startup.
        public float PostExposure = 0.9f;
        public float GradeContrast = 14f;
        public float GradeSaturation = 20f;
        public float VignetteIntensity = 0.20f;
        public float BloomIntensity = 0.45f;
        UnityEngine.Rendering.Volume _postVolume;

        KareraUI _ui;
        EngineAudio _engine;
        ChaseCamera _chaseCam;
        Camera _cam;
        GameObject _skyDome; // camera-parented sky sphere (URP skybox pass ignores custom HLSL passes in 17.x)
        Material _skyMat; // reused across races (destroyed in OnDestroy)

        State _state = State.Menu;
        State _stateBeforePause = State.Racing;
        GameObject _podiumGroup;
        BuiltCar _playerBuilt;

        readonly Dictionary<string, float> _trackLengths = new Dictionary<string, float>();

        // Race session tracking.
        float _playerDistance;
        float _lastClosestS;
        float _nextLapBoundary;
        float _lapStartTime;
        float _countdownTimer;
        float _returnToRoadTimer = -1f; // >=0: counting down (1.50s) to return-to-road via R
        bool _rPrevHeld;    // previous frame's return-key level (edge detection, self-syncing)
        float _rHoldTime;   // accumulated hold time (covers flickery/ghosted key contact)
        bool _rHoldLock;    // latched until key release after a successful trigger
        bool _returnPending; // R pressed during Countdown -> start return at GO
        float _goFlashTimer;
        float _finishDist;
        int _finishedCount;
        int _finalPlace = 1;
        bool _playerFinished;
        bool _paidOut;
        float _farTimer;
        bool _farWarned;
        // FullMap time-sliced off-road safety net (nearest-road scan is too
        // heavy per frame; sampled every ~0.3 s).
        float _fmOffRoadScan;
        float _fmOffRoadTimer;
        float _fmOffRoadDist;
        bool _fmOffRoadWarned;
        readonly List<bool> _botFinished = new List<bool>();

        void Awake()
        {
            ConfigureSun();
            GameData.Load();
            Profile = ProfileStore.Load();
            GarageCarId = Profile.CarId;
            _trackBuilder = GetComponent<TrackBuilder>() ?? gameObject.AddComponent<TrackBuilder>();
            _ui = GetComponent<KareraUI>() ?? gameObject.AddComponent<KareraUI>();
            _engine = GetComponent<EngineAudio>() ?? gameObject.AddComponent<EngineAudio>();
            if (GetComponent<FpsCounter>() == null) gameObject.AddComponent<FpsCounter>();
        }

        void OnDestroy()
        {
            if (_skyMat != null) Destroy(_skyMat);
            if (_postVolume != null && _postVolume.sharedProfile != null) Destroy(_postVolume.sharedProfile);
        }

        void Start()
        {
            _cam = Camera.main;
            if (_cam != null)
            {
                _cam.farClipPlane = 6200f; // far terrain collar + fully fogged horizon (see BuildFullMapFarTerrain)
                _chaseCam = _cam.GetComponent<ChaseCamera>() ?? _cam.gameObject.AddComponent<ChaseCamera>();
                SetupPostFx();
            }
            _ui.Manager = this;
            BuildPodium();
            GoMenu();
            // Ops/dev: `-optimalTune` applies the optimal tune to the current
            // car at boot (e.g. to re-tune a save after a balance change).
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-optimalTune") >= 0)
                ApplyOptimalTuning();
        }

        /// <summary>Perf-tuned real-time shadows: camera-centred cascades with
        /// distance/resolution scaled to the GPU. Strong GPUs get soft
        /// shadows at 2048 over 170 m (inside the 220 m fog start, so the far
        /// fade hides in haze). Old laptops / integrated GPUs (the common
        /// case: Intel UHD/Iris, Radeon Graphics, <2.5 GB VRAM) get hard
        /// shadows at 1024 over 110 m — still clearly readable at chase-cam
        /// distance, roughly a quarter of the shadow-map fill cost. Casters
        /// outside the shadow frustum are culled by Unity either way.</summary>
        void ConfigureSun()
        {
            bool weakGpu = IsWeakGpu();
            QualitySettings.shadowResolution = weakGpu ? ShadowResolution.Medium : ShadowResolution.High;
            QualitySettings.shadowDistance = weakGpu ? 110f : 170f;
            QualitySettings.shadowCascades = weakGpu ? 1 : 2; // explicit cap (quality tier otherwise inherits 4)
            QualitySettings.shadowProjection = ShadowProjection.CloseFit;
            foreach (var l in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            {
                if (l.type != LightType.Directional) continue;
                l.shadows = weakGpu ? LightShadows.Hard : LightShadows.Soft;
                l.shadowStrength = 0.85f;
                l.shadowBias = 0.05f;
                l.shadowNormalBias = 0.6f;
                // Warm-neutral sun until a track palette takes over in StartRace.
                KareraLighting.ApplySun(l, null, SunIntensity, SunWarmth);
                if (_sunLight == null) _sunLight = l;
            }
            Debug.Log($"ConfigureSun: weakGpu={weakGpu} ({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsMemorySize} MB) " +
                      $"shadowRes={QualitySettings.shadowResolution} dist={QualitySettings.shadowDistance:0}m cascades={QualitySettings.shadowCascades}");
        }

        /// <summary>Phase 3: build the runtime post-processing Volume (ACES
        /// grade + vignette; bloom only on strong GPUs) and enable it on the
        /// main camera.</summary>
        /// <summary>Keep the camera-parented sky dome fixed in WORLD orientation
        /// (only its position follows the camera). Without this the dome
        /// inherits the camera rotation and the clouds appear glued to the
        /// view, rotating with every turn ("clouds following" bug).</summary>
        public static void AlignSkyDome(Transform dome)
        {
            if (dome == null) return;
            var parent = dome.parent;
            dome.localRotation = parent != null ? Quaternion.Inverse(parent.rotation) : Quaternion.identity;
        }

        // NOTE: dome alignment runs in SkyDomeAligner (execution order 100,
        // attached to the dome) so it always counters the final camera
        // rotation of the frame — a GameManager LateUpdate here could run
        // before ChaseCamera.LateUpdate and lag one frame behind turns.

        void SetupPostFx()
        {
            bool weak = IsWeakGpu();
            var p = KareraPostFx.GradeParams.Default(!weak);
            p.postExposure = PostExposure;
            p.contrast = GradeContrast;
            p.saturation = GradeSaturation;
            p.vignette = VignetteIntensity;
            p.bloomIntensity = BloomIntensity;
            _postVolume = KareraPostFx.BuildVolume(gameObject, p);
            KareraPostFx.EnableCameraPost(_cam);
            Debug.Log($"PostFx: ACES exposure={PostExposure} contrast={GradeContrast} sat={GradeSaturation} " +
                      $"vignette={VignetteIntensity} bloom={!weak} (weakGpu={weak})");
        }

        static bool IsWeakGpu()
        {
            if (SystemInfo.graphicsMemorySize < 2500) return true;
            string gpu = SystemInfo.graphicsDeviceName.ToLowerInvariant();
            if (gpu.Contains("intel")) return true; // UHD/Iris integrated lines (Arc also safe at low tier)
            if (gpu.Contains("radeon") && !gpu.Contains("rx") && !gpu.Contains("pro")) return true;
            if (gpu.Contains("geforce 8") || gpu.Contains("geforce 9") ||
                gpu.Contains("gtx 7") || gpu.Contains("gtx 8") || gpu.Contains("gtx 9")) return true;
            return false;
        }

        // ---------- environment / podium ----------

        void SetSky(Color skyColor)
        {
            if (_cam == null) _cam = Camera.main;
            if (_cam != null) _cam.backgroundColor = skyColor;
        }

        // Camera-parented sky dome shared by race and menu (URP 17.x does not
        // reliably draw custom skybox passes from RenderSettings.skybox).
        void ApplySkyDomeMaterial(Material skyMat)
        {
            if (skyMat == null) return;
            RenderSettings.skybox = skyMat;
            if (_skyDome == null)
            {
                _skyDome = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _skyDome.name = "SkyDome";
                var scol = _skyDome.GetComponent<Collider>();
                if (scol != null) Destroy(scol);
                var srend = _skyDome.GetComponent<MeshRenderer>();
                srend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                srend.receiveShadows = false;
                srend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                srend.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                if (_skyDome.GetComponent<SkyDomeAligner>() == null) _skyDome.AddComponent<SkyDomeAligner>();
            }
            _skyDome.GetComponent<MeshRenderer>().sharedMaterial = skyMat;
            var camNow = _cam != null ? _cam : Camera.main;
            if (camNow != null)
            {
                _skyDome.transform.SetParent(camNow.transform, false);
                _skyDome.transform.localPosition = Vector3.zero;
                _skyDome.transform.localRotation = Quaternion.identity;
                _skyDome.transform.localScale = Vector3.one * 400f;
                _skyDome.SetActive(true);
            }
        }

        // Bright tropical daylight sky + gentle distance haze for the lobby
        // diorama (menu/garage), mirroring the reference's blue sky/clouds.
        void ConfigureMenuAtmosphere()
        {
            SetSky(new Color(0.12f, 0.38f, 0.72f));
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.61f, 0.82f, 0.95f);
            RenderSettings.fogStartDistance = 22f;
            RenderSettings.fogEndDistance = 150f;

            var skyShader = Shader.Find("Karera/SkyClouds");
            if (skyShader == null) return;
            if (_skyMat == null) _skyMat = new Material(skyShader);
            var skyMat = _skyMat;
            skyMat.SetColor("_Zenith", new Color(0.07f, 0.34f, 0.78f));
            skyMat.SetColor("_Horizon", new Color(0.58f, 0.82f, 0.96f));
            var sun = _sunLight != null ? _sunLight : FindAnyObjectByType<Light>();
            Vector3 sunDir = sun != null && sun.type == LightType.Directional
                ? -sun.transform.forward
                : new Vector3(0.4f, 0.6f, 0.3f);
            skyMat.SetVector("_SunDir", sunDir.normalized);
            skyMat.SetFloat("_Coverage", 0.44f);
            skyMat.SetFloat("_CloudScale", 0.80f);
            skyMat.SetColor("_HazeColor", new Color(0.68f, 0.86f, 0.96f));
            skyMat.SetFloat("_HazeStrength", 0.32f);
            ApplySkyDomeMaterial(skyMat);
        }

        void BuildPodium()
        {
            _podiumGroup = new GameObject("Podium");
            var root = _podiumGroup.transform;

            // Tropical plaza diorama: checker-tile promenade, grass skirt,
            // palms/bushes framing the car and hazy hills on the horizon.
            // The UI lobby cards sit over the edges; the centre stays open.
            var grass = GameObject.CreatePrimitive(PrimitiveType.Plane);
            grass.name = "IslandGrass";
            Destroy(grass.GetComponent<Collider>());
            grass.transform.SetParent(root, false);
            grass.transform.position = PodiumPos + new Vector3(0f, 0.70f, 0f);
            grass.transform.localScale = new Vector3(28f, 1f, 28f);
            grass.GetComponent<MeshRenderer>().sharedMaterial = MatUtil.Create(new Color(0.17f, 0.32f, 0.15f), 0f, 0.08f);

            var planter = GameObject.CreatePrimitive(PrimitiveType.Plane);
            planter.name = "PlazaPlanter";
            Destroy(planter.GetComponent<Collider>());
            planter.transform.SetParent(root, false);
            planter.transform.position = PodiumPos + new Vector3(0f, 0.715f, 0f);
            planter.transform.localScale = new Vector3(1.08f, 1f, 1.08f);
            planter.GetComponent<MeshRenderer>().sharedMaterial = MatUtil.Create(new Color(0.16f, 0.13f, 0.09f), 0f, 0.05f);

            var basePlane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            basePlane.name = "PlazaGrout";
            Destroy(basePlane.GetComponent<Collider>());
            basePlane.transform.SetParent(root, false);
            basePlane.transform.position = PodiumPos + new Vector3(0f, 0.785f, 0f);
            basePlane.transform.localScale = new Vector3(0.94f, 1f, 0.94f);
            basePlane.GetComponent<MeshRenderer>().sharedMaterial = MatUtil.Create(new Color(0.12f, 0.13f, 0.15f), 0f, 0.15f);

            const int tileN = 8;
            const float tileSize = 1.1f;
            const float tileGap = 0.05f;
            float half = tileN * tileSize * 0.5f;
            void AddTiles(string name, bool lightTiles, Material mat)
            {
                var verts = new List<Vector3>();
                var norms = new List<Vector3>();
                var uvs = new List<Vector2>();
                var tris = new List<int>();
                for (int ix = 0; ix < tileN; ix++)
                {
                    for (int iz = 0; iz < tileN; iz++)
                    {
                        if ((((ix + iz) & 1) == 0) != lightTiles) continue;
                        float x0 = -half + ix * tileSize + tileGap * 0.5f;
                        float x1 = x0 + tileSize - tileGap;
                        float z0 = -half + iz * tileSize + tileGap * 0.5f;
                        float z1 = z0 + tileSize - tileGap;
                        int b = verts.Count;
                        verts.Add(new Vector3(x0, 0f, z0)); verts.Add(new Vector3(x0, 0f, z1));
                        verts.Add(new Vector3(x1, 0f, z1)); verts.Add(new Vector3(x1, 0f, z0));
                        norms.Add(Vector3.up); norms.Add(Vector3.up); norms.Add(Vector3.up); norms.Add(Vector3.up);
                        uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0f, 1f));
                        uvs.Add(new Vector2(1f, 1f)); uvs.Add(new Vector2(1f, 0f));
                        tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                        tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
                    }
                }
                var mesh = new Mesh { name = name };
                mesh.SetVertices(verts); mesh.SetNormals(norms); mesh.SetUVs(0, uvs);
                mesh.SetTriangles(tris, 0); mesh.RecalculateBounds();
                var go = new GameObject(name);
                go.transform.SetParent(root, false);
                go.transform.position = PodiumPos + new Vector3(0f, PodiumTopY, 0f);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
            }
            AddTiles("PlazaLight", true, MatUtil.Create(new Color(0.74f, 0.70f, 0.62f), 0f, 0.18f));
            AddTiles("PlazaDark", false, MatUtil.Create(new Color(0.33f, 0.35f, 0.40f), 0f, 0.18f));

            // Misty distant hills to give the horizon depth behind the plaza.
            void AddHill(string name, Vector3 offset, Vector3 scale, Color col)
            {
                var h = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                h.name = name;
                Destroy(h.GetComponent<Collider>());
                h.transform.SetParent(root, false);
                h.transform.position = PodiumPos + offset;
                h.transform.localScale = scale;
                h.GetComponent<MeshRenderer>().sharedMaterial = MatUtil.Create(col, 0f, 0.05f);
            }
            AddHill("HillL", new Vector3(-46f, 5f, -128f), new Vector3(66f, 19f, 34f), new Color(0.42f, 0.58f, 0.58f));
            AddHill("HillC", new Vector3(4f, 4f, -158f), new Vector3(82f, 22f, 36f), new Color(0.52f, 0.68f, 0.70f));
            AddHill("HillR", new Vector3(50f, 5f, -122f), new Vector3(62f, 20f, 34f), new Color(0.40f, 0.56f, 0.54f));

            // Palms frame the car from the sides/back, leaving open blue sky
            // in the middle of the frame (reference composition).
            var palm = TreePackFactory.GetPalm();
            SpawnMenuVariant(palm, "PalmL1", root, PodiumPos + new Vector3(-5.6f, 0.70f, -8.8f), 25f, 0.60f, MenuFoliageMat());
            SpawnMenuVariant(palm, "PalmR1", root, PodiumPos + new Vector3(5.4f, 0.70f, -9.2f), 155f, 0.64f, MenuFoliageMat());
            SpawnMenuVariant(palm, "PalmL2", root, PodiumPos + new Vector3(-11.0f, 0.70f, -16f), 75f, 0.78f, MenuFoliageMat());
            SpawnMenuVariant(palm, "PalmR2", root, PodiumPos + new Vector3(10.8f, 0.70f, -17f), 220f, 0.85f, MenuFoliageMat());
            SpawnMenuVariant(palm, "PalmL3", root, PodiumPos + new Vector3(-15f, 0.70f, -8f), 300f, 0.70f, MenuFoliageMat());
            SpawnMenuVariant(palm, "PalmR3", root, PodiumPos + new Vector3(15.5f, 0.70f, -9f), 120f, 0.72f, MenuFoliageMat());

            SpawnMenuNature("broadleaf", root, PodiumPos + new Vector3(-21f, 0.70f, -34f), 30f, 0.62f);
            SpawnMenuNature("broadleaf", root, PodiumPos + new Vector3(21f, 0.70f, -36f), 140f, 0.68f);

            // Bush_average is ~4 m tall natively; keep these as knee-high border
            // shrubs rather than letting them swallow the plaza.
            var bush = TreePackFactory.Get("Bush_average");
            var flowerRed = TreePackFactory.Get("Flower_bush_red");
            var flowerWhite = TreePackFactory.Get("Flower_bush_white");
            SpawnMenuVariant(bush, "BushL1", root, PodiumPos + new Vector3(-6.1f, 0.70f, -2.4f), 10f, 0.40f);
            SpawnMenuVariant(bush, "BushR1", root, PodiumPos + new Vector3(6.2f, 0.70f, -2.7f), 70f, 0.44f);
            SpawnMenuVariant(flowerRed, "FlowerL1", root, PodiumPos + new Vector3(-5.9f, 0.72f, -5.2f), 130f, 1.6f);
            SpawnMenuVariant(flowerWhite, "FlowerR1", root, PodiumPos + new Vector3(5.9f, 0.72f, -5.4f), 200f, 1.7f);
            SpawnMenuVariant(flowerRed, "FlowerL2", root, PodiumPos + new Vector3(-5.7f, 0.72f, 1.1f), 40f, 1.45f);
            SpawnMenuVariant(flowerWhite, "FlowerR2", root, PodiumPos + new Vector3(5.7f, 0.72f, 1.2f), 260f, 1.5f);
            // Back-border garden bed behind the plaza (hides the tile/grass seam).
            SpawnMenuVariant(flowerWhite, "FlowerBk1", root, PodiumPos + new Vector3(-4.4f, 0.72f, -5.25f), 15f, 1.55f);
            SpawnMenuVariant(flowerRed, "FlowerBk2", root, PodiumPos + new Vector3(-2.1f, 0.72f, -5.35f), 120f, 1.65f);
            SpawnMenuVariant(flowerWhite, "FlowerBk3", root, PodiumPos + new Vector3(2.1f, 0.72f, -5.4f), 240f, 1.6f);
            SpawnMenuVariant(flowerRed, "FlowerBk4", root, PodiumPos + new Vector3(4.4f, 0.72f, -5.25f), 300f, 1.7f);
            SpawnMenuVariant(bush, "BushBkL", root, PodiumPos + new Vector3(-6.9f, 0.72f, -5.6f), 45f, 0.30f);
            SpawnMenuVariant(bush, "BushBkR", root, PodiumPos + new Vector3(6.9f, 0.72f, -5.6f), 210f, 0.32f);

            SpawnMenuNature("stone1", root, PodiumPos + new Vector3(-7.0f, 0.70f, -4.4f), 20f, 0.55f);
            SpawnMenuNature("stone2", root, PodiumPos + new Vector3(7.1f, 0.70f, -4.2f), 110f, 0.62f);
            SpawnMenuNature("stone3", root, PodiumPos + new Vector3(-7.3f, 0.70f, 1.2f), 200f, 0.5f);
            SpawnMenuNature("stone1", root, PodiumPos + new Vector3(7.6f, 0.70f, -8.4f), 300f, 0.8f);

            // Low ground-cover tufts stay tiny: the nature-pack "grasstuft"
            // reads as a large agave when scaled up, so keep them ~0.3x.
            for (int i = 0; i < 12; i++)
            {
                float ang = i * (Mathf.PI * 2f / 12f) + 0.35f;
                float rad = (i % 2 == 0) ? 5.15f : 5.45f;
                float x = Mathf.Cos(ang) * rad, z = Mathf.Sin(ang) * rad;
                if (z > 2.8f) continue; // keep the foreground clear of the camera
                SpawnMenuNature("grasstuft", root, PodiumPos + new Vector3(x, 0.70f, z), i * 37f, 0.30f + (i % 3) * 0.04f);
            }
        }

        static Material _menuFoliageMat;
        static Material MenuFoliageMat()
        {
            if (_menuFoliageMat != null) return _menuFoliageMat;
            _menuFoliageMat = MatUtil.CreateLite(new Color(1.32f, 1.42f, 1.12f));
            _menuFoliageMat.name = "MenuFoliage";
            if (_menuFoliageMat.HasProperty("_Cull"))
                _menuFoliageMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            return _menuFoliageMat;
        }

        static GameObject SpawnMenuVariant(PineVariant v, string name, Transform parent, Vector3 pos,
            float yaw, float scale, Material overrideMat = null)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = pos;
            root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            root.transform.localScale = Vector3.one * scale;
            if (v == null || v.Parts == null) return root;
            foreach (var part in v.Parts)
            {
                if (part.Mesh == null) continue;
                var pgo = new GameObject("Part");
                pgo.transform.SetParent(root.transform, false);
                pgo.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                var mr = pgo.AddComponent<MeshRenderer>();
                if (overrideMat != null) mr.sharedMaterials = new[] { overrideMat };
                else mr.sharedMaterials = part.Materials != null && part.Materials.Length > 0
                    ? part.Materials : new[] { NaturePackFactory.Mat() };
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mr.receiveShadows = true;
            }
            return root;
        }

        static GameObject SpawnMenuNature(string key, Transform parent, Vector3 pos, float yaw, float scale)
        {
            var sp = NaturePackFactory.Get(key);
            if (sp == null || sp.Detail == null) return null;
            var go = new GameObject("Nature_" + key);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            go.transform.localScale = Vector3.one * scale;
            go.AddComponent<MeshFilter>().sharedMesh = sp.Detail;
            var mr = go.AddComponent<MeshRenderer>();
            bool stone = key.StartsWith("stone");
            mr.sharedMaterial = stone ? NaturePackFactory.Mat() : MenuFoliageMat();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            mr.receiveShadows = true;
            return go;
        }

        // ---------- player car ----------

        void RebuildPlayerAtPodium(CarDef def)
        {
            if (_playerBuilt != null) { _playerBuilt.Dispose(); _playerBuilt = null; }
            var tuning = Profile.TuningFor(def.id);
            _playerBuilt = CarVisualFactory.Build(def, tuning.paint, true, tuning);
            _playerBuilt.Root.transform.position = PodiumPos + new Vector3(0f, PodiumTopY, 0f);
            // Hero pose from the image-2 sketch: front view, angled. With the
            // static camera on +Z, -32 deg turns the nose toward screen-right
            // and exposes the front + right flank (previously +35 / nose-left).
            _playerBuilt.Root.transform.rotation = Quaternion.Euler(0f, -32f, 0f);
            if (_playerBuilt.Controller != null)
            {
                _playerBuilt.Controller.ControlsEnabled = false;
                var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
                if (rb != null) rb.isKinematic = true;
            }
            if (_chaseCam != null)
            {
                _chaseCam.mode = ChaseCamera.CamMode.PodiumOrbit;
                _chaseCam.SetTarget(_playerBuilt.Root.transform);
            }
            if (_engine != null) _engine.controller = _playerBuilt.Controller;
        }

        void CleanupBots()
        {
            foreach (var b in Bots)
            {
                if (b != null && b.Built != null) b.Built.Dispose();
            }
            Bots.Clear();
            _botFinished.Clear();
        }

        // ---------- public UI actions ----------

        public float TrackLengthOf(string trackId)
        {
            if (_trackLengths.TryGetValue(trackId, out var len)) return len;
            var tdef = GameData.TrackById(trackId);
            len = tdef != null && tdef.lengthM > 0f ? tdef.lengthM : TrackProfile.Build(tdef).Length;
            _trackLengths[trackId] = len;
            return len;
        }

        public CarDef GarageDef() => GameData.ById(GarageCarId);

        public void SelectTrack(int idx)
        {
            if (idx < 0 || idx >= GameData.Tracks.Length) return;
            SelectedTrackIndex = idx;
            _ui.RefreshMenu(this);
        }

        public void SelectMode(bool race)
        {
            IsRaceMode = race;
            _ui.RefreshMenu(this);
        }

        // Menu frame budget: 60 fps is plenty for a static podium and leaves
        // CPU headroom; the race runs uncapped again (vsync still applies).
        void ApplyMenuFrameBudget()
        {
            Application.targetFrameRate = 60;
        }

        // Free the race world while in the menu: StartRace rebuilds the track
        // from scratch anyway, so keeping it hidden would only waste RAM
        // (meshes, materials, colliders). UnloadUnusedAssets then drops
        // race-only assets (textures, meshes) from memory.
        void LeaveRaceWorld()
        {
            if (_trackBuilder == null) return;
            bool hadTrack = _trackBuilder.HasTrack;
            _trackBuilder.ReleaseTrack();
            if (hadTrack) Resources.UnloadUnusedAssets();
        }

        public void GoMenu()
        {
            Time.timeScale = 1f;
            DeselectUI();
            _state = State.Menu;
            CleanupBots();
            LeaveRaceWorld();
            ApplyMenuFrameBudget();
            if (_podiumGroup != null) _podiumGroup.SetActive(true);
            KareraLighting.ApplyMenuAmbient(AmbientIntensity);
            KareraLighting.ApplySun(_sunLight, null, SunIntensity, SunWarmth);
            ConfigureMenuAtmosphere();
            _ui.ShowPause(false);
            _ui.HideResults();
            _ui.SetCountdown("");
            GarageCarId = Profile.CarId;
            RebuildPlayerAtPodium(Profile.CurrentDef());
            _ui.ShowMenu(this);
        }

        public void GoGarage()
        {
            Time.timeScale = 1f;
            _state = State.Garage;
            CleanupBots();
            LeaveRaceWorld();
            ApplyMenuFrameBudget();
            if (_podiumGroup != null) _podiumGroup.SetActive(true);
            KareraLighting.ApplyMenuAmbient(AmbientIntensity);
            KareraLighting.ApplySun(_sunLight, null, SunIntensity, SunWarmth);
            ConfigureMenuAtmosphere();
            _ui.ShowPause(false);
            _ui.HideResults();
            _ui.SetCountdown("");
            RebuildPlayerAtPodium(GarageDef());
            _ui.ShowGarage(this);
        }

        public void BrowseGarage(int dir)
        {
            int idx = 0;
            for (int i = 0; i < GameData.Cars.Length; i++) if (GameData.Cars[i].id == GarageCarId) idx = i;
            int n = GameData.Cars.Length;
            idx = ((idx + dir) % n + n) % n;
            GarageCarId = GameData.Cars[idx].id;
            RebuildPlayerAtPodium(GarageDef());
            _ui.RefreshGarage(this);
        }

        public void GaragePrimaryAction()
        {
            var def = GarageDef();
            if (Profile.Owns(def.id))
            {
                if (Profile.CarId == def.id) return;
                Profile.CarId = def.id;
                ProfileStore.Save(Profile);
                RebuildPlayerAtPodium(def);
                _ui.Notify($"{def.name} is now your current car");
            }
            else
            {
                if (Profile.Money < def.price)
                {
                    _ui.Notify($"Need {Economy.FormatCredits(def.price - Profile.Money)} more credits");
                    return;
                }
                Profile.Money -= def.price;
                var owned = new List<string>();
                foreach (var c in GameData.Cars) if (Profile.Owns(c.id) || c.id == def.id) owned.Add(c.id);
                Profile.Owned = owned;
                Profile.CarId = def.id;
                ProfileStore.Save(Profile);
                RebuildPlayerAtPodium(def);
                _ui.Notify($"Bought the {def.name}!");
            }
            _ui.RefreshGarage(this);
            _ui.RefreshMenu(this);
        }

        public void BuyUpgrade(string kind)        {
            var def = GarageDef();
            if (!Profile.Owns(def.id)) { _ui.Notify($"You do not own the {def.name}"); return; }
            var tuning = Profile.TuningFor(def.id);
            int lvl = tuning.Level(kind);
            if (lvl >= Economy.UpgradeMax) { _ui.Notify("Already fully upgraded"); return; }
            int cost = Economy.UpgradeCost(kind, lvl);
            if (Profile.Money < cost) { _ui.Notify($"Need {Economy.FormatCredits(cost - Profile.Money)} more credits"); return; }
            Profile.Money -= cost;
            tuning.SetLevel(kind, lvl + 1);
            ProfileStore.Save(Profile);
            _ui.Notify($"{kind} upgraded to Lv {lvl + 1}");
            _ui.RefreshGarage(this);
            _ui.RefreshMenu(this);
        }

        public void AdjustFinalDrive(int dir)
        {
            var def = GarageDef();
            var tuning = Profile.TuningFor(def.id);
            tuning.finalDrive = Mathf.Clamp(Mathf.Round((tuning.FinalDriveMult + dir * 0.02f) * 100f) / 100f, 0.80f, 1.30f);
            ProfileStore.Save(Profile);
            _ui.RefreshGarage(this);
        }

        /// <summary>Optimal all-round tune for the current car: max upgrades
        /// plus a short final drive (more wheel torque, slightly lower top
        /// speed - the right trade on twisty roads). Applied at boot with the
        /// `-optimalTune` command-line flag; also handy after balance changes.</summary>
        public void ApplyOptimalTuning()
        {
            var def = Profile.CurrentDef();
            var tuning = Profile.TuningFor(def.id);
            tuning.engine = tuning.tires = tuning.weight = Economy.UpgradeMax;
            tuning.finalDrive = 1.10f;
            ProfileStore.Save(Profile);
            GarageCarId = Profile.CarId;
            RebuildPlayerAtPodium(def);
            if (_state == State.Garage) _ui.ShowGarage(this);
            else _ui.ShowMenu(this);
            _ui.Notify($"{def.name} tuned: max upgrades, final drive x{tuning.FinalDriveMult:0.00}");
        }

        public void SetGaragePaint(string hex)
        {
            var def = GarageDef();
            if (!Profile.Owns(def.id)) { _ui.Notify($"You do not own the {def.name}"); return; }
            Profile.TuningFor(def.id).paint = hex ?? "";
            ProfileStore.Save(Profile);
            RebuildPlayerAtPodium(def);
            _ui.Notify(hex == "" ? "Factory paint restored" : "Paint applied");
        }

        public void DebugGrant()
        {
            ProfileStore.GrantDebug(Profile);
            _ui.RefreshMenu(this);
            if (_state == State.Garage) _ui.RefreshGarage(this);
            _ui.Notify("+500,000 cr · all cars owned (dev grant)");
        }

        public void ResetSave()
        {
            ProfileStore.ResetAll();
            Profile = ProfileStore.Load();
            GarageCarId = Profile.CarId;
            SelectedTrackIndex = 0;
            _ui.Notify("Save reset — fresh driver");
            if (_state == State.Garage)
            {
                RebuildPlayerAtPodium(GarageDef());
                _ui.ShowGarage(this);
            }
            else if (_state == State.Menu)
            {
                RebuildPlayerAtPodium(Profile.CurrentDef());
                _ui.ShowMenu(this);
            }
        }

        public string CurrentTileId =>
            _trackBuilder != null && _trackBuilder.IsFullMapTrack && _playerBuilt != null && _playerBuilt.Root != null
                ? _trackBuilder.FullMapTileAt(_playerBuilt.Root.transform.position)
                : "";

        /// <summary>Teleport the player onto the nearest road to the centre of
        /// tile A1..F4 (full-map inspection tool, driven by the M overlay).</summary>
        public bool TeleportToTile(string tileId)
        {
            if (_playerBuilt == null || _playerBuilt.Root == null || _trackBuilder == null || !_trackBuilder.IsFullMapTrack)
                return false;
            var tr = _playerBuilt.Root.transform;
            if (!_trackBuilder.TryTeleportPointInTile(tileId, tr.forward, out Vector3 rp, out Vector3 rf))
                return false;
            _fmOffRoadScan = 0f; _fmOffRoadTimer = 0f; _fmOffRoadDist = 0f; _fmOffRoadWarned = false;
            tr.position = rp + Vector3.up * 0.25f;
            tr.rotation = Quaternion.LookRotation(rf, Vector3.up);
            var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
            if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            if (_playerBuilt.Controller != null) _playerBuilt.Controller.ResetDynamicState();
            _trackBuilder.FullMapSnap(rp);
            Physics.SyncTransforms();
            if (_chaseCam != null) _chaseCam.SnapToTarget();
            if (CurrentProfile != null)
            {
                float bestD = float.MaxValue, bestS = _lastClosestS;
                for (int i = 0; i < CurrentProfile.Count; i += 5)
                {
                    float d = (CurrentProfile.Points[i] - rp).sqrMagnitude;
                    if (d < bestD) { bestD = d; bestS = i * CurrentProfile.Ds; }
                }
                CurrentProfile.ClosestS(rp, bestS, out float s, out float lateral);
                _lastClosestS = s; // keep unwrapped race/lap progress intact
            }
            _ui?.Notify($"Teleported to tile {tileId}");
            return true;
        }

        public void StartRaceFromUI() => StartRace(IsRaceMode);

        public void ResumePause()
        {
            if (_state != State.Paused) return;
            Time.timeScale = 1f;
            DeselectUI();
            _state = _stateBeforePause;
            _ui.ShowPause(false);
        }

        public void RestartRace()
        {
            if (_state == State.Menu || _state == State.Garage) return;
            Time.timeScale = 1f;
            _ui.ShowPause(false);
            StartRace(IsRaceMode);
            _returnToRoadTimer = -1f;
        }

        public void QuitToMenu()
        {
            bool inRace = _state == State.Racing || _state == State.Countdown || _state == State.Paused;
            if (inRace && IsRaceMode && !_playerFinished && !_paidOut)
            {
                _paidOut = true;
                Profile.Money += Economy.DnfReward;
                if (BestLapSecSession > 0f && (Profile.BestLapSec <= 0f || BestLapSecSession < Profile.BestLapSec))
                    Profile.BestLapSec = BestLapSecSession;
                ProfileStore.Save(Profile);
                _ui.Notify($"+{Economy.DnfReward} cr (DNF)");
            }
            GoMenu();
        }

        // ---------- race ----------

        void PositionOnTrack(Transform root, TrackProfile profile, float distance, float lane)
        {
            var fr = profile.FrameAt(distance);
            root.position = fr.Position + fr.Right * lane + Vector3.up * 0.02f;
            root.rotation = Quaternion.LookRotation(fr.Forward, Vector3.up);
        }

        public void StartRace(bool isRace)
        {
            IsRaceMode = isRace;
            Application.targetFrameRate = -1; // race: uncapped again (menu caps at 60)
            _returnToRoadTimer = -1f;
            _returnPending = false;
            _rPrevHeld = false;
            _rHoldTime = 0f;
            _rHoldLock = false;
            DeselectUI();
            Time.timeScale = 1f;
            CleanupBots();
            if (_playerBuilt != null) { _playerBuilt.Dispose(); _playerBuilt = null; }

            var def = GameData.Tracks[Mathf.Clamp(SelectedTrackIndex, 0, GameData.Tracks.Length - 1)];
            CurrentProfile = _trackBuilder.BuildTrack(def);
            _trackBuilder.SetVisible(true);
            if (_podiumGroup != null) _podiumGroup.SetActive(false);

            var pal = def.palette;
            if (pal != null)
            {
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogColor = pal.Fog();
                RenderSettings.fogStartDistance = 220f;
                RenderSettings.fogEndDistance = def.IsFullMap ? 4200f : 2400f; // full map: 4.2 km sightline + streamed terrain ring
                // Phase 2: gradient (trilight) ambient + warm sun from the
                // track palette (was: flat ambient + white sun).
                KareraLighting.ApplyAmbient(pal, AmbientIntensity);
                KareraLighting.ApplySun(_sunLight, pal, SunIntensity, SunWarmth);
                SetSky(pal.Sky());
                // Procedural cloud sky (from Clouds.blend look), palette-driven.
                var skyShader = Shader.Find("Karera/SkyClouds");
                if (skyShader != null)
                {
                    if (_skyMat == null) _skyMat = new Material(skyShader);
                    var skyMat = _skyMat;
                    skyMat.SetColor("_Zenith", pal.Sky());
                    skyMat.SetColor("_Horizon", pal.Fog());
                    var sun = FindAnyObjectByType<Light>(FindObjectsInactive.Include);
                    Vector3 sunDir = sun != null && sun.type == LightType.Directional
                        ? -sun.transform.forward
                        : new Vector3(0.4f, 0.6f, 0.3f);
                    skyMat.SetVector("_SunDir", sunDir.normalized);
                    skyMat.SetFloat("_Coverage", 0.60f);
                    skyMat.SetFloat("_CloudScale", 0.95f);
                    // Phase 4 haze band (per-theme strength; colour = fog).
                    skyMat.SetColor("_HazeColor", pal.Fog());
                    string theme = def.theme ?? "";
                    skyMat.SetFloat("_HazeStrength", theme == "canyon" ? 0.5f : theme == "coast" ? 0.35f : theme == "peaks" ? 0.3f : 0.4f);
                    ApplySkyDomeMaterial(skyMat);
                }
                else Debug.LogWarning("Skybox: Karera/SkyClouds shader NOT FOUND");
                // Reflection cubemaps render once per race, after sky/fog/
                // ambient are in place (one-time load cost, no per-frame cost).
                if (_trackBuilder != null) _trackBuilder.RenderReflectionProbes();
            }

            TotalLaps = CurrentProfile.IsSprint ? 1 : def.laps; // sprint: single A->B run
            _finishDist = TotalLaps * CurrentProfile.Length;
            TotalRacers = isRace ? 6 : 1;

            var playerDef = Profile.CurrentDef();
            var tuning = Profile.TuningFor(playerDef.id);
            float hw0 = CurrentProfile.FrameAt(0f).HalfWidth;

            _playerBuilt = CarVisualFactory.Build(playerDef, tuning.paint, true, tuning);
            const float playerBehind = 30f;
            float spawnS = CurrentProfile.IsSprint ? 0f : -playerBehind; // sprint starts AT A (Corlandia)
            PositionOnTrack(_playerBuilt.Root.transform, CurrentProfile, spawnS, hw0 * 0.35f);
            if (_playerBuilt.Controller != null)
            {
                _playerBuilt.Controller.ControlsEnabled = false;
                _playerBuilt.Controller.ResetRaceState();
                var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
                if (rb != null) rb.isKinematic = true;
            }

            if (isRace)
            {
                for (int i = 0; i < 5; i++)
                {
                    int ci = (System.Array.IndexOf(GameData.Cars, playerDef) + 1 + i * 3) % GameData.Cars.Length;
                    var botDef = GameData.Cars[ci];
                    var built = CarVisualFactory.Build(botDef, "", false, null);
                    var botGo = built.Root;
                    var bot = botGo.AddComponent<BotDriver>();
                    float behind = 8f + i * 6f;
                    float lane = (i % 2 == 0 ? -0.35f : 0.35f) * hw0;
                    // Sprint: player starts last at A, bots staggered ahead.
                    float botStart = CurrentProfile.IsSprint ? (50f + i * 9f) : -behind;
                    PositionOnTrack(botGo.transform, CurrentProfile, botStart, lane);
                    bot.Init(CurrentProfile, built, botDef, BotNames[i % BotNames.Length], botStart, 0.86f + i * 0.022f, i * 1.7f);
                    bot.Builder = _trackBuilder;
                    Bots.Add(bot);
                    _botFinished.Add(false);
                }
            }

            _playerDistance = spawnS;
            _lastClosestS = CurrentProfile.Wrap(spawnS);
            _nextLapBoundary = 0f;
            _lapStartTime = 0f;
            _finishedCount = 0;
            _finalPlace = TotalRacers;
            _playerFinished = false;
            _paidOut = false;
            _farTimer = 0f;
            _farWarned = false;
            _fmOffRoadScan = 0f;
            _fmOffRoadTimer = 0f;
            _fmOffRoadDist = 0f;
            _fmOffRoadWarned = false;
            RaceTimeSec = 0f;
            LastLapSec = 0f;
            BestLapSecSession = 0f;
            CurrentLap = 1;
            PlayerPlace = TotalRacers;

            if (_chaseCam != null)
            {
                _chaseCam.mode = ChaseCamera.CamMode.Chase;
                _chaseCam.SetTarget(_playerBuilt.Root.transform);
            }
            if (_engine != null) _engine.controller = _playerBuilt.Controller;

            _ui.BuildMinimap(CurrentProfile, IsFullMapWorld);
            _ui.HideResults();
            _ui.ShowPause(false);
            _ui.ShowMenuPanelOff();
            _ui.ShowGaragePanelOff();
            _ui.ShowHud(true);
            if (_engine != null) _engine.PlayStart(); // Trueno: crank-to-idle ignition one-shot
            _state = State.Countdown;
            _countdownTimer = 3.4f;
            _ui.SetCountdown("3");
        }

        void FinishRace()
        {
            if (_playerFinished) return;
            _returnToRoadTimer = -1f;
            _returnPending = false;
            _playerFinished = true;
            _finishedCount++;
            _finalPlace = _finishedCount;
            PlayerPlace = _finalPlace;
            int payout = 0;
            if (IsRaceMode)
            {
                payout = Economy.RacePayout(_finalPlace, true);
                _paidOut = true;
                Profile.Money += payout;
                Profile.Races++;
                if (_finalPlace == 1) Profile.Wins++;
                if (BestLapSecSession > 0f && (Profile.BestLapSec <= 0f || BestLapSecSession < Profile.BestLapSec))
                    Profile.BestLapSec = BestLapSecSession;
                Profile.CarId = Profile.CurrentDef().id;
                ProfileStore.Save(Profile);
            }
            if (_playerBuilt != null && _playerBuilt.Controller != null)
                _playerBuilt.Controller.ControlsEnabled = false;
            _state = State.Finished;
            string text = IsRaceMode
                ? $"YOU FINISHED P{_finalPlace} OF {TotalRacers}\n\nRace time   {KareraUI.FormatTime(RaceTimeSec)}\nBest lap     {KareraUI.FormatTime(BestLapSecSession)}\nPayout       +{Economy.FormatCredits(payout)} cr\nBalance      {Economy.FormatCredits(Profile.Money)} cr"
                : $"Free drive complete\n\nTime {KareraUI.FormatTime(RaceTimeSec)}";
            _ui.SetCountdown("");
            _ui.ShowResultsPanel(text);
        }

        void RespawnPlayer(string message = "Reset to track centre")
        {
            if (_playerBuilt == null || _playerBuilt.Root == null || CurrentProfile == null) return;
            var carPos = _playerBuilt.Root.transform.position;
            bool fm = _trackBuilder != null && _trackBuilder.IsFullMapTrack;
            _fmOffRoadScan = 0f; _fmOffRoadTimer = 0f; _fmOffRoadDist = 0f; _fmOffRoadWarned = false;
            if (fm && _trackBuilder.TryNearestRoadPoint(carPos, _playerBuilt.Root.transform.forward, out Vector3 rp, out Vector3 rf))
            {
                _playerBuilt.Root.transform.position = rp + Vector3.up * 0.25f;
                _playerBuilt.Root.transform.rotation = Quaternion.LookRotation(rf, Vector3.up);
                var rrb = _playerBuilt.Root.GetComponent<Rigidbody>();
                if (rrb != null) { rrb.linearVelocity = Vector3.zero; rrb.angularVelocity = Vector3.zero; }
                if (_playerBuilt.Controller != null) _playerBuilt.Controller.ResetDynamicState();
                _trackBuilder.FullMapSnap(rp);
                Physics.SyncTransforms();
                _ui.Notify(message);
                return;
            }
            CurrentProfile.ClosestS(carPos, _lastClosestS, out float s, out float lateral);
            if (Mathf.Abs(lateral) > 40f)
            {
                // Deep off-road: the hint-window search (±90 samples) can miss the
                // true nearest centreline point and land still off-road (feels like
                // the press did nothing). Coarse global search, then refine.
                float bestD = float.MaxValue; float bestS = s;
                for (int i = 0; i < CurrentProfile.Count; i += 5)
                {
                    float d = (CurrentProfile.Points[i] - carPos).sqrMagnitude;
                    if (d < bestD) { bestD = d; bestS = i * CurrentProfile.Ds; }
                }
                CurrentProfile.ClosestS(carPos, bestS, out s, out lateral);
            }
            var fr = CurrentProfile.FrameAt(s);
            // Slight lane offset (deterministic by s) so we don't materialize
            // exactly on top of a passing bot at the centreline.
            float lane = Mathf.Sin(s * 12.9898f) * fr.HalfWidth * 0.45f;
            _playerBuilt.Root.transform.position = fr.Position + fr.Right * lane + Vector3.up * 0.15f;
            _playerBuilt.Root.transform.rotation = Quaternion.LookRotation(fr.Forward, Vector3.up);
            var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
            if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            // Clear transient state (active reverse unstuck-pulse, stuck timers,
            // queued slowdowns, gear/RPM) — otherwise it resumes the instant
            // controls restore and drives the car straight back off the road.
            if (_playerBuilt.Controller != null) _playerBuilt.Controller.ResetDynamicState();
            if (fm && _trackBuilder != null) _trackBuilder.FullMapSnap(_playerBuilt.Root.transform.position);
            Physics.SyncTransforms();
            _lastClosestS = s;
            _ui.Notify(message);
        }

        float WrapDelta(float d, float len)
        {
            while (d > len * 0.5f) d -= len;
            while (d < -len * 0.5f) d += len;
            return d;
        }

        void UpdateRaceProgress(float dt)
        {
            if (_playerBuilt == null || _playerBuilt.Root == null || PlayerCtrl == null || CurrentProfile == null) return;
            RaceTimeSec += dt;
            var pos = _playerBuilt.Root.transform.position;
            bool fm = _trackBuilder != null && _trackBuilder.IsFullMapTrack;
            if (fm)
            {
                // Full map: open 20.8 x 28.2 km tile world. No lateral road
                // net; only recover if off the map or fallen through terrain.
                if (pos.y < _trackBuilder.FullMapFloorY || !_trackBuilder.FullMapContains(pos))
                { RespawnPlayer("Returned to the road"); return; }
                if (pos.y < _trackBuilder.FullMapHeightAt(pos) - 8f)
                { RespawnPlayer("Returned to the road"); return; }
                // Off-road recovery: if the car wanders far from any road,
                // warn and return it after 2.5 s (or immediately past 90 m).
                // Distance to the nearest road triangle is sampled ~3x/s.
                _fmOffRoadScan -= dt;
                if (_fmOffRoadScan <= 0f)
                {
                    _fmOffRoadScan = 0.30f;
                    if (_trackBuilder.TryNearestRoadPoint(pos, _playerBuilt.Root.transform.forward, out Vector3 nrp, out Vector3 _))
                    {
                        float ddx = pos.x - nrp.x, ddz = pos.z - nrp.z;
                        _fmOffRoadDist = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                    }
                    else _fmOffRoadDist = 0f;
                }
                if (_fmOffRoadDist > 70f)
                {
                    if (!_fmOffRoadWarned) { _fmOffRoadWarned = true; _ui.Notify("Far from road - returning to road soon"); }
                    _fmOffRoadTimer += dt;
                }
                else { _fmOffRoadTimer = 0f; _fmOffRoadWarned = false; }
                if (_fmOffRoadDist > 90f || _fmOffRoadTimer > 2.5f)
                {
                    _fmOffRoadTimer = 0f;
                    _fmOffRoadWarned = false;
                    RespawnPlayer("Returned to the road");
                    return;
                }
            }
            // The distant ground is a fixed topology mesh now (it follows the
            // road elevation), so it is never recentred under the player; the
            // 300 m margin beyond the track bounds plus the far-from-track
            // return below keeps the car on it.
            if (!fm && pos.y < CurrentProfile.MinY - 6f) { RespawnPlayer("Returned to the road"); return; }

            CurrentProfile.ClosestS(pos, _lastClosestS, out float s, out float lateral);
            float delta = WrapDelta(s - _lastClosestS, CurrentProfile.Length);
            _lastClosestS = s;
            _playerDistance += delta;

            // Sprint finish: clamped distance caps at exactly Length, so the
            // lap-boundary >= check can miss by float dust. Trigger explicitly.
            if (CurrentProfile.IsSprint && IsRaceMode && !_playerFinished && _playerDistance >= _finishDist - 0.5f)
            {
                FinishRace();
                return;
            }

            // Underground recovery: if the car somehow ended up well below the
            // expected road/terrain surface at its position, return it to the road.
            if (!fm && _trackBuilder != null)
            {
                var frAtS = CurrentProfile.FrameAt(s);
                float expectedY = _trackBuilder.TerrainHeightAt(frAtS, lateral, s);
                if (pos.y < expectedY - 2.5f) { RespawnPlayer("Returned to the road"); return; }
            }

            // Open map with a safety net: no walls or edges anywhere, but if you
            // get far from the centreline you are returned to the road.
            if (!fm)
            {
                float absLat = Mathf.Abs(lateral);
                if (absLat > 70f)
                {
                    if (!_farWarned) { _farWarned = true; _ui.Notify("Far from track — returning to road soon"); }
                    _farTimer += dt;
                }
                else { _farTimer = 0f; _farWarned = false; }
                if (absLat > 90f || _farTimer > 2.5f)
                {
                    _farTimer = 0f;
                    _farWarned = false;
                    RespawnPlayer("Returned to the road");
                    return;
                }
            }

            // Lap boundaries at 0, L, 2L ... finish at laps*L (spawn was behind the line).
            while (_playerDistance >= _nextLapBoundary)
            {
                float boundary = _nextLapBoundary;
                _nextLapBoundary += CurrentProfile.Length;
                if (boundary <= 0f)
                {
                    _lapStartTime = RaceTimeSec;
                }
                else
                {
                    LastLapSec = RaceTimeSec - _lapStartTime;
                    if (BestLapSecSession <= 0f || LastLapSec < BestLapSecSession) BestLapSecSession = LastLapSec;
                    _lapStartTime = RaceTimeSec;
                    if (IsRaceMode && boundary >= _finishDist - 0.5f)
                    {
                        FinishRace();
                        return;
                    }
                }
            }
            CurrentLap = Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(_playerDistance, 0f) / CurrentProfile.Length) + 1, 1, TotalLaps);

            // Ranking by unwrapped distance.
            int place = 1;
            for (int i = 0; i < Bots.Count; i++)
            {
                var b = Bots[i];
                if (b == null) continue;
                if (b.Distance > _playerDistance) place++;
                if (i < _botFinished.Count && !_botFinished[i] && b.Distance >= _finishDist)
                {
                    _botFinished[i] = true;
                    _finishedCount++;
                }
            }
            PlayerPlace = Mathf.Clamp(place, 1, TotalRacers);

        }

        // Clear UI selection so gameplay keys (especially Space) can never
        // re-trigger a menu button that was clicked earlier.
        static void DeselectUI()
        {
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        void StartReturnToRoad()
        {
            if (_playerBuilt == null || _playerBuilt.Controller == null || _playerBuilt.Root == null) return;
            _returnToRoadTimer = 1.5f;
            var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = true; // freeze in place during the countdown
            _playerBuilt.Controller.ControlsEnabled = false;
            _ui.SetCountdown("1.50");
            _ui.Notify("Returning to road...");
        }

        void CancelReturnToRoad()
        {
            _returnToRoadTimer = -1f;
            _returnPending = false;
            if (_playerBuilt != null && _playerBuilt.Root != null)
            {
                var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
                if (rb != null) rb.isKinematic = false;
            }
            if (_playerBuilt?.Controller != null) _playerBuilt.Controller.ControlsEnabled = true;
            _ui.SetCountdown("");
        }

        void PauseGame()
        {
            if (_returnToRoadTimer >= 0f) CancelReturnToRoad();
            if (_state != State.Racing && _state != State.Countdown) return;
            _stateBeforePause = _state;
            _state = State.Paused;
            Time.timeScale = 0f;
            _ui.ShowPause(true);
        }

        void Update()
        {
            if (_engine != null)
            {
                _engine.controller = PlayerCtrl;
                _engine.active = _state == State.Racing || _state == State.Countdown || _state == State.Finished;
            }
            // Full map streams 650 m cells around the player (LOD + near colliders).
            if (_trackBuilder != null && _trackBuilder.IsFullMapTrack && _playerBuilt != null && _playerBuilt.Root != null)
                _trackBuilder.FullMapTick(_playerBuilt.Root.transform.position);

            // Return-to-road key (R primary; Backspace/Enter alternates) via LEVEL
            // sampling, synced every frame BEFORE any early return (Escape block
            // below) so no frame ordering can desync it. Trigger = fresh edge OR
            // 0.4s accumulated hold (covers ghosting/flickery contact while WASD
            // is held, where single-frame edges can be missed); latched until
            // release so one press = one return, never zero or two.
            bool rHeldNow = Input.GetKey(KeyCode.R) || Input.GetKey(KeyCode.Backspace)
                || Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter);
            bool rEdge = Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Backspace)
                || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)
                || (rHeldNow && !_rPrevHeld);
            _rPrevHeld = rHeldNow;
            _rHoldTime = rHeldNow ? _rHoldTime + Time.deltaTime : Mathf.Max(0f, _rHoldTime - Time.deltaTime);
            if (!rHeldNow) _rHoldLock = false;
            bool rTrigger = (rEdge || _rHoldTime >= 0.35f) && !_rHoldLock;

            if (Input.GetKeyDown(KeyCode.M))
            {
                if (_state == State.Racing || _state == State.Countdown || _state == State.Finished)
                {
                    _ui.ToggleFullMap();
                    if (_ui.FullMapOpen) _ui.Notify("Full map — M to close");
                }
            }
            if (Input.GetKeyDown(KeyCode.N))
            {
                AudioListener.pause = !AudioListener.pause;
                _ui.Notify(AudioListener.pause ? "Muted (N)" : "Sound on (N)");
            }

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.P))
            {
                if (_state == State.Paused) ResumePause();
                else if (_state == State.Racing || _state == State.Countdown) PauseGame();
                else if (_state == State.Garage) GoMenu();
                else if (_state == State.Finished) GoMenu();
                return;
            }

            // R: timed return to road (1.50s decimal countdown). One press starts
            // it; further presses while counting are ignored (no cancel toggle).
            // Pressing during the race Countdown queues the return for GO.
            // (Race restart now lives in the pause menu.)
            if (rTrigger)
            {
                if (_state == State.Racing && _returnToRoadTimer < 0f)
                {
                    _rHoldLock = true;
                    StartReturnToRoad();
                    return;
                }
                if (_state == State.Countdown)
                {
                    _returnPending = true;
                    _rHoldLock = true;
                    _ui.Notify("Return queued — starts at GO");
                }
            }

            if (Input.GetKeyDown(KeyCode.F) && _state == State.Racing)
            {
                if (_returnToRoadTimer >= 0f) CancelReturnToRoad();
                RespawnPlayer();
                return;
            }

            if (_state == State.Countdown)
            {
                _countdownTimer -= Time.deltaTime;
                if (_countdownTimer > 2.4f) _ui.SetCountdown("3");
                else if (_countdownTimer > 1.4f) _ui.SetCountdown("2");
                else if (_countdownTimer > 0.4f) _ui.SetCountdown("1");
                else if (_countdownTimer > 0f) _ui.SetCountdown("GO!");
                else
                {
                    _ui.SetCountdown("");
                    _state = State.Racing;
                    RaceTimeSec = 0f;
                    _lapStartTime = 0f;
                    if (_playerBuilt != null)
                    {
                        var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
                        if (rb != null) rb.isKinematic = false;
                        if (_playerBuilt.Controller != null) _playerBuilt.Controller.ControlsEnabled = true;
                    }
                    if (_returnPending)
                    {
                        _returnPending = false;
                        StartReturnToRoad();
                    }
                    _ui.Notify(IsRaceMode ? "Race on — 3 laps" : "Free drive — no laps");
                }
            }
            else if (_state == State.Racing)
            {
                if (_returnToRoadTimer >= 0f)
                {
                    _returnToRoadTimer -= Time.deltaTime;
                    if (_returnToRoadTimer <= 0f)
                    {
                        _returnToRoadTimer = -1f;
                        _ui.SetCountdown("");
                        if (_playerBuilt != null && _playerBuilt.Root != null)
                        {
                            var rb = _playerBuilt.Root.GetComponent<Rigidbody>();
                            if (rb != null) rb.isKinematic = false;
                        }
                        RespawnPlayer("Returned to the road (R)");
                        if (_playerBuilt?.Controller != null) _playerBuilt.Controller.ControlsEnabled = true;
                    }
                    else _ui.SetCountdown(_returnToRoadTimer.ToString("0.00"));
                }
                UpdateRaceProgress(Time.deltaTime);
            }
            else if (_state == State.Finished)
            {
                PlayerPlace = _finalPlace;
            }
        }
    }
}
