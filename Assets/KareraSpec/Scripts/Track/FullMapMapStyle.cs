using UnityEngine;

namespace KareraSpec
{
    /// <summary>Road-width category used by the FullMap minimap and overview.</summary>
    public enum FullMapRoadKind
    {
        Lane1 = 0,       // 1-lane / service access (width < 4.5 m)
        TwoLane = 1,     // 2 narrow lanes (4.5-6.0 m: residential / unclassified)
        TwoLaneBike = 2, // 2 lanes + bike/shoulder (6.0-9.0 m: tertiary / secondary / primary)
        FourLane = 3,    // wide 4-lane main road (>= 9.0 m: trunk / wide junctions)
    }

    /// <summary>
    /// Shared palette for the HUD minimap, full-map overview and its legend.
    /// Kept in one place so every surface classifies/colours roads identically.
    /// </summary>
    public static class FullMapMapStyle
    {
        // Real-world FullMap rectangle in world metres.
        public const float WorldMinX = -10400f, WorldMaxX = 10400f;
        public const float WorldMinZ = -15234.96f, WorldMaxZ = 13000f;
        public const float WorldW = WorldMaxX - WorldMinX;
        public const float WorldH = WorldMaxZ - WorldMinZ;
        public const float WorldAspect = WorldW / WorldH;

        // Readability pass (Dec 2026): darker, lower-saturation base map so
        // the high-saturation road classes and the pink race route pop; the
        // four road classes keep distinct hues (sand / sky / teal / amber)
        // and the route keeps a near-black casing for contrast.
        public static readonly Color32 Background = new Color32(9, 13, 18, 255);
        public static readonly Color32 Park = new Color32(16, 33, 24, 255);
        public static readonly Color32 Water = new Color32(11, 42, 70, 255);
        public static readonly Color32 Trail = new Color32(108, 90, 62, 255);
        public static readonly Color32 Building = new Color32(52, 60, 70, 255);

        public static readonly Color32 RoadLane1 = new Color32(202, 194, 174, 255);
        public static readonly Color32 RoadTwoLane = new Color32(126, 196, 255, 255);
        public static readonly Color32 RoadTwoLaneBike = new Color32(42, 228, 198, 255);
        public static readonly Color32 RoadFourLane = new Color32(255, 182, 58, 255);

        public static readonly Color32 Route = new Color32(255, 96, 150, 255);
        public static readonly Color32 RouteCasing = new Color32(28, 6, 16, 255);
        public static readonly Color32 Start = new Color32(255, 255, 255, 255);
        public static readonly Color32 GridLine = new Color32(140, 172, 194, 255);

        public static readonly Color32[] RoadColors =
        {
            RoadLane1, RoadTwoLane, RoadTwoLaneBike, RoadFourLane,
        };

        /// <summary>Roads are drawn at 1:1 real OSM width (ROAD_WIDTH_SCALE =
        /// 1.0 in Tools/convert_fullmap.js). Kept as the scale hook so a
        /// debug-narrowed rebuild still classifies by the real lane count.</summary>
        public const float VisualWidthScale = 1.0f;

        /// <summary>Roadside props (lamps, poles, signs, railings, sheds,
        /// road-works, parked-car fallbacks) are drawn at real 1:1 size to
        /// match the full-size roads and cars. Buildings are never scaled.</summary>
        public const float PropScale = 1.0f;

        /// <summary>Classify a measured (drawn) road width into the four map types.</summary>
        public static FullMapRoadKind KindOfWidth(float widthM)
        {
            float w = widthM / VisualWidthScale;
            if (w >= 9.0f) return FullMapRoadKind.FourLane;
            if (w >= 6.0f) return FullMapRoadKind.TwoLaneBike;
            if (w >= 4.5f) return FullMapRoadKind.TwoLane;
            return FullMapRoadKind.Lane1;
        }

        /// <summary>Roadway width from one runtime ribbon triangle. SmoothFmRoadMesh
        /// subdivides every source triangle 1→4 once at load, so the runtime
        /// shortest edge is half the cross-section width; multiplying by 2
        /// recovers the converter widths (4.2/4.9/5.6/6.2/6.8/7.2/10.4-12.8 m).</summary>
        public static float TriangleWidth(float ax, float az, float bx, float bz, float cx, float cz)
        {
            float abx = bx - ax, abz = bz - az;
            float bcx = cx - bx, bcz = bz - cz;
            float cax = ax - cx, caz = az - cz;
            float ab = Mathf.Sqrt(abx * abx + abz * abz);
            float bc = Mathf.Sqrt(bcx * bcx + bcz * bcz);
            float ca = Mathf.Sqrt(cax * cax + caz * caz);
            return 2f * Mathf.Min(ab, Mathf.Min(bc, ca));
        }
    }
}
