using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Urban building sets from the user-supplied attachments:
    ///  - CityBuildings: 15 multi-storey city buildings exported from
    ///    Buildings.obj + buildings_texture.rar (albedo textures in
    ///    Resources/Textures/CityBuildings, metadata city_buildings.json).
    ///  - CityLowRise: a small low-rise neighbourhood kit extracted from
    ///    city buildings 2.rar (metadata city_lowrise.json, optional).
    /// Also owns the tileable facade/roof textures used when every urban
    /// OSM hull is rendered as a textured city building instead of a flat
    /// vertex-coloured prism.
    /// </summary>
    public static class CityBuildingFactory
    {
        [Serializable]
        public class Entry
        {
            public string file;
            public string source;
            public string texture;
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
        static readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();
        static Material _facadeMat, _roofMat;
        static bool _loaded;

        public static Material FacadeMat()
        {
            if (_facadeMat != null) return _facadeMat;
            var tex = Resources.Load<Texture2D>("Textures/CityBuildings/city_facade");
            // Karera/Lite multiplies the tileable facade texture by per-building
            // vertex-colour tints (one material slot for every urban hull).
            _facadeMat = MatUtil.CreateLite(Color.white);
            _facadeMat.name = "CityFacadeTile";
            if (tex != null) MatUtil.SetMainTex(_facadeMat, tex);
            if (_facadeMat.HasProperty("_Cull")) _facadeMat.SetFloat("_Cull", 0f);
            if (_facadeMat.HasProperty("_FillLight")) _facadeMat.SetFloat("_FillLight", 0.14f);
            _facadeMat.enableInstancing = false;
            return _facadeMat;
        }

        public static Material RoofMat()
        {
            if (_roofMat != null) return _roofMat;
            var tex = Resources.Load<Texture2D>("Textures/CityBuildings/city_roof");
            _roofMat = MatUtil.CreateLite(Color.white);
            _roofMat.name = "CityRoofTile";
            if (tex != null) MatUtil.SetMainTex(_roofMat, tex);
            if (_roofMat.HasProperty("_Cull")) _roofMat.SetFloat("_Cull", 0f);
            if (_roofMat.HasProperty("_FillLight")) _roofMat.SetFloat("_FillLight", 0.14f);
            _roofMat.enableInstancing = false;
            return _roofMat;
        }

        static Material MatFor(string folder, string texName)
        {
            string key = folder + "/" + texName;
            if (_mats.TryGetValue(key, out var m) && m != null) return m;
            var tex = Resources.Load<Texture2D>($"Textures/{folder}/{texName}");
            m = MatUtil.Create(Color.white, 0f, 0.28f);
            m.name = $"CityBld_{texName}";
            if (tex != null) MatUtil.SetMainTex(m, tex);
            else Debug.LogWarning($"CityBuildingFactory: texture {folder}/{texName} missing");
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // FBX winding safety, matches world material
            m.enableInstancing = true;
            _mats[key] = m;
            return m;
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
                var mat = MatFor(texFolder, string.IsNullOrEmpty(e.texture) ? "city_basecolor" : e.texture);
                var v = PackVariantUtil.FromPrefab(prefab, new[] { mat });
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
            Debug.Log($"CityBuildingFactory: city={_city.Count} lowrise={_low.Count}");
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
    }
}
