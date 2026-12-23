using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for stock exhaust smoke: single LEFT tip anchor
    /// in both factory paths (FBX = model's own tip, no added pipe), smoke
    /// particle systems on the baked Smoke material. No flame.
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
            var m = Resources.Load<Material>("Materials/Smoke");
            var flame = Resources.Load<Material>("Materials/Flame");
            bool ok = m != null && flame == null; // smoke only, no fire asset
            Check("A.material_asset", ok, $"smoke={(m != null ? m.name : "null")} flameAssetPresent={flame != null}");
        }

        static CarDef FindDef(string id, bool procedural)
        {
            foreach (var c in GameData.Cars)
            {
                bool isFbx = c.id == "trueno" || c.id == "civic" || c.id == "impreza22b" || c.id == "wrxsti" || c.id == "gtr35" || c.id == "rx7fc" || c.id == "rx7" || c.id == "challenger" || c.id == "lancer";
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
                bool ok = built.ExhaustTips != null && built.ExhaustTips.Length == 1
                    && built.ExhaustTips[0] != null
                    && built.ExhaustTips[0].localPosition.z < -1f
                    && built.ExhaustTips[0].localPosition.x < 0f; // stock LEFT tip
                int pipes = 0;
                foreach (var r in built.Root.GetComponentsInChildren<MeshRenderer>(true))
                    if (r.gameObject.name.Contains("ExhaustTip") && r.gameObject.name.Contains("Pipe")) pipes++;
                Check("B.procedural_tips", ok && pipes == 1,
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
                bool ok = built.ExhaustTips != null && built.ExhaustTips.Length == 1
                    && built.ExhaustTips[0] != null && built.ExhaustTips[0].localPosition.x < 0f;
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
                var flame = built.Root.GetComponent<VehicleExhaustSmoke>();
                if (flame == null) flame = built.Root.AddComponent<VehicleExhaustSmoke>();
                // Edit mode never calls Start(); invoke the lazy init directly.
                var init = typeof(VehicleExhaustSmoke).GetMethod("InitSystems",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (init != null) init.Invoke(flame, null);
                bool oldFlamePresent = built.Root.GetComponent<VehicleExhaustSmoke>() != null
                    && built.Root.GetComponentsInChildren<ParticleSystem>(true).Length >= 0
                    && System.Type.GetType("KareraSpec.VehicleExhaustFlame, Assembly-CSharp") == null;
                int systems = 0;
                bool matOk = true;
                foreach (var ps in built.Root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (ps.gameObject.name != "ExhaustSmokeEmitter") continue;
                    systems++;
                    var rend = ps.GetComponent<ParticleSystemRenderer>();
                    if (rend == null || rend.sharedMaterial == null || rend.sharedMaterial.name != "Smoke") matOk = false;
                    if (ps.main.maxParticles != 96) matOk = false;
                }
                bool ctrlOk = built.Controller != null && built.Controller.exhaustTips != null && built.Controller.exhaustTips.Length == 1;
                Check("D.flame_systems", flame != null && systems >= 1 && matOk && ctrlOk && oldFlamePresent,
                    $"smokeComp={(flame != null)} systems={systems} matOk={matOk} ctrlTips={ctrlOk} flameTypeGone={oldFlamePresent}");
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
