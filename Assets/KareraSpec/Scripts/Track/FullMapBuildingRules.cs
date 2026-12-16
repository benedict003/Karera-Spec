using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Real-world building height rules for the FullMap (Quirino, PH).
    /// The 3MF hulls carry no usable height signal (uniform print extrusion),
    /// so heights come from real OSM tags when matched (building:levels /
    /// height), otherwise from footprint area with typical Philippine
    /// low-rise storey counts: houses 1-2 storeys (3-6 m), shophouses 1-2
    /// storeys, commercial/institutional 2-4 storeys (6-12 m); only large
    /// landmarks reach ~15 m. Keeps the map at true 1:1 metres.
    /// </summary>
    public static class FullMapBuildingRules
    {
        public const float FloorHeight = 3.05f;   // ground-to-floor incl. slab
        public const float RoofParapet = 0.55f;
        public const float MaxHeight = 18.0f;     // tallest real building in map bounds (~5-6 storeys)
        public const float MinHeight = 2.8f;

        /// <summary>True-metre roof height above the ground (topY - minH).</summary>
        public static float HeightFor(float footprint, uint hash, int levels = 0, float heightMeters = 0f)
        {
            if (heightMeters >= 2.6f)
                return Mathf.Clamp(heightMeters, MinHeight, MaxHeight);
            if (levels >= 1 && levels <= 10)
                return Mathf.Clamp(levels * FloorHeight + RoofParapet, MinHeight, MaxHeight);

            float r = ((hash >> 4) & 0xff) / 255f;
            float r2 = ((hash >> 12) & 0xff) / 255f;
            float h;
            if (footprint < 28f)
                h = 2.9f + r * 0.45f;                              // shed / extension: 1 storey
            else if (footprint < 52f)
                h = r2 < 0.72f ? 3.15f + r * 0.45f                 // typical 1-storey house
                               : 5.75f + r * 0.60f;                // 2-storey house
            else if (footprint < 95f)
                h = r2 < 0.46f ? 3.25f + r * 0.55f                 // bungalow
                               : 5.85f + r * 0.85f;                // 2-storey
            else if (footprint < 170f)
                h = 4.55f + r * 2.05f;                             // 1.5-2.5 storeys (shophouse)
            else if (footprint < 320f)
                h = 6.0f + r * 2.4f;                               // 2-3 storeys (commercial)
            else if (footprint < 650f)
                h = 7.5f + r * 3.0f;                               // 2.5-3.5 storeys (school/church)
            else if (footprint < 1200f)
                h = 9.0f + r * 3.6f;                               // 3-4 storeys (institutional)
            else
                h = 10.5f + r * 4.5f;                              // large institution 3-5 storeys
            return Mathf.Clamp(h, MinHeight, MaxHeight);
        }

        /// <summary>Round a height to a realistic storey count (for prefab scale targets).</summary>
        public static float StoreyHeight(float height)
        {
            int storeys = Mathf.Clamp(Mathf.RoundToInt((height - RoofParapet) / FloorHeight), 1, 6);
            return storeys * FloorHeight + RoofParapet;
        }
    }
}
