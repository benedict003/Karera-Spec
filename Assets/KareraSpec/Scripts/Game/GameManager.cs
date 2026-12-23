using System.Collections;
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
        enum State { Menu, Garage, Loading, Countdown, Racing, Paused, Finished }

        static readonly string[] BotNames = { "Mika", "Ren", "Sora", "Vale", "Noa" };
        static readonly Vector3 PodiumPos = new Vector3(500f, 0f, 500f);
        const float PodiumTopY = 0.80f;

        public ProfileData Profile { get; private set; }
        public int SelectedTrackIndex { get; private set; }
        public bool IsRaceMode { get; private set; } = true;
        public string GarageCarId { get; private set; } = "coupe";

        public VehicleController PlayerCtrl => _playerBuilt != null ? _playerBuilt.Controller : null;
        public string DebugStateName => _state.ToString();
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

        // Phase 3 post-processing tunables (AgX tone map + grade + vignette;
        // bloom is strong-GPU only). Applied once at startup. PostExposure is
        // a linear multiplier: start at 1.0, tune only inside 0.8 .. 1.3
        // (KareraPostFx converts it to EV and clamps it).
        public float PostExposure = 1.3f;
        public float GradeContrast = 14f;
        public float GradeSaturation = 20f;
        public float VignetteIntensity = 0.20f;
        public float BloomIntensity = 0.45f;
        UnityEngine.Rendering.Volume _postVolume;

        KareraUI _ui;
        LoadingScreen _loading;
        bool _editorMode; // 3D FullMap editor (-mapEditor): own camera/input/streaming
        bool _loadingRace;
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
        // Spec 10 weather state (game-wide): G toggles rain; RainWetness ramps
        // toward the toggle target and every car lerps its sim config toward it.
        static bool _rainOn;
        public static float RainWetness { get; private set; }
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
        float _fmOffRoadDrop;
        const float RaceOffRoadMinReturnDistance = 20f;
        bool _fmOffRoadWarned;
        float _fmFlippedTimer;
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
            // Dev diagnostics (`-perf`): frame-time windows + streaming events.
            if (KareraPerf.Enabled && GetComponent<PerfProbe>() == null) gameObject.AddComponent<PerfProbe>();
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
                // Dev tuning: `-exposure <mult>` overrides PostExposure at boot
                // (still clamped to 0.8 .. 1.3 inside KareraPostFx).
                var expArgs = System.Environment.GetCommandLineArgs();
                int expArg = System.Array.IndexOf(expArgs, "-exposure");
                if (expArg >= 0 && expArg + 1 < expArgs.Length
                    && float.TryParse(expArgs[expArg + 1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float expMul))
                    PostExposure = expMul;
                SetupPostFx();
            }
            _ui.Manager = this;
            var loadingGo = new GameObject("LoadingScreen");
            loadingGo.transform.SetParent(transform, false);
            _loading = loadingGo.AddComponent<LoadingScreen>();
            BuildPodium();
            GoMenu();
            // Ops/dev: `-optimalTune` applies the optimal tune to the current
            // car at boot (e.g. to re-tune a save after a balance change).
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-optimalTune") >= 0)
                ApplyOptimalTuning();
            // Ops/dev: `-car <id>` drives a catalogue car for this run only
            // (does not change the saved profile), e.g. `-car impreza22b -tile C1`.
            {
                var carArgs = System.Environment.GetCommandLineArgs();
                int carArg = System.Array.IndexOf(carArgs, "-car");
                if (carArg >= 0 && carArg + 1 < carArgs.Length)
                {
                    GameData.Load();
                    foreach (var c in GameData.Cars)
                        if (c.id == carArgs[carArg + 1]) { Profile.CarId = c.id; GarageCarId = c.id; break; }
                }
            }
            // Ops/dev: `-driveTest` enters Free Drive and runs a scripted held-
            // input handling test (DriveTestProbe), then quits with a summary.
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-driveTest") >= 0)
            {
                var probe = gameObject.AddComponent<DriveTestProbe>();
                probe.Manager = this;
                StartRace(false);
            }
            // Ops/dev: `-tile XX` enters Free Drive and teleports to the
            // centre road of tile A1..F4 (inspection / screenshot captures).
            var clArgs = System.Environment.GetCommandLineArgs();
            int tileArg = System.Array.IndexOf(clArgs, "-tile");
            if (tileArg >= 0 && tileArg + 1 < clArgs.Length)
            {
                StartRace(false);
                bool ok = TeleportToTile(clArgs[tileArg + 1].ToUpperInvariant());
                Debug.Log($"DevTile: teleport to {clArgs[tileArg + 1]} -> {ok} (current={CurrentTileId})");
            }
            // 3D FullMap editor: `-mapEditor` enters the FullMap with the free-fly
            // editor (FullMapEditorController). `-editorTest` runs a headless
            // self test and quits.
            if (System.Array.IndexOf(clArgs, "-mapEditor") >= 0)
            {
                StartRace(false);
                StartFullMapEditorMode();
            }
            // Ops/dev: `-cell ci,cz` enters Free Drive and teleports onto the
            // nearest road to that 650 m cell centre (dense urban inspection).
            int cellArg = System.Array.IndexOf(clArgs, "-cell");
            if (cellArg >= 0 && cellArg + 1 < clArgs.Length)
            {
                var parts = clArgs[cellArg + 1].Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out int ci) && int.TryParse(parts[1], out int cz))
                {
                    StartRace(false);
                    bool ok = TeleportToCell(ci, cz);
                    Debug.Log($"DevCell: teleport to {ci},{cz} -> {ok} (current={CurrentTileId})");
                }
            }
            // Ops/dev: `-teleport x,z[,fx,fz]` enters Free Drive and parks the car
            // on the nearest FullMap road to world (x,z), facing (fx,fz) when
            // given - used to look at a chosen spot (e.g. a corn field) while
            // the car stands still.
            int tpArg = System.Array.IndexOf(clArgs, "-teleport");
            if (tpArg >= 0 && tpArg + 1 < clArgs.Length && System.Array.IndexOf(clArgs, "-cell") < 0 && System.Array.IndexOf(clArgs, "-tour") < 0)
            {
                var parts = clArgs[tpArg + 1].Split(',');
                if (parts.Length >= 2
                    && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tpx)
                    && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tpz))
                {
                    StartRace(false);
                    Vector3 fwd = Vector3.forward;
                    if (parts.Length >= 4
                        && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tpfx)
                        && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tpfz))
                        fwd = new Vector3(tpfx, 0f, tpfz);
                    Vector3 tpp = Vector3.zero, tpf = fwd;
                    bool ok = _trackBuilder != null && _playerBuilt != null && _playerBuilt.Root != null;
                    if (ok) ok = _trackBuilder.TryNearestRoadPoint(new Vector3(tpx, 0f, tpz), fwd, out tpp, out tpf);
                    if (ok)
                    {
                        ApplyTeleport(tpp, tpf);
                        Debug.Log($"DevTeleport: {tpx:0.0},{tpz:0.0} -> {tpp.x:0.0},{tpp.y:0.0},{tpp.z:0.0} fwd={tpf.x:0.00},{tpf.z:0.00} tile={CurrentTileId}");
                    }
                    else Debug.Log($"DevTeleport: {tpx:0.0},{tpz:0.0} -> no road point");
                }
            }
            // Ops/dev: `-park x,z[,fx,fz]` parks the car exactly at world (x,z),
            // off-road allowed (roadside grass inspection).
            int parkArg = System.Array.IndexOf(clArgs, "-park");
            if (parkArg >= 0 && parkArg + 1 < clArgs.Length && cellArg < 0 && tpArg < 0 && System.Array.IndexOf(clArgs, "-tour") < 0)
            {
                var parts = clArgs[parkArg + 1].Split(',');
                if (parts.Length >= 2
                    && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pkx)
                    && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pkz))
                {
                    StartRace(false);
                    Vector3 fwd = Vector3.forward;
                    if (parts.Length >= 4
                        && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pkfx)
                        && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pkfz))
                        fwd = new Vector3(pkfx, 0f, pkfz);
                    if (_playerBuilt != null && _playerBuilt.Root != null && _trackBuilder != null)
                    {
                        ApplyTeleport(new Vector3(pkx, 0f, pkz), fwd);
                        Debug.Log($"DevPark: {pkx:0.0},{pkz:0.0} fwd={fwd.x:0.00},{fwd.z:0.00}");
                    }
                }
            }
            // Ops/dev: `-tour [seconds]` drives the player car along the FullMap
            // road-trip route so streaming runs like a real drive, then quits
            // (use with `-perf` to record frame times; see KareraPerf.cs).
            int tourArg = System.Array.IndexOf(clArgs, "-tour");
            if (tourArg >= 0)
            {
                // Always build the race player: GoMenu may already have built a
                // podium car (_playerBuilt != null), and the tour needs CurrentProfile.
                StartRace(false);
                float tourSec = 60f;
                if (tourArg + 1 < clArgs.Length)
                    float.TryParse(clArgs[tourArg + 1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out tourSec);
                var tour = gameObject.AddComponent<TourProbe>();
                tour.Init(tourSec, 24f);
            }
        }

        void StartFullMapEditorMode()
        {
            _editorMode = true;
            if (_ui != null)
            {
                _ui.ShowHud(false);
                _ui.ShowPause(false);
                _ui.HideResults();
                _ui.ShowMenuPanelOff();
                _ui.ShowGaragePanelOff();
                _ui.SetCountdown("");
            }
            if (_chaseCam != null) _chaseCam.enabled = false;
            if (_playerBuilt != null && _playerBuilt.Controller != null)
            {
                _playerBuilt.Controller.ControlsEnabled = false;
                var inp = _playerBuilt.Controller.GetComponent<VehicleInput>();
                if (inp != null)
                {
                    // neutral scripted input: WASD/QE drive the editor camera, not the car
                    inp.driveTestScripted = true;
                    inp.driveTestThrottle = 0f;
                    inp.driveTestSteerRaw = 0f;
                    inp.driveTestFrontBrake = false;
                    inp.driveTestHandbrake = true;
                }
            }
            var ed = gameObject.AddComponent<FullMapEditorController>();
            ed.Init(_cam, _trackBuilder, _playerBuilt != null ? _playerBuilt.Root.transform : null);
            Debug.Log("FullMapEditor3D: editor mode started");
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
            // URP reads its quality settings from the pipeline asset, not from
            // QualitySettings.*: the default Ultra tier runs URP_High (HDR, MSAA
            // 2x, 2048 shadow map, 3 cascades over 100 m, full render scale)
            // whatever QualitySettings.shadow* says. On weak GPUs swap in
            // Resources/Settings/URP_Weak for this session: no MSAA, 0.85 render
            // scale, 1024 shadow map, 2 cascades over 70 m, 4 lights per object
            // (HDR and all content stay the same).
            string pipeName = "project default";
            if (weakGpu)
            {
                var weak = Resources.Load<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>("Settings/URP_Weak");
                if (weak != null)
                {
                    QualitySettings.renderPipeline = weak;
                    pipeName = weak.name;
                }
            }
            var activePipe = QualitySettings.renderPipeline != null
                ? QualitySettings.renderPipeline
                : UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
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
                      $"shadowRes={QualitySettings.shadowResolution} dist={QualitySettings.shadowDistance:0}m cascades={QualitySettings.shadowCascades} " +
                      $"pipeline={pipeName} ({activePipe?.GetType().Name})");
        }

        /// <summary>Phase 3: build the runtime post-processing Volume (AgX
        /// tone map, ACES fallback, + grade + vignette; bloom only on strong
        /// GPUs) and enable it on the main camera. The HUD lives on Screen
        /// Space Overlay canvases / OnGUI, so it is drawn after the post pass
        /// and never tone mapped.</summary>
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
            p.exposure = PostExposure;
            p.contrast = GradeContrast;
            p.saturation = GradeSaturation;
            p.vignette = VignetteIntensity;
            p.bloomIntensity = BloomIntensity;
            _postVolume = KareraPostFx.BuildVolume(gameObject, p);
            KareraPostFx.EnableCameraPost(_cam);
            Debug.Log($"PostFx: {KareraPostFx.TonemapperName()} exposure={PostExposure} (EV {KareraPostFx.ExposureToEv(PostExposure):+0.00;-0.00}) " +
                      $"contrast={GradeContrast} sat={GradeSaturation} vignette={VignetteIntensity} bloom={!weak} (weakGpu={weak})");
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
            Shader.SetGlobalColor("_KareraWaterZenith", new Color(0.07f, 0.34f, 0.78f));
            Shader.SetGlobalColor("_KareraWaterHorizon", new Color(0.58f, 0.82f, 0.96f));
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

            // Lush forest street: a quiet asphalt road running into dense
            // tropical woodland, with sidewalks, curbs, lane paint and lamps.
            // The UI lobby cards sit over the edges; the centre stays open.
            const float groundY = 0.70f;
            const float roadTopY = 0.80f;

            var grass = GameObject.CreatePrimitive(PrimitiveType.Plane);
            grass.name = "ForestFloor";
            Destroy(grass.GetComponent<Collider>());
            grass.transform.SetParent(root, false);
            grass.transform.position = PodiumPos + new Vector3(0f, groundY, 0f);
            grass.transform.localScale = new Vector3(80f, 1f, 80f);
            grass.GetComponent<MeshRenderer>().sharedMaterial = MatUtil.Create(new Color(0.09f, 0.22f, 0.08f), 0f, 0.04f);

            Material asphalt = MatUtil.Create(new Color(0.105f, 0.110f, 0.120f), 0f, 0.22f);
            Material walkMat = MatUtil.Create(new Color(0.42f, 0.41f, 0.38f), 0f, 0.10f);
            Material curbMat = MatUtil.Create(new Color(0.56f, 0.55f, 0.51f), 0f, 0.18f);
            Material lineWhite = MatUtil.Create(new Color(0.86f, 0.86f, 0.83f), 0f, 0.35f);
            Material lineYellow = MatUtil.Create(new Color(0.86f, 0.68f, 0.12f), 0f, 0.35f);
            Material poleMat = MatUtil.Create(new Color(0.20f, 0.21f, 0.22f), 0.6f, 0.45f);
            Material lampMat = MatUtil.Create(new Color(1.0f, 0.86f, 0.58f), 0f, 0.70f);
            if (lampMat.HasProperty("_EmissionColor"))
            {
                lampMat.EnableKeyword("_EMISSION");
                lampMat.SetColor("_EmissionColor", new Color(0.9f, 0.7f, 0.35f));
            }

            void Slab(string name, Vector3 pos, Vector3 size, Material mat)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = name;
                Destroy(go.GetComponent<Collider>());
                go.transform.SetParent(root, false);
                go.transform.position = PodiumPos + pos;
                go.transform.localScale = size;
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            // Street deck (top exactly at the car's wheels), sidewalks and curbs.
            Slab("Street", new Vector3(0f, roadTopY - 0.06f, -25f), new Vector3(9f, 0.12f, 120f), asphalt);
            Slab("WalkL", new Vector3(-6.3f, roadTopY - 0.02f, -25f), new Vector3(2.6f, 0.16f, 120f), walkMat);
            Slab("WalkR", new Vector3(6.3f, roadTopY - 0.02f, -25f), new Vector3(2.6f, 0.16f, 120f), walkMat);
            Slab("CurbL", new Vector3(-4.92f, roadTopY - 0.01f, -25f), new Vector3(0.26f, 0.18f, 120f), curbMat);
            Slab("CurbR", new Vector3(4.92f, roadTopY - 0.01f, -25f), new Vector3(0.26f, 0.18f, 120f), curbMat);
            Slab("EdgeL", new Vector3(-4.40f, roadTopY + 0.006f, -25f), new Vector3(0.12f, 0.01f, 120f), lineWhite);
            Slab("EdgeR", new Vector3(4.40f, roadTopY + 0.006f, -25f), new Vector3(0.12f, 0.01f, 120f), lineWhite);
            for (float dz = 14f; dz > -84f; dz -= 6f)
                Slab("CentreDash", new Vector3(0f, roadTopY + 0.006f, dz), new Vector3(0.14f, 0.01f, 3f), lineYellow);

            // Street lamps along both sidewalks.
            for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 5; i++)
            {
                float lx = side * 5.85f, lz = 6f - i * 18f;
                Slab("LampPole", new Vector3(lx, roadTopY + 2.1f, lz), new Vector3(0.12f, 4.2f, 0.12f), poleMat);
                Slab("LampArm", new Vector3(lx - side * 0.55f, roadTopY + 4.15f, lz), new Vector3(1.1f, 0.10f, 0.10f), poleMat);
                Slab("LampHead", new Vector3(lx - side * 1.05f, roadTopY + 4.05f, lz), new Vector3(0.46f, 0.14f, 0.24f), lampMat);
            }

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
            AddHill("HillL", new Vector3(-52f, 5f, -150f), new Vector3(76f, 21f, 38f), new Color(0.20f, 0.34f, 0.24f));
            AddHill("HillC", new Vector3(6f, 4f, -186f), new Vector3(96f, 26f, 42f), new Color(0.26f, 0.41f, 0.30f));
            AddHill("HillR", new Vector3(56f, 5f, -144f), new Vector3(72f, 22f, 38f), new Color(0.18f, 0.31f, 0.22f));

            // Dense tropical woodland framing the street: Shapespark low-poly
            // plants kit trees (PlantsKitFactory). Nothing tall sits inside
            // the podium orbit radius (~5.6 m), so the camera never clips
            // through foliage.
            var palm = TreePackFactory.GetPalm();
            var bush = TreePackFactory.Get("Bush_average");
            var flowerRed = TreePackFactory.Get("Flower_bush_red");
            var flowerWhite = TreePackFactory.Get("Flower_bush_white");
            var kitTrees = PlantsKitFactory.Trees();
            var rng = new System.Random(8642);
            float Rnd(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            void ForestTree(float x, float z, float scale)
            {
                if (kitTrees == null || kitTrees.Length == 0) return;
                var pick = kitTrees[rng.Next(kitTrees.Length)];
                SpawnMenuVariant(pick, "KitTree", root, PodiumPos + new Vector3(x, groundY, z), Rnd(0f, 360f), scale * 0.72f);
            }

            // Side walls of forest, layered by depth.
            for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 34; i++)
            {
                float z = 12f - i * 2.9f + Rnd(-1.2f, 1.2f);
                float x = side * Rnd(8.5f, 30f);
                ForestTree(x, z, Rnd(0.50f, 1.25f));
            }
            // Back wall closes the horizon.
            for (int i = 0; i < 30; i++)
                ForestTree(Rnd(-36f, 36f), Rnd(-88f, -58f), Rnd(0.60f, 1.35f));

            // Understory: bushes, flowers and ground cover along the verges.
            for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 20; i++)
            {
                float z = 10f - i * 4.4f + Rnd(-1f, 1f);
                float x = side * Rnd(7.0f, 10.5f);
                SpawnMenuVariant(bush, "Bush", root, PodiumPos + new Vector3(x, roadTopY, z), Rnd(0f, 360f), Rnd(0.8f, 1.4f));
                if (i % 2 == 0)
                    SpawnMenuVariant(i % 4 == 0 ? flowerRed : flowerWhite, "Flower", root,
                        PodiumPos + new Vector3(side * Rnd(6.3f, 7.4f), roadTopY, z - 1.6f), Rnd(0f, 360f), Rnd(1.0f, 1.7f));
                if (i % 3 == 0)
                    SpawnMenuNature(rng.Next(2) == 0 ? "bush1" : "bush2", root,
                        PodiumPos + new Vector3(side * Rnd(7.5f, 11f), groundY, z + 1.2f), Rnd(0f, 360f), Rnd(0.5f, 0.9f));
                if (i % 2 == 1)
                    SpawnMenuNature("rosette", root, PodiumPos + new Vector3(side * Rnd(5.9f, 7.2f), roadTopY, z), Rnd(0f, 360f), Rnd(0.7f, 1.2f));
            }

            // Ground-cover tufts along the curbs (kept small).
            for (int i = 0; i < 18; i++)
            {
                float side = (i % 2 == 0) ? -1f : 1f;
                float z = 8f - i * 4.2f;
                SpawnMenuNature("grasstuft", root, PodiumPos + new Vector3(side * Rnd(5.6f, 6.4f), roadTopY, z), i * 37f, Rnd(0.22f, 0.36f));
            }

            SpawnMenuNature("stone1", root, PodiumPos + new Vector3(-7.0f, groundY, -4.4f), 20f, 0.55f);
            SpawnMenuNature("stone2", root, PodiumPos + new Vector3(7.1f, groundY, -4.2f), 110f, 0.62f);
            SpawnMenuNature("stone3", root, PodiumPos + new Vector3(-7.3f, groundY, 1.2f), 200f, 0.5f);
            SpawnMenuNature("stone1", root, PodiumPos + new Vector3(7.6f, groundY, -8.4f), 300f, 0.8f);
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
            tuning.finalDrive = Mathf.Clamp(Mathf.Round((tuning.FinalDriveMult + dir * 0.02f) * 100f) / 100f, 0.60f, 1.50f);
            ProfileStore.Save(Profile);
            _ui.RefreshGarage(this);
        }

        /// <summary>Forza-style gear tune: moves one gear ratio up or down
        /// (1.00 = stock; 0.50..1.60 of the stock ratio).</summary>
        public void AdjustGear(int gear, int dir)
        {
            var def = GarageDef();
            if (def == null || def.gearRatios == null || gear < 0 || gear >= def.gearRatios.Length) return;
            var tuning = Profile.TuningFor(def.id);
            float cur = tuning.GearMult(gear);
            float next = Mathf.Clamp(Mathf.Round((cur + dir * 0.01f) * 100f) / 100f, 0.50f, 1.60f);
            tuning.SetGearMult(gear, next);
            ProfileStore.Save(Profile);
            _ui.RefreshGarage(this);
        }

        public void ResetGearing()
        {
            var def = GarageDef();
            var tuning = Profile.TuningFor(def.id);
            tuning.finalDrive = 0f;
            tuning.gears = null;
            ProfileStore.Save(Profile);
            _ui.Notify("Gearing reset to stock");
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
            ApplyTeleport(rp, rf);
            _ui?.Notify($"Teleported to tile {tileId}");
            return true;
        }

        /// <summary>Dev/inspection: teleport onto the nearest road to the
        /// centre of 650 m streamed cell (ci, cz).</summary>
        public bool TeleportToCell(int ci, int cz)
        {
            if (_playerBuilt == null || _playerBuilt.Root == null || _trackBuilder == null || !_trackBuilder.IsFullMapTrack)
                return false;
            var tr = _playerBuilt.Root.transform;
            if (!_trackBuilder.TryTeleportPointInCell(ci, cz, tr.forward, out Vector3 rp, out Vector3 rf))
                return false;
            ApplyTeleport(rp, rf);
            _ui?.Notify($"Teleported to cell {ci},{cz}");
            return true;
        }

        void ApplyTeleport(Vector3 rp, Vector3 rf)
        {
            var tr = _playerBuilt.Root.transform;
            _fmOffRoadScan = 0f; _fmOffRoadTimer = 0f; _fmOffRoadDist = 0f; _fmOffRoadDrop = 0f; _fmOffRoadWarned = false; _fmFlippedTimer = 0f;
            rp.y = ResolveGroundY(rp, tr) + 0.005f;
            tr.position = rp;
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
        }

        public void StartRaceFromUI() => StartRaceWithLoading(IsRaceMode);

        /// <summary>Show the loading screen, build the FullMap behind it, wait
        /// for the nearby stream queue to settle, then start the countdown.
        /// The loading overlay shows lore + a live 3D model preview that swipes
        /// to the next slide every 30 s while visible.</summary>
        public void StartRaceWithLoading(bool isRace)
        {
            if (_loadingRace) return;
            StartCoroutine(StartRaceWithLoadingRoutine(isRace));
        }

        IEnumerator StartRaceWithLoadingRoutine(bool isRace)
        {
            _loadingRace = true;
            Time.timeScale = 1f;
            DeselectUI();
            _ui.ShowPause(false);
            _ui.HideResults();
            _ui.SetCountdown("");
            _ui.ShowHud(false);
            _ui.ShowMenuPanelOff();
            _ui.ShowGaragePanelOff();
            var def = Profile.CurrentDef();
            if (_loading != null) _loading.Show(true, def, Profile.TuningFor(def.id).paint);
            // Let the overlay paint before the heavy synchronous build.
            yield return null;
            yield return null;
            StartRace(isRace);
            // Hold the countdown while the near cells stream in.
            _state = State.Loading;
            yield return null;
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 3f && _trackBuilder != null && _trackBuilder.FullMapNearPendingCells > 0)
                yield return null;
            yield return null;
            if (_loading != null) _loading.Show(false);
            _state = State.Countdown;
            _countdownTimer = 3.4f;
            _ui.SetCountdown("3");
            _loadingRace = false;
        }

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
            if (_state == State.Menu || _state == State.Garage || _loadingRace) return;
            Time.timeScale = 1f;
            _ui.ShowPause(false);
            StartRaceWithLoading(IsRaceMode);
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

        float ResolveGroundY(Vector3 p, Transform ignoreRoot)
        {
            Vector3 origin = p + Vector3.up * 0.75f;
            var hits = Physics.RaycastAll(origin, Vector3.down, 2.0f, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue, bestY = p.y;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null) continue;
                if (ignoreRoot != null && (h.collider.transform == ignoreRoot || h.collider.transform.IsChildOf(ignoreRoot))) continue;
                if (h.collider.GetComponentInParent<VehicleController>() != null) continue;
                if (h.distance < bestDist) { bestDist = h.distance; bestY = h.point.y; }
            }
            return bestY;
        }

        void PositionOnTrack(Transform root, TrackProfile profile, float distance, float lane)
        {
            var fr = profile.FrameAt(distance);
            Vector3 p = fr.Position + fr.Right * lane;
            p.y = ResolveGroundY(p, root) + 0.005f;
            root.position = p;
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
                // River water Fresnel sky gradient follows the track palette.
                Shader.SetGlobalColor("_KareraWaterHorizon", pal.Fog());
                Shader.SetGlobalColor("_KareraWaterZenith", pal.Sky());
                // Scenic Vista pass: haze starts just past the near valley so
                // the first 1-2 km stay crisp, then blue haze layers the ranges.
                RenderSettings.fogStartDistance = 280f;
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
                    // Scenic Vista pass: leave more blue sky between clouds and
                    // use warm-white cloud tops over the deeper palette zenith.
                    skyMat.SetFloat("_Coverage", 0.52f);
                    skyMat.SetFloat("_CloudScale", 0.88f);
                    skyMat.SetColor("_CloudColor", new Color(1f, 0.98f, 0.95f, 1f));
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
            _fmOffRoadDrop = 0f;
            _fmOffRoadWarned = false;
            _fmFlippedTimer = 0f;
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
            _fmOffRoadScan = 0f; _fmOffRoadTimer = 0f; _fmOffRoadDist = 0f; _fmOffRoadDrop = 0f; _fmOffRoadWarned = false; _fmFlippedTimer = 0f;
            if (fm && _trackBuilder.TryNearestRoadPoint(carPos, _playerBuilt.Root.transform.forward, out Vector3 rp, out Vector3 rf))
            {
                var rt = _playerBuilt.Root.transform;
                rp.y = ResolveGroundY(rp, rt) + 0.005f;
                rt.position = rp;
                rt.rotation = Quaternion.LookRotation(rf, Vector3.up);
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
            Vector3 pp = fr.Position + fr.Right * lane;
            pp.y = ResolveGroundY(pp, _playerBuilt.Root.transform) + 0.005f;
            _playerBuilt.Root.transform.position = pp;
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
                // warn and return it. Races only; Free Drive can roam anywhere.
                // Distance to the nearest road triangle is sampled ~3x/s.
                _fmOffRoadScan -= dt;
                if (_fmOffRoadScan <= 0f)
                {
                    _fmOffRoadScan = 0.25f;
                    if (_trackBuilder.TryNearestRoadPoint(pos, _playerBuilt.Root.transform.forward, out Vector3 nrp, out Vector3 _))
                    {
                        float ddx = pos.x - nrp.x, ddz = pos.z - nrp.z;
                        _fmOffRoadDist = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                        _fmOffRoadDrop = pos.y - nrp.y; // negative when fallen below the road
                    }
                    else { _fmOffRoadDist = 0f; _fmOffRoadDrop = 0f; }
                }
                // Flipped or on its roof: return quickly so a roll cannot trap
                // the player off-road.
                if (Vector3.Dot(_playerBuilt.Root.transform.up, Vector3.up) < 0.15f) _fmFlippedTimer += dt;
                else _fmFlippedTimer = 0f;
                if (IsRaceMode && _fmFlippedTimer > 1.2f)
                {
                    _fmFlippedTimer = 0f;
                    _fmOffRoadTimer = 0f;
                    _fmOffRoadWarned = false;
                    RespawnPlayer("Returned to the road");
                    return;
                }
                if (IsRaceMode)
                {
                    // Races: keep a 20 m buffer from the nearest road before
                    // any normal off-road return. Map-edge/fall-through and
                    // flipped-car safety returns above remain immediate.
                    bool farEnoughToReturn = _fmOffRoadDist > RaceOffRoadMinReturnDistance;
                    bool fellBelow = farEnoughToReturn && _fmOffRoadDrop < -2.5f;
                    // Wading in a river/lake is not off-road: pause the timer and
                    // return while the car touches water (R still returns at once).
                    bool wading = PlayerCtrl != null && PlayerCtrl.WadingDepthM > 0.05f;
                    if (wading)
                    {
                        _fmOffRoadTimer = 0f;
                        _fmOffRoadWarned = false;
                    }
                    else if (_fmOffRoadDist > RaceOffRoadMinReturnDistance || fellBelow)
                    {
                        if (!_fmOffRoadWarned) { _fmOffRoadWarned = true; _ui.Notify("Off-road - returning to the road soon"); }
                        _fmOffRoadTimer += dt;
                    }
                    else { _fmOffRoadTimer = 0f; _fmOffRoadWarned = false; }
                    if (!wading && (_fmOffRoadDist > RaceOffRoadMinReturnDistance || (farEnoughToReturn && (_fmOffRoadDrop < -7f || _fmOffRoadTimer > 1.2f))))
                    {
                        _fmOffRoadTimer = 0f;
                        _fmOffRoadWarned = false;
                        RespawnPlayer("Returned to the road");
                        return;
                    }
                }
                else
                {
                    // Free Drive: no automatic return to the road.
                    _fmOffRoadTimer = 0f;
                    _fmOffRoadWarned = false;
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
            // 3D map editor owns camera, input and FullMap streaming.
            if (_editorMode) return;
            // Grass collisions with the car: Karera/Lite bends grass blades
            // inside the player car capsule down and away (global shader
            // values; radius 0 disables the push when there is no player car).
            if (_playerBuilt != null && _playerBuilt.Root != null)
            {
                Vector3 gp = _playerBuilt.Root.transform.position;
                Vector3 gf = _playerBuilt.Root.transform.forward;
                Shader.SetGlobalVector("_KareraGrassCar", new Vector4(gp.x, gp.y, gp.z, 2.4f));
                Shader.SetGlobalVector("_KareraGrassCarFwd", new Vector4(gf.x, 0f, gf.z, 0f));
            }
            else Shader.SetGlobalVector("_KareraGrassCar", Vector4.zero);
            if (_engine != null)
            {
                _engine.controller = PlayerCtrl;
                _engine.active = _state == State.Racing || _state == State.Countdown || _state == State.Finished;
            }
            // Full map streams 650 m cells around the player (LOD + near
            // colliders), view-aware: cells behind the car's heading (what the
            // chase camera cannot see) stream one LOD coarser.
            if (_trackBuilder != null && _trackBuilder.IsFullMapTrack && _playerBuilt != null && _playerBuilt.Root != null)
            {
                _trackBuilder.FullMapTick(_playerBuilt.Root.transform.position, _playerBuilt.Root.transform.forward);
            }

            // Spec 10 weather: game-wide wetness ramps over ~2 s toward the
            // toggle target; every car's config lerps toward this value (see
            // VehicleController.StepSimulation) so mu drops x(1 - wetness*0.3)
            // and aquaplaning engages per water depth.
            RainWetness = Mathf.MoveTowards(RainWetness, _rainOn ? 1f : 0f, Time.deltaTime * 0.5f);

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
            if (Input.GetKeyDown(KeyCode.G))
            {
                _rainOn = !_rainOn;
                _ui.Notify(_rainOn ? "Rain on (G) — wet grip -30%" : "Rain off (G)");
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
