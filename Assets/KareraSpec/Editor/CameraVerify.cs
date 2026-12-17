using System;
using System.Globalization;
using System.Reflection;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for the chase camera framing. The camera offset is
    /// serialized in the scene and therefore overrides the code default, so a
    /// stale scene value can silently leave the camera far behind the car.
    /// Also checks the delayed follow (constant orbit radius, yaw lag) and the
    /// static menu showcase shot.
    /// Output: CAMVERIFY lines.
    /// </summary>
    public static class CameraVerify
    {
        const string ScenePath = "Assets/Scenes/KareraSpec.unity";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("CAMVERIFY START chase framing");
            RunGuarded("A.scene_offset_close", TestSceneOffset);
            RunGuarded("B.code_default_close", TestCodeDefault);
            RunGuarded("C.chase_delay_follow", TestChaseDelayFollow);
            RunGuarded("D.menu_static", TestMenuStatic);
            Debug.Log($"CAMVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestSceneOffset()
        {
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            ChaseCamera cam = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                cam = root.GetComponentInChildren<ChaseCamera>(true);
                if (cam != null) break;
            }
            if (cam == null) { Check("A.scene_offset_close", false, "no ChaseCamera in scene"); return; }
            CheckFraming("A.scene_offset_close", cam, "scene");
        }

        static void TestCodeDefault()
        {
            var go = new GameObject("CAMVERIFY_temp");
            try
            {
                var cam = go.AddComponent<ChaseCamera>();
                CheckFraming("B.code_default_close", cam, "code");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static void InvokeStep(ChaseCamera cam, float dt)
        {
            var mi = typeof(ChaseCamera).GetMethod("StepChase", BindingFlags.Instance | BindingFlags.NonPublic);
            if (mi == null) throw new MissingMethodException("ChaseCamera.StepChase");
            mi.Invoke(cam, new object[] { dt });
        }

        static void InvokeLateUpdate(ChaseCamera cam)
        {
            var mi = typeof(ChaseCamera).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            if (mi == null) throw new MissingMethodException("ChaseCamera.LateUpdate");
            mi.Invoke(cam, null);
        }

        // Delayed follow: the camera lags behind a heading change (so a drift
        // stays readable), orbits the car at a constant radius/height (never
        // pans out) and converges behind the car once the turn settles.
        static void TestChaseDelayFollow()
        {
            var targetGo = new GameObject("CAMVERIFY_target");
            var camGo = new GameObject("CAMVERIFY_cam");
            try
            {
                targetGo.transform.position = new Vector3(10f, 5f, 20f);
                targetGo.transform.rotation = Quaternion.identity;
                var cam = camGo.AddComponent<ChaseCamera>();
                cam.mode = ChaseCamera.CamMode.Chase;
                cam.SetTarget(targetGo.transform);
                Vector3 expStart = targetGo.transform.position + cam.offset;
                float snapErr = Vector3.Distance(camGo.transform.position, expStart);
                float expectedHoriz = Mathf.Sqrt(cam.offset.x * cam.offset.x + cam.offset.z * cam.offset.z);

                // Instant 90 deg heading change (like the start of a drift).
                targetGo.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
                InvokeStep(cam, 1f / 60f);
                Vector3 rel = camGo.transform.position - targetGo.transform.position;
                float horiz = Mathf.Sqrt(rel.x * rel.x + rel.z * rel.z);
                float yawAfter1 = Mathf.Atan2(-rel.x, -rel.z) * Mathf.Rad2Deg; // camera orbit yaw around the car
                bool delayed = yawAfter1 > 0.5f && yawAfter1 < 12f; // moved, but did not snap
                bool radiusOk1 = Mathf.Abs(horiz - expectedHoriz) < 1e-3f && Mathf.Abs(rel.y - cam.offset.y) < 1e-3f;

                // Keep stepping: radius stays fixed and the camera settles behind.
                float maxRadiusErr = 0f;
                for (int i = 0; i < 900; i++)
                {
                    InvokeStep(cam, 1f / 60f);
                    rel = camGo.transform.position - targetGo.transform.position;
                    float h2 = Mathf.Sqrt(rel.x * rel.x + rel.z * rel.z);
                    maxRadiusErr = Mathf.Max(maxRadiusErr, Mathf.Abs(h2 - expectedHoriz));
                }
                Vector3 expEnd = targetGo.transform.position + Quaternion.Euler(0f, 90f, 0f) * cam.offset;
                float settleErr = Vector3.Distance(camGo.transform.position, expEnd);
                bool ok = snapErr < 1e-4f && delayed && radiusOk1 && maxRadiusErr < 1e-3f && settleErr < 0.05f;
                Check("C.chase_delay_follow", ok,
                    $"snapErr={N(snapErr)} yawAfter1={N(yawAfter1)} radiusErr={N(maxRadiusErr)} settleErr={N(settleErr)}");
            }
            finally { Object.DestroyImmediate(targetGo); Object.DestroyImmediate(camGo); }
        }

        // The menu showcase camera is a static shot: repeated frames leave
        // position and rotation identical (no orbit / no panning).
        static void TestMenuStatic()
        {
            var targetGo = new GameObject("CAMVERIFY_target2");
            var camGo = new GameObject("CAMVERIFY_cam2");
            try
            {
                targetGo.transform.position = new Vector3(3f, 1f, -4f);
                var cam = camGo.AddComponent<ChaseCamera>();
                cam.target = targetGo.transform;
                cam.mode = ChaseCamera.CamMode.PodiumOrbit;

                InvokeLateUpdate(cam);
                Vector3 p1 = camGo.transform.position;
                Quaternion r1 = camGo.transform.rotation;
                InvokeLateUpdate(cam);
                float posDelta = Vector3.Distance(p1, camGo.transform.position);
                float rotDelta = Quaternion.Angle(r1, camGo.transform.rotation);
                Vector3 expected = targetGo.transform.position + new Vector3(0f, cam.orbitHeight, cam.orbitRadius);
                float posErr = Vector3.Distance(camGo.transform.position, expected);
                // Image-2 hero framing: close, low front three-quarter shot.
                bool framingOk = cam.orbitRadius >= 4.8f && cam.orbitRadius <= 6.4f
                                 && cam.orbitHeight >= 1.2f && cam.orbitHeight <= 1.8f;

                bool ok = posDelta < 1e-5f && rotDelta < 0.001f && posErr < 1e-4f && framingOk;
                Check("D.menu_static", ok,
                    $"posDelta={N(posDelta)} rotDelta={N(rotDelta)} posErr={N(posErr)} radius={N(cam.orbitRadius)} height={N(cam.orbitHeight)}");
            }
            finally { Object.DestroyImmediate(targetGo); Object.DestroyImmediate(camGo); }
        }

        static void CheckFraming(string name, ChaseCamera cam, string source)
        {
            var o = cam.offset;
            float horizontal = Mathf.Sqrt(o.x * o.x + o.z * o.z);
            // Bounds track the small-world chase framing: the 0.375x car is
            // ~0.5 m tall / ~1.7 m long, so the rig sits ~4.8 m back and
            // ~1.1 m up (the old 6.4..8.8 / 2.3..3.6 range was for the 1:1
            // car and read "too high" over it). Upper bounds kept as
            // sanity limits; hFOV stays wide.
            bool ok = o.z < 0f
                      && horizontal >= 3.6f && horizontal <= 8.8f
                      && o.y >= 0.6f && o.y <= 3.6f
                      && cam.fovHorizontalDeg >= 90f && cam.fovHorizontalDeg <= 110f;
            Check(name, ok,
                $"{source} offset=({N(o.x)},{N(o.y)},{N(o.z)}) horiz={N(horizontal)} fovH={N(cam.fovHorizontalDeg)}");
        }

        static string N(float v) => v.ToString("0.##", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"CAMVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"CAMVERIFY FAIL {name}: {detail}"); }
        }
    }
}
