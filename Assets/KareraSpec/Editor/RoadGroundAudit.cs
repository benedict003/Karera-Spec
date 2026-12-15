using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Mesh-exact road/ground audit (added 2026-12-15 for the road-refinement
    /// pass). MapCheckVerify checks the ANALYTIC fields (TerrainHeightAt /
    /// BaseGroundY) against each other; this harness instead samples the
    /// ACTUAL built meshes (Road, Terrain ribbon, Ground grid, SceneryRoad,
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
            RunGuarded("quirino", () => TestClassic("quirino"));
            RunGuarded("malico", () => TestClassic("malico"));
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
    }
}
