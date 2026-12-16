using UnityEngine;

namespace KareraSpec
{
    public enum SurfaceType { DryAsphalt, WetAsphalt, Gravel, Dirt, Grass, Mud }

    public struct SurfaceDef
    {
        public SurfaceType Type;
        public string DisplayName;
        public float GripMult;          // multiplier on tyre friction-curve extremum values
        public float RollingDragCoeff;  // rolling resistance coefficient (fraction of weight)
    }

    /// <summary>
    /// Surface identification by collider tag (SurfaceDry, SurfaceWet, SurfaceGravel,
    /// SurfaceDirt, SurfaceGrass, SurfaceMud — assigned by TrackBuilder/test scene).
    /// Grip multipliers are relative to dry asphalt (peak mu ~0.85): wet ~0.62,
    /// gravel ~0.60, dirt ~0.68, grass ~0.45, mud ~0.35 (published tyre-road values).
    /// Rolling resistance: asphalt 0.013, gravel ~0.02-0.028, off-road higher.
    /// WheelCollider grip comes from its friction curves, so the controller scales
    /// those curves by GripMult per wheel based on the surface actually touched.
    /// </summary>
    public static class VehicleSurface
    {
        public static SurfaceDef Get(SurfaceType t)
        {
            switch (t)
            {
                // Easier-driving pass: off-tarmac surfaces are less punishing
                // so missing a bend or clipping a shoulder is recoverable.
                case SurfaceType.WetAsphalt: return new SurfaceDef { Type = t, DisplayName = "Wet asphalt", GripMult = 0.74f, RollingDragCoeff = 0.015f };
                case SurfaceType.Gravel: return new SurfaceDef { Type = t, DisplayName = "Gravel", GripMult = 0.78f, RollingDragCoeff = 0.024f };
                case SurfaceType.Dirt: return new SurfaceDef { Type = t, DisplayName = "Dirt", GripMult = 0.82f, RollingDragCoeff = 0.030f };
                case SurfaceType.Grass: return new SurfaceDef { Type = t, DisplayName = "Grass", GripMult = 0.66f, RollingDragCoeff = 0.038f };
                case SurfaceType.Mud: return new SurfaceDef { Type = t, DisplayName = "Mud", GripMult = 0.54f, RollingDragCoeff = 0.060f };
                default: return new SurfaceDef { Type = SurfaceType.DryAsphalt, DisplayName = "Dry asphalt", GripMult = 1.0f, RollingDragCoeff = 0.013f };
            }
        }

        public static SurfaceType Resolve(Collider c)
        {
            if (c == null) return SurfaceType.DryAsphalt;
            switch (c.gameObject.tag)
            {
                case "SurfaceWet": return SurfaceType.WetAsphalt;
                case "SurfaceGravel": return SurfaceType.Gravel;
                case "SurfaceDirt": return SurfaceType.Dirt;
                case "SurfaceGrass": return SurfaceType.Grass;
                case "SurfaceMud": return SurfaceType.Mud;
                default: return SurfaceType.DryAsphalt;
            }
        }
    }
}
