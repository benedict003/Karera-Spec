using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>One shared-mesh part of a pine (model variants: the whole tree in
    /// one mesh with foliage+bark submeshes; procedural fallback: trunk/foliage).</summary>
    public class PinePart
    {
        public Mesh Mesh;
        public Material[] Materials;
    }

    public class PineVariant
    {
        public PinePart[] Parts;
        public float Height = 7f;
        public Vector3 Size; // normalized native bounds (houses/buildings/banana; zero for pines)
    }

    /// <summary>
    /// Pine trees for TrackBuilder. Primary source is the low-poly pine
    /// selection from the Low-Poly Tree Collection (Resources/Models/pine.fbx,
    /// 15 conical pine variants, ~200-500 tris each, pivot at base, palette
    /// texture bound by material name) — all trees share those meshes/materials.
    /// Falls back to the procedural tiered pines if the model can't be loaded.
    /// </summary>
    public static class PineTreeFactory
    {
        static PineVariant[] _variants;

        public static PineVariant[] GetVariants()
        {
            if (_variants != null) return _variants;
            var model = LoadModelVariants();
            if (model != null && model.Length > 0)
            {
                _variants = model;
                return _variants;
            }
            Debug.LogWarning("PineTreeFactory: pine model not found, using procedural pines");
            _variants = new[]
            {
                BuildVariant(11, 6.2f, 7, 1.9f),
                BuildVariant(47, 5.2f, 6, 1.6f),
                BuildVariant(83, 7.0f, 8, 2.1f),
            };
            return _variants;
        }

        static PineVariant[] LoadModelVariants()
        {
            var prefab = Resources.Load<GameObject>("Models/pine");
            if (prefab == null) return null;
            // The FBX references textures by absolute path (not embedded), which Unity
            // can't resolve — bind the shipped texture assets explicitly by material name.
            var tex = new Dictionary<string, Texture2D>();
            foreach (var key in new[] { "needle", "needle2", "needle3", "cap", "bark", "color_1024x1024" })
            {
                var t = Resources.Load<Texture2D>($"Models/{key}");
                if (t != null)
                {
                    t.filterMode = FilterMode.Trilinear; // softer leaf edges at glancing angles
                    tex[key] = t;
                }
            }
            if (tex.TryGetValue("bark", out var barkTex))
                barkTex.wrapMode = TextureWrapMode.Repeat; // bark UVs tile
            var fixedMats = new HashSet<Material>();
            var list = new List<PineVariant>();
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                var rend = mf.GetComponent<MeshRenderer>();
                if (rend == null || mf.sharedMesh == null) continue;
                var mats = rend.sharedMaterials;
                foreach (var m in mats) FixMaterial(m, fixedMats, tex);
                list.Add(new PineVariant
                {
                    Height = Mathf.Max(mf.sharedMesh.bounds.size.y, 1f),
                    Parts = new[] { new PinePart { Mesh = mf.sharedMesh, Materials = mats } },
                });
            }
            if (list.Count > 0)
                Debug.Log($"PineTreeFactory: loaded {list.Count} pine variants ({list[0].Parts[0].Mesh.vertexCount} verts first mesh, shared)");
            return list.Count > 0 ? list.ToArray() : null;
        }

        static void FixMaterial(Material m, HashSet<Material> seen, Dictionary<string, Texture2D> tex)
        {
            if (m == null || !seen.Add(m)) return;
            m.enableInstancing = true; // perf: hundreds of trees, one batch state
            string n = m.name;
            Texture2D t = null;
            bool alphaClip = false;
            if (n.IndexOf("tree_color") >= 0)
            {
                // Low-poly collection: single palette texture, opaque flat-shaded geometry.
                if (tex.TryGetValue("color_1024x1024", out var tc) && tc != null) MatUtil.SetMainTex(m, tc);
                return;
            }
            if (n.IndexOf("Needle3") >= 0) { t = tex.TryGetValue("needle3", out var v3) ? v3 : null; alphaClip = true; }
            else if (n.IndexOf("Needle2") >= 0) { t = tex.TryGetValue("needle2", out var v2) ? v2 : null; alphaClip = true; }
            else if (n.IndexOf("Needle") >= 0 || n.IndexOf("Foliage") >= 0) { t = tex.TryGetValue("needle", out var v1) ? v1 : null; alphaClip = true; }
            else if (n.IndexOf("Cap") >= 0) { t = tex.TryGetValue("cap", out var vc) ? vc : null; alphaClip = true; }
            else if (n.IndexOf("Bark") >= 0) { t = tex.TryGetValue("bark", out var vb) ? vb : null; }
            if (t != null) MatUtil.SetMainTex(m, t);
            if (alphaClip)
            {
                m.EnableKeyword("_ALPHATEST_ON");
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.25f); // keep the feathered alpha fringe
                m.renderQueue = 2450;
                if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            }
        }

        static Mesh BuildMesh(string name, List<Vector3> verts)
        {
            var idx = new List<int>(verts.Count);
            for (int i = 0; i < verts.Count; i++) idx.Add(i);
            var m = new Mesh { name = name };
            m.SetVertices(verts);
            m.SetTriangles(idx, 0);
            m.RecalculateNormals(); // flat facets (verts duplicated per triangle)
            return m;
        }

        static void Tri(List<Vector3> v, Vector3 a, Vector3 b, Vector3 c) { v.Add(a); v.Add(b); v.Add(c); }

        static void Quad(List<Vector3> v, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            Tri(v, a, b, c);
            Tri(v, a, c, d);
        }

        static void AddBranch(List<Vector3> trunk, Vector3 start, Vector3 end, float r0, float r1)
        {
            Vector3 axis = (end - start).normalized;
            Vector3 side1 = Vector3.Cross(axis, Vector3.up);
            if (side1.sqrMagnitude < 0.01f) side1 = Vector3.Cross(axis, Vector3.right);
            side1.Normalize();
            Vector3 side2 = Vector3.Cross(axis, side1).normalized;
            Vector3[] dirs = { side1, side2, -side1, -side2 };
            for (int k = 0; k < 4; k++)
            {
                int k2 = (k + 1) % 4;
                Quad(trunk,
                    start + dirs[k] * r0, start + dirs[k2] * r0,
                    end + dirs[k2] * r1, end + dirs[k] * r1);
            }
        }

        static PineVariant BuildVariant(int seed, float height, int tiers, float maxRadius)
        {
            var rng = new System.Random(seed);
            var trunk = new List<Vector3>();
            var fol = new List<Vector3>();
            float trunkH = height * 0.62f;
            float bendPhase = seed * 0.37f;

            Vector3 Bend(float t)
            {
                return new Vector3(
                    Mathf.Sin(t * 1.6f + bendPhase) * 0.14f * t,
                    trunkH * t,
                    Mathf.Cos(t * 1.3f + bendPhase) * 0.08f * t);
            }

            // Tapered trunk with a slight bend.
            const int radial = 7;
            const int rings = 4;
            for (int r = 0; r < rings; r++)
            {
                float t0 = (float)r / rings, t1 = (float)(r + 1) / rings;
                float rad0 = Mathf.Lerp(0.17f, 0.05f, t0) * (height / 6f);
                float rad1 = Mathf.Lerp(0.17f, 0.05f, t1) * (height / 6f);
                Vector3 c0 = Bend(t0), c1 = Bend(t1);
                for (int j = 0; j < radial; j++)
                {
                    float a0 = j * Mathf.PI * 2f / radial;
                    float a1 = (j + 1) * Mathf.PI * 2f / radial;
                    Vector3 p00 = c0 + new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)) * rad0;
                    Vector3 p01 = c0 + new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)) * rad0;
                    Vector3 p10 = c1 + new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a1)) * rad1;
                    Vector3 p11 = c1 + new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)) * rad1;
                    Quad(trunk, p00, p10, p11, p01);
                }
            }

            // Foliage tiers with jagged rims + brown branch sticks.
            const int segs = 13;
            var lastTopRing = new List<Vector3>();
            float tierH = height * 0.16f;
            for (int t = 0; t < tiers; t++)
            {
                float tf = tiers == 1 ? 0f : t / (float)(tiers - 1);
                float tierY = trunkH * (0.34f + 0.60f * tf);
                float tierR = Mathf.Lerp(maxRadius, 0.38f, tf);
                Vector3 centreBase = Bend(tierY / trunkH);

                // Branch sticks radiating from the trunk under this tier.
                for (int b = 0; b < 6; b++)
                {
                    float ang = b * Mathf.PI * 2f / 6f + (float)rng.NextDouble() * 0.5f;
                    Vector3 end = centreBase + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (tierR * 0.92f);
                    end.y = tierY - 0.18f;
                    AddBranch(trunk, centreBase + new Vector3(0f, 0.05f, 0f), end, 0.045f, 0.015f);
                }

                var bot = new List<Vector3>();
                var top = new List<Vector3>();
                var inner = new List<Vector3>();
                for (int j = 0; j < segs; j++)
                {
                    float ang = j * Mathf.PI * 2f / segs;
                    float jag = (j % 2 == 0 ? 0.86f : 1.10f) * (0.92f + (float)rng.NextDouble() * 0.16f);
                    float br = tierR * jag;
                    bot.Add(centreBase + new Vector3(Mathf.Cos(ang) * br, (float)rng.NextDouble() * 0.10f - 0.05f, Mathf.Sin(ang) * br));
                    float angT = ang + Mathf.PI / segs;
                    float tr2 = tierR * 0.40f * (0.9f + (float)rng.NextDouble() * 0.2f);
                    top.Add(centreBase + new Vector3(Mathf.Cos(angT) * tr2, tierH, Mathf.Sin(angT) * tr2));
                    inner.Add(centreBase + new Vector3(Mathf.Cos(ang) * br * 0.5f, -0.14f, Mathf.Sin(ang) * br * 0.5f));
                }
                for (int j = 0; j < segs; j++)
                {
                    int j1 = (j + 1) % segs;
                    Quad(fol, bot[j], top[j], top[j1], bot[j1]);       // outer skirt, outward-facing
                    Quad(fol, bot[j], inner[j], inner[j1], bot[j1]);  // underside
                }
                lastTopRing = top;
            }

            // Apex cone to the tip.
            Vector3 tip = Bend(1f) + new Vector3(0f, height - trunkH, 0f);
            for (int j = 0; j < segs; j++)
            {
                int j1 = (j + 1) % segs;
                Tri(fol, lastTopRing[j], tip, lastTopRing[j1]);
            }

            var trunkMat = MatUtil.Create(new Color(0.38f, 0.27f, 0.18f), 0f, 0.4f);
            var leafMat = MatUtil.Create(new Color(0.22f, 0.46f, 0.21f), 0f, 0.5f);
            trunkMat.enableInstancing = true;
            leafMat.enableInstancing = true;
            return new PineVariant
            {
                Height = height,
                Parts = new[]
                {
                    new PinePart { Mesh = BuildMesh($"PineTrunk{seed}", trunk), Materials = new[] { trunkMat } },
                    new PinePart { Mesh = BuildMesh($"PineFoliage{seed}", fol), Materials = new[] { leafMat } },
                },
            };
        }
    }
}
