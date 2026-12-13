using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    /// <summary>
    /// Phase 2 lighting rig: warm sun tint, gradient (trilight) ambient and
    /// menu defaults, all derived from the per-track palette. Pure colour
    /// math lives in WarmSunColor/AmbientColors so it can be unit-checked
    /// headless (see Editor/LightingVerify). No per-frame cost: these run
    /// once per race/menu transition.
    /// </summary>
    public static class KareraLighting
    {
        /// <summary>Warm sun colour for a palette: white warmed toward a
        /// golden tint, nudged by the palette's fog hue (canyon fog is tan,
        /// coast fog pale blue) and forced to r&gt;=g&gt;=b so it always reads warm.</summary>
        public static Color WarmSunColor(PaletteDef pal, float warmth)
        {
            var warm = new Color(1f, 0.87f, 0.68f);
            if (pal != null)
            {
                var f = pal.Fog();
                float lum = (f.r + f.g + f.b) / 3f;
                if (lum > 0.01f)
                {
                    var fn = new Color(f.r / lum, f.g / lum, f.b / lum);
                    warm = Color.Lerp(warm, fn, 0.35f);
                }
            }
            var c = Color.Lerp(Color.white, warm, Mathf.Clamp01(warmth));
            c.r = Mathf.Max(c.r, c.g);
            c.b = Mathf.Min(c.b, c.g);
            return c;
        }

        /// <summary>Trilight gradient ambient for a palette: bright sky bounce
        /// on top, fog-hazed horizon band, and a warm ground bounce lifted off
        /// the palette ground colour so undersides never go black. Replaces
        /// the old flat ambient that washed everything out.</summary>
        public static (Color sky, Color equator, Color ground) AmbientColors(PaletteDef pal)
        {
            if (pal == null) return ApplyMenuColors();
            var sky = Color.Lerp(pal.Sky(), Color.white, 0.18f);
            var equator = Color.Lerp(sky, pal.Fog(), 0.45f) * 0.92f;
            var ground = Color.Lerp(pal.Ground(), new Color(0.30f, 0.24f, 0.16f), 0.5f) * 1.15f;
            return (sky, equator, ground);
        }

        static (Color sky, Color equator, Color ground) ApplyMenuColors()
        {
            return (new Color(0.42f, 0.55f, 0.68f),
                    new Color(0.52f, 0.56f, 0.55f),
                    new Color(0.28f, 0.24f, 0.18f));
        }

        /// <summary>Apply the per-track trilight ambient.</summary>
        public static void ApplyAmbient(PaletteDef pal, float intensity)
        {
            var (sky, equator, ground) = AmbientColors(pal);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sky;
            RenderSettings.ambientEquatorColor = equator;
            RenderSettings.ambientGroundColor = ground;
            RenderSettings.ambientIntensity = intensity;
        }

        /// <summary>Neutral gradient ambient for menu/garage (podium).</summary>
        public static void ApplyMenuAmbient(float intensity)
        {
            var (sky, equator, ground) = ApplyMenuColors();
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sky;
            RenderSettings.ambientEquatorColor = equator;
            RenderSettings.ambientGroundColor = ground;
            RenderSettings.ambientIntensity = intensity;
        }

        /// <summary>Warm the directional sun (colour + intensity). Shadow
        /// settings stay with ConfigureSun's GPU tiers — unchanged here.</summary>
        public static void ApplySun(Light sun, PaletteDef pal, float intensity, float warmth)
        {
            if (sun == null || sun.type != LightType.Directional) return;
            sun.color = WarmSunColor(pal, warmth);
            sun.intensity = intensity;
        }
    }
}
