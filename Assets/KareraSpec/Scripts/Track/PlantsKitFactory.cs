using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Shapespark low-poly plants kit + the grass.zip grass field kit.
    ///  - Models/PlantsKit: 12 kit trees, 5 bushes, 3 grass clumps, 4 flowers,
    ///    1 hedge (Y-up, base-centre pivots, duplicate back faces removed,
    ///    368-646 tris per tree). Two materials only: "bark" (opaque bark.jpg)
    ///    and "atlas" (one 2048 px leaf-card atlas, 3x3 grid of ~683 px cells;
    ///    UVs remapped at export).
    ///  - Models/GrassZip: 14 grass clumps exported from the attached grass.zip
    ///    "grass field.blend" (tall grass, needle clumps, savage grass tufts,
    ///    leafy small plants, 4-152 tris each) sharing one 2048 px atlas.
    /// Performance: every foliage texture in the kit shares ONE alpha-cutout
    /// Karera/Foliage material, so all leaf cards in a cell batch into a single
    /// submesh (and trees add only 1 more submesh for bark). The grass.zip
    /// clumps share a second atlas material.
    /// </summary>
    public static class PlantsKitFactory
    {
        static readonly string[] TreeNames =
        {
            "kit_tree01_1", "kit_tree01_2", "kit_tree01_3", "kit_tree01_4",
            "kit_tree02_1", "kit_tree02_2", "kit_tree02_3", "kit_tree02_4",
            "kit_tree03_1", "kit_tree03_2", "kit_tree03_3", "kit_tree03_4",
        };
        static readonly string[] BushNames =
        {
            "kit_bush_01", "kit_bush_02", "kit_bush_03", "kit_bush_04", "kit_bush_05",
        };
        static readonly string[] GrassNames = { "kit_grass_01", "kit_grass_02", "kit_grass_03" };
        static readonly string[] FlowerNames = { "kit_flower_01", "kit_flower_02", "kit_flower_03", "kit_flower_04" };
        static readonly string[] GrassZipNames =
        {
            "gz_tall_01", "gz_tall_02",
            "gz_needle_01", "gz_needle_02", "gz_needle_03",
            "gz_sav_01", "gz_sav_02", "gz_sav_03", "gz_sav_04", "gz_sav_05", "gz_sav_06",
            "gz_plant_01", "gz_plant_02", "gz_plant_03",
        };

        // Atlas layout written by the Blender export (must match):
        // 2048 px, 3 x 3 cells of ~682.67 px. Each sprite stays inside its own
        // cell (empty gutters between cells), so a whole cell is safe to
        // sample. Cell = col + row * 3, row 0 = bottom row (v = 0..1/3).
        // The far card canopy samples cell 5 (col 2, middle row): the bright
        // leafy shrub tile.
        const int AtlasSize = 2048;
        const int AtlasCols = 3;
        const int FarCanopyCell = 5;

        static readonly List<PineVariant> _trees = new List<PineVariant>();
        static readonly List<int> _treeTris = new List<int>();
        static readonly List<PineVariant> _bushes = new List<PineVariant>();
        static readonly List<int> _bushTris = new List<int>();
        static readonly List<PineVariant> _grass = new List<PineVariant>();
        static readonly List<PineVariant> _flowers = new List<PineVariant>();
        static readonly List<PineVariant> _grassZip = new List<PineVariant>();
        static PineVariant _hedge;
        static bool _loaded;
        static Material _barkMat, _leafMat, _grassZipMat, _grassKitMat;

        public static Material BarkMat()
        {
            if (_barkMat != null) return _barkMat;
            var tex = Resources.Load<Texture2D>("Textures/PlantsKit/bark");
            _barkMat = MatUtil.Create(Color.white, 0f, 0.25f);
            _barkMat.name = "PlantsKitBark";
            if (tex != null) MatUtil.SetMainTex(_barkMat, tex);
            else Debug.LogWarning("PlantsKitFactory: texture Textures/PlantsKit/bark missing");
            if (_barkMat.HasProperty("_Cull")) _barkMat.SetFloat("_Cull", 2f);
            return _barkMat;
        }

        static Material FoliageMat(string texPath, string name, float cutoff, Color tint)
        {
            var tex = Resources.Load<Texture2D>(texPath);
            if (tex == null) Debug.LogWarning($"PlantsKitFactory: texture {texPath} missing");
            var shader = Shader.Find("Karera/Foliage");
            Material m;
            if (shader != null)
            {
                m = new Material(shader) { name = name };
                m.color = tint;
                if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", cutoff);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
                if (m.HasProperty("_FillLight")) m.SetFloat("_FillLight", 0.62f);
            }
            else
            {
                // Only reached if Karera/Foliage is missing from the build
                // (must stay listed in ProjectSettings/GraphicsSettings.asset
                // m_AlwaysIncludedShaders).
                Debug.LogWarning("PlantsKitFactory: Karera/Foliage shader not found in this build; leaf cards fall back to URP Lit alpha clip");
                m = MatUtil.Create(tint, 0f, 0.45f);
                m.name = name;
                m.EnableKeyword("_ALPHATEST_ON");
                if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 1f);
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", cutoff);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
            }
            if (tex != null) MatUtil.SetMainTex(m, tex);
            m.renderQueue = 2450;
            return m;
        }

        // One shared leaf-card atlas material for every kit plant.
        public static Material AtlasLeafMat()
        {
            if (_leafMat != null) return _leafMat;
            // Deeper, cooler green than the raw kit albedo: the Foliage shader
            // lifts texture rgb x(1.08,1.23,1.04) and the kit leaves are bright
            // lime. Scenic Vista pass (see cookbook) pulls the tint toward the
            // terrain greens so foliage groups into the landscape instead of
            // glowing against it.
            _leafMat = FoliageMat("Textures/PlantsKit/PlantsKitAtlas", "PlantsKitLeafAtlas", 0.35f,
                new Color(0.68f, 0.82f, 0.62f, 1f));
            return _leafMat;
        }

        // One shared atlas material for all grass.zip clumps.
        public static Material GrassZipMat()
        {
            if (_grassZipMat != null) return _grassZipMat;
            _grassZipMat = FoliageMat("Textures/GrassZip/GrassZipAtlas", "GrassZipLeafAtlas", 0.36f,
                new Color(0.72f, 0.85f, 0.60f, 1f));
            // Grass cards fade out with distance (Karera/Foliage _GrassFarDist).
            if (_grassZipMat.HasProperty("_GrassFarDist")) _grassZipMat.SetFloat("_GrassFarDist", 220f);
            return _grassZipMat;
        }

        // Kit grass (3 clumps) uses the shared leaf atlas texture but its own
        // material, so the distance fade applies to grass only (not trees/bushes).
        public static Material GrassKitMat()
        {
            if (_grassKitMat != null) return _grassKitMat;
            _grassKitMat = FoliageMat("Textures/PlantsKit/PlantsKitAtlas", "PlantsKitGrassMat", 0.35f,
                new Color(0.68f, 0.82f, 0.62f, 1f));
            if (_grassKitMat.HasProperty("_GrassFarDist")) _grassKitMat.SetFloat("_GrassFarDist", 220f);
            return _grassKitMat;
        }

        // Legacy per-texture lookup (kept for OakFactory compatibility):
        // all kit leaf textures now live in the shared atlas.
        public static Material LeafMat(string texName) => AtlasLeafMat();

        static Material MatFor(string matName, bool zip, bool grass = false)
        {
            if (zip) return GrassZipMat();
            if (grass) return GrassKitMat();
            string n = (matName ?? "").ToLowerInvariant().Trim();
            if (n.Contains("bark") || n.Contains("trunk")) return BarkMat();
            return AtlasLeafMat();
        }

        static int Tris(PineVariant v)
        {
            if (v == null || v.Parts == null) return 0;
            int n = 0;
            for (int p = 0; p < v.Parts.Length; p++)
            {
                var part = v.Parts[p];
                if (part == null || part.Mesh == null) continue;
                int smc = Mathf.Max(1, part.Mesh.subMeshCount);
                for (int si = 0; si < smc; si++)
                {
                    var idx = part.Mesh.GetIndices(si, false);
                    if (idx != null) n += idx.Length / 3;
                }
            }
            return n;
        }

        static PineVariant Load(string folder, string name, bool zip, bool grass = false)
        {
            var prefab = Resources.Load<GameObject>($"Models/{folder}/{name}");
            if (prefab == null)
            {
                Debug.LogWarning($"PlantsKitFactory: Models/{folder}/{name} missing");
                return null;
            }
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in mfs)
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                var mesh = src;
                var b = mesh.bounds;
                var off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                if (off.sqrMagnitude > 0.0025f)
                {
                    mesh = Object.Instantiate(src);
                    var vs = mesh.vertices;
                    for (int i = 0; i < vs.Length; i++) vs[i] += off;
                    mesh.vertices = vs;
                    mesh.RecalculateBounds();
                }
                var rend = mf.GetComponent<Renderer>();
                var sm = rend != null ? rend.sharedMaterials : null;
                int smc = Mathf.Max(1, mesh.subMeshCount);
                var mats = new Material[smc];
                for (int si = 0; si < smc; si++)
                {
                    int mi = sm != null && sm.Length > 0 ? Mathf.Min(si, sm.Length - 1) : 0;
                    string mn = sm != null && sm.Length > 0 && sm[mi] != null ? sm[mi].name : "";
                    mats[si] = MatFor(mn, zip, grass);
                }
                parts.Add(new PinePart { Mesh = mesh, Materials = mats });
                if (first) { union = mesh.bounds; first = false; } else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0) return null;
            return new PineVariant
            {
                Parts = parts.ToArray(),
                Height = Mathf.Max(union.size.y, 0.05f),
                Size = union.size,
            };
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            BarkMat();
            AtlasLeafMat();
            GrassZipMat();
            for (int i = 0; i < TreeNames.Length; i++)
            {
                var v = Load("PlantsKit", TreeNames[i], false);
                if (v == null) continue;
                _trees.Add(v);
                _treeTris.Add(Tris(v));
                Debug.Log($"PlantsKitFactory {TreeNames[i]}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m tris={_treeTris[_treeTris.Count - 1]} mats={v.Parts[0].Materials.Length}");
            }
            for (int i = 0; i < BushNames.Length; i++)
            {
                var v = Load("PlantsKit", BushNames[i], false);
                if (v == null) continue;
                _bushes.Add(v);
                _bushTris.Add(Tris(v));
            }
            for (int i = 0; i < GrassNames.Length; i++)
            {
                var v = Load("PlantsKit", GrassNames[i], false, true);
                if (v != null) _grass.Add(v);
            }
            for (int i = 0; i < FlowerNames.Length; i++)
            {
                var v = Load("PlantsKit", FlowerNames[i], false);
                if (v != null) _flowers.Add(v);
            }
            _hedge = Load("PlantsKit", "kit_hedge_01", false);
            for (int i = 0; i < GrassZipNames.Length; i++)
            {
                var v = Load("GrassZip", GrassZipNames[i], true);
                if (v != null) _grassZip.Add(v);
            }
            BuildFar();
            Debug.Log($"PlantsKitFactory: loaded trees={_trees.Count} bushes={_bushes.Count} grass={_grass.Count} flowers={_flowers.Count} hedge={(_hedge != null ? 1 : 0)} grassZip={_grassZip.Count} farCardTris={_farTris}");
        }

        public static PineVariant[] Trees() { EnsureLoaded(); return _trees.ToArray(); }
        public static int[] TreeTris() { EnsureLoaded(); return _treeTris.ToArray(); }
        public static PineVariant[] Bushes() { EnsureLoaded(); return _bushes.ToArray(); }
        public static int[] BushTris() { EnsureLoaded(); return _bushTris.ToArray(); }
        public static PineVariant[] Grass() { EnsureLoaded(); return _grass.ToArray(); }
        public static PineVariant[] Flowers() { EnsureLoaded(); return _flowers.ToArray(); }
        public static PineVariant[] GrassZip() { EnsureLoaded(); return _grassZip.ToArray(); }
        public static PineVariant Hedge() { EnsureLoaded(); return _hedge; }
        public static PineVariant TreeAt(int idx)
        {
            EnsureLoaded();
            if (_trees.Count == 0) return null;
            return _trees[((idx % _trees.Count) + _trees.Count) % _trees.Count];
        }
        public static PineVariant BushAt(int idx)
        {
            EnsureLoaded();
            if (_bushes.Count == 0) return null;
            return _bushes[((idx % _bushes.Count) + _bushes.Count) % _bushes.Count];
        }
        public static PineVariant FlowerAt(int idx)
        {
            EnsureLoaded();
            if (_flowers.Count == 0) return null;
            return _flowers[((idx % _flowers.Count) + _flowers.Count) % _flowers.Count];
        }

        // Computes a UV inside an atlas cell (3 x 3 layout; 2 px inset keeps
        // bilinear filtering off the neighbouring cell).
        static void TileUv(int cell, float u, float v, out float ou, out float ov)
        {
            int col = cell % AtlasCols, row = cell / AtlasCols;
            float cellUv = 1f / AtlasCols;
            float inset = 2f / AtlasSize;
            ou = (col + Mathf.Clamp01(u)) * cellUv + inset * (u > 0.5f ? -1f : 1f);
            ov = (row + Mathf.Clamp01(v)) * cellUv + inset * (v > 0.5f ? -1f : 1f);
        }

        // ---- grass vegetation pack (Downloads grass vegetation_a.rar / .fbx, Dec 23 2026) ----
        // One 5.0 x 4.5 m, 0.91 m tall field patch of crossed grass cards
        // (248 tris) using the centre grass cell of vegetation_a.png, cut out to
        // Textures/GrassVegetation/grass_veg_tuft.png (alpha built from the
        // smooth background by local contrast; the source PNG has no alpha).
        // Used as the dense near-car grass fill (GrassVegPatch) and as a very
        // low quality 4-tri crossed card on far fields / hills (GrassVegCard).
        static PineVariant _grassVegPatch, _grassVegCard;
        static Material _grassVegMat, _grassVegCoverMat;

        public static Material GrassVegMat()
        {
            if (_grassVegMat != null) return _grassVegMat;
            _grassVegMat = FoliageMat("Textures/GrassVegetation/grass_veg_tuft", "GrassVegMat", 0.36f,
                new Color(0.56f, 0.68f, 0.46f, 1f));
            if (_grassVegMat.HasProperty("_GrassFarDist")) _grassVegMat.SetFloat("_GrassFarDist", 220f);
            return _grassVegMat;
        }

        public static Material GrassVegCoverMat()
        {
            if (_grassVegCoverMat != null) return _grassVegCoverMat;
            _grassVegCoverMat = FoliageMat("Textures/GrassVegetation/grass_veg_tuft", "GrassVegCoverMat", 0.40f,
                new Color(0.56f, 0.70f, 0.46f, 1f));
            if (_grassVegCoverMat.HasProperty("_GrassFarDist")) _grassVegCoverMat.SetFloat("_GrassFarDist", 900f);
            return _grassVegCoverMat;
        }

        public static PineVariant GrassVegPatch()
        {
            EnsureLoaded();
            if (_grassVegPatch != null) return _grassVegPatch;
            var prefab = Resources.Load<GameObject>("Models/GrassVegetation/grass_vegetation_a");
            if (prefab == null)
            {
                Debug.LogWarning("PlantsKitFactory: Models/GrassVegetation/grass_vegetation_a missing");
                return null;
            }
            var v = PackVariantUtil.FromPrefab(prefab, new[] { GrassVegMat() });
            if (v == null) return null;
            _grassVegPatch = v;
            Debug.Log($"PlantsKitFactory grassVeg patch: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m tris={Tris(v)}");
            return _grassVegPatch;
        }

        // 6-tri star card for hills / fields (cheap): three quads at 0/60/120
        // degrees, 1 x 1 m, whole cutout texture. Three planes keep every
        // viewing angle filled (the old 2-plane 4-tri card thinned to a flat
        // line when seen edge-on, which read as blur on distant hills).
        public static PineVariant GrassVegCard()
        {
            EnsureLoaded();
            if (_grassVegCard != null) return _grassVegCard;
            var lv = new List<Vector3>();
            var luv = new List<Vector2>();
            var ln = new List<Vector3>();
            var lt = new List<int>();
            for (int i = 0; i < 3; i++)
            {
                float rad = i * 60f * Mathf.Deg2Rad;
                Vector3 right = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) * 0.5f;
                int b = lv.Count;
                lv.Add(-right); luv.Add(new Vector2(0f, 0f)); ln.Add(Vector3.up);
                lv.Add(right); luv.Add(new Vector2(1f, 0f)); ln.Add(Vector3.up);
                lv.Add(right + Vector3.up); luv.Add(new Vector2(1f, 1f)); ln.Add(Vector3.up);
                lv.Add(-right + Vector3.up); luv.Add(new Vector2(0f, 1f)); ln.Add(Vector3.up);
                lt.Add(b); lt.Add(b + 1); lt.Add(b + 2);
                lt.Add(b); lt.Add(b + 2); lt.Add(b + 3);
            }
            var mesh = new Mesh { name = "GrassVegCard" };
            mesh.SetVertices(lv); mesh.SetUVs(0, luv); mesh.SetNormals(ln); mesh.SetTriangles(lt, 0);
            mesh.RecalculateBounds();
            _grassVegCard = new PineVariant
            {
                Parts = new[] { new PinePart { Mesh = mesh, Materials = new[] { GrassVegCoverMat() } } },
                Height = 1f,
                Size = Vector3.one,
            };
            return _grassVegCard;
        }

        public static int GrassVegCardTris() { return 6; }

        // ---- cheap far-detail card (overflow + far LOD) ----
        // 10 tris: 3 crossed alpha-cutout canopy quads + 2 bark trunk quads,
        // both using the shared kit atlas / bark materials. Canopy quads sample
        // cell 5 (col 2, middle row: the bright leafy shrub tile) of the leaf
        // atlas. The old 4 x 4 tile-8 UV landed on grass blade tips + a gap +
        // half a shrub, so cards showed grass sprigs floating over the crown.
        static PineVariant _far;
        static int _farTris;

        public static PineVariant Far() { EnsureLoaded(); return _far; }
        public static int FarTris() { EnsureLoaded(); return _farTris; }

        static void AddQuad(List<Vector3> v, List<Vector2> uv, List<Vector3> n, List<int> t,
            float y0, float y1, float w, Quaternion rot, int tile)
        {
            int b = v.Count;
            Vector3 nrm = rot * Vector3.forward;
            v.Add(rot * new Vector3(-w * 0.5f, y0, 0f));
            v.Add(rot * new Vector3(w * 0.5f, y0, 0f));
            v.Add(rot * new Vector3(w * 0.5f, y1, 0f));
            v.Add(rot * new Vector3(-w * 0.5f, y1, 0f));
            float u0, v0, u1, v1, u2, v2, u3, v3;
            if (tile >= 0)
            {
                TileUv(tile, 0f, 0f, out u0, out v0);
                TileUv(tile, 1f, 0f, out u1, out v1);
                TileUv(tile, 1f, 1f, out u2, out v2);
                TileUv(tile, 0f, 1f, out u3, out v3);
            }
            else { u0 = 0f; v0 = 0f; u1 = 1f; v1 = 0f; u2 = 1f; v2 = 1f; u3 = 0f; v3 = 1f; }
            uv.Add(new Vector2(u0, v0)); uv.Add(new Vector2(u1, v1));
            uv.Add(new Vector2(u2, v2)); uv.Add(new Vector2(u3, v3));
            for (int i = 0; i < 4; i++) n.Add(nrm);
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
            t.Add(b); t.Add(b + 2); t.Add(b + 3);
        }

        static void BuildFar()
        {
            var lv = new List<Vector3>(); var luv = new List<Vector2>(); var ln = new List<Vector3>(); var lt = new List<int>();
            var bv = new List<Vector3>(); var buv = new List<Vector2>(); var bn = new List<Vector3>(); var bt = new List<int>();
            AddQuad(bv, buv, bn, bt, 0f, 0.55f, 0.05f, Quaternion.identity, -1);
            AddQuad(bv, buv, bn, bt, 0f, 0.55f, 0.05f, Quaternion.Euler(0f, 90f, 0f), -1);
            for (int i = 0; i < 3; i++)
                AddQuad(lv, luv, ln, lt, 0.20f, 1f, 0.95f, Quaternion.Euler(0f, i * 60f, 0f), FarCanopyCell);
            // Keep both meshes readable: FmTexAddOak (FmOakFlat) reads the
            // vertex/UV/index arrays once and caches them per variant.
            var leafMesh = new Mesh { name = "PlantsKitFarLeaves" };
            leafMesh.SetVertices(lv); leafMesh.SetUVs(0, luv); leafMesh.SetNormals(ln); leafMesh.SetTriangles(lt, 0);
            leafMesh.RecalculateBounds();
            var barkMesh = new Mesh { name = "PlantsKitFarBark" };
            barkMesh.SetVertices(bv); barkMesh.SetUVs(0, buv); barkMesh.SetNormals(bn); barkMesh.SetTriangles(bt, 0);
            barkMesh.RecalculateBounds();
            _far = new PineVariant
            {
                Parts = new[]
                {
                    new PinePart { Mesh = leafMesh, Materials = new[] { AtlasLeafMat() } },
                    new PinePart { Mesh = barkMesh, Materials = new[] { BarkMat() } },
                },
                Height = 1f,
                Size = Vector3.one,
            };
            _farTris = lt.Count / 3 + bt.Count / 3;
        }
    }
}
