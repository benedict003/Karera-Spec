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
    /// Legacy display/compat surface lookup by collider tag (SurfaceDry, SurfaceWet,
    /// SurfaceGravel, SurfaceDirt, SurfaceGrass, SurfaceMud — assigned by TrackBuilder).
    /// PHYSICS NEVER READS THIS TABLE: the sim resolves each wheel's surface itself
    /// (VehicleSimSurface, spec section 10) and VehicleController reports those names.
    /// The multipliers below were aligned to the spec's forgiving-surface retirement
    /// (they used to be an "easier-driving" pass: gravel 0.84, dirt 0.88, grass 0.74).
    /// </summary>
    public static class VehicleSurface
    {
        public static SurfaceDef Get(SurfaceType t)
        {
            switch (t)
            {
                // Values mirror VehicleSimSurface.Get (spec section 10).
                case SurfaceType.WetAsphalt: return new SurfaceDef { Type = t, DisplayName = "Wet asphalt", GripMult = 0.70f, RollingDragCoeff = 0.015f };
                case SurfaceType.Gravel: return new SurfaceDef { Type = t, DisplayName = "Gravel", GripMult = 0.60f, RollingDragCoeff = 0.025f };
                case SurfaceType.Dirt: return new SurfaceDef { Type = t, DisplayName = "Dirt", GripMult = 0.65f, RollingDragCoeff = 0.028f };
                case SurfaceType.Grass: return new SurfaceDef { Type = t, DisplayName = "Grass", GripMult = 0.55f, RollingDragCoeff = 0.035f };
                case SurfaceType.Mud: return new SurfaceDef { Type = t, DisplayName = "Mud", GripMult = 0.45f, RollingDragCoeff = 0.050f };
                default: return new SurfaceDef { Type = SurfaceType.DryAsphalt, DisplayName = "Dry asphalt", GripMult = 1.0f, RollingDragCoeff = 0.012f };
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
