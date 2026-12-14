using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Terrain-topology inspection harness (Malico). Builds the track in edit
    /// mode and dumps a hill-shaded top-down heightmap plus lateral
    /// cross-sections so the mountain field can be reviewed as data/images
    /// instead of guessed. Output: Logs/topology-&lt;track&gt;.png and
    /// Logs/topology-&lt;track&gt;-sections.txt, plus TOPOLOGY stats lines.
    /// </summary>
    public static class TopologyVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void RunMalico() => Run("malico");

        public static void RunAll()
        {
            Run("malico");
            Run("quirino");
        }

        static void Run(string id)
        {
            GameData.Load();
            var def = GameData.TrackById(id);
            if (def == null) { Debug.LogError($"TOPOLOGY unknown track {id}"); return; }
            var go = new GameObject("TB_topology_" + id);
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var profile = tb.Profile;

                // The far-ground grid extent is Profile bounds + the 550 m
                // margin used by BuildBaseGroundGrid.
                const float margin = 550f;
                float x0 = profile.MinX - margin, z0 = profile.MinZ - margin;
                float x1 = profile.MaxX + margin, z1 = profile.MaxZ + margin;
                const float cell = 3f; // metres per pixel
                int nx = Mathf.CeilToInt((x1 - x0) / cell) + 1;
                int nz = Mathf.CeilToInt((z1 - z0) / cell) + 1;

                var tex = new Texture2D(nx, nz, TextureFormat.RGBA32, false);
                var px = new Color32[nx * nz];
                float hMin = float.MaxValue, hMax = float.MinValue;
                var h = new float[nx * nz];
                for (int z = 0; z < nz; z++)
                {
                    for (int x = 0; x < nx; x++)
                    {
                        float hh = tb.BaseGroundY(new Vector3(x0 + x * cell, 0f, z0 + z * cell));
                        h[z * nx + x] = hh;
                        hMin = Mathf.Min(hMin, hh); hMax = Mathf.Max(hMax, hh);
                    }
                }
                // Hillshade (NW light) + hypsometric tint (green low -> brown ->
                // grey/white high), road drawn white from the profile.
                Color low = new Color(0.22f, 0.42f, 0.18f);
                Color mid = new Color(0.55f, 0.52f, 0.33f);
                Color high = new Color(0.72f, 0.70f, 0.66f);
                for (int z = 0; z < nz; z++)
                {
                    for (int x = 0; x < nx; x++)
                    {
                        int i = z * nx + x;
                        float hl = h[z * nx + Mathf.Max(x - 1, 0)], hr = h[z * nx + Mathf.Min(x + 1, nx - 1)];
                        float hd = h[Mathf.Max(z - 1, 0) * nx + x], hu = h[Mathf.Min(z + 1, nz - 1) * nx + x];
                        // Hillshade: light from the north-west, height in metres.
                        Vector3 n = new Vector3((hl - hr) / (2f * cell), 1f, (hd - hu) / (2f * cell)).normalized;
                        Vector3 L = new Vector3(-0.5f, 0.75f, -0.5f).normalized;
                        float shade = Mathf.Clamp01(0.55f + Vector3.Dot(n, L) * 0.65f);
                        float t = Mathf.InverseLerp(hMin, hMax, h[i]);
                        Color c = t < 0.5f ? Color.Lerp(low, mid, t * 2f) : Color.Lerp(mid, high, (t - 0.5f) * 2f);
                        c *= shade;
                        px[i] = c;
                    }
                }
                // Road ribbon (width = halfWidth) as white pixels.
                for (float s = 0f; s < profile.Length; s += 0.5f)
                {
                    var f = profile.FrameAt(s);
                    int cx = Mathf.RoundToInt((f.Position.x - x0) / cell);
                    int cz = Mathf.RoundToInt((f.Position.z - z0) / cell);
                    int r = Mathf.Max(1, Mathf.RoundToInt(f.HalfWidth / cell));
                    for (int dz = -r; dz <= r; dz++)
                        for (int dx = -r; dx <= r; dx++)
                        {
                            int xx = cx + dx, zz = cz + dz;
                            if (xx < 0 || zz < 0 || xx >= nx || zz >= nz) continue;
                            if (dx * dx + dz * dz > r * r) continue;
                            px[zz * nx + xx] = new Color(0.95f, 0.95f, 0.95f);
                        }
                }
                tex.SetPixels32(px);
                tex.Apply();
                string root = Directory.GetCurrentDirectory();
                File.WriteAllBytes(Path.Combine(root, $"Logs/topology-{id}.png"), tex.EncodeToPNG());
                Object.DestroyImmediate(tex);

                // Lateral cross-sections every 150 m: road vs terrain ribbon vs
                // far ground. Shows bench width, wall steepness, cut/fill.
                var sb = new StringBuilder();
                sb.AppendLine($"# {id} sections (s, offset, terrainY, groundY, roadY, halfWidth)");
                for (float s = 0f; s < profile.Length; s += 150f)
                {
                    var f = profile.FrameAt(s);
                    sb.AppendLine($"## s={s.ToString("0", Inv)} roadY={f.Position.y.ToString("0.00", Inv)} hw={f.HalfWidth.ToString("0.00", Inv)} curv={f.Curvature.ToString("0.0000", Inv)}");
                    for (float off = -100f; off <= 100f; off += 2f)
                    {
                        float ty = tb.TerrainHeightAt(f, off, s);
                        Vector3 w = f.Position + f.Right * off;
                        float gy = tb.BaseGroundY(w);
                        sb.AppendLine($"{(int)Mathf.Round(s)} {off.ToString("0", Inv)} {ty.ToString("0.00", Inv)} {gy.ToString("0.00", Inv)} {f.Position.y.ToString("0.00", Inv)}");
                    }
                }
                File.WriteAllText(Path.Combine(root, $"Logs/topology-{id}-sections.txt"), sb.ToString());

                // Bench flatness: how much of the 30..120 m band stays within
                // 2 m of the road height (wide bench = flat shelf beside road).
                int flatN = 0, bandN = 0, wallN = 0;
                for (float s = 0f; s < profile.Length; s += 10f)
                {
                    var f = profile.FrameAt(s);
                    for (float off = 30f; off <= 120f; off += 5f)
                    {
                        foreach (float sg in new[] { -1f, 1f })
                        {
                            float gy = tb.BaseGroundY(f.Position + f.Right * (sg * off));
                            bandN++;
                            if (Mathf.Abs(gy - f.Position.y) < 2f) flatN++;
                            // A "wall" is ground 8 m+ above the road within 60 m.
                            if (off <= 60f && gy - f.Position.y > 8f) wallN++;
                        }
                    }
                }
                Debug.Log($"TOPOLOGY {id}: height range {hMin.ToString("0.0", Inv)}..{hMax.ToString("0.0", Inv)} m, road {profile.MinY.ToString("0.0", Inv)}..{profile.MaxY.ToString("0.0", Inv)} m, benchFlat30_120={100f * flatN / Mathf.Max(bandN, 1):0.0}%, wallFrac60={100f * wallN / Mathf.Max(bandN, 1):0.0}%");

                // ASCII topology map (every 60 m): hypsometric ramp + road.
                // Also 64 m block flat-spot detection away from the road.
                var ascii = new StringBuilder();
                float step = 60f;
                int an = 0, flatBlocks = 0;
                var flatList = new StringBuilder();
                for (float az = z0 + 60f; az < z1; az += step)
                {
                    for (float ax = x0 + 60f; ax < x1; ax += step)
                    {
                        float hh = tb.BaseGroundY(new Vector3(ax, 0f, az));
                        float t = Mathf.InverseLerp(hMin, hMax, hh);
                        char ch = t < 0.12f ? '.' : t < 0.25f ? ':' : t < 0.4f ? '-' : t < 0.55f ? '=' : t < 0.7f ? '+' : t < 0.82f ? '*' : t < 0.92f ? '#' : '@';
                        // road marker
                        float bd = float.MaxValue;
                        for (float qs = 0f; qs < profile.Length; qs += 12f)
                        {
                            var qp = profile.FrameAt(qs).Position;
                            float dx = ax - qp.x, dz = az - qp.z;
                            bd = Mathf.Min(bd, dx * dx + dz * dz);
                        }
                        if (bd < 18f * 18f) ch = 'R';
                        ascii.Append(ch);
                        // Flat-spot block: 64 m around the sample, far from road.
                        if (Mathf.Sqrt(bd) > 60f)
                        {
                            float mn = float.MaxValue, mx = float.MinValue;
                            for (int kz = -1; kz <= 1; kz++)
                                for (int kx = -1; kx <= 1; kx++)
                                {
                                    float s2 = tb.BaseGroundY(new Vector3(ax + kx * 32f, 0f, az + kz * 32f));
                                    mn = Mathf.Min(mn, s2); mx = Mathf.Max(mx, s2);
                                }
                            if (mx - mn < 4f)
                            {
                                flatBlocks++;
                                if (flatList.Length < 900)
                                    flatList.Append($"({ax:0},{az:0},y{hh:0}) ");
                            }
                        }
                        an++;
                    }
                    ascii.AppendLine();
                }
                Debug.Log($"TOPOLOGY {id} ASCII map ({an} samples, '.' low .. '@' high, R road):\n{ascii}");
                Debug.Log($"TOPOLOGY {id}: flat64mBlocksFarFromRoad={flatBlocks} {flatList}");

                // Road-vs-DEM alignment table: roadY, raw DEM at the centreline,
                // natural ground 25 m left/right. Shows where the road floats
                // above the real slope or where the mountain side switches.
                var align = new StringBuilder("s roadY demY nat-25 nat+25 crossSlope\n");
                int above = 0, below = 0, rows = 0;
                for (float s = 0f; s < profile.Length; s += 100f)
                {
                    var f = profile.FrameAt(s);
                    float demY = tb.DebugDemY(f.Position);
                    float nl = tb.DebugNaturalY(f.Position - f.Right * 25f);
                    float nr = tb.DebugNaturalY(f.Position + f.Right * 25f);
                    if (!float.IsNaN(demY))
                    {
                        if (demY > f.Position.y + 2f) above++;
                        else if (demY < f.Position.y - 2f) below++;
                    }
                    rows++;
                    align.AppendLine($"{s:0} {f.Position.y:0.0} {(float.IsNaN(demY) ? "-" : demY.ToString("0.0", Inv))} {nl:0.0} {nr:0.0} {nr - nl:0.0}");
                }
                Debug.Log($"TOPOLOGY {id}: DEM-vs-road samples above(+2m)={above} below(-2m)={below} of {rows}\n{align}");
                Debug.Log($"TOPOLOGY {id}: wrote Logs/topology-{id}.png ({nx}x{nz} @ {cell}m) and sections");
            }
            catch (Exception e)
            {
                Debug.LogError($"TOPOLOGY {id} failed: {e}");
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
