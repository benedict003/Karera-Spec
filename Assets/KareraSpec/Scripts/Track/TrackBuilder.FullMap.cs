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
        const float FM_LOD0_EXIT = 520f;
        const float FM_LOD1_ENTER = 900f;
        const float FM_LOD1_EXIT = 1040f;
        const float FM_LOD2_ENTER = 2800f;    // roads/towns/water/buildings out to 2.8 km
        const float FM_LOD2_EXIT = 3040f;
        // View-aware streaming ("only what the camera sees"): cells clearly
        // BEHIND the car's heading stream one LOD coarser than their distance
        // band. Sticky per-cell flag + two dots give hysteresis so a swinging
        // heading does not thrash cells between LODs. Own cell + near ring are
        // never biased: BuildFmCellMesh rebuilds colliders, and the surface
        // under the car must not cycle.
        const float FM_VIEW_BEHIND_DOT = -0.20f;  // > ~101 deg off forward = behind
        const float FM_VIEW_CLEAR_DOT = 0.42f;    // < ~65 deg off forward = clearly in front
        // Only cells already at LOD2 (beyond the LOD1 exit band) are biased:
        // LOD2 <-> LOD3 rebuilds are cheap (terrain + roads). Biasing LOD0/1
        // cells made every turn rebuild heavy near cells and stutter.
        const float FM_VIEW_MIN_DIST = FM_LOD1_EXIT + 10f;
        // LOD-change smoothing: a view-bias toggle must hold for a dwell time
        // before the cell flips (stops LOD2<->LOD3 thrash when the heading
        // swings), and after a heavy rebuild the next existing-cell rebuild
        // waits for a short recovery gap so hitches do not stack.
        const float FM_VIEW_DWELL = 1.5f;
        const float FM_CELL_REBUILD_MIN = 3.0f;
        const float FM_REBUILD_GAP = 0.30f;
        const double FM_HEAVY_BUILD_MS = 4.0;
        // Roadside grass is re-grown (own per-cell mesh) when the cell's
        // distance band changes: lush near the player, medium, thin far away.
        // Enter/keep distances give hysteresis so a cell is not rebuilt back
        // and forth at a band edge. One grass rebuild per FM_GRASS_GAP.
        // Near enter / mid clear sit around the 220 m grass fade (grass cards
        // lower from ~128 m and dissolve by dither to 220 m), so a tier swap
        // happens while the affected tufts are already faded out: no pop-in
        // or pop-out while driving.
        const float FM_GRASS_NEAR_ENTER = 200f;
        const float FM_GRASS_NEAR_KEEP = 170f;
        const float FM_GRASS_MID_CLEAR = 240f;
        const float FM_GRASS_MID_ENTER = 240f;
        const float FM_GRASS_MID_KEEP = 320f;
        const float FM_GRASS_GAP = 0.35f;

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
            // Cached road-distance field (FmBuildGrassDist, 2.5 m grid, 261x261
            // bytes at 0.5 m steps, 255 = >=127.5 m or no road), built lazily
            // the first time the cell reaches LOD0. Shared by both grass layers
            // and the chunk shares (FmGrassDistM).
            public byte[] grassDist;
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
            // Barrier piece base line (outward-offset road-edge points at the
            // piece's two stations, raw edge Y). Adjacent pieces share the
            // station point exactly, so the barrier run is one continuous,
            // slope-following line with no steps or gaps at the joints.
            public float railP0x, railP0y, railP0z;
            public float railP1x, railP1y, railP1z;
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
            public bool viewBias;   // sticky "behind the camera" LOD downgrade
            public float viewBiasSince; // unscaled time the pending bias flip started
            public float lodChangedAt;  // unscaled time of the last rebuild
            public bool collidersPending; // LOD0 colliders wait for their own frame
            public GameObject go;
            public Mesh mesh;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public GameObject terrainColGo, roadColGo, bldColGo, railColGo, shoulderColGo;
            public Mesh terrainColMesh, roadColMesh, bldColMesh, railColMesh, shoulderColMesh;
            public GameObject objGo;   // roadside objects mesh (separate GO; castShadow at LOD0)
            public Mesh objMesh;
            public GameObject waterGo; // separate transparent river/lake surface (Karera/Water)
            public Mesh waterMesh;
            public MeshRenderer waterRenderer;
            public GameObject texGo;    // textured dressing batch (houses/trees/grass cutout)
            public Mesh texMesh;
            public GameObject groundGo; // world-space textured ground cover (Karera/Ground)
            public Mesh groundMesh;
            public GameObject[] grassChunkGos;   // chunked LOD0 roadside grass (4x4 sub-cell meshes, time-sliced)
            public Mesh[] grassChunkMeshes;
            public int grassTier = -1;  // 0 thin, 1 medium, 2 lush
            public float grassDensity = -1f; // belt density saved for grass rebuilds (<0 = none)
            public float grassTerrainBelt;
            public float grassFieldWidth; // roadside grass field depth (m) saved for grass rebuilds
            public float grassBuiltAt;
            public int grassCount;
        }

        FmTile[] _fmTiles;
        FmSkinTile[] _fmRoadSkin;
        FmCellData[] _fmCellData;
        FmCell[] _fmCells;
        Material _fmWorldMat;
        Material _fmWaterMat;
        Mesh _fmMarkerMesh;
        Mesh _fmFarTerrainMesh;   // always-on distant collar (fills the streamed-ring horizon)
        GameObject _fmFarTerrainGo;
        bool _fmReady;
        Vector3 _fmViewFwd;       // XZ-normalized camera/car heading for view-aware streaming
        bool _fmHasViewFwd;       // false = distance-only behaviour (audits/tools)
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
        float _fmNextRebuildAt; // recovery gap after a heavy existing-cell rebuild
        float _fmNextGrassAt;   // recovery gap between roadside grass tier rebuilds
        readonly List<int> _fmColliderQueue = new List<int>(); // LOD0 cells waiting for physics collider cook (1 per frame)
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
        public int FullMapPendingCells => _fmBuildQueue.Count;

        // Queued cells inside the LOD1 ring (near cells the loading screen
        // waits for before it hides).
        public int FullMapNearPendingCells
        {
            get
            {
                if (_fmCellData == null || (_fmBuildQueue.Count == 0 && _fmColliderQueue.Count == 0 && _fmGrassJobs.Count == 0)) return 0;
                int n = 0;
                for (int i = 0; i < _fmBuildQueue.Count; i++)
                {
                    var d = _fmCellData[_fmBuildQueue[i]];
                    if (d == null) continue;
                    if (FmRectDistance(_fmLastFocus, d.x0, d.z0, d.x1, d.z1) < FM_LOD1_ENTER) n++;
                }
                for (int i = 0; i < _fmColliderQueue.Count; i++)
                {
                    int id = _fmColliderQueue[i];
                    if (id < 0 || id >= _fmCellData.Length) continue;
                    var cd = _fmCellData[id];
                    if (cd == null) continue;
                    if (FmRectDistance(_fmLastFocus, cd.x0, cd.z0, cd.x1, cd.z1) < FM_LOD1_ENTER) n++;
                }
                for (int i = 0; i < _fmGrassJobs.Count; i++)
                {
                    var gd = _fmGrassJobs[i].d;
                    if (gd == null) continue;
                    if (FmRectDistance(_fmLastFocus, gd.x0, gd.z0, gd.x1, gd.z1) < FM_LOD1_ENTER) n++;
                }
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

            // Separate transparent river/lake material (Karera/Water is in
            // GraphicsSettings always-included shaders so Shader.Find works
            // in player builds). One shared material, one draw per water cell.
            var waterShader = Shader.Find("Karera/Water");
            if (waterShader != null)
            {
                _fmWaterMat = new Material(waterShader) { name = "FullMapWater" };
                _fmWaterMat.SetColor("_ShallowColor", new Color(0.085f, 0.230f, 0.205f, 1f));
                _fmWaterMat.SetColor("_DeepColor", new Color(0.018f, 0.070f, 0.100f, 1f));
                _fmWaterMat.SetColor("_FoamColor", new Color(0.82f, 0.90f, 0.93f, 1f));
                _fmWaterMat.SetFloat("_DepthRange", 1.8f);
                _fmWaterMat.SetFloat("_ShallowAlpha", 0.36f);
                _fmWaterMat.SetFloat("_DeepAlpha", 0.90f);
                _fmWaterMat.SetFloat("_RippleScale", 0.65f);
                _fmWaterMat.SetFloat("_GlintPower", 140f);
                _fmWaterMat.SetFloat("_GlintStrength", 1.0f);
                _fmWaterMat.SetFloat("_FoamWidth", 0.40f);
                _fmWaterMat.SetFloat("_Reflection", 0.90f);
                _mats.Add(_fmWaterMat);
            }
            else UnityEngine.Debug.LogWarning("TrackBuilder: Karera/Water shader missing - rivers will not render");

            LoadFullMapData();
            InitFullMapNature();
            InitFullMapDressing();
            _fmReady = true;
            var spawn = Profile.FrameAt(0f).Position;
            _fmLastFocus = spawn;
            _fmHasFocus = true;
            _fmNextRefresh = 0f;
            _fmNextRebuildAt = 0f;
            ActiveFullMap = this;
            FullMapSnap(spawn);
            BuildFullMapStartFinish();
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
            ReleaseFmWaterField();
            if (ActiveFullMap == this) ActiveFullMap = null;
            if (_fmMarkerMesh != null) { DestroyFmObj(_fmMarkerMesh, false); _fmMarkerMesh = null; }
            if (_fmFarTerrainGo != null) { DestroyFmObj(_fmFarTerrainGo, false); _fmFarTerrainGo = null; }
            if (_fmFarTerrainMesh != null) { DestroyFmObj(_fmFarTerrainMesh, false); _fmFarTerrainMesh = null; }
            _fmWorldMat = null;
            _fmWaterMat = null;
            _fmBuildQueue.Clear();
            _fmBuildQueueDist.Clear();
            _fmColliderQueue.Clear();
            _fmNextGrassAt = 0f;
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
                        // Map editor height edits (StreamingAssets/fullmap_edits.json)
                        // are added to the DEM before terrain stats, hill shaping,
                        // road conform and anchors so everything follows the edit.
                        ApplyFmEditorHeights();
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
                    LoadFmAsphaltRoads();
                    // Parse terrain + layers + buildings per tile (sequential
                    // stream read), then smooth and unify junction heights in
                    // parallel (pure per-tile work, one tile per task). Bucket
                    // in tile order afterwards so boundary chains and ids stay
                    // deterministic. Cuts the ~6 s junction/smooth phase to
                    // about one tile's worth of time on a multi-core CPU.
                    var rawRoads = new FmMesh[24];
                    var rawWater = new FmMesh[24];
                    var rawParks = new FmMesh[24];
                    var rawTrails = new FmMesh[24];
                    var rawBlds = new FmBuilding[24][];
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
                            rawRoads[ti] = ReadFmMesh(br);
                            rawWater[ti] = ReadFmMesh(br);
                            rawParks[ti] = ReadFmMesh(br);
                            rawTrails[ti] = ReadFmMesh(br);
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
                            rawBlds[ti] = blds;
                        }
                    }
                    {
                        var jAdj = new int[24];
                        var jMs = new long[24];
                        System.Threading.Tasks.Parallel.For(0, 24, (ti) =>
                        {
                            var roads = rawRoads[ti];
                            SmoothFmRoadMesh(roads, _fmTiles[ti], _fmRoadSkin != null ? _fmRoadSkin[ti] : null);
                            var jsw = System.Diagnostics.Stopwatch.StartNew();
                            int adj = UnifyFmJunctionHeights(roads);
                            adj += UnifyFmJunctionHeights(roads); // 2nd/3rd passes converge taper-zone residuals
                            adj += UnifyFmJunctionHeights(roads);
                            jAdj[ti] = adj; jMs[ti] = jsw.ElapsedMilliseconds;
                        });
                        // Water boundary edges are needed by the river surface
                        // builder (soft shoreline blend); collect them while the
                        // indexed raw water meshes are still available.
                        CollectFmWaterBoundary(rawWater);
                        for (int ti = 0; ti < 24; ti++)
                        {
                            junctionVertsAccum += jAdj[ti];
                            junctionMsAccum += jMs[ti];
                            BucketFmTile(_fmTiles[ti], rawRoads[ti], rawWater[ti], rawParks[ti], rawTrails[ti], rawBlds[ti]);
                            rawRoads[ti] = null; rawWater[ti] = null; rawParks[ti] = null; rawTrails[ti] = null; rawBlds[ti] = null;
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
                    // Editor road width / length edits change roadTop before
                    // the far LODs, terrain bench conform and anchors are derived.
                    ApplyFmEditorBakedRoads();
                    BuildFmRoadLods();
                    ConformFullMapCellsToRoads();
                    MatchFmCellBorderHeights();
                    BuildFmRoadAnchors();
                    LoadFullMapBuildingTags();
                    BuildFmWaterField();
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
            // Independent per-cell decimation; the shared id/reps tables are
            // read-only here, so the cells can run in parallel.
            System.Threading.Tasks.Parallel.For(0, _fmCellData.Length, (ci) =>
            {
                var d = _fmCellData[ci];
                if (d == null) return;
                DecimateFmSoup(d.roadTop, l1 ? d.roadL1 : d.roadL2, idByKey, reps, grid);
                DecimateFmSoup(d.roadSkirt, l1 ? d.skirtL1 : d.skirtL2, idByKey, reps, grid);
            });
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
            // Each cell conforms independently (its own sample/bucket sets,
            // reads neighbour roadTop and the tile heights read-only), so the
            // ~3.4 s single-threaded loop runs one cell per task in parallel.
            var cellSamplesPer = new long[_fmCellData.Length];
            void ConformCell(int idc)
            {
                var d = _fmCellData[idc];
                if (d == null) return;
                int cz = idc / FM_COLS, ci = idc % FM_COLS;
                long totalSamples = 0;
                var samples = new List<Vector3>();
                var buckets = new Dictionary<long, List<int>>();
                var thinSeen = new HashSet<long>();
                void AddSample(float x, float y, float z)
                {
                    // 4 m thinning buckets (was 10 m): the denser curved road mesh
                    // has road samples spaced ~2-8 m; 4 m buckets keep both arms'
                    // samples where two roads cross/run close (overpasses, steep
                    // switchbacks) so bench-conform doesn't drop one arm and
                    // excavate the terrain under the other (ROADGAP >5 m spikes).
                    long tk = ((long)(Mathf.FloorToInt(x / 4f) + 40000) << 32) | (uint)(Mathf.FloorToInt(z / 4f) + 40000);
                    if (!thinSeen.Add(tk)) return;
                    int idx = samples.Count;
                    samples.Add(new Vector3(x, y, z));
                    long bk = ((long)(Mathf.FloorToInt(x / 20f) + 20000) << 32) | (uint)(Mathf.FloorToInt(z / 20f) + 20000);
                    if (!buckets.TryGetValue(bk, out var l)) { l = new List<int>(); buckets[bk] = l; }
                    l.Add(idx);
                }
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
                            float lowY = float.MaxValue; // lowest road sample within the corridor radius (junction arms)
                            float lowD2 = 12f * 12f;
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
                                        if (dd <= lowD2 && s.y < lowY) lowY = s.y;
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
                                // Do not bench a node UP to a higher arm while a lower
                                // road runs within 12 m: that lifted a terrain ridge
                                // across the lower carriageway at junctions.
                                if (lowY < bestY - 0.2f) bestY = lowY;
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
                cellSamplesPer[idc] = totalSamples;
            }
            System.Threading.Tasks.Parallel.For(0, _fmCellData.Length, ConformCell);
            long totalSamplesSum = 0;
            for (int i = 0; i < cellSamplesPer.Length; i++) totalSamplesSum += cellSamplesPer[i];
            long totalSamples = totalSamplesSum;
            sw.Stop();
            UnityEngine.Debug.Log($"TrackBuilder: fullmap terrain bench-conform done in {sw.ElapsedMilliseconds} ms ({totalSamples} thinned road samples)");
        }

        // ------------------------------------------------------------------
        // Neighbouring terrain cells at different LODs must share the exact
        // same border polyline. Each cell's edge vertices were sampled from
        // the DEM at its own grid spacing (24/16/12/8), so a 12-grid cell next
        // to an 8-grid cell disagreed along the shared edge by up to ~14 m on
        // mountains - a vertical crack that read as a cut cliff. Canonical
        // border curve per cell edge = the LOD0 (bench-conformed) border
        // heights at 8 divisions per edge (the coarsest LOD grid); every LOD
        // grid writes that same polyline on its border vertices.
        // ------------------------------------------------------------------
        static readonly int[] FmLodGridN = { 24, 16, 12, 8 };

        float[] FmBorderPoly(FmCellData d, int edge)
        {
            if (d == null || d.lod0H == null) return null;
            var h0 = d.lod0H;
            var a = new float[FmCellBorderSegs + 1];
            for (int k = 0; k <= FmCellBorderSegs; k++)
            {
                int idx = k * 3; // 8 divisions = every 3rd node of the 24 grid
                switch (edge)
                {
                    case 0: a[k] = h0[idx]; break;                 // iz=0 row (z0)
                    case 1: a[k] = h0[24 * 25 + idx]; break;       // iz=24 row (z1)
                    case 2: a[k] = h0[idx * 25]; break;            // ix=0 col (x0)
                    default: a[k] = h0[idx * 25 + 24]; break;      // ix=24 col (x1)
                }
            }
            return a;
        }

        // edge: 0 = iz=0 row, 1 = iz=n row, 2 = ix=0 col, 3 = ix=n col
        void FmApplyBorderPoly(FmCellData d, int edge, float[] b)
        {
            if (d == null || b == null) return;
            for (int li = 0; li < 4; li++)
            {
                int n = FmLodGridN[li];
                var arr = li == 0 ? d.lod0H : li == 1 ? d.lod1H : li == 2 ? d.lod2H : d.lod3H;
                if (arr == null) continue;
                int side = n + 1;
                for (int k = 0; k <= n; k++)
                {
                    float f = (float)k / n * FmCellBorderSegs;
                    int i = Mathf.Min((int)f, FmCellBorderSegs - 1);
                    float val = b[i] + (b[i + 1] - b[i]) * (f - i);
                    switch (edge)
                    {
                        case 0: arr[k] = val; break;
                        case 1: arr[n * side + k] = val; break;
                        case 2: arr[k * side] = val; break;
                        default: arr[k * side + n] = val; break;
                    }
                }
            }
        }

        void MatchFmCellBorderHeights()
        {
            if (_fmCellData == null) return;
            for (int cz = 0; cz < FM_ROWS; cz++)
            for (int ci = 0; ci < FM_COLS; ci++)
            {
                int id = cz * FM_COLS + ci;
                var d = _fmCellData[id];
                if (d == null || d.lod0H == null) continue;
                // Owner of its right (x1) and z1 edges; edge neighbours get the
                // same polyline on their matching left / z0 edge.
                var eE = FmBorderPoly(d, 3);
                FmApplyBorderPoly(d, 3, eE);
                if (ci + 1 < FM_COLS) FmApplyBorderPoly(_fmCellData[id + 1], 2, eE);
                var eN = FmBorderPoly(d, 1);
                FmApplyBorderPoly(d, 1, eN);
                if (cz + 1 < FM_ROWS) FmApplyBorderPoly(_fmCellData[id + FM_COLS], 0, eN);
                if (ci == 0) FmApplyBorderPoly(d, 2, FmBorderPoly(d, 2));
                if (cz == 0) FmApplyBorderPoly(d, 0, FmBorderPoly(d, 0));
            }
        }

        // One edited cell changed: rewrite its four borders from its lod0H and
        // push the shared polylines onto the four neighbours too.
        void MatchFmCellBorderAt(int ci, int cz)
        {
            if (_fmCellData == null || ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) return;
            int id = cz * FM_COLS + ci;
            var d = _fmCellData[id];
            if (d == null || d.lod0H == null) return;
            FmApplyBorderPoly(d, 0, FmBorderPoly(d, 0));
            FmApplyBorderPoly(d, 1, FmBorderPoly(d, 1));
            FmApplyBorderPoly(d, 2, FmBorderPoly(d, 2));
            FmApplyBorderPoly(d, 3, FmBorderPoly(d, 3));
            if (ci > 0) FmApplyBorderPoly(_fmCellData[id - 1], 3, FmBorderPoly(d, 2));
            if (ci + 1 < FM_COLS) FmApplyBorderPoly(_fmCellData[id + 1], 2, FmBorderPoly(d, 3));
            if (cz > 0) FmApplyBorderPoly(_fmCellData[id - FM_COLS], 1, FmBorderPoly(d, 0));
            if (cz + 1 < FM_ROWS) FmApplyBorderPoly(_fmCellData[id + FM_COLS], 0, FmBorderPoly(d, 1));
        }

        const int FmCellBorderSegs = 8;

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
                                float idy = Mathf.Abs(iy1 - iy2);
                                if (idy < 0.15f) continue;
                                if (idy > 3.0f) continue; // overpass/underpass, not an at-grade junction
                                sX.Add(p1x + d1x * tt2); sZ.Add(p1z + d1z * tt2);
                                sY.Add((iy1 + iy2) * 0.5f); sT1.Add(t1); sT2.Add(t2);
                            }
                            continue;
                        }
                    }
                    if (!hit) continue;
                    float dyc = Mathf.Abs(y1 - y2);
                    if (dyc < 0.15f) continue;
                    if (dyc > 3.0f) continue; // overpass/underpass, not an at-grade junction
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

            const float R = 34f, R0 = 20f;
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
                    // Only vertices that actually lie on one of the crossing
                    // arms participate; a bridge or parallel road passing
                    // nearby keeps its own height.
                    int best = -1; float bestScore = float.MaxValue;
                    for (int k = 0; k < armTris.Count; k++)
                    {
                        Bary(armTris[k], vx, vz, out _, out _, out _, out float py);
                        float ex = vx - armCx[k], ez = vz - armCz[k];
                        float score = Mathf.Abs(vy - py) + 0.02f * Mathf.Sqrt(ex * ex + ez * ez);
                        if (score < bestScore) { bestScore = score; best = k; }
                    }
                    if (best < 0) continue;
                    Bary(armTris[best], vx, vz, out _, out _, out _, out float armPlaneY);
                    if (Mathf.Abs(vy - armPlaneY) > 1.0f) continue;
                    // Flatten toward H instead of applying the arm's centre
                    // offset: at full weight every arm's vertices land exactly
                    // on H, so overlapping ribbons are coplanar regardless of
                    // their different grades. (The old centre-offset only
                    // matched heights at the site centre and left the arms'
                    // grade difference as a lip across the junction.)
                    float off = (H - vy) * wgt;
                    if (Mathf.Abs(off) < 0.005f) continue;
                    m.verts[vi * 3 + 1] += off;
                    adjusted++;
                }
            }
            // Residual audit: how far apart the two arm planes still are at
            // the crossing samples after this pass. ge033 is the count the car
            // would feel as a hard lip (0.33 m = chassis box bottom).
            int resN = 0, resGe = 0, coreN = 0, coreGe = 0;
            float resMax = 0f, coreMax = 0f;
            for (int s = 0; s < sX.Count; s++)
            {
                Bary(sT1[s], sX[s], sZ[s], out _, out _, out _, out float ry1);
                Bary(sT2[s], sX[s], sZ[s], out _, out _, out _, out float ry2);
                float rdy = Mathf.Abs(ry1 - ry2);
                resN++;
                if (rdy > resMax) resMax = rdy;
                if (rdy >= 0.33f) resGe++;
                float bd2 = float.MaxValue;
                for (int ci3 = 0; ci3 < cX.Count; ci3++)
                {
                    float ddx = sX[s] - cX[ci3], ddz = sZ[s] - cZ[ci3];
                    float d2 = ddx * ddx + ddz * ddz;
                    if (d2 < bd2) bd2 = d2;
                }
                if (bd2 <= R0 * R0)
                {
                    coreN++;
                    if (rdy > coreMax) coreMax = rdy;
                    if (rdy >= 0.33f) coreGe++;
                }
            }
            UnityEngine.Debug.Log($"TrackBuilder: junction residual samples={resN} ge033={resGe} max={resMax:0.###} | core samples={coreN} ge033={coreGe} max={coreMax:0.###} m adjusted={adjusted}");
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
            // Outward direction = true edge perpendicular pointing away from
            // the triangle interior (the centroid direction skewed the
            // shoulder/skirt strips on long or curved road triangles).
            float ex = bx - ax, ez = bz - az;
            float el = Mathf.Sqrt(ex * ex + ez * ez);
            if (el < 1e-4f) return;
            float ox = -ez / el, oz = ex / el;
            if (ox * (info.cx - mx) + oz * (info.cz - mz) > 0f) { ox = -ox; oz = -oz; }
            float ta = FmHeightAt(ax, az), tb = FmHeightAt(bx, bz);
            // Keep the road's own edge height. The runtime lift (FmRoadLiftY on
            // road, skin, shoulder apron and skirt tops) adds the same terrain
            // reference to all of them, so the grey roadside stays exactly at
            // road height. Lifting the stored edge to the raw DEM here put the
            // shoulder/skirt above the road on hill cuts.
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
            float shoulderW = 3.6f * FullMapMapStyle.VisualWidthScale;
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
            FullMapTick(focus, null);
        }

        /// <summary>
        /// Stream + LOD tick. Pass the camera/car heading in <paramref name="viewForward"/>
        /// to enable view-aware streaming (cells behind the heading drop one LOD);
        /// omit it for distance-only behaviour (audits, tools).
        /// </summary>
        public void FullMapTick(Vector3 focus, Vector3? viewForward)
        {
            if (!_fmReady || _fmCells == null) return;
            if (viewForward.HasValue)
            {
                Vector3 f = viewForward.Value;
                f.y = 0f;
                _fmHasViewFwd = f.sqrMagnitude > 0.0001f;
                if (_fmHasViewFwd) _fmViewFwd = f.normalized;
            }
            else
            {
                _fmHasViewFwd = false;
            }
            float moveSq = _fmHasFocus ? (focus - _fmLastFocus).sqrMagnitude : float.MaxValue;
            float now = Time.unscaledTime;
            if (_fmHasFocus && moveSq < 225f && now < _fmNextRefresh && _fmBuildQueue.Count == 0 && _fmColliderQueue.Count == 0) return;
            _fmLastFocus = focus;
            _fmHasFocus = true;
            if (moveSq >= 225f || now >= _fmNextRefresh)
            {
                _fmNextRefresh = now + 0.2f;
                RefreshFullMapDesired(focus);
            }
            ProcessFullMapQueue(3, 2.0f);
            ProcessFmColliderQueue();
            UpdateFmGrassTiers();
            UpdateFmGrassJobs();
        }

        // One physics collider cook per frame. A LOD1->LOD0 rebuild no longer
        // cooks terrain, road, shoulder, building and railing MeshColliders in
        // the same frame as the visual mesh - the peak frame cost is split.
        void ProcessFmColliderQueue()
        {
            while (_fmColliderQueue.Count > 0)
            {
                int id = _fmColliderQueue[0];
                _fmColliderQueue.RemoveAt(0);
                if (id < 0 || id >= _fmCells.Length) continue;
                var cell = _fmCells[id];
                if (cell == null || cell.lod != 0 || !cell.collidersPending) continue;
                CreateFmCellColliders(cell);
                return;
            }
        }

        // Immediately build cells near a teleport/respawn position (colliders included).
        public void FullMapSnap(Vector3 focus)
        {
            if (!_fmReady || _fmCells == null) return;
            _fmLastFocus = focus;
            _fmHasFocus = true;
            _fmNextRefresh = 0f;
            RefreshFullMapDesired(focus);
            // Build only the cell the car is in synchronously so it never
            // spawns on a missing road/terrain collider. Building the whole
            // 1400 m preload ring here took 1-8 s per spawn/teleport; the rest
            // stays queued (nearest first) and streams in over the next frames
            // through the frame-budgeted queue in FullMapTick.
            while (_fmBuildQueue.Count > 0)
            {
                int bestK = 0; float bestD = float.MaxValue;
                for (int i = 0; i < _fmBuildQueue.Count; i++)
                    if (_fmBuildQueueDist[i] < bestD) { bestD = _fmBuildQueueDist[i]; bestK = i; }
                if (bestD > 1.5f) break;
                int id = _fmBuildQueue[bestK];
                _fmBuildQueue.RemoveAt(bestK); _fmBuildQueueDist.RemoveAt(bestK);
                ApplyFmCellBuild(id, true);
            }
            Physics.SyncTransforms();
        }

        void RefreshFullMapDesired(Vector3 focus)
        {
            float now = Time.unscaledTime;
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
                    // View-aware downgrade BEFORE queueing: behind the heading,
                    // one LOD coarser than the distance band (own cell + near
                    // ring exempt — BuildFmCellMesh rebuilds their colliders).
                    if (_fmHasViewFwd && dist >= FM_VIEW_MIN_DIST && target < 3)
                    {
                        float ccx = 0.5f * (d.x0 + d.x1), ccz = 0.5f * (d.z0 + d.z1);
                        float vdx = ccx - focus.x, vdz = ccz - focus.z;
                        float vlen = Mathf.Sqrt(vdx * vdx + vdz * vdz);
                        if (vlen > 1f)
                        {
                            float vdot = (vdx * _fmViewFwd.x + vdz * _fmViewFwd.z) / vlen;
                            bool behind = cell != null ? cell.viewBias : (vdot < FM_VIEW_BEHIND_DOT);
                            if (cell != null)
                            {
                                // Time hysteresis: a new bias state must hold
                                // for FM_VIEW_DWELL before the cell flips, so a
                                // swinging heading cannot thrash LOD2<->LOD3.
                                bool want = cell.viewBias
                                    ? vdot < FM_VIEW_CLEAR_DOT
                                    : vdot < FM_VIEW_BEHIND_DOT;
                                if (want != cell.viewBias)
                                {
                                    if (cell.viewBiasSince <= 0f) cell.viewBiasSince = now;
                                    else if (now - cell.viewBiasSince >= FM_VIEW_DWELL)
                                    {
                                        cell.viewBias = want;
                                        cell.viewBiasSince = 0f;
                                    }
                                }
                                else cell.viewBiasSince = 0f;
                                behind = cell.viewBias;
                            }
                            if (behind) target++;
                        }
                    }
                    if (cell == null || target != cell.lod)
                    {
                        if (cell != null)
                        {
                            // Per-cell rebuild hysteresis: never re-target a
                            // cell within FM_CELL_REBUILD_MIN of its last rebuild
                            // (stops threshold-edge jitter).
                            if (now - cell.lodChangedAt < FM_CELL_REBUILD_MIN) continue;
                            cell.pendingLod = target;
                        }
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
            double lastMs = 0.0;
            bool didRebuild = false;
            bool gateClosed = Time.unscaledTime < _fmNextRebuildAt;
            int idx = 0;
            // Always build at least one cell, then only continue while the
            // cost of the previous cell still fits in the per-frame budget.
            // At most ONE existing-cell LOD rebuild runs per frame, and none
            // while the post-rebuild recovery gap is active; new cells (initial
            // spawn / fast travel) still stream in behind the budget.
            while (idx < _fmBuildQueue.Count && done < maxCells
                   && sw.Elapsed.TotalMilliseconds + lastMs <= maxMs)
            {
                int id = _fmBuildQueue[idx];
                var cell = _fmCells[id];
                bool isRebuild = cell != null && cell.lod >= 0;
                if (isRebuild && (didRebuild || gateClosed))
                {
                    idx++;
                    continue;
                }
                _fmBuildQueue.RemoveAt(idx);
                _fmBuildQueueDist.RemoveAt(idx);
                double t0 = sw.Elapsed.TotalMilliseconds;
                ApplyFmCellBuild(id, false);
                lastMs = sw.Elapsed.TotalMilliseconds - t0;
                done++;
                if (isRebuild) didRebuild = true;
                if (lastMs >= FM_HEAVY_BUILD_MS)
                    _fmNextRebuildAt = Time.unscaledTime + FM_REBUILD_GAP;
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
            bool perfWasNew = cell == null || cell.lod < 0;
            double perfT0 = KareraPerf.Enabled ? KareraPerf.Now() : 0.0;
            _fmPerfPhases = null;
            _fmPerfDress = null;
            BuildFmCellMesh(d, cell, target, immediate);
            if (KareraPerf.Enabled)
                KareraPerf.Add($"build {d.ci},{d.cz} ->L{target} {(perfWasNew ? "new" : "re")} ms={KareraPerf.Now() - perfT0:0.0} {_fmPerfPhases}");
            var built = _fmCells[id];
            if (built != null) built.lodChangedAt = Time.unscaledTime;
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
            if (cell.shoulderColGo != null) DestroyFmObj(cell.shoulderColGo, immediate);
            if (cell.terrainColMesh != null) DestroyFmObj(cell.terrainColMesh, immediate);
            if (cell.roadColMesh != null) DestroyFmObj(cell.roadColMesh, immediate);
            if (cell.bldColMesh != null) DestroyFmObj(cell.bldColMesh, immediate);
            if (cell.railColMesh != null) DestroyFmObj(cell.railColMesh, immediate);
            if (cell.shoulderColMesh != null) DestroyFmObj(cell.shoulderColMesh, immediate);
            if (cell.objGo != null) DestroyFmObj(cell.objGo, immediate);
            if (cell.objMesh != null) DestroyFmObj(cell.objMesh, immediate);
            if (cell.waterGo != null) DestroyFmObj(cell.waterGo, immediate);
            if (cell.waterMesh != null) DestroyFmObj(cell.waterMesh, immediate);
            if (cell.texGo != null) DestroyFmObj(cell.texGo, immediate);
            if (cell.texMesh != null) DestroyFmObj(cell.texMesh, immediate);
            if (cell.groundGo != null) DestroyFmObj(cell.groundGo, immediate);
            if (cell.groundMesh != null) DestroyFmObj(cell.groundMesh, immediate);
            DestroyFmGrassChunks(cell, immediate);
            CancelFmGrassJobs(cell);
            cell.grassTier = -1; cell.grassDensity = -1f; cell.grassCount = 0; cell.grassBuiltAt = 0f; cell.grassFieldWidth = 0f;
            _fmBakedRecords.Remove(cell.id);
            cell.go = null; cell.mesh = null; cell.filter = null; cell.renderer = null;
            cell.texGo = null; cell.texMesh = null;
            cell.groundGo = null; cell.groundMesh = null;
            cell.terrainColGo = null; cell.roadColGo = null; cell.bldColGo = null; cell.railColGo = null; cell.shoulderColGo = null;
            cell.terrainColMesh = null; cell.roadColMesh = null; cell.bldColMesh = null; cell.railColMesh = null; cell.shoulderColMesh = null;
            cell.objGo = null; cell.objMesh = null;
            cell.waterGo = null; cell.waterMesh = null; cell.waterRenderer = null;
            cell.collidersPending = false;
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
            // Scenic Vista pass palette (linear values; Karera/Lite outputs
            // linear -> ACES tonemap -> sRGB). Natural greens with a warm/cool
            // split: sunlit meadows lean olive-gold, forest and high ridges
            // lean deep cool green, fields and rock carry the hue variety.
            Color lowA = new Color(0.048f, 0.112f, 0.036f);   // deep grass hollow
            Color lowB = new Color(0.112f, 0.190f, 0.058f);   // sunlit olive meadow
            Color col = Color.Lerp(lowA, lowB, Mathf.SmoothStep(0.18f, 0.82f, lowN));
            // Sun-warmed meadow drifts: broad olive-gold passages on open
            // low/mid slopes break up the green (a warm counterpoint to the
            // cool cloud-dapple shade applied below).
            float meadowN = FmNoise(x * 0.0019f - 7.3f, z * 0.0019f + 3.9f);
            float meadow = Mathf.SmoothStep(0.56f, 0.84f, meadowN) * Mathf.Lerp(1f, 0.35f, elevT);
            col = Color.Lerp(col, new Color(0.150f, 0.176f, 0.060f), meadow * 0.42f);

            // Lowland farmland / rice-field patchwork: large colour parcels
            // readable on the 30 m DEM grid at zero geometry cost.
            float lowland = 1f - Mathf.SmoothStep(170f, 330f, h);
            float flat = Mathf.SmoothStep(0.80f, 0.96f, nrm.y);
            float patch = Mathf.SmoothStep(0.46f, 0.64f, fieldN) * lowland * flat;
            Color rice = new Color(0.068f, 0.158f, 0.052f);
            Color pasture = new Color(0.128f, 0.178f, 0.068f);
            Color dryField = new Color(0.198f, 0.170f, 0.066f);
            Color fieldCol = Color.Lerp(rice, pasture, Mathf.SmoothStep(0.35f, 0.70f, fieldN2));
            fieldCol = Color.Lerp(fieldCol, dryField, Mathf.SmoothStep(0.64f, 0.92f, fieldN2) * 0.62f);
            col = Color.Lerp(col, fieldCol, patch * 0.72f);

            // Darker broadleaf forest-floor patches on the foothills and
            // slopes (forest belts read as volume on the widened hills).
            float slopeFace = 1f - nrm.y;
            float forest = Mathf.SmoothStep(0.48f, 0.70f, forestN)
                         * Mathf.Lerp(0.40f, 1f, Mathf.SmoothStep(0.03f, 0.30f, elevT));
            float hillBelt = Mathf.SmoothStep(170f, 360f, h) * (0.35f + 0.45f * slopeFace / 0.22f);
            forest = Mathf.Clamp01(forest + slopeFace * (0.35f + 0.55f * forestN) * 1.05f + hillBelt);
            col = Color.Lerp(col, new Color(0.013f, 0.044f, 0.022f), forest * 0.74f);

            // Highland pasture / forest tints above ~250 m: cooler deep greens
            // so far ridges separate from the warmer lowland fields.
            Color high = Color.Lerp(new Color(0.020f, 0.056f, 0.028f), new Color(0.044f, 0.092f, 0.046f), midN);
            col = Color.Lerp(col, high, Mathf.Clamp01(elevT * 1.15f));

            // Real OSM forest cover (the same open land-cover data Google Maps
            // draws forest green from): darken the terrain inside actual
            // forest polygons so far forests read as forest even where the
            // far 2D tree cards are sparse.
            // (Dec 23 2026) Soft weight + lower contrast: the hard polygon
            // darkening read as dark square patches on grassy hills at the
            // 27 m terrain grid. The forest look now comes mainly from the
            // ground shader's forest-floor texture layer (soft weight too).
            float osmForest = FullMapForests.WeightSoftAt(x, z);
            if (osmForest > 0f)
                col = Color.Lerp(col, new Color(0.028f, 0.066f, 0.032f), Mathf.Clamp01(0.10f + 0.42f * osmForest));

            // Real OSM farm fields (Tools/extract_fullmap_farmland.js): paint
            // each field its crop colour so the field parcels read on the
            // 30 m terrain grid at every LOD and on the far collar. Corn
            // fields are terrain colour only (3D corn plants are off since
            // Dec 2026). Paddy = flooded rice green, corn = deeper tilled
            // olive, farmland = plain field green. Corn includes the upland
            // and hillside fields (elev >= 150 m, slope <= 22 deg), so a
            // field parcel keeps its crop colour on hill and mountain slopes:
            // fieldMask damps the rock / cool-altitude overlay below. Corn is
            // the warm dry golden-olive of the row canopy texture, so far
            // LOD2+ corn fields (no textured overlay) match the near fields.
            float fieldMask = 0f;
            if (FullMapFarmland.PolyCount > 0)
            {
                int fk = FullMapFarmland.KindAt(x, z);
                if (fk >= 0)
                {
                    Color fc = fk == FullMapFarmland.CornKind ? new Color(0.185f, 0.145f, 0.060f)
                             : fk == FullMapFarmland.PaddyKind ? new Color(0.068f, 0.158f, 0.052f)
                             : new Color(0.090f, 0.132f, 0.050f);
                    col = Color.Lerp(col, fc, 0.66f);
                    fieldMask = 1f;
                }
            }

            // Exposed rock / cliff faces: per-tile hillRock boosts the steep
            // band (starts ~20 deg, full cliff above ~40 deg) with strata
            // banding so the steeper hills read as rugged verticals.
            float rockK = FmTileKnobBilinear(x, z, _fmTileRockArr);
            float steep = Mathf.SmoothStep(0.060f, 0.245f, slopeFace);
            float strata = 0.5f + 0.5f * Mathf.Sin((h * 0.11f + midN * 3.4f) * Mathf.PI);
            Color rockCol = Color.Lerp(new Color(0.145f, 0.134f, 0.118f), new Color(0.360f, 0.328f, 0.272f),
                Mathf.Clamp01(midN * 0.50f + strata * 0.38f + rockK * 0.12f));
            float rk = Mathf.Clamp01(steep * (0.50f + 0.55f * rockK) + Mathf.Max(0f, elevT - 0.50f) * (0.28f + 0.32f * rockK));
            rk *= Mathf.Lerp(1f, 0.28f, fieldMask);
            col = Color.Lerp(col, rockCol, rk);

            // Aerial cool shift with altitude: bake a mild blue lean into high
            // ground and cliffs. The fog does the rest per distance, so far
            // ridges step back in value and hue instead of reading flat.
            float cool = Mathf.Clamp01(elevT) * 0.45f * (1f - 0.65f * fieldMask) + rk * 0.25f;
            col = Color.Lerp(col, new Color(col.r * 0.88f, col.g * 0.97f, col.b * 1.12f), cool);

            // Gentle baked slope contrast (dark steep faces, open flat fields)
            // times broad cloud-dapple patches (about 1.1 km noise): large
            // light/shade passages give the hills painterly volume at zero
            // runtime cost.
            float dapple = FmNoise(x * 0.00085f + 5.3f, z * 0.00085f - 8.7f);
            float shade = 0.84f + 0.16f * midN + 0.05f * (microN - 0.5f) + 0.12f * (nrm.y - 0.72f) - 0.05f * rockK * steep;
            shade *= Mathf.Lerp(0.86f, 1.08f, Mathf.SmoothStep(0.15f, 0.85f, dapple));
            shade = Mathf.Clamp(shade, 0.55f, 1.16f);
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

        string _fmPerfPhases; // -perf: phase breakdown of the last cell build
        string _fmPerfDress;  // -perf: dressing sub-phase breakdown

        void BuildFmCellMesh(FmCellData d, FmCell cell, int lod, bool immediate = false)
        {
            // -perf phase timers (index 0..8, null when disabled: zero cost).
            double[] ph = KareraPerf.Enabled ? new double[9] : null;
            double pLast = 0.0;
            if (ph != null) pLast = KareraPerf.Now();
            void FmPhase(int k)
            {
                if (ph == null) return;
                double nowMs = KareraPerf.Now();
                ph[k] += nowMs - pLast;
                pLast = nowMs;
            }
            if (cell == null)
            {
                cell = new FmCell { id = d.id, ci = d.ci, cz = d.cz };
                _fmCells[d.id] = cell;
            }
            cell.collidersPending = false;
            // Destroy previous mesh/colliders on LOD change, keep the cell GO.
            if (cell.go != null) { DestroyFmObj(cell.go, false); cell.go = null; }
            if (cell.mesh != null) { DestroyFmObj(cell.mesh, false); cell.mesh = null; }
            cell.filter = null; cell.renderer = null;
            if (cell.terrainColGo != null) { DestroyFmObj(cell.terrainColGo, false); cell.terrainColGo = null; }
            if (cell.roadColGo != null) { DestroyFmObj(cell.roadColGo, false); cell.roadColGo = null; }
            if (cell.bldColGo != null) { DestroyFmObj(cell.bldColGo, false); cell.bldColGo = null; }
            if (cell.railColGo != null) { DestroyFmObj(cell.railColGo, false); cell.railColGo = null; }
            if (cell.shoulderColGo != null) { DestroyFmObj(cell.shoulderColGo, false); cell.shoulderColGo = null; }
            if (cell.terrainColMesh != null) { DestroyFmObj(cell.terrainColMesh, false); cell.terrainColMesh = null; }
            if (cell.roadColMesh != null) { DestroyFmObj(cell.roadColMesh, false); cell.roadColMesh = null; }
            if (cell.bldColMesh != null) { DestroyFmObj(cell.bldColMesh, false); cell.bldColMesh = null; }
            if (cell.railColMesh != null) { DestroyFmObj(cell.railColMesh, false); cell.railColMesh = null; }
            if (cell.shoulderColMesh != null) { DestroyFmObj(cell.shoulderColMesh, false); cell.shoulderColMesh = null; }
            if (cell.objGo != null) { DestroyFmObj(cell.objGo, false); cell.objGo = null; }
            if (cell.objMesh != null) { DestroyFmObj(cell.objMesh, false); cell.objMesh = null; }
            if (cell.waterGo != null) { DestroyFmObj(cell.waterGo, false); cell.waterGo = null; }
            if (cell.waterMesh != null) { DestroyFmObj(cell.waterMesh, false); cell.waterMesh = null; }
            cell.waterRenderer = null;
            if (cell.texGo != null) { DestroyFmObj(cell.texGo, false); cell.texGo = null; }
            if (cell.texMesh != null) { DestroyFmObj(cell.texMesh, false); cell.texMesh = null; }
            if (cell.groundGo != null) { DestroyFmObj(cell.groundGo, false); cell.groundGo = null; }
            if (cell.groundMesh != null) { DestroyFmObj(cell.groundMesh, false); cell.groundMesh = null; }
            DestroyFmGrassChunks(cell, false);
            CancelFmGrassJobs(cell);
            cell.grassTier = -1; cell.grassDensity = -1f; cell.grassCount = 0; cell.grassBuiltAt = 0f; cell.grassFieldWidth = 0f;

            if (lod <= 1) _fmBakedRecords[d.id] = new List<FmBakedPick>();
            else _fmBakedRecords.Remove(d.id);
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
            FmPhase(0); // terrain

            // ---- overlay layers ----
            var roadColV = new List<Vector3>();
            var roadColT = new List<int>();
            var shoulderColV = new List<Vector3>();
            var shoulderColT = new List<int>();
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
                // parks/trails over the lifted terrain used to paint green
                // park polygons on top of the road at near-level junctions.
                // Water is a separate transparent Karera/Water mesh (below).
                AddFmOverlay(d.parks, 2, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(d.trails, 3, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, d.roadTop);
                AddFmOverlay(skirtSrc, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(roadSrc, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, roadColV, roadColT, lod == 0, null);
                AddFmShoulders(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt);
                if (lod == 0) AddFmShoulderCollider(d, gh, n, spanX, spanZ, x0, z0, shoulderColV, shoulderColT);
                FmPhase(1); // overlays + shoulders
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, bldColV, bldColT, lod == 0, true, lod);
                FmPhase(2); // buildings (Lite prisms + colliders)
                AddFmRoadsideProps(d, gh, n, spanX, spanZ, x0, z0, objV, objN, objC, objT, bldColV, bldColT, lod);
                FmPhase(3); // props
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, lod);
                FmPhase(4); // vegetation
                AddFmDressing(cell, d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, bldColV, bldColT, lod);
                FmPhase(5); // dressing (FmTex batch)
            }
            else if (lod == 2)
            {
                // Mid-far landscape keeps roads, water, towns and sparse proxies
                // visible out to 2.8 km so nothing pops out inside the fog.
                // Skirts included: without them LOD2 roads floated as bare
                // ribbons above the coarse grid on hillsides.
                // Water is a separate transparent Karera/Water mesh (below).
                AddFmOverlay(d.skirtL2.Count > 0 ? d.skirtL2 : d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(d.roadL2.Count > 0 ? d.roadL2 : d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmBuildings(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, false, 2);
                FmPhase(1);
                AddFmRoadsideProps(d, gh, n, spanX, spanZ, x0, z0, objV, objN, objC, objT, null, null, 2);
                FmPhase(3);
                AddFmVegetation(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, 2);
                FmPhase(4);
                AddFmFarOaks(d, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt);
                FmPhase(5);
            }
            // LOD3 (> 2.8 km): terrain silhouette + low-poly road ribbon
            // (36 m-cluster variant) so far roads fade into the fog instead
            // of popping out at 2.8 km. No colliders/props at this range.
            else
            {
                AddFmOverlay(d.roadL2.Count > 0 ? d.roadL2 : d.roadTop, 0, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                AddFmOverlay(d.skirtL2.Count > 0 ? d.skirtL2 : d.roadSkirt, 4, gh, n, spanX, spanZ, x0, z0, gv, gn, gc, gt, null, null, false, null);
                FmPhase(1);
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
            // River/lake surface: separate transparent mesh with baked depth,
            // smoothed water level and flow direction (Karera/Water).
            if (lod <= 2) BuildFmWaterCellMesh(cell, d, gh, n, x0, z0, spanX, spanZ, lod);
            FmPhase(6); // visual mesh upload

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

            FmPhase(7); // roadside objects mesh
            // ---- physics colliders only for LOD0 (near, <400 m) ----
            // The collider meshes are made here; the MeshCollider cook runs in
            // CreateFmCellColliders, one cell per frame (or at once for an
            // immediate spawn), so a LOD change never cooks every collider in
            // the same frame as the visual mesh.
            if (lod == 0)
            {
                if (roadColV.Count > 0)
                {
                    var rcm = new Mesh { name = $"FmRoadCol_{d.ci}_{d.cz}" };
                    rcm.indexFormat = roadColV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    rcm.SetVertices(roadColV);
                    rcm.SetTriangles(roadColT, 0);
                    rcm.RecalculateBounds();
                    cell.roadColMesh = rcm;
                }
                if (shoulderColV.Count > 0)
                {
                    // Collision apron + ramp down to the terrain under the drawn
                    // road-edge shoulders: the car rolls off the asphalt onto
                    // dirt instead of dropping through the seam between the
                    // road collider and the coarse terrain grid.
                    var scm = new Mesh { name = $"FmShoulderCol_{d.ci}_{d.cz}" };
                    scm.indexFormat = shoulderColV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    scm.SetVertices(shoulderColV);
                    scm.SetTriangles(shoulderColT, 0);
                    scm.RecalculateBounds();
                    cell.shoulderColMesh = scm;
                }
                if (bldColV.Count > 0)
                {
                    var bcm = new Mesh { name = $"FmBldCol_{d.ci}_{d.cz}" };
                    bcm.indexFormat = bldColV.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    bcm.SetVertices(bldColV);
                    bcm.SetTriangles(bldColT, 0);
                    bcm.RecalculateBounds();
                    cell.bldColMesh = bcm;
                }
                cell.collidersPending = true;
                if (immediate) CreateFmCellColliders(cell);
                else if (!_fmColliderQueue.Contains(d.id)) _fmColliderQueue.Add(d.id);
            }
            // Editor-placed objects / roads / texture patches for this cell
            // (parented to the cell GO; LOD0/LOD1 only).
            FmSpawnEditorCell(cell, d, lod);
            FmPhase(8); // collider meshes + editor objects
            if (ph != null)
                _fmPerfPhases = $"v={gv.Count} tris={gt.Count / 3} terr={ph[0]:0.0} ov={ph[1]:0.0} bld={ph[2]:0.0} prop={ph[3]:0.0} veg={ph[4]:0.0} dress={ph[5]:0.0} up={ph[6]:0.0} obj={ph[7]:0.0} colm={ph[8]:0.0}" + (_fmPerfDress != null ? " dress{" + _fmPerfDress + "}" : "");
        }

        void CreateFmCellColliders(FmCell cell)
        {
            if (cell == null || !cell.collidersPending) return;
            cell.collidersPending = false;
            double perfT0 = KareraPerf.Enabled ? KareraPerf.Now() : 0.0;
            cell.terrainColGo = MakeFmCollider($"FmTerrainCol_{cell.ci}_{cell.cz}", cell.terrainColMesh, "SurfaceGrass");
            if (cell.roadColMesh != null)
                cell.roadColGo = MakeFmCollider($"FmRoadCol_{cell.ci}_{cell.cz}", cell.roadColMesh, "SurfaceDry");
            if (cell.shoulderColMesh != null)
                cell.shoulderColGo = MakeFmCollider($"FmShoulderCol_{cell.ci}_{cell.cz}", cell.shoulderColMesh, "SurfaceDirt");
            if (cell.bldColMesh != null)
                cell.bldColGo = MakeFmCollider($"FmBldCol_{cell.ci}_{cell.cz}", cell.bldColMesh, null);
            if (cell.railColMesh != null)
            {
                cell.railColGo = MakeFmCollider($"FmRailCol_{cell.ci}_{cell.cz}", cell.railColMesh, null);
                if (cell.railColGo != null && cell.railColGo.GetComponent<GuardRail>() == null)
                    cell.railColGo.AddComponent<GuardRail>();
            }
            if (KareraPerf.Enabled)
                KareraPerf.Add($"colliders cell {cell.ci},{cell.cz} ms={KareraPerf.Now() - perfT0:0.0}");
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
            // LOD0: the bench-conformed grid is the terrain mesh actually
            // drawn, so the road reference is that grid (no raw-DEM floor:
            // where bench-conform cut the terrain below the converted DEM,
            // max(grid, DEM) floated the road collider many metres above the
            // visible ground -> ROADGAP >5 m spikes).
            if (cap > 1e5f) return gridY;
            return Mathf.Clamp(gridY, bilinY, bilinY + cap);
        }

        float FmRoadLiftY(Vector3 p, float[] gh, int n, float invX, float invZ, float x0, float z0, float spanX, float spanZ)
            => Mathf.Max(p.y, FmRefY(p, gh, n, invX, invZ, x0, z0, spanX, spanZ) + 0.05f);

        // LOD-invariant lifted road height for profile-anchored dressing
        // (dashes, start strips, bots, respawns): binary road Y lifted to
        // just above the bilinear DEM, matching the mesh lift closely.
        public float FullMapLiftedY(float x, float z, float srcY)
            => _fmReady ? Mathf.Max(srcY, FmHeightAt(x, z) + 0.05f) : srcY;

        // Collision apron for the drawn road-edge shoulders: the same flat
        // apron at road-edge grade (subdivided to follow the road edge) plus a
        // graded embankment ramp down to the terrain collider on EVERY edge
        // (no cliff skip). The ramp length grows with the drop at <= ~16 deg
        // so the car drives off/on the road smoothly instead of dropping off
        // a vertical step, and can climb back from the grass to the road.
        // Matches AddFmShoulders and stays out of FmRoadCol_* so the road-gap
        // audits are unchanged.
        void AddFmShoulderCollider(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> cv, List<int> ct)
        {
            var src = d.roadShoulder;
            if (src == null || src.Count < 18) return;
            float invX = n / Mathf.Max(spanX, 0.01f), invZ = n / Mathf.Max(spanZ, 0.01f);
            const float EmbankSlope = 0.28f; // max rise/run (~15.6 deg)
            const float EmbankMaxRun = 45f;
            const int RampSegs = 4;
            float RawY(float x, float z)
            {
                if (x >= x0 && x <= x0 + spanX && z >= z0 && z <= z0 + spanZ)
                    return FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                return FmOwnGridY(new Vector3(x, 0f, z), n, out float oy) ? oy : FmHeightAt(x, z);
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c)
            {
                if (Vector3.Cross(b - a, c - a).y < 0f) { Vector3 t = b; b = c; c = t; }
                int bi = cv.Count;
                cv.Add(a); cv.Add(b); cv.Add(c);
                ct.Add(bi); ct.Add(bi + 1); ct.Add(bi + 2);
            }
            for (int i = 0; i + 17 < src.Count; i += 18)
            {
                Vector3 tA = new Vector3(src[i], src[i + 1], src[i + 2]);
                Vector3 tB = new Vector3(src[i + 3], src[i + 4], src[i + 5]);
                Vector3 sB = new Vector3(src[i + 6], src[i + 7], src[i + 8]);
                Vector3 sA = new Vector3(src[i + 15], src[i + 16], src[i + 17]);
                float edgeLen = Vector2.Distance(new Vector2(tA.x, tA.z), new Vector2(tB.x, tB.z));
                int segs = Mathf.Clamp(Mathf.CeilToInt(edgeLen / 8f), 1, 8);
                for (int si = 0; si < segs; si++)
                {
                    float u0 = (float)si / segs, u1 = (float)(si + 1) / segs;
                    Vector3 pA0 = Vector3.Lerp(tA, tB, u0), pB0 = Vector3.Lerp(tA, tB, u1);
                    Vector3 pA1 = Vector3.Lerp(sA, sB, u0), pB1 = Vector3.Lerp(sA, sB, u1);
                    pA0.y = FmRoadLiftY(pA0, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    pB0.y = FmRoadLiftY(pB0, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    pA1.y = pA0.y; pB1.y = pB0.y;
                    Tri(pA0, pB0, pB1);
                    Tri(pA0, pB1, pA1);
                    float dropA = Mathf.Max(0f, pA1.y - RawY(pA1.x, pA1.z));
                    float dropB = Mathf.Max(0f, pB1.y - RawY(pB1.x, pB1.z));
                    if (dropA <= 0.02f && dropB <= 0.02f) continue;
                    Vector3 dA = pA1 - pA0; dA.y = 0f;
                    Vector3 dB = pB1 - pB0; dB.y = 0f;
                    if (dA.sqrMagnitude < 1e-4f || dB.sqrMagnitude < 1e-4f) continue;
                    dA.Normalize(); dB.Normalize();
                    float runA = Mathf.Clamp(dropA / EmbankSlope, 0.6f, EmbankMaxRun);
                    float runB = Mathf.Clamp(dropB / EmbankSlope, 0.6f, EmbankMaxRun);
                    Vector3 oA = pA1 + dA * runA, oB = pB1 + dB * runB;
                    oA.y = RawY(oA.x, oA.z) + 0.02f;
                    oB.y = RawY(oB.x, oB.z) + 0.02f;
                    Vector3 prevA = pA1, prevB = pB1;
                    for (int k = 1; k <= RampSegs; k++)
                    {
                        float u = (float)k / RampSegs;
                        Vector3 curA = Vector3.Lerp(pA1, oA, u);
                        Vector3 curB = Vector3.Lerp(pB1, oB, u);
                        curA.y = Mathf.Lerp(pA1.y, oA.y, u);
                        curB.y = Mathf.Lerp(pB1.y, oB.y, u);
                        if (k < RampSegs)
                        {
                            curA.y = Mathf.Max(curA.y, RawY(curA.x, curA.z) + 0.03f);
                            curB.y = Mathf.Max(curB.y, RawY(curB.x, curB.z) + 0.03f);
                        }
                        Tri(prevA, prevB, curB);
                        Tri(prevA, curB, curA);
                        prevA = curA; prevB = curB;
                    }
                }
            }
        }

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
            Color32 cGrass = FmCol(0.048f, 0.090f, 0.036f); // same as layer-4 embankment
            const float EmbankSlope = 0.28f; // max rise/run (~15.6 deg)
            const float EmbankMaxRun = 45f;
            const int RampSegs = 4;
            float RawY(Vector3 p)
            {
                if (p.x >= x0 && p.x <= x0 + spanX && p.z >= z0 && p.z <= z0 + spanZ)
                    return FmGridHeight(gh, n, (p.x - x0) * invX, (p.z - z0) * invZ);
                return FmOwnGridY(p, n, out float oy) ? oy : FmHeightAt(p.x, p.z);
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c, Color32 ca, Color32 cb, Color32 cc)
            {
                // Keep the rendered face pointing up regardless of edge winding.
                if (Vector3.Cross(b - a, c - a).y > 0f)
                {
                    Vector3 t = b; b = c; c = t;
                    Color32 tc = cb; cb = cc; cc = tc;
                }
                Vector3 nn = Vector3.Cross(c - a, b - a).normalized;
                if (nn.sqrMagnitude < 0.01f || nn.y < 0f) nn = Vector3.up;
                int bi = v.Count;
                v.Add(a); v.Add(b); v.Add(c);
                nrm.Add(nn); nrm.Add(nn); nrm.Add(nn);
                col.Add(ca); col.Add(cb); col.Add(cc);
                tris.Add(bi); tris.Add(bi + 2); tris.Add(bi + 1);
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
                    Color32 ca = (si & 1) == 0 ? cA : cB;
                    Color32 cb = (si & 1) == 0 ? cB : cA;
                    Tri(pA0, pB0, pB1, ca, cb, cb);
                    Tri(pA0, pB1, pA1, ca, cb, ca);
                    // Graded earth embankment ramp from the shoulder outer edge
                    // down to terrain (mirrors AddFmShoulderCollider). Never
                    // skipped: a cliff edge would let the car fall off the road.
                    float dropA = Mathf.Max(0f, pA1.y - RawY(pA1));
                    float dropB = Mathf.Max(0f, pB1.y - RawY(pB1));
                    if (dropA <= 0.02f && dropB <= 0.02f) continue;
                    Vector3 dA = pA1 - pA0; dA.y = 0f;
                    Vector3 dB = pB1 - pB0; dB.y = 0f;
                    if (dA.sqrMagnitude < 1e-4f || dB.sqrMagnitude < 1e-4f) continue;
                    dA.Normalize(); dB.Normalize();
                    float runA = Mathf.Clamp(dropA / EmbankSlope, 0.6f, EmbankMaxRun);
                    float runB = Mathf.Clamp(dropB / EmbankSlope, 0.6f, EmbankMaxRun);
                    Vector3 oA = pA1 + dA * runA, oB = pB1 + dB * runB;
                    oA.y = RawY(oA) + 0.02f;
                    oB.y = RawY(oB) + 0.02f;
                    Vector3 prevA = pA1, prevB = pB1;
                    Color32 prevCA = ca, prevCB = cb;
                    for (int k = 1; k <= RampSegs; k++)
                    {
                        float u = (float)k / RampSegs;
                        Vector3 curA = Vector3.Lerp(pA1, oA, u);
                        Vector3 curB = Vector3.Lerp(pB1, oB, u);
                        curA.y = Mathf.Lerp(pA1.y, oA.y, u);
                        curB.y = Mathf.Lerp(pB1.y, oB.y, u);
                        if (k < RampSegs)
                        {
                            curA.y = Mathf.Max(curA.y, RawY(curA) + 0.03f);
                            curB.y = Mathf.Max(curB.y, RawY(curB) + 0.03f);
                        }
                        Color32 curCA = Color32.Lerp(ca, cGrass, u);
                        Color32 curCB = Color32.Lerp(cb, cGrass, u);
                        Tri(prevA, prevB, curB, prevCA, prevCB, curCB);
                        Tri(prevA, curB, curA, prevCA, curCB, curCA);
                        prevA = curA; prevB = curB; prevCA = curCA; prevCB = curCB;
                    }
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
        // coarseDrape (far LOD2 water): tuck water under roads with ~8 m leaves
        // instead of the 1.4 m near-road subdivision. At 900 m+ the fine
        // subdivision emitted 85k-191k verts per river town cell (0.7-3 s
        // build time and a huge vertex load on integrated GPUs).
        void AddFmOverlay(List<float> src, int layer, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, bool collectCollider, List<float> roadTop,
            bool coarseDrape = false)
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
            // Road-top triangles are bucketed by centroid, so a road crossing a
            // cell border has triangles stored in the neighbouring cell. Merge
            // the 3x3 neighbour cells' roadTop so drape leaves on this side of
            // a border are still tucked under spill-over carriageway.
            List<float> rRoad = roadTop;
            if (_fmCellData != null && roadTop != null)
            {
                int rci = Mathf.RoundToInt((x0 - FM_MIN_X) / FM_CELL);
                int rcz = Mathf.RoundToInt((z0 - FM_MIN_Z) / FM_CELL);
                if (rci >= 0 && rci < FM_COLS && rcz >= 0 && rcz < FM_ROWS
                    && Mathf.Abs(FM_MIN_X + rci * FM_CELL - x0) < 1f && Mathf.Abs(FM_MIN_Z + rcz * FM_CELL - z0) < 1f)
                {
                    var merged = new List<float>(roadTop.Count * 5);
                    merged.AddRange(roadTop);
                    for (int dz = -1; dz <= 1; dz++)
                    for (int di = -1; di <= 1; di++)
                    {
                        if (di == 0 && dz == 0) continue;
                        int ni = rci + di, nz = rcz + dz;
                        if (ni < 0 || ni >= FM_COLS || nz < 0 || nz >= FM_ROWS) continue;
                        var nd = _fmCellData[nz * FM_COLS + ni];
                        if (nd != null && nd.roadTop != null && nd.roadTop.Count >= 9) merged.AddRange(nd.roadTop);
                    }
                    rRoad = merged;
                }
            }
            bool hasRoads = rRoad != null && rRoad.Count >= 9;
            float rMinX = float.MaxValue, rMaxX = float.MinValue, rMinZ = float.MaxValue, rMaxZ = float.MinValue;
            if (hasRoads)
            {
                for (int ri = 0; ri + 8 < rRoad.Count; ri += 9)
                {
                    float ax0 = rRoad[ri], az0 = rRoad[ri + 2];
                    float bx0 = rRoad[ri + 3], bz0 = rRoad[ri + 5];
                    float cx0 = rRoad[ri + 6], cz0 = rRoad[ri + 8];
                    float tmnx = Mathf.Min(ax0, Mathf.Min(bx0, cx0)), tmxx = Mathf.Max(ax0, Mathf.Max(bx0, cx0));
                    float tmnz = Mathf.Min(az0, Mathf.Min(bz0, cz0)), tmxz = Mathf.Max(az0, Mathf.Max(bz0, cz0));
                    if (tmnx < rMinX) rMinX = tmnx; if (tmxx > rMaxX) rMaxX = tmxx;
                    if (tmnz < rMinZ) rMinZ = tmnz; if (tmxz > rMaxZ) rMaxZ = tmxz;
                }
            }

            // Lifted road-top triangles (XZ inflated by 0.15 m so shared
            // edges count as overlap) used to tuck drape leaves under roads.
            // A coarse 32 m bucket grid keeps leaf-vs-road tests local.
            const float rInflate = 0.15f;
            int rTriN = hasRoads ? rRoad.Count / 9 : 0;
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
                    float ax0 = rRoad[ri], ay0 = rRoad[ri + 1], az0 = rRoad[ri + 2];
                    float bx0 = rRoad[ri + 3], by0 = rRoad[ri + 4], bz0 = rRoad[ri + 5];
                    float cx0 = rRoad[ri + 6], cy0 = rRoad[ri + 7], cz0 = rRoad[ri + 8];
                    // Tuck against the converter road-top elevation (same at every
                    // LOD), not the LOD-lifted height: a coarse-LOD lifted road
                    // could hide a water leaf above the fine-LOD road, spilling it
                    // over the carriageway at cell borders.
                    float gx = (ax0 + bx0 + cx0) / 3f, gz = (az0 + bz0 + cz0) / 3f;
                    float iax, iaz, ibx, ibz, icx, icz;
                    float dax = ax0 - gx, daz = az0 - gz, dal = Mathf.Sqrt(dax * dax + daz * daz);
                    if (dal > 1e-4f) { iax = ax0 + dax / dal * rInflate; iaz = az0 + daz / dal * rInflate; } else { iax = ax0; iaz = az0; }
                    float dbx = bx0 - gx, dbz = bz0 - gz, dbl = Mathf.Sqrt(dbx * dbx + dbz * dbz);
                    if (dbl > 1e-4f) { ibx = bx0 + dbx / dbl * rInflate; ibz = bz0 + dbz / dbl * rInflate; } else { ibx = bx0; ibz = bz0; }
                    float dcx = cx0 - gx, dcz = cz0 - gz, dcl = Mathf.Sqrt(dcx * dcx + dcz * dcz);
                    if (dcl > 1e-4f) { icx = cx0 + dcx / dcl * rInflate; icz = cz0 + dcz / dcl * rInflate; } else { icx = cx0; icz = cz0; }
                    int o = k * 9;
                    rP[o] = iax; rP[o + 1] = 0f; rP[o + 2] = iaz;
                    rP[o + 3] = ibx; rP[o + 4] = 0f; rP[o + 5] = ibz;
                    rP[o + 6] = icx; rP[o + 7] = 0f; rP[o + 8] = icz;
                    rMaxY[k] = Mathf.Max(ay0, Mathf.Max(by0, cy0));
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

            // Road proximity via the 32 m bucket grid built above. The old
            // linear scan over every road triangle made dense river-town
            // LOD2 water cells take 100+ ms to subdivide.
            bool NearRoadFast(float minx, float maxx, float minz, float maxz)
            {
                const float pad = 1.15f;
                if (rTriN == 0 || rBuckets == null) return false;
                float qminx = minx - pad, qmaxx = maxx + pad, qminz = minz - pad, qmaxz = maxz + pad;
                if (qmaxx < rgX0 || qminx > rgX0 + gbx * rgStep || qmaxz < rgZ0 || qminz > rgZ0 + gbz * rgStep) return false;
                int x0b = Mathf.Clamp((int)((qminx - rgX0) / rgStep), 0, gbx - 1);
                int x1b = Mathf.Clamp((int)((qmaxx - rgX0) / rgStep), 0, gbx - 1);
                int z0b = Mathf.Clamp((int)((qminz - rgZ0) / rgStep), 0, gbz - 1);
                int z1b = Mathf.Clamp((int)((qmaxz - rgZ0) / rgStep), 0, gbz - 1);
                for (int bz = z0b; bz <= z1b; bz++)
                    for (int bx = x0b; bx <= x1b; bx++)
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

            void EmitDrapeSafe(Vector3 p0, Vector3 p1, Vector3 p2, int depth)
            {
                if (hasRoads && depth < (coarseDrape ? 4 : 11))
                {
                    float e01 = (p0.x - p1.x) * (p0.x - p1.x) + (p0.z - p1.z) * (p0.z - p1.z);
                    float e12 = (p1.x - p2.x) * (p1.x - p2.x) + (p1.z - p2.z) * (p1.z - p2.z);
                    float e20 = (p2.x - p0.x) * (p2.x - p0.x) + (p2.z - p0.z) * (p2.z - p0.z);
                    // 1.4 m near-road edges at near LODs; ~8 m leaves at far LOD2.
                    if (Mathf.Max(e01, Mathf.Max(e12, e20)) > (coarseDrape ? 64.0f : 2.0f))
                    {
                        float minx = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x)), maxx = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                        float minz = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z)), maxz = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                        if (NearRoadFast(minx, maxx, minz, maxz))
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
            // Real OSM forest cover (FullMapForests, the same open land-cover
            // data Google Maps draws forest green from): cells overlapping
            // actual forest get a denser target, and inside polygons the
            // acceptance follows the forest weight. Open land keeps a light
            // scatter so real forests read as forest.
            bool cellForest = FullMapForests.OverlapsRect(x0, z0, x0 + spanX, z0 + spanZ);
            float forestMul = cellForest ? 1.9f : 1f;
            // Canopy trees are now all Shapespark low-poly plants kit trees
            // placed by AddFmDressing (near LOD0/LOD1, FmTex batch) and
            // AddFmFarOaks (far LOD2 cards); retire the old vertex-colour
            // Nature Pack canopy loop so no old-style trees remain.
            int target = 0;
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
                float forestW = cellForest ? FullMapForests.WeightAt(x, z) : 0f;
                float prob;
                if (forestW > 0f)
                    prob = Mathf.Clamp(0.55f + 0.45f * forestW, 0.05f, 1f)
                        * (1f - 0.35f * Mathf.Clamp01((h - 400f) / 220f));
                else
                    prob = (0.10f + 0.30f * forest + 0.25f * f2) * (0.55f + 0.55f * elevT);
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
                float bX = x, bZ = z, bH0 = h, bYaw = yaw, bTargetH = targetH;
                var mapOv = FmMapOverride(d.id, 3, placed);
                if (mapOv != null)
                {
                    if (mapOv.del == 1) { placed++; continue; }
                    float osc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                    x += mapOv.dx; z += mapOv.dz; h += mapOv.dy;
                    yaw += mapOv.dyaw; targetH *= osc;
                    scale = targetH / Mathf.Max(sp.Height, 0.1f);
                }
                if (lod <= 1)
                {
                    float recH = bTargetH * Mathf.Max(0.3f, stretch);
                    FmRecordBaked(d.id, 3, placed, bX, bZ, bH0 + recH * 0.5f, bYaw,
                        Mathf.Max(1.4f, recH * 0.42f), recH, 0f, 0f, recH * 0.5f);
                }
                if (lod == 2)
                {
                    // Far 2D tree: crossed-card billboard instead of a 3D proxy.
                    Color leaf = FmSpeciesCardColor(sp);
                    float cardW = Mathf.Max(sp.Width * scale, 1.4f);
                    Color32 cBot = FmCol(leaf.r * tint.r * 0.72f, leaf.g * tint.g * 0.72f, leaf.b * tint.b * 0.72f);
                    Color32 cTop = FmCol(leaf.r * tint.r * 1.08f, leaf.g * tint.g * 1.08f, leaf.b * tint.b * 1.08f);
                    FmEmitFarCard(v, nrm, col, tris, x, h - 0.15f, z, cardW * 0.5f, cardW * 0.5f,
                        targetH, yaw, cBot, cTop);
                    placed++;
                    continue;
                }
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
                    int uIdx = uPlaced;
                    float bX = x, bZ = z, bH0 = h, bYaw = yaw, bScale = uscale;
                    float recH = Mathf.Max(0.5f, sp.Height * bScale);
                    var mapOv = FmMapOverride(d.id, 4, uIdx);
                    if (mapOv != null)
                    {
                        if (mapOv.del == 1) { uPlaced++; continue; }
                        float osc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                        x += mapOv.dx; z += mapOv.dz; h += mapOv.dy;
                        yaw += mapOv.dyaw; uscale *= osc;
                    }
                    FmRecordBaked(d.id, 4, uIdx, bX, bZ, bH0 + recH * 0.45f, bYaw,
                        Mathf.Max(1.1f, recH * 0.5f), recH, 0f, 0f, recH * 0.5f);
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

        // Exact proximity predicate for one triangle (inside, or within rad of an edge).
        static bool FmTriNearTest(float ax, float az, float bx, float bz, float cx, float cz,
            float px, float pz, float rad, float r2)
        {
            float minx = Mathf.Min(ax, Mathf.Min(bx, cx)) - rad, maxx = Mathf.Max(ax, Mathf.Max(bx, cx)) + rad;
            if (px < minx || px > maxx) return false;
            float minz = Mathf.Min(az, Mathf.Min(bz, cz)) - rad, maxz = Mathf.Max(az, Mathf.Max(bz, cz)) + rad;
            if (pz < minz || pz > maxz) return false;
            float d1 = (px - bx) * (az - bz) - (ax - bx) * (pz - bz);
            float d2 = (px - cx) * (bz - cz) - (bx - cx) * (pz - cz);
            float d3 = (px - ax) * (cz - az) - (cx - ax) * (pz - az);
            bool neg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool pos = d1 > 0f || d2 > 0f || d3 > 0f;
            if (!(neg && pos)) return true; // inside triangle
            if (FmSegDist2(px, pz, ax, az, bx, bz) < r2) return true;
            if (FmSegDist2(px, pz, bx, bz, cx, cz) < r2) return true;
            if (FmSegDist2(px, pz, cx, cz, ax, az) < r2) return true;
            return false;
        }

        static bool FmNearTris(List<float> src, float px, float pz, float rad)
        {
            if (src == null || src.Count < 9) return false;
            float r2 = rad * rad;
            for (int i = 0; i + 8 < src.Count; i += 9)
            {
                if (FmTriNearTest(src[i], src[i + 2], src[i + 3], src[i + 5], src[i + 6], src[i + 8], px, pz, rad, r2))
                    return true;
            }
            return false;
        }

        // Spatial grid over a triangle soup (9 floats per triangle). Query
        // results are identical to FmNearTris (same test, same set of
        // triangles: every triangle whose bbox grown by `pad` overlaps the
        // query's grid bucket is stored in that bucket), but a query only
        // looks at the triangles in the point's bucket instead of scanning
        // the whole cell. pad must be >= the largest query radius used.
        sealed class FmTriGrid
        {
            readonly List<float> _src;
            readonly float _x0, _z0, _inv, _pad;
            readonly int _n;
            readonly int[] _offs, _items;

            public FmTriGrid(List<float> src, float x0, float z0, float spanX, float spanZ, float cellSize, float pad)
            {
                _src = src; _x0 = x0; _z0 = z0; _pad = pad;
                float span = Mathf.Max(spanX, spanZ);
                _n = Mathf.Max(1, Mathf.CeilToInt(span / Mathf.Max(cellSize, 1f)));
                _inv = _n / Mathf.Max(span, 0.01f);
                _offs = new int[_n * _n + 1];
                int triN = src != null ? src.Count / 9 : 0;
                if (triN <= 0) return;
                for (int t = 0; t < triN; t++)
                {
                    BucketRange(t, out int xa, out int xb, out int za, out int zb);
                    for (int z = za; z <= zb; z++)
                        for (int x = xa; x <= xb; x++) _offs[1 + z * _n + x]++;
                }
                for (int i = 0; i < _n * _n; i++) _offs[i + 1] += _offs[i];
                _items = new int[_offs[_n * _n]];
                var fill = new int[_n * _n];
                for (int t = 0; t < triN; t++)
                {
                    BucketRange(t, out int xa, out int xb, out int za, out int zb);
                    for (int z = za; z <= zb; z++)
                        for (int x = xa; x <= xb; x++)
                        {
                            int b = z * _n + x;
                            _items[_offs[b] + fill[b]++] = t;
                        }
                }
            }

            void BucketRange(int t, out int xa, out int xb, out int za, out int zb)
            {
                int o = t * 9;
                float ax = _src[o], az = _src[o + 2], bx = _src[o + 3], bz = _src[o + 5], cx = _src[o + 6], cz = _src[o + 8];
                float minx = Mathf.Min(ax, Mathf.Min(bx, cx)) - _pad, maxx = Mathf.Max(ax, Mathf.Max(bx, cx)) + _pad;
                float minz = Mathf.Min(az, Mathf.Min(bz, cz)) - _pad, maxz = Mathf.Max(az, Mathf.Max(bz, cz)) + _pad;
                xa = Mathf.Clamp(Mathf.FloorToInt((minx - _x0) * _inv), 0, _n - 1);
                xb = Mathf.Clamp(Mathf.FloorToInt((maxx - _x0) * _inv), 0, _n - 1);
                za = Mathf.Clamp(Mathf.FloorToInt((minz - _z0) * _inv), 0, _n - 1);
                zb = Mathf.Clamp(Mathf.FloorToInt((maxz - _z0) * _inv), 0, _n - 1);
            }

            public bool Near(float px, float pz, float rad)
            {
                if (_items == null) return false;
                int ix = Mathf.FloorToInt((px - _x0) * _inv), iz = Mathf.FloorToInt((pz - _z0) * _inv);
                if (ix < 0 || iz < 0 || ix >= _n || iz >= _n) return FmNearTris(_src, px, pz, rad);
                int b = iz * _n + ix;
                int s = _offs[b], e = _offs[b + 1];
                float r2 = rad * rad;
                for (int i = s; i < e; i++)
                {
                    int o = _items[i] * 9;
                    if (FmTriNearTest(_src[o], _src[o + 2], _src[o + 3], _src[o + 5], _src[o + 6], _src[o + 8], px, pz, rad, r2))
                        return true;
                }
                return false;
            }

            // XZ distance from a point to the nearest triangle in its bucket,
            // capped at `cap` (the grid pad must be >= cap). Every triangle
            // that can be nearer than cap covers the point's bucket, so one
            // bucket lookup is exact for distances below cap. Used by the
            // corn field scatter to fill the rows nearest the road first
            // (scatter is off since Dec 2026, FmCornPlants = false).
            public float MinDist(float px, float pz, float cap)
            {
                if (_items == null) return cap;
                int ix = Mathf.FloorToInt((px - _x0) * _inv), iz = Mathf.FloorToInt((pz - _z0) * _inv);
                if (ix < 0 || iz < 0 || ix >= _n || iz >= _n) return cap;
                int b = iz * _n + ix;
                int s = _offs[b], e = _offs[b + 1];
                if (s == e) return cap;
                Vector2 P = new Vector2(px, pz);
                float best = cap * cap;
                for (int i = s; i < e; i++)
                {
                    int o = _items[i] * 9;
                    float d = FmPointTriDist2XZ(P, _src[o], _src[o + 2], _src[o + 3], _src[o + 5], _src[o + 6], _src[o + 8]);
                    if (d < best) best = d;
                }
                return Mathf.Sqrt(best);
            }
        }

        static float FmPointTriDist2XZ(Vector2 p, float ax, float az, float bx, float bz, float cx, float cz)
        {
            float d1 = (p.x - bx) * (az - bz) - (ax - bx) * (p.y - bz);
            float d2 = (p.x - cx) * (bz - cz) - (bx - cx) * (p.y - cz);
            float d3 = (p.x - ax) * (cz - az) - (cx - ax) * (p.y - az);
            bool neg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool pos = d1 > 0f || d2 > 0f || d3 > 0f;
            if (!(neg && pos)) return 0f;
            Vector2 A = new Vector2(ax, az), B = new Vector2(bx, bz), C = new Vector2(cx, cz);
            float best = float.MaxValue;
            Vector2 q = ClosestOnSegXZ(p, A, B); float d = (q - p).sqrMagnitude; if (d < best) best = d;
            q = ClosestOnSegXZ(p, B, C); d = (q - p).sqrMagnitude; if (d < best) best = d;
            q = ClosestOnSegXZ(p, C, A); d = (q - p).sqrMagnitude; if (d < best) best = d;
            return best;
        }

        // Same bucketed idea for building hulls (really fast grass oaks re-run
        // the same hull test as FmNearBuildings, just on the bucket's buildings).
        sealed class FmBldGrid
        {
            readonly List<FmBuilding> _b;
            readonly float[] _minx, _maxx, _minz, _maxz;
            readonly float _x0, _z0, _inv, _pad;
            readonly int _n;
            readonly int[] _offs, _items;

            public FmBldGrid(List<FmBuilding> blds, float x0, float z0, float spanX, float spanZ, float cellSize, float pad)
            {
                _b = blds; _x0 = x0; _z0 = z0; _pad = pad;
                float span = Mathf.Max(spanX, spanZ);
                _n = Mathf.Max(1, Mathf.CeilToInt(span / Mathf.Max(cellSize, 1f)));
                _inv = _n / Mathf.Max(span, 0.01f);
                _offs = new int[_n * _n + 1];
                int bn = blds != null ? blds.Count : 0;
                if (bn <= 0) return;
                _minx = new float[bn]; _maxx = new float[bn]; _minz = new float[bn]; _maxz = new float[bn];
                for (int k = 0; k < bn; k++)
                {
                    var b = blds[k];
                    float mnx = float.MaxValue, mxx = float.MinValue, mnz = float.MaxValue, mxz = float.MinValue;
                    int hn = b.hull != null ? b.hull.Length / 2 : 0;
                    for (int m = 0; m < hn; m++)
                    {
                        float hx = b.hull[m * 2], hz = b.hull[m * 2 + 1];
                        if (hx < mnx) mnx = hx; if (hx > mxx) mxx = hx;
                        if (hz < mnz) mnz = hz; if (hz > mxz) mxz = hz;
                    }
                    _minx[k] = mnx; _maxx[k] = mxx; _minz[k] = mnz; _maxz[k] = mxz;
                    if (hn < 3) continue;
                    int xa = Mathf.Clamp(Mathf.FloorToInt((mnx - pad - _x0) * _inv), 0, _n - 1);
                    int xb = Mathf.Clamp(Mathf.FloorToInt((mxx + pad - _x0) * _inv), 0, _n - 1);
                    int za = Mathf.Clamp(Mathf.FloorToInt((mnz - pad - _z0) * _inv), 0, _n - 1);
                    int zb = Mathf.Clamp(Mathf.FloorToInt((mxz + pad - _z0) * _inv), 0, _n - 1);
                    for (int z = za; z <= zb; z++)
                        for (int x = xa; x <= xb; x++) _offs[1 + z * _n + x]++;
                }
                for (int i = 0; i < _n * _n; i++) _offs[i + 1] += _offs[i];
                _items = new int[_offs[_n * _n]];
                var fill = new int[_n * _n];
                for (int k = 0; k < bn; k++)
                {
                    if (_maxx[k] < _minx[k]) continue; // no hull
                    int xa = Mathf.Clamp(Mathf.FloorToInt((_minx[k] - pad - _x0) * _inv), 0, _n - 1);
                    int xb = Mathf.Clamp(Mathf.FloorToInt((_maxx[k] + pad - _x0) * _inv), 0, _n - 1);
                    int za = Mathf.Clamp(Mathf.FloorToInt((_minz[k] - pad - _z0) * _inv), 0, _n - 1);
                    int zb = Mathf.Clamp(Mathf.FloorToInt((_maxz[k] + pad - _z0) * _inv), 0, _n - 1);
                    for (int z = za; z <= zb; z++)
                        for (int x = xa; x <= xb; x++)
                        {
                            int bi = z * _n + x;
                            _items[_offs[bi] + fill[bi]++] = k;
                        }
                }
            }

            public bool Near(float px, float pz, float rad)
            {
                if (_items == null) return false;
                int ix = Mathf.FloorToInt((px - _x0) * _inv), iz = Mathf.FloorToInt((pz - _z0) * _inv);
                if (ix < 0 || iz < 0 || ix >= _n || iz >= _n) return FmNearBuildings(_b, px, pz, rad);
                int b = iz * _n + ix;
                int s = _offs[b], e = _offs[b + 1];
                float r2 = rad * rad;
                for (int i = s; i < e; i++)
                {
                    int k = _items[i];
                    if (px < _minx[k] - rad || px > _maxx[k] + rad || pz < _minz[k] - rad || pz > _maxz[k] + rad) continue;
                    var bd = _b[k];
                    int hn = bd.hull.Length / 2;
                    if (hn < 3) continue;
                    bool inside = false;
                    for (int m = 0, j = hn - 1; m < hn; j = m++)
                    {
                        float xi = bd.hull[m * 2], zi = bd.hull[m * 2 + 1];
                        float xj = bd.hull[j * 2], zj = bd.hull[j * 2 + 1];
                        if (((zi > pz) != (zj > pz)) && (px < (xj - xi) * (pz - zi) / (zj - zi) + xi)) inside = !inside;
                        if (FmSegDist2(px, pz, xi, zi, xj, zj) < r2) return true;
                    }
                    if (inside) return true;
                }
                return false;
            }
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

        readonly Dictionary<NatureSpecies, Color> _fmSpeciesCardCols = new Dictionary<NatureSpecies, Color>();

        // Average vertex colour of a species' far proxy: used as the leaf tone
        // for the far 2D crossed-card billboard.
        Color FmSpeciesCardColor(NatureSpecies sp)
        {
            if (sp == null) return new Color(0.22f, 0.36f, 0.16f);
            if (_fmSpeciesCardCols.TryGetValue(sp, out var c)) return c;
            Color[] cols = sp.PColors;
            if (cols == null || cols.Length == 0) cols = sp.DColors;
            float r = 0f, g = 0f, b = 0f; int n = 0;
            if (cols != null) for (int i = 0; i < cols.Length; i++) { r += cols[i].r; g += cols[i].g; b += cols[i].b; n++; }
            c = n > 0 ? new Color(r / n, g / n, b / n, 1f) : new Color(0.22f, 0.36f, 0.16f);
            _fmSpeciesCardCols[sp] = c;
            return c;
        }

        // Far 2D object: two crossed vertical cards through (cx, cz). Card A
        // spans halfA along the local X axis (rotated by yawDeg), card B spans
        // halfB along the local Z axis. 8 verts / 4 tris, double-sided via the
        // world material (Cull Off). Vertex colours fade bottom -> top.
        static void FmEmitFarCard(List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            float cx, float baseY, float cz, float halfA, float halfB, float height, float yawDeg,
            Color32 cBot, Color32 cTop)
        {
            float r = yawDeg * Mathf.Deg2Rad;
            float ux = Mathf.Cos(r), uz = Mathf.Sin(r);
            for (int card = 0; card < 2; card++)
            {
                float dx = card == 0 ? ux : -uz;
                float dz = card == 0 ? uz : ux;
                float half = card == 0 ? halfA : halfB;
                float ax = cx - dx * half, az = cz - dz * half;
                float bx = cx + dx * half, bz = cz + dz * half;
                float ex = bx - ax, ez = bz - az;
                float len = Mathf.Sqrt(ex * ex + ez * ez);
                if (len < 0.05f) continue;
                Vector3 wn = new Vector3(ez / len, 0f, -ex / len);
                int wb = v.Count;
                v.Add(new Vector3(ax, baseY, az)); v.Add(new Vector3(bx, baseY, bz));
                v.Add(new Vector3(bx, baseY + height, bz)); v.Add(new Vector3(ax, baseY + height, az));
                nrm.Add(wn); nrm.Add(wn); nrm.Add(wn); nrm.Add(wn);
                col.Add(cBot); col.Add(cBot); col.Add(cTop); col.Add(cTop);
                tris.Add(wb); tris.Add(wb + 2); tris.Add(wb + 1);
                tris.Add(wb); tris.Add(wb + 3); tris.Add(wb + 2);
            }
        }

        // Far LOD2 buildings: a crossed 2D card per building, EVERY building
        // covered (no fixed 200 cap, no 45 m2 size cut) so small towns keep
        // their full house rows. The card count scales with the cell's own
        // building count; 8 verts / 4 tris per house keeps dense town cells
        // tiny (a few 10k verts instead of 380k with full prisms).
        void AddFmFarBuildings(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris)
        {
            var blds = d.buildings;
            if (blds == null || blds.Count == 0) return;
            float invX = n / spanX, invZ = n / spanZ;
            for (int bi = 0; bi < blds.Count; bi++)
            {
                var b = blds[bi];
                if (b.hull == null || b.hull.Length < 6) continue;
                var mapOv = FmMapOverride(d.id, 0, bi);
                if (mapOv != null && mapOv.del == 1) continue;
                int hn = b.hull.Length / 2;
                float minx = float.MaxValue, maxx = float.MinValue, minz = float.MaxValue, maxz = float.MinValue;
                float cx = 0f, cz = 0f, area2 = 0f;
                for (int k = 0; k < hn; k++)
                {
                    int k2 = (k + 1) % hn;
                    float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                    float hx2 = b.hull[k2 * 2], hz2 = b.hull[k2 * 2 + 1];
                    if (hx < minx) minx = hx; if (hx > maxx) maxx = hx;
                    if (hz < minz) minz = hz; if (hz > maxz) maxz = hz;
                    cx += hx; cz += hz;
                    area2 += hx * hz2 - hx2 * hz;
                }
                cx /= hn; cz /= hn;
                float w = Mathf.Max(maxx - minx, 2.4f);
                float dep = Mathf.Max(maxz - minz, 2.4f);
                float ground = FmGridHeight(gh, n, (cx - x0) * invX, (cz - z0) * invZ);
                if (ground > 1e8f) ground = b.baseY;
                uint hsh = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cx * 13f) ^ (int)(cz * 17f)));
                float realH = FullMapBuildingRules.HeightFor(Mathf.Max(Mathf.Abs(area2) * 0.5f, 15f), hsh, b.levels, b.heightM);
                Color32 wall = FmWallCols[hsh % FmWallCols.Length];
                Color32 roof = FmRoofCols[(hsh >> 8) % FmRoofCols.Length];
                Color32 cBot = new Color32((byte)(wall.r * 0.74f), (byte)(wall.g * 0.74f), (byte)(wall.b * 0.74f), 255);
                Color32 cTop = new Color32((byte)((wall.r + roof.r) * 0.5f), (byte)((wall.g + roof.g) * 0.5f), (byte)((wall.b + roof.b) * 0.5f), 255);
                float ovSc = 1f;
                if (mapOv != null)
                {
                    ovSc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                    cx += mapOv.dx; cz += mapOv.dz; ground += mapOv.dy;
                    realH *= ovSc;
                }
                float baseY = ground - 0.6f;
                FmEmitFarCard(v, nrm, col, tris, cx, baseY, cz, w * 0.5f * ovSc, dep * 0.5f * ovSc,
                    realH + 0.6f, 0f, cBot, cTop);
            }
        }

        void AddFmBuildings(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, bool collectCollider, bool allowUpgrade = true, int lod = 0)
        {
            if (d.buildings == null || d.buildings.Count == 0) return;
            if (lod >= 2)
            {
                AddFmFarBuildings(d, gh, n, spanX, spanZ, x0, z0, v, nrm, col, tris);
                return;
            }
            float invX = n / spanX, invZ = n / spanZ;
            var thB = FmThemeOf(d);
            var budB = new FmBldBudget();
            for (int bi = 0; bi < d.buildings.Count; bi++)
            {
                var b = d.buildings[bi];
                int hn = b.hull.Length / 2;
                if (hn < 3) continue;
                var mapOv = FmMapOverride(d.id, 0, bi);
                if (mapOv != null && mapOv.del == 1) continue;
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
                        // On the lifted road surface, not the bare profile Y.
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
            const float SINK = 120f;  // hidden under the real cell terrain
            const float INNER = 40f;  // fast sink ring just inside the map edge
            // Grid lines pass exactly through the world bounds (no triangle
            // straddles the map edge) plus a 40 m inner ring: inside the map
            // the collar dives SINK below the cell terrain within one ring,
            // while on the boundary it meets the edge cells at terrain height.
            // Outside the map it continues the edge terrain and rolls down to
            // the floor far out, so mountains are never cut at the map edge.
            var xsL = new List<float>(150);
            var zsL = new List<float>(180);
            void AddAxis(List<float> a, float lo, float hi)
            {
                int rings = Mathf.CeilToInt(EXT / STEP);
                for (int k = rings; k >= 1; k--) a.Add(lo - EXT * k / rings);
                a.Add(lo);
                a.Add(lo + INNER);
                int mid = Mathf.Max(1, Mathf.CeilToInt((hi - lo - 2f * INNER) / STEP));
                float inner = hi - lo - 2f * INNER;
                for (int k = 1; k < mid; k++) a.Add(lo + INNER + inner * k / mid);
                a.Add(hi - INNER);
                a.Add(hi);
                for (int k = 1; k <= rings; k++) a.Add(hi + EXT * k / rings);
            }
            AddAxis(xsL, FM_MIN_X, FM_MAX_X);
            AddAxis(zsL, FM_MIN_Z, FM_MAX_Z);
            float[] xs = xsL.ToArray(), zs = zsL.ToArray();
            int nx = xs.Length - 1, nz = zs.Length - 1;
            int side = xs.Length, rows = zs.Length;
            var hs = new float[side * rows];
            var sunk = new bool[side * rows];

            // Vertex height. Strictly inside the map bounds: the DEM (the
            // vertex is then sunk SINK so the collar stays hidden under the
            // real cell terrain). On the boundary line and outside: the edge
            // DEM continues into procedural mountain ranges (Scenic Vista
            // pass) so the map edge is a hazy skyline of layered far ridges
            // instead of flat ground dropping to the floor.
            float farPeak = 0f;
            void Sample(float x, float z, out float h, out bool sink)
            {
                bool inX = x > FM_MIN_X + 0.01f && x < FM_MAX_X - 0.01f;
                bool inZ = z > FM_MIN_Z + 0.01f && z < FM_MAX_Z - 0.01f;
                sink = inX && inZ;
                float cx = Mathf.Clamp(x, FM_MIN_X, FM_MAX_X);
                float cz = Mathf.Clamp(z, FM_MIN_Z, FM_MAX_Z);
                float ox = Mathf.Max(0f, Mathf.Max(FM_MIN_X - x, x - FM_MAX_X));
                float oz = Mathf.Max(0f, Mathf.Max(FM_MIN_Z - z, z - FM_MAX_Z));
                float d = Mathf.Sqrt(ox * ox + oz * oz);
                h = FmHeightAt(cx, cz);
                if (sink) return;
                // Domain-warped ridged fBm gives sharp crests and wide valleys
                // 1-2 km apart; the ridge ramp rises over the first 1.6 km
                // outside the border, then settles to the floor only at the
                // outer rim (4.3-6 km out, beyond the 4.2 km fog end).
                float wx = x * 0.00052f + 11.3f, wz = z * 0.00052f - 7.1f;
                float warp = ValueNoise(wx * 0.8f + 4.2f, wz * 0.8f + 9.6f) - 0.5f;
                float r1 = RidgedFbm(wx * 1.45f + warp * 0.7f, wz * 1.45f - warp * 0.7f, 4);
                float r2 = RidgedFbm(x * 0.0016f - 3.7f, z * 0.0016f + 5.2f, 3);
                float ridge = Mathf.Clamp01(0.68f * r1 + 0.32f * r2);
                float ramp = Mathf.Clamp01((d - 100f) / 1500f);
                ramp = ramp * ramp * (3f - 2f * ramp);
                float farH = _fmFloorY + 40f + 60f + 1000f * ridge;
                h = Mathf.Lerp(h, farH, ramp);
                float fall = Mathf.Clamp01((d - 4300f) / 1700f);
                fall = fall * fall * (3f - 2f * fall);
                h = Mathf.Lerp(h, _fmFloorY + 40f, fall);
                if (h > farPeak) farPeak = h;
            }

            for (int iz = 0; iz < rows; iz++)
            {
                float z = zs[iz];
                for (int ix = 0; ix < side; ix++)
                {
                    Sample(xs[ix], z, out float h, out bool sk);
                    hs[iz * side + ix] = h;
                    sunk[iz * side + ix] = sk;
                }
            }

            var verts = new List<Vector3>(side * rows);
            var norms = new List<Vector3>(side * rows);
            var cols = new List<Color32>(side * rows);
            var tris = new List<int>(nx * nz * 6);
            for (int iz = 0; iz < rows; iz++)
            {
                float z = zs[iz];
                for (int ix = 0; ix < side; ix++)
                {
                    float x = xs[ix];
                    int vi = iz * side + ix;
                    float h = hs[vi];
                    float hl = hs[iz * side + Mathf.Max(0, ix - 1)];
                    float hr = hs[iz * side + Mathf.Min(nx, ix + 1)];
                    float hd = hs[Mathf.Max(0, iz - 1) * side + ix];
                    float hu = hs[Mathf.Min(nz, iz + 1) * side + ix];
                    float ddx = (ix > 0 && ix < nx) ? (xs[ix + 1] - xs[ix - 1]) : (ix == 0 ? xs[1] - xs[0] : xs[nx] - xs[nx - 1]);
                    float ddz = (iz > 0 && iz < nz) ? (zs[iz + 1] - zs[iz - 1]) : (iz == 0 ? zs[1] - zs[0] : zs[nz] - zs[nz - 1]);
                    var nrm = new Vector3((hl - hr) / Mathf.Max(ddx, 0.01f), 1f, (hd - hu) / Mathf.Max(ddz, 0.01f)).normalized;
                    verts.Add(new Vector3(x, h - (sunk[vi] ? SINK : 0f), z));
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
            UnityEngine.Debug.Log($"TrackBuilder: fullmap far terrain {side}x{rows} verts, {tris.Count / 3} tris, collar {EXT:0} m, ranges peak={farPeak:0} m (floor {_fmFloorY + 40f:0} m)");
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
                    float rad = pass == 0 ? 3.4f : 2.0f;
                    var col = pass == 0 ? FullMapMapStyle.RouteCasing : FullMapMapStyle.Route;
                    for (int i = 0; i < pts.Length; i += 2)
                    {
                        float pxa = (pts[i].x - x0) * scale, pya = (pts[i].z - z0) * scale;
                        if (pxa < -4 || pya < -4 || pxa > size + 4 || pya > size + 4) continue;
                        FmPaintDisc(px, size, Mathf.RoundToInt(pxa), Mathf.RoundToInt(pya), rad, col);
                    }
                }
                int sx = Mathf.RoundToInt((pts[0].x - x0) * scale), sy = Mathf.RoundToInt((pts[0].z - z0) * scale);
                FmPaintDisc(px, size, sx, sy, 6.2f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, sx, sy, 3.6f, FullMapMapStyle.Route);
                if (pts.Length > 1)
                {
                    int ex = Mathf.RoundToInt((pts[pts.Length - 1].x - x0) * scale);
                    int ey = Mathf.RoundToInt((pts[pts.Length - 1].z - z0) * scale);
                    FmPaintDisc(px, size, ex, ey, 5.2f, FullMapMapStyle.Start);
                    FmPaintDisc(px, size, ex, ey, 2.8f, FullMapMapStyle.RouteCasing);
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
            int[] dilate = { 1, 1, 2, 4 }; // local 1/2-lane 3px, 2-lane+bike 5px, 4-lane main 9px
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
                    float rad = pass == 0 ? 3.6f : 2.1f;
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
                FmPaintDisc(px, size, sxp, syp, 6.4f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, sxp, syp, 3.8f, FullMapMapStyle.Route);
                int ex = Mathf.RoundToInt((pts[pts.Length - 1].x - minX) * scale);
                int ey = Mathf.RoundToInt((pts[pts.Length - 1].z - minZ) * scale);
                FmPaintDisc(px, size, ex, ey, 5.4f, FullMapMapStyle.Start);
                FmPaintDisc(px, size, ex, ey, 3.0f, FullMapMapStyle.RouteCasing);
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

        /// <summary>World bounds of tile A1..F4 (used by the editor M map overlay).</summary>
        public bool FullMapTileBounds(string tileId, out float x0, out float x1, out float z0, out float z1)
            => FmTileBoundsOf(tileId, out x0, out x1, out z0, out z1);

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
                // Off-road recovery: move almost all the way to the triangle
                // centroid (lane interior) so the car returns near the middle
                // of the carriageway, not on the white edge line.
                float nudge = bestD2 > 0.01f ? dC * 0.95f : Mathf.Min(0.45f, dC * 0.25f);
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

        /// <summary>Nearest road point to the centre of a 650 m streamed cell
        /// (ci, cz grid indices). Dev/inspection teleport target for dense
        /// urban cells (the `-cell ci,cz` player arg).</summary>
        public bool TryTeleportPointInCell(int ci, int cz, Vector3 preferredForward, out Vector3 pos, out Vector3 forward)
        {
            ci = Mathf.Clamp(ci, 0, FM_COLS - 1);
            cz = Mathf.Clamp(cz, 0, FM_ROWS - 1);
            Vector3 centre = new Vector3(FM_MIN_X + (ci + 0.5f) * FM_CELL, 0f, FM_MIN_Z + (cz + 0.5f) * FM_CELL);
            return TryNearestRoadPoint(centre, preferredForward, out pos, out forward);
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
                // Off-road recovery: move almost all the way to the triangle
                // centroid (lane interior) so the car returns near the middle
                // of the carriageway, not on the white edge line.
                float nudge = bestD2 > 0.01f ? dC * 0.95f : Mathf.Min(0.45f, dC * 0.25f);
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
