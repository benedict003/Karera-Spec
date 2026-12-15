using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>One species extracted from Low+poly+Nature+Pack+.obj.</summary>
    public class NatureSpecies
    {
        public string Key;
        public Mesh Detail;      // full low-poly pack mesh (indexed, vertex colours, base pivot)
        public Mesh Proxy;       // cheap far LOD proxy (5-16 tris, same dimensions/pivot)
        public Vector3[] DVerts, DNormals;
        public Color[] DColors;
        public int[] DTris;
        public Vector3[] PVerts, PNormals;
        public Color[] PColors;
        public int[] PTris;
        public float Height = 1f;
        public float Width = 1f;
        public int DetailTris;
        public int ProxyTris;
    }

    /// <summary>
    /// Loads the attached Low-poly Nature Pack OBJ (Resources/Data/nature_pack.txt)
    /// at runtime. The pack has no .mtl shipped, so each material name is baked
    /// to a low-poly palette colour in vertex colours and every species shares
    /// one double-sided Karera/Lite material. Meshes are base-pivoted and
    /// indexed (low memory); far proxies are tiny procedural stand-ins for the
    /// far LOD of the mountain vegetation chunks.
    /// </summary>
    public static class NaturePackFactory
    {
        static readonly Dictionary<string, NatureSpecies> _species = new Dictionary<string, NatureSpecies>();
        static bool _tried;
        static Material _mat;

        public static Material Mat()
        {
            if (_mat != null) return _mat;
            _mat = MatUtil.CreateLite(Color.white);
            _mat.name = "NaturePackVertexColor";
            if (_mat.HasProperty("_Cull")) _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mat.enableInstancing = true;
            return _mat;
        }

        public static NatureSpecies Get(string key)
        {
            Ensure();
            return _species.TryGetValue(key, out var s) ? s : null;
        }

        public static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            var ta = Resources.Load<TextAsset>("Data/nature_pack");
            if (ta == null)
            {
                Debug.LogWarning("NaturePackFactory: Resources/Data/nature_pack.txt missing - Malico nature pack disabled");
                return;
            }
            var parsed = ParseObj(ta.text);
            // key -> (source object name, proxy kind)
            Add(parsed, "pine", "Tree.001_Cylinder.002", "pine");
            Add(parsed, "cypress", "Tree_002_Cylinder.007", "cypress");
            Add(parsed, "columnar", "Tree_003_Cylinder.008", "columnar");
            Add(parsed, "broadleaf", "Tree.004_Cylinder.009", "broadleaf");
            Add(parsed, "dead", "Dead_tree_2_Cube.002", "dead");
            Add(parsed, "bigdead", "Dead_tree_1_Cube.003", "dead");
            Add(parsed, "bush1", "Bush_1_Icosphere.001", "bush");
            Add(parsed, "bush2", "Bush_2_Sphere", "bush");
            Add(parsed, "plant2", "Plant_2_Circle.003", null);
            Add(parsed, "rosette", "Plant_3_Plane.025", null);
            Add(parsed, "lowleaf", "Plant_1_Plane", null);
            Add(parsed, "flower", "BezierCurve", null);
            Add(parsed, "reeds", "Plane.006_Plane.009", null);
            Add(parsed, "grasstuft", "Plane.003_Plane.006", null);
            Add(parsed, "stone1", "Stone_3_Cube.001", "stone");
            Add(parsed, "stone2", "Stone_2_Sphere.005", "stone");
            Add(parsed, "stone3", "Stone_1_Sphere.006", "stone");
            Add(parsed, "mushroom1", "Mushroom_1_Cylinder.003", null);
            Add(parsed, "mushroom2", "Mushroom_2_Sphere.008", null);
            Add(parsed, "log", "Log_Cylinder", null);
            Add(parsed, "root", "Root__Cylinder.010", null);
            int n = 0, dt = 0, pt = 0;
            foreach (var s in _species.Values) { n++; dt += s.DetailTris; pt += s.ProxyTris; }
            Debug.Log($"NaturePackFactory: loaded {n} species from nature_pack ({dt} detail tris, {pt} proxy tris total)");
        }

        class RawTri { public int a, b, c; public string mat; }
        class RawObj
        {
            public string name;
            public readonly List<RawTri> tris = new List<RawTri>();
            public readonly HashSet<int> used = new HashSet<int>();
            public Vector3 min = new Vector3(1e9f, 1e9f, 1e9f);
            public Vector3 max = new Vector3(-1e9f, -1e9f, -1e9f);
        }

        static Dictionary<string, RawObj> ParseObj(string text)
        {
            var verts = new List<Vector3>(8192);
            var objs = new Dictionary<string, RawObj>();
            RawObj cur = null;
            string curMat = "";
            using (var sr = new System.IO.StringReader(text))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    if (line[0] == 'v' && line.Length > 1 && line[1] == ' ')
                    {
                        var p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 4)
                        {
                            float x = float.Parse(p[1], CultureInfo.InvariantCulture);
                            float y = float.Parse(p[2], CultureInfo.InvariantCulture);
                            float z = float.Parse(p[3], CultureInfo.InvariantCulture);
                            // OBJ is right-handed; convert to Unity left-handed (mirror X).
                            verts.Add(new Vector3(-x, y, z));
                        }
                    }
                    else if (line[0] == 'o' && line.Length > 1 && line[1] == ' ' ||
                             line[0] == 'g' && line.Length > 1 && line[1] == ' ')
                    {
                        string nm = line.Substring(2).Trim();
                        if (!objs.TryGetValue(nm, out cur))
                        {
                            cur = new RawObj { name = nm };
                            objs[nm] = cur;
                        }
                    }
                    else if (line.StartsWith("usemtl "))
                    {
                        curMat = line.Substring(7).Trim();
                    }
                    else if (line[0] == 'f' && line.Length > 1 && line[1] == ' ' && cur != null)
                    {
                        var tok = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tok.Length < 4) continue;
                        int n = tok.Length - 1;
                        int[] idx = new int[n];
                        for (int i = 0; i < n; i++)
                        {
                            string t = tok[i + 1];
                            int sl = t.IndexOf('/');
                            int vi = int.Parse(sl >= 0 ? t.Substring(0, sl) : t, CultureInfo.InvariantCulture);
                            if (vi < 0) vi = verts.Count + vi; else vi -= 1;
                            idx[i] = vi;
                            if (vi >= 0 && vi < verts.Count)
                            {
                                Vector3 v = verts[vi];
                                if (v.x < cur.min.x) cur.min.x = v.x; if (v.x > cur.max.x) cur.max.x = v.x;
                                if (v.y < cur.min.y) cur.min.y = v.y; if (v.y > cur.max.y) cur.max.y = v.y;
                                if (v.z < cur.min.z) cur.min.z = v.z; if (v.z > cur.max.z) cur.max.z = v.z;
                            }
                        }
                        for (int i = 1; i + 1 < n; i++)
                        {
                            // Mirroring X reverses winding; swap to keep outward faces.
                            cur.tris.Add(new RawTri { a = idx[0], b = idx[i + 1], c = idx[i], mat = curMat });
                            cur.used.Add(idx[0]); cur.used.Add(idx[i]); cur.used.Add(idx[i + 1]);
                        }
                    }
                }
            }
            // stash vertices on a pseudo object via static field table
            _parsedVerts = verts;
            return objs;
        }

        static List<Vector3> _parsedVerts;

        static Color MatColor(string mat)
        {
            switch (mat)
            {
                case "Tree_brown": return new Color(0.32f, 0.21f, 0.12f);
                case "Material.Tree_brown_2": return new Color(0.26f, 0.17f, 0.10f);
                case "green_1": return new Color(0.23f, 0.45f, 0.15f);
                case "Material.00Green_3": return new Color(0.14f, 0.35f, 0.12f);
                case "Material.003": return new Color(0.19f, 0.41f, 0.14f);
                case "Green_Gradeint_6": return new Color(0.26f, 0.52f, 0.16f);
                case "Material.010": return new Color(0.15f, 0.37f, 0.13f);
                case "Stone_2": return new Color(0.50f, 0.50f, 0.52f);
                case "Matstone_1": return new Color(0.43f, 0.44f, 0.46f);
                case "Mushroom_trunk_": return new Color(0.83f, 0.77f, 0.64f);
                case "Material.009": return new Color(0.78f, 0.18f, 0.14f);
                case "Material.006": return new Color(0.93f, 0.91f, 0.87f);
                default: return new Color(0.42f, 0.50f, 0.28f);
            }
        }

        static bool IsBrownMat(string mat)
        {
            return mat != null && mat.IndexOf("brown", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static void Add(Dictionary<string, RawObj> parsed, string key, string objName, string proxyKind)
        {
            if (!parsed.TryGetValue(objName, out var od))
            {
                Debug.LogWarning($"NaturePackFactory: object '{objName}' not found for {key}");
                return;
            }
            var allV = _parsedVerts;
            Vector3 pivot = new Vector3((od.min.x + od.max.x) * 0.5f, od.min.y, (od.min.z + od.max.z) * 0.5f);
            Vector3 size = od.max - od.min;
            float height = Mathf.Max(size.y, 0.05f);

            // Signed volume decides whether the mirrored winding is outward.
            double vol = 0.0;
            foreach (var t in od.tris)
            {
                Vector3 a = allV[t.a] - pivot, b = allV[t.b] - pivot, c = allV[t.c] - pivot;
                vol += Vector3.Dot(a, Vector3.Cross(b, c));
            }
            bool flip = vol < 0.0;

            var outV = new List<Vector3>();
            var outC = new List<Color>();
            var outT = new List<int>();
            var vmap = new Dictionary<long, int>();
            var matIds = new Dictionary<string, int>();
            var matColors = new List<Color>();
            var matBrown = new List<bool>();
            int nextMat = 0;
            void Tri(int a, int b, int c, string mat)
            {
                if (!matIds.TryGetValue(mat, out int mid))
                {
                    mid = nextMat++; matIds[mat] = mid;
                    matColors.Add(MatColor(mat));
                    matBrown.Add(IsBrownMat(mat));
                }
                int GetV(int vi)
                {
                    long key2 = ((long)vi << 20) | (uint)mid;
                    if (vmap.TryGetValue(key2, out int existing)) return existing;
                    Vector3 p = allV[vi] - pivot;
                    float hf = Mathf.Clamp01(p.y / height);
                    float grad = matBrown[mid] ? (0.86f + 0.16f * hf) : (0.78f + 0.30f * hf);
                    float hsh = Mathf.Sin(vi * 12.9898f + mid * 78.233f) * 43758.5453f;
                    float var = 0.96f + 0.08f * (hsh - Mathf.Floor(hsh));
                    Color c0 = matColors[mid] * (grad * var);
                    c0.a = 1f;
                    outV.Add(p); outC.Add(c0);
                    vmap[key2] = outV.Count - 1;
                    return outV.Count - 1;
                }
                int ia = GetV(a), ib = GetV(b), ic = GetV(c);
                if (flip) { int tmp = ib; ib = ic; ic = tmp; }
                outT.Add(ia); outT.Add(ib); outT.Add(ic);
            }
            foreach (var t in od.tris) Tri(t.a, t.b, t.c, t.mat);

            var mesh = new Mesh { name = "Nature_" + key };
            if (outV.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(outV);
            mesh.SetColors(outC);
            mesh.SetTriangles(outT, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var sp = new NatureSpecies
            {
                Key = key,
                Detail = mesh,
                DVerts = outV.ToArray(),
                DNormals = mesh.normals,
                DColors = outC.ToArray(),
                DTris = outT.ToArray(),
                Height = height,
                Width = Mathf.Max(size.x, size.z),
                DetailTris = outT.Count / 3,
            };

            // Proxy palette (from the detail mesh's dominant colours).
            Color leaf = new Color(0.27f, 0.50f, 0.17f);
            Color leafLight = new Color(0.33f, 0.58f, 0.20f);
            Color leafDark = new Color(0.15f, 0.34f, 0.13f);
            Color trunk = new Color(0.32f, 0.21f, 0.12f);
            Vector3[] pv = null, pn = null; Color[] pc = null; int[] pt = null;
            if (proxyKind != null) sp.Proxy = BuildProxy(proxyKind, key, height, Mathf.Max(size.x, size.z), leaf, leafLight, leafDark, trunk, out pv, out pn, out pc, out pt);
            if (sp.Proxy != null)
            {
                sp.PVerts = pv; sp.PNormals = pn; sp.PColors = pc; sp.PTris = pt;
                sp.ProxyTris = pt.Length / 3;
            }
            _species[key] = sp;
        }

        class ProxyMesh
        {
            public readonly List<Vector3> V = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Color> C = new List<Color>();
            public readonly List<int> T = new List<int>();

            public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, Color ca, Color cb, Color cc)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-10f) return;
                if (Vector3.Dot(n, outward) < 0f) { var tmp = b; b = c; c = tmp; var tc = cb; cb = cc; cc = tc; n = -n; }
                n.Normalize();
                int i = V.Count;
                V.Add(a); V.Add(b); V.Add(c);
                N.Add(n); N.Add(n); N.Add(n);
                C.Add(ca); C.Add(cb); C.Add(cc);
                T.Add(i); T.Add(i + 1); T.Add(i + 2);
            }

            public void Blob(Vector3 center, float rx, float rz, float halfH, Color low, Color high)
            {
                Vector3 top = center + Vector3.up * halfH, bot = center - Vector3.up * halfH;
                Vector3[] ring = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    float a = k * Mathf.PI * 0.5f + 0.4f;
                    ring[k] = center + new Vector3(Mathf.Cos(a) * rx, 0f, Mathf.Sin(a) * rz);
                }
                for (int k = 0; k < 4; k++)
                {
                    Vector3 r0 = ring[k], r1 = ring[(k + 1) % 4];
                    Vector3 mid = (r0 + r1 + top) / 3f;
                    Tri(r0, r1, top, mid - center, low, low, high);
                    mid = (r0 + r1 + bot) / 3f;
                    Tri(r0, r1, bot, mid - center, low, low, low * 0.82f);
                }
            }

            public void Cone(Vector3 baseC, float radius, float apexY, int sides, Color low, Color high)
            {
                Vector3 apex = new Vector3(baseC.x, apexY, baseC.z);
                for (int k = 0; k < sides; k++)
                {
                    float a0 = k * Mathf.PI * 2f / sides, a1 = (k + 1) * Mathf.PI * 2f / sides;
                    Vector3 p0 = baseC + new Vector3(Mathf.Cos(a0) * radius, 0f, Mathf.Sin(a0) * radius);
                    Vector3 p1 = baseC + new Vector3(Mathf.Cos(a1) * radius, 0f, Mathf.Sin(a1) * radius);
                    Vector3 mid = (p0 + p1 + apex) / 3f;
                    Vector3 outward = new Vector3(mid.x - baseC.x, 0.25f * radius, mid.z - baseC.z);
                    Tri(p0, p1, apex, outward, low, low, high);
                }
            }

            public void Prism(Vector3 baseC, float rBot, float rTop, float topY, int sides, Color low, Color high)
            {
                for (int k = 0; k < sides; k++)
                {
                    float a0 = k * Mathf.PI * 2f / sides, a1 = (k + 1) * Mathf.PI * 2f / sides;
                    Vector3 b0 = baseC + new Vector3(Mathf.Cos(a0) * rBot, 0f, Mathf.Sin(a0) * rBot);
                    Vector3 b1 = baseC + new Vector3(Mathf.Cos(a1) * rBot, 0f, Mathf.Sin(a1) * rBot);
                    Vector3 t0 = baseC + new Vector3(Mathf.Cos(a0) * rTop, topY, Mathf.Sin(a0) * rTop);
                    Vector3 t1 = baseC + new Vector3(Mathf.Cos(a1) * rTop, topY, Mathf.Sin(a1) * rTop);
                    Vector3 outward = new Vector3(Mathf.Cos((a0 + a1) * 0.5f), 0f, Mathf.Sin((a0 + a1) * 0.5f));
                    Tri(b0, b1, t1, outward, low, low, high);
                    Tri(b0, t1, t0, outward, low, high, high);
                }
            }

            public Mesh ToMesh(string name, out Vector3[] vs, out Vector3[] ns, out Color[] cs, out int[] ts)
            {
                vs = V.ToArray(); ns = N.ToArray(); cs = C.ToArray(); ts = T.ToArray();
                var m = new Mesh { name = name };
                m.SetVertices(V); m.SetNormals(N); m.SetColors(C); m.SetTriangles(T, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        static Mesh BuildProxy(string kind, string key, float H, float W, Color leaf, Color leafLight, Color leafDark, Color trunk,
                               out Vector3[] pv, out Vector3[] pn, out Color[] pc, out int[] pt)
        {
            pv = null; pn = null; pc = null; pt = null;
            var pm = new ProxyMesh();
            float R = Mathf.Max(W * 0.5f, 0.2f);
            switch (kind)
            {
                case "pine":
                    pm.Prism(Vector3.zero, R * 0.10f, R * 0.07f, H * 0.16f, 3, trunk, trunk);
                    pm.Cone(new Vector3(0f, H * 0.08f, 0f), R * 0.78f, H * 0.64f, 5, leafDark, leaf);
                    pm.Cone(new Vector3(0f, H * 0.39f, 0f), R * 0.56f, H * 1.00f, 5, leaf, leafLight);
                    break;
                case "cypress":
                    pm.Prism(Vector3.zero, R * 0.34f, R * 0.24f, H * 0.12f, 3, trunk, trunk);
                    pm.Cone(new Vector3(0f, H * 0.05f, 0f), R * 0.72f, H * 1.00f, 5, leafDark, leafLight);
                    break;
                case "columnar":
                    pm.Prism(Vector3.zero, R * 0.30f, R * 0.22f, H * 0.28f, 3, trunk, trunk);
                    pm.Cone(new Vector3(0f, H * 0.14f, 0f), R * 0.66f, H * 0.46f, 4, leafDark, leaf);
                    pm.Cone(new Vector3(0f, H * 0.40f, 0f), R * 0.64f, H * 1.00f, 4, leaf, leafLight);
                    break;
                case "broadleaf":
                    pm.Prism(Vector3.zero, R * 0.13f, R * 0.09f, H * 0.46f, 4, trunk * 0.9f, trunk);
                    pm.Blob(new Vector3(0f, H * 0.67f, 0f), R * 0.88f, R * 0.88f, H * 0.34f, leafDark, leafLight);
                    break;
                case "dead":
                    pm.Prism(Vector3.zero, R * 0.10f, R * 0.04f, H * 0.88f, 3, trunk * 0.85f, trunk);
                    // two crossed branch cards
                    pm.Tri(new Vector3(-R * 0.5f, H * 0.55f, 0f), new Vector3(R * 0.5f, H * 0.78f, 0f), new Vector3(0f, H * 0.70f, 0f), Vector3.forward, trunk, trunk, trunk);
                    pm.Tri(new Vector3(0f, H * 0.55f, -R * 0.4f), new Vector3(0f, H * 0.78f, R * 0.4f), new Vector3(0f, H * 0.68f, 0f), Vector3.right, trunk, trunk, trunk);
                    break;
                case "bush":
                    pm.Blob(new Vector3(0f, H * 0.48f, 0f), R, R, H * 0.48f, leafDark, leafLight);
                    break;
                case "stone":
                    pm.Blob(new Vector3(0f, H * 0.48f, 0f), R, R, H * 0.48f, new Color(0.36f, 0.37f, 0.39f), new Color(0.55f, 0.56f, 0.58f));
                    break;
                default:
                    return null;
            }
            return pm.ToMesh("NatureProxy_" + key, out pv, out pn, out pc, out pt);
        }
    }
}
