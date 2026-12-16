using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Shared brand-signage atlas for FullMap buildings: one 2048x2048 JPG
    /// holding every real brand / place-name fascia sign (4:1 cells), one
    /// Karera/Lite material merged into the cell FmTex batch (so signage adds
    /// at most one extra draw call per near cell). Metadata in
    /// Resources/Data/brand_signs.json carries rects, sign kind and per-tile
    /// brand preference lists (checked across all 24 quadrants).
    /// </summary>
    public static class BrandSignAtlas
    {
        [Serializable]
        public class SignRect
        {
            public string id;
            public string text;
            public string kind; // brand | place | generic
            public int x, y, w, h;
        }

        [Serializable]
        class QuadrantList
        {
            public string tile;
            public List<string> ids;
        }

        [Serializable]
        class SignFile
        {
            public int size;
            public List<SignRect> rects;
            public List<QuadrantList> quadrants;
        }

        static bool _loaded;
        static int _size = 2048;
        static readonly List<SignRect> _rects = new List<SignRect>();
        static readonly Dictionary<string, SignRect> _byId = new Dictionary<string, SignRect>();
        static readonly List<SignRect> _brands = new List<SignRect>();
        static readonly Dictionary<string, List<string>> _quad = new Dictionary<string, List<string>>();
        static Material _mat;

        public static int Size { get { EnsureLoaded(); return _size; } }
        public static int RectCount { get { EnsureLoaded(); return _rects.Count; } }
        public static int BrandCount { get { EnsureLoaded(); return _brands.Count; } }
        public static IReadOnlyList<SignRect> Rects { get { EnsureLoaded(); return _rects; } }
        public static IReadOnlyList<SignRect> Brands { get { EnsureLoaded(); return _brands; } }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            var ta = Resources.Load<TextAsset>("Data/brand_signs");
            if (ta == null)
            {
                Debug.LogWarning("BrandSignAtlas: Data/brand_signs.json missing");
                return;
            }
            SignFile f = null;
            try { f = JsonUtility.FromJson<SignFile>(ta.text); }
            catch (Exception e) { Debug.LogWarning($"BrandSignAtlas: parse failed: {e.Message}"); }
            if (f == null) return;
            if (f.size > 0) _size = f.size;
            if (f.rects != null)
            {
                foreach (var r in f.rects)
                {
                    if (r == null || string.IsNullOrEmpty(r.id)) continue;
                    _rects.Add(r);
                    _byId[r.id] = r;
                    if (r.kind == "brand") _brands.Add(r);
                }
            }
            if (f.quadrants != null)
            {
                foreach (var q in f.quadrants)
                {
                    if (q == null || string.IsNullOrEmpty(q.tile) || q.ids == null) continue;
                    _quad[q.tile] = q.ids;
                }
            }
        }

        public static SignRect Get(string id)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(id)) return null;
            SignRect r;
            return _byId.TryGetValue(id, out r) ? r : null;
        }

        public static List<string> QuadrantBrandIds(string tile)
        {
            EnsureLoaded();
            List<string> list;
            if (!string.IsNullOrEmpty(tile) && _quad.TryGetValue(tile, out list)) return list;
            return null;
        }

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            EnsureLoaded();
            var tex = Resources.Load<Texture2D>("Textures/BrandSigns/brand_signs");
            _mat = MatUtil.CreateLite(Color.white);
            _mat.name = "BrandSignAtlas";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            else Debug.LogWarning("BrandSignAtlas: Textures/BrandSigns/brand_signs missing");
            if (_mat.HasProperty("_Cull")) _mat.SetFloat("_Cull", 0f);
            if (_mat.HasProperty("_FillLight")) _mat.SetFloat("_FillLight", 0.55f);
            _mat.enableInstancing = false;
            return _mat;
        }
    }
}
