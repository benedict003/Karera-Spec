using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 4 horizon & atmosphere: far-ground
    /// horizon hills, ridge ring mesh/normals, sky haze + Lite cull props.
    /// Output lines: HORIZONVERIFY PASS/FAIL.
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
            RunGuarded("B,C,D.track", TestTrack);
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
            var def = GameData.TrackById("quirino");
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

                // C/D: ridge mesh exists, rises well above base, normals point
                // inward (visible side), material cull off.
                Mesh ridgeMesh = null;
                MeshRenderer ridgeRend = null;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh != null && mf.sharedMesh.name == "HorizonRidge")
                    {
                        ridgeMesh = mf.sharedMesh;
                        ridgeRend = mf.GetComponent<MeshRenderer>();
                        break;
                    }
                }
                bool ridgeOk = false, cullOk = false;
                string detail = "ridge missing";
                if (ridgeMesh != null)
                {
                    var verts = ridgeMesh.vertices;
                    var normals = ridgeMesh.normals;
                    float cx = (profile.MinX + profile.MaxX) * 0.5f;
                    float cz = (profile.MinZ + profile.MaxZ) * 0.5f;
                    float maxY = float.MinValue, dotSum = 0f;
                    int dotCount = 0;
                    for (int i = 0; i < verts.Length; i++)
                    {
                        maxY = Mathf.Max(maxY, verts[i].y);
                        var inward = new Vector2(cx - verts[i].x, cz - verts[i].z);
                        if (inward.sqrMagnitude > 1f && normals != null && i < normals.Length)
                        {
                            inward.Normalize();
                            var n2 = new Vector2(normals[i].x, normals[i].z);
                            if (n2.sqrMagnitude > 0.01f) { dotSum += Vector2.Dot(n2.normalized, inward); dotCount++; }
                        }
                    }
                    float avgDot = dotCount > 0 ? dotSum / dotCount : 0f;
                    ridgeOk = verts.Length > 300 && maxY > baseY + 40f && avgDot > 0.3f;
                    cullOk = ridgeRend != null && ridgeRend.sharedMaterial != null
                        && ridgeRend.sharedMaterial.HasProperty("_Cull")
                        && Mathf.Abs(ridgeRend.sharedMaterial.GetFloat("_Cull")) < 0.01f;
                    detail = $"verts={verts.Length} maxY={N(maxY)} baseY={N(baseY)} inwardDot={N(avgDot)} cullOk={cullOk}";
                }
                Check("C.ridge_mesh", ridgeOk, detail);
                Check("D.ridge_cull", cullOk, detail);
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
