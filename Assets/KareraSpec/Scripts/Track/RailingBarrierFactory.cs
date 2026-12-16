using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>One imported railing/barrier FBX variant (base-centred, metre scale).</summary>
    public sealed class RailingVariant
    {
        public string Name;
        public PineVariant Variant;
        public float Length;   // along local +X (model width), metres
        public float Height;   // along local +Y, base at 0
        public float Depth;    // along local +Z
        public int Tris;
    }

    /// <summary>
    /// Attached railings-fbx.zip / railings-texture.zip barrier pack.
    /// 11 low-poly barrier segments (664-1304 tris): Long/Double/Short with
    /// metal or yellow-striped left/right textures. FBXs import with a 100x
    /// root scale and 0.01 m local mesh, so the prefab transform chain is
    /// baked into a unit-scale, base-centred mesh here. Materials are bound
    /// explicitly by slot name to grey.png / Barrier_Yellow_Left/Right.png.
    /// </summary>
    public static class RailingBarrierFactory
    {
        public static readonly string[] Names =
        {
            "Barrier_Long_Metal", "Barrier_Long_Left", "Barrier_Long_Right",
            "Barrier_Double_Metal", "Barrier_Double_Left", "Barrier_Double_Right",
            "Barrier_Short_Metal", "Barrier_Short_Left", "Barrier_Short_Right",
            "Barrier_Double_Short_Left", "Barrier_Double_Short_Right",
        };

        static readonly Dictionary<int, RailingVariant> _cache = new Dictionary<int, RailingVariant>();
        static Material _metalMat, _yellowLeftMat, _yellowRightMat;
        static bool _tried;

        public static bool Ensure()
        {
            if (_tried) return _metalMat != null;
            _tried = true;
            var grey = Resources.Load<Texture2D>("Textures/grey");
            var yl = Resources.Load<Texture2D>("Textures/Barrier_Yellow_Left");
            var yr = Resources.Load<Texture2D>("Textures/Barrier_Yellow_Right");

            _metalMat = MatUtil.Create(Color.white, 0.35f, 0.32f);
            _metalMat.name = "RailingMetal";
            if (grey != null) MatUtil.SetMainTex(_metalMat, grey);
            else _metalMat.color = new Color(0.55f, 0.57f, 0.60f);
            _metalMat.enableInstancing = true;

            _yellowLeftMat = MatUtil.Create(Color.white, 0.05f, 0.28f);
            _yellowLeftMat.name = "RailingYellowLeft";
            if (yl != null) MatUtil.SetMainTex(_yellowLeftMat, yl);
            else _yellowLeftMat.color = new Color(0.92f, 0.72f, 0.10f);
            SetupYellowMat(_yellowLeftMat);

            _yellowRightMat = MatUtil.Create(Color.white, 0.05f, 0.28f);
            _yellowRightMat.name = "RailingYellowRight";
            if (yr != null) MatUtil.SetMainTex(_yellowRightMat, yr);
            else _yellowRightMat.color = new Color(0.92f, 0.72f, 0.10f);
            SetupYellowMat(_yellowRightMat);

            if (grey == null || yl == null || yr == null)
                Debug.LogWarning($"RailingBarrierFactory: textures missing grey={grey != null} yellowL={yl != null} yellowR={yr != null}");
            return _metalMat != null && _yellowLeftMat != null && _yellowRightMat != null;
        }

        static void SetupYellowMat(Material m)
        {
            if (m == null) return;
            // Chevron textures are painted strips on a transparent sheet.
            m.EnableKeyword("_ALPHATEST_ON");
            if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.5f);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 1f);
            if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            m.renderQueue = 2450;
            m.enableInstancing = true;
        }

        public static RailingVariant Get(int index)
        {
            if (index < 0 || index >= Names.Length) return null;
            if (_cache.TryGetValue(index, out var cached)) return cached;
            var rv = LoadVariant(index);
            _cache[index] = rv;
            return rv;
        }

        public static RailingVariant Get(string name)
        {
            for (int i = 0; i < Names.Length; i++)
                if (Names[i] == name) return Get(i);
            return null;
        }

        static RailingVariant LoadVariant(int index)
        {
            if (!Ensure()) return null;
            string name = Names[index];
            var prefab = Resources.Load<GameObject>("Models/Railings/" + name);
            if (prefab == null)
            {
                Debug.LogWarning($"RailingBarrierFactory: prefab Models/Railings/{name} missing");
                return null;
            }
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            int tris = 0;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in mfs)
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                var rend = mf.GetComponent<MeshRenderer>();
                // Bake the prefab transform chain (root 100x scale + any child
                // transforms) into a base-centred metre-scale mesh.
                Matrix4x4 m = mf.transform.localToWorldMatrix;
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
                var b = new Bounds(vs.Length > 0 ? vs[0] : Vector3.zero, Vector3.zero);
                for (int i = 1; i < vs.Length; i++) b.Encapsulate(vs[i]);
                Vector3 off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                for (int i = 0; i < vs.Length; i++) vs[i] += off;

                var mesh = Object.Instantiate(src);
                mesh.name = name;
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
                    if (mn.IndexOf("Yellow_Left", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _yellowLeftMat;
                    else if (mn.IndexOf("Yellow_Right", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _yellowRightMat;
                    else if (mn.IndexOf("metal", System.StringComparison.OrdinalIgnoreCase) >= 0
                             || mn.IndexOf("grey", System.StringComparison.OrdinalIgnoreCase) >= 0) mats[si] = _metalMat;
                    else if (name.EndsWith("_Left", System.StringComparison.OrdinalIgnoreCase)) mats[si] = _yellowLeftMat;
                    else if (name.EndsWith("_Right", System.StringComparison.OrdinalIgnoreCase)) mats[si] = _yellowRightMat;
                    else mats[si] = _metalMat;
                }
                parts.Add(new PinePart { Mesh = mesh, Materials = mats });
                if (first) { union = mesh.bounds; first = false; } else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0)
            {
                Debug.LogWarning($"RailingBarrierFactory: {name} has no mesh");
                return null;
            }
            var rv = new RailingVariant
            {
                Name = name,
                Length = Mathf.Max(union.size.x, 0.05f),
                Height = Mathf.Max(union.size.y, 0.05f),
                Depth = Mathf.Max(union.size.z, 0.02f),
                Tris = tris,
                Variant = new PineVariant
                {
                    Parts = parts.ToArray(),
                    Height = Mathf.Max(union.size.y, 0.05f),
                    Size = union.size,
                },
            };
            Debug.Log($"RailingBarrierFactory {name}: {rv.Length:0.00} x {rv.Height:0.00} x {rv.Depth:0.00} m, {tris} tris");
            return rv;
        }
    }
}
