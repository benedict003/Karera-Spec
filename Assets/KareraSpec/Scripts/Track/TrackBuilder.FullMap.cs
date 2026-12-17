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
            // Per-tile hill shaping (ShapeFullMapTerrain): raw elevation range,
            // slope-weighted hillside band and monotone shaping LUT.
            public float hillLo, hillHi, hillCenter, hillSteep, hillWide, hillRock;
            public float[] hillLut;
        }
        class FmMesh
        {
            public float[] verts;
            public int[] tris;
            // Road lane-skin attributes, aligned per triangle corner with
            // `tris` after smoothing: lateral coordinate across the full drawn
            // carriageway (0..1, edge A = 0, edge B = 1), cumulative
            // centreline arc length along the source ribbon (metres), drawn
            // carriageway width (metres) and road kind (FullMapRoadKind 0..3).
            // Baked by Tools/convert_fullmap.js from the ORIGINAL ribbon
            // stations (fullmap_roadskin.bytes) so attributes are consistent
            // across the whole ribbon; Loop subdivision interpolates them.
            // The geometric fallback in BuildFmRoadSkinSource is only used
            // when the sidecar is missing or out of sync.
            public float[] skinLf;
            public float[] skinLon;
            public float[] skinWidth;
            public byte[] skinTile;
        }

        sealed class FmSkinTile
        {
            public int triCount;
            public byte[] kind;
            public byte[] lf;
            public byte[] width;
            public float[] lon;
        }
        class FmBuilding
        {
            public float baseY, topY;
            public float[] hull; // world XZ pairs
            public float cx, cz;  // hull centroid (world XZ)
            // Real-world metadata matched from OSM tags (fullmap_building_tags):
            // levels/height override the footprint height model; brand/name
            // drive facade signage on branded buildings.
            public int levels;
            public float heightM;
            public string brand;   // brand/sign text ("" = none)
            public string tagKind; // osm category (amenity/shop/office/...)
            public bool tagMatched;
        }
        class FmCellData
        {
            public int ci, cz, id;
            public float x0, z0, x1, z1;
            public readonly List<float> roadTop = new List<float>();
            // Lane-skin attributes parallel to roadTop (3 lf + 3 lon + 3
            // width floats and 1 kind byte per triangle).
            public readonly List<float> roadSkinLf = new List<float>();
            public readonly List<float> roadSkinLon = new List<float>();
            public readonly List<float> roadSkinWidth = new List<float>();
            public readonly List<byte> roadSkinTile = new List<byte>();
            public readonly List<float> roadSkirt = new List<float>();
            // Flat road-edge shoulder apron quads (same level as the road
            // edge, extending outward before the embankment skirt).
            public readonly List<float> roadShoulder = new List<float>();
            // Decimated road/skirt soups for far LODs (BuildFmRoadLods):
            // LOD1 ~1/4 density, LOD2/3 ~1/12. LOD0 always uses roadTop.
            public readonly List<float> roadL1 = new List<float>();
            public readonly List<float> roadL2 = new List<float>();
            public readonly List<float> skirtL1 = new List<float>();
            public readonly List<float> skirtL2 = new List<float>();
            public readonly List<float> water = new List<float>();
            public readonly List<float> parks = new List<float>();
            public readonly List<float> trails = new List<float>();
            public readonly List<FmBuilding> buildings = new List<FmBuilding>();
            // Bench-conformed terrain node heights per LOD (computed once at
            // load by ConformFullMapCellsToRoads): nodes near roads pulled
            // toward roadY-0.08 so the drawn terrain meets the road instead
            // of falling away under it at coarse LOD spacings.
            public float[] lod0H, lod1H, lod2H, lod3H;
            // Roadside anchors precomputed at load (BuildFmRoadEdges):
            // streetlights/poles/signs/delineators/guardrail posts/avenue
            // trees/parked cars/sheds with junction suppression and
            // town/rural classification baked in. Emission is a pure
            // transform of these into the per-cell object mesh.
            public readonly List<FmAnchor> anchors = new List<FmAnchor>();
            // Placements generated by the last LOD<=1 build of this cell
            // (audit reads these after a LOD0 snap).
            public List<FmPlacement> placements;
        }

        // Precomputed roadside anchor (see BuildFmRoadAnchors in
        // TrackBuilder.FullMapProps.cs). Base XZ is on the ground beside the
        // road (or on the carriageway for parked cars); edgeY/footY/run
        // describe the embankment skirt at the edge for grounding.
        public struct FmAnchor
        {
            public float x, z, edgeX, edgeZ, edgeY, footY, run, offset;
            public float nx, nz, yawDeg, dirX, dirZ, sAlong;
            public int kind, chainId;
            public uint seed;
            public bool town;
            // Railing spans (kind 4): segment length and imported-barrier
            // variant index (see RailingBarrierFactory.Names).
            public float railLen;
            public int railVariant;
        }

        public struct FmChainPt
        {
            public float x, y, z;      // point on the road edge (y = source road-edge Y)
            public float nx, nz;       // outward normal (away from carriageway)
            public float s;            // cumulative metres along the whole chain
            public bool bendOut;       // bend apex point where this side is the OUTSIDE of the bend
        }

        public sealed class FmChainRun
        {
            public int chainId;
            public readonly List<FmChainPt> pts = new List<FmChainPt>();
        }

        // kind: 0 streetlight, 1 utility pole, 2 warning sign, 3 delineator,
        //       4 guardrail post/segment, 5 avenue tree, 6 parked car, 7 bus shed
        public struct FmPlacement
        {
            public int kind;
            public Vector3 pos;      // base point (terrain-gounded Y; cars: road surface)
            public float yawDeg;
            public int chainId;
            public float sAlong;     // global chain station (m)
            public bool town;
            public float lenM;       // guardrail segment length (m), else 0
            public float nx, nz, offset; // outward normal + distance from road edge (audit edge-point lookup)
            public float baseY;      // geometry bottom Y at pos XZ (deep-embed posts; audit grounding)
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
            public GameObject terrainColGo, roadColGo, bldColGo, railColGo;
            public Mesh terrainColMesh, roadColMesh, bldColMesh, railColMesh;
            public GameObject objGo;   // roadside objects mesh (separate GO; castShadow at LOD0)
            public Mesh objMesh;
            public GameObject texGo;    // textured dressing batch (houses/trees/grass cutout)
            public Mesh texMesh;
        }

        FmTile[] _fmTiles;
        FmSkinTile[] _fmRoadSkin;
        FmCellData[] _fmCellData;
        FmCell[] _fmCells;
        Material _fmWorldMat;
        Mesh _fmMarkerMesh;
        Mesh _fmRoadLinesMesh;
        Mesh _fmFarTerrainMesh;   // always-on distant collar (fills the streamed-ring horizon)
        GameObject _fmFarTerrainGo;
        bool _fmReady;
        bool _fmNatureReady;
        NatureSpecies _fmPine, _fmCypress, _fmColumnar, _fmBroadleaf;
        NatureSpecies _fmDead, _fmBigDead, _fmBush1, _fmBush2, _fmPlant2, _fmRosette, _fmLowLeaf, _fmFlower;
        NatureSpecies _fmReeds, _fmGrasstuft, _fmStone1, _fmStone2, _fmStone3, _fmMushroom1, _fmMushroom2, _fmLog, _fmRoot;
        bool _fmDataLoaded;
        float _fmFloorY = 50f;
        Vector3 _fmLastFocus;
        bool _fmHasFocus;
        float _fmNextRefresh;
        readonly List<int> _fmBuildQueue = new List<int>();
        readonly List<float> _fmBuildQueueDist = new List<float>();
        int _fmBoundsCols, _fmBoundsRows;
        float _fmLiftCap = float.MaxValue; // per-LOD road lift excursion cap (set in BuildFmCellMesh)
        int junctionVertsAccum; // verts height-adjusted by UnifyFmJunctionHeights at load (diagnostic)
        long junctionMsAccum;
        int _fmCurLod; // LOD of the cell currently being built (owning-cell lift lookup)
        int _fmChainSeq; // global boundary-chain id counter (reset per load)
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
            InitFullMapDressing();
            _fmReady = true;
            var spawn = Profile.FrameAt(0f).Position;
            _fmLastFocus = spawn;
            _fmHasFocus = true;
            _fmNextRefresh = 0f;
            FullMapSnap(spawn);
            BuildFullMapStartFinish();
            BuildFullMapRoadLines();
            BuildFullMapFarTerrain();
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
            _fmRoadSkin = null;
            _fmRoadDist = null;
            _fmDataLoaded = false;
            if (_fmMarkerMesh != null) { DestroyFmObj(_fmMarkerMesh, false); _fmMarkerMesh = null; }
            if (_fmRoadLinesMesh != null) { DestroyFmObj(_fmRoadLinesMesh, false); _fmRoadLinesMesh = null; }
            if (_fmFarTerrainGo != null) { DestroyFmObj(_fmFarTerrainGo, false); _fmFarTerrainGo = null; }
            if (_fmFarTerrainMesh != null) { DestroyFmObj(_fmFarTerrainMesh, false); _fmFarTerrainMesh = null; }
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
                _fmDead = NaturePackFactory.Get("dead");
                _fmBigDead = NaturePackFactory.Get("bigdead");
                _fmBush1 = NaturePackFactory.Get("bush1");
                _fmBush2 = NaturePackFactory.Get("bush2");
                _fmPlant2 = NaturePackFactory.Get("plant2");
                _fmRosette = NaturePackFactory.Get("rosette");
                _fmLowLeaf = NaturePackFactory.Get("lowleaf");
                _fmFlower = NaturePackFactory.Get("flower");
                _fmReeds = NaturePackFactory.Get("reeds");
                _fmGrasstuft = NaturePackFactory.Get("grasstuft");
                _fmStone1 = NaturePackFactory.Get("stone1");
                _fmStone2 = NaturePackFactory.Get("stone2");
                _fmStone3 = NaturePackFactory.Get("stone3");
                _fmMushroom1 = NaturePackFactory.Get("mushroom1");
                _fmMushroom2 = NaturePackFactory.Get("mushroom2");
                _fmLog = NaturePackFactory.Get("log");
                _fmRoot = NaturePackFactory.Get("root");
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
                    _fmChainSeq = 0; _fmChains.Clear(); _fmJunctions.Clear();
                    junctionVertsAccum = 0; junctionMsAccum = 0;
                    LoadFmRoadSkin();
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
                            SmoothFmRoadMesh(roads, t, _fmRoadSkin != null ? _fmRoadSkin[ti] : null);
                            var jsw = System.Diagnostics.Stopwatch.StartNew();
                            junctionVertsAccum += UnifyFmJunctionHeights(roads);
                            junctionVertsAccum += UnifyFmJunctionHeights(roads); // 2nd pass converges taper-zone residuals
                            junctionMsAccum += jsw.ElapsedMilliseconds;
                            BucketFmTile(t, roads, water, parks, trails, blds);
                        }
                    }
                }
                if (_fmTiles != null && _fmCellData != null)
                {
                    // Shape the hills AFTER roads/skirts are bucketed from the
                    // raw DEM, with a road-corridor mask (zero shaping within
                    // 120 m of any road, full beyond 360 m) so road bench
                    // conform, skirts, props and road audits behave exactly
                    // like the raw DEM near every carriageway.
                    if (_fmThemes == null) LoadFmThemes();
                    BuildFmRoadDistanceField();
                    ShapeFullMapTerrain();
                    BuildFmRoadLods();
                    ConformFullMapCellsToRoads();
                    BuildFmRoadAnchors();
                    LoadFullMapBuildingTags();
                }
                _fmDataLoaded = true;
            }
            _fmCells = new FmCell[FM_COLS * FM_ROWS];
        }

        [Serializable]
        class FmOsmBuildingTag
        {
            public float wx, wz;
            public string name, brand, sign, kind;
            public int levels;
            public float height;
        }

        [Serializable]
        class FmOsmBuildingTagFile
        {
            public List<FmOsmBuildingTag> buildings;
        }

        // Matches real OSM building tags (name/brand/building:levels/height)
        // to the nearest FullMap hull centroid so heights reflect real
        // storeys and branded buildings carry their real signage text.
        void LoadFullMapBuildingTags()
        {
            if (_fmCellData == null) return;
            int hullCount = 0;
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d == null || d.buildings == null) continue;
                for (int bi = 0; bi < d.buildings.Count; bi++)
                {
                    var b = d.buildings[bi];
                    int hn = b.hull != null ? b.hull.Length / 2 : 0;
                    if (hn < 1) continue;
                    float sx = 0f, sz = 0f;
                    for (int k = 0; k < hn; k++) { sx += b.hull[k * 2]; sz += b.hull[k * 2 + 1]; }
                    b.cx = sx / hn; b.cz = sz / hn;
                    hullCount++;
                }
            }
            _fmBuildingsTotal = hullCount;
            var ta = Resources.Load<TextAsset>("Data/fullmap_building_tags");
            if (ta == null)
            {
                UnityEngine.Debug.Log("TrackBuilder: fullmap_building_tags.json missing (OSM heights/brands not applied)");
                return;
            }
            FmOsmBuildingTagFile file = null;
            try { file = JsonUtility.FromJson<FmOsmBuildingTagFile>(ta.text); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"TrackBuilder: building tags parse failed: {e.Message}"); }
            if (file == null || file.buildings == null) return;
            // Branded/named entries claim hulls first so generic level tags merge.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int ei = 0; ei < file.buildings.Count; ei++)
                {
                    var e = file.buildings[ei];
                    if (e == null) continue;
                    bool named = !string.IsNullOrEmpty(e.sign) || !string.IsNullOrEmpty(e.name) || !string.IsNullOrEmpty(e.brand);
                    if ((pass == 0) != named) continue;
                    int cid = FmCellIndex(e.wx, e.wz);
                    int ci0 = cid % FM_COLS, cz0 = cid / FM_COLS;
                    FmBuilding best = null;
                    float bestD2 = 25f * 25f;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int ncz = cz0 + dz; if (ncz < 0 || ncz >= FM_ROWS) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nci = ci0 + dx; if (nci < 0 || nci >= FM_COLS) continue;
                            var d = _fmCellData[ncz * FM_COLS + nci];
                            if (d == null || d.buildings == null) continue;
                            for (int bi = 0; bi < d.buildings.Count; bi++)
                            {
                                var b = d.buildings[bi];
                                float ddx = b.cx - e.wx, ddz = b.cz - e.wz;
                                float dd = ddx * ddx + ddz * ddz;
                                if (dd >= bestD2) continue;
                                if (named && b.tagMatched && pass == 0 && b.brand != null && !string.IsNullOrEmpty(b.brand)) continue;
                                if (pass == 0 && b.tagMatched) continue; // keep first named entry
                                if (pass == 1 && b.tagMatched) continue; // named entry already merged
                                bestD2 = dd; best = b;
                            }
                        }
                    }
                    if (best == null) continue;
                    if (pass == 0)
                    {
                        best.tagMatched = true;
                        best.levels = e.levels;
                        best.heightM = e.height;
                        best.tagKind = e.kind;
                        string sign = !string.IsNullOrEmpty(e.sign) ? e.sign
                                    : !string.IsNullOrEmpty(e.brand) ? e.brand
                                    : e.name;
                        best.brand = sign;
                        _fmBuildingsTagged++;
                    }
                    else
                    {
                        if (e.levels > 0) { best.levels = e.levels; best.tagMatched = true; }
                        if (e.height > 0) { best.heightM = e.height; best.tagMatched = true; }
                    }
                }
            }
            UnityEngine.Debug.Log($"TrackBuilder: building tags applied hulls={hullCount} matched={_fmBuildingsTagged} entries={file.buildings.Count}");
        }

        // Far-LOD road variants, precomputed once at load: global vertex
        // clustering of the (subdivided) roadTop soup. Vertices quantize to
        // a world XZ grid (16 m for LOD1, 36 m for LOD2/3) and collapse to
        // the cluster's average position; degenerate triangles drop out.
        // One global representative table per grid size means neighbouring
        // cells snap shared border vertices identically (no seam cracks),
        // and LOD0 keeps the full high-poly surface around the player.
        void BuildFmRoadLods()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            BuildFmLodVariant(16f, true);
            BuildFmLodVariant(36f, false);
            long t0 = 0, t1 = 0, t2 = 0;
            foreach (var d in _fmCellData) { if (d == null) continue; t0 += d.roadTop.Count / 9; t1 += d.roadL1.Count / 9; t2 += d.roadL2.Count / 9; }
            UnityEngine.Debug.Log($"TrackBuilder: fullmap road LOD variants built in {sw.ElapsedMilliseconds} ms roadTris L0={t0} L1={t1} L2={t2} junctionVertsAdjusted={junctionVertsAccum} junctionMs={junctionMsAccum}");
        }

        void BuildFmLodVariant(float grid, bool l1)
        {
            static long ClusterKey(float x, float z, float g)
            {
                long gx = (long)Mathf.FloorToInt(x / g) + 10000L;
                long gz = (long)Mathf.FloorToInt(z / g) + 10000L;
                return (gx << 32) | (uint)gz;
            }
            // Global representatives from roadTop verts only (skirt tops are
            // the same positions, so they share representatives exactly;
            // skirt outer verts not in the table keep their own position).
            var idByKey = new Dictionary<long, int>();
            var sums = new List<float>(); // x,y,z sums per cluster
            var cnts = new List<int>();
            foreach (var d in _fmCellData)
            {
                if (d == null) continue;
                var src = d.roadTop;
                for (int i = 0; i + 2 < src.Count; i += 3)
                {
                    long k = ClusterKey(src[i], src[i + 2], grid);
                    if (!idByKey.TryGetValue(k, out int id))
                    {
                        id = cnts.Count; idByKey[k] = id; cnts.Add(0); sums.Add(0f); sums.Add(0f); sums.Add(0f);
                    }
                    cnts[id]++; sums[id * 3] += src[i]; sums[id * 3 + 1] += src[i + 1]; sums[id * 3 + 2] += src[i + 2];
                }
            }
            var reps = new float[cnts.Count * 3];
            for (int i = 0; i < cnts.Count; i++)
            {
                float inv = 1f / Mathf.Max(cnts[i], 1);
                reps[i * 3] = sums[i * 3] * inv; reps[i * 3 + 1] = sums[i * 3 + 1] * inv; reps[i * 3 + 2] = sums[i * 3 + 2] * inv;
            }
            foreach (var d in _fmCellData)
            {
                if (d == null) continue;
                DecimateFmSoup(d.roadTop, l1 ? d.roadL1 : d.roadL2, idByKey, reps, grid);
                DecimateFmSoup(d.roadSkirt, l1 ? d.skirtL1 : d.skirtL2, idByKey, reps, grid);
            }
        }

        static void DecimateFmSoup(List<float> src, List<float> dst, Dictionary<long, int> idByKey, float[] reps, float grid)
        {
            // Local fallback reps for verts absent from the road table
            // (skirt outer feet): keyed by quantized XZ, position = the
            // vert itself (identical across cells for spill duplicates).
            var localId = new Dictionary<long, int>();
            var localPos = new List<float>();
            int IdOf(float x, float y, float z, out float rx, out float ry, out float rz)
            {
                long gx = (long)Mathf.FloorToInt(x / grid) + 10000L;
                long gz = (long)Mathf.FloorToInt(z / grid) + 10000L;
                long k = (gx << 32) | (uint)gz;
                if (idByKey.TryGetValue(k, out int id))
                {
                    rx = reps[id * 3]; ry = reps[id * 3 + 1]; rz = reps[id * 3 + 2];
                    return id;
                }
                if (!localId.TryGetValue(k, out int lid))
                {
                    lid = localPos.Count / 3; localId[k] = lid;
                    localPos.Add(x); localPos.Add(y); localPos.Add(z);
                }
                rx = localPos[lid * 3]; ry = localPos[lid * 3 + 1]; rz = localPos[lid * 3 + 2];
                return 10000000 + lid;
            }
            for (int i = 0; i + 8 < src.Count; i += 9)
            {
                int a = IdOf(src[i], src[i + 1], src[i + 2], out float ax, out float ay, out float az);
                int b = IdOf(src[i + 3], src[i + 4], src[i + 5], out float bx, out float by, out float bz);
                int c = IdOf(src[i + 6], src[i + 7], src[i + 8], out float cx, out float cy, out float cz);
                if (a == b || b == c || a == c) continue;
                float e1x = bx - ax, e1y = by - ay, e1z = bz - az;
                float e2x = cx - ax, e2y = cy - ay, e2z = cz - az;
                float nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
                if (nx * nx + ny * ny + nz * nz < 1.0f) continue; // degenerate sliver
                dst.Add(ax); dst.Add(ay); dst.Add(az);
                dst.Add(bx); dst.Add(by); dst.Add(bz);
                dst.Add(cx); dst.Add(cy); dst.Add(cz);
            }
        }

        // Bench-conform terrain nodes toward the road network, once at load.
        // The converter benched the 30 m DEM within 23-37 m of roads, but
        // runtime LOD grids (32.5/65/130/162 m) alias that bench away - the
        // drawn terrain fell metres below the road at LOD1/LOD2 (measured:
        // visible road float p50 0.57 m at LOD0 -> 1.50 m at LOD2, >3 m at
        // 24% of corners). Precomputing conformed node heights per LOD from
        // the same road samples restores the bench at every LOD with zero
        // per-frame cost. Nearest-sample only (switchback-safe), pull capped.
        void ConformFullMapCellsToRoads()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var cfgs = new[] { (n: 24, full: 23f, fade: 37f), (n: 16, full: 30f, fade: 60f), (n: 12, full: 55f, fade: 85f), (n: 8, full: 55f, fade: 105f) };
            const float PullCap = 24f;
            long totalSamples = 0;
            var samples = new List<Vector3>();
            var buckets = new Dictionary<long, List<int>>();
            var thinSeen = new HashSet<long>();
            void AddSample(float x, float y, float z)
            {
                long tk = ((long)(Mathf.FloorToInt(x / 10f) + 20000) << 32) | (uint)(Mathf.FloorToInt(z / 10f) + 20000);
                if (!thinSeen.Add(tk)) return;
                int idx = samples.Count;
                samples.Add(new Vector3(x, y, z));
                long bk = ((long)(Mathf.FloorToInt(x / 20f) + 20000) << 32) | (uint)(Mathf.FloorToInt(z / 20f) + 20000);
                if (!buckets.TryGetValue(bk, out var l)) { l = new List<int>(); buckets[bk] = l; }
                l.Add(idx);
            }
            for (int cz = 0; cz < FM_ROWS; cz++)
            for (int ci = 0; ci < FM_COLS; ci++)
            {
                var d = _fmCellData[cz * FM_COLS + ci];
                if (d == null) continue;
                samples.Clear(); buckets.Clear(); thinSeen.Clear();
                for (int nz = cz - 1; nz <= cz + 1; nz++)
                for (int nx = ci - 1; nx <= ci + 1; nx++)
                {
                    if (nx < 0 || nz < 0 || nx >= FM_COLS || nz >= FM_ROWS) continue;
                    var src = _fmCellData[nz * FM_COLS + nx].roadTop;
                    for (int i = 0; i + 8 < src.Count; i += 9)
                    {
                        // verts + midpoints of long edges (soup spans can run
                        // 100s of metres on straights - midpoints keep the
                        // bench following the road between stations)
                        AddSample(src[i], src[i + 1], src[i + 2]);
                        AddSample(src[i + 3], src[i + 4], src[i + 5]);
                        AddSample(src[i + 6], src[i + 7], src[i + 8]);
                        for (int e = 0; e < 3; e++)
                        {
                            int a = i + e * 3, b = i + ((e + 1) % 3) * 3;
                            float dx = src[b] - src[a], dz = src[b + 2] - src[a + 2];
                            if (dx * dx + dz * dz > 400f)
                                AddSample((src[a] + src[b]) * 0.5f, (src[a + 1] + src[b + 1]) * 0.5f, (src[a + 2] + src[b + 2]) * 0.5f);
                        }
                    }
                }
                totalSamples += samples.Count;
                float spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
                var lodArrays = new float[4][];
                for (int li = 0; li < 4; li++)
                {
                    int n = cfgs[li].n;
                    float fullW = cfgs[li].full, fadeW = cfgs[li].fade;
                    int side = n + 1;
                    var arr = new float[side * side];
                    int maxRing = Mathf.CeilToInt(fadeW / 20f);
                    for (int iz = 0; iz < side; iz++)
                    for (int ix = 0; ix < side; ix++)
                    {
                        float wx = d.x0 + spanX * ix / n;
                        float wz = d.z0 + spanZ * iz / n;
                        float h = FmHeightAt(wx, wz);
                        if (samples.Count > 0)
                        {
                            int bgx = Mathf.FloorToInt(wx / 20f), bgz = Mathf.FloorToInt(wz / 20f);
                            float bestD2 = float.MaxValue; float bestY = 0f;
                            float altD2 = float.MaxValue; float altY = 0f; // best sample at a very different height (switchback ambiguity)
                            for (int r = 0; r <= maxRing; r++)
                            {
                                if (bestD2 <= (r * 20f) * (r * 20f)) break;
                                for (int dgx = -r; dgx <= r; dgx++)
                                for (int dgz = -r; dgz <= r; dgz++)
                                {
                                    if (Mathf.Max(Mathf.Abs(dgx), Mathf.Abs(dgz)) != r) continue;
                                    long bk = ((long)(bgx + dgx + 20000) << 32) | (uint)(bgz + dgz + 20000);
                                    if (!buckets.TryGetValue(bk, out var l)) continue;
                                    for (int k = 0; k < l.Count; k++)
                                    {
                                        Vector3 s = samples[l[k]];
                                        float dx = s.x - wx, dz = s.z - wz;
                                        float dd = dx * dx + dz * dz;
                                        if (dd < bestD2)
                                        {
                                            if (bestD2 < float.MaxValue && Mathf.Abs(s.y - bestY) > 2.5f && bestD2 < altD2) { altD2 = bestD2; altY = bestY; }
                                            bestD2 = dd; bestY = s.y;
                                        }
                                        else if (dd < altD2 && Mathf.Abs(s.y - bestY) > 2.5f) { altD2 = dd; altY = s.y; }
                                    }
                                }
                            }
                            float bestD = Mathf.Sqrt(bestD2);
                            if (bestD < fadeW)
                            {
                                float t = bestD <= fullW ? 1f : 1f - (bestD - fullW) / Mathf.Max(fadeW - fullW, 0.01f);
                                float wgt = t * t * (3f - 2f * t);
                                // Ambiguous node (another road at a very
                                // different height nearly as close - hairpin
                                // legs): pull only weakly toward the nearest
                                // arm instead of benching to the wrong one.
                                float altD = Mathf.Sqrt(altD2);
                                if (altD < fadeW && altD < bestD + 20f) wgt *= 0.6f;
                                _ = altY;
                                float delta = (bestY - 0.08f - h) * wgt; // terrain sits 8 cm under the source road surface (was 30 cm: roads visibly floated off the 3D tile terrain)
                                delta = Mathf.Clamp(delta, -PullCap, PullCap);
                                h += delta;
                            }
                        }
                        arr[iz * side + ix] = h;
                    }
                    lodArrays[li] = arr;
                }
                d.lod0H = lodArrays[0]; d.lod1H = lodArrays[1]; d.lod2H = lodArrays[2]; d.lod3H = lodArrays[3];
            }
            sw.Stop();
            UnityEngine.Debug.Log($"TrackBuilder: fullmap terrain bench-conform done in {sw.ElapsedMilliseconds} ms ({totalSamples} thinned road samples)");
        }

        static FmMesh ReadFmMesh(BinaryReader br)
        {
            int vc = br.ReadInt32(), tc = br.ReadInt32();
            var m = new FmMesh { verts = new float[vc * 3], tris = new int[tc * 3] };
            for (int i = 0; i < m.verts.Length; i++) m.verts[i] = br.ReadSingle();
            for (int i = 0; i < m.tris.Length; i++) m.tris[i] = br.ReadInt32();
            return m;
        }

        // One Loop-style subdivision pass on the indexed source road mesh:
        // source stations sit 15-80 m apart, so bends render as hard chords
        // (zigzag). Subdividing each triangle x4 and applying Loop rules
        // (boundary vertices smoothed only along the boundary, interior edge
        // midpoints bulged toward their opposite vertices) rounds every
        // station corner into a snake-like curve while staying within a
        // clamped 1.0 m of the 3D tile model. Tile-border vertices are
        // frozen so per-tile smoothing can never crack a seam.
        // Source-level road skin attributes. Primary source is the converter
        // sidecar (fullmap_roadskin.bytes, KRS1): per-triangle kind + per-corner
        // lf / drawn width / centreline arc length from the ORIGINAL ribbon
        // stations, aligned 1:1 with the converter's road triangles. This keeps
        // lateral/longitudinal coordinates continuous along every ribbon (no
        // mirror flips across the quad diagonal). Only if the sidecar is
        // missing or out of sync do we fall back to the older per-triangle
        // geometric estimate.
        static void BuildFmRoadSkinSource(FmMesh m, FmSkinTile skin)
        {
            int tc = m.tris.Length / 3;
            if (skin != null && skin.triCount == tc && skin.kind != null
                && skin.lf != null && skin.lf.Length >= tc * 3
                && skin.lon != null && skin.lon.Length >= tc * 3
                && skin.width != null && skin.width.Length >= tc * 3)
            {
                var slf = new float[tc * 3];
                var slon = new float[tc * 3];
                var sw = new float[tc * 3];
                var st = new byte[tc];
                for (int t = 0; t < tc; t++)
                {
                    st[t] = skin.kind[t];
                    for (int k = 0; k < 3; k++)
                    {
                        int o = t * 3 + k;
                        slf[o] = skin.lf[o] / 255f;
                        sw[o] = skin.width[o] / 255f * 8f;
                        slon[o] = skin.lon[o];
                    }
                }
                m.skinLf = slf; m.skinLon = slon; m.skinWidth = sw; m.skinTile = st;
                return;
            }
            var lf = new float[tc * 3];
            var lon = new float[tc * 3];
            var widthArr = new float[tc * 3];
            var tile = new byte[tc];
            for (int t = 0; t < tc; t++)
            {
                int ia = m.tris[t * 3], ib = m.tris[t * 3 + 1], ic = m.tris[t * 3 + 2];
                float ax = m.verts[ia * 3], az = m.verts[ia * 3 + 2];
                float bx = m.verts[ib * 3], bz = m.verts[ib * 3 + 2];
                float cx = m.verts[ic * 3], cz = m.verts[ic * 3 + 2];
                float l01 = Mathf.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                float l12 = Mathf.Sqrt((cx - bx) * (cx - bx) + (cz - bz) * (cz - bz));
                float l20 = Mathf.Sqrt((ax - cx) * (ax - cx) + (az - cz) * (az - cz));
                int e0, e1, e2; float shortLen;
                if (l01 <= l12 && l01 <= l20) { e0 = 0; e1 = 1; e2 = 2; shortLen = l01; }
                else if (l12 <= l01 && l12 <= l20) { e0 = 1; e1 = 2; e2 = 0; shortLen = l12; }
                else { e0 = 2; e1 = 0; e2 = 1; shortLen = l20; }
                float[] px = { ax, bx, cx }, pz = { az, bz, cz };
                if (shortLen < 0.6f)
                {
                    // Tiny junction sliver: plain asphalt across the whole triangle.
                    tile[t] = (byte)FullMapRoadKind.Lane1;
                    lf[t * 3] = 0f; lf[t * 3 + 1] = 1f; lf[t * 3 + 2] = 0f;
                    lon[t * 3] = ax + az; lon[t * 3 + 1] = bx + bz; lon[t * 3 + 2] = cx + cz;
                    widthArr[t * 3] = 1f; widthArr[t * 3 + 1] = 1f; widthArr[t * 3 + 2] = 1f;
                    continue;
                }
                float p0x = px[e0], p0z = pz[e0], p1x = px[e1], p1z = pz[e1], p2x = px[e2], p2z = pz[e2];
                float nlx = (p1x - p0x) / shortLen, nlz = (p1z - p0z) / shortLen;
                float lf2 = ((p2x - p0x) * nlx + (p2z - p0z) * nlz) / shortLen;
                float width = shortLen; // pre-subdivision shortest edge = full carriageway width
                bool fallback = width > 60f || lf2 < -0.5f || lf2 > 1.5f;
                if (fallback) tile[t] = (byte)FullMapRoadKind.Lane1;
                else tile[t] = (byte)FullMapMapStyle.KindOfWidth(width);
                float tx = -nlz, tz = nlx;
                if (tx < -1e-5f || (Mathf.Abs(tx) <= 1e-5f && tz < 0f)) { tx = -tx; tz = -tz; }
                float[] clf = new float[3]; clf[e0] = 0f; clf[e1] = 1f; clf[e2] = lf2;
                float cw = Mathf.Clamp(width, 0.5f, 8f);
                for (int k = 0; k < 3; k++)
                {
                    lf[t * 3 + k] = clf[k];
                    lon[t * 3 + k] = px[k] * tx + pz[k] * tz;
                    widthArr[t * 3 + k] = cw;
                }
            }
            m.skinLf = lf; m.skinLon = lon; m.skinWidth = widthArr; m.skinTile = tile;
        }

        // Loads the converter-baked road-skin sidecar (KRS1). Optional: if it
        // is absent or malformed, road skin falls back to geometric attributes.
        void LoadFmRoadSkin()
        {
            _fmRoadSkin = null;
            var ta = Resources.Load<TextAsset>("Data/fullmap_roadskin");
            if (ta == null)
            {
                UnityEngine.Debug.LogWarning("TrackBuilder: Data/fullmap_roadskin.bytes missing - road skin using geometric fallback");
                return;
            }
            try
            {
                using (var br = new BinaryReader(new MemoryStream(ta.bytes)))
                {
                    string ms = Encoding.ASCII.GetString(br.ReadBytes(4));
                    int ver = br.ReadInt32();
                    int tileCount = br.ReadInt32();
                    if (ms != "KRS1" || ver != 1 || tileCount != 24)
                    {
                        UnityEngine.Debug.LogWarning($"TrackBuilder: roadskin header mismatch (magic={ms} ver={ver} tiles={tileCount}) - using geometric fallback");
                        return;
                    }
                    var arr = new FmSkinTile[24];
                    for (int ti = 0; ti < 24; ti++)
                    {
                        int n = br.ReadInt32();
                        if (n < 0) return;
                        var st = new FmSkinTile
                        {
                            triCount = n,
                            kind = new byte[n],
                            lf = new byte[n * 3],
                            width = new byte[n * 3],
                            lon = new float[n * 3],
                        };
                        for (int i = 0; i < n; i++)
                        {
                            st.kind[i] = br.ReadByte();
                            for (int k = 0; k < 3; k++)
                            {
                                int o = i * 3 + k;
                                st.lf[o] = br.ReadByte();
                                st.width[o] = br.ReadByte();
                                st.lon[o] = br.ReadSingle();
                            }
                        }
                        arr[ti] = st;
                    }
                    _fmRoadSkin = arr;
                }
            }
            catch (System.Exception e)
            {
                UnityEngine.Debug.LogWarning($"TrackBuilder: roadskin parse failed ({e.Message}) - using geometric fallback");
                _fmRoadSkin = null;
            }
        }

        void SmoothFmRoadMesh(FmMesh m, FmTile tile, FmSkinTile skin)
        {
            int vc = m.verts.Length / 3, tc = m.tris.Length / 3;
            BuildFmRoadSkinSource(m, skin);
            if (vc < 10 || tc < 10) return;
            float xMin = tile.x0, xMax = tile.x0 + tile.dx * (tile.nx - 1);
            float zMin = tile.z0, zMax = tile.z0 + tile.dz * (tile.ny - 1);
            bool Frozen(float x, float z)
                => x < xMin + 1.5f || x > xMax - 1.5f || z < zMin + 1.5f || z > zMax - 1.5f;

            var neigh = new HashSet<int>[vc];
            var bNeigh = new HashSet<int>[vc];
            for (int i = 0; i < vc; i++) { neigh[i] = new HashSet<int>(); bNeigh[i] = new HashSet<int>(); }
            var edgeOpp = new Dictionary<long, List<int>>();
            long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            void AddEdge(int a, int b, int opp)
            {
                neigh[a].Add(b); neigh[b].Add(a);
                long k = Key(a, b);
                if (!edgeOpp.TryGetValue(k, out var l)) { l = new List<int>(); edgeOpp[k] = l; }
                l.Add(opp);
            }
            for (int t = 0; t < tc; t++)
            {
                int a = m.tris[t * 3], b = m.tris[t * 3 + 1], c = m.tris[t * 3 + 2];
                AddEdge(a, b, c); AddEdge(b, c, a); AddEdge(c, a, b);
            }
            foreach (var kv in edgeOpp)
            {
                if (kv.Value.Count != 1) continue; // boundary edge (open mesh)
                int a = (int)(kv.Key >> 32), b = (int)(kv.Key & 0xffffffffL);
                bNeigh[a].Add(b); bNeigh[b].Add(a);
            }

            var nv = new List<float>(m.verts);
            var frozen = new List<bool>(vc);
            for (int i = 0; i < vc; i++) frozen.Add(Frozen(m.verts[i * 3], m.verts[i * 3 + 2]));
            var midIdx = new Dictionary<long, int>();
            var midA = new List<int>(); var midB = new List<int>();
            int Mid(int a, int b)
            {
                long k = Key(a, b);
                if (midIdx.TryGetValue(k, out int id)) return id;
                id = nv.Count / 3;
                midIdx[k] = id; midA.Add(a); midB.Add(b);
                float mx = (m.verts[a * 3] + m.verts[b * 3]) * 0.5f;
                float my = (m.verts[a * 3 + 1] + m.verts[b * 3 + 1]) * 0.5f;
                float mz = (m.verts[a * 3 + 2] + m.verts[b * 3 + 2]) * 0.5f;
                nv.Add(mx); nv.Add(my); nv.Add(mz);
                frozen.Add(Frozen(mx, mz));
                return id;
            }
            var ntris = new List<int>(tc * 12);
            var srcLf = m.skinLf; var srcLon = m.skinLon; var srcW = m.skinWidth; var srcTile = m.skinTile;
            var nLf = new List<float>(tc * 12);
            var nLon = new List<float>(tc * 12);
            var nW = new List<float>(tc * 12);
            var nTile = new List<byte>(tc * 4);
            void AddSub(int i0, int i1, int i2,
                float l0, float l1, float l2, float o0, float o1, float o2,
                float w0, float w1, float w2, byte tl)
            {
                ntris.Add(i0); ntris.Add(i1); ntris.Add(i2);
                nLf.Add(l0); nLf.Add(l1); nLf.Add(l2);
                nLon.Add(o0); nLon.Add(o1); nLon.Add(o2);
                nW.Add(w0); nW.Add(w1); nW.Add(w2);
                nTile.Add(tl);
            }
            for (int t = 0; t < tc; t++)
            {
                int a = m.tris[t * 3], b = m.tris[t * 3 + 1], c = m.tris[t * 3 + 2];
                int mab = Mid(a, b), mbc = Mid(b, c), mca = Mid(c, a);
                float la = srcLf[t * 3], lb = srcLf[t * 3 + 1], lc = srcLf[t * 3 + 2];
                float oa = srcLon[t * 3], ob = srcLon[t * 3 + 1], oc = srcLon[t * 3 + 2];
                float wa = srcW[t * 3], wb = srcW[t * 3 + 1], wc = srcW[t * 3 + 2];
                float lab = (la + lb) * 0.5f, lbc = (lb + lc) * 0.5f, lca = (lc + la) * 0.5f;
                float oab = (oa + ob) * 0.5f, obc = (ob + oc) * 0.5f, oca = (oc + oa) * 0.5f;
                float wab = (wa + wb) * 0.5f, wbc = (wb + wc) * 0.5f, wca = (wc + wa) * 0.5f;
                byte tl = srcTile[t];
                AddSub(a, mab, mca, la, lab, lca, oa, oab, oca, wa, wab, wca, tl);
                AddSub(mab, b, mbc, lab, lb, lbc, oab, ob, obc, wab, wb, wbc, tl);
                AddSub(mca, mbc, c, lca, lbc, lc, oca, obc, oc, wca, wbc, wc, tl);
                AddSub(mab, mbc, mca, lab, lbc, lca, oab, obc, oca, wab, wbc, wca, tl);
            }
            void ClampDisp(int id, float ox, float oy, float oz)
            {
                float dx = nv[id * 3] - ox, dy = nv[id * 3 + 1] - oy, dz = nv[id * 3 + 2] - oz;
                float dl = Mathf.Sqrt(dx * dx + dz * dz);
                if (dl > 1.0f) { float s = 1.0f / dl; dx *= s; dz *= s; }
                if (dy > 0.25f) dy = 0.25f; else if (dy < -0.25f) dy = -0.25f;
                nv[id * 3] = ox + dx; nv[id * 3 + 1] = oy + dy; nv[id * 3 + 2] = oz + dz;
            }
            // Even (original) vertices: boundary verts smooth along the
            // boundary only; interior verts use all mesh neighbours.
            for (int i = 0; i < vc; i++)
            {
                if (frozen[i]) continue;
                var set = bNeigh[i].Count > 0 ? bNeigh[i] : neigh[i];
                if (set.Count == 0) continue;
                float ax = 0f, ay = 0f, az = 0f;
                foreach (int j in set) { ax += m.verts[j * 3]; ay += m.verts[j * 3 + 1]; az += m.verts[j * 3 + 2]; }
                float inv = 1f / set.Count;
                float ox = m.verts[i * 3], oy = m.verts[i * 3 + 1], oz = m.verts[i * 3 + 2];
                nv[i * 3] = ox * 0.75f + ax * inv * 0.25f;
                nv[i * 3 + 1] = oy * 0.75f + ay * inv * 0.25f;
                nv[i * 3 + 2] = oz * 0.75f + az * inv * 0.25f;
                ClampDisp(i, ox, oy, oz);
            }
            // Odd (midpoint) vertices: interior edges bulge toward their
            // opposite vertices; boundary edges stay on the chord.
            for (int mi = 0; mi < midA.Count; mi++)
            {
                int id = vc + mi;
                if (frozen[id]) continue;
                var opps = edgeOpp[Key(midA[mi], midB[mi])];
                if (opps.Count < 2) continue;
                float ox = nv[id * 3], oy = nv[id * 3 + 1], oz = nv[id * 3 + 2];
                float ax = 0f, ay = 0f, az = 0f;
                foreach (int j in opps) { ax += m.verts[j * 3]; ay += m.verts[j * 3 + 1]; az += m.verts[j * 3 + 2]; }
                float inv = 1f / opps.Count;
                nv[id * 3] = ox * 0.75f + ax * inv * 0.25f;
                nv[id * 3 + 1] = oy * 0.75f + ay * inv * 0.25f;
                nv[id * 3 + 2] = oz * 0.75f + az * inv * 0.25f;
                ClampDisp(id, ox, oy, oz);
            }
            m.verts = nv.ToArray();
            m.tris = ntris.ToArray();
            m.skinLf = nLf.ToArray();
            m.skinLon = nLon.ToArray();
            m.skinWidth = nW.ToArray();
            m.skinTile = nTile.ToArray();
        }

        // Junction height unification: crossing ribbons in the source mesh
        // meet at different heights (each road's grade was smoothed
        // independently), so one road bridges over the other at
        // intersections with a visible step/void underneath. Detect
        // XZ-overlapping triangle pairs that share no vertex (different
        // arms), cluster them into junction sites, and shift each arm's
        // vertices near the site centre by a smoothstep-tapered offset so
        // every arm passes through one common height H at the centre
        // while keeping its own grade away from the junction. XZ is
        // untouched, so tile seams cannot crack.
        int UnifyFmJunctionHeights(FmMesh m)
        {
            int vc = m.verts.Length / 3, tc = m.tris.Length / 3;
            if (vc < 10 || tc < 10) return 0;
            const float Cell = 16f;
            static long CellKey(int gx, int gz) => ((long)(gx + 10000) << 32) | (uint)(gz + 10000);
            float V(int id, int c) => m.verts[id * 3 + c];
            // Barycentric XZ weights of point p in triangle (a,b,c); Y plane
            // value = u*Ya+v*Yb+w*Yc (valid extrapolated outside the tri).
            void Bary(int t, float px, float pz, out float u, out float v, out float w, out float y)
            {
                float ax = V(m.tris[t * 3], 0), az = V(m.tris[t * 3], 2);
                float bx = V(m.tris[t * 3 + 1], 0), bz = V(m.tris[t * 3 + 1], 2);
                float cx = V(m.tris[t * 3 + 2], 0), cz = V(m.tris[t * 3 + 2], 2);
                float det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
                if (Mathf.Abs(det) < 1e-9f) { u = v = w = 1f / 3f; y = (V(m.tris[t * 3], 1) + V(m.tris[t * 3 + 1], 1) + V(m.tris[t * 3 + 2], 1)) / 3f; return; }
                u = ((bz - cz) * (px - cx) + (cx - bx) * (pz - cz)) / det;
                v = ((cz - az) * (px - cx) + (ax - cx) * (pz - cz)) / det;
                w = 1f - u - v;
                y = u * V(m.tris[t * 3], 1) + v * V(m.tris[t * 3 + 1], 1) + w * V(m.tris[t * 3 + 2], 1);
            }
            bool Inside(float u, float v, float w) => u >= -0.02f && v >= -0.02f && w >= -0.02f;

            var vgrid = new Dictionary<long, List<int>>();
            // Per-triangle centroid/radius/bbox for a radius-pruned sweep
            // pair search (bbox grid insertion was O(n^2) on long tris).
            var triCx = new float[tc]; var triCz = new float[tc]; var triR = new float[tc];
            var triMinX = new float[tc]; var triMaxX = new float[tc];
            var triMinZ = new float[tc]; var triMaxZ = new float[tc];
            for (int t = 0; t < tc; t++)
            {
                float mnx = float.MaxValue, mxx = float.MinValue, mnz = float.MaxValue, mxz = float.MinValue;
                float cx = 0f, cz = 0f;
                for (int e = 0; e < 3; e++)
                {
                    float x = V(m.tris[t * 3 + e], 0), z = V(m.tris[t * 3 + e], 2);
                    cx += x; cz += z;
                    if (x < mnx) mnx = x; if (x > mxx) mxx = x;
                    if (z < mnz) mnz = z; if (z > mxz) mxz = z;
                }
                cx /= 3f; cz /= 3f;
                float r = 0f;
                for (int e = 0; e < 3; e++)
                {
                    float dx = V(m.tris[t * 3 + e], 0) - cx, dz = V(m.tris[t * 3 + e], 2) - cz;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d > r) r = d;
                }
                triCx[t] = cx; triCz[t] = cz; triR[t] = r;
                triMinX[t] = mnx; triMaxX[t] = mxx; triMinZ[t] = mnz; triMaxZ[t] = mxz;
            }
            for (int i = 0; i < vc; i++)
            {
                long k = CellKey(Mathf.FloorToInt(V(i, 0) / Cell), Mathf.FloorToInt(V(i, 2) / Cell));
                if (!vgrid.TryGetValue(k, out var l)) { l = new List<int>(); vgrid[k] = l; }
                l.Add(i);
            }

            var sX = new List<float>(); var sZ = new List<float>(); var sY = new List<float>();
            var sT1 = new List<int>(); var sT2 = new List<int>();
            var order = new List<int>(tc);
            for (int t = 0; t < tc; t++) order.Add(t);
            order.Sort((a, b) => triCx[a].CompareTo(triCx[b]));
            var active = new List<int>();
            foreach (int t2 in order)
            {
                active.RemoveAll(a => triCx[a] + triR[a] < triCx[t2] - triR[t2]);
                foreach (int t1 in active)
                {
                    if (triMaxX[t1] < triMinX[t2] || triMaxX[t2] < triMinX[t1] || triMaxZ[t1] < triMinZ[t2] || triMaxZ[t2] < triMinZ[t1]) continue;
                    int a1 = m.tris[t1 * 3], b1 = m.tris[t1 * 3 + 1], c1 = m.tris[t1 * 3 + 2];
                    int a2 = m.tris[t2 * 3], b2 = m.tris[t2 * 3 + 1], c2 = m.tris[t2 * 3 + 2];
                    if (a1 == a2 || a1 == b2 || a1 == c2 || b1 == a2 || b1 == b2 || b1 == c2 || c1 == a2 || c1 == b2 || c1 == c2) continue;
                    float c1x = (V(a1, 0) + V(b1, 0) + V(c1, 0)) / 3f, c1z = (V(a1, 2) + V(b1, 2) + V(c1, 2)) / 3f;
                    float c2x = (V(a2, 0) + V(b2, 0) + V(c2, 0)) / 3f, c2z = (V(a2, 2) + V(b2, 2) + V(c2, 2)) / 3f;
                    float px, pz, y1, y2; bool hit;
                    Bary(t2, c1x, c1z, out float u, out float v, out float w, out y2);
                    if (Inside(u, v, w))
                    {
                        px = c1x; pz = c1z; y1 = (V(a1, 1) + V(b1, 1) + V(c1, 1)) / 3f; hit = true;
                    }
                    else
                    {
                        Bary(t1, c2x, c2z, out u, out v, out w, out y1);
                        if (Inside(u, v, w))
                        {
                            px = c2x; pz = c2z; y2 = (V(a2, 1) + V(b2, 1) + V(c2, 1)) / 3f; hit = true;
                        }
                        else
                        {
                            // Edge-edge crossings: long triangles whose centroids
                            // miss each other still cross at junctions.
                            int[] vv1 = { a1, b1, c1 }, vv2 = { a2, b2, c2 };
                            for (int e1 = 0; e1 < 3; e1++)
                            for (int e2 = 0; e2 < 3; e2++)
                            {
                                float p1x = V(vv1[e1], 0), p1z = V(vv1[e1], 2), p1y = V(vv1[e1], 1);
                                float p2x = V(vv1[(e1 + 1) % 3], 0), p2z = V(vv1[(e1 + 1) % 3], 2), p2y = V(vv1[(e1 + 1) % 3], 1);
                                float q1x = V(vv2[e2], 0), q1z = V(vv2[e2], 2), q1y = V(vv2[e2], 1);
                                float q2x = V(vv2[(e2 + 1) % 3], 0), q2z = V(vv2[(e2 + 1) % 3], 2), q2y = V(vv2[(e2 + 1) % 3], 1);
                                float d1x = p2x - p1x, d1z = p2z - p1z, d2x = q2x - q1x, d2z = q2z - q1z;
                                float den = d1x * d2z - d1z * d2x;
                                if (Mathf.Abs(den) < 1e-9f) continue;
                                float qpx = q1x - p1x, qpz = q1z - p1z;
                                float tt2 = (qpx * d2z - qpz * d2x) / den;
                                float ss2 = (qpx * d1z - qpz * d1x) / den;
                                if (tt2 < 0f || tt2 > 1f || ss2 < 0f || ss2 > 1f) continue;
                                float iy1 = p1y + (p2y - p1y) * tt2;
                                float iy2 = q1y + (q2y - q1y) * ss2;
                                if (Mathf.Abs(iy1 - iy2) < 0.15f) continue;
                                sX.Add(p1x + d1x * tt2); sZ.Add(p1z + d1z * tt2);
                                sY.Add((iy1 + iy2) * 0.5f); sT1.Add(t1); sT2.Add(t2);
                            }
                            continue;
                        }
                    }
                    if (!hit || Mathf.Abs(y1 - y2) < 0.15f) continue;
                    sX.Add(px); sZ.Add(pz); sY.Add((y1 + y2) * 0.5f); sT1.Add(t1); sT2.Add(t2);
                }
                active.Add(t2);
            }
            if (sX.Count == 0) return 0;

            // Cluster samples into junction sites (24 m linkage).
            var cX = new List<float>(); var cZ = new List<float>(); var cY = new List<float>();
            var cTris = new List<HashSet<int>>();
            var cN = new List<int>();
            for (int s = 0; s < sX.Count; s++)
            {
                int found = -1;
                for (int cix = 0; cix < cX.Count; cix++)
                {
                    float dx = sX[s] - cX[cix], dz = sZ[s] - cZ[cix];
                    if (dx * dx + dz * dz < 576f) { found = cix; break; }
                }
                if (found < 0)
                {
                    found = cX.Count;
                    cX.Add(sX[s]); cZ.Add(sZ[s]); cY.Add(0f); cTris.Add(new HashSet<int>()); cN.Add(0);
                }
                int n = cN[found] + 1; cN[found] = n;
                cX[found] += (sX[s] - cX[found]) / n;
                cZ[found] += (sZ[s] - cZ[found]) / n;
                cY[found] += (sY[s] - cY[found]) / n;
                cTris[found].Add(sT1[s]); cTris[found].Add(sT2[s]);
            }

            const float R = 18f, R0 = 5f;
            int adjusted = 0;
            var candVerts = new HashSet<int>();
            for (int ci2 = 0; ci2 < cX.Count; ci2++)
            {
                float sx = cX[ci2], sz = cZ[ci2];
                // Arm plane heights at the site centre + centroids.
                var armTris = new List<int>(cTris[ci2]);
                var armY = new float[armTris.Count];
                var armCx = new float[armTris.Count]; var armCz = new float[armTris.Count];
                for (int k = 0; k < armTris.Count; k++)
                {
                    int t = armTris[k];
                    Bary(t, sx, sz, out _, out _, out _, out armY[k]);
                    armCx[k] = (V(m.tris[t * 3], 0) + V(m.tris[t * 3 + 1], 0) + V(m.tris[t * 3 + 2], 0)) / 3f;
                    armCz[k] = (V(m.tris[t * 3], 2) + V(m.tris[t * 3 + 1], 2) + V(m.tris[t * 3 + 2], 2)) / 3f;
                }
                // Junction height = lower quartile of arm heights: the
                // terrain-hugging (lower) arm is respected, bridging arms
                // ramp down to meet it (measured: lower arm matches ground).
                var sortedY = (float[])armY.Clone();
                Array.Sort(sortedY);
                float H = sortedY[Mathf.FloorToInt(0.25f * (sortedY.Length - 1))];
                bool anyOff = false;
                for (int k = 0; k < armY.Length; k++) if (Mathf.Abs(armY[k] - H) > 0.01f) { anyOff = true; break; }
                if (!anyOff) continue;
                candVerts.Clear();
                int gx0 = Mathf.FloorToInt((sx - R) / Cell), gx1 = Mathf.FloorToInt((sx + R) / Cell);
                int gz0 = Mathf.FloorToInt((sz - R) / Cell), gz1 = Mathf.FloorToInt((sz + R) / Cell);
                for (int gx = gx0; gx <= gx1; gx++)
                for (int gz = gz0; gz <= gz1; gz++)
                {
                    if (vgrid.TryGetValue(CellKey(gx, gz), out var l))
                        foreach (int vi in l) candVerts.Add(vi);
                }
                foreach (int vi in candVerts)
                {
                    float vx = V(vi, 0), vz = V(vi, 2);
                    float dx = vx - sx, dz = vz - sz;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (dist >= R) continue;
                    float tt = Mathf.Clamp01((R - dist) / (R - R0));
                    float wgt = tt * tt * (3f - 2f * tt);
                    if (wgt < 0.001f) continue;
                    // Assign the vertex to the arm whose plane passes through
                    // its own height at its XZ (its own arm), not nearest
                    // centroid - at a junction both arms' centroids are near.
                    float vy = V(vi, 1);
                    int best = -1; float bestScore = float.MaxValue;
                    for (int k = 0; k < armTris.Count; k++)
                    {
                        Bary(armTris[k], vx, vz, out _, out _, out _, out float py);
                        float ex = vx - armCx[k], ez = vz - armCz[k];
                        float score = Mathf.Abs(vy - py) + 0.02f * Mathf.Sqrt(ex * ex + ez * ez);
                        if (score < bestScore) { bestScore = score; best = k; }
                    }
                    if (best < 0) continue;
                    float off = (H - armY[best]) * wgt;
                    if (Mathf.Abs(off) < 0.005f) continue;
                    m.verts[vi * 3 + 1] += off;
                    adjusted++;
                }
            }
            return adjusted;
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
                if (layer == 0)
                {
                    int tri = i / 3;
                    var cd = _fmCellData[id];
                    if (m.skinTile != null && tri < m.skinTile.Length
                        && m.skinLf != null && m.skinLf.Length >= tri * 3 + 3
                        && m.skinLon != null && m.skinLon.Length >= tri * 3 + 3
                        && m.skinWidth != null && m.skinWidth.Length >= tri * 3 + 3)
                    {
                        cd.roadSkinTile.Add(m.skinTile[tri]);
                        for (int k = 0; k < 3; k++)
                        {
                            cd.roadSkinLf.Add(m.skinLf[tri * 3 + k]);
                            cd.roadSkinLon.Add(m.skinLon[tri * 3 + k]);
                            cd.roadSkinWidth.Add(m.skinWidth[tri * 3 + k]);
                        }
                    }
                    else
                    {
                        float fw = Mathf.Clamp(FullMapMapStyle.TriangleWidth(ax, az, bx, bz, cx, cz), 0.5f, 8f);
                        cd.roadSkinTile.Add((byte)FullMapRoadKind.Lane1);
                        cd.roadSkinLf.Add(0f); cd.roadSkinLf.Add(1f); cd.roadSkinLf.Add(0f);
                        cd.roadSkinLon.Add(ax + az); cd.roadSkinLon.Add(bx + bz); cd.roadSkinLon.Add(cx + cz);
                        cd.roadSkinWidth.Add(fw); cd.roadSkinWidth.Add(fw); cd.roadSkinWidth.Add(fw);
                    }
                }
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
            // Same boundary edge set chains the roadside placement polylines
            // (TrackBuilder.FullMapProps.cs) - harvested here while the
            // per-tile welded mesh and edge map are still in hand.
            ChainRoadBoundary(roads, edges);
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
            ay = Mathf.Max(ay, ta + 0.05f);
            by = Mathf.Max(by, tb + 0.05f);
            float drop = Mathf.Max(0.18f, Mathf.Max(ay - ta, by - tb)); // was 0.35: forced a ~0.8 m causeway bank even where the gap is 0.12 m
            float run = Mathf.Clamp(drop * 1.15f + 0.25f, 0.4f, 15f);
            float a2x = ax + ox * run, a2z = az + oz * run;
            float b2x = bx + ox * run, b2z = bz + oz * run;
            float a2y = Mathf.Min(ay - 0.25f, FmHeightAt(a2x, a2z) - 0.45f);
            float b2y = Mathf.Min(by - 0.25f, FmHeightAt(b2x, b2z) - 0.45f);
            int id = FmCellIndex(mx, mz);
            // Flat shoulder apron: extends 2.6 m outward from the road edge at
            // the road-edge grade (emitted in AddFmShoulders), then the earth
            // skirt bank continues beyond it.
            // Scale the apron with the drawn carriageway (roads are 0.36x of
            // their real OSM width, FullMapMapStyle.VisualWidthScale).
            float shoulderW = 2.6f * FullMapMapStyle.VisualWidthScale;
            float sAx = ax + ox * shoulderW, sAz = az + oz * shoulderW;
            float sBx = bx + ox * shoulderW, sBz = bz + oz * shoulderW;
            var sh = _fmCellData[id].roadShoulder;
            sh.Add(ax); sh.Add(ay); sh.Add(az);
            sh.Add(bx); sh.Add(by); sh.Add(bz);
            sh.Add(sBx); sh.Add(by); sh.Add(sBz);
            sh.Add(ax); sh.Add(ay); sh.Add(az);
            sh.Add(sBx); sh.Add(by); sh.Add(sBz);
            sh.Add(sAx); sh.Add(ay); sh.Add(sAz);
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
        // Per-tile hill shaping (real DEM contrast + high-ground widening)
        // ------------------------------------------------------------------
        const int FmHillLutN = 512;
        const float FmHillMaxDevFrac = 0.08f; // accuracy cap: |dh| <= 8% of tile relief
        const float FmHillBlendBand = 140f;   // border feather so neighbouring tiles meet seamlessly
        const float FmRoadMaskInner = 120f;   // no hill warp within 120 m of any road
        const float FmRoadMaskOuter = 360f;   // full hill warp beyond 360 m
        const float FmRoadDistCell = 30f;
        int _fmRoadDistW, _fmRoadDistH;
        float[] _fmRoadDist;
        readonly float[] _fmTileRockArr = new float[24];

        // Coarse 30 m distance-to-road field over the world rect, built from
        // the bucketed roadTop soup (vertices + edge midpoints) and a two-pass
        // chamfer transform. Used to fade the hill shaping out toward roads.
        void BuildFmRoadDistanceField()
        {
            int gw = Mathf.CeilToInt((FM_MAX_X - FM_MIN_X) / FmRoadDistCell) + 1;
            int gh = Mathf.CeilToInt((FM_MAX_Z - FM_MIN_Z) / FmRoadDistCell) + 1;
            _fmRoadDistW = gw; _fmRoadDistH = gh;
            var d = new float[gw * gh];
            const float INF = 1e9f;
            for (int i = 0; i < d.Length; i++) d[i] = INF;
            void Mark(float x, float z)
            {
                int ix = Mathf.Clamp(Mathf.FloorToInt((x - FM_MIN_X) / FmRoadDistCell), 0, gw - 1);
                int iz = Mathf.Clamp(Mathf.FloorToInt((z - FM_MIN_Z) / FmRoadDistCell), 0, gh - 1);
                d[iz * gw + ix] = 0f;
            }
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var data = _fmCellData[ci];
                if (data == null || data.roadTop.Count < 9) continue;
                var list = data.roadTop;
                for (int i = 0; i + 8 < list.Count; i += 9)
                {
                    float ax = list[i], az = list[i + 2];
                    float bx = list[i + 3], bz = list[i + 5];
                    float cx = list[i + 6], cz = list[i + 8];
                    Mark(ax, az); Mark(bx, bz); Mark(cx, cz);
                    Mark((ax + bx) * 0.5f, (az + bz) * 0.5f);
                    Mark((bx + cx) * 0.5f, (bz + cz) * 0.5f);
                    Mark((cx + ax) * 0.5f, (cz + az) * 0.5f);
                    Mark((ax + bx + cx) / 3f, (az + bz + cz) / 3f);
                }
            }
            float w1 = FmRoadDistCell, w2 = FmRoadDistCell * 1.41421356f;
            for (int z = 0; z < gh; z++)
            {
                int row = z * gw;
                for (int x = 0; x < gw; x++)
                {
                    int idx = row + x;
                    float v = d[idx];
                    if (x > 0) v = Mathf.Min(v, d[idx - 1] + w1);
                    if (z > 0)
                    {
                        int up = idx - gw;
                        v = Mathf.Min(v, d[up] + w1);
                        if (x > 0) v = Mathf.Min(v, d[up - 1] + w2);
                        if (x < gw - 1) v = Mathf.Min(v, d[up + 1] + w2);
                    }
                    d[idx] = v;
                }
            }
            for (int z = gh - 1; z >= 0; z--)
            {
                int row = z * gw;
                for (int x = gw - 1; x >= 0; x--)
                {
                    int idx = row + x;
                    float v = d[idx];
                    if (x < gw - 1) v = Mathf.Min(v, d[idx + 1] + w1);
                    if (z < gh - 1)
                    {
                        int dn = idx + gw;
                        v = Mathf.Min(v, d[dn] + w1);
                        if (x > 0) v = Mathf.Min(v, d[dn - 1] + w2);
                        if (x < gw - 1) v = Mathf.Min(v, d[dn + 1] + w2);
                    }
                    d[idx] = v;
                }
            }
            _fmRoadDist = d;
        }

        float FmRoadDistAt(float wx, float wz)
        {
            if (_fmRoadDist == null) return 1e6f;
            float fx = Mathf.Clamp((wx - FM_MIN_X) / FmRoadDistCell, 0f, _fmRoadDistW - 1.001f);
            float fz = Mathf.Clamp((wz - FM_MIN_Z) / FmRoadDistCell, 0f, _fmRoadDistH - 1.001f);
            int ix = (int)fx, iz = (int)fz;
            float tx = fx - ix, tz = fz - iz;
            int a = iz * _fmRoadDistW + ix;
            float v00 = _fmRoadDist[a], v10 = _fmRoadDist[a + 1];
            float v01 = _fmRoadDist[a + _fmRoadDistW], v11 = _fmRoadDist[a + _fmRoadDistW + 1];
            return Mathf.Lerp(Mathf.Lerp(v00, v10, tx), Mathf.Lerp(v01, v11, tx), tz);
        }
        static readonly float[] FmColCenterX = { -7800f, -2600f, 2600f, 7800f };
        static readonly float[] FmRowCenterZ = { 10400f, 5200f, 0f, -5200f, -10400f, -14117.48f };

        // Continuous per-tile knob lookup (bilinear over tile centres) used by
        // the terrain palette so rock exposure fades across tile borders.
        float FmTileKnobBilinear(float x, float z, float[] vals)
        {
            if (vals == null) return 0f;
            int c0 = 0, c1 = 0; float tx = 0f;
            if (x <= FmColCenterX[0]) { c0 = c1 = 0; tx = 0f; }
            else if (x >= FmColCenterX[3]) { c0 = c1 = 3; tx = 0f; }
            else
            {
                for (int c = 0; c < 3; c++)
                {
                    if (x <= FmColCenterX[c + 1])
                    {
                        c0 = c; c1 = c + 1;
                        tx = (x - FmColCenterX[c]) / (FmColCenterX[c + 1] - FmColCenterX[c]);
                        break;
                    }
                }
            }
            int r0 = 0, r1 = 0; float tz = 0f;
            // FmRowCenterZ descends with z; blend the two nearest row centres.
            if (z >= FmRowCenterZ[0]) { r0 = r1 = 0; tz = 0f; }
            else if (z <= FmRowCenterZ[5]) { r0 = r1 = 5; tz = 0f; }
            else
            {
                for (int r = 0; r < 5; r++)
                {
                    if (z >= FmRowCenterZ[r + 1])
                    {
                        r0 = r; r1 = r + 1;
                        tz = (FmRowCenterZ[r] - z) / (FmRowCenterZ[r] - FmRowCenterZ[r + 1]);
                        break;
                    }
                }
            }
            float v00 = vals[r0 * 4 + c0], v10 = vals[r0 * 4 + c1];
            float v01 = vals[r1 * 4 + c0], v11 = vals[r1 * 4 + c1];
            return Mathf.Lerp(Mathf.Lerp(v00, v10, tx), Mathf.Lerp(v01, v11, tx), tz);
        }

        // Monotone per-tile DEM warp:
        //   f'(t) = 1 + a*cos(2*pi*(t-c)) + w*pi*cos(pi*t),  f(0)=0, f(1)=1
        // c is each tile's slope-weighted hillside elevation fraction, so the
        // real hillsides steepen most; w lifts high ground outward (wider
        // hills); peak/valley endpoints and monotonicity are preserved and the
        // deviation from the true DEM is capped at 8% of the tile relief.
        void BuildFmHillLut(FmTile t, float steep, float wide)
        {
            const int N = FmHillLutN;
            var lut = new float[N + 1];
            int nx = t.nx, ny = t.ny;
            // Slope-weighted elevation fraction from the raw 30 m DEM.
            double sw = 0, swt = 0;
            float range = Mathf.Max(t.hillHi - t.hillLo, 0.01f);
            for (int iz = 0; iz < ny - 1; iz++)
            {
                int ia = iz * nx;
                for (int ix = 0; ix < nx - 1; ix++, ia++)
                {
                    float a0 = t.h[ia], b = t.h[ia + 1], c0 = t.h[ia + nx];
                    float s = Mathf.Sqrt((b - a0) * (b - a0) / (t.dx * t.dx) + (c0 - a0) * (c0 - a0) / (t.dz * t.dz));
                    if (s < 1e-4f) continue;
                    float tm = ((a0 + b + c0) / 3f - t.hillLo) / range;
                    sw += s; swt += s * tm;
                }
            }
            float cc = sw > 1e-6 ? (float)(swt / sw) : 0.35f;
            cc = Mathf.Clamp(cc, 0.08f, 0.92f);
            t.hillCenter = cc;
            double acc = 0;
            lut[0] = 0f;
            for (int i = 0; i < N; i++)
            {
                float u = (i + 0.5f) / N;
                float g = 1f + steep * Mathf.Cos(2f * Mathf.PI * (u - cc)) + wide * Mathf.PI * Mathf.Cos(Mathf.PI * u);
                if (g < 0.05f) g = 0.05f;
                acc += g / N;
                lut[i + 1] = (float)acc;
            }
            float inv = acc > 1e-6 ? 1f / (float)acc : 1f;
            float maxDev = 0f;
            for (int i = 0; i <= N; i++)
            {
                float u = (float)i / N;
                lut[i] = Mathf.Clamp01(lut[i] * inv);
                float d = Mathf.Abs(lut[i] - u);
                if (d > maxDev) maxDev = d;
            }
            lut[0] = 0f; lut[N] = 1f;
            float sc = maxDev > FmHillMaxDevFrac ? FmHillMaxDevFrac / maxDev : 1f;
            if (sc < 1f)
            {
                for (int i = 1; i < N; i++)
                {
                    float u = (float)i / N;
                    lut[i] = u + (lut[i] - u) * sc;
                }
            }
            t.hillLut = lut;
        }

        float FmHillDelta(FmTile t, float rawH)
        {
            if (t == null || t.hillLut == null) return 0f;
            float range = t.hillHi - t.hillLo;
            if (range < 0.05f) return 0f;
            float tt = Mathf.Clamp01((rawH - t.hillLo) / range) * FmHillLutN;
            int i = Mathf.Min((int)tt, FmHillLutN - 1);
            float fr = tt - i;
            float f = Mathf.Lerp(t.hillLut[i], t.hillLut[i + 1], fr);
            return t.hillLo + range * f - rawH;
        }

        void ShapeFullMapTerrain()
        {
            if (_fmTiles == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Pass 1: raw tile range, slope-weighted hillside band, LUT.
            for (int ti = 0; ti < 24; ti++)
            {
                var t = _fmTiles[ti];
                if (t == null) continue;
                int row = ti / 4, col = ti % 4;
                string tn = ((char)('A' + row)).ToString() + (col + 1);
                FmTileTheme th = null;
                if (_fmThemes != null) _fmThemes.TryGetValue(tn, out th);
                if (th == null) th = _fmThemeDefault;
                float steep = Mathf.Clamp(th != null ? th.hillSteep : 0.30f, 0f, 0.70f);
                float wide = Mathf.Clamp(th != null ? th.hillWide : 0.012f, 0f, 0.04f);
                float rock = Mathf.Clamp01(th != null ? th.hillRock : 0.5f);
                float lo = float.MaxValue, hi = float.MinValue;
                var h = t.h;
                for (int i = 0; i < h.Length; i++) { if (h[i] < lo) lo = h[i]; if (h[i] > hi) hi = h[i]; }
                t.hillLo = lo; t.hillHi = hi; t.hillSteep = steep; t.hillWide = wide; t.hillRock = rock;
                BuildFmHillLut(t, steep, wide);
                _fmTileRockArr[ti] = rock;
            }
            // Pass 2: apply shaped height (blending neighbouring tile warps
            // over a 140 m border feather so tile edges stay watertight).
            for (int ti = 0; ti < 24; ti++)
            {
                var t = _fmTiles[ti];
                if (t == null) continue;
                int row = ti / 4, col = ti % 4;
                float x0 = -10400f + col * 5200f, x1 = x0 + 5200f;
                float zTop = 13000f - row * 5200f;
                float zBot = row == 5 ? FM_MIN_Z : zTop - 5200f;
                int nx = t.nx, ny = t.ny;
                var h = t.h;
                for (int iz = 0; iz < ny; iz++)
                {
                    float z = t.z0 + iz * t.dz;
                    float dB = z - zBot, dT = zTop - z;
                    float tB = 0f, tT = 0f;
                    if (row < 5 && dB < FmHillBlendBand)
                    { float e = Mathf.Clamp01(dB / FmHillBlendBand); tB = 0.5f * (1f - e * e * (3f - 2f * e)); }
                    if (row > 0 && dT < FmHillBlendBand)
                    { float e = Mathf.Clamp01(dT / FmHillBlendBand); tT = 0.5f * (1f - e * e * (3f - 2f * e)); }
                    float remZ = 1f - tB - tT;
                    for (int ix = 0; ix < nx; ix++)
                    {
                        float x = t.x0 + ix * t.dx;
                        float dL = x - x0, dR = x1 - x;
                        float tL = 0f, tR = 0f;
                        if (col > 0 && dL < FmHillBlendBand)
                        { float e = Mathf.Clamp01(dL / FmHillBlendBand); tL = 0.5f * (1f - e * e * (3f - 2f * e)); }
                        if (col < 3 && dR < FmHillBlendBand)
                        { float e = Mathf.Clamp01(dR / FmHillBlendBand); tR = 0.5f * (1f - e * e * (3f - 2f * e)); }
                        float remX = 1f - tL - tR;
                        float raw = h[iz * nx + ix];
                        float delta = 0f;
                        // Explicit weights: own row (remZ) and neighbour rows (tB/tT), each blended across x.
                        if (remZ > 0f)
                        {
                            if (remX > 0f) delta += remX * remZ * FmHillDelta(_fmTiles[row * 4 + col], raw);
                            if (tL > 0f) delta += tL * remZ * FmHillDelta(_fmTiles[row * 4 + col - 1], raw);
                            if (tR > 0f) delta += tR * remZ * FmHillDelta(_fmTiles[row * 4 + col + 1], raw);
                        }
                        if (tB > 0f)
                        {
                            int rn = row + 1;
                            if (remX > 0f) delta += remX * tB * FmHillDelta(_fmTiles[rn * 4 + col], raw);
                            if (tL > 0f) delta += tL * tB * FmHillDelta(_fmTiles[rn * 4 + col - 1], raw);
                            if (tR > 0f) delta += tR * tB * FmHillDelta(_fmTiles[rn * 4 + col + 1], raw);
                        }
                        if (tT > 0f)
                        {
                            int rp = row - 1;
                            if (remX > 0f) delta += remX * tT * FmHillDelta(_fmTiles[rp * 4 + col], raw);
                            if (tL > 0f) delta += tL * tT * FmHillDelta(_fmTiles[rp * 4 + col - 1], raw);
                            if (tR > 0f) delta += tR * tT * FmHillDelta(_fmTiles[rp * 4 + col + 1], raw);
                        }
                        if (delta != 0f)
                        {
                            float rd = FmRoadDistAt(x, z);
                            float me = Mathf.Clamp01((rd - FmRoadMaskInner) / (FmRoadMaskOuter - FmRoadMaskInner));
                            delta *= me * me * (3f - 2f * me);
                        }
                        h[iz * nx + ix] = raw + delta;
                    }
                }
            }
            sw.Stop();
            var c1 = _fmTiles[8];
            UnityEngine.Debug.Log($"TrackBuilder: fullmap hill shaping done in {sw.ElapsedMilliseconds} ms (24 tiles, cap {FmHillMaxDevFrac * 100f:0}% relief; C1 steep={c1?.hillSteep:0.00} center={c1?.hillCenter:0.00})");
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

        // Unique cells where a modular city-kit pavement plaza was emitted
        // (diagnostics for the all-quadrant coverage check).
        readonly HashSet<int> _fmCityKitCells = new HashSet<int>();
        // Cells/quadrants where the kit road-surface skin was emitted, plus
        // total overlay triangles emitted across unique cells.
        readonly HashSet<int> _fmCityKitRoadCells = new HashSet<int>();
        long _fmCityKitRoadTris;
        bool _fmCityKitRoadLogged;

        static int FmQuadrantsOf(HashSet<int> cellIds)
        {
            var q = new HashSet<string>();
            foreach (int id in cellIds)
            {
                int ci = id % FM_COLS, cz = id / FM_COLS;
                float cx = FM_MIN_X + (ci + 0.5f) * FM_CELL;
                float czw = FM_MIN_Z + (cz + 0.5f) * FM_CELL;
                q.Add(FmTileNameAt(cx, czw));
            }
            return q.Count;
        }

        public void FullMapCityKitCoverage(out int cells, out int quadrants)
        {
            cells = _fmCityKitCells.Count;
            quadrants = FmQuadrantsOf(_fmCityKitCells);
        }

        public void FullMapCityKitRoadCoverage(out int cells, out int quadrants, out long overlayTris)
        {
            cells = _fmCityKitRoadCells.Count;
            quadrants = FmQuadrantsOf(_fmCityKitRoadCells);
            overlayTris = _fmCityKitRoadTris;
        }

        // Urban fill diagnostics: textured city hull cells/quadrants and
        // attached city/lowrise building prefab cells/quadrants.
        public void FullMapCityBuildingCoverage(out int hullCells, out int hullQuadrants, out long hullCount,
            out int prefabCells, out int prefabQuadrants, out int prefabCount)
        {
            hullCells = _fmCityHullCells.Count;
            hullQuadrants = FmQuadrantsOf(_fmCityHullCells);
            hullCount = _fmCityHullCount;
            prefabCells = _fmCityPrefabCells.Count;
            prefabQuadrants = FmQuadrantsOf(_fmCityPrefabCells);
            prefabCount = _fmCityPrefabCount;
        }

        // Oak tree placement coverage (per-cell counts set on LOD0 builds).
        public void FullMapOakCoverage(out int treeCells, out int treeQuadrants, out long trees,
            out int bushCells, out int bushQuadrants, out long bushes)
        {
            var tset = new HashSet<int>();
            trees = 0;
            foreach (var kv in _fmOaksByCell)
            {
                if (kv.Value <= 0) continue;
                tset.Add(kv.Key);
                trees += kv.Value;
            }
            treeCells = tset.Count;
            treeQuadrants = FmQuadrantsOf(tset);
            var bset = new HashSet<int>();
            bushes = 0;
            foreach (var kv in _fmOakBushesByCell)
            {
                if (kv.Value <= 0) continue;
                bset.Add(kv.Key);
                bushes += kv.Value;
            }
            bushCells = bset.Count;
            bushQuadrants = FmQuadrantsOf(bset);
        }

        public void FullMapOakTileStats(string tileId, out int trees, out int bushes, out int cells,
            out int placeableCells, out float oakKnob)
        {
            trees = bushes = cells = placeableCells = 0;
            oakKnob = 0f;
            if (!FmTileBoundsOf(tileId, out float tx0, out float tx1, out float tz0, out float tz1)
                || _fmCellData == null) return;
            var th = _fmThemes != null && _fmThemes.TryGetValue(tileId, out var t) ? t : null;
            if (th != null) oakKnob = th.oaks;
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d == null) continue;
                float ccx = (d.x0 + d.x1) * 0.5f, ccz = (d.z0 + d.z1) * 0.5f;
                if (ccx < tx0 || ccx >= tx1 || ccz < tz0 || ccz >= tz1) continue;
                placeableCells++;
                if (_fmOaksByCell.TryGetValue(d.id, out int tc)) { trees += tc; if (tc > 0) cells++; }
                if (_fmOakBushesByCell.TryGetValue(d.id, out int bc)) bushes += bc;
            }
        }

        // Brand signage coverage across the map (all quadrants check).
        public void FullMapBrandCoverage(out int cells, out int quadrants, out long signs, out int namedHulls)
        {
            var set = new HashSet<int>();
            signs = 0;
            foreach (var kv in _fmSignsByCell)
            {
                if (kv.Value <= 0) continue;
                set.Add(kv.Key);
                signs += kv.Value;
            }
            cells = set.Count;
            quadrants = FmQuadrantsOf(set);
            namedHulls = _fmBuildingsTagged;
        }

        // Per-quadrant building stats for the 24-tile audit: real-scale
        // height distribution (2-story cities etc.), prefab/sign coverage.
        public void FullMapBuildingTileStats(string tileId,
            out int buildings, out int cells, out int urbanCells, out int namedHulls,
            out int prefabs, out int signs, out float hMin, out float hMed, out float hMax, out int overMax)
        {
            buildings = cells = urbanCells = namedHulls = prefabs = signs = overMax = 0;
            hMin = float.MaxValue; hMed = hMax = 0f;
            if (!FmTileBoundsOf(tileId, out float tx0, out float tx1, out float tz0, out float tz1)
                || _fmCellData == null) { hMin = 0f; return; }
            var heights = new List<float>();
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d == null) continue;
                float ccx = (d.x0 + d.x1) * 0.5f, ccz = (d.z0 + d.z1) * 0.5f;
                if (ccx < tx0 || ccx >= tx1 || ccz < tz0 || ccz >= tz1) continue;
                cells++;
                int n = d.buildings != null ? d.buildings.Count : 0;
                buildings += n;
                if (n >= FmUrbanMinHulls) urbanCells++;
                if (_fmPrefabsByCell.TryGetValue(d.id, out int pc)) prefabs += pc;
                if (_fmSignsByCell.TryGetValue(d.id, out int sc)) signs += sc;
                if (d.buildings == null) continue;
                for (int bi = 0; bi < n; bi++)
                {
                    var b = d.buildings[bi];
                    if (!string.IsNullOrEmpty(b.brand)) namedHulls++;
                    int hn = b.hull != null ? b.hull.Length / 2 : 0;
                    if (hn < 3) continue;
                    float area2 = 0f;
                    for (int k = 0; k < hn; k++)
                    {
                        int k2 = (k + 1) % hn;
                        area2 += b.hull[k * 2] * b.hull[k2 * 2 + 1] - b.hull[k2 * 2] * b.hull[k * 2 + 1];
                    }
                    float area = Mathf.Max(Mathf.Abs(area2) * 0.5f, 15f);
                    uint hsh = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(b.cx * 13f) ^ (int)(b.cz * 17f)));
                    float rh = FullMapBuildingRules.HeightFor(area, hsh, b.levels, b.heightM);
                    heights.Add(rh);
                    if (rh < hMin) hMin = rh;
                    if (rh > hMax) hMax = rh;
                    if (rh > FullMapBuildingRules.MaxHeight + 0.01f) overMax++;
                }
            }
            if (heights.Count == 0) { hMin = 0f; return; }
            heights.Sort();
            hMed = heights[heights.Count / 2];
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
            if (cell.railColGo != null) DestroyFmObj(cell.railColGo, immediate);
            if (cell.terrainColMesh != null) DestroyFmObj(cell.terrainColMesh, immediate);
            if (cell.roadColMesh != null) DestroyFmObj(cell.roadColMesh, immediate);
            if (cell.bldColMesh != null) DestroyFmObj(cell.bldColMesh, immediate);
            if (cell.railColMesh != null) DestroyFmObj(cell.railColMesh, immediate);
            if (cell.objGo != null) DestroyFmObj(cell.objGo, immediate);
            if (cell.objMesh != null) DestroyFmObj(cell.objMesh, immediate);
            if (cell.texGo != null) DestroyFmObj(cell.texGo, immediate);
            if (cell.texMesh != null) DestroyFmObj(cell.texMesh, immediate);
            cell.go = null; cell.mesh = null; cell.filter = null; cell.renderer = null;
            cell.texGo = null; cell.texMesh = null;
            cell.terrainColGo = null; cell.roadColGo = null; cell.bldColGo = null; cell.railColGo = null;
            cell.terrainColMesh = null; cell.roadColMesh = null; cell.bldColMesh = null; cell.railColMesh = null;
            cell.objGo = null; cell.objMesh = null;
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

        // Shared terrain tint (cell terrain and the distant collar use this so
        // the low-LOD horizon reads as the same landscape, not a colour seam).
        Color32 FmTerrainColor(float x, float z, float h, Vector3 nrm)
        {
            float lowN = FmNoise(x * 0.0036f + 2.1f, z * 0.0036f - 4.7f);
            float midN = FmNoise(x * 0.021f + 13f, z * 0.021f + 7f);
            float microN = FmNoise(x * 0.075f + 31f, z * 0.075f - 17f);
            float fieldN = FmNoise(x * 0.0017f + 41f, z * 0.0017f - 23f);
            float fieldN2 = FmNoise(x * 0.0046f - 12f, z * 0.0046f + 57f);
            float forestN = FmNoise(x * 0.0024f + 9f, z * 0.0024f - 3f);
            float elevT = Mathf.InverseLerp(120f, 760f, h);
            // Values are linear (Karera/Lite outputs linear->tonemap->sRGB).
            Color lowA = new Color(0.052f, 0.148f, 0.031f);
            Color lowB = new Color(0.112f, 0.255f, 0.060f);
            Color col = Color.Lerp(lowA, lowB, Mathf.SmoothStep(0.18f, 0.82f, lowN));

            // Lowland farmland / rice-field patchwork: large colour parcels
            // readable on the 30 m DEM grid at zero geometry cost.
            float lowland = 1f - Mathf.SmoothStep(170f, 330f, h);
            float flat = Mathf.SmoothStep(0.80f, 0.96f, nrm.y);
            float patch = Mathf.SmoothStep(0.50f, 0.66f, fieldN) * lowland * flat;
            Color rice = new Color(0.095f, 0.235f, 0.060f);
            Color pasture = new Color(0.180f, 0.255f, 0.080f);
            Color dryField = new Color(0.205f, 0.190f, 0.075f);
            Color fieldCol = Color.Lerp(rice, pasture, Mathf.SmoothStep(0.35f, 0.70f, fieldN2));
            fieldCol = Color.Lerp(fieldCol, dryField, Mathf.SmoothStep(0.68f, 0.92f, fieldN2) * 0.55f);
            col = Color.Lerp(col, fieldCol, patch * 0.62f);

            // Darker broadleaf forest-floor patches on the foothills and
            // slopes (forest belts read as volume on the widened hills).
            float slopeFace = 1f - nrm.y;
            float forest = Mathf.SmoothStep(0.48f, 0.70f, forestN)
                         * Mathf.Lerp(0.40f, 1f, Mathf.SmoothStep(0.03f, 0.30f, elevT));
            float hillBelt = Mathf.SmoothStep(170f, 360f, h) * (0.35f + 0.45f * slopeFace / 0.22f);
            forest = Mathf.Clamp01(forest + slopeFace * (0.35f + 0.55f * forestN) * 1.05f + hillBelt);
            col = Color.Lerp(col, new Color(0.016f, 0.055f, 0.021f), forest * 0.70f);

            // Highland pasture / forest tints above ~250 m.
            Color high = Color.Lerp(new Color(0.026f, 0.082f, 0.024f), new Color(0.050f, 0.132f, 0.040f), midN);
            col = Color.Lerp(col, high, Mathf.Clamp01(elevT * 1.15f));

            // Exposed rock / cliff faces: per-tile hillRock boosts the steep
            // band (starts ~20 deg, full cliff above ~40 deg) with strata
            // banding so the steeper hills read as rugged verticals.
            float rockK = FmTileKnobBilinear(x, z, _fmTileRockArr);
            float steep = Mathf.SmoothStep(0.060f, 0.245f, slopeFace);
            float strata = 0.5f + 0.5f * Mathf.Sin((h * 0.11f + midN * 3.4f) * Mathf.PI);
            Color rockCol = Color.Lerp(new Color(0.180f, 0.165f, 0.142f), new Color(0.400f, 0.362f, 0.300f),
                Mathf.Clamp01(midN * 0.50f + strata * 0.38f + rockK * 0.12f));
            float rk = Mathf.Clamp01(steep * (0.50f + 0.55f * rockK) + Mathf.Max(0f, elevT - 0.50f) * (0.28f + 0.32f * rockK));
            col = Color.Lerp(col, rockCol, rk);

            // Gentle baked slope contrast (dark steep faces, open flat fields)
            // on top of the live directional lighting.
            float shade = 0.82f + 0.17f * midN + 0.05f * (microN - 0.5f) + 0.12f * (nrm.y - 0.72f) - 0.05f * rockK * steep;
            shade = Mathf.Clamp(shade, 0.55f, 1.15f);
            return FmCol(col.r * shade, col.g * shade, col.b * shade);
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
            if (cell.railColGo != null) { DestroyFmObj(cell.railColGo, false); cell.railColGo = null; }
            if (cell.terrainColMesh != null) { DestroyFmObj(cell.terrainColMesh, false); cell.terrainColMesh = null; }
            if (cell.roadColMesh != null) { DestroyFmObj(cell.roadColMesh, false); cell.roadColMesh = null; }
            if (cell.bldColMesh != null) { DestroyFmObj(cell.bldColMesh, false); cell.bldColMesh = null; }
            if (cell.railColMesh != null) { DestroyFmObj(cell.railColMesh, false); cell.railColMesh = null; }
            if (cell.objGo != null) { DestroyFmObj(cell.objGo, false); cell.objGo = null; }
            if (cell.objMesh != null) { DestroyFmObj(cell.objMesh, false); cell.objMesh = null; }
            if (cell.texGo != null) { DestroyFmObj(cell.texGo, false); cell.texGo = null; }
            if (cell.texMesh != null) { DestroyFmObj(cell.texMesh, false); cell.texMesh = null; }

            int n = lod == 0 ? 24 : (lod == 1 ? 16 : (lod == 2 ? 12 : 8));
            // Bench-conformed node heights (load-time, see
            // ConformFullMapCellsToRoads); fall back to bilinear DEM if absent.
            float[] lodH = lod == 0 ? d.lod0H : lod == 1 ? d.lod1H : lod == 2 ? d.lod2H : d.lod3H;
            _fmLiftCap = lod == 0 ? float.MaxValue : lod == 1 ? 1.5f : 2.0f;
            _fmCurLod = lod;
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
                    float h = lodH != null ? lodH[iz * side + ix] : FmHeightAt(x, z);
                    gh[iz * side + ix] = h;
                    float hx = FmHeightAt(x + 2f, z) - FmHeightAt(x - 2f, z);
                    float hz = FmHeightAt(x, z + 2f) - FmHeightAt(x, z - 2f);
                    Vector3 nrm = new Vector3(-hx / 4f, 1f, -hz / 4f).normalized;
                    gv.Add(new Vector3(x, h, z));
                    gn.Add(nrm);
                    // colour by elevation/slope + low-frequency variation
                    gc.Add(FmTerrainColor(x, z, h, nrm));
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
            var objV = new List<Vector3>();
            var objN = new List<Vector3>();
            var objC = new List<Color32>();
            var objT = new List<int>();
            if (lod <= 1)
            {
                // Player-view LODs: LOD0 full high-poly roads, LOD1 the
                // 16 m-cluster decimated variant (fallback to full soup for
                // cells whose slice decimates to nothing).
                var roadSrc = lod == 0 ? d.roadTop : (d.roadL1.Count > 0 ? d.roadL1 : d.roadTop);
                var skirtSrc = lod == 0 ? d.roadSkirt : (d.skirtL1.Count > 0 ? d.skirtL1 : d.roadSkirt);
                // Ground covers first, carriageway + embankment last: draping
                // parks/water/trails over the lifted terrain used to paint green
                // park polygons on top of the road at near-level junctions.
                AddFmOverlay(d.water, 1, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(d.parks, 2, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(d.trails, 3, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(skirtSrc, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(roadSrc, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, roadColV, roadColT, lod == 0, null);
                AddFmShoulders(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt);
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, bldColV, bldColT, lod == 0, true, lod);
                AddFmRoadsideProps(d, gh, n, spanX, spanZ, x0, z0, objV, objN, objC, objT, bldColV, bldColT, lod);
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, lod);
                AddFmDressing(cell, d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, bldColV, bldColT, lod);
            }
            else if (lod == 2)
            {
                // Mid-far landscape keeps roads, water, towns and sparse proxies
                // visible out to 2.8 km so nothing pops out inside the fog.
                // Skirts included: without them LOD2 roads floated as bare
                // ribbons above the coarse grid on hillsides.
                AddFmOverlay(d.water, 1, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(d.skirtL2.Count > 0 ? d.skirtL2 : d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(d.roadL2.Count > 0 ? d.roadL2 : d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, false, 2);
                AddFmRoadsideProps(d, gh, n, spanX, spanZ, x0, z0, objV, objN, objC, objT, null, null, 2);
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, 2);
            }
            // LOD3 (> 2.8 km): terrain silhouette + low-poly road ribbon
            // (36 m-cluster variant) so far roads fade into the fog instead
            // of popping out at 2.8 km. No colliders/props at this range.
            else
            {
                AddFmOverlay(d.roadL2.Count > 0 ? d.roadL2 : d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(d.skirtL2.Count > 0 ? d.skirtL2 : d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
            }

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

            // ---- roadside objects mesh (separate GO; casts shadows at LOD0) ----
            if (objV.Count >= 3)
            {
                if (objC.Count != objV.Count || objN.Count != objV.Count)
                    UnityEngine.Debug.LogError($"FM OBJ MISMATCH cell {d.ci},{d.cz} lod {lod} v={objV.Count} n={objN.Count} c={objC.Count} t={objT.Count}");
                var om = new Mesh { name = $"FmObj_{d.ci}_{d.cz}_L{lod}" };
                om.indexFormat = objV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                om.SetVertices(objV);
                om.SetNormals(objN);
                om.SetColors(objC);
                om.SetTriangles(objT, 0);
                om.RecalculateBounds();
                cell.objMesh = om;
                var og = new GameObject($"FmObj_{d.ci}_{d.cz}");
                og.transform.SetParent(Root.transform, false);
                og.AddComponent<MeshFilter>().sharedMesh = om;
                var omr = og.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _fmWorldMat;
                omr.shadowCastingMode = lod == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                omr.receiveShadows = true;
                omr.lightProbeUsage = LightProbeUsage.Off;
                omr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                cell.objGo = og;
            }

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
                if (cell.railColMesh != null)
                {
                    cell.railColGo = MakeFmCollider($"FmRailCol_{d.ci}_{d.cz}", cell.railColMesh, null);
                    if (cell.railColGo != null && cell.railColGo.GetComponent<GuardRail>() == null)
                        cell.railColGo.AddComponent<GuardRail>();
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
        // Reference terrain height for lift/skirt-drape at a point: inside
        // the cell the rendered (bench-conformed) grid, outside it the
        // bilinear DEM; inside, clamped to [bilinear, bilinear+cap] so a
        // coarse LOD grid cannot excavate the road metres into the air
        // (cap is +inf at LOD0, 1.5 m at LOD1, 2.0 m at LOD2 - with the
        // bench-conformed grids the clamp rarely binds).
        // Owning cell's bench-conformed grid height at the current LOD
        // (the surface actually drawn there), for spill verts/feet whose XZ
        // lies outside the cell whose mesh is being built.
        bool FmOwnGridY(Vector3 p, int n, out float y)
        {
            y = 0f;
            if (_fmCellData == null) return false;
            var oc = _fmCellData[FmCellIndex(p.x, p.z)];
            if (oc == null) return false;
            float[] oh = _fmCurLod == 0 ? oc.lod0H : _fmCurLod == 1 ? oc.lod1H : _fmCurLod == 2 ? oc.lod2H : oc.lod3H;
            if (oh == null) return false;
            float ow = oc.x1 - oc.x0, od = oc.z1 - oc.z0;
            if (ow < 0.01f || od < 0.01f) return false;
            y = FmGridHeight(oh, n, (p.x - oc.x0) * n / ow, (p.z - oc.z0) * n / od);
            return true;
        }

        float FmRefY(Vector3 p, float[] gh, int n, float invX, float invZ, float x0, float z0, float spanX, float spanZ)
        {
            float bilinY = FmHeightAt(p.x, p.z);
            bool inside = !(p.x < x0 || p.x > x0 + spanX || p.z < z0 || p.z > z0 + spanZ);
            // Always prefer the OWNING cell's conformed grid (deterministic
            // FmCellIndex ownership) so a road/skin/shoulder vertex shared by
            // two adjacent cells' meshes evaluates the exact same reference
            // height on both sides - no step/sliver along cell borders.
            float gridY;
            if (FmOwnGridY(p, n, out float ownY)) gridY = ownY;
            else if (inside) gridY = FmGridHeight(gh, n, (p.x - x0) * invX, (p.z - z0) * invZ);
            else return bilinY; // spill vertex without an owning grid: raw DEM
            if (!inside) return gridY;
            float cap = _fmLiftCap;
            if (cap > 1e5f) return Mathf.Max(gridY, bilinY);
            return Mathf.Clamp(gridY, bilinY, bilinY + cap);
        }

        float FmRoadLiftY(Vector3 p, float[] gh, int n, float invX, float invZ, float x0, float z0, float spanX, float spanZ)
            => Mathf.Max(p.y, FmRefY(p, gh, n, invX, invZ, x0, z0, spanX, spanZ) + 0.05f);

        // LOD-invariant lifted road height for profile-anchored dressing
        // (dashes, start strips, bots, respawns): binary road Y lifted to
        // just above the bilinear DEM, matching the mesh lift closely.
        public float FullMapLiftedY(float x, float z, float srcY)
            => _fmReady ? Mathf.Max(srcY, FmHeightAt(x, z) + 0.05f) : srcY;

        // Flat road-edge shoulder apron (visual ground extension beside every
        // road edge, same level as the road edge, merged into the cell mesh).
        // The outer vertical edge drops to the drawn terrain so there is never
        // a see-through gap; the earth skirt bank continues underneath/beyond.
        void AddFmShoulders(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris)
        {
            var src = d.roadShoulder;
            if (src == null || src.Count < 18) return;
            float invX = n / Mathf.Max(spanX, 0.01f), invZ = n / Mathf.Max(spanZ, 0.01f);
            var th = FmThemeOf(d);
            string theme = th != null && th.theme != null ? th.theme : "valley";
            bool urban = FmUrbanMinHulls > 0 && FmUrbanCell(d);
            Color32 cA = urban ? FmCol(0.205f, 0.200f, 0.188f) : FmCol(0.155f, 0.140f, 0.112f);
            Color32 cB = urban ? FmCol(0.180f, 0.176f, 0.166f) : FmCol(0.132f, 0.118f, 0.094f);
            Color32 side = urban ? FmCol(0.075f, 0.073f, 0.068f) : FmCol(0.058f, 0.052f, 0.041f);
            float RawY(Vector3 p)
            {
                if (p.x >= x0 && p.x <= x0 + spanX && p.z >= z0 && p.z <= z0 + spanZ)
                    return FmGridHeight(gh, n, (p.x - x0) * invX, (p.z - z0) * invZ);
                return FmOwnGridY(p, n, out float oy) ? oy : FmHeightAt(p.x, p.z);
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c, Color32 ca, Color32 cb, Color32 cc)
            {
                int bi = v.Count;
                v.Add(a); v.Add(b); v.Add(c);
                nrm.Add(Vector3.up); nrm.Add(Vector3.up); nrm.Add(Vector3.up);
                col.Add(ca); col.Add(cb); col.Add(cc);
                tris.Add(bi); tris.Add(bi + 2); tris.Add(bi + 1);
            }
            void SideQuad(Vector3 a, Vector3 b, Color32 ca, Color32 cb)
            {
                // outer vertical earth drop from shoulder edge down to terrain
                float dyA = RawY(a) - 0.35f, dyB = RawY(b) - 0.35f;
                if (a.y <= dyA + 0.02f && b.y <= dyB + 0.02f) return;
                Vector3 a2 = new Vector3(a.x, Mathf.Min(dyA, a.y - 0.02f), a.z);
                Vector3 b2 = new Vector3(b.x, Mathf.Min(dyB, b.y - 0.02f), b.z);
                int bi = v.Count;
                v.Add(a); v.Add(b); v.Add(b2); v.Add(a2);
                Vector3 nn = Vector3.Cross(b - a, a2 - a).normalized;
                if (nn.sqrMagnitude < 0.01f) nn = Vector3.up;
                for (int k = 0; k < 4; k++) { nrm.Add(nn); col.Add(side); }
                tris.Add(bi); tris.Add(bi + 2); tris.Add(bi + 1);
                tris.Add(bi); tris.Add(bi + 3); tris.Add(bi + 2);
            }
            for (int i = 0; i + 17 < src.Count; i += 18)
            {
                Vector3 tA = new Vector3(src[i], src[i + 1], src[i + 2]);
                Vector3 tB = new Vector3(src[i + 3], src[i + 4], src[i + 5]);
                Vector3 sB = new Vector3(src[i + 6], src[i + 7], src[i + 8]);
                Vector3 sA = new Vector3(src[i + 15], src[i + 16], src[i + 17]);
                // Split long boundary edges so the outer drop follows terrain.
                float edgeLen = Vector2.Distance(new Vector2(tA.x, tA.z), new Vector2(tB.x, tB.z));
                int segs = Mathf.Clamp(Mathf.CeilToInt(edgeLen / 8f), 1, 8);
                for (int si = 0; si < segs; si++)
                {
                    float u0 = (float)si / segs, u1 = (float)(si + 1) / segs;
                    // Interpolate along the road edge (tA->tB) and laterally
                    // outward to the shoulder outer edge (sA->sB).
                    Vector3 pA0 = Vector3.Lerp(tA, tB, u0), pB0 = Vector3.Lerp(tA, tB, u1);
                    Vector3 pA1 = Vector3.Lerp(sA, sB, u0), pB1 = Vector3.Lerp(sA, sB, u1);
                    pA0.y = FmRoadLiftY(pA0, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    pB0.y = FmRoadLiftY(pB0, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    pA1.y = pA0.y; pB1.y = pB0.y; // flat extension, same level as road edge
                    // Do not build a shelf with a tall vertical curtain over
                    // cliff/steep embankment edges: the earth skirt bank owns
                    // those edges instead.
                    float dropA = pA1.y - RawY(pA1), dropB = pB1.y - RawY(pB1);
                    if (Mathf.Max(dropA, dropB) > 1.8f) continue;
                    Color32 ca = (si & 1) == 0 ? cA : cB;
                    Color32 cb = (si & 1) == 0 ? cB : cA;
                    Tri(pA0, pB0, pB1, ca, cb, cb);
                    Tri(pA0, pB1, pA1, ca, cb, ca);
                    SideQuad(pA1, pB1, ca, cb);
                }
            }
        }

        static bool FmTriOverlapAxis(float x1, float z1, float x2, float z2,
            float ax, float az, float bx, float bz, float cx, float cz,
            float dx, float dz, float ex, float ez, float fx, float fz)
        {
            float nx = z2 - z1, nz = x1 - x2;
            float p0 = ax * nx + az * nz, p1 = bx * nx + bz * nz, p2 = cx * nx + cz * nz;
            float q0 = dx * nx + dz * nz, q1 = ex * nx + ez * nz, q2 = fx * nx + fz * nz;
            float pmin = Mathf.Min(p0, Mathf.Min(p1, p2)), pmax = Mathf.Max(p0, Mathf.Max(p1, p2));
            float qmin = Mathf.Min(q0, Mathf.Min(q1, q2)), qmax = Mathf.Max(q0, Mathf.Max(q1, q2));
            return !(pmax < qmin - 1e-5f || qmax < pmin - 1e-5f);
        }

        // 2D separating-axis test for two triangles in XZ.
        static bool FmTriOverlap2D(float ax, float az, float bx, float bz, float cx, float cz,
            float dx, float dz, float ex, float ez, float fx, float fz)
        {
            return FmTriOverlapAxis(ax, az, bx, bz, ax, az, bx, bz, cx, cz, dx, dz, ex, ez, fx, fz)
                && FmTriOverlapAxis(bx, bz, cx, cz, ax, az, bx, bz, cx, cz, dx, dz, ex, ez, fx, fz)
                && FmTriOverlapAxis(cx, cz, ax, az, ax, az, bx, bz, cx, cz, dx, dz, ex, ez, fx, fz)
                && FmTriOverlapAxis(dx, dz, ex, ez, dx, dz, ex, ez, fx, fz, ax, az, bx, bz, cx, cz)
                && FmTriOverlapAxis(ex, ez, fx, fz, dx, dz, ex, ez, fx, fz, ax, az, bx, bz, cx, cz)
                && FmTriOverlapAxis(fx, fz, dx, dz, dx, dz, ex, ez, fx, fz, ax, az, bx, bz, cx, cz);
        }

        // layer: 0 road top, 1 water, 2 parks, 3 trails, 4 road skirt
        void AddFmOverlay(List<float> src, int layer, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, bool collectCollider, List<float> roadTop)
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
                default: c = FmCol(0.048f, 0.090f, 0.036f); drape = false; break; // grassy embankment (forest-matched)
            }
            float invX = n / spanX, invZ = n / spanZ;
            float splitLen = Mathf.Max(spanX / Mathf.Max(n, 1), spanZ / Mathf.Max(n, 1)) * 1.5f;

            void EmitTri(Vector3 q0, Vector3 q1, Vector3 q2) => EmitTriC(q0, q1, q2, c, c, c);

            void EmitTriC(Vector3 q0, Vector3 q1, Vector3 q2, Color32 c0, Color32 c1, Color32 c2)
            {
                Vector3 nn = layer == 4
                    ? Vector3.Cross(q1 - q0, q2 - q0).normalized
                    : Vector3.up;
                if (nn.sqrMagnitude < 0.01f) nn = Vector3.up;
                int b = v.Count;
                v.Add(q0); v.Add(q1); v.Add(q2);
                nrm.Add(nn); nrm.Add(nn); nrm.Add(nn);
                col.Add(c0); col.Add(c1); col.Add(c2);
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
                if (v.Count < 90000)
                {
                    float e01 = (q0.x - q1.x) * (q0.x - q1.x) + (q0.z - q1.z) * (q0.z - q1.z);
                    float e12 = (q1.x - q2.x) * (q1.x - q2.x) + (q1.z - q2.z) * (q1.z - q2.z);
                    float e20 = (q2.x - q0.x) * (q2.x - q0.x) + (q2.z - q0.z) * (q2.z - q0.z);
                    bool doSplit = depth < 3 && Mathf.Max(e01, Mathf.Max(e12, e20)) > splitLen * splitLen;
                    if (!doSplit && depth < 5)
                    {
                        // Adaptive: terrain grid above this facet's plane at
                        // its centroid (bench pulled toward a neighbouring
                        // arm) - subdivide so lifted midpoints push the road
                        // above the grid instead of the grid slicing through.
                        float cx = (q0.x + q1.x + q2.x) / 3f, cz = (q0.z + q1.z + q2.z) / 3f;
                        float planeY = (q0.y + q1.y + q2.y) / 3f;
                        float gridY = (cx >= x0 && cx <= x0 + spanX && cz >= z0 && cz <= z0 + spanZ)
                            ? FmGridHeight(gh, n, (cx - x0) * invX, (cz - z0) * invZ)
                            : FmHeightAt(cx, cz);
                        doSplit = gridY > planeY + 0.05f;
                    }
                    if (doSplit)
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

            // Skirts are re-draped against the CURRENT grid at emit time:
            // stored skirt tops (bilinear-lifted at load) could detach from
            // the grid-lifted road edge by metres at LOD1/LOD2, and stored
            // feet could float above the drawn terrain. Stored soup is
            // quads [topA, topB, outerB, topA, outerB, outerA]; tops re-lift
            // exactly like road edges, feet bury to ref-0.40, long quads
            // subdivide along the edge like EmitRoad. Top verts darken
            // (~x0.55) for a contact-AO gradient at the road edge.
            float FmRawGridY(Vector3 p)
            {
                if (p.x >= x0 && p.x <= x0 + spanX && p.z >= z0 && p.z <= z0 + spanZ)
                    return FmGridHeight(gh, n, (p.x - x0) * invX, (p.z - z0) * invZ);
                return FmOwnGridY(p, n, out float oy) ? oy : FmHeightAt(p.x, p.z);
            }

            void EmitSkirtQuad(Vector3 tA, Vector3 tB, Vector3 oB, Vector3 oA, int depth)
            {
                tA.y = FmRoadLiftY(tA, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                tB.y = FmRoadLiftY(tB, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                // Feet bury into the DRAWN grid (not the clamped lift ref);
                // if the effective drop to the drawn grid needs a longer
                // bank than stored, extend the foot outward along its
                // direction and re-bury at the new XZ (bounded 45 m).
                oB.y = Mathf.Min(oB.y, FmRawGridY(oB) - 0.40f);
                oA.y = Mathf.Min(oA.y, FmRawGridY(oA) - 0.40f);
                float runB = Mathf.Sqrt((oB.x - tB.x) * (oB.x - tB.x) + (oB.z - tB.z) * (oB.z - tB.z));
                float runA = Mathf.Sqrt((oA.x - tA.x) * (oA.x - tA.x) + (oA.z - tA.z) * (oA.z - tA.z));
                float wantB = Mathf.Clamp((tB.y - FmRawGridY(oB)) * 1.05f + 0.5f, runB, 16f);
                float wantA = Mathf.Clamp((tA.y - FmRawGridY(oA)) * 1.05f + 0.5f, runA, 16f);
                if (wantB > runB + 0.05f && runB > 0.1f)
                {
                    float k = wantB / runB;
                    oB.x = tB.x + (oB.x - tB.x) * k; oB.z = tB.z + (oB.z - tB.z) * k;
                    oB.y = Mathf.Min(FmRawGridY(oB), FmHeightAt(oB.x, oB.z)) - 0.40f;
                }
                if (wantA > runA + 0.05f && runA > 0.1f)
                {
                    float k = wantA / runA;
                    oA.x = tA.x + (oA.x - tA.x) * k; oA.z = tA.z + (oA.z - tA.z) * k;
                    oA.y = Mathf.Min(FmRawGridY(oA), FmHeightAt(oA.x, oA.z)) - 0.40f;
                }
                if (depth < 3 && v.Count < 90000)
                {
                    float eTop = (tA.x - tB.x) * (tA.x - tB.x) + (tA.z - tB.z) * (tA.z - tB.z);
                    float eOut = (oA.x - oB.x) * (oA.x - oB.x) + (oA.z - oB.z) * (oA.z - oB.z);
                    if (Mathf.Max(eTop, eOut) > splitLen * splitLen)
                    {
                        Vector3 mT = (tA + tB) * 0.5f, mO = (oA + oB) * 0.5f;
                        EmitSkirtQuad(tA, mT, mO, oA, depth + 1);
                        EmitSkirtQuad(mT, tB, oB, mO, depth + 1);
                        return;
                    }
                }
                var topCol = new Color32((byte)Mathf.RoundToInt(c.r * 0.80f), (byte)Mathf.RoundToInt(c.g * 0.80f), (byte)Mathf.RoundToInt(c.b * 0.80f), 255);
                var outCol = new Color32((byte)Mathf.Min(255, Mathf.RoundToInt(c.r * 1.0f)), (byte)Mathf.Min(255, Mathf.RoundToInt(c.g * 1.0f)), (byte)Mathf.Min(255, Mathf.RoundToInt(c.b * 1.0f)), 255);
                EmitTriC(tA, tB, oB, topCol, topCol, outCol);
                EmitTriC(tA, oB, oA, topCol, outCol, outCol);
            }

            if (layer == 4)
            {
                for (int i = 0; i + 17 < src.Count; i += 18)
                {
                    Vector3 tA = new Vector3(src[i], src[i + 1], src[i + 2]);
                    Vector3 tB = new Vector3(src[i + 3], src[i + 4], src[i + 5]);
                    Vector3 oB = new Vector3(src[i + 6], src[i + 7], src[i + 8]);
                    Vector3 oA = new Vector3(src[i + 15], src[i + 16], src[i + 17]);
                    EmitSkirtQuad(tA, tB, oB, oA, 0);
                }
                return;
            }

            // Drape layers (water/parks/trails) sit at gridY+0.16, which is
            // slightly ABOVE the road visual where terrain bench-conform pulls
            // the grid toward roadY-0.08: a water/river or trail polygon that
            // overlaps a road footprint painted a huge flat sheet over the
            // carriageway. Subdivide drape triangles only inside the road
            // corridor and tuck vertices near the road under the terrain
            // (hidden by the road shoulder apron), so roads always stay clean.
            bool hasRoads = roadTop != null && roadTop.Count >= 9;
            float rMinX = float.MaxValue, rMaxX = float.MinValue, rMinZ = float.MaxValue, rMaxZ = float.MinValue;
            if (hasRoads)
            {
                for (int ri = 0; ri + 8 < roadTop.Count; ri += 9)
                {
                    float ax0 = roadTop[ri], az0 = roadTop[ri + 2];
                    float bx0 = roadTop[ri + 3], bz0 = roadTop[ri + 5];
                    float cx0 = roadTop[ri + 6], cz0 = roadTop[ri + 8];
                    float tmnx = Mathf.Min(ax0, Mathf.Min(bx0, cx0)), tmxx = Mathf.Max(ax0, Mathf.Max(bx0, cx0));
                    float tmnz = Mathf.Min(az0, Mathf.Min(bz0, cz0)), tmxz = Mathf.Max(az0, Mathf.Max(bz0, cz0));
                    if (tmnx < rMinX) rMinX = tmnx; if (tmxx > rMaxX) rMaxX = tmxx;
                    if (tmnz < rMinZ) rMinZ = tmnz; if (tmxz > rMaxZ) rMaxZ = tmxz;
                }
            }
            bool RoadAabbNear(float minx, float maxx, float minz, float maxz)
            {
                const float pad = 1.15f;
                if (maxx + pad < rMinX || minx - pad > rMaxX || maxz + pad < rMinZ || minz - pad > rMaxZ) return false;
                for (int ri = 0; ri + 8 < roadTop.Count; ri += 9)
                {
                    float ax0 = roadTop[ri], az0 = roadTop[ri + 2];
                    float bx0 = roadTop[ri + 3], bz0 = roadTop[ri + 5];
                    float cx0 = roadTop[ri + 6], cz0 = roadTop[ri + 8];
                    float tmnx = Mathf.Min(ax0, Mathf.Min(bx0, cx0)) - pad, tmxx = Mathf.Max(ax0, Mathf.Max(bx0, cx0)) + pad;
                    if (maxx < tmnx || minx > tmxx) continue;
                    float tmnz = Mathf.Min(az0, Mathf.Min(bz0, cz0)) - pad, tmxz = Mathf.Max(az0, Mathf.Max(bz0, cz0)) + pad;
                    if (maxz >= tmnz && minz <= tmxz) return true;
                }
                return false;
            }
            // Lifted road-top triangles (XZ inflated by 0.15 m so shared
            // edges count as overlap) used to tuck drape leaves under roads.
            // A coarse 32 m bucket grid keeps leaf-vs-road tests local.
            const float rInflate = 0.15f;
            int rTriN = hasRoads ? roadTop.Count / 9 : 0;
            var rP = rTriN > 0 ? new float[rTriN * 9] : null;
            var rMaxY = rTriN > 0 ? new float[rTriN] : null;
            var rBB = rTriN > 0 ? new float[rTriN * 4] : null;
            float rgX0 = 0f, rgZ0 = 0f, rgStep = 32f;
            int gbx = 0, gbz = 0;
            List<int>[] rBuckets = null;
            if (rTriN > 0)
            {
                float rmnx = float.MaxValue, rmxx = float.MinValue, rmnz = float.MaxValue, rmxz = float.MinValue;
                for (int k = 0; k < rTriN; k++)
                {
                    int ri = k * 9;
                    float ax0 = roadTop[ri], ay0 = roadTop[ri + 1], az0 = roadTop[ri + 2];
                    float bx0 = roadTop[ri + 3], by0 = roadTop[ri + 4], bz0 = roadTop[ri + 5];
                    float cx0 = roadTop[ri + 6], cy0 = roadTop[ri + 7], cz0 = roadTop[ri + 8];
                    float ryA = FmRoadLiftY(new Vector3(ax0, ay0, az0), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    float ryB = FmRoadLiftY(new Vector3(bx0, by0, bz0), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    float ryC = FmRoadLiftY(new Vector3(cx0, cy0, cz0), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    float gx = (ax0 + bx0 + cx0) / 3f, gz = (az0 + bz0 + cz0) / 3f;
                    float iax, iaz, ibx, ibz, icx, icz;
                    float dax = ax0 - gx, daz = az0 - gz, dal = Mathf.Sqrt(dax * dax + daz * daz);
                    if (dal > 1e-4f) { iax = ax0 + dax / dal * rInflate; iaz = az0 + daz / dal * rInflate; } else { iax = ax0; iaz = az0; }
                    float dbx = bx0 - gx, dbz = bz0 - gz, dbl = Mathf.Sqrt(dbx * dbx + dbz * dbz);
                    if (dbl > 1e-4f) { ibx = bx0 + dbx / dbl * rInflate; ibz = bz0 + dbz / dbl * rInflate; } else { ibx = bx0; ibz = bz0; }
                    float dcx = cx0 - gx, dcz = cz0 - gz, dcl = Mathf.Sqrt(dcx * dcx + dcz * dcz);
                    if (dcl > 1e-4f) { icx = cx0 + dcx / dcl * rInflate; icz = cz0 + dcz / dcl * rInflate; } else { icx = cx0; icz = cz0; }
                    int o = k * 9;
                    rP[o] = iax; rP[o + 1] = ryA; rP[o + 2] = iaz;
                    rP[o + 3] = ibx; rP[o + 4] = ryB; rP[o + 5] = ibz;
                    rP[o + 6] = icx; rP[o + 7] = ryC; rP[o + 8] = icz;
                    rMaxY[k] = Mathf.Max(ryA, Mathf.Max(ryB, ryC));
                    int bo = k * 4;
                    float tmnx = Mathf.Min(iax, Mathf.Min(ibx, icx)), tmxx = Mathf.Max(iax, Mathf.Max(ibx, icx));
                    float tmnz = Mathf.Min(iaz, Mathf.Min(ibz, icz)), tmxz = Mathf.Max(iaz, Mathf.Max(ibz, icz));
                    rBB[bo] = tmnx; rBB[bo + 1] = tmxx; rBB[bo + 2] = tmnz; rBB[bo + 3] = tmxz;
                    if (tmnx < rmnx) rmnx = tmnx; if (tmxx > rmxx) rmxx = tmxx;
                    if (tmnz < rmnz) rmnz = tmnz; if (tmxz > rmxz) rmxz = tmxz;
                }
                rgX0 = rmnx; rgZ0 = rmnz;
                gbx = Mathf.Clamp(Mathf.CeilToInt((rmxx - rmnx) / rgStep) + 1, 1, 96);
                gbz = Mathf.Clamp(Mathf.CeilToInt((rmxz - rmnz) / rgStep) + 1, 1, 96);
                rBuckets = new List<int>[gbx * gbz];
                for (int k = 0; k < rTriN; k++)
                {
                    int bo = k * 4;
                    int x0b = Mathf.Clamp((int)((rBB[bo] - rgX0) / rgStep), 0, gbx - 1);
                    int x1b = Mathf.Clamp((int)((rBB[bo + 1] - rgX0) / rgStep), 0, gbx - 1);
                    int z0b = Mathf.Clamp((int)((rBB[bo + 2] - rgZ0) / rgStep), 0, gbz - 1);
                    int z1b = Mathf.Clamp((int)((rBB[bo + 3] - rgZ0) / rgStep), 0, gbz - 1);
                    for (int bz = z0b; bz <= z1b; bz++)
                        for (int bx = x0b; bx <= x1b; bx++)
                        {
                            int bi = bz * gbx + bx;
                            if (rBuckets[bi] == null) rBuckets[bi] = new List<int>();
                            rBuckets[bi].Add(k);
                        }
                }
            }

            void EmitDrapeSafe(Vector3 p0, Vector3 p1, Vector3 p2, int depth)
            {
                if (hasRoads && depth < 11)
                {
                    float e01 = (p0.x - p1.x) * (p0.x - p1.x) + (p0.z - p1.z) * (p0.z - p1.z);
                    float e12 = (p1.x - p2.x) * (p1.x - p2.x) + (p1.z - p2.z) * (p1.z - p2.z);
                    float e20 = (p2.x - p0.x) * (p2.x - p0.x) + (p2.z - p0.z) * (p2.z - p0.z);
                    if (Mathf.Max(e01, Mathf.Max(e12, e20)) > 2.0f) // > ~1.4 m edge near roads
                    {
                        float minx = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x)), maxx = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                        float minz = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z)), maxz = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                        if (RoadAabbNear(minx, maxx, minz, maxz))
                        {
                            Vector3 m01 = new Vector3((p0.x + p1.x) * 0.5f, 0f, (p0.z + p1.z) * 0.5f);
                            Vector3 m12 = new Vector3((p1.x + p2.x) * 0.5f, 0f, (p1.z + p2.z) * 0.5f);
                            Vector3 m20 = new Vector3((p2.x + p0.x) * 0.5f, 0f, (p2.z + p0.z) * 0.5f);
                            EmitDrapeSafe(p0, m01, m20, depth + 1);
                            EmitDrapeSafe(m01, p1, m12, depth + 1);
                            EmitDrapeSafe(m20, m12, p2, depth + 1);
                            EmitDrapeSafe(m01, m12, m20, depth + 1);
                            return;
                        }
                    }
                }
                float gy0 = FmGridHeight(gh, n, (p0.x - x0) * invX, (p0.z - z0) * invZ);
                float gy1 = FmGridHeight(gh, n, (p1.x - x0) * invX, (p1.z - z0) * invZ);
                float gy2 = FmGridHeight(gh, n, (p2.x - x0) * invX, (p2.z - z0) * invZ);
                float yMin = Mathf.Min(gy0, Mathf.Min(gy1, gy2));
                float yMax = Mathf.Max(gy0, Mathf.Max(gy1, gy2));
                float y0, y1, y2;
                if (yMax - yMin > 6f)
                {
                    // Steep cliff face: hold the overlay at the lowest vertex
                    // so parks/trails/water tuck under the rock instead of
                    // hanging as vertical sheets.
                    y0 = y1 = y2 = yMin + 0.12f;
                }
                else
                {
                    y0 = gy0 + 0.16f; y1 = gy1 + 0.16f; y2 = gy2 + 0.16f;
                }
                if (rTriN > 0)
                {
                    // If this leaf overlaps a road top and the drape surface
                    // would sit at/above that road (flat or bench-grade road;
                    // a bridge high above the grid stays untouched), push the
                    // whole leaf under both the terrain grid and the road top
                    // so the carriageway always stays clean.
                    float minx = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x)), maxx = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                    float minz = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z)), maxz = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                    float leafMaxY = Mathf.Max(y0, Mathf.Max(y1, y2));
                    bool tuck = false;
                    float roadTopY = float.MinValue;
                    if (maxx >= rgX0 && minx <= rgX0 + gbx * rgStep && maxz >= rgZ0 && minz <= rgZ0 + gbz * rgStep)
                    {
                        int x0b = Mathf.Clamp((int)((minx - rgX0) / rgStep), 0, gbx - 1);
                        int x1b = Mathf.Clamp((int)((maxx - rgX0) / rgStep), 0, gbx - 1);
                        int z0b = Mathf.Clamp((int)((minz - rgZ0) / rgStep), 0, gbz - 1);
                        int z1b = Mathf.Clamp((int)((maxz - rgZ0) / rgStep), 0, gbz - 1);
                        for (int bz = z0b; bz <= z1b; bz++)
                            for (int bx = x0b; bx <= x1b; bx++)
                            {
                                var bk = rBuckets[bz * gbx + bx];
                                if (bk == null) continue;
                                for (int mi = 0; mi < bk.Count; mi++)
                                {
                                    int k = bk[mi];
                                    int bo = k * 4;
                                    if (maxx < rBB[bo] || minx > rBB[bo + 1] || maxz < rBB[bo + 2] || minz > rBB[bo + 3]) continue;
                                    if (leafMaxY <= rMaxY[k] - 0.02f) continue;
                                    int o = k * 9;
                                    if (!FmTriOverlap2D(p0.x, p0.z, p1.x, p1.z, p2.x, p2.z,
                                            rP[o], rP[o + 2], rP[o + 3], rP[o + 5], rP[o + 6], rP[o + 8])) continue;
                                    tuck = true;
                                    if (rMaxY[k] > roadTopY) roadTopY = rMaxY[k];
                                }
                            }
                    }
                    if (tuck)
                    {
                        float roadDrop = roadTopY - 0.30f;
                        y0 = Mathf.Min(y0, gy0 - 0.40f, roadDrop);
                        y1 = Mathf.Min(y1, gy1 - 0.40f, roadDrop);
                        y2 = Mathf.Min(y2, gy2 - 0.40f, roadDrop);
                    }
                }
                p0.y = y0; p1.y = y1; p2.y = y2;
                EmitTri(p0, p1, p2);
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
                    EmitDrapeSafe(p0, p1, p2, 0);
                    continue;
                }
                EmitTri(p0, p1, p2);
            }
        }

        // Deterministic low-poly vegetation from the Low-poly Nature Pack merged
        // into each near/medium cell (themed per tile via fullmap_tiles.json):
        //  - canopy trees (pine/cypress/columnar/broadleaf/dead/bigdead) with
        //    full detail + contact blob at LOD0, proxies at LOD1/LOD2
        //  - understory (bush1/2, plant2, rosette, lowleaf, flower, reeds,
        //    grasstuft, stone1-3, mushroom1/2, log, root) at LOD0 only
        // Theme knobs: trees (canopy density), understory (ground cover).
        void AddFmVegetation(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris, int lod)
        {
            if (!_fmNatureReady || lod > 2) return;
            var th = FmThemeOf(d);
            float treeMul = th != null ? th.trees : 1f;
            float underMul = th != null ? th.understory : 1f;
            // Rugged hill tiles carry a denser forest belt (matching the
            // heavily wooded Cordillera/Sierra foothills in Google Maps).
            float hillSteep = th != null ? Mathf.Clamp01(th.hillSteep / 0.48f) : 0.5f;
            treeMul *= 1f + 0.38f * hillSteep;
            string theme = th != null && th.theme != null ? th.theme : "valley";
            bool highland = theme == "highland" || theme == "ridge";
            uint s = FmHash((uint)(d.id * 2654435761u + 0x9e3779b9u));
            if (s == 0u) s = 1u;
            float Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return (s & 0xffffffu) / 16777216f; }
            int target = lod == 0 ? Mathf.Clamp(Mathf.RoundToInt(52f * treeMul), 6, 116)
                       : lod == 1 ? Mathf.Clamp(Mathf.RoundToInt(24f * treeMul), 2, 72)
                       : Mathf.Clamp(Mathf.RoundToInt(15f * treeMul), 3, 34);
            int attemptsMax = target * (lod == 0 ? 4 : 3);
            int placed = 0;
            float invX = n / spanX, invZ = n / spanZ;
            FmBeginBlockGrid(d, x0, z0, spanX, spanZ, 9f, 7f, 2.5f, 3f);
            for (int att = 0; att < attemptsMax && placed < target; att++)
            {
                float x = x0 + Next() * spanX;
                float z = z0 + Next() * spanZ;
                float h = FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                float fnoise = FmNoise(x * 0.0018f + 9.1f, z * 0.0018f - 4.2f);
                float f2 = FmNoise(x * 0.0065f - 2.2f, z * 0.0065f + 7.5f);
                float forest = Mathf.SmoothStep(0.30f, 0.66f, fnoise);
                float elevT = Mathf.SmoothStep(150f, 320f, h);
                float prob = (0.22f + 0.55f * forest + 0.35f * f2) * (0.55f + 0.55f * elevT);
                if (Next() > prob) continue;
                if (d.buildings.Count > 80 && Next() < 0.55f) continue;
                float hx1 = FmHeightAt(x + 4f, z), hx0 = FmHeightAt(x - 4f, z);
                float hz1 = FmHeightAt(x, z + 4f), hz0 = FmHeightAt(x, z - 4f);
                Vector3 tn = new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized;
                if (tn.y < 0.76f) continue; // forested slopes up to ~40 deg
                byte blk = FmBlockAt(x, z);
                if ((blk & 1) != 0 && FmNearTris(d.roadTop, x, z, 9f)) continue;
                if ((blk & 2) != 0 && FmNearTris(d.water, x, z, 2.5f)) continue;
                if ((blk & 4) != 0 && FmNearTris(d.trails, x, z, 2.5f)) continue;
                if ((blk & 8) != 0 && FmNearBuildings(d.buildings, x, z, 3.0f)) continue;
                float roll = Next();
                NatureSpecies sp;
                if (highland)
                    sp = roll < 0.40f ? _fmPine : roll < 0.58f ? _fmCypress : roll < 0.72f ? _fmColumnar
                       : roll < 0.88f ? _fmBroadleaf : roll < 0.95f ? _fmDead : _fmBigDead;
                else
                    sp = roll < 0.20f ? _fmPine : roll < 0.36f ? _fmCypress : roll < 0.58f ? _fmColumnar
                       : roll < 0.86f ? _fmBroadleaf : roll < 0.93f ? _fmDead : _fmBigDead;
                if (sp == null) continue;
                bool useProxy = lod >= 1 && sp.Proxy != null;
                Vector3[] sv = useProxy ? sp.PVerts : sp.DVerts;
                Vector3[] sn = useProxy ? sp.PNormals : sp.DNormals;
                Color[] sc = useProxy ? sp.PColors : sp.DColors;
                int[] st = useProxy ? sp.PTris : sp.DTris;
                if (sv == null || st == null || st.Length == 0) continue;
                float hMin, hMax;
                if (sp == _fmBroadleaf) { hMin = 7f; hMax = 12f; }
                else if (sp == _fmPine) { hMin = 9f; hMax = 15f; }
                else if (sp == _fmDead || sp == _fmBigDead) { hMin = 6f; hMax = 11f; }
                else if (sp == _fmCypress) { hMin = 8f; hMax = 14f; }
                else { hMin = 7f; hMax = 12f; }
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
                    Color cc = sc != null && i < sc.Length ? sc[i] : Color.white;
                    col.Add(FmCol(cc.r * tint.r, cc.g * tint.g, cc.b * tint.b));
                }
                for (int i = 0; i < st.Length; i++) tris.Add(baseIdx + st[i]);
                if (lod == 0)
                {
                    var blobCol = FmCol(0.02f, 0.03f, 0.015f);
                    float brad = 1.5f * scale;
                    int bb = v.Count;
                    v.Add(new Vector3(x, h + 0.06f, z)); nrm.Add(Vector3.up); col.Add(blobCol);
                    for (int ri = 0; ri < 8; ri++)
                    {
                        float ang = ri / 8f * Mathf.PI * 2f;
                        float px = x + Mathf.Cos(ang) * brad, pz = z + Mathf.Sin(ang) * brad;
                        float py = FmGridHeight(gh, n, (px - x0) * invX, (pz - z0) * invZ) + 0.04f;
                        v.Add(new Vector3(px, py, pz)); nrm.Add(Vector3.up); col.Add(blobCol);
                    }
                    for (int ri = 0; ri < 8; ri++)
                    {
                        int ri2 = (ri + 1) % 8;
                        tris.Add(bb); tris.Add(bb + 1 + ri2); tris.Add(bb + 1 + ri);
                    }
                }
                placed++;
            }

            // Understory ground cover (LOD0 only): bush / plant / flower /
            // reeds / grasstuft / stone / mushroom / log / root species.
            if (lod == 0 && underMul > 0.01f)
            {
                int uTarget = Mathf.Clamp(Mathf.RoundToInt(58f * underMul), 0, 100);
                uint us = FmHash((uint)(d.id * 2246822519u + 0x85ebca6bu));
                if (us == 0u) us = 1u;
                float UNext() { us ^= us << 13; us ^= us >> 17; us ^= us << 5; return (us & 0xffffffu) / 16777216f; }
                int uPlaced = 0;
                for (int att = 0; att < uTarget * 3 && uPlaced < uTarget && v.Count < 150000; att++)
                {
                    float x = x0 + UNext() * spanX;
                    float z = z0 + UNext() * spanZ;
                    float cl = FmNoise(x * 0.016f + 21f, z * 0.016f - 13f);
                    if (UNext() > 0.18f + 1.0f * cl) continue;
                    float h = FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                    float hx1 = FmHeightAt(x + 3f, z), hx0 = FmHeightAt(x - 3f, z);
                    float hz1 = FmHeightAt(x, z + 3f), hz0 = FmHeightAt(x, z - 3f);
                    Vector3 tn = new Vector3(-(hx1 - hx0) / 6f, 1f, -(hz1 - hz0) / 6f).normalized;
                    if (tn.y < 0.72f) continue;
                    byte blkU = FmBlockAt(x, z);
                    if ((blkU & 1) != 0 && FmNearTris(d.roadTop, x, z, 6.2f)) continue;
                    if ((blkU & 2) != 0 && FmNearTris(d.water, x, z, 0.8f)) continue;
                    if ((blkU & 4) != 0 && FmNearTris(d.trails, x, z, 1.2f)) continue;
                    if ((blkU & 8) != 0 && FmNearBuildings(d.buildings, x, z, 2.0f)) continue;
                    float ur = UNext();
                    NatureSpecies sp;
                    bool nearWater = (blkU & 2) != 0 && FmNearTris(d.water, x, z, 7f);
                    if (ur < 0.15f) sp = _fmBush1;
                    else if (ur < 0.28f) sp = _fmBush2;
                    else if (ur < 0.38f) sp = _fmPlant2;
                    else if (ur < 0.46f) sp = _fmRosette;
                    else if (ur < 0.55f) sp = _fmLowLeaf;
                    else if (ur < 0.64f) sp = _fmFlower;
                    else if (ur < 0.70f) sp = nearWater || UNext() < 0.25f ? _fmReeds : _fmGrasstuft;
                    else if (ur < 0.79f) sp = _fmGrasstuft;
                    else if (ur < 0.85f) sp = _fmStone1;
                    else if (ur < 0.89f) sp = _fmStone2;
                    else if (ur < 0.92f) sp = _fmStone3;
                    else if (ur < 0.94f) sp = _fmMushroom1;
                    else if (ur < 0.96f) sp = _fmMushroom2;
                    else if (ur < 0.985f) sp = _fmLog;
                    else sp = _fmRoot;
                    if (sp == null) continue;
                    Vector3[] sv = sp.DVerts; Vector3[] sn = sp.DNormals; Color[] sc = sp.DColors; int[] st = sp.DTris;
                    if (sv == null || st == null || st.Length == 0) continue;
                    float uscale = sp == _fmBush1 || sp == _fmBush2 ? 0.55f + UNext() * 0.55f : 0.75f + UNext() * 0.65f;
                    float yaw = UNext() * 360f;
                    float br = 0.84f + UNext() * 0.30f;
                    Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
                    Vector3 pos = new Vector3(x, h - 0.06f, z);
                    int baseIdx = v.Count;
                    Matrix4x4 m = Matrix4x4.TRS(pos, rot, new Vector3(uscale, uscale, uscale));
                    for (int i = 0; i < sv.Length; i++)
                    {
                        v.Add(m.MultiplyPoint3x4(sv[i]));
                        Vector3 nn = sn != null && i < sn.Length ? rot * sn[i] : Vector3.up;
                        nrm.Add(nn.sqrMagnitude > 1e-6f ? nn.normalized : Vector3.up);
                        Color cc = sc != null && i < sc.Length ? sc[i] : Color.white;
                        col.Add(FmCol(cc.r * br, cc.g * br, cc.b * br));
                    }
                    for (int i = 0; i < st.Length; i++) tris.Add(baseIdx + st[i]);
                    uPlaced++;
                }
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
            List<Vector3> colV, List<int> colT, bool collectCollider, bool allowUpgrade = true, int lod = 0)
        {
            if (d.buildings == null || d.buildings.Count == 0) return;
            float invX = n / spanX, invZ = n / spanZ;
            var thB = FmThemeOf(d);
            var budB = new FmBldBudget();
            for (int bi = 0; bi < d.buildings.Count; bi++)
            {
                var b = d.buildings[bi];
                int hn = b.hull.Length / 2;
                if (hn < 3) continue;
                // Upgraded buildings (atlas house / landmark / gas station)
                // skip the prism here; AddFmDressing emits their models and
                // colliders with the identical budgeted selection.
                if (_fmDressReady && allowUpgrade)
                {
                    var bplan = FmPlanBuilding(d, thB, budB, bi, b, gh, n, x0, z0, invX, invZ, lod);
                    if (bplan.kind != FmBldKind.Prism) continue;
                }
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
                float realH = FullMapBuildingRules.HeightFor(footprint, hsh, b.levels, b.heightM);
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
        // Distant terrain collar (fixes the visible "world cut")
        // ------------------------------------------------------------------
        // The streamed ring stops at FM_LOAD_RADIUS (4.55 km) and the camera
        // far plane used to clip at 4 km, so the ground ended against the sky
        // before the 4.2 km fog finished. This single low-poly mesh (one draw
        // call, ~46k tris) samples the same tile DEM out to the world bounds
        // plus a 6 km collar, closing the horizon so the view below eye level
        // is always fog-coloured instead of empty sky.
        //
        // It is deliberately sunk 120 m: beyond the streamed ring everything
        // is past the 4.2 km fog end, so height is invisible, while inside
        // the ring the streamed LOD0-3 terrain always wins the depth test and
        // the collar can never poke through a ridge. (A 240 m grid chord can
        // deviate tens of metres from the fine DEM on sharp crests.)
        void BuildFullMapFarTerrain()
        {
            if (Root == null || _fmWorldMat == null || _fmTiles == null) return;
            const float EXT = 6000f;  // collar beyond the world bounds
            const float STEP = 240f;  // ~46k tris total, one draw call
            const float SINK = 120f;
            float gx0 = FM_MIN_X - EXT, gx1 = FM_MAX_X + EXT;
            float gz0 = FM_MIN_Z - EXT, gz1 = FM_MAX_Z + EXT;
            int nx = Mathf.CeilToInt((gx1 - gx0) / STEP);
            int nz = Mathf.CeilToInt((gz1 - gz0) / STEP);
            float sx = (gx1 - gx0) / nx, sz = (gz1 - gz0) / nz;
            int side = nx + 1, rows = nz + 1;
            var hs = new float[side * rows];

            // Inside the tile grid: the exact DEM. Outside: clamp to the
            // nearest world edge and blend down to the floor over 3 km, so
            // the collar leaves the map smoothly instead of as a cliff.
            float Sample(float x, float z)
            {
                if (x >= FM_MIN_X && x <= FM_MAX_X && z >= FM_MIN_Z && z <= FM_MAX_Z)
                    return FmHeightAt(x, z);
                float cx = Mathf.Clamp(x, FM_MIN_X, FM_MAX_X);
                float cz = Mathf.Clamp(z, FM_MIN_Z, FM_MAX_Z);
                float ox = Mathf.Max(0f, Mathf.Max(FM_MIN_X - x, x - FM_MAX_X));
                float oz = Mathf.Max(0f, Mathf.Max(FM_MIN_Z - z, z - FM_MAX_Z));
                float d = Mathf.Sqrt(ox * ox + oz * oz);
                float t = Mathf.Clamp01((d - 400f) / 2600f);
                t = t * t * (3f - 2f * t);
                return Mathf.Lerp(FmHeightAt(cx, cz), _fmFloorY + 40f, t);
            }

            for (int iz = 0; iz < rows; iz++)
            {
                float z = gz0 + sz * iz;
                for (int ix = 0; ix < side; ix++) hs[iz * side + ix] = Sample(gx0 + sx * ix, z);
            }

            var verts = new List<Vector3>(side * rows);
            var norms = new List<Vector3>(side * rows);
            var cols = new List<Color32>(side * rows);
            var tris = new List<int>(nx * nz * 6);
            for (int iz = 0; iz < rows; iz++)
            {
                float z = gz0 + sz * iz;
                for (int ix = 0; ix < side; ix++)
                {
                    float x = gx0 + sx * ix;
                    float h = hs[iz * side + ix];
                    float hl = hs[iz * side + Mathf.Max(0, ix - 1)];
                    float hr = hs[iz * side + Mathf.Min(nx, ix + 1)];
                    float hd = hs[Mathf.Max(0, iz - 1) * side + ix];
                    float hu = hs[Mathf.Min(nz, iz + 1) * side + ix];
                    float ddx = (ix > 0 && ix < nx) ? 2f * sx : sx;
                    float ddz = (iz > 0 && iz < nz) ? 2f * sz : sz;
                    var nrm = new Vector3((hl - hr) / ddx, 1f, (hd - hu) / ddz).normalized;
                    verts.Add(new Vector3(x, h - SINK, z));
                    norms.Add(nrm);
                    cols.Add(FmTerrainColor(x, z, h, nrm));
                }
            }
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    int i00 = iz * side + ix, i10 = i00 + 1, i01 = i00 + side, i11 = i01 + 1;
                    tris.Add(i00); tris.Add(i11); tris.Add(i10);
                    tris.Add(i00); tris.Add(i01); tris.Add(i11);
                }
            }

            if (_fmFarTerrainGo != null) { DestroyFmObj(_fmFarTerrainGo, false); _fmFarTerrainGo = null; }
            if (_fmFarTerrainMesh != null) { DestroyFmObj(_fmFarTerrainMesh, false); _fmFarTerrainMesh = null; }
            var mesh = new Mesh { name = "FullMapFarTerrain" };
            mesh.indexFormat = IndexFormat.UInt16;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            _fmFarTerrainMesh = mesh;
            var go = new GameObject("FullMapFarTerrain");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _fmWorldMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _fmFarTerrainGo = go;
            UnityEngine.Debug.Log($"TrackBuilder: fullmap far terrain {side}x{rows} verts, {tris.Count / 3} tris, collar {EXT:0} m");
        }

        // ------------------------------------------------------------------
        // Full-map local minimap (real road network around the player)
        // ------------------------------------------------------------------
        public void PaintFullMapMinimap(Color32[] px, int size, float centerX, float centerZ, float spanM)
        {
            if (px == null || size < 8) return;
            var bg = FullMapMapStyle.Background;
            for (int i = 0; i < px.Length; i++) px[i] = bg;
            if (!_fmDataLoaded || _fmCellData == null) return;
            float x0 = centerX - spanM * 0.5f, z0 = centerZ - spanM * 0.5f;
            float scale = (size - 1) / Mathf.Max(spanM, 1f);
            float x1 = x0 + spanM, z1 = z0 + spanM;

            // Land cover: parks -> water -> trails -> buildings.
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d.x1 < x0 || d.x0 > x1 || d.z1 < z0 || d.z0 > z1) continue;
                if (d.parks.Count > 0) FmPaintTris(d.parks, FullMapMapStyle.Park, px, size, x0, z0, scale);
                if (d.water.Count > 0) FmPaintTris(d.water, FullMapMapStyle.Water, px, size, x0, z0, scale);
                if (d.trails.Count > 0) FmPaintTris(d.trails, FullMapMapStyle.Trail, px, size, x0, z0, scale);
                if (d.buildings.Count > 0) FmPaintBuildings(d.buildings, px, size, x0, z0, scale);
            }
            // Roads by class, thin -> thick so main roads stay readable on top.
            for (int k = 0; k < 4; k++)
            {
                var col = FullMapMapStyle.RoadColors[k];
                var kind = (FullMapRoadKind)k;
                for (int ci = 0; ci < _fmCellData.Length; ci++)
                {
                    var d = _fmCellData[ci];
                    if (d.x1 < x0 || d.x0 > x1 || d.z1 < z0 || d.z0 > z1) continue;
                    if (d.roadTop.Count > 0)
                        FmPaintRoadTrisByKind(d.roadTop, kind, col, px, size, x0, z0, scale);
                }
            }
            // Route spine: dark casing first, then bright route colour.
            if (Profile != null && Profile.Points != null)
            {
                var pts = Profile.Points;
                for (int pass = 0; pass < 2; pass++)
                {
                    float rad = pass == 0 ? 2.8f : 1.6f;
                    var col = pass == 0 ? FullMapMapStyle.RouteCasing : FullMapMapStyle.Route;
                    for (int i = 0; i < pts.Length; i += 2)
                    {
                        float pxa = (pts[i].x - x0) * scale, pya = (pts[i].z - z0) * scale;
                        if (pxa < -4 || pya < -4 || pxa > size + 4 || pya > size + 4) continue;
                        FmPaintDisc(px, size, Mathf.RoundToInt(pxa), Mathf.RoundToInt(pya), rad, col);
                    }
                }
                int sx = Mathf.RoundToInt((pts[0].x - x0) * scale), sy = Mathf.RoundToInt((pts[0].z - z0) * scale);
                FmPaintDisc(px, size, sx, sy, 5.2f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, sx, sy, 3.2f, FullMapMapStyle.Route);
                if (pts.Length > 1)
                {
                    int ex = Mathf.RoundToInt((pts[pts.Length - 1].x - x0) * scale);
                    int ey = Mathf.RoundToInt((pts[pts.Length - 1].z - z0) * scale);
                    FmPaintDisc(px, size, ex, ey, 4.2f, FullMapMapStyle.Start);
                    FmPaintDisc(px, size, ex, ey, 2.4f, FullMapMapStyle.RouteCasing);
                }
            }
        }

        static void FmPaintRoadTrisByKind(List<float> src, FullMapRoadKind kind, Color32 col,
            Color32[] px, int size, float x0, float z0, float scale)
        {
            int n = src.Count;
            for (int i = 0; i + 8 < n; i += 9)
            {
                float axw = src[i], azw = src[i + 2], bxw = src[i + 3], bzw = src[i + 5], cxw = src[i + 6], czw = src[i + 8];
                float w = FullMapMapStyle.TriangleWidth(axw, azw, bxw, bzw, cxw, czw);
                if (FullMapMapStyle.KindOfWidth(w) != kind) continue;
                float ax = (axw - x0) * scale, ay = (azw - z0) * scale;
                float bx = (bxw - x0) * scale, by = (bzw - z0) * scale;
                float cx = (cxw - x0) * scale, cy = (czw - z0) * scale;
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

        // Whole-world overview for the M overlay. Roads at this scale are
        // sub-texel (~0.3 px wide), so the painter rasterises the road
        // triangle edges into a mask and dilates it twice; the 24-tile
        // network stays connected without a second giant mesh. One-time
        // cost on first open (logged by KareraUI).
        public bool PaintFullMapOverview(Color32[] px, int size, out float minX, out float minZ, out float spanM)
        {
            float worldW = FM_MAX_X - FM_MIN_X, worldH = FM_MAX_Z - FM_MIN_Z;
            // 3.5% padding so markers at the world boundary (the route starts
            // on the southern edge) are not clipped by the frame.
            spanM = Mathf.Max(worldW, worldH) * 1.035f;
            minX = (FM_MIN_X + FM_MAX_X) * 0.5f - spanM * 0.5f;
            minZ = (FM_MIN_Z + FM_MAX_Z) * 0.5f - spanM * 0.5f;
            if (px == null || size < 64 || px.Length < size * size) return false;
            int n2 = size * size;
            var bg = FullMapMapStyle.Background;
            for (int i = 0; i < n2; i++) px[i] = bg;
            if (!_fmDataLoaded || _fmCellData == null || _fmTiles == null) return false;
            float scale = (size - 1) / spanM;

            // Broad land cover first; parks/water polygons stay readable at
            // the full-map texel size (~18 m).
            var park = FullMapMapStyle.Park;
            var water = FullMapMapStyle.Water;
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d == null) continue;
                if (d.parks.Count > 0) FmPaintTris(d.parks, park, px, size, minX, minZ, scale);
                if (d.water.Count > 0) FmPaintTris(d.water, water, px, size, minX, minZ, scale);
            }

            // Faint 4 x 6 tile grid under the roads so the A1..F4 teleport
            // buttons map directly to regions on the overview.
            float[] gridX = { FM_MIN_X, -5200f, 0f, 5200f, FM_MAX_X };
            float[] gridZ = { FM_MIN_Z, -13000f, -7800f, -2600f, 2600f, 7800f, FM_MAX_Z };
            var gridCol = FullMapMapStyle.GridLine;
            for (int gi = 0; gi < gridX.Length; gi++)
                FmBlendLineV(px, size, gridX[gi], minX, scale, gridCol, gi == 0 || gi == gridX.Length - 1 ? 0.26f : 0.15f);
            for (int gi = 0; gi < gridZ.Length; gi++)
                FmBlendLineH(px, size, gridZ[gi], minZ, scale, gridCol, gi == 0 || gi == gridZ.Length - 1 ? 0.26f : 0.15f);

            // Roads: classify each triangle by its cross-section width, build
            // one edge mask per class, then dilate thin -> thick so the four
            // road types are distinct in colour and visual weight.
            var masks = new bool[4][];
            for (int k = 0; k < 4; k++) masks[k] = new bool[n2];
            for (int ci = 0; ci < _fmCellData.Length; ci++)
            {
                var d = _fmCellData[ci];
                if (d == null || d.roadTop.Count == 0) continue;
                var src = d.roadTop;
                for (int i = 0; i + 8 < src.Count; i += 9)
                {
                    float axw = src[i], azw = src[i + 2], bxw = src[i + 3], bzw = src[i + 5], cxw = src[i + 6], czw = src[i + 8];
                    float w = FullMapMapStyle.TriangleWidth(axw, azw, bxw, bzw, cxw, czw);
                    int kind = (int)FullMapMapStyle.KindOfWidth(w);
                    var mask = masks[kind];
                    float ax = (axw - minX) * scale, ay = (azw - minZ) * scale;
                    float bx = (bxw - minX) * scale, by = (bzw - minZ) * scale;
                    float cx = (cxw - minX) * scale, cy = (czw - minZ) * scale;
                    FmMaskLine(mask, size, ax, ay, bx, by);
                    FmMaskLine(mask, size, bx, by, cx, cy);
                    FmMaskLine(mask, size, cx, cy, ax, ay);
                }
            }
            var tmp = new bool[n2];
            int[] dilate = { 1, 1, 2, 3 }; // local 1/2-lane 3px, 2-lane+bike 5px, 4-lane main 7px
            for (int k = 0; k < 4; k++)
            {
                var mask = masks[k];
                int r = dilate[k];
                if (r > 0)
                {
                    FmDilateMask(mask, tmp, size, r, true);
                    FmDilateMask(tmp, mask, size, r, false);
                }
                var col = FullMapMapStyle.RoadColors[k];
                for (int i = 0; i < n2; i++) if (mask[i]) px[i] = col;
            }

            // Route spine: dark casing then bright route colour; start/finish discs.
            if (Profile != null && Profile.Points != null && Profile.Points.Length > 1)
            {
                var pts = Profile.Points;
                for (int pass = 0; pass < 2; pass++)
                {
                    float rad = pass == 0 ? 2.8f : 1.65f;
                    var col = pass == 0 ? FullMapMapStyle.RouteCasing : FullMapMapStyle.Route;
                    for (int i = 0; i < pts.Length; i += 2)
                    {
                        int ix = Mathf.RoundToInt((pts[i].x - minX) * scale);
                        int iy = Mathf.RoundToInt((pts[i].z - minZ) * scale);
                        if (ix < -4 || iy < -4 || ix > size + 4 || iy > size + 4) continue;
                        FmPaintDisc(px, size, ix, iy, rad, col);
                    }
                }
                int sxp = Mathf.RoundToInt((pts[0].x - minX) * scale);
                int syp = Mathf.RoundToInt((pts[0].z - minZ) * scale);
                FmPaintDisc(px, size, sxp, syp, 5.2f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, sxp, syp, 3.1f, FullMapMapStyle.Route);
                int ex = Mathf.RoundToInt((pts[pts.Length - 1].x - minX) * scale);
                int ey = Mathf.RoundToInt((pts[pts.Length - 1].z - minZ) * scale);
                FmPaintDisc(px, size, ex, ey, 4.4f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, ex, ey, 2.5f, FullMapMapStyle.RouteCasing);
            }
            return true;
        }

        static void FmBlendPixel(Color32[] px, int idx, Color32 c, float a)
        {
            var p = px[idx];
            px[idx] = new Color32(
                (byte)Mathf.RoundToInt(p.r + (c.r - p.r) * a),
                (byte)Mathf.RoundToInt(p.g + (c.g - p.g) * a),
                (byte)Mathf.RoundToInt(p.b + (c.b - p.b) * a), 255);
        }

        static void FmBlendLineV(Color32[] px, int size, float wx, float minX, float scale, Color32 col, float a)
        {
            int ix = Mathf.RoundToInt((wx - minX) * scale);
            if (ix < 0 || ix >= size) return;
            for (int y = 0; y < size; y++) FmBlendPixel(px, y * size + ix, col, a);
        }

        static void FmBlendLineH(Color32[] px, int size, float wz, float minZ, float scale, Color32 col, float a)
        {
            int iy = Mathf.RoundToInt((wz - minZ) * scale);
            if (iy < 0 || iy >= size) return;
            int row = iy * size;
            for (int x = 0; x < size; x++) FmBlendPixel(px, row + x, col, a);
        }

        static void FmMaskLine(bool[] mask, int size, float x0, float y0, float x1, float y1)
        {
            float dx = x1 - x0, dy = y1 - y0;
            int steps = Mathf.CeilToInt(Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)));
            int px = Mathf.RoundToInt(x0), py = Mathf.RoundToInt(y0);
            if (steps <= 0)
            {
                if ((uint)px < (uint)size && (uint)py < (uint)size) mask[py * size + px] = true;
                return;
            }
            if (steps > size * 2) steps = size * 2; // clamp runaway/NaN safety
            float sx = dx / steps, sy = dy / steps, x = x0, y = y0;
            for (int i = 0; i <= steps; i++, x += sx, y += sy)
            {
                px = Mathf.RoundToInt(x); py = Mathf.RoundToInt(y);
                if ((uint)px < (uint)size && (uint)py < (uint)size) mask[py * size + px] = true;
            }
        }

        static void FmDilateMask(bool[] src, bool[] dst, int size, int radius, bool horizontal)
        {
            System.Array.Clear(dst, 0, dst.Length);
            for (int y = 0; y < size; y++)
            {
                int row = y * size;
                if (horizontal)
                {
                    for (int x = 0; x < size; x++)
                    {
                        int lo = Mathf.Max(0, x - radius), hi = Mathf.Min(size - 1, x + radius);
                        bool on = false;
                        for (int k = lo; k <= hi; k++) { if (src[row + k]) { on = true; break; } }
                        dst[row + x] = on;
                    }
                }
                else
                {
                    for (int x = 0; x < size; x++)
                    {
                        int lo = Mathf.Max(0, y - radius), hi = Mathf.Min(size - 1, y + radius);
                        bool on = false;
                        for (int k = lo; k <= hi; k++) { if (src[k * size + x]) { on = true; break; } }
                        dst[row + x] = on;
                    }
                }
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
        /// <summary>Tile id (A1..F4) at a world position; same grid as FmTileNameAt.</summary>
        public string FullMapTileAt(Vector3 world) => FmTileNameAt(world.x, world.z);

        static bool FmTileBoundsOf(string tileId, out float x0, out float x1, out float z0, out float z1)
        {
            x0 = x1 = z0 = z1 = 0f;
            if (string.IsNullOrEmpty(tileId) || tileId.Length < 2) return false;
            int row = char.ToUpperInvariant(tileId[0]) - 'A';
            int col = tileId[1] - '1';
            if (row < 0 || row > 5 || col < 0 || col > 3) return false;
            x0 = FM_MIN_X + col * 5200f;
            x1 = x0 + 5200f;
            switch (row)
            {
                case 0: z0 = 7800f; z1 = 13000f; break;   // A
                case 1: z0 = 2600f; z1 = 7800f; break;    // B
                case 2: z0 = -2600f; z1 = 2600f; break;   // C
                case 3: z0 = -7800f; z1 = -2600f; break;  // D
                case 4: z0 = -13000f; z1 = -7800f; break; // E
                default: z0 = FM_MIN_Z; z1 = -13000f; break; // F (short southern row)
            }
            return true;
        }

        /// <summary>Nearest road point to the centre of tile A1..F4, constrained
        /// to lie inside that tile. Used by the full-map tile teleport buttons.</summary>
        public bool TryTeleportPointInTile(string tileId, Vector3 preferredForward, out Vector3 pos, out Vector3 forward)
        {
            pos = Vector3.zero; forward = Vector3.forward;
            if (!FmTileBoundsOf(tileId, out float x0, out float x1, out float z0, out float z1)) return false;
            Vector3 centre = new Vector3((x0 + x1) * 0.5f, 0f, (z0 + z1) * 0.5f);
            if (!_fmDataLoaded || _fmCellData == null)
                return TryNearestRoadPoint(centre, preferredForward, out pos, out forward);
            int ci0 = Mathf.Clamp(Mathf.FloorToInt((x0 - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int ci1 = Mathf.Clamp(Mathf.FloorToInt((x1 - 0.01f - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int cz0 = Mathf.Clamp(Mathf.FloorToInt((z0 - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            int cz1 = Mathf.Clamp(Mathf.FloorToInt((z1 - 0.01f - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            float bestD2 = float.MaxValue;
            bool found = false;
            Vector3 bestPos = centre, bestCentroid = centre, bestFwd = Vector3.forward;
            for (int cz = cz0; cz <= cz1; cz++)
            {
                for (int ci = ci0; ci <= ci1; ci++)
                {
                    var data = _fmCellData[cz * FM_COLS + ci];
                    if (data == null) continue;
                    var list = data.roadTop;
                    for (int i = 0; i + 8 < list.Count; i += 9)
                    {
                        Vector3 a = new Vector3(list[i], list[i + 1], list[i + 2]);
                        Vector3 b = new Vector3(list[i + 3], list[i + 4], list[i + 5]);
                        Vector3 c = new Vector3(list[i + 6], list[i + 7], list[i + 8]);
                        ClosestOnTriXZ(centre, a, b, c, out Vector3 cp, out float d2);
                        if (cp.x < x0 + 2f || cp.x > x1 - 2f || cp.z < z0 + 2f || cp.z > z1 - 2f) continue;
                        if (d2 < bestD2)
                        {
                            bestD2 = d2; bestPos = cp; found = true;
                            bestCentroid = (a + b + c) / 3f;
                            Vector3 e1 = b - a, e2 = c - a, e3 = c - b;
                            Vector3 bestEdge = e1.sqrMagnitude >= e2.sqrMagnitude
                                ? (e1.sqrMagnitude >= e3.sqrMagnitude ? e1 : e3)
                                : (e2.sqrMagnitude >= e3.sqrMagnitude ? e2 : e3);
                            bestFwd = new Vector3(bestEdge.x, 0f, bestEdge.z);
                        }
                    }
                }
            }
            if (!found)
                return TryNearestRoadPoint(centre, preferredForward, out pos, out forward);
            Vector3 toC = bestCentroid - bestPos; toC.y = 0f;
            float dC = toC.magnitude;
            if (dC > 0.05f)
            {
                float nudge = Mathf.Min(0.45f, dC * 0.25f);
                bestPos.x += toC.x / dC * nudge;
                bestPos.z += toC.z / dC * nudge;
            }
            bestPos.x = Mathf.Clamp(bestPos.x, x0 + 1f, x1 - 1f);
            bestPos.z = Mathf.Clamp(bestPos.z, z0 + 1f, z1 - 1f);
            if (bestFwd.sqrMagnitude < 0.01f) bestFwd = new Vector3(0f, 0f, 1f);
            bestFwd.Normalize();
            Vector3 pf = new Vector3(preferredForward.x, 0f, preferredForward.z);
            if (pf.sqrMagnitude > 0.01f && Vector3.Dot(bestFwd, pf) < 0f) bestFwd = -bestFwd;
            pos = bestPos;
            pos.y = FullMapLiftedY(pos.x, pos.z, pos.y);
            forward = bestFwd;
            return true;
        }

        public bool TryNearestRoadPoint(Vector3 world, Vector3 preferredForward, out Vector3 pos, out Vector3 forward)
        {
            pos = world; forward = preferredForward.sqrMagnitude > 0.01f ? preferredForward.normalized : Vector3.forward;
            if (!_fmDataLoaded || _fmCellData == null) return false;
            int pc = Mathf.Clamp(Mathf.FloorToInt((world.x - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int pz = Mathf.Clamp(Mathf.FloorToInt((world.z - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            float bestD2 = float.MaxValue;
            bool found = false;
            Vector3 bestPos = world, bestCentroid = world, bestFwd = forward;
            // Expand ring by ring; after ring r, any unscanned cell is at
            // least r*FM_CELL away, so a nearest point closer than that is
            // guaranteed global and we can stop early (fast respawn/runtime
            // off-road scan).
            for (int ring = 1; ring <= 4; ring++)
            {
                for (int cz = pz - ring; cz <= pz + ring; cz++)
                {
                    if (cz < 0 || cz >= FM_ROWS) continue;
                    for (int ci = pc - ring; ci <= pc + ring; ci++)
                    {
                        if (ci < 0 || ci >= FM_COLS) continue;
                        if (ring > 1 && Mathf.Abs(ci - pc) < ring && Mathf.Abs(cz - pz) < ring) continue; // shell only
                        var data = _fmCellData[cz * FM_COLS + ci];
                        if (data == null) continue;
                        var list = data.roadTop;
                        for (int i = 0; i + 8 < list.Count; i += 9)
                        {
                            Vector3 a = new Vector3(list[i], list[i + 1], list[i + 2]);
                            Vector3 b = new Vector3(list[i + 3], list[i + 4], list[i + 5]);
                            Vector3 c = new Vector3(list[i + 6], list[i + 7], list[i + 8]);
                            ClosestOnTriXZ(world, a, b, c, out Vector3 cp, out float distSq);
                            if (distSq < bestD2)
                            {
                                bestD2 = distSq; bestPos = cp; found = true;
                                bestCentroid = (a + b + c) / 3f;
                                Vector3 e1 = b - a, e2 = c - a, e3 = c - b;
                                Vector3 bestEdge = e1.sqrMagnitude >= e2.sqrMagnitude
                                    ? (e1.sqrMagnitude >= e3.sqrMagnitude ? e1 : e3)
                                    : (e2.sqrMagnitude >= e3.sqrMagnitude ? e2 : e3);
                                bestFwd = new Vector3(bestEdge.x, 0f, bestEdge.z);
                            }
                        }
                    }
                }
                float ringR = ring * FM_CELL;
                if (found && bestD2 <= ringR * ringR) break;
            }
            if (!found) return false;
            // Nudge the nearest-edge point toward the triangle centroid so a
            // recovered car materialises inside the carriageway, not on the
            // lip where one side drops onto the embankment.
            Vector3 toC = bestCentroid - bestPos; toC.y = 0f;
            float dC = toC.magnitude;
            if (dC > 0.05f)
            {
                float nudge = Mathf.Min(0.45f, dC * 0.25f);
                bestPos.x += toC.x / dC * nudge;
                bestPos.z += toC.z / dC * nudge;
            }
            if (bestFwd.sqrMagnitude < 0.01f) bestFwd = forward;
            bestFwd.Normalize();
            Vector3 pf = new Vector3(preferredForward.x, 0f, preferredForward.z);
            if (pf.sqrMagnitude > 0.01f && Vector3.Dot(bestFwd, pf) < 0f) bestFwd = -bestFwd;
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
