using System;
using System.Collections.Generic;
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
        public static PineVariant FromPrefab(GameObject prefab, Material[] mats)
        {
            if (prefab == null) return null;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            if (mfs.Length == 0 || mfs[0].sharedMesh == null) return null;
            var mesh = mfs[0].sharedMesh;
            return new PineVariant
            {
                Height = Mathf.Max(mesh.bounds.size.y, 0.1f),
                Size = mesh.bounds.size,
                Parts = new[] { new PinePart { Mesh = mesh, Materials = mats } },
            };
        }
    }

    /// <summary>LowPoly House 20 Pack: 20 houses, single atlas material.</summary>
    public static class HousePackFactory
    {
        static PineVariant[] _variants;

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var tex = Resources.Load<Texture2D>("Textures/house_colormap_1024");
            var mat = MatUtil.Create(Color.white, 0f, 0.35f);
            mat.name = "HousePackAtlas";
            if (tex != null) mat.mainTexture = tex;
            mat.enableInstancing = true;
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
            var tex = Resources.Load<Texture2D>("Textures/Banana_Plants_BaseColor");
            var mat = MatUtil.Create(Color.white, 0f, 0.5f);
            mat.name = "BananaPlantMat";
            if (tex != null) mat.mainTexture = tex;
            mat.EnableKeyword("_ALPHATEST_ON");
            if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.35f);
            mat.renderQueue = 2450;
            if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off); // leaf cards are double-sided
            mat.enableInstancing = true;
            _variant = PackVariantUtil.FromPrefab(prefab, new[] { mat });
            if (_variant != null)
                Debug.Log($"BananaFactory: native {_variant.Size.x:F2} x {_variant.Size.y:F2} x {_variant.Size.z:F2} m");
            return _variant;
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
            if (tex != null) _gradMat.mainTexture = tex;
            _gradMat.enableInstancing = true;
            return _gradMat;
        }

        public static PineVariant Get(string name)
        {
            if (_byName.TryGetValue(name, out var v)) return v;
            var prefab = Resources.Load<GameObject>($"Models/TreesPack/{name}");
            v = PackVariantUtil.FromPrefab(prefab, new[] { GradMat() });
            if (v == null) Debug.LogWarning($"TreePackFactory: {name} missing");
            else Debug.Log($"TreePack {name}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m");
            _byName[name] = v;
            return v;
        }
    }
}
