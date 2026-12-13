using System;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for Phase 8 grass polish: per-instance tint +
    /// blade-height alpha weights baked into grass chunks, Lite wind opt-in
    /// (grass on, default materials off), ground aniso.
    /// Output: GRASSVERIFY lines.
    /// </summary>
    public static class GrassVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("GRASSVERIFY START phase-8 verification");
            RunGuarded("A.wind_optin", TestWindOptIn);
            RunGuarded("B.grass_tint_weights", TestGrassTintWeights);
            Debug.Log($"GRASSVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestWindOptIn()
        {
            var grass = GrassPackFactory.Mat();
            var plain = MatUtil.CreateLite(Color.white);
            try
            {
                bool grassOk = grass.HasProperty("_WindStrength") && grass.GetFloat("_WindStrength") > 0.03f;
                bool plainOk = plain.HasProperty("_WindStrength") && Mathf.Abs(plain.GetFloat("_WindStrength")) < 0.001f;
                Check("A.wind_optin", grassOk && plainOk,
                    $"grassWind={(grass.HasProperty("_WindStrength") ? N(grass.GetFloat("_WindStrength")) : -1f)} plainWind={(plain.HasProperty("_WindStrength") ? N(plain.GetFloat("_WindStrength")) : -1f)}");
            }
            finally { Object.DestroyImmediate(plain); }
        }

        static void TestGrassTintWeights()
        {
            GameData.Load();
            var def = GameData.TrackById("quirino");
            var go = new GameObject("TB_grassverify");
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                Mesh chunk = null;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh != null && mf.sharedMesh.name.StartsWith("GrassChunk")) { chunk = mf.sharedMesh; break; }
                }
                bool ok = false;
                string detail = "no grass chunk found";
                if (chunk != null && chunk.colors != null)
                {
                    var cols = chunk.colors;
                    float aMin = float.MaxValue, aMax = float.MinValue, lumMin = float.MaxValue, lumMax = float.MinValue;
                    foreach (var c in cols)
                    {
                        aMin = Mathf.Min(aMin, c.a); aMax = Mathf.Max(aMax, c.a);
                        float lum = (c.r + c.g + c.b) / 3f;
                        lumMin = Mathf.Min(lumMin, lum); lumMax = Mathf.Max(lumMax, lum);
                    }
                    ok = cols.Length == chunk.vertexCount && aMax > 0.7f && aMin < 0.25f && (lumMax - lumMin) > 0.12f;
                    detail = $"chunk={chunk.name} verts={chunk.vertexCount} alpha[{N(aMin)}..{N(aMax)}] lumRange={N(lumMax - lumMin)}";
                }
                Check("B.grass_tint_weights", ok, detail);
            }
            finally { Object.DestroyImmediate(go); }
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"GRASSVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"GRASSVERIFY FAIL {name}: {detail}"); }
        }
    }
}
