using UnityEngine;

namespace VehicleSim
{
    /// <summary>Section 10: surface types. Values follow the spec's grip multipliers.</summary>
    public enum VehicleSimSurfaceType
    {
        DryAsphalt,
        WetAsphalt,
        Gravel,
        Dirt,
        Grass,
        Mud,
        Snow
    }

    /// <summary>Per-surface tire and rolling-resistance parameters.</summary>
    public struct VehicleSimSurfaceParams
    {
        public VehicleSimSurfaceType Type;
        public string DisplayName;
        public float GripMult;             // multiplies mu0
        public float KappaPeakMult;        // loose surfaces have a wider/flatter peak
        public float AlphaPeakMult;
        public float RollingResistanceCoeff;
    }

    /// <summary>
    /// Section 10 surface lookup by collider tag. Tags are the same ones the
    /// KareraSpec track builder and physics test scene already assign.
    /// </summary>
    public static class VehicleSimSurface
    {
        public static VehicleSimSurfaceParams Get(VehicleSimSurfaceType t)
        {
            switch (t)
            {
                case VehicleSimSurfaceType.WetAsphalt:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Wet asphalt", GripMult = 0.70f, KappaPeakMult = 1.10f, AlphaPeakMult = 1.12f, RollingResistanceCoeff = 0.015f };
                case VehicleSimSurfaceType.Gravel:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Gravel", GripMult = 0.60f, KappaPeakMult = 1.35f, AlphaPeakMult = 1.35f, RollingResistanceCoeff = 0.025f };
                case VehicleSimSurfaceType.Dirt:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Dirt", GripMult = 0.65f, KappaPeakMult = 1.25f, AlphaPeakMult = 1.28f, RollingResistanceCoeff = 0.028f };
                case VehicleSimSurfaceType.Grass:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Grass", GripMult = 0.55f, KappaPeakMult = 1.40f, AlphaPeakMult = 1.40f, RollingResistanceCoeff = 0.035f };
                case VehicleSimSurfaceType.Mud:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Mud", GripMult = 0.45f, KappaPeakMult = 1.50f, AlphaPeakMult = 1.50f, RollingResistanceCoeff = 0.050f };
                case VehicleSimSurfaceType.Snow:
                    return new VehicleSimSurfaceParams { Type = t, DisplayName = "Snow", GripMult = 0.30f, KappaPeakMult = 1.60f, AlphaPeakMult = 1.60f, RollingResistanceCoeff = 0.040f };
                default:
                    return new VehicleSimSurfaceParams { Type = VehicleSimSurfaceType.DryAsphalt, DisplayName = "Dry asphalt", GripMult = 1.0f, KappaPeakMult = 1.0f, AlphaPeakMult = 1.0f, RollingResistanceCoeff = 0.012f };
            }
        }

        public static VehicleSimSurfaceType Resolve(Collider c)
        {
            if (c == null) return VehicleSimSurfaceType.DryAsphalt;
            switch (c.gameObject.tag)
            {
                case "SurfaceWet": return VehicleSimSurfaceType.WetAsphalt;
                case "SurfaceGravel": return VehicleSimSurfaceType.Gravel;
                case "SurfaceDirt": return VehicleSimSurfaceType.Dirt;
                case "SurfaceGrass": return VehicleSimSurfaceType.Grass;
                case "SurfaceMud": return VehicleSimSurfaceType.Mud;
                case "SurfaceSnow": return VehicleSimSurfaceType.Snow;
                default: return VehicleSimSurfaceType.DryAsphalt;
            }
        }
    }
}
