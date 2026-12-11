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
            lightGo.AddComponent<Light>().type = LightType.Directional;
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

        [MenuItem("Karera Spec/Build Windows Player")]
        public static void BuildWindowsPlayer()
        {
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
