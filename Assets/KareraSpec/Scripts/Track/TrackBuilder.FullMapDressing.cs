using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    // Per-tile dressing theme (Resources/Data/fullmap_tiles.json, 24 entries
    // A1..F4). Knobs are densities relative to the shared baseline:
    //   houses     fraction of residential hull buildings upgraded to
    //              HousesPack atlas models (0..1)
    //   landmarks  weight for commercial BuildingFactory / gas-station
    //              landmark models on large footprints (0..1)
    //   trees      NaturePack canopy + TreesPack gradient-tree density (0..1.5)
    //   grass      GrassPack tuft density at LOD0/LOD1 (0..1.5)
    //   flowers    flower-bush density (0..1.5)
    //   understory bush/reed/fern/stone/mushroom/log density (0..1.5)
    //   palms      mango / banana / palm / props-tree settlement density (0..1.5)
    //   rocks      stylized/rock-pack scatter density (0..1.5)
    //   oaks       Blender oak tree + bush density per tile (0..1.5)
    //   roadWorks  chance per road-bearing cell of a construction-prop cluster
    //              (0..1)
    //   hillSteep  per-tile DEM contrast strength: steepens the real hillsides
    //              around each tile's slope-weighted elevation band (0..0.7;
    //              the resulting height deviation is capped at 8% of the tile
    //              relief and every min/max peak/valley stays exact)
    //   hillWide   per-tile high-ground widening bias (0..0.04)
    //   hillRock   per-tile exposed rock/cliff tint on steep faces (0..1)
    // theme: "highland" | "ridge" | "valley" | "forest" | "town" | "farmland"
    [Serializable]
    public class FmTileTheme
    {
        public string tile;
        public string theme;
        public float houses;
        public float landmarks;
        public float trees;
        public float grass;
        public float flowers;
        public float understory;
        public float palms;
        public float rocks;
        public float oaks;
        public float roadWorks;
        public float hillSteep;
        public float hillWide;
        public float hillRock;
    }

    [Serializable]
    public class FmTileThemeFile
    {
        public FmTileTheme[] tiles;
    }

    // FullMap dressing (Malico-parity look on all 24 tiles):
    //  - tile theme config (above) + deterministic per-cell hashing
    //  - HousesPack atlas houses replace a budgeted subset of hull-building
    //    prisms (same selection shared by AddFmBuildings and AddFmDressing)
    //  - BuildingFactory landmarks + rare gas_station on large footprints
    //  - per-cell textured batch mesh FmTex_{ci}_{cz} (single GO, submeshes):
    //    house atlas (URP Lit), TreesPack gradient trees / flower bushes
    //    (URP Lit), mango leaves/bark + banana (URP Lit alpha-cutout),
    //    GrassPack tufts (Karera/Lite double-sided wind, alpha=height)
    //  - vertex-coloured Props models (parked cars, stylized rocks, yard
    //    trees) merged into the cell's Lite mesh with procedural colouring
    //  - road-recovery helpers for GameManager (TryNearestRoadPoint upgrade)
    public partial class TrackBuilder
    {
        Dictionary<string, FmTileTheme> _fmThemes;
        FmTileTheme _fmThemeDefault;

        bool _fmDressReady;
        PineVariant[] _fmmHouses;
        int[] _fmmHouseTris;
        PineVariant[] _fmmBuildings;
        int[] _fmmBldTris;
        PineVariant _fmmGas;
        PineVariant[] _fmmGrass;
        PineVariant[] _fmmMangos;
        PineVariant _fmmBanana;
        PineVariant _fmmLush, _fmmRegular, _fmmBare, _fmmSmallRegular, _fmmSmallBare;
        PineVariant _fmmSpruce1, _fmmSpruce2, _fmmSpruceTiny, _fmmBushAvg;
        PineVariant _fmmFlowerRed, _fmmFlowerWhite;
        PineVariant _fmmPalm, _fmmAcacia;
        PineVariant[] _fmmOaks;
        int[] _fmmOakTris;
        int[] _fmmGrassTris;

        // Corn field plants (Downloads corn_plant.rar, CornFactory): one 1.88 m
        // stalk variant, scattered in rows inside the OSM farmland polygons
        // that FullMapFarmland classifies as corn. LOD0 only.
        // RETIRED Dec 2026: superseded by FmCornFieldCover below (row canopy
        // ground overlay + crossed-card plants across the whole field). Keep
        // this 260-tri road-frontage scatter behind the flag for reference.
        const bool FmCornPlants = false;
        const int FmCornCellTris = 240000;     // triangle budget per LOD0 cell (~920 plants, 60 FPS on Intel UHD)
        const float FmCornRowStep = 1.70f;     // metres between rows
        const float FmCornPlantStep = 1.15f;   // metres between plants in a row
        const float FmCornRoadCap = 45f;       // road distance cap for the fill order
        const int FmCornMaxCand = 20000;       // candidate cap per cell (build time guard)
        PineVariant _fmCornPlant;
        float[] _fmCornRd;                     // per-cell road distance field (6 m nodes)
        bool _fmCornFallbackLogged;
        int _fmCornTris = 260;
        long _fmCornEmittedTotal;
        int _fmCornLoggedCells;
        readonly List<FullMapFarmland.Poly> _fmCornPolys = new List<FullMapFarmland.Poly>();
        struct FmCornCand { public float x, z, yaw, scale, dist; public uint key; }
        readonly List<FmCornCand> _fmCornCand = new List<FmCornCand>(4096);

        // Corn field look (Dec 2026, user reference photos: dense tall corn with
        // golden tassel tops, straight rows, red-brown tilled soil in the gaps,
        // rows over hills). Two cheap layers in the FmTex batch:
        //  1) ground row canopy: opaque tiled quads over every corn polygon
        //     (CornFactory.GroundMat, LOD0+LOD1).
        //  2) crossed-card plants: 3 quads (6 tris) of the cutout plant sprite
        //     on the 1.725 m x 1.15 m row grid over the whole field, LOD0 only.
        const int FmCornCoverTris = 300000;    // card budget per LOD0 cell (6 tris/plant -> 50k plants)
        const int FmCornGroundTris = 90000;    // ground canopy budget per cell (2 tris/quad)
        const float FmCornGroundQuad = 4.5f;   // ground overlay quad size (m)
        const float FmCornTileM = 13.8f;       // ground texture world tile (8 rows x 1.725 m)
        const float FmCornCardH = 2.04f;       // card height at scale 1 (sprite spans 2.04 x 1.02 m)
        const int FmCornCardTris = 6;          // 3 crossed quads per plant
        readonly List<FullMapFarmland.Poly> _fmCornCoverPolys = new List<FullMapFarmland.Poly>();
        int _fmCornCoverLogs;

        // Triangle count of one grass variant (cached once; used for the grass budget).
        int GrassTris(PineVariant[] grasses, int gi)
        {
            if (_fmmGrassTris == null || _fmmGrassTris.Length != grasses.Length)
            {
                _fmmGrassTris = new int[grasses.Length];
                for (int i = 0; i < grasses.Length; i++)
                {
                    int t = 0;
                    var pv = grasses[i];
                    if (pv != null && pv.Parts != null)
                        for (int k = 0; k < pv.Parts.Length; k++)
                        {
                            var mm = pv.Parts[k].Mesh;
                            if (mm != null) t += mm.triangles.Length / 3;
                        }
                    _fmmGrassTris[i] = Mathf.Max(t, 1);
                }
            }
            return _fmmGrassTris[gi];
        }

        // Separate triangle cache for the Bermuda short-clump list (GrassTris
        // caches by list length only, so the two lists must not share it).
        int[] _fmBermudaTris;
        int BermudaTris(PineVariant[] bermuda, int gi)
        {
            if (_fmBermudaTris == null || _fmBermudaTris.Length != bermuda.Length)
            {
                _fmBermudaTris = new int[bermuda.Length];
                for (int i = 0; i < bermuda.Length; i++)
                {
                    int t = 0;
                    var pv = bermuda[i];
                    if (pv != null && pv.Parts != null)
                        for (int k = 0; k < pv.Parts.Length; k++)
                        {
                            var mm = pv.Parts[k].Mesh;
                            if (mm != null) t += mm.triangles.Length / 3;
                        }
                    _fmBermudaTris[i] = Mathf.Max(t, 1);
                }
            }
            return _fmBermudaTris[gi];
        }
        PineVariant _fmmOakBush;
        readonly Dictionary<int, int> _fmOaksByCell = new Dictionary<int, int>();
        readonly Dictionary<int, int> _fmOakBushesByCell = new Dictionary<int, int>();
        bool _fmOakLogged;
        bool _fmRoadBeltLogged;
        int _fmRoadBeltCells, _fmRoadBeltTrees, _fmRoadBeltBushes, _fmRoadBeltGrass;
        PineVariant[] _fmmCityKit;
        bool _fmCityKitLogged;
        // Urban city buildings (attached Buildings.obj / city buildings 2)
        // and diagnostic coverage counters (unique cells/quadrants).
        PineVariant[] _fmmCityBld, _fmmCityLow, _fmmCityLod;
        int[] _fmmCityBldTris, _fmmCityLowTris, _fmmCityLodTris;
        CityBuildingFactory.Entry[] _fmmCityBldMeta, _fmmCityLowMeta, _fmmCityLodMeta;
        readonly HashSet<int> _fmCityHullCells = new HashSet<int>();
        readonly HashSet<int> _fmCityPrefabCells = new HashSet<int>();
        long _fmCityHullCount;
        int _fmCityPrefabCount;
        bool _fmCityBldLogged;
        // Brand signage diagnostics: per-cell sign counts + atlas state.
        readonly Dictionary<int, int> _fmSignsByCell = new Dictionary<int, int>();
        readonly Dictionary<int, int> _fmPrefabsByCell = new Dictionary<int, int>();
        bool _fmSignLogged;
        bool _fmStreetLightLogged;
        int _fmBuildingsTagged, _fmBuildingsTotal;
        // Scratch buffers reused per cell when planning brand signage.
        readonly List<FmBldPlan> _fmSignPlans = new List<FmBldPlan>();
        readonly List<bool> _fmSignDone = new List<bool>();
        FmModel[] _fmmCars;
        FmModel _fmmCone, _fmmConeRt, _fmmConeRtBand, _fmmBarrier, _fmmFence, _fmmSideBarrier;
        FmModel[] _fmmSigns;
        FmModel[] _fmmLamps;
        FmModel[] _fmmTreeProps;
        FmModel[] _fmmRocks;
        readonly List<UnityEngine.Object> _fmDressOwned = new List<UnityEngine.Object>();

        // ---------------- tile theme config ----------------

        static string FmTileNameAt(float x, float z)
        {
            int col = Mathf.Clamp(Mathf.FloorToInt((x + 10400f) / 5200f), 0, 3);
            int row = z >= 7800f ? 0 : z >= 2600f ? 1 : z >= -2600f ? 2 : z >= -7800f ? 3 : z >= -13000f ? 4 : 5;
            return ((char)('A' + row)).ToString() + (col + 1);
        }

        FmTileTheme FmThemeOf(FmCellData d)
        {
            if (_fmThemes == null) LoadFmThemes();
            string t = FmTileNameAt((d.x0 + d.x1) * 0.5f, (d.z0 + d.z1) * 0.5f);
            if (_fmThemes.TryGetValue(t, out var th) && th != null) return th;
            return _fmThemeDefault;
        }

        void LoadFmThemes()
        {
            _fmThemes = new Dictionary<string, FmTileTheme>();
            _fmThemeDefault = new FmTileTheme
            {
                tile = "*", theme = "valley", houses = 0.35f, landmarks = 0.4f, trees = 1f,
                grass = 1f, flowers = 0.5f, understory = 1f, palms = 0.5f, rocks = 0.5f, oaks = 0.7f, roadWorks = 0.15f,
                hillSteep = 0.30f, hillWide = 0.012f, hillRock = 0.50f,
            };
            try
            {
                var ta = Resources.Load<TextAsset>("Data/fullmap_tiles");
                if (ta == null)
                {
                    Debug.LogWarning("TrackBuilder: Data/fullmap_tiles.json missing - using default FullMap theme");
                    return;
                }
                var file = JsonUtility.FromJson<FmTileThemeFile>(ta.text);
                if (file == null || file.tiles == null) return;
                foreach (var t in file.tiles)
                {
                    if (t == null || string.IsNullOrEmpty(t.tile)) continue;
                    if (string.IsNullOrEmpty(t.theme)) t.theme = "valley";
                    _fmThemes[t.tile] = t;
                }
                Debug.Log($"TrackBuilder: fullmap themes loaded ({_fmThemes.Count} tiles)");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"TrackBuilder: fullmap_tiles.json parse failed: {e.Message}");
            }
        }

        // ---------------- preload ----------------

        void InitFullMapDressing()
        {
            _fmDressReady = false;
            try
            {
                if (_fmThemes == null) LoadFmThemes();
                _fmmHouses = HousePackFactory.GetVariants();
                _fmmHouseTris = new int[_fmmHouses != null ? _fmmHouses.Length : 0];
                for (int i = 0; i < _fmmHouseTris.Length; i++) _fmmHouseTris[i] = FmVarTris(_fmmHouses[i]);
                _fmmBuildings = BuildingFactory.GetVariants();
                _fmmBldTris = new int[_fmmBuildings != null ? _fmmBuildings.Length : 0];
                for (int i = 0; i < _fmmBldTris.Length; i++) _fmmBldTris[i] = FmVarTris(_fmmBuildings[i]);
                _fmmGas = GasStationFactory.GetVariant();
                _fmmGrass = GrassPackFactory.GetVariants();
                _fmmBanana = BananaFactory.GetVariant();
                _fmmMangos = new[] { TreePackFactory.GetMango(1), TreePackFactory.GetMango(2), TreePackFactory.GetMango(3) };
                _fmmLush = TreePackFactory.Get("Tree_average_lush");
                _fmmRegular = TreePackFactory.Get("Tree_average_regular");
                _fmmBare = TreePackFactory.Get("Tree_average_bare");
                _fmmSmallRegular = TreePackFactory.Get("Tree_small_regular");
                _fmmSmallBare = TreePackFactory.Get("Tree_small_bare");
                _fmmSpruce1 = TreePackFactory.Get("Tree_Spruce_small_01");
                _fmmSpruce2 = TreePackFactory.Get("Tree_Spruce_small_02");
                _fmmSpruceTiny = TreePackFactory.Get("Tree_Spruce_tiny_01");
                _fmmBushAvg = TreePackFactory.Get("Bush_average");
                _fmmFlowerRed = TreePackFactory.Get("Flower_bush_red");
                _fmmFlowerWhite = TreePackFactory.Get("Flower_bush_white");
                _fmmPalm = TreePackFactory.GetPalm();
                _fmmAcacia = TreePackFactory.GetAcacia();
                OakFactory.EnsureLoaded();
                _fmmOaks = OakFactory.Trees();
                FullMapFarmland.EnsureLoaded(); // field data for the crop terrain colours
                if (FmCornPlants)
                {
                    _fmCornPlant = CornFactory.GetVariant();
                    if (_fmCornPlant != null && _fmCornPlant.Parts != null && _fmCornPlant.Parts.Length > 0 && _fmCornPlant.Parts[0].Mesh != null)
                        _fmCornTris = Mathf.Max(1, _fmCornPlant.Parts[0].Mesh.triangles.Length / 3);
                }
                _fmmOakTris = OakFactory.TreeTris();
                _fmmOakBush = OakFactory.Bush();
                _fmmCityKit = CityKitFactory.GetVariants();
                CityBuildingFactory.EnsureLoaded();
                _fmmCityBld = CityBuildingFactory.CityVariants();
                _fmmCityBldTris = CityBuildingFactory.CityTris();
                _fmmCityBldMeta = CityBuildingFactory.CityMeta();
                _fmmCityLow = CityBuildingFactory.LowRiseVariants();
                _fmmCityLowTris = CityBuildingFactory.LowRiseTris();
                _fmmCityLowMeta = CityBuildingFactory.LowRiseMeta();
                _fmmCityLod = CityBuildingFactory.LowRiseLodVariants();
                _fmmCityLodTris = CityBuildingFactory.LowRiseLodTris();
                _fmmCityLodMeta = CityBuildingFactory.LowRiseLodMeta();
                BrandSignAtlas.EnsureLoaded();
                Debug.Log($"TrackBuilder: brand sign atlas rects={BrandSignAtlas.RectCount} brands={BrandSignAtlas.BrandCount}");

                _fmmCars = new[]
                {
                    FmLoadModel("Models/Props/sedan"), FmLoadModel("Models/Props/suv"),
                    FmLoadModel("Models/Props/van"), FmLoadModel("Models/Props/truck"),
                    FmLoadModel("Models/Props/delivery"), FmLoadModel("Models/Props/hatchback-sports"),
                };
                _fmmCone = FmLoadModel("Models/Props/construction-cone");
                _fmmBarrier = FmLoadModel("Models/Props/construction-barrier");
                _fmmFence = FmLoadModel("Models/Props/construction-fence");
                _fmmSideBarrier = FmLoadModel("Models/Props/road-side-barrier");
                _fmmConeRt = FmLoadModel("Models/Props/roadtool-cone");
                _fmmConeRtBand = FmLoadModel("Models/Props/roadtool-cone-band");
                _fmmSigns = new[]
                {
                    FmLoadModel("Models/Props/road-sign-stop"),
                    FmLoadModel("Models/Props/road-sign-street"),
                    FmLoadModel("Models/Props/road-sign-warning"),
                };
                _fmmLamps = new[]
                {
                    FmLoadModel("Models/Props/light-curved"),
                    FmLoadModel("Models/Props/light-square"),
                };
                _fmmTreeProps = new[]
                {
                    FmLoadModel("Models/Props/tree_default"), FmLoadModel("Models/Props/tree_fat"),
                    FmLoadModel("Models/Props/tree_oak"), FmLoadModel("Models/Props/tree_palm"),
                    FmLoadModel("Models/Props/tree_palmBend"), FmLoadModel("Models/Props/tree_palmTall"),
                    FmLoadModel("Models/Props/tree_simple"), FmLoadModel("Models/Props/tree_tall"),
                };
                var rocks = new List<FmModel>();
                foreach (var nm in new[]
                {
                    "rock_largeA", "rock_largeB", "rock_largeC", "rock_smallA", "rock_smallB", "rock_smallC",
                    "stylized-rock-01", "stylized-rock-02", "stylized-rock-03", "stylized-rock-04",
                    "stylized-rock-05", "stylized-rock-06", "stylized-rock-07", "stylized-rock-08",
                    "stylized-rock-09", "stylized-rock-10", "stylized-rock-11",
                })
                {
                    var m = FmLoadModel("Models/Props/" + nm);
                    if (m != null) rocks.Add(m);
                }
                _fmmRocks = rocks.ToArray();
                int carsOk = 0;
                if (_fmmCars != null) foreach (var c in _fmmCars) if (c != null) carsOk++;
                Debug.Log($"TrackBuilder: fullmap dressing ready houses={(_fmmHouses != null ? _fmmHouses.Length : 0)} " +
                          $"buildings={(_fmmBuildings != null ? _fmmBuildings.Length : 0)} grass={(_fmmGrass != null ? _fmmGrass.Length : 0)} " +
                          $"cars={carsOk}/6 rocks={_fmmRocks.Length} props={( _fmmTreeProps != null ? _fmmTreeProps.Length : 0)}");
                _fmDressReady = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"TrackBuilder: fullmap dressing init failed: {e.Message}");
                _fmDressReady = false;
            }
        }

        static int FmVarTris(PineVariant v)
        {
            if (v == null || v.Parts == null) return 0;
            int n = 0;
            foreach (var p in v.Parts)
            {
                if (p == null || p.Mesh == null) continue;
                int smc = p.Mesh.subMeshCount;
                for (int s = 0; s < smc; s++) n += (int)(p.Mesh.GetIndexCount(s) / 3);
            }
            return n;
        }

        // ---------------- robust runtime model loader (bakes child transforms) ----------------

        sealed class FmModel
        {
            public Vector3[] V;
            public Vector3[] N;
            public int[] PartStart; // triangle index start per part
            public int[] PartEnd;
            public int[] PartVertStart;
            public int[] PartVertEnd;
            public Vector3 Size;
            public int Tris;
        }

        sealed class FmModelBuild
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<int> t = new List<int>();
            public readonly List<int> pStart = new List<int>();
            public readonly List<int> pEnd = new List<int>();
            public readonly List<int> pvStart = new List<int>();
            public readonly List<int> pvEnd = new List<int>();
        }

        FmModel FmLoadModel(string path)
        {
            var prefab = Resources.Load<GameObject>(path);
            if (prefab == null) return null;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            if (mfs == null || mfs.Length == 0) return null;
            var invRoot = prefab.transform.worldToLocalMatrix;
            // pass 1: union bounds in prefab-root space
            bool any = false;
            Vector3 mn = new Vector3(1e9f, 1e9f, 1e9f), mx = new Vector3(-1e9f, -1e9f, -1e9f);
            var mats = new List<Matrix4x4>();
            var meshes = new List<Mesh>();
            foreach (var mf in mfs)
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0) continue;
                var mtx = invRoot * mf.transform.localToWorldMatrix;
                var vs = mesh.vertices;
                for (int i = 0; i < vs.Length; i++)
                {
                    var p = mtx.MultiplyPoint3x4(vs[i]);
                    if (p.x < mn.x) mn.x = p.x; if (p.y < mn.y) mn.y = p.y; if (p.z < mn.z) mn.z = p.z;
                    if (p.x > mx.x) mx.x = p.x; if (p.y > mx.y) mx.y = p.y; if (p.z > mx.z) mx.z = p.z;
                }
                meshes.Add(mesh); mats.Add(mtx); any = true;
            }
            if (!any) return null;
            var off = new Vector3(-(mn.x + mx.x) * 0.5f, -mn.y, -(mn.z + mx.z) * 0.5f);
            var normMtx = new List<Matrix4x4>();
            foreach (var m in mats) normMtx.Add(m.inverse.transpose);
            var bld = new FmModelBuild();
            for (int mi = 0; mi < meshes.Count; mi++)
            {
                var mesh = meshes[mi];
                var mtx = mats[mi];
                var nm = normMtx[mi];
                var vs = mesh.vertices;
                var ns = mesh.normals;
                int baseV = bld.v.Count;
                for (int i = 0; i < vs.Length; i++)
                {
                    bld.v.Add(mtx.MultiplyPoint3x4(vs[i]) + off);
                    Vector3 nn = ns != null && ns.Length == vs.Length ? nm.MultiplyVector(ns[i]) : Vector3.up;
                    bld.n.Add(nn.sqrMagnitude > 1e-8f ? nn.normalized : Vector3.up);
                }
                var tris = mesh.triangles;
                int ts = bld.t.Count;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    bld.t.Add(baseV + tris[i]); bld.t.Add(baseV + tris[i + 1]); bld.t.Add(baseV + tris[i + 2]);
                }
                bld.pStart.Add(ts); bld.pEnd.Add(bld.t.Count);
                bld.pvStart.Add(baseV); bld.pvEnd.Add(bld.v.Count);
            }
            var mdl = new FmModel
            {
                V = bld.v.ToArray(), N = bld.n.ToArray(),
                PartStart = bld.pStart.ToArray(), PartEnd = bld.pEnd.ToArray(),
                PartVertStart = bld.pvStart.ToArray(), PartVertEnd = bld.pvEnd.ToArray(),
                Size = new Vector3(mx.x - mn.x, mx.y - mn.y, mx.z - mn.z),
                Tris = bld.t.Count / 3,
            };
            // store triangle indices in PartStart/PartEnd semantics: PartStart[a]/PartEnd[a]
            // index into bld.t which we keep packed in _fmModelTris via closure below.
            _fmmTriStore.Add(mdl, bld.t.ToArray());
            return mdl;
        }

        readonly Dictionary<FmModel, int[]> _fmmTriStore = new Dictionary<FmModel, int[]>();

        // ---------------- textured per-cell batch ----------------

        sealed class FmTexSlot
        {
            public Material Mat;
            public readonly List<Vector3> V = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Vector2> Uv = new List<Vector2>();
            public readonly List<Color32> C = new List<Color32>();
            public readonly List<int> T = new List<int>();
        }

        // Per-cell ground cover mesh (Karera/Ground): world XZ in UV0, surface
        // weights in UV1 (x forest, y mud), sqrt-encoded target tone in the
        // vertex colour. Kept out of the FmTex batch so the heavy grass/cover
        // vertex stream does not pay for an extra UV channel.
        sealed class FmGroundBatch
        {
            public readonly List<Vector3> V = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Vector2> Uv = new List<Vector2>();
            public readonly List<Vector2> Uv2 = new List<Vector2>();
            public readonly List<Color32> C = new List<Color32>();
            public readonly List<int> T = new List<int>();
            public static Color32 Enc(Color c)
            {
                return new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(c.r)) * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(c.g)) * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(c.b)) * 255f), 0, 255), 255);
            }
            public void AddVert(float x, float y, float z, Vector2 w, Color32 enc)
            {
                V.Add(new Vector3(x, y, z));
                N.Add(Vector3.up);
                Uv.Add(new Vector2(x, z));
                Uv2.Add(w);
                C.Add(enc);
            }
        }

        static FmTexSlot FmTexSlotFor(List<FmTexSlot> batch, Material m)
        {
            for (int i = 0; i < batch.Count; i++) if (ReferenceEquals(batch[i].Mat, m)) return batch[i];
            var s = new FmTexSlot { Mat = m };
            batch.Add(s);
            return s;
        }

        // Merges one submesh-aware mesh into the material-keyed batch.
        // tintA/tintB: numeric byte colour; grassWind bakes vertex-colour
        // alpha = blade-height weight (Karera/Lite wind) and rgb = brightness.
        void FmTexAddMesh(List<FmTexSlot> batch, Mesh mesh, Matrix4x4 mtx, Material[] mats, Color32 tint, bool grassWind, float alphaBase = 0f, float alphaAdd = 1f)
        {
            if (mesh == null || mats == null || mats.Length == 0) return;
            var vs = mesh.vertices;
            var ns = mesh.normals;
            var uvs = mesh.uv;
            if (vs == null || vs.Length == 0) return;
            int smc = mesh.subMeshCount;
            int[] map = null;
            for (int si = 0; si < smc; si++)
            {
                var mat = mats[Mathf.Min(si, mats.Length - 1)];
                if (mat == null) continue;
                var idx = mesh.GetIndices(si, false);
                if (idx == null || idx.Length < 3) continue;
                var slot = FmTexSlotFor(batch, mat);
                if (map == null) { map = new int[vs.Length]; for (int i = 0; i < map.Length; i++) map[i] = -1; }
                int baseIdx = slot.V.Count;
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        int oi = idx[i + k];
                        int ni = map[oi];
                        if (ni < 0)
                        {
                            ni = slot.V.Count - baseIdx;
                            map[oi] = ni;
                            Vector3 lv = vs[oi];
                            slot.V.Add(mtx.MultiplyPoint3x4(lv));
                            Vector3 nn = ns != null && ns.Length == vs.Length ? mtx.MultiplyVector(ns[oi]) : Vector3.up;
                            slot.N.Add(nn.sqrMagnitude > 1e-8f ? nn.normalized : Vector3.up);
                            slot.Uv.Add(uvs != null && uvs.Length == vs.Length ? uvs[oi] : Vector2.zero);
                            if (grassWind)
                            {
                                float a = Mathf.Clamp01(alphaBase + alphaAdd * lv.y);
                                slot.C.Add(new Color32(tint.r, tint.g, tint.b, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255)));
                            }
                            else slot.C.Add(tint);
                        }
                        slot.T.Add(baseIdx + ni);
                    }
                }
                // keep map valid only within this submesh: reset touched entries
                for (int i = 0; i < idx.Length; i++) map[idx[i]] = -1;
            }
        }

        void FmTexAddVariant(List<FmTexSlot> batch, PineVariant var, Vector3 pos, float yawDeg, Vector3 scale, Color32 tint, bool grassWind = false)
        {
            if (var == null || var.Parts == null) return;
            var rot = Quaternion.Euler(0f, yawDeg, 0f);
            var mtx = Matrix4x4.TRS(pos, rot, scale);
            float invH = 1f / Mathf.Max(var.Height, 0.05f);
            for (int p = 0; p < var.Parts.Length; p++)
            {
                var part = var.Parts[p];
                if (part == null || part.Mesh == null) continue;
                FmTexAddMesh(batch, part.Mesh, mtx, part.Materials, tint, grassWind, 0f, invH);
            }
        }

        // Fast flat-cached emitter for the heavy oak tree meshes: per-submesh
        // compact vertex/normal/uv/index arrays are extracted once and reused
        // for every instance, avoiding per-tree Mesh array allocations and
        // only copying vertices actually referenced by each submesh.
        sealed class FmFlatSub
        {
            public Vector3[] V;
            public Vector3[] N;
            public Vector2[] Uv;
            public int[] T;
            public Material Mat;
        }
        sealed class FmFlatVariant
        {
            public List<FmFlatSub> Subs = new List<FmFlatSub>();
        }
        readonly Dictionary<PineVariant, FmFlatVariant> _fmOakFlatCache = new Dictionary<PineVariant, FmFlatVariant>();

        FmFlatVariant FmOakFlat(PineVariant var)
        {
            FmFlatVariant fv;
            if (_fmOakFlatCache.TryGetValue(var, out fv)) return fv;
            fv = new FmFlatVariant();
            for (int p = 0; p < var.Parts.Length; p++)
            {
                var part = var.Parts[p];
                if (part == null || part.Mesh == null || part.Materials == null) continue;
                var m = part.Mesh;
                var vs = m.vertices;
                var ns = m.normals;
                var uvs = m.uv;
                if (ns == null || ns.Length != vs.Length) ns = new Vector3[vs.Length];
                if (uvs == null || uvs.Length != vs.Length) uvs = new Vector2[vs.Length];
                int smc = Mathf.Max(1, m.subMeshCount);
                var map = new int[vs.Length];
                for (int si = 0; si < smc; si++)
                {
                    var idx = m.GetIndices(si, false);
                    if (idx == null || idx.Length < 3) continue;
                    for (int i = 0; i < map.Length; i++) map[i] = -1;
                    var cv = new List<Vector3>(idx.Length / 2);
                    var cn = new List<Vector3>(idx.Length / 2);
                    var cu = new List<Vector2>(idx.Length / 2);
                    var ct = new int[idx.Length];
                    for (int k = 0; k < idx.Length; k++)
                    {
                        int oi = idx[k];
                        int ni = map[oi];
                        if (ni < 0)
                        {
                            ni = cv.Count;
                            map[oi] = ni;
                            cv.Add(vs[oi]); cn.Add(ns[oi]); cu.Add(uvs[oi]);
                        }
                        ct[k] = ni;
                    }
                    fv.Subs.Add(new FmFlatSub
                    {
                        V = cv.ToArray(), N = cn.ToArray(), Uv = cu.ToArray(), T = ct,
                        Mat = part.Materials[Mathf.Min(si, part.Materials.Length - 1)]
                    });
                }
            }
            _fmOakFlatCache[var] = fv;
            return fv;
        }

        // grassWind=true bakes vertex-colour alpha = blade-height weight
        // (local y / variant height, 0 at root, 1 at tip) so the Karera/Lite
        // wind, the far-distance fold and the car push only move the tips.
        void FmTexAddOak(List<FmTexSlot> batch, PineVariant var, Vector3 pos, float yawDeg, Vector3 scale, Color32 tint, bool grassWind = false, Material matOverride = null)
        {
            if (var == null || var.Parts == null) return;
            var fv = FmOakFlat(var);
            var rot = Quaternion.Euler(0f, yawDeg, 0f);
            var mtx = Matrix4x4.TRS(pos, rot, scale);
            float invH = 1f / Mathf.Max(var.Height, 0.05f);
            for (int s = 0; s < fv.Subs.Count; s++)
            {
                var sub = fv.Subs[s];
                if ((sub.Mat == null && matOverride == null) || sub.V.Length == 0) continue;
                var slot = FmTexSlotFor(batch, matOverride != null ? matOverride : sub.Mat);
                int b = slot.V.Count;
                for (int i = 0; i < sub.V.Length; i++)
                {
                    slot.V.Add(mtx.MultiplyPoint3x4(sub.V[i]));
                    slot.N.Add(rot * sub.N[i]);
                    slot.Uv.Add(sub.Uv[i]);
                    if (grassWind)
                    {
                        float a = Mathf.Clamp01(sub.V[i].y * invH);
                        slot.C.Add(new Color32(tint.r, tint.g, tint.b, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255)));
                    }
                    else slot.C.Add(tint);
                }
                for (int k = 0; k < sub.T.Length; k++) slot.T.Add(b + sub.T[k]);
            }
        }

        Mesh FmBuildBatchMesh(List<FmTexSlot> batch, string name, out Material[] mats)
        {
            mats = null;
            if (batch == null || batch.Count == 0) return null;
            var mesh = new Mesh { name = name };
            long totalV = 0;
            for (int i = 0; i < batch.Count; i++) totalV += batch[i].V.Count;
            mesh.indexFormat = totalV > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            var allV = new List<Vector3>((int)totalV);
            var allN = new List<Vector3>((int)totalV);
            var allUv = new List<Vector2>((int)totalV);
            var allC = new List<Color32>((int)totalV);
            mats = new Material[batch.Count];
            var trisList = new List<int[]>(batch.Count);
            for (int i = 0; i < batch.Count; i++)
            {
                var s = batch[i];
                mats[i] = s.Mat;
                int baseV = allV.Count;
                allV.AddRange(s.V); allN.AddRange(s.N); allUv.AddRange(s.Uv); allC.AddRange(s.C);
                var t = s.T.ToArray();
                for (int k = 0; k < t.Length; k++) t[k] += baseV;
                trisList.Add(t);
            }
            mesh.subMeshCount = batch.Count;
            mesh.SetVertices(allV);
            mesh.SetNormals(allN);
            mesh.SetUVs(0, allUv);
            mesh.SetColors(allC);
            for (int i = 0; i < batch.Count; i++) mesh.SetTriangles(trisList[i], i);
            mesh.RecalculateBounds();
            // Release the CPU-side copy: the merged mesh is never read back,
            // and on the shared-memory Intel UHD every kept copy costs
            // bandwidth. KeepIsReadable=false also lets Unity drop the buffer.
            mesh.UploadMeshData(true);
            return mesh;
        }

        GameObject FmSpawnBatchGo(string name, Mesh mesh, Material[] mats, int lod)
        {
            var go = new GameObject(name);
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = lod == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return go;
        }

        void FmTexFinish(FmCell cell, FmCellData d, List<FmTexSlot> batch, int lod)
        {
            var mesh = FmBuildBatchMesh(batch, $"FmTex_{d.ci}_{d.cz}_L{lod}", out var mats);
            if (mesh == null) return;
            cell.texMesh = mesh;
            cell.texGo = FmSpawnBatchGo($"FmTex_{d.ci}_{d.cz}", mesh, mats, lod);
        }

        // Spawns the per-cell ground cover mesh (Karera/Ground material). Never
        // casts shadows (terrain already does) so the lifted overlay cannot
        // shadow or z-fight the terrain beneath it.
        void FmFinishGround(FmCell cell, FmCellData d, FmGroundBatch gb, int lod)
        {
            if (gb == null || gb.V.Count == 0) return;
            var mat = BermudaFactory.GroundMat();
            if (mat == null) return;
            var mesh = new Mesh { name = $"FmGround_{d.ci}_{d.cz}_L{lod}" };
            mesh.indexFormat = gb.V.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(gb.V);
            mesh.SetNormals(gb.N);
            mesh.SetUVs(0, gb.Uv);
            mesh.SetUVs(1, gb.Uv2);
            mesh.SetColors(gb.C);
            mesh.SetTriangles(gb.T, 0);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            var go = FmSpawnBatchGo($"FmGround_{d.ci}_{d.cz}", mesh, new[] { mat }, lod);
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null) { mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = true; }
            cell.groundGo = go;
            cell.groundMesh = mesh;
        }

        // Surface blend weights for Karera/Ground: x = forest floor (OSM forest
        // polygons, the same land cover Google Maps shows dark green), y =
        // bare / wet earth (steep faces, tilled plain farmland, a little on
        // paddy bunds). Smooth per vertex, so there are no square patches.
        static Vector2 FmGroundWeights(float x, float z, float ny)
        {
            float wf = 0f, wm = 0f;
            if (FullMapForests.PolyCount > 0)
            {
                float f = FullMapForests.WeightSoftAt(x, z);
                if (f > 0f) wf = Mathf.Clamp01(0.25f + 0.65f * f);
            }
            float steep = 1f - Mathf.SmoothStep(0.74f, 0.95f, ny);
            wm = steep * 0.85f;
            if (FullMapFarmland.PolyCount > 0)
            {
                int k = FullMapFarmland.KindAt(x, z);
                if (k >= 0)
                {
                    if (k == FullMapFarmland.CornKind) wm = Mathf.Max(wm, 0.60f);
                    else if (k == FullMapFarmland.PaddyKind) wm = Mathf.Max(wm, 0.12f);
                    else wm = Mathf.Max(wm, 0.50f);
                    wf *= 0.30f; // crop fields override the forest floor layer
                }
            }
            return new Vector2(wf, wm);
        }

        // ---------------- grass corridor: road-distance field + masks ----------------
        // One distance-to-road field d(x,z) (XZ metres to the nearest road-top
        // triangle) drives both grass layers: the continuous corridor ground mat
        // (FmGrassGround) and the blade density curve (FmEmitBeltGrass +
        // FmGrassChunkShares). 2.5 m grid (260x260 squares, 261x261 nodes for a
        // 650 m cell; cell origins are multiples of 650 so nodes are globally
        // world aligned). Built on an extended grid with a 44-node (~110 m)
        // halo from the 3x3 neighbour merged roadTop (triangles are bucketed by
        // centroid, so border-crossing roads live in the neighbour cell), then
        // cached as bytes at 0.5 m steps on FmCellData.grassDist (clamped 255 =
        // 127.5 m, beyond every Rmax query).
        const float FmGrassDistStep = 2.5f;
        const int FmGrassDistN = 260;
        const int FmGrassDistSide = FmGrassDistN + 1;
        const int FmGrassDistHalo = 44;
        const int FmGrassDistExt = FmGrassDistSide + FmGrassDistHalo * 2; // 349
        const float FmGrassDistByteM = 0.5f;

        // Flat shoulder apron beside the road (same formula as AddSkirtEdge /
        // FullMapMapStyle.VisualWidthScale). Blades start just outside it; the
        // ground mat is tucked 0.5 m under its outer edge (bench-conformed
        // terrain sits ~0.12 m below the apron, so the tucked strip is hidden).
        const float FmGrassApronW = 3.6f * FullMapMapStyle.VisualWidthScale;
        const float FmGrassBladeClear = FmGrassApronW + 0.10f;
        const float FmGrassMatInner = FmGrassApronW - 0.50f;

        // Land-cover mask grid (10 m nodes, bilinear): how much of the blade
        // density a spot gets. Crops (corn / paddy) zero it, plain farmland
        // thins it, forest edges get the densest beyond-grass.
        const float FmGrassMaskStep = 10f;
        const int FmGrassMaskN = 65;
        const int FmGrassMaskSide = FmGrassMaskN + 1;

        // Corridor mat look: corridor turf target (linear, slightly brighter /
        // lusher than the lowland terrain palette), feathered to the drawn
        // terrain colour near the outer contour. Texture is the 6 m world-tiled
        // grass_turf.jpg (mean linear BermudaFactory.GroundTexMeanLinear).
        static readonly Color FmGrassTurfA = new Color(0.074f, 0.148f, 0.043f);
        static readonly Color FmGrassTurfB = new Color(0.100f, 0.184f, 0.055f);
        const float FmGrassMatFeatherM = 6f;
        const float FmGrassMatLift = 0.055f;
        // Dense town / city cores skip the mat (concrete kerbs, plazas and building
        // pads own the ground there). 80 OSM hulls per 650 m cell = the existing
        // "city" tier used for signs and tree spacing; the old >= 5 urban flag
        // (FmUrbanMinHulls) would skip almost every village valley cell.
        const int FmGrassMatSkipHulls = 80;
        int _fmGrassGroundLogs;

        static float FmGrassLandMaskAt(float x, float z)
        {
            if (FullMapFarmland.PolyCount > 0)
            {
                int k = FullMapFarmland.KindAt(x, z);
                if (k == FullMapFarmland.CornKind || k == FullMapFarmland.PaddyKind) return 0f;
                if (k >= 0) return 0.35f; // plain farmland: thinner, not bare
            }
            return 0.55f + 0.45f * FullMapForests.WeightAt(x, z);
        }

        static float[] FmGrassBuildMaskGrid(FmCellData d)
        {
            var m = new float[FmGrassMaskSide * FmGrassMaskSide];
            for (int j = 0; j <= FmGrassMaskN; j++)
            {
                float z = d.z0 + j * FmGrassMaskStep;
                int row = j * FmGrassMaskSide;
                for (int i = 0; i <= FmGrassMaskN; i++)
                    m[row + i] = FmGrassLandMaskAt(d.x0 + i * FmGrassMaskStep, z);
            }
            return m;
        }

        static float FmGrassMaskAt(float[] m, float x0, float z0, float x, float z)
        {
            float fx = (x - x0) * (1f / FmGrassMaskStep), fz = (z - z0) * (1f / FmGrassMaskStep);
            if (fx < 0f) fx = 0f; else if (fx > FmGrassMaskN) fx = FmGrassMaskN;
            if (fz < 0f) fz = 0f; else if (fz > FmGrassMaskN) fz = FmGrassMaskN;
            int ix = (int)fx, iz = (int)fz;
            if (ix >= FmGrassMaskN) ix = FmGrassMaskN - 1;
            if (iz >= FmGrassMaskN) iz = FmGrassMaskN - 1;
            float tx = fx - ix, tz = fz - iz;
            int o = iz * FmGrassMaskSide + ix;
            float a = m[o], b = m[o + 1], c = m[o + FmGrassMaskSide], e = m[o + FmGrassMaskSide + 1];
            float top = a + (b - a) * tx, bot = c + (e - c) * tx;
            return top + (bot - top) * tz;
        }

        // Builds (once per cell) the cached road-distance bytes. Seeds = exact
        // point-triangle distances at the nodes within ~2 nodes of every road
        // triangle of the 3x3 merged roadTop, then two chamfer passes
        // (w = 2.5, 3.5355) fill the rest of the halo grid.
        void FmEnsureGrassDist(FmCellData d)
        {
            if (d.grassDist != null) return;
            var merged = new List<float>(d.roadTop != null ? d.roadTop.Count * 5 : 64);
            if (d.roadTop != null) merged.AddRange(d.roadTop);
            if (_fmCellData != null && d.ci >= 0 && d.ci < FM_COLS && d.cz >= 0 && d.cz < FM_ROWS)
            {
                for (int dz = -1; dz <= 1; dz++)
                for (int di = -1; di <= 1; di++)
                {
                    if (di == 0 && dz == 0) continue;
                    int ni = d.ci + di, nz = d.cz + dz;
                    if (ni < 0 || ni >= FM_COLS || nz < 0 || nz >= FM_ROWS) continue;
                    var nd = _fmCellData[nz * FM_COLS + ni];
                    if (nd != null && nd.roadTop != null && nd.roadTop.Count >= 9) merged.AddRange(nd.roadTop);
                }
            }
            int triN = merged.Count / 9;
            var bytes = new byte[FmGrassDistSide * FmGrassDistSide];
            if (triN <= 0)
            {
                for (int i = 0; i < bytes.Length; i++) bytes[i] = 255;
                d.grassDist = bytes;
                return;
            }
            const int E = FmGrassDistExt;
            const float Inf = 1e9f;
            const float SeedPad = 4.6f;
            var dist = new float[E * E];
            for (int i = 0; i < dist.Length; i++) dist[i] = Inf;
            float gx0 = d.x0 - FmGrassDistHalo * FmGrassDistStep;
            float gz0 = d.z0 - FmGrassDistHalo * FmGrassDistStep;
            for (int ti = 0; ti < triN; ti++)
            {
                int o = ti * 9;
                float ax = merged[o], az = merged[o + 2];
                float bx = merged[o + 3], bz = merged[o + 5];
                float cx = merged[o + 6], cz = merged[o + 8];
                float mnx = Mathf.Min(ax, Mathf.Min(bx, cx)) - SeedPad, mxx = Mathf.Max(ax, Mathf.Max(bx, cx)) + SeedPad;
                float mnz = Mathf.Min(az, Mathf.Min(bz, cz)) - SeedPad, mxz = Mathf.Max(az, Mathf.Max(bz, cz)) + SeedPad;
                int ia = Mathf.Clamp(Mathf.CeilToInt((mnx - gx0) / FmGrassDistStep), 0, E - 1);
                int ib = Mathf.Clamp(Mathf.FloorToInt((mxx - gx0) / FmGrassDistStep), 0, E - 1);
                int ja = Mathf.Clamp(Mathf.CeilToInt((mnz - gz0) / FmGrassDistStep), 0, E - 1);
                int jb = Mathf.Clamp(Mathf.FloorToInt((mxz - gz0) / FmGrassDistStep), 0, E - 1);
                for (int j = ja; j <= jb; j++)
                {
                    float pz = gz0 + j * FmGrassDistStep;
                    int row = j * E;
                    for (int i = ia; i <= ib; i++)
                    {
                        float px = gx0 + i * FmGrassDistStep;
                        float d2 = FmPointTriDist2XZ(new Vector2(px, pz), ax, az, bx, bz, cx, cz);
                        if (d2 < dist[row + i]) dist[row + i] = d2;
                    }
                }
            }
            for (int i = 0; i < dist.Length; i++)
                if (dist[i] < Inf) dist[i] = Mathf.Sqrt(dist[i]);
            const float wD = FmGrassDistStep, wDiag = FmGrassDistStep * 1.41421356f;
            for (int j = 0; j < E; j++)
            {
                int row = j * E, prow = row - E;
                for (int i = 0; i < E; i++)
                {
                    float v = dist[row + i];
                    if (i > 0) { float t = dist[row + i - 1] + wD; if (t < v) v = t; }
                    if (j > 0)
                    {
                        float t = dist[prow + i] + wD; if (t < v) v = t;
                        if (i > 0) { t = dist[prow + i - 1] + wDiag; if (t < v) v = t; }
                        if (i < E - 1) { t = dist[prow + i + 1] + wDiag; if (t < v) v = t; }
                    }
                    dist[row + i] = v;
                }
            }
            for (int j = E - 1; j >= 0; j--)
            {
                int row = j * E, nrow = row + E;
                for (int i = E - 1; i >= 0; i--)
                {
                    float v = dist[row + i];
                    if (i < E - 1) { float t = dist[row + i + 1] + wD; if (t < v) v = t; }
                    if (j < E - 1)
                    {
                        float t = dist[nrow + i] + wD; if (t < v) v = t;
                        if (i < E - 1) { t = dist[nrow + i + 1] + wDiag; if (t < v) v = t; }
                        if (i > 0) { t = dist[nrow + i - 1] + wDiag; if (t < v) v = t; }
                    }
                    dist[row + i] = v;
                }
            }
            int hOff = FmGrassDistHalo;
            for (int j = 0; j < FmGrassDistSide; j++)
            {
                int src = (j + hOff) * E + hOff;
                int dst = j * FmGrassDistSide;
                for (int i = 0; i < FmGrassDistSide; i++)
                {
                    int b = Mathf.RoundToInt(dist[src + i] / FmGrassDistByteM);
                    bytes[dst + i] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                }
            }
            d.grassDist = bytes;
        }

        // Bilinear road distance (m) from the cached byte grid; 127.5 m where
        // no road is within the halo.
        static float FmGrassDistM(byte[] g, float x0, float z0, float x, float z)
        {
            float fx = (x - x0) * (1f / FmGrassDistStep), fz = (z - z0) * (1f / FmGrassDistStep);
            if (fx < 0f) fx = 0f; else if (fx > FmGrassDistN) fx = FmGrassDistN;
            if (fz < 0f) fz = 0f; else if (fz > FmGrassDistN) fz = FmGrassDistN;
            int ix = (int)fx, iz = (int)fz;
            if (ix >= FmGrassDistN) ix = FmGrassDistN - 1;
            if (iz >= FmGrassDistN) iz = FmGrassDistN - 1;
            float tx = fx - ix, tz = fz - iz;
            int o = iz * FmGrassDistSide + ix;
            float a = g[o], b = g[o + 1], c = g[o + FmGrassDistSide], e = g[o + FmGrassDistSide + 1];
            float top = a + (b - a) * tx, bot = c + (e - c) * tx;
            return (top + (bot - top) * tz) * FmGrassDistByteM;
        }

        float FmGrassDistM(FmCellData d, float x, float z)
        {
            FmEnsureGrassDist(d);
            return FmGrassDistM(d.grassDist, d.x0, d.z0, x, z);
        }

        // Blade density curve rho(d) (0..1) for a corridor half-width
        // corridorW and beyond reach rmax:
        //   clear .. 8 m        : 1.00 (verge)
        //   8 .. corridorW      : 1.00 -> 0.65 smooth (roadside field)
        //   corridorW .. rmax   : 0.65 -> 0.00 smooth (beyond the roadside)
        static float FmGrassRho(float d, float clear, float corridorW, float rmax)
        {
            if (d < clear) return 0f;
            if (d <= 8f) return 1f;
            if (d <= corridorW)
                return Mathf.Lerp(1f, 0.65f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, corridorW, d)));
            // Open land beyond the roadside keeps a thin, even cover all the
            // way to the cell edge (never zero), so no ground is left empty.
            return Mathf.Max(0.30f, 0.65f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(corridorW, rmax, d))));
        }

        // Beyond-ring reach per tier (metres past corridorW).
        static float FmGrassRMaxFor(int tier, float corridorW)
            => corridorW + (tier >= 2 ? 70f : tier == 1 ? 45f : 25f);

        // Cheap pre-queue test: does any walkable point of this cell fall in
        // the blade band (clear .. rmax) with a non-zero land mask? The 3x3
        // merged distance field means cells with no road of their own still
        // return true when a neighbour road is within rmax. Sampled every 10 m
        // (stride 4 nodes); the real emission re-tests every candidate.
        bool FmGrassCellHasRoad(FmCellData d, int tier, float corridorW)
        {
            FmEnsureGrassDist(d);
            var g = d.grassDist;
            if (g == null) return false;
            float clear = FmGrassBladeClear;
            float rmax = FmGrassRMaxFor(tier, Mathf.Max(corridorW, 8f));
            for (int j = 0; j <= FmGrassDistN; j += 4)
            {
                int row = j * FmGrassDistSide;
                float z = d.z0 + j * FmGrassDistStep;
                for (int i = 0; i <= FmGrassDistN; i += 4)
                {
                    float dd = g[row + i] * FmGrassDistByteM;
                    if (dd < clear || dd > rmax) continue;
                    if (FmGrassLandMaskAt(d.x0 + i * FmGrassDistStep, z) > 0.01f) return true;
                }
            }
            return false;
        }

        // ---------------- corridor ground mat (Layer A) ----------------
        // Continuous opaque turf ribbon d in [matInner, corridorW] built as the
        // contour band of the road-distance field: every 2.5 m world square in
        // the band is clipped (Sutherland-Hodgman against d >= inner and
        // d <= outer) and emitted as a fan. World-tiled grass_turf.jpg, normal
        // up, 1.0x coverage (junction overlaps only), vertex colour = corridor
        // turf target / texture mean, feathered over the outer 6 m to the
        // drawn LOD0 terrain vertex colour so the contour dissolves into the
        // terrain instead of ending on a hard edge. Skips urban cores, water,
        // corn / paddy polygons and steep ground.
        void FmGrassGround(FmGroundBatch gb, FmCellData d, float[] gh, int n, float spanX, float spanZ,
            float x0, float z0, List<Color32> terrCol, float corridorW)
        {
            if (BermudaFactory.GroundMat() == null || gb == null) return;
            FmEnsureGrassDist(d);
            var dist = d.grassDist;
            float invX = n / spanX, invZ = n / spanZ;
            float CellY(float x, float z) => gh != null ? FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ) : FmHeightAt(x, z);
            float NyAt(float x, float z)
            {
                float hx1 = CellY(x + 3f, z), hx0 = CellY(x - 3f, z);
                float hz1 = CellY(x, z + 3f), hz0 = CellY(x, z - 3f);
                return new Vector3(-(hx1 - hx0) / 6f, 1f, -(hz1 - hz0) / 6f).normalized.y;
            }
            int side = n + 1;
            bool hasTerrCol = terrCol != null && terrCol.Count >= side * side;
            Color TerrainLin(float x, float z)
            {
                if (!hasTerrCol) return new Color(0.08f, 0.15f, 0.05f);
                float fx = Mathf.Clamp((x - x0) * invX, 0f, n), fz = Mathf.Clamp((z - z0) * invZ, 0f, n);
                int ix = Mathf.Min((int)fx, n - 1), iz = Mathf.Min((int)fz, n - 1);
                float tx = fx - ix, tz = fz - iz;
                int o = iz * side + ix;
                Color32 a = terrCol[o], b = terrCol[o + 1], c = terrCol[o + side], e = terrCol[o + side + 1];
                float r0 = a.r + (b.r - a.r) * tx, r1 = c.r + (e.r - c.r) * tx;
                float g0 = a.g + (b.g - a.g) * tx, g1 = c.g + (e.g - c.g) * tx;
                float b0 = a.b + (b.b - a.b) * tx, b1 = c.b + (e.b - c.b) * tx;
                return new Color((r0 + (r1 - r0) * tz) * (1f / 255f),
                                 (g0 + (g1 - g0) * tz) * (1f / 255f),
                                 (b0 + (b1 - b0) * tz) * (1f / 255f));
            }
            float dIn = FmGrassMatInner, dOut = corridorW;
            float f0 = Mathf.Min(dOut - 2f, Mathf.Max(dIn + 2f, corridorW - FmGrassMatFeatherM));
            if (f0 < dIn) f0 = dIn;
            Color32 MatColAt(float x, float z, float dd)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(f0, dOut, dd));
                float tone = FmNoise(x * 0.047f + 11.3f, z * 0.047f - 6.9f);
                Color turf = Color.Lerp(FmGrassTurfA, FmGrassTurfB, tone);
                Color tcol = hasTerrCol ? TerrainLin(x, z) : turf;
                return Color.Lerp(turf, tcol, t);
            }
            FmTriGrid waterGrid = d.water != null && d.water.Count >= 9
                ? new FmTriGrid(d.water, x0, z0, spanX, spanZ, 16f, 4.5f) : null;
            bool farmOn = FullMapFarmland.PolyCount > 0;
            var px = new float[12]; var pz = new float[12]; var pd = new float[12];
            var qx = new float[12]; var qz = new float[12]; var qd = new float[12];
            int polys = 0, tris = 0, nBand = 0, nWater = 0, nFarm = 0, nSteep = 0;
            for (int sj = 0; sj < FmGrassDistN; sj++)
            {
                float zc0 = z0 + sj * FmGrassDistStep, zc1 = zc0 + FmGrassDistStep, zcm = (zc0 + zc1) * 0.5f;
                for (int si = 0; si < FmGrassDistN; si++)
                {
                    int o = sj * FmGrassDistSide + si;
                    float d00 = dist[o] * FmGrassDistByteM, d10 = dist[o + 1] * FmGrassDistByteM;
                    float d01 = dist[o + FmGrassDistSide] * FmGrassDistByteM, d11 = dist[o + FmGrassDistSide + 1] * FmGrassDistByteM;
                    float mn = Mathf.Min(Mathf.Min(d00, d10), Mathf.Min(d01, d11));
                    float mx = Mathf.Max(Mathf.Max(d00, d10), Mathf.Max(d01, d11));
                    if (mx < dIn || mn > dOut) continue;
                    float xc0 = x0 + si * FmGrassDistStep, xc1 = xc0 + FmGrassDistStep, xcm = (xc0 + xc1) * 0.5f;
                    nBand++;
                    if (waterGrid != null && waterGrid.Near(xcm, zcm, 1.2f)) { nWater++; continue; }
                    if (farmOn)
                    {
                        int fk = FullMapFarmland.KindAt(xcm, zcm);
                        if (fk == FullMapFarmland.CornKind || fk == FullMapFarmland.PaddyKind) { nFarm++; continue; }
                    }
                    float h00 = CellY(xc0, zc0), h10 = CellY(xc1, zc0), h01 = CellY(xc0, zc1), h11 = CellY(xc1, zc1);
                    float hmn = Mathf.Min(Mathf.Min(h00, h10), Mathf.Min(h01, h11));
                    float hmx = Mathf.Max(Mathf.Max(h00, h10), Mathf.Max(h01, h11));
                    if (hmx - hmn > FmGrassDistStep * 0.85f) { nSteep++; continue; } // ~40 deg: cliffs keep rock/terrain
                    int cnt;
                    if (mn >= dIn && mx <= dOut)
                    {
                        // Whole square inside the band: fast path, no clipping.
                        px[0] = xc0; pz[0] = zc0; pd[0] = d00;
                        px[1] = xc0; pz[1] = zc1; pd[1] = d01;
                        px[2] = xc1; pz[2] = zc1; pd[2] = d11;
                        px[3] = xc1; pz[3] = zc0; pd[3] = d10;
                        cnt = 4;
                    }
                    else
                    {
                        // Corners in +Y-facing fan order: A(x0,z0) D(x0,z1) C(x1,z1) B(x1,z0).
                        px[0] = xc0; pz[0] = zc0; pd[0] = d00;
                        px[1] = xc0; pz[1] = zc1; pd[1] = d01;
                        px[2] = xc1; pz[2] = zc1; pd[2] = d11;
                        px[3] = xc1; pz[3] = zc0; pd[3] = d10;
                        cnt = 4;
                        cnt = FmGrassClipDist(px, pz, pd, qx, qz, qd, cnt, dIn, true);
                        if (cnt >= 3) cnt = FmGrassClipDist(qx, qz, qd, px, pz, pd, cnt, dOut, false);
                        else cnt = 0;
                    }
                    if (cnt < 3) continue;
                    int b0 = gb.V.Count;
                    for (int k = 0; k < cnt; k++)
                    {
                        float vx = px[k], vz = pz[k];
                        gb.AddVert(vx, CellY(vx, vz) + FmGrassMatLift, vz,
                            FmGroundWeights(vx, vz, NyAt(vx, vz)), FmGroundBatch.Enc(MatColAt(vx, vz, pd[k])));
                    }
                    for (int k = 1; k < cnt - 1; k++)
                    {
                        gb.T.Add(b0); gb.T.Add(b0 + k); gb.T.Add(b0 + k + 1);
                        tris++;
                    }
                    polys++;
                }
            }
            if (_fmGrassGroundLogs < 8)
            {
                _fmGrassGroundLogs++;
                Debug.Log($"TrackBuilder: grass ground cell {d.ci},{d.cz} width={corridorW:0.0} band={nBand} water={nWater} farm={nFarm} steep={nSteep} polys={polys} tris={tris}");
            }
            if (polys <= 0) return;
        }

        // Whole-cell turf mat (LOD0 + LOD1): every land quad of the cell
        // terrain grid outside the corridor band gets the grass_turf texture.
        // Opaque, no alpha, 2 tris per terrain grid cell, and the same
        // triangle split as the terrain mesh, so it lies parallel to the
        // ground and cannot sink into it. At LOD0 it sits a little under the
        // 2.5 m corridor mat. Fills open fields and hills with grass texture
        // where the corridor mat and the tufts do not reach.
        void FmGrassGroundAll(FmGroundBatch gb, FmCellData d, float[] gh, int n, float spanX, float spanZ,
            float x0, float z0, List<Color32> terrCol, float corridorW, float lift)
        {
            if (BermudaFactory.GroundMat() == null || gb == null || gh == null) return;
            int side = n + 1;
            if (gh.Length < side * side) return;
            bool hasTerrCol = terrCol != null && terrCol.Count >= side * side;
            FmEnsureGrassDist(d);
            var dist = d.grassDist;
            FmTriGrid waterGrid = d.water != null && d.water.Count >= 9
                ? new FmTriGrid(d.water, x0, z0, spanX, spanZ, 16f, 4.5f) : null;
            float sx = spanX / n, sz = spanZ / n;
            // Per-node tone + surface weights from the terrain grid itself
            // (same colours as the terrain mesh -> continuous with LOD2 and
            // the far collar; smooth weights -> no square patches).
            var tc = new Color32[side * side];
            var wn = new Vector2[side * side];
            for (int iz = 0; iz <= n; iz++)
            for (int ix = 0; ix <= n; ix++)
            {
                int i = iz * side + ix;
                float wx = x0 + ix * sx, wz = z0 + iz * sz;
                Color lin;
                if (hasTerrCol)
                {
                    Color32 c = terrCol[i];
                    // Exact terrain colour (no green lift): the textured ground
                    // keeps the field / forest / mud tones of the terrain.
                    lin = new Color(c.r * (1f / 255f), c.g * (1f / 255f), c.b * (1f / 255f));
                }
                else
                {
                    float tone = FmNoise(wx * 0.047f + 11.3f, wz * 0.047f - 6.9f);
                    lin = Color.Lerp(FmGrassTurfA, FmGrassTurfB, tone);
                }
                tc[i] = FmGroundBatch.Enc(lin);
                int ixm = Mathf.Max(0, ix - 1), ixp = Mathf.Min(n, ix + 1);
                int izm = Mathf.Max(0, iz - 1), izp = Mathf.Min(n, iz + 1);
                float dhx = (gh[iz * side + ixp] - gh[iz * side + ixm]) / ((ixp - ixm) * sx);
                float dhz = (gh[izp * side + ix] - gh[izm * side + ix]) / ((izp - izm) * sz);
                float ny = new Vector3(-dhx, 1f, -dhz).normalized.y;
                wn[i] = FmGroundWeights(wx, wz, ny);
            }
            int quads = 0;
            for (int iz = 0; iz < n; iz++)
            for (int ix = 0; ix < n; ix++)
            {
                int i00 = iz * side + ix, i10 = i00 + 1, i01 = i00 + side, i11 = i01 + 1;
                float ax = x0 + ix * sx, az = z0 + iz * sz, bx = ax + sx, bz = az + sz;
                float cx = (ax + bx) * 0.5f, cz = (az + bz) * 0.5f;
                // Water is covered by the transparent river mesh.
                if (waterGrid != null && waterGrid.Near(cx, cz, 1.0f)) continue;
                // Fully inside the corridor band: the 2.5 m corridor mat covers it
                // (only when that mat is actually emitted, corridorW > 0).
                if (dist != null && corridorW > 0.5f)
                {
                    float d00 = FmGrassDistM(dist, x0, z0, ax, az), d10 = FmGrassDistM(dist, x0, z0, bx, az);
                    float d01 = FmGrassDistM(dist, x0, z0, ax, bz), d11 = FmGrassDistM(dist, x0, z0, bx, bz);
                    if (Mathf.Max(Mathf.Max(d00, d10), Mathf.Max(d01, d11)) <= corridorW - 1f) continue;
                }
                // Every other quad is covered (steep slopes, farm fields, urban
                // cells included): the shader blends mud on steep/tilled ground
                // instead of leaving dark square holes.
                int b0 = gb.V.Count;
                gb.AddVert(ax, gh[i00] + lift, az, wn[i00], tc[i00]);
                gb.AddVert(bx, gh[i11] + lift, bz, wn[i11], tc[i11]);
                gb.AddVert(bx, gh[i10] + lift, az, wn[i10], tc[i10]);
                gb.AddVert(ax, gh[i01] + lift, bz, wn[i01], tc[i01]);
                // Same triangle split as the terrain mesh: (i00, i11, i10) and (i00, i01, i11).
                gb.T.Add(b0); gb.T.Add(b0 + 1); gb.T.Add(b0 + 2);
                gb.T.Add(b0); gb.T.Add(b0 + 3); gb.T.Add(b0 + 1);
                quads++;
            }
            if (_fmGrassGroundAllLogs < 8 && quads > 0)
            {
                _fmGrassGroundAllLogs++;
                Debug.Log($"TrackBuilder: whole-cell grass mat cell {d.ci},{d.cz} quads={quads} tris={quads * 2}");
            }
        }
        int _fmGrassGroundAllLogs;

        // One Sutherland-Hodgman clip of a convex XZ polygon against
        // d >= thr (keepAbove) or d <= thr, with d interpolated along edges.
        static int FmGrassClipDist(float[] ix, float[] iz, float[] id, float[] ox, float[] oz, float[] od,
            int n, float thr, bool keepAbove)
        {
            int m = 0;
            for (int k = 0; k < n; k++)
            {
                int k2 = k + 1 == n ? 0 : k + 1;
                float d1 = id[k], d2 = id[k2];
                bool in1 = keepAbove ? d1 >= thr : d1 <= thr;
                bool in2 = keepAbove ? d2 >= thr : d2 <= thr;
                if (in1)
                {
                    ox[m] = ix[k]; oz[m] = iz[k]; od[m] = d1; m++;
                }
                if (in1 != in2)
                {
                    float t = (thr - d1) / (d2 - d1);
                    ox[m] = ix[k] + (ix[k2] - ix[k]) * t;
                    oz[m] = iz[k] + (iz[k2] - iz[k]) * t;
                    od[m] = thr; m++;
                }
            }
            return m;
        }

        // ---------------- chunked, time-sliced roadside grass ----------------
        // Roadside grass is built in sub-cell chunks (12x12 for the lush near
        // tier, 4x4 for the thin tiers) and time-sliced over frames (one
        // FmGrassJob per cell): each chunk is generated, uploaded and spawned
        // on its own, so a near-tier rebuild (about 18k pieces / 640k tris,
        // ~250 ms CPU) never freezes a frame (one chunk is a few ms), and each
        // chunk is frustum-culled on its own (off-screen grass is not drawn).
        // Old chunks stay visible until the new set is complete, then they are
        // swapped out.
        const int FmGrassChunkAxisMax = 12;
        const int FmGrassChunkN = FmGrassChunkAxisMax * FmGrassChunkAxisMax;
        const float FmGrassFrameBudgetMs = 3.0f;

        sealed class FmGrassJob
        {
            public FmCell cell;
            public FmCellData d;
            public int tier;
            public float density, terrainBelt, fieldWidth, rmax;
            public float[] gh;
            public float[] shares; // per-chunk share of the cell's grass target / tri budget
            public float[] mask;   // land-cover mask grid (FmGrassBuildMaskGrid)
            public FmTriGrid waterGrid, trailGrid;
            public FmBldGrid bldGrid;
            public int chunkAxis;
            public int n;
            public int nextChunk;
            public int pieces;
            public int shortPieces, tallPieces, beyondPieces, clumpCount;
            public int coverPieces;
            public float usedTris, coverTris;
            public readonly GameObject[] gos = new GameObject[FmGrassChunkN];
            public readonly Mesh[] meshes = new Mesh[FmGrassChunkN];
            public double perfT0;
            public double perfGenMs;
        }
        readonly List<FmGrassJob> _fmGrassJobs = new List<FmGrassJob>();

        void DestroyFmGrassChunks(FmCell cell, bool immediate)
        {
            if (cell.grassChunkGos != null)
                for (int i = 0; i < cell.grassChunkGos.Length; i++)
                    if (cell.grassChunkGos[i] != null) DestroyFmObj(cell.grassChunkGos[i], immediate);
            if (cell.grassChunkMeshes != null)
                for (int i = 0; i < cell.grassChunkMeshes.Length; i++)
                    if (cell.grassChunkMeshes[i] != null) DestroyFmObj(cell.grassChunkMeshes[i], immediate);
            cell.grassChunkGos = null;
            cell.grassChunkMeshes = null;
        }

        void DestroyFmGrassJob(FmGrassJob job)
        {
            for (int i = 0; i < FmGrassChunkN; i++)
            {
                if (job.gos[i] != null) DestroyFmObj(job.gos[i], false);
                if (job.meshes[i] != null) DestroyFmObj(job.meshes[i], false);
                job.gos[i] = null;
                job.meshes[i] = null;
            }
        }

        // Drops a pending / in-progress grass job for this cell (cell cleared,
        // rebuilt at another LOD, or released).
        void CancelFmGrassJobs(FmCell cell)
        {
            for (int i = _fmGrassJobs.Count - 1; i >= 0; i--)
            {
                if (_fmGrassJobs[i].cell != cell) continue;
                DestroyFmGrassJob(_fmGrassJobs[i]);
                _fmGrassJobs.RemoveAt(i);
            }
        }

        void FmQueueGrassRebuild(FmCell cell, FmCellData d, int tier, float density, float terrainBelt,
            float fieldWidth, float[] gh, int n)
        {
            for (int i = _fmGrassJobs.Count - 1; i >= 0; i--)
            {
                if (_fmGrassJobs[i].cell != cell) continue;
                DestroyFmGrassJob(_fmGrassJobs[i]);
                _fmGrassJobs.RemoveAt(i);
            }
            int axis = tier >= 2 ? FmGrassChunkAxisMax : 4; // 144 near chunks, 16 for tiers 0/1
            float spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
            float fieldW = Mathf.Max(fieldWidth, 8f);
            float rmax = FmGrassRMaxFor(tier, fieldW);
            FmEnsureGrassDist(d);
            float[] mask = FmGrassBuildMaskGrid(d);
            // Proximity grids + mask grid + distance field are built ONCE per
            // job (not per chunk). The road query is replaced by the cached
            // distance field, so there is no road grid any more.
            _fmGrassJobs.Add(new FmGrassJob
            {
                cell = cell, d = d, tier = tier, density = density, terrainBelt = terrainBelt,
                fieldWidth = fieldWidth, rmax = rmax, gh = gh, chunkAxis = axis, mask = mask,
                shares = FmGrassChunkShares(d, fieldW, rmax, axis, mask), n = n,
                waterGrid = d.water != null && d.water.Count >= 9 ? new FmTriGrid(d.water, d.x0, d.z0, spanX, spanZ, 16f, 4.5f) : null,
                trailGrid = d.trails != null && d.trails.Count >= 9 ? new FmTriGrid(d.trails, d.x0, d.z0, spanX, spanZ, 16f, 4.5f) : null,
                bldGrid = d.buildings != null && d.buildings.Count > 0 ? new FmBldGrid(d.buildings, d.x0, d.z0, spanX, spanZ, 16f, 4.5f) : null,
                perfT0 = KareraPerf.Enabled ? KareraPerf.Now() : 0.0,
            });
        }

        // Share of a cell's grass per chunk = summed rho(d) * land-mask over a
        // 16x16 sample grid of the chunk (cached distance field + mask grid).
        // Chunks with zero weight get zero; the rest are clamped to
        // [0.25, 5] x equal share and normalised to sum 1, so the cell target
        // and triangle budget stay exact (never spent on empty chunks), the
        // beyond-ring and neighbour-road chunks get their proportional share,
        // and one road-dense chunk still gets a bounded budget.
        static float[] FmGrassChunkShares(FmCellData d, float fieldW, float rmax, int chunkAxis, float[] mask)
        {
            int nc = chunkAxis * chunkAxis;
            var share = new float[nc];
            if (d.grassDist == null || mask == null)
            {
                for (int i = 0; i < nc; i++) share[i] = 1f / nc;
                return share;
            }
            float x0 = d.x0, z0 = d.z0, spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
            float cw = spanX / chunkAxis, ch = spanZ / chunkAxis;
            float clear = FmGrassBladeClear;
            const int SS = 16;
            float sx = cw / SS, sz = ch / SS;
            var w = new float[nc];
            float total = 0f;
            for (int cz = 0; cz < chunkAxis; cz++)
            for (int cx = 0; cx < chunkAxis; cx++)
            {
                float sum = 0f;
                for (int j = 0; j < SS; j++)
                {
                    float z = z0 + cz * ch + (j + 0.5f) * sz;
                    for (int i = 0; i < SS; i++)
                    {
                        float x = x0 + cx * cw + (i + 0.5f) * sx;
                        float dd = FmGrassDistM(d.grassDist, x0, z0, x, z);
                        float rho = FmGrassRho(dd, clear, fieldW, rmax);
                        if (rho <= 0f) continue;
                        sum += rho * FmGrassMaskAt(mask, x0, z0, x, z);
                    }
                }
                w[cz * chunkAxis + cx] = sum;
                total += sum;
            }
            float eq = 1f / nc;
            if (total <= 1e-6f)
            {
                for (int i = 0; i < nc; i++) share[i] = eq;
                return share;
            }
            float norm = 0f;
            for (int i = 0; i < nc; i++)
            {
                share[i] = w[i] > 0f ? Mathf.Clamp(w[i] / total, eq * 0.25f, eq * 5f) : 0f;
                norm += share[i];
            }
            if (norm > 0f)
                for (int i = 0; i < nc; i++) share[i] /= norm;
            return share;
        }

        // Builds ONE chunk of a job (generation + mesh upload + spawn).
        void FmBuildGrassChunk(FmGrassJob job)
        {
            int k = job.nextChunk++;
            int axis = job.chunkAxis > 0 ? job.chunkAxis : 4;
            int cx = k % axis, cz = k / axis;
            var d = job.d;
            float x0 = d.x0, z0 = d.z0, spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
            FmGrassSpec(job.tier, job.density, out int target, out float budget);
            float share = job.shares != null && k < job.shares.Length ? job.shares[k] : 1f / (axis * axis);
            int chunkTarget = target > 0 && share > 0f ? Mathf.Max(1, Mathf.RoundToInt(target * share)) : 0;
            float chunkBudget = budget * share;
            var gb = new List<FmTexSlot>();
            double t0 = KareraPerf.Enabled ? KareraPerf.Now() : 0.0;
            int shortN = 0, tallN = 0, beyondN = 0, clumpsN = 0;
            float usedTris = 0f;
            // Cover layer: fixed low-poly clumps over the whole cell, the same
            // deterministic cards in every tier (and in LOD1), so the grass
            // count never changes with distance.
            int coverN = 0;
            float coverTris = 0f;
            if (d.grassDist != null)
                FmEmitGrassCover(gb, d, job.gh, job.n, x0, z0, spanX, spanZ, job.mask,
                    job.waterGrid, job.trailGrid, job.bldGrid, cx, cz, axis, out coverN, out coverTris);
            job.coverPieces += coverN;
            job.coverTris += coverTris;
            // Near detailed layer: tier 2 cells only (fades out by 220 m).
            if (chunkTarget > 0 && job.tier >= 2 && d.grassDist != null)
                job.pieces += FmEmitBeltGrass(gb, d, job.gh, job.n, x0, z0, spanX, spanZ,
                    job.terrainBelt, job.fieldWidth, job.rmax, job.mask, chunkTarget, chunkBudget, job.tier, cx, cz, axis, share,
                    job.waterGrid, job.trailGrid, job.bldGrid,
                    out shortN, out tallN, out beyondN, out clumpsN, out usedTris);
            job.shortPieces += shortN;
            job.tallPieces += tallN;
            job.beyondPieces += beyondN;
            job.clumpCount += clumpsN;
            job.usedTris += usedTris;
            if (KareraPerf.Enabled) job.perfGenMs += KareraPerf.Now() - t0;
            if (gb.Count == 0) return;
            var mesh = FmBuildBatchMesh(gb, $"FmGrass_{d.ci}_{d.cz}_{k}", out var mats);
            if (mesh == null) return;
            var go = FmSpawnBatchGo($"FmGrass_{d.ci}_{d.cz}_{k}", mesh, mats, 0);
            // Grass fields never cast shadows: keeps the whole grass mesh out
            // of the LOD0 shadow pass (the fields are several times denser).
            var gmr = go.GetComponent<MeshRenderer>();
            if (gmr != null) gmr.shadowCastingMode = ShadowCastingMode.Off;
            job.gos[k] = go;
            job.meshes[k] = mesh;
        }

        void FmFinishGrassJob(FmGrassJob job)
        {
            var cell = job.cell;
            var d = job.d;
            // Swap in the new chunks, then drop the old set.
            var oldGos = cell.grassChunkGos;
            var oldMeshes = cell.grassChunkMeshes;
            cell.grassChunkGos = job.gos;
            cell.grassChunkMeshes = job.meshes;
            if (oldGos != null)
                for (int i = 0; i < oldGos.Length; i++) if (oldGos[i] != null) DestroyFmObj(oldGos[i], false);
            if (oldMeshes != null)
                for (int i = 0; i < oldMeshes.Length; i++) if (oldMeshes[i] != null) DestroyFmObj(oldMeshes[i], false);
            cell.grassTier = job.tier;
            cell.grassCount = job.pieces;
            cell.grassBuiltAt = Time.unscaledTime;
            if (KareraPerf.Enabled)
                KareraPerf.Add($"grass cell {d.ci},{d.cz} tier={job.tier} pieces={job.pieces} short={job.shortPieces} tall={job.tallPieces} beyond={job.beyondPieces} clumps={job.clumpCount} tris={job.usedTris:0} cover={job.coverPieces} coverTris={job.coverTris:0} gen={job.perfGenMs:0.0} total={KareraPerf.Now() - job.perfT0:0.0} ms (chunked over frames)");
            if (_fmGrassRebuildLogs < 6)
            {
                _fmGrassRebuildLogs++;
                float dist = FmRectDistance(_fmLastFocus, d.x0, d.z0, d.x1, d.z1);
                Debug.Log($"TrackBuilder: roadside grass cell {d.ci},{d.cz} tier={job.tier} dist={dist:0} grass={job.pieces} short={job.shortPieces} tall={job.tallPieces} beyond={job.beyondPieces} clumps={job.clumpCount} tris={job.usedTris:0} cover={job.coverPieces} coverTris={job.coverTris:0}");
            }
        }

        // Called each FullMapTick: drains the grass job queue within a small
        // per-frame budget (one chunk per step; the nearest / richest job first).
        void UpdateFmGrassJobs()
        {
            if (_fmGrassJobs.Count == 0) return;
            double tStart = Time.realtimeSinceStartupAsDouble * 1000.0;
            while (_fmGrassJobs.Count > 0)
            {
                int best = 0;
                float bestScore = float.MaxValue;
                for (int i = 0; i < _fmGrassJobs.Count; i++)
                {
                    var j = _fmGrassJobs[i];
                    var jd = j.d;
                    if (jd == null) continue;
                    float dist = FmRectDistance(_fmLastFocus, jd.x0, jd.z0, jd.x1, jd.z1);
                    float score = dist + (j.tier == 2 ? 0f : j.tier == 1 ? 150f : 300f);
                    if (score < bestScore) { bestScore = score; best = i; }
                }
                var job = _fmGrassJobs[best];
                var cell = job.cell;
                if (job.d == null || cell == null || cell.lod != 0 || _fmCells == null || _fmCells[cell.id] != cell)
                {
                    DestroyFmGrassJob(job);
                    _fmGrassJobs.RemoveAt(best);
                    continue;
                }
                FmBuildGrassChunk(job);
                int jobAxis = job.chunkAxis > 0 ? job.chunkAxis : 4;
                if (job.nextChunk >= jobAxis * jobAxis)
                {
                    FmFinishGrassJob(job);
                    _fmGrassJobs.RemoveAt(best);
                }
                if (Time.realtimeSinceStartupAsDouble * 1000.0 - tStart >= FmGrassFrameBudgetMs) break;
            }
        }

        // Roadside grass tiers: 2 lush (near player), 1 medium, 0 thin.
        static int FmGrassTierFor(float dist, int cur)
        {
            if (cur < 0)
                return dist <= FM_GRASS_NEAR_ENTER ? 2 : dist <= FM_GRASS_MID_ENTER ? 1 : 0;
            if (cur < 2 && dist <= FM_GRASS_NEAR_KEEP) return 2;
            if (cur == 2 && dist > FM_GRASS_MID_CLEAR) return dist <= FM_GRASS_MID_KEEP ? 1 : 0;
            if (cur < 1 && dist <= FM_GRASS_MID_ENTER) return 1;
            if (cur == 1 && dist > FM_GRASS_MID_KEEP) return 0;
            return cur;
        }

        // Piece targets + triangle budgets per tier. Near grass is very dense
        // (crowds the verge beside the player); far grass keeps only a thin,
        // short band because its pixels are the expensive ones on Intel UHD.
        // The near budget stays at 640k (the measured Intel UHD ceiling).
        // FmEmitBeltGrass spends 60 % on cheap low Bermuda clumps and 40 % on
        // the brighter tall cutout tufts, spread evenly on a jittered lattice,
        // so the same triangle budget covers the field without bare patches.
        static void FmGrassSpec(int tier, float density, out int target, out float triBudget)
        {
            if (tier >= 2)
            {
                // Fixed, dense near-cell grass (crowded fields + detailed
                // roadside): 40-72k target pieces / 900k tris. A permanent
                // per-cell mesh: the count never changes while driving
                // (tier swaps sit inside the 220 m near fade).
                target = Mathf.RoundToInt(Mathf.Lerp(40000f, 72000f, density));
                triBudget = 1700000f;
            }
            else
            {
                // Far cells: cover layer only (FmEmitGrassCover, fixed low-poly
                // clumps). Target stays positive so every LOD0 cell queues.
                target = 1000;
                triBudget = 1f;
            }
        }

        // Emits ONE chunk of roadside grass into one batch. Candidates come
        // from the road-distance field (FmEnsureGrassDist) instead of a binary
        // band test:
        //  1) corridor lattice (fine world-anchored jittered grid, step 0.46 /
        //     1.25 / 3.0 m by tier) over d in [bladeClear, corridorW], accepted
        //     with probability rho(d) * landMask(x,z): density is full at the
        //     verge and falls smoothly across the roadside field to 0.65;
        //  2) beyond-clump lattice (coarse world-anchored grid, step 2.0 / 3.0
        //     / 4.5 m) over d in (corridorW, rmax], same rho * mask acceptance;
        //     one accepted seed emits a clump of 3..5 tall tufts within ~1.2 m.
        // Corridor candidates are shuffled and emitted first. The beyond layer
        // only draws from a reserved slice (<= 15 % of the chunk tri budget plus
        // any corridor budget it left unused), so it never crowds out the
        // corridor. Split is ring dependent: verge 35 % short / 65 % tall,
        // roadside 55 / 45, beyond 100 % tall. Triangle caps stay hard (chunk
        // budget = cell cap * chunk share), piece targets stay soft. Water /
        // trail / building / slope rejections stay hard (FreeGrass); the road
        // clearance is the distance field itself (the old road grid is gone).
        int FmEmitBeltGrass(List<FmTexSlot> grassBatch, FmCellData d, float[] gh, int n,
            float x0, float z0, float spanX, float spanZ, float terrainBelt, float fieldWidth, float rmax, float[] maskGrid,
            int grassTarget, float grassTriBudget, int tier, int chunkX, int chunkZ, int chunkAxis, float chunkShare,
            FmTriGrid waterGrid, FmTriGrid trailGrid, FmBldGrid bldGrid,
            out int shortOut, out int tallOut, out int beyondOut, out int clumpsOut, out float trisOut)
        {
            shortOut = 0; tallOut = 0; beyondOut = 0; clumpsOut = 0; trisOut = 0f;
            var grasses = GrassPackFactory.GetVariants();
            var bermuda = BermudaFactory.GetVariants();
            if (grasses == null || grasses.Length == 0 || grassTarget <= 0) return 0;
            if (d.grassDist == null || maskGrid == null) return 0;
            float cw = spanX / chunkAxis, ch = spanZ / chunkAxis;
            float qx0 = x0 + chunkX * cw, qx1 = qx0 + cw;
            float qz0 = z0 + chunkZ * ch, qz1 = qz0 + ch;
            float invX = n / spanX, invZ = n / spanZ;
            float CellY(float x, float z) => gh != null ? FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ) : FmHeightAt(x, z);
            bool InChunk(float x, float z) => x >= qx0 + 0.5f && x <= qx1 - 0.5f && z >= qz0 + 0.5f && z <= qz1 - 0.5f;
            bool FreeGrass(float x, float z)
            {
                if (waterGrid != null && waterGrid.Near(x, z, 1.0f)) return false;
                if (trailGrid != null && trailGrid.Near(x, z, 1.3f)) return false;
                if (bldGrid != null && bldGrid.Near(x, z, 2.0f)) return false;
                // Conformed terrain grid slope: cheaper than four DEM lookups
                // and matches the drawn cell surface the blades stand on.
                float hx1 = CellY(x + 4f, z), hx0 = CellY(x - 4f, z);
                float hz1 = CellY(x, z + 4f), hz0 = CellY(x, z - 4f);
                return new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized.y >= 0.62f;
            }
            var distBytes = d.grassDist;
            float fieldW = Mathf.Max(fieldWidth, 8f);
            if (rmax <= fieldW + 1f) rmax = FmGrassRMaxFor(tier, fieldW);
            float clear = FmGrassBladeClear;
            uint mh = FmHash((uint)(d.id * 2246822519u + 0x9e3779b9u) ^ (uint)(chunkX * 73856093 ^ chunkZ * 19349663));
            if (mh == 0u) mh = 1u;
            float MNext() { mh ^= mh << 13; mh ^= mh >> 17; mh ^= mh << 5; return (mh & 0xffffffu) / 16777216f; }
            // Far tiers stay shorter = fewer expensive pixels on Intel UHD.
            float pieceY = tier >= 2 ? 1.30f : tier == 1 ? 0.95f : 0.62f;
            float footMul = tier >= 2 ? 1.60f : 1f;
            float cardX = tier >= 2 ? 1.45f : 1.15f;

            // ---- 0) near-tier grass vegetation fill (tier 2 only) ----
            // Downloads "grass vegetation_a" field patch (5.0 x 4.5 m, 248 tris
            // of crossed grass cards, cutout tuft texture): dense tall grass
            // along the roadsides and over the fields around the car, like the
            // reference grass photo. Deterministic world lattice (3.1 m step),
            // corridor nodes first, then open-land nodes, under 72 % of the
            // chunk tri budget. Corn / paddy (mask 0) keep their crop cover.
            float usedVegTris = 0f;
            int vegN = 0;
            uint ph = FmHash((uint)(d.id * 2654435761u + 0x6d2b79f5u) ^ (uint)(chunkX * 83492791 ^ chunkZ * 54139));
            if (ph == 0u) ph = 1u;
            float PNext() { ph ^= ph << 13; ph ^= ph >> 17; ph ^= ph << 5; return (ph & 0xffffffu) / 16777216f; }
            int rg = 0, shortN = 0, tallN = 0;
            var vegPatch = tier >= 2 ? PlantsKitFactory.GrassVegPatch() : null;
            if (vegPatch != null && vegPatch.Parts != null && vegPatch.Parts.Length > 0)
            {
                int vtri = 0;
                for (int vp = 0; vp < vegPatch.Parts.Length; vp++)
                {
                    var pm = vegPatch.Parts[vp] != null ? vegPatch.Parts[vp].Mesh : null;
                    if (pm != null) vtri += pm.triangles.Length / 3;
                }
                if (vtri < 1) vtri = 1;
                float vegLimit = grassTriBudget * 0.84f;
                var vCorr = new List<Vector2>(256);
                var vOpen = new List<Vector2>(256);
                // Near-road band (dd <= max(fieldW, 26 m), both verges): filled
                // wall to wall with 5-7 m patches so tall grass crowds the car
                // wherever it sits beside the road; beyond that only a share of
                // the budget scatters patches over the nearby fields.
                float vegBand = Mathf.Max(fieldW, 26f);
                float corrLimit = vegLimit * 0.82f;
                const float stepV = 1.45f;
                int vxA = Mathf.FloorToInt(qx0 / stepV), vxB = Mathf.CeilToInt(qx1 / stepV);
                int vzA = Mathf.FloorToInt(qz0 / stepV), vzB = Mathf.CeilToInt(qz1 / stepV);
                for (int vz = vzA; vz <= vzB; vz++)
                for (int vx = vxA; vx <= vxB; vx++)
                {
                    uint hh = FmHash((uint)(d.id * 2654435761u + 0x27d4eb2fu) ^ (uint)(vx * 73856093 ^ vz * 19349663));
                    if (hh == 0u) hh = 1u;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float jx = ((hh & 0xffffffu) / 16777216f - 0.5f) * stepV * 0.85f;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float jz = ((hh & 0xffffffu) / 16777216f - 0.5f) * stepV * 0.85f;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float hAccept = (hh & 0xffffffu) / 16777216f;
                    float x = (vx + 0.5f) * stepV + jx;
                    float z = (vz + 0.5f) * stepV + jz;
                    if (x < qx0 + 0.5f || x > qx1 - 0.5f || z < qz0 + 0.5f || z > qz1 - 0.5f) continue;
                    float dd = FmGrassDistM(distBytes, x0, z0, x, z);
                    // Patch half-width ~2.5 m: keep the centre clear of the road.
                    if (dd < clear + 2.4f) continue;
                    // Tall patches only beside the road / nearby fields (car area);
                    // hills and far fields keep the cheap low cover cards.
                    if (dd > vegBand + 55f) continue;
                    bool inCorr = dd <= vegBand;
                    float rho = inCorr ? 1f : Mathf.Lerp(0.45f, 0.15f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(vegBand, vegBand + 55f, dd)));
                    float mk = FmGrassMaskAt(maskGrid, x0, z0, x, z);
                    if (mk <= 0.01f)
                    {
                        // Paddy fields beside the road also get the tall roadside
                        // grass wall (they have no tall crop cover); corn stays bare.
                        bool paddyOk = inCorr && FullMapFarmland.PolyCount > 0
                            && FullMapFarmland.KindAt(x, z) != FullMapFarmland.CornKind;
                        if (!paddyOk) continue;
                        mk = 0.85f;
                    }
                    float mkFloor = inCorr ? 0.85f : 0.60f;
                    if (mk < mkFloor) mk = mkFloor;
                    if (hAccept >= rho * mk) continue;
                    if (!FreeGrass(x, z)) continue;
                    // Steep hillsides get only the cheap low cover cards, not
                    // 5 m tall field patches (keeps slopes light and read as
                    // grass texture, not clumps).
                    {
                        float hx1 = CellY(x + 4f, z), hx0 = CellY(x - 4f, z);
                        float hz1 = CellY(x, z + 4f), hz0 = CellY(x, z - 4f);
                        if (new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized.y < 0.90f) continue;
                    }
                    if (inCorr) vCorr.Add(new Vector2(x, z)); else vOpen.Add(new Vector2(x, z));
                }
                for (int i = vCorr.Count - 1; i > 0; i--)
                {
                    int j = (int)(MNext() * (i + 1)); if (j > i) j = i;
                    var tmp = vCorr[i]; vCorr[i] = vCorr[j]; vCorr[j] = tmp;
                }
                for (int i = vOpen.Count - 1; i > 0; i--)
                {
                    int j = (int)(MNext() * (i + 1)); if (j > i) j = i;
                    var tmp = vOpen[i]; vOpen[i] = vOpen[j]; vOpen[j] = tmp;
                }
                for (int pass = 0; pass < 2; pass++)
                {
                    var list = pass == 0 ? vCorr : vOpen;
                    float passLimit = pass == 0 ? corrLimit : vegLimit;
                    for (int vi = 0; vi < list.Count; vi++)
                    {
                        if (usedVegTris + vtri > passLimit) break;
                        float x = list[vi].x, z = list[vi].y;
                        float rYaw = PNext(), rSize = PNext(), rH = PNext(), rTone = PNext();
                        // 5.8-7.8 m wide, 1.0-1.5 m tall patches: overlapping
                        // tufts make a thick tall-grass wall beside the road.
                        float scXZ = Mathf.Lerp(1.15f, 1.55f, rSize);
                        float scY = Mathf.Lerp(1.12f, 1.62f, rH);
                        byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(150f, 206f, rTone)), 0, 255);
                        var tint = new Color32(br, (byte)Mathf.Min(255, br + 12), (byte)Mathf.Max(0, br - 8), 255);
                        float gy = CellY(x, z);
                        FmTexAddOak(grassBatch, vegPatch, new Vector3(x, gy - 0.04f, z), rYaw * 360f,
                            new Vector3(scXZ, scY, scXZ), tint, true);
                        usedVegTris += vtri;
                        vegN++;
                    }
                }
            }
            rg += vegN;
            float clumpBudget = Mathf.Max(0f, grassTriBudget - usedVegTris);

            // ---- 1) corridor candidates: world-anchored jittered lattice ----
            float step = tier >= 2 ? 0.46f : tier == 1 ? 1.25f : 3.0f;
            var cand = new List<Vector2>(256);
            var candRing = new List<byte>(256); // 0 verge (<= 8 m from road edge), 1 roadside
            int wxA = Mathf.FloorToInt(qx0 / step), wxB = Mathf.CeilToInt(qx1 / step);
            int wzA = Mathf.FloorToInt(qz0 / step), wzB = Mathf.CeilToInt(qz1 / step);
            for (int wz = wzA; wz <= wzB; wz++)
            for (int wx = wxA; wx <= wxB; wx++)
            {
                uint hh = FmHash((uint)(d.id * 2246822519u + 0x9e3779b9u) ^ (uint)(wx * 73856093 ^ wz * 19349663));
                if (hh == 0u) hh = 1u;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float jx = ((hh & 0xffffffu) / 16777216f - 0.5f) * step;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float jz = ((hh & 0xffffffu) / 16777216f - 0.5f) * step;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float hAccept = (hh & 0xffffffu) / 16777216f;
                float x = (wx + 0.5f) * step + jx;
                float z = (wz + 0.5f) * step + jz;
                if (x < qx0 + 0.5f || x > qx1 - 0.5f || z < qz0 + 0.5f || z > qz1 - 0.5f) continue;
                float dd = FmGrassDistM(distBytes, x0, z0, x, z);
                if (dd < clear || dd > fieldW) continue;
                float rho = FmGrassRho(dd, clear, fieldW, rmax);
                float mk = FmGrassMaskAt(maskGrid, x0, z0, x, z);
                // Near cells crowd plain farmland too (floor 0.60); crop fields
                // (mask 0) keep their corn / paddy cover.
                if (tier >= 2 && mk > 0.01f && mk < 0.60f) mk = 0.60f;
                float prob = rho * mk;
                if (hAccept >= prob) continue;
                if (!FreeGrass(x, z)) continue;
                cand.Add(new Vector2(x, z));
                candRing.Add(dd < 8f ? (byte)0 : (byte)1);
            }
            // Shuffle so a tight per-chunk budget still covers the whole chunk
            // instead of filling one corner first.
            if (cand.Count > 1)
            {
                for (int i = cand.Count - 1; i > 0; i--)
                {
                    int j = (int)(MNext() * (i + 1));
                    if (j > i) j = i;
                    var tmp = cand[i]; cand[i] = cand[j]; cand[j] = tmp;
                    byte tr = candRing[i]; candRing[i] = candRing[j]; candRing[j] = tr;
                }
            }
            bool shortClosed = bermuda == null || bermuda.Length == 0;
            bool tallClosed = grasses.Length == 0;
            // Split the tri budget 45/55: the corridor gets 45 % for the dense
            // roadside, the open fields get 55 % (they are most of the cell
            // area, and the user wants the fields crowded too).
            float corridorBudget = clumpBudget * 0.45f;
            float beyondReserve = clumpBudget - corridorBudget;
            float shortBudget = corridorBudget * 0.45f;
            float tallBudget = corridorBudget - shortBudget;
            float usedShortTris = 0f, usedTallTris = 0f;
            for (int ci2 = 0; cand.Count > 0 && ci2 < cand.Count && rg < grassTarget && !(shortClosed && tallClosed); ci2++)
            {
                byte ring = candRing[ci2];
                // Ring-dependent split: the verge is framed by tall tufts, the
                // roadside field keeps a balanced mix.
                float tallChance = ring == 0 ? 0.65f : 0.45f;
                bool wantTall = PNext() < tallChance;
                if (shortClosed) wantTall = true;
                else if (tallClosed) wantTall = false;
                float rYaw = PNext(), rH = PNext(), rTint = PNext(), rSize = PNext(), rTone = PNext();
                float gx = cand[ci2].x, gz = cand[ci2].y;
                if (wantTall)
                {
                    int gi = (int)(rTint * grasses.Length) % grasses.Length;
                    var pick = grasses[gi];
                    if (pick == null || pick.Size.y < 0.06f) continue;
                    int gtri = GrassTris(grasses, gi);
                    if (usedTallTris + gtri > tallBudget) { tallClosed = true; continue; }
                    usedTallTris += gtri;
                    float gy = CellY(gx, gz);
                    float targetH = Mathf.Lerp(0.40f, 1.20f, rH) * pieceY;
                    float sc = targetH / pick.Size.y;
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(190f, 245f, rTone)), 0, 255);
                    var tint = new Color32(br, (byte)Mathf.Min(255, br + 10), (byte)Mathf.Max(0, br - 10), 255);
                    // Slightly wider cards (x1.15 lateral, x1.28 near) so field
                    // tufts cover more ground and read as meadow, not single stalks.
                    FmTexAddOak(grassBatch, pick, new Vector3(gx, gy - 0.04f, gz), rYaw * 360f,
                        new Vector3(sc * cardX, sc, sc * cardX), tint, true);
                    tallN++;
                    rg++;
                }
                else
                {
                    int bi = Mathf.Min((int)(rSize * bermuda.Length), bermuda.Length - 1);
                    var pick = bermuda[bi];
                    if (pick == null || pick.Size.y < 0.05f) continue;
                    int gtri = BermudaTris(bermuda, bi);
                    if (usedShortTris + gtri > shortBudget) { shortClosed = true; continue; }
                    usedShortTris += gtri;
                    float gy = CellY(gx, gz);
                    float baseFoot = Mathf.Max(0.20f, Mathf.Max(pick.Size.x, pick.Size.z));
                    float foot = Mathf.Lerp(0.62f, 1.05f, rSize) * footMul;
                    float scXZ = Mathf.Clamp(foot / baseFoot, 1.35f, tier >= 2 ? 3.2f : 2.3f);
                    float scY = Mathf.Lerp(0.80f, 1.25f, rH) * pieceY;
                    // Lift the low clump tint slightly: the imported blade
                    // texture is dark and reads as debris on its own.
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(208f, 255f, rTone)), 0, 255);
                    var tint = new Color32(br, (byte)Mathf.Min(255, br + 14), (byte)Mathf.Max(0, br - 8), 255);
                    FmTexAddOak(grassBatch, pick, new Vector3(gx, gy - 0.02f, gz), rYaw * 360f,
                        new Vector3(scXZ, scY, scXZ), tint, true);
                    shortN++;
                    rg++;
                }
            }

            // ---- 2) beyond the roadside: coarse clump lattice ----
            float beyondLimit = beyondReserve + Mathf.Max(0f, corridorBudget - (usedShortTris + usedTallTris));
            float usedBeyondTris = 0f;
            bool beyondClosed = grasses.Length == 0;
            int beyondN = 0, clumpsN = 0;
            if (beyondLimit > 0f && rg < grassTarget && !beyondClosed)
            {
                float stepB = tier >= 2 ? 1.15f : tier == 1 ? 3.0f : 4.5f;
                int bxA = Mathf.FloorToInt(qx0 / stepB), bxB = Mathf.CeilToInt(qx1 / stepB);
                int bzA = Mathf.FloorToInt(qz0 / stepB), bzB = Mathf.CeilToInt(qz1 / stepB);
                var seeds = new List<Vector2>(64);
                for (int bz = bzA; bz <= bzB; bz++)
                for (int bx = bxA; bx <= bxB; bx++)
                {
                    uint hh = FmHash((uint)(d.id * 3266489917u + 0x7f4a7c15u) ^ (uint)(bx * 73856093 ^ bz * 19349663));
                    if (hh == 0u) hh = 1u;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float jx = ((hh & 0xffffffu) / 16777216f - 0.5f) * stepB * 0.7f;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float jz = ((hh & 0xffffffu) / 16777216f - 0.5f) * stepB * 0.7f;
                    hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                    float hAccept = (hh & 0xffffffu) / 16777216f;
                    float x = (bx + 0.5f) * stepB + jx;
                    float z = (bz + 0.5f) * stepB + jz;
                    if (x < qx0 + 0.8f || x > qx1 - 0.8f || z < qz0 + 0.8f || z > qz1 - 0.8f) continue;
                    float dd = FmGrassDistM(distBytes, x0, z0, x, z);
                    if (dd <= fieldW) continue; // open land: everywhere past the corridor
                    float rho = FmGrassRho(dd, clear, fieldW, rmax);
                    // Near cells: raise the open-land acceptance floor so the
                    // clumps spread evenly (shuffled, budget-capped) instead
                    // of thinning out past the roadside.
                    if (tier >= 2 && rho < 0.70f) rho = 0.70f;
                    float mk = FmGrassMaskAt(maskGrid, x0, z0, x, z);
                    if (tier >= 2 && mk > 0.01f && mk < 0.65f) mk = 0.65f;
                    float prob = rho * mk;
                    if (hAccept >= prob) continue;
                    if (!FreeGrass(x, z)) continue;
                    seeds.Add(new Vector2(x, z));
                }
                if (seeds.Count > 1)
                {
                    for (int i = seeds.Count - 1; i > 0; i--)
                    {
                        int j = (int)(MNext() * (i + 1));
                        if (j > i) j = i;
                        var tmp = seeds[i]; seeds[i] = seeds[j]; seeds[j] = tmp;
                    }
                }
                for (int si2 = 0; si2 < seeds.Count && rg < grassTarget && !beyondClosed; si2++)
                {
                    int tufts = (tier >= 2 ? 4 : 3) + (int)(PNext() * 2.999f); // 4..6 near, 3..5 far
                    float sx = seeds[si2].x, sz = seeds[si2].y;
                    int made = 0;
                    for (int tf = 0; tf < tufts && rg < grassTarget; tf++)
                    {
                        float tx = sx, tz = sz;
                        if (tf > 0)
                        {
                            float ga = PNext() * 6.2831853f, gr = 0.35f + PNext() * 0.85f;
                            tx += Mathf.Cos(ga) * gr; tz += Mathf.Sin(ga) * gr;
                            if (!InChunk(tx, tz)) continue;
                        }
                        // Near open land mixes in short, wide Bermuda clumps
                        // (55 % of tufts) so the ground reads crowded between
                        // the tall tufts; far tiers stay tall cards only.
                        if (tier >= 2 && bermuda != null && bermuda.Length > 0 && PNext() < 0.55f)
                        {
                            int bi = Mathf.Min((int)(PNext() * bermuda.Length), bermuda.Length - 1);
                            var bpick = bermuda[bi];
                            if (bpick == null || bpick.Size.y < 0.05f) continue;
                            int bgtri = BermudaTris(bermuda, bi);
                            if (usedBeyondTris + bgtri > beyondLimit) { beyondClosed = true; break; }
                            usedBeyondTris += bgtri;
                            float bYaw = PNext(), bH = PNext(), bTone = PNext(), bSize = PNext();
                            float baseFoot = Mathf.Max(0.20f, Mathf.Max(bpick.Size.x, bpick.Size.z));
                            float foot = Mathf.Lerp(0.62f, 1.05f, bSize) * 1.80f;
                            float scXZ = Mathf.Clamp(foot / baseFoot, 1.35f, 3.2f);
                            float scY = Mathf.Lerp(0.80f, 1.25f, bH) * pieceY;
                            byte bbr = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(208f, 255f, bTone)), 0, 255);
                            var btint = new Color32(bbr, (byte)Mathf.Min(255, bbr + 14), (byte)Mathf.Max(0, bbr - 8), 255);
                            float bgy = CellY(tx, tz);
                            FmTexAddOak(grassBatch, bpick, new Vector3(tx, bgy - 0.02f, tz), bYaw * 360f,
                                new Vector3(scXZ, scY, scXZ), btint, true);
                            beyondN++;
                            rg++;
                            made++;
                            continue;
                        }
                        int gi = (int)(PNext() * grasses.Length) % grasses.Length;
                        var pick = grasses[gi];
                        if (pick == null || pick.Size.y < 0.06f) continue;
                        int gtri = GrassTris(grasses, gi);
                        if (usedBeyondTris + gtri > beyondLimit) { beyondClosed = true; break; }
                        usedBeyondTris += gtri;
                        float rYaw = PNext(), rH = PNext(), rTone = PNext();
                        float targetH = Mathf.Lerp(0.60f, 1.40f, rH) * pieceY;
                        float sc = targetH / pick.Size.y;
                        byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(186f, 242f, rTone)), 0, 255);
                        var tint = new Color32(br, (byte)Mathf.Min(255, br + 10), (byte)Mathf.Max(0, br - 10), 255);
                        float gy = CellY(tx, tz);
                        // Near field cards are wider (1.45x) so open fields read
                        // crowded; far tiers stay 1.25x (stretching cutout grass
                        // further smears the blade texture at distance).
                        float cardW = tier >= 2 ? 1.45f : 1.25f;
                        FmTexAddOak(grassBatch, pick, new Vector3(tx, gy - 0.04f, tz), rYaw * 360f,
                            new Vector3(sc * cardW, sc, sc * cardW), tint, true);
                        beyondN++;
                        rg++;
                        made++;
                    }
                    if (made > 0) clumpsN++;
                }
            }
            if (_fmGrassFieldLogs < 8 && chunkX == 0 && chunkZ == 0 && (rg > 0 || vegN > 0))
            {
                _fmGrassFieldLogs++;
                Debug.Log($"TrackBuilder: grass field cell {d.ci},{d.cz} width={fieldW:0.0} rmax={rmax:0.0} " +
                    $"veg={vegN} vegTris={usedVegTris:0} short={shortN} tall={tallN} beyond={beyondN} clumps={clumpsN} pieces={rg} tris={usedShortTris + usedTallTris + usedBeyondTris + usedVegTris:0}");
            }
            shortOut = shortN; tallOut = tallN; beyondOut = beyondN; clumpsOut = clumpsN;
            trisOut = usedShortTris + usedTallTris + usedBeyondTris + usedVegTris;
            return rg;
        }
        int _fmGrassFieldLogs;
        int _fmGrassCoverLogs;

        // ---------------- cover grass (fixed low-poly layer, whole cell) ----------------
        // One short Bermuda clump (30-32 tris) per accepted 7 m lattice node
        // over ALL land of the cell, independent of the road corridor and of
        // the grass tier. Fully deterministic from (cell id, lattice x, z), so
        // the same cards are emitted in every LOD0 chunk, on every tier
        // rebuild, and in the LOD1 inline copy: the grass count never changes
        // while driving. Material GrassPackFactory.CoverMat() keeps it visible
        // out to 640 m (dither fade), so far fields and hills stay grassy
        // after the detailed near layer fades at 220 m. Corn / paddy fields
        // (land mask 0) keep their crop cover.
        const float FmGrassCoverStep = 4.6f;
        int FmEmitGrassCover(List<FmTexSlot> grassBatch, FmCellData d, float[] gh, int n,
            float x0, float z0, float spanX, float spanZ, float[] maskGrid,
            FmTriGrid waterGrid, FmTriGrid trailGrid, FmBldGrid bldGrid,
            int chunkX, int chunkZ, int chunkAxis, out int countOut, out float trisOut)
        {
            countOut = 0; trisOut = 0f;
            // Cheap hill / mountain grass: one 6-tri star card (3 crossed
            // quads at 0/60/120 deg) with the grass vegetation cutout (Dec 23
            // 2026; was a 30-tri Bermuda clump, then a 4-tri crossed card).
            // 4.6 m lattice: ~8-10k cards / 50-60k tris per cell, dense enough
            // that hills read as a grass coat instead of bare terrain, still
            // far cheaper than the old 110-160k tri clump layer. Cards are
            // 0.95-1.65 m wide and 0.34-0.68 m tall; the material keeps them
            // visible to 900 m (dither fade from 70 %).
            var card = PlantsKitFactory.GrassVegCard();
            if (card == null || grassBatch == null || gh == null) return 0;
            if (d.grassDist == null || maskGrid == null) return 0;
            var coverMat = PlantsKitFactory.GrassVegCoverMat();
            if (coverMat == null) return 0;
            int side = n + 1;
            if (gh.Length < side * side) return 0;
            float invX = n / spanX, invZ = n / spanZ;
            float CellY(float x, float z) => FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
            float clear = FmGrassBladeClear;
            float x1 = x0 + spanX, z1 = z0 + spanZ;
            float cw = spanX / Mathf.Max(1, chunkAxis), ch = spanZ / Mathf.Max(1, chunkAxis);
            const float step = FmGrassCoverStep;
            int wxA = Mathf.FloorToInt(x0 / step), wxB = Mathf.CeilToInt(x1 / step);
            int wzA = Mathf.FloorToInt(z0 / step), wzB = Mathf.CeilToInt(z1 / step);
            int count = 0; float tris = 0f;
            for (int wz = wzA; wz <= wzB; wz++)
            for (int wx = wxA; wx <= wxB; wx++)
            {
                uint hh = FmHash((uint)(d.id * 2246822519u + 0x51ed270bu) ^ (uint)(wx * 73856093 ^ wz * 19349663));
                if (hh == 0u) hh = 1u;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float jx = ((hh & 0xffffffu) / 16777216f - 0.5f) * step;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float jz = ((hh & 0xffffffu) / 16777216f - 0.5f) * step;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float hAccept = (hh & 0xffffffu) / 16777216f;
                float x = (wx + 0.5f) * step + jx;
                float z = (wz + 0.5f) * step + jz;
                if (x < x0 + 1f || x > x1 - 1f || z < z0 + 1f || z > z1 - 1f) continue;
                // Chunk ownership: partitions the cell with no gaps, and the
                // whole-cell LOD1 copy (chunkAxis 1) accepts the same nodes.
                if (chunkAxis > 1)
                {
                    int ccx = Mathf.Min(chunkAxis - 1, (int)((x - x0) / cw));
                    int ccz = Mathf.Min(chunkAxis - 1, (int)((z - z0) / ch));
                    if (ccx != chunkX || ccz != chunkZ) continue;
                }
                if (FmGrassDistM(d.grassDist, x0, z0, x, z) < clear) continue; // road + shoulder apron
                float mk = FmGrassMaskAt(maskGrid, x0, z0, x, z);
                if (mk <= 0.01f) continue; // crop fields keep their crop cover
                if (mk < 0.55f) mk = 0.55f;
                if (hAccept >= mk * 0.85f) continue;
                if (waterGrid != null && waterGrid.Near(x, z, 1.0f)) continue;
                if (trailGrid != null && trailGrid.Near(x, z, 1.3f)) continue;
                if (bldGrid != null && bldGrid.Near(x, z, 2.0f)) continue;
                float hx1 = CellY(x + 4f, z), hx0 = CellY(x - 4f, z);
                float hz1 = CellY(x, z + 4f), hz0 = CellY(x, z - 4f);
                if (new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized.y < 0.62f) continue;
                // Deterministic yaw / size / height / tint (no chunk PRNG).
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float rYaw = (hh & 0xffffffu) / 16777216f;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float rSize = (hh & 0xffffffu) / 16777216f;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float rH = (hh & 0xffffffu) / 16777216f;
                hh ^= hh << 13; hh ^= hh >> 17; hh ^= hh << 5;
                float rTone = (hh & 0xffffffu) / 16777216f;
                int gtri = PlantsKitFactory.GrassVegCardTris();
                float scXZ = Mathf.Lerp(0.95f, 1.65f, rSize);
                float scY = Mathf.Lerp(0.34f, 0.68f, rH);
                byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(118f, 182f, rTone)), 0, 255);
                var tint = new Color32(br, (byte)Mathf.Min(255, br + 10), (byte)Mathf.Max(0, br - 10), 255);
                float gy = CellY(x, z);
                FmTexAddOak(grassBatch, card, new Vector3(x, gy - 0.03f, z), rYaw * 360f,
                    new Vector3(scXZ, scY, scXZ), tint, true, coverMat);
                count++;
                tris += gtri;
            }
            countOut = count; trisOut = tris;
            return count;
        }

        int _fmGrassRebuildLogs;

        // Queues a cell's roadside grass rebuild at its new distance tier. The
        // work itself runs chunk by chunk in UpdateFmGrassJobs within a small
        // per-frame budget (never a whole 640k-tri mesh in one frame).
        void RebuildFmGrass(FmCell cell, int tier)
        {
            if (cell == null || cell.grassDensity < 0f || _fmCellData == null) return;
            var d = _fmCellData[cell.id];
            if (d == null) return;
            int n = 24;
            float[] gh = d.lod0H;
            if (gh == null || gh.Length < (n + 1) * (n + 1))
            {
                gh = new float[(n + 1) * (n + 1)];
                float sx = (d.x1 - d.x0) / n, sz = (d.z1 - d.z0) / n;
                for (int iz = 0; iz <= n; iz++)
                    for (int ix = 0; ix <= n; ix++)
                        gh[iz * (n + 1) + ix] = FmHeightAt(d.x0 + sx * ix, d.z0 + sz * iz);
            }
            FmQueueGrassRebuild(cell, d, tier, cell.grassDensity, cell.grassTerrainBelt,
                cell.grassFieldWidth > 1f ? cell.grassFieldWidth : 24f, gh, n);
        }

        // Called each FullMapTick: claims a rebuild for every loaded LOD0 cell
        // whose grass tier (lush near / thin far) is out of date. Queueing is
        // cheap; the chunk work runs in UpdateFmGrassJobs.
        void UpdateFmGrassTiers()
        {
            if (_fmCells == null || _fmCellData == null) return;
            for (int i = 0; i < _fmCells.Length; i++)
            {
                var c = _fmCells[i];
                if (c == null || c.lod != 0 || c.grassDensity < 0f) continue;
                if (Time.unscaledTime - c.grassBuiltAt < 2.0f) continue;
                var d = _fmCellData[i];
                if (d == null) continue;
                float dist = FmRectDistance(_fmLastFocus, d.x0, d.z0, d.x1, d.z1);
                int tier = FmGrassTierFor(dist, c.grassTier);
                if (tier == c.grassTier) continue;
                c.grassTier = tier; // claimed now; the job replaces any older one
                RebuildFmGrass(c, tier);
            }
        }

        // ---------------- vertex-coloured model / variant emission (Lite) ----------------

        // modes: 0 car, 1 yard tree, 2 rock, 3 construction stripe, 4 sign,
        // 5 dark metal lamp head, 6 cone band
        void FmEmitModel(FmModel mdl, Vector3 pos, float yawDeg, Vector3 scale, int mode, Color32 paint, Color32 paint2,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris)
        {
            if (mdl == null) return;
            var ids = _fmmTriStore[mdl];
            var rot = Quaternion.Euler(0f, yawDeg, 0f);
            var mtx = Matrix4x4.TRS(pos, rot, scale);
            int baseIdx = v.Count;
            float H = Mathf.Max(mdl.Size.y, 0.001f);
            for (int i = 0; i < mdl.V.Length; i++)
            {
                v.Add(mtx.MultiplyPoint3x4(mdl.V[i]));
                Vector3 nn = rot * mdl.N[i];
                nrm.Add(nn.sqrMagnitude > 1e-8f ? nn.normalized : Vector3.up);
            }
            Color32 dark = FmCol(0.045f, 0.048f, 0.052f);
            Color32 glass = FmCol(0.055f, 0.075f, 0.10f);
            // Per-vertex colour buffer sized to the whole model: the FBX part
            // ranges do not necessarily cover every vertex (unused/split verts),
            // and adding colours only per part left Mesh.SetColors short and
            // aborted the FmObj mesh upload for every prop-bearing cell.
            var vc = new Color32[mdl.V.Length];
            for (int i = 0; i < vc.Length; i++) vc[i] = paint;
            for (int pi = 0; pi < mdl.PartVertStart.Length; pi++)
            {
                int vs0 = Mathf.Clamp(mdl.PartVertStart[pi], 0, vc.Length);
                int ve0 = Mathf.Clamp(mdl.PartVertEnd[pi], vs0, vc.Length);
                if (mode == 0)
                {
                    float pMin = 1e9f, pMax = -1e9f;
                    for (int i = vs0; i < ve0; i++) { float y = mdl.V[i].y; if (y < pMin) pMin = y; if (y > pMax) pMax = y; }
                    bool wheelPart = (pMax - pMin) < 0.34f * H && pMin < 0.30f * H;
                    for (int i = vs0; i < ve0; i++)
                    {
                        float t = mdl.V[i].y / H;
                        if (wheelPart || t < 0.22f) vc[i] = dark;
                        else if (t > 0.62f) vc[i] = glass;
                        else vc[i] = paint;
                    }
                }
                else if (mode == 1)
                {
                    for (int i = vs0; i < ve0; i++)
                    {
                        float t = mdl.V[i].y / H;
                        if (t < 0.36f) vc[i] = FmCol(0.24f, 0.16f, 0.09f);
                        else
                        {
                            uint hu = FmHash((uint)(i * 2654435761u ^ (int)(mdl.V[i].x * 97f) ^ (int)(mdl.V[i].z * 57f)));
                            float k = 0.82f + 0.36f * ((hu & 0xff) / 255f);
                            vc[i] = FmCol(paint.r / 255f * k, paint.g / 255f * k, paint.b / 255f * k);
                        }
                    }
                }
                else if (mode == 2)
                {
                    for (int i = vs0; i < ve0; i++)
                    {
                        uint hu = FmHash((uint)(i * 40503u ^ (int)(mdl.V[i].x * 211f) ^ (int)(mdl.V[i].z * 173f) ^ (int)(mdl.V[i].y * 87f)));
                        float k = 0.78f + 0.40f * ((hu & 0xff) / 255f);
                        float moss = ((hu >> 8) & 0xff) / 255f;
                        float r = Mathf.Lerp(0.27f, 0.16f, moss) * k, g = Mathf.Lerp(0.265f, 0.19f, moss) * k, b = Mathf.Lerp(0.25f, 0.13f, moss) * k;
                        vc[i] = FmCol(r, g, b);
                    }
                }
                else if (mode == 3)
                {
                    for (int i = vs0; i < ve0; i++)
                    {
                        int stripe = Mathf.FloorToInt((mdl.V[i].x / Mathf.Max(mdl.Size.x, 0.001f) + 0.5f) * 5f);
                        vc[i] = (stripe & 1) == 0 ? paint : paint2;
                    }
                }
                else if (mode == 6)
                {
                    for (int i = vs0; i < ve0; i++)
                    {
                        float t = mdl.V[i].y / H;
                        vc[i] = t > 0.42f && t < 0.74f ? paint2 : paint;
                    }
                }
                else if (mode == 4)
                {
                    for (int i = vs0; i < ve0; i++)
                    {
                        float t = mdl.V[i].y / H;
                        vc[i] = t < 0.50f ? FmCol(0.36f, 0.38f, 0.40f) : paint;
                    }
                }
            }
            for (int i = 0; i < vc.Length; i++) col.Add(vc[i]);
            for (int i = 0; i < ids.Length; i++) tris.Add(baseIdx + ids[i]);
        }

        void FmEmitVariantLite(PineVariant var, Vector3 pos, float yawDeg, Vector3 scale, Color32 tintMul,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris, bool usePartMaterialTint = false)
        {
            if (var == null || var.Parts == null) return;
            var rot = Quaternion.Euler(0f, yawDeg, 0f);
            var mtx = Matrix4x4.TRS(pos, rot, scale);
            foreach (var part in var.Parts)
            {
                if (part == null || part.Mesh == null) continue;
                var mesh = part.Mesh;
                var vs = mesh.vertices;
                var ns = mesh.normals;
                var cs = mesh.colors;
                int baseIdx = v.Count;
                Color32 partTint = tintMul;
                if (usePartMaterialTint && part.Materials != null && part.Materials.Length > 0 && part.Materials[0] != null)
                {
                    var mc = part.Materials[0].color;
                    partTint = FmCol(mc.r * tintMul.r / 255f, mc.g * tintMul.g / 255f, mc.b * tintMul.b / 255f);
                }
                for (int i = 0; i < vs.Length; i++)
                {
                    v.Add(mtx.MultiplyPoint3x4(vs[i]));
                    Vector3 nn = ns != null && ns.Length == vs.Length ? rot * ns[i] : Vector3.up;
                    nrm.Add(nn.sqrMagnitude > 1e-8f ? nn.normalized : Vector3.up);
                    if (cs != null && cs.Length == vs.Length)
                    {
                        Color c = cs[i];
                        col.Add(FmCol(c.r * partTint.r / 255f, c.g * partTint.g / 255f, c.b * partTint.b / 255f));
                    }
                    else col.Add(partTint);
                }
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var idx = mesh.GetIndices(s, false);
                    if (idx == null) continue;
                    for (int i = 0; i < idx.Length; i++) tris.Add(baseIdx + idx[i]);
                }
            }
        }

        // ---------------- building upgrade plan (shared predicate) ----------------

        enum FmBldKind { Prism, House, Landmark, Gas, City }

        // Data-driven urban classification (OSM building hull count per cell;
        // themes/houses knobs do not match real settlement density).
        const int FmUrbanMinHulls = 5;
        static bool FmUrbanCell(FmCellData d)
            => d != null && d.buildings != null && d.buildings.Count >= FmUrbanMinHulls;

        static int FmUrbanAnchorHull(FmCellData d)
        {
            int best = -1; float bestArea = -1f;
            if (d == null || d.buildings == null) return -1;
            for (int bi = 0; bi < d.buildings.Count; bi++)
            {
                var b = d.buildings[bi];
                int hn = b.hull != null ? b.hull.Length / 2 : 0;
                if (hn < 3) continue;
                float area2 = 0f;
                for (int k = 0; k < hn; k++)
                {
                    int k2 = (k + 1) % hn;
                    area2 += b.hull[k * 2] * b.hull[k2 * 2 + 1] - b.hull[k2 * 2] * b.hull[k * 2 + 1];
                }
                float area = Mathf.Abs(area2) * 0.5f;
                if (area > bestArea) { bestArea = area; best = bi; }
            }
            return best;
        }

        sealed class FmBldPlan
        {
            public FmBldKind kind;
            public int variant;
            public Vector3 pos;
            public float yawDeg;
            public float scale;
            public float baseY;
            public float w, d, h;
            public float footprint;
            public bool lowRise;
            public int citySet;   // 0 = CityBuildings (Buildings.obj), 1 = CityLowRise (detailed city2), 2 = CityLowRiseLod (light kit)
        }

        sealed class FmBldBudget
        {
            public int houses, landmarks, gas, city, cityLod;
            public float houseTris, lmTris, cityTris, cityLodTris;
            public int anchorBi = -2;
        }

        static void FmHullStats(FmBuilding b, out int hn, out float cx, out float cz, out float area,
            out float longest, out float lx, out float lz)
        {
            hn = b.hull.Length / 2;
            cx = 0f; cz = 0f;
            for (int k = 0; k < hn; k++) { cx += b.hull[k * 2]; cz += b.hull[k * 2 + 1]; }
            cx /= Mathf.Max(hn, 1); cz /= Mathf.Max(hn, 1);
            float area2 = 0f, l2 = -1f; lx = 1f; lz = 0f;
            for (int k = 0; k < hn; k++)
            {
                int k2 = (k + 1) % hn;
                float ax = b.hull[k * 2], az = b.hull[k * 2 + 1];
                float bx = b.hull[k2 * 2], bz = b.hull[k2 * 2 + 1];
                area2 += ax * bz - bx * az;
                float dx = bx - ax, dz = bz - az;
                float d2 = dx * dx + dz * dz;
                if (d2 > l2) { l2 = d2; lx = dx; lz = dz; }
            }
            area = Mathf.Abs(area2) * 0.5f;
            longest = Mathf.Sqrt(Mathf.Max(l2, 0.0001f));
            float ll = Mathf.Max(longest, 0.0001f);
            lx /= ll; lz /= ll;
        }

        // Natural real-metre scale of a kit mesh. City2 meshes are authored at
        // the diorama's semi-miniature scale, so meta.realWorldHeight maps
        // them to true storey heights; Buildings.obj is already real metres.
        static float FmCityNatScale(PineVariant v, CityBuildingFactory.Entry meta, int set)
        {
            if (set != 0 && meta != null && meta.realWorldHeight > 0.5f && v.Size.y > 0.05f)
                return Mathf.Clamp(meta.realWorldHeight / v.Size.y, 0.5f, 20f);
            return 1f;
        }

        // Uniform scale for model v inside hull(long × long) with roof target realH.
        static float FmCityScaleFor(PineVariant v, CityBuildingFactory.Entry meta, int set,
            float hullW, float hullD, float realH)
        {
            bool bld = set == 0;
            float hwMax = Mathf.Max(hullW, 0.1f), hdMin = Mathf.Min(hullW, hullD);
            if (hullD > hullW) { hwMax = Mathf.Max(hullD, 0.1f); hdMin = Mathf.Min(hullD, hullW); }
            float nat = FmCityNatScale(v, meta, set);
            float nw = Mathf.Max(v.Size.x * nat, 0.1f);
            float nd = Mathf.Max(v.Size.z * nat, 0.1f);
            float nh = Mathf.Max(v.Size.y * nat, 0.1f);
            float mw = Mathf.Max(nw, nd), md = Mathf.Min(nw, nd);
            float fitW = hwMax / mw, fitD = hdMin / md;
            float hFit = realH / nh;
            float fCap = bld ? 1.04f : 1.10f;
            float f = Mathf.Min(fCap, fitW, fitD, hFit * 1.06f);
            f = Mathf.Clamp(f, 0.34f, fCap);
            return nat * f;
        }

        // Picks the urban model + UNIFORM scale that best matches this hull's
        // real footprint and target roof height. Models keep their natural
        // real aspect (no stretching to fill the hull): a model is shrunk /
        // grown uniformly to fit inside the OSM footprint and the real height
        // target, and scored on how close its scale and height stay to the
        // natural fit, how much it overflows the hull, and how much of the
        // hull it leaves empty. Only variants within the remaining per-cell
        // triangle budget are considered; returns -1 when none fit.
        static int FmPickCityModel(PineVariant[] arr, int[] tris, CityBuildingFactory.Entry[] meta, int set,
            float hullW, float hullD, float area, float realH, uint hash, float budgetLeft,
            out float outSc, out float outScore)
        {
            outSc = 1f; outScore = float.MaxValue;
            if (arr == null || arr.Length == 0) return -1;
            int best = -1; float bestScore = float.MaxValue, bestSc = 1f;
            bool bld = set == 0;
            bool lodSet = set == 2;
            float hwMax = Mathf.Max(Mathf.Max(hullW, hullD), 0.1f);
            float hdMin = Mathf.Min(Mathf.Max(hullW, 0.1f), Mathf.Max(hullD, 0.1f));
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (v == null || v.Size.y < 0.05f) continue;
                int vt = tris != null && i < tris.Length ? tris[i] : 0;
                if (vt <= 0 || vt > budgetLeft) continue;
                var em = meta != null && i < meta.Length ? meta[i] : null;
                float nat = FmCityNatScale(v, em, set);
                float nw = Mathf.Max(v.Size.x * nat, 0.1f);
                float nd = Mathf.Max(v.Size.z * nat, 0.1f);
                float nh = Mathf.Max(v.Size.y * nat, 0.1f);
                float mw = Mathf.Max(nw, nd), md = Mathf.Min(nw, nd);
                float fitW = hwMax / mw, fitD = hdMin / md;
                float hFit = realH / nh;
                float fCap = bld ? 1.04f : 1.10f;
                float f = Mathf.Min(fCap, fitW, fitD, hFit * 1.06f);
                f = Mathf.Clamp(f, 0.34f, fCap);
                float sc = nat * f;
                float fw = nw * f, fd = nd * f, fh = nh * f;
                float fwMax = Mathf.Max(fw, fd), fdMin = Mathf.Min(fw, fd);
                float over = Mathf.Max(0f, fwMax / hwMax - 1.03f) + Mathf.Max(0f, fdMin / hdMin - 1.03f);
                float hRatio = fh / Mathf.Max(realH, 0.5f);
                float fill = Mathf.Min(1f, (fwMax * fdMin) / Mathf.Max(area, 4f));
                float score = Mathf.Abs(Mathf.Log(Mathf.Max(f, 0.05f))) * 1.25f
                            + Mathf.Abs(Mathf.Log(Mathf.Max(hRatio, 0.05f))) * 1.35f
                            + over * 6.0f
                            + (fh < 2.6f ? 0.45f : 0f)
                            + (1f - fill) * (bld ? 0.55f : 0.30f);
                if (bld)
                {
                    // Buildings.obj towers suit larger/taller hulls; keep them
                    // occasional on modest ones so the kit stays varied.
                    score += (area >= 170f && realH >= 9f) ? -0.50f : 0.34f;
                }
                if (lodSet)
                {
                    // Prefer the more detailed light-kit meshes; the 22-142 tri
                    // box-like ones only win when nothing else fits.
                    if (vt < 150) score += 0.50f;
                }
                uint j = ((hash >> 8) ^ (uint)(i * 2654435761u));
                score += (j & 0xff) / 255f * 0.28f;
                if (score < bestScore) { bestScore = score; best = i; bestSc = sc; }
            }
            outSc = bestSc; outScore = bestScore;
            return best;
        }

        // Cheapest-triangle variant (last-resort fallback once a cell's light
        // kit budget is exhausted) so every urban hull still gets a real model.
        static int FmPickCheapestCity(PineVariant[] arr, int[] tris, CityBuildingFactory.Entry[] meta, int set,
            float hullW, float hullD, float realH, out float outSc)
        {
            outSc = 1f;
            if (arr == null || arr.Length == 0) return -1;
            int best = -1, bestTris = int.MaxValue;
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (v == null) continue;
                int vt = tris != null && i < tris.Length ? tris[i] : 0;
                if (vt <= 0 || vt >= bestTris) continue;
                best = i; bestTris = vt;
                outSc = FmCityScaleFor(v, meta != null && i < meta.Length ? meta[i] : null, set, hullW, hullD, realH);
            }
            return best;
        }

        FmBldPlan FmPlanBuilding(FmCellData d, FmTileTheme th, FmBldBudget bud, int bi, FmBuilding b,
            float[] gh, int n, float x0, float z0, float invX, float invZ, int lod)
        {
            var plan = new FmBldPlan { kind = FmBldKind.Prism };
            if (!_fmDressReady || th == null) return plan;
            int hn; float cx, cz, area, longest, lx, lz;
            FmHullStats(b, out hn, out cx, out cz, out area, out longest, out lx, out lz);
            if (hn < 3) return plan;
            float minH = float.MaxValue;
            for (int k = 0; k < hn; k++)
            {
                float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                float hy = FmGridHeight(gh, n, (hx - x0) * invX, (hz - z0) * invZ);
                if (hy < minH) minH = hy;
            }
            if (minH > 1e8f) minH = b.baseY;
            uint h = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cx * 13f) ^ (int)(cz * 17f)));
            float r1 = (h & 0xffff) / 65535f;
            float r2 = ((h >> 16) & 0xffff) / 65535f;
            float r3 = ((h >> 8) & 0xffff) / 65535f;
            float yaw = Mathf.Atan2(-lz, lx) * Mathf.Rad2Deg;
            // True-metre target roof height for this hull (OSM levels/height
            // when matched, otherwise the Quirino low-rise footprint model).
            float realH = FullMapBuildingRules.HeightFor(area, h, b.levels, b.heightM);

            // Complete urban model fill: every urban cell (>=5 OSM hulls)
            // building hull gets a REAL model from the attached kits instead
            // of a facade box:
            //   LOD0  - detailed kit: CityLowRise (complete city2 buildings with
            //           windows/balconies/roofs, full source geometry) and the
            //           15 Buildings.obj towers (CityBuildings, with normal
            //           maps). Models keep natural real proportions and are
            //           scaled UNIFORMLY into the hull footprint + target height.
            //           Once the detailed triangle budget is spent the hull
            //           falls back to the light textured kit (CityLowRiseLod),
            //           never to a bare prism.
            //   LOD1  - light textured kit only (22-303 tri models on its own
            //           atlas): reads as real buildings at 400-900 m but costs
            //           a fraction of the detailed meshes.
            int bcount = d.buildings != null ? d.buildings.Count : 0;
            bool urban = bcount >= FmUrbanMinHulls;
            bool haveLow = _fmmCityLow != null && _fmmCityLow.Length > 0;
            bool haveBld = _fmmCityBld != null && _fmmCityBld.Length > 0;
            bool haveLod = _fmmCityLod != null && _fmmCityLod.Length > 0;
            if (urban && hn >= 3 && area >= 1f && (haveLow || haveBld || haveLod))
            {
                float hullW = Mathf.Max(longest, 0.5f);
                float hullD = Mathf.Max(area / hullW, 0.5f);
                int set = -1, vi = -1;
                float sc = 1f;
                if (lod == 0)
                {
                    float cap = bcount >= 80 ? 140000f : bcount >= 40 ? 100000f
                              : bcount >= 20 ? 70000f : 45000f;
                    float rem = Mathf.Max(cap - bud.cityTris, 0f);
                    int viLow = -1, viBld = -1;
                    float scLow = 1f, scBld = 1f, scoreLow = float.MaxValue, scoreBld = float.MaxValue;
                    if (haveLow)
                        viLow = FmPickCityModel(_fmmCityLow, _fmmCityLowTris, _fmmCityLowMeta, 1,
                            hullW, hullD, area, realH, h, rem, out scLow, out scoreLow);
                    if (haveBld)
                        viBld = FmPickCityModel(_fmmCityBld, _fmmCityBldTris, _fmmCityBldMeta, 0,
                            hullW, hullD, area, realH, h, rem, out scBld, out scoreBld);
                    if (viLow >= 0 || viBld >= 0)
                    {
                        if (viBld >= 0 && (viLow < 0 || scoreBld <= scoreLow))
                        { set = 0; vi = viBld; sc = scBld; }
                        else { set = 1; vi = viLow; sc = scLow; }
                    }
                }
                if (set < 0 && haveLod)
                {
                    // LOD1 cells, and LOD0 budget overflow, use the light kit.
                    float cap = bcount >= 80 ? 26000f : bcount >= 40 ? 18000f
                              : bcount >= 20 ? 12000f : 7000f;
                    float rem = Mathf.Max(cap - bud.cityLodTris, 0f);
                    int viLod = FmPickCityModel(_fmmCityLod, _fmmCityLodTris, _fmmCityLodMeta, 2,
                        hullW, hullD, area, realH, h, rem, out sc, out _);
                    if (viLod < 0)
                        viLod = FmPickCheapestCity(_fmmCityLod, _fmmCityLodTris, _fmmCityLodMeta, 2,
                            hullW, hullD, realH, out sc);
                    if (viLod >= 0) { set = 2; vi = viLod; }
                }
                if (set < 0 && lod == 0 && haveLow)
                {
                    // No light kit shipped: keep a detailed fallback instead.
                    vi = FmPickCheapestCity(_fmmCityLow, _fmmCityLowTris, _fmmCityLowMeta, 1,
                        hullW, hullD, realH, out sc);
                    if (vi >= 0) set = 1;
                }
                if (set >= 0)
                {
                    var arr = set == 0 ? _fmmCityBld : set == 1 ? _fmmCityLow : _fmmCityLod;
                    var tris = set == 0 ? _fmmCityBldTris : set == 1 ? _fmmCityLowTris : _fmmCityLodTris;
                    if (vi >= 0 && arr != null && vi < arr.Length && arr[vi] != null)
                    {
                        var v = arr[vi];
                        int vt = tris[vi];
                        // Align the model's longer horizontal side to the hull's
                        // long axis so the rectangular footprint fits cleanly.
                        bool swapAxis = v.Size.z > v.Size.x;
                        plan.kind = FmBldKind.City;
                        plan.variant = vi;
                        plan.citySet = set;
                        plan.lowRise = set != 0;
                        plan.pos = new Vector3(cx, minH - 0.35f, cz);
                        plan.yawDeg = yaw + (swapAxis ? 90f : 0f);
                        plan.scale = sc;
                        plan.baseY = minH - 0.35f;
                        plan.w = v.Size.x * sc; plan.d = v.Size.z * sc; plan.h = v.Size.y * sc;
                        plan.footprint = area;
                        bud.city++;
                        if (set == 2) { bud.cityLod++; bud.cityLodTris += vt; }
                        else bud.cityTris += vt;
                        return plan;
                    }
                }
            }

            // Landmark (commercial / school / church footprint): rare gas
            // station or one of the BuildingFactory kit blocks.
            if (th.landmarks > 0f && area >= 300f && hn <= 18 && bud.landmarks < 1)
            {
                if (_fmmGas != null && bud.gas < 1 && area >= 260f && r2 < 0.08f * th.landmarks && bud.lmTris + 19860f <= 20000f)
                {
                    float gs = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(area, 300f) * 2.2f) / 54.8f, 0.30f, 0.55f);
                    plan.kind = FmBldKind.Gas;
                    plan.variant = 0;
                    plan.pos = new Vector3(cx, minH - 0.30f, cz);
                    plan.yawDeg = yaw;
                    plan.scale = gs;
                    plan.baseY = minH - 0.30f;
                    plan.w = _fmmGas.Size.x * gs; plan.d = _fmmGas.Size.z * gs; plan.h = _fmmGas.Size.y * gs;
                    plan.footprint = area;
                    bud.gas++; bud.landmarks++; bud.lmTris += 19860f;
                    return plan;
                }
                if (_fmmBuildings != null && _fmmBuildings.Length > 0 && r1 < 0.30f + 0.62f * th.landmarks)
                {
                    int vi = (int)((h >> 20) % (uint)_fmmBuildings.Length);
                    var v = _fmmBuildings[vi];
                    int vt = _fmmBldTris[vi];
                    if (v != null && vt > 0 && bud.lmTris + vt <= 9000f)
                    {
                        float targetDim = Mathf.Clamp(Mathf.Sqrt(area) * 1.15f, 9f, 22f);
                        float sc = targetDim / Mathf.Max(v.Size.x, v.Size.z);
                        float lmCap = Mathf.Min(realH * 1.15f, 15f);
                        if (v.Size.y * sc > lmCap) sc = lmCap / Mathf.Max(v.Size.y, 0.1f);
                        sc = Mathf.Clamp(sc, 0.35f, 1.15f);
                        plan.kind = FmBldKind.Landmark;
                        plan.variant = vi;
                        plan.pos = new Vector3(cx, minH - 0.45f, cz);
                        plan.yawDeg = yaw;
                        plan.scale = sc;
                        plan.baseY = minH - 0.45f;
                        plan.w = v.Size.x * sc; plan.d = v.Size.z * sc; plan.h = v.Size.y * sc;
                        plan.footprint = area;
                        bud.landmarks++; bud.lmTris += vt;
                        return plan;
                    }
                }
            }

            // Residential atlas house: deterministic hash subset, budgeted
            // per cell (atlas triangles + count) so every tile stays light.
            if (th.houses > 0f && area >= 24f && area <= 420f && hn >= 3 && hn <= 14
                && _fmmHouses != null && _fmmHouses.Length > 0 && bud.houses < 4)
            {
                int vi = (int)((h >> 3) % (uint)_fmmHouses.Length);
                var v = _fmmHouses[vi];
                int vt = _fmmHouseTris[vi];
                if (v != null && vt > 0 && r3 < th.houses && bud.houseTris + vt <= 12000f)
                {
                    float targetW = Mathf.Min(longest, Mathf.Sqrt(area) * 1.12f);
                    float targetD = Mathf.Max(area / Mathf.Max(targetW, 1f), 4.0f);
                    float sc = Mathf.Min(targetW / Mathf.Max(v.Size.x, 0.1f), targetD / Mathf.Max(v.Size.z, 0.1f));
                    float houseCap = Mathf.Clamp(realH * 1.20f, 4.2f, 9.0f);
                    if (v.Size.y * sc > houseCap) sc = houseCap / Mathf.Max(v.Size.y, 0.1f);
                    sc = Mathf.Clamp(sc, 0.24f, 1.0f);
                    plan.kind = FmBldKind.House;
                    plan.variant = vi;
                    plan.pos = new Vector3(cx, minH - 0.35f, cz);
                    plan.yawDeg = yaw;
                    plan.scale = sc;
                    plan.baseY = minH - 0.35f;
                    plan.w = v.Size.x * sc; plan.d = v.Size.z * sc; plan.h = v.Size.y * sc;
                    plan.footprint = area;
                    bud.houses++; bud.houseTris += vt;
                    return plan;
                }
            }
            return plan;
        }

        // ---------------- brand signage (shared atlas, one submesh) ----------------

        // Nearest road vertex to a point (checks the cell and its 8 neighbours
        // so buildings on cell seams still face their street).
        float FmNearestRoadXZ(FmCellData d, float x, float z, out float rx, out float rz)
        {
            rx = x; rz = z;
            float best = float.MaxValue;
            int ci0 = d.ci, cz0 = d.cz;
            for (int dz = -1; dz <= 1; dz++)
            {
                int ncz = cz0 + dz;
                if (ncz < 0 || ncz >= FM_ROWS) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nci = ci0 + dx;
                    if (nci < 0 || nci >= FM_COLS) continue;
                    var nc = _fmCellData[ncz * FM_COLS + nci];
                    if (nc == null || nc.roadTop == null || nc.roadTop.Count < 6) continue;
                    var list = nc.roadTop;
                    for (int i = 0; i + 2 < list.Count; i += 3)
                    {
                        float vx = list[i], vz = list[i + 2];
                        float ddx = vx - x, ddz = vz - z;
                        float dd = ddx * ddx + ddz * ddz;
                        if (dd < best) { best = dd; rx = vx; rz = vz; }
                    }
                }
            }
            return best < 1e11f ? Mathf.Sqrt(best) : 9999f;
        }

        // Picks the hull edge whose outward normal best faces the street point.
        bool FmPickHullSignEdge(FmBuilding b, float rx, float rz,
            out Vector3 mid, out Vector3 outward, out float edgeLen)
        {
            mid = Vector3.zero; outward = Vector3.forward; edgeLen = 0f;
            int hn = b.hull.Length / 2;
            if (hn < 3) return false;
            float area2 = 0f, cx = 0f, cz = 0f;
            for (int k = 0; k < hn; k++)
            {
                int k2 = (k + 1) % hn;
                float ax = b.hull[k * 2], az = b.hull[k * 2 + 1];
                float bx = b.hull[k2 * 2], bz = b.hull[k2 * 2 + 1];
                area2 += ax * bz - bx * az;
                cx += ax; cz += az;
            }
            cx /= hn; cz /= hn;
            bool flip = area2 < 0f;
            float bestScore = -1e9f;
            for (int k = 0; k < hn; k++)
            {
                int i0 = k, i1 = (k + 1) % hn;
                if (flip) { int tmp = i0; i0 = i1; i1 = tmp; }
                float ax = b.hull[i0 * 2], az = b.hull[i0 * 2 + 1];
                float bx = b.hull[i1 * 2], bz = b.hull[i1 * 2 + 1];
                float dx = bx - ax, dz = bz - az;
                float len = Mathf.Sqrt(dx * dx + dz * dz);
                if (len < 3.2f) continue;
                Vector3 n = new Vector3(dz / len, 0f, -dx / len);
                float mx = (ax + bx) * 0.5f, mz = (az + bz) * 0.5f;
                float tx = rx - mx, tz = rz - mz;
                float tl = Mathf.Sqrt(tx * tx + tz * tz);
                if (tl < 0.01f) continue;
                float dot = (n.x * tx + n.z * tz) / tl;
                if (dot < 0.12f) continue;
                float score = len * (0.25f + dot);
                if (score > bestScore)
                {
                    bestScore = score;
                    mid = new Vector3(mx, 0f, mz);
                    outward = n;
                    edgeLen = len;
                }
            }
            return bestScore > -1e8f;
        }

        // Picks the prefab box side (plan yaw aligns local X with the hull's
        // longest edge) whose outward normal best faces the street point.
        bool FmPickPrefabSignEdge(FmBldPlan plan, float rx, float rz,
            out Vector3 mid, out Vector3 outward, out float edgeLen)
        {
            mid = Vector3.zero; outward = Vector3.forward; edgeLen = 0f;
            float yaw = plan.yawDeg * Mathf.Deg2Rad;
            Vector3 axX = new Vector3(Mathf.Cos(yaw), 0f, -Mathf.Sin(yaw));
            Vector3 axZ = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
            Vector3 c = new Vector3(plan.pos.x, 0f, plan.pos.z);
            float hw = plan.w * 0.5f, hd = plan.d * 0.5f;
            Vector3 tx = new Vector3(rx - c.x, 0f, rz - c.z);
            float tl = Mathf.Max(tx.magnitude, 0.01f);
            Vector3 dir = tx / tl;
            float bestScore = -1e9f;
            Vector3 bestMid = Vector3.zero, bestOut = Vector3.forward;
            float bestLen = 0f;
            void TrySide(Vector3 center, Vector3 n, float len)
            {
                if (len < 3.0f) return;
                float dot = Vector3.Dot(n, dir);
                if (dot < 0.10f) return;
                float score = len * (0.25f + dot);
                if (score > bestScore) { bestScore = score; bestMid = center; bestOut = n; bestLen = len; }
            }
            TrySide(c + axX * hw, axX, plan.d);
            TrySide(c - axX * hw, -axX, plan.d);
            TrySide(c + axZ * hd, axZ, plan.w);
            TrySide(c - axZ * hd, -axZ, plan.w);
            if (bestScore <= -1e8f) return false;
            mid = bestMid; outward = bestOut; edgeLen = bestLen;
            return true;
        }

        // Emits one fascia sign quad (4:1 atlas cell) slightly off the wall.
        bool FmEmitSignQuad(FmTexSlot slot, Vector3 mid, Vector3 outward,
            float groundY, float bldH, float edgeLen, BrandSignAtlas.SignRect rect)
        {
            if (rect == null || edgeLen < 2.0f || bldH < 1.8f) return false;
            float sw = Mathf.Min(edgeLen * 0.84f, 7.0f);
            // Keep the exact aspect of the atlas rect (all cells are 4:1).
            sw = Mathf.Min(sw, edgeLen * 0.94f);
            float sh = sw * rect.h / Mathf.Max(rect.w, 1);
            float maxH = Mathf.Max(0.45f, bldH - 0.65f);
            if (sh > maxH) { sh = maxH; sw = sh * rect.w / Mathf.Max(rect.h, 1); }
            if (sw < 1.6f || sh < 0.35f) return false;
            float yc = groundY + Mathf.Min(bldH - sh * 0.5f - 0.12f, 2.35f + sh * 0.55f);
            if (yc - sh * 0.5f < groundY + 1.4f) yc = groundY + Mathf.Min(bldH * 0.55f, 1.4f + sh * 0.5f);
            if (yc + sh * 0.5f > groundY + bldH + 0.05f) yc = groundY + bldH - sh * 0.5f - 0.04f;
            if (yc - sh * 0.5f < groundY + 0.35f) return false;
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(outward, up).normalized; // viewer-right from outside
            Vector3 c = new Vector3(mid.x, yc, mid.z) + outward * 0.12f;
            Vector3 lt = c - right * (sw * 0.5f) + up * (sh * 0.5f);
            Vector3 rt = c + right * (sw * 0.5f) + up * (sh * 0.5f);
            Vector3 rb = c + right * (sw * 0.5f) - up * (sh * 0.5f);
            Vector3 lb = c - right * (sw * 0.5f) - up * (sh * 0.5f);
            float size = BrandSignAtlas.Size;
            const float inset = 1.5f;
            float u0 = (rect.x + inset) / size, u1 = (rect.x + rect.w - inset) / size;
            float vTop = 1f - (rect.y + inset) / size, vBot = 1f - (rect.y + rect.h - inset) / size;
            int b = slot.V.Count;
            slot.V.Add(lt); slot.V.Add(rt); slot.V.Add(rb); slot.V.Add(lb);
            for (int k = 0; k < 4; k++) { slot.N.Add(outward); slot.C.Add(new Color32(255, 255, 255, 255)); }
            slot.Uv.Add(new Vector2(u0, vTop)); slot.Uv.Add(new Vector2(u1, vTop));
            slot.Uv.Add(new Vector2(u1, vBot)); slot.Uv.Add(new Vector2(u0, vBot));
            slot.T.Add(b); slot.T.Add(b + 1); slot.T.Add(b + 2);
            slot.T.Add(b); slot.T.Add(b + 2); slot.T.Add(b + 3);
            return true;
        }

        // Deterministic curated brand id for a building, drawn from the tile's
        // preferred real-brand list (generated in brand_signs.json).
        static string FmCuratedBrandId(FmCellData d, int bi, uint hsh)
        {
            string tile = FmTileNameAt((d.x0 + d.x1) * 0.5f, (d.z0 + d.z1) * 0.5f);
            var ids = BrandSignAtlas.QuadrantBrandIds(tile);
            if (ids != null && ids.Count > 0)
                return ids[(int)((hsh ^ (uint)(bi * 2654435761u)) % (uint)ids.Count)];
            var brands = BrandSignAtlas.Brands;
            if (brands != null && brands.Count > 0)
                return brands[(int)((hsh >> 5) % (uint)brands.Count)].id;
            return null;
        }

        // Tries to emit a sign for one building (OSM-matched brand or curated).
        bool FmTryEmitBuildingSign(FmTexSlot slot, FmCellData d, FmBuilding b, int bi,
            FmBldPlan plan, bool forceCurated, uint hsh, float minH, float realH)
        {
            string id = null;
            if (!string.IsNullOrEmpty(b.brand) && BrandSignAtlas.Get(b.brand) != null)
                id = b.brand;
            else if (forceCurated)
                id = FmCuratedBrandId(d, bi, hsh);
            if (string.IsNullOrEmpty(id)) return false;
            var rect = BrandSignAtlas.Get(id);
            if (rect == null) return false;
            Vector3 mid, outward; float edgeLen;
            float maxRoadDist = !string.IsNullOrEmpty(b.brand) ? 160f : 65f;
            if (plan.kind == FmBldKind.Prism || plan.kind == FmBldKind.Landmark || plan.kind == FmBldKind.Gas)
            {
                int hn; float cx, cz, area, longest, lx, lz;
                FmHullStats(b, out hn, out cx, out cz, out area, out longest, out lx, out lz);
                float dist = FmNearestRoadXZ(d, cx, cz, out float rx, out float rz);
                if (dist > maxRoadDist) return false;
                if (!FmPickHullSignEdge(b, rx, rz, out mid, out outward, out edgeLen)) return false;
                float gy = plan.kind == FmBldKind.Prism ? minH : plan.pos.y + 0.35f;
                float bh = plan.kind == FmBldKind.Prism ? realH : plan.h + 0.35f;
                return FmEmitSignQuad(slot, mid, outward, gy, bh, edgeLen, rect);
            }
            // Prefabs (city/lowrise/house): place on the actual box wall facing the street.
            {
                Vector3 c = plan.pos;
                float dist = FmNearestRoadXZ(d, c.x, c.z, out float rx, out float rz);
                if (dist > maxRoadDist) return false;
                if (!FmPickPrefabSignEdge(plan, rx, rz, out mid, out outward, out edgeLen)) return false;
                return FmEmitSignQuad(slot, mid, outward, c.y + 0.35f, plan.h + 0.35f, edgeLen, rect);
            }
        }

        // ---------------- per-cell dressing entry ----------------

        sealed class FmRng
        {
            uint _s;
            public FmRng(uint seed) { _s = seed == 0u ? 1u : seed; }
            public float Next()
            {
                _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5;
                return (_s & 0xffffffu) / 16777216f;
            }
        }

        static Color32 FmWhite() => new Color32(255, 255, 255, 255);

        // Coarse 64x64 per-cell occupancy grid (bit0 road, bit1 water,
        // bit2 trails, bit3 building bbox). Built once per cell-dressing call
        // so the exact FmNearTris/FmNearBuildings scans only run near features;
        // this keeps FullMap LOD rebuilds fast on Intel UHD.
        const int FmBlockN = 64;
        readonly byte[] _fmBlock = new byte[FmBlockN * FmBlockN];
        float _fmBlkX0, _fmBlkZ0, _fmBlkSX, _fmBlkSZ;

        void FmBeginBlockGrid(FmCellData d, float x0, float z0, float spanX, float spanZ,
            float roadPad, float waterPad, float trailPad, float bldPad)
        {
            Array.Clear(_fmBlock, 0, _fmBlock.Length);
            _fmBlkX0 = x0; _fmBlkZ0 = z0;
            _fmBlkSX = FmBlockN / Mathf.Max(spanX, 0.01f);
            _fmBlkSZ = FmBlockN / Mathf.Max(spanZ, 0.01f);
            FmMarkBlockTris(d.roadTop, x0, z0, x0 + spanX, z0 + spanZ, roadPad, 1);
            FmMarkBlockTris(d.water, x0, z0, x0 + spanX, z0 + spanZ, waterPad, 2);
            FmMarkBlockTris(d.trails, x0, z0, x0 + spanX, z0 + spanZ, trailPad, 4);
            if (bldPad > 0f && d.buildings != null)
            {
                for (int bi = 0; bi < d.buildings.Count; bi++)
                {
                    var b = d.buildings[bi];
                    int hn = b.hull.Length / 2;
                    if (hn < 3) continue;
                    float mnx = float.MaxValue, mxx = float.MinValue, mnz = float.MaxValue, mxz = float.MinValue;
                    for (int k = 0; k < hn; k++)
                    {
                        float hx = b.hull[k * 2], hz = b.hull[k * 2 + 1];
                        if (hx < mnx) mnx = hx; if (hx > mxx) mxx = hx;
                        if (hz < mnz) mnz = hz; if (hz > mxz) mxz = hz;
                    }
                    FmMarkBlockRect(mnx - bldPad, mnz - bldPad, mxx + bldPad, mxz + bldPad, 8);
                }
            }
        }

        void FmMarkBlockTris(List<float> src, float x0, float z0, float x1, float z1, float pad, byte bit)
        {
            if (pad <= 0f || src == null || src.Count < 9) return;
            for (int i = 0; i + 8 < src.Count; i += 9)
            {
                float ax = src[i], az = src[i + 2], bx = src[i + 3], bz = src[i + 5], cx = src[i + 6], cz = src[i + 8];
                float mnx = Mathf.Min(ax, Mathf.Min(bx, cx)) - pad, mxx = Mathf.Max(ax, Mathf.Max(bx, cx)) + pad;
                float mnz = Mathf.Min(az, Mathf.Min(bz, cz)) - pad, mxz = Mathf.Max(az, Mathf.Max(bz, cz)) + pad;
                if (mxx < x0 || mnx > x1 || mxz < z0 || mnz > z1) continue;
                FmMarkBlockRect(mnx, mnz, mxx, mxz, bit);
            }
        }

        void FmMarkBlockRect(float mnx, float mnz, float mxx, float mxz, byte bit)
        {
            int ix0 = Mathf.Clamp((int)Mathf.Floor((mnx - _fmBlkX0) * _fmBlkSX), 0, FmBlockN - 1);
            int ix1 = Mathf.Clamp((int)Mathf.Floor((mxx - _fmBlkX0) * _fmBlkSX), 0, FmBlockN - 1);
            int iz0 = Mathf.Clamp((int)Mathf.Floor((mnz - _fmBlkZ0) * _fmBlkSZ), 0, FmBlockN - 1);
            int iz1 = Mathf.Clamp((int)Mathf.Floor((mxz - _fmBlkZ0) * _fmBlkSZ), 0, FmBlockN - 1);
            for (int iz = iz0; iz <= iz1; iz++)
            {
                int row = iz * FmBlockN;
                for (int ix = ix0; ix <= ix1; ix++) _fmBlock[row + ix] |= bit;
            }
        }

        byte FmBlockAt(float x, float z)
        {
            int ix = Mathf.Clamp((int)Mathf.Floor((x - _fmBlkX0) * _fmBlkSX), 0, FmBlockN - 1);
            int iz = Mathf.Clamp((int)Mathf.Floor((z - _fmBlkZ0) * _fmBlkSZ), 0, FmBlockN - 1);
            return _fmBlock[(iz << 6) + ix];
        }

        // ---------------- asphalt road corridors ----------------
        // Data: Resources/Data/fullmap_asphalt.json (world-metre polylines,
        // generated by Tools/extract_fullmap_asphalt.js from OSM + the race
        // route). Road triangles whose centroid lies within FmAsphTol of a
        // line are flagged asphalt in the Karera/RoadSkin vertex colour blue
        // channel (b = 255 asphalt, 0 concrete) so the shader draws the
        // asphalt texture instead of concrete slabs.
        [System.Serializable]
        public class FmAsphaltLine { public float[] p; }
        [System.Serializable]
        public class FmAsphaltFile { public FmAsphaltLine[] lines; }

        float[] _fmAsphSeg; // x1,z1,x2,z2 per segment
        Dictionary<long, List<int>> _fmAsphGrid;
        const float FmAsphCell = 100f;
        const float FmAsphTol = 8f;
        static long FmAsphKey(int gx, int gz) => ((long)(gx + 10000) << 32) | (uint)(gz + 10000);
        static bool _fmAsphaltLogged;

        void LoadFmAsphaltRoads()
        {
            _fmAsphSeg = null; _fmAsphGrid = null;
            var ta = Resources.Load<TextAsset>("Data/fullmap_asphalt");
            if (ta == null) return;
            try
            {
                var file = JsonUtility.FromJson<FmAsphaltFile>(ta.text);
                if (file == null || file.lines == null) return;
                var segs = new List<float>();
                foreach (var l in file.lines)
                {
                    if (l == null || l.p == null) continue;
                    for (int i = 0; i + 3 < l.p.Length; i += 2)
                    {
                        segs.Add(l.p[i]); segs.Add(l.p[i + 1]); segs.Add(l.p[i + 2]); segs.Add(l.p[i + 3]);
                    }
                }
                if (segs.Count == 0) return;
                var arr = segs.ToArray();
                var grid = new Dictionary<long, List<int>>();
                int n = arr.Length / 4;
                for (int i = 0; i < n; i++)
                {
                    float ax = arr[i * 4], az = arr[i * 4 + 1], bx = arr[i * 4 + 2], bz = arr[i * 4 + 3];
                    int ix0 = Mathf.FloorToInt(Mathf.Min(ax, bx) / FmAsphCell), ix1 = Mathf.FloorToInt(Mathf.Max(ax, bx) / FmAsphCell);
                    int iz0 = Mathf.FloorToInt(Mathf.Min(az, bz) / FmAsphCell), iz1 = Mathf.FloorToInt(Mathf.Max(az, bz) / FmAsphCell);
                    // register the segment in the 3x3 cell ring around its bbox
                    for (int ix = ix0 - 1; ix <= ix1 + 1; ix++)
                        for (int iz = iz0 - 1; iz <= iz1 + 1; iz++)
                        {
                            long k = FmAsphKey(ix, iz);
                            if (!grid.TryGetValue(k, out var lst)) { lst = new List<int>(); grid[k] = lst; }
                            lst.Add(i);
                        }
                }
                _fmAsphSeg = arr; _fmAsphGrid = grid;
                Debug.Log($"TrackBuilder: asphalt road corridors loaded (lines={file.lines.Length} segs={n})");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"TrackBuilder: asphalt roads parse failed ({e.Message})");
                _fmAsphSeg = null; _fmAsphGrid = null;
            }
        }

        bool FmIsAsphaltAt(float x, float z)
        {
            var seg = _fmAsphSeg;
            if (seg == null || _fmAsphGrid == null) return false;
            int ix = Mathf.FloorToInt(x / FmAsphCell), iz = Mathf.FloorToInt(z / FmAsphCell);
            if (!_fmAsphGrid.TryGetValue(FmAsphKey(ix, iz), out var lst)) return false;
            const float tol2 = FmAsphTol * FmAsphTol;
            for (int j = 0; j < lst.Count; j++)
            {
                int i = lst[j] * 4;
                float ax = seg[i], az = seg[i + 1], vx = seg[i + 2] - ax, vz = seg[i + 3] - az;
                float L = vx * vx + vz * vz;
                float t = L > 1e-9f ? ((x - ax) * vx + (z - az) * vz) / L : 0f;
                t = Mathf.Clamp01(t);
                float dx = x - (ax + vx * t), dz = z - (az + vz * t);
                if (dx * dx + dz * dz <= tol2) return true;
            }
            return false;
        }

        // ---------------- procedural road surface skin (LOD0) ----------------

        struct FmRoadSkinVert { public float lf, lon, w, x, y, z; }

        // Procedural road surface skin: concrete/asphalt grain + lane lines are
        // generated in the Karera/RoadSkin shader from the converter-baked
        // ribbon attributes (UV = lf 0..1 across the drawn carriageway, lon =
        // centreline arc length in metres; vertex colour = encoded drawn width
        // and road kind). No atlas panels: lines are smooth, continuous and
        // anti-aliased across the whole ribbon. Each runtime roadTop triangle
        // is lifted and subdivided with the exact same rules as
        // AddFmOverlay/EmitRoad so the skin hugs the drawn road collider and
        // never lets the dark road mesh poke through. Collision and audit road
        // geometry stay untouched.
        void FmEmitCityKitRoads(FmTexSlot slot, FmCellData d, float[] gh, int n,
            float invX, float invZ, float x0, float z0, float spanX, float spanZ)
        {
            var src = d.roadTop;
            if (src == null || src.Count < 9) return;
            float splitLen = Mathf.Max(spanX / Mathf.Max(n, 1), spanZ / Mathf.Max(n, 1)) * 1.5f;
            int emitted = 0;

            FmRoadSkinVert Mid(FmRoadSkinVert a, FmRoadSkinVert b)
            {
                FmRoadSkinVert m;
                m.lf = (a.lf + b.lf) * 0.5f;
                m.lon = (a.lon + b.lon) * 0.5f;
                m.w = (a.w + b.w) * 0.5f;
                m.x = (a.x + b.x) * 0.5f;
                m.z = (a.z + b.z) * 0.5f;
                m.y = (a.y + b.y) * 0.5f;
                m.y = FmRoadLiftY(new Vector3(m.x, m.y, m.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                return m;
            }

            void EmitLeaf(FmRoadSkinVert v0, FmRoadSkinVert v1, FmRoadSkinVert v2, int kind, float lift, bool asphalt)
            {
                if (kind < 0 || kind > 3) kind = 0;
                byte kb = (byte)(kind * 64 + 32);
                byte ab = asphalt ? (byte)255 : (byte)0; // surface flag: 255 asphalt, 0 concrete
                int baseIdx = slot.V.Count;
                void AddVert(FmRoadSkinVert q)
                {
                    slot.V.Add(new Vector3(q.x, q.y + lift, q.z));
                    slot.N.Add(Vector3.up);
                    slot.Uv.Add(new Vector2(q.lf, q.lon));
                    float wClamped = Mathf.Clamp(q.w, 0.2f, 16f);
                    byte wb = (byte)Mathf.Clamp(Mathf.RoundToInt(wClamped / 16f * 255f), 0, 255);
                    slot.C.Add(new Color32(wb, kb, ab, 255));
                }
                AddVert(v0); AddVert(v1); AddVert(v2);
                // front-face winding matches AddFmOverlay (0, 2, 1)
                slot.T.Add(baseIdx);
                slot.T.Add(baseIdx + 2);
                slot.T.Add(baseIdx + 1);
                emitted++;
            }

            void SplitEmit(FmRoadSkinVert v0, FmRoadSkinVert v1, FmRoadSkinVert v2, int depth, int kind, float lift, bool asphalt)
            {
                bool doSplit = false;
                if (depth < 3)
                {
                    float e01 = (v0.x - v1.x) * (v0.x - v1.x) + (v0.z - v1.z) * (v0.z - v1.z);
                    float e12 = (v1.x - v2.x) * (v1.x - v2.x) + (v1.z - v2.z) * (v1.z - v2.z);
                    float e20 = (v2.x - v0.x) * (v2.x - v0.x) + (v2.z - v0.z) * (v2.z - v0.z);
                    doSplit = Mathf.Max(e01, Mathf.Max(e12, e20)) > splitLen * splitLen;
                }
                if (!doSplit && depth < 5)
                {
                    float ccx = (v0.x + v1.x + v2.x) / 3f, ccz = (v0.z + v1.z + v2.z) / 3f;
                    float planeY = (v0.y + v1.y + v2.y) / 3f;
                    float gridY = (ccx >= x0 && ccx <= x0 + spanX && ccz >= z0 && ccz <= z0 + spanZ)
                        ? FmGridHeight(gh, n, (ccx - x0) * invX, (ccz - z0) * invZ)
                        : FmHeightAt(ccx, ccz);
                    doSplit = gridY > planeY + 0.05f;
                }
                if (doSplit)
                {
                    var m01 = Mid(v0, v1);
                    var m12 = Mid(v1, v2);
                    var m20 = Mid(v2, v0);
                    SplitEmit(v0, m01, m20, depth + 1, kind, lift, asphalt);
                    SplitEmit(m01, v1, m12, depth + 1, kind, lift, asphalt);
                    SplitEmit(m20, m12, v2, depth + 1, kind, lift, asphalt);
                    SplitEmit(m01, m12, m20, depth + 1, kind, lift, asphalt);
                    return;
                }
                EmitLeaf(v0, v1, v2, kind, lift, asphalt);
            }

            int triCount = src.Count / 9;
            bool haveSkin = d.roadSkinTile != null && d.roadSkinTile.Count >= triCount
                            && d.roadSkinLf != null && d.roadSkinLf.Count >= triCount * 3
                            && d.roadSkinLon != null && d.roadSkinLon.Count >= triCount * 3
                            && d.roadSkinWidth != null && d.roadSkinWidth.Count >= triCount * 3;
            for (int i = 0, tri = 0; i + 8 < src.Count; i += 9, tri++)
            {
                float ax = src[i], ay = src[i + 1], az = src[i + 2];
                float bx = src[i + 3], by = src[i + 4], bz = src[i + 5];
                float cx = src[i + 6], cy = src[i + 7], cz = src[i + 8];
                int kind = 0;
                float l0, l1, l2, o0, o1, o2, w0, w1, w2;
                if (haveSkin)
                {
                    kind = d.roadSkinTile[tri];
                    l0 = d.roadSkinLf[tri * 3]; l1 = d.roadSkinLf[tri * 3 + 1]; l2 = d.roadSkinLf[tri * 3 + 2];
                    o0 = d.roadSkinLon[tri * 3]; o1 = d.roadSkinLon[tri * 3 + 1]; o2 = d.roadSkinLon[tri * 3 + 2];
                    w0 = d.roadSkinWidth[tri * 3]; w1 = d.roadSkinWidth[tri * 3 + 1]; w2 = d.roadSkinWidth[tri * 3 + 2];
                }
                else
                {
                    float fw = Mathf.Clamp(FullMapMapStyle.TriangleWidth(ax, az, bx, bz, cx, cz), 0.5f, 8f);
                    l0 = 0f; l1 = 1f; l2 = 0f;
                    o0 = ax + az; o1 = bx + bz; o2 = cx + cz;
                    w0 = fw; w1 = fw; w2 = fw;
                }
                var r0 = new FmRoadSkinVert { lf = l0, lon = o0, w = w0, x = ax, y = ay, z = az };
                var r1 = new FmRoadSkinVert { lf = l1, lon = o1, w = w1, x = bx, y = by, z = bz };
                var r2 = new FmRoadSkinVert { lf = l2, lon = o2, w = w2, x = cx, y = cy, z = cz };
                r0.y = FmRoadLiftY(new Vector3(r0.x, r0.y, r0.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                r1.y = FmRoadLiftY(new Vector3(r1.x, r1.y, r1.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                r2.y = FmRoadLiftY(new Vector3(r2.x, r2.y, r2.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                // Constant lift: a per-triangle random offset (even 1 cm) opened
                // camera-facing slivers at shared triangle edges on low-angle
                // views, exposing the dark road layer underneath as seams along
                // the carriageway. Every triangle gets the exact same offset so
                // the skin stays watertight with the road-top mesh below.
                const float lift = 0.045f;
                bool asphalt = FmIsAsphaltAt((r0.x + r1.x + r2.x) / 3f, (r0.z + r1.z + r2.z) / 3f);
                if (asphalt && !_fmAsphaltLogged)
                {
                    _fmAsphaltLogged = true;
                    Debug.Log($"TrackBuilder: asphalt road skin in cell {d.ci},{d.cz}");
                }
                SplitEmit(r0, r1, r2, 0, kind, lift, asphalt);
            }
            if (emitted > 0)
            {
                if (_fmCityKitRoadCells.Add(d.id)) _fmCityKitRoadTris += emitted;
                if (!_fmCityKitRoadLogged)
                {
                    _fmCityKitRoadLogged = true;
                    UnityEngine.Debug.Log($"TrackBuilder: road skin placed in cell {d.ci},{d.cz} (skin tris={emitted})");
                }
            }
        }

        static bool _fmApronLogged;
        static int _fmApronTris;

        // Textured concrete roadside apron (LOD0): the flat 2.6 m shoulder
        // strip beside every road edge, drawn with the road concrete material
        // (Karera/RoadSkin, kind 0 = plain concrete, no lines) at the road
        // skin's +0.045 m lift so it is flush with the carriageway and hides
        // the vertex-coloured Karera/Lite apron underneath (kept for LOD1+).
        // World-XZ texture: the concrete runs continuously from road to
        // roadside.
        void FmEmitConcreteAprons(FmTexSlot slot, FmCellData d, float[] gh, int n,
            float invX, float invZ, float x0, float z0, float spanX, float spanZ)
        {
            var src = d.roadShoulder;
            if (src == null || src.Count < 18) return;
            const float lift = 0.045f;
            int emitted = 0;
            var plain = new Color32(0, 32, 0, 255); // width byte 0, kind 0, concrete (blue 0)
            void Tri(Vector3 a, Vector3 b, Vector3 c)
            {
                // Keep the rendered face pointing up regardless of edge winding.
                if (Vector3.Cross(b - a, c - a).y > 0f) { Vector3 t = b; b = c; c = t; }
                int bi = slot.V.Count;
                slot.V.Add(a); slot.V.Add(b); slot.V.Add(c);
                slot.N.Add(Vector3.up); slot.N.Add(Vector3.up); slot.N.Add(Vector3.up);
                slot.C.Add(plain); slot.C.Add(plain); slot.C.Add(plain);
                slot.Uv.Add(Vector2.zero); slot.Uv.Add(Vector2.zero); slot.Uv.Add(Vector2.zero);
                slot.T.Add(bi); slot.T.Add(bi + 2); slot.T.Add(bi + 1);
                emitted++;
            }
            for (int i = 0; i + 17 < src.Count; i += 18)
            {
                Vector3 tA = new Vector3(src[i], src[i + 1], src[i + 2]);
                Vector3 tB = new Vector3(src[i + 3], src[i + 4], src[i + 5]);
                Vector3 sB = new Vector3(src[i + 6], src[i + 7], src[i + 8]);
                Vector3 sA = new Vector3(src[i + 15], src[i + 16], src[i + 17]);
                tA.y = FmRoadLiftY(tA, gh, n, invX, invZ, x0, z0, spanX, spanZ) + lift;
                tB.y = FmRoadLiftY(tB, gh, n, invX, invZ, x0, z0, spanX, spanZ) + lift;
                sA.y = tA.y; sB.y = tB.y; // flat extension, same level as road edge
                Tri(tA, tB, sB);
                Tri(tA, sB, sA);
            }
            if (emitted > 0)
            {
                _fmApronTris += emitted;
                if (!_fmApronLogged)
                {
                    _fmApronLogged = true;
                    UnityEngine.Debug.Log($"TrackBuilder: concrete aprons in cell {d.ci},{d.cz} (tris={emitted})");
                }
            }
        }

        // One oak tree accepted by the shared oak placement stream.
        struct FmOakSpot
        {
            public float x, z, y;
            public float targetH;
            public float yawDeg;
            public float widthMul;
            public float brightness;
            public int variant;
        }

        // Shared oak placement for ALL LODs (near LOD0/LOD1 3D models and far
        // LOD2 2D cards).  One function builds the accepted spot list per cell
        // from a fixed seed, draw order, acceptance test and variant pick, so
        // far cards always sit on the near trees and cannot drift.  Callers
        // take a prefix of the list: LOD0 full, LOD1 first 40% (max 120/80),
        // LOD2 full in forest cells / first 60% (max 140) in open cells.
        List<FmOakSpot> FmCollectOaks(FmCellData d, float[] gh, int n, float spanX, float spanZ,
            float x0, float z0, out int fullTarget, out bool cellForest)
        {
            var spots = new List<FmOakSpot>();
            fullTarget = 0;
            cellForest = false;
            var th = FmThemeOf(d);
            if (th == null || _fmmOaks == null || _fmmOaks.Length == 0) return spots;
            float invX = n / spanX, invZ = n / spanZ;
            FmBeginBlockGrid(d, x0, z0, spanX, spanZ, 9f, 3f, 2.5f, 5.5f);
            float CellY(float x, float z) => FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
            bool Free(float x, float z, float roadR, float waterR, float trailR, float bldR, float minNy)
            {
                byte blk = FmBlockAt(x, z);
                if (roadR > 0f && (blk & 1) != 0 && FmNearTris(d.roadTop, x, z, roadR)) return false;
                if (waterR > 0f && (blk & 2) != 0 && FmNearTris(d.water, x, z, waterR)) return false;
                if (trailR > 0f && (blk & 4) != 0 && FmNearTris(d.trails, x, z, trailR)) return false;
                if (bldR > 0f && (blk & 8) != 0 && d.buildings.Count > 0 && FmNearBuildings(d.buildings, x, z, bldR)) return false;
                float hx1 = FmHeightAt(x + 4f, z), hx0 = FmHeightAt(x - 4f, z);
                float hz1 = FmHeightAt(x, z + 4f), hz0 = FmHeightAt(x, z - 4f);
                float ny = new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized.y;
                if (ny < minNy) return false;
                return true;
            }
            // GLSL-style smoothstep thresholds (Unity Mathf.SmoothStep is an
            // interpolation from..to, not an edge0/edge1 threshold).
            float SStep(float e0, float e1, float x)
            {
                float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-5f));
                return t * t * (3f - 2f * t);
            }
            string theme = th.theme ?? "valley";
            float oakKnob = Mathf.Clamp(th.oaks, 0f, 1.5f);
            int baseTarget = oakKnob <= 0.001f ? 0 : Mathf.Clamp(Mathf.RoundToInt(8f * oakKnob), 1, 12);
            cellForest = FullMapForests.OverlapsRect(x0, z0, x0 + spanX, z0 + spanZ);
            if (cellForest) baseTarget = Mathf.Clamp(Mathf.RoundToInt(baseTarget * 2.2f) + 5, 12, 32);
            fullTarget = baseTarget * 10;
            if (fullTarget <= 0) return spots;
            int bcount = d.buildings != null ? d.buildings.Count : 0;
            var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x4f1bbcdcu)));
            int attemptsMax = fullTarget * 6;
            for (int att = 0; att < attemptsMax && spots.Count < fullTarget; att++)
            {
                // Fixed random draw order and acceptance: the accepted list is
                // identical at every LOD, only the prefix length changes.
                float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                float rModel = rng.Next(), rH = rng.Next(), rYaw = rng.Next(), rW = rng.Next();
                float rRoll = rng.Next(), rUrban = rng.Next(), rTint = rng.Next();
                float h = CellY(x, z);
                if (h > 780f) continue;
                float stand = SStep(0.30f, 0.62f, FmNoise(x * 0.0024f + 9.0f, z * 0.0024f - 3.0f));
                float clump = SStep(0.46f, 0.70f, FmNoise(x * 0.0065f + 17.3f, z * 0.0065f - 9.1f));
                float elevW = 1f - 0.65f * SStep(420f, 700f, h);
                float forestW = FullMapForests.WeightAt(x, z);
                float p;
                if (forestW > 0f)
                    p = Mathf.Clamp(0.55f + 0.45f * forestW, 0.05f, 1f)
                        * (1f - 0.30f * SStep(480f, 780f, h));
                else
                    p = Mathf.Clamp((0.06f + 0.26f * stand + 0.34f * clump) * elevW, 0.02f, 0.55f);
                if (rRoll > p) continue;
                float urbanSkip = bcount >= 5 ? Mathf.Clamp01((bcount - 5f) / 135f) * 0.55f : 0f;
                if (urbanSkip > 0f && rUrban < urbanSkip) continue;
                float bldR = bcount >= 80 ? 5.5f : bcount >= 40 ? 5.0f : 4.5f;
                if (!Free(x, z, 7.5f, 3.0f, 2.5f, bldR, 0.80f)) continue;
                int vi = Mathf.Clamp((int)(rModel * _fmmOaks.Length), 0, _fmmOaks.Length - 1);
                var pick = _fmmOaks[vi];
                if (pick == null || pick.Size.y < 0.05f) continue;
                FmOakSpot sp;
                sp.x = x; sp.z = z; sp.y = CellY(x, z) - 0.18f;
                sp.targetH = Mathf.Lerp(5.0f, 10.0f, Mathf.Pow(rH, 1.1f));
                sp.yawDeg = rYaw * 360f;
                sp.widthMul = 0.88f + 0.26f * rW;
                sp.brightness = Mathf.Lerp(222f, 255f, rTint);
                sp.variant = vi;
                spots.Add(sp);
            }
            return spots;
        }

        // Far LOD2 oaks: 2D crossed-card billboards from the shared oak stream
        // (FmCollectOaks), so far cards keep the exact near-tree positions and
        // never pop when a cell changes LOD. 8 verts / 4 tris per tree.
        void AddFmFarOaks(FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris)
        {
            if (!_fmDressReady || _fmmOaks == null || _fmmOaks.Length == 0) return;
                            var spots = FmCollectOaks(d, gh, n, spanX, spanZ, x0, z0, out int fullTarget, out bool cellForest);
            if (spots.Count == 0) return;
            int target = cellForest ? Mathf.Min(360, fullTarget) : Mathf.Min(140, Mathf.CeilToInt(fullTarget * 0.60f));
            Color32 cBot = FmCol(0.13f, 0.24f, 0.08f);
            Color32 cTop = FmCol(0.22f, 0.36f, 0.13f);
            int count = Mathf.Min(spots.Count, target);
            for (int i = 0; i < count; i++)
            {
                var sp = spots[i];
                var mapOv = FmMapOverride(d.id, 1, i);
                if (mapOv != null)
                {
                    if (mapOv.del == 1) continue;
                    float osc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                    sp.x += mapOv.dx; sp.z += mapOv.dz; sp.y += mapOv.dy;
                    sp.yawDeg += mapOv.dyaw; sp.targetH *= osc;
                }
                float cardW = Mathf.Max(sp.targetH * 0.75f, 1.8f);
                FmEmitFarCard(v, nrm, col, tris, sp.x, sp.y, sp.z, cardW * 0.5f, cardW * 0.5f,
                    sp.targetH, sp.yawDeg, cBot, cTop);
            }
        }

        // Row axis of a corn field: the longest outer edge (rows run along it).
        static void FmCornRowAxis(in FullMapFarmland.Poly poly, out float ex, out float ez)
        {
            var rg = poly.rings;
            int rs = poly.ringStart[0], rl = poly.ringLen[0];
            float best = -1f; ex = 1f; ez = 0f;
            for (int i = 0; i < rl; i++)
            {
                int j = i + 1 == rl ? 0 : i + 1;
                float dx = rg[rs + j * 2] - rg[rs + i * 2], dz = rg[rs + j * 2 + 1] - rg[rs + i * 2 + 1];
                float l2 = dx * dx + dz * dz;
                if (l2 > best) { best = l2; ex = dx; ez = dz; }
            }
            if (best < 25f) { ex = 1f; ez = 0f; return; }
            float el = Mathf.Sqrt(ex * ex + ez * ez);
            ex /= el; ez /= el;
        }

        // Upper-bound count of row-grid plants of one field inside the cell rect.
        static double FmCornGridUpper(in FullMapFarmland.Poly poly, float x0, float z0, float spanX, float spanZ)
        {
            FmCornRowAxis(in poly, out float ex, out float ez);
            float rx = -ez, rz = ex;
            var rg = poly.rings;
            int rs = poly.ringStart[0], rl = poly.ringLen[0];
            float u0 = float.MaxValue, u1 = float.MinValue, v0 = float.MaxValue, v1 = float.MinValue;
            for (int i = 0; i < rl; i++)
            {
                float qx = rg[rs + i * 2], qz = rg[rs + i * 2 + 1];
                float ru = qx * ex + qz * ez, rv = qx * rx + qz * rz;
                if (ru < u0) u0 = ru; if (ru > u1) u1 = ru;
                if (rv < v0) v0 = rv; if (rv > v1) v1 = rv;
            }
            float cu0 = float.MaxValue, cu1 = float.MinValue, cv0 = float.MaxValue, cv1 = float.MinValue;
            for (int c = 0; c < 4; c++)
            {
                float qx = (c & 1) == 0 ? x0 : x0 + spanX, qz = (c & 2) == 0 ? z0 : z0 + spanZ;
                float qu = qx * ex + qz * ez, qv = qx * rx + qz * rz;
                if (qu < cu0) cu0 = qu; if (qu > cu1) cu1 = qu;
                if (qv < cv0) cv0 = qv; if (qv > cv1) cv1 = qv;
            }
            float uLo = Mathf.Max(u0, cu0), uHi = Mathf.Min(u1, cu1);
            float vLo = Mathf.Max(v0, cv0), vHi = Mathf.Min(v1, cv1);
            if (uLo >= uHi || vLo >= vHi) return 0;
            double nu = Math.Floor((uHi - uLo) / FmCornPlantStep) + 1.0;
            double nv = Math.Floor((vHi - vLo) / FmCornRowStep) + 1.0;
            return nu * nv;
        }

        // Corn field cover: ground row canopy quads (LOD0+LOD1) and crossed-card
        // corn plants in rows across the whole field (LOD0).
        void FmCornFieldCover(List<FmTexSlot> batch, FmCellData d, float x0, float z0, float spanX, float spanZ, bool lod0,
            Func<float, float, float> CellY, Func<float, float, float, float, float, float, float, bool> Free)
        {
            if (FullMapFarmland.CornCount == 0) return;
            if (!FullMapFarmland.OverlapsRect(x0, z0, x0 + spanX, z0 + spanZ, FullMapFarmland.CornKind)) return;
            FullMapFarmland.QueryRect(x0, z0, x0 + spanX, z0 + spanZ, FullMapFarmland.CornKind, _fmCornCoverPolys);
            int np = _fmCornCoverPolys.Count;
            if (np == 0) return;
            var groundMat = CornFactory.GroundMat();
            var spriteMat = lod0 ? CornFactory.SpriteMat() : null;
            FmTexSlot gslot = groundMat != null ? FmTexSlotFor(batch, groundMat) : null;
            FmTexSlot cslot = spriteMat != null ? FmTexSlotFor(batch, spriteMat) : null;
            int quads = 0, plants = 0, stride = 0;

            // ---- 1) ground canopy rows (opaque, slightly inside the field edge) ----
            if (gslot != null)
            {
                const float q = FmCornGroundQuad, hq = q * 0.5f;
                int maxQ = FmCornGroundTris / 2;
                for (int pi = 0; pi < np && quads < maxQ; pi++)
                {
                    var poly = _fmCornCoverPolys[pi];
                    FmCornRowAxis(in poly, out float ex, out float ez);
                    float rx = -ez, rz = ex;
                    float bx0 = Mathf.Max(poly.minX, x0), bx1 = Mathf.Min(poly.maxX, x0 + spanX);
                    float bz0 = Mathf.Max(poly.minZ, z0), bz1 = Mathf.Min(poly.maxZ, z0 + spanZ);
                    if (bx1 - bx0 < q || bz1 - bz0 < q) continue;
                    int gx0 = Mathf.CeilToInt((bx0 - hq) / q), gx1 = Mathf.FloorToInt((bx1 - hq) / q);
                    int gz0 = Mathf.CeilToInt((bz0 - hq) / q), gz1 = Mathf.FloorToInt((bz1 - hq) / q);
                    for (int gz = gz0; gz <= gz1 && quads < maxQ; gz++)
                        for (int gx = gx0; gx <= gx1 && quads < maxQ; gx++)
                        {
                            float cx = (gx + 0.5f) * q, cz = (gz + 0.5f) * q;
                            if (!FullMapFarmland.Inside(poly, cx, cz)) continue;
                            // inward bias at the field edge: 3 of 4 corners inside
                            int cin = (FullMapFarmland.Inside(poly, cx - hq, cz - hq) ? 1 : 0) + (FullMapFarmland.Inside(poly, cx + hq, cz - hq) ? 1 : 0)
                                    + (FullMapFarmland.Inside(poly, cx + hq, cz + hq) ? 1 : 0) + (FullMapFarmland.Inside(poly, cx - hq, cz + hq) ? 1 : 0);
                            if (cin < 3) continue;
                            // keep the overlay clear of the carriageway: centre AND all 4 corners
                            // (a road can cut straight through a field polygon; the road skin sits
                            // only 0.045 m above the bench, the overlay 0.075 m, so any quad
                            // touching the road would draw on top of it)
                            if (!Free(cx, cz, 3.0f, 1.0f, 0.5f, 1.5f, 0.76f)) continue;
                            if (!Free(cx - hq, cz - hq, 3.0f, 1.0f, 0.5f, 1.5f, 0.76f) || !Free(cx + hq, cz - hq, 3.0f, 1.0f, 0.5f, 1.5f, 0.76f)
                                || !Free(cx + hq, cz + hq, 3.0f, 1.0f, 0.5f, 1.5f, 0.76f) || !Free(cx - hq, cz + hq, 3.0f, 1.0f, 0.5f, 1.5f, 0.76f)) continue;
                            uint hh = FmHash((uint)(d.id * 2654435761u + 0x2545f491u) ^ (uint)(gx * 73856093) ^ (uint)(gz * 19349663));
                            float tone = 0.86f + 0.20f * ((hh & 0xff) / 255f);
                            float warm = ((hh >> 8) & 0xff) / 255f;
                            byte tr = (byte)Mathf.Clamp(Mathf.RoundToInt(tone * (238f + 16f * warm)), 0, 255);
                            byte tg = (byte)Mathf.Clamp(Mathf.RoundToInt(tone * 244f), 0, 255);
                            byte tb = (byte)Mathf.Clamp(Mathf.RoundToInt(tone * (226f - 26f * warm)), 0, 255);
                            var tc = new Color32(tr, tg, tb, 255);
                            float lift = 0.075f + ((hh >> 16) & 3) * 0.008f;
                            int b0 = gslot.V.Count;
                            for (int k = 0; k < 4; k++)
                            {
                                float vx = cx + ((k == 0 || k == 3) ? -hq : hq);
                                float vz = cz + (k < 2 ? -hq : hq);
                                gslot.V.Add(new Vector3(vx, CellY(vx, vz) + lift, vz));
                                gslot.N.Add(Vector3.up);
                                gslot.Uv.Add(new Vector2((vx * rx + vz * rz) / FmCornTileM, (vx * ex + vz * ez) / FmCornTileM));
                                gslot.C.Add(tc);
                            }
                            // clockwise seen from above (+Y) = front face in Unity
                            gslot.T.Add(b0); gslot.T.Add(b0 + 2); gslot.T.Add(b0 + 1);
                            gslot.T.Add(b0); gslot.T.Add(b0 + 3); gslot.T.Add(b0 + 2);
                            quads++;
                        }
                }
            }

            // ---- 2) crossed-card corn plants in rows over the whole field (LOD0) ----
            if (cslot != null)
            {
                int cap = Mathf.Max(1, FmCornCoverTris / FmCornCardTris);
                double upper = 0;
                for (int pi = 0; pi < np; pi++) { var p0 = _fmCornCoverPolys[pi]; upper += FmCornGridUpper(in p0, x0, z0, spanX, spanZ); }
                stride = 1;
                while (stride < 16 && upper / ((double)stride * stride) > cap) stride++;
                float rowStep = FmCornRowStep * stride, plantStep = FmCornPlantStep * stride;
                for (int pi = 0; pi < np && plants < cap; pi++)
                {
                    var poly = _fmCornCoverPolys[pi];
                    FmCornRowAxis(in poly, out float ex, out float ez);
                    float rx = -ez, rz = ex;
                    var rg = poly.rings;
                    int rs = poly.ringStart[0], rl = poly.ringLen[0];
                    float u0 = float.MaxValue, u1 = float.MinValue, v0 = float.MaxValue, v1 = float.MinValue;
                    for (int i = 0; i < rl; i++)
                    {
                        float qx = rg[rs + i * 2], qz = rg[rs + i * 2 + 1];
                        float ru = qx * ex + qz * ez, rv = qx * rx + qz * rz;
                        if (ru < u0) u0 = ru; if (ru > u1) u1 = ru;
                        if (rv < v0) v0 = rv; if (rv > v1) v1 = rv;
                    }
                    float vStart = v0 + 0.8f, uStart = u0 + 0.55f;
                    int k0 = Mathf.CeilToInt((v0 - vStart) / rowStep), k1 = Mathf.FloorToInt((v1 - vStart) / rowStep);
                    uint ph = FmHash((uint)(d.id * 2654435761u + 0x7f4a7c15u) ^ (uint)(pi * 2654435761u) ^ (uint)((int)(x0 * 0.37f) * 40503 + (int)(z0 * 0.37f) * 6947));
                    float yawRow = Mathf.Atan2(ex, ez) * Mathf.Rad2Deg;
                    for (int k = k0; k <= k1 && plants < cap; k++)
                    {
                        float rowV = vStart + k * rowStep;
                        float uOff = (k & 1) != 0 ? plantStep * 0.5f : 0f;
                        int m0 = Mathf.CeilToInt((u0 - uStart - uOff) / plantStep), m1 = Mathf.FloorToInt((u1 - uStart - uOff) / plantStep);
                        for (int m = m0; m <= m1 && plants < cap; m++)
                        {
                            uint h = FmHash(ph ^ (uint)(k * 73856093) ^ (uint)(m * 19349663));
                            float fr = (h & 0xff) / 255f, fa = ((h >> 8) & 0xff) / 255f, fb = ((h >> 16) & 0xff) / 255f, fc2 = ((h >> 24) & 0xff) / 255f;
                            float cu = uStart + uOff + m * plantStep + (fr - 0.5f) * 0.50f;
                            float cvv = rowV + (fa - 0.5f) * 0.30f;
                            float px = cu * ex + cvv * rx, pz = cu * ez + cvv * rz;
                            if (px < x0 + 0.8f || px > x0 + spanX - 0.8f || pz < z0 + 0.8f || pz > z0 + spanZ - 0.8f) continue;
                            if (!FullMapFarmland.Inside(poly, px, pz)) continue;
                            if (!Free(px, pz, 3.5f, 1.2f, 1.2f, 2.0f, 0.80f)) continue;   // clear of road + concrete apron
                            float sc = 0.90f + 0.22f * fb;                 // 1.69-2.10 m stalks
                            float ph2 = FmCornCardH * sc;                  // card height
                            float pw = ph2 * 0.65f;                        // sprite 256x512, 1.3x wider cards for canopy fill
                            float gy = CellY(px, pz) - 0.06f;
                            float yawBase = yawRow + (fc2 - 0.5f) * 16f;
                            float tone = 0.90f + 0.14f * fr;
                            var tc = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(tone * (234f + 14f * fr)), 0, 255),
                                                 (byte)Mathf.Clamp(Mathf.RoundToInt(tone * 240f), 0, 255),
                                                 (byte)Mathf.Clamp(Mathf.RoundToInt(tone * (216f - 16f * fr)), 0, 255), 255);
                            for (int cq = 0; cq < 3; cq++)
                            {
                                float a = (yawBase + cq * 60f) * Mathf.Deg2Rad;
                                float ox = Mathf.Sin(a) * pw * 0.5f, oz = Mathf.Cos(a) * pw * 0.5f;
                                int q0 = cslot.V.Count;
                                cslot.V.Add(new Vector3(px - ox, gy, pz - oz)); cslot.Uv.Add(new Vector2(0f, 0f));
                                cslot.V.Add(new Vector3(px + ox, gy, pz + oz)); cslot.Uv.Add(new Vector2(1f, 0f));
                                cslot.V.Add(new Vector3(px + ox, gy + ph2, pz + oz)); cslot.Uv.Add(new Vector2(1f, 1f));
                                cslot.V.Add(new Vector3(px - ox, gy + ph2, pz - oz)); cslot.Uv.Add(new Vector2(0f, 1f));
                                for (int kk = 0; kk < 4; kk++) { cslot.N.Add(Vector3.up); cslot.C.Add(tc); }
                                cslot.T.Add(q0); cslot.T.Add(q0 + 1); cslot.T.Add(q0 + 2);
                                cslot.T.Add(q0); cslot.T.Add(q0 + 2); cslot.T.Add(q0 + 3);
                            }
                            plants++;
                        }
                    }
                }
            }

            if (_fmCornCoverLogs < 8 && (quads > 0 || plants > 0))
            {
                _fmCornCoverLogs++;
                Debug.Log($"TrackBuilder: corn cover cell {d.ci},{d.cz} lod={(lod0 ? 0 : 1)} polys={np} groundQuads={quads} plants={plants} stride={stride} tris={quads * 2 + plants * FmCornCardTris}");
            }
        }

        void AddFmDressing(FmCell cell, FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, int lod)
        {
            if (lod > 1 || !_fmDressReady) return;
            var th = FmThemeOf(d);
            if (th == null) return;
            // -perf sub-phase timers (allocation-free when disabled).
            double[] dph = KareraPerf.Enabled ? new double[12] : null;
            double dLast = 0.0;
            if (dph != null) dLast = KareraPerf.Now();
            void DPhase(int k)
            {
                if (dph == null) return;
                double dn = KareraPerf.Now();
                dph[k] += dn - dLast;
                dLast = dn;
            }
            float invX = n / spanX, invZ = n / spanZ;
            bool lod0 = lod == 0;
            var batch = new List<FmTexSlot>();
            var texTint = FmWhite();
            FmBeginBlockGrid(d, x0, z0, spanX, spanZ, 9f, 3f, 2.5f, 5.5f);

            float CellY(float x, float z) => FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
            float SlopeNy(float x, float z)
            {
                float hx1 = FmHeightAt(x + 4f, z), hx0 = FmHeightAt(x - 4f, z);
                float hz1 = FmHeightAt(x, z + 4f), hz0 = FmHeightAt(x, z - 4f);
                return new Vector3(-(hx1 - hx0) / 8f, 1f, -(hz1 - hz0) / 8f).normalized.y;
            }
            bool Free(float x, float z, float roadR, float waterR, float trailR, float bldR, float minNy)
            {
                byte blk = FmBlockAt(x, z);
                if (roadR > 0f && (blk & 1) != 0 && FmNearTris(d.roadTop, x, z, roadR)) return false;
                if (waterR > 0f && (blk & 2) != 0 && FmNearTris(d.water, x, z, waterR)) return false;
                if (trailR > 0f && (blk & 4) != 0 && FmNearTris(d.trails, x, z, trailR)) return false;
                if (bldR > 0f && (blk & 8) != 0 && d.buildings.Count > 0 && FmNearBuildings(d.buildings, x, z, bldR)) return false;
                if (SlopeNy(x, z) < minNy) return false;
                return true;
            }
            bool InCell(float x, float z) => x >= x0 + 1f && x <= x0 + spanX - 1f && z >= z0 + 1f && z <= z0 + spanZ - 1f;

            // ---- 1. buildings: real zip models (city2 kit + Buildings.obj) + rural houses ----
            int cityModelsEmitted = 0, cityBldEmitted = 0, cityLodEmitted = 0;
            if (d.buildings != null && d.buildings.Count > 0)
            {
                var bud = new FmBldBudget();
                _fmSignPlans.Clear(); _fmSignDone.Clear();
                FmTexSlot signSlot = null;
                int signsInCell = 0;
                int bcount = d.buildings.Count;
                bool urbanCell = bcount >= FmUrbanMinHulls;
                bool haveAtlas = BrandSignAtlas.RectCount > 0;
                int minSigns = bcount >= 80 ? 3 : bcount >= 40 ? 2 : bcount >= 5 ? 1 : 0;
                float curatedProb = bcount >= 80 ? 0.055f : bcount >= 40 ? 0.050f
                                  : bcount >= 20 ? 0.045f : bcount >= 10 ? 0.035f : bcount >= 5 ? 0.020f : 0f;
                for (int bi = 0; bi < d.buildings.Count; bi++)
                {
                    var b = d.buildings[bi];
                    var mapOv = FmMapOverride(d.id, 0, bi);
                    if (mapOv != null && mapOv.del == 1)
                    {
                        // Hidden by the map editor: keep the sign-plan list
                        // aligned with the hull index, emit nothing.
                        _fmSignPlans.Add(new FmBldPlan());
                        _fmSignDone.Add(true);
                        continue;
                    }
                    var plan = FmPlanBuilding(d, th, bud, bi, b, gh, n, x0, z0, invX, invZ, lod);
                    if (mapOv != null)
                    {
                        float osc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                        plan.pos += new Vector3(mapOv.dx, mapOv.dy, mapOv.dz);
                        plan.yawDeg += mapOv.dyaw;
                        plan.scale *= osc;
                        plan.w *= osc; plan.d *= osc; plan.h *= osc;
                        plan.baseY += mapOv.dy;
                    }
                    _fmSignPlans.Add(plan);
                    _fmSignDone.Add(false);
                    var rot = Quaternion.Euler(0f, plan.yawDeg, 0f);
                    if (plan.kind == FmBldKind.Prism)
                    {
                        // Degenerate/tiny hulls stay vertex-colour prisms in the
                        // cell mesh (emitted by AddFmBuildings); no generated
                        // facade boxes anywhere.
                    }
                    else if (plan.kind == FmBldKind.House)
                    {
                        var hv = _fmmHouses[plan.variant];
                        FmTexAddVariant(batch, hv, plan.pos, plan.yawDeg, new Vector3(plan.scale, plan.scale, plan.scale), texTint);
                        if (lod0 && colV != null)
                            FmAddBoxCollider(colV, colT, plan.pos + Vector3.up * (plan.h * 0.5f - 0.15f),
                                new Vector3(plan.w * 0.86f, plan.h + 0.3f, plan.d * 0.86f), rot);
                    }
                    else if (plan.kind == FmBldKind.City)
                    {
                        var arr = plan.citySet == 0 ? _fmmCityBld : plan.citySet == 1 ? _fmmCityLow : _fmmCityLod;
                        var cv = arr != null && plan.variant >= 0 && plan.variant < arr.Length ? arr[plan.variant] : null;
                        if (cv != null)
                        {
                            FmTexAddVariant(batch, cv, plan.pos, plan.yawDeg,
                                new Vector3(plan.scale, plan.scale, plan.scale), texTint);
                            cityModelsEmitted++;
                            if (plan.citySet == 0) cityBldEmitted++;
                            else if (plan.citySet == 2) cityLodEmitted++;
                            if (lod0 && colV != null)
                                FmAddBoxCollider(colV, colT, plan.pos + Vector3.up * (plan.h * 0.5f - 0.12f),
                                    new Vector3(plan.w * 0.84f, plan.h + 0.3f, plan.d * 0.84f), rot);
                        }
                    }
                    else if (plan.kind == FmBldKind.Landmark)
                    {
                        FmEmitVariantLite(_fmmBuildings[plan.variant], plan.pos, plan.yawDeg,
                            new Vector3(plan.scale, plan.scale, plan.scale), FmWhite(), v, nrm, col, tris, true);
                        if (lod0 && colV != null)
                            FmAddBoxCollider(colV, colT, plan.pos + Vector3.up * (plan.h * 0.5f - 0.2f),
                                new Vector3(plan.w * 0.82f, plan.h, plan.d * 0.82f), rot);
                    }
                    else if (plan.kind == FmBldKind.Gas)
                    {
                        FmEmitVariantLite(_fmmGas, plan.pos, plan.yawDeg,
                            new Vector3(plan.scale, plan.scale, plan.scale), FmWhite(), v, nrm, col, tris, false);
                        if (lod0 && colV != null)
                        {
                            FmAddBoxCollider(colV, colT, plan.pos + Vector3.up * (plan.h * 0.5f),
                                new Vector3(plan.w * 0.55f, plan.h, plan.d * 0.55f), rot);
                        }
                    }

                    // ---- 1b. brand / place-name fascia sign ----
                    if (!haveAtlas) continue;
                    bool osmBrand = !string.IsNullOrEmpty(b.brand) && BrandSignAtlas.Get(b.brand) != null;
                    int hnS; float cxS, czS, areaS, longestS, lxS, lzS;
                    FmHullStats(b, out hnS, out cxS, out czS, out areaS, out longestS, out lxS, out lzS);
                    uint hshS = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cxS * 13f) ^ (int)(czS * 17f)));
                    float rBrand = ((hshS >> 4) & 0xffff) / 65535f;
                    bool curated = !osmBrand && urbanCell && areaS >= 22f && hnS >= 3
                                   && rBrand < curatedProb;
                    if (!osmBrand && !curated) continue;
                    float minHS = float.MaxValue;
                    for (int k = 0; k < hnS; k++)
                    {
                        float hy = FmGridHeight(gh, n, (b.hull[k * 2] - x0) * invX, (b.hull[k * 2 + 1] - z0) * invZ);
                        if (hy < minHS) minHS = hy;
                    }
                    if (minHS > 1e8f) minHS = b.baseY;
                    float realHS = FullMapBuildingRules.HeightFor(areaS, hshS, b.levels, b.heightM);
                    if (signSlot == null) signSlot = FmTexSlotFor(batch, BrandSignAtlas.Mat());
                    if (FmTryEmitBuildingSign(signSlot, d, b, bi, plan, curated, hshS, minHS, realHS))
                    {
                        _fmSignDone[bi] = true;
                        signsInCell++;
                        if (!_fmSignLogged)
                        {
                            _fmSignLogged = true;
                            UnityEngine.Debug.Log($"TrackBuilder: brand sign placed in cell {d.ci},{d.cz} brand={b.brand} signs={signsInCell}");
                        }
                    }
                    else if (signSlot.V.Count == 0)
                    {
                        batch.Remove(signSlot);
                        signSlot = null;
                    }
                }
                // Guarantee a minimum signage presence in urban cells: promote
                // the best-footprint unsigned hulls deterministically.
                if (haveAtlas && signsInCell < minSigns)
                {
                    for (int pass = 0; pass < minSigns && signsInCell < minSigns; pass++)
                    {
                        int bestBi = -1; float bestScore = -1f;
                        for (int bi = 0; bi < d.buildings.Count; bi++)
                        {
                            if (_fmSignDone[bi]) continue;
                            var b = d.buildings[bi];
                            int hn2; float cx2, cz2, area2, longest2, lx2, lz2;
                            FmHullStats(b, out hn2, out cx2, out cz2, out area2, out longest2, out lx2, out lz2);
                            if (hn2 < 3 || area2 < 18f) continue;
                            uint hs = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cx2 * 13f) ^ (int)(cz2 * 17f)));
                            float score = area2 * (0.35f + ((hs >> 16) & 0xff) / 255f);
                            if (score > bestScore) { bestScore = score; bestBi = bi; }
                        }
                        if (bestBi < 0) break;
                        _fmSignDone[bestBi] = true;
                        var bb = d.buildings[bestBi];
                        var bp = _fmSignPlans[bestBi];
                        int hnB; float cxB, czB, areaB, longestB, lxB, lzB;
                        FmHullStats(bb, out hnB, out cxB, out czB, out areaB, out longestB, out lxB, out lzB);
                        uint hshB = FmHash((uint)(d.id * 73856093 ^ bestBi * 19349663 ^ (int)(cxB * 13f) ^ (int)(czB * 17f)));
                        float minHB = float.MaxValue;
                        for (int k = 0; k < hnB; k++)
                        {
                            float hy = FmGridHeight(gh, n, (bb.hull[k * 2] - x0) * invX, (bb.hull[k * 2 + 1] - z0) * invZ);
                            if (hy < minHB) minHB = hy;
                        }
                        if (minHB > 1e8f) minHB = bb.baseY;
                        float realHB = FullMapBuildingRules.HeightFor(areaB, hshB, bb.levels, bb.heightM);
                        if (signSlot == null) signSlot = FmTexSlotFor(batch, BrandSignAtlas.Mat());
                        bool ok = FmTryEmitBuildingSign(signSlot, d, bb, bestBi, bp, true, hshB, minHB, realHB);
                        if (ok) signsInCell++;
                        else if (signSlot.V.Count == 0) { batch.Remove(signSlot); signSlot = null; }
                    }
                }
                _fmSignsByCell[d.id] = signsInCell;
                _fmPrefabsByCell[d.id] = cityModelsEmitted;
            }
            if (cityModelsEmitted > 0)
            {
                if (_fmCityHullCells.Add(d.id)) _fmCityHullCount += cityModelsEmitted;
                if (!_fmCityBldLogged)
                {
                    _fmCityBldLogged = true;
                    UnityEngine.Debug.Log($"TrackBuilder: urban models placed in cell {d.ci},{d.cz} (models={cityModelsEmitted} buildingsObj={cityBldEmitted} light={cityLodEmitted})");
                }
            }
            if (cityBldEmitted > 0 && _fmCityPrefabCells.Add(d.id)) _fmCityPrefabCount += cityBldEmitted;
            DPhase(0); // buildings + signs

            // ---- 2. set dressers: gradient trees, flowers, grass (LOD0+1) ----
            string theme = th.theme ?? "valley";
            bool highland = theme == "highland" || theme == "ridge";
            bool townish = theme == "town" || theme == "farmland";

            // TreesPack gradient trees: LOD1 is a strict prefix of the LOD0 stream.
            {
                int target = Mathf.Clamp(Mathf.RoundToInt((lod0 ? 9f : 3.5f) * th.trees), 0, lod0 ? 18 : 8);
                var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x2f1b7a11u)));
                int placed = 0;
                for (int att = 0; att < target * 6 && placed < target; att++)
                {
                    float x = x0 + rng.Next() * spanX, z = z0 + rng.Next() * spanZ;
                    float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next(), r4 = rng.Next();
                    float fn = FmNoise(x * 0.006f + 3.1f, z * 0.006f - 1.7f);
                    if (r1 > 0.35f + 0.65f * fn) continue;
                    if (!Free(x, z, 8.5f, 3f, 2f, 5f, 0.78f)) continue;
                    float y = CellY(x, z) - 0.12f;
                    PineVariant pick; float targetH;
                    if (highland)
                    {
                        if (r2 < 0.40f) { pick = r3 < 0.5f ? _fmmSpruce1 : _fmmSpruce2; targetH = Mathf.Lerp(8f, 12.5f, r4); }
                        else if (r2 < 0.62f) { pick = _fmmSpruceTiny; targetH = Mathf.Lerp(5f, 8f, r4); }
                        else if (r2 < 0.80f) { pick = _fmmBare; targetH = Mathf.Lerp(7f, 11f, r4); }
                        else if (r2 < 0.92f) { pick = _fmmRegular; targetH = Mathf.Lerp(7f, 11f, r4); }
                        else { pick = _fmmSmallRegular; targetH = Mathf.Lerp(4f, 7f, r4); }
                    }
                    else
                    {
                        if (r2 < 0.34f) { pick = _fmmLush; targetH = Mathf.Lerp(7f, 11.5f, r4); }
                        else if (r2 < 0.60f) { pick = _fmmRegular; targetH = Mathf.Lerp(7f, 11f, r4); }
                        else if (r2 < 0.72f) { pick = _fmmBare; targetH = Mathf.Lerp(5f, 9f, r4); }
                        else if (r2 < 0.90f) { pick = _fmmSmallRegular; targetH = Mathf.Lerp(4.5f, 7.5f, r4); }
                        else if (r2 < 0.96f) { pick = _fmmSmallBare; targetH = Mathf.Lerp(3f, 5.5f, r4); }
                        else { pick = _fmmBushAvg; targetH = Mathf.Lerp(2f, 3.6f, r4); }
                    }
                    if (pick == null || pick.Size.y < 0.05f) continue;
                    float sc = targetH / pick.Size.y;
                    float sx = sc * (0.85f + 0.3f * rng.Next());
                    FmTexAddVariant(batch, pick, new Vector3(x, y, z), r1 * 1440f, new Vector3(sx, sc, sx), texTint);
                    placed++;
                }
            }

            DPhase(1); // TreesPack gradient trees

            // ---- 2b. Oak trees from the attached oak pack (LOD0 + LOD1 prefix) ----
            // Per-tile density comes from fullmap_tiles.json `oaks`; placement
            // follows real land cover: valley/farmland/forest-edge groves,
            // low/mid elevations, gentle/moderate slopes (<= ~35 deg), 8 m
            // road clearance, 2.8 m water, 2.2 m trails, 5.5-7 m buildings;
            // dense town cells get fewer yard/edge oaks. Deterministic RNG so
            // LOD1 placements are a strict prefix of the LOD0 stream.
            if (_fmmOaks != null && _fmmOaks.Length > 0)
            {
                // Per-tile density knob (fullmap_tiles.json `oaks`, 0..1.5).
                // LOD0 full stream; LOD1 emits a strict prefix (first 40%, max
                // 8) of the same accepted RNG stream so trees never pop/move.
                float oakKnob = Mathf.Clamp(th.oaks, 0f, 1.5f);
                // Shared placement stream with the LOD2 far cards
                // (FmCollectOaks): LOD0 takes the full stream, LOD1 a strict
                // prefix (first 40%, max 120/80), so trees never pop or move.
                // 10x tree-count pass: full-detail oaks stay capped by the
                // per-cell triangle budget; the overflow (and far LOD1) become
                // 8-tri canopy cards, so the extra trees cost almost nothing.
                var oakSpots = FmCollectOaks(d, gh, n, spanX, spanZ, x0, z0,
                    out int fullTarget, out bool cellForest);
                int target = lod0 ? fullTarget : Mathf.Min(cellForest ? 120 : 80, Mathf.CeilToInt(fullTarget * 0.40f));
                int bcount = d.buildings != null ? d.buildings.Count : 0;
                float oakTriBudget = lod0
                    ? (bcount >= 80 ? 26000f : bcount >= 40 ? 32000f : 38000f) + (cellForest ? 8000f : 0f)
                    : (cellForest ? 20000f : 16000f);
                float usedOakTris = 0f;
                // Card budget is never a limiter in practice (target * 8 tris);
                // keeping it separate means the acceptance stream stays identical
                // between LOD0 and LOD1 (strict-prefix LOD, trees never move).
                float cardBudget = lod0 ? 8000f : 5000f;
                float usedCardTris = 0f;
                var farPick = OakFactory.Far();
                int farTris = OakFactory.FarTris();
                // GLSL-style smoothstep thresholds (Unity Mathf.SmoothStep is
                // an interpolation from..to, not an edge0/edge1 threshold).
                float SStep(float e0, float e1, float x)
                {
                    float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-5f));
                    return t * t * (3f - 2f * t);
                }
                int placedTrees = 0, placedBushes = 0;
                int oakCount = Mathf.Min(oakSpots.Count, target);
                for (int oi = 0; oi < oakCount; oi++)
                {
                    var sp0 = oakSpots[oi];
                    var sp = sp0;
                    var mapOv = FmMapOverride(d.id, 1, oi);
                    if (mapOv != null)
                    {
                        if (mapOv.del == 1) continue;
                        float osc = mapOv.scale > 0.001f ? mapOv.scale : 1f;
                        sp.x += mapOv.dx; sp.z += mapOv.dz; sp.y += mapOv.dy;
                        sp.yawDeg += mapOv.dyaw; sp.targetH *= osc;
                    }
                    int vi = sp.variant;
                    var pick = _fmmOaks[vi];
                    int tri = _fmmOakTris != null && vi < _fmmOakTris.Length ? _fmmOakTris[vi] : 0;
                    if (tri <= 0 || usedOakTris + tri > oakTriBudget)
                    {
                        // Full-mesh budget spent: emit the cheap 8-tri canopy
                        // card at the same spot instead of stopping the loop.
                        if (farPick == null || farTris <= 0) break;
                        pick = farPick; tri = farTris;
                        if (usedCardTris + tri > cardBudget) break;
                        usedCardTris += tri;
                    }
                    else usedOakTris += tri;
                    float sc = sp.targetH / pick.Size.y;
                    float sx = sc * sp.widthMul;
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(sp.brightness), 0, 255);
                    Color32 tint = new Color32((byte)Mathf.Min(255, br + 8), (byte)Mathf.Min(255, br + 4), (byte)Mathf.Max(0, br - 10), 255);
                    FmTexAddOak(batch, pick, new Vector3(sp.x, sp.y, sp.z),
                        sp.yawDeg, new Vector3(sx, sc, sx), tint);
                    if (lod <= 1)
                    {
                        float rr = Mathf.Max(1.8f, sp0.targetH * 0.42f);
                        FmRecordBaked(d.id, 1, oi, sp0.x, sp0.z, sp0.y + sp0.targetH * 0.45f, sp0.yawDeg,
                            rr, sp0.targetH, 0f, 0f, sp0.targetH * 0.5f);
                    }
                    placedTrees++;
                }
                if (lod0 && _fmmOakBush != null && _fmmOakBush.Size.y > 0.05f)
                {
                    int btarget = oakKnob <= 0.001f ? 0 : Mathf.Clamp(Mathf.RoundToInt(2.5f * oakKnob), 0, 3);
                    if (cellForest) btarget = Mathf.Max(btarget, 3);
                    float bushTris = 6000f;
                    int oneBushTris = OakFactory.BushTris();
                    var brng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x4f1bbcd2u)));
                    int battempts = btarget * 6;
                    for (int att = 0; att < battempts && placedBushes < btarget && bushTris > 0f; att++)
                    {
                        float x = x0 + 2f + brng.Next() * (spanX - 4f), z = z0 + 2f + brng.Next() * (spanZ - 4f);
                        float rH = brng.Next(), rYaw = brng.Next(), rRoll = brng.Next();
                        float h = FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                        if (h > 650f) continue;
                        float stand = SStep(0.30f, 0.62f, FmNoise(x * 0.0024f + 9.0f, z * 0.0024f - 3.0f));
                        float clump = SStep(0.46f, 0.70f, FmNoise(x * 0.0065f + 17.3f, z * 0.0065f - 9.1f));
                        float elevW = 1f - 0.75f * SStep(320f, 560f, h);
                        float p = Mathf.Clamp((0.22f + 0.50f * stand + 0.50f * clump) * elevW, 0.05f, 0.90f);
                        if (rRoll > p) continue;
                        if (!Free(x, z, 5.5f, 1.5f, 1.8f, bcount >= 40 ? 3.5f : 2.8f, 0.82f)) continue;
                        if (oneBushTris > 0 && bushTris < oneBushTris) break;
                        float sc = Mathf.Lerp(1.0f, 1.9f, rH) / _fmmOakBush.Size.y;
                        int obIdx = placedBushes;
                        float obX = x, obZ = z, obYaw = rYaw * 360f, obBaseY = CellY(x, z) - 0.10f;
                        float obH = sc * _fmmOakBush.Size.y;
                        var obOv = FmMapOverride(d.id, 5, obIdx);
                        if (obOv != null)
                        {
                            if (obOv.del == 1) { placedBushes++; continue; }
                            float obSc = obOv.scale > 0.001f ? obOv.scale : 1f;
                            x += obOv.dx; z += obOv.dz;
                            obYaw += obOv.dyaw; sc *= obSc;
                        }
                        FmRecordBaked(d.id, 5, obIdx, obX, obZ, obBaseY + obH * 0.5f, obYaw,
                            Mathf.Max(0.95f, obH * 0.5f), obH, 0f, 0f, obH * 0.5f);
                        float obDy = obOv != null ? obOv.dy : 0f;
                        FmTexAddOak(batch, _fmmOakBush, new Vector3(x, CellY(x, z) - 0.10f + obDy, z),
                            obYaw, new Vector3(sc * 0.9f, sc, sc * 0.9f), texTint);
                        if (oneBushTris > 0) bushTris -= oneBushTris;
                        placedBushes++;
                    }
                }
                if (lod0)
                {
                    _fmOaksByCell[d.id] = placedTrees;
                    _fmOakBushesByCell[d.id] = placedBushes;
                    if (!_fmOakLogged && placedTrees > 0)
                    {
                        _fmOakLogged = true;
                        Debug.Log($"TrackBuilder: oak trees placed in cell {d.ci},{d.cz} trees={placedTrees} bushes={placedBushes} knob={oakKnob:0.00}");
                    }
                }
            }

            DPhase(2); // oaks

            // ---- 2c. Roadside planting driven by real land cover (Google Maps) ----
            // OSM land cover (FullMapForests = the same forest/park/scrub polygons
            // Google Maps draws green from) plus slope/elevation decide how much
            // vegetation lines each road: forest mountain roads get dense belts of
            // kit trees, bushes and grass, open farmland/town roads stay sparse.
            // Avenue trees (roadside anchor kind 5) also use the kit here.
            // Everything goes into the FmTex batch (atlas materials).
            if (d.anchors != null && d.anchors.Count > 0)
            {
                var kits = OakFactory.Trees();
                if (kits != null && kits.Length > 0)
                {
                    for (int ai = 0; ai < d.anchors.Count; ai++)
                    {
                        var aa = d.anchors[ai];
                        if (aa.kind != 5) continue;
                        var aov = FmMapOverride(d.id, 2, ai);
                        if (aov != null && aov.del == 1) continue;
                        float ax = aa.x, az = aa.z, ayaw = aa.yawDeg, asc = 1f, ady = 0f;
                        if (aov != null)
                        {
                            ax += aov.dx; az += aov.dz; ayaw += aov.dyaw;
                            if (aov.scale > 0.001f) asc = aov.scale;
                            ady = aov.dy;
                        }
                        uint hh = FmHash((uint)(d.id * 73856093 ^ ai * 19349663));
                        var pick = kits[(int)(hh % (uint)kits.Length)];
                        if (pick == null || pick.Size.y < 0.05f) continue;
                        float targetH = Mathf.Lerp(5.5f, 8.5f, ((hh >> 8) & 0xff) / 255f) * asc;
                        float sc = targetH / pick.Size.y;
                        float baseY = CellY(ax, az);
                        byte br = (byte)Mathf.Clamp(210 + (int)((hh >> 16) & 0x1f), 0, 255);
                        var tint = new Color32(br, (byte)Mathf.Min(255, br + 4), (byte)Mathf.Max(0, br - 8), 255);
                        FmTexAddOak(batch, pick, new Vector3(ax, baseY - 0.30f + ady, az), ayaw,
                            new Vector3(sc, sc, sc), tint);
                    }
                }
            }
            {
                int bcountRoad = d.buildings != null ? d.buildings.Count : 0;
                bool urbanRoad = bcountRoad >= FmUrbanMinHulls;
                float hillSteep = th != null ? Mathf.Clamp01(th.hillSteep / 0.48f) : 0.5f;
                float midH = CellY(x0 + spanX * 0.5f, z0 + spanZ * 0.5f);
                // Cell-level real land cover (Google Maps green): 3x3 forest weight sample.
                float cellCover = 0f;
                for (int sy = 0; sy < 3; sy++)
                for (int sx = 0; sx < 3; sx++)
                    cellCover += FullMapForests.WeightAt(x0 + spanX * (0.15f + 0.35f * sx), z0 + spanZ * (0.15f + 0.35f * sy));
                cellCover /= 9f;
                float terrainBelt = Mathf.Clamp01((midH - 50f) / 260f) * 0.45f + hillSteep * 0.45f + (highland ? 0.20f : 0f);
                float cover = Mathf.Clamp01(cellCover + terrainBelt);
                float townMul = urbanRoad ? 0.45f : (theme == "town" || theme == "farmland") ? 0.80f : 1f;
                cover *= townMul;
                // Baseline roadside verge everywhere; real cover scales it up.
                float density = 0.35f + 0.65f * cover;
                // Roadside grass field depth (m from the road edge): tile theme
                // `grass` scales it (farmland widest, highland narrowest); urban
                // road cells keep a narrow verge strip.
                float grassFieldWidth = 24f * Mathf.Clamp(th != null ? th.grass : 1f, 0.6f, 1.4f) * (urbanRoad ? 0.75f : 1f);
                // LOD0 grass is its own per-cell chunked mesh (FmGrass_*) so it
                // can be re-grown near the player while driving; LOD1 keeps a
                // thin inline copy in the FmTex batch. The distance field merges
                // the 3x3 neighbour roadTop, so cells whose own roadTop is empty
                // still queue grass when a neighbour road runs within Rmax.
                int rg = 0;
                if (lod0)
                {
                    float camDist = FmRectDistance(_fmLastFocus, x0, z0, x0 + spanX, z0 + spanZ);
                    int grassTier = FmGrassTierFor(camDist, -1);
                    FmGrassSpec(grassTier, density, out int lod0GrassTarget, out float lod0GrassBudget);
                    if (lod0GrassTarget > 0) // every LOD0 cell: grass covers all land, with or without a road
                    {
                        // Built chunk by chunk in UpdateFmGrassJobs: queue it here
                        // so the LOD0 cell build does not pay for the whole grass
                        // field in one frame. grassTier is claimed now so
                        // UpdateFmGrassTiers does not queue the same cell again
                        // before the job lands.
                        cell.grassDensity = density;
                        cell.grassTerrainBelt = terrainBelt;
                        cell.grassFieldWidth = grassFieldWidth;
                        cell.grassTier = grassTier;
                        rg = lod0GrassTarget;
                        FmQueueGrassRebuild(cell, d, grassTier, density, terrainBelt, grassFieldWidth, gh, n);
                    }
                }
                if (d.roadTop != null && d.roadTop.Count >= 9)
                {
                    var kits2 = OakFactory.Trees();
                    var bushes = PlantsKitFactory.Bushes();
                    var grasses = GrassPackFactory.GetVariants();
                    if (kits2 != null && kits2.Length > 0)
                    {
                        int treeTarget = Mathf.RoundToInt(Mathf.Lerp(12f, 36f, density) * (lod0 ? 1f : 0.35f));
                        int bushTarget = Mathf.RoundToInt(Mathf.Lerp(18f, 54f, density) * (lod0 ? 1f : 0.30f));
                        // LOD1 inline grass: a thin copy of tufts near the road in
                        // the FmTex batch (lush near LOD0 grass is the chunked
                        // FmGrass_* mesh queued above).
                        float camDist = FmRectDistance(_fmLastFocus, x0, z0, x0 + spanX, z0 + spanZ);
                        int grassTarget = 0; // LOD1 inline belt grass replaced by the fixed cover layer above
                        float grassTriBudget = lod0 ? 6000f : 2000f;
                        float usedGrassTris = 0f;
                        bool grassFull = false;
                        int roadTris = d.roadTop.Count / 9;
                        uint mh = FmHash((uint)(d.id * 2654435761u + 0x6d2b79f5u));
                        if (mh == 0u) mh = 1u;
                        float MNext() { mh ^= mh << 13; mh ^= mh >> 17; mh ^= mh << 5; return (mh & 0xffffffu) / 16777216f; }
                        int rt = 0, rb = 0;
                        float treeTriBudget = lod0 ? 16000f : 6000f;
                        float usedTreeTris = 0f;
                        int farCap = lod0 ? 120 : 60;
                        var farPick = OakFactory.Far();
                        int farTris = OakFactory.FarTris();
                        int attempts = (int)((treeTarget + bushTarget) * 9.5f) + 24 + (grassTarget > 0 ? (int)(grassTarget * 4.2f) : 0);
                        for (int att = 0; att < attempts && !grassFull && (rt < treeTarget || rb < bushTarget || rg < grassTarget); att++)
                        {
                            int ti = Mathf.Clamp((int)(MNext() * roadTris), 0, roadTris - 1);
                            int o = ti * 9;
                            float ax = d.roadTop[o], az = d.roadTop[o + 2];
                            float bx = d.roadTop[o + 3], bz = d.roadTop[o + 5];
                            float cx = d.roadTop[o + 6], cz = d.roadTop[o + 8];
                            float px = (ax + bx + cx) * (1f / 3f), pz = (az + bz + cz) * (1f / 3f);
                            float ex = bx - ax, ez = bz - az;
                            float el = Mathf.Sqrt(ex * ex + ez * ez);
                            if (el < 0.05f) continue;
                            float nx = -ez / el, nz = ex / el;
                            float side = MNext() < 0.5f ? -1f : 1f;
                            float rKind = MNext(), rH = MNext(), rYaw = MNext(), rSc = MNext(), rTint = MNext();
                            // grass hugs the verge (60% of picks); trees/bushes step further out
                            float dist = rKind >= 0.60f ? 2.2f + MNext() * 5.2f : 3.4f + MNext() * 14f;
                            float x = px + nx * side * dist, z = pz + nz * side * dist;
                            if (!InCell(x, z)) continue;
                            // local real land cover: dense inside forest/park/scrub, sparse in open land
                            float lw = Mathf.Clamp01(0.10f + FullMapForests.WeightAt(x, z) + terrainBelt * 0.75f);
                            float gate = rKind >= 0.60f ? 0.55f + 0.45f * lw : 0.22f + 0.78f * lw;
                            if (rSc > gate) continue;
                            if (!Free(x, z, 2.6f, 1.0f, 1.3f, 2.0f, 0.68f)) continue;
                            if (!FmNearTris(d.roadTop, x, z, 17.5f)) continue;
                            float h = CellY(x, z);
                            if (rt < treeTarget && rKind < 0.24f)
                            {
                                int vi = (int)(rTint * kits2.Length) % kits2.Length;
                                var pick = kits2[vi];
                                if (pick == null || pick.Size.y < 0.05f) continue;
                                float targetH = Mathf.Lerp(4.5f, 9.0f, rH);
                                float sc = targetH / pick.Size.y;
                                byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(228f, 255f, rSc)), 0, 255);
                                var tint = new Color32((byte)Mathf.Min(255, br + 6), (byte)Mathf.Min(255, br + 4), (byte)Mathf.Max(0, br - 8), 255);
                                int tri = _fmmOakTris != null && vi < _fmmOakTris.Length ? _fmmOakTris[vi] : 600;
                                if (usedTreeTris + tri <= treeTriBudget)
                                {
                                    usedTreeTris += tri;
                                    FmTexAddOak(batch, pick, new Vector3(x, h - 0.18f, z), rYaw * 360f,
                                        new Vector3(sc, sc, sc), tint);
                                }
                                else if (farPick != null && farTris > 0 && farCap > 0)
                                {
                                    farCap--;
                                    FmTexAddOak(batch, farPick, new Vector3(x, h - 0.18f, z), rYaw * 360f,
                                        new Vector3(targetH, targetH, targetH), tint);
                                }
                                else continue;
                                rt++;
                            }
                            else if (rb < bushTarget && rKind < 0.60f && bushes != null && bushes.Length > 0)
                            {
                                // small/medium kit bushes (skip the huge 555-tri kit_bush_05)
                                int bi = (int)(rTint * (bushes.Length - 1)) % Mathf.Max(1, bushes.Length - 1);
                                var pick = bushes[bi];
                                if (pick == null || pick.Size.y < 0.05f) continue;
                                float targetH = Mathf.Lerp(0.7f, 1.9f, rH);
                                float sc = targetH / pick.Size.y;
                                byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(200f, 250f, rSc)), 0, 255);
                                var tint = new Color32(br, (byte)Mathf.Min(255, br + 6), (byte)Mathf.Max(0, br - 8), 255);
                                FmTexAddOak(batch, pick, new Vector3(x, h - 0.10f, z), rYaw * 360f,
                                    new Vector3(sc, sc, sc), tint);
                                rb++;
                            }
                            else if (rg < grassTarget && grasses != null && grasses.Length > 0)
                            {
                                // One patch = 3..7 tufts bunched together (0.25..1.6 m
                                // apart). All patches go into the same FmTex batch, so
                                // one cell = one merged grass mesh object.
                                int tufts = 3 + (int)(rYaw * 4.99f);
                                for (int tf = 0; tf < tufts && rg < grassTarget; tf++)
                                {
                                    float gx = x, gz = z;
                                    if (tf > 0)
                                    {
                                        float ga = MNext() * 6.2831853f, gr = 0.25f + MNext() * 1.35f;
                                        gx += Mathf.Cos(ga) * gr; gz += Mathf.Sin(ga) * gr;
                                        if (!InCell(gx, gz)) continue;
                                    }
                                    int gi = (int)(rTint * grasses.Length) % grasses.Length;
                                    var pick = grasses[gi];
                                    if (pick == null || pick.Size.y < 0.05f) continue;
                                    int gtri = GrassTris(grasses, gi);
                                    if (usedGrassTris + gtri > grassTriBudget) { grassFull = true; break; }
                                    usedGrassTris += gtri;
                                    float targetH = Mathf.Lerp(0.35f, 1.15f, rH);
                                    float sc = targetH / pick.Size.y;
                                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(190f, 245f, rSc)), 0, 255);
                                    var tint = new Color32(br, (byte)Mathf.Min(255, br + 10), (byte)Mathf.Max(0, br - 10), 255);
                                    float gy = CellY(gx, gz);
                                    FmTexAddOak(batch, pick, new Vector3(gx, gy - 0.04f, gz), rYaw * 360f,
                                        new Vector3(sc, sc, sc), tint, true);
                                    rg++;
                                }
                            }
                        }
                        if (lod0 && (rt > 0 || rb > 0 || rg > 0))
                        {
                            _fmRoadBeltCells++; _fmRoadBeltTrees += rt; _fmRoadBeltBushes += rb; _fmRoadBeltGrass += rg;
                            if (!_fmRoadBeltLogged)
                            {
                                _fmRoadBeltLogged = true;
                                                Debug.Log("TrackBuilder: roadside belt cell " + d.ci + "," + d.cz + " cover=" + cover.ToString("0.00") + " dens=" + density.ToString("0.00") + " trees=" + rt + " bushes=" + rb + " grass=" + rg);
                                Debug.Log("TrackBuilder: roadside belt totals cells=" + _fmRoadBeltCells + " trees=" + _fmRoadBeltTrees + " bushes=" + _fmRoadBeltBushes + " grass=" + _fmRoadBeltGrass);
                            }
                        }
                    }
                }
            }

            DPhase(3); // roadside belt (trees, bushes, grass queue)

            // Flower bushes (red/white) at LOD0, sparse prefix at LOD1.
            {
                int target = Mathf.Clamp(Mathf.RoundToInt((lod0 ? 8f : 3f) * th.flowers), 0, lod0 ? 15 : 6);
                var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x51a8e3d7u)));
                int placed = 0;
                for (int att = 0; att < target * 6 && placed < target; att++)
                {
                    float x = x0 + rng.Next() * spanX, z = z0 + rng.Next() * spanZ;
                    float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next();
                    if (r1 > 0.30f + 0.70f * FmNoise(x * 0.02f + 7f, z * 0.02f - 3f)) continue;
                    if (!Free(x, z, 4.5f, 1.5f, 1.2f, 1.5f, 0.78f)) continue;
                    var pick = r2 < 0.5f ? _fmmFlowerRed : _fmmFlowerWhite;
                    if (pick == null || pick.Size.y < 0.05f) continue;
                    float sc = Mathf.Lerp(1.3f, 2.4f, r3) / pick.Size.y * 0.6f;
                    int flIdx = placed;
                    float flX = x, flZ = z, flYaw = r1 * 1440f, flBaseY = CellY(x, z) - 0.05f;
                    float flH = sc * pick.Size.y;
                    var flOv = FmMapOverride(d.id, 6, flIdx);
                    if (flOv != null)
                    {
                        if (flOv.del == 1) { placed++; continue; }
                        float flSc = flOv.scale > 0.001f ? flOv.scale : 1f;
                        x += flOv.dx; z += flOv.dz; flYaw += flOv.dyaw; sc *= flSc;
                    }
                    if (lod <= 1)
                        FmRecordBaked(d.id, 6, flIdx, flX, flZ, flBaseY + flH * 0.45f, flYaw,
                            Mathf.Max(0.85f, flH * 0.55f), flH, 0f, 0f, flH * 0.5f);
                    float flDy = flOv != null ? flOv.dy : 0f;
                    FmTexAddVariant(batch, pick, new Vector3(x, CellY(x, z) - 0.05f + flDy, z), flYaw,
                        new Vector3(sc, sc, sc), texTint);
                    placed++;
                }
            }

            // GrassPack tufts (Lite wind): LOD1 strict prefix of LOD0.
            if (_fmmGrass != null && _fmmGrass.Length > 0)
            {
                int target = Mathf.Clamp(Mathf.RoundToInt((lod0 ? 150f : 14f) * th.grass), 0, lod0 ? 220 : 22);
                var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x7a3f11c5u)));
                int placed = 0;
                for (int att = 0; att < target * 4 && placed < target; att++)
                {
                    float x = x0 + rng.Next() * spanX, z = z0 + rng.Next() * spanZ;
                    float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next(), r4 = rng.Next();
                    float patch = FmNoise(x * 0.013f + 4f, z * 0.013f + 11f);
                    if (r1 > 0.18f + 1.05f * patch) continue;
                    if (!Free(x, z, 3.2f, 0.8f, 1.2f, 0.6f, 0.80f)) continue;
                    float viF = Mathf.Pow(r2, 1.55f) * _fmmGrass.Length;
                    int vi = Mathf.Clamp((int)viF, 0, _fmmGrass.Length - 1);
                    var gv = _fmmGrass[vi];
                    if (gv == null) continue;
                    // Normalize native clump heights (kit grass 1.2-1.4 m, grass.zip
                    // clumps 0.2-3.7 m) to a consistent roadside height.
                    float grH = Mathf.Lerp(0.45f, 1.35f, r2) * Mathf.Lerp(0.85f, 1.20f, r3);
                    float sc = grH / Mathf.Max(gv.Size.y, 0.05f);
                    int grIdx = placed;
                    float grX = x, grZ = z, grYaw = r4 * 1440f, grBaseY = CellY(x, z) - 0.04f;
                    var grOv = FmMapOverride(d.id, 7, grIdx);
                    if (grOv != null)
                    {
                        if (grOv.del == 1) { placed++; continue; }
                        float grSc = grOv.scale > 0.001f ? grOv.scale : 1f;
                        x += grOv.dx; z += grOv.dz; grYaw += grOv.dyaw; sc *= grSc;
                    }
                    if (lod <= 1)
                        FmRecordBaked(d.id, 7, grIdx, grX, grZ, grBaseY + grH * 0.5f, grYaw,
                            Mathf.Max(0.7f, grH * 0.6f), grH, 0f, 0f, grH * 0.5f);
                    float grDy = grOv != null ? grOv.dy : 0f;
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(150f, 235f, r4)), 0, 255);
                    var tint = new Color32(br, (byte)Mathf.Min(255, br + 12), (byte)Mathf.Max(0, br - 14), 255);
                    FmTexAddVariant(batch, gv, new Vector3(x, CellY(x, z) - 0.04f + grDy, z), grYaw,
                        new Vector3(sc, sc, sc), tint, true);
                    placed++;
                }
            }

            DPhase(4); // flowers

            // ---- 3. LOD0-only rich layers: tropical / settlement / rocks ----
            if (lod0)
            {
                // Mango trees (URP Lit alpha-cutout leaves + bark)
                if (_fmmMangos != null && th.palms > 0f)
                {
                    int target = Mathf.Clamp(Mathf.RoundToInt(5f * th.palms), 0, 8);
                    var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x3c6ef372u)));
                    int placed = 0;
                    for (int att = 0; att < target * 7 && placed < target; att++)
                    {
                        float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                        float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next();
                        float bldR = d.buildings.Count > 120 ? 4f : 5.5f;
                        if (r1 > 0.28f + 0.72f * Mathf.Clamp01(th.palms * 0.8f)) continue;
                        if (!Free(x, z, 7.5f, 2.5f, 2f, bldR, 0.80f)) continue;
                        var mv = _fmmMangos[Mathf.Min((int)(r2 * _fmmMangos.Length), _fmmMangos.Length - 1)];
                        if (mv == null || mv.Size.y < 0.05f) continue;
                        float targetH = Mathf.Lerp(5.0f, 8.0f, r3);
                        float sc = targetH / mv.Size.y;
                        int mgIdx = placed;
                        float mgX = x, mgZ = z, mgYaw = r1 * 1440f, mgBaseY = CellY(x, z) - 0.18f;
                        var mgOv = FmMapOverride(d.id, 8, mgIdx);
                        if (mgOv != null)
                        {
                            if (mgOv.del == 1) { placed++; continue; }
                            float mgSc = mgOv.scale > 0.001f ? mgOv.scale : 1f;
                            x += mgOv.dx; z += mgOv.dz; mgYaw += mgOv.dyaw; sc *= mgSc;
                        }
                        FmRecordBaked(d.id, 8, mgIdx, mgX, mgZ, mgBaseY + targetH * 0.45f, mgYaw,
                            Mathf.Max(1.6f, targetH * 0.42f), targetH, 0f, 0f, targetH * 0.5f);
                        float mgDy = mgOv != null ? mgOv.dy : 0f;
                        FmTexAddVariant(batch, mv, new Vector3(x, CellY(x, z) - 0.18f + mgDy, z), mgYaw,
                            new Vector3(sc, sc, sc), texTint);
                        placed++;
                    }
                }
                // Banana plants (URP Lit alpha-cutout)
                if (_fmmBanana != null && th.palms > 0f)
                {
                    int target = Mathf.Clamp(Mathf.RoundToInt(4f * th.palms), 0, 6);
                    var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x1b873593u)));
                    int placed = 0;
                    for (int att = 0; att < target * 7 && placed < target; att++)
                    {
                        float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                        float r1 = rng.Next(), r2 = rng.Next();
                        if (r1 > 0.25f + 0.75f * Mathf.Clamp01(th.palms)) continue;
                        if (!Free(x, z, 5.0f, 2f, 1.5f, 2.5f, 0.80f)) continue;
                        float sc = _fmmBanana.Size.y > 0.05f ? Mathf.Lerp(2.4f, 3.4f, r2) / _fmmBanana.Size.y : 1f;
                        int bnIdx = placed;
                        float bnX = x, bnZ = z, bnYaw = r2 * 1440f, bnBaseY = CellY(x, z) - 0.10f;
                        float bnH = _fmmBanana.Size.y > 0.05f ? Mathf.Lerp(2.4f, 3.4f, r2) : 2.5f;
                        var bnOv = FmMapOverride(d.id, 9, bnIdx);
                        if (bnOv != null)
                        {
                            if (bnOv.del == 1) { placed++; continue; }
                            float bnSc = bnOv.scale > 0.001f ? bnOv.scale : 1f;
                            x += bnOv.dx; z += bnOv.dz; bnYaw += bnOv.dyaw; sc *= bnSc;
                        }
                        FmRecordBaked(d.id, 9, bnIdx, bnX, bnZ, bnBaseY + bnH * 0.45f, bnYaw,
                            Mathf.Max(1.5f, bnH * 0.55f), bnH, 0f, 0f, bnH * 0.5f);
                        float bnDy = bnOv != null ? bnOv.dy : 0f;
                        FmTexAddVariant(batch, _fmmBanana, new Vector3(x, CellY(x, z) - 0.10f + bnDy, z), bnYaw,
                            new Vector3(sc, sc, sc), texTint);
                        placed++;
                    }
                }
                // Coconut palms (recoloured TreesPack palm, Lite vertex colours)
                if (_fmmPalm != null && th.palms > 0.35f && v.Count < 55000 && tris.Count < 150000)
                {
                    uint hh = FmHash((uint)(d.id * 40503u + 0x70c0a7u));
                    float pr = th.palms * 0.13f;
                    if ((hh & 0xffff) / 65535f < pr)
                    {
                        var rng = new FmRng(hh | 1u);
                        for (int att = 0; att < 8; att++)
                        {
                            float x = x0 + 3f + rng.Next() * (spanX - 6f), z = z0 + 3f + rng.Next() * (spanZ - 6f);
                            float r1 = rng.Next(), r2 = rng.Next();
                            if (!Free(x, z, 7.0f, 2.5f, 2f, 4.5f, 0.82f)) continue;
                            float sc = Mathf.Lerp(0.62f, 0.88f, r2);
                            FmEmitVariantLite(_fmmPalm, new Vector3(x, CellY(x, z) - 0.25f, z), r1 * 360f,
                                new Vector3(sc, sc, sc), FmWhite(), v, nrm, col, tris);
                            break;
                        }
                    }
                }
                // Acacia landmark (large umbrella tree, very sparse, vertex colours)
                if (_fmmAcacia != null && th.trees > 0.6f && v.Count < 26000 && tris.Count < 70000)
                {
                    uint hh = FmHash((uint)(d.id * 19349663u + 0xacac1a71u));
                    if ((hh & 0xffff) / 65535f < 0.004f * th.trees * Mathf.Clamp01(0.4f + th.landmarks))
                    {
                        var rng = new FmRng(hh | 1u);
                        for (int att = 0; att < 8; att++)
                        {
                            float x = x0 + 6f + rng.Next() * (spanX - 12f), z = z0 + 6f + rng.Next() * (spanZ - 12f);
                            float r1 = rng.Next(), r2 = rng.Next();
                            if (!Free(x, z, 11f, 3f, 2f, 8f, 0.86f)) continue;
                            float sc = Mathf.Lerp(0.55f, 0.78f, r2);
                            FmEmitVariantLite(_fmmAcacia, new Vector3(x, CellY(x, z) - 0.3f, z), r1 * 360f,
                                new Vector3(sc, sc, sc), FmWhite(), v, nrm, col, tris);
                            break;
                        }
                    }
                }

                // Props yard trees near settlements / roadside living areas
                if (_fmmTreeProps != null && _fmmTreeProps.Length > 0)
                {
                    float settle = Mathf.Clamp01(th.houses * 0.75f + th.palms * 0.35f + (townish ? 0.25f : 0f));
                    int target = Mathf.Clamp(Mathf.RoundToInt(9f * settle), 0, 12);
                    var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x6a09e667u)));
                    int placed = 0;
                    for (int att = 0; att < target * 7 && placed < target; att++)
                    {
                        float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                        float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next();
                        if (r1 > 0.25f + 0.75f * settle) continue;
                        if (!Free(x, z, 5.0f, 2.0f, 1.5f, 1.5f, 0.80f)) continue;
                        var mdl = _fmmTreeProps[Mathf.Min((int)(r2 * _fmmTreeProps.Length), _fmmTreeProps.Length - 1)];
                        if (mdl == null || mdl.Size.y < 0.05f) continue;
                        float targetH = Mathf.Lerp(4.0f, 7.5f, r3);
                        float sc = targetH / mdl.Size.y;
                        int ydIdx = placed;
                        float ydX = x, ydZ = z, ydYaw = r1 * 360f, ydBaseY = CellY(x, z) - 0.12f;
                        var ydOv = FmMapOverride(d.id, 10, ydIdx);
                        if (ydOv != null)
                        {
                            if (ydOv.del == 1) { placed++; continue; }
                            float ydSc = ydOv.scale > 0.001f ? ydOv.scale : 1f;
                            x += ydOv.dx; z += ydOv.dz; ydYaw += ydOv.dyaw; sc *= ydSc;
                        }
                        FmRecordBaked(d.id, 10, ydIdx, ydX, ydZ, ydBaseY + targetH * 0.45f, ydYaw,
                            Mathf.Max(1.5f, targetH * 0.42f), targetH, 0f, 0f, targetH * 0.5f);
                        float ydDy = ydOv != null ? ydOv.dy : 0f;
                        var leaf = r2 < 0.35f ? FmCol(0.13f, 0.30f, 0.09f) : FmCol(0.19f, 0.36f, 0.11f);
                        FmEmitModel(mdl, new Vector3(x, CellY(x, z) - 0.12f + ydDy, z), ydYaw,
                            new Vector3(sc, sc, sc), 1, leaf, FmCol(0.24f, 0.16f, 0.09f), v, nrm, col, tris);
                        placed++;
                    }
                }

                // Stylized + rock-pack scatter
                if (_fmmRocks != null && _fmmRocks.Length > 0 && th.rocks > 0f)
                {
                    int target = Mathf.Clamp(Mathf.RoundToInt(8f * th.rocks), 0, 12);
                    var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x1f83d9abu)));
                    int placed = 0;
                    for (int att = 0; att < target * 6 && placed < target; att++)
                    {
                        float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                        float r1 = rng.Next(), r2 = rng.Next(), r3 = rng.Next();
                        float fn = FmNoise(x * 0.009f - 5f, z * 0.009f + 2f);
                        if (r1 > 0.20f + 0.9f * Mathf.Max(fn, SlopeNy(x, z) < 0.86f ? 0.45f : 0f)) continue;
                        if (!Free(x, z, 4.0f, 1.5f, 1.5f, 1.2f, 0.62f)) continue;
                        var mdl = _fmmRocks[Mathf.Min((int)(r2 * _fmmRocks.Length), _fmmRocks.Length - 1)];
                        if (mdl == null) continue;
                        float targetW = Mathf.Lerp(0.8f, 2.6f, r3 * r3);
                        float sc = targetW / Mathf.Max(mdl.Size.x, 0.05f);
                        float sy = sc * Mathf.Lerp(0.8f, 1.4f, rng.Next());
                        int rkIdx = placed;
                        float rkX = x, rkZ = z, rkYaw = r1 * 360f, rkBaseY = CellY(x, z) - 0.12f;
                        var rkOv = FmMapOverride(d.id, 11, rkIdx);
                        if (rkOv != null)
                        {
                            if (rkOv.del == 1) { placed++; continue; }
                            float rkSc = rkOv.scale > 0.001f ? rkOv.scale : 1f;
                            x += rkOv.dx; z += rkOv.dz; rkYaw += rkOv.dyaw; sc *= rkSc; sy *= rkSc;
                        }
                        FmRecordBaked(d.id, 11, rkIdx, rkX, rkZ, rkBaseY + targetW * 0.3f, rkYaw,
                            Mathf.Max(1.1f, targetW * 0.6f), Mathf.Max(0.6f, targetW * 0.6f), 0f, 0f, 0.5f);
                        float rkDy = rkOv != null ? rkOv.dy : 0f;
                        FmEmitModel(mdl, new Vector3(x, CellY(x, z) - 0.12f + rkDy, z), rkYaw,
                            new Vector3(sc, sy, sc), 2, FmWhite(), FmWhite(), v, nrm, col, tris);
                        placed++;
                    }
                }
            }

            DPhase(5); // tropical / settlement / rocks

            // ---- 3a. modular city-builder kit road surfaces (LOD0) ----
            if (lod0)
            {
                var roadSlot = FmTexSlotFor(batch, CityKitFactory.RoadMat());
                FmEmitCityKitRoads(roadSlot, d, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                FmEmitConcreteAprons(roadSlot, d, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                if (roadSlot.V.Count == 0) batch.Remove(roadSlot);
            }

            DPhase(6); // road skin + concrete aprons

            // ---- 3b. modular city-builder kit pavement plazas (LOD0) ----
            // Applied across all 24 quadrants, weighted by settlement density.
            // A 2x2 cluster of 5.7 m kit slabs (terrain-conformed vertices,
            // exactly road/water/trail/building cleared) forms a small paved
            // town plaza.
            if (lod0 && _fmmCityKit != null && _fmmCityKit.Length >= 2)
            {
                uint ckh = FmHash((uint)(d.id * 2654435761u + 0x51ed270bu));
                float rollP = (ckh & 0xffff) / 65535f;
                float prob = 0.10f + th.houses * 0.35f + (townish ? 0.12f : 0f);
                if (rollP < prob)
                {
                    var prng = new FmRng(FmHash(ckh | 1u));
                    for (int att = 0; att < 10; att++)
                    {
                        float px = x0 + 9f + prng.Next() * (spanX - 18f);
                        float pz = z0 + 9f + prng.Next() * (spanZ - 18f);
                        float pyaw = Mathf.Floor(prng.Next() * 4f) * 90f;
                        Quaternion pq = Quaternion.Euler(0f, pyaw, 0f);
                        bool ok = Free(px, pz, 8.5f, 4f, 3f, 6f, 0.80f);
                        for (int ci = 0; ci < 4 && ok; ci++)
                        {
                            float ox = (ci & 1) == 0 ? -5.7f : 5.7f;
                            float oz = (ci & 2) == 0 ? -5.7f : 5.7f;
                            Vector3 cp = pq * new Vector3(ox, 0f, oz);
                            float qx = px + cp.x, qz = pz + cp.z;
                            if (!InCell(qx, qz) || !Free(qx, qz, 4.8f, 2.5f, 2f, 2.5f, 0.78f)) { ok = false; break; }
                        }
                        if (!ok) continue;
                        for (int ti = 0; ti < 4; ti++)
                        {
                            float ox = (ti & 1) == 0 ? -2.85f : 2.85f;
                            float oz = (ti & 2) == 0 ? -2.85f : 2.85f;
                            Vector3 off = pq * new Vector3(ox, 0f, oz);
                            float tx = px + off.x, tz = pz + off.z;
                            float tyaw = pyaw + (ti & 1) * 90f + ((ti & 2) != 0 ? 180f : 0f);
                            var pv = _fmmCityKit[(ti + (int)(ckh & 1u)) & 1];
                            if (pv == null || pv.Parts == null || pv.Parts.Length == 0) continue;
                            var part = pv.Parts[0];
                            var mesh = part.Mesh;
                            if (mesh == null) continue;
                            var vs = mesh.vertices;
                            var ns = mesh.normals;
                            var uvs = mesh.uv;
                            var idx = mesh.GetIndices(0, false);
                            var slot = FmTexSlotFor(batch, part.Materials[0]);
                            var rot = Quaternion.Euler(0f, tyaw, 0f);
                            int baseIdx = slot.V.Count;
                            var map = new int[vs.Length];
                            for (int q = 0; q < map.Length; q++) map[q] = -1;
                            for (int ii = 0; ii + 2 < idx.Length; ii += 3)
                            {
                                for (int kk = 0; kk < 3; kk++)
                                {
                                    int oi = idx[ii + kk];
                                    int ni2 = map[oi];
                                    if (ni2 < 0)
                                    {
                                        ni2 = slot.V.Count - baseIdx;
                                        map[oi] = ni2;
                                        Vector3 wp = new Vector3(tx, 0f, tz) + rot * vs[oi];
                                        wp.y = CellY(wp.x, wp.z) + 0.07f;
                                        slot.V.Add(wp);
                                        Vector3 nn = ns != null && ns.Length == vs.Length ? rot * ns[oi] : Vector3.up;
                                        slot.N.Add(nn.sqrMagnitude > 1e-6f ? nn.normalized : Vector3.up);
                                        slot.Uv.Add(uvs != null && uvs.Length == vs.Length ? uvs[oi] : Vector2.zero);
                                        slot.C.Add(texTint);
                                    }
                                    slot.T.Add(baseIdx + ni2);
                                }
                            }
                        }
                        _fmCityKitCells.Add(d.id);
                        if (!_fmCityKitLogged)
                        {
                            _fmCityKitLogged = true;
                            UnityEngine.Debug.Log($"TrackBuilder: citykit plaza placed at ({px:0},{pz:0}) cell {d.ci},{d.cz}");
                        }
                        break;
                    }
                }
            }

            DPhase(7); // pavement plazas

            // ---- 3b2. ground cover (LOD0 + LOD1) ----
            // Whole-cell continuous ground (Karera/Ground, Dec 23 2026): one
            // world-textured mesh per cell — grass / forest floor / mud layers
            // blended in the shader, tinted with the terrain vertex colour
            // (x1.0, exact match to LOD2 / far collar). Every land quad is
            // covered. The old lush-green corridor turf band (FmGrassGround) is
            // retired (Dec 23 2026): its flat green paint was covering the
            // mud / forest ground textures along the road.
            if (lod <= 1)
            {
                var ground = new FmGroundBatch();
                FmGrassGroundAll(ground, d, gh, n, spanX, spanZ, x0, z0, col, 0f,
                    lod0 ? FmGrassMatLift - 0.02f : FmGrassMatLift);
                FmFinishGround(cell, d, ground, lod);
                DPhase(11);
            }
            // LOD1 far cover grass: the same fixed low-poly cover cards as the
            // LOD0 chunk mesh (same deterministic nodes, same 640 m fade
            // material), so the LOD0<->LOD1 swap shows no change and distant
            // fields and hills stay grassy.
            if (!lod0 && (d.buildings == null || d.buildings.Count < FmGrassMatSkipHulls))
            {
                FmEnsureGrassDist(d);
                var cmask = FmGrassBuildMaskGrid(d);
                FmTriGrid cwater = d.water != null && d.water.Count >= 9 ? new FmTriGrid(d.water, x0, z0, spanX, spanZ, 16f, 4.5f) : null;
                FmTriGrid ctrail = d.trails != null && d.trails.Count >= 9 ? new FmTriGrid(d.trails, x0, z0, spanX, spanZ, 16f, 4.5f) : null;
                FmBldGrid cbld = d.buildings != null && d.buildings.Count > 0 ? new FmBldGrid(d.buildings, x0, z0, spanX, spanZ, 16f, 4.5f) : null;
                FmEmitGrassCover(batch, d, gh, n, x0, z0, spanX, spanZ, cmask, cwater, ctrail, cbld,
                    0, 0, 1, out int cvN, out float cvT);
                if (_fmGrassCoverLogs < 6 && cvN > 0)
                {
                    _fmGrassCoverLogs++;
                    Debug.Log($"TrackBuilder: grass cover LOD1 cell {d.ci},{d.cz} pieces={cvN} tris={cvT:0}");
                }
                DPhase(11);
            }

            // ---- 3c. corn fields: row canopy ground + crossed-card plants (Dec 2026) ----
            FmCornFieldCover(batch, d, x0, z0, spanX, spanZ, lod0, CellY, Free);
            DPhase(11); // corn fields

            // ---- 3c-retired. 260-tri road-frontage corn scatter (FmCornPlants = false) ----
            // Rows of the Downloads corn plant (CornFactory, 1.88 m, 260 tris)
            // inside every corn field polygon that overlaps this cell, snapped
            // to the cell terrain grid. Rows run along the field's longest edge
            // and the rows nearest a road are filled first up to FmCornCellTris:
            // the frontage is in full rows, far LODs keep the corn terrain
            // colour only. Road distance comes from a 6 m chamfer field written
            // once per cell, so candidates are pruned before any polygon test.
            // Measured (-perf, cell 18,4): corn phase ~50-60 ms for a full corn
            // cell (923 plants = 240k tris emitted into the FmTex batch).
            // OFF: FmCornPlants is false (Dec 2026) - the whole step is skipped
            // and corn fields are left as terrain colour only.
            if (FmCornPlants && lod0 && _fmCornPlant != null && FullMapFarmland.CornCount > 0
                && FullMapFarmland.OverlapsRect(x0, z0, x0 + spanX, z0 + spanZ, FullMapFarmland.CornKind))
            {
                int cornKind = FullMapFarmland.CornKind;
                FullMapFarmland.QueryRect(x0, z0, x0 + spanX, z0 + spanZ, cornKind, _fmCornPolys);
                if (_fmCornPolys.Count > 0)
                {
                    int rdN = Mathf.CeilToInt(Mathf.Max(spanX, spanZ) / 6f) + 1;
                    float rdStepX = spanX / (rdN - 1), rdStepZ = spanZ / (rdN - 1);
                    if (_fmCornRd == null || _fmCornRd.Length < rdN * rdN) _fmCornRd = new float[rdN * rdN];
                    float[] rd = _fmCornRd;
                    // Mark the road nodes, then two chamfer passes give every
                    // node its approximate distance to the nearest road. Cheap
                    // even in highway-junction cells (thousands of road tris):
                    // ~12k nodes x constant work + a few nodes per road tri.
                    for (int i = 0; i < rdN * rdN; i++) rd[i] = 1e6f;
                    var rt = d.roadTop;
                    if (rt != null)
                    {
                        for (int i = 0; i + 8 < rt.Count; i += 9)
                        {
                            float ax2 = rt[i], az2 = rt[i + 2], bx2 = rt[i + 3], bz2 = rt[i + 5], cx4 = rt[i + 6], cz4 = rt[i + 8];
                            int xa = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(ax2, Mathf.Min(bx2, cx4)) - 2.5f - x0) / rdStepX));
                            int xb = Mathf.Min(rdN - 1, Mathf.CeilToInt((Mathf.Max(ax2, Mathf.Max(bx2, cx4)) + 2.5f - x0) / rdStepX));
                            int za = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(az2, Mathf.Min(bz2, cz4)) - 2.5f - z0) / rdStepZ));
                            int zb = Mathf.Min(rdN - 1, Mathf.CeilToInt((Mathf.Max(az2, Mathf.Max(bz2, cz4)) + 2.5f - z0) / rdStepZ));
                            for (int iz = za; iz <= zb; iz++)
                                for (int ix = xa; ix <= xb; ix++) rd[iz * rdN + ix] = 0f;
                        }
                    }
                    float rdS = Mathf.Max(rdStepX, rdStepZ), rdD = rdS * 1.4142f;
                    for (int iz = 0; iz < rdN; iz++)
                    {
                        int row = iz * rdN;
                        for (int ix = 0; ix < rdN; ix++)
                        {
                            float cur = rd[row + ix];
                            if (ix > 0) { float q = rd[row + ix - 1] + rdS; if (q < cur) cur = q; }
                            if (iz > 0)
                            {
                                float q = rd[row - rdN + ix] + rdS; if (q < cur) cur = q;
                                if (ix > 0) { q = rd[row - rdN + ix - 1] + rdD; if (q < cur) cur = q; }
                                if (ix < rdN - 1) { q = rd[row - rdN + ix + 1] + rdD; if (q < cur) cur = q; }
                            }
                            rd[row + ix] = cur;
                        }
                    }
                    for (int iz = rdN - 1; iz >= 0; iz--)
                    {
                        int row = iz * rdN;
                        for (int ix = rdN - 1; ix >= 0; ix--)
                        {
                            float cur = rd[row + ix];
                            if (ix < rdN - 1) { float q = rd[row + ix + 1] + rdS; if (q < cur) cur = q; }
                            if (iz < rdN - 1)
                            {
                                float q = rd[row + rdN + ix] + rdS; if (q < cur) cur = q;
                                if (ix < rdN - 1) { q = rd[row + rdN + ix + 1] + rdD; if (q < cur) cur = q; }
                                if (ix > 0) { q = rd[row + rdN + ix - 1] + rdD; if (q < cur) cur = q; }
                            }
                            rd[row + ix] = cur;
                        }
                    }
                    _fmCornCand.Clear();
                    for (int pi = 0; pi < _fmCornPolys.Count && _fmCornCand.Count < FmCornMaxCand; pi++)
                    {
                        var poly = _fmCornPolys[pi];
                        var rg = poly.rings;
                        int rs = poly.ringStart[0], rl = poly.ringLen[0];
                        // Row axis = longest outer edge of the field.
                        float ex = 1f, ez = 0f, bestLen2 = -1f;
                        for (int i = 0; i < rl; i++)
                        {
                            int j = i + 1 == rl ? 0 : i + 1;
                            float dx = rg[rs + j * 2] - rg[rs + i * 2], dz = rg[rs + j * 2 + 1] - rg[rs + i * 2 + 1];
                            float l2 = dx * dx + dz * dz;
                            if (l2 > bestLen2) { bestLen2 = l2; ex = dx; ez = dz; }
                        }
                        if (bestLen2 < 25f) { ex = 1f; ez = 0f; }
                        float el = Mathf.Max(0.001f, Mathf.Sqrt(ex * ex + ez * ez));
                        ex /= el; ez /= el;
                        float rx = -ez, rz = ex; // across the rows
                        // (u along rows, v across rows): extents of the field
                        // ring and of the cell rect, so each cell only walks
                        // the part of the field grid that can land in the cell.
                        float u0 = float.MaxValue, u1 = float.MinValue, v0 = float.MaxValue, v1 = float.MinValue;
                        for (int i = 0; i < rl; i++)
                        {
                            float rpx = rg[rs + i * 2], rpz = rg[rs + i * 2 + 1];
                            float ru = rpx * ex + rpz * ez, rv = rpx * rx + rpz * rz;
                            if (ru < u0) u0 = ru; if (ru > u1) u1 = ru;
                            if (rv < v0) v0 = rv; if (rv > v1) v1 = rv;
                        }
                        float cu0 = float.MaxValue, cu1 = float.MinValue, cv0 = float.MaxValue, cv1 = float.MinValue;
                        for (int c = 0; c < 4; c++)
                        {
                            float qx = (c & 1) == 0 ? x0 : x0 + spanX, qz = (c & 2) == 0 ? z0 : z0 + spanZ;
                            float qu = qx * ex + qz * ez, qv = qx * rx + qz * rz;
                            if (qu < cu0) cu0 = qu; if (qu > cu1) cu1 = qu;
                            if (qv < cv0) cv0 = qv; if (qv > cv1) cv1 = qv;
                        }
                        float uLo = Mathf.Max(u0, cu0), uHi = Mathf.Min(u1, cu1);
                        float vLo = Mathf.Max(v0, cv0), vHi = Mathf.Min(v1, cv1);
                        if (uLo > uHi || vLo > vHi) continue;
                        float vStart = v0 + 0.9f, uStart = u0 + 0.6f;
                        int k0 = Mathf.CeilToInt((vLo - vStart) / FmCornRowStep), k1 = Mathf.FloorToInt((vHi - vStart) / FmCornRowStep);
                        uint ph = FmHash((uint)(d.id * 2654435761u + 0x7f4a7c15u) ^ (uint)((int)(x0 * 0.37f) * 40503 + (int)(z0 * 0.37f) * 6947 + pi * 2654435761u));
                        for (int k = k0; k <= k1 && _fmCornCand.Count < FmCornMaxCand; k++)
                        {
                            float rowV = vStart + k * FmCornRowStep;
                            float uOff = (k & 1) != 0 ? FmCornPlantStep * 0.5f : 0f;
                            int m0 = Mathf.CeilToInt((uLo - uStart - uOff) / FmCornPlantStep), m1 = Mathf.FloorToInt((uHi - uStart - uOff) / FmCornPlantStep);
                            for (int m = m0; m <= m1; m++)
                            {
                                uint h = FmHash(ph ^ (uint)(k * 73856093) ^ (uint)(m * 19349663));
                                float fr = (h & 0xff) / 255f, fa = ((h >> 8) & 0xff) / 255f, fb = ((h >> 16) & 0xff) / 255f, fc2 = ((h >> 24) & 0xff) / 255f;
                                float gU = uStart + uOff + m * FmCornPlantStep;
                                float cu = gU + (fr - 0.5f) * 0.55f, cvv = rowV + (fa - 0.5f) * 0.34f;
                                float px2 = cu * ex + cvv * rx, pz2 = cu * ez + cvv * rz;
                                if (px2 < x0 + 1f || px2 > x0 + spanX - 1f || pz2 < z0 + 1f || pz2 > z0 + spanZ - 1f) continue;
                                // road field prune: only rows near a road are candidates
                                float rdist = rd[Mathf.Clamp(Mathf.RoundToInt((pz2 - z0) / rdStepZ), 0, rdN - 1) * rdN
                                                + Mathf.Clamp(Mathf.RoundToInt((px2 - x0) / rdStepX), 0, rdN - 1)];
                                if (rdist >= FmCornRoadCap) continue;
                                if (!FullMapFarmland.Inside(poly, px2, pz2)) continue;
                                if (!Free(px2, pz2, 2.6f, 1.2f, 1.2f, 2.0f, 0.84f)) continue;
                                _fmCornCand.Add(new FmCornCand
                                {
                                    x = px2, z = pz2,
                                    yaw = Mathf.Atan2(ex, ez) * Mathf.Rad2Deg + (fb - 0.5f) * 24f,
                                    scale = 0.92f + 0.20f * fc2, // 1.73-2.10 m stalks
                                    dist = rdist,
                                    key = h,
                                });
                                if (_fmCornCand.Count >= FmCornMaxCand) break;
                            }
                        }
                    }
                    // Fields with no road inside the cap (rare): uniform scatter
                    // over the whole polygon so the field is never left empty.
                    if (_fmCornCand.Count == 0)
                    {
                        int maxP0 = Mathf.Max(1, FmCornCellTris / Mathf.Max(1, _fmCornTris));
                        var frng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x3c6ef372u)));
                        for (int att = 0; att < maxP0 * 30 && _fmCornCand.Count < maxP0; att++)
                        {
                            float fx = x0 + 1f + frng.Next() * (spanX - 2f), fz = z0 + 1f + frng.Next() * (spanZ - 2f);
                            float r1 = frng.Next(), r2 = frng.Next();
                            bool inAny = false;
                            for (int pi = 0; pi < _fmCornPolys.Count && !inAny; pi++) inAny = FullMapFarmland.Inside(_fmCornPolys[pi], fx, fz);
                            if (!inAny || !Free(fx, fz, 2.6f, 1.2f, 1.2f, 2.0f, 0.84f)) continue;
                            _fmCornCand.Add(new FmCornCand { x = fx, z = fz, yaw = r1 * 360f, scale = 0.98f + 0.12f * r2, dist = FmCornRoadCap, key = (uint)(att * 2654435761u) });
                        }
                    }
                    if (_fmCornCand.Count > 0)
                    {
                        // Nearest road first (ties by the hash: same result every run).
                        _fmCornCand.Sort((a, b) => a.dist != b.dist ? a.dist.CompareTo(b.dist) : a.key.CompareTo(b.key));
                        int maxPlants = Mathf.Max(1, FmCornCellTris / Mathf.Max(1, _fmCornTris));
                        int nPlants = Mathf.Min(maxPlants, _fmCornCand.Count);
                        for (int i = 0; i < nPlants; i++)
                        {
                            var cs = _fmCornCand[i];
                            float kb = ((cs.key >> 24) & 0xff) / 255f;
                            byte tr = (byte)Mathf.Lerp(212f, 255f, kb), tg = (byte)Mathf.Lerp(224f, 255f, kb), tb = (byte)Mathf.Lerp(198f, 236f, kb);
                            FmTexAddOak(batch, _fmCornPlant, new Vector3(cs.x, CellY(cs.x, cs.z) - 0.02f, cs.z), cs.yaw,
                                new Vector3(cs.scale, cs.scale, cs.scale), new Color32(tr, tg, tb, 255));
                        }
                        _fmCornEmittedTotal += nPlants;
                        if (_fmCornLoggedCells < 8)
                        {
                            _fmCornLoggedCells++;
                            UnityEngine.Debug.Log($"TrackBuilder: corn field cell {d.ci},{d.cz} polys={_fmCornPolys.Count} candidates={_fmCornCand.Count} plants={nPlants} tris={nPlants * _fmCornTris}");
                        }
                    }
                }
            }
            DPhase(11); // corn fields

            // ---- 4. railing barriers (imported railings-fbx pack, LOD0) ----
            // Placed only on hazardous/high road edges by BuildFmRoadAnchors
            // (kind 4 anchors). Merged into this cell's textured batch so the
            // grey metal and yellow warning textures render with one mesh GO.
            if (lod0 && d.anchors != null && d.anchors.Count > 0 && RailingBarrierFactory.Ensure())
            {
                float RailEdgeY(FmAnchor a)
                {
                    Vector3 edgePt = new Vector3(a.edgeX, a.edgeY, a.edgeZ);
                    return FmRoadLiftY(edgePt, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                }
                var railColV = new List<Vector3>();
                var railColT = new List<int>();
                var railDummyN = new List<Vector3>();
                var railDummyC = new List<Color32>();
                int prevChain = int.MinValue;
                float prevS = -999f, prevY = 0f;
                Vector3 prevP = Vector3.zero;
                foreach (var a in d.anchors)
                {
                    if (a.kind != 4 || a.railLen <= 0.01f) continue;
                    var rv = RailingBarrierFactory.Get(a.railVariant);
                    if (rv == null || rv.Variant == null || rv.Variant.Parts == null) continue;
                    float surfY = RailEdgeY(a);
                    // GuardRail collision wall along the same chain: catches a
                    // car that leaves the carriageway at these high/dangerous edges.
                    if (prevChain == a.chainId && a.sAlong > prevS && a.sAlong - prevS <= 3.4f)
                    {
                        Vector3 a0 = prevP, a1 = new Vector3(a.x, surfY, a.z);
                        Vector3 mid = (a0 + a1) * 0.5f;
                        float sdx = a1.x - a0.x, sdz = a1.z - a0.z;
                        float sdl = Mathf.Sqrt(sdx * sdx + sdz * sdz);
                        if (sdl > 0.05f)
                        {
                            float cy = (prevY + surfY) * 0.5f + 0.28f;
                            var qSeg = Quaternion.Euler(0f, Mathf.Atan2(sdx, sdz) * Mathf.Rad2Deg, 0f);
                            FmAddBox(railColV, railDummyN, railDummyC, railColT,
                                new Vector3(mid.x, cy, mid.z), new Vector3(0.24f, 1.34f, sdl + 0.06f), qSeg,
                                new Color32(255, 255, 255, 255));
                        }
                    }
                    prevChain = a.chainId; prevS = a.sAlong; prevY = surfY; prevP = new Vector3(a.x, surfY, a.z);
                    // FBX barrier long axis is local +X. Each piece spans the
                    // exact chord between its two station points (both ends
                    // lifted like the road edge) and pitches with the grade,
                    // so neighbouring pieces share their joint point exactly:
                    // one continuous barrier line on bends and slopes.
                    Vector3 LiftPoint(float px, float py, float pz)
                        => new Vector3(px, FmRoadLiftY(new Vector3(px, py, pz), gh, n, invX, invZ, x0, z0, spanX, spanZ), pz);
                    Vector3 b0 = LiftPoint(a.railP0x, a.railP0y, a.railP0z);
                    Vector3 b1 = LiftPoint(a.railP1x, a.railP1y, a.railP1z);
                    Vector3 bd = b1 - b0;
                    float bHoriz = Mathf.Sqrt(bd.x * bd.x + bd.z * bd.z);
                    float bLen = bd.magnitude;
                    if (bLen > 0.05f && bHoriz > 0.05f)
                    {
                        float yaw = Mathf.Atan2(-bd.z / bHoriz, bd.x / bHoriz) * Mathf.Rad2Deg;
                        float pitch = Mathf.Atan2(bd.y, bHoriz) * Mathf.Rad2Deg;
                        float xscale = (bLen * 1.03f) / rv.Length;
                        // Height follows the small-world prop scale (X stays
                        // station-tied so barrier spans stay gap-free).
                        float vy = 2.10f * FullMapMapStyle.PropScale;
                        Vector3 pos = (b0 + b1) * 0.5f;
                        pos.y -= 0.05f;
                        var mtx = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yaw, pitch), new Vector3(xscale, vy, vy));
                        for (int pi = 0; pi < rv.Variant.Parts.Length; pi++)
                        {
                            var part = rv.Variant.Parts[pi];
                            if (part == null || part.Mesh == null) continue;
                            FmTexAddMesh(batch, part.Mesh, mtx, part.Materials, texTint, false);
                        }
                    }
                }
                if (railColV.Count >= 3)
                {
                    var rcm = new Mesh { name = $"FmRailCol_{d.ci}_{d.cz}" };
                    rcm.indexFormat = railColV.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                    rcm.SetVertices(railColV);
                    rcm.SetTriangles(railColT, 0);
                    rcm.RecalculateBounds();
                    cell.railColMesh = rcm;
                }
            }

            DPhase(8); // railing barriers

            // ---- 4c. street lights (Downloads street+light.fbx, LOD0) ----
            // Full textured street-light model (pole, fuse box, arm, lamp head)
            // replaces the procedural pole + Kenney lamp head at LOD0;
            // AddFmRoadsideProps skips kind 0 at LOD0 when the factory is ready.
            // LOD1 keeps the cheap procedural pole, LOD2 the far crossed card.
            if (lod0 && d.anchors != null && d.anchors.Count > 0 && StreetLightFactory.Ensure())
            {
                var sl = StreetLightFactory.Variant;
                float targetH = 7.6f * FullMapMapStyle.PropScale;
                float slScale = targetH / Mathf.Max(StreetLightFactory.Height, 0.05f);
                int lightCount = 0;
                for (int ai = 0; ai < d.anchors.Count; ai++)
                {
                    var a = d.anchors[ai];
                    if (a.kind != 0) continue;
                    var mapOv = FmMapOverride(d.id, 2, ai);
                    if (mapOv != null && mapOv.del == 1) continue;
                    Vector3 edgePt = new Vector3(a.edgeX, a.edgeY, a.edgeZ);
                    float edgeLiftY = FmRoadLiftY(edgePt, gh, n, invX, invZ, x0, z0, spanX, spanZ);
                    float terrY = CellY(a.x, a.z);
                    float footX0 = a.edgeX + a.nx * a.run, footZ0 = a.edgeZ + a.nz * a.run;
                    float effDrop = edgeLiftY - CellY(footX0, footZ0);
                    float wantRun = Mathf.Clamp(effDrop * 1.3f + 0.5f, a.run, 45f);
                    float drawnFootY;
                    if (wantRun > a.run + 0.05f)
                    {
                        float fx2 = a.edgeX + a.nx * wantRun, fz2 = a.edgeZ + a.nz * wantRun;
                        drawnFootY = Mathf.Min(CellY(fx2, fz2), FmHeightAt(fx2, fz2)) - 0.40f;
                    }
                    else drawnFootY = Mathf.Min(a.footY, CellY(footX0, footZ0) - 0.40f);
                    float skirtY = a.offset < wantRun && wantRun > 0.01f ? Mathf.Lerp(edgeLiftY, drawnFootY, a.offset / wantRun) : drawnFootY;
                    float surfY = Mathf.Max(terrY, skirtY);
                    float ax = a.x, az = a.z, ayaw = a.yawDeg;
                    if (mapOv != null)
                    {
                        ax += mapOv.dx; az += mapOv.dz; ayaw += mapOv.dyaw;
                        surfY = CellY(ax, az) + 0.05f + mapOv.dy;
                    }
                    // Model arm is local +X; a.yawDeg points local +Z at the road,
                    // so yaw - 90 turns the arm over the carriageway.
                    Vector3 pos = new Vector3(ax, surfY - 0.05f, az);
                    FmTexAddVariant(batch, sl, pos, ayaw - 90f, new Vector3(slScale, slScale, slScale), texTint);
                    lightCount++;
                }
                if (lightCount > 0 && !_fmStreetLightLogged)
                {
                    _fmStreetLightLogged = true;
                    UnityEngine.Debug.Log($"TrackBuilder: street lights textured cell {d.ci},{d.cz} count={lightCount} h={targetH:0.0}m tris={StreetLightFactory.Tris}");
                }
            }

            DPhase(9); // street lights
            FmTexFinish(cell, d, batch, lod);
            DPhase(10); // FmTex mesh upload
            if (dph != null)
                _fmPerfDress = $"bld={dph[0]:0.0} grad={dph[1]:0.0} oak={dph[2]:0.0} belt={dph[3]:0.0} flow={dph[4]:0.0} rich={dph[5]:0.0} skin={dph[6]:0.0} plaza={dph[7]:0.0} rail={dph[8]:0.0} lamp={dph[9]:0.0} texfin={dph[10]:0.0}";
        }
    }
}
