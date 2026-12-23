using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Street light model from the Downloads pack (street+light.fbx +
    /// STREET+LIGHT+TEXTURE.rar, converted by Tools/import_prop_streetlight.py
    /// into Resources/Models/Props/street-light.fbx): one 10.8 m lamp (pole,
    /// fuse box, arm, lamp head; 2,852 tris), pole base on the origin, arm
    /// along local +X. Textures are bound here from Resources/Textures/
    /// StreetLight (streetlight_metal_bare / _fusebox_051 / _fusebox_062) so
    /// the FullMap textured batch draws the real galvanised metal with one
    /// submesh per cell.
    /// </summary>
    public static class StreetLightFactory
    {
        public static float Height { get; private set; } = 10.8f;
        public static float ArmReach { get; private set; } = 4.07f;
        public static int Tris { get; private set; }

        static PineVariant _variant;
        static Material _metalMat, _box51Mat, _box62Mat, _darkMat;
        static bool _tried;

        static Material MakeMat(string name, string texPath, float metallic, float smooth, Color fallback)
        {
            var m = MatUtil.Create(Color.white, metallic, smooth);
            m.name = name;
            var tex = Resources.Load<Texture2D>(texPath);
            if (tex != null) MatUtil.SetMainTex(m, tex);
            else m.color = fallback;
            m.enableInstancing = true;
            return m;
        }

        public static bool Ensure()
        {
            if (_tried) return _variant != null;
            _tried = true;
            var prefab = Resources.Load<GameObject>("Models/Props/street-light");
            if (prefab == null)
            {
                Debug.LogWarning("StreetLightFactory: Models/Props/street-light missing");
                return false;
            }
            _metalMat = MakeMat("StreetLight_MetalBare", "Textures/StreetLight/streetlight_metal_bare",
                0.65f, 0.42f, new Color(0.72f, 0.74f, 0.78f));
            _box51Mat = MakeMat("StreetLight_FuseBox0051", "Textures/StreetLight/streetlight_fusebox_051",
                0.25f, 0.55f, new Color(0.78f, 0.78f, 0.76f));
            _box62Mat = MakeMat("StreetLight_FuseBox0062", "Textures/StreetLight/streetlight_fusebox_062",
                0.35f, 0.45f, new Color(0.80f, 0.80f, 0.78f));
            _darkMat = MatUtil.Create(new Color(0.10f, 0.11f, 0.12f), 0.3f, 0.35f);
            _darkMat.name = "StreetLight_DarkMetal";
            _darkMat.enableInstancing = true;

            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            int tris = 0;
            var invRoot = prefab.transform.worldToLocalMatrix;
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                var rend = mf.GetComponent<MeshRenderer>();
                // Bake the prefab transform chain into root-local model space
                // (pole base stays on the origin, arm along +X).
                Matrix4x4 m = invRoot * mf.transform.localToWorldMatrix;
                var srcV = src.vertices;
                var srcN = src.normals;
                var vs = new Vector3[srcV.Length];
                var ns = new Vector3[srcV.Length];
                for (int i = 0; i < srcV.Length; i++)
                {
                    vs[i] = m.MultiplyPoint3x4(srcV[i]);
                    Vector3 n = srcN != null && i < srcN.Length ? m.MultiplyVector(srcN[i]) : Vector3.up;
                    ns[i] = n.sqrMagnitude > 1e-10f ? n.normalized : Vector3.up;
                }
                var mesh = Object.Instantiate(src);
                mesh.name = "StreetLight";
                mesh.vertices = vs;
                if (srcN != null && srcN.Length == vs.Length) mesh.normals = ns;
                mesh.RecalculateBounds();
                tris += src.triangles.Length / 3;

                var srcMats = rend != null ? rend.sharedMaterials : null;
                int smc = Mathf.Max(1, src.subMeshCount);
                var mats = new Material[smc];
                for (int si = 0; si < smc; si++)
                {
                    string mn = srcMats != null && si < srcMats.Length && srcMats[si] != null ? srcMats[si].name : "";
                    if (mn.IndexOf("MetalBare", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _metalMat;
                    else if (mn.IndexOf("FuseBox0051", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _box51Mat;
                    else if (mn.IndexOf("FuseBox0062", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _box62Mat;
                    else mats[si] = _darkMat;
                }
                parts.Add(new PinePart { Mesh = mesh, Materials = mats });
                if (first) { union = mesh.bounds; first = false; } else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0)
            {
                Debug.LogWarning("StreetLightFactory: Models/Props/street-light has no mesh");
                return false;
            }
            Height = Mathf.Max(union.size.y, 0.05f);
            ArmReach = Mathf.Max(union.max.x, 0.05f);
            Tris = tris;
            _variant = new PineVariant
            {
                Parts = parts.ToArray(),
                Height = Height,
                Size = union.size,
            };
            Debug.Log($"StreetLightFactory: street-light {union.size.x:0.00} x {Height:0.00} x {union.size.z:0.00} m (arm +X {ArmReach:0.00} m), {tris} tris");
            return true;
        }

        public static PineVariant Variant => Ensure() ? _variant : null;
    }
}
