using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 5 car materials (specular-workflow
    /// paint, mirror glass, tuned FBX slots). Output: PAINTVERIFY lines.
    /// </summary>
    public static class CarPaintVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("PAINTVERIFY START phase-5 verification");
            RunGuarded("A.paint_specular", TestPaintSpecular);
            RunGuarded("B.procedural_car", TestProceduralCar);
            RunGuarded("C.fbx_slots", TestFbxSlots);
            Debug.Log($"PAINTVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestPaintSpecular()
        {
            var m = MatUtil.CreatePaint(new Color(0.8f, 0.1f, 0.1f));
            try
            {
                bool ok = m.HasProperty("_WorkflowMode") && Mathf.Abs(m.GetFloat("_WorkflowMode")) < 0.01f
                    && m.IsKeywordEnabled("_SPECULAR_SETUP")
                    && m.HasProperty("_SpecColor") && m.GetColor("_SpecColor").grayscale > 0.35f
                    && m.HasProperty("_Smoothness") && m.GetFloat("_Smoothness") >= 0.8f;
                Check("A.paint_specular", ok,
                    $"workflow={(m.HasProperty("_WorkflowMode") ? N(m.GetFloat("_WorkflowMode")) : -1f)} specKw={m.IsKeywordEnabled("_SPECULAR_SETUP")} smoothness={(m.HasProperty("_Smoothness") ? N(m.GetFloat("_Smoothness")) : -1f)}");
            }
            finally { Object.DestroyImmediate(m); }
        }

        static void TestProceduralCar()
        {
            GameData.Load();
            CarDef def = null;
            foreach (var c in GameData.Cars) if (c.id != "trueno" && c.id != "civic") { def = c; break; }
            if (def == null) { Check("B.procedural_car", false, "no procedural car def"); return; }
            var built = CarVisualFactory.Build(def, null, false, null);
            try
            {
                Material paint = null, glass = null;
                foreach (var m in built.Materials)
                {
                    if (m != null && m.HasProperty("_WorkflowMode") && Mathf.Abs(m.GetFloat("_WorkflowMode")) < 0.01f) paint = m;
                }
                foreach (var r in built.Root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (r.gameObject.name == "Cabin") glass = r.sharedMaterial;
                    if (r.gameObject.name == "Body" && r.sharedMaterial != null && paint == null) paint = r.sharedMaterial;
                }
                bool paintOk = paint != null && paint.HasProperty("_Smoothness") && paint.GetFloat("_Smoothness") >= 0.8f;
                bool glassOk = glass != null && glass.HasProperty("_Metallic") && glass.GetFloat("_Metallic") >= 0.8f
                    && glass.HasProperty("_Smoothness") && glass.GetFloat("_Smoothness") >= 0.9f;
                float gMetal = (glass != null && glass.HasProperty("_Metallic")) ? glass.GetFloat("_Metallic") : -1f;
                float gSmooth = (glass != null && glass.HasProperty("_Smoothness")) ? glass.GetFloat("_Smoothness") : -1f;
                Check("B.procedural_car", paintOk && glassOk,
                    $"def={def.id} paintOk={paintOk} glassMetal={N(gMetal)} glassSmooth={N(gSmooth)}");
            }
            finally { Cleanup(built); }
        }

        static void TestFbxSlots()
        {
            GameData.Load();
            CarDef def = null;
            foreach (var c in GameData.Cars) if (c.id == "trueno") { def = c; break; }
            if (def == null) { Check("C.fbx_slots", false, "no trueno def"); return; }
            var built = CarVisualFactory.Build(def, null, false, null);
            try
            {
                int glassSlots = 0, tyreSlots = 0;
                bool tuneOk = true;
                bool sawSpecPaint = false;
                foreach (var m in built.Materials)
                    if (m != null && m.HasProperty("_WorkflowMode") && Mathf.Abs(m.GetFloat("_WorkflowMode")) < 0.01f) sawSpecPaint = true;
                foreach (var r in built.Root.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null) continue;
                        string ln = m.name.ToLowerInvariant();
                        float smooth = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : -1f;
                        if (ln.Contains("glass") || ln.Contains("window")) { glassSlots++; if (!(smooth >= 0.85f)) tuneOk = false; }
                        else if (ln.Contains("tyre") || ln.Contains("tire")) { tyreSlots++; if (!(smooth >= 0f && smooth <= 0.45f)) tuneOk = false; }
                    }
                }
                bool ok = sawSpecPaint && tuneOk;
                Check("C.fbx_slots", ok, $"specPaint={sawSpecPaint} glassSlots={glassSlots} tyreSlots={tyreSlots} tuneOk={tuneOk}");
            }
            finally { Cleanup(built); }
        }

        static void Cleanup(BuiltCar built)
        {
            if (built == null) return;
            if (built.Root != null) Object.DestroyImmediate(built.Root);
            foreach (var m in built.Materials) if (m != null) Object.DestroyImmediate(m);
            built.Materials.Clear();
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"PAINTVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"PAINTVERIFY FAIL {name}: {detail}"); }
        }
    }
}
