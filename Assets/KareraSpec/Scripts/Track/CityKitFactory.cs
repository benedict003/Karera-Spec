using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Modular city-builder kit pavement pieces extracted from the attached
    /// modular-kit-city-builder-starter-kit (Blender modular road/pavement
    /// kit). Three low-poly plaza pieces (two 5.7 m square slabs + one 8 x 17 m
    /// plaza patch) share the kit atlas (downscaled to 1024² for UHD budget).
    /// </summary>
    public static class CityKitFactory
    {
        static PineVariant[] _variants;
        static Material _mat;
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
