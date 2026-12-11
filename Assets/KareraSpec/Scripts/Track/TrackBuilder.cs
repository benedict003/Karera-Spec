using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    public struct TrackFrame
    {
        public Vector3 Position;
        public Vector3 Forward;   // unit, XZ dominant, includes slope in Y via LookRotation use
        public Vector3 ForwardXZ; // unit XZ forward (sin h, 0, cos h)
        public Vector3 Right;     // unit XZ right (cos h, 0, -sin h)
        public float HeadingRad;
        public float Curvature;
        public float HalfWidth;
        public float Slope;       // rise/run along track
    }

    /// <summary>
    /// Distance-indexed track profile. Direct port of shared/src/track.ts
    /// buildProfile/frameAt: centripetal Catmull-Rom (alpha=0.5) through the
    /// control points, resampled at ~1 m, curvature box-blurred (radius 6).
    /// </summary>
    public class TrackProfile
    {
        public TrackDef Def;
        public float Length;
        public int Count;
        public float Ds;
        public Vector3[] Points;
        public float[] HalfWidth;
        public float[] Curvature;
        public float[] Heading;
        public float MinX, MaxX, MinZ, MaxZ, MinY, MaxY;

        public float Wrap(float s)
        {
            if (!float.IsFinite(s) || Length <= 0f) return 0f;
            float m = s % Length;
            return m < 0f ? m + Length : m;
        }

        (Vector3 pos, float heading, float curv, float hw) Sample(float s)
        {
            float u = Wrap(s) / Ds;
            int i0 = Mathf.FloorToInt(u);
            float f = u - i0;
            i0 = ((i0 % Count) + Count) % Count;
            int i1 = (i0 + 1) % Count;
            float h0 = Heading[i0], h1 = Heading[i1];
            float dh = WrapAngle(h1 - h0);
            return (
                Vector3.Lerp(Points[i0], Points[i1], f),
                h0 + dh * f,
                Mathf.Lerp(Curvature[i0], Curvature[i1], f),
                Mathf.Lerp(HalfWidth[i0], HalfWidth[i1], f));
        }

        public TrackFrame FrameAt(float s)
        {
            var (pos, heading, curv, hw) = Sample(s);
            var ahead = Sample(s + 5f).pos;
            var behind = Sample(s - 5f).pos;
            return new TrackFrame
            {
                Position = pos,
                ForwardXZ = new Vector3(Mathf.Sin(heading), 0f, Mathf.Cos(heading)),
                Right = new Vector3(Mathf.Cos(heading), 0f, -Mathf.Sin(heading)),
                Forward = Vector3.Normalize(new Vector3(Mathf.Sin(heading), (ahead.y - behind.y) / 10f, Mathf.Cos(heading))),
                HeadingRad = heading,
                Curvature = curv,
                HalfWidth = hw,
                Slope = (ahead.y - behind.y) / 10f,
            };
        }

        /// <summary>Closest centreline distance/lateral offset to a world position, searching around a hint.</summary>
        public void ClosestS(Vector3 worldPos, float hintS, out float s, out float lateral)
        {
            int centre = Mathf.RoundToInt(Wrap(hintS) / Ds);
            float bestD = float.MaxValue;
            int bestIdx = centre;
            for (int k = -90; k <= 90; k++)
            {
                int idx = ((centre + k) % Count + Count) % Count;
                float d = (Points[idx] - worldPos).sqrMagnitude;
                if (d < bestD) { bestD = d; bestIdx = idx; }
            }
            float baseS = bestIdx * Ds;
            float bestS = baseS;
            bestD = float.MaxValue;
            for (int k = -10; k <= 10; k++)
            {
                float cand = baseS + k * 0.1f;
                float d = (FrameAt(cand).Position - worldPos).sqrMagnitude;
                if (d < bestD) { bestD = d; bestS = cand; }
            }
            s = Wrap(bestS);
            var fr = FrameAt(s);
            lateral = Vector3.Dot(fr.Right, worldPos - fr.Position);
        }

        static float WrapAngle(float a)
        {
            while (a > Mathf.PI) a -= Mathf.PI * 2f;
            while (a < -Mathf.PI) a += Mathf.PI * 2f;
            return a;
        }

        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            const float alpha = 0.5f;
            const float EPS = 1e-6f;
            float t0 = 0f;
            float t1 = t0 + Mathf.Pow(Mathf.Max(p0.DistanceTo(p1), EPS), alpha);
            float t2 = t1 + Mathf.Pow(Mathf.Max(p1.DistanceTo(p2), EPS), alpha);
            float t3 = t2 + Mathf.Pow(Mathf.Max(p2.DistanceTo(p3), EPS), alpha);
            float tt = t1 + (t2 - t1) * t;
            Vector3 a1 = Vector3.Lerp(p0, p1, (tt - t0) / Mathf.Max(t1 - t0, EPS));
            Vector3 a2 = Vector3.Lerp(p1, p2, (tt - t1) / Mathf.Max(t2 - t1, EPS));
            Vector3 a3 = Vector3.Lerp(p2, p3, (tt - t2) / Mathf.Max(t3 - t2, EPS));
            Vector3 b1 = Vector3.Lerp(a1, a2, (tt - t0) / Mathf.Max(t2 - t0, EPS));
            Vector3 b2 = Vector3.Lerp(a2, a3, (tt - t1) / Mathf.Max(t3 - t1, EPS));
            return Vector3.Lerp(b1, b2, (tt - t1) / Mathf.Max(t2 - t1, EPS));
        }

        public static TrackProfile Build(TrackDef def)
        {
            var prof = new TrackProfile { Def = def };
            var pts = def.points;
            int n = pts.Length;
            var cp = new Vector3[n];
            for (int i = 0; i < n; i++) cp[i] = new Vector3(pts[i].x, pts[i].elevation, pts[i].z);

            const int SPS = 64;
            var dense = new List<Vector3>(n * SPS);
            var denseW = new List<float>(n * SPS);
            for (int i = 0; i < n; i++)
            {
                Vector3 p0 = cp[(i - 1 + n) % n], p1 = cp[i], p2 = cp[(i + 1) % n], p3 = cp[(i + 2) % n];
                float w1 = pts[i].widthScale, w2 = pts[(i + 1) % n].widthScale;
                for (int k = 0; k < SPS; k++)
                {
                    float t = (float)k / SPS;
                    dense.Add(CatmullRom(p0, p1, p2, p3, t));
                    denseW.Add(w1 + (w2 - w1) * t);
                }
            }
            int m = dense.Count;
            var cum = new double[m + 1];
            for (int i = 0; i < m; i++) cum[i + 1] = cum[i] + dense[i].DistanceTo(dense[(i + 1) % m]);
            float length = (float)cum[m];
            int count = Mathf.Max(64, Mathf.RoundToInt(length));
            float ds = length / count;
            var xs = new Vector3[count];
            var ws = new float[count];
            int cursor = 0;
            for (int i = 0; i < count; i++)
            {
                float target = i * ds;
                while (cursor < m - 1 && cum[cursor + 1] < target) cursor++;
                double segLen = cum[cursor + 1] - cum[cursor];
                float t = segLen > 1e-6 ? (float)((target - cum[cursor]) / segLen) : 0f;
                xs[i] = Vector3.Lerp(dense[cursor], dense[(cursor + 1) % m], t);
                ws[i] = Mathf.Lerp(denseW[cursor], denseW[(cursor + 1) % m], t);
            }
            var heading = new float[count];
            var hw = new float[count];
            for (int i = 0; i < count; i++)
            {
                int nxt = (i + 1) % count;
                heading[i] = Mathf.Atan2(xs[nxt].x - xs[i].x, xs[nxt].z - xs[i].z);
                hw[i] = def.halfWidth * ws[i];
            }
            var curvRaw = new float[count];
            for (int i = 0; i < count; i++) curvRaw[i] = WrapAngle(heading[(i + 1) % count] - heading[i]) / ds;
            var curv = new float[count];
            const int R = 6;
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = -R; k <= R; k++) sum += curvRaw[((i + k) % count + count) % count];
                curv[i] = sum / (2 * R + 1);
            }
            prof.Length = length; prof.Count = count; prof.Ds = ds;
            prof.Points = xs; prof.HalfWidth = hw; prof.Curvature = curv; prof.Heading = heading;
            prof.MinX = float.MaxValue; prof.MaxX = float.MinValue;
            prof.MinZ = float.MaxValue; prof.MaxZ = float.MinValue;
            prof.MinY = float.MaxValue; prof.MaxY = float.MinValue;
            foreach (var v in xs)
            {
                prof.MinX = Mathf.Min(prof.MinX, v.x); prof.MaxX = Mathf.Max(prof.MaxX, v.x);
                prof.MinZ = Mathf.Min(prof.MinZ, v.z); prof.MaxZ = Mathf.Max(prof.MaxZ, v.z);
                prof.MinY = Mathf.Min(prof.MinY, v.y); prof.MaxY = Mathf.Max(prof.MaxY, v.y);
            }
            return prof;
        }
    }

    static class V3Ext
    {
        public static float DistanceTo(this Vector3 a, Vector3 b) => Vector3.Distance(a, b);
    }

    /// <summary>Builds the drivable road mesh (with colliders), kerbs, rails, ground, props and start line from a TrackProfile.</summary>
    public class TrackBuilder : MonoBehaviour
    {
        public TrackProfile Profile { get; private set; }
        public GameObject Root { get; private set; }
        readonly List<Material> _mats = new List<Material>();

        Material Mat(Color c, bool doubleSided = false)
        {
            var m = MatUtil.Create(c, 0f, 0.5f);
            if (doubleSided && m.HasProperty("_Cull")) m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mats.Add(m);
            return m;
        }

        public void SetVisible(bool v) { if (Root != null) Root.SetActive(v); }

        public TrackProfile BuildTrack(TrackDef def)
        {
            Profile = TrackProfile.Build(def);
            if (Root != null) Destroy(Root);
            foreach (var m in _mats) if (m != null) Destroy(m);
            _mats.Clear();
            Root = new GameObject($"Track_{def.id}");
            Root.transform.SetParent(transform, false);
            var pal = def.palette ?? new PaletteDef();
            BuildGround(pal);
            BuildRoad(pal);
            BuildKerbsAndLines(pal);
            BuildRails(def, pal);
            BuildPitLane(def);
            BuildStartLine(def, pal);
            BuildProps(def, pal);
            Debug.Log($"TrackBuilder: {def.id} length={Profile.Length:0} m samples={Profile.Count}");
            return Profile;
        }

        Vector3 P(TrackFrame f, float offsetTimesHw, float yOff)
        {
            return f.Position + f.Right * (offsetTimesHw * f.HalfWidth) + Vector3.up * yOff;
        }

        // Quad corners in perimeter order p0(Ai) p1(Anext) p2(Bnext) p3(Bi) -> upward normal.
        static void Quad(List<Vector3> v, List<int> t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            int b = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
            t.Add(b); t.Add(b + 2); t.Add(b + 3);
        }

        GameObject MeshObj(string name, List<Vector3> verts, List<int> tris, Material mat, bool collider)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            var go = new GameObject(name);
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (collider) go.AddComponent<MeshCollider>().sharedMesh = mesh;
            return go;
        }

        void BuildGround(PaletteDef pal)
        {
            float cx = (Profile.MinX + Profile.MaxX) / 2f, cz = (Profile.MinZ + Profile.MaxZ) / 2f;
            float sx = (Profile.MaxX - Profile.MinX) + 260f, sz = (Profile.MaxZ - Profile.MinZ) + 260f;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.SetParent(Root.transform, false);
            ground.transform.position = new Vector3(cx, Profile.MinY - 0.45f, cz);
            ground.transform.localScale = new Vector3(sx / 10f, 1f, sz / 10f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = Mat(pal.Ground());
            // Skirts from road edges down toward the ground so elevated sections don't float.
            var v = new List<Vector3>(); var t = new List<int>();
            float skirtMatY = Profile.MinY - 0.4f;
            int n = Mathf.CeilToInt(Profile.Length / 4f);
            for (int i = 0; i < n; i++)
            {
                var f0 = Profile.FrameAt(i * 4f);
                var f1 = Profile.FrameAt((i + 1) * 4f);
                foreach (float side in new[] { -1f, 1f })
                {
                    var a0 = P(f0, side * 1.02f, 0f); var a1 = P(f1, side * 1.02f, 0f);
                    var b0 = new Vector3(a0.x, skirtMatY, a0.z); var b1 = new Vector3(a1.x, skirtMatY, a1.z);
                    if (side > 0) Quad(v, t, a0, a1, b1, b0); else Quad(v, t, b0, b1, a1, a0);
                }
            }
            MeshObj("Skirts", v, t, Mat(pal.Ground() * 0.72f, true), false);
        }

        void BuildRoad(PaletteDef pal)
        {
            var v = new List<Vector3>(); var t = new List<int>();
            int n = Mathf.CeilToInt(Profile.Length / 2f);
            for (int i = 0; i < n; i++)
            {
                var f0 = Profile.FrameAt(i * 2f);
                var f1 = Profile.FrameAt((i + 1) * 2f);
                Quad(v, t, P(f0, -1f, 0.02f), P(f1, -1f, 0.02f), P(f1, 1f, 0.02f), P(f0, 1f, 0.02f));
            }
            MeshObj("Road", v, t, Mat(pal.Road(), true), true);
        }

        void BuildKerbsAndLines(PaletteDef pal)
        {
            var vA = new List<Vector3>(); var tA = new List<int>();
            var vB = new List<Vector3>(); var tB = new List<int>();
            var vLine = new List<Vector3>(); var tLine = new List<int>();
            var vDash = new List<Vector3>(); var tDash = new List<int>();
            int n = Mathf.CeilToInt(Profile.Length / 2f);
            for (int i = 0; i < n; i++)
            {
                var f0 = Profile.FrameAt(i * 2f);
                var f1 = Profile.FrameAt((i + 1) * 2f);
                var (v, t) = i % 2 == 0 ? (vA, tA) : (vB, tB);
                // Right kerb: A=inner(+1.0) B=outer(+1.18). Left kerb: A=outer(-1.18) B=inner(-1.0).
                Quad(v, t, P(f0, 1.0f, 0.045f), P(f1, 1.0f, 0.045f), P(f1, 1.18f, 0.045f), P(f0, 1.18f, 0.045f));
                Quad(v, t, P(f0, -1.18f, 0.045f), P(f1, -1.18f, 0.045f), P(f1, -1.0f, 0.045f), P(f0, -1.0f, 0.045f));
                // Edge lines.
                Quad(vLine, tLine, P(f0, -1.0f, 0.05f), P(f1, -1.0f, 0.05f), P(f1, -0.92f, 0.05f), P(f0, -0.92f, 0.05f));
                Quad(vLine, tLine, P(f0, 0.92f, 0.05f), P(f1, 0.92f, 0.05f), P(f1, 1.0f, 0.05f), P(f0, 1.0f, 0.05f));
                // Centre dashes (4 m on, 4 m off at 2 m steps).
                if (i % 4 < 2)
                    Quad(vDash, tDash, P(f0, -0.05f, 0.05f), P(f1, -0.05f, 0.05f), P(f1, 0.05f, 0.05f), P(f0, 0.05f, 0.05f));
            }
            var white = Mat(new Color(0.93f, 0.92f, 0.87f), true);
            MeshObj("KerbsA", vA, tA, Mat(pal.KerbA(), true), false);
            MeshObj("KerbsB", vB, tB, Mat(pal.KerbB(), true), false);
            MeshObj("EdgeLines", vLine, tLine, white, false);
            MeshObj("CentreDashes", vDash, tDash, white, false);
        }

        void BuildRails(TrackDef def, PaletteDef pal)
        {
            var v = new List<Vector3>(); var t = new List<int>();
            int n = Mathf.CeilToInt(Profile.Length / 4f);
            for (int i = 0; i < n; i++)
            {
                var f0 = Profile.FrameAt(i * 4f);
                var f1 = Profile.FrameAt((i + 1) * 4f);
                foreach (float side in new[] { -1f, 1f })
                {
                    var b0 = P(f0, side * 1.45f, 0.12f); var b1 = P(f1, side * 1.45f, 0.12f);
                    var t0 = P(f0, side * 1.45f, 0.72f); var t1 = P(f1, side * 1.45f, 0.72f);
                    Quad(v, t, b0, b1, t1, t0);
                }
            }
            MeshObj("GuardRails", v, t, Mat(new Color(0.62f, 0.65f, 0.68f), true), false);
        }

        void BuildPitLane(TrackDef def)
        {
            if (def.pits == null || def.pits.Length == 0) return;
            var pit = def.pits[0];
            var v = new List<Vector3>(); var t = new List<int>();
            for (float s = pit.start; s < pit.end; s += 2f)
            {
                var f0 = Profile.FrameAt(s);
                var f1 = Profile.FrameAt(s + 2f);
                Quad(v, t, P(f0, 1.18f, 0.03f), P(f1, 1.18f, 0.03f), P(f1, 2.5f, 0.03f), P(f0, 2.5f, 0.03f));
            }
            MeshObj("PitLane", v, t, Mat(new Color(0.28f, 0.28f, 0.3f), true), false);
        }

        void BuildStartLine(TrackDef def, PaletteDef pal)
        {
            var f = Profile.FrameAt(0f);
            float yaw = f.HeadingRad * Mathf.Rad2Deg;
            var black = Mat(new Color(0.08f, 0.08f, 0.08f));
            var white = Mat(Color.white);
            int cols = 8;
            float w = f.HalfWidth * 2f / cols;
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < cols; c++)
                {
                    var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cube.name = "StartLine";
                    cube.transform.SetParent(Root.transform, false);
                    var p = f.Position + f.Right * (-f.HalfWidth + (c + 0.5f) * w) + f.ForwardXZ * ((r - 0.5f) * 1.1f);
                    cube.transform.position = p + Vector3.up * 0.07f;
                    cube.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    cube.transform.localScale = new Vector3(w * 0.96f, 0.05f, 1.05f);
                    cube.GetComponent<MeshRenderer>().sharedMaterial = (r + c) % 2 == 0 ? black : white;
                    var col = cube.GetComponent<Collider>(); if (col != null) Destroy(col);
                }
            // Gantry banner.
            var postMat = Mat(new Color(0.25f, 0.26f, 0.28f));
            foreach (float side in new[] { -1f, 1f })
            {
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
                post.name = "GantryPost";
                post.transform.SetParent(Root.transform, false);
                post.transform.position = f.Position + f.Right * (side * (f.HalfWidth + 0.8f)) + Vector3.up * 2.6f;
                post.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                post.transform.localScale = new Vector3(0.35f, 5.2f, 0.35f);
                post.GetComponent<MeshRenderer>().sharedMaterial = postMat;
                var col = post.GetComponent<Collider>(); if (col != null) Destroy(col);
            }
            var banner = GameObject.CreatePrimitive(PrimitiveType.Cube);
            banner.name = "GantryBanner";
            banner.transform.SetParent(Root.transform, false);
            banner.transform.position = f.Position + Vector3.up * 5.1f;
            banner.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            banner.transform.localScale = new Vector3(f.HalfWidth * 2f + 2f, 0.9f, 0.3f);
            banner.GetComponent<MeshRenderer>().sharedMaterial = Mat(pal.Accent());
            var bcol = banner.GetComponent<Collider>(); if (bcol != null) Destroy(bcol);
        }

        void BuildProps(TrackDef def, PaletteDef pal)
        {
            var rng = new System.Random(def.propSeed);
            var trunkMat = Mat(new Color(0.38f, 0.27f, 0.18f));
            var leafMat = Mat(def.theme == "peaks" ? new Color(0.18f, 0.38f, 0.2f) : new Color(0.28f, 0.5f, 0.24f));
            var rockMat = Mat(new Color(0.55f, 0.42f, 0.34f));
            var group = new GameObject("Props");
            group.transform.SetParent(Root.transform, false);
            for (int i = 0; i < 90; i++)
            {
                float s = (float)rng.NextDouble() * Profile.Length;
                float side = i % 2 == 0 ? -1f : 1f;
                var f = Profile.FrameAt(s);
                float off = f.HalfWidth + 4f + (float)rng.NextDouble() * 18f;
                var pos = f.Position + f.Right * (side * off);
                bool isRock = def.theme == "canyon" && rng.NextDouble() < 0.55;
                if (isRock)
                {
                    var rock = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    rock.name = "Rock";
                    rock.transform.SetParent(group.transform, false);
                    float sc = 1.2f + (float)rng.NextDouble() * 2.6f;
                    rock.transform.position = pos + Vector3.up * sc * 0.32f;
                    rock.transform.localScale = new Vector3(sc * 1.5f, sc * 0.85f, sc * 1.2f);
                    rock.GetComponent<MeshRenderer>().sharedMaterial = rockMat;
                }
                else
                {
                    var trunk = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    trunk.name = "Trunk";
                    trunk.transform.SetParent(group.transform, false);
                    trunk.transform.position = pos + Vector3.up * 0.9f;
                    trunk.transform.localScale = new Vector3(0.22f, 1.8f, 0.22f);
                    trunk.GetComponent<MeshRenderer>().sharedMaterial = trunkMat;
                    var top = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    top.name = "Foliage";
                    top.transform.SetParent(group.transform, false);
                    top.transform.position = pos + Vector3.up * 2.9f;
                    float wdt = 1.6f + (float)rng.NextDouble() * 1.4f;
                    top.transform.localScale = new Vector3(wdt, 2.6f, wdt);
                    top.GetComponent<MeshRenderer>().sharedMaterial = leafMat;
                }
                foreach (var col in group.GetComponentsInChildren<Collider>(true)) Destroy(col);
            }
        }
    }
}
