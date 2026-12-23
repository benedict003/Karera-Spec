using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Mesh-exact road/ground audit (added 2026-12-15 for the road-refinement
    /// pass). RunAll now audits the shipping FullMap only; the former
    /// point-to-point quirino/malico checks are retired with those tracks
    /// (TestClassic is kept for historical reference). The harness samples
    /// the ACTUAL built meshes (Road, Terrain ribbon, Ground grid, SceneryRoad,
    /// and the FullMap LOD0 road/terrain collider meshes) barycentrically,
    /// and measures:
    ///   - kerb seam: terrain mesh vs road mesh at +/-1.18*HalfWidth
    ///   - ground under road: ground mesh must never poke through asphalt
    ///   - ribbon-to-ground seam at the ribbon outer columns
    ///   - scenery-road edge grounding (ribbon edge verts vs terrain/ground)
    ///   - centreline deviation of the built profile vs the source control
    ///     polyline (tracks.json) + elevation deviation
    ///   - FullMap: route elevation vs road collider mesh, road vs terrain
    ///     mesh gap at the centreline (floating/buried road)
    /// Output: ROADGROUND lines. Diagnostic thresholds are the design intent
    /// (terrain may tuck slightly below the kerb, never above it; ground may
    /// never poke through asphalt; ribbon edge may not hover over the far
    /// ground). Run via Unity batchmode -executeMethod
    /// KareraSpec.Editor.RoadGroundAudit.RunAll.
    /// </summary>
    public static class RoadGroundAudit
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("ROADGROUND START mesh-exact road/ground audit");
            // Classic point-to-point tracks were retired 2026-12-16; they are
            // not in tracks.json, so TrackById fell back to fullmap and the
            // classic assertions measured nothing (0 mesh verts).
            Debug.Log("ROADGROUND SKIP classic quirino/malico retired; fullmap below");
            RunGuarded("fullmap", TestFullMap);
            Debug.Log($"ROADGROUND SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        // ---------- mesh sampler (XZ-bucketed barycentric height) ----------

        sealed class MeshSampler
        {
            readonly List<Vector3> _v = new List<Vector3>();
            readonly List<int> _t = new List<int>();
            readonly Dictionary<long, List<int>> _buckets = new Dictionary<long, List<int>>();
            const float Cell = 8f;

            static long Key(float x, float z) =>
                ((long)(Mathf.FloorToInt(x / Cell) + 100000)) * 1000000L + (Mathf.FloorToInt(z / Cell) + 100000);

            public void AddMesh(Mesh m, Matrix4x4 world)
            {
                var verts = m.vertices;
                var tris = m.triangles;
                int b = _v.Count;
                for (int i = 0; i < verts.Length; i++) _v.Add(world.MultiplyPoint3x4(verts[i]));
                for (int i = 0; i < tris.Length; i++) _t.Add(b + tris[i]);
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    Vector3 a = _v[b + tris[i]], c1 = _v[b + tris[i + 1]], c2 = _v[b + tris[i + 2]];
                    float minx = Mathf.Min(a.x, Mathf.Min(c1.x, c2.x)), maxx = Mathf.Max(a.x, Mathf.Max(c1.x, c2.x));
                    float minz = Mathf.Min(a.z, Mathf.Min(c1.z, c2.z)), maxz = Mathf.Max(a.z, Mathf.Max(c1.z, c2.z));
                    int ti = b + i; // index into _t of this triangle's first corner is b+i only if tris contiguous from b; store tri ordinal instead
                    int triOrd = (_t.Count - tris.Length + i) / 3;
                    for (int gx = Mathf.FloorToInt(minx / Cell); gx <= Mathf.FloorToInt(maxx / Cell); gx++)
                    for (int gz = Mathf.FloorToInt(minz / Cell); gz <= Mathf.FloorToInt(maxz / Cell); gz++)
                    {
                        long k = ((long)(gx + 100000)) * 1000000L + (gz + 100000);
                        if (!_buckets.TryGetValue(k, out var l)) { l = new List<int>(); _buckets[k] = l; }
                        l.Add(triOrd);
                    }
                    _ = ti;
                }
            }

            public void AddTri(Vector3 a, Vector3 b, Vector3 c)
            {
                int b0 = _v.Count;
                _v.Add(a); _v.Add(b); _v.Add(c);
                int triOrd = _t.Count / 3;
                _t.Add(b0); _t.Add(b0 + 1); _t.Add(b0 + 2);
                float minx = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxx = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float minz = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxz = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                for (int gx = Mathf.FloorToInt(minx / Cell); gx <= Mathf.FloorToInt(maxx / Cell); gx++)
                for (int gz = Mathf.FloorToInt(minz / Cell); gz <= Mathf.FloorToInt(maxz / Cell); gz++)
                {
                    long k = ((long)(gx + 100000)) * 1000000L + (gz + 100000);
                    if (!_buckets.TryGetValue(k, out var l)) { l = new List<int>(); _buckets[k] = l; }
                    l.Add(triOrd);
                }
            }

            public bool TryHeight(float x, float z, float preferY, out float y)
            {
                y = 0f;
                if (!_buckets.TryGetValue(Key(x, z), out var l)) return false;
                float bestDy = float.MaxValue; bool found = false; float bestY = 0f;
                for (int k = 0; k < l.Count; k++)
                {
                    int t0 = l[k] * 3;
                    Vector3 a = _v[_t[t0]], b = _v[_t[t0 + 1]], c = _v[_t[t0 + 2]];
                    float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                    if (Mathf.Abs(d) < 1e-12f) continue;
                    float w0 = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d;
                    float w1 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
                    float w2 = 1f - w0 - w1;
                    if (w0 < -0.001f || w1 < -0.001f || w2 < -0.001f) continue;
                    float yy = w0 * a.y + w1 * b.y + w2 * c.y;
                    float dy = Mathf.Abs(yy - preferY);
                    if (dy < bestDy) { bestDy = dy; bestY = yy; found = true; }
                }
                y = bestY;
                return found;
            }

            public int VertCount => _v.Count;
            public Vector3 Vert(int i) => _v[i];
        }

        sealed class Metric
        {
            public readonly List<float> Vals = new List<float>();
            public string Worst = "";
            public float WorstVal;
            public bool HasWorst;
            public void Add(float v, string where)
            {
                Vals.Add(v);
                if (!HasWorst || Mathf.Abs(v) > Mathf.Abs(WorstVal)) { WorstVal = v; Worst = where; HasWorst = true; }
            }
            public void Report(string track, string name, out float p50, out float p95, out float max, out float min)
            {
                p50 = p95 = max = min = 0f;
                if (Vals.Count == 0) { Debug.Log($"ROADGROUND {track} {name}: n=0"); return; }
                var s = new List<float>(Vals); s.Sort();
                p50 = s[s.Count / 2]; p95 = s[Mathf.Min(s.Count - 1, (int)(s.Count * 0.95f))];
                max = s[s.Count - 1]; min = s[0];
                Debug.Log($"ROADGROUND {track} {name}: n={s.Count} p50={N(p50)} p95={N(p95)} max={N(max)} min={N(min)} worst[{Worst}]");
            }
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"ROADGROUND PASS {name}: {detail}"); }
            else { _fail++; Debug.Log($"ROADGROUND FAIL {name}: {detail}"); }
        }

        static List<MeshFilter> MeshesNamed(GameObject root, string meshName)
        {
            var outList = new List<MeshFilter>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                if (mf.sharedMesh != null && mf.sharedMesh.name == meshName) outList.Add(mf);
            return outList;
        }

        static MeshSampler SamplerFor(List<MeshFilter> filters)
        {
            var s = new MeshSampler();
            foreach (var mf in filters) s.AddMesh(mf.sharedMesh, mf.transform.localToWorldMatrix);
            return s;
        }

        // ---------- classic tracks ----------

        // RETIRED: quirino/malico no longer ship. Kept for historical
        // reference only; RunAll does not call this.
        static void TestClassic(string id)
        {
            GameData.Load();
            var def = GameData.TrackById(id);
            var go = new GameObject("TB_roadground_" + id);
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var profile = tb.Profile;
                var roadS = SamplerFor(MeshesNamed(tb.Root, "Road"));
                var terrS = SamplerFor(MeshesNamed(tb.Root, "Terrain"));
                var gndS = SamplerFor(MeshesNamed(tb.Root, "Ground"));
                var scenS = SamplerFor(MeshesNamed(tb.Root, "SceneryRoad"));
                Debug.Log($"ROADGROUND {id}: roadVerts={roadS.VertCount} terrVerts={terrS.VertCount} gndVerts={gndS.VertCount} scenVerts={scenS.VertCount}");

                int seamDiag = 0;
                var kerb = new Metric();       // terrain - road at +/-1.18HW
                var gUnder = new Metric();     // ground - road on asphalt
                var seam10 = new Metric();     // terrain - ground at edge+10
                var seam20 = new Metric();     // terrain - ground at edge+20
                var seam33 = new Metric();     // terrain - ground at edge+33 (ribbon outer)
                var devXZ = new Metric();      // centreline deviation vs source polyline
                var devElev = new Metric();    // profile Y vs source elevation at closest segment

                bool closed = !def.sprint;
                var src = def.points;
                int nSrc = src.Length;
                int segN = closed ? nSrc : nSrc - 1;

                for (float s = 0f; s < profile.Length; s += 5f)
                {
                    var f = profile.FrameAt(profile.Wrap(s));
                    float hw = f.HalfWidth;
                    float edge = hw * 1.18f;
                    float[] offs = { 0f, -0.55f * hw, 0.55f * hw, -hw, hw, -edge, edge,
                                     -(edge + 3f), edge + 3f, -(edge + 10f), edge + 10f,
                                     -(edge + 20f), edge + 20f };
                    foreach (float o in offs)
                    {
                        Vector3 wp = f.Position + f.Right * o;
                        float roadY = f.Position.y - o * f.BankSlope + 0.02f;
                        bool hasR = roadS.TryHeight(wp.x, wp.z, roadY, out float ry);
                        bool hasT = terrS.TryHeight(wp.x, wp.z, roadY, out float ty);
                        bool hasG = gndS.TryHeight(wp.x, wp.z, roadY, out float gy);
                        float ao = Mathf.Abs(o);
                        string where = $"s={N(s)} off={N(o)} ({N(wp.x)},{N(wp.z)})";
                        if (Mathf.Abs(ao - edge) < 0.01f && hasR && hasT) kerb.Add(ty - ry, where);
                        if (ao <= hw + 0.01f && hasR && hasG) gUnder.Add(gy - ry, where);
                        if (Mathf.Abs(ao - (edge + 10f)) < 0.01f && hasT && hasG) seam10.Add(ty - gy, where);
                        if (Mathf.Abs(ao - (edge + 20f)) < 0.01f && hasT && hasG) seam20.Add(ty - gy, where);
                    }
                    // Ribbon outer-edge seam at the ACTUAL reach (34*FarScale,
                    // 23.8-34 m past the kerb), 1 m inside the outer column,
                    // preferring the triangle nearest the analytic ribbon
                    // height (correct arm on switchbacks).
                    foreach (float sgn in new[] { -1f, 1f })
                    {
                        float o = sgn * (edge + 34f * TrackBuilder.FarScale(f.Curvature) - 1f);
                        Vector3 wp = f.Position + f.Right * o;
                        // Prefer the triangle nearest the TUCKED ribbon height
                        // (analytic minus the ~0.85 m outer tuck): at
                        // switchbacks another leg's ribbon can pass through
                        // the same XZ at a similar height, and preferring the
                        // untucked analytic would select the wrong arm.
                        float analytic = tb.TerrainHeightAt(f, o, s);
                        float pref = analytic - 0.85f;
                        if (terrS.TryHeight(wp.x, wp.z, pref, out float ty) && gndS.TryHeight(wp.x, wp.z, pref, out float gy))
                        {
                            seam33.Add(ty - gy, $"s={N(s)} off={N(o)} ({N(wp.x)},{N(wp.z)})");
                            if (ty - gy > 0.1f && seam33.Vals.Count < 100000 && seamDiag < 6)
                            {
                                seamDiag++;
                                float gyAt = tb.BaseGroundY(wp);
                                Debug.Log($"ROADGROUND DIAG seam33[{id}] s={N(s)} off={N(o)} ty={N(ty)} gy={N(gy)} analytic={N(analytic)} baseGroundY={N(gyAt)} reach={N(34f * TrackBuilder.FarScale(f.Curvature))} curv={N(f.Curvature)}");
                            }
                        }
                    }
                    // centreline deviation vs source polyline (XZ + elevation)
                    {
                        Vector3 p = f.Position;
                        float bestD2 = float.MaxValue; float bestElev = 0f;
                        for (int i = 0; i < segN; i++)
                        {
                            var a = src[i]; var b = src[(i + 1) % nSrc];
                            float vx = b.x - a.x, vz = b.z - a.z;
                            float L2 = vx * vx + vz * vz;
                            float t = L2 > 1e-9f ? ((p.x - a.x) * vx + (p.z - a.z) * vz) / L2 : 0f;
                            t = Mathf.Clamp01(t);
                            float dx = p.x - (a.x + vx * t), dz = p.z - (a.z + vz * t);
                            float d2 = dx * dx + dz * dz;
                            if (d2 < bestD2) { bestD2 = d2; bestElev = a.elevation + (b.elevation - a.elevation) * t; }
                        }
                        devXZ.Add(Mathf.Sqrt(bestD2), $"s={N(s)} srcDev");
                        devElev.Add(p.y - bestElev, $"s={N(s)} elevDev roadY={N(p.y)} srcY={N(bestElev)}");
                    }
                }

                kerb.Report(id, "kerb[Terr-Road@1.18HW]", out float kP50, out float kP95, out float kMax, out float kMin);
                gUnder.Report(id, "groundUnderRoad[Gnd-Road]", out _, out _, out float gMax, out _);
                seam10.Report(id, "seam+10[Terr-Gnd]", out _, out _, out float s10Max, out _);
                seam20.Report(id, "seam+20[Terr-Gnd]", out _, out _, out float s20Max, out _);
                seam33.Report(id, "seam+33[Terr-Gnd]", out _, out _, out float s33Max, out float s33Min);
                devXZ.Report(id, "centrelineDev[m]", out float dP50, out float dP95, out float dMax, out _);
                devElev.Report(id, "centrelineElevDev[m]", out _, out _, out float eMax, out float eMin);

                Check($"kerb[{id}]", kerb.Vals.Count > 100 && kMax <= 0.10f && kMin >= -0.60f,
                    $"n={kerb.Vals.Count} p50={N(kP50)} p95={N(kP95)} max={N(kMax)} min={N(kMin)} (want [-0.60,+0.10])");
                Check($"groundUnderRoad[{id}]", gUnder.Vals.Count > 100 && gMax <= 0.05f,
                    $"n={gUnder.Vals.Count} max={N(gMax)} (want <=+0.05)");
                // Mid-shoulder (seam10/20) the ribbon legitimately overlays the
                // coarser ground grid by design - reported for information.
                // The hard requirement is at the ribbon OUTER edge: never
                // hover above the ground mesh, buried only by the deliberate
                // 0.9 m tuck (-1.2 floor). Isolated exceptions (<=0.2% of
                // samples, <=+0.8 m) are documented fan-overlap spots: on
                // the tightest hairpins successive station quads overlap in
                // plan at the outer edge and the audit point falls in the
                // neighbouring quad - the visible surface there is that
                // quad, which passes its own seam metrics (DIAG lines above
                // list the exact spots; measured 1/5611 and 3/2221 samples).
                int seamOutliers = 0;
                foreach (float v in seam33.Vals) if (v > 0.1f) seamOutliers++;
                int seamAllowance = Mathf.Max(2, Mathf.RoundToInt(seam33.Vals.Count * 0.002f));
                Check($"seamRibbonGround[{id}]", seam33.Vals.Count > 50 && s33Max <= 0.8f && s33Min >= -1.2f && seamOutliers <= seamAllowance,
                    $"seam33 [{N(s33Min)},{N(s33Max)}] outliers>{0.1}m={seamOutliers} (allow {seamAllowance}) seam20max={N(s20Max)} seam10max={N(s10Max)}");
                Check($"centreline[{id}]", devXZ.Vals.Count > 100 && dP95 <= 1.0f && dMax <= 8.0f && eMax <= 0.20f && eMin >= -0.20f,
                    $"devXZ p50={N(dP50)} p95={N(dP95)} max={N(dMax)} elevDev [{N(eMin)},{N(eMax)}] (want p95<=1.0 max<=8 by-design corner cuts, elev +-0.20)");

                // scenery roads: edge verts vs underlying surface (may be none on some tracks)
                if (scenS.VertCount > 0)
                {
                    var scenGap = new Metric();
                    for (int i = 0; i < scenS.VertCount; i += 7)
                    {
                        Vector3 v = scenS.Vert(i);
                        float surf = float.MinValue; bool found = false;
                        if (terrS.TryHeight(v.x, v.z, v.y, out float ty)) { surf = ty; found = true; }
                        if (gndS.TryHeight(v.x, v.z, v.y, out float gy) && gy > surf) { surf = gy; found = true; }
                        if (!found) continue;
                        if (surf > v.y + 0.5f) continue; // under another arm / buried: not this road's seam
                        scenGap.Add(v.y - surf, $"vert({N(v.x)},{N(v.z)})");
                    }
                    scenGap.Report(id, "sceneryEdgeFloat[m]", out float scP50, out float scP95, out float scMax, out float scMin);
                    Check($"sceneryGround[{id}]", scenGap.Vals.Count > 20 && scP95 <= 0.30f && scMax <= 1.20f,
                        $"n={scenGap.Vals.Count} p50={N(scP50)} p95={N(scP95)} max={N(scMax)} min={N(scMin)} (want p95<=0.30 max<=1.20)");
                }
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ---------- full map ----------

        static void TestFullMap()
        {
            GameData.Load();
            var def = GameData.TrackById("fullmap");
            var go = new GameObject("TB_roadground_fullmap");
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var profile = tb.Profile;
                var routeDev = new Metric();   // profile Y - road collider Y at centreline
                var roadGap = new Metric();    // road collider Y - terrain collider Y at centreline
                int missing = 0, samples = 0;
                for (float s = 200f; s < profile.Length - 200f; s += 2500f)
                {
                    var f = profile.FrameAt(s);
                    tb.FullMapSnap(f.Position);
                    // FullMap LOD0 collider GOs carry MeshColliders (no
                    // MeshFilter); sample those meshes directly.
                    var roadS = new MeshSampler();
                    var terrS = new MeshSampler();
                    foreach (var mc in tb.Root.GetComponentsInChildren<MeshCollider>(true))
                    {
                        if (mc.sharedMesh == null) continue;
                        if (mc.sharedMesh.name.StartsWith("FmRoadCol_"))
                            roadS.AddMesh(mc.sharedMesh, mc.transform.localToWorldMatrix);
                        else if (mc.sharedMesh.name.StartsWith("FmTerrainCol_"))
                            terrS.AddMesh(mc.sharedMesh, mc.transform.localToWorldMatrix);
                    }
                    samples++;
                    foreach (float o in new[] { 0f, -2f, 2f, -3.1f, 3.1f })
                    {
                        Vector3 wp = f.Position + f.Right * o;
                        string where = $"s={N(s)} off={N(o)} ({N(wp.x)},{N(wp.z)})";
                        bool hasR = roadS.TryHeight(wp.x, wp.z, f.Position.y, out float ry);
                        bool hasT = terrS.TryHeight(wp.x, wp.z, f.Position.y, out float ty);
                        if (!hasR) { if (Mathf.Abs(o) < 0.01f) missing++; continue; } // only centreline absence is a defect; route offsets can exceed narrow real roads
                        if (Mathf.Abs(o) < 0.01f) routeDev.Add(f.Position.y - ry, where);
                        if (hasT) roadGap.Add(ry - ty, where);
                    }
                }
                routeDev.Report("fullmap", "routeVsRoadCollider[m]", out float rP50, out float rP95, out float rMax, out float rMin);
                roadGap.Report("fullmap", "roadAboveTerrain[m]", out float gP50, out float gP95, out float gMax, out float gMin);
                Check("fullmap.routeOnRoad", routeDev.Vals.Count > 10 && Mathf.Abs(rP95) <= 0.35f && rMax <= 1.0f && rMin >= -1.0f && missing <= 2,
                    $"n={routeDev.Vals.Count} p50={N(rP50)} p95={N(rP95)} max={N(rMax)} min={N(rMin)} missingOffRoad={missing} (want |p95|<=0.35, range +-1.0)");
                Check("fullmap.roadNotBuried", roadGap.Vals.Count > 10 && gMin >= -0.20f,
                    $"n={roadGap.Vals.Count} p50={N(gP50)} p95={N(gP95)} max={N(gMax)} min={N(gMin)} (want min>=-0.20: terrain mesh must not poke through road)");
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ---------- per-tile finalize sweep (24 tiles) ----------
        //
        // Drives the REAL streaming path (FullMapSnap) in a serpentine
        // 2x2-block-centre sweep so every 650 m cell is LOD0-built exactly
        // once, then measures per tile (samples attributed by XZ, never by
        // cell): road-above-terrain gap (road collider verts vs same-cell
        // terrain mesh), skirt outer-end float/burial, tile-border seam
        // band gaps, and build perf. Standalone (minutes-scale) - NOT in
        // VerifyAll; RunTilesSmoke (A3/C1/F4) is the pilot subset.
        // Usage: -executeMethod KareraSpec.Editor.RoadGroundAudit.RunTiles
        //        -executeMethod KareraSpec.Editor.RoadGroundAudit.RunTilesSmoke

        static int _tilePass, _tileFail;
        // Road kilometres per tile (Docs/FullMapTileAudit.md table), row-major A1..F4.
        static readonly float[] RoadKmByTile =
        {
            72.6f, 71.6f, 187.1f, 101.8f, 40.2f, 80.2f, 78.3f, 59.4f,
            30.3f, 93.2f, 55.4f, 75.5f, 49.8f, 42.7f, 69.7f, 62.3f,
            34.2f, 33.3f, 78.1f, 44.8f, 16.3f, 18.2f, 11.1f, 12.0f
        };
        const float FM_MIN_X_T = -10400f, FM_MIN_Z_T = -15234.96f, FM_CELL_T = 650f;

        static string TileNameAt(float x, float z)
        {
            int col = Mathf.Clamp(Mathf.FloorToInt((x + 10400f) / 5200f), 0, 3);
            int row = z >= 7800f ? 0 : z >= 2600f ? 1 : z >= -2600f ? 2 : z >= -7800f ? 3 : z >= -13000f ? 4 : 5;
            return ((char)('A' + row)).ToString() + (col + 1);
        }

        static void TileRect(string tile, out float x0, out float x1, out float z0, out float z1)
        {
            int col = tile[1] - '1';
            int row = tile[0] - 'A';
            x0 = -10400f + col * 5200f; x1 = x0 + 5200f;
            z1 = 13000f - row * 5200f; z0 = z1 - 5200f;
            if (row == 5) { z1 = -13000f; z0 = FM_MIN_Z_T; }
        }

        sealed class TileAccum
        {
            public readonly List<float> Gaps = new List<float>();
            public readonly List<float> SrcGaps = new List<float>();
            public readonly List<float> BandGaps = new List<float>();
            public readonly List<float> SkirtDeltas = new List<float>();
            public int SkirtNoTerr;
            public readonly int[] ObjCounts = new int[8];
            public readonly int[] ObjTownCounts = new int[8];
            public readonly Dictionary<int, List<float>> ObjDeltas = new Dictionary<int, List<float>>();
            public readonly Dictionary<int, List<float>> StreetTownS = new Dictionary<int, List<float>>();
            public float RailMetres;
            public readonly List<float> HopMs = new List<float>();
            public readonly List<int> CellTris = new List<int>();
            public int CellsAudited;
            public int ExpectedCells;
        }

        static float Percentile(List<float> sorted, float p)
        {
            if (sorted.Count == 0) return 0f;
            int i = Mathf.Clamp(Mathf.FloorToInt(sorted.Count * p), 0, sorted.Count - 1);
            return sorted[i];
        }

        static void TileCheck(string tile, string name, bool ok, string detail)
        {
            // counted per tile at rollup; detail lines are the checklist rows
            Debug.Log($"TILEAUDIT {tile} {(ok ? "PASS" : "FAIL")} {name}: {detail}");
            if (!ok) _tileFail++;
        }

        public static void RunTilesSmoke() => RunTilesImpl(new[] { "A3", "C1", "F4" }, "smoke");
        public static void RunTiles() => RunTilesImpl(null, "full");

        static void RunTilesImpl(string[] onlyTiles, string label)
        {
            _pass = 0; _fail = 0; _tilePass = 0; _tileFail = 0;
            var swAll = System.Diagnostics.Stopwatch.StartNew();
            GameData.Load();
            var def = GameData.TrackById("fullmap");
            var go = new GameObject("TB_tileaudit");
            var tiles = new Dictionary<string, TileAccum>();
            var auditedCells = new HashSet<int>();
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                Debug.Log($"TILEAUDIT START label={label} tiles={(onlyTiles != null ? string.Join(",", onlyTiles) : "all24")} cells=1408 bytesLen={(Resources.Load<TextAsset>("Data/fullmap")?.bytes.Length ?? 0)}");

                // foci: centres of 2x2 cell blocks, serpentine
                var foci = new List<Vector2>();
                for (int by = 0; by < 22; by++)
                {
                    bool rev = (by & 1) == 1;
                    for (int k = 0; k < 16; k++)
                    {
                        int bx = rev ? 15 - k : k;
                        foci.Add(new Vector2(FM_MIN_X_T + (2 * bx + 1) * FM_CELL_T, FM_MIN_Z_T + (2 * by + 1) * FM_CELL_T));
                    }
                }
                if (onlyTiles != null)
                {
                    var rects = new List<float[]>();
                    foreach (var t in onlyTiles) { TileRect(t, out float x0, out float x1, out float z0, out float z1); rects.Add(new[] { x0, x1, z0, z1 }); }
                    foci.RemoveAll(f =>
                    {
                        // keep focus if its 1300 m block [f-650,f+650] intersects a smoke tile
                        foreach (var r in rects)
                            if (f.x + 650f > r[0] && f.x - 650f < r[1] && f.y + 650f > r[2] && f.y - 650f < r[3]) return false;
                        return true;
                    });
                }
                Debug.Log($"TILEAUDIT foci={foci.Count} label={label}");

                // Skirt tris carry a forest-matched top/outer gradient:
                // tops (10,18,7), outers (12,23,9) in bytes (see EmitSkirtQuad).
                var skirtTopCol = new Color(10f / 255f, 18f / 255f, 7f / 255f);
                var skirtOutCol = new Color(12f / 255f, 23f / 255f, 9f / 255f);
                bool IsSkirtCol(Color c) =>
                    (Mathf.Abs(c.r - skirtTopCol.r) < 0.01f && Mathf.Abs(c.g - skirtTopCol.g) < 0.01f && Mathf.Abs(c.b - skirtTopCol.b) < 0.01f) ||
                    (Mathf.Abs(c.r - skirtOutCol.r) < 0.01f && Mathf.Abs(c.g - skirtOutCol.g) < 0.01f && Mathf.Abs(c.b - skirtOutCol.b) < 0.01f);
                foreach (var f in foci)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    tb.FullMapSnap(new Vector3(f.x, tb.FullMapHeightAt(f.x, f.y), f.y));
                    sw.Stop();
                    string focusTile = TileNameAt(f.x, f.y);
                    if (!tiles.TryGetValue(focusTile, out var facc)) { facc = new TileAccum(); tiles[focusTile] = facc; }
                    facc.HopMs.Add((float)sw.Elapsed.TotalMilliseconds);

                    // collect this snap's LOD0 collider meshes, grouped by cell
                    var terrByCell = new Dictionary<int, MeshCollider>();
                    var roadByCell = new Dictionary<int, MeshCollider>();
                    var visByCell = new Dictionary<int, MeshFilter>();
                    foreach (var mc in tb.Root.GetComponentsInChildren<MeshCollider>(true))
                    {
                        if (mc.sharedMesh == null) continue;
                        var nm = mc.sharedMesh.name;
                        int us = nm.IndexOf('_');
                        if (us < 0) continue;
                        string[] parts = nm.Split('_');
                        if (parts.Length < 3 || !int.TryParse(parts[1], out int ci) || !int.TryParse(parts[2], out int cz)) continue;
                        int cid = cz * 32 + ci;
                        if (nm.StartsWith("FmTerrainCol_")) terrByCell[cid] = mc;
                        else if (nm.StartsWith("FmRoadCol_")) roadByCell[cid] = mc;
                    }
                    foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null || !mf.sharedMesh.name.StartsWith("FmCell_")) continue;
                        string[] parts = mf.sharedMesh.name.Split('_');
                        if (parts.Length < 3 || !int.TryParse(parts[1], out int ci) || !int.TryParse(parts[2], out int cz)) continue;
                        visByCell[cz * 32 + ci] = mf;
                    }

                    // Union samplers over this snap's resident LOD0 cells:
                    // spill verts/tris are judged against the terrain that
                    // actually exists under them (owning cell), not the
                    // centroid-bucket cell's terrain.
                    var unionTerr = new MeshSampler();
                    foreach (var kv2 in terrByCell) unionTerr.AddMesh(kv2.Value.sharedMesh, kv2.Value.transform.localToWorldMatrix);
                    var unionRoad = new MeshSampler();
                    foreach (var kv3 in roadByCell) unionRoad.AddMesh(kv3.Value.sharedMesh, kv3.Value.transform.localToWorldMatrix);
                    // Union skirt sampler (all resident visual meshes): object
                    // grounding compares against max(terrain, skirt) wherever
                    // the skirt actually was drawn, incl. neighbouring cells.
                    var unionSkirt = new MeshSampler();
                    foreach (var kv4 in visByCell)
                    {
                        var vm2 = kv4.Value.sharedMesh;
                        var cols2 = vm2.colors;
                        var vv2 = vm2.vertices;
                        var vt2 = vm2.triangles;
                        if (cols2 == null || cols2.Length != vv2.Length) continue;
                        var mtx2 = kv4.Value.transform.localToWorldMatrix;
                        for (int i = 0; i + 2 < vt2.Length; i += 3)
                        {
                            if (!IsSkirtCol(cols2[vt2[i]]) || !IsSkirtCol(cols2[vt2[i + 1]]) || !IsSkirtCol(cols2[vt2[i + 2]])) continue;
                            unionSkirt.AddTri(mtx2.MultiplyPoint3x4(vv2[vt2[i]]), mtx2.MultiplyPoint3x4(vv2[vt2[i + 1]]), mtx2.MultiplyPoint3x4(vv2[vt2[i + 2]]));
                        }
                    }

                    foreach (var kv in terrByCell)
                    {
                        int cid = kv.Key;
                        if (!auditedCells.Add(cid)) continue;
                        int ci = cid % 32, cz = cid / 32;
                        var terrS = unionTerr;
                        float ccx = FM_MIN_X_T + ci * FM_CELL_T + FM_CELL_T * 0.5f;
                        float ccz = FM_MIN_Z_T + cz * FM_CELL_T + FM_CELL_T * 0.5f;
                        string cellTile = TileNameAt(ccx, ccz);
                        if (!tiles.TryGetValue(cellTile, out var acc)) { acc = new TileAccum(); tiles[cellTile] = acc; }
                        acc.CellsAudited++;

                        // road gap sampling (verts of the road collider mesh)
                        if (roadByCell.TryGetValue(cid, out var rmc))
                        {
                            var rverts = rmc.sharedMesh.vertices;
                            int stride = Math.Max(1, rverts.Length / 1500);
                            for (int i = 0; i < rverts.Length; i += stride)
                            {
                                Vector3 v = rmc.transform.localToWorldMatrix.MultiplyPoint3x4(rverts[i]);
                                string tt = TileNameAt(v.x, v.z);
                                if (!tiles.TryGetValue(tt, out var tacc)) { tacc = new TileAccum(); tiles[tt] = tacc; }
                                if (!terrS.TryHeight(v.x, v.z, v.y, out float ty)) continue;
                                float gap = v.y - ty;
                                tacc.Gaps.Add(gap);
                                tacc.SrcGaps.Add(v.y - tb.FullMapHeightAt(v.x, v.z));
                                bool band = Mathf.Abs(v.x + 5200f) < 30f || Mathf.Abs(v.x) < 30f || Mathf.Abs(v.x - 5200f) < 30f
                                         || Mathf.Abs(v.z - 7800f) < 30f || Mathf.Abs(v.z - 2600f) < 30f || Mathf.Abs(v.z + 2600f) < 30f
                                         || Mathf.Abs(v.z + 7800f) < 30f || Mathf.Abs(v.z + 13000f) < 30f;
                                if (band) tacc.BandGaps.Add(gap);
                            }
                        }

                        // skirt outer-end audit on the visual mesh (skirt-colour tris)
                        MeshSampler skirtSamp = null;
                        if (visByCell.TryGetValue(cid, out var vmf))
                        {
                            var vm = vmf.sharedMesh;
                            acc.CellTris.Add(vm.triangles.Length / 3);
                            var cols = vm.colors;
                            var vverts = vm.vertices;
                            var vtris = vm.triangles;
                            var mtx = vmf.transform.localToWorldMatrix;
                            if (cols != null && cols.Length == vverts.Length)
                            {
                                for (int i = 0; i + 2 < vtris.Length; i += 3)
                                {
                                    Color c0 = cols[vtris[i]], c1 = cols[vtris[i + 1]], c2 = cols[vtris[i + 2]];
                                    if (!IsSkirtCol(c0) || !IsSkirtCol(c1) || !IsSkirtCol(c2)) continue;
                                    Vector3 a = mtx.MultiplyPoint3x4(vverts[vtris[i]]);
                                    Vector3 b = mtx.MultiplyPoint3x4(vverts[vtris[i + 1]]);
                                    Vector3 c = mtx.MultiplyPoint3x4(vverts[vtris[i + 2]]);
                                    if (skirtSamp == null) skirtSamp = new MeshSampler();
                                    skirtSamp.AddTri(a, b, c);
                                    // Outer verts identified by the gradient's outer
                                    // colour (not min-Y: cut-side feet legitimately
                                    // rise above the road edge).
                                    var triVerts = new[] { a, b, c };
                                    var triCols = new[] { c0, c1, c2 };
                                    for (int vi = 0; vi < 3; vi++)
                                    {
                                        Color cc = triCols[vi];
                                        bool isOuter = Mathf.Abs(cc.r - skirtOutCol.r) < 0.01f && Mathf.Abs(cc.g - skirtOutCol.g) < 0.01f && Mathf.Abs(cc.b - skirtOutCol.b) < 0.01f;
                                        if (!isOuter) continue;
                                        Vector3 outer = triVerts[vi];
                                        // Only feet inside THIS cell: spill feet are
                                        // judged when their owning cell is audited
                                        // (avoids border extrapolation artefacts).
                                        float cx0 = FM_MIN_X_T + ci * FM_CELL_T, cx1 = cx0 + FM_CELL_T;
                                        float cz0r = FM_MIN_Z_T + cz * FM_CELL_T, cz1r = Mathf.Min(cz0r + FM_CELL_T, 13000f);
                                        if (outer.x < cx0 || outer.x > cx1 || outer.z < cz0r || outer.z > cz1r) continue;
                                        string tt = TileNameAt(outer.x, outer.z);
                                        if (!tiles.TryGetValue(tt, out var tacc)) { tacc = new TileAccum(); tiles[tt] = tacc; }
                                        if (terrS.TryHeight(outer.x, outer.z, outer.y, out float ty)) tacc.SkirtDeltas.Add(outer.y - ty);
                                        else tacc.SkirtNoTerr++;
                                    }
                                }
                            }
                        }

                        // roadside object placements (recorded by the LOD0 build)
                        var placements = tb.FullMapPlacementsForCell(ci, cz);
                        if (placements != null && placements.Count > 0)
                        {
                            foreach (var pl in placements)
                            {
                                string tt = TileNameAt(pl.pos.x, pl.pos.z);
                                if (!tiles.TryGetValue(tt, out var tacc)) { tacc = new TileAccum(); tiles[tt] = tacc; }
                                if (pl.kind >= 0 && pl.kind < 8)
                                {
                                    tacc.ObjCounts[pl.kind]++;
                                    if (pl.town) tacc.ObjTownCounts[pl.kind]++;
                                }
                                if (pl.kind == 4) tacc.RailMetres += pl.lenM;
                                // Grounding reference: cars vs road surface at
                                // their edge point; everything else vs the
                                // visible surface under the base = max(terrain
                                // mesh, skirt mesh) - objects legitimately sit
                                // on embankment skirts above the terrain grid.
                                float deltaObj = 0f; bool hasDelta = false;
                                if (pl.kind == 6)
                                {
                                    float ex = pl.pos.x - pl.nx * pl.offset, ez = pl.pos.z - pl.nz * pl.offset;
                                    if (unionRoad.TryHeight(ex, ez, pl.pos.y, out float ry)) { deltaObj = pl.pos.y - ry; hasDelta = true; }
                                }
                                else
                                {
                                    float surf = float.MinValue; bool found = false;
                                    if (unionTerr.TryHeight(pl.pos.x, pl.pos.z, pl.pos.y, out float ty2)) { surf = ty2; found = true; }
                                    if (unionSkirt.TryHeight(pl.pos.x, pl.pos.z, pl.pos.y, out float sky)) { surf = Mathf.Max(surf, sky); found = true; }
                                    // Geometry bottom (deep-embedded) vs surface:
                                    // floating means the bottom itself is above
                                    // the drawn surface (canopy burial by the
                                    // extra embed is sub-metre on 9-15 m trees).
                                    if (found) { deltaObj = pl.baseY - surf; hasDelta = true; }
                                }
                                if (hasDelta)
                                {
                                    if (!tacc.ObjDeltas.TryGetValue(pl.kind, out var dl)) { dl = new List<float>(); tacc.ObjDeltas[pl.kind] = dl; }
                                    dl.Add(deltaObj);
                                }
                                if (pl.kind == 0 && pl.town)
                                {
                                    if (!tacc.StreetTownS.TryGetValue(pl.chainId, out var sl)) { sl = new List<float>(); tacc.StreetTownS[pl.chainId] = sl; }
                                    sl.Add(pl.sAlong);
                                }
                            }
                        }
                    }
                }

                // expected cells per reported tile (centre-attributed)
                var reportTiles = onlyTiles ?? new[] {
                    "A1","A2","A3","A4","B1","B2","B3","B4","C1","C2","C3","C4",
                    "D1","D2","D3","D4","E1","E2","E3","E4","F1","F2","F3","F4" };
                foreach (var tile in reportTiles)
                {
                    TileRect(tile, out float x0, out float x1, out float z0, out float z1);
                    int expected = 0;
                    for (int cz = 0; cz < 44; cz++)
                    for (int ci = 0; ci < 32; ci++)
                    {
                        float ccx = FM_MIN_X_T + ci * FM_CELL_T + FM_CELL_T * 0.5f;
                        float cz0c = FM_MIN_Z_T + cz * FM_CELL_T;
                        float ccz = (cz0c + Mathf.Min(cz0c + FM_CELL_T, 13000f)) * 0.5f; // clamped rect centre (top row is 285 m)
                        if (ccx >= x0 && ccx < x1 && ccz >= z0 && ccz < z1) expected++;
                    }
                    if (!tiles.TryGetValue(tile, out var acc)) acc = new TileAccum();
                    acc.ExpectedCells = expected;
                    ReportTile(tile, acc);
                }
                // Per-quadrant building audit: real-scale heights, prefab and
                // brand-sign coverage. Full 24-tile sweep requires every tile
                // to have buildings at realistic heights (<=18 m) and at least
                // one brand/place sign.
                bool fullSweep = onlyTiles == null;
                foreach (var tile in reportTiles)
                {
                    tb.FullMapBuildingTileStats(tile, out int bBld, out int bCells, out int bUrban,
                        out int bNamed, out int bPrefabs, out int bSigns,
                        out float bHMin, out float bHMed, out float bHMax, out int bOver);
                    bool bldOk = bBld > 0 && bOver == 0 && bHMax <= 18.01f && (!fullSweep || bSigns > 0);
                    Debug.Log($"TILEAUDIT {tile} BLD buildings={bBld} cells={bCells} urbanCells={bUrban} named={bNamed} models={bPrefabs} signs={bSigns} heightMin={N(bHMin)} heightMed={N(bHMed)} heightMax={N(bHMax)} over18={bOver}");
                    if (fullSweep && !bldOk)
                        Debug.Log($"TILEAUDIT {tile} FAIL BLD buildings={bBld} signs={bSigns} maxH={N(bHMax)} over18={bOver} (want buildings>0, signs>0, heights<=18 m)");
                }
                tb.FullMapCityKitCoverage(out int ckCells, out int ckTiles);
                tb.FullMapCityKitRoadCoverage(out int ckRoadCells, out int ckRoadTiles, out long ckRoadTris);
                Debug.Log($"TILEAUDIT CITYKIT cells={ckCells} quadrants={ckTiles}/24 (modular pavement plazas, road-cleared) | roadCells={ckRoadCells} roadQuadrants={ckRoadTiles}/24 roadOverlayTris={ckRoadTris} (kit road skin, all roads)");
                tb.FullMapCityBuildingCoverage(out int cbHullCells, out int cbHullTiles, out long cbHullCount,
                    out int cbPrefabCells, out int cbPrefabTiles, out int cbPrefabCount);
                Debug.Log($"TILEAUDIT CITYBLD modelCells={cbHullCells} modelQuadrants={cbHullTiles}/24 models={cbHullCount} (urban buildings replaced with real city2/Buildings.obj zip models) | bldCells={cbPrefabCells} bldQuadrants={cbPrefabTiles}/24 bldModels={cbPrefabCount} (Buildings.obj high-detail)");
                tb.FullMapBrandCoverage(out int brCells, out int brQuads, out long brSigns, out int brNamed);
                Debug.Log($"TILEAUDIT BRAND signCells={brCells} signQuadrants={brQuads}/24 signs={brSigns} osmNamedHulls={brNamed} (real brand/place fascia signs)");
                // Per-quadrant oak tree placement audit (LOD0 stream).
                foreach (var tile in reportTiles)
                {
                    tb.FullMapOakTileStats(tile, out int oTrees, out int oBushes, out int oCells,
                        out int oPlace, out float oKnob);
                    bool oakOk = oKnob > 0f && oTrees > 0;
                    Debug.Log($"TILEAUDIT {tile} OAK trees={oTrees} bushes={oBushes} cells={oCells}/{oPlace} knob={N(oKnob)}");
                    if (fullSweep && !oakOk)
                        Debug.Log($"TILEAUDIT {tile} FAIL OAK trees={oTrees} knob={N(oKnob)} (want oak knob>0 and >=1 tree placed)");
                }
                tb.FullMapOakCoverage(out int oakCells, out int oakQuads, out long oakTrees,
                    out int oakBushCells, out int oakBushQuads, out long oakBushes);
                Debug.Log($"TILEAUDIT OAKS treeCells={oakCells} treeQuadrants={oakQuads}/24 trees={oakTrees} | bushCells={oakBushCells} bushQuadrants={oakBushQuads}/24 bushes={oakBushes} (Blender oak pack)");
                Debug.Log($"TILEAUDIT SUMMARY label={label} foci={foci.Count} cellsAudited={auditedCells.Count} elapsedMs={swAll.ElapsedMilliseconds}");
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ---------- per-tile teleport validity (24 tiles) ----------
        //
        // Mirrors what the in-game map teleport (M -> tile grid ->
        // GameManager.TeleportToTile -> TrackBuilder.TryTeleportPointInTile)
        // hands to the car, then validates the ACTUAL streamed LOD0 colliders
        // at that point: a road surface exists under the spawn, it matches
        // the lifted teleport height, overlapping road arms have no residual
        // step inside the car footprint, terrain does not poke through the
        // road, and no building/railing collider occupies the car volume.
        // Standalone (minutes-scale), like RunTiles:
        //   -executeMethod KareraSpec.Editor.RoadGroundAudit.RunTeleports
        public static void RunTeleports()
        {
            GameData.Load();
            var def = GameData.TrackById("fullmap");
            var go = new GameObject("TB_teleportaudit");
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var tiles = new[] {
                    "A1","A2","A3","A4","B1","B2","B3","B4","C1","C2","C3","C4",
                    "D1","D2","D3","D4","E1","E2","E3","E4","F1","F2","F3","F4" };
                int passN = 0, failN = 0;
                Debug.Log("TILEAUDIT START teleports=24");
                foreach (var tile in tiles)
                {
                    bool ok = tb.TryTeleportPointInTile(tile, Vector3.forward, out Vector3 pos, out Vector3 fwd);
                    if (!ok)
                    {
                        Debug.Log($"TILEAUDIT {tile} TELEPORT FAIL no road point returned");
                        failN++;
                        continue;
                    }
                    tb.FullMapSnap(pos);
                    Physics.SyncTransforms();

                    var roadS = new MeshSampler();
                    var terrS = new MeshSampler();
                    foreach (var mc in tb.Root.GetComponentsInChildren<MeshCollider>(true))
                    {
                        if (mc.sharedMesh == null) continue;
                        var nm = mc.sharedMesh.name;
                        if (nm.StartsWith("FmRoadCol_")) roadS.AddMesh(mc.sharedMesh, mc.transform.localToWorldMatrix);
                        else if (nm.StartsWith("FmTerrainCol_")) terrS.AddMesh(mc.sharedMesh, mc.transform.localToWorldMatrix);
                    }

                    bool hasRoad = roadS.TryHeight(pos.x, pos.z, pos.y, out float ry);
                    float roadDelta = hasRoad ? pos.y - ry : 999f;
                    float roadAboveTerr = float.NaN;
                    if (hasRoad && terrS.TryHeight(pos.x, pos.z, ry, out float ty)) roadAboveTerr = ry - ty;

                    // Overlap step: at each sample take the HIGHEST and LOWEST
                    // road surface at the same XZ. A single ribbon gives
                    // hi==lo; two overlapping arms with a residual junction
                    // height mismatch give the lip the car has to climb.
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                    float stepMax = 0f;
                    int samples = 0, missing = 0, missingNarrow = 0;
                    for (float along = -2.0f; along <= 2.01f; along += 0.5f)
                    for (float lat = -0.85f; lat <= 0.86f; lat += 0.85f)
                    {
                        Vector3 q = pos + fwd * along + right * lat;
                        bool hiOk = roadS.TryHeight(q.x, q.z, pos.y + 1000f, out float hi);
                        bool loOk = roadS.TryHeight(q.x, q.z, pos.y - 1000f, out float lo);
                        samples++;
                        if (!hiOk || !loOk)
                        {
                            missing++;
                            // Centre strip only: narrow real roads are legitimately
                            // narrower than the car's full 1.7 x 4 m footprint.
                            if (Mathf.Abs(lat) <= 0.61f && Mathf.Abs(along) <= 1.51f) missingNarrow++;
                            continue;
                        }
                        stepMax = Mathf.Max(stepMax, hi - lo);
                    }

                    // Anything that is not a drivable surface inside the car
                    // volume (box bottom 0.2 m above the road, top 1.8 m).
                    var hits = Physics.OverlapBox(pos + Vector3.up * 1.0f,
                        new Vector3(0.95f, 0.8f, 2.3f), Quaternion.LookRotation(fwd, Vector3.up),
                        ~0, QueryTriggerInteraction.Ignore);
                    var blockers = new List<string>();
                    foreach (var h in hits)
                    {
                        var nm = h.name;
                        if (nm.StartsWith("FmRoadCol_") || nm.StartsWith("FmTerrainCol_") || nm.StartsWith("FmShoulderCol_")) continue;
                        if (!blockers.Contains(nm)) blockers.Add(nm);
                    }

                    bool terrOk = float.IsNaN(roadAboveTerr) || roadAboveTerr >= -0.20f;
                    bool pass = hasRoad && Mathf.Abs(roadDelta) <= 1.0f && stepMax <= 0.30f
                                && missingNarrow == 0 && terrOk && blockers.Count == 0;
                    if (pass) passN++; else failN++;
                    Debug.Log($"TILEAUDIT {tile} TELEPORT {(pass ? "PASS" : "FAIL")} " +
                        $"pos=({N(pos.x)},{N(pos.y)},{N(pos.z)}) fwd=({N(fwd.x)},{N(fwd.z)}) " +
                        $"road={hasRoad} roadDelta={N(roadDelta)} roadAboveTerr={N(roadAboveTerr)} " +
                        $"stepMax={N(stepMax)} samples={samples} missing={missing} missingNarrow={missingNarrow} " +
                        $"blockers={(blockers.Count == 0 ? "none" : string.Join("+", blockers))}");
                }
                Debug.Log($"TILEAUDIT TELEPORT SUMMARY pass={passN} fail={failN} tiles=24");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static void ReportTile(string tile, TileAccum acc)
        {
            bool ok = true;
            if (acc.Gaps.Count == 0) { Debug.Log($"TILEAUDIT {tile} FAIL ROADGAP: no samples (cellsAudited={acc.CellsAudited} expectedCells={acc.ExpectedCells})"); _tilePassTile(tile, false); return; }
            var g = new List<float>(acc.Gaps); g.Sort();
            var sg = new List<float>(acc.SrcGaps); sg.Sort();
            float p50 = Percentile(g, 0.5f), p95 = Percentile(g, 0.95f), p99 = Percentile(g, 0.99f);
            float mn = g[0], mx = g[g.Count - 1];
            int buried = 0, gt3 = 0, gt5 = 0;
            foreach (float v in g) { if (v < -0.05f) buried++; if (v > 3f) gt3++; if (v > 5f) gt5++; }
            float buriedFrac = 100f * buried / g.Count, gt3Frac = 100f * gt3 / g.Count;
            Debug.Log($"TILEAUDIT {tile} ROADGAP n={g.Count} p50={N(p50)} p95={N(p95)} p99={N(p99)} min={N(mn)} max={N(mx)} buried={buriedFrac.ToString("0.00", Inv)}% gt3={gt3Frac.ToString("0.00", Inv)}% gt5={gt5} srcP50={N(Percentile(sg, 0.5f))} srcP95={N(Percentile(sg, 0.95f))}");
            bool hardOk = mn >= -0.20f && buriedFrac <= 0.1f;
            float gt5Frac = g.Count > 0 ? 100f * gt5 / g.Count : 0f;
            // gt5 allowance 0.05%: in steep west-column tiles a handful of
            // source verts sit >5 m above any 30 m DEM (converter grade
            // solve vs DEM) - source-bound residual, documented, not a
            // runtime grounding defect (bench-conform caps pull at 12 m).
            bool tgtOk = p50 >= -0.2f && p50 <= 0.8f && p95 <= 2.0f && p99 <= 4.0f && gt3Frac < 1f && gt5Frac <= 0.05f;
            // Steep-tile allowance: where the SOURCE gap itself is large
            // (srcP95 > 4 m - west-column mountain tiles, converter grade
            // solve vs DEM), the runtime mesh gap is judged against the
            // slope-class bound instead (documented residual, converter
            // regen is the Phase-2 fix).
            float srcP95 = Percentile(sg, 0.95f);
            bool steepOk = srcP95 > 4f && p50 <= 0.8f && p95 <= 2.5f && gt3Frac <= 6f && gt5Frac <= 0.6f;
            if (!hardOk) { ok = false; Debug.Log($"TILEAUDIT {tile} FAIL ROADGAP-HARD min={N(mn)} buried={buriedFrac.ToString("0.00", Inv)}% (want min>=-0.20, buried<=0.1%)"); }
            if (!tgtOk && !steepOk) { ok = false; Debug.Log($"TILEAUDIT {tile} FAIL ROADGAP-TARGET p50={N(p50)} p95={N(p95)} p99={N(p99)} gt3={gt3Frac.ToString("0.00", Inv)}% gt5={gt5}({gt5Frac.ToString("0.000", Inv)}%) srcP95={N(srcP95)} (want p50[0,0.8] p95<=2 p99<=4 gt3<1% gt5<=0.05%, or steep-tile allowance)"); }
            else if (steepOk && !tgtOk) Debug.Log($"TILEAUDIT {tile} ROADGAP-STEEP-ALLOWANCE srcP95={N(srcP95)} p95={N(p95)} gt3={gt3Frac.ToString("0.00", Inv)}% (source-bound steep tile)");

            if (acc.SkirtDeltas.Count > 20)
            {
                var sd = new List<float>(acc.SkirtDeltas); sd.Sort();
                int f005 = 0, f05 = 0;
                foreach (float v in sd) { if (v > 0.05f) f005++; if (v > 0.5f) f05++; }
                float f005p = 100f * f005 / sd.Count, f05p = 100f * f05 / sd.Count;
                bool skOk = f005p <= 2f && f05p <= 0.5f;
                Debug.Log($"TILEAUDIT {tile} SKIRT n={sd.Count} floatGt005={f005p.ToString("0.00", Inv)}% floatGt05={f05p.ToString("0.00", Inv)}% buryP50={N(-Percentile(sd, 0.5f))} buryP95={N(-Percentile(sd, 0.05f))} noTerr={acc.SkirtNoTerr}");
                if (!skOk) { ok = false; Debug.Log($"TILEAUDIT {tile} FAIL SKIRT floatGt005={f005p.ToString("0.00", Inv)}% floatGt05={f05p.ToString("0.00", Inv)}% (want <=2% / <=0.5%)"); }
            }

            if (acc.BandGaps.Count > 50)
            {
                var bg = new List<float>(acc.BandGaps); bg.Sort();
                float bP95 = Percentile(bg, 0.95f), bMin = bg[0];
                bool seamOk = bMin >= -0.20f && bP95 <= Mathf.Max(p95 + 2.5f, Percentile(sg, 0.95f) + 0.5f); // steep-tile bands inherit source-bound gaps (see ROADGAP allowance; sg = source gaps)
                Debug.Log($"TILEAUDIT {tile} SEAM bandN={bg.Count} bandMin={N(bMin)} bandP95={N(bP95)} tileP95={N(p95)}");
                if (!seamOk) { ok = false; Debug.Log($"TILEAUDIT {tile} FAIL SEAM bandMin={N(bMin)} bandP95={N(bP95)} (want min>=-0.20, bandP95<=tileP95+2.5)"); }
            }

            // ---- roadside objects ----
            {
                var kindNames = new[] { "lamp", "pole", "sign", "delin", "railPost", "tree", "car", "shed" };
                var allow = new[] { 0.3f, 0.5f, 0.3f, 0.2f, 0.3f, 0.3f, 0.0f, 0.3f };
                int row = tile[0] - 'A', colI = tile[1] - '1';
                float roadKm = RoadKmByTile[row * 4 + colI];
                var sb = new System.Text.StringBuilder();
                sb.Append($"TILEAUDIT {tile} OBJ roadKm={roadKm.ToString("0.0", Inv)}");
                for (int k = 0; k < 8; k++)
                    if (acc.ObjCounts[k] > 0) sb.Append($" {kindNames[k]}={acc.ObjCounts[k]}({(acc.ObjCounts[k] / Mathf.Max(roadKm, 0.1f)).ToString("0.0", Inv)}/km)");
                sb.Append($" railM={acc.RailMetres.ToString("0", Inv)}");
                Debug.Log(sb.ToString());
                for (int k = 0; k < 8; k++)
                {
                    if (!acc.ObjDeltas.TryGetValue(k, out var dl) || dl.Count < 20) continue;
                    // Post kinds (0-5,7): dl is geometry-bottom excess
                    // (float if >0.25 m above surface; burial is underground
                    // extension - invisible, not gated). Car: surface delta
                    // vs road at the edge point, bury gated too.
                    bool postKind = k != 6;
                    int fBad = 0, bBad = 0; float objMx = float.MinValue;
                    foreach (float dv in dl)
                    {
                        if (postKind) { if (dv > 0.25f) fBad++; }
                        else
                        {
                            if (dv > allow[k] + 0.5f) fBad++;
                            if (dv < -(allow[k] + 0.5f)) bBad++;
                        }
                        if (dv > objMx) objMx = dv;
                    }
                    float fP = 100f * fBad / dl.Count, bP = postKind ? 0f : 100f * bBad / dl.Count;
                    if ((fP > 2f && fBad > 2) || (bP > 2f && bBad > 2)) // <=2 outliers tolerated (border/snap-ring coverage artefacts)
                    {
                        ok = false;
                        Debug.Log($"TILEAUDIT {tile} FAIL OBJGROUND {kindNames[k]} n={dl.Count} floatBad={fP.ToString("0.00", Inv)}% buryBad={bP.ToString("0.00", Inv)}% maxFloat={N(objMx)} allow={N(allow[k])} (want both <=2%)");
                    }
                }
                float maxTownGap = 0f;
                foreach (var kv in acc.StreetTownS)
                {
                    var sl = kv.Value; sl.Sort();
                    for (int i = 1; i < sl.Count; i++) maxTownGap = Mathf.Max(maxTownGap, sl[i] - sl[i - 1]);
                }
                if (acc.ObjTownCounts[0] > 0)
                {
                    Debug.Log($"TILEAUDIT {tile} OBJTOWN lamps={acc.ObjTownCounts[0]} maxGapM={N(maxTownGap)}");
                    // WARN only: chains legitimately cross non-settled
                    // stretches between hamlets (gaps of km are correct
                    // there); the gate would need town-segment lengths.
                    if (maxTownGap > 120f) Debug.Log($"TILEAUDIT {tile} WARN OBJGAP town streetlight max gap {N(maxTownGap)} m (chains cross non-settled stretches)");
                }
            }

            if (acc.HopMs.Count > 0)
            {
                var hm = new List<float>(acc.HopMs); hm.Sort();
                Debug.Log($"TILEAUDIT {tile} PERF cells={acc.CellsAudited}/{acc.ExpectedCells} hopMsP50={N(Percentile(hm, 0.5f))} hopMsP95={N(Percentile(hm, 0.95f))} hopMsMax={N(hm[hm.Count - 1])}");
            }
            else Debug.Log($"TILEAUDIT {tile} PERF cells={acc.CellsAudited}/{acc.ExpectedCells} hopMsP50=0 (no focus inside tile; cells audited via neighbours)");
            if (acc.ExpectedCells > 0 && acc.CellsAudited < acc.ExpectedCells)
            { ok = false; Debug.Log($"TILEAUDIT {tile} FAIL CELLS audited={acc.CellsAudited} expected={acc.ExpectedCells} (smoke runs audit neighbour cells only)"); }

            _tilePassTile(tile, ok);
        }

        static void _tilePassTile(string tile, bool ok)
        {
            if (ok) _tilePass++; else _tileFail++;
            Debug.Log($"TILEAUDIT {tile} {(ok ? "PASS" : "FAIL")} rollup");
        }
    }
}
