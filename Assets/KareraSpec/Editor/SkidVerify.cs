using System;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 7 skid marks: baked material asset,
    /// single-mesh pool shape/bounds, quad emission + upward winding.
    /// Output: SKIDVERIFY lines.
    /// </summary>
    public static class SkidVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("SKIDVERIFY START phase-7 verification");
            RunGuarded("A.material_asset", TestMaterialAsset);
            RunGuarded("B.mesh_build", TestMeshBuild);
            RunGuarded("C.emit_quad", TestEmitQuad);
            Debug.Log($"SKIDVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestMaterialAsset()
        {
            var m = Resources.Load<Material>("Materials/Skid");
            bool ok = m != null && m.shader != null && m.shader.name == "Sprites/Default";
            Check("A.material_asset", ok, $"mat={(m != null ? m.name : "null")} shader={(m != null && m.shader != null ? m.shader.name : "null")}");
        }

        static object InvokePrivate(object target, string method, params object[] args)
        {
            var mi = target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
            return mi != null ? mi.Invoke(target, args) : null;
        }

        static BuiltCar BuildDrivableProcedural()
        {
            GameData.Load();
            CarDef def = null;
            foreach (var c in GameData.Cars) if (c.id != "trueno" && c.id != "civic") { def = c; break; }
            return def != null ? CarVisualFactory.Build(def, null, true, null) : null;
        }

        static void Cleanup(BuiltCar built)
        {
            if (built == null) return;
            if (built.Root != null) Object.DestroyImmediate(built.Root);
            foreach (var m in built.Materials) if (m != null) Object.DestroyImmediate(m);
            built.Materials.Clear();
        }

        static void TestMeshBuild()
        {
            var built = BuildDrivableProcedural();
            if (built == null) { Check("B.mesh_build", false, "no procedural def"); return; }
            try
            {
                var skid = built.Root.GetComponent<VehicleSkidMarks>();
                if (skid == null) { Check("B.mesh_build", false, "no VehicleSkidMarks component"); return; }
                InvokePrivate(skid, "BuildMesh");
                var root = GameObject.Find("SkidMarks");
                var mf = root != null ? root.GetComponent<MeshFilter>() : null;
                var mesh = mf != null ? mf.sharedMesh : null;
                bool ok = mesh != null
                    && mesh.vertexCount == 2048 * 4
                    && mesh.triangles.Length == 2048 * 6
                    && mesh.bounds.size.x >= 4000f;
                var rend = root != null ? root.GetComponent<MeshRenderer>() : null;
                bool matOk = rend != null && rend.sharedMaterial != null && rend.sharedMaterial.name == "Skid";
                Check("B.mesh_build", ok && matOk,
                    $"root={(root != null)} verts={(mesh != null ? mesh.vertexCount.ToString() : "null")} tris={(mesh != null ? mesh.triangles.Length.ToString() : "null")} boundsX={(mesh != null ? N(mesh.bounds.size.x) : "n/a")} matOk={matOk}");
            }
            finally { Cleanup(built); }
        }

        static void TestEmitQuad()
        {
            var built = BuildDrivableProcedural();
            if (built == null) { Check("C.emit_quad", false, "no procedural def"); return; }
            try
            {
                var skid = built.Root.GetComponent<VehicleSkidMarks>();
                if (skid == null) { Check("C.emit_quad", false, "no VehicleSkidMarks component"); return; }
                InvokePrivate(skid, "Update"); // lazy-builds via the real _built path
                InvokePrivate(skid, "EmitQuad",
                    new Vector3(-2f, 0f, 0f), Vector3.up, new Vector3(-2f, 0f, 1.2f), Vector3.up,
                    0.5f, new Color32(255, 255, 255, 255));
                InvokePrivate(skid, "Update"); // uploads dirty buffers

                // Read the component's own root (GameObject.Find can return a
                // stale root from an earlier test: Destroy is deferred in
                // Edit mode, so the previous test's root lingers briefly).
                var rootField = skid.GetType().GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance);
                var root = rootField != null ? rootField.GetValue(skid) as GameObject : GameObject.Find("SkidMarks");
                var mesh = root != null ? root.GetComponent<MeshFilter>().sharedMesh : null;
                bool ok = false;
                string detail = "no mesh";
                if (mesh != null)
                {
                    var cols = mesh.colors32;
                    var verts = mesh.vertices;
                    bool alphaOk = cols.Length > 3 && cols[0].a > 100;
                    bool vertsOk = verts.Length > 3 && verts[2].z > verts[0].z;
                    Vector3 n = Vector3.Cross(verts[2] - verts[0], verts[1] - verts[0]);
                    bool windingOk = n.y > 0f;
                    ok = alphaOk && vertsOk && windingOk;
                    detail = $"alpha0={(cols.Length > 0 ? cols[0].a.ToString() : "n/a")} triNormalY={N(n.y)} windingOk={windingOk}";
                }
                Check("C.emit_quad", ok, detail);
            }
            finally { Cleanup(built); }
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"SKIDVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"SKIDVERIFY FAIL {name}: {detail}"); }
        }
    }
}
