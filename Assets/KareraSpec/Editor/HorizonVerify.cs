using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for horizon & atmosphere: sky haze + Lite cull
    /// props, ground seam safety, and the always-on FullMap far-terrain collar
    /// that closes the horizon beyond the streamed ring (replaces the old
    /// point-track HorizonRidge). Output lines: HORIZONVERIFY PASS/FAIL.
    /// </summary>
    public static class HorizonVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("HORIZONVERIFY START phase-4 verification");
            RunGuarded("A.shader_props", TestShaderProps);
            RunGuarded("B,C,D.fullmap", TestTrack);
            Debug.Log($"HORIZONVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestShaderProps()
        {
            var sky = Shader.Find("Karera/SkyClouds");
            var lite = Shader.Find("Karera/Lite");
            bool ok = false;
            Material ms = null, ml = null;
            try
            {
                if (sky != null) ms = new Material(sky);
                if (lite != null) ml = new Material(lite);
                ok = ms != null && ml != null
                    && ms.HasProperty("_HazeStrength") && ms.HasProperty("_HazeColor")
                    && ml.HasProperty("_Cull");
            }
            finally
            {
                if (ms != null) Object.DestroyImmediate(ms);
                if (ml != null) Object.DestroyImmediate(ml);
            }
            Check("A.shader_props", ok, $"sky={(sky != null)} lite={(lite != null)}");
        }

        static void TestTrack()
        {
            GameData.Load();
            var def = GameData.TrackById("fullmap");
            var go = new GameObject("TB_horizonverify");
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var profile = tb.Profile;
                float baseY = profile.MinY - 0.45f;

                // A: horizon hills rise at the far corners; ground at the
                // centreline stays at/below road height (seam safety intact).
                float cornerMax = float.MinValue;
                // Sample the whole far boundary of the ground grid (corners +
                // edge quarter points) — hills are wave-like, single corners
                // can sit in a trough.
                for (int k = 0; k <= 4; k++)
                {
                    float fx = Mathf.Lerp(profile.MinX - 520f, profile.MaxX + 520f, k / 4f);
                    float fz = Mathf.Lerp(profile.MinZ - 520f, profile.MaxZ + 520f, k / 4f);
                    cornerMax = Mathf.Max(cornerMax, tb.BaseGroundY(new Vector3(fx, 0f, profile.MinZ - 520f)));
                    cornerMax = Mathf.Max(cornerMax, tb.BaseGroundY(new Vector3(fx, 0f, profile.MaxZ + 520f)));
                    cornerMax = Mathf.Max(cornerMax, tb.BaseGroundY(new Vector3(profile.MinX - 520f, 0f, fz)));
                    cornerMax = Mathf.Max(cornerMax, tb.BaseGroundY(new Vector3(profile.MaxX + 520f, 0f, fz)));
                }
                var f0 = profile.FrameAt(0f);
                float centreGround = tb.BaseGroundY(f0.Position);
                bool hillsOk = cornerMax > baseY + 12f;
                bool seamOk = centreGround <= f0.Position.y + 0.05f && centreGround >= f0.Position.y - 3.5f;
                Check("B.horizon_hills", hillsOk && seamOk,
                    $"cornerMax={N(cornerMax)} baseY={N(baseY)} centreGround={N(centreGround)} roadY={N(f0.Position.y)}");

                // C/D: the FullMap closes the horizon with one always-on
                // far-terrain collar (6 km beyond the world bounds) instead of
                // the retired point-track HorizonRidge. It must cover the whole
                // map with enough geometry to read as terrain, carry vertex
                // colours for the Lite fog blend, and share the world material.
                Mesh collarMesh = null;
                MeshRenderer collarRend = null;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh != null && mf.sharedMesh.name == "FullMapFarTerrain")
                    {
                        collarMesh = mf.sharedMesh;
                        collarRend = mf.GetComponent<MeshRenderer>();
                        break;
                    }
                }
                bool collarOk = false, setupOk = false;
                string detail = "far terrain missing";
                if (collarMesh != null)
                {
                    var cb = collarMesh.bounds;
                    int verts = collarMesh.vertexCount;
                    int tris = collarMesh.triangles.Length / 3;
                    var cols = collarMesh.colors;
                    // World is 20.8 km x 28.2 km; the collar adds 6 km each side.
                    collarOk = verts >= 20000 && tris >= 40000
                        && cb.size.x >= 32000f && cb.size.z >= 40000f;
                    setupOk = collarRend != null && collarRend.sharedMaterial != null
                        && collarRend.sharedMaterial.HasProperty("_Cull")
                        && cols != null && cols.Length == verts;
                    detail = $"verts={verts} tris={tris} size=({N(cb.size.x)},{N(cb.size.z)}) " +
                             $"colours={(cols != null ? cols.Length : 0)} mat={(collarRend != null && collarRend.sharedMaterial != null)}";
                }
                Check("C.far_collar_mesh", collarOk, detail);
                Check("D.far_collar_setup", setupOk, detail);
            }
            finally { Object.DestroyImmediate(go); }
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"HORIZONVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"HORIZONVERIFY FAIL {name}: {detail}"); }
        }
    }
}
