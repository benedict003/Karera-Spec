using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for the Phase 2 lighting upgrade (KareraLighting
    /// + TrackBuilder probes/AO). Read-only w.r.t. game code; restores the
    /// ambient settings it touches. Output lines: LIGHTVERIFY PASS/FAIL.
    /// </summary>
    public static class LightingVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("LIGHTVERIFY START phase-2 lighting verification");
            RunGuarded("A.sun_warm", TestSunWarm);
            RunGuarded("B.ambient_gradient", TestAmbientGradient);
            RunGuarded("C.apply_ambient", TestApplyAmbient);
            RunGuarded("D.sun_apply", TestSunApply);
            RunGuarded("E.probes_and_ao", TestProbesAndAo);
            Debug.Log($"LIGHTVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestSunWarm()
        {
            GameData.Load();
            var problems = "";
            foreach (var def in GameData.Tracks)
            {
                var c = KareraLighting.WarmSunColor(def.palette, 0.7f);
                bool ok = IsFinite(c) && c.r >= c.g - 1e-4f && c.g >= c.b - 1e-4f && c.r > 0.8f;
                if (!ok) problems += $"{def.id}:({N(c.r)},{N(c.g)},{N(c.b)}) ";
            }
            Check("A.sun_warm", problems.Length == 0, problems.Length == 0 ? "all palettes r>=g>=b, r>0.8" : problems);
        }

        static void TestAmbientGradient()
        {
            GameData.Load();
            var problems = "";
            foreach (var def in GameData.Tracks)
            {
                var (sky, equator, ground) = KareraLighting.AmbientColors(def.palette);
                float ls = Lum(sky), le = Lum(equator), lg = Lum(ground);
                bool ok = IsFinite(sky) && IsFinite(equator) && IsFinite(ground)
                    && ls > lg && lg > 0.04f && le > lg * 0.8f && le < ls * 1.25f;
                if (!ok) problems += $"{def.id}: sky={N(ls)} eq={N(le)} gnd={N(lg)} ";
            }
            Check("B.ambient_gradient", problems.Length == 0, problems.Length == 0 ? "sky>equator>ground bounce for all tracks" : problems);
        }

        static void TestApplyAmbient()
        {
            GameData.Load();
            var pal = GameData.TrackById("quirino").palette;
            var prevMode = RenderSettings.ambientMode;
            var prevSky = RenderSettings.ambientSkyColor;
            var prevEq = RenderSettings.ambientEquatorColor;
            var prevGnd = RenderSettings.ambientGroundColor;
            var prevFlat = RenderSettings.ambientLight;
            float prevInt = RenderSettings.ambientIntensity;
            bool ok;
            string detail;
            try
            {
                KareraLighting.ApplyAmbient(pal, 0.95f);
                var (sky, equator, ground) = KareraLighting.AmbientColors(pal);
                ok = RenderSettings.ambientMode == AmbientMode.Trilight
                    && Close(RenderSettings.ambientSkyColor, sky)
                    && Close(RenderSettings.ambientEquatorColor, equator)
                    && Close(RenderSettings.ambientGroundColor, ground)
                    && Mathf.Abs(RenderSettings.ambientIntensity - 0.95f) < 1e-4f;
                detail = $"mode={RenderSettings.ambientMode} sky={RenderSettings.ambientSkyColor} eq={RenderSettings.ambientEquatorColor} gnd={RenderSettings.ambientGroundColor} int={N(RenderSettings.ambientIntensity)}";
            }
            finally
            {
                RenderSettings.ambientMode = prevMode;
                RenderSettings.ambientSkyColor = prevSky;
                RenderSettings.ambientEquatorColor = prevEq;
                RenderSettings.ambientGroundColor = prevGnd;
                RenderSettings.ambientLight = prevFlat;
                RenderSettings.ambientIntensity = prevInt;
            }
            Check("C.apply_ambient", ok, detail);
        }

        static void TestSunApply()
        {
            GameData.Load();
            var go = new GameObject("LightVerifySun");
            try
            {
                var l = go.AddComponent<Light>();
                l.type = LightType.Directional;
                var pal = GameData.TrackById("canyon").palette;
                KareraLighting.ApplySun(l, pal, 1.3f, 0.7f);
                bool ok = Mathf.Abs(l.intensity - 1.3f) < 1e-4f
                    && l.color.r >= l.color.g - 1e-4f && l.color.g >= l.color.b - 1e-4f;
                Check("D.sun_apply", ok, $"intensity={N(l.intensity)} color={l.color}");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static void TestProbesAndAo()
        {
            GameData.Load();
            var def = GameData.TrackById("quirino");
            var go = new GameObject("TB_lightverify");
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);

                var lpg = tb.Root.GetComponentInChildren<LightProbeGroup>(true);
                int probeCount = lpg != null ? lpg.probePositions.Length : 0;
                var rps = tb.Root.GetComponentsInChildren<ReflectionProbe>(true);
                bool rpOk = rps.Length == 3;
                foreach (var rp in rps)
                {
                    if (rp.refreshMode != ReflectionProbeRefreshMode.ViaScripting) rpOk = false;
                    if (rp.resolution != 128 && rp.resolution != 256) rpOk = false;
                    if (rp.farClipPlane < 180f) rpOk = false;
                    if (rp.mode != ReflectionProbeMode.Realtime) rpOk = false;
                }

                // FullMap has no single "Terrain" mesh; each preloaded cell is
                // one merged FmCell_{ci}_{cz}_L{lod} mesh whose vertex colours
                // carry the terrain/road/building palette and baked shade. The
                // range check proves the colour stream is present and varied
                // (dark shadow/vegetation -> bright asphalt/lines).
                float mn = float.MaxValue, mx = float.MinValue;
                int cellMeshes = 0, cellVerts = 0;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null || !mf.sharedMesh.name.StartsWith("FmCell_")) continue;
                    var cols = mf.sharedMesh.colors;
                    if (cols == null || cols.Length == 0) continue;
                    cellMeshes++;
                    cellVerts += cols.Length;
                    foreach (var c in cols)
                    {
                        mn = Mathf.Min(mn, Mathf.Min(c.r, Mathf.Min(c.g, c.b)));
                        mx = Mathf.Max(mx, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
                    }
                }
                bool probesOk = lpg != null && probeCount >= 100 && rpOk;
                Check("E1.probes", probesOk,
                    $"lightProbes={probeCount} reflection={rps.Length} rpSettingsOk={rpOk}");
                Check("E2.cell_vertex_colours", cellMeshes > 0 && mn < 0.4f && mx > 0.6f,
                    $"cellMeshes={cellMeshes} verts={cellVerts} colour min={N(mn)} max={N(mx)} (expect dark shade <0.4, bright road/building >0.6)");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static bool Close(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 1e-4f && Mathf.Abs(a.g - b.g) < 1e-4f && Mathf.Abs(a.b - b.b) < 1e-4f;

        static bool IsFinite(Color c) => float.IsFinite(c.r) && float.IsFinite(c.g) && float.IsFinite(c.b);
        static float Lum(Color c) => (c.r + c.g + c.b) / 3f;
        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"LIGHTVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"LIGHTVERIFY FAIL {name}: {detail}"); }
        }
    }
}
