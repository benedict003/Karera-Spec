using UnityEditor;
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
            chase.offset = new Vector3(0f, 3.2f, -8.5f);
            camGo.transform.position = new Vector3(0f, 3.2f, -8.5f);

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
            Debug.Log($"Karera Spec game scene built: {path}. Press Play — menus, garage podium and races are generated at runtime.");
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

        /// <summary>Baked additive flame material for VehicleExhaustFlame
        /// (Phase 6), created like the smoke assets so the shader is included
        /// in player builds. Safe to call repeatedly.</summary>
        public static void EnsureFlameAssets()
        {
            const string matPath = "Assets/KareraSpec/Resources/Materials/Flame.mat";
            EnsureSmokeAssets(); // ensures SoftCircle.asset exists
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/KareraSpec/Resources/Materials/SoftCircle.asset");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Particles/Standard Unlit");
                if (sh == null) { Debug.LogWarning("Flame assets: particles unlit shader not found"); return; }
                mat = new Material(sh) { name = "Flame" };
                AssetDatabase.CreateAsset(mat, matPath);
            }
            if (tex != null)
            {
                mat.mainTexture = tex;
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            }
            // Additive blending. NOTE: these are Float properties in
            // ParticlesUnlit.shader — SetInt on them silently does nothing
            // (the first generated asset shipped with opaque defaults).
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
            if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 2f); // Additive surface (GUI syncs blends from this)
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = 3000;
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            Debug.Log($"Flame assets ensured: {matPath} (shader: {mat.shader.name}, blend additive, queue 3000)");
        }

        /// <summary>Baked skid-mark material (Phase 7): Sprites/Default (vertex
        /// colour x colour, transparent, depth-write off, double-sided) with a
        /// near-black tint; per-quad alpha comes from mesh vertex colours.</summary>
        public static void EnsureSkidAssets()
        {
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

        [MenuItem("Karera Spec/Build Windows Player")]
        public static void BuildWindowsPlayer()
        {
            EnsureSmokeAssets();
            EnsureFlameAssets();
            EnsureSkidAssets();
            const string scenePath = "Assets/Scenes/KareraSpec.unity";
            string outDir = System.IO.Path.Combine(Application.dataPath, "..", "Builds", "KareraSpec");
            System.IO.Directory.CreateDirectory(outDir);
            string exe = System.IO.Path.Combine(outDir, "KareraSpec.exe");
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
            foreach (var id in new[] { "trueno", "civic" })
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
