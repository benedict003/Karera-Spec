using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Real urban building model sets from the user-supplied zip/rar packs
    /// (every FullMap urban hull is filled with one of these models):
    ///  - CityBuildings: 15 multi-storey city buildings exported from
    ///    Buildings.obj + buildings_texture.rar, sharing one 2048² atlas
    ///    (Resources/Textures/CityBuildings, metadata city_buildings.json).
    ///  - CityLowRise: ~30 low/mid-rise buildings extracted from
    ///    city buildings 2.rar (ciudadortogonal.26.blend), sharing one 2048²
    ///    atlas (Resources/Textures/CityLowRise, metadata city_lowrise.json).
    /// </summary>
    public static class CityBuildingFactory
    {
        [Serializable]
        public class Entry
        {
            public string file;
            public string source;
            public string texture;
            public string normalTexture;
            public float width, depth, height, realWorldScale, realWorldHeight;
            public int tris;
        }

        [Serializable]
        class EntryFile
        {
            public List<Entry> buildings;
        }

        static readonly List<PineVariant> _city = new List<PineVariant>();
        static readonly List<Entry> _cityMeta = new List<Entry>();
        static readonly List<int> _cityTris = new List<int>();
        static readonly List<PineVariant> _low = new List<PineVariant>();
        static readonly List<Entry> _lowMeta = new List<Entry>();
        static readonly List<int> _lowTris = new List<int>();
        static readonly List<PineVariant> _lowLod = new List<PineVariant>();
        static readonly List<Entry> _lowLodMeta = new List<Entry>();
        static readonly List<int> _lowLodTris = new List<int>();
        static readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();
        static bool _loaded;

        static Material MatFor(string folder, string texName, string normalName = null)
        {
            string key = folder + "/" + texName + "|" + (normalName ?? "");
            if (_mats.TryGetValue(key, out var m) && m != null) return m;
            var tex = Resources.Load<Texture2D>($"Textures/{folder}/{texName}");
            m = MatUtil.Create(Color.white, 0f, 0.22f);
            m.name = $"CityBld_{texName}";
            if (tex != null) MatUtil.SetMainTex(m, tex);
            else Debug.LogWarning($"CityBuildingFactory: texture {folder}/{texName} missing");
            if (!string.IsNullOrEmpty(normalName) && m.HasProperty("_BumpMap"))
            {
                var nrm = Resources.Load<Texture2D>($"Textures/{folder}/{normalName}");
                if (nrm != null)
                {
                    m.SetTexture("_BumpMap", nrm);
                    m.SetFloat("_BumpScale", 0.85f);
                    m.EnableKeyword("_NORMALMAP");
                    if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.30f);
                }
                else Debug.LogWarning($"CityBuildingFactory: normal texture {folder}/{normalName} missing");
            }
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // FBX winding safety, matches world material
            m.enableInstancing = true;
            _mats[key] = m;
            return m;
        }

        // Blender city exports keep Z-up mesh data in FBX (X=width, Y=depth,
        // Z=height with base at Z=0). PackVariantUtil assumes Y-up already, so
        // build the variant directly from the prefab's mesh in Unity axes:
        // (x, y, z) -> (x, z, -y) (proper rotation, winding preserved), giving
        // base-centred Y-up meshes with Size = (width, height, depth). The
        // cloned meshes stay readable for runtime FmTexAddMesh.
        static PineVariant FromCityPrefab(GameObject prefab, Material[] mats)
        {
            if (prefab == null) return null;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            foreach (var mf in mfs)
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                var mesh = UnityEngine.Object.Instantiate(src);
                mesh.name = src.name;
                var vs = src.vertices;
                for (int i = 0; i < vs.Length; i++)
                {
                    Vector3 q = vs[i];
                    vs[i] = new Vector3(q.x, q.z, -q.y);
                }
                mesh.vertices = vs;
                var ns = src.normals;
                if (ns != null && ns.Length == vs.Length)
                {
                    for (int i = 0; i < ns.Length; i++)
                    {
                        Vector3 n = ns[i];
                        ns[i] = new Vector3(n.x, n.z, -n.y);
                    }
                    mesh.normals = ns;
                }
                // URP Lit normal mapping (Buildings.obj normal atlas) needs
                // tangent space in the rotated (x,z,-y) frame.
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                parts.Add(new PinePart { Mesh = mesh, Materials = mats });
                if (first) { union = mesh.bounds; first = false; } else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0) return null;
            return new PineVariant
            {
                Parts = parts.ToArray(),
                Height = Mathf.Max(union.size.y, 0.01f),
                Size = union.size,
            };
        }

        static void LoadSet(string metaPath, string modelFolder, string texFolder,
            List<PineVariant> variants, List<Entry> metaOut, List<int> trisOut)
        {
            var ta = Resources.Load<TextAsset>(metaPath);
            if (ta == null) return;
            EntryFile file = null;
            try { file = JsonUtility.FromJson<EntryFile>(ta.text); }
            catch (Exception e) { Debug.LogWarning($"CityBuildingFactory: {metaPath} parse failed: {e.Message}"); }
            if (file == null || file.buildings == null) return;
            foreach (var e in file.buildings)
            {
                if (e == null || string.IsNullOrEmpty(e.file)) continue;
                var prefab = Resources.Load<GameObject>($"Models/{modelFolder}/{e.file}");
                if (prefab == null) { Debug.LogWarning($"CityBuildingFactory: {modelFolder}/{e.file} missing"); continue; }
                string texName = string.IsNullOrEmpty(e.texture) ? "city_basecolor" : e.texture;
                var mat = MatFor(texFolder, texName, e.normalTexture);
                var v = FromCityPrefab(prefab, new[] { mat });
                if (v == null) { Debug.LogWarning($"CityBuildingFactory: {e.file} has no mesh"); continue; }
                variants.Add(v);
                metaOut.Add(e);
                trisOut.Add(e.tris > 0 ? e.tris : Mathf.Max(1, v.Parts != null && v.Parts.Length > 0 && v.Parts[0].Mesh != null ? v.Parts[0].Mesh.triangles.Length / 3 : 1));
            }
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            LoadSet("Data/city_buildings", "CityBuildings", "CityBuildings", _city, _cityMeta, _cityTris);
            LoadSet("Data/city_lowrise", "CityLowRise", "CityLowRise", _low, _lowMeta, _lowTris);
            LoadSet("Data/city_lowrise_lod", "CityLowRiseLod", "CityLowRiseLod", _lowLod, _lowLodMeta, _lowLodTris);
            Debug.Log($"CityBuildingFactory: city={_city.Count} cityLowRise={_low.Count} cityLowRiseLod={_lowLod.Count} (shared atlases)");
        }

        public static PineVariant[] CityVariants()
        {
            EnsureLoaded();
            return _city.ToArray();
        }

        public static int[] CityTris()
        {
            EnsureLoaded();
            return _cityTris.ToArray();
        }

        public static Entry[] CityMeta()
        {
            EnsureLoaded();
            return _cityMeta.ToArray();
        }

        public static PineVariant[] LowRiseVariants()
        {
            EnsureLoaded();
            return _low.ToArray();
        }

        public static int[] LowRiseTris()
        {
            EnsureLoaded();
            return _lowTris.ToArray();
        }

        public static Entry[] LowRiseMeta()
        {
            EnsureLoaded();
            return _lowMeta.ToArray();
        }

        /// <summary>Lightweight LOD/far variants of the city2 kit (22-303 tris)</summary>
        public static PineVariant[] LowRiseLodVariants()
        {
            EnsureLoaded();
            return _lowLod.ToArray();
        }

        public static int[] LowRiseLodTris()
        {
            EnsureLoaded();
            return _lowLodTris.ToArray();
        }

        public static Entry[] LowRiseLodMeta()
        {
            EnsureLoaded();
            return _lowLodMeta.ToArray();
        }
    }
}
