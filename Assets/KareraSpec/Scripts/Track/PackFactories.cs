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

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/grass_blade");
            _mat = MatUtil.CreateLite(Color.white);
            _mat.color = new Color(1.25f, 1.35f, 1.1f); // lift the dark blade texture
            _mat.name = "GrassPackMat";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            if (_mat.HasProperty("_Cull")) _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            if (_mat.HasProperty("_WindStrength")) _mat.SetFloat("_WindStrength", 0.055f); // Phase 8 sway
            _mat.enableInstancing = true;
            return _mat;
        }

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var mats = new[] { Mat() };
            var list = new List<PineVariant>();
            for (int n = 1; n <= 8; n++)
            {
                var prefab = Resources.Load<GameObject>($"Models/GrassPack/grass_{n}");
                var v = PackVariantUtil.FromPrefab(prefab, mats);
                if (v == null) { Debug.LogWarning($"GrassPackFactory: grass_{n} missing/invalid"); continue; }
                list.Add(v);
                Debug.Log($"GrassPack grass_{n}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m (W x H x D)");
            }
            _variants = list.ToArray();
            Debug.Log($"GrassPackFactory: loaded {_variants.Length} grass variants");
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

        public static PineVariant Get(string name)
        {
            if (_byName.TryGetValue(name, out var v)) return v;
            var prefab = Resources.Load<GameObject>($"Models/TreesPack/{name}");
            // Flower_bush_white samples near-white atlas cells (topAvg lum 0.86)
            // and renders as giant pale umbrellas beside the road. Give it a
            // tinted clone of the gradient material (deepens whites to green).
            Material[] mats = new[] { GradMat() };
            if (name == "Flower_bush_white")
                mats = new[] { FlowerWhiteMat() };
            v = PackVariantUtil.FromPrefab(prefab, mats);
            if (v == null) Debug.LogWarning($"TreePackFactory: {name} missing");
            else Debug.Log($"TreePack {name}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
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
        public static PineVariant GetMango(int n)
        {
            string key = $"mango{n}";
            if (_byName.TryGetValue(key, out var v)) return v;
            var prefab = Resources.Load<GameObject>($"Models/TreesPack/tree_mango_0{n}");
            Material[] mats = null;
            if (prefab != null)
            {
                var rend = prefab.GetComponentInChildren<Renderer>(true);
                if (rend != null && rend.sharedMaterials != null && rend.sharedMaterials.Length > 0)
                {
                    mats = rend.sharedMaterials.Select(m =>
                        m != null && m.name.IndexOf("leaves", StringComparison.OrdinalIgnoreCase) >= 0
                            ? MangoLeavesMat() : MangoBarkMat()).ToArray();
                }
            }
            if (mats == null) mats = new[] { MangoLeavesMat(), MangoBarkMat() };
            v = PackVariantUtil.FromPrefab(prefab, mats);
            if (v == null) Debug.LogWarning($"TreePackFactory: mango{n} missing");
            else Debug.Log($"TreePack tree_mango_0{n}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
            _byName[key] = v;
            return v;
        }

        // Acacia (umbrella): merged + decimated + vertex-coloured export.
        public static PineVariant GetAcacia()
        {
            if (_byName.TryGetValue("acacia", out var v)) return v;
            var prefab = Resources.Load<GameObject>("Models/TreesPack/acacia_tree");
            v = PackVariantUtil.FromPrefab(prefab, new[] { VcLiteMat() });
            RecolourVariant(v);
            if (v == null) Debug.LogWarning("TreePackFactory: acacia missing");
            else Debug.Log($"TreePack acacia: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
            _byName["acacia"] = v;
            return v;
        }

        // Coconut palm: decimated + rescaled (12 m native) + vertex colours.
        public static PineVariant GetPalm()
        {
            if (_byName.TryGetValue("palm", out var v)) return v;
            var prefab = Resources.Load<GameObject>("Models/TreesPack/palm_tree");
            v = PackVariantUtil.FromPrefab(prefab, new[] { VcLiteMat() });
            RecolourVariant(v);
            if (v == null) Debug.LogWarning("TreePackFactory: palm missing");
            else Debug.Log($"TreePack palm: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
            _byName["palm"] = v;
            return v;
        }
    }
}
