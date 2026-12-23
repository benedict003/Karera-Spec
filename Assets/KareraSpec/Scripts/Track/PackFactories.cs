using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KareraSpec
{
    // Variants from the user-supplied FBX packs, pre-normalized in Blender
    // (world verts baked, pivot at base centre, metre scale) and imported as
    // single-mesh FBXs under Resources/Models/{HousesPack,Buildings} and
    // banana_plant.fbx. Each variant is the imported shared mesh + a shared
    // material we assign (atlas / alpha-cutout / flat tint).
    static class PackVariantUtil
    {
        // Builds a variant from every MeshFilter in the prefab. Each mesh is
        // cloned and vertex-translated so its pivot sits at the base centre
        // (min-Y = 0, XZ centred) — harmless for already-normalized exports,
        // and fixes pivots on directly-imported FBXs (e.g. mango pack).
        public static PineVariant FromPrefab(GameObject prefab, Material[] mats)
        {
            if (prefab == null) return null;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            foreach (var mf in mfs)
            {
                if (mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                var srcMesh = mf.sharedMesh;
                var b = srcMesh.bounds;
                var off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                // Use the shared mesh directly when the pivot is already at the
                // base centre (all Blender-normalized exports); only clone and
                // translate when the pivot is actually offset. (Cloning every
                // mesh regressed rendering in the player build.)
                var mesh = srcMesh;
                if (off.sqrMagnitude > 0.0025f)
                {
                    mesh = UnityEngine.Object.Instantiate(srcMesh);
                    var vs = mesh.vertices;
                    for (int i = 0; i < vs.Length; i++) vs[i] += off;
                    mesh.vertices = vs;
                    mesh.RecalculateBounds();
                }
                var useMats = mats ?? mf.GetComponent<Renderer>().sharedMaterials;
                parts.Add(new PinePart { Mesh = mesh, Materials = useMats });
                if (first) { union = mesh.bounds; first = false; }
                else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0) return null;
            return new PineVariant
            {
                Height = Mathf.Max(union.size.y, 0.1f),
                Size = union.size,
                Parts = parts.ToArray(),
            };
        }
    }

    /// <summary>LowPoly House 20 Pack: 20 houses, single atlas material.</summary>
    public static class HousePackFactory
    {
        static PineVariant[] _variants;
        static Material _mat;

        // Shared house-atlas material (also used by the FullMap per-cell
        // textured batch mesh; same instance so the submesh material matches).
        public static Material AtlasMat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/house_colormap_1024");
            _mat = MatUtil.Create(Color.white, 0f, 0.35f);
            _mat.name = "HousePackAtlas";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            _mat.enableInstancing = true;
            return _mat;
        }

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var mat = AtlasMat();
            var mats = new[] { mat };
            var list = new List<PineVariant>();
            for (int n = 1; n <= 20; n++)
            {
                var prefab = Resources.Load<GameObject>($"Models/HousesPack/house_{n}");
                var v = PackVariantUtil.FromPrefab(prefab, mats);
                if (v == null) { Debug.LogWarning($"HousePackFactory: house_{n} missing/invalid"); continue; }
                list.Add(v);
                Debug.Log($"HousePack house_{n}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m (W x H x D)");
            }
            _variants = list.ToArray();
            Debug.Log($"HousePackFactory: loaded {_variants.Length} house variants");
            return _variants;
        }
    }

    /// <summary>Banana Plant 01 LOD0 (single-mesh export), alpha-cutout leaves.</summary>
    public static class BananaFactory
    {
        static PineVariant _variant;
        static bool _tried;
        static Material _mat;

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/Banana_Plants_BaseColor");
            _mat = MatUtil.Create(Color.white, 0f, 0.5f);
            _mat.name = "BananaPlantMat";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            _mat.EnableKeyword("_ALPHATEST_ON");
            if (_mat.HasProperty("_Cutoff")) _mat.SetFloat("_Cutoff", 0.35f);
            _mat.renderQueue = 2450;
            if (_mat.HasProperty("_Cull")) _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off); // leaf cards are double-sided
            _mat.enableInstancing = true;
            return _mat;
        }

        public static PineVariant GetVariant()
        {
            if (_tried) return _variant;
            _tried = true;
            var prefab = Resources.Load<GameObject>("Models/Props/banana_plant");
            if (prefab == null)
            {
                Debug.LogWarning("BananaFactory: banana_plant prefab missing");
                return null;
            }
            var mat = Mat();
            _variant = PackVariantUtil.FromPrefab(prefab, new[] { mat });
            if (_variant != null)
                Debug.Log($"BananaFactory: native {_variant.Size.x:F2} x {_variant.Size.y:F2} x {_variant.Size.z:F2} m");
            return _variant;
        }
    }

    /// <summary>Grass Pack (user-supplied FBX + blade texture): 8 blade-tuft
    /// variants, Blender-normalized to base-centre pivots. Geometry is real
    /// blade cards, so no alpha cutout — material samples the blade texture,
    /// double-sided.</summary>
    public static class GrassPackFactory
    {
        static PineVariant[] _variants;
        static Material _mat;

        // Far fade distances (m) for the two grass layers. Near detailed grass
        // (roadside + crowded fields) fades out by 220 m. The fixed low-poly
        // cover layer stays visible to 640 m so far hills read as grass.
        public const float FarFadeNearM = 220f;
        public const float FarFadeCoverM = 640f;
        static Material _coverMat;

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/grass_blade");
            _mat = MatUtil.CreateLite(Color.white);
            _mat.color = new Color(1.12f, 1.25f, 1.04f); // lift the dark blade texture (scenery pass: tamed lime cast)
            _mat.name = "GrassPackMat";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            if (_mat.HasProperty("_Cull")) _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            if (_mat.HasProperty("_WindStrength")) _mat.SetFloat("_WindStrength", 0.055f); // Phase 8 sway
            // Far grass pixel reduction (Karera/Lite): tips fold down from
            // 121 m and pixels are dropped beyond 220 m from the camera.
            if (_mat.HasProperty("_GrassFarDist")) _mat.SetFloat("_GrassFarDist", FarFadeNearM);
            _mat.enableInstancing = true;
            return _mat;
        }

        // Cover layer material: same grass_blade look as Mat(), but the far
        // fade is 640 m (tips fold and dither out 371..640 m). Used by the
        // fixed low-poly cover clumps in every cell, so far fields and hills
        // stay grassy after the near grass has faded at 220 m.
        public static Material CoverMat()
        {
            if (_coverMat != null) return _coverMat;
            var tex = Resources.Load<Texture2D>("Textures/grass_blade");
            _coverMat = MatUtil.CreateLite(Color.white);
            _coverMat.color = new Color(1.12f, 1.25f, 1.04f);
            _coverMat.name = "GrassCoverMat";
            if (tex != null) MatUtil.SetMainTex(_coverMat, tex);
            if (_coverMat.HasProperty("_Cull")) _coverMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            if (_coverMat.HasProperty("_WindStrength")) _coverMat.SetFloat("_WindStrength", 0.055f);
            if (_coverMat.HasProperty("_GrassFarDist")) _coverMat.SetFloat("_GrassFarDist", FarFadeCoverM);
            _coverMat.enableInstancing = true;
            return _coverMat;
        }

        static PineVariant[] _kitGrass;

        public static PineVariant[] GetVariants()
        {
            // Shapespark low-poly plants kit grass clumps (3) + grass.zip
            // grass field clumps (14: tall grass, needle clumps, savage grass
            // tufts, leafy small plants), all atlas alpha-cutout cards.
            if (_kitGrass != null) return _kitGrass;
            var kit = PlantsKitFactory.Grass();
            var zip = PlantsKitFactory.GrassZip();
            var list = new List<PineVariant>(kit.Length + zip.Length);
            list.AddRange(kit);
            list.AddRange(zip);
            _kitGrass = list.ToArray();
            Debug.Log($"GrassPackFactory: {_kitGrass.Length} grass variants (kit {kit.Length} + grass.zip {zip.Length})");
            return _kitGrass;
        }
    }

    /// <summary>Bermuda turf (Downloads bermuda+grass.obj + bermuda+grass
    /// textures.zip): 12 short clump variants cut by Tools/import_bermuda.py
    /// (38..52 tris each, 0.4-0.6 m source footprint, 0.17-0.29 m tall) used as
    /// ground-covering short grass in the roadside fields, plus the textured
    /// turf ground material for the continuous roadside corridor mat (albedo
    /// grass_turf.jpg from Tools/make_grass_turf_texture.js, 6 m tile, mean
    /// linear ~ (0.205, 0.313, 0.104), vertex colours carry the actual target
    /// colour divided by that mean). The old bermuda_ground.jpg turned out
    /// to be a brown gravel photo (tinted green it read as muddy squares) and
    /// is no longer referenced; the bump map is not wired: URP strips the
    /// _NORMALMAP keyword variant of runtime-created Lit materials.</summary>
    public static class BermudaFactory
    {
        // Multi-layer ground material (Karera/Ground, Dec 23 2026): world-tiled
        // grass / forest floor / mud textures with anti-tiling in the shader.
        // Means are linear averages of the shipped 1024 sq JPGs (PowerShell
        // sRGB->linear pass) used by the shader to normalise each layer so the
        // vertex colour (target linear tone) controls the final colour.
        //   ground_grass.jpg  <- grass_turf.jpg + procedural fine blade grain
        //   ground_forest.jpg <- Downloads forest groundtextures.zip albedo
        //   ground_mud.jpg    <- Downloads muddy ground textures.zip basecolor
        public static readonly Color GrassMeanLinear = new Color(0.2260f, 0.3456f, 0.1141f);
        public static readonly Color ForestMeanLinear = new Color(0.1005f, 0.0799f, 0.0185f);
        public static readonly Color MudMeanLinear = new Color(0.1698f, 0.1026f, 0.0325f);
        public const float GroundTileM = 7.5f;
        public const float ForestTileM = 13.0f;
        public const float MudTileM = 10.0f;
        static bool _groundMatLogged;
        static readonly string[] Names =
        {
            "bermuda_01", "bermuda_02", "bermuda_03", "bermuda_04",
            "bermuda_05", "bermuda_06", "bermuda_07", "bermuda_08",
            "bermuda_09", "bermuda_10", "bermuda_11", "bermuda_12",
        };
        static PineVariant[] _variants;
        static Material _groundMat;

        public static Material GroundMat()
        {
            if (_groundMat != null) return _groundMat;
            var grass = Resources.Load<Texture2D>("Textures/Ground/ground_grass");
            var forest = Resources.Load<Texture2D>("Textures/Ground/ground_forest");
            var mud = Resources.Load<Texture2D>("Textures/Ground/ground_mud");
            var sh = Shader.Find("Karera/Ground");
            if (sh == null)
            {
                // Fallback: old single-texture Lite path if the shader is stripped.
                var tex = Resources.Load<Texture2D>("Textures/Bermuda/grass_turf");
                _groundMat = MatUtil.CreateLite(Color.white);
                _groundMat.name = "BermudaGroundMat";
                if (tex != null) MatUtil.SetMainTex(_groundMat, tex);
                _groundMat.enableInstancing = true;
                Debug.LogWarning("BermudaFactory: Karera/Ground shader missing - using old grass_turf Lite fallback");
                return _groundMat;
            }
            _groundMat = new Material(sh) { name = "GroundMat" };
            if (grass != null) _groundMat.SetTexture("_GrassTex", grass);
            if (forest != null) _groundMat.SetTexture("_ForestTex", forest);
            if (mud != null) _groundMat.SetTexture("_MudTex", mud);
            _groundMat.SetVector("_GrassMean", GrassMeanLinear);
            _groundMat.SetVector("_ForestMean", ForestMeanLinear);
            _groundMat.SetVector("_MudMean", MudMeanLinear);
            _groundMat.SetFloat("_GrassTile", GroundTileM);
            _groundMat.SetFloat("_ForestTile", ForestTileM);
            _groundMat.SetFloat("_MudTile", MudTileM);
            if (_groundMat.HasProperty("_FillLight")) _groundMat.SetFloat("_FillLight", 0.05f);
            _groundMat.enableInstancing = false;
            if (!_groundMatLogged)
            {
                _groundMatLogged = true;
                Debug.Log($"BermudaFactory: Karera/Ground material grass={grass != null} forest={forest != null} mud={mud != null} tiles={GroundTileM}/{ForestTileM}/{MudTileM} m");
            }
            return _groundMat;
        }

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var list = new List<PineVariant>();
            var mat = GrassPackFactory.Mat();
            for (int i = 0; i < Names.Length; i++)
            {
                var prefab = Resources.Load<GameObject>($"Models/Bermuda/{Names[i]}");
                if (prefab == null)
                {
                    Debug.LogWarning($"BermudaFactory: Models/Bermuda/{Names[i]} missing");
                    continue;
                }
                var parts = new List<PinePart>();
                var union = new Bounds();
                bool first = true;
                foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    var src = mf.sharedMesh;
                    if (src == null || src.vertexCount == 0) continue;
                    var mesh = src;
                    var b = mesh.bounds;
                    var off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                    if (off.sqrMagnitude > 0.0025f)
                    {
                        mesh = UnityEngine.Object.Instantiate(src);
                        var vs = mesh.vertices;
                        for (int k = 0; k < vs.Length; k++) vs[k] += off;
                        mesh.vertices = vs;
                        mesh.RecalculateBounds();
                        b = mesh.bounds;
                    }
                    parts.Add(new PinePart { Mesh = mesh, Materials = new[] { mat } });
                    if (first) { union = b; first = false; } else union.Encapsulate(b);
                }
                if (parts.Count == 0) continue;
                list.Add(new PineVariant
                {
                    Parts = parts.ToArray(),
                    Height = Mathf.Max(union.size.y, 0.05f),
                    Size = union.size,
                });
            }
            _variants = list.ToArray();
            int tris = 0;
            if (_variants.Length > 0 && _variants[0].Parts.Length > 0 && _variants[0].Parts[0].Mesh != null)
                tris = _variants[0].Parts[0].Mesh.triangles.Length / 3;
            Debug.Log($"BermudaFactory: {_variants.Length} short grass variants (first {tris} tris)");
            return _variants;
        }
    }

    /// <summary>fbx_files town buildings: single-mesh blocks, no textures — flat muted tints.</summary>
    public static class BuildingFactory
    {
        static readonly int[] SelectedIds = { 33, 47, 18, 25, 43, 32, 15, 49, 12, 37, 13, 10, 3, 30 };
        static PineVariant[] _variants;
        static readonly Color[] Tints =
        {
            new Color(0.82f, 0.78f, 0.70f), new Color(0.75f, 0.72f, 0.68f),
            new Color(0.80f, 0.70f, 0.62f), new Color(0.68f, 0.72f, 0.75f),
            new Color(0.85f, 0.82f, 0.75f), new Color(0.72f, 0.66f, 0.60f),
        };

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var list = new List<PineVariant>();
            for (int i = 0; i < SelectedIds.Length; i++)
            {
                int id = SelectedIds[i];
                var prefab = Resources.Load<GameObject>($"Models/Buildings/b{id}");
                var mats = new[] { MatUtil.CreateLite(Tints[i % Tints.Length]) };
                var v = PackVariantUtil.FromPrefab(prefab, mats);
                if (v == null) { Debug.LogWarning($"BuildingFactory: b{id} missing/invalid"); continue; }
                list.Add(v);
                Debug.Log($"BuildingPack b{id}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
            }
            _variants = list.ToArray();
            Debug.Log($"BuildingFactory: loaded {_variants.Length} building variants");
            return _variants;
        }
    }

    /// <summary>
    /// Gas station (user-supplied FBX, 210 sub-meshes merged in Blender into one
    /// vertex-coloured mesh with base-centre pivot). Karera/Lite multiplies
    /// vertex colours, so one shared white material colours the whole station.
    /// </summary>
    public static class GasStationFactory
    {
        static PineVariant _variant;
        static bool _tried;

        public static PineVariant GetVariant()
        {
            if (_tried) return _variant;
            _tried = true;
            var prefab = Resources.Load<GameObject>("Models/Buildings/gas_station");
            if (prefab == null)
            {
                Debug.LogWarning("GasStationFactory: gas_station prefab missing");
                return null;
            }
            var mat = MatUtil.CreateLite(Color.white);
            mat.name = "GasStationMat";
            _variant = PackVariantUtil.FromPrefab(prefab, new[] { mat });
            if (_variant != null)
                Debug.Log($"GasStationFactory: native {_variant.Size.x:F2} x {_variant.Size.y:F2} x {_variant.Size.z:F2} m");
            return _variant;
        }
    }

    /// <summary>
    /// Forest nature pack trees (normalized exports in Models/TreesPack).
    /// Material: pack gradient texture (trunk->foliage ramp by UV).
    /// </summary>
    public static class TreePackFactory
    {
        static readonly Dictionary<string, PineVariant> _byName = new Dictionary<string, PineVariant>();
        static Material _gradMat;

        static Material GradMat()
        {
            if (_gradMat != null) return _gradMat;
            var tex = Resources.Load<Texture2D>("Textures/texture_gradient");
            _gradMat = MatUtil.Create(Color.white, 0f, 0.5f);
            _gradMat.name = "TreePackGradient";
            if (tex != null) MatUtil.SetMainTex(_gradMat, tex);
            _gradMat.enableInstancing = true;
            return _gradMat;
        }

        public static Material GradientMat() => GradMat();
        public static Material MangoLeavesMaterial() => MangoLeavesMat();
        public static Material MangoBarkMaterial() => MangoBarkMat();

        static Material _flowerWhiteMat;

        public static Material FlowerWhiteMat()
        {
            if (_flowerWhiteMat == null)
            {
                _flowerWhiteMat = new Material(GradMat()) { name = "FlowerWhiteMat" };
                var tint = new Color(0.55f, 0.68f, 0.50f);
                if (_flowerWhiteMat.HasProperty("_BaseColor")) _flowerWhiteMat.SetColor("_BaseColor", tint);
                if (_flowerWhiteMat.HasProperty("_Color")) _flowerWhiteMat.SetColor("_Color", tint);
                _flowerWhiteMat.color = tint;
            }
            return _flowerWhiteMat;
        }

        // All trees/bushes/flowers now come from the Shapespark low-poly
        // plants kit (PlantsKitFactory); the old TreesPack names map to kit
        // variants so every caller keeps working.
        public static PineVariant Get(string name)
        {
            if (_byName.TryGetValue(name, out var v)) return v;
            switch (name)
            {
                case "Bush_average": v = PlantsKitFactory.BushAt(0); break;
                case "Flower_bush_red": v = PlantsKitFactory.FlowerAt(1); break;
                case "Flower_bush_white": v = PlantsKitFactory.FlowerAt(3); break;
                case "Tree_average_lush": v = PlantsKitFactory.TreeAt(0); break;
                case "Tree_average_regular": v = PlantsKitFactory.TreeAt(1); break;
                case "Tree_average_bare": v = PlantsKitFactory.TreeAt(2); break;
                case "Tree_small_regular": v = PlantsKitFactory.TreeAt(3); break;
                case "Tree_small_bare": v = PlantsKitFactory.TreeAt(5); break;
                case "Tree_Spruce_small_01": v = PlantsKitFactory.TreeAt(6); break;
                case "Tree_Spruce_small_02": v = PlantsKitFactory.TreeAt(7); break;
                case "Tree_Spruce_tiny_01": v = PlantsKitFactory.TreeAt(9); break;
                default: v = PlantsKitFactory.TreeAt(0); break;
            }
            if (v == null) Debug.LogWarning($"TreePackFactory: {name} missing");
            _byName[name] = v;
            return v;
        }

        static Material _mangoLeavesMat, _mangoBarkMat, _vcLiteMat;

        static Material MangoLeavesMat()
        {
            if (_mangoLeavesMat != null) return _mangoLeavesMat;
            var tex = Resources.Load<Texture2D>("Textures/mango_leaves");
            _mangoLeavesMat = MatUtil.Create(Color.white, 0f, 0.5f);
            _mangoLeavesMat.name = "MangoLeavesMat";
            if (tex != null) MatUtil.SetMainTex(_mangoLeavesMat, tex);
            _mangoLeavesMat.EnableKeyword("_ALPHATEST_ON");
            if (_mangoLeavesMat.HasProperty("_Cutoff")) _mangoLeavesMat.SetFloat("_Cutoff", 0.4f);
            _mangoLeavesMat.renderQueue = 2450;
            if (_mangoLeavesMat.HasProperty("_Cull")) _mangoLeavesMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mangoLeavesMat.enableInstancing = true;
            return _mangoLeavesMat;
        }

        static Material MangoBarkMat()
        {
            if (_mangoBarkMat != null) return _mangoBarkMat;
            var tex = Resources.Load<Texture2D>("Textures/mango_bark");
            _mangoBarkMat = MatUtil.Create(Color.white, 0f, 0.5f);
            _mangoBarkMat.name = "MangoBarkMat";
            if (tex != null) MatUtil.SetMainTex(_mangoBarkMat, tex);
            _mangoBarkMat.enableInstancing = true;
            return _mangoBarkMat;
        }

        // Vertex-colour repair for the palm/acacia exports: their baked vertex
        // colours come in cyan-teal (palm fronds) and washed-pale (acacia
        // canopy, pale trunks). Clone each part mesh (never mutate the prefab
        // asset) and remap: cyan-dominant -> saturated green at the same
        // luminance; pale low-saturation -> deepened warm olive/brown.
        static void RecolourVariant(PineVariant v)
        {
            if (v == null) return;
            foreach (var part in v.Parts)
            {
                if (part.Mesh == null) continue;
                var cols = part.Mesh.colors;
                if (cols == null || cols.Length != part.Mesh.vertexCount) continue;
                var clone = UnityEngine.Object.Instantiate(part.Mesh);
                var cc = clone.colors;
                var verts = clone.vertices;
                float minY = float.MaxValue, maxY = float.MinValue;
                foreach (var p in verts) { minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
                float hRange = Mathf.Max(maxY - minY, 0.001f);
                for (int i = 0; i < cc.Length; i++)
                {
                    var c = cc[i];
                    float lum = c.grayscale;
                    float mx = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                    float mn = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
                    float sat = mx > 0.001f ? (mx - mn) / mx : 0f;
                    float hFrac = (verts[i].y - minY) / hRange;
                    // Trunk/wood verts -> dark brown (leaves keep their colour):
                    // low verts, or brownish verts (r>=g>=b, not bright) anywhere
                    // (branch sticks inside the canopy included).
                    bool isTrunk = hFrac < 0.35f || (c.r >= c.g && c.g >= c.b && lum < 0.55f && sat > 0.12f);
                    if (isTrunk)
                    {
                        float k = 0.55f + 0.7f * Mathf.Clamp01(lum);
                        c = new Color(0.20f * k, 0.13f * k, 0.08f * k, c.a);
                    }
                    else if (c.b > c.g * 0.85f && c.b > c.r * 1.1f && c.g > 0.25f)
                    {
                        // Deep foliage green in the same albedo range as the
                        // needle/mango textures render correctly (ACES exposure
                        // +0.9 makes brighter values wash to pastel/cyan).
                        float k = 0.7f + 0.45f * Mathf.Clamp01(lum);
                        c = new Color(0.09f * k, 0.32f * k, 0.08f * k, c.a);
                    }
                    else if (lum > 0.4f && sat < 0.45f)
                    {
                        // Pale verts (near-white canopy/trunk): deepen hard into
                        // the needle-texture albedo range so sun+ACES keeps them
                        // saturated green/brown instead of washed grey. Threshold
                        // lowered to 0.4 so mid-pale trunks darken to rich brown too.
                        c = new Color(c.r * 0.18f, c.g * 0.34f, c.b * 0.16f, c.a);
                    }
                    cc[i] = c;
                }
                clone.colors = cc;
                part.Mesh = clone;
            }
        }

        static Material VcLiteMat()
        {
            if (_vcLiteMat == null) _vcLiteMat = MatUtil.CreateLite(Color.white);
            return _vcLiteMat;
        }

        // Real mango pack variants (01/02/03). Materials are assigned BY NAME
        // (leaves/trunk) because FBX exporters reorder slots — assigning by
        // index put the bark texture on the canopy (grey rocky trees).
        // Mango / acacia / palm now map to kit trees (all trees use the
        // Shapespark low-poly plants kit style).
        public static PineVariant GetMango(int n)
        {
            string key = $"mango{n}";
            if (_byName.TryGetValue(key, out var v)) return v;
            v = PlantsKitFactory.TreeAt(4 + n * 3);
            _byName[key] = v;
            return v;
        }

        public static PineVariant GetAcacia()
        {
            if (_byName.TryGetValue("acacia", out var v)) return v;
            v = PlantsKitFactory.TreeAt(11);
            _byName["acacia"] = v;
            return v;
        }

        public static PineVariant GetPalm()
        {
            if (_byName.TryGetValue("palm", out var v)) return v;
            v = PlantsKitFactory.TreeAt(8);
            _byName["palm"] = v;
            return v;
        }
    }

    /// <summary>Corn field visuals (Dec 2026 field look):
    /// - GroundMat  : tileable top-down corn row canopy (Tools/make_corn_ground_texture.js,
    ///                Textures/Corn/corn_field_ground) as an opaque Karera/Lite
    ///                ground overlay draped over every corn field polygon.
    /// - SpriteMat  : cutout billboard sprite of the full-res Downloads stalk
    ///                (Tools/render_corn_sprite.py, Textures/Corn/corn_plant_sprite),
    ///                drawn double-sided with Karera/Foliage for the crossed-card
    ///                rows in the fields (no shadow pass, like oaks/grass).
    /// - Mat/GetVariant: the original 260-tri 3D stalk (Tools/import_corn.py) for
    ///                the map editor palette item Corn/corn_plant.</summary>
    public static class CornFactory
    {
        static PineVariant _variant;
        static bool _tried;
        static Material _mat;
        static Material _groundMat;
        static Material _spriteMat;

        /// <summary>Opaque ground overlay material: corn row canopy texture tiled in field UV.</summary>
        public static Material GroundMat()
        {
            if (_groundMat != null) return _groundMat;
            var tex = Resources.Load<Texture2D>("Textures/Corn/corn_field_ground");
            if (tex == null) Debug.LogWarning("CornFactory: Textures/Corn/corn_field_ground missing");
            _groundMat = MatUtil.CreateLite(Color.white);
            _groundMat.name = "CornGroundMat";
            if (tex != null) MatUtil.SetMainTex(_groundMat, tex);
            _groundMat.enableInstancing = true;
            return _groundMat;
        }

        /// <summary>Cutout billboard material for the crossed-card corn plants.</summary>
        public static Material SpriteMat()
        {
            if (_spriteMat != null) return _spriteMat;
            var tex = Resources.Load<Texture2D>("Textures/Corn/corn_plant_sprite");
            if (tex == null) Debug.LogWarning("CornFactory: Textures/Corn/corn_plant_sprite missing");
            var shader = Shader.Find("Karera/Foliage");
            if (shader != null)
            {
                _spriteMat = new Material(shader) { name = "CornSpriteMat" };
                _spriteMat.color = Color.white;
                if (_spriteMat.HasProperty("_Color")) _spriteMat.SetColor("_Color", Color.white);
                if (_spriteMat.HasProperty("_Cutoff")) _spriteMat.SetFloat("_Cutoff", 0.30f);
                if (_spriteMat.HasProperty("_Cull")) _spriteMat.SetFloat("_Cull", 0f);
                if (_spriteMat.HasProperty("_FillLight")) _spriteMat.SetFloat("_FillLight", 0.55f);
            }
            else
            {
                _spriteMat = MatUtil.Create(Color.white, 0f, 0.45f);
                _spriteMat.name = "CornSpriteMat";
                if (_spriteMat.HasProperty("_Cull")) _spriteMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            }
            if (tex != null) MatUtil.SetMainTex(_spriteMat, tex);
            _spriteMat.renderQueue = 2450;
            _spriteMat.enableInstancing = true;
            return _spriteMat;
        }

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/Corn/corn_plant_diffuse");
            if (tex == null) Debug.LogWarning("CornFactory: Textures/Corn/corn_plant_diffuse missing");
            var shader = Shader.Find("Karera/Foliage");
            // The maze atlas is a dull olive-grey; this tint pulls it to a
            // fresh corn-field green under the Foliage sun/ambient shade.
            Color tint = new Color(0.74f, 0.90f, 0.46f, 1f);
            if (shader != null)
            {
                _mat = new Material(shader) { name = "CornPlantMat" };
                _mat.color = tint;
                if (_mat.HasProperty("_Color")) _mat.SetColor("_Color", tint);
                if (_mat.HasProperty("_Cutoff")) _mat.SetFloat("_Cutoff", 0.35f);
                if (_mat.HasProperty("_Cull")) _mat.SetFloat("_Cull", 0f);
                if (_mat.HasProperty("_FillLight")) _mat.SetFloat("_FillLight", 0.55f);
            }
            else
            {
                _mat = MatUtil.Create(tint, 0f, 0.45f);
                _mat.name = "CornPlantMat";
                if (_mat.HasProperty("_Cull")) _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            }
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            _mat.renderQueue = 2450;
            _mat.enableInstancing = true;
            return _mat;
        }

        public static PineVariant GetVariant()
        {
            if (_tried) return _variant;
            _tried = true;
            var prefab = Resources.Load<GameObject>("Models/Corn/corn_plant");
            if (prefab == null)
            {
                Debug.LogWarning("CornFactory: Models/Corn/corn_plant prefab missing");
                return null;
            }
            _variant = PackVariantUtil.FromPrefab(prefab, new[] { Mat() });
            if (_variant != null)
            {
                var pm = _variant.Parts != null && _variant.Parts.Length > 0 && _variant.Parts[0].Mesh != null ? _variant.Parts[0].Mesh : null;
                int tris = pm != null ? pm.triangles.Length / 3 : 0;
                Debug.Log($"CornFactory: corn plant {_variant.Size.x:F2} x {_variant.Size.y:F2} x {_variant.Size.z:F2} m, {tris} tris");
            }
            return _variant;
        }
    }
}
