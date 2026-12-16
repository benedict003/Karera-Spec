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
            // MapCheckVerify targeted the retired point-to-point quirino /
            // malico tracks (hard-coded ids, POIs and terrain-grid assertions).
            // Those tracks no longer ship; the FullMap is covered by the
            // RoadGroundAudit 24-tile sweep below.
            Debug.Log("MAPVERIFY SKIP legacy point-to-point tracks retired; fullmap covered by RoadGroundAudit");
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
