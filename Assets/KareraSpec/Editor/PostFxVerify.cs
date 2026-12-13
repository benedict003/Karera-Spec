using System;
using System.Globalization;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 3 post-processing (KareraPostFx).
    /// Checks the runtime-built Volume profile contents and camera flag.
    /// Output lines: POSTVERIFY PASS/FAIL.
    /// </summary>
    public static class PostFxVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("POSTVERIFY START phase-3 post verification");
            RunGuarded("A.grade_profile", TestGradeProfile);
            RunGuarded("B.bloom_gate", TestBloomGate);
            RunGuarded("C.camera_post", TestCameraPost);
            RunGuarded("D.field_defaults", TestFieldDefaults);
            Debug.Log($"POSTVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        /// <summary>Resave the main scene so current script field defaults are
        /// serialized into it (player builds cache the scene by file hash;
        /// without this, changed defaults never reach the player).</summary>
        public static void ResaveScene()
        {
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/KareraSpec.unity");
            EditorSceneManager.SaveScene(scene);
            Debug.Log("POSTVERIFY scene resaved");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestGradeProfile()
        {
            var go = new GameObject("PostVerifyHost");
            VolumeProfile profile = null;
            try
            {
                var p = KareraPostFx.GradeParams.Default(true);
                var vol = KareraPostFx.BuildVolume(go, p);
                profile = vol.sharedProfile;
                bool ok = profile != null && vol.isGlobal && Mathf.Abs(vol.weight - 1f) < 1e-4f;

                ok &= profile.TryGet(out Tonemapping tm) && tm.active
                    && tm.mode.overrideState && tm.mode.value == TonemappingMode.ACES;
                ok &= profile.TryGet(out ColorAdjustments ca) && ca.active
                    && ca.postExposure.overrideState && Close(ca.postExposure.value, p.postExposure)
                    && ca.contrast.overrideState && Close(ca.contrast.value, p.contrast)
                    && ca.saturation.overrideState && Close(ca.saturation.value, p.saturation);
                ok &= profile.TryGet(out WhiteBalance wb) && wb.active
                    && wb.temperature.overrideState && Close(wb.temperature.value, p.temperature);
                ok &= profile.TryGet(out Vignette vg) && vg.active
                    && vg.intensity.overrideState && Close(vg.intensity.value, p.vignette)
                    && vg.smoothness.overrideState && Close(vg.smoothness.value, p.vignetteSmoothness);

                string detail = ok ? "ACES+CA+WB+vignette match params"
                    : $"profile={profile != null} tonemapping={(profile != null && profile.TryGet(out Tonemapping t2) ? t2.mode.value.ToString() : "missing")}";
                Check("A.grade_profile", ok, detail);
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (profile != null) Object.DestroyImmediate(profile);
            }
        }

        static void TestBloomGate()
        {
            var go = new GameObject("PostVerifyBloom");
            VolumeProfile profile = null;
            try
            {
                var p = KareraPostFx.GradeParams.Default(false);
                var vol = KareraPostFx.BuildVolume(go, p);
                profile = vol.sharedProfile;
                bool hasBloom = profile.TryGet(out Bloom bl);
                bool offOk = hasBloom && !bl.active;

                p.enableBloom = true;
                p.bloomIntensity = 0.7f;
                KareraPostFx.ApplyGrade(profile, p);
                bool onOk = hasBloom && bl.active && Close(bl.intensity.value, 0.7f)
                    && Close(bl.threshold.value, p.bloomThreshold);
                Check("B.bloom_gate", offOk && onOk, $"offActive={offOk} onActive={onOk} intensity={N(bl != null ? bl.intensity.value : -1f)}");
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (profile != null) Object.DestroyImmediate(profile);
            }
        }

        static void TestCameraPost()
        {
            var go = new GameObject("PostVerifyCam");
            try
            {
                var cam = go.AddComponent<Camera>();
                bool ret = KareraPostFx.EnableCameraPost(cam);
                var uacd = cam.GetUniversalAdditionalCameraData();
                bool ok = ret && uacd != null && uacd.renderPostProcessing;
                bool nullOk = !KareraPostFx.EnableCameraPost(null);
                Check("C.camera_post", ok && nullOk, $"ret={ret} renderPostProcessing={(uacd != null ? uacd.renderPostProcessing.ToString() : "null")} nullSafe={nullOk}");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static void TestFieldDefaults()
        {
            var go = new GameObject("PostVerifyGM");
            try
            {
                var gm = go.AddComponent<GameManager>();
                bool ok = Close(gm.PostExposure, 0.9f) && Close(gm.VignetteIntensity, 0.20f)
                    && Close(gm.SunIntensity, 1.3f) && Close(gm.GradeContrast, 14f);
                Check("D.field_defaults", ok,
                    $"PostExposure={N(gm.PostExposure)} Vignette={N(gm.VignetteIntensity)} Sun={N(gm.SunIntensity)} Contrast={N(gm.GradeContrast)}");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static bool Close(float a, float b) => Mathf.Abs(a - b) < 1e-4f;
        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"POSTVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"POSTVERIFY FAIL {name}: {detail}"); }
        }
    }
}
