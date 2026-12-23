using UnityEngine;

namespace VehicleSim
{
    /// <summary>Section 12: simple Performance Index and class bands D..X.</summary>
    public static class VehicleSimPerformanceIndex
    {
        public struct Metrics
        {
            public float powerHp;       // engine power
            public float massKg;
            public float topSpeedKmh;
            public float lateralG;
            public float zeroTo100Sec;
            public float brakeG;
        }

        public enum Class { D, C, B, A, S1, S2, X }

        // Component weights (sum = 1).
        public const float WeightPowerToWeight = 0.30f;
        public const float WeightTopSpeed = 0.20f;
        public const float WeightLateralG = 0.20f;
        public const float WeightAcceleration = 0.15f;
        public const float WeightBrakeG = 0.15f;

        /// <summary>Returns PI in [0, 1000]. Higher is faster / more capable.</summary>
        public static float Compute(Metrics m)
        {
            float pw = m.massKg > 1f ? m.powerHp / (m.massKg / 1000f) : 0f; // hp/ton
            float pwN = Mathf.Clamp01((pw - 50f) / 450f);
            float speedN = Mathf.Clamp01((m.topSpeedKmh - 120f) / 200f);
            float latN = Mathf.Clamp01((m.lateralG - 0.6f) / 1.0f);
            float t = Mathf.Max(0.5f, m.zeroTo100Sec);
            float accelN = Mathf.Clamp01((1f / t - 1f / 12f) / (1f / 3f - 1f / 12f));
            float brakeN = Mathf.Clamp01((m.brakeG - 0.5f) / 1.0f);

            float pi = 1000f * (WeightPowerToWeight * pwN +
                                WeightTopSpeed * speedN +
                                WeightLateralG * latN +
                                WeightAcceleration * accelN +
                                WeightBrakeG * brakeN);
            return VehicleSimMath.SanitizeFinite(Mathf.Clamp(pi, 0f, 1000f));
        }

        public static Class Classify(float pi)
        {
            if (pi < 150f) return Class.D;
            if (pi < 250f) return Class.C;
            if (pi < 350f) return Class.B;
            if (pi < 450f) return Class.A;
            if (pi < 550f) return Class.S1;
            if (pi < 650f) return Class.S2;
            return Class.X;
        }

        public static string ClassName(Class c)
        {
            switch (c)
            {
                case Class.S1: return "S1";
                case Class.S2: return "S2";
                default: return c.ToString();
            }
        }
    }
}
