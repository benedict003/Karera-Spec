using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Independent verification harness for the minimap upgrade in KareraUI.
    /// Read-only: it never modifies game code, scenes or assets.
    ///
    /// Expected public contract in KareraSpec.KareraUI:
    ///   public static Texture2D GenerateMinimapTexture(TrackProfile profile, int size)
    ///   public static Vector2 MapToViewport(Vector2 worldXZ, Vector2 playerXZ, float headingRad, float pxPerMetre)
    ///   public float MinimapVisibleSpanMeters { get; }
    ///   public float MinimapPxPerMetre { get; }
    ///   public void BuildMinimap(TrackProfile profile)
    ///
    /// MapToViewport convention verified here: worldXZ/playerXZ are (x,z) metres;
    /// heading 0 faces +Z and grows toward +X; the player maps to (0,0), forward
    /// maps to (0,+k) and right to (+k,0) with k = pxPerMetre.
    ///
    /// Run (Editor closed so only one Unity instance touches the project):
    ///   "C:\Program Files\Unity\Hub\Editor\6000.7.0f1\Editor\Unity.exe" -batchmode -projectPath "D:\Racing_Game" -executeMethod KareraSpec.Editor.MinimapVerify.RunAll -quit -logFile -
    ///
    /// Output:
    ///   MMVERIFY PASS &lt;name&gt;
    ///   MMVERIFY FAIL &lt;name&gt;: &lt;detail&gt;
    ///   MMVERIFY SUMMARY pass=&lt;n&gt; fail=&lt;n&gt;
    /// </summary>
    public static class MinimapVerify
    {
        const float Tolerance = 1e-3f;
        const int TextureSize = 1024;
        const float MaxTextureMs = 500f;
        const int MapCalls = 100000;
        const float MaxMapMs = 100f;
        const long MaxMapAllocBytes = 4096;
        const float MinRoadFraction = 0.002f;
        const float MaxRoadFraction = 0.30f;
        // "Road" = significantly brighter than the dark background: r+g+b > 1.2 (normalised).
        const int RoadSumThreshold = 306; // 1.2 * 255

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0;
            _fail = 0;
            Debug.Log("MMVERIFY START minimap verification");
            RunGuarded("A.mapping", TestMapping);
            RunGuarded("B.performance", TestPerformance);
            RunGuarded("C.textures", TestTextures);
            RunGuarded("D.visible_span", TestVisibleSpan);
            Debug.Log($"MMVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        // ---------------------------------------------------------------- A

        static void TestMapping()
        {
            var rng = new System.Random(20251213);
            float[] specialHeadings =
            {
                0f, Mathf.PI * 0.5f, -Mathf.PI * 0.5f, Mathf.PI, -Mathf.PI, Mathf.PI * 2f, Mathf.PI * 100f,
            };
            const int RandomCases = 10000;
            int cases = RandomCases + specialHeadings.Length;

            int playerBad = 0, isoBad = 0, forwardBad = 0, rightBad = 0, finiteBad = 0;
            float worstPlayer = 0f, worstIso = 0f, worstForward = 0f, worstRight = 0f;
            string firstPlayer = "", firstIso = "", firstForward = "", firstRight = "", firstFinite = "";

            for (int i = 0; i < cases; i++)
            {
                bool special = i < specialHeadings.Length;
                float heading;
                bool hugeHeading = false;
                if (special)
                {
                    heading = specialHeadings[i];
                }
                else
                {
                    heading = Range(rng, -4f * Mathf.PI, 4f * Mathf.PI);
                    if (i % 997 == 0)
                    {
                        heading = (i % 2 == 0 ? 1f : -1f) * 1e20f; // still finite, but huge
                        hugeHeading = true;
                    }
                }

                var player = new Vector2(Range(rng, -500f, 500f), Range(rng, -500f, 500f));
                float k = Range(rng, 0.05f, 4f);
                var a = new Vector2(Range(rng, -100f, 100f), Range(rng, -100f, 100f));
                var b = new Vector2(Range(rng, -100f, 100f), Range(rng, -100f, 100f));

                // 1. Player maps to the viewport centre.
                var atPlayer = KareraUI.MapToViewport(player, player, heading, k);
                if (!IsFinite(atPlayer))
                {
                    finiteBad++;
                    playerBad++;
                    if (firstFinite.Length == 0) firstFinite = $"zero delta, heading={N(heading)} -> {Vec(atPlayer)}";
                    if (firstPlayer.Length == 0) firstPlayer = $"non-finite for heading={N(heading)} k={N(k)}";
                }
                else
                {
                    float e = atPlayer.magnitude;
                    worstPlayer = Mathf.Max(worstPlayer, e);
                    if (e > Tolerance)
                    {
                        playerBad++;
                        if (firstPlayer.Length == 0) firstPlayer = Case("player->origin", heading, k, atPlayer, e);
                    }
                }

                // Huge headings are only checked for finiteness: sin/cos argument
                // reduction differs between float and double implementations.
                if (hugeHeading) continue;

                // 3. Forward (sin h, cos h) maps to (0, +k).
                var forwardWorld = player + new Vector2(Mathf.Sin(heading), Mathf.Cos(heading));
                var mForward = KareraUI.MapToViewport(forwardWorld, player, heading, k);
                if (!IsFinite(mForward))
                {
                    finiteBad++;
                    forwardBad++;
                    if (firstFinite.Length == 0) firstFinite = $"forward, heading={N(heading)} -> {Vec(mForward)}";
                }
                else
                {
                    float e = Vector2.Distance(mForward, new Vector2(0f, k));
                    worstForward = Mathf.Max(worstForward, e);
                    if (e > Tolerance)
                    {
                        forwardBad++;
                        if (firstForward.Length == 0) firstForward = Case("forward", heading, k, mForward, e);
                    }
                }

                // 4. Right (cos h, -sin h) maps to (+k, 0).
                var rightWorld = player + new Vector2(Mathf.Cos(heading), -Mathf.Sin(heading));
                var mRight = KareraUI.MapToViewport(rightWorld, player, heading, k);
                if (!IsFinite(mRight))
                {
                    finiteBad++;
                    rightBad++;
                    if (firstFinite.Length == 0) firstFinite = $"right, heading={N(heading)} -> {Vec(mRight)}";
                }
                else
                {
                    float e = Vector2.Distance(mRight, new Vector2(k, 0f));
                    worstRight = Mathf.Max(worstRight, e);
                    if (e > Tolerance)
                    {
                        rightBad++;
                        if (firstRight.Length == 0) firstRight = Case("right", heading, k, mRight, e);
                    }
                }

                // 2. Isometry: |M(a) - M(b)| == |a - b| * k.
                var ma = KareraUI.MapToViewport(a, player, heading, k);
                var mb = KareraUI.MapToViewport(b, player, heading, k);
                if (!IsFinite(ma) || !IsFinite(mb))
                {
                    finiteBad++;
                    isoBad++;
                    if (firstFinite.Length == 0) firstFinite = $"isometry, heading={N(heading)} -> {Vec(ma)} / {Vec(mb)}";
                }
                else
                {
                    float mapped = Vector2.Distance(ma, mb);
                    float expected = Vector2.Distance(a, b) * k;
                    float e = Mathf.Abs(mapped - expected);
                    worstIso = Mathf.Max(worstIso, e);
                    if (e > Tolerance)
                    {
                        isoBad++;
                        if (firstIso.Length == 0)
                            firstIso = $"heading={N(heading)} k={N(k)} |a-b|={N(Vector2.Distance(a, b))} mapped={N(mapped)} expected={N(expected)} err={N(e)}";
                    }
                }
            }

            Check("A1.player_to_origin", playerBad == 0,
                $"{playerBad}/{cases} cases exceeded {N(Tolerance)}; worst={N(worstPlayer)}; first={firstPlayer}");
            Check("A2.isometry", isoBad == 0,
                $"{isoBad}/{cases} cases exceeded {N(Tolerance)}; worst={N(worstIso)}; first={firstIso}");
            Check("A3.forward_maps_up", forwardBad == 0,
                $"{forwardBad}/{cases} cases exceeded {N(Tolerance)}; worst={N(worstForward)}; first={firstForward}");
            Check("A4.right_maps_right", rightBad == 0,
                $"{rightBad}/{cases} cases exceeded {N(Tolerance)}; worst={N(worstRight)}; first={firstRight}");
            Check("A5.finite", finiteBad == 0, $"{finiteBad} non-finite results; first={firstFinite}");
        }

        // ---------------------------------------------------------------- B

        static void TestPerformance()
        {
            var player = new Vector2(123.4f, -56.7f);
            var world = new Vector2(400f, 321f);
            const float heading = 1.234f;
            const float k = 2.5f;
            float sink = 0f;

            // Warm up JIT/static init before measuring.
            for (int i = 0; i < 1024; i++)
            {
                var v = KareraUI.MapToViewport(world, player, heading, k);
                sink += v.x + v.y;
            }

            var sw = new Stopwatch(); // allocated before the byte counter snapshot
            long before = GC.GetAllocatedBytesForCurrentThread();
            sw.Start();
            for (int i = 0; i < MapCalls; i++)
            {
                var v = KareraUI.MapToViewport(world, player, heading, k);
                sink += v.x + v.y;
            }
            sw.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            double ms = sw.Elapsed.TotalMilliseconds;

            bool ok = ms < MaxMapMs && allocated < MaxMapAllocBytes;
            Check("B.performance", ok,
                $"{MapCalls} calls took {N(ms)} ms (limit {N(MaxMapMs)}), allocated {allocated} bytes (limit {MaxMapAllocBytes}), sink={N(sink)}");
        }

        // ---------------------------------------------------------------- C

        static void TestTextures()
        {
            GameData.Load();
            var tracks = GameData.Tracks;
            if (tracks == null || tracks.Length == 0)
            {
                Check("C.tracks", false, "GameData.Tracks is empty");
                return;
            }

            foreach (var def in tracks)
            {
                string id = def != null && !string.IsNullOrEmpty(def.id) ? def.id : "<null>";
                string name = $"C.texture[{id}]";
                Texture2D first = null, second = null;
                try
                {
                    var profile = TrackProfile.Build(def);
                    var sw = Stopwatch.StartNew();
                    first = KareraUI.GenerateMinimapTexture(profile, TextureSize);
                    sw.Stop();
                    double ms = sw.Elapsed.TotalMilliseconds;

                    var problems = new List<string>();
                    if (first == null)
                    {
                        Check(name, false, "GenerateMinimapTexture returned null");
                        continue;
                    }

                    if (first.width != TextureSize || first.height != TextureSize)
                        problems.Add($"size {first.width}x{first.height} != {TextureSize}x{TextureSize}");
                    if (ms >= MaxTextureMs)
                        problems.Add($"generation took {N(ms)} ms (limit {N(MaxTextureMs)})");

                    Color32[] px = first.GetPixels32();
                    int road = 0;
                    var roadSamples = new List<int>();
                    for (int i = 0; i < px.Length; i++)
                    {
                        if (!IsRoad(px[i])) continue;
                        if (road % 37 == 0) roadSamples.Add(i); // every 37th road pixel
                        road++;
                    }
                    float fraction = road / (float)px.Length;
                    if (fraction < MinRoadFraction || fraction > MaxRoadFraction)
                        problems.Add($"road fraction {N(fraction, "0.0000")} outside [{N(MinRoadFraction, "0.000")}, {N(MaxRoadFraction, "0.00")}]");

                    // Determinism: identical pixels on a second call, sampled every 37th pixel.
                    second = KareraUI.GenerateMinimapTexture(profile, TextureSize);
                    if (second == null)
                    {
                        problems.Add("second call returned null");
                    }
                    else if (second.width != first.width || second.height != first.height)
                    {
                        problems.Add("second call size differs");
                    }
                    else
                    {
                        Color32[] px2 = second.GetPixels32();
                        if (px2.Length != px.Length)
                        {
                            problems.Add("second call pixel count differs");
                        }
                        else
                        {
                            int mismatches = 0;
                            for (int i = 0; i < px.Length; i += 37)
                                if (px[i].r != px2[i].r || px[i].g != px2[i].g || px[i].b != px2[i].b || px[i].a != px2[i].a)
                                    mismatches++;
                            if (mismatches > 0)
                                problems.Add($"determinism: {mismatches} sampled pixels differ");
                        }
                    }

                    // Decode road pixels back to world space and require the track bounding box.
                    if (roadSamples.Count == 0)
                    {
                        problems.Add("no road pixels found");
                    }
                    else
                    {
                        string bestMapping;
                        int bestOutside;
                        if (!TryContain(TextureSize, profile, roadSamples, out bestMapping, out bestOutside))
                            problems.Add(
                                $"{bestOutside}/{roadSamples.Count} sampled road pixels outside track bounds +-20 m under every mapping (best: {bestMapping})");
                    }

                    Check(name, problems.Count == 0,
                        string.Join("; ", problems) + $" [time={N(ms)} ms, road={N(fraction, "0.0000")}]");
                }
                catch (Exception e)
                {
                    Check(name, false, $"{e.GetType().Name}: {e.Message}");
                }
                finally
                {
                    if (first != null) Object.DestroyImmediate(first);
                    if (second != null && second != first) Object.DestroyImmediate(second);
                }
            }
        }

        /// <summary>
        /// Inverts plausible texture mappings (uniform or per-axis scale, centred,
        /// with or without a Y flip because Unity textures are bottom-left origin)
        /// and passes when every sampled road pixel lands inside the track bounding
        /// box expanded by 20 m for at least one mapping.
        /// </summary>
        static bool TryContain(int size, TrackProfile profile, List<int> roadSamples,
            out string bestMapping, out int bestOutside)
        {
            float minX = profile.MinX, maxX = profile.MaxX, minZ = profile.MinZ, maxZ = profile.MaxZ;
            float midX = (minX + maxX) * 0.5f, midZ = (minZ + maxZ) * 0.5f;
            float center = (size - 1) * 0.5f;
            float[] margins = { 12f, 0f };

            bestMapping = "none";
            bestOutside = int.MaxValue;

            for (int mode = 0; mode < 2; mode++) // 0 = uniform, 1 = per-axis
            {
                for (int m = 0; m < margins.Length; m++)
                {
                    float margin = margins[m];
                    float rangeX = Mathf.Max(maxX - minX + 2f * margin, 0.01f);
                    float rangeZ = Mathf.Max(maxZ - minZ + 2f * margin, 0.01f);
                    float scaleUniform = (size - 1) / Mathf.Max(rangeX, rangeZ);
                    float scaleX = (size - 1) / rangeX;
                    float scaleZ = (size - 1) / rangeZ;

                    for (int flip = 0; flip < 2; flip++)
                    {
                        int outside = 0;
                        foreach (int idx in roadSamples)
                        {
                            int x = idx % size;
                            int y = idx / size;
                            float dx = x - center;
                            float dy = flip == 0 ? y - center : center - y;
                            float wx = mode == 0 ? dx / scaleUniform + midX : dx / scaleX + midX;
                            float wz = mode == 0 ? dy / scaleUniform + midZ : dy / scaleZ + midZ;
                            if (wx < minX - 20f || wx > maxX + 20f || wz < minZ - 20f || wz > maxZ + 20f)
                                outside++;
                        }

                        if (outside < bestOutside)
                        {
                            bestOutside = outside;
                            bestMapping =
                                $"{(mode == 0 ? "uniform" : "per-axis")} margin={N(margin)} yFlip={(flip == 0 ? "no" : "yes")}";
                        }
                        if (outside == 0) return true;
                    }
                }
            }

            return false;
        }

        // ---------------------------------------------------------------- D

        static void TestVisibleSpan()
        {
            GameObject probe = null;
            bool hadEventSystem = Object.FindFirstObjectByType<EventSystem>() != null;
            try
            {
                probe = new GameObject("MinimapVerifyProbe");
                var ui = probe.AddComponent<KareraUI>();
                float span = ui.MinimapVisibleSpanMeters;
                bool ok = float.IsFinite(span) && span >= 150f && span <= 900f;
                Check("D.visible_span", ok, $"MinimapVisibleSpanMeters={N(span)} (expected [150, 900])");
                // Slant view: car biased below centre + heading-axis squash must
                // put substantially more road ahead than behind.
                float ahead = ui.MinimapLookaheadMeters, behind = ui.MinimapBehindMeters;
                bool okE = float.IsFinite(ahead) && float.IsFinite(behind)
                    && ahead >= 350f && behind > 50f && ahead > behind * 1.5f
                    && ui.MinimapForwardBiasPx > 0f
                    && ui.MinimapSlantSquash > 0.6f && ui.MinimapSlantSquash <= 1f;
                Check("E.lookahead", okE,
                    $"ahead={N(ahead)} behind={N(behind)} biasPx={N(ui.MinimapForwardBiasPx)} squash={N(ui.MinimapSlantSquash)}");
            }
            catch (Exception e)
            {
                Check("D.visible_span", false, $"{e.GetType().Name}: {e.Message}");
            }
            finally
            {
                if (probe != null) Object.DestroyImmediate(probe);
                if (!hadEventSystem)
                {
                    var es = Object.FindFirstObjectByType<EventSystem>();
                    if (es != null) Object.DestroyImmediate(es.gameObject);
                }
            }
        }

        // ---------------------------------------------------------------- helpers

        static void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                _pass++;
                Debug.Log($"MMVERIFY PASS {name}");
            }
            else
            {
                _fail++;
                Debug.Log($"MMVERIFY FAIL {name}: {detail}");
            }
        }

        static bool IsRoad(Color32 c) => c.r + c.g + c.b > RoadSumThreshold;

        static bool IsFinite(Vector2 v) => float.IsFinite(v.x) && float.IsFinite(v.y);

        static float Range(System.Random rng, float min, float max) => min + (float)rng.NextDouble() * (max - min);

        static string Case(string what, float heading, float k, Vector2 mapped, float error) =>
            $"{what}: heading={N(heading)} k={N(k)} -> {Vec(mapped)} err={N(error)}";

        static string Vec(Vector2 v) => $"({N(v.x)}, {N(v.y)})";

        static string N(double v, string format = "0.###") => v.ToString(format, Inv);
    }
}
