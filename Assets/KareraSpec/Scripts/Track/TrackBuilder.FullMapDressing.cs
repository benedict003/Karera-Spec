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
        PineVariant _fmmOakBush;
        readonly Dictionary<int, int> _fmOaksByCell = new Dictionary<int, int>();
        readonly Dictionary<int, int> _fmOakBushesByCell = new Dictionary<int, int>();
        bool _fmOakLogged;
        PineVariant[] _fmmCityKit;
        bool _fmCityKitLogged;
        // Urban city buildings (attached Buildings.obj / city buildings 2)
        // and diagnostic coverage counters (unique cells/quadrants).
        PineVariant[] _fmmCityBld, _fmmCityLow;
        int[] _fmmCityBldTris, _fmmCityLowTris;
        CityBuildingFactory.Entry[] _fmmCityBldMeta, _fmmCityLowMeta;
        readonly HashSet<int> _fmCityHullCells = new HashSet<int>();
        readonly HashSet<int> _fmCityPrefabCells = new HashSet<int>();
        long _fmCityHullCount;
        int _fmCityPrefabCount;
        bool _fmCityBldLogged;
        // Brand signage diagnostics: per-cell sign counts + atlas state.
        readonly Dictionary<int, int> _fmSignsByCell = new Dictionary<int, int>();
        readonly Dictionary<int, int> _fmPrefabsByCell = new Dictionary<int, int>();
        bool _fmSignLogged;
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

        void FmTexAddOak(List<FmTexSlot> batch, PineVariant var, Vector3 pos, float yawDeg, Vector3 scale, Color32 tint)
        {
            if (var == null || var.Parts == null) return;
            var fv = FmOakFlat(var);
            var rot = Quaternion.Euler(0f, yawDeg, 0f);
            var mtx = Matrix4x4.TRS(pos, rot, scale);
            for (int s = 0; s < fv.Subs.Count; s++)
            {
                var sub = fv.Subs[s];
                if (sub.Mat == null || sub.V.Length == 0) continue;
                var slot = FmTexSlotFor(batch, sub.Mat);
                int b = slot.V.Count;
                for (int i = 0; i < sub.V.Length; i++)
                {
                    slot.V.Add(mtx.MultiplyPoint3x4(sub.V[i]));
                    slot.N.Add(rot * sub.N[i]);
                    slot.Uv.Add(sub.Uv[i]);
                    slot.C.Add(tint);
                }
                for (int k = 0; k < sub.T.Length; k++) slot.T.Add(b + sub.T[k]);
            }
        }

        void FmTexFinish(FmCell cell, FmCellData d, List<FmTexSlot> batch, int lod)
        {
            if (batch == null || batch.Count == 0) return;
            var mesh = new Mesh { name = $"FmTex_{d.ci}_{d.cz}_L{lod}" };
            long totalV = 0;
            for (int i = 0; i < batch.Count; i++) totalV += batch[i].V.Count;
            mesh.indexFormat = totalV > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            var allV = new List<Vector3>((int)totalV);
            var allN = new List<Vector3>((int)totalV);
            var allUv = new List<Vector2>((int)totalV);
            var allC = new List<Color32>((int)totalV);
            var mats = new Material[batch.Count];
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
            // Release the CPU-side copy: the merged FmTex mesh is never read
            // back, and on the shared-memory Intel UHD every kept copy costs
            // bandwidth. KeepIsReadable=false also lets Unity drop the buffer.
            mesh.UploadMeshData(true);
            cell.texMesh = mesh;
            var go = new GameObject($"FmTex_{d.ci}_{d.cz}");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = lod == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            cell.texGo = go;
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
        }

        sealed class FmBldBudget
        {
            public int houses, landmarks, gas, city;
            public float houseTris, lmTris, cityTris;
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

        static float FmPrefabScale(PineVariant v, float rws, bool useLow, float area, float realH)
        {
            float areaFac = useLow ? 1.08f : 1.05f;
            float hCap = Mathf.Min(realH * 1.08f, 16.5f);
            float nw = Mathf.Max(v.Size.x * rws, 0.1f);
            float nd = Mathf.Max(v.Size.z * rws, 0.1f);
            float fit = Mathf.Sqrt(Mathf.Max(area, 12f) * areaFac) / Mathf.Max(Mathf.Sqrt(nw * nd), 0.1f);
            float sc = useLow ? rws * Mathf.Clamp(fit, 0.16f, 1.02f)
                              : Mathf.Clamp(fit, 0.10f, 0.72f);
            float h = v.Size.y * sc;
            if (h > hCap) sc *= hCap / Mathf.Max(h, 0.01f);
            return Mathf.Max(sc, 0.06f);
        }

        // Picks the urban building variant whose real-metre proportions best
        // fit this hull's footprint and real target height (uniform scale,
        // footprint <= ~1.08x hull area, height capped at the real target).
        // Only variants that fit the remaining per-cell triangle budget are
        // considered; returns -1 when none fit.
        static int FmPickFittingPrefab(PineVariant[] arr, int[] tris, CityBuildingFactory.Entry[] meta,
            bool useLow, float area, float realH, uint hash, float budgetLeft, out float outSc, out float outScore)
        {
            outSc = 1f; outScore = float.MaxValue;
            if (arr == null || arr.Length == 0) return -1;
            int best = -1;
            float bestScore = float.MaxValue, bestSc = 1f;
            float hCap = Mathf.Min(realH * 1.08f, 16.5f);
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (v == null) continue;
                int vt = tris != null && i < tris.Length ? tris[i] : 0;
                if (vt <= 0 || vt > budgetLeft) continue;
                float rws = 1f;
                if (useLow && meta != null && i < meta.Length && meta[i] != null)
                    rws = Mathf.Clamp(meta[i].realWorldScale, 0.8f, 10f);
                float sc = FmPrefabScale(v, rws, useLow, area, realH);
                float h = v.Size.y * sc;
                if (h > hCap) h = hCap;
                float fp = Mathf.Max(v.Size.x * sc * v.Size.z * sc, 1f);
                float score = Mathf.Abs(Mathf.Log(fp / Mathf.Max(area, 4f))) * 1.6f
                            + Mathf.Abs(h - realH) / Mathf.Max(realH, 1f) * 1.1f
                            + (h < 2.6f ? 0.45f : 0f);
                uint j = ((hash >> 8) ^ (uint)(i * 2654435761u));
                score += (j & 0xff) / 255f * 0.32f;
                if (score < bestScore) { bestScore = score; best = i; bestSc = sc; }
            }
            outSc = bestSc; outScore = bestScore;
            return best;
        }

        // Cheapest-triangle variant (used when a dense cell exhausts its model
        // triangle budget) so EVERY urban hull still gets a real zip model.
        static int FmPickCheapestPrefab(PineVariant[] arr, int[] tris, CityBuildingFactory.Entry[] meta,
            bool useLow, float area, float realH, out float outSc)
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
                float rws = 1f;
                if (useLow && meta != null && i < meta.Length && meta[i] != null)
                    rws = Mathf.Clamp(meta[i].realWorldScale, 0.8f, 10f);
                best = i; bestTris = vt; outSc = FmPrefabScale(v, rws, useLow, area, realH);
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
            // building hull gets a REAL model from the attached zip kits -
            // the expanded city2 kit (CityLowRise, ~30 low/mid-rise models on
            // one shared atlas) and the 15 Buildings.obj tower models
            // (CityBuildings) - instead of generated facade boxes. Per-cell
            // triangle budgets keep the Intel UHD frame cost bounded; once a
            // cell exhausts its budget the cheapest zip model is used so no
            // urban hull falls back to a flat prism.
            int bcount = d.buildings != null ? d.buildings.Count : 0;
            bool urban = bcount >= FmUrbanMinHulls;
            bool haveLow = _fmmCityLow != null && _fmmCityLow.Length > 0;
            bool haveBld = _fmmCityBld != null && _fmmCityBld.Length > 0;
            if (urban && hn >= 3 && area >= 1f && (haveLow || haveBld))
            {
                float cap = lod == 0
                    ? (bcount >= 80 ? 52000f : bcount >= 40 ? 36000f : bcount >= 20 ? 24000f : 16000f)
                    : (bcount >= 80 ? 18000f : bcount >= 40 ? 12000f : bcount >= 20 ? 8000f : 5000f);
                float rem = Mathf.Max(cap - bud.cityTris, 0f);
                int viLow = -1, viBld = -1;
                float scLow = 1f, scBld = 1f, scoreLow = float.MaxValue, scoreBld = float.MaxValue;
                if (haveLow)
                    viLow = FmPickFittingPrefab(_fmmCityLow, _fmmCityLowTris, _fmmCityLowMeta, true,
                        area, realH, h, rem, out scLow, out scoreLow);
                if (haveBld)
                    viBld = FmPickFittingPrefab(_fmmCityBld, _fmmCityBldTris, _fmmCityBldMeta, false,
                        area, realH, h, rem, out scBld, out scoreBld);
                bool useLow; int vi; float sc = 1f;
                if (viLow >= 0 || viBld >= 0)
                {
                    bool pickBld = viBld >= 0 && (viLow < 0
                        || scoreBld < scoreLow - 0.08f
                        || (area >= 180f && realH >= 10f && (h & 7u) == 0u && scoreBld < scoreLow + 0.7f));
                    if (pickBld) { useLow = false; vi = viBld; sc = scBld; }
                    else { useLow = true; vi = viLow; sc = scLow; }
                }
                else
                {
                    // Triangle budget exhausted: still replace the hull with
                    // the cheapest real zip model (no facade/prism fallback).
                    vi = haveLow ? FmPickCheapestPrefab(_fmmCityLow, _fmmCityLowTris, _fmmCityLowMeta,
                        true, area, realH, out sc) : -1;
                    if (vi >= 0) useLow = true;
                    else
                    {
                        vi = FmPickCheapestPrefab(_fmmCityBld, _fmmCityBldTris, _fmmCityBldMeta,
                            false, area, realH, out sc);
                        useLow = false;
                    }
                }
                var arr = useLow ? _fmmCityLow : _fmmCityBld;
                var tris = useLow ? _fmmCityLowTris : _fmmCityBldTris;
                if (vi >= 0 && arr != null && arr[vi] != null)
                {
                    var v = arr[vi];
                    int vt = tris[vi];
                    plan.kind = FmBldKind.City;
                    plan.variant = vi;
                    plan.lowRise = useLow;
                    plan.pos = new Vector3(cx, minH - 0.35f, cz);
                    plan.yawDeg = yaw;
                    plan.scale = sc;
                    plan.baseY = minH - 0.35f;
                    plan.w = v.Size.x * sc; plan.d = v.Size.z * sc; plan.h = v.Size.y * sc;
                    plan.footprint = area;
                    bud.city++; bud.cityTris += vt;
                    return plan;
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

        // ---------------- modular city-kit road surface skin (LOD0) ----------------

        struct FmRoadSkinVert { public float lf, lon, x, y, z; }

        // Vertex layout in the clip buffers: lf, lon, worldX, worldY, worldZ.
        static int FmClipRoadPoly(float[] src, int sn, float[] dst, int coord, float bound, bool keepGreater)
        {
            int dn = 0;
            for (int i = 0; i < sn; i++)
            {
                int j = (i + 1) % sn;
                int bi = i * 5, bj = j * 5;
                float va = src[bi + coord], vb = src[bj + coord];
                bool ina = keepGreater ? va >= bound : va <= bound;
                bool inb = keepGreater ? vb >= bound : vb <= bound;
                if (ina)
                {
                    int bd = dn * 5;
                    dst[bd] = src[bi]; dst[bd + 1] = src[bi + 1]; dst[bd + 2] = src[bi + 2];
                    dst[bd + 3] = src[bi + 3]; dst[bd + 4] = src[bi + 4];
                    dn++;
                }
                if (ina != inb)
                {
                    float denom = vb - va;
                    float t = Mathf.Abs(denom) > 1e-9f ? (bound - va) / denom : 0f;
                    int bd = dn * 5;
                    dst[bd] = src[bi] + (src[bj] - src[bi]) * t;
                    dst[bd + 1] = src[bi + 1] + (src[bj + 1] - src[bi + 1]) * t;
                    dst[bd + 2] = src[bi + 2] + (src[bj + 2] - src[bi + 2]) * t;
                    dst[bd + 3] = src[bi + 3] + (src[bj + 3] - src[bi + 3]) * t;
                    dst[bd + 4] = src[bi + 4] + (src[bj + 4] - src[bi + 4]) * t;
                    dst[bd + coord] = bound;
                    dn++;
                }
            }
            return dn;
        }

        // Textured road skin from the city-builder kit atlas (asphalt + solid
        // edge lines / yellow center / dashed lane dividers / plain access
        // strip), applied to every road of every quadrant at LOD0. Each
        // runtime roadTop triangle is classified by its cross-section width
        // (FullMapMapStyle.TriangleWidth), projected into lateral/longitudinal
        // road space and clipped into 5.7 m kit panels laterally + longitudinally
        // (repeating the panel on lateral excursions so no slivers are missed).
        // Each source triangle is lifted and subdivided with the exact same
        // rules as AddFmOverlay/EmitRoad first, then the skin vertices ride on
        // those emitted triangles + 4.5-15 mm - so the skin hugs the drawn road
        // and never lets the dark road mesh poke through. Collision and audit
        // road geometry stay untouched.
        void FmEmitCityKitRoads(FmTexSlot slot, FmCellData d, float[] gh, int n,
            float invX, float invZ, float x0, float z0, float spanX, float spanZ, Color32 tint)
        {
            var src = d.roadTop;
            if (src == null || src.Count < 9) return;
            float splitLen = Mathf.Max(spanX / Mathf.Max(n, 1), spanZ / Mathf.Max(n, 1)) * 1.5f;
            var bufA = new float[16 * 5];
            var bufB = new float[16 * 5];
            int emitted = 0;

            FmRoadSkinVert Mid(FmRoadSkinVert a, FmRoadSkinVert b)
            {
                FmRoadSkinVert m;
                m.lf = (a.lf + b.lf) * 0.5f;
                m.lon = (a.lon + b.lon) * 0.5f;
                m.x = (a.x + b.x) * 0.5f;
                m.z = (a.z + b.z) * 0.5f;
                m.y = (a.y + b.y) * 0.5f;
                m.y = FmRoadLiftY(new Vector3(m.x, m.y, m.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                return m;
            }

            void EmitLeaf(FmRoadSkinVert v0, FmRoadSkinVert v1, FmRoadSkinVert v2,
                int tile, float tileLen, float lift, bool plainFallback)
            {
                if (tile < 0 || tile > 3) tile = CityKitFactory.RoadTilePlain;
                // lf already spans the FULL carriageway 0..1 (computed on the
                // source ribbon before subdivision), so the kit panel maps
                // once across the road width; only repeat along the road in
                // seamless tileLen panels (no inset gap at panel seams).
                float lonMin = Mathf.Min(v0.lon, Mathf.Min(v1.lon, v2.lon));
                float lonMax = Mathf.Max(v0.lon, Mathf.Max(v1.lon, v2.lon));
                int k0 = Mathf.FloorToInt(lonMin / tileLen);
                int k1 = Mathf.FloorToInt(lonMax / tileLen);
                if (k1 - k0 > 24) k1 = k0 + 24;
                for (int k = k0; k <= k1; k++)
                {
                    float lonLo = k * tileLen, lonHi = (k + 1) * tileLen;
                    bufA[0] = v0.lf; bufA[1] = v0.lon; bufA[2] = v0.x; bufA[3] = v0.y; bufA[4] = v0.z;
                    bufA[5] = v1.lf; bufA[6] = v1.lon; bufA[7] = v1.x; bufA[8] = v1.y; bufA[9] = v1.z;
                    bufA[10] = v2.lf; bufA[11] = v2.lon; bufA[12] = v2.x; bufA[13] = v2.y; bufA[14] = v2.z;
                    int pn = 3;
                    pn = FmClipRoadPoly(bufA, pn, bufB, 1, lonLo, true); if (pn < 3) continue;
                    pn = FmClipRoadPoly(bufB, pn, bufA, 1, lonHi, false); if (pn < 3) continue;
                    int baseIdx = slot.V.Count;
                    for (int q = 0; q < pn; q++)
                    {
                        int bq = q * 5;
                        float lfLocal = Mathf.Clamp01(bufA[bq]);
                        float lonFrac = (bufA[bq + 1] - lonLo) / tileLen;
                        slot.V.Add(new Vector3(bufA[bq + 2], bufA[bq + 3] + lift, bufA[bq + 4]));
                        slot.N.Add(Vector3.up);
                        slot.Uv.Add(CityKitFactory.RoadUv(tile, lfLocal, lonFrac));
                        slot.C.Add(tint);
                    }
                    for (int q = 1; q + 1 < pn; q++)
                    {
                        // front-face winding matches AddFmOverlay (0, i+1, i)
                        slot.T.Add(baseIdx);
                        slot.T.Add(baseIdx + q + 1);
                        slot.T.Add(baseIdx + q);
                    }
                    emitted++;
                }
            }

            void SplitEmit(FmRoadSkinVert v0, FmRoadSkinVert v1, FmRoadSkinVert v2, int depth,
                int tile, float tileLen, float lift, bool plainFallback)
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
                    SplitEmit(v0, m01, m20, depth + 1, tile, tileLen, lift, plainFallback);
                    SplitEmit(m01, v1, m12, depth + 1, tile, tileLen, lift, plainFallback);
                    SplitEmit(m20, m12, v2, depth + 1, tile, tileLen, lift, plainFallback);
                    SplitEmit(m01, m12, m20, depth + 1, tile, tileLen, lift, plainFallback);
                    return;
                }
                EmitLeaf(v0, v1, v2, tile, tileLen, lift, plainFallback);
            }

            int triCount = src.Count / 9;
            bool haveSkin = d.roadSkinTile != null && d.roadSkinTile.Count >= triCount
                            && d.roadSkinLf != null && d.roadSkinLf.Count >= triCount * 3
                            && d.roadSkinLon != null && d.roadSkinLon.Count >= triCount * 3;
            for (int i = 0, tri = 0; i + 8 < src.Count; i += 9, tri++)
            {
                float ax = src[i], ay = src[i + 1], az = src[i + 2];
                float bx = src[i + 3], by = src[i + 4], bz = src[i + 5];
                float cx = src[i + 6], cy = src[i + 7], cz = src[i + 8];
                int tile = CityKitFactory.RoadTilePlain;
                float l0, l1, l2, o0, o1, o2;
                if (haveSkin)
                {
                    tile = d.roadSkinTile[tri];
                    l0 = d.roadSkinLf[tri * 3]; l1 = d.roadSkinLf[tri * 3 + 1]; l2 = d.roadSkinLf[tri * 3 + 2];
                    o0 = d.roadSkinLon[tri * 3]; o1 = d.roadSkinLon[tri * 3 + 1]; o2 = d.roadSkinLon[tri * 3 + 2];
                }
                else
                {
                    l0 = 0f; l1 = 1f; l2 = 0f;
                    o0 = ax + az; o1 = bx + bz; o2 = cx + cz;
                }
                float tileLen = CityKitFactory.RoadTileLengthM(tile);
                var r0 = new FmRoadSkinVert { lf = l0, lon = o0, x = ax, y = ay, z = az };
                var r1 = new FmRoadSkinVert { lf = l1, lon = o1, x = bx, y = by, z = bz };
                var r2 = new FmRoadSkinVert { lf = l2, lon = o2, x = cx, y = cy, z = cz };
                r0.y = FmRoadLiftY(new Vector3(r0.x, r0.y, r0.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                r1.y = FmRoadLiftY(new Vector3(r1.x, r1.y, r1.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                r2.y = FmRoadLiftY(new Vector3(r2.x, r2.y, r2.z), gh, n, invX, invZ, x0, z0, spanX, spanZ);
                float lift = 0.045f + (((uint)i * 2654435761u) & 7u) * 0.0015f;
                SplitEmit(r0, r1, r2, 0, tile, tileLen, lift, false);
            }
            if (emitted > 0)
            {
                if (_fmCityKitRoadCells.Add(d.id)) _fmCityKitRoadTris += emitted;
                if (!_fmCityKitRoadLogged)
                {
                    _fmCityKitRoadLogged = true;
                    UnityEngine.Debug.Log($"TrackBuilder: citykit road skin placed in cell {d.ci},{d.cz} (overlay tris={emitted})");
                }
            }
        }

        void AddFmDressing(FmCell cell, FmCellData d, float[] gh, int n, float spanX, float spanZ, float x0, float z0,
            List<Vector3> v, List<Vector3> nrm, List<Color32> col, List<int> tris,
            List<Vector3> colV, List<int> colT, int lod)
        {
            if (lod > 1 || !_fmDressReady) return;
            var th = FmThemeOf(d);
            if (th == null) return;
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
            int cityModelsEmitted = 0, cityBldEmitted = 0;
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
                    var plan = FmPlanBuilding(d, th, bud, bi, b, gh, n, x0, z0, invX, invZ, lod);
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
                        var arr = plan.lowRise ? _fmmCityLow : _fmmCityBld;
                        var cv = arr != null && plan.variant < arr.Length ? arr[plan.variant] : null;
                        if (cv != null)
                        {
                            FmTexAddVariant(batch, cv, plan.pos, plan.yawDeg,
                                new Vector3(plan.scale, plan.scale, plan.scale), texTint);
                            cityModelsEmitted++;
                            if (!plan.lowRise) cityBldEmitted++;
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
                    UnityEngine.Debug.Log($"TrackBuilder: urban models placed in cell {d.ci},{d.cz} (models={cityModelsEmitted} buildingsObj={cityBldEmitted})");
                }
            }
            if (cityBldEmitted > 0 && _fmCityPrefabCells.Add(d.id)) _fmCityPrefabCount += cityBldEmitted;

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
                // 10x tree-count pass (cookbook): the target is scaled x10 but
                // full-detail oaks stay capped by the per-cell triangle budget;
                // the overflow (and far LOD1) become 8-tri canopy cards, so the
                // extra trees cost almost nothing. Cells only exist near the
                // camera (LOD0 < 400 m, LOD1 < 900 m), so only camera-near
                // trees are ever loaded.
                const int OakDensityScale = 10;
                int baseTarget = oakKnob <= 0.001f ? 0 : Mathf.Clamp(Mathf.RoundToInt(8f * oakKnob), 1, 12);
                // Real OSM forest cover (FullMapForests, from the same open
                // land-cover data Google Maps draws): cells overlapping actual
                // forest get a denser fill target; elsewhere stays a lighter
                // scatter so real forests read as forest and open land stays open.
                bool cellForest = FullMapForests.OverlapsRect(x0, z0, x0 + spanX, z0 + spanZ);
                if (cellForest) baseTarget = Mathf.Clamp(Mathf.RoundToInt(baseTarget * 1.9f) + 4, 10, 26);
                int fullTarget = baseTarget * OakDensityScale;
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
                var rng = new FmRng(FmHash((uint)(d.id * 2654435761u + 0x4f1bbcdcu)));
                int placedTrees = 0, placedBushes = 0;
                int attemptsMax = fullTarget * 6;
                for (int att = 0; att < attemptsMax && placedTrees < target; att++)
                {
                    // Fixed random draw order keeps the accepted stream
                    // identical for LOD0 and LOD1 (strict-prefix LOD).
                    float x = x0 + 2f + rng.Next() * (spanX - 4f), z = z0 + 2f + rng.Next() * (spanZ - 4f);
                    float rModel = rng.Next(), rH = rng.Next(), rYaw = rng.Next(), rW = rng.Next();
                    float rRoll = rng.Next(), rUrban = rng.Next(), rTint = rng.Next();
                    float h = FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ);
                    if (h > 620f) continue;
                    float stand = SStep(0.30f, 0.62f, FmNoise(x * 0.0024f + 9.0f, z * 0.0024f - 3.0f));
                    float clump = SStep(0.46f, 0.70f, FmNoise(x * 0.0065f + 17.3f, z * 0.0065f - 9.1f));
                    float elevW = 1f - 0.70f * SStep(320f, 560f, h);
                    float forestW = FullMapForests.WeightAt(x, z);
                    float p;
                    if (forestW > 0f)
                        // Inside a real forest polygon: fill it. Weight comes
                        // from the OSM kind (wood/forest 1.0, park 0.65,
                        // scrub 0.55, orchard 0.45, protected 0.35) and the
                        // elevation fade is softened (montane forest is real).
                        p = Mathf.Clamp(0.55f + 0.45f * forestW, 0.05f, 1f)
                            * (1f - 0.35f * SStep(400f, 620f, h));
                    else
                        // Open land: light clumpy scatter only, so the map is
                        // not uniformly wooded and real forests stand out.
                        p = Mathf.Clamp((0.06f + 0.26f * stand + 0.34f * clump) * elevW, 0.02f, 0.55f);
                    if (rRoll > p) continue;
                    float urbanSkip = bcount >= 5 ? Mathf.Clamp01((bcount - 5f) / 135f) * 0.55f : 0f;
                    if (urbanSkip > 0f && rUrban < urbanSkip) continue;
                    float bldR = bcount >= 80 ? 5.5f : bcount >= 40 ? 5.0f : 4.5f;
                    if (!Free(x, z, 7.5f, 3.0f, 2.5f, bldR, 0.866f)) continue;
                    int vi;
                    if (theme == "farmland" || theme == "valley") vi = rModel < 0.45f ? 0 : rModel < 0.80f ? 1 : 2;
                    else if (theme == "town") vi = rModel < 0.30f ? 0 : rModel < 0.60f ? 1 : 2;
                    else vi = rModel < 0.25f ? 0 : rModel < 0.65f ? 1 : 2;
                    if (vi >= _fmmOaks.Length) vi = 0;
                    var pick = _fmmOaks[vi];
                    if (pick == null || pick.Size.y < 0.05f) continue;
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
                    float targetH = Mathf.Lerp(5.0f, 10.0f, Mathf.Pow(rH, 1.1f));
                    float sc = targetH / pick.Size.y;
                    float sx = sc * (0.88f + 0.26f * rW);
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(222f, 255f, rTint)), 0, 255);
                    Color32 tint = new Color32((byte)Mathf.Min(255, br + 8), (byte)Mathf.Min(255, br + 4), (byte)Mathf.Max(0, br - 10), 255);
                    FmTexAddOak(batch, pick, new Vector3(x, CellY(x, z) - 0.18f, z),
                        rYaw * 360f, new Vector3(sx, sc, sx), tint);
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
                        FmTexAddOak(batch, _fmmOakBush, new Vector3(x, CellY(x, z) - 0.10f, z),
                            rYaw * 360f, new Vector3(sc * 0.9f, sc, sc * 0.9f), texTint);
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
                    FmTexAddVariant(batch, pick, new Vector3(x, CellY(x, z) - 0.05f, z), r1 * 1440f,
                        new Vector3(sc, sc, sc), texTint);
                    placed++;
                }
            }

            // GrassPack tufts (Lite wind): LOD1 strict prefix of LOD0.
            if (_fmmGrass != null && _fmmGrass.Length > 0)
            {
                int target = Mathf.Clamp(Mathf.RoundToInt((lod0 ? 105f : 24f) * th.grass), 0, lod0 ? 160 : 36);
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
                    float sc = Mathf.Lerp(0.85f, 1.55f, r3);
                    byte br = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(150f, 235f, r4)), 0, 255);
                    var tint = new Color32(br, (byte)Mathf.Min(255, br + 12), (byte)Mathf.Max(0, br - 14), 255);
                    FmTexAddVariant(batch, gv, new Vector3(x, CellY(x, z) - 0.04f, z), r4 * 1440f,
                        new Vector3(sc, sc * Mathf.Lerp(0.85f, 1.25f, r3), sc), tint, true);
                    placed++;
                }
            }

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
                        FmTexAddVariant(batch, mv, new Vector3(x, CellY(x, z) - 0.18f, z), r1 * 1440f,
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
                        FmTexAddVariant(batch, _fmmBanana, new Vector3(x, CellY(x, z) - 0.10f, z), r2 * 1440f,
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
                        var leaf = r2 < 0.35f ? FmCol(0.13f, 0.30f, 0.09f) : FmCol(0.19f, 0.36f, 0.11f);
                        FmEmitModel(mdl, new Vector3(x, CellY(x, z) - 0.12f, z), r1 * 360f,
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
                        FmEmitModel(mdl, new Vector3(x, CellY(x, z) - 0.12f, z), r1 * 360f,
                            new Vector3(sc, sy, sc), 2, FmWhite(), FmWhite(), v, nrm, col, tris);
                        placed++;
                    }
                }
            }

            // ---- 3a. modular city-builder kit road surfaces (LOD0) ----
            if (lod0)
            {
                var roadSlot = FmTexSlotFor(batch, CityKitFactory.RoadMat());
                FmEmitCityKitRoads(roadSlot, d, gh, n, invX, invZ, x0, z0, spanX, spanZ, texTint);
                if (roadSlot.V.Count == 0) batch.Remove(roadSlot);
            }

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
                    float tx = a.dirX, tz = a.dirZ;
                    float tl = Mathf.Sqrt(tx * tx + tz * tz);
                    if (tl < 1e-4f) { tx = 1f; tz = 0f; } else { tx /= tl; tz /= tl; }
                    // FBX barrier long axis is local +X; rotate it along the
                    // chain tangent and stretch X to fill the 2.4 m station.
                    float yaw = Mathf.Atan2(-tz, tx) * Mathf.Rad2Deg;
                    float xscale = (a.railLen * 1.04f) / rv.Length;
                    // Height follows the small-world prop scale (X stays
                    // station-tied so barrier spans stay gap-free).
                    float vy = 2.10f * FullMapMapStyle.PropScale;
                    Vector3 pos = new Vector3(a.x, surfY - 0.05f, a.z);
                    var mtx = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yaw, 0f), new Vector3(xscale, vy, vy));
                    for (int pi = 0; pi < rv.Variant.Parts.Length; pi++)
                    {
                        var part = rv.Variant.Parts[pi];
                        if (part == null || part.Mesh == null) continue;
                        FmTexAddMesh(batch, part.Mesh, mtx, part.Materials, texTint, false);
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

            FmTexFinish(cell, d, batch, lod);
        }
    }
}
