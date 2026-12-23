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
            RunGuarded("E.slope_follow", TestSlopeFollow);
            RunGuarded("F.slope_ground_clearance", TestSlopeGroundClearance);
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

        // Downhill slope: the rig pitch follows the car/road grade (eased),
        // lifting the camera up-behind the car and tilting the view down the
        // road; the look target stays on the car so framing stays consistent.
        static void TestSlopeFollow()
        {
            var targetGo = new GameObject("CAMVERIFY_slope_target");
            var camGo = new GameObject("CAMVERIFY_slope_cam");
            try
            {
                targetGo.transform.position = new Vector3(400f, 40f, 400f);
                targetGo.transform.rotation = Quaternion.identity;
                var cam = camGo.AddComponent<ChaseCamera>();
                cam.mode = ChaseCamera.CamMode.Chase;
                cam.SetTarget(targetGo.transform);
                float flatY = camGo.transform.position.y - targetGo.transform.position.y;

                // 18 deg nose-down grade (forward.y = -sin18 while heading +z).
                targetGo.transform.rotation = Quaternion.Euler(18f, 0f, 0f);
                Vector3 expSlope = Quaternion.AngleAxis(18f, Vector3.right) * cam.offset;
                InvokeStep(cam, 1f / 60f);
                float after1Y = camGo.transform.position.y - targetGo.transform.position.y;
                bool eased = after1Y > flatY + 0.01f && after1Y < expSlope.y - 0.02f;

                for (int i = 0; i < 240; i++) InvokeStep(cam, 1f / 60f);
                Vector3 rel = camGo.transform.position - targetGo.transform.position;
                Vector3 exp = Quaternion.AngleAxis(18f, Vector3.right) * cam.offset;
                float err = Vector3.Distance(rel, exp);
                bool lifted = rel.y > cam.offset.y + 0.5f;
                Vector3 look = targetGo.transform.position + Vector3.up * ChaseCamera.LookHeight;
                Vector3 camFwd = camGo.transform.forward;
                float lookErr = Vector3.Distance(camGo.transform.position + camFwd * Vector3.Dot(look - camGo.transform.position, camFwd), look);
                bool ok = eased && err < 0.03f && lifted && lookErr < 0.02f && camFwd.y < -0.3f;
                Check("E.slope_follow", ok,
                    $"after1Y={N(after1Y)} err={N(err)} relY={N(rel.y)} lookErr={N(lookErr)} fwdY={N(camFwd.y)}");
            }
            finally { Object.DestroyImmediate(targetGo); Object.DestroyImmediate(camGo); }
        }

        // Terrain clearance: a hidden hill under the camera lifts the camera
        // above SurfaceGrass ground (sight-line cleared) without changing the
        // fixed orbit XZ (no zoom/pull-in).
        static void TestSlopeGroundClearance()
        {
            var targetGo = new GameObject("CAMVERIFY_gc_target");
            var camGo = new GameObject("CAMVERIFY_gc_cam");
            GameObject block = null;
            try
            {
                targetGo.transform.position = new Vector3(500f, 20f, 500f);
                targetGo.transform.rotation = Quaternion.identity;
                var cam = camGo.AddComponent<ChaseCamera>();
                cam.mode = ChaseCamera.CamMode.Chase;
                cam.SetTarget(targetGo.transform);
                Vector3 desired = targetGo.transform.position + cam.offset;
                block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.name = "CAMVERIFY_gc_hill";
                block.tag = "SurfaceGrass";
                block.transform.localScale = new Vector3(3f, 2f, 3f);
                block.transform.position = new Vector3(desired.x, desired.y - 0.2f, desired.z); // top = desired.y + 0.8
                Physics.SyncTransforms();
                InvokeStep(cam, 1f / 60f);
                float camY = camGo.transform.position.y;
                float topY = desired.y + 0.8f;
                bool lifted = camY >= topY + 0.29f;
                bool xzFixed = Mathf.Abs(camGo.transform.position.x - desired.x) < 0.01f
                               && Mathf.Abs(camGo.transform.position.z - desired.z) < 0.01f;
                Check("F.slope_ground_clearance", lifted && xzFixed,
                    $"camY={N(camY)} topY={N(topY)} lift={N(camY - desired.y)} xzFixed={xzFixed}");
            }
            finally { Object.DestroyImmediate(block); Object.DestroyImmediate(targetGo); Object.DestroyImmediate(camGo); }
        }

        static void CheckFraming(string name, ChaseCamera cam, string source)
        {
            var o = cam.offset;
            float horizontal = Mathf.Sqrt(o.x * o.x + o.z * o.z);
            // Bounds track the chase framing for the 0.85x car (15% smaller
            // than factory size): the rig sits closer behind the car and above
            // its roof - 3.85 m back and 1.80 m up (chase camera around
            // (0, 1.80, -3.85), look height 0.70 m, hFOV 100) so the road ahead
            // shows over the car.
            bool ok = o.z < 0f
                      && horizontal >= 3.0f && horizontal <= 6.5f
                      && o.y >= 1.6f && o.y <= 2.8f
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
