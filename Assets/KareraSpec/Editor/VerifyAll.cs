using UnityEngine;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Runs the map/scene verification suites relevant to terrain, props,
    /// minimap and lighting in a single batch session. Output is the union of
    /// each suite's PASS/FAIL/SUMMARY lines.
    ///   Unity.exe -batchmode -nographics -quit -projectPath D:\Racing_Game
    ///     -executeMethod KareraSpec.Editor.VerifyAll.RunRelevant -logFile ...
    /// </summary>
    public static class VerifyAll
    {
        public static void RunRelevant()
        {
            Debug.Log("VERIFYALL START map/scene suite");
            MapCheckVerify.RunAll();
            RoadGroundAudit.RunAll();
            HorizonVerify.RunAll();
            LightingVerify.RunAll();
            MinimapVerify.RunAll();
            GrassVerify.RunAll();
            CarTuningVerify.RunAll();
            CameraVerify.RunAll();
            Debug.Log("VERIFYALL DONE");
        }
    }
}
