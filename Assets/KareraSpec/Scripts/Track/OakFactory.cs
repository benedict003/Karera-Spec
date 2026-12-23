using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// FullMap tree factory. All trees now use the Shapespark low-poly plants
    /// kit via PlantsKitFactory (12 kit trees + kit bushes + far card), so the
    /// old oak pack is retired. The class keeps its name/API because the
    /// FullMap placement stream (FmCollectOaks), far cards and the loading
    /// screen call it.
    /// </summary>
    public static class OakFactory
    {
        public static Material BarkMat() => PlantsKitFactory.BarkMat();
        public static Material LeavesMat() => PlantsKitFactory.AtlasLeafMat();
        public static Material BushLeavesMat() => PlantsKitFactory.AtlasLeafMat();

        public static void EnsureLoaded() => PlantsKitFactory.EnsureLoaded();
        public static PineVariant[] Trees() => PlantsKitFactory.Trees();
        public static int[] TreeTris() => PlantsKitFactory.TreeTris();

        // Understory bush: one kit bush variant (the per-cell bush loop scales it).
        public static PineVariant Bush() => PlantsKitFactory.BushAt(1);
        public static int BushTris()
        {
            var arr = PlantsKitFactory.BushTris();
            return arr != null && arr.Length > 1 ? arr[1] : 0;
        }

        public static PineVariant Far() => PlantsKitFactory.Far();
        public static int FarTris() => PlantsKitFactory.FarTris();
    }
}
