using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KareraSpec.Editor
{
    /// <summary>
    /// One-click scene builders. The game scene is intentionally tiny
    /// (camera + light + GameManager): tracks, cars and UI are all built at
    /// runtime from Resources data, so the scene file stays clean.
    /// </summary>
    public static class KareraSceneSetup
    {
        static void ConfigureSunLight(GameObject lightGo)
        {
            var l = lightGo.AddComponent<Light>();
            l.type = LightType.Directional;
            l.shadows = LightShadows.Soft;
            l.shadowStrength = 0.85f;
            l.shadowBias = 0.05f;
            l.shadowNormalBias = 0.6f;
            l.intensity = 1.15f;
        }

        [MenuItem("Karera Spec/Build Game Scene")]
        public static void BuildGameScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
            var chase = camGo.AddComponent<ChaseCamera>();
            // Keep in sync with ChaseCamera.offset (CameraVerify gates it).
            chase.offset = new Vector3(0f, 2.9f, -7.6f);
            camGo.transform.position = new Vector3(0f, 2.9f, -7.6f);

            var lightGo = new GameObject("Directional Light");
            ConfigureSunLight(lightGo);
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var mgrGo = new GameObject("GameManager");
            mgrGo.AddComponent<GameManager>();
            mgrGo.AddComponent<TrackBuilder>();
            mgrGo.AddComponent<KareraUI>();
            mgrGo.AddComponent<EngineAudio>();

            System.IO.Directory.CreateDirectory("Assets/Scenes");
            const string path = "Assets/Scenes/KareraSpec.unity";
            EditorSceneManager.SaveScene(scene, path);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(path, true) };
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            Debug.Log($"Karera Spec game scene built: {path}. Press Play â€” menus, garage podium and races are generated at runtime.");
        }

        [MenuItem("Karera Spec/Set Up Test Scene")]
        public static void SetUpTestScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            GameData.Load();
            var def = GameData.ById("coupe");

            var existing = GameObject.Find("KareraTestCar");
            if (existing != null) Object.DestroyImmediate(existing);
            var oldGround = GameObject.Find("Ground");
            if (oldGround != null) Object.DestroyImmediate(oldGround);

            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.localScale = new Vector3(40f, 1f, 40f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.55f, 0.4f, 0.28f) };

            var road = GameObject.CreatePrimitive(PrimitiveType.Plane);
            road.name = "Road";
            road.transform.localScale = new Vector3(0.9f, 1f, 40f);
            road.transform.position = new Vector3(0f, 0.02f, 0f);
            road.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.16f, 0.16f, 0.19f) };

            var built = CarVisualFactory.Build(def, "", true, new Tuning());
            built.Root.name = "KareraTestCar";
            built.Root.transform.position = new Vector3(0f, 0.15f, 0f);

            var camObj = Camera.main != null ? Camera.main.gameObject : new GameObject("Main Camera");
            if (camObj.GetComponent<Camera>() == null) camObj.AddComponent<Camera>();
            if (camObj.GetComponent<AudioListener>() == null) camObj.AddComponent<AudioListener>();
            camObj.tag = "MainCamera";
            var chase = camObj.GetComponent<ChaseCamera>() ?? camObj.AddComponent<ChaseCamera>();
            chase.target = built.Root.transform;
            camObj.transform.position = new Vector3(0f, 3.2f, -8.5f);

            EditorSceneManager.MarkSceneDirty(scene);
            System.IO.Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, "Assets/Scenes/KareraSpecTest.unity");
            Debug.Log("Karera Spec test scene ready: open KareraSpecTest and press Play. W/S/Space/H drive like the web game.");
        }

        /// <summary>
        /// Creates the smoke material + soft-circle texture assets under Resources/Materials
        /// so the particle shader is included in player builds (runtime Shader.Find gets stripped).
        /// </summary>
        static void EnsureSmokeAssets()
        {
            const string matPath = "Assets/KareraSpec/Resources/Materials/Smoke.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(matPath) != null) return;
            System.IO.Directory.CreateDirectory("Assets/KareraSpec/Resources/Materials");
            string texPath = "Assets/KareraSpec/Resources/Materials/SoftCircle.asset";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex == null)
            {
                tex = new Texture2D(64, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                var px = new Color32[64 * 64];
                for (int y = 0; y < 64; y++)
                    for (int x = 0; x < 64; x++)
                    {
                        float dx = x - 31.5f, dy = y - 31.5f;
                        float d = Mathf.Sqrt(dx * dx + dy * dy) / 31.5f;
                        float a = Mathf.Clamp01(1f - d);
                        px[y * 64 + x] = new Color32(255, 255, 255, (byte)(a * a * 255f));
                    }
                tex.SetPixels32(px);
                tex.Apply();
                AssetDatabase.CreateAsset(tex, texPath);
            }
            var sh = Shader.Find("Unlit/Transparent") ?? Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
            var mat = new Material(sh) { mainTexture = tex };
            AssetDatabase.CreateAsset(mat, matPath);
            AssetDatabase.SaveAssets();
            Debug.Log($"Smoke assets created: {matPath} (shader: {sh.name})");
        }

        /// <summary>Baked skid-mark material (Phase 7): Sprites/Default (vertex
        /// colour x colour, transparent, depth-write off, double-sided) with a
        /// near-black tint; per-quad alpha comes from mesh vertex colours.</summary>
        public static void EnsureSkidAssets()        {
            const string matPath = "Assets/KareraSpec/Resources/Materials/Skid.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(matPath) != null) return;
            var sh = Shader.Find("Sprites/Default");
            if (sh == null) { Debug.LogWarning("Skid assets: Sprites/Default shader not found"); return; }
            var mat = new Material(sh)
            {
                name = "Skid",
                color = new Color(0.06f, 0.06f, 0.06f, 1f),
                renderQueue = 3000,
            };
            AssetDatabase.CreateAsset(mat, matPath);
            AssetDatabase.SaveAssets();
            Debug.Log($"Skid assets created: {matPath} (shader: {sh.name})");
        }

        /// <summary>Player/window icon. Uses the artwork at
        /// Assets/KareraSpec/Textures/app_icon.png when present - drop any
        /// square PNG there and it becomes the build icon. If it is missing a
        /// simple procedural Karera icon is drawn so the build always has one.</summary>
        public static void EnsureAppIcon()
        {
            const string iconPath = "Assets/KareraSpec/Textures/app_icon.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(iconPath);
            if (tex == null)
            {
                tex = MakeFallbackIcon(iconPath);
                if (tex == null) return;
            }
            var importer = AssetImporter.GetAtPath(iconPath) as TextureImporter;
            if (importer != null)
            {
                bool dirty = false;
                if (importer.maxTextureSize < 1024) { importer.maxTextureSize = 1024; dirty = true; }
                if (importer.mipmapEnabled) { importer.mipmapEnabled = false; dirty = true; }
                if (!importer.isReadable) { importer.isReadable = true; dirty = true; }
                if (importer.textureCompression != TextureImporterCompression.Uncompressed) { importer.textureCompression = TextureImporterCompression.Uncompressed; dirty = true; }
                if (dirty) importer.SaveAndReimport();
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(iconPath);
            }
            // Standalone requires one icon texture per required size slot
            // (8 slots for the "Any" kind); duplicate the source texture
            // so every slot is filled - Unity scales each slot down from
            // the source texture at build time.
            var iconList = new Texture2D[8];
            for (int i = 0; i < iconList.Length; i++) iconList[i] = tex;
            PlayerSettings.SetIcons(NamedBuildTarget.Standalone, iconList, IconKind.Any);

            AssetDatabase.SaveAssets();
            Debug.Log($"App icon set from {iconPath} ({tex.width}x{tex.height})");
            WriteRuntimeIcon(tex);
        }

        /// <summary>Builds a multi-size .ico from the icon artwork and stores it
        /// as a TextAsset so the player can set the game window's icon at
        /// runtime (WM_SETICON). Unity's Windows player build in 6000.x does
        /// not always embed the PlayerSettings icon into the exe, while the
        /// taskbar reads the window icon - this guarantees the artwork shows
        /// up in the taskbar while the game is running.</summary>
        static void WriteRuntimeIcon(Texture2D tex)
        {
            const string bytesPath = "Assets/KareraSpec/Resources/Data/appicon.bytes";
            if (tex == null || !tex.isReadable) { Debug.LogWarning("Runtime icon: source texture is not readable"); return; }

            int[] sizes = { 256, 128, 64, 48, 32, 16 };
            var src = tex.GetPixels32();
            int sw = tex.width, sh = tex.height;
            var pngs = new List<byte[]>(sizes.Length);
            foreach (int s in sizes)
            {
                var dst = new Color32[s * s];
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float u = (x + 0.5f) * sw / s - 0.5f;
                        float v = (y + 0.5f) * sh / s - 0.5f;
                        int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, sw - 1);
                        int y0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, sh - 1);
                        int x1 = Mathf.Clamp(x0 + 1, 0, sw - 1);
                        int y1 = Mathf.Clamp(y0 + 1, 0, sh - 1);
                        float fx = Mathf.Clamp01(u - x0), fy = Mathf.Clamp01(v - y0);
                        var top = Color32.Lerp(src[y0 * sw + x0], src[y0 * sw + x1], fx);
                        var bot = Color32.Lerp(src[y1 * sw + x0], src[y1 * sw + x1], fx);
                        dst[y * s + x] = Color32.Lerp(top, bot, fy);
                    }
                var small = new Texture2D(s, s, TextureFormat.RGBA32, false);
                small.SetPixels32(dst);
                small.Apply();
                pngs.Add(small.EncodeToPNG());
                Object.DestroyImmediate(small);
            }

            byte[] ico;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    int s = sizes[i];
                    bw.Write((byte)(s >= 256 ? 0 : s)); // 0 means 256
                    bw.Write((byte)(s >= 256 ? 0 : s));
                    bw.Write((byte)0);                  // palette
                    bw.Write((byte)0);                  // reserved
                    bw.Write((ushort)1);                // planes
                    bw.Write((ushort)32);               // bits per pixel
                    bw.Write((uint)pngs[i].Length);
                    bw.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                foreach (var png in pngs) bw.Write(png);
                bw.Flush();
                ico = ms.ToArray();
            }

            var existing = AssetDatabase.LoadAssetAtPath<TextAsset>(bytesPath);
            if (existing != null && existing.bytes != null && existing.bytes.Length == ico.Length)
            {
                bool same = true;
                var old = existing.bytes;
                for (int i = 0; i < ico.Length; i++) { if (old[i] != ico[i]) { same = false; break; } }
                if (same) return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(bytesPath));
            File.WriteAllBytes(bytesPath, ico);
            AssetDatabase.ImportAsset(bytesPath);
            Debug.Log($"Runtime window icon written: {bytesPath} ({ico.Length} bytes, {sizes.Length} sizes)");
        }

        static Texture2D MakeFallbackIcon(string path)
        {
            const int n = 512;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color32[n * n];
            var sky = new Color(0.05f, 0.07f, 0.10f);
            var orange = new Color(0.98f, 0.52f, 0.12f);
            var white = new Color(0.95f, 0.95f, 0.93f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = x / (float)(n - 1), v = y / (float)(n - 1);
                    var c = Color.Lerp(sky, new Color(0.10f, 0.14f, 0.19f), v);
                    // speedometer arc
                    float dx = u - 0.5f, dy = v - 0.42f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    if (r > 0.26f && r < 0.31f && ang > -Mathf.PI * 0.85f && ang < -Mathf.PI * 0.15f)
                        c = Color.Lerp(c, white, 0.9f);
                    // needle
                    Vector2 p0 = new Vector2(0.5f, 0.42f), p1 = new Vector2(0.78f, 0.72f);
                    float tt = Mathf.Clamp01(Vector2.Dot(new Vector2(u, v) - p0, p1 - p0) / (p1 - p0).sqrMagnitude);
                    if (Vector2.Distance(new Vector2(u, v), Vector2.Lerp(p0, p1, tt)) < 0.018f) c = orange;
                    // checkered start band along the bottom
                    if (v > 0.10f && v < 0.20f)
                        c = ((Mathf.FloorToInt(u * 10f) + Mathf.FloorToInt((v - 0.10f) * 20f)) & 1) == 0
                            ? white : new Color(0.08f, 0.08f, 0.09f);
                    px[y * n + x] = c;
                }
            tex.SetPixels32(px);
            tex.Apply();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>Recorded AE86 engine clips: import as uncompressed PCM
        /// (decompress on load) so pitch-shifted loops stay click-free.</summary>
        public static void EnsureTruenoAudio()
        {
            var names = new System.Collections.Generic.List<string> { "trueno_start" };
            foreach (var n in new[] { "ae86_idle", "ae86_low", "ae86_mid", "ae86_midhigh", "ae86_high", "ae86_high2", "ae86_top" }) names.Add(n);
            foreach (var name in names)
            {
                string path = "Assets/KareraSpec/Resources/Audio/" + name + ".wav";
                var ai = AssetImporter.GetAtPath(path) as AudioImporter;
                if (ai == null) { Debug.LogWarning($"Audio: {path} not imported"); continue; }
                var s = ai.defaultSampleSettings;
                bool dirty = false;
                if (s.compressionFormat != AudioCompressionFormat.PCM) { s.compressionFormat = AudioCompressionFormat.PCM; dirty = true; }
                if (s.loadType != AudioClipLoadType.DecompressOnLoad) { s.loadType = AudioClipLoadType.DecompressOnLoad; dirty = true; }
                if (!s.preloadAudioData) { s.preloadAudioData = true; dirty = true; }
                if (dirty) { ai.defaultSampleSettings = s; ai.SaveAndReimport(); }
            }
            Debug.Log("Trueno audio clips prepared (PCM, decompress on load)");
        }

        /// <summary>
        /// City building kits (CityBuildings / CityLowRise / CityLowRiseLod):
        /// readable FBX meshes (runtime vertex transform in
        /// CityBuildingFactory.FromCityPrefab), import normals/tangents and
        /// clamp-wrapped atlases (+ the Buildings.obj normal atlas) so custom
        /// UVs remapped into atlas rects never bleed across gutters.
        /// </summary>
        public static void EnsureCityBuildingAssets()
        {
            AssetDatabase.Refresh();
            string[] atlases =
            {
                "Assets/KareraSpec/Resources/Textures/CityBuildings/city_buildings_atlas.jpg",
                "Assets/KareraSpec/Resources/Textures/CityLowRise/city_lowrise_atlas.jpg",
                "Assets/KareraSpec/Resources/Textures/CityLowRiseLod/city_lowrise_atlas.jpg",
            };
            foreach (var p in atlases)
            {
                var ti = AssetImporter.GetAtPath(p) as TextureImporter;
                if (ti == null) { Debug.LogWarning($"City assets: atlas missing {p}"); continue; }
                bool dirty = false;
                if (ti.wrapMode != TextureWrapMode.Clamp) { ti.wrapMode = TextureWrapMode.Clamp; dirty = true; }
                if (ti.maxTextureSize != 2048) { ti.maxTextureSize = 2048; dirty = true; }
                if (ti.anisoLevel != 4) { ti.anisoLevel = 4; dirty = true; }
                if (!ti.mipmapEnabled) { ti.mipmapEnabled = true; dirty = true; }
                if (ti.textureCompression != TextureImporterCompression.CompressedHQ) { ti.textureCompression = TextureImporterCompression.CompressedHQ; dirty = true; }
                if (ti.npotScale != TextureImporterNPOTScale.None) { ti.npotScale = TextureImporterNPOTScale.None; dirty = true; }
                if (dirty) { ti.SaveAndReimport(); Debug.Log($"City assets: configured atlas {p}"); }
            }
            string np = "Assets/KareraSpec/Resources/Textures/CityBuildings/city_buildings_normal.png";
            var ni = AssetImporter.GetAtPath(np) as TextureImporter;
            if (ni != null)
            {
                bool dirty = false;
                if (ni.textureType != TextureImporterType.NormalMap) { ni.textureType = TextureImporterType.NormalMap; dirty = true; }
                if (ni.sRGBTexture) { ni.sRGBTexture = false; dirty = true; }
                if (ni.wrapMode != TextureWrapMode.Clamp) { ni.wrapMode = TextureWrapMode.Clamp; dirty = true; }
                if (ni.maxTextureSize != 2048) { ni.maxTextureSize = 2048; dirty = true; }
                if (ni.anisoLevel != 4) { ni.anisoLevel = 4; dirty = true; }
                if (ni.npotScale != TextureImporterNPOTScale.None) { ni.npotScale = TextureImporterNPOTScale.None; dirty = true; }
                if (!ni.mipmapEnabled) { ni.mipmapEnabled = true; dirty = true; }
                if (dirty) { ni.SaveAndReimport(); Debug.Log("City assets: configured normal atlas"); }
            }
            else Debug.LogWarning($"City assets: normal atlas missing {np}");
            string[] dirs =
            {
                "Assets/KareraSpec/Resources/Models/CityBuildings",
                "Assets/KareraSpec/Resources/Models/CityLowRise",
                "Assets/KareraSpec/Resources/Models/CityLowRiseLod",
            };
            foreach (var dir in dirs)
            {
                if (!AssetDatabase.IsValidFolder(dir)) continue;
                int n = 0;
                foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { dir }))
                {
                    var p = AssetDatabase.GUIDToAssetPath(guid);
                    var mi = AssetImporter.GetAtPath(p) as ModelImporter;
                    if (mi == null) continue;
                    if (!mi.isReadable || mi.importNormals == ModelImporterNormals.None || mi.importAnimation
                        || mi.animationType != ModelImporterAnimationType.None
                        || mi.meshCompression != ModelImporterMeshCompression.Off)
                    {
                        mi.isReadable = true;
                        mi.importBlendShapes = false;
                        mi.importAnimation = false;
                        mi.animationType = ModelImporterAnimationType.None;
                        mi.importNormals = ModelImporterNormals.Import;
                        mi.meshCompression = ModelImporterMeshCompression.Off;
                        mi.SaveAndReimport();
                    }
                    n++;
                }
                Debug.Log($"City assets: {dir} models={n}");
            }
        }

        [MenuItem("Karera Spec/Build Windows Player")]
        public static void BuildWindowsPlayer()
        {
            EnsureSmokeAssets();
            EnsureSkidAssets();
            EnsureAppIcon();
            EnsureTruenoAudio();
            EnsureCityBuildingAssets();
            const string scenePath = "Assets/Scenes/KareraSpec.unity";
            string outDir = System.IO.Path.Combine(Application.dataPath, "..", "Builds", "KareraSpec");
            System.IO.Directory.CreateDirectory(outDir);
            string exe = System.IO.Path.Combine(outDir, "KareraSpec.exe");
            // Unity's incremental player build leaves an existing exe untouched
            // when its own stub bytes are unchanged, so a stale player (locked
            // file, aborted build, hand-patched exe) can survive a "successful"
            // build. Remove it first so the build always writes a fresh stub -
            // the stub is what carries the app icon resource.
            try
            {
                if (System.IO.File.Exists(exe)) System.IO.File.Delete(exe);
            }
            catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException)
            {
                Debug.LogWarning($"BUILD PLAYER: {exe} is locked (is the game still running?); close it so the build can replace it.");
            }
            var opts = new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = exe,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(opts);
            Debug.Log($"BUILD PLAYER result={report.summary.result} sizeBytes={report.summary.totalSize} exe={exe}");
            if (report.summary.result != BuildResult.Succeeded)
                Debug.LogError($"BUILD PLAYER FAILED: {report.summary.result}");
        }

        /// <summary>
        /// Physics acceptance scene: 40 m strips of each tagged surface (dry, wet,
        /// gravel, grass, dirt, mud), a bump section at the end, cone-marked hairpin
        /// area, and a Trueno with the telemetry overlay on (Tab toggles it in Play).
        /// </summary>
        [MenuItem("Karera Spec/Build Physics Test Scene")]
        public static void BuildPhysicsTestScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameData.Load();

            var lightGo = new GameObject("Directional Light");
            ConfigureSunLight(lightGo);
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
            var chase = camGo.AddComponent<ChaseCamera>();
            camGo.transform.position = new Vector3(0f, 3.2f, -18f);

            // Base grass field under everything.
            var basePlane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            basePlane.name = "BaseGrass";
            basePlane.tag = "SurfaceGrass";
            basePlane.transform.position = new Vector3(0f, -0.03f, 140f);
            basePlane.transform.localScale = new Vector3(40f, 1f, 45f);
            basePlane.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.34f, 0.46f, 0.25f) };

            (string tag, string name, Color col, float z0)[] segs =
            {
                ("SurfaceDry", "DryAsphalt", new Color(0.32f, 0.32f, 0.35f), -20f),
                ("SurfaceWet", "WetAsphalt", new Color(0.25f, 0.30f, 0.38f), 20f),
                ("SurfaceGravel", "Gravel", new Color(0.50f, 0.46f, 0.40f), 60f),
                ("SurfaceGrass", "Grass", new Color(0.30f, 0.50f, 0.24f), 100f),
                ("SurfaceDirt", "Dirt", new Color(0.50f, 0.38f, 0.26f), 140f),
                ("SurfaceMud", "Mud", new Color(0.32f, 0.24f, 0.16f), 180f),
            };
            foreach (var seg in segs)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = seg.name;
                box.tag = seg.tag;
                box.transform.position = new Vector3(0f, -0.1f, seg.z0 + 20f);
                box.transform.localScale = new Vector3(12f, 0.2f, 40f);
                box.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = seg.col };
            }
            // Bump section: asphalt pad with speed bumps.
            var bumpPad = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bumpPad.name = "BumpPad";
            bumpPad.tag = "SurfaceDry";
            bumpPad.transform.position = new Vector3(0f, -0.1f, 232f);
            bumpPad.transform.localScale = new Vector3(12f, 0.2f, 24f);
            bumpPad.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.32f, 0.32f, 0.35f) };
            var bumpMat = new Material(Shader.Find("Standard")) { color = new Color(0.85f, 0.55f, 0.15f) };
            foreach (float bz in new[] { 226f, 232f, 238f })
            {
                var bump = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bump.name = "SpeedBump";
                bump.tag = "SurfaceDry";
                bump.transform.position = new Vector3(0f, 0.09f, bz);
                bump.transform.localScale = new Vector3(12f, 0.18f, 1.1f);
                bump.GetComponent<MeshRenderer>().sharedMaterial = bumpMat;
            }
            // Cone-marked hairpin area beyond the bumps.
            var coneMat = new Material(Shader.Find("Standard")) { color = new Color(0.9f, 0.4f, 0.1f) };
            for (int i = 0; i < 10; i++)
            {
                float a = i * Mathf.PI * 2f / 10f;
                var cone = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                cone.name = "HairpinCone";
                cone.transform.position = new Vector3(Mathf.Sin(a) * 9f, 0.35f, 272f + Mathf.Cos(a) * 9f);
                cone.transform.localScale = new Vector3(0.5f, 0.35f, 0.5f);
                cone.GetComponent<MeshRenderer>().sharedMaterial = coneMat;
                var cc = cone.GetComponent<Collider>(); if (cc != null) Object.DestroyImmediate(cc);
            }

            var def = GameData.ById("trueno");
            var built = CarVisualFactory.Build(def, "", true, new Tuning());
            built.Root.name = "PhysicsTestCar";
            built.Root.transform.position = new Vector3(0f, 0.05f, -14f);
            chase.target = built.Root.transform;
            var tel = built.Root.GetComponent<VehicleTelemetry>();
            if (tel != null) tel.showOverlay = true;

            EditorSceneManager.MarkSceneDirty(scene);
            System.IO.Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, "Assets/Scenes/KareraSpecPhysicsTest.unity");
            Debug.Log("Karera Spec physics test scene ready: open KareraSpecPhysicsTest, press Play. Strips: Dry(z-20) Wet(20) Gravel(60) Grass(100) Dirt(140) Mud(180), bumps at 226/232/238, hairpin cones at z~272. Tab toggles telemetry overlay.");
        }

        /// <summary>Builds the Trueno/Civic FBX cars off-screen and logs wheel placement (front axle should be +Z).</summary>
        [MenuItem("Karera Spec/Verify Models")]
        public static void VerifyModels()
        {
            GameData.Load();
            foreach (var id in new[] { "trueno", "civic", "impreza22b", "wrxsti", "gtr35", "rx7fc", "rx7", "challenger", "lancer" })
            {
                var def = GameData.ById(id);
                var built = CarVisualFactory.Build(def, "", false, null);
                string wheels = "";
                for (int i = 0; i < 4; i++)
                    wheels += $" {(i == 0 ? "FL" : i == 1 ? "FR" : i == 2 ? "RL" : "RR")}{built.WheelPositions[i]}";
                var rends = built.Root.GetComponentsInChildren<Renderer>(true);
                var b = new Bounds();
                bool any = false;
                foreach (var r in rends) { if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
                Debug.Log($"VERIFY {id}: radius={built.WheelRadius:0.00} boundsSize={b.size} wheels:{wheels}");
                Object.DestroyImmediate(built.Root);
                foreach (var m in built.Materials) if (m != null) Object.DestroyImmediate(m);
            }
        }
    }
}

