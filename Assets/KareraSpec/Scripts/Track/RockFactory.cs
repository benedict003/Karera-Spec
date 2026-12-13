using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    public class RockVariant
    {
        public Mesh Mesh;
        public Material[] Materials;
        public float Height;
        public float Width; // max(x,z) footprint
    }

    /// <summary>
    /// Low-poly rock variants (Resources/Models/rock.fbx, 8 rocks,
    /// 43-1228 tris each, ~1 m natural size — runtime scaling makes small
    /// verge rocks and big shortcut boulders). Each rock has its own
    /// Rock_N texture bound by variant index; returns null if the model is
    /// missing (TrackBuilder then falls back to plain sphere rocks).
    /// </summary>
    public static class RockFactory
    {
        static RockVariant[] _variants;
        static bool _tried;

        public static RockVariant[] GetVariants()
        {
            if (_tried) return _variants;
            _tried = true;
            var prefab = Resources.Load<GameObject>("Models/rock");
            if (prefab == null)
            {
                Debug.LogWarning("RockFactory: rock model not found, using sphere rocks");
                return null;
            }
            var texByIndex = new Dictionary<int, Texture2D>();
            for (int i = 1; i <= 8; i++)
            {
                var t = Resources.Load<Texture2D>($"Models/rock_{i}");
                if (t != null) { t.filterMode = FilterMode.Trilinear; texByIndex[i] = t; }
            }
            var fixedMats = new HashSet<Material>();
            var list = new List<RockVariant>();
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                var rend = mf.GetComponent<MeshRenderer>();
                if (rend == null || mf.sharedMesh == null) continue;
                var mats = rend.sharedMaterials;
                // Variant index from the node name (Rock1..Rock8) -> its texture.
                int vIndex = 0;
                string nm = mf.name;
                for (int k = nm.Length - 1; k >= 0 && char.IsDigit(nm[k]); k--)
                    int.TryParse(nm.Substring(k), out vIndex);
                var tex = vIndex > 0 && texByIndex.TryGetValue(vIndex, out var tv) ? tv : null;
                foreach (var m in mats) FixMaterial(m, fixedMats, tex);
                var b = mf.sharedMesh.bounds;
                list.Add(new RockVariant
                {
                    Mesh = mf.sharedMesh,
                    Materials = mats,
                    Height = Mathf.Max(b.size.y, 0.01f),
                    Width = Mathf.Max(b.size.x, b.size.z),
                });
            }
            if (list.Count > 0)
                Debug.Log($"RockFactory: loaded {list.Count} rock variants (shared)");
            _variants = list.Count > 0 ? list.ToArray() : null;
            return _variants;
        }

        static void FixMaterial(Material m, HashSet<Material> seen, Texture2D rockTex)
        {
            if (m == null || !seen.Add(m)) return;
            m.enableInstancing = true;
            if (rockTex != null && (m.name.IndexOf("Rock") >= 0 || m.name.IndexOf("Material") >= 0))
                MatUtil.SetMainTex(m, rockTex);
        }
    }
}
