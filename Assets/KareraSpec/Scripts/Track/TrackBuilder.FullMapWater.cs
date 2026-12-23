using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    public partial class TrackBuilder
    {
        // Active FullMap instance for cheap per-tick wading queries from the
        // player VehicleController (same partial TrackBuilder, no scene scan).
        public static TrackBuilder ActiveFullMap { get; private set; }

        public struct FmWaterInfo
        {
            public float levelY;
            public float flowX, flowZ; // normalized downstream direction (XZ)
            public float slope;        // water-surface gradient magnitude
        }

        // River/lake look + physics reference constants (kept in one place).
        // Depth is water level minus terrain collider height at a wheel contact.
        public const float FmWaterFordDepthM = 0.72f;   // above this = deep water stall
        public const float FmWaterSampleStep = 15f;     // interior lattice step (m)
        public const float FmWaterBlurSigma = 45f;      // smoothed water-level kernel
        public const float FmWaterBlurRadius = 90f;
        public const float FmWaterEdgeBlendM = 4.0f;    // bank-to-level blend depth
        public const float FmWaterEdgeCell = 20f;

        public bool FullMapWaterReady => _fmWCount > 0;

        // Global water level field built once per FullMap load from the source
        // water triangles: terrain samples inside water polygons are Gaussian-
        // averaged to a smooth local river level, then queried per vertex/tick.
        float[] _fmWX, _fmWZ, _fmWLevel;
        int _fmWCount;
        int _fmWGridW, _fmWGridH;
        int[] _fmWHead, _fmWNext;

        // Source water boundary segments (for soft banks) + 20 m spatial hash.
        List<Vector4> _fmWaterBoundarySegs;
        Vector4[] _fmEdgeSegs;
        int _fmEdgeCount;
        Dictionary<long, List<int>> _fmEdgeGrid;

        sealed class FmEdgeRec
        {
            public int count, a, b;
        }

        // ------------------------------------------------------------------
        // Boundary extraction (called while raw indexed water meshes exist).
        // Edge count == 1 = outer shoreline. Vertices are welded on a 0.5 m
        // grid so tile seams and duplicated triangles do not read as shore.
        // ------------------------------------------------------------------
        void CollectFmWaterBoundary(FmMesh[] rawWater)
        {
            _fmWaterBoundarySegs = new List<Vector4>(4096);
            if (rawWater == null) return;
            var weld = new Dictionary<(int, int, int), int>(65536);
            var vertX = new List<float>(45000);
            var vertZ = new List<float>(45000);
            var edges = new Dictionary<long, FmEdgeRec>(140000);

            void AddEdge(int a, int b)
            {
                if (a == b) return;
                long k = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (!edges.TryGetValue(k, out var rec))
                {
                    rec = new FmEdgeRec { a = a, b = b };
                    edges[k] = rec;
                }
                rec.count++;
            }

            for (int ti = 0; ti < 24; ti++)
            {
                var m = rawWater[ti];
                if (m == null || m.tris == null || m.tris.Length == 0) continue;
                int vc = m.verts.Length / 3;
                var localToGlobal = new int[vc];
                for (int i = 0; i < vc; i++)
                {
                    float x = m.verts[i * 3], y = m.verts[i * 3 + 1], z = m.verts[i * 3 + 2];
                    var key = (Mathf.RoundToInt(x * 2f), Mathf.RoundToInt(y * 2f), Mathf.RoundToInt(z * 2f));
                    if (!weld.TryGetValue(key, out int gid))
                    {
                        gid = vertX.Count;
                        weld[key] = gid;
                        vertX.Add(x);
                        vertZ.Add(z);
                    }
                    localToGlobal[i] = gid;
                }
                var t = m.tris;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    int a = localToGlobal[t[i]], b = localToGlobal[t[i + 1]], c = localToGlobal[t[i + 2]];
                    AddEdge(a, b); AddEdge(b, c); AddEdge(c, a);
                }
            }

            foreach (var kv in edges)
            {
                var r = kv.Value;
                if (r.count != 1) continue;
                _fmWaterBoundarySegs.Add(new Vector4(vertX[r.a], vertZ[r.a], vertX[r.b], vertZ[r.b]));
            }
        }

        static long FmEdgeCellKey(int gx, int gz)
            => ((long)(gx + 100000) << 32) | (uint)(gz + 100000);

        // ------------------------------------------------------------------
        // Build the smoothed water-level field after terrain conform/borders.
        // Samples come from a 15 m lattice inside every source water triangle
        // plus the triangle centroid, so even narrow creeks keep a sample.
        // ------------------------------------------------------------------
        void BuildFmWaterField()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var boundarySegs = _fmWaterBoundarySegs;
            ReleaseFmWaterField();
            _fmWaterBoundarySegs = boundarySegs;

            if (_fmCellData != null)
            {
                var sx = new List<float>(120000);
                var sz = new List<float>(120000);
                var sy = new List<float>(120000);
                float step = FmWaterSampleStep;

                void AddSample(float x, float z)
                {
                    if (x < FM_MIN_X || x > FM_MAX_X || z < FM_MIN_Z || z > FM_MAX_Z) return;
                    sx.Add(x); sz.Add(z); sy.Add(FmHeightAt(x, z));
                }

                for (int id = 0; id < _fmCellData.Length; id++)
                {
                    var d = _fmCellData[id];
                    if (d == null || d.water.Count == 0) continue;
                    var w = d.water;
                    for (int i = 0; i + 8 < w.Count; i += 9)
                    {
                        float ax = w[i], az = w[i + 2];
                        float bx = w[i + 3], bz = w[i + 5];
                        float cx = w[i + 6], cz = w[i + 8];
                        // Centroid guarantees a sample for tiny/narrow triangles.
                        AddSample((ax + bx + cx) / 3f, (az + bz + cz) / 3f);
                        float det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
                        if (Mathf.Abs(det) < 1e-5f) continue;
                        float minx = Mathf.Min(ax, Mathf.Min(bx, cx));
                        float maxx = Mathf.Max(ax, Mathf.Max(bx, cx));
                        float minz = Mathf.Min(az, Mathf.Min(bz, cz));
                        float maxz = Mathf.Max(az, Mathf.Max(bz, cz));
                        float zStart = Mathf.Ceil(minz / step) * step;
                        float xStart = Mathf.Ceil(minx / step) * step;
                        for (float z = zStart; z <= maxz; z += step)
                        {
                            for (float x = xStart; x <= maxx; x += step)
                            {
                                float w0 = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / det;
                                float w1 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
                                float w2 = 1f - w0 - w1;
                                if (w0 > 0.01f && w1 > 0.01f && w2 > 0.01f) AddSample(x, z);
                            }
                        }
                    }
                }

                int n = sx.Count;
                if (n > 0)
                {
                    _fmWCount = n;
                    _fmWX = sx.ToArray();
                    _fmWZ = sz.ToArray();
                    _fmWLevel = new float[n];
                    _fmWNext = new int[n];

                    float cell = FmWaterBlurRadius;
                    _fmWGridW = Mathf.Max(1, Mathf.CeilToInt((FM_MAX_X - FM_MIN_X) / cell) + 2);
                    _fmWGridH = Mathf.Max(1, Mathf.CeilToInt((FM_MAX_Z - FM_MIN_Z) / cell) + 2);
                    _fmWHead = new int[_fmWGridW * _fmWGridH];
                    for (int i = 0; i < _fmWHead.Length; i++) _fmWHead[i] = -1;

                    for (int i = 0; i < n; i++)
                    {
                        int gx = Mathf.Clamp(Mathf.FloorToInt((_fmWX[i] - FM_MIN_X) / cell), 0, _fmWGridW - 1);
                        int gz = Mathf.Clamp(Mathf.FloorToInt((_fmWZ[i] - FM_MIN_Z) / cell), 0, _fmWGridH - 1);
                        int gi = gz * _fmWGridW + gx;
                        _fmWNext[i] = _fmWHead[gi];
                        _fmWHead[gi] = i;
                    }

                    float sigma = FmWaterBlurSigma;
                    float rad = FmWaterBlurRadius;
                    float inv2s2 = 1f / (2f * sigma * sigma);
                    float rad2 = rad * rad;
                    for (int i = 0; i < n; i++)
                    {
                        float x = _fmWX[i], z = _fmWZ[i];
                        int gx = Mathf.Clamp(Mathf.FloorToInt((x - FM_MIN_X) / cell), 0, _fmWGridW - 1);
                        int gz = Mathf.Clamp(Mathf.FloorToInt((z - FM_MIN_Z) / cell), 0, _fmWGridH - 1);
                        float sumW = 0f, sumY = 0f;
                        for (int iz = Mathf.Max(0, gz - 1); iz <= Mathf.Min(_fmWGridH - 1, gz + 1); iz++)
                        {
                            for (int ix = Mathf.Max(0, gx - 1); ix <= Mathf.Min(_fmWGridW - 1, gx + 1); ix++)
                            {
                                for (int j = _fmWHead[iz * _fmWGridW + ix]; j >= 0; j = _fmWNext[j])
                                {
                                    float dx = _fmWX[j] - x, dz = _fmWZ[j] - z;
                                    float d2 = dx * dx + dz * dz;
                                    if (d2 > rad2) continue;
                                    float wt = Mathf.Exp(-d2 * inv2s2);
                                    sumW += wt; sumY += wt * sy[j];
                                }
                            }
                        }
                        _fmWLevel[i] = sumW > 1e-8f ? sumY / sumW : sy[i];

                        float dpt = _fmWLevel[i] - sy[i];
                        if (dpt > 0.05f) { if (dpt <= FmWaterFordDepthM) _fmWaterPassable++; else _fmWaterDeep++; }
                        else _fmWaterDry++;
                        if (dpt > _fmWaterMaxDepth) _fmWaterMaxDepth = dpt;
                    }
                }
                else _fmWCount = 0;
            }
            else _fmWCount = 0;

            // Spatial hash for source shoreline segments (soft banks).
            if (_fmWaterBoundarySegs != null && _fmWaterBoundarySegs.Count > 0)
            {
                _fmEdgeSegs = _fmWaterBoundarySegs.ToArray();
                _fmEdgeCount = _fmEdgeSegs.Length;
                _fmEdgeGrid = new Dictionary<long, List<int>>(_fmEdgeCount * 2);
                float cell = FmWaterEdgeCell;
                for (int i = 0; i < _fmEdgeCount; i++)
                {
                    var s = _fmEdgeSegs[i];
                    float minx = Mathf.Min(s.x, s.z), maxx = Mathf.Max(s.x, s.z);
                    float minz = Mathf.Min(s.y, s.w), maxz = Mathf.Max(s.y, s.w);
                    int gx0 = Mathf.FloorToInt(minx / cell), gx1 = Mathf.FloorToInt(maxx / cell);
                    int gz0 = Mathf.FloorToInt(minz / cell), gz1 = Mathf.FloorToInt(maxz / cell);
                    // Very long boundary segments are rare; cap cell span.
                    if (gx1 - gx0 > 16) gx1 = gx0 + 16;
                    if (gz1 - gz0 > 16) gz1 = gz0 + 16;
                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        for (int gx = gx0; gx <= gx1; gx++)
                        {
                            long key = FmEdgeCellKey(gx, gz);
                            if (!_fmEdgeGrid.TryGetValue(key, out var list))
                            {
                                list = new List<int>(4);
                                _fmEdgeGrid[key] = list;
                            }
                            list.Add(i);
                        }
                    }
                }
            }
            _fmWaterBoundarySegs = null;

            sw.Stop();
            Debug.Log($"TrackBuilder: fullmap water field samples={_fmWCount} shoreSegs={_fmEdgeCount} " +
                      $"passable={_fmWaterPassable} deep={_fmWaterDeep} dry={_fmWaterDry} maxDepth={_fmWaterMaxDepth:0.0}m " +
                      $"summarized in {sw.ElapsedMilliseconds} ms");
        }

        int _fmWaterPassable, _fmWaterDeep, _fmWaterDry;
        float _fmWaterMaxDepth;

        void ReleaseFmWaterField()
        {
            _fmWX = null; _fmWZ = null; _fmWLevel = null;
            _fmWHead = null; _fmWNext = null;
            _fmWCount = 0;
            _fmEdgeSegs = null;
            _fmEdgeGrid = null;
            _fmEdgeCount = 0;
            _fmWaterBoundarySegs = null;
            _fmWaterPassable = _fmWaterDeep = _fmWaterDry = 0;
            _fmWaterMaxDepth = 0f;
        }

        // Smooth water level + normalized downhill flow at a world XZ point.
        bool FmWaterSurfaceAt(float x, float z, out float level, out float flowX, out float flowZ, out float slope)
        {
            level = 0f; flowX = 0f; flowZ = 0f; slope = 0f;
            if (_fmWCount <= 0) return false;
            float cell = FmWaterBlurRadius;
            int gx = Mathf.FloorToInt((x - FM_MIN_X) / cell);
            int gz = Mathf.FloorToInt((z - FM_MIN_Z) / cell);
            if (gx < -1 || gx > _fmWGridW || gz < -1 || gz > _fmWGridH) return false;
            float sigma = FmWaterBlurSigma;
            float rad2 = FmWaterBlurRadius * FmWaterBlurRadius;
            float inv2s2 = 1f / (2f * sigma * sigma);
            float sumW = 0f, sumL = 0f, sumX = 0f, sumXL = 0f, sumZ = 0f, sumZL = 0f;
            for (int iz = Mathf.Max(0, gz - 1); iz <= Mathf.Min(_fmWGridH - 1, gz + 1); iz++)
            {
                for (int ix = Mathf.Max(0, gx - 1); ix <= Mathf.Min(_fmWGridW - 1, gx + 1); ix++)
                {
                    for (int j = _fmWHead[iz * _fmWGridW + ix]; j >= 0; j = _fmWNext[j])
                    {
                        float dx = _fmWX[j] - x, dz = _fmWZ[j] - z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 > rad2) continue;
                        float wt = Mathf.Exp(-d2 * inv2s2);
                        float lj = _fmWLevel[j];
                        sumW += wt; sumL += wt * lj;
                        sumX += wt * dx; sumXL += wt * dx * lj;
                        sumZ += wt * dz; sumZL += wt * dz * lj;
                    }
                }
            }
            if (sumW <= 1e-8f) return false;
            level = sumL / sumW;
            float inv = 1f / (sigma * sigma * sumW);
            // dL/dx = sum(w*(x_j-x)*(L_j-L)) / (sigma^2 * sumW); flow = -grad.
            float gxL = (sumXL - level * sumX) * inv;
            float gzL = (sumZL - level * sumZ) * inv;
            flowX = -gxL; flowZ = -gzL;
            slope = Mathf.Sqrt(flowX * flowX + flowZ * flowZ);
            if (slope > 1e-6f) { flowX /= slope; flowZ /= slope; }
            else { flowX = 0f; flowZ = 0f; slope = 0f; }
            return true;
        }

        static bool FmWaterTriContains(List<float> tris, float x, float z)
        {
            for (int i = 0; i + 8 < tris.Count; i += 9)
            {
                float ax = tris[i], az = tris[i + 2];
                float bx = tris[i + 3], bz = tris[i + 5];
                float cx = tris[i + 6], cz = tris[i + 8];
                float det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
                if (Mathf.Abs(det) < 1e-8f) continue;
                float w0 = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / det;
                float w1 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
                if (w0 >= 0f && w1 >= 0f && w0 + w1 <= 1f) return true;
            }
            return false;
        }

        bool FmWaterContains(float x, float z)
        {
            if (_fmCellData == null) return false;
            int ci = Mathf.Clamp(Mathf.FloorToInt((x - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int cz = Mathf.Clamp(Mathf.FloorToInt((z - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            var d0 = _fmCellData[cz * FM_COLS + ci];
            if (d0 != null && d0.water.Count > 0 && FmWaterTriContains(d0.water, x, z)) return true;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int nx = ci + dx, nz = cz + dz;
                    if (nx < 0 || nz < 0 || nx >= FM_COLS || nz >= FM_ROWS) continue;
                    var d = _fmCellData[nz * FM_COLS + nx];
                    if (d != null && d.water.Count > 0 && FmWaterTriContains(d.water, x, z)) return true;
                }
            }
            return false;
        }

        /// <summary>Physics/diagnostic water lookup: false unless (x,z) is inside a
        /// source water polygon. Depth is computed by the caller from the actual
        /// wheel contact height (so bridges over water never count as wading).</summary>
        public bool QueryFmWaterAt(float x, float z, out FmWaterInfo info)
        {
            info = default;
            if (_fmWCount <= 0 || _fmCellData == null) return false;
            if (!FmWaterContains(x, z)) return false;
            if (!FmWaterSurfaceAt(x, z, out float level, out float fx, out float fz, out float slope)) return false;
            info.levelY = level; info.flowX = fx; info.flowZ = fz; info.slope = slope;
            return true;
        }

        float FmWaterBoundaryDistance(float x, float z)
        {
            if (_fmEdgeGrid == null || _fmEdgeCount == 0) return 1000f;
            float cell = FmWaterEdgeCell;
            int gx = Mathf.FloorToInt(x / cell), gz = Mathf.FloorToInt(z / cell);
            float best2 = 1e12f;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!_fmEdgeGrid.TryGetValue(FmEdgeCellKey(gx + dx, gz + dz), out var list)) continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var s = _fmEdgeSegs[list[k]];
                        float sx = s.x, sz = s.y, ex = s.z, ez = s.w;
                        float vx = ex - sx, vz = ez - sz;
                        float len2 = vx * vx + vz * vz;
                        float t = len2 > 1e-8f ? Mathf.Clamp01(((x - sx) * vx + (z - sz) * vz) / len2) : 0f;
                        float px = sx + vx * t - x, pz = sz + vz * t - z;
                        float d2 = px * px + pz * pz;
                        if (d2 < best2) best2 = d2;
                    }
                }
            }
            return Mathf.Sqrt(best2);
        }

        // ------------------------------------------------------------------
        // Per-cell river/lake mesh (separate transparent renderer).
        // Vertices carry TEXCOORD0 = (flowDirX, flowDirZ, depthMetres, speed01).
        // ------------------------------------------------------------------
        void BuildFmWaterCellMesh(FmCell cell, FmCellData d, float[] gh, int n,
            float x0, float z0, float spanX, float spanZ, int lod)
        {
            if (cell == null || d == null || d.water.Count == 0 || _fmWaterMat == null || _fmWCount <= 0) return;

            float invX = n / spanX, invZ = n / spanZ;
            float x1 = x0 + spanX, z1 = z0 + spanZ;

            // Local road-top grid (3x3 cells, filtered to this cell + 24 m) so
            // the water surface tucks under bridge decks and never paints over
            // the carriageway at a river crossing.
            var rTris = new List<float>(4096);
            const float roadPad = 24f;
            int rci = Mathf.RoundToInt((x0 - FM_MIN_X) / FM_CELL);
            int rcz = Mathf.RoundToInt((z0 - FM_MIN_Z) / FM_CELL);
            if (_fmCellData != null && rci >= 0 && rcz >= 0 && rci < FM_COLS && rcz < FM_ROWS)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int ni = rci + dx, nz = rcz + dz;
                        if (ni < 0 || nz < 0 || ni >= FM_COLS || nz >= FM_ROWS) continue;
                        var nd = _fmCellData[nz * FM_COLS + ni];
                        if (nd == null || nd.roadTop.Count == 0) continue;
                        var rsrc = nd.roadTop;
                        for (int i = 0; i + 8 < rsrc.Count; i += 9)
                        {
                            float minx = Mathf.Min(rsrc[i], Mathf.Min(rsrc[i + 3], rsrc[i + 6]));
                            float maxx = Mathf.Max(rsrc[i], Mathf.Max(rsrc[i + 3], rsrc[i + 6]));
                            float minz = Mathf.Min(rsrc[i + 2], Mathf.Min(rsrc[i + 5], rsrc[i + 8]));
                            float maxz = Mathf.Max(rsrc[i + 2], Mathf.Max(rsrc[i + 5], rsrc[i + 8]));
                            if (maxx < x0 - roadPad || minx > x1 + roadPad || maxz < z0 - roadPad || minz > z1 + roadPad) continue;
                            for (int k = 0; k < 9; k++) rTris.Add(rsrc[i + k]);
                        }
                    }
                }
            }
            int rTriN = rTris.Count / 9;
            List<int>[] rBuckets = null;
            float rgX0 = x0 - roadPad, rgZ0 = z0 - roadPad;
            const float rgStep = 24f;
            int gbx = 0, gbz = 0;
            float[] rBB = null, rMaxY = null;
            if (rTriN > 0)
            {
                var t = rTris;
                rBB = new float[rTriN * 4];
                rMaxY = new float[rTriN];
                for (int k = 0; k < rTriN; k++)
                {
                    int i = k * 9;
                    float mnx = Mathf.Min(t[i], Mathf.Min(t[i + 3], t[i + 6]));
                    float mxx = Mathf.Max(t[i], Mathf.Max(t[i + 3], t[i + 6]));
                    float mnz = Mathf.Min(t[i + 2], Mathf.Min(t[i + 5], t[i + 8]));
                    float mxz = Mathf.Max(t[i + 2], Mathf.Max(t[i + 5], t[i + 8]));
                    int bo = k * 4;
                    rBB[bo] = mnx; rBB[bo + 1] = mxx; rBB[bo + 2] = mnz; rBB[bo + 3] = mxz;
                    rMaxY[k] = Mathf.Max(t[i + 1], Mathf.Max(t[i + 4], t[i + 7]));
                }
                gbx = Mathf.Clamp(Mathf.CeilToInt((x1 + roadPad - rgX0) / rgStep) + 1, 1, 96);
                gbz = Mathf.Clamp(Mathf.CeilToInt((z1 + roadPad - rgZ0) / rgStep) + 1, 1, 96);
                rBuckets = new List<int>[gbx * gbz];
                for (int k = 0; k < rTriN; k++)
                {
                    int bo = k * 4;
                    int bx0 = Mathf.Clamp((int)((rBB[bo] - rgX0) / rgStep), 0, gbx - 1);
                    int bx1 = Mathf.Clamp((int)((rBB[bo + 1] - rgX0) / rgStep), 0, gbx - 1);
                    int bz0 = Mathf.Clamp((int)((rBB[bo + 2] - rgZ0) / rgStep), 0, gbz - 1);
                    int bz1 = Mathf.Clamp((int)((rBB[bo + 3] - rgZ0) / rgStep), 0, gbz - 1);
                    for (int bz = bz0; bz <= bz1; bz++)
                        for (int bx = bx0; bx <= bx1; bx++)
                        {
                            int bi = bz * gbx + bx;
                            if (rBuckets[bi] == null) rBuckets[bi] = new List<int>(4);
                            rBuckets[bi].Add(k);
                        }
                }
            }

            bool NearRoad(float minx, float maxx, float minz, float maxz)
            {
                if (rTriN == 0 || rBuckets == null) return false;
                const float pad = 1.2f;
                float qminx = minx - pad, qmaxx = maxx + pad, qminz = minz - pad, qmaxz = maxz + pad;
                if (qmaxx < rgX0 || qminx > rgX0 + gbx * rgStep || qmaxz < rgZ0 || qminz > rgZ0 + gbz * rgStep) return false;
                int bx0 = Mathf.Clamp((int)((qminx - rgX0) / rgStep), 0, gbx - 1);
                int bx1 = Mathf.Clamp((int)((qmaxx - rgX0) / rgStep), 0, gbx - 1);
                int bz0 = Mathf.Clamp((int)((qminz - rgZ0) / rgStep), 0, gbz - 1);
                int bz1 = Mathf.Clamp((int)((qmaxz - rgZ0) / rgStep), 0, gbz - 1);
                for (int bz = bz0; bz <= bz1; bz++)
                    for (int bx = bx0; bx <= bx1; bx++)
                    {
                        var bk = rBuckets[bz * gbx + bx];
                        if (bk == null) continue;
                        for (int mi = 0; mi < bk.Count; mi++)
                        {
                            int k = bk[mi];
                            int bo = k * 4;
                            if (qmaxx < rBB[bo] || qminx > rBB[bo + 1] || qmaxz < rBB[bo + 2] || qminz > rBB[bo + 3]) continue;
                            return true;
                        }
                    }
                return false;
            }

            float RoadTopAt(float x, float z)
            {
                if (rTriN == 0 || rBuckets == null) return -1e9f;
                if (x < rgX0 || x > rgX0 + gbx * rgStep || z < rgZ0 || z > rgZ0 + gbz * rgStep) return -1e9f;
                int bx = Mathf.Clamp((int)((x - rgX0) / rgStep), 0, gbx - 1);
                int bz = Mathf.Clamp((int)((z - rgZ0) / rgStep), 0, gbz - 1);
                var bk = rBuckets[bz * gbx + bx];
                if (bk == null) return -1e9f;
                float best = -1e9f;
                var t = rTris;
                for (int mi = 0; mi < bk.Count; mi++)
                {
                    int k = bk[mi];
                    int bo = k * 4;
                    if (x < rBB[bo] || x > rBB[bo + 1] || z < rBB[bo + 2] || z > rBB[bo + 3]) continue;
                    int i = k * 9;
                    float ax = t[i], az = t[i + 2];
                    float bxw = t[i + 3], byw = t[i + 5];
                    float cx = t[i + 6], cz = t[i + 8];
                    float det = (byw - cz) * (ax - cx) + (cx - bxw) * (az - cz);
                    if (Mathf.Abs(det) < 1e-7f) continue;
                    float w0 = ((byw - cz) * (x - cx) + (cx - bxw) * (z - cz)) / det;
                    float w1 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
                    float w2 = 1f - w0 - w1;
                    if (w0 < -0.02f || w1 < -0.02f || w2 < -0.02f) continue;
                    float y = w0 * t[i + 1] + w1 * t[i + 4] + w2 * t[i + 7];
                    if (y > best) best = y;
                }
                return best;
            }

            float TerrainAt(float x, float z)
            {
                if (x >= x0 && x <= x1 && z >= z0 && z <= z1)
                    return FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                return FmHeightAt(x, z);
            }

            var wv = new List<Vector3>(2048);
            var wn = new List<Vector3>(2048);
            var wuv = new List<Vector4>(2048);
            var wi = new List<int>(4096);
            var cache = new Dictionary<long, int>(2048);

            int maxVerts = lod == 2 ? 9000 : 26000;
            float baseSplit = lod == 2 ? 26f : 8.5f;
            float nearSplit = lod == 2 ? 12f : 1.6f;
            int maxDepth = lod == 2 ? 4 : 8;

            int GetVert(float x, float z)
            {
                long key = ((long)Mathf.RoundToInt(x * 4f) << 32) | (uint)Mathf.RoundToInt(z * 4f);
                if (cache.TryGetValue(key, out int existing)) return existing;
                float bed = TerrainAt(x, z);
                // Level field is guaranteed inside water; fallback to bed keeps
                // stray spill vertices safe if a cell ever loses its samples.
                if (!FmWaterSurfaceAt(x, z, out float level, out float fx, out float fz, out float slope))
                    level = bed;
                float edgeDist = FmWaterBoundaryDistance(x, z);
                float tEdge = Mathf.Clamp01(edgeDist / FmWaterEdgeBlendM);
                tEdge = tEdge * tEdge * (3f - 2f * tEdge);
                float yEdge = bed + 0.02f;
                float ySurf = Mathf.Min(level, Mathf.Lerp(yEdge, level, tEdge));
                float ry = RoadTopAt(x, z);
                if (ry > -1e8f) ySurf = Mathf.Min(ySurf, ry - 0.30f);
                float depth = Mathf.Max(0f, ySurf - bed);
                float speed01 = Mathf.Clamp01(slope / 0.012f);
                if (slope < 0.0002f) { fx = 0f; fz = 0f; speed01 = 0f; }
                int idx = wv.Count;
                wv.Add(new Vector3(x, ySurf, z));
                wn.Add(Vector3.up);
                wuv.Add(new Vector4(fx, fz, depth, speed01));
                cache[key] = idx;
                return idx;
            }

            void EmitWaterTri(Vector3 p0, Vector3 p1, Vector3 p2, int depth)
            {
                float e01 = (p0.x - p1.x) * (p0.x - p1.x) + (p0.z - p1.z) * (p0.z - p1.z);
                float e12 = (p1.x - p2.x) * (p1.x - p2.x) + (p1.z - p2.z) * (p1.z - p2.z);
                float e20 = (p2.x - p0.x) * (p2.x - p0.x) + (p2.z - p0.z) * (p2.z - p0.z);
                float maxE2 = Mathf.Max(e01, Mathf.Max(e12, e20));
                float minx = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x));
                float maxx = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                float minz = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z));
                float maxz = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                bool near = rTriN > 0 && NearRoad(minx, maxx, minz, maxz);
                float lim = near ? nearSplit : baseSplit;
                if (depth < maxDepth && maxE2 > lim * lim && wv.Count < maxVerts - 96)
                {
                    Vector3 m01 = (p0 + p1) * 0.5f;
                    Vector3 m12 = (p1 + p2) * 0.5f;
                    Vector3 m20 = (p2 + p0) * 0.5f;
                    EmitWaterTri(p0, m01, m20, depth + 1);
                    EmitWaterTri(m01, p1, m12, depth + 1);
                    EmitWaterTri(m20, m12, p2, depth + 1);
                    EmitWaterTri(m01, m12, m20, depth + 1);
                    return;
                }
                int a = GetVert(p0.x, p0.z);
                int b = GetVert(p1.x, p1.z);
                int c = GetVert(p2.x, p2.z);
                if (a == b || b == c || a == c) return;
                if (wuv[a].z <= 0.004f && wuv[b].z <= 0.004f && wuv[c].z <= 0.004f) return;
                wi.Add(a); wi.Add(c); wi.Add(b);
            }

            var src = d.water;
            for (int i = 0; i + 8 < src.Count; i += 9)
            {
                Vector3 p0 = new Vector3(src[i], 0f, src[i + 2]);
                Vector3 p1 = new Vector3(src[i + 3], 0f, src[i + 5]);
                Vector3 p2 = new Vector3(src[i + 6], 0f, src[i + 8]);
                EmitWaterTri(p0, p1, p2, 0);
            }
            if (wv.Count < 3 || wi.Count < 3) return;

            var wm = new Mesh { name = $"FmWater_{d.ci}_{d.cz}_L{lod}" };
            wm.indexFormat = wv.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            wm.SetVertices(wv);
            wm.SetNormals(wn);
            wm.SetUVs(0, wuv);
            wm.SetTriangles(wi, 0);
            wm.RecalculateBounds();
            var wgo = new GameObject($"FmWater_{d.ci}_{d.cz}");
            wgo.transform.SetParent(Root.transform, false);
            wgo.AddComponent<MeshFilter>().sharedMesh = wm;
            var wmr = wgo.AddComponent<MeshRenderer>();
            wmr.sharedMaterial = _fmWaterMat;
            wmr.shadowCastingMode = ShadowCastingMode.Off;
            wmr.receiveShadows = false;
            wmr.lightProbeUsage = LightProbeUsage.Off;
            wmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            cell.waterGo = wgo;
            cell.waterMesh = wm;
            cell.waterRenderer = wmr;
        }
    }
}
