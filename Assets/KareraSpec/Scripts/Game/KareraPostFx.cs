using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace KareraSpec
{
    /// <summary>
    /// Phase 3 post-processing: ACES tonemapping + colour grade (exposure,
    /// contrast, saturation, warm white balance) + vignette on a global
    /// Volume built at runtime (no editor assets to keep in sync). These all
    /// ride URP's single UberPost pass. Bloom costs extra passes, so it is
    /// enabled only on strong GPUs (enableBloom); everything else is cheap
    /// enough for the integrated-GPU tier.
    /// </summary>
    public static class KareraPostFx
    {
        public struct GradeParams
        {
            public float postExposure;
            public float contrast;
            public float saturation;
            public float temperature;
            public float tint;
            public float vignette;
            public float vignetteSmoothness;
            public float bloomThreshold;
            public float bloomIntensity;
            public float bloomScatter;
            public bool enableBloom;

            public static GradeParams Default(bool enableBloom) => new GradeParams
            {
                postExposure = 0.9f,
                contrast = 14f,
                saturation = 20f,
                temperature = 5f,
                tint = 0f,
                vignette = 0.20f,
                vignetteSmoothness = 0.95f,
                bloomThreshold = 1.0f,
                bloomIntensity = 0.45f,
                bloomScatter = 0.65f,
                enableBloom = enableBloom,
            };
        }

        /// <summary>Create (or reuse) the global Volume on host with a fresh
        /// runtime profile graded per params. Returns the Volume.</summary>
        public static Volume BuildVolume(GameObject host, GradeParams p)
        {
            var vol = host.GetComponent<Volume>() ?? host.AddComponent<Volume>();
            // Reuse an existing runtime profile instead of orphaning it.
            var profile = vol.sharedProfile ?? ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "KareraPostProfile";
            vol.sharedProfile = profile;
            vol.isGlobal = true;
            vol.weight = 1f;
            vol.priority = 0f;
            ApplyGrade(profile, p);
            return vol;
        }

        /// <summary>(Re)apply grade values to a profile, adding components
        /// that are missing. Safe to call repeatedly (live tunables).</summary>
        public static void ApplyGrade(VolumeProfile profile, GradeParams p)
        {
            if (profile == null) return;

            var tm = profile.TryGet(out Tonemapping t) ? t : profile.Add<Tonemapping>(true);
            tm.active = true;
            tm.mode.overrideState = true;
            tm.mode.value = TonemappingMode.ACES;

            var ca = profile.TryGet(out ColorAdjustments c) ? c : profile.Add<ColorAdjustments>(true);
            ca.active = true;
            ca.postExposure.overrideState = true; ca.postExposure.value = p.postExposure;
            ca.contrast.overrideState = true; ca.contrast.value = p.contrast;
            ca.saturation.overrideState = true; ca.saturation.value = p.saturation;
            ca.colorFilter.overrideState = true; ca.colorFilter.value = Color.white;

            var wb = profile.TryGet(out WhiteBalance w) ? w : profile.Add<WhiteBalance>(true);
            wb.active = true;
            wb.temperature.overrideState = true; wb.temperature.value = p.temperature;
            wb.tint.overrideState = true; wb.tint.value = p.tint;

            var vg = profile.TryGet(out Vignette v) ? v : profile.Add<Vignette>(true);
            vg.active = true;
            vg.intensity.overrideState = true; vg.intensity.value = p.vignette;
            vg.smoothness.overrideState = true; vg.smoothness.value = p.vignetteSmoothness;
            vg.rounded.overrideState = true; vg.rounded.value = false;

            var bl = profile.TryGet(out Bloom b) ? b : profile.Add<Bloom>(true);
            bl.active = p.enableBloom;
            if (p.enableBloom)
            {
                bl.threshold.overrideState = true; bl.threshold.value = p.bloomThreshold;
                bl.intensity.overrideState = true; bl.intensity.value = p.bloomIntensity;
                bl.scatter.overrideState = true; bl.scatter.value = p.bloomScatter;
            }
        }

        /// <summary>Enable post-processing on a camera (adds URP's additional
        /// camera data when missing). Returns false for a null camera.</summary>
        public static bool EnableCameraPost(Camera cam)
        {
            if (cam == null) return false;
            var uacd = cam.GetUniversalAdditionalCameraData();
            if (uacd == null) return false;
            uacd.renderPostProcessing = true;
            return true;
        }
    }
}
