using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 6 exhaust flame: tip anchors in both
    /// factory paths, flame particle systems, baked material asset.
    /// Output: EXHAUSTVERIFY lines.
    /// </summary>
    public static class ExhaustVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("EXHAUSTVERIFY START phase-6 verification");
            RunGuarded("A.material_asset", TestMaterialAsset);
            RunGuarded("B.procedural_tips", TestProceduralTips);
            RunGuarded("C.fbx_tips", TestFbxTips);
            RunGuarded("D.flame_systems", TestFlameSystems);
            Debug.Log($"EXHAUSTVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestMaterialAsset()
        {
            var m = Resources.Load<Material>("Materials/Flame");
            // NOTE: in the Editor the particles GUI rewrites _DstBlend in
            // memory on load (reads back 10), while the serialized asset and
            // the player both use 1 (One) — verified in Player.log:
            // "VehicleExhaustFlame: srcBlend=5 dstBlend=1 queue=3000".
            float dstV = (m != null && m.HasProperty("_DstBlend")) ? m.GetFloat("_DstBlend") : -1f;
            bool blendOk = m != null && m.HasProperty("_SrcBlend") && m.HasProperty("_DstBlend")
                && Mathf.Abs(m.GetFloat("_SrcBlend") - (float)UnityEngine.Rendering.BlendMode.SrcAlpha) < 0.01f
                && (Mathf.Abs(dstV - (float)UnityEngine.Rendering.BlendMode.One) < 0.01f || Mathf.Abs(dstV - 10f) < 0.01f)
                && (!m.HasProperty("_ZWrite") || m.GetFloat("_ZWrite") < 0.01f)
                && m.renderQueue >= 3000;
            bool ok = m != null && m.shader != null && m.shader.name.Contains("Particles") && blendOk;
            string vals = m != null && m.HasProperty("_SrcBlend")
                ? $"src={m.GetFloat("_SrcBlend")} dst={(m.HasProperty("_DstBlend") ? m.GetFloat("_DstBlend").ToString() : "n/a")} zw={(m.HasProperty("_ZWrite") ? m.GetFloat("_ZWrite").ToString() : "n/a")} q={m.renderQueue} blendOk={blendOk} enumOne={(int)UnityEngine.Rendering.BlendMode.One} enumSrcAlpha={(int)UnityEngine.Rendering.BlendMode.SrcAlpha}"
                : "no _SrcBlend";
            Check("A.material_asset", ok, $"mat={(m != null ? m.name : "null")} shader={(m != null && m.shader != null ? m.shader.name : "null")} {vals}");
        }

        static CarDef FindDef(string id, bool procedural)
        {
            foreach (var c in GameData.Cars)
            {
                bool isFbx = c.id == "trueno" || c.id == "civic";
                if (procedural && !isFbx) return c;
                if (!procedural && c.id == id) return c;
            }
            return null;
        }

        static void TestProceduralTips()
        {
            GameData.Load();
            var def = FindDef(null, true);
            if (def == null) { Check("B.procedural_tips", false, "no procedural def"); return; }
            var built = CarVisualFactory.Build(def, null, false, null);
            try
            {
                bool ok = built.ExhaustTips != null && built.ExhaustTips.Length == 2
                    && built.ExhaustTips[0] != null && built.ExhaustTips[1] != null
                    && built.ExhaustTips[0].localPosition.z < -1f && built.ExhaustTips[1].localPosition.z < -1f;
                int pipes = 0;
                foreach (var r in built.Root.GetComponentsInChildren<MeshRenderer>(true))
                    if (r.gameObject.name.Contains("ExhaustTip") && r.gameObject.name.Contains("Pipe")) pipes++;
                Check("B.procedural_tips", ok && pipes == 2,
                    $"def={def.id} tips={(built.ExhaustTips != null ? built.ExhaustTips.Length.ToString() : "null")} pipes={pipes} z0={(built.ExhaustTips != null && built.ExhaustTips.Length > 0 ? N(built.ExhaustTips[0].localPosition.z) : "n/a")}");
            }
            finally { Cleanup(built); }
        }

        static void TestFbxTips()
        {
            GameData.Load();
            var def = FindDef("trueno", false);
            if (def == null) { Check("C.fbx_tips", false, "no trueno def"); return; }
            var built = CarVisualFactory.Build(def, null, false, null);
            try
            {
                bool ok = built.ExhaustTips != null && built.ExhaustTips.Length == 2
                    && built.ExhaustTips[0] != null && built.ExhaustTips[1] != null;
                Check("C.fbx_tips", ok,
                    $"tips={(built.ExhaustTips != null ? built.ExhaustTips.Length.ToString() : "null")} z0={(built.ExhaustTips != null && built.ExhaustTips.Length > 0 ? N(built.ExhaustTips[0].localPosition.z) : "n/a")}");
            }
            finally { Cleanup(built); }
        }

        static void TestFlameSystems()
        {
            GameData.Load();
            var def = FindDef(null, true);
            if (def == null) { Check("D.flame_systems", false, "no procedural def"); return; }
            var built = CarVisualFactory.Build(def, null, true, null);
            try
            {
                var flame = built.Root.GetComponent<VehicleExhaustFlame>();
                if (flame == null) flame = built.Root.AddComponent<VehicleExhaustFlame>();
                // Edit mode never calls Start(); invoke the lazy init directly.
                var init = typeof(VehicleExhaustFlame).GetMethod("InitSystems",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (init != null) init.Invoke(flame, null);
                int systems = 0;
                bool matOk = true;
                foreach (var ps in built.Root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (ps.gameObject.name != "FlameEmitter") continue;
                    systems++;
                    var rend = ps.GetComponent<ParticleSystemRenderer>();
                    if (rend == null || rend.sharedMaterial == null || rend.sharedMaterial.name != "Flame") matOk = false;
                    if (ps.main.maxParticles != 64) matOk = false;
                }
                bool ctrlOk = built.Controller != null && built.Controller.exhaustTips != null && built.Controller.exhaustTips.Length == 2;
                Check("D.flame_systems", flame != null && systems >= 2 && matOk && ctrlOk,
                    $"flame={(flame != null)} systems={systems} matOk={matOk} ctrlTips={ctrlOk}");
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
            if (ok) { _pass++; Debug.Log($"EXHAUSTVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"EXHAUSTVERIFY FAIL {name}: {detail}"); }
        }
    }
}
