using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Real oak tree assets generated in Blender from the attached
    /// Oak+trees+ZIP / oak+tree+files+1.blend pack:
    ///  - oak_tree_0/1/2.fbx: thick oak, round oak, thin oak (bark mesh + alpha
    ///    cutout oak-branch leaf cards, 1,766-2,610 tris, base-centred Y-up).
    ///  - oak_bush.fbx: leaf-card bush (2,864 tris after thinning duplicate
    ///    cards; understory accent).
    /// Textures: Resources/Textures/oak_bark.jpg, oak_leaves.png (RGBA) and
    /// oak_leaves_bush.png (RGBA), downscaled from the pack sources. All oak
    /// variants share two materials (bark + alpha-cutout leaves) so every cell
    /// adds at most 2 submeshes in the FmTex batch (no per-tree GameObjects).
    /// </summary>
    public static class OakFactory
    {
        static readonly List<PineVariant> _trees = new List<PineVariant>();
        static readonly List<int> _treeTris = new List<int>();
        static PineVariant _bush;
        static int _bushTris;
        static bool _loaded;
        static Material _barkMat, _leavesMat, _bushLeavesMat;

        public static Material BarkMat()
        {
            if (_barkMat != null) return _barkMat;
            var tex = Resources.Load<Texture2D>("Textures/oak_bark");
            _barkMat = MatUtil.Create(Color.white, 0f, 0.25f);
            _barkMat.name = "OakBark";
            if (tex != null) MatUtil.SetMainTex(_barkMat, tex);
            // Bark is a closed trunk mesh: back faces are never visible, so
            // cull them (2 = Back). Only the leaf cards need two-sided.
            if (_barkMat.HasProperty("_Cull")) _barkMat.SetFloat("_Cull", 2f);
            return _barkMat;
        }

        static Material LeavesMaterial(string texPath, string name, float cutoff)
        {
            var tex = Resources.Load<Texture2D>(texPath);
            if (tex == null) Debug.LogWarning($"OakFactory: texture {texPath} missing");
            var shader = Shader.Find("Karera/Foliage");
            Material m;
            if (shader != null)
            {
                m = new Material(shader) { name = name };
                m.color = Color.white;
                if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", cutoff);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
                if (m.HasProperty("_FillLight")) m.SetFloat("_FillLight", 0.50f);
            }
            else
            {
                // Only reached if Karera/Foliage is missing from the build
                // (must stay listed in ProjectSettings/GraphicsSettings.asset
                // m_AlwaysIncludedShaders: OakFactory loads it via Shader.Find).
                Debug.LogWarning("OakFactory: Karera/Foliage shader not found in this build; leaf cards fall back to URP Lit alpha clip");
                m = MatUtil.Create(Color.white, 0f, 0.45f);
                m.name = name;
                m.EnableKeyword("_ALPHATEST_ON");
                if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 1f);
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", cutoff);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
            }
            if (tex != null) MatUtil.SetMainTex(m, tex);
            m.renderQueue = 2450;
            // No enableInstancing: each merged FmTex cell mesh is a single
            // instance and URP uses the SRP Batcher, so instancing variants
            // only add shader cost.
            return m;
        }

        public static Material LeavesMat()
        {
            if (_leavesMat == null)
                _leavesMat = LeavesMaterial("Textures/oak_leaves", "OakLeaves", 0.36f);
            return _leavesMat;
        }

        public static Material BushLeavesMat()
        {
            if (_bushLeavesMat == null)
                _bushLeavesMat = LeavesMaterial("Textures/oak_leaves_bush", "OakLeavesBush", 0.34f);
            return _bushLeavesMat;
        }

        static int Tris(PineVariant v)
        {
            if (v == null || v.Parts == null) return 0;
            int n = 0;
            for (int p = 0; p < v.Parts.Length; p++)
            {
                var part = v.Parts[p];
                if (part == null || part.Mesh == null) continue;
                int smc = Mathf.Max(1, part.Mesh.subMeshCount);
                for (int si = 0; si < smc; si++)
                {
                    var idx = part.Mesh.GetIndices(si, false);
                    if (idx != null) n += idx.Length / 3;
                }
            }
            return n;
        }

        static PineVariant Load(string name, bool bush)
        {
            var prefab = Resources.Load<GameObject>($"Models/TreesPack/{name}");
            if (prefab == null)
            {
                Debug.LogWarning($"OakFactory: Models/TreesPack/{name} missing");
                return null;
            }
            var parts = new List<PinePart>();
            var union = new Bounds();
            bool first = true;
            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in mfs)
            {
                var src = mf.sharedMesh;
                if (src == null || src.vertexCount == 0) continue;
                var mesh = src;
                var b = mesh.bounds;
                var off = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                if (off.sqrMagnitude > 0.0025f)
                {
                    mesh = Object.Instantiate(src);
                    var vs = mesh.vertices;
                    for (int i = 0; i < vs.Length; i++) vs[i] += off;
                    mesh.vertices = vs;
                    mesh.RecalculateBounds();
                }
                var rend = mf.GetComponent<Renderer>();
                var sm = rend != null ? rend.sharedMaterials : null;
                int smc = Mathf.Max(1, mesh.subMeshCount);
                var mats = new Material[smc];
                for (int si = 0; si < smc; si++)
                {
                    string mn = sm != null && sm.Length > 0 && sm[Mathf.Min(si, sm.Length - 1)] != null
                        ? sm[Mathf.Min(si, sm.Length - 1)].name.ToLowerInvariant() : "";
                    bool leaf = mn.Contains("leaf") || mn.Contains("leaves") || mn.Contains("branch") || mn.Contains("bush");
                    if (sm == null || sm.Length == 0) leaf = si != 0;
                    mats[si] = leaf ? (bush ? BushLeavesMat() : LeavesMat()) : BarkMat();
                }
                parts.Add(new PinePart { Mesh = mesh, Materials = mats });
                if (first) { union = mesh.bounds; first = false; } else union.Encapsulate(mesh.bounds);
            }
            if (parts.Count == 0) return null;
            return new PineVariant
            {
                Parts = parts.ToArray(),
                Height = Mathf.Max(union.size.y, 0.05f),
                Size = union.size,
            };
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            BarkMat(); LeavesMat(); BushLeavesMat();
            string[] names = { "oak_tree_0", "oak_tree_1", "oak_tree_2" };
            for (int i = 0; i < names.Length; i++)
            {
                var v = Load(names[i], false);
                if (v == null) continue;
                _trees.Add(v);
                _treeTris.Add(Tris(v));
                Debug.Log($"OakFactory {names[i]}: native {v.Size.x:F2} x {v.Size.y:F2} x {v.Size.z:F2} m tris={_treeTris[_treeTris.Count - 1]}");
            }
            _bush = Load("oak_bush", true);
            if (_bush != null) _bushTris = Tris(_bush);
            BuildFar();
            Debug.Log($"OakFactory: loaded trees={_trees.Count} bush={(_bush != null ? 1 : 0)} farCardTris={_farTris}");
        }

        public static PineVariant[] Trees() { EnsureLoaded(); return _trees.ToArray(); }
        public static int[] TreeTris() { EnsureLoaded(); return _treeTris.ToArray(); }
        public static PineVariant Bush() { EnsureLoaded(); return _bush; }
        public static int BushTris() { EnsureLoaded(); return _bushTris; }

        // ---- cheap far-detail oak card (10x tree-count pass) ----
        // 8 tris: 3 crossed alpha-cutout canopy quads + 2 trunk quads sharing
        // the same oak materials as the full trees. Used for the overflow
        // beyond a cell's full-mesh triangle budget and for distant LOD1
        // cells, so tree counts can scale without scaling vertex cost.
        static PineVariant _far;
        static int _farTris;

        public static PineVariant Far() { EnsureLoaded(); return _far; }
        public static int FarTris() { EnsureLoaded(); return _farTris; }

        static void AddQuad(List<Vector3> v, List<Vector2> uv, List<Vector3> n, List<int> t,
            float y0, float y1, float w, Quaternion rot)
        {
            int b = v.Count;
            Vector3 nrm = rot * Vector3.forward;
            v.Add(rot * new Vector3(-w * 0.5f, y0, 0f));
            v.Add(rot * new Vector3(w * 0.5f, y0, 0f));
            v.Add(rot * new Vector3(w * 0.5f, y1, 0f));
            v.Add(rot * new Vector3(-w * 0.5f, y1, 0f));
            uv.Add(new Vector2(0f, 0f)); uv.Add(new Vector2(1f, 0f));
            uv.Add(new Vector2(1f, 1f)); uv.Add(new Vector2(0f, 1f));
            for (int i = 0; i < 4; i++) n.Add(nrm);
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
            t.Add(b); t.Add(b + 2); t.Add(b + 3);
        }

        static void BuildFar()
        {
            var lv = new List<Vector3>(); var luv = new List<Vector2>(); var ln = new List<Vector3>(); var lt = new List<int>();
            var bv = new List<Vector3>(); var buv = new List<Vector2>(); var bn = new List<Vector3>(); var bt = new List<int>();
            // Trunk: two crossed narrow quads, lower half of the 1 m card.
            AddQuad(bv, buv, bn, bt, 0f, 0.55f, 0.05f, Quaternion.identity);
            AddQuad(bv, buv, bn, bt, 0f, 0.55f, 0.05f, Quaternion.Euler(0f, 90f, 0f));
            // Canopy: three crossed leaf quads covering the crown.
            for (int i = 0; i < 3; i++)
                AddQuad(lv, luv, ln, lt, 0.20f, 1f, 0.95f, Quaternion.Euler(0f, i * 60f, 0f));
            var leafMesh = new Mesh { name = "OakFarLeaves" };
            leafMesh.SetVertices(lv); leafMesh.SetUVs(0, luv); leafMesh.SetNormals(ln); leafMesh.SetTriangles(lt, 0);
            leafMesh.RecalculateBounds(); leafMesh.UploadMeshData(true);
            var barkMesh = new Mesh { name = "OakFarBark" };
            barkMesh.SetVertices(bv); barkMesh.SetUVs(0, buv); barkMesh.SetNormals(bn); barkMesh.SetTriangles(bt, 0);
            barkMesh.RecalculateBounds(); barkMesh.UploadMeshData(true);
            _far = new PineVariant
            {
                Parts = new[]
                {
                    new PinePart { Mesh = leafMesh, Materials = new[] { LeavesMat() } },
                    new PinePart { Mesh = barkMesh, Materials = new[] { BarkMat() } },
                },
                Height = 1f,
                Size = Vector3.one,
            };
            _farTris = lt.Count / 3 + bt.Count / 3;
        }
    }
}
