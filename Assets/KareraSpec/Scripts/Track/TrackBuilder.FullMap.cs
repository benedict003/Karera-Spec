using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    // Streamed implementation of the 24-tile TerraPrinter "Full Map" (Quirino,
    // Philippines, 20.8 x 28.2 km at 1:1 real-world scale).
    //
    // Data source: Resources/Data/fullmap.bytes (built offline by
    // Tools/convert_fullmap.js from the 24 3MF tiles). The map is split into a
    // uniform 650 m cell grid (32 x 44 = 1408 cells). Around the player:
    //   - load radius 2300 m, unload radius 2700 m
    //   - LOD0 < 400 m: terrain (20x20), road top + skirts, water, parks,
    //     trails, low-poly buildings; MeshColliders for terrain/roads/buildings
    //   - LOD1 < 900 m: terrain (10x10), overlays + buildings, no colliders
    //   - LOD2 > 900 m: terrain (4x4) only
    // Every visible cell is ONE merged vertex-coloured mesh rendered with the
    // Karera/Lite shader (one draw call per cell, shared material), matching
    // the web research: streamed ring, merged chunks, vertex colours, physics
    // only near the player, no per-frame allocations during streaming.
    public partial class TrackBuilder
    {
        const int FM_COLS = 32;
        const int FM_ROWS = 44;
        const float FM_CELL = 650f;
        const float FM_MIN_X = -10400f;
        const float FM_MAX_X = 10400f;
        const float FM_MIN_Z = -15234.96f;
        const float FM_MAX_Z = 13000f;
        const float FM_LOAD_RADIUS = 4550f;   // big-map sightline ring (fog ends at 4200 m)
        const float FM_UNLOAD_RADIUS = 5000f;
        const float FM_LOD0_ENTER = 400f;
        const float FM_LOD0_EXIT = 470f;
        const float FM_LOD1_ENTER = 900f;
        const float FM_LOD1_EXIT = 1000f;
        const float FM_LOD2_ENTER = 2800f;    // roads/towns/water/buildings out to 2.8 km
        const float FM_LOD2_EXIT = 3000f;

        class FmTile
        {
            public int nx, ny;
            public float x0, z0, dx, dz, yMin, yRange;
            public float[] h;
        }
        class FmMesh
        {
            public float[] verts;
            public int[] tris;
        }
        class FmBuilding
        {
            public float baseY, topY;
            public float[] hull; // world XZ pairs
        }
        class FmCellData
        {
            public int ci, cz, id;
            public float x0, z0, x1, z1;
            public readonly List<float> roadTop = new List<float>();
            public readonly List<float> roadSkirt = new List<float>();
            public readonly List<float> water = new List<float>();
            public readonly List<float> parks = new List<float>();
            public readonly List<float> trails = new List<float>();
            public readonly List<FmBuilding> buildings = new List<FmBuilding>();
        }
        class FmCell
        {
            public int id, ci, cz;
            public int lod = -1;
            public int pendingLod = -1;
            public GameObject go;
            public Mesh mesh;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public GameObject terrainColGo, roadColGo, bldColGo;
            public Mesh terrainColMesh, roadColMesh, bldColMesh;
        }

        FmTile[] _fmTiles;
        FmCellData[] _fmCellData;
        FmCell[] _fmCells;
        Material _fmWorldMat;
        Mesh _fmMarkerMesh;
        Mesh _fmRoadLinesMesh;
        bool _fmReady;
        bool _fmNatureReady;
        NatureSpecies _fmPine, _fmCypress, _fmColumnar, _fmBroadleaf;
        bool _fmDataLoaded;
        float _fmFloorY = 50f;
        Vector3 _fmLastFocus;
        bool _fmHasFocus;
        float _fmNextRefresh;
        readonly List<int> _fmBuildQueue = new List<int>();
        readonly List<float> _fmBuildQueueDist = new List<float>();
        int _fmBoundsCols, _fmBoundsRows;
        static Texture2D _fmDummyTex;

        public bool IsFullMapTrack => _fmReady;
        public float FullMapFloorY => _fmFloorY;
        public bool FullMapContains(Vector3 p) => p.x >= FM_MIN_X - 20f && p.x <= FM_MAX_X + 20f && p.z >= FM_MIN_Z - 20f && p.z <= FM_MAX_Z + 20f;
        public float FullMapHeightAt(Vector3 p) => FmHeightAt(p.x, p.z);
        public float FullMapHeightAt(float x, float z) => FmHeightAt(x, z);

        // Number of loaded / fully detailed cells (diagnostics).
        public int FullMapLoadedCells
        {
            get
            {
                if (_fmCells == null) return 0;
                int n = 0;
                for (int i = 0; i < _fmCells.Length; i++) if (_fmCells[i] != null && _fmCells[i].go != null) n++;
                return n;
            }
        }

        // ------------------------------------------------------------------
        // Build entry (called from TrackBuilder.BuildTrack dispatch)
        // ------------------------------------------------------------------
        TrackProfile BuildFullMapTrack(TrackDef def)
        {
            Profile = TrackProfile.Build(def);
            _sceneryRoadPts.Clear();
            if (Root != null) { Destroy(Root); Root = null; }
            foreach (var m in _mats) if (m != null) Destroy(m);
            _mats.Clear();
            _terrainCol = null;
            _baseH = null; _baseNat = null; _baseNear = null; _baseRock = null;

            Root = new GameObject($"Track_{def.id}");
            Root.transform.SetParent(transform, false);

            _fmWorldMat = MatUtil.CreateLite(Color.white);
            _fmWorldMat.name = "FullMapWorld";
            _fmWorldMat.enableInstancing = false;
            if (_fmWorldMat.HasProperty("_Cull")) _fmWorldMat.SetInt("_Cull", (int)CullMode.Off);
            if (_fmWorldMat.HasProperty("_FillLight")) _fmWorldMat.SetFloat("_FillLight", 0.14f);
            _mats.Add(_fmWorldMat);

            LoadFullMapData();
            InitFullMapNature();
            _fmReady = true;
            var spawn = Profile.FrameAt(0f).Position;
            _fmLastFocus = spawn;
            _fmHasFocus = true;
            _fmNextRefresh = 0f;
            FullMapSnap(spawn);
            BuildFullMapStartFinish();
            BuildFullMapRoadLines();
            BuildLightingProbes();
            int roadTris = 0, blds = 0, load = 0;
            for (int i = 0; i < _fmCellData.Length; i++)
            {
                roadTris += _fmCellData[i].roadTop.Count / 9;
                blds += _fmCellData[i].buildings.Count;
                if (_fmCells[i] != null) load++;
            }
            UnityEngine.Debug.Log($"TrackBuilder: {def.id} fullmap 24 tiles, cells {FM_COLS}x{FM_ROWS}, roadTris={roadTris} buildings={blds} floorY={_fmFloorY:0.0} preloaded={load}");
            return Profile;
        }

        public void ReleaseFullMap()
        {
            _fmReady = false;
            if (_fmCells != null)
            {
                for (int i = 0; i < _fmCells.Length; i++) ClearFmCell(_fmCells[i], true);
                _fmCells = null;
            }
            _fmCellData = null;
            _fmTiles = null;
            _fmDataLoaded = false;
            if (_fmMarkerMesh != null) { DestroyFmObj(_fmMarkerMesh, false); _fmMarkerMesh = null; }
            if (_fmRoadLinesMesh != null) { DestroyFmObj(_fmRoadLinesMesh, false); _fmRoadLinesMesh = null; }
            _fmWorldMat = null;
            _fmBuildQueue.Clear();
            _fmBuildQueueDist.Clear();
            _fmHasFocus = false;
        }

        void InitFullMapNature()
        {
            _fmNatureReady = false;
            try
            {
                NaturePackFactory.Ensure();
                _fmPine = NaturePackFactory.Get("pine");
                _fmCypress = NaturePackFactory.Get("cypress");
                _fmColumnar = NaturePackFactory.Get("columnar");
                _fmBroadleaf = NaturePackFactory.Get("broadleaf");
                _fmNatureReady = _fmPine != null && _fmCypress != null && _fmColumnar != null && _fmBroadleaf != null;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"TrackBuilder: fullmap nature init failed: {e.Message}");
                _fmNatureReady = false;
            }
        }

        // ------------------------------------------------------------------
        // Binary load + spatial bucketing
        // ------------------------------------------------------------------
        static int FmCellIndex(float wx, float wz)
        {
            int ci = Mathf.Clamp(Mathf.FloorToInt((wx - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int cz = Mathf.Clamp(Mathf.FloorToInt((wz - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            return cz * FM_COLS + ci;
        }

        void LoadFullMapData()
        {
            if (!_fmDataLoaded)
            {
                _fmTiles = new FmTile[24];
                _fmCellData = new FmCellData[FM_COLS * FM_ROWS];
                for (int cz = 0; cz < FM_ROWS; cz++)
                {
                    for (int ci = 0; ci < FM_COLS; ci++)
                    {
                        int id = cz * FM_COLS + ci;
                        float x0 = FM_MIN_X + ci * FM_CELL;
                        float z0 = FM_MIN_Z + cz * FM_CELL;
                        _fmCellData[id] = new FmCellData
                        {
                            id = id, ci = ci, cz = cz,
                            x0 = x0, x1 = Mathf.Min(x0 + FM_CELL, FM_MAX_X),
                            z0 = z0, z1 = Mathf.Min(z0 + FM_CELL, FM_MAX_Z),
                        };
                    }
                }
                var ta = Resources.Load<TextAsset>("Data/fullmap");
                if (ta == null)
                {
                    UnityEngine.Debug.LogError("TrackBuilder: Resources/Data/fullmap.bytes missing!");
                }
                else
                {
                    using (var br = new BinaryReader(new MemoryStream(ta.bytes)))
                    {
                        byte[] magic = br.ReadBytes(4);
                        string ms = Encoding.ASCII.GetString(magic);
                        int ver = br.ReadInt32();
                        int tileCount = br.ReadInt32();
                        if (ms != "KFM1" || ver != 2 || tileCount != 24)
                            UnityEngine.Debug.LogError($"TrackBuilder: fullmap header/version mismatch (magic={ms} ver={ver} tiles={tileCount})");
                        for (int ti = 0; ti < 24; ti++)
                        {
                            var t = new FmTile
                            {
                                nx = br.ReadInt32(), ny = br.ReadInt32(),
                                x0 = br.ReadSingle(), z0 = br.ReadSingle(),
                                dx = br.ReadSingle(), dz = br.ReadSingle(),
                                yMin = br.ReadSingle(), yRange = br.ReadSingle(),
                            };
                            int hc = t.nx * t.ny;
                            t.h = new float[hc];
                            for (int i = 0; i < hc; i++) t.h[i] = t.yMin + br.ReadUInt16() / 65535f * t.yRange;
                            _fmTiles[ti] = t;
                            // Skip the 4 overlay layers (verts float3 + u32 tris) and buildings.
                            for (int l = 0; l < 4; l++)
                            {
                                int vc = br.ReadInt32(), tc = br.ReadInt32();
                                br.BaseStream.Position += (long)vc * 12L + (long)tc * 12L;
                            }
                            int bCount = br.ReadInt32();
                            for (int bi = 0; bi < bCount; bi++)
                            {
                                br.BaseStream.Position += 8L;
                                int hn = br.ReadByte();
                                br.BaseStream.Position += (long)hn * 8L;
                            }
                        }
                        // Terrain stats for floor / bounds.
                        float minH = float.MaxValue, maxH = float.MinValue;
                        for (int ti = 0; ti < 24; ti++)
                        {
                            var t = _fmTiles[ti];
                            if (t == null) continue;
                            for (int i = 0; i < t.h.Length; i++)
                            {
                                if (t.h[i] < minH) minH = t.h[i];
                                if (t.h[i] > maxH) maxH = t.h[i];
                            }
                        }
                        _fmFloorY = (minH < 1e8f ? minH : 50f) - 40f;
                        // Re-read layers/buildings from the same stream: our
                        // converter writes each tile's layers BEFORE the next
                        // tile's terrain, so the second loop cannot just read
                        // after all terrains. Reopen and parse sequentially.
                    }
                    // Sequential parse: terrain + layers + buildings per tile.
                    using (var br = new BinaryReader(new MemoryStream(ta.bytes)))
                    {
                        br.ReadBytes(4); br.ReadInt32(); br.ReadInt32();
                        for (int ti = 0; ti < 24; ti++)
                        {
                            var t = _fmTiles[ti];
                            // skip terrain block already loaded
                            br.ReadInt32(); br.ReadInt32();
                            br.ReadSingle(); br.ReadSingle(); br.ReadSingle(); br.ReadSingle(); br.ReadSingle(); br.ReadSingle();
                            br.BaseStream.Position += (long)t.nx * t.ny * 2;
                            var roads = ReadFmMesh(br);
                            var water = ReadFmMesh(br);
                            var parks = ReadFmMesh(br);
                            var trails = ReadFmMesh(br);
                            int bCount = br.ReadInt32();
                            var blds = new FmBuilding[bCount];
                            for (int bi = 0; bi < bCount; bi++)
                            {
                                var b = new FmBuilding { baseY = br.ReadSingle(), topY = br.ReadSingle() };
                                int hn = br.ReadByte();
                                b.hull = new float[hn * 2];
                                for (int k = 0; k < hn * 2; k++) b.hull[k] = br.ReadSingle();
                                blds[bi] = b;
                            }
                            BucketFmTile(t, roads, water, parks, trails, blds);
                        }
                    }
                }
                _fmDataLoaded = true;
            }
            _fmCells = new FmCell[FM_COLS * FM_ROWS];
        }

        static FmMesh ReadFmMesh(BinaryReader br)
        {
            int vc = br.ReadInt32(), tc = br.ReadInt32();
            var m = new FmMesh { verts = new float[vc * 3], tris = new int[tc * 3] };
            for (int i = 0; i < m.verts.Length; i++) m.verts[i] = br.ReadSingle();
            for (int i = 0; i < m.tris.Length; i++) m.tris[i] = br.ReadInt32();
            return m;
        }

        void BucketFmTile(FmTile tile, FmMesh roads, FmMesh water, FmMesh parks, FmMesh trails, FmBuilding[] blds)
        {
            BucketLayerTriangles(roads, 0);
            BucketRoadSkirts(tile, roads);
            BucketLayerTriangles(water, 1);
            BucketLayerTriangles(parks, 2);
            BucketLayerTriangles(trails, 3);
            for (int i = 0; i < blds.Length; i++)
            {
                var b = blds[i];
                int hn = b.hull.Length / 2;
                float cx = 0f, cz = 0f;
                for (int k = 0; k < hn; k++) { cx += b.hull[k * 2]; cz += b.hull[k * 2 + 1]; }
                if (hn > 0) { cx /= hn; cz /= hn; }
                int id = FmCellIndex(cx, cz);
                _fmCellData[id].buildings.Add(b);
            }
        }

        // layer: 0 roads, 1 water, 2 parks, 3 trails
        void BucketLayerTriangles(FmMesh m, int layer)
        {
            if (m == null || m.tris == null) return;
            var v = m.verts;
            var t = m.tris;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                int a = t[i] * 3, b = t[i + 1] * 3, c = t[i + 2] * 3;
                float ax = v[a], ay = v[a + 1], az = v[a + 2];
                float bx = v[b], by = v[b + 1], bz = v[b + 2];
                float cx = v[c], cy = v[c + 1], cz = v[c + 2];
                int id = FmCellIndex((ax + bx + cx) / 3f, (az + bz + cz) / 3f);
                List<float> dst;
                switch (layer)
                {
                    case 0: dst = _fmCellData[id].roadTop; break;
                    case 1: dst = _fmCellData[id].water; break;
                    case 2: dst = _fmCellData[id].parks; break;
                    default: dst = _fmCellData[id].trails; break;
                }
                dst.Add(ax); dst.Add(ay); dst.Add(az);
                dst.Add(bx); dst.Add(by); dst.Add(bz);
                dst.Add(cx); dst.Add(cy); dst.Add(cz);
            }
        }

        struct FmEdgeInfo { public byte count; public float cx, cz; }
        void BucketRoadSkirts(FmTile tile, FmMesh roads)
        {
            if (roads == null || roads.tris == null) return;
            var v = roads.verts;
            var t = roads.tris;
            int tc = t.Length / 3;
            if (tc == 0) return;
            // Boundary edges of the welded road top mesh get a sloped earth
            // embankment out to the terrain (the tile roads float above the
            // coarse 30 m DEM grid in places; a sloping green bank hides that
            // and reads like a real benched road instead of a dark vertical wall).
            var edges = new Dictionary<ulong, FmEdgeInfo>();
            for (int i = 0; i < t.Length; i += 3)
            {
                int a = t[i], b = t[i + 1], c = t[i + 2];
                float tcx = (v[a * 3] + v[b * 3] + v[c * 3]) / 3f;
                float tcz = (v[a * 3 + 2] + v[b * 3 + 2] + v[c * 3 + 2]) / 3f;
                BumpEdge(edges, a, b, tcx, tcz); BumpEdge(edges, b, c, tcx, tcz); BumpEdge(edges, c, a, tcx, tcz);
            }
            for (int i = 0; i < t.Length; i += 3)
            {
                int a = t[i], b = t[i + 1], c = t[i + 2];
                AddSkirtEdge(edges, a, b, v);
                AddSkirtEdge(edges, b, c, v);
                AddSkirtEdge(edges, c, a, v);
            }
        }
        static void BumpEdge(Dictionary<ulong, FmEdgeInfo> d, int a, int b, float cx, float cz)
        {
            ulong k = a < b ? ((ulong)(uint)a << 32 | (uint)b) : ((ulong)(uint)b << 32 | (uint)a);
            FmEdgeInfo e;
            if (d.TryGetValue(k, out e)) { e.count++; d[k] = e; }
            else d[k] = new FmEdgeInfo { count = 1, cx = cx, cz = cz };
        }
        void AddSkirtEdge(Dictionary<ulong, FmEdgeInfo> edges, int a, int b, float[] v)
        {
            ulong k = a < b ? ((ulong)(uint)a << 32 | (uint)b) : ((ulong)(uint)b << 32 | (uint)a);
            FmEdgeInfo info;
            if (!edges.TryGetValue(k, out info) || info.count != 1) return;
            float ax = v[a * 3], ay = v[a * 3 + 1], az = v[a * 3 + 2];
            float bx = v[b * 3], by = v[b * 3 + 1], bz = v[b * 3 + 2];
            float mx = (ax + bx) * 0.5f, mz = (az + bz) * 0.5f;
            float ox = mx - info.cx, oz = mz - info.cz;
            float ol = Mathf.Sqrt(ox * ox + oz * oz);
            if (ol < 1e-4f) return;
            ox /= ol; oz /= ol;
            float ta = FmHeightAt(ax, az), tb = FmHeightAt(bx, bz);
            // Skirt tops must meet the LIFTED road edge the renderer draws:
            // lift both ends to the same bilinear reference the road lift
            // uses (_fmReady is not set yet during bucketing, so FmHeightAt
            // is the tile DEM directly) instead of the source Y.
            ay = Mathf.Max(ay, ta + 0.18f);
            by = Mathf.Max(by, tb + 0.18f);
            float drop = Mathf.Max(0.35f, Mathf.Max(ay - ta, by - tb));
            float run = Mathf.Clamp(drop * 1.15f + 0.25f, 0.4f, 15f);
            float a2x = ax + ox * run, a2z = az + oz * run;
            float b2x = bx + ox * run, b2z = bz + oz * run;
            float a2y = Mathf.Min(ay - 0.25f, FmHeightAt(a2x, a2z) - 0.45f);
            float b2y = Mathf.Min(by - 0.25f, FmHeightAt(b2x, b2z) - 0.45f);
            int id = FmCellIndex(mx, mz);
            var dst = _fmCellData[id].roadSkirt;
            // sloped bank: top A, top B, outer B / top A, outer B, outer A
            dst.Add(ax); dst.Add(ay); dst.Add(az);
            dst.Add(bx); dst.Add(by); dst.Add(bz);
            dst.Add(b2x); dst.Add(b2y); dst.Add(b2z);
            dst.Add(ax); dst.Add(ay); dst.Add(az);
            dst.Add(b2x); dst.Add(b2y); dst.Add(b2z);
            dst.Add(a2x); dst.Add(a2y); dst.Add(a2z);
        }

        // ------------------------------------------------------------------
        // Terrain height sampling
        // ------------------------------------------------------------------
        public float FmHeightAt(float wx, float wz)
        {
            if (_fmTiles == null) return _fmFloorY + 40f;
            if (wx < FM_MIN_X || wx > FM_MAX_X || wz < FM_MIN_Z || wz > FM_MAX_Z) return _fmFloorY + 40f;
            int col = Mathf.Clamp(Mathf.FloorToInt((wx - FM_MIN_X) / 5200f), 0, 3);
            int row;
            if (wz >= -13000f) row = Mathf.Clamp(Mathf.FloorToInt((13000f - wz) / 5200f), 0, 4);
            else row = 5;
            var t = _fmTiles[row * 4 + col];
            if (t == null) return _fmFloorY + 40f;
            float fx = (wx - t.x0) / t.dx;
            float fz = (wz - t.z0) / t.dz;
            fx = Mathf.Clamp(fx, 0f, t.nx - 1.001f);
            fz = Mathf.Clamp(fz, 0f, t.ny - 1.001f);
            int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz);
            float tx = fx - ix, tz = fz - iz;
            int a = iz * t.nx + ix;
            float h00 = t.h[a], h10 = t.h[a + 1], h01 = t.h[a + t.nx], h11 = t.h[a + t.nx + 1];
            return (h00 + (h10 - h00) * tx) + ((h01 + (h11 - h01) * tx) - (h00 + (h10 - h00) * tx)) * tz;
        }

        // Height of a cell's rendered terrain mesh (matches the exact triangle
        // split used when generating the mesh) -> overlays/roads/buildings sit
        // precisely on the visual terrain surface.
        static float FmGridHeight(float[] gh, int n, float fx, float fz)
        {
            fx = Mathf.Clamp(fx, 0f, n - 0.0001f);
            fz = Mathf.Clamp(fz, 0f, n - 0.0001f);
            int ix = (int)fx, iz = (int)fz;
            float tx = fx - ix, tz = fz - iz;
            int s = n + 1;
            float h00 = gh[iz * s + ix], h10 = gh[iz * s + ix + 1];
            float h01 = gh[(iz + 1) * s + ix], h11 = gh[(iz + 1) * s + ix + 1];
            if (tx >= tz) return h00 + (h10 - h00) * tx + (h11 - h10) * tz;
            return h00 + (h01 - h00) * tz + (h11 - h01) * tx;
        }

        // ------------------------------------------------------------------
        // Streaming / LOD cells
        // ------------------------------------------------------------------
        public void FullMapTick(Vector3 focus)
        {
            if (!_fmReady || _fmCells == null) return;
            float moveSq = _fmHasFocus ? (focus - _fmLastFocus).sqrMagnitude : float.MaxValue;
            float now = Time.unscaledTime;
            if (_fmHasFocus && moveSq < 225f && now < _fmNextRefresh && _fmBuildQueue.Count == 0) return;
            _fmLastFocus = focus;
            _fmHasFocus = true;
            if (moveSq >= 225f || now >= _fmNextRefresh)
            {
                _fmNextRefresh = now + 0.2f;
                RefreshFullMapDesired(focus);
            }
            ProcessFullMapQueue(2, 2.5f);
        }

        // Immediately build cells near a teleport/respawn position (colliders included).
        public void FullMapSnap(Vector3 focus)
        {
            if (!_fmReady || _fmCells == null) return;
            _fmLastFocus = focus;
            _fmHasFocus = true;
            _fmNextRefresh = 0f;
            RefreshFullMapDesired(focus);
            // Build the nearest cells synchronously so the car never spawns on
            // a missing road/terrain collider.
            while (_fmBuildQueue.Count > 0)
            {
                int bestK = 0; float bestD = float.MaxValue;
                for (int i = 0; i < _fmBuildQueue.Count; i++)
                    if (_fmBuildQueueDist[i] < bestD) { bestD = _fmBuildQueueDist[i]; bestK = i; }
                if (bestD > 1400f) break; // the rest streams in during the countdown
                int id = _fmBuildQueue[bestK];
                _fmBuildQueue.RemoveAt(bestK); _fmBuildQueueDist.RemoveAt(bestK);
                ApplyFmCellBuild(id, true);
            }
            // Drop the remaining preload entries; FullMapTick will pick them up.
            _fmBuildQueue.Clear(); _fmBuildQueueDist.Clear();
            for (int i = 0; i < _fmCells.Length; i++)
            {
                var c = _fmCells[i];
                if (c != null) c.pendingLod = -1;
            }
            Physics.SyncTransforms();
        }

        void RefreshFullMapDesired(Vector3 focus)
        {
            // Unload far existing cells.
            for (int i = 0; i < _fmCells.Length; i++)
            {
                var c = _fmCells[i];
                if (c == null) continue;
                var d = _fmCellData[i];
                float dist = FmRectDistance(focus, d.x0, d.z0, d.x1, d.z1);
                if (dist > FM_UNLOAD_RADIUS)
                {
                    ClearFmCell(c, false);
                    _fmCells[i] = null;
                }
            }
            _fmBuildQueue.Clear();
            _fmBuildQueueDist.Clear();
            for (int i = 0; i < _fmCells.Length; i++) if (_fmCells[i] != null) _fmCells[i].pendingLod = -1;
            int pc = Mathf.Clamp(Mathf.FloorToInt((focus.x - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int pz = Mathf.Clamp(Mathf.FloorToInt((focus.z - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            for (int cz = pz - 8; cz <= pz + 8; cz++)
            {
                if (cz < 0 || cz >= FM_ROWS) continue;
                for (int ci = pc - 8; ci <= pc + 8; ci++)
                {
                    if (ci < 0 || ci >= FM_COLS) continue;
                    int id = cz * FM_COLS + ci;
                    var d = _fmCellData[id];
                    float dist = FmRectDistance(focus, d.x0, d.z0, d.x1, d.z1);
                    if (dist > FM_LOAD_RADIUS) continue;
                    var cell = _fmCells[id];
                    int target;
                    if (cell == null)
                    {
                        target = dist < FM_LOD0_ENTER ? 0 : dist < FM_LOD1_ENTER ? 1 : dist < FM_LOD2_ENTER ? 2 : 3;
                    }
                    else
                    {
                        target = cell.lod;
                        if (target == 3 && dist < FM_LOD2_ENTER) target = 2;
                        if (target == 2 && dist < FM_LOD1_ENTER) target = 1;
                        if (target == 1 && dist < FM_LOD0_ENTER) target = 0;
                        if (target == 0 && dist > FM_LOD0_EXIT) target = 1;
                        if (target == 1 && dist > FM_LOD1_EXIT) target = 2;
                        if (target == 2 && dist > FM_LOD2_EXIT) target = 3;
                    }
                    if (cell == null || target != cell.lod)
                    {
                        if (cell != null) cell.pendingLod = target;
                        InsertFmQueue(id, dist);
                    }
                }
            }
        }

        void InsertFmQueue(int id, float dist)
        {
            // Small ring: insertion-sorted queue, nearest first.
            int i = 0;
            while (i < _fmBuildQueueDist.Count && _fmBuildQueueDist[i] <= dist) i++;
            _fmBuildQueue.Insert(i, id);
            _fmBuildQueueDist.Insert(i, dist);
        }

        void ProcessFullMapQueue(int maxCells, float maxMs)
        {
            if (_fmBuildQueue.Count == 0) return;
            var sw = Stopwatch.StartNew();
            int done = 0;
            while (_fmBuildQueue.Count > 0 && done < maxCells && sw.Elapsed.TotalMilliseconds < maxMs)
            {
                int id = _fmBuildQueue[0];
                _fmBuildQueue.RemoveAt(0);
                _fmBuildQueueDist.RemoveAt(0);
                ApplyFmCellBuild(id, false);
                done++;
            }
        }

        void ApplyFmCellBuild(int id, bool immediate)
        {
            var d = _fmCellData[id];
            var cell = _fmCells[id];
            int target = cell == null ? 3 : (cell.pendingLod >= 0 ? cell.pendingLod : cell.lod);
            if (cell == null)
            {
                float dist = FmRectDistance(_fmLastFocus, d.x0, d.z0, d.x1, d.z1);
                target = dist < FM_LOD0_ENTER ? 0 : dist < FM_LOD1_ENTER ? 1 : dist < FM_LOD2_ENTER ? 2 : 3;
            }
            // Recompute from current focus if the player moved while queued.
            float distNow = FmRectDistance(_fmLastFocus, d.x0, d.z0, d.x1, d.z1);
            if (distNow > FM_LOAD_RADIUS && !immediate)
            {
                if (cell != null) cell.pendingLod = -1;
                return;
            }
            if (cell != null && cell.lod == target) { cell.pendingLod = -1; return; }
            BuildFmCellMesh(d, cell, target);
        }

        static float FmRectDistance(Vector3 p, float x0, float z0, float x1, float z1)
        {
            float dx = p.x < x0 ? x0 - p.x : (p.x > x1 ? p.x - x1 : 0f);
            float dz = p.z < z0 ? z0 - p.z : (p.z > z1 ? p.z - z1 : 0f);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        void ClearFmCell(FmCell cell, bool immediate)
        {
            if (cell == null) return;
            if (cell.go != null) DestroyFmObj(cell.go, immediate);
            if (cell.mesh != null) DestroyFmObj(cell.mesh, immediate);
            if (cell.terrainColGo != null) DestroyFmObj(cell.terrainColGo, immediate);
            if (cell.roadColGo != null) DestroyFmObj(cell.roadColGo, immediate);
            if (cell.bldColGo != null) DestroyFmObj(cell.bldColGo, immediate);
            if (cell.terrainColMesh != null) DestroyFmObj(cell.terrainColMesh, immediate);
            if (cell.roadColMesh != null) DestroyFmObj(cell.roadColMesh, immediate);
            if (cell.bldColMesh != null) DestroyFmObj(cell.bldColMesh, immediate);
            cell.go = null; cell.mesh = null; cell.filter = null; cell.renderer = null;
            cell.terrainColGo = null; cell.roadColGo = null; cell.bldColGo = null;
            cell.terrainColMesh = null; cell.roadColMesh = null; cell.bldColMesh = null;
            cell.lod = -1; cell.pendingLod = -1;
        }

        static void DestroyFmObj(UnityEngine.Object o, bool immediate)
        {
            if (o == null) return;
            if (immediate || !Application.isPlaying) UnityEngine.Object.DestroyImmediate(o);
            else UnityEngine.Object.Destroy(o);
        }

        // ------------------------------------------------------------------
        // Cell mesh generation
        // ------------------------------------------------------------------
        static Color32 FmCol(float r, float g, float b, float a = 1f)
        {
            return new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r * 255f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(g * 255f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(b * 255f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
        }
        static uint FmHash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352dU; x ^= x >> 15; x *= 0x846ca68bU; x ^= x >> 16;
            return x;
        }
        static float FmNoise(float x, float z)
        {
            int xi = Mathf.FloorToInt(x), zi = Mathf.FloorToInt(z);
            float tx = x - xi, tz = z - zi;
            tx = tx * tx * (3f - 2f * tx); tz = tz * tz * (3f - 2f * tz);
            uint h00 = FmHash((uint)(xi * 374761393 + zi * 668265263));
            uint h10 = FmHash((uint)((xi + 1) * 374761393 + zi * 668265263));
            uint h01 = FmHash((uint)(xi * 374761393 + (zi + 1) * 668265263));
            uint h11 = FmHash((uint)((xi + 1) * 374761393 + (zi + 1) * 668265263));
            float a = (h00 & 0xffff) / 65535f, b = (h10 & 0xffff) / 65535f;
            float c = (h01 & 0xffff) / 65535f, d = (h11 & 0xffff) / 65535f;
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
        }

        // Mesh colours are consumed as linear values by Karera/Lite (no sRGB
        // conversion), so these bytes are the linear forms of warm cream/tan/
        // grey/teal walls and terracotta/slate/brown roofs.
        static readonly Color32[] FmWallCols =
        {
            new Color32(155, 135, 105, 255), new Color32(140, 110, 80, 255),
            new Color32(125, 128, 125, 255), new Color32(155, 125, 85, 255),
            new Color32(110, 135, 130, 255), new Color32(135, 105, 80, 255),
            new Color32(112, 124, 128, 255),
        };
        static readonly Color32[] FmRoofCols =
        {
            new Color32(90, 21, 11, 255), new Color32(32, 38, 46, 255),
            new Color32(44, 22, 11, 255), new Color32(67, 27, 11, 255),
            new Color32(24, 38, 35, 255), new Color32(59, 14, 8, 255),
        };

        void BuildFmCellMesh(FmCellData d, FmCell cell, int lod)
        {
            if (cell == null)
            {
                cell = new FmCell { id = d.id, ci = d.ci, cz = d.cz };
                _fmCells[d.id] = cell;
            }
            // Destroy previous mesh/colliders on LOD change, keep the cell GO.
            if (cell.go != null) { DestroyFmObj(cell.go, false); cell.go = null; }
            if (cell.mesh != null) { DestroyFmObj(cell.mesh, false); cell.mesh = null; }
            cell.filter = null; cell.renderer = null;
            if (cell.terrainColGo != null) { DestroyFmObj(cell.terrainColGo, false); cell.terrainColGo = null; }
            if (cell.roadColGo != null) { DestroyFmObj(cell.roadColGo, false); cell.roadColGo = null; }
            if (cell.bldColGo != null) { DestroyFmObj(cell.bldColGo, false); cell.bldColGo = null; }
            if (cell.terrainColMesh != null) { DestroyFmObj(cell.terrainColMesh, false); cell.terrainColMesh = null; }
            if (cell.roadColMesh != null) { DestroyFmObj(cell.roadColMesh, false); cell.roadColMesh = null; }
            if (cell.bldColMesh != null) { DestroyFmObj(cell.bldColMesh, false); cell.bldColMesh = null; }

            int n = lod == 0 ? 20 : (lod == 1 ? 10 : (lod == 2 ? 5 : 4));
            float x0 = d.x0, x1 = d.x1, z0 = d.z0, z1 = d.z1;
            float spanX = x1 - x0, spanZ = z1 - z0;
            int side = n + 1;
            var gh = new float[side * side];
            var gv = new List<Vector3>(side * side);
            var gn = new List<Vector3>(side * side);
            var gc = new List<Color32>(side * side);
            var gt = new List<int>(n * n * 6);

            // ---- terrain ----
            for (int iz = 0; iz < side; iz++)
            {
                float z = z0 + spanZ * iz / n;
                for (int ix = 0; ix < side; ix++)
                {
                    float x = x0 + spanX * ix / n;
                    float h = FmHeightAt(x, z);
                    gh[iz * side + ix] = h;
                    float hx = FmHeightAt(x + 2f, z) - FmHeightAt(x - 2f, z);
                    float hz = FmHeightAt(x, z + 2f) - FmHeightAt(x, z - 2f);
                    Vector3 nrm = new Vector3(-hx / 4f, 1f, -hz / 4f).normalized;
                    gv.Add(new Vector3(x, h, z));
                    gn.Add(nrm);
                    // colour by elevation/slope + low-frequency variation
                    float lowN = FmNoise(x * 0.004f, z * 0.004f);
                    float midN = FmNoise(x * 0.021f + 13f, z * 0.021f + 7f);
                    float elevT = Mathf.InverseLerp(120f, 760f, h);
                    // Values are linear (Karera/Lite outputs linear->tonemap->sRGB).
                    Color low = Color.Lerp(new Color(0.055f, 0.155f, 0.035f), new Color(0.095f, 0.245f, 0.060f), lowN);
                    Color high = Color.Lerp(new Color(0.035f, 0.110f, 0.028f), new Color(0.060f, 0.160f, 0.045f), midN);
                    Color col = Color.Lerp(low, high, Mathf.Clamp01(elevT * 1.15f));
                    float steep = Mathf.SmoothStep(0.82f, 0.58f, nrm.y);
                    Color rock = Color.Lerp(new Color(0.175f, 0.160f, 0.135f), new Color(0.290f, 0.265f, 0.220f), midN);
                    float rk = Mathf.Clamp01(steep * 0.9f + Mathf.Max(0f, elevT - 0.62f) * 0.55f);
                    col = Color.Lerp(col, rock, rk);
                    float shade = 0.88f + 0.18f * midN;
                    gc.Add(FmCol(col.r * shade, col.g * shade, col.b * shade));
                }
            }
            for (int iz = 0; iz < n; iz++)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int i00 = iz * side + ix, i10 = i00 + 1, i01 = i00 + side, i11 = i01 + 1;
                    gt.Add(i00); gt.Add(i11); gt.Add(i10);
                    gt.Add(i00); gt.Add(i01); gt.Add(i11);
                }
            }
            // Terrain collider mesh (exact terrain grid; 800 tris / cell).
            if (lod == 0)
            {
                var colVerts = new List<Vector3>(gv);
                var colTris = new List<int>(gt);
                var tcm = new Mesh { name = $"FmTerrainCol_{d.ci}_{d.cz}" };
                tcm.indexFormat = colVerts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                tcm.SetVertices(colVerts);
                tcm.SetTriangles(colTris, 0);
                tcm.RecalculateBounds();
                cell.terrainColMesh = tcm;
            }

            // ---- overlay layers ----
            var roadColV = new List<Vector3>();
            var roadColT = new List<int>();
            var bldColV = new List<Vector3>();
            var bldColT = new List<int>();
            if (lod <= 1)
            {
                AddFmOverlay(d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, roadColV, roadColT, lod == 0);
                AddFmOverlay(d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmOverlay(d.water, 1, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmOverlay(d.parks, 2, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmOverlay(d.trails, 3, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, bldColV, bldColT, lod == 0);
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, lod);
            }
            else if (lod == 2)
            {
                // Mid-far landscape keeps roads, water, towns and sparse proxies
                // visible out to 2.8 km so nothing pops out inside the fog.
                // Skirts included: without them LOD2 roads floated as bare
                // ribbons above the coarse grid on hillsides.
                AddFmOverlay(d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmOverlay(d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmOverlay(d.water, 1, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false);
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, 2);
            }
            // LOD3 (> 2.8 km): terrain-only horizon silhouette.

            // ---- upload combined visual mesh ----
            var mesh = new Mesh { name = $"FmCell_{d.ci}_{d.cz}_L{lod}" };
            mesh.indexFormat = gv.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(gv);
            mesh.SetNormals(gn);
            mesh.SetColors(gc);
            mesh.SetTriangles(gt, 0);
            mesh.RecalculateBounds();
            cell.mesh = mesh;
            var go = new GameObject($"FmCell_{d.ci}_{d.cz}");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _fmWorldMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            cell.go = go; cell.filter = go.GetComponent<MeshFilter>(); cell.renderer = mr;
            cell.lod = lod; cell.pendingLod = -1;

            // ---- physics colliders only for LOD0 (near, <400 m) ----
            if (lod == 0)
            {
                cell.terrainColGo = MakeFmCollider($"FmTerrainCol_{d.ci}_{d.cz}", cell.terrainColMesh, "SurfaceGrass");
                if (roadColV.Count > 0)
                {
                    var rcm = new Mesh { name = $"FmRoadCol_{d.ci}_{d.cz}" };
                    rcm.indexFormat = roadColV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    rcm.SetVertices(roadColV);
                    rcm.SetTriangles(roadColT, 0);
                    rcm.RecalculateBounds();
                    cell.roadColMesh = rcm;
                    cell.roadColGo = MakeFmCollider($"FmRoadCol_{d.ci}_{d.cz}", rcm, "SurfaceDry");
                }
                if (bldColV.Count > 0)
                {
                    var bcm = new Mesh { name = $"FmBldCol_{d.ci}_{d.cz}" };
                    bcm.indexFormat = bldColV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    bcm.SetVertices(bldColV);
                    bcm.SetTriangles(bldColT, 0);
                    bcm.RecalculateBounds();
                    cell.bldColMesh = bcm;
                    cell.bldColGo = MakeFmCollider($"FmBldCol_{d.ci}_{d.cz}", bcm, null);
                }
            }
        }

        GameObject MakeFmCollider(string name, Mesh m, string tag)
        {
            if (m == null) return null;
            var go = new GameObject(name);
            go.transform.SetParent(Root.transform, false);
            if (!string.IsNullOrEmpty(tag)) go.tag = tag;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = m;
            mc.convex = false;
            return go;
        }

        // Road lift reference: inside the cell use its rendered grid (so the
        // road always sits above the terrain mesh being drawn); outside it
        // (triangles bucketed by centroid can spill into neighbours) use the
        // bilinear DEM instead of the grid's clamped edge height, which
        // could be metres off at cell borders.
        float FmRoadLiftY(Vector3 p, float[] gh, int n, float invX, float invZ, float x0, float z0, float spanX, float spanZ)
        {
            float refY;
            if (p.x >= x0 && p.x <= x0 + spanX && p.z >= z0 && p.z <= z0 + spanZ)
                refY = FmGridHeight(gh, n, (p.x - x0) * invX, (p.z - z0) * invZ);
            else
                refY = FmHeightAt(p.x, p.z);
            return Mathf.Max(p.y, refY + 0.18f);
        }

        // LOD-invariant lifted road height for profile-anchored dressing
        // (dashes, start strips, bots, respawns): binary road Y lifted to
        // just above the bilinear DEM, matching the mesh lift closely.
        public float FullMapLiftedY(float x, float z, float srcY)
            => _fmReady ? Mathf.Max(srcY, FmHeightAt(x, z) + 0.18f) : srcY;

        // layer: 0 road top, 1 water, 2 parks, 3 trails, 4 road skirt
        void AddFmOverlay(List<float> src, int layer, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, bool collectCollider)
        {
            if (src == null || src.Count < 9) return;
            Color32 c;
            bool drape;
            switch (layer)
            {
                case 0: c = FmCol(0.080f, 0.085f, 0.095f); drape = false; break;
                case 1: c = FmCol(0.045f, 0.160f, 0.360f); drape = true; break;
                case 2: c = FmCol(0.090f, 0.220f, 0.055f); drape = true; break;
                case 3: c = FmCol(0.160f, 0.100f, 0.050f); drape = true; break;
                default: c = FmCol(0.050f, 0.082f, 0.036f); drape = false; break; // grassy embankment
            }
            float invX = n / spanX, invZ = n / spanZ;
            float splitLen = Mathf.Max(spanX / Mathf.Max(n, 1), spanZ / Mathf.Max(n, 1)) * 1.5f;

            void EmitTri(Vector3 q0, Vector3 q1, Vector3 q2)
            {
                Vector3 nn = layer == 4
                    ? Vector3.Cross(q1 - q0, q2 - q0).normalized
                    : Vector3.up;
                if (nn.sqrMagnitude < 0.01f) nn = Vector3.up;
                int b = v.Count;
                v.Add(q0); v.Add(q1); v.Add(q2);
                nrm.Add(nn); nrm.Add(nn); nrm.Add(nn);
                col.Add(c); col.Add(c); col.Add(c);
                // Source 3MF top faces use z-up CCW; mapping to Unity (x, z_up -> y, y_local -> z)
                // mirrors handedness, so swap p1/p2 for +Y front faces (required by MeshCollider).
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                if (collectCollider && colV != null)
                {
                    int cb = colV.Count;
                    colV.Add(q0); colV.Add(q1); colV.Add(q2);
                    colT.Add(cb); colT.Add(cb + 2); colT.Add(cb + 1);
                }
            }

            // Long road triangles (source ribbons run to 100s of metres on
            // straights) are subdivided toward the terrain grid spacing and
            // each new vertex lifted - otherwise a terrain grid node inside
            // a big triangle can poke through the road interior even though
            // all three corners sit above the grid.
            void EmitRoad(Vector3 q0, Vector3 q1, Vector3 q2, int depth)
            {
                if (depth < 3 && v.Count < 90000)
                {
                    float e01 = (q0.x - q1.x) * (q0.x - q1.x) + (q0.z - q1.z) * (q0.z - q1.z);
                    float e12 = (q1.x - q2.x) * (q1.x - q2.x) + (q1.z - q2.z) * (q1.z - q2.z);
                    float e20 = (q2.x - q0.x) * (q2.x - q0.x) + (q2.z - q0.z) * (q2.z - q0.z);
                    if (Mathf.Max(e01, Mathf.Max(e12, e20)) > splitLen * splitLen)
                    {
                        Vector3 m01 = (q0 + q1) * 0.5f, m12 = (q1 + q2) * 0.5f, m20 = (q2 + q0) * 0.5f;
                        m01.y = FmRoadLiftY(m01, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                        m12.y = FmRoadLiftY(m12, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                        m20.y = FmRoadLiftY(m20, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                        EmitRoad(q0, m01, m20, depth + 1);
                        EmitRoad(m01, q1, m12, depth + 1);
                        EmitRoad(m20, m12, q2, depth + 1);
                        EmitRoad(m01, m12, m20, depth + 1);
                        return;
                    }
                }
                EmitTri(q0, q1, q2);
            }

            int count = src.Count;
            for (int i = 0; i + 8 < count; i += 9)
            {
                Vector3 p0 = new Vector3(src[i], src[i + 1], src[i + 2]);
                Vector3 p1 = new Vector3(src[i + 3], src[i + 4], src[i + 5]);
                Vector3 p2 = new Vector3(src[i + 6], src[i + 7], src[i + 8]);
                if (layer == 4)
                {
                    // Skirt/collider-less: keep original top & bottom heights (tops are
                    // pre-lifted to the bilinear reference in BucketRoadSkirts).
                }
                else if (layer == 0)
                {
                    // Keep the true smooth road grade where above terrain, lift only if buried.
                    p0.y = FmRoadLiftY(p0, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    p1.y = FmRoadLiftY(p1, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    p2.y = FmRoadLiftY(p2, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    EmitRoad(p0, p1, p2, 0);
                    continue;
                }
                else if (drape)
                {
                    p0.y = FmGridHeight(gh, n, (p0.x - x0) * invX, (p0.z - z0) * invZ) + 0.16f;
                    p1.y = FmGridHeight(gh, n, (p1.x - x0) * invX, (p1.z - z0) * invZ) + 0.16f;
                    p2.y = FmGridHeight(gh, n, (p2.x - x0) * invX, (p2.z - z0) * invZ) + 0.16f;
                }
                EmitTri(p0, p1, p2);
            }
        }

        // Deterministic low-poly trees from the Low-poly Nature Pack merged into
        // each near/medium cell: full detail at LOD0, 5-16 tri proxies at LOD1.
        // No GameObjects per tree; all vegetation is part of the cell's single
        // merged mesh (keeps draw calls flat). Forest density follows broad
        // noise patches + elevation; trees keep clear of roads/water/trails/
        // buildings and steep slopes.
        void AddFmVegetation(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris, int lod)
        {
            if (!_fmNatureReady || lod > 2) return;
            uint s = FmHash((uint)(d.id * 2654435761u + 0x9e3779b9u));
            if (s == 0u) s = 1u;
            float Next()
            {
                s ^= s << 13; s ^= s >> 17; s ^= s << 5;
                return (s & 0xffffffu) / 16777216f;
            }
            int target = lod == 0 ? 38 : (lod == 1 ? 24 : 12);
            int attemptsMax = lod == 0 ? 145 : (lod == 1 ? 95 : 55);
            int placed = 0;
            float invX = n / spanX, invZ = n / spanZ;
            for (int att = 0; att < attemptsMax && placed < target; att++)
            {
                float x = x0 + Next() * spanX;
                float z = z0 + Next() * spanZ;
                float h = FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                float hx1 = FmHeightAt(x + 4f, z), hx0 = FmHeightAt(x - 4f, z);
                float hz1 = FmHeightAt(x, z + 4f), hz0 = FmHeightAt(x, z - 4f);
                Vector3 tn = new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized;
                if (tn.y < 0.80f) continue; // too steep (> ~37 deg)
                float fnoise = FmNoise(x * 0.0018f + 9.1f, z * 0.0018f - 4.2f);
                float f2 = FmNoise(x * 0.0065f - 2.2f, z * 0.0065f + 7.5f);
                float forest = Mathf.SmoothStep(0.30f, 0.66f, fnoise);
                float elevT = Mathf.SmoothStep(150f, 320f, h);
                float prob = (0.22f + 0.55f * forest + 0.35f * f2) * (0.55f + 0.55f * elevT);
                if (Next() > prob) continue;
                if (d.buildings.Count > 80 && Next() < 0.55f) continue;
                if (FmNearTris(d.roadTop, x, z, 6.5f)) continue;
                if (FmNearTris(d.water, x, z, 2.5f)) continue;
                if (FmNearTris(d.trails, x, z, 2.5f)) continue;
                if (FmNearBuildings(d.buildings, x, z, 3.0f)) continue;
                float roll = Next();
                NatureSpecies sp = roll < 0.38f ? _fmPine : roll < 0.60f ? _fmCypress : roll < 0.86f ? _fmColumnar : _fmBroadleaf;
                if (sp == null) continue;
                bool useProxy = lod >= 1 && sp.Proxy != null;
                Vector3[] sv = useProxy ? sp.PVerts : sp.DVerts;
                Vector3[] sn = useProxy ? sp.PNormals : sp.DNormals;
                Color[] sc = useProxy ? sp.PColors : sp.DColors;
                int[] st = useProxy ? sp.PTris : sp.DTris;
                if (sv == null || st == null || st.Length == 0) continue;
                float hMin = sp == _fmBroadleaf ? 7f : sp == _fmPine ? 9f : 8f;
                float hMax = sp == _fmBroadleaf ? 12f : sp == _fmPine ? 15f : 14f;
                float targetH = Mathf.Lerp(hMin, hMax, Mathf.Pow(Next(), 1.2f));
                float scale = targetH / Mathf.Max(sp.Height, 0.1f);
                float stretch = 0.92f + Next() * 0.18f;
                float yaw = Next() * 360f;
                float br = 0.86f + Next() * 0.22f;
                float hue = Next();
                Color tint = Color.Lerp(new Color(1.0f, 0.98f, 0.86f, 1f), new Color(0.88f, 1.04f, 0.88f, 1f), hue);
                tint = new Color(tint.r * br, tint.g * br, tint.b * br, 1f);
                Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
                Vector3 pos = new Vector3(x, h - 0.15f, z);
                int baseIdx = v.Count;
                Matrix4x4 m = Matrix4x4.TRS(pos, rot, new Vector3(scale, scale * stretch, scale));
                for (int i = 0; i < sv.Length; i++)
                {
                    v.Add(m.MultiplyPoint3x4(sv[i]));
                    Vector3 nn = sn != null && i < sn.Length ? rot * sn[i] : Vector3.up;
                    nrm.Add(nn.sqrMagnitude > 1e-6f ? nn.normalized : Vector3.up);
                    Color c = sc != null && i < sc.Length ? sc[i] : Color.white;
                    col.Add(FmCol(c.r * tint.r, c.g * tint.g, c.b * tint.b));
                }
                for (int i = 0; i < st.Length; i++) tris.Add(baseIdx + st[i]);
                placed++;
            }
        }

        static float FmSegDist2(float px, float pz, float ax, float az, float bx, float bz)
        {
            float vx = bx - ax, vz = bz - az;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 1e-6f ? ((px - ax) * vx + (pz - az) * vz) / len2 : 0f;
            t = Mathf.Clamp01(t);
            float dx = px - (ax + vx * t), dz = pz - (az + vz * t);
            return dx * dx + dz * dz;
        }

        static bool FmNearTris(List<float> src, float px, float pz, float rad)
        {
            if (src == null || src.Count < 9) return false;
            float r2 = rad * rad;
            for (int i = 0; i + 8 < src.Count; i += 9)
            {
                float ax = src[i], az = src[i + 2];
                float bx = src[i + 3], bz = src[i + 5];
                float cx = src[i + 6], cz = src[i + 8];
                float minx = Mathf.Min(ax, Mathf.Min(bx, cx)) - rad, maxx = Mathf.Max(ax, Mathf.Max(bx, cx)) + rad;
                if (px < minx || px > maxx) continue;
                float minz = Mathf.Min(az, Mathf.Min(bz, cz)) - rad, maxz = Mathf.Max(az, Mathf.Max(bz, cz)) + rad;
                if (pz < minz || pz > maxz) continue;
                float d1 = (px - bx) * (az - bz) - (ax - bx) * (pz - bz);
                float d2 = (px - cx) * (bz - cz) - (bx - cx) * (pz - cz);
                float d3 = (px - ax) * (cz - az) - (cx - ax) * (pz - az);
                bool neg = d1 < 0f || d2 < 0f || d3 < 0f;
                bool pos = d1 > 0f || d2 > 0f || d3 > 0f;
                if (!(neg && pos)) return true; // inside triangle
                if (FmSegDist2(px, pz, ax, az, bx, bz) < r2) return true;
                if (FmSegDist2(px, pz, bx, bz, cx, cz) < r2) return true;
                if (FmSegDist2(px, pz, cx, cz, ax, az) < r2) return true;
            }
            return false;
        }

        static bool FmNearBuildings(List<FmBuilding> blds, float px, float pz, float rad)
        {
            float r2 = rad * rad;
            for (int bi = 0; bi < blds.Count; bi++)
            {
                var b = blds[bi];
                int hn = b.hull.Length / 2;
                if (hn < 3) continue;
                float minx = float.MaxValue, maxx = float.MinValue, minz = float.MaxValue, maxz = float.MinValue;
                for (int k = 0; k < hn; k++)
                {
                    float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                    if (hx < minx) minx = hx; if (hx > maxx) maxx = hx;
                    if (hz < minz) minz = hz; if (hz > maxz) maxz = hz;
                }
                if (px < minx - rad || px > maxx + rad || pz < minz - rad || pz > maxz + rad) continue;
                bool inside = false;
                for (int k = 0, j = hn - 1; k < hn; j = k++)
                {
                    float xi = b.hull[k * 2], zi = b.hull[k * 2 + 1];
                    float xj = b.hull[j * 2], zj = b.hull[j * 2 + 1];
                    if (((zi > pz) != (zj > pz)) && (px < (xj - xi) * (pz - zi) / (zj - zi) + xi)) inside = !inside;
                    if (FmSegDist2(px, pz, xi, zi, xj, zj) < r2) return true;
                }
                if (inside) return true;
            }
            return false;
        }

        void AddFmBuildings(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, bool collectCollider)
        {
            if (d.buildings == null || d.buildings.Count == 0) return;
            float invX = n / spanX, invZ = n / spanZ;
            for (int bi = 0; bi < d.buildings.Count; bi++)
            {
                var b = d.buildings[bi];
                int hn = b.hull.Length / 2;
                if (hn < 3) continue;
                float cx = 0f, cz = 0f;
                float minH = float.MaxValue;
                for (int k = 0; k < hn; k++)
                {
                    float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                    cx += hx; cz += hz;
                    float th = FmGridHeight(gh, n, (hx - x0) * invX, (hz - z0) * invZ);
                    if (th < minH) minH = th;
                }
                cx /= hn; cz /= hn;
                if (minH > 1e8f) minH = b.baseY;
                // Ensure CCW in XZ so wall normals point outward.
                float area2 = 0f;
                for (int k = 0; k < hn; k++)
                {
                    int k2 = (k + 1) % hn;
                    area2 += b.hull[k * 2] * b.hull[k2 * 2 + 1] - b.hull[k2 * 2] * b.hull[k * 2 + 1];
                }
                bool flip = area2 < 0f;
                uint hsh = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cx * 13f) ^ (int)(cz * 17f)));
                // Building height: the printed 3MF heights carry almost no
                // real-world signal (p10-p90 spans only 26.9-30.7 m - a
                // near-uniform minimum print extrusion), so scaling them made
                // 100% of buildings the same clamped 8.5 m. Height therefore
                // derives from the footprint area instead (the one real
                // signal in the hull): median footprint here is ~58 m2 (a
                // single-storey house, ~3.2 m), log-scaling up to ~9 m for
                // large commercial/school footprints, with a small
                // deterministic hash jitter (two-storey houses share
                // footprints with one-storey ones).
                float footprint = Mathf.Max(Mathf.Abs(area2) * 0.5f, 15f);
                float jitter = ((hsh >> 16) % 100) / 100f * 1.1f - 0.3f;
                float realH = Mathf.Clamp(3.2f + 1.25f * Mathf.Log(footprint / 55f) * 1.442695f + jitter, 2.6f, 9.0f);
                float baseY = minH - 1.0f;
                float topY = minH + realH;
                Color32 wall = FmWallCols[hsh % FmWallCols.Length];
                Color32 roof = FmRoofCols[(hsh >> 8) % FmRoofCols.Length];
                Color32 wallDark = new Color32((byte)(wall.r * 0.80f), (byte)(wall.g * 0.80f), (byte)(wall.b * 0.80f), 255);

                int startV = v.Count;
                // Walls: each edge gets its own 4 vertices with outward normal.
                for (int k = 0; k < hn; k++)
                {
                    int i0 = k, i1 = (k + 1) % hn;
                    if (flip) { int tmp = i0; i0 = i1; i1 = tmp; }
                    float ax = b.hull[i0 * 2], az = b.hull[i0 * 2 + 1];
                    float bx = b.hull[i1 * 2], bz = b.hull[i1 * 2 + 1];
                    float dx = bx - ax, dz = bz - az;
                    float len = Mathf.Sqrt(dx * dx + dz * dz);
                    if (len < 0.05f) continue;
                    Vector3 wn = new Vector3(dz / len, 0f, -dx / len);
                    int wb = v.Count;
                    v.Add(new Vector3(ax, baseY, az)); v.Add(new Vector3(bx, baseY, bz));
                    v.Add(new Vector3(bx, topY, bz)); v.Add(new Vector3(ax, topY, az));
                    nrm.Add(wn); nrm.Add(wn); nrm.Add(wn); nrm.Add(wn);
                    col.Add(wallDark); col.Add(wallDark); col.Add(wall); col.Add(wall);
                    tris.Add(wb); tris.Add(wb + 2); tris.Add(wb + 1);
                    tris.Add(wb); tris.Add(wb + 3); tris.Add(wb + 2);
                    if (collectCollider && colV != null)
                    {
                        int cb = colV.Count;
                        colV.Add(new Vector3(ax, baseY, az)); colV.Add(new Vector3(bx, baseY, bz));
                        colV.Add(new Vector3(bx, topY, bz)); colV.Add(new Vector3(ax, topY, az));
                        colT.Add(cb); colT.Add(cb + 2); colT.Add(cb + 1);
                        colT.Add(cb); colT.Add(cb + 3); colT.Add(cb + 2);
                    }
                }
                // Flat roof (fan around centroid).
                int rc = v.Count;
                Vector3 roofC = new Vector3(cx, topY, cz);
                v.Add(roofC); nrm.Add(Vector3.up); col.Add(roof);
                for (int k = 0; k < hn; k++)
                {
                    int i0 = k, i1 = (k + 1) % hn;
                    if (flip) { int tmp = i0; i0 = i1; i1 = tmp; }
                    v.Add(new Vector3(b.hull[i0 * 2], topY, b.hull[i0 * 2 + 1]));
                    v.Add(new Vector3(b.hull[i1 * 2], topY, b.hull[i1 * 2 + 1]));
                    nrm.Add(Vector3.up); nrm.Add(Vector3.up);
                    col.Add(roof); col.Add(roof);
                    tris.Add(rc); tris.Add(rc + 2 + k * 2); tris.Add(rc + 1 + k * 2);
                    if (collectCollider && colV != null)
                    {
                        int cb = colV.Count;
                        colV.Add(roofC);
                        colV.Add(new Vector3(b.hull[i0 * 2], topY, b.hull[i0 * 2 + 1]));
                        colV.Add(new Vector3(b.hull[i1 * 2], topY, b.hull[i1 * 2 + 1]));
                        colT.Add(cb); colT.Add(cb + 2); colT.Add(cb + 1);
                    }
                }
                if (v.Count - startV > 60000) break; // safety cap
            }
        }

        // Checkered start / finish strips painted just above the real road
        // surface along the race route spine (visual only, no collider).
        void BuildFullMapStartFinish()
        {
            if (Profile == null || Root == null || _fmWorldMat == null) return;
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var cols = new List<Color32>();
            var tris = new List<int>();
            Color32 light = FmCol(0.78f, 0.78f, 0.76f);
            Color32 dark = FmCol(0.012f, 0.014f, 0.016f);
            void Strip(float s)
            {
                var f = Profile.FrameAt(s);
                Vector3 right = f.Right;
                Vector3 fwd = f.ForwardXZ;
                float hw = Mathf.Min(f.HalfWidth * 0.96f, 3.05f); // fit inside the real 6.2 m tertiary carriageway
                const int NC = 12; const int NR = 2; const float len = 2.0f;
                for (int r = 0; r < NR; r++)
                {
                    for (int c = 0; c < NC; c++)
                    {
                        float l0 = -hw + (2f * hw) * c / NC, l1 = -hw + (2f * hw) * (c + 1) / NC;
                        float s0 = -len * 0.5f + len * r / NR, s1 = -len * 0.5f + len * (r + 1) / NR;
                        Vector3 p0 = f.Position + right * l0 + fwd * s0;
                        Vector3 p1 = f.Position + right * l1 + fwd * s0;
                        Vector3 p2 = f.Position + right * l1 + fwd * s1;
                        Vector3 p3 = f.Position + right * l0 + fwd * s1;
                        // On the lifted road surface, like the dashes (see
                        // BuildFullMapRoadLines), not the bare profile Y.
                        p0.y = FullMapLiftedY(p0.x, p0.z, f.Position.y) + 0.20f;
                        p1.y = FullMapLiftedY(p1.x, p1.z, f.Position.y) + 0.20f;
                        p2.y = FullMapLiftedY(p2.x, p2.z, f.Position.y) + 0.20f;
                        p3.y = FullMapLiftedY(p3.x, p3.z, f.Position.y) + 0.20f;
                        Color32 col = ((r + c) & 1) == 0 ? light : dark;
                        int b = verts.Count;
                        verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
                        for (int k = 0; k < 4; k++) { norms.Add(Vector3.up); cols.Add(col); }
                        tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                        tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
                    }
                }
            }
            Strip(0.5f);
            if (Profile.Length > 12f) Strip(Profile.Length - 0.5f);
            if (verts.Count == 0) return;
            if (_fmMarkerMesh != null) DestroyFmObj(_fmMarkerMesh, false);
            var mesh = new Mesh { name = "FullMapStartFinish" };
            _fmMarkerMesh = mesh;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            var go = new GameObject("FullMapStartFinish");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _fmWorldMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        // Dashed centre line along the full road-trip spine: gives the 47 km
        // real-road route readable lane structure at driving speed.
        void BuildFullMapRoadLines()
        {
            if (Profile == null || Root == null || _fmWorldMat == null) return;
            if (_fmRoadLinesMesh != null) DestroyFmObj(_fmRoadLinesMesh, false);
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var cols = new List<Color32>();
            var tris = new List<int>();
            Color32 lineCol = FmCol(0.42f, 0.42f, 0.35f);
            float len = Profile.Length;
            if (len < 20f) return;
            const float dash = 4.0f, period = 10.0f, halfW = 0.08f;
            for (float s = 8f; s + dash < len - 2f; s += period)
            {
                var f0 = Profile.FrameAt(s);
                var f1 = Profile.FrameAt(s + dash);
                Vector3 right = f0.Right;
                Vector3 up = Vector3.up;
                Vector3 p0 = f0.Position - right * halfW;
                Vector3 p1 = f0.Position + right * halfW;
                Vector3 p2 = f1.Position + right * halfW;
                Vector3 p3 = f1.Position - right * halfW;
                // Sit on the LIFTED road surface (the bare profile Y can be
                // buried where the mesh lift fires): per-corner bilinear lift.
                p0.y = FullMapLiftedY(p0.x, p0.z, f0.Position.y) + 0.19f;
                p1.y = FullMapLiftedY(p1.x, p1.z, f0.Position.y) + 0.19f;
                p2.y = FullMapLiftedY(p2.x, p2.z, f1.Position.y) + 0.19f;
                p3.y = FullMapLiftedY(p3.x, p3.z, f1.Position.y) + 0.19f;
                int b = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
                for (int k = 0; k < 4; k++) { norms.Add(up); cols.Add(lineCol); }
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
            }
            if (verts.Count == 0) return;
            var mesh = new Mesh { name = "FullMapRoadLines" };
            _fmRoadLinesMesh = mesh;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            var go = new GameObject("FullMapRoadLines");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _fmWorldMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        // ------------------------------------------------------------------
        // Full-map local minimap (real road network around the player)
        // ------------------------------------------------------------------
        public void PaintFullMapMinimap(Color32[] px, int size, float centerX, float centerZ, float spanM)
        {
            if (px == null || size < 8) return;
            var bg = new Color32(11, 16, 20, 255);
            for (int i = 0; i < px.Length; i++) px[i] = bg;
            if (!_fmDataLoaded || _fmCellData == null) return;
            float x0 = centerX - spanM * 0.5f, z0 = centerZ - spanM * 0.5f;
            float scale = (size - 1) / Mathf.Max(spanM, 1f);
            float x1 = x0 + spanM, z1 = z0 + spanM;

            // Content within the local window: parks -> water -> trails -> buildings -> roads.
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d.x1 < x0 || d.x0 > x1 || d.z1 < z0 || d.z0 > z1) continue;
                if (d.parks.Count > 0) FmPaintTris(d.parks, new Color32(27, 47, 29, 255), px, size, x0, z0, scale);
                if (d.water.Count > 0) FmPaintTris(d.water, new Color32(30, 66, 90, 255), px, size, x0, z0, scale);
                if (d.trails.Count > 0) FmPaintTris(d.trails, new Color32(86, 68, 46, 255), px, size, x0, z0, scale);
                if (d.buildings.Count > 0) FmPaintBuildings(d.buildings, px, size, x0, z0, scale);
                if (d.roadTop.Count > 0) FmPaintTris(d.roadTop, new Color32(202, 206, 204, 255), px, size, x0, z0, scale);
            }
            // Route spine highlight (accent) + start disc.
            if (Profile != null && Profile.Points != null)
            {
                var pts = Profile.Points;
                var accent = new Color32(255, 90, 60, 255);
                float rad = 1.7f;
                for (int i = 0; i < pts.Length; i += 2)
                {
                    float pxa = (pts[i].x - x0) * scale, pya = (pts[i].z - z0) * scale;
                    if (pxa < -4 || pya < -4 || pxa > size + 4 || pya > size + 4) continue;
                    int ix = Mathf.RoundToInt(pxa), iy = Mathf.RoundToInt(pya);
                    int r = Mathf.CeilToInt(rad);
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = iy + dy; if (yy < 0 || yy >= size) continue;
                        for (int dx = -r; dx <= r; dx++)
                        {
                            int xx = ix + dx; if (xx < 0 || xx >= size) continue;
                            if (dx * dx + dy * dy <= rad * rad) px[yy * size + xx] = accent;
                        }
                    }
                }
                // start marker
                int sx = Mathf.RoundToInt((pts[0].x - x0) * scale), sy = Mathf.RoundToInt((pts[0].z - z0) * scale);
                FmPaintDisc(px, size, sx, sy, 5f, new Color32(255, 255, 255, 255));
                FmPaintDisc(px, size, sx, sy, 3.2f, accent);
            }
        }

        static void FmPaintDisc(Color32[] px, int size, int cx, int cy, float rad, Color32 col)
        {
            int r = Mathf.CeilToInt(rad);
            for (int dy = -r; dy <= r; dy++)
            {
                int y = cy + dy; if (y < 0 || y >= size) continue;
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = cx + dx; if (x < 0 || x >= size) continue;
                    if (dx * dx + dy * dy <= rad * rad) px[y * size + x] = col;
                }
            }
        }

        static void FmPaintTris(List<float> src, Color32 col, Color32[] px, int size, float x0, float z0, float scale)
        {
            int n = src.Count;
            for (int i = 0; i + 8 < n; i += 9)
            {
                float ax = (src[i] - x0) * scale, ay = (src[i + 2] - z0) * scale;
                float bx = (src[i + 3] - x0) * scale, by = (src[i + 5] - z0) * scale;
                float cx = (src[i + 6] - x0) * scale, cy = (src[i + 8] - z0) * scale;
                float minx = Mathf.Min(ax, Mathf.Min(bx, cx)), maxx = Mathf.Max(ax, Mathf.Max(bx, cx));
                float miny = Mathf.Min(ay, Mathf.Min(by, cy)), maxy = Mathf.Max(ay, Mathf.Max(by, cy));
                if (maxx < 0 || maxy < 0 || minx > size - 1 || miny > size - 1) continue;
                int ix0 = Mathf.Max(0, Mathf.FloorToInt(minx)), ix1 = Mathf.Min(size - 1, Mathf.CeilToInt(maxx));
                int iy0 = Mathf.Max(0, Mathf.FloorToInt(miny)), iy1 = Mathf.Min(size - 1, Mathf.CeilToInt(maxy));
                float area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
                if (Mathf.Abs(area) < 1e-5f) continue;
                float invA = 1f / area;
                for (int y = iy0; y <= iy1; y++)
                {
                    float pyc = y + 0.5f;
                    int row = y * size;
                    for (int x = ix0; x <= ix1; x++)
                    {
                        float pxc = x + 0.5f;
                        float w0 = ((bx - pxc) * (cy - pyc) - (cx - pxc) * (by - pyc)) * invA;
                        float w1 = ((cx - pxc) * (ay - pyc) - (ax - pxc) * (cy - pyc)) * invA;
                        float w2 = 1f - w0 - w1;
                        if (w0 >= -0.02f && w1 >= -0.02f && w2 >= -0.02f) px[row + x] = col;
                    }
                }
            }
        }

        static void FmPaintBuildings(List<FmBuilding> blds, Color32[] px, int size, float x0, float z0, float scale)
        {
            var col = new Color32(43, 49, 55, 255);
            for (int bi = 0; bi < blds.Count; bi++)
            {
                var b = blds[bi];
                int hn = b.hull.Length / 2;
                if (hn < 3) continue;
                float minx = float.MaxValue, maxx = float.MinValue, minz = float.MaxValue, maxz = float.MinValue;
                for (int k = 0; k < hn; k++)
                {
                    float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                    if (hx < minx) minx = hx; if (hx > maxx) maxx = hx;
                    if (hz < minz) minz = hz; if (hz > maxz) maxz = hz;
                }
                int ix0 = Mathf.Max(0, Mathf.FloorToInt((minx - x0) * scale));
                int ix1 = Mathf.Min(size - 1, Mathf.CeilToInt((maxx - x0) * scale));
                int iy0 = Mathf.Max(0, Mathf.FloorToInt((minz - z0) * scale));
                int iy1 = Mathf.Min(size - 1, Mathf.CeilToInt((maxz - z0) * scale));
                if (ix1 < 0 || iy1 < 0 || ix0 >= size || iy0 >= size) continue;
                for (int y = iy0; y <= iy1; y++)
                {
                    float pz = z0 + (y + 0.5f) / scale;
                    int row = y * size;
                    for (int x = ix0; x <= ix1; x++)
                    {
                        float pw = x0 + (x + 0.5f) / scale;
                        bool inside = false;
                        for (int k = 0, j = hn - 1; k < hn; j = k++)
                        {
                            float xi = b.hull[k * 2], zi = b.hull[k * 2 + 1];
                            float xj = b.hull[j * 2], zj = b.hull[j * 2 + 1];
                            if (((zi > pz) != (zj > pz)) && (pw < (xj - xi) * (pz - zi) / (zj - zi) + xi)) inside = !inside;
                        }
                        if (inside) px[row + x] = col;
                    }
                }
            }
        }

        // ------------------------------------------------------------------
        // Nearest road point (free-drive respawn)
        // ------------------------------------------------------------------
        public bool TryNearestRoadPoint(Vector3 world, Vector3 preferredForward, out Vector3 pos, out Vector3 forward)
        {
            pos = world; forward = preferredForward.sqrMagnitude > 0.01f ? preferredForward.normalized : Vector3.forward;
            if (!_fmDataLoaded || _fmCellData == null) return false;
            int pc = Mathf.Clamp(Mathf.FloorToInt((world.x - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int pz = Mathf.Clamp(Mathf.FloorToInt((world.z - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            float bestD2 = float.MaxValue;
            bool found = false;
            Vector3 bestPos = world, bestFwd = forward;
            for (int cz = pz - 2; cz <= pz + 2; cz++)
            {
                if (cz < 0 || cz >= FM_ROWS) continue;
                for (int ci = pc - 2; ci <= pc + 2; ci++)
                {
                    if (ci < 0 || ci >= FM_COLS) continue;
                    var data = _fmCellData[cz * FM_COLS + ci];
                    var list = data.roadTop;
                    for (int i = 0; i + 8 < list.Count; i += 9)
                    {
                        Vector3 a = new Vector3(list[i], list[i + 1], list[i + 2]);
                        Vector3 b = new Vector3(list[i + 3], list[i + 4], list[i + 5]);
                        Vector3 c = new Vector3(list[i + 6], list[i + 7], list[i + 8]);
                        // Spawn at the triangle centroid (inside the lane, never on
                        // the road edge where one side could drop onto lower terrain).
                        Vector3 cp = (a + b + c) / 3f;
                        float dx = cp.x - world.x, dz = cp.z - world.z;
                        float dist = dx * dx + dz * dz;
                        if (dist < bestD2)
                        {
                            bestD2 = dist; bestPos = cp; found = true;
                            Vector3 e1 = b - a, e2 = c - a, e3 = c - b;
                            Vector3 bestEdge = e1.sqrMagnitude >= e2.sqrMagnitude ? (e1.sqrMagnitude >= e3.sqrMagnitude ? e1 : e3) : (e2.sqrMagnitude >= e3.sqrMagnitude ? e2 : e3);
                            bestFwd = new Vector3(bestEdge.x, 0f, bestEdge.z);
                        }
                    }
                }
            }
            if (!found) return false;
            if (bestFwd.sqrMagnitude < 0.01f) bestFwd = forward;
            bestFwd.Normalize();
            if (preferredForward.sqrMagnitude > 0.01f && Vector3.Dot(bestFwd, preferredForward) < 0f) bestFwd = -bestFwd;
            pos = bestPos;
            // Spawn on the LIFTED surface the collider draws, not the raw
            // source-centroid Y (which can sit metres under the mesh where
            // the terrain lift fires).
            pos.y = FullMapLiftedY(pos.x, pos.z, pos.y);
            forward = bestFwd;
            return true;
        }

        static void ClosestOnTriXZ(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 cp, out float distSq)
        {
            // Closest point in XZ; Y interpolated on the triangle.
            Vector2 P = new Vector2(p.x, p.z), A = new Vector2(a.x, a.z), B = new Vector2(b.x, b.z), C = new Vector2(c.x, c.z);
            Vector2 best; float bestD = float.MaxValue;
            // inside test
            float d1 = (P.x - B.x) * (A.y - B.y) - (A.x - B.x) * (P.y - B.y);
            float d2 = (P.x - C.x) * (B.y - C.y) - (B.x - C.x) * (P.y - C.y);
            float d3 = (P.x - A.x) * (C.y - A.y) - (C.x - A.x) * (P.y - A.y);
            bool neg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool pos = d1 > 0f || d2 > 0f || d3 > 0f;
            if (!(neg && pos))
            {
                best = P; bestD = 0f;
            }
            else
            {
                best = ClosestOnSegXZ(P, A, B); bestD = (best - P).sqrMagnitude;
                Vector2 q = ClosestOnSegXZ(P, B, C); float qd = (q - P).sqrMagnitude; if (qd < bestD) { best = q; bestD = qd; }
                q = ClosestOnSegXZ(P, C, A); qd = (q - P).sqrMagnitude; if (qd < bestD) { best = q; bestD = qd; }
            }
            // barycentric Y (planar triangle Y over XZ)
            Vector2 v0 = B - A, v1 = C - A, v2 = best - A;
            float den = v0.x * v1.y - v1.x * v0.y;
            float y;
            if (Mathf.Abs(den) > 1e-6f)
            {
                float v = (v2.x * v1.y - v1.x * v2.y) / den;
                float w = (v0.x * v2.y - v2.x * v0.y) / den;
                y = a.y + (b.y - a.y) * v + (c.y - a.y) * w;
            }
            else y = (a.y + b.y + c.y) / 3f;
            cp = new Vector3(best.x, y, best.y);
            distSq = bestD;
        }
        static Vector2 ClosestOnSegXZ(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f);
            t = Mathf.Clamp01(t);
            return a + ab * t;
        }
    }
}
