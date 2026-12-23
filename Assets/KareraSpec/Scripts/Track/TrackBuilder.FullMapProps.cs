using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    // FullMap roadside system (see Docs/ScaleAudit.md "Roadside objects"):
    //  - ChainRoadBoundary: per-tile boundary polylines harvested inside
    //    BucketRoadSkirts from the welded indexed tile mesh (straightest-
    //    through at junctions, U-turn caps split), resampled to <=12 m.
    //  - BuildFmRoadAnchors: once at load, anchors (streetlights, utility
    //    poles, bend signs, delineators, guardrail posts, avenue trees,
    //    parked cars, bus sheds) are generated per chain with junction
    //    suppression, slope/water/building/parallel-road clearances and
    //    town-tier classification, bucketed into FmCellData.anchors.
    //  - AddFmRoadsideProps: per cell build, anchors become procedural
    //    merged geometry in a separate object mesh (shadow-casting at
    //    LOD0). Deterministic: anchors are fixed at load; LOD only filters.
    public partial class TrackBuilder
    {
        sealed class FmChain
        {
            public int id;
            public readonly List<FmChainPt> pts = new List<FmChainPt>();
            public float length;
        }

        readonly List<FmChain> _fmChains = new List<FmChain>();
        readonly List<Vector3> _fmJunctions = new List<Vector3>();

        // ---------------- boundary chaining (per tile, at bucket time) ----------------

        void ChainRoadBoundary(FmMesh roads, Dictionary<ulong, FmEdgeInfo> edges)
        {
            if (roads == null || roads.tris == null || edges == null) return;
            var v = roads.verts;
            var adj = new Dictionary<int, List<int>>();
            var edgeOut = new Dictionary<ulong, Vector2>();
            var edgeList = new List<(int a, int b, ulong key)>();
            foreach (var kv in edges)
            {
                if (kv.Value.count != 1) continue;
                int a = (int)(kv.Key >> 32), b = (int)(kv.Key & 0xffffffffu);
                if (a < 0 || b < 0 || a * 3 + 2 >= v.Length || b * 3 + 2 >= v.Length) continue;
                float mx = (v[a * 3] + v[b * 3]) * 0.5f, mz = (v[a * 3 + 2] + v[b * 3 + 2]) * 0.5f;
                float ox = mx - kv.Value.cx, oz = mz - kv.Value.cz;
                float ol = Mathf.Sqrt(ox * ox + oz * oz);
                if (ol < 1e-4f) continue;
                edgeOut[kv.Key] = new Vector2(ox / ol, oz / ol);
                edgeList.Add((a, b, kv.Key));
                if (!adj.TryGetValue(a, out var la)) { la = new List<int>(); adj[a] = la; }
                la.Add(b);
                if (!adj.TryGetValue(b, out var lb)) { lb = new List<int>(); adj[b] = lb; }
                lb.Add(a);
            }
            if (edgeList.Count == 0) return;
            foreach (var kv in adj)
                if (kv.Value.Count >= 3)
                {
                    int i = kv.Key;
                    _fmJunctions.Add(new Vector3(v[i * 3], v[i * 3 + 1], v[i * 3 + 2]));
                }
            edgeList.Sort((x, y) => x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));

            Vector3 P(int idx) => new Vector3(v[idx * 3], v[idx * 3 + 1], v[idx * 3 + 2]);
            ulong EKey(int a, int b) => a < b ? ((ulong)(uint)a << 32) | (uint)b : ((ulong)(uint)b << 32) | (uint)a;

            var used = new HashSet<ulong>();
            foreach (var e in edgeList)
            {
                if (used.Contains(e.key)) continue;
                var chainIdx = new List<int> { e.a, e.b };
                used.Add(e.key);
                // extend tail (straightest continuation, U-turns split chains)
                int prev = e.a, cur = e.b;
                while (true)
                {
                    if (!adj.TryGetValue(cur, out var nb)) break;
                    Vector3 dirIn = P(cur) - P(prev); dirIn.y = 0f;
                    float dl = dirIn.magnitude; if (dl < 1e-5f) break; dirIn /= dl;
                    int best = -1; float bestDot = -2f;
                    foreach (int n in nb)
                    {
                        if (used.Contains(EKey(cur, n))) continue;
                        Vector3 d = P(n) - P(cur); d.y = 0f;
                        float l = d.magnitude; if (l < 1e-5f) continue;
                        float dot = Vector3.Dot(dirIn, d / l);
                        if (dot > bestDot) { bestDot = dot; best = n; }
                    }
                    if (best < 0 || bestDot < -0.5f) break;
                    used.Add(EKey(cur, best));
                    chainIdx.Add(best);
                    prev = cur; cur = best;
                    if (cur == chainIdx[0]) break;
                }
                // extend head backwards
                prev = chainIdx.Count > 1 ? chainIdx[1] : e.b;
                cur = chainIdx[0];
                while (true)
                {
                    if (!adj.TryGetValue(cur, out var nb)) break;
                    Vector3 dirIn = P(cur) - P(prev); dirIn.y = 0f;
                    float dl = dirIn.magnitude; if (dl < 1e-5f) break; dirIn /= dl;
                    int best = -1; float bestDot = -2f;
                    foreach (int n in nb)
                    {
                        if (used.Contains(EKey(cur, n))) continue;
                        Vector3 d = P(n) - P(cur); d.y = 0f;
                        float l = d.magnitude; if (l < 1e-5f) continue;
                        float dot = Vector3.Dot(dirIn, d / l);
                        if (dot > bestDot) { bestDot = dot; best = n; }
                    }
                    if (best < 0 || bestDot < -0.5f) break;
                    used.Add(EKey(cur, best));
                    chainIdx.Insert(0, best);
                    prev = cur; cur = best;
                    if (cur == chainIdx[chainIdx.Count - 1]) break;
                }
                BuildChain(chainIdx, adj, edgeOut);
            }

            void BuildChain(List<int> idxs, Dictionary<int, List<int>> adjMap, Dictionary<ulong, Vector2> outMap)
            {
                if (idxs.Count < 2) return;
                // raw points with per-point outward (avg of incident boundary edges)
                var raw = new List<FmChainPt>(idxs.Count);
                float sAcc = 0f;
                Vector3 prevP = P(idxs[0]);
                for (int i = 0; i < idxs.Count; i++)
                {
                    Vector3 p = P(idxs[i]);
                    if (i > 0) sAcc += Mathf.Sqrt((p.x - prevP.x) * (p.x - prevP.x) + (p.z - prevP.z) * (p.z - prevP.z));
                    float ox = 0f, oz = 0f;
                    if (adjMap.TryGetValue(idxs[i], out var nbs))
                    {
                        foreach (int n in nbs)
                            if (outMap.TryGetValue(EKey(idxs[i], n), out var ev)) { ox += ev.x; oz += ev.y; }
                    }
                    float ol = Mathf.Sqrt(ox * ox + oz * oz);
                    if (ol < 1e-4f) { ox = 0f; oz = 1f; } else { ox /= ol; oz /= ol; }
                    raw.Add(new FmChainPt { x = p.x, y = p.y, z = p.z, nx = ox, nz = oz, s = sAcc });
                    prevP = p;
                }
                // resample to <=12 m steps
                var pts = new List<FmChainPt>();
                for (int i = 0; i + 1 < raw.Count; i++)
                {
                    var A = raw[i]; var B = raw[i + 1];
                    float segLen = B.s - A.s;
                    int steps = Mathf.Max(1, Mathf.CeilToInt(segLen / 12f));
                    for (int k = 0; k < steps; k++)
                    {
                        float t = k / (float)steps;
                        float nx = A.nx + (B.nx - A.nx) * t, nz = A.nz + (B.nz - A.nz) * t;
                        float nl = Mathf.Sqrt(nx * nx + nz * nz);
                        if (nl < 1e-4f) { nx = A.nx; nz = A.nz; } else { nx /= nl; nz /= nl; }
                        pts.Add(new FmChainPt
                        {
                            x = A.x + (B.x - A.x) * t,
                            y = A.y + (B.y - A.y) * t,
                            z = A.z + (B.z - A.z) * t,
                            nx = nx, nz = nz,
                            s = A.s + segLen * t
                        });
                    }
                }
                if (raw.Count > 0) pts.Add(raw[raw.Count - 1]);
                if (pts.Count < 2) return;
                // bend-outside flags: heading change over a +-14 m window
                for (int i = 0; i < pts.Count; i++)
                {
                    var cur = pts[i];
                    int ib = 0, ia = pts.Count - 1;
                    for (int j = i; j >= 0; j--) { ib = j; if (pts[j].s <= cur.s - 14f) break; }
                    for (int j = i; j < pts.Count; j++) { ia = j; if (pts[j].s >= cur.s + 14f) break; }
                    if (ib == i || ia == i) continue;
                    var pb = pts[ib]; var pa = pts[ia];
                    Vector3 h1 = new Vector3(cur.x - pb.x, 0f, cur.z - pb.z);
                    Vector3 h2 = new Vector3(pa.x - cur.x, 0f, pa.z - cur.z);
                    if (h1.sqrMagnitude < 9f || h2.sqrMagnitude < 9f) continue;
                    h1.Normalize(); h2.Normalize();
                    float ang = Mathf.Acos(Mathf.Clamp(Vector3.Dot(h1, h2), -1f, 1f)) * Mathf.Rad2Deg;
                    if (ang < 25f) continue;
                    Vector3 in1 = new Vector3(pb.x - cur.x, 0f, pb.z - cur.z);
                    Vector3 in2 = new Vector3(pa.x - cur.x, 0f, pa.z - cur.z);
                    if (in1.sqrMagnitude < 1e-6f || in2.sqrMagnitude < 1e-6f) continue;
                    in1.Normalize(); in2.Normalize();
                    Vector3 inside = in1 + in2;
                    if (inside.sqrMagnitude < 1e-6f) continue;
                    inside.Normalize();
                    float dotOut = cur.nx * inside.x + cur.nz * inside.z;
                    if (dotOut < -0.25f)
                    {
                        var c2 = cur; c2.bendOut = true; pts[i] = c2;
                    }
                }
                var chain = new FmChain { id = _fmChainSeq++ };
                chain.pts.AddRange(pts);
                chain.length = pts[pts.Count - 1].s;
                _fmChains.Add(chain);
            }
        }

        // ---------------- anchor generation (once at load) ----------------

        void BuildFmRoadAnchors()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (_fmChains == null || _fmChains.Count == 0) { _fmChains.Clear(); _fmJunctions.Clear(); return; }

            // spatial hashes (point buckets)
            Dictionary<long, List<Vector3>> HashOf(IEnumerable<Vector3> pts, float cell)
            {
                var h = new Dictionary<long, List<Vector3>>();
                foreach (var p in pts)
                {
                    long k = ((long)(Mathf.FloorToInt(p.x / cell) + 20000) << 32) | (uint)(Mathf.FloorToInt(p.z / cell) + 20000);
                    if (!h.TryGetValue(k, out var l)) { l = new List<Vector3>(); h[k] = l; }
                    l.Add(p);
                }
                return h;
            }
            bool Near(Dictionary<long, List<Vector3>> h, float cell, float x, float z, float rad)
            {
                if (h == null) return false;
                float r2 = rad * rad;
                int gx = Mathf.FloorToInt(x / cell), gz = Mathf.FloorToInt(z / cell);
                int rr = Mathf.CeilToInt(rad / cell);
                for (int dx = -rr; dx <= rr; dx++)
                for (int dz = -rr; dz <= rr; dz++)
                {
                    long k = ((long)(gx + dx + 20000) << 32) | (uint)(gz + dz + 20000);
                    if (!h.TryGetValue(k, out var l)) continue;
                    for (int i = 0; i < l.Count; i++)
                    {
                        float ddx = l[i].x - x, ddz = l[i].z - z;
                        if (ddx * ddx + ddz * ddz < r2) return true;
                    }
                }
                return false;
            }
            int CountNear(Dictionary<long, List<Vector3>> h, float cell, float x, float z, float rad)
            {
                if (h == null) return 0;
                float r2 = rad * rad; int cnt = 0;
                int gx = Mathf.FloorToInt(x / cell), gz = Mathf.FloorToInt(z / cell);
                int rr = Mathf.CeilToInt(rad / cell);
                for (int dx = -rr; dx <= rr; dx++)
                for (int dz = -rr; dz <= rr; dz++)
                {
                    long k = ((long)(gx + dx + 20000) << 32) | (uint)(gz + dz + 20000);
                    if (!h.TryGetValue(k, out var l)) continue;
                    for (int i = 0; i < l.Count; i++)
                    {
                        float ddx = l[i].x - x, ddz = l[i].z - z;
                        if (ddx * ddx + ddz * ddz < r2) cnt++;
                    }
                }
                return cnt;
            }

            var bldPts = new List<Vector3>(52000);
            var waterPts = new List<Vector3>(20000);
            var roadPts = new List<Vector3>(90000);
            var roadSeen = new HashSet<long>();
            for (int ci2 = 0; ci2 < _fmCellData.Length; ci2++)
            {
                var cd = _fmCellData[ci2];
                if (cd == null) continue;
                for (int bi = 0; bi < cd.buildings.Count; bi++)
                {
                    var b = cd.buildings[bi];
                    float cx = 0f, cz = 0f; int hn = b.hull.Length / 2;
                    if (hn == 0) continue;
                    for (int k = 0; k < hn; k++) { cx += b.hull[k * 2]; cz += b.hull[k * 2 + 1]; }
                    bldPts.Add(new Vector3(cx / hn, 0f, cz / hn));
                }
                var w = cd.water;
                for (int i = 0; i + 2 < w.Count; i += 3) waterPts.Add(new Vector3(w[i], w[i + 1], w[i + 2]));
                var r = cd.roadTop;
                for (int i = 0; i + 2 < r.Count; i += 3)
                {
                    long tk = ((long)(Mathf.FloorToInt(r[i] / 10f) + 20000) << 32) | (uint)(Mathf.FloorToInt(r[i + 2] / 10f) + 20000);
                    if (!roadSeen.Add(tk)) continue;
                    roadPts.Add(new Vector3(r[i], r[i + 1], r[i + 2]));
                }
            }
            var bldHash = HashOf(bldPts, 20f);
            var waterHash = HashOf(waterPts, 20f);
            var roadHash = HashOf(roadPts, 10f);
            var juncHash = HashOf(_fmJunctions, 20f);

            var caps = new int[FM_COLS * FM_ROWS * 8];
            var capMax = new[] { 80, 30, 8, 40, 400, 14, 12, 4 }; // per cell by kind
            var totalByKind = new int[8];

            float SlopeY(float x, float z)
            {
                float gx = FmHeightAt(x + 4f, z) - FmHeightAt(x - 4f, z);
                float gz = FmHeightAt(x, z + 4f) - FmHeightAt(x, z - 4f);
                Vector3 nrm = new Vector3(-gx / 8f, 1f, -gz / 8f);
                float l = nrm.magnitude;
                return l > 1e-6f ? 1f / l : 1f;
            }

            void SampleAt(FmChain ch, float s, out float x, out float y, out float z, out float nx, out float nz, out float dx, out float dz)
            {
                var pts = ch.pts;
                int lo = 0, hi = pts.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (pts[mid].s <= s) lo = mid; else hi = mid - 1;
                }
                int i = Mathf.Clamp(lo, 0, pts.Count - 2);
                var A = pts[i]; var B = pts[i + 1];
                float segLen = Mathf.Max(B.s - A.s, 1e-4f);
                float t = Mathf.Clamp01((s - A.s) / segLen);
                x = A.x + (B.x - A.x) * t; y = A.y + (B.y - A.y) * t; z = A.z + (B.z - A.z) * t;
                float nnx = A.nx + (B.nx - A.nx) * t, nnz = A.nz + (B.nz - A.nz) * t;
                float nl = Mathf.Sqrt(nnx * nnx + nnz * nnz);
                if (nl < 1e-4f) { nx = A.nx; nz = A.nz; } else { nx = nnx / nl; nz = nnz / nl; }
                float ddx = B.x - A.x, ddz = B.z - A.z;
                float dl = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                if (dl < 1e-4f) { dx = 1f; dz = 0f; } else { dx = ddx / dl; dz = ddz / dl; }
            }

            float HeadingChangeAt(FmChain ch, float s)
            {
                SampleAt(ch, Mathf.Max(s - 14f, 0f), out float x1, out float _, out float z1, out float _, out float _, out float _, out float _);
                SampleAt(ch, s, out float x2, out float _, out float z2, out float _, out float _, out float dx, out float dz);
                SampleAt(ch, Mathf.Min(s + 14f, ch.length), out float x3, out float _, out float z3, out float _, out float _, out float _, out float _);
                float ax = x2 - x1, az = z2 - z1, bx = x3 - x2, bz = z3 - z2;
                float la = Mathf.Sqrt(ax * ax + az * az), lb = Mathf.Sqrt(bx * bx + bz * bz);
                if (la < 1e-4f || lb < 1e-4f) return 0f;
                float dot = (ax * bx + az * bz) / (la * lb);
                return Mathf.Acos(Mathf.Clamp(dot, -1f, 1f)) * Mathf.Rad2Deg;
            }

            // Hazard classifier for railings: only real high edges (road edge
            // dropping away sharply), the outside of sharp bends with a drop,
            // and steep drops next to water get a barrier.
            byte RailRiskAt(FmChain ch, float s, out float dropMax)
            {
                SampleAt(ch, s, out float ex, out float ey, out float ez,
                    out float nx, out float nz, out float dx, out float dz);
                float edgeY = Mathf.Max(ey, FmHeightAt(ex, ez) + 0.05f);
                float d4 = edgeY - FmHeightAt(ex + nx * 4f, ez + nz * 4f);
                float d8 = edgeY - FmHeightAt(ex + nx * 8f, ez + nz * 8f);
                float d14 = edgeY - FmHeightAt(ex + nx * 14f, ez + nz * 14f);
                float d24 = edgeY - FmHeightAt(ex + nx * 24f, ez + nz * 24f);
                dropMax = Mathf.Max(Mathf.Max(d4, d8), Mathf.Max(d14, d24));
                byte fl = 0;
                // High / steep edge: a car leaving the shoulder would fall.
                // Deliberately strict: only genuine drops (>=3-5 m) qualify.
                if (d4 >= 3.2f || d8 >= 4.0f || d14 >= 6.2f || d24 >= 10.5f) fl |= 1;
                // Dangerous bend outside (only the outer side of the curve).
                bool bendOut = false;
                for (int pi = 0; pi < ch.pts.Count; pi++)
                {
                    var pp = ch.pts[pi];
                    if (pp.bendOut && Mathf.Abs(pp.s - s) <= 18f) { bendOut = true; break; }
                }
                if (bendOut && HeadingChangeAt(ch, s) >= 26f && (d8 >= 2.2f || d4 >= 2.0f)) fl |= 2;
                // Water / levee edge dropping away below the shoulder.
                if (Near(waterHash, 20f, ex + nx * 7f, ez + nz * 7f, 12f) && (d8 >= 1.6f || d4 >= 1.4f)) fl |= 4;
                return fl;
            }

            // Candidates go into a per-chain list; the per-cell caps and the
            // cell.anchors append happen later in chain order (ApplyAnchors),
            // so the accepted set is identical to sequential generation.
            bool TryAnchor(List<FmAnchor> outList, FmChain ch, int kind, float s, float offset, float slopeMin, float bldRad, float juncRad, bool waterCheck, bool roadCheck, int yawMode, float minDrop, float railLen = 0f, int railVariant = 0,
                float railX0 = 0f, float railY0 = 0f, float railZ0 = 0f, float railX1 = 0f, float railY1 = 0f, float railZ1 = 0f)
            {
                SampleAt(ch, s, out float ex, out float ey, out float ez, out float nx, out float nz, out float dx, out float dz);
                float ax = ex + nx * offset, az = ez + nz * offset;
                int cellId = FmCellIndex(ax, az);
                var cell = _fmCellData[cellId];
                int bcount = cell.buildings.Count;
                bool dense = bcount >= 80, town = bcount >= 40, village = bcount >= 15;
                // tier gates by kind
                if (kind == 0 && !(town || village)) return false;          // streetlights: settled only
                if (kind == 1 && dense) return false;                        // poles: not in dense cores (lights instead)
                if ((kind == 6 || kind == 7) && !town) return false;         // cars/sheds: town only
                if (kind == 5 && !(town || village)) return false;           // avenue trees: settled only
                if (kind == 3 && town) return false;                         // delineators: rural
                if (SlopeY(ax, az) < slopeMin) return false;
                if (juncRad > 0f && Near(juncHash, 20f, ax, az, juncRad)) return false;
                if (bldRad > 0f && Near(bldHash, 20f, ax, az, bldRad)) return false;
                if (waterCheck && Near(waterHash, 20f, ax, az, 2.5f)) return false;
                if (roadCheck && Near(roadHash, 10f, ax, az, 1.0f)) return false;
                float edgeLiftY = Mathf.Max(ey, FmHeightAt(ex, ez) + 0.05f);
                if (minDrop > -100f)
                {
                    float terr6 = FmHeightAt(ex + nx * 6f, ez + nz * 6f);
                    float drop = edgeLiftY - terr6;
                    if (kind == 3)
                    {
                        float head = HeadingChangeAt(ch, s);
                        if (!(drop >= 1.2f || (drop >= 0.5f && head >= 20f))) return false;
                    }
                    else if (kind != 4 && drop < minDrop) return false;
                }
                if (kind == 7 && CountNear(bldHash, 20f, ax, az, 25f) < 3) return false;
                float dropE = Mathf.Max(0.18f, edgeLiftY - FmHeightAt(ex, ez));
                float run = Mathf.Clamp(dropE * 1.15f + 0.25f, 0.4f, 15f);
                float fx2 = ex + nx * run, fz2 = ez + nz * run;
                float footY = Mathf.Min(edgeLiftY - 0.25f, FmHeightAt(fx2, fz2) - 0.45f);
                uint seed = FmHash((uint)(ch.id * 40503) ^ (uint)(s * 10f) ^ (uint)(kind * 7919));
                float yawDeg = yawMode == 0 ? Mathf.Atan2(-nx, -nz) * Mathf.Rad2Deg
                             : yawMode == 2 ? seed % 360u
                             : Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
                if (kind == 6 && (seed & 2u) != 0u) yawDeg += 180f;
                outList.Add(new FmAnchor
                {
                    x = ax, z = az, edgeX = ex, edgeZ = ez, edgeY = ey,
                    footY = footY, run = run, offset = offset,
                    nx = nx, nz = nz, yawDeg = yawDeg, dirX = dx, dirZ = dz,
                    sAlong = s, kind = kind, chainId = ch.id, seed = seed, town = town || village,
                    railLen = railLen, railVariant = railVariant,
                    railP0x = railX0, railP0y = railY0, railP0z = railZ0,
                    railP1x = railX1, railP1y = railY1, railP1z = railZ1
                });
                return true;
            }
            void ApplyAnchors(List<FmAnchor>[] lists)
            {
                for (int ci = 0; ci < lists.Length; ci++)
                {
                    var l = lists[ci];
                    if (l == null) continue;
                    for (int k = 0; k < l.Count; k++)
                    {
                        var a = l[k];
                        int cellId = FmCellIndex(a.x, a.z);
                        int capIdx = cellId * 8 + a.kind;
                        if (capMax[a.kind] > 0 && caps[capIdx] >= capMax[a.kind]) continue;
                        caps[capIdx]++;
                        totalByKind[a.kind]++;
                        _fmCellData[cellId].anchors.Add(a);
                    }
                }
            }

            // ---- railings: contiguous barrier runs on dangerous/high edges ----
            // Scan each road-edge chain every 2.4 m, classify real hazards
            // (high drop, bend outside, water edge), close short gaps, drop
            // stubs, and place continuous imported-barrier segments only there.
            // Rail classification and anchor sampling are independent per
            // chain (read-only hashes/heights), so both passes run in
            // parallel; the merge below restores chain order.
            const float railStep = 2.4f;
            int nChains = _fmChains.Count;
            var railAnchors = new List<FmAnchor>[nChains];
            var railSpansPer = new int[nChains];
            System.Threading.Tasks.Parallel.For(0, nChains, (rci) =>
            {
                var rch = _fmChains[rci];
                if (rch.pts.Count < 2 || rch.length < 8f) return;
                var outList = new List<FmAnchor>();
                railAnchors[rci] = outList;
                int railSpans = 0;
                int ns = Mathf.Max(1, Mathf.FloorToInt(rch.length / railStep) + 1);
                var rflags = new byte[ns];
                var rdrops = new float[ns];
                for (int k = 0; k < ns; k++)
                {
                    float s = Mathf.Min(k * railStep, rch.length);
                    rflags[k] = RailRiskAt(rch, s, out rdrops[k]);
                }
                // Close gaps up to 3 stations (~7 m) between hazardous stretches.
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int k = 1; k < ns - 1; k++)
                    {
                        if (rflags[k] != 0) continue;
                        bool l = false, r = false;
                        for (int j = 1; j <= 3; j++) if (k - j >= 0 && rflags[k - j] != 0) { l = true; break; }
                        for (int j = 1; j <= 3; j++) if (k + j < ns && rflags[k + j] != 0) { r = true; break; }
                        if (l && r)
                        {
                            rflags[k] = 1;
                            rdrops[k] = Mathf.Max(rdrops[Mathf.Max(0, k - 1)], rdrops[Mathf.Min(ns - 1, k + 1)]);
                        }
                    }
                }
                int k0 = 0;
                while (k0 < ns)
                {
                    if (rflags[k0] == 0) { k0++; continue; }
                    int s0 = k0;
                    while (k0 + 1 < ns && rflags[k0 + 1] != 0) k0++;
                    int s1 = k0;
                    int cnt = s1 - s0 + 1;
                    float maxDrop = 0f;
                    for (int q = s0; q <= s1; q++) maxDrop = Mathf.Max(maxDrop, rdrops[q]);
                    // Skip short stubs unless the edge is extremely high.
                    bool keep = cnt >= 5 || (maxDrop >= 8f && cnt >= 3);
                    if (keep)
                    {
                        railSpans++;
                        for (int q = s0; q <= s1; q++)
                        {
                            float s = Mathf.Min(q * railStep, rch.length);
                            // Pieces span [s, s + railStep] between two stations;
                            // drop one that would run past the chain end.
                            if (s < 0.6f || s + railStep > rch.length - 0.1f) continue;
                            SampleAt(rch, s, out float rx, out float ry, out float rz,
                                out float rnx, out float rnz, out float rdx, out float rdz);
                            SampleAt(rch, s + railStep, out float rx1, out float ry1, out float rz1,
                                out float rnx1, out float rnz1, out float rdx1, out float rdz1);
                            bool leftSide = (rdx * rnz - rdz * rnx) > 0f;
                            bool heavy = rdrops[q] >= 6.5f || (rflags[q] & 4) != 0;
                            bool warn = q <= s0 + 1 || q >= s1 - 1 || (rflags[q] & 2) != 0 || (rflags[q] & 4) != 0;
                            // 0 Long_Metal, 1/2 Long yellow L/R, 3 Double_Metal, 4/5 Double yellow L/R
                            int rv = warn
                                ? (heavy ? (leftSide ? 4 : 5) : (leftSide ? 1 : 2))
                                : (heavy ? 3 : 0);
                            // Barrier line follows the road edge 0.72 m outside it:
                            // both ends of this station-to-station piece, so the
                            // next piece starts on the same 3D point.
                            const float railOff = 0.72f;
                            float p0x = rx + rnx * railOff, p0z = rz + rnz * railOff;
                            float p1x = rx1 + rnx1 * railOff, p1z = rz1 + rnz1 * railOff;
                            float pieceLen = Mathf.Sqrt((p1x - p0x) * (p1x - p0x) + (p1z - p0z) * (p1z - p0z));
                            if (pieceLen < 0.25f) continue;
                            TryAnchor(outList, rch, 4, s + railStep * 0.5f, railOff, 0.15f, 0.8f, 5f, false, true, 1, -999f, pieceLen, rv,
                                p0x, ry, p0z, p1x, ry1, p1z);
                        }
                    }
                    k0++;
                }
                railSpansPer[rci] = railSpans;
            });

            var propAnchors = new List<FmAnchor>[nChains];
            System.Threading.Tasks.Parallel.For(0, nChains, (aci) =>
            {
                var ch = _fmChains[aci];
                if (ch.pts.Count < 2 || ch.length < 8f) return;
                var outList = new List<FmAnchor>();
                propAnchors[aci] = outList;
                uint rs = FmHash((uint)(ch.id * 2654435761u + 0x9e3779b9u));
                if (rs == 0u) rs = 1u;
                float Next01()
                {
                    rs ^= rs << 13; rs ^= rs >> 17; rs ^= rs << 5;
                    return (rs & 0xffffffu) / 16777216f;
                }
                bool poleChain = (FmHash((uint)ch.id * 374761393u) % 3u) != 0u;

                // streetlights (town/village, both sides via separate chains)
                { float s = Next01() * 44f; while (s < ch.length) { TryAnchor(outList, ch, 0, s, 1.7f, 0.60f, 2.5f, 8f, true, true, 0, -999f); s += 44f; } }
                // utility poles (one side per road statistically)
                if (poleChain) { float s = Next01() * 42f; while (s < ch.length) { TryAnchor(outList, ch, 1, s, 2.0f, 0.78f, 2.5f, 8f, true, true, 1, -999f); s += 38f + Next01() * 10f; } }
                // delineators (rural drop/bend)
                { float s = Next01() * 25f; while (s < ch.length) { TryAnchor(outList, ch, 3, s, 0.8f, 0.50f, 1.5f, 8f, false, true, 0, 0f); s += 25f; } }
                // warning signs at bend-outside apexes
                {
                    float lastSign = -999f;
                    for (int i = 0; i < ch.pts.Count; i++)
                    {
                        var pt = ch.pts[i];
                        if (!pt.bendOut) continue;
                        if (pt.s - lastSign < 60f) continue;
                        lastSign = pt.s;
                        TryAnchor(outList, ch, 2, pt.s, 2.5f, 0.50f, 2.5f, 12f, false, true, 0, -999f);
                    }
                }
                // avenue trees (settled only)
                { float s = Next01() * 22f; while (s < ch.length) { if (Next01() > 0.3f) TryAnchor(outList, ch, 5, s, 5f + Next01() * 3f, 0.78f, 3.5f, 8f, true, true, 2, -999f); s += 22f; } }
                // parked cars (town only)
                { float s = Next01() * 34f; while (s < ch.length) { if (Next01() > 0.35f) TryAnchor(outList, ch, 6, s, 1.35f, 0.85f, 3.5f, 12f, false, false, 1, -999f); s += 34f + Next01() * 30f; } }
                // bus sheds (town only, sparse)
                { float s = Next01() * 500f; while (s < ch.length) { if (Next01() > 0.35f) TryAnchor(outList, ch, 7, s, 2.8f, 0.78f, 2.0f, 10f, true, true, 0, -999f); s += 500f + Next01() * 400f; } }
            });
            int railSpans = 0;
            for (int i = 0; i < nChains; i++) railSpans += railSpansPer[i];
            ApplyAnchors(railAnchors);
            ApplyAnchors(propAnchors);
            sw.Stop();
            UnityEngine.Debug.Log($"TrackBuilder: fullmap roadside anchors built in {sw.ElapsedMilliseconds} ms chains={_fmChains.Count} junctions={_fmJunctions.Count} lights={totalByKind[0]} poles={totalByKind[1]} signs={totalByKind[2]} delineators={totalByKind[3]} railSegs={totalByKind[4]} railSpans={railSpans} railM={totalByKind[4] * railStep:0} trees={totalByKind[5]} cars={totalByKind[6]} sheds={totalByKind[7]}");
            _fmChains.Clear();
            _fmJunctions.Clear();
        }

        public List<FmPlacement> FullMapPlacementsForCell(int ci, int cz)
        {
            if (_fmCellData == null || ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) return null;
            return _fmCellData[cz * FM_COLS + ci].placements;
        }

        // ---------------- emission (per cell build) ----------------

        static void FmAddBox(List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            Vector3 centre, Vector3 size, Quaternion q, Color32 c)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            var corn = new[]
            {
                new Vector3(-hx, -hy, -hz), new Vector3(hx, -hy, -hz), new Vector3(hx, hy, -hz), new Vector3(-hx, hy, -hz),
                new Vector3(-hx, -hy, hz), new Vector3(hx, -hy, hz), new Vector3(hx, hy, hz), new Vector3(-hx, hy, hz)
            };
            var faces = new (int a, int b, int cc, int d, Vector3 n)[]
            {
                (1, 5, 6, 2, new Vector3(1, 0, 0)), (4, 0, 3, 7, new Vector3(-1, 0, 0)),
                (3, 2, 6, 7, new Vector3(0, 1, 0)), (0, 1, 5, 4, new Vector3(0, -1, 0)),
                (5, 4, 7, 6, new Vector3(0, 0, 1)), (0, 1, 2, 3, new Vector3(0, 0, -1))
            };
            foreach (var f in faces)
            {
                int b = v.Count;
                Vector3 nn = q * f.n;
                var idx = new[] { f.a, f.b, f.cc, f.d };
                for (int k = 0; k < 4; k++)
                {
                    v.Add(centre + q * corn[idx[k]]);
                    nrm.Add(nn);
                    col.Add(c);
                }
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
            }
        }

        static void FmAddBoxCollider(List<Vector3> cv, List<int> ct, Vector3 centre, Vector3 size, Quaternion q)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            var corn = new[]
            {
                new Vector3(-hx, -hy, -hz), new Vector3(hx, -hy, -hz), new Vector3(hx, hy, -hz), new Vector3(-hx, hy, -hz),
                new Vector3(-hx, -hy, hz), new Vector3(hx, -hy, hz), new Vector3(hx, hy, hz), new Vector3(-hx, hy, hz)
            };
            var faces = new[] { (1, 5, 6, 2), (4, 0, 3, 7), (3, 2, 6, 7), (0, 1, 5, 4), (5, 4, 7, 6), (0, 1, 2, 3) };
            int b = cv.Count;
            for (int i = 0; i < 8; i++) cv.Add(centre + q * corn[i]);
            foreach (var f in faces)
            {
                ct.Add(b + f.Item1); ct.Add(b + f.Item2); ct.Add(b + f.Item3);
                ct.Add(b + f.Item1); ct.Add(b + f.Item3); ct.Add(b + f.Item4);
            }
        }

        static void FmAddPrismY(List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            Vector3 basePos, float rBot, float rTop, float height, float yawDeg, int segs, Color32 c)
        {
            float yaw = yawDeg * Mathf.Deg2Rad;
            float cs = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
            Vector3 Rot(float x, float y, float z) => new Vector3(basePos.x + x * cs + z * sn, basePos.y + y, basePos.z - x * sn + z * cs);
            for (int i = 0; i < segs; i++)
            {
                float a0 = (i / (float)segs) * Mathf.PI * 2f, a1 = ((i + 1) / (float)segs) * Mathf.PI * 2f;
                float am = (a0 + a1) * 0.5f;
                Vector3 nrmSide = new Vector3(Mathf.Cos(am) * cs + Mathf.Sin(am) * sn, 0f, -Mathf.Cos(am) * sn + Mathf.Sin(am) * cs).normalized;
                Vector3 p00 = Rot(Mathf.Cos(a0) * rBot, 0f, Mathf.Sin(a0) * rBot);
                Vector3 p10 = Rot(Mathf.Cos(a1) * rBot, 0f, Mathf.Sin(a1) * rBot);
                Vector3 p11 = Rot(Mathf.Cos(a1) * rTop, height, Mathf.Sin(a1) * rTop);
                Vector3 p01 = Rot(Mathf.Cos(a0) * rTop, height, Mathf.Sin(a0) * rTop);
                int b = v.Count;
                v.Add(p00); v.Add(p10); v.Add(p11); v.Add(p01);
                for (int k = 0; k < 4; k++) { nrm.Add(nrmSide); col.Add(c); }
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
            }
            // top cap fan
            int cb = v.Count;
            Vector3 topC = Rot(0f, height, 0f);
            v.Add(topC); nrm.Add(Vector3.up); col.Add(c);
            for (int i = 0; i < segs; i++)
            {
                float a0 = (i / (float)segs) * Mathf.PI * 2f, a1 = ((i + 1) / (float)segs) * Mathf.PI * 2f;
                v.Add(Rot(Mathf.Cos(a0) * rTop, height, Mathf.Sin(a0) * rTop)); nrm.Add(Vector3.up); col.Add(c);
                v.Add(Rot(Mathf.Cos(a1) * rTop, height, Mathf.Sin(a1) * rTop)); nrm.Add(Vector3.up); col.Add(c);
                int bi = cb + 1 + i * 2;
                tris.Add(cb); tris.Add(bi + 1); tris.Add(bi);
            }
        }

        static void FmAddBeam(List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            Vector3 a, Vector3 b, float w, float hgt, Color32 c)
        {
            Vector3 dir = b - a;
            if (dir.sqrMagnitude < 1e-8f) return;
            dir.Normalize();
            Vector3 side = Vector3.Cross(dir, Vector3.up);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.Cross(dir, Vector3.forward);
            side.Normalize();
            Vector3 up2 = Vector3.Cross(side, dir).normalized;
            float hw = w * 0.5f, hh = hgt * 0.5f;
            var corn = new[]
            {
                a - side * hw - up2 * hh, a + side * hw - up2 * hh, a + side * hw + up2 * hh, a - side * hw + up2 * hh,
                b - side * hw - up2 * hh, b + side * hw - up2 * hh, b + side * hw + up2 * hh, b - side * hw + up2 * hh
            };
            var faces = new (int a2, int b2, int c2, int d2, Vector3 n)[]
            {
                (3, 2, 6, 7, up2), (1, 0, 4, 5, -up2), (2, 1, 5, 6, side), (0, 3, 7, 4, -side),
                (7, 6, 5, 4, dir), (0, 1, 2, 3, -dir)
            };
            foreach (var f in faces)
            {
                int bb = v.Count;
                var idx = new[] { f.a2, f.b2, f.c2, f.d2 };
                for (int k = 0; k < 4; k++) { v.Add(corn[idx[k]]); nrm.Add(f.n); col.Add(c); }
                tris.Add(bb); tris.Add(bb + 1); tris.Add(bb + 2);
                tris.Add(bb); tris.Add(bb + 2); tris.Add(bb + 3);
            }
        }

        static void FmAddQuad(List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 nrmq, Color32 c)
        {
            int b = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
            for (int k = 0; k < 4; k++) { nrm.Add(nrmq); col.Add(c); }
            tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
            tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
        }

        void AddFmRoadsideProps(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> ov, List<Vector3> onrm, List<Color32> oc, List<int> ot,
            List<Vector3> colV, List<int> colT, int lod)
        {
            d.placements = new List<FmPlacement>();
            var thProp = FmThemeOf(d);
            if (d.anchors == null || d.anchors.Count == 0) return;
            float invX = n / spanX, invZ = n / spanZ;
            bool detail = lod == 0;
            float TerrY(float x, float z)
                => (x >= x0 && x <= x0 + spanX && z >= z0 && z <= z0 + spanZ)
                    ? FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ)
                    : FmHeightAt(x, z);

            var cPole = FmCol(0.30f, 0.25f, 0.20f);
            var cCross = FmCol(0.22f, 0.17f, 0.12f);
            var cGalv = FmCol(0.38f, 0.40f, 0.42f);
            var cDark = FmCol(0.12f, 0.12f, 0.13f);
            var cYellow = FmCol(0.85f, 0.62f, 0.06f);
            var cWhite = FmCol(0.75f, 0.75f, 0.72f);
            var cRed = FmCol(0.65f, 0.07f, 0.05f);
            var cWood = FmCol(0.28f, 0.19f, 0.11f);
            var cLens = FmCol(0.90f, 0.88f, 0.75f);
            var cBlob = FmCol(0.02f, 0.03f, 0.015f);
            var cRail = FmCol(0.45f, 0.47f, 0.48f);
            var cRailPost = FmCol(0.42f, 0.40f, 0.36f);
            // Full 1:1 real-world scale: roads, cars and roadside props all
            // use real dimensions. Grounding embeds stay in real metres so
            // posts are still buried under the drawn skirt.
            const float Pk = FullMapMapStyle.PropScale;

            void BlobDisc(float cx, float cz, float r)
            {
                int b = ov.Count;
                ov.Add(new Vector3(cx, TerrY(cx, cz) + 0.06f, cz)); onrm.Add(Vector3.up); oc.Add(cBlob);
                for (int i = 0; i < 8; i++)
                {
                    float a = i / 8f * Mathf.PI * 2f;
                    float px = cx + Mathf.Cos(a) * r, pz = cz + Mathf.Sin(a) * r;
                    ov.Add(new Vector3(px, TerrY(px, pz) + 0.04f, pz)); onrm.Add(Vector3.up); oc.Add(cBlob);
                }
                for (int i = 0; i < 8; i++)
                {
                    int i2 = (i + 1) % 8;
                    ot.Add(b); ot.Add(b + 1 + i2); ot.Add(b + 1 + i);
                }
            }

            var prevPoleTips = new Dictionary<int, Vector3[]>();
            var prevPoleS = new Dictionary<int, float>();
            var prevRailTop = new Dictionary<int, Vector3>();
            var prevRailS = new Dictionary<int, float>();

            for (int ai = 0; ai < d.anchors.Count; ai++)
            {
                if (ov.Count > 60000) break;
                var a = d.anchors[ai];
                if (lod == 2 && a.kind != 0 && a.kind != 5) continue;
                if (lod == 1 && a.kind == 3) continue;
                var mapOv = FmMapOverride(d.id, 2, ai);
                if (mapOv != null && mapOv.del == 1) continue;
                float baseAX = a.x, baseAZ = a.z, baseAYaw = a.yawDeg;

                Vector3 edgePt = new Vector3(a.edgeX, a.edgeY, a.edgeZ);
                float edgeLiftY = FmRoadLiftY(edgePt, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                float terrY = TerrY(a.x, a.z);
                // Effective drawn-skirt surface at this offset: mirror
                // EmitSkirtQuad's re-drape (feet buried to the raw grid,
                // run extended when the effective drop needs it) instead of
                // interpolating the load-time stored foot/run, which the
                // emit-time extension can differ from by metres on steep
                // embankments.
                float footX0 = a.edgeX + a.nx * a.run, footZ0 = a.edgeZ + a.nz * a.run;
                float effDrop = edgeLiftY - TerrY(footX0, footZ0);
                float wantRun = Mathf.Clamp(effDrop * 1.3f + 0.5f, a.run, 45f);
                float drawnFootY;
                if (wantRun > a.run + 0.05f)
                {
                    float fx2 = a.edgeX + a.nx * wantRun, fz2 = a.edgeZ + a.nz * wantRun;
                    drawnFootY = Mathf.Min(TerrY(fx2, fz2), FmHeightAt(fx2, fz2)) - 0.40f;
                }
                else drawnFootY = Mathf.Min(a.footY, TerrY(footX0, footZ0) - 0.40f);
                float skirtY = a.offset < wantRun && wantRun > 0.01f ? Mathf.Lerp(edgeLiftY, drawnFootY, a.offset / wantRun) : drawnFootY;
                // A car anchor whose edge lift follows raised terrain far above
                // the road would float over the carriageway (ROADGAP car
                // grounding has allow=0): drop that anchor instead of moving it
                // below the drawn road.
                if (a.kind == 6 && edgeLiftY > a.edgeY + 0.15f) continue;
                float surfY = a.kind == 6 ? edgeLiftY : Mathf.Max(terrY, skirtY);
                float baseSurfY = surfY;
                if (mapOv != null)
                {
                    a.x += mapOv.dx; a.z += mapOv.dz; a.yawDeg += mapOv.dyaw;
                    surfY = TerrY(a.x, a.z) + 0.05f + mapOv.dy;
                }
                // Deep embeds: post geometries extend well below the computed
                // surface point, so skirt-interpolation residuals on steep
                // embankments (up to ~2 m) can never leave a post floating -
                // the extra length is underground and invisible.
                // Avenue-tree embed is reduced but stays large enough to hide
                // skirt-interpolation residuals (OBJGROUND tree float gate:
                // 0.3 m embed left maxFloat 0.47 m > 0.25 m on C1). The others
                // stay deep enough for the same reason.
                float embed = a.kind == 1 ? 2.6f : a.kind == 5 ? 0.75f : a.kind == 6 ? 0.05f : a.kind == 3 ? 2.45f : 2.2f;
                Vector3 basePos = new Vector3(a.x, surfY - embed, a.z);
                Quaternion qYaw = Quaternion.Euler(0f, a.yawDeg, 0f);
                float lenM = 0f;
                bool emitted = true;
                float placeBaseY = surfY - embed;

                switch (a.kind)
                {
                    case 0: // streetlight
                    {
                        if (lod >= 2)
                        {
                            // Far 2D streetlight: thin crossed card (no 3D prism/arm).
                            Color32 cBot = new Color32((byte)(cGalv.r * 0.72f), (byte)(cGalv.g * 0.72f), (byte)(cGalv.b * 0.72f), 255);
                            FmEmitFarCard(ov, onrm, oc, ot, a.x, basePos.y, a.z, 0.11f * Pk, 0.11f * Pk,
                                7.0f * Pk + embed, a.yawDeg, cBot, cGalv);
                            break;
                        }
                        if (lod == 0 && StreetLightFactory.Ensure())
                        {
                            // LOD0 street lights use the Downloads street+light.fbx
                            // model (textured pole, fuse box, arm and lamp head),
                            // emitted into the cell's textured FmTex batch by
                            // AddFmDressing step 4c: no procedural pole here.
                            BlobDisc(a.x, a.z, 1.1f * Pk);
                            break;
                        }
                        FmAddPrismY(ov, onrm, oc, ot, basePos, 0.09f * Pk, 0.07f * Pk, 7.0f * Pk + embed, a.yawDeg, detail ? 6 : 5, cGalv);
                        if (lod < 2)
                        {
                            Vector3 top = new Vector3(a.x, surfY + 6.9f * Pk, a.z);
                            Vector3 headC = new Vector3(a.x - a.nx * 2.0f * Pk, surfY + 7.15f * Pk, a.z - a.nz * 2.0f * Pk);
                            FmAddBeam(ov, onrm, oc, ot, top, headC, 0.07f * Pk, 0.07f * Pk, cGalv);
                            bool lampModel = false;
                            if (_fmDressReady && _fmmLamps != null && _fmmLamps.Length > 0)
                            {
                                var lm = _fmmLamps[a.seed % 2u];
                                if (lm != null && lm.Size.y > 0.01f)
                                {
                                    FmEmitModel(lm, headC + new Vector3(0f, -0.55f * Pk, 0f), a.yawDeg,
                                        new Vector3(0.42f * Pk / Mathf.Max(lm.Size.x, 0.02f), 1.7f * Pk / lm.Size.y, 0.62f * Pk / Mathf.Max(lm.Size.z, 0.02f)),
                                        5, FmCol(0.14f, 0.15f, 0.17f), FmWhite(), ov, onrm, oc, ot);
                                    lampModel = true;
                                }
                            }
                            if (!lampModel)
                                FmAddBox(ov, onrm, oc, ot, headC, new Vector3(0.26f, 0.11f, 0.72f) * Pk, qYaw, cDark);
                            float fx = Mathf.Sin(a.yawDeg * Mathf.Deg2Rad), fz = Mathf.Cos(a.yawDeg * Mathf.Deg2Rad);
                            float sx2 = fz, sz2 = -fx;
                            Vector3 lc = headC + new Vector3(0f, -0.07f * Pk, 0f);
                            FmAddQuad(ov, onrm, oc, ot,
                                lc - new Vector3(sx2, 0f, sz2) * 0.12f * Pk - new Vector3(fx, 0f, fz) * 0.3f * Pk,
                                lc + new Vector3(sx2, 0f, sz2) * 0.12f * Pk - new Vector3(fx, 0f, fz) * 0.3f * Pk,
                                lc + new Vector3(sx2, 0f, sz2) * 0.12f * Pk + new Vector3(fx, 0f, fz) * 0.3f * Pk,
                                lc - new Vector3(sx2, 0f, sz2) * 0.12f * Pk + new Vector3(fx, 0f, fz) * 0.3f * Pk,
                                Vector3.up, cLens);
                        }
                        if (lod < 2) BlobDisc(a.x, a.z, 1.1f * Pk);
                        break;
                    }
                    case 1: // utility pole (+ wires between consecutive same-chain poles)
                    {
                        FmAddPrismY(ov, onrm, oc, ot, basePos, 0.17f * Pk, 0.11f * Pk, 9.5f * Pk + embed, a.yawDeg, detail ? 6 : 5, cPole);
                        float yawR = a.yawDeg * Mathf.Deg2Rad;
                        Vector3 perp = new Vector3(Mathf.Cos(yawR), 0f, -Mathf.Sin(yawR));
                        FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY + 8.3f * Pk, a.z), new Vector3(2.4f, 0.14f, 0.14f) * Pk, qYaw, cCross);
                        if (detail)
                        {
                            FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY + 7.5f * Pk, a.z), new Vector3(1.7f, 0.12f, 0.12f) * Pk, qYaw, cCross);
                            if (a.seed % 6u == 0u)
                                FmAddPrismY(ov, onrm, oc, ot, new Vector3(a.x + perp.x * 0.5f * Pk, surfY + 7.55f * Pk, a.z + perp.z * 0.5f * Pk), 0.32f * Pk, 0.32f * Pk, 0.8f * Pk, 0f, 6, cGalv);
                        }
                        var tips = new[]
                        {
                            new Vector3(a.x - perp.x * 1.0f * Pk, surfY + 8.35f * Pk, a.z - perp.z * 1.0f * Pk),
                            new Vector3(a.x, surfY + 8.45f * Pk, a.z),
                            new Vector3(a.x + perp.x * 1.0f * Pk, surfY + 8.35f * Pk, a.z + perp.z * 1.0f * Pk)
                        };
                        if (prevPoleTips.TryGetValue(a.chainId, out var prevTips) && prevPoleS.TryGetValue(a.chainId, out float ps) && a.sAlong - ps <= 90f)
                        {
                            if (detail) { for (int wi = 0; wi < 3; wi++) FmAddBeam(ov, onrm, oc, ot, prevTips[wi], tips[wi], 0.035f * Pk, 0.035f * Pk, cDark); }
                            else FmAddBeam(ov, onrm, oc, ot, prevTips[1], tips[1], 0.04f * Pk, 0.04f * Pk, cDark);
                        }
                        prevPoleTips[a.chainId] = tips;
                        prevPoleS[a.chainId] = a.sAlong;
                        if (lod < 2) BlobDisc(a.x, a.z, 0.9f * Pk);
                        break;
                    }
                    case 2: // warning / stop / street sign (imported sign model, procedural fallback)
                    {
                        bool signDone = false;
                        if (_fmDressReady && _fmmSigns != null && _fmmSigns.Length >= 3)
                        {
                            int si = (int)(a.seed % 3u);
                            var sm = _fmmSigns[si];
                            if (sm != null && sm.Size.y > 0.01f)
                            {
                                // Imported sign model sits on a thin procedural post
                                // that extends down to surfY-embed so steep-skirt
                                // residuals can never leave it floating visually or
                                // in the grounding audit (baseY = post bottom).
                                float sc = 2.45f * Pk / sm.Size.y;
                                Vector3 sp = new Vector3(a.x, surfY - 0.15f * Pk, a.z);
                                Color32 plate = si == 0 ? FmCol(0.60f, 0.06f, 0.05f) : si == 1 ? FmCol(0.10f, 0.24f, 0.48f) : cYellow;
                                FmEmitModel(sm, sp, a.yawDeg, new Vector3(sc * 1.05f, sc, sc * 1.05f), 4, plate, FmWhite(), ov, onrm, oc, ot);
                                FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY + 0.2f * Pk, a.z), new Vector3(0.07f, 4.8f, 0.07f) * Pk, qYaw, cGalv);
                                placeBaseY = surfY - embed;
                                signDone = true;
                            }
                        }
                        if (!signDone)
                        {
                            FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY + 0.2f * Pk, a.z), new Vector3(0.09f, 4.8f, 0.09f) * Pk, qYaw, cGalv);
                            Vector3 plateC = new Vector3(a.x, surfY + 2.3f * Pk, a.z);
                            FmAddBox(ov, onrm, oc, ot, plateC, new Vector3(0.95f, 0.95f, 0.05f) * Pk, qYaw, cYellow);
                            float fx = Mathf.Sin(a.yawDeg * Mathf.Deg2Rad), fz = Mathf.Cos(a.yawDeg * Mathf.Deg2Rad);
                            Vector3 stripeC = plateC + new Vector3(fx, 0f, fz) * 0.045f * Pk;
                            FmAddBox(ov, onrm, oc, ot, stripeC, new Vector3(0.68f, 0.16f, 0.02f) * Pk, qYaw, cDark);
                        }
                        if (lod < 2) BlobDisc(a.x, a.z, 0.7f * Pk);
                        break;
                    }
                    case 3: // delineator
                    {
                        // Visible part scaled; the 2.445 m below grade stays as
                        // embed so the top never sinks into sloped ground.
                        {
                            float visH = 1.005f * Pk;
                            float hTot = 2.445f + visH;
                            FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY - 2.445f + hTot * 0.5f, a.z), new Vector3(0.12f * Pk, hTot, 0.12f * Pk), qYaw, cWhite);
                        }
                        float fx = Mathf.Sin(a.yawDeg * Mathf.Deg2Rad), fz = Mathf.Cos(a.yawDeg * Mathf.Deg2Rad);
                        float sx2 = fz, sz2 = -fx;
                        Vector3 rc = new Vector3(a.x + fx * 0.07f * Pk, surfY + 0.88f * Pk, a.z + fz * 0.07f * Pk);
                        Vector3 side = new Vector3(sx2, 0f, sz2);
                        FmAddQuad(ov, onrm, oc, ot,
                            rc - side * 0.05f * Pk - Vector3.up * 0.05f * Pk, rc + side * 0.05f * Pk - Vector3.up * 0.05f * Pk,
                            rc + side * 0.05f * Pk + Vector3.up * 0.05f * Pk, rc - side * 0.05f * Pk + Vector3.up * 0.05f * Pk,
                            new Vector3(fx, 0f, fz), cRed);
                        break;
                    }
                    case 4: // railing segment / barrier
                    {
                        lenM = a.railLen;
                        if (lod == 0 && a.railLen > 0.01f && _fmDressReady && RailingBarrierFactory.Ensure())
                        {
                            // Near LOD0: imported FBX barrier meshes are merged
                            // into this cell's textured dressing batch; the
                            // collision wall is built separately below.
                            // Barriers sit at the lifted road-edge height; a
                            // short concrete footing fills any embankment gap
                            // down to the drawn terrain/skirt so they never float.
                            float plinthTop = edgeLiftY - 0.04f;
                            float plinthBot = Mathf.Min(terrY, surfY) - 0.45f;
                            if (plinthTop - plinthBot > 0.22f)
                            {
                                FmAddBox(ov, onrm, oc, ot,
                                    new Vector3(a.x, (plinthTop + plinthBot) * 0.5f, a.z),
                                    new Vector3(0.26f * Pk, plinthTop - plinthBot, 0.22f * Pk), qYaw,
                                    FmCol(0.13f, 0.13f, 0.125f));
                            }
                            placeBaseY = Mathf.Min(edgeLiftY, terrY) - 0.55f;
                            break;
                        }
                        // LOD1 (and LOD0 fallback): procedural post + beam.
                        // The 2.2 m below-grade part stays as embed so the
                        // post bottom never lifts out of the skirt.
                        FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, edgeLiftY - 2.2f + (2.2f + 1.0f * Pk) * 0.5f, a.z), new Vector3(0.15f * Pk, 2.2f + 1.0f * Pk, 0.15f * Pk), qYaw, cRailPost);
                        Vector3 topPt = new Vector3(a.x, edgeLiftY + 0.55f * Pk, a.z);
                        if (prevRailTop.TryGetValue(a.chainId, out var prevTop) && prevRailS.TryGetValue(a.chainId, out float prs) && a.sAlong - prs <= 7.5f)
                        {
                            if (lenM < 0.01f) lenM = a.sAlong - prs;
                            FmAddBeam(ov, onrm, oc, ot, prevTop, topPt, 0.05f * Pk, 0.30f * Pk, cRail);
                            if (lod == 0)
                            {
                                FmAddBeam(ov, onrm, oc, ot, prevTop + new Vector3(0f, -0.19f * Pk, 0f), topPt + new Vector3(0f, -0.19f * Pk, 0f), 0.05f * Pk, 0.30f * Pk, cRail);
                                FmAddBeam(ov, onrm, oc, ot, prevTop + new Vector3(0f, 0.17f * Pk, 0f), topPt + new Vector3(0f, 0.17f * Pk, 0f), 0.05f * Pk, 0.30f * Pk, cRail);
                            }
                        }
                        prevRailTop[a.chainId] = topPt;
                        prevRailS[a.chainId] = a.sAlong;
                        break;
                    }
                    case 5: // avenue tree: emitted as kit tree in AddFmDressing (FmTex batch)
                        emitted = false;
                        break;
                    case 6: // parked car / jeepney (imported models, procedural fallback)
                    {
                        // Match the player car visual scale (CarVisualFactory
                        // CarScale = 1.0): traffic and the player are the same
                        // full-size vehicles.
                        const float ParkedCarScale = 1.0f;
                        bool jeep = a.seed % 6u == 0u;
                        var carCols = new[]
                        {
                            FmCol(0.35f, 0.10f, 0.10f), FmCol(0.10f, 0.17f, 0.42f), FmCol(0.55f, 0.55f, 0.52f),
                            FmCol(0.17f, 0.17f, 0.19f), FmCol(0.42f, 0.34f, 0.20f), FmCol(0.09f, 0.28f, 0.20f),
                            FmCol(0.62f, 0.58f, 0.50f), FmCol(0.25f, 0.09f, 0.28f)
                        };
                        Color32 bodyCol = carCols[a.seed % 8u];
                        Vector3 carC = new Vector3(a.x, surfY, a.z);
                        bool carDone = false;
                        if (_fmDressReady && _fmmCars != null && _fmmCars.Length >= 6)
                        {
                            int ci2 = jeep ? 3 : (int)((a.seed >> 3) % 6u);
                            var cm = _fmmCars[ci2];
                            if (cm != null && cm.Size.x > 0.02f && cm.Size.y > 0.02f && cm.Size.z > 0.05f)
                            {
                                float[] carW = { 1.80f, 1.90f, 1.98f, 2.35f, 2.10f, 1.78f };
                                float[] carL = { 4.45f, 4.60f, 4.95f, 6.40f, 5.40f, 4.10f };
                                float[] carH = { 1.44f, 1.70f, 2.05f, 2.65f, 2.40f, 1.30f };
                                float targetW = (jeep ? 2.05f : carW[ci2]) * ParkedCarScale;
                                float targetLen = (jeep ? 5.20f : carL[ci2]) * ParkedCarScale;
                                float targetH = (jeep ? 2.10f : carH[ci2]) * ParkedCarScale;
                                Vector3 csc = new Vector3(targetW / cm.Size.x, targetH / cm.Size.y, targetLen / cm.Size.z);
                                Vector3 cpos = new Vector3(a.x, surfY - 0.02f, a.z);
                                FmEmitModel(cm, cpos, a.yawDeg, csc, 0, bodyCol, FmWhite(), ov, onrm, oc, ot);
                                placeBaseY = surfY - embed;
                                if (lod == 0 && colV != null && colT != null)
                                    FmAddBoxCollider(colV, colT, carC + new Vector3(0f, targetH * 0.5f, 0f), new Vector3(targetW * 0.95f, targetH, targetLen * 0.95f), qYaw);
                                carDone = true;
                            }
                        }
                        if (!carDone)
                        {
                            if (!jeep)
                            {
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 0.35f, 0f) * ParkedCarScale, new Vector3(1.80f, 0.40f, 4.35f) * ParkedCarScale, qYaw, cDark);
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 0.62f, 0f) * ParkedCarScale, new Vector3(1.75f, 0.55f, 4.30f) * ParkedCarScale, qYaw, bodyCol);
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 1.08f, -0.15f) * ParkedCarScale, new Vector3(1.60f, 0.50f, 2.15f) * ParkedCarScale, qYaw, FmCol(0.07f, 0.09f, 0.12f));
                                Vector3 bodyC = carC + new Vector3(0f, 0.62f, 0f) * ParkedCarScale;
                                if (lod == 0 && colV != null && colT != null)
                                {
                                    FmAddBoxCollider(colV, colT, bodyC, new Vector3(1.75f, 0.55f, 4.30f) * ParkedCarScale, qYaw);
                                    FmAddBoxCollider(colV, colT, carC + new Vector3(0f, 1.08f, -0.15f) * ParkedCarScale, new Vector3(1.60f, 0.50f, 2.15f) * ParkedCarScale, qYaw);
                                }
                            }
                            else
                            {
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 0.30f, 0f) * ParkedCarScale, new Vector3(2.20f, 0.40f, 6.90f) * ParkedCarScale, qYaw, cDark);
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 1.05f, -0.4f) * ParkedCarScale, new Vector3(2.15f, 1.35f, 5.20f) * ParkedCarScale, qYaw, bodyCol);
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 1.35f, 2.55f) * ParkedCarScale, new Vector3(2.0f, 0.70f, 1.50f) * ParkedCarScale, qYaw, bodyCol);
                                FmAddBox(ov, onrm, oc, ot, carC + new Vector3(0f, 1.45f, -0.4f) * ParkedCarScale, new Vector3(2.20f, 0.55f, 5.20f) * ParkedCarScale, qYaw, FmCol(0.07f, 0.09f, 0.12f));
                                if (lod == 0 && colV != null && colT != null)
                                    FmAddBoxCollider(colV, colT, carC + new Vector3(0f, 1.05f, -0.4f) * ParkedCarScale, new Vector3(2.15f, 1.35f, 5.20f) * ParkedCarScale, qYaw);
                            }
                        }
                        break;
                    }
                    case 7: // bus-stop shed
                    {
                        float fx = Mathf.Sin(a.yawDeg * Mathf.Deg2Rad), fz = Mathf.Cos(a.yawDeg * Mathf.Deg2Rad);
                        float sx2 = fz, sz2 = -fx;
                        Vector3 sideV = new Vector3(sx2, 0f, sz2), fwdV = new Vector3(fx, 0f, fz);
                        foreach (float lx in new[] { -1.9f, 1.9f })
                        foreach (float lz in new[] { -0.75f, 0.75f })
                        {
                            Vector3 pc = new Vector3(a.x, surfY - embed, a.z) + sideV * lx * Pk + fwdV * lz * Pk;
                            FmAddPrismY(ov, onrm, oc, ot, pc, 0.06f * Pk, 0.06f * Pk, 2.6f * Pk + embed, a.yawDeg, 5, cWood);
                        }
                        var roofCol = a.seed % 2u == 0u ? FmCol(0.35f, 0.42f, 0.48f) : FmCol(0.45f, 0.22f, 0.14f);
                        FmAddBox(ov, onrm, oc, ot, new Vector3(a.x, surfY + 2.62f * Pk, a.z), new Vector3(4.2f, 0.08f, 1.9f) * Pk, qYaw, roofCol);
                        Vector3 backC = new Vector3(a.x, surfY + 1.5f * Pk, a.z) - fwdV * 0.85f * Pk;
                        FmAddBox(ov, onrm, oc, ot, backC, new Vector3(4.0f, 1.5f, 0.06f) * Pk, qYaw, cWood);
                        Vector3 benchC = new Vector3(a.x, surfY + 0.55f * Pk, a.z) - fwdV * 0.45f * Pk;
                        FmAddBox(ov, onrm, oc, ot, benchC, new Vector3(3.6f, 0.12f, 0.45f) * Pk, qYaw, cWood);
                        if (lod < 2) BlobDisc(a.x, a.z, 2.2f * Pk);
                        break;
                    }
                    default:
                        emitted = false;
                        break;
                }
                if (emitted)
                {
                    d.placements.Add(new FmPlacement
                    {
                        kind = a.kind,
                        pos = new Vector3(a.x, surfY, a.z),
                        yawDeg = a.yawDeg,
                        chainId = a.chainId,
                        sAlong = a.sAlong,
                        town = a.town,
                        lenM = lenM,
                        nx = a.nx, nz = a.nz, offset = a.offset,
                        baseY = placeBaseY
                    });
                    if (lod <= 1)
                    {
                        float bh, br;
                        switch (a.kind)
                        {
                            case 0: bh = 7.5f * Pk + 0.6f; br = 1.6f; break;
                            case 1: bh = 9.5f * Pk + 0.6f; br = 1.4f; break;
                            case 2: bh = 4.8f * Pk + 0.6f; br = 1.2f; break;
                            case 3: bh = 1.6f; br = 1.0f; break;
                            case 4: bh = 1.4f; br = Mathf.Max(1.6f, a.railLen * 0.5f); break;
                            case 5: bh = 15f * Pk + 0.6f; br = 2.2f; break;
                            case 6: bh = 2.2f; br = 2.6f; break;
                            case 7: bh = 2.62f * Pk + 0.5f; br = 1.4f; break;
                            default: bh = 2f; br = 1.5f; break;
                        }
                        FmRecordBaked(d.id, 2, ai, baseAX, baseAZ, baseSurfY + bh * 0.45f, baseAYaw,
                            br, bh, br, br, bh * 0.5f);
                    }
                }
            }

            // Sparse road-works dressing (construction models from Downloads):
            // one cluster per road-bearing cell where theme.roadWorks passes,
            // anchored beside an existing roadside anchor so it never lands on
            // the carriageway. Emitted as negative-chain guardrail-kind
            // placements (lenM=0) so the per-tile object grounding audit still
            // checks every prop as a post.
            if (_fmDressReady && thProp != null && thProp.roadWorks > 0.01f && lod == 0 && d.anchors != null && d.anchors.Count > 0)
            {
                uint wh = FmHash((uint)(d.id * 1597334677u + 0x3d9a7f13u));
                float wr = (wh & 0xffff) / 65535f;
                if (wr < thProp.roadWorks)
                {
                    FmAnchor wa = default; bool haveW = false;
                    for (int ai = 0; ai < d.anchors.Count; ai++)
                    {
                        var aa = d.anchors[ai];
                        if (aa.kind != 2 && aa.kind != 3 && aa.kind != 7 && aa.kind != 0) continue;
                        if (aa.offset > 16f) continue;
                        wa = aa; haveW = true; break;
                    }
                    if (haveW)
                    {
                        float yawR = wa.yawDeg * Mathf.Deg2Rad;
                        Vector3 fwd = new Vector3(Mathf.Sin(yawR), 0f, Mathf.Cos(yawR));
                        Vector3 outN = new Vector3(wa.nx, 0f, wa.nz);
                        Vector3 side = new Vector3(fwd.z, 0f, -fwd.x);
                        var rng = new FmRng(wh | 1u);
                        int propId = 0;
                        void WorkProp(FmModel mdl, Vector3 p, float yaw, Vector3 size, int mode, Color32 paint, Color32 paint2)
                        {
                            if (mdl == null || mdl.Size.y < 0.005f) return;
                            size *= Pk; // small-world prop scale (80% smaller)
                            float ty = TerrY(p.x, p.z);
                            Vector3 bp = new Vector3(p.x, Mathf.Min(ty, FmHeightAt(p.x, p.z)) - 0.05f, p.z);
                            var sc = new Vector3(size.x / Mathf.Max(mdl.Size.x, 0.005f), size.y / mdl.Size.y, size.z / Mathf.Max(mdl.Size.z, 0.005f));
                            FmEmitModel(mdl, bp, yaw, sc, mode, paint, paint2, ov, onrm, oc, ot);
                            d.placements.Add(new FmPlacement
                            {
                                kind = 4,
                                pos = new Vector3(p.x, ty, p.z),
                                yawDeg = yaw,
                                chainId = -100000 - d.id * 16 - propId,
                                sAlong = 0f,
                                town = wa.town,
                                lenM = 0f,
                                nx = wa.nx, nz = wa.nz, offset = wa.offset,
                                baseY = bp.y,
                            });
                            propId++;
                        }
                        Color32 orange = FmCol(0.82f, 0.32f, 0.06f);
                        Color32 white = FmCol(0.82f, 0.80f, 0.74f);
                        Vector3 c0 = new Vector3(wa.x, 0f, wa.z) + (fwd * 4.5f + outN * 1.6f) * Pk;
                        WorkProp(_fmmBarrier, c0, wa.yawDeg, new Vector3(1.5f, 0.85f, 0.45f), 3, orange, white);
                        WorkProp(_fmmFence, c0 + fwd * 2.9f * Pk, wa.yawDeg, new Vector3(1.7f, 1.05f, 0.35f), 3, orange, white);
                        WorkProp(_fmmSideBarrier, c0 - fwd * 1.5f * Pk, wa.yawDeg, new Vector3(1.5f, 0.55f, 0.75f), 3, FmCol(0.62f, 0.60f, 0.56f), white);
                        Vector3 c1 = new Vector3(wa.x, 0f, wa.z) + (fwd * 2.0f + outN * 0.75f) * Pk;
                        WorkProp(_fmmCone, c1, 0f, new Vector3(0.42f, 0.55f, 0.42f), 6, orange, white);
                        WorkProp(_fmmConeRt, c1 + fwd * 1.6f * Pk, 0f, new Vector3(0.46f, 0.60f, 0.46f), 6, orange, white);
                        if (_fmmConeRtBand != null)
                            WorkProp(_fmmConeRtBand, c1 + fwd * 1.6f * Pk, 0f, new Vector3(0.44f, 0.50f, 0.44f), 6, FmCol(0.70f, 0.08f, 0.05f), white);
                        WorkProp(_fmmCone, c1 + (fwd * 3.1f - side * 0.3f) * Pk, 0f, new Vector3(0.42f, 0.55f, 0.42f), 6, orange, white);
                        if (rng.Next() < 0.6f)
                            WorkProp(_fmmBarrier, c0 + (fwd * 1.5f + outN * 0.55f) * Pk, wa.yawDeg, new Vector3(1.3f, 0.7f, 0.4f), 3, orange, white);
                    }
                }
            }
        }
    }
}