using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Modular city-builder kit pieces extracted from the attached
    /// modular-kit-city-builder-starter-kit (Blender modular road/pavement
    /// kit). Three low-poly plaza pieces (two 5.7 m square slabs + one 8 x 17 m
    /// plaza patch) and the kit road-surface tiles share the kit atlas
    /// (downscaled to 1024^2 for the UHD budget).
    /// </summary>
    public static class CityKitFactory
    {
        // Road-surface kinds (mirrors FullMapRoadKind / FullMapRoadSkin KRS1
        // kind byte). Procedural Karera/RoadSkin draws lines from these.
        public const int RoadTilePlain = 0;        // Lane1: plain access strip
        public const int RoadTileTwoLane = 1;      // TwoLane: white edges + dashed centre
        public const int RoadTileTwoLaneBike = 2;  // TwoLaneBike: yellow centre + white edges
        public const int RoadTileFourLane = 3;      // FourLane: yellow centre + dashed lane dividers + white edges

        static PineVariant[] _variants;
        static Material _mat;
        static Material _roadMat;
        static bool _tried;

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            var tex = Resources.Load<Texture2D>("Textures/citykit_pavement");
            _mat = MatUtil.Create(Color.white, 0f, 0.28f);
            _mat.name = "CityKitPavement";
            if (tex != null) MatUtil.SetMainTex(_mat, tex);
            _mat.enableInstancing = true;
            return _mat;
        }

        // Road skin material: Karera/RoadSkin samples the brushed concrete
        // slab photo (concrete_road.jpg) in world XZ (seamless grain) and
        // paints procedural slab joints/cracks and anti-aliased lane lines from
        // the converter-baked ribbon attributes. The same material is used for
        // the textured concrete roadside apron (kind 0 = plain concrete).
        public static Material RoadMat()
        {
            if (_roadMat != null) return _roadMat;
            var sh = Shader.Find("Karera/RoadSkin");
            if (sh != null)
            {
                var tex = Resources.Load<Texture2D>("Textures/concrete_road");
                if (tex == null) tex = Resources.Load<Texture2D>("Textures/cement_road");
                if (tex == null) tex = Resources.Load<Texture2D>("Textures/asphalt_02_diff_1k");
                var aspTex = Resources.Load<Texture2D>("Textures/asphalt_road");
                _roadMat = new Material(sh) { name = "FullMapRoadSkin" };
                _roadMat.SetColor("_Color", new Color(0.93f, 0.94f, 0.96f, 1f));
                _roadMat.SetFloat("_TileM", 4.6f);
                _roadMat.SetFloat("_TexAspect", tex != null && tex.height > 0 ? (float)tex.width / tex.height : 1.5f);
                // Asphalt roads (fullmap_asphalt.json corridors): user-supplied
                // grey asphalt grain crop (asphalt_road.jpg, 256x256, from the
                // chat attachment 1f89c7e3...png, left of the yellow line).
                _roadMat.SetColor("_AsphaltColor", new Color(0.86f, 0.87f, 0.90f, 1f));
                _roadMat.SetFloat("_AsphaltTileM", 3.6f);
                _roadMat.SetFloat("_AsphaltTexAspect", aspTex != null && aspTex.height > 0 ? (float)aspTex.width / aspTex.height : 1f);
                if (aspTex != null)
                {
                    aspTex.wrapMode = TextureWrapMode.Repeat;
                    if (aspTex.anisoLevel < 4) aspTex.anisoLevel = 4;
                    _roadMat.SetTexture("_AsphaltTex", aspTex);
                }
                // Source road ribbons have mixed winding; the world material
                // is double-sided (_Cull Off), so the road skin must match.
                _roadMat.SetFloat("_Cull", 0f);
                if (tex != null)
                {
                    tex.wrapMode = TextureWrapMode.Repeat;
                    if (tex.anisoLevel < 4) tex.anisoLevel = 4;
                    _roadMat.SetTexture("_MainTex", tex);
                }
            }
            else
            {
                Debug.LogWarning("CityKitFactory: Karera/RoadSkin shader missing - falling back to Karera/Lite");
                var tex = Resources.Load<Texture2D>("Textures/concrete_road");
                if (tex == null) tex = Resources.Load<Texture2D>("Textures/cement_road");
                if (tex == null) tex = Resources.Load<Texture2D>("Textures/citykit_pavement");
                _roadMat = MatUtil.Create(new Color(0.80f, 0.81f, 0.82f, 1f), 0f, 0.34f);
                _roadMat.name = "FullMapRoadSkinFallback";
                if (tex != null) MatUtil.SetMainTex(_roadMat, tex);
                if (_roadMat.HasProperty("_Cull")) _roadMat.SetFloat("_Cull", 0f);
            }
            _roadMat.enableInstancing = true;
            return _roadMat;
        }

        public static PineVariant[] GetVariants()
        {
            if (_tried) return _variants;
            _tried = true;
            var list = new List<PineVariant>();
            var mat = Mat();
            var mats = new[] { mat };
            for (int i = 0; i < 3; i++)
            {
                var prefab = Resources.Load<GameObject>($"Models/CityKit/citykit_plaza_{i}");
                if (prefab == null)
                {
                    Debug.LogWarning($"CityKitFactory: citykit_plaza_{i} missing");
                    continue;
                }
                var v = BuildVariant(prefab, mats);
                if (v == null) { Debug.LogWarning($"CityKitFactory: citykit_plaza_{i} has no readable mesh"); continue; }
                list.Add(v);
                Debug.Log($"CityKitFactory citykit_plaza_{i}: {v.Size.x:0.00} x {v.Size.y:0.00} x {v.Size.z:0.00} m");
            }
            _variants = list.ToArray();
            return _variants;
        }

        // Length of one kit road panel along the driving direction (metres).
        public static float RoadTileLengthM(int tile)
            => tile == RoadTilePlain ? 7.96f : 5.7f;

        // Maps local tile coordinates (lf across the panel, lfrac along it)
        // into the kit atlas. UV rects come from the FBX UVs of the original
        // road tiles; 3% / 2% insets keep bilinear filtering and mips off the
        // neighbouring atlas regions.
        public static Vector2 RoadUv(int tile, float lf, float lfrac)
        {
            lf = 0.03f + Mathf.Clamp01(lf) * 0.94f;
            // Longitudinal 0..1 (no inset): the kit lane/dash patterns are
            // seamless across panel seams; an inset left 2% gaps that broke
            // the painted lines every 5.7 m.
            lfrac = Mathf.Clamp01(lfrac);
            switch (tile)
            {
                case RoadTilePlain: // kit67: atlas u = length (7.96 m), v = width (1.43 m)
                    return new Vector2(0.166f + lfrac * 0.093f, 0.694f - lf * 0.023f);
                case RoadTileTwoLane: // kit04: atlas u = width (4.55 m), v = length (5.7 m)
                    return new Vector2(0.748f - lf * 0.065f, 0.230f + lfrac * 0.082f);
                case RoadTileTwoLaneBike: // kit05: atlas v = width (7.71 m), u = length (5.7 m)
                    return new Vector2(0.826f + lfrac * 0.082f, 0.304f - lf * 0.111f);
                default: // kit03: atlas v = width (7.71 m), u = length (5.7 m)
                    return new Vector2(0.912f + lfrac * 0.082f, 0.200f + lf * 0.111f);
            }
        }

        static PineVariant BuildVariant(GameObject prefab, Material[] mats)
        {
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                Matrix4x4 m = mf.transform.localToWorldMatrix;
                var sv = src.vertices;
                var sn = src.normals;
                var vs = new Vector3[sv.Length];
                var ns = new Vector3[sv.Length];
                for (int i = 0; i < sv.Length; i++)
                {
                    vs[i] = m.MultiplyPoint3x4(sv[i]);
                    Vector3 n = sn != null && i < sn.Length ? m.MultiplyVector(sn[i]) : Vector3.up;
                    ns[i] = n.sqrMagnitude > 1e-8f ? n.normalized : Vector3.up;
                }
                var b = new Bounds(vs.Length > 0 ? vs[0] : Vector3.zero, Vector3.zero);
                for (int i = 1; i < vs.Length; i++) b.Encapsulate(vs[i]);
                Vector3 off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                for (int i = 0; i < vs.Length; i++) vs[i] += off;
                var mesh = Object.Instantiate(src);
                mesh.name = prefab.name;
                mesh.vertices = vs;
                if (sn != null && sn.Length == vs.Length) mesh.normals = ns;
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
    }
}
