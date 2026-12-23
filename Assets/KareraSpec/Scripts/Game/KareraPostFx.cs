using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace KareraSpec
{
    /// <summary>
    /// Post-processing: tone mapping + colour grade + vignette on a single
    /// global Volume built at runtime (no editor assets to keep in sync).
    /// Tone mapping: AgX when the URP version has it, else ACES. It runs once,
    /// inside the main camera's post pass at the end of rendering; the HUD is
    /// drawn by Screen Space Overlay canvases / OnGUI AFTER that pass, so it is
    /// never tone mapped. Bloom costs extra passes, so it is enabled only on
    /// strong GPUs (enableBloom); everything else is cheap enough for the
    /// integrated-GPU tier.
    /// </summary>
    public static class KareraPostFx
    {
        /// <summary>Exposure is a linear multiplier. Start at 1.0, tune only
        /// inside 0.8 .. 1.3 (clamped here). URP wants stops, so the value is
        /// converted with log2: 1.0 -> 0 EV, 0.8 -> -0.32 EV, 1.3 -> +0.38 EV.</summary>
        public const float ExposureMin = 0.8f;
        public const float ExposureMax = 1.3f;
        public const float ExposureDefault = 1.3f;   // start at 1.0; tuned to 1.3 (max of 0.8 .. 1.3) with AgX on the E2 corn view, mean luma 138 vs 124 at 1.0
        /// <summary>AgX tone curve defaults (same as URP's own defaults).</summary>
        public const float AgxContrast = 1.193f;
        public const float AgxMidGrey = 0.18f;

        public struct GradeParams
        {
            /// <summary>Linear exposure multiplier (ExposureMin .. ExposureMax).</summary>
            public float exposure;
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
                exposure = ExposureDefault,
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

        /// <summary>AgX when the installed URP has TonemappingMode.AgX
        /// (URP 17.3 / Unity 6.7 does), otherwise ACES.</summary>
        public static TonemappingMode ResolveTonemapper()
        {
            return Enum.IsDefined(typeof(TonemappingMode), TonemappingMode.AgX)
                ? TonemappingMode.AgX
                : TonemappingMode.ACES;
        }

        public static string TonemapperName() => ResolveTonemapper().ToString();

        /// <summary>Linear exposure multiplier -> URP postExposure (stops).
        /// Clamped to ExposureMin .. ExposureMax.</summary>
        public static float ExposureToEv(float exposure)
        {
            return Mathf.Log(Mathf.Clamp(exposure, ExposureMin, ExposureMax), 2f);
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
        /// that are missing. Safe to call repeatedly (live tunables): the
        /// profile keeps exactly one Tonemapping component, so tone mapping
        /// is applied once.</summary>
        public static void ApplyGrade(VolumeProfile profile, GradeParams p)
        {
            if (profile == null) return;

            var tm = profile.TryGet(out Tonemapping t) ? t : profile.Add<Tonemapping>(true);
            tm.active = true;
            tm.mode.overrideState = true;
            var mode = ResolveTonemapper();
            tm.mode.value = mode;
            if (mode == TonemappingMode.AgX)
            {
                tm.agxContrast.overrideState = true; tm.agxContrast.value = AgxContrast;
                tm.agxMidGrey.overrideState = true; tm.agxMidGrey.value = AgxMidGrey;
                tm.hueShiftAmount.overrideState = true; tm.hueShiftAmount.value = 0f;
            }

            var ca = profile.TryGet(out ColorAdjustments c) ? c : profile.Add<ColorAdjustments>(true);
            ca.active = true;
            ca.postExposure.overrideState = true; ca.postExposure.value = ExposureToEv(p.exposure);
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
