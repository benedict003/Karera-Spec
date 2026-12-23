using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    /// <summary>Marks a live object / road / texture patch spawned by the 3D map editor.</summary>
    public class FmEditorItem : MonoBehaviour
    {
        public int kind; // 0 object, 1 road, 2 texture patch
        public int id;
        public int index; // road point index (for editor handles)
        public bool mid;  // road segment midpoint handle
    }

    // FullMap Map Editor runtime support (3D editor: FullMapEditorController, -mapEditor).
    // Saved data lives in StreamingAssets/fullmap_edits.json:
    //  - heightPatches: additive metre deltas on a world-aligned grid (25 m).
    //    At normal game load they are added to the tile DEM arrays right after
    //    load (before hill shaping / road conform / anchors). While the 3D
    //    editor is running they are applied live (FmEditorApplyDelta).
    //  - objects: editor-placed FBX pack models (position / yaw / scale / texture).
    //  - roads: polyline ribbons conforming to the terrain with MeshCollider.
    //  - textures: terrain-conforming textured ground patches.
    public partial class TrackBuilder
    {
        [Serializable]
        public class FmEditHeightPatch
        {
            public float x0, z0, step;
            public int nx, nz;
            public float[] d;
        }

        [Serializable]
        public class FmEditObject
        {
            public int id;
            public string model;
            public string tex;
            public float x, z, y, yaw;
            public float sx, sy, sz;
        }

        [Serializable]
        public class FmEditRoad
        {
            public int id;
            public float width;
            public int kind;
            public float[] pts; // x,z pairs
        }

        [Serializable]
        public class FmEditTexture
        {
            public int id;
            public string tex;
            public float x, z, size, yaw;
        }

        // Override for an object that is already part of the FullMap (a
        // building hull or an oak tree from the shared placement stream).
        // kind 0 = building, 1 = oak.  cell = FmCellData id, index = building
        // hull index or oak spot index.  dx/dz/dy/dyaw are offsets from the
        // baked pose, scale 0 or 1 = unchanged, del 1 = hidden.
        [Serializable]
        public class FmEditMapObj
        {
            public int kind;
            public int cell;
            public int index;
            public int del;
            public float dx, dz, dy, dyaw;
            public float scale;
        }

        // Edit of a road ribbon that is already part of the FullMap. The
        // ribbon is found again from the seed triangle (cell + triangle index
        // in that cell's roadTop) by a skin-continuity flood fill, so the
        // edit is stored as multipliers against the original geometry.
        [Serializable]
        public class FmEditBakedRoad
        {
            public int id;
            public int seedCell;
            public int seedTri;
            public float widthMul;   // 1 = original width
            public float lengthMul;  // 1 = original length
            public float origWidth, origLength;
            public int[] ribbon;     // ribbon triangles: cell << 20 | tri
        }

        [Serializable]
        public class FmEditData
        {
            public int version;
            public FmEditHeightPatch[] heightPatches;
            public FmEditObject[] objects;
            public FmEditRoad[] roads;
            public FmEditTexture[] textures;
            public FmEditMapObj[] mapObjects;
            public FmEditBakedRoad[] bakedRoads;
        }

        FmEditData _fmEdits;
        bool _fmEditsLoaded;
        Dictionary<string, Material> _fmEditMats;
        Dictionary<string, PineVariant> _fmEditVariants;
        Dictionary<long, FmEditMapObj> _fmMapObjCache;
        // Pickable records of built map content (trees, bushes, grass, road props,
        // oaks) per cell; recorded while the cell mesh is built.
        readonly Dictionary<int, List<FmBakedPick>> _fmBakedRecords = new Dictionary<int, List<FmBakedPick>>();

        /// <summary>True while the 3D editor spawns editor content itself (cells skip it).</summary>
        public bool FmEditorMode;

        public FmEditData FmEditorData { get { EnsureFmEdits(); return _fmEdits; } }

        public void FmEditorSetData(FmEditData d)
        {
            _fmEdits = d;
            _fmEditsLoaded = true;
            _fmMapObjCache = null;
        }

        public static string FmEditorEditsPath => Path.Combine(Application.streamingAssetsPath, "fullmap_edits.json");

        public void EnsureFmEdits()
        {
            if (_fmEditsLoaded) return;
            _fmEditsLoaded = true;
            string txt = null;
            try
            {
                string p = FmEditorEditsPath;
                if (File.Exists(p)) txt = File.ReadAllText(p);
            }
            catch (Exception e) { Debug.LogWarning("FullMapEdits: streaming read failed: " + e.Message); }
            if (string.IsNullOrEmpty(txt))
            {
                var ta = Resources.Load<TextAsset>("Data/fullmap_edits");
                if (ta != null) txt = ta.text;
            }
            _fmMapObjCache = null;
            if (string.IsNullOrEmpty(txt)) return;
            try { _fmEdits = JsonUtility.FromJson<FmEditData>(txt); }
            catch (Exception e) { Debug.LogWarning("FullMapEdits: parse failed: " + e.Message); }
            if (_fmEdits != null)
                Debug.Log($"FullMapEdits: loaded patches={(_fmEdits.heightPatches != null ? _fmEdits.heightPatches.Length : 0)} objects={(_fmEdits.objects != null ? _fmEdits.objects.Length : 0)} roads={(_fmEdits.roads != null ? _fmEdits.roads.Length : 0)} textures={(_fmEdits.textures != null ? _fmEdits.textures.Length : 0)} mapObjects={(_fmEdits.mapObjects != null ? _fmEdits.mapObjects.Length : 0)}");
        }

        // Additive height deltas -> tile DEM arrays. Called from
        // LoadFullMapData right after the tile heights are unpacked and
        // before hill shaping / road conform / anchors.
        void ApplyFmEditorHeights()
        {
            EnsureFmEdits();
            if (_fmEdits == null || _fmEdits.heightPatches == null || _fmTiles == null) return;
            int edited = 0;
            foreach (var p in _fmEdits.heightPatches)
            {
                if (p == null || p.d == null || p.nx < 2 || p.nz < 2 || p.step <= 0f) continue;
                if (p.d.Length < p.nx * p.nz) continue;
                float px1 = p.x0 + (p.nx - 1) * p.step, pz1 = p.z0 + (p.nz - 1) * p.step;
                foreach (var t in _fmTiles)
                {
                    if (t == null) continue;
                    float tx1 = t.x0 + (t.nx - 1) * t.dx, tz1 = t.z0 + (t.ny - 1) * t.dz;
                    if (tx1 < p.x0 || t.x0 > px1 || tz1 < p.z0 || t.z0 > pz1) continue;
                    for (int iz = 0; iz < t.ny; iz++)
                    {
                        float wz = t.z0 + iz * t.dz;
                        float fz = (wz - p.z0) / p.step;
                        if (fz < 0f || fz > p.nz - 1) continue;
                        int jz = Mathf.Min((int)fz, p.nz - 2);
                        float tz = fz - jz;
                        int row = iz * t.nx;
                        int pRow = jz * p.nx;
                        for (int ix = 0; ix < t.nx; ix++)
                        {
                            float wx = t.x0 + ix * t.dx;
                            float fx = (wx - p.x0) / p.step;
                            if (fx < 0f || fx > p.nx - 1) continue;
                            int jx = Mathf.Min((int)fx, p.nx - 2);
                            float tx = fx - jx;
                            float d00 = p.d[pRow + jx], d10 = p.d[pRow + jx + 1];
                            float d01 = p.d[pRow + p.nx + jx], d11 = p.d[pRow + p.nx + jx + 1];
                            float d = Mathf.Lerp(Mathf.Lerp(d00, d10, tx), Mathf.Lerp(d01, d11, tx), tz);
                            if (d != 0f) { t.h[row + ix] += d; edited++; }
                        }
                    }
                }
            }
            Debug.Log($"FullMapEdits: applied {edited} height samples from {_fmEdits.heightPatches.Length} patches");
        }

        Material FmEditMat(string texPath, string folder)
        {
            if (_fmEditMats == null) _fmEditMats = new Dictionary<string, Material>();
            string key = (texPath ?? "") + "|" + (folder ?? "");
            if (_fmEditMats.TryGetValue(key, out var m) && m != null) return m;
            Texture2D tex = null;
            if (!string.IsNullOrEmpty(texPath)) tex = Resources.Load<Texture2D>(texPath);
            else if (folder == "HousesPack") tex = Resources.Load<Texture2D>("Textures/house_colormap_1024");
            else if (folder == "CityKit") tex = Resources.Load<Texture2D>("Textures/citykit_pavement");
            else if (folder == "Corn") tex = Resources.Load<Texture2D>("Textures/Corn/corn_plant_diffuse");
            if (tex != null)
            {
                m = MatUtil.Create(Color.white, 0f, 0.22f);
                MatUtil.SetMainTex(m, tex);
                string tl = ((texPath ?? "") + " " + (folder ?? "")).ToLowerInvariant();
                bool cut = tl.Contains("leaves") || tl.Contains("leaf") || tl.Contains("blade") || tl.Contains("plant") || tl.Contains("banana");
                if (cut)
                {
                    m.EnableKeyword("_ALPHATEST_ON");
                    if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.35f);
                    m.renderQueue = 2450;
                }
                if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)CullMode.Off);
            }
            else
            {
                // Vertex-coloured Props / Buildings packs (Karera/Lite multiplies vertex colours).
                m = MatUtil.CreateLite(Color.white);
                if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)CullMode.Off);
            }
            _fmEditMats[key] = m;
            return m;
        }

        GameObject FmSpawnEditObject(Transform parent, FmEditObject o, int lod, bool addCollider = true)
        {
            if (o == null || string.IsNullOrEmpty(o.model)) return null;
            string folder = o.model.Contains("/") ? o.model.Substring(0, o.model.IndexOf('/')) : "";
            string key = o.model + "|" + (o.tex ?? "") + "|" + folder;
            if (_fmEditVariants == null) _fmEditVariants = new Dictionary<string, PineVariant>();
            if (!_fmEditVariants.TryGetValue(key, out var v))
            {
                var prefab = Resources.Load<GameObject>("Models/" + o.model);
                v = prefab != null ? PackVariantUtil.FromPrefab(prefab, new[] { FmEditMat(o.tex, folder) }) : null;
                if (v == null) Debug.LogWarning("FullMapEdits: model missing/invalid: " + o.model);
                _fmEditVariants[key] = v;
            }
            if (v == null || v.Parts == null) return null;
            float sx = o.sx > 0.001f ? o.sx : 1f, sy = o.sy > 0.001f ? o.sy : 1f, sz = o.sz > 0.001f ? o.sz : 1f;
            var go = new GameObject($"EditObj_{o.id}_{o.model.Replace('/', '_')}");
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(o.x, FmHeightAt(o.x, o.z) + o.y, o.z);
            go.transform.rotation = Quaternion.Euler(0f, o.yaw, 0f);
            go.transform.localScale = new Vector3(sx, sy, sz);
            var item = go.AddComponent<FmEditorItem>();
            item.kind = 0; item.id = o.id;
            foreach (var part in v.Parts)
            {
                if (part == null || part.Mesh == null || part.Mesh.vertexCount == 0) continue;
                var pg = new GameObject(string.IsNullOrEmpty(part.Mesh.name) ? "Part" : part.Mesh.name);
                pg.transform.SetParent(go.transform, false);
                pg.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                var mr = pg.AddComponent<MeshRenderer>();
                mr.sharedMaterials = part.Materials ?? new[] { FmEditMat(o.tex, folder) };
                mr.shadowCastingMode = lod == 0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                if (lod == 0 && addCollider)
                {
                    var mc = pg.AddComponent<MeshCollider>();
                    mc.sharedMesh = part.Mesh;
                    mc.convex = false;
                }
            }
            return go;
        }

        Material FmEditRoadMat()
        {
            if (_fmEditMats == null) _fmEditMats = new Dictionary<string, Material>();
            if (_fmEditMats.TryGetValue("__road", out var m) && m != null) return m;
            m = MatUtil.Create(Color.white, 0f, 0.18f);
            var tex = Resources.Load<Texture2D>("Textures/concrete_road");
            if (tex == null) tex = Resources.Load<Texture2D>("Textures/cement_road");
            if (tex == null) tex = Resources.Load<Texture2D>("Textures/asphalt_02_diff_1k");
            if (tex != null) MatUtil.SetMainTex(m, tex);
            if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)CullMode.Off);
            _fmEditMats["__road"] = m;
            return m;
        }

        static bool FmClipSegRect(double ax, double az, double bx, double bz,
            double x0, double z0, double x1, double z1, out double t0, out double t1)
        {
            t0 = 0; t1 = 1;
            double dx = bx - ax, dz = bz - az;
            double[] p = { -dx, dx, -dz, dz };
            double[] q = { ax - x0, x1 - ax, az - z0, z1 - az };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12) { if (q[i] < 0) return false; continue; }
                double r = q[i] / p[i];
                if (p[i] < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
            }
            return t1 > t0;
        }

        // Appends one road segment (ax,az)-(bx,bz) as a terrain-conforming ribbon strip.
        void FmAppendRoadStrip(double sx0, double sz0, double sx1, double sz1, float half, float w,
            List<Vector3> v, List<Vector2> uv, List<int> t)
        {
            double dx = sx1 - sx0, dz = sz1 - sz0;
            double len = Math.Sqrt(dx * dx + dz * dz);
            if (len < 0.01) return;
            double dirX = dx / len, dirZ = dz / len;
            float lx = (float)(-dirZ * half), lz = (float)(dirX * half);
            int steps = Mathf.Max(1, Mathf.CeilToInt((float)len / 5f));
            int baseIdx = v.Count;
            for (int k = 0; k <= steps; k++)
            {
                double f = (double)k / steps;
                float px = (float)(sx0 + dx * f), pz = (float)(sz0 + dz * f);
                float py = FmHeightAt(px, pz) + 0.22f;
                float vv = (float)(len * f) / 4f;
                v.Add(new Vector3(px + lx, py, pz + lz)); uv.Add(new Vector2(0f, vv));
                v.Add(new Vector3(px - lx, py, pz - lz)); uv.Add(new Vector2(w / 4f, vv));
            }
            for (int k = 0; k < steps; k++)
            {
                int i0 = baseIdx + k * 2, i1 = i0 + 1, i2 = i0 + 2, i3 = i0 + 3;
                t.Add(i0); t.Add(i2); t.Add(i1);
                t.Add(i1); t.Add(i2); t.Add(i3);
            }
        }

        Mesh FmBuildRoadMesh(FmEditRoad road, bool clip, float rx0, float rz0, float rx1, float rz1, out float widthOut)
        {
            widthOut = Mathf.Max(0.5f, road != null && road.width > 0f ? road.width : 6f);
            float w = widthOut, half = w * 0.5f;
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            if (road == null || road.pts == null) return null;
            for (int s = 0; s + 3 < road.pts.Length; s += 2)
            {
                double ax = road.pts[s], az = road.pts[s + 1], bx = road.pts[s + 2], bz = road.pts[s + 3];
                if (clip)
                {
                    if (!FmClipSegRect(ax, az, bx, bz, rx0, rz0, rx1, rz1, out double t0, out double t1)) continue;
                    ax = ax + (bx - ax) * t0; az = az + (bz - az) * t0;
                    bx = ax + (road.pts[s + 2] - road.pts[s]) * (t1 - t0);
                    bz = az + (road.pts[s + 3] - road.pts[s + 1]) * (t1 - t0);
                }
                FmAppendRoadStrip(ax, az, bx, bz, half, w, v, uv, t);
            }
            if (v.Count < 3 || t.Count < 3) return null;
            var mesh = new Mesh { name = "FmEditRoadMesh" };
            mesh.indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        int FmSpawnEditRoads(Transform parent, FmCellData d, int lod)
        {
            if (_fmEdits.roads == null) return 0;
            float pad = 4f;
            int spawned = 0;
            foreach (var road in _fmEdits.roads)
            {
                if (road == null || road.pts == null || road.pts.Length < 4) continue;
                float half = Mathf.Max(0.5f, road.width > 0f ? road.width : 6f) * 0.5f;
                float rx0 = d.x0 - half - pad, rx1 = d.x1 + half + pad;
                float rz0 = d.z0 - half - pad, rz1 = d.z1 + half + pad;
                var mesh = FmBuildRoadMesh(road, true, rx0, rz0, rx1, rz1, out float w);
                if (mesh == null) continue;
                mesh.name = $"FmEditRoad_{d.ci}_{d.cz}_L{lod}";
                var go = new GameObject($"FmEditRoad_{d.ci}_{d.cz}");
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = FmEditRoadMat();
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                var item = go.AddComponent<FmEditorItem>();
                item.kind = 1; item.id = road.id;
                if (lod == 0)
                {
                    go.tag = "SurfaceDry";
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = mesh;
                    mc.convex = false;
                }
                spawned++;
            }
            return spawned;
        }

        Mesh FmBuildTexMesh(FmEditTexture tx, int ci, int cz)
        {
            if (tx == null || string.IsNullOrEmpty(tx.tex)) return null;
            float size = Mathf.Max(2f, tx.size > 0f ? tx.size : 30f);
            if (Resources.Load<Texture2D>(tx.tex) == null) { Debug.LogWarning("FullMapEdits: texture missing: " + tx.tex); return null; }
            int n = Mathf.Clamp(Mathf.CeilToInt(size / 2.5f), 2, 48);
            float yaw = tx.yaw * Mathf.Deg2Rad;
            float cs = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            int side = n + 1;
            for (int iz = 0; iz < side; iz++)
            {
                float fz = (float)iz / n - 0.5f;
                for (int ix = 0; ix < side; ix++)
                {
                    float fx = (float)ix / n - 0.5f;
                    float lx = fx * size, lz = fz * size;
                    // Unity yaw: +yaw turns +Z toward +X.
                    float wx = tx.x + lx * cs + lz * sn;
                    float wz = tx.z - lx * sn + lz * cs;
                    v.Add(new Vector3(wx, FmHeightAt(wx, wz) + 0.14f, wz));
                    uv.Add(new Vector2(fx + 0.5f, fz + 0.5f));
                }
            }
            for (int iz = 0; iz < n; iz++)
                for (int ix = 0; ix < n; ix++)
                {
                    int i00 = iz * side + ix, i10 = i00 + 1, i01 = i00 + side, i11 = i01 + 1;
                    t.Add(i00); t.Add(i01); t.Add(i10);
                    t.Add(i10); t.Add(i01); t.Add(i11);
                }
            var mesh = new Mesh { name = $"FmEditTex_{tx.id}_{ci}_{cz}" };
            mesh.indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        Material FmEditTexMat(string texId)
        {
            if (_fmEditMats == null) _fmEditMats = new Dictionary<string, Material>();
            string key = "__tex|" + texId;
            if (_fmEditMats.TryGetValue(key, out var m) && m != null) return m;
            m = MatUtil.Create(Color.white, 0f, 0.15f);
            var tex = Resources.Load<Texture2D>(texId);
            if (tex != null) MatUtil.SetMainTex(m, tex);
            if (m.HasProperty("_Cull")) m.SetInt("_Cull", (int)CullMode.Off);
            _fmEditMats[key] = m;
            return m;
        }

        int FmSpawnEditTextures(Transform parent, FmCellData d, int lod)
        {
            if (_fmEdits.textures == null) return 0;
            int spawned = 0;
            foreach (var tx in _fmEdits.textures)
            {
                if (tx == null || string.IsNullOrEmpty(tx.tex)) continue;
                if (tx.x < d.x0 || tx.x >= d.x1 || tx.z < d.z0 || tx.z >= d.z1) continue;
                var mesh = FmBuildTexMesh(tx, d.ci, d.cz);
                if (mesh == null) continue;
                var go = new GameObject($"FmEditTex_{tx.id}_{d.ci}_{d.cz}");
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = FmEditTexMat(tx.tex);
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                var item = go.AddComponent<FmEditorItem>();
                item.kind = 2; item.id = tx.id;
                if (lod == 0)
                {
                    var tmc = go.AddComponent<MeshCollider>();
                    tmc.sharedMesh = mesh;
                    tmc.convex = false;
                }
                spawned++;
            }
            return spawned;
        }

        // Called at the end of BuildFmCellMesh. Editor content is parented to
        // the cell GO so LOD rebuilds / unloads destroy it with the cell.
        // In 3D editor mode the editor controller spawns its own live copies.
        void FmSpawnEditorCell(FmCell cell, FmCellData d, int lod)
        {
            if (FmEditorMode) return;
            EnsureFmEdits();
            if (_fmEdits == null || cell == null || cell.go == null || lod > 1) return;
            bool any = (_fmEdits.objects != null && _fmEdits.objects.Length > 0)
                || (_fmEdits.roads != null && _fmEdits.roads.Length > 0)
                || (_fmEdits.textures != null && _fmEdits.textures.Length > 0);
            if (!any) return;
            var root = new GameObject($"FmEditor_{d.ci}_{d.cz}");
            root.transform.SetParent(cell.go.transform, false);
            int objs = 0;
            if (_fmEdits.objects != null)
                foreach (var o in _fmEdits.objects)
                {
                    if (o == null) continue;
                    if (o.x < d.x0 || o.x >= d.x1 || o.z < d.z0 || o.z >= d.z1) continue;
                    if (FmSpawnEditObject(root.transform, o, lod) != null) objs++;
                }
            int texs = FmSpawnEditTextures(root.transform, d, lod);
            int roads = FmSpawnEditRoads(root.transform, d, lod);
            if (objs + texs + roads > 0)
                Debug.Log($"FullMapEdits: cell {d.ci},{d.cz} LOD{lod} spawned objects={objs} textures={texs} roads={roads}");
        }

        // ------------------------------------------------------------------
        // 3D editor live support
        // ------------------------------------------------------------------

        public GameObject FmEditorSpawnObject(Transform parent, FmEditObject o, bool preview = false)
        {
            return FmSpawnEditObject(parent, o, 0, !preview);
        }

        public GameObject FmEditorBuildRoad(Transform parent, FmEditRoad road)
        {
            var mesh = FmBuildRoadMesh(road, false, 0, 0, 0, 0, out float w);
            if (mesh == null) return null;
            mesh.name = $"FmEditRoad_{road.id}";
            var go = new GameObject($"FmEditRoad_{road.id}");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = FmEditRoadMat();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            go.tag = "SurfaceDry";
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.convex = false;
            var item = go.AddComponent<FmEditorItem>();
            item.kind = 1; item.id = road.id;
            return go;
        }

        public GameObject FmEditorBuildTexture(Transform parent, FmEditTexture tx)
        {
            if (tx == null) return null;
            int ci = Mathf.Clamp(Mathf.FloorToInt((tx.x - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int cz = Mathf.Clamp(Mathf.FloorToInt((tx.z - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            var mesh = FmBuildTexMesh(tx, ci, cz);
            if (mesh == null) return null;
            var go = new GameObject($"FmEditTex_{tx.id}");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = FmEditTexMat(tx.tex);
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            var tmc = go.AddComponent<MeshCollider>();
            tmc.sharedMesh = mesh;
            tmc.convex = false;
            var item = go.AddComponent<FmEditorItem>();
            item.kind = 2; item.id = tx.id;
            return go;
        }

        // Per-cell bench-conform (same math as ConformFullMapCellsToRoads) used
        // by the 3D editor after a terrain edit to refresh one cell's grids.
        public void FmEditorConformCell(int ci, int cz)
        {
            if (_fmCellData == null || ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) return;
            var d = _fmCellData[cz * FM_COLS + ci];
            if (d == null) return;
            var cfgs = new[] { (n: 24, full: 23f, fade: 37f), (n: 16, full: 30f, fade: 60f), (n: 12, full: 55f, fade: 85f), (n: 8, full: 55f, fade: 105f) };
            const float PullCap = 24f;
            var samples = new List<Vector3>();
            var buckets = new Dictionary<long, List<int>>();
            var thinSeen = new HashSet<long>();
            void AddSample(float x, float y, float z)
            {
                long tk = ((long)(Mathf.FloorToInt(x / 4f) + 40000) << 32) | (uint)(Mathf.FloorToInt(z / 4f) + 40000);
                if (!thinSeen.Add(tk)) return;
                int idx = samples.Count;
                samples.Add(new Vector3(x, y, z));
                long bk = ((long)(Mathf.FloorToInt(x / 20f) + 20000) << 32) | (uint)(Mathf.FloorToInt(z / 20f) + 20000);
                if (!buckets.TryGetValue(bk, out var l)) { l = new List<int>(); buckets[bk] = l; }
                l.Add(idx);
            }
            for (int nz = cz - 1; nz <= cz + 1; nz++)
            for (int nx = ci - 1; nx <= ci + 1; nx++)
            {
                if (nx < 0 || nz < 0 || nx >= FM_COLS || nz >= FM_ROWS) continue;
                var src = _fmCellData[nz * FM_COLS + nx].roadTop;
                for (int i = 0; i + 8 < src.Count; i += 9)
                {
                    AddSample(src[i], src[i + 1], src[i + 2]);
                    AddSample(src[i + 3], src[i + 4], src[i + 5]);
                    AddSample(src[i + 6], src[i + 7], src[i + 8]);
                    for (int e = 0; e < 3; e++)
                    {
                        int a = i + e * 3, b = i + ((e + 1) % 3) * 3;
                        float dx = src[b] - src[a], dz = src[b + 2] - src[a + 2];
                        if (dx * dx + dz * dz > 400f)
                            AddSample((src[a] + src[b]) * 0.5f, (src[a + 1] + src[b + 1]) * 0.5f, (src[a + 2] + src[b + 2]) * 0.5f);
                    }
                }
            }
            float spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
            var lodArrays = new float[4][];
            for (int li = 0; li < 4; li++)
            {
                int n = cfgs[li].n;
                float fullW = cfgs[li].full, fadeW = cfgs[li].fade;
                int side = n + 1;
                var arr = new float[side * side];
                int maxRing = Mathf.CeilToInt(fadeW / 20f);
                for (int iz = 0; iz < side; iz++)
                for (int ix = 0; ix < side; ix++)
                {
                    float wx = d.x0 + spanX * ix / n;
                    float wz = d.z0 + spanZ * iz / n;
                    float h = FmHeightAt(wx, wz);
                    if (samples.Count > 0)
                    {
                        int bgx = Mathf.FloorToInt(wx / 20f), bgz = Mathf.FloorToInt(wz / 20f);
                        float bestD2 = float.MaxValue; float bestY = 0f;
                        float altD2 = float.MaxValue;
                        float lowY = float.MaxValue;
                        float lowD2 = 12f * 12f;
                        for (int r = 0; r <= maxRing; r++)
                        {
                            if (bestD2 <= (r * 20f) * (r * 20f)) break;
                            for (int dgx = -r; dgx <= r; dgx++)
                            for (int dgz = -r; dgz <= r; dgz++)
                            {
                                if (Mathf.Max(Mathf.Abs(dgx), Mathf.Abs(dgz)) != r) continue;
                                long bk = ((long)(bgx + dgx + 20000) << 32) | (uint)(bgz + dgz + 20000);
                                if (!buckets.TryGetValue(bk, out var l)) continue;
                                for (int k = 0; k < l.Count; k++)
                                {
                                    Vector3 s = samples[l[k]];
                                    float dx = s.x - wx, dz = s.z - wz;
                                    float dd = dx * dx + dz * dz;
                                    if (dd <= lowD2 && s.y < lowY) lowY = s.y;
                                    if (dd < bestD2)
                                    {
                                        if (bestD2 < float.MaxValue && Mathf.Abs(s.y - bestY) > 2.5f && bestD2 < altD2) altD2 = bestD2;
                                        bestD2 = dd; bestY = s.y;
                                    }
                                    else if (dd < altD2 && Mathf.Abs(s.y - bestY) > 2.5f) altD2 = dd;
                                }
                            }
                        }
                        float bestD = Mathf.Sqrt(bestD2);
                        if (bestD < fadeW)
                        {
                            if (lowY < bestY - 0.2f) bestY = lowY;
                            float t = bestD <= fullW ? 1f : 1f - (bestD - fullW) / Mathf.Max(fadeW - fullW, 0.01f);
                            float wgt = t * t * (3f - 2f * t);
                            float altD = Mathf.Sqrt(altD2);
                            if (altD < fadeW && altD < bestD + 20f) wgt *= 0.6f;
                            float delta = (bestY - 0.08f - h) * wgt;
                            delta = Mathf.Clamp(delta, -PullCap, PullCap);
                            h += delta;
                        }
                    }
                    arr[iz * side + ix] = h;
                }
                lodArrays[li] = arr;
            }
            d.lod0H = lodArrays[0]; d.lod1H = lodArrays[1]; d.lod2H = lodArrays[2]; d.lod3H = lodArrays[3];
            d.grassDist = null; // road corridor may have changed: rebuild the grass distance field lazily
            MatchFmCellBorderAt(ci, cz);
        }

        // Adds an additive delta patch to the live tile heights, re-conforms
        // the affected cells to roads and rebuilds the streamed cells there so
        // the editor sees the sculpted ground immediately.
        public int FmEditorApplyDelta(float x0, float z0, int pnx, int pnz, float step, float[] d)
        {
            if (_fmTiles == null || d == null || pnx < 2 || pnz < 2 || step <= 0f || d.Length < pnx * pnz) return 0;
            float px1 = x0 + (pnx - 1) * step, pz1 = z0 + (pnz - 1) * step;
            int edited = 0;
            foreach (var t in _fmTiles)
            {
                if (t == null) continue;
                float tx1 = t.x0 + (t.nx - 1) * t.dx, tz1 = t.z0 + (t.ny - 1) * t.dz;
                if (tx1 < x0 || t.x0 > px1 || tz1 < z0 || t.z0 > pz1) continue;
                for (int iz = 0; iz < t.ny; iz++)
                {
                    float wz = t.z0 + iz * t.dz;
                    float fz = (wz - z0) / step;
                    if (fz < 0f || fz > pnz - 1) continue;
                    int jz = Mathf.Min((int)fz, pnz - 2);
                    float tz = fz - jz;
                    int row = iz * t.nx;
                    int pRow = jz * pnx;
                    for (int ix = 0; ix < t.nx; ix++)
                    {
                        float wx = t.x0 + ix * t.dx;
                        float fx = (wx - x0) / step;
                        if (fx < 0f || fx > pnx - 1) continue;
                        int jx = Mathf.Min((int)fx, pnx - 2);
                        float tx = fx - jx;
                        float d00 = d[pRow + jx], d10 = d[pRow + jx + 1];
                        float d01 = d[pRow + pnx + jx], d11 = d[pRow + pnx + jx + 1];
                        float dd = Mathf.Lerp(Mathf.Lerp(d00, d10, tx), Mathf.Lerp(d01, d11, tx), tz);
                        if (dd != 0f) { t.h[row + ix] += dd; edited++; }
                    }
                }
            }
            if (_fmCellData == null || _fmCells == null) return edited;
            // Re-conform cells whose bench band (fade 105 m) can see the edit.
            const float margin = 115f;
            int ci0 = Mathf.Clamp(Mathf.FloorToInt((x0 - margin - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int ci1 = Mathf.Clamp(Mathf.FloorToInt((px1 + margin - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int cz0 = Mathf.Clamp(Mathf.FloorToInt((z0 - margin - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            int cz1 = Mathf.Clamp(Mathf.FloorToInt((pz1 + margin - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            for (int cz = cz0; cz <= cz1; cz++)
                for (int ci = ci0; ci <= ci1; ci++)
                    FmEditorConformCell(ci, cz);
            // Rebuild the streamed cells overlapping the edit (cells not yet
            // streamed will build from the updated heights when they load).
            int bi0 = Mathf.Clamp(Mathf.FloorToInt((x0 - 5f - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int bi1 = Mathf.Clamp(Mathf.FloorToInt((px1 + 5f - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
            int bz0 = Mathf.Clamp(Mathf.FloorToInt((z0 - 5f - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            int bz1 = Mathf.Clamp(Mathf.FloorToInt((pz1 + 5f - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
            for (int cz = bz0; cz <= bz1; cz++)
                for (int ci = bi0; ci <= bi1; ci++)
                {
                    int id = cz * FM_COLS + ci;
                    var dd = _fmCellData[id];
                    var cell = _fmCells[id];
                    if (dd == null || cell == null || cell.lod < 0) continue;
                    BuildFmCellMesh(dd, cell, cell.lod, true);
                }
            return edited;
        }

        // ------------------------------------------------------------------
        // existing map object overrides (buildings / oaks)
        // ------------------------------------------------------------------
        static long FmMapObjKey(int cell, int kind, int index) =>
            ((long)cell << 32) | ((long)(kind & 0xF) << 28) | (uint)index;

        /// <summary>Override for one baked map object, or null when unchanged.</summary>
        public FmEditMapObj FmMapOverride(int cell, int kind, int index)
        {
            EnsureFmEdits();
            if (_fmEdits == null || _fmEdits.mapObjects == null || _fmEdits.mapObjects.Length == 0) return null;
            if (_fmMapObjCache == null)
            {
                _fmMapObjCache = new Dictionary<long, FmEditMapObj>();
                for (int i = 0; i < _fmEdits.mapObjects.Length; i++)
                {
                    var m = _fmEdits.mapObjects[i];
                    if (m == null || m.index < 0) continue;
                    _fmMapObjCache[FmMapObjKey(m.cell, m.kind, m.index)] = m;
                }
            }
            _fmMapObjCache.TryGetValue(FmMapObjKey(cell, kind, index), out var ov);
            return ov;
        }

        /// <summary>Rebuild one cell at its current LOD so override edits show live.</summary>
        public bool FmEditorRebuildCellId(int id)
        {
            if (_fmCellData == null || _fmCells == null || id < 0 || id >= _fmCells.Length) return false;
            var d = _fmCellData[id];
            var cell = _fmCells[id];
            if (d == null || cell == null || cell.lod < 0) return false;
            BuildFmCellMesh(d, cell, cell.lod, true);
            return true;
        }

        /// <summary>One pickable object already in the FullMap (building or oak).</summary>
        public struct FmBakedPick
        {
            public int kind, cell, index;
            public float baseX, baseY, baseZ, baseYaw; // baked centre / yaw
            public float baseHalfW, baseHalfD, baseHalfH, baseRadius, baseHeight;
            public Vector3 center;   // current centre (override applied)
            public float yaw, radius, height, halfW, halfD, halfH;
            public float hitDist;    // ray distance of the last FmEditorPickBaked hit
        }

        static void FmApplyBakedOverride(ref FmBakedPick p, FmEditMapObj ov)
        {
            float sc = (ov != null && ov.scale > 0.001f) ? ov.scale : 1f;
            float dx = ov != null ? ov.dx : 0f, dz = ov != null ? ov.dz : 0f;
            float dy = ov != null ? ov.dy : 0f, dyaw = ov != null ? ov.dyaw : 0f;
            p.center = new Vector3(p.baseX + dx, p.baseY + dy, p.baseZ + dz);
            p.yaw = p.baseYaw + dyaw;
            p.radius = p.baseRadius * sc;
            p.height = p.baseHeight * sc;
            p.halfW = p.baseHalfW * sc;
            p.halfD = p.baseHalfD * sc;
            p.halfH = p.baseHalfH * sc;
        }

        float FmBakedGridHeight(FmCellData d, float x, float z)
        {
            var gh = d.lod0H;
            if (gh == null) return FullMapHeightAt(x, z);
            float spanX = d.x1 - d.x0, spanZ = d.z1 - d.z0;
            return FmGridHeight(gh, 24, (x - d.x0) * 24f / spanX, (z - d.z0) * 24f / spanZ);
        }

        /// <summary>Record one built map item so the editor can pick it later.
        /// index is stable per cell build (hull / oak / placement order).</summary>
        void FmRecordBaked(int cellId, int kind, int index, float x, float z, float yCenter, float yaw,
            float radius, float height, float halfW, float halfD, float halfH)
        {
            if (!_fmBakedRecords.TryGetValue(cellId, out var list))
            {
                list = new List<FmBakedPick>();
                _fmBakedRecords[cellId] = list;
            }
            list.Add(new FmBakedPick
            {
                kind = kind, cell = cellId, index = index,
                baseX = x, baseZ = z, baseY = yCenter, baseYaw = yaw,
                baseHalfW = halfW, baseHalfD = halfD, baseHalfH = halfH,
                baseRadius = radius, baseHeight = height
            });
        }

        List<FmBakedPick> FmBakedCellList(int id)
        {
            if (_fmCellData == null || id < 0 || id >= _fmCellData.Length) return null;
            var list = new List<FmBakedPick>();
            var d = _fmCellData[id];
            if (d == null) return list;
            // Buildings (hull boxes).
            if (d.buildings != null)
            {
                for (int bi = 0; bi < d.buildings.Count; bi++)
                {
                    var b = d.buildings[bi];
                    if (b == null || b.hull == null || b.hull.Length < 6) continue;
                    var ov = FmMapOverride(d.id, 0, bi);
                    if (ov != null && ov.del == 1) continue;
                    FmHullStats(b, out int hn, out float cx, out float cz, out float area, out float longest, out float lx, out float lz);
                    if (hn < 3) continue;
                    float yaw = Mathf.Atan2(-lz, lx) * Mathf.Rad2Deg;
                    uint hh = FmHash((uint)(d.id * 73856093 ^ bi * 19349663 ^ (int)(cx * 13f) ^ (int)(cz * 17f)));
                    float realH = FullMapBuildingRules.HeightFor(area, hh, b.levels, b.heightM);
                    float ground = FmBakedGridHeight(d, cx, cz);
                    if (ground > 1e8f) ground = b.baseY;
                    float w = Mathf.Max(longest, 1.5f);
                    float dp = Mathf.Max(area / Mathf.Max(longest, 0.1f), 1.5f);
                    float h = Mathf.Clamp(realH, 2.4f, 30f);
                    var p = new FmBakedPick
                    {
                        kind = 0, cell = d.id, index = bi,
                        baseX = cx, baseZ = cz, baseY = ground - 0.35f + h * 0.5f, baseYaw = yaw,
                        baseHalfW = w * 0.5f, baseHalfD = dp * 0.5f, baseHalfH = h * 0.5f,
                        baseRadius = Mathf.Max(w, dp) * 0.5f, baseHeight = h
                    };
                    FmApplyBakedOverride(ref p, ov);
                    list.Add(p);
                }
            }
            // Everything recorded while the cell was built (oaks, road props,
            // nature trees, bushes, flowers, grass, yard trees, rocks).
            if (_fmBakedRecords.TryGetValue(d.id, out var recs) && recs != null)
            {
                for (int i = 0; i < recs.Count; i++)
                {
                    var p = recs[i];
                    var ov = FmMapOverride(d.id, p.kind, p.index);
                    if (ov != null && ov.del == 1) continue;
                    FmApplyBakedOverride(ref p, ov);
                    list.Add(p);
                }
            }
            return list;
        }

        static bool FmSlab(float o, float d, float h, ref float tmin, ref float tmax)
        {
            if (Mathf.Abs(d) < 1e-6f) return o >= -h && o <= h;
            float t1 = (-h - o) / d, t2 = (h - o) / d;
            if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
            if (t1 > tmin) tmin = t1;
            if (t2 < tmax) tmax = t2;
            return tmin <= tmax;
        }

        static bool FmRayObb(Ray ray, Vector3 center, float hx, float hy, float hz, float yawDeg, out float tHit)
        {
            tHit = 0f;
            Quaternion q = Quaternion.Inverse(Quaternion.Euler(0f, yawDeg, 0f));
            Vector3 o = q * (ray.origin - center);
            Vector3 d = q * ray.direction;
            float tmin = 0f, tmax = float.MaxValue;
            if (!FmSlab(o.x, d.x, hx, ref tmin, ref tmax)) return false;
            if (!FmSlab(o.y, d.y, hy, ref tmin, ref tmax)) return false;
            if (!FmSlab(o.z, d.z, hz, ref tmin, ref tmax)) return false;
            if (tmax < 0f) return false;
            tHit = tmin > 0f ? tmin : tmax;
            return true;
        }

        static bool FmRaySphere(Ray ray, Vector3 c, float r, out float tHit)
        {
            tHit = 0f;
            Vector3 oc = ray.origin - c;
            float b = Vector3.Dot(oc, ray.direction);
            float cc = Vector3.Dot(oc, oc) - r * r;
            float disc = b * b - cc;
            if (disc < 0f) return false;
            float sq = Mathf.Sqrt(disc);
            float t = -b - sq;
            if (t < 0f) t = -b + sq;
            if (t < 0f) return false;
            tHit = t;
            return true;
        }

        /// <summary>Pick a building or oak tree already in the FullMap along a ray.</summary>
        public bool FmEditorPickBaked(Ray ray, float maxDist, out FmBakedPick best)
        {
            best = default;
            if (_fmCellData == null) return false;
            EnsureFmEdits();
            var cells = new HashSet<int>();
            for (float t = 0f; t <= maxDist; t += 60f)
            {
                Vector3 p = ray.origin + ray.direction * t;
                int ci = Mathf.FloorToInt((p.x - FM_MIN_X) / FM_CELL);
                int cz = Mathf.FloorToInt((p.z - FM_MIN_Z) / FM_CELL);
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nci = ci + dx, ncz = cz + dz;
                    if (nci < 0 || ncz < 0 || nci >= FM_COLS || ncz >= FM_ROWS) continue;
                    cells.Add(ncz * FM_COLS + nci);
                }
            }
            float bestT = float.MaxValue;
            bool found = false;
            foreach (int id in cells)
            {
                var list = FmBakedCellList(id);
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    float tHit;
                    if (p.kind == 0)
                    {
                        if (!FmRayObb(ray, p.center, p.halfW + 0.4f, p.halfH + 0.25f, p.halfD + 0.4f, p.yaw, out tHit)) continue;
                    }
                    else
                    {
                        Vector3 c = p.center;
                        float r = Mathf.Max(p.radius, p.height * 0.42f);
                        if (!FmRaySphere(ray, c, r, out tHit)) continue;
                    }
                    if (tHit <= maxDist && tHit < bestT) { bestT = tHit; best = p; found = true; }
                }
            }
            if (found) best.hitDist = bestT;
            return found;
        }

        /// <summary>Nearest baked object to a world XZ point (used by the self test).</summary>
        public bool FmEditorNearestBaked(float x, float z, float maxXZ, out FmBakedPick best)
            => FmEditorNearestBakedOfKind(x, z, maxXZ, -1, out best);

        public bool FmEditorNearestBakedOfKind(float x, float z, float maxXZ, int filterKind, out FmBakedPick best)
        {
            best = default;
            if (_fmCellData == null) return false;
            EnsureFmEdits();
            int ci0 = Mathf.FloorToInt((x - FM_MIN_X) / FM_CELL);
            int cz0 = Mathf.FloorToInt((z - FM_MIN_Z) / FM_CELL);
            int range = Mathf.Clamp(Mathf.CeilToInt((maxXZ + 60f) / FM_CELL), 1, 3);
            float bestD = maxXZ;
            bool found = false;
            for (int cz = cz0 - range; cz <= cz0 + range; cz++)
            for (int ci = ci0 - range; ci <= ci0 + range; ci++)
            {
                if (ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) continue;
                var list = FmBakedCellList(cz * FM_COLS + ci);
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (filterKind >= 0 && p.kind != filterKind) continue;
                    float dx = p.center.x - x, dz = p.center.z - z;
                    float d = Mathf.Max(0f, Mathf.Sqrt(dx * dx + dz * dz) - Mathf.Min(p.radius, 8f));
                    if (d < bestD) { bestD = d; best = p; found = true; }
                }
            }
            return found;
        }

        /// <summary>True when the cell has any recorded pickable item of this kind.</summary>
        public bool FmEditorCellHasBakedKind(int cellId, int kind)
        {
            if (!_fmBakedRecords.TryGetValue(cellId, out var recs) || recs == null) return false;
            for (int i = 0; i < recs.Count; i++) if (recs[i].kind == kind) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // baked FullMap road edits: select a road ribbon and change its width
        // and length. Ribbons are found from the lane-skin attributes (lf
        // across the carriageway, lon along the centreline, width in metres)
        // which are continuous along one ribbon and differ between crossing
        // roads, so a flood fill over triangles with matching shared-edge
        // skin isolates one road between its junctions.
        // ------------------------------------------------------------------
        public struct FmBakedRoadPick
        {
            public int cell, tri, kind;
            public Vector3 hit;
            public float width, lon, hitDist;
        }

        class FmRoadVertAcc { public float tx, tz, lx, lz, lf, lon, w; public int n; }

        static int FmRoadEnc(long item) => (int)(((item >> 32) << 20) | (item & 0xFFFFFL));
        static long FmRoadItemOf(int enc) => ((long)(enc >> 20) << 32) | (uint)(enc & 0xFFFFFL);

        class FmRoadTriOrig
        {
            public float[] top, lf, lon, w;
            public byte kind;
        }

        readonly Dictionary<long, FmRoadTriOrig> _fmBakedRoadOrig = new Dictionary<long, FmRoadTriOrig>();

        // One road triangle read into o[18]: x,y,z for 3 corners, then lf[3],
        // lon[3], width[3].
        static bool FmRoadTriGet(FmCellData d, int tri, float[] o)
        {
            if (d == null || tri < 0 || o == null || o.Length < 18) return false;
            int b = tri * 9, sb = tri * 3;
            if (b + 8 >= d.roadTop.Count) return false;
            if (d.roadSkinTile == null || d.roadSkinTile.Count <= tri) return false;
            if (d.roadSkinLf == null || d.roadSkinLf.Count < sb + 3) return false;
            if (d.roadSkinLon == null || d.roadSkinLon.Count < sb + 3) return false;
            if (d.roadSkinWidth == null || d.roadSkinWidth.Count < sb + 3) return false;
            for (int k = 0; k < 9; k++) o[k] = d.roadTop[b + k];
            for (int k = 0; k < 3; k++)
            {
                o[9 + k] = d.roadSkinLf[sb + k];
                o[12 + k] = d.roadSkinLon[sb + k];
                o[15 + k] = d.roadSkinWidth[sb + k];
            }
            return true;
        }

        static long FmRoadCornerKey(float x, float y, float z)
        {
            long ix = (long)Mathf.RoundToInt(x * 50f) + 1048576L;
            long iz = (long)Mathf.RoundToInt(z * 50f) + 1048576L;
            long iy = (long)Mathf.RoundToInt(y * 50f) + 262144L;
            return (ix << 42) | (iz << 21) | iy;
        }

        // Collects the road ribbon around one triangle: items are cell<<32|tri.
        List<long> FmCollectRoadRibbon(int seedCell, int seedTri, out float lonMin, out float lonMax, out float widthAvg)
        {
            lonMin = 0f; lonMax = 0f; widthAvg = 0f;
            var result = new List<long>();
            if (_fmCellData == null || seedCell < 0 || seedCell >= _fmCellData.Length) return result;
            var seedData = _fmCellData[seedCell];
            var so = new float[18];
            if (!FmRoadTriGet(seedData, seedTri, so)) return result;
            var cornerMaps = new Dictionary<int, Dictionary<long, List<int>>>();
            Dictionary<long, List<int>> CornerMap(int cellId)
            {
                if (cornerMaps.TryGetValue(cellId, out var cm)) return cm;
                cm = new Dictionary<long, List<int>>();
                var d = _fmCellData[cellId];
                int tc = d.roadTop.Count / 9;
                if (d.roadSkinTile != null && d.roadSkinTile.Count < tc) tc = d.roadSkinTile.Count;
                var o = new float[18];
                for (int t = 0; t < tc; t++)
                {
                    if (!FmRoadTriGet(d, t, o)) break;
                    for (int k = 0; k < 3; k++)
                    {
                        long key = FmRoadCornerKey(o[k * 3], o[k * 3 + 1], o[k * 3 + 2]);
                        if (!cm.TryGetValue(key, out var l)) { l = new List<int>(); cm[key] = l; }
                        l.Add(t * 3 + k);
                    }
                }
                cornerMaps[cellId] = cm;
                return cm;
            }
            int seedKind = seedData.roadSkinTile[seedTri];
            var visited = new HashSet<long>();
            var queue = new Queue<long>();
            long seedKey = ((long)seedCell << 32) | (uint)seedTri;
            visited.Add(seedKey); queue.Enqueue(seedKey);
            float wSum = 0f; int wN = 0;
            lonMin = float.MaxValue; lonMax = float.MinValue;
            var cur = new float[18];
            var oth = new float[18];
            var ckeys = new long[3];
            while (queue.Count > 0 && result.Count < 24000)
            {
                long item = queue.Dequeue();
                int cid = (int)(item >> 32);
                int tri = (int)(item & 0xffffffffL);
                var d = _fmCellData[cid];
                if (!FmRoadTriGet(d, tri, cur)) continue;
                result.Add(item);
                for (int k = 0; k < 3; k++)
                {
                    if (cur[12 + k] < lonMin) lonMin = cur[12 + k];
                    if (cur[12 + k] > lonMax) lonMax = cur[12 + k];
                    wSum += cur[15 + k]; wN++;
                    ckeys[k] = FmRoadCornerKey(cur[k * 3], cur[k * 3 + 1], cur[k * 3 + 2]);
                }
                for (int k = 0; k < 3; k++)
                {
                    float cx = cur[k * 3], cz = cur[k * 3 + 2];
                    int cci = Mathf.Clamp(Mathf.FloorToInt((cx - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
                    int ccz = Mathf.Clamp(Mathf.FloorToInt((cz - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
                    for (int dz = 0; dz <= 1; dz++)
                    for (int di = 0; di <= 1; di++)
                    {
                        int nci = cci + di, ncz = ccz + dz;
                        if (nci < 0 || ncz < 0 || nci >= FM_COLS || ncz >= FM_ROWS) continue;
                        int ncid = ncz * FM_COLS + nci;
                        var cm = CornerMap(ncid);
                        if (!cm.TryGetValue(ckeys[k], out var list)) continue;
                        var nd = _fmCellData[ncid];
                        for (int li = 0; li < list.Count; li++)
                        {
                            int t2 = list[li] / 3;
                            long k2 = ((long)ncid << 32) | (uint)t2;
                            if (visited.Contains(k2)) continue;
                            if (nd.roadSkinTile == null || nd.roadSkinTile.Count <= t2 || nd.roadSkinTile[t2] != seedKind) continue;
                            if (!FmRoadTriGet(nd, t2, oth)) continue;
                            // Shared edge: at least 2 corners match in position and
                            // skin, and no shared corner disagrees (junction / other road).
                            int shared = 0; bool bad = false;
                            for (int a = 0; a < 3 && !bad; a++)
                            {
                                for (int b = 0; b < 3; b++)
                                {
                                    if (ckeys[a] != FmRoadCornerKey(oth[b * 3], oth[b * 3 + 1], oth[b * 3 + 2])) continue;
                                    if (Mathf.Abs(cur[12 + a] - oth[12 + b]) > 0.6f || Mathf.Abs(cur[9 + a] - oth[9 + b]) > 0.06f) { bad = true; break; }
                                    shared++;
                                }
                            }
                            if (bad || shared < 2) continue;
                            visited.Add(k2); queue.Enqueue(k2);
                        }
                    }
                }
            }
            widthAvg = wN > 0 ? wSum / wN : 0f;
            return result;
        }

        /// <summary>Collects the road ribbon around a triangle and returns it
        /// encoded as cell &lt;&lt; 20 | tri (stored in the edit record so later
        /// restores never depend on the edited geometry).</summary>
        public int[] FmEditorCollectBakedRoadRibbon(int seedCell, int seedTri, out float width, out float length)
        {
            var ribbon = FmCollectRoadRibbon(seedCell, seedTri, out float lonMin, out float lonMax, out width);
            length = Mathf.Max(0f, lonMax - lonMin);
            if (ribbon.Count == 0) return null;
            var enc = new int[ribbon.Count];
            for (int i = 0; i < ribbon.Count; i++) enc[i] = FmRoadEnc(ribbon[i]);
            return enc;
        }

        List<long> FmBakedRibbonList(int[] ribbonEnc, int seedCell, int seedTri)
        {
            if (ribbonEnc != null && ribbonEnc.Length > 0)
            {
                var l = new List<long>(ribbonEnc.Length);
                for (int i = 0; i < ribbonEnc.Length; i++) l.Add(FmRoadItemOf(ribbonEnc[i]));
                return l;
            }
            return FmCollectRoadRibbon(seedCell, seedTri, out _, out _, out _);
        }

        bool FmBakedRoadMetricsCore(List<long> ribbon, out float curWidth, out float curLength, out float origWidth, out float origLength)
        {
            curWidth = curLength = origWidth = origLength = 0f;
            if (ribbon.Count == 0) return false;
            var o = new float[18];
            float cMin = float.MaxValue, cMax = float.MinValue, cW = 0f; int cN = 0;
            float oMin = float.MaxValue, oMax = float.MinValue, oW = 0f; int oN = 0;
            foreach (long item in ribbon)
            {
                int cid = (int)(item >> 32), tri = (int)(item & 0xffffffffL);
                var d = _fmCellData[cid];
                if (!FmRoadTriGet(d, tri, o)) continue;
                bool hasOrig = _fmBakedRoadOrig.TryGetValue(item, out var orig);
                for (int k = 0; k < 3; k++)
                {
                    if (o[12 + k] < cMin) cMin = o[12 + k];
                    if (o[12 + k] > cMax) cMax = o[12 + k];
                    cW += o[15 + k]; cN++;
                    float ol = hasOrig ? orig.lon[k] : o[12 + k];
                    float ow = hasOrig ? orig.w[k] : o[15 + k];
                    if (ol < oMin) oMin = ol;
                    if (ol > oMax) oMax = ol;
                    oW += ow; oN++;
                }
            }
            if (cN == 0) return false;
            curWidth = cW / cN;
            if (curWidth < 0.1f) curWidth = 4f; // missing width attribute: assume 4 m so it is still editable
            curLength = Mathf.Max(0f, cMax - cMin);
            origWidth = oN > 0 ? oW / oN : curWidth;
            if (origWidth < 0.1f) origWidth = 4f;
            origLength = oN > 0 ? Mathf.Max(0f, oMax - oMin) : curLength;
            return true;
        }

        /// <summary>Current and original width (m) and length (m) of the ribbon of an edit record.</summary>
        public bool FmEditorBakedRoadMetrics(int[] ribbonEnc, int seedCell, int seedTri, out float curWidth, out float curLength, out float origWidth, out float origLength)
            => FmBakedRoadMetricsCore(FmBakedRibbonList(ribbonEnc, seedCell, seedTri), out curWidth, out curLength, out origWidth, out origLength);

        /// <summary>Current and original width (m) and length (m) of the ribbon that holds the seed triangle.</summary>
        public bool FmEditorBakedRoadMetrics(int seedCell, int seedTri, out float curWidth, out float curLength, out float origWidth, out float origLength)
            => FmEditorBakedRoadMetrics(null, seedCell, seedTri, out curWidth, out curLength, out origWidth, out origLength);

        /// <summary>True when the ribbon of seedCell/seedTri includes triangle cell/tri.</summary>
        public bool FmEditorBakedRoadHasTriangle(int seedCell, int seedTri, int cell, int tri)
        {
            var ribbon = FmCollectRoadRibbon(seedCell, seedTri, out _, out _, out _);
            long want = ((long)cell << 32) | (uint)tri;
            for (int i = 0; i < ribbon.Count; i++) if (ribbon[i] == want) return true;
            return false;
        }

        /// <summary>True when the edit's ribbon includes triangle cell/tri.</summary>
        public bool FmEditorBakedRoadContains(int[] ribbonEnc, int seedCell, int seedTri, int cell, int tri)
        {
            if (ribbonEnc == null || ribbonEnc.Length == 0) return FmEditorBakedRoadHasTriangle(seedCell, seedTri, cell, tri);
            int want = (cell << 20) | (tri & 0xFFFFF);
            for (int i = 0; i < ribbonEnc.Length; i++) if (ribbonEnc[i] == want) return true;
            return false;
        }

        /// <summary>Re-seeds a road pick that landed on a junction sliver (a
        /// triangle with almost no length along the road) to the best
        /// neighbouring ribbon, so every visible road can be selected.</summary>
        public bool FmEditorResolveBakedRoadSeed(ref int cell, ref int tri)
        {
            if (_fmCellData == null || cell < 0 || cell >= _fmCellData.Length) return false;
            var ribbon = FmCollectRoadRibbon(cell, tri, out float lonMin, out float lonMax, out _);
            if (ribbon.Count == 0) return false;
            if (ribbon.Count >= 3 && lonMax - lonMin >= 8f) return true;
            var seed = _fmCellData[cell];
            var so = new float[18];
            if (!FmRoadTriGet(seed, tri, so)) return true;
            var cand = new List<long>();
            var seen = new HashSet<long>();
            var cellsAround = new HashSet<int>();
            for (int k = 0; k < 3; k++)
            {
                float cx = so[k * 3], cz = so[k * 3 + 2];
                int cci = Mathf.Clamp(Mathf.FloorToInt((cx - FM_MIN_X) / FM_CELL), 0, FM_COLS - 1);
                int ccz = Mathf.Clamp(Mathf.FloorToInt((cz - FM_MIN_Z) / FM_CELL), 0, FM_ROWS - 1);
                for (int dz = 0; dz <= 1; dz++)
                for (int di = 0; di <= 1; di++)
                {
                    int nci = cci + di, ncz = ccz + dz;
                    if (nci < 0 || ncz < 0 || nci >= FM_COLS || ncz >= FM_ROWS) continue;
                    cellsAround.Add(ncz * FM_COLS + nci);
                }
            }
            var o = new float[18];
            var seedKeys = new long[3];
            for (int k = 0; k < 3; k++) seedKeys[k] = FmRoadCornerKey(so[k * 3], so[k * 3 + 1], so[k * 3 + 2]);
            foreach (int cid in cellsAround)
            {
                var d = _fmCellData[cid];
                if (d == null) continue;
                int tc = d.roadTop.Count / 9;
                if (d.roadSkinTile != null && d.roadSkinTile.Count < tc) tc = d.roadSkinTile.Count;
                for (int t = 0; t < tc; t++)
                {
                    if (!FmRoadTriGet(d, t, o)) break;
                    if (cid == cell && t == tri) continue;
                    bool share = false;
                    for (int a = 0; a < 3 && !share; a++)
                        for (int m = 0; m < 3; m++)
                            if (seedKeys[a] == FmRoadCornerKey(o[m * 3], o[m * 3 + 1], o[m * 3 + 2])) { share = true; break; }
                    if (!share) continue;
                    long item = ((long)cid << 32) | (uint)t;
                    if (seen.Add(item)) cand.Add(item);
                }
            }
            float curScore = ribbon.Count + Mathf.Max(0f, lonMax - lonMin);
            float bestScore = curScore;
            int bestCell = cell, bestTri = tri;
            var covered = new HashSet<long>(ribbon);
            int tries = 0;
            foreach (long item in cand)
            {
                if (covered.Contains(item)) continue;
                if (++tries > 48) break;
                int cc = (int)(item >> 32), tt = (int)(item & 0xffffffffL);
                var rb = FmCollectRoadRibbon(cc, tt, out float bMin, out float bMax, out _);
                if (rb.Count == 0) continue;
                foreach (long it2 in rb) covered.Add(it2);
                float score = rb.Count + Mathf.Max(0f, bMax - bMin);
                if (score > bestScore + 1f)
                {
                    bestScore = score; bestCell = cc; bestTri = tt;
                }
            }
            if (bestScore > curScore + 1f)
            {
                cell = bestCell; tri = bestTri;
            }
            return true;
        }

        static bool FmRayTri(Ray ray, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(ray.direction, e2);
            float det = Vector3.Dot(e1, p);
            if (det > -1e-7f && det < 1e-7f) return false;
            float inv = 1f / det;
            Vector3 tv = ray.origin - a;
            float u = Vector3.Dot(tv, p) * inv;
            if (u < -0.001f || u > 1.001f) return false;
            Vector3 q = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(ray.direction, q) * inv;
            if (v < -0.001f || u + v > 1.001f) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t > 0f;
        }

        /// <summary>Pick a FullMap road triangle along a ray.</summary>
        public bool FmEditorPickBakedRoad(Ray ray, float maxDist, out FmBakedRoadPick best)
        {
            best = default;
            if (_fmCellData == null) return false;
            var cells = new HashSet<int>();
            for (float t = 0f; t <= maxDist; t += 250f)
            {
                Vector3 p = ray.origin + ray.direction * t;
                int ci = Mathf.FloorToInt((p.x - FM_MIN_X) / FM_CELL);
                int cz = Mathf.FloorToInt((p.z - FM_MIN_Z) / FM_CELL);
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nci = ci + dx, ncz = cz + dz;
                    if (nci < 0 || ncz < 0 || nci >= FM_COLS || ncz >= FM_ROWS) continue;
                    cells.Add(ncz * FM_COLS + nci);
                }
            }
            float bestT = float.MaxValue;
            bool found = false;
            var o = new float[18];
            foreach (int id in cells)
            {
                var d = _fmCellData[id];
                if (d == null) continue;
                int tc = d.roadTop.Count / 9;
                if (d.roadSkinTile != null && d.roadSkinTile.Count < tc) tc = d.roadSkinTile.Count;
                for (int tri = 0; tri < tc; tri++)
                {
                    if (!FmRoadTriGet(d, tri, o)) break;
                    Vector3 a = new Vector3(o[0], o[1], o[2]);
                    Vector3 b = new Vector3(o[3], o[4], o[5]);
                    Vector3 c = new Vector3(o[6], o[7], o[8]);
                    if (!FmRayTri(ray, a, b, c, out float th)) continue;
                    if (th > maxDist || th >= bestT) continue;
                    bestT = th;
                    best = new FmBakedRoadPick
                    {
                        cell = id, tri = tri, kind = d.roadSkinTile[tri], hit = ray.origin + ray.direction * th,
                        width = (o[15] + o[16] + o[17]) / 3f, lon = (o[12] + o[13] + o[14]) / 3f, hitDist = th
                    };
                    found = true;
                }
            }
            return found;
        }

        /// <summary>Test helper: nearest road triangle with valid skin to a world XZ point.</summary>
        public bool FmEditorFindRoadTriangleNear(float x, float z, float maxXZ, out int cell, out int tri, out Vector3 centroid, out float width)
        {
            cell = -1; tri = -1; centroid = default; width = 0f;
            if (_fmCellData == null) return false;
            int ci0 = Mathf.FloorToInt((x - FM_MIN_X) / FM_CELL), cz0 = Mathf.FloorToInt((z - FM_MIN_Z) / FM_CELL);
            float bestD = maxXZ; bool found = false;
            var o = new float[18];
            for (int cz = cz0 - 1; cz <= cz0 + 1; cz++)
            for (int ci = ci0 - 1; ci <= ci0 + 1; ci++)
            {
                if (ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) continue;
                int id = cz * FM_COLS + ci;
                var d = _fmCellData[id];
                if (d == null) continue;
                int tc = d.roadTop.Count / 9;
                if (d.roadSkinTile != null && d.roadSkinTile.Count < tc) tc = d.roadSkinTile.Count;
                for (int t = 0; t < tc; t++)
                {
                    if (!FmRoadTriGet(d, t, o)) break;
                    float w = (o[15] + o[16] + o[17]) / 3f;
                    if (w < 2f || w > 16f) continue;
                    float cx = (o[0] + o[3] + o[6]) / 3f, czz = (o[2] + o[5] + o[8]) / 3f;
                    float dd = Mathf.Sqrt((cx - x) * (cx - x) + (czz - z) * (czz - z));
                    if (dd >= bestD) continue;
                    bestD = dd; found = true;
                    cell = id; tri = t; width = w;
                    centroid = new Vector3(cx, (o[1] + o[4] + o[7]) / 3f, czz);
                }
            }
            return found;
        }

        /// <summary>Restores the ribbon to its original geometry, then applies the
        /// cumulative width / length multipliers relative to that original.
        /// Adds every touched cell id to touchedCells.</summary>
        public bool FmEditorApplyBakedRoad(int[] ribbonEnc, int seedCell, int seedTri, float widthMul, float lengthMul, List<int> touchedCells)
        {
            if (_fmCellData == null) return false;
            widthMul = widthMul > 0.001f ? Mathf.Clamp(widthMul, 0.2f, 8f) : 1f;
            lengthMul = lengthMul > 0.001f ? Mathf.Clamp(lengthMul, 0.25f, 2.5f) : 1f;
            var ribbon = FmBakedRibbonList(ribbonEnc, seedCell, seedTri);
            if (ribbon.Count == 0) return false;
            var o = new float[18];
            // 1) capture originals on first edit and restore them.
            foreach (long item in ribbon)
            {
                int cid = (int)(item >> 32), tri = (int)(item & 0xffffffffL);
                var d = _fmCellData[cid];
                if (d == null) continue;
                touchedCells?.Add(cid);
                if (!FmRoadTriGet(d, tri, o)) continue;
                if (!_fmBakedRoadOrig.TryGetValue(item, out var orig))
                {
                    orig = new FmRoadTriOrig { top = new float[9], lf = new float[3], lon = new float[3], w = new float[3], kind = d.roadSkinTile[tri] };
                    Array.Copy(o, 0, orig.top, 0, 9);
                    for (int k = 0; k < 3; k++) { orig.lf[k] = o[9 + k]; orig.lon[k] = o[12 + k]; orig.w[k] = o[15 + k]; }
                    _fmBakedRoadOrig[item] = orig;
                }
                int b = tri * 9, sb = tri * 3;
                for (int k = 0; k < 9; k++) d.roadTop[b + k] = orig.top[k];
                for (int k = 0; k < 3; k++) { d.roadSkinLf[sb + k] = orig.lf[k]; d.roadSkinLon[sb + k] = orig.lon[k]; d.roadSkinWidth[sb + k] = orig.w[k]; }
            }
            bool changeW = Mathf.Abs(widthMul - 1f) > 0.001f;
            bool changeL = Mathf.Abs(lengthMul - 1f) > 0.001f;
            if (!changeW && !changeL) return true;
            // 2) original lon range -> ribbon midpoint.
            float lonMin = float.MaxValue, lonMax = float.MinValue;
            foreach (long item in ribbon)
            {
                if (!_fmBakedRoadOrig.TryGetValue(item, out var orig)) continue;
                for (int k = 0; k < 3; k++)
                {
                    if (orig.lon[k] < lonMin) lonMin = orig.lon[k];
                    if (orig.lon[k] > lonMax) lonMax = orig.lon[k];
                }
            }
            if (lonMin > lonMax) return true;
            float lonMid = (lonMin + lonMax) * 0.5f;
            // 3) per-vertex tangent (along) and lateral (across) directions,
            // averaged over the ribbon so shared corners move together.
            var acc = new Dictionary<long, FmRoadVertAcc>();
            foreach (long item in ribbon)
            {
                if (!_fmBakedRoadOrig.TryGetValue(item, out var orig)) continue;
                FmRoadVertAcc A(long key)
                {
                    if (!acc.TryGetValue(key, out var v)) { v = new FmRoadVertAcc(); acc[key] = v; }
                    return v;
                }
                var keys = new long[3];
                for (int k = 0; k < 3; k++) keys[k] = FmRoadCornerKey(orig.top[k * 3], orig.top[k * 3 + 1], orig.top[k * 3 + 2]);
                for (int k = 0; k < 3; k++)
                {
                    var v = A(keys[k]);
                    v.lf += orig.lf[k]; v.lon += orig.lon[k]; v.w += orig.w[k]; v.n++;
                }
                // tangent from the lon gradient
                int bi = 0, bj = 1; float bd = Mathf.Abs(orig.lon[0] - orig.lon[1]);
                for (int a = 0; a < 3; a++)
                for (int b2 = a + 1; b2 < 3; b2++)
                {
                    float dd = Mathf.Abs(orig.lon[a] - orig.lon[b2]);
                    if (dd > bd) { bd = dd; bi = a; bj = b2; }
                }
                if (bd > 0.05f)
                {
                    float dlon = orig.lon[bi] - orig.lon[bj];
                    float tx = (orig.top[bi * 3] - orig.top[bj * 3]) / dlon;
                    float tz = (orig.top[bi * 3 + 2] - orig.top[bj * 3 + 2]) / dlon;
                    float tl = Mathf.Sqrt(tx * tx + tz * tz);
                    if (tl > 0.01f)
                    {
                        tx /= tl; tz /= tl;
                        for (int k = 0; k < 3; k++) { var v = A(keys[k]); v.tx += tx; v.tz += tz; }
                    }
                }
                // lateral from the lf gradient
                bi = 0; bj = 1; bd = Mathf.Abs(orig.lf[0] - orig.lf[1]);
                for (int a = 0; a < 3; a++)
                    for (int b2 = a + 1; b2 < 3; b2++)
                    {
                        float dd = Mathf.Abs(orig.lf[a] - orig.lf[b2]);
                        if (dd > bd) { bd = dd; bi = a; bj = b2; }
                    }
                if (bd > 0.15f)
                {
                    float dlf = orig.lf[bi] - orig.lf[bj];
                    float lx = (orig.top[bi * 3] - orig.top[bj * 3]) / dlf;
                    float lz = (orig.top[bi * 3 + 2] - orig.top[bj * 3 + 2]) / dlf;
                    float ll = Mathf.Sqrt(lx * lx + lz * lz);
                    if (ll > 0.01f)
                    {
                        lx /= ll; lz /= ll;
                        for (int k = 0; k < 3; k++) { var v = A(keys[k]); v.lx += lx; v.lz += lz; }
                    }
                }
            }
            // 4) displace vertices and rewrite the skin attributes.
            foreach (long item in ribbon)
            {
                int cid = (int)(item >> 32), tri = (int)(item & 0xffffffffL);
                var d = _fmCellData[cid];
                if (d == null || !_fmBakedRoadOrig.TryGetValue(item, out var orig)) continue;
                int b = tri * 9, sb = tri * 3;
                for (int k = 0; k < 3; k++)
                {
                    long key = FmRoadCornerKey(orig.top[k * 3], orig.top[k * 3 + 1], orig.top[k * 3 + 2]);
                    float dx = 0f, dz = 0f;
                    float lfA = orig.lf[k], lonA = orig.lon[k], wA = orig.w[k];
                    if (acc.TryGetValue(key, out var v) && v.n > 0)
                    {
                        // Canonical per-corner values: every triangle copy of a
                        // corner gets the same move and skin, so shared corners
                        // stay welded after a big resize.
                        lfA = v.lf / v.n; lonA = v.lon / v.n; wA = v.w / v.n;
                        float ll = Mathf.Sqrt(v.lx * v.lx + v.lz * v.lz);
                        if (wA < 0.05f) wA = 4f; // missing width attribute: treat as 4 m
                        if (changeW && ll > 0.01f)
                        {
                            float u = (lfA - 0.5f) * wA;
                            dx += v.lx / ll * u * (widthMul - 1f);
                            dz += v.lz / ll * u * (widthMul - 1f);
                        }
                        float tl = Mathf.Sqrt(v.tx * v.tx + v.tz * v.tz);
                        if (changeL && tl > 0.01f)
                        {
                            float along = (lonA - lonMid) * (lengthMul - 1f);
                            dx += v.tx / tl * along;
                            dz += v.tz / tl * along;
                        }
                    }
                    d.roadTop[b + k * 3] = orig.top[k * 3] + dx;
                    d.roadTop[b + k * 3 + 1] = orig.top[k * 3 + 1];
                    d.roadTop[b + k * 3 + 2] = orig.top[k * 3 + 2] + dz;
                    d.roadSkinLf[sb + k] = lfA;
                    d.roadSkinLon[sb + k] = lonMid + (lonA - lonMid) * lengthMul;
                    d.roadSkinWidth[sb + k] = wA * widthMul;
                }
            }
            return true;
        }

        /// <summary>Centre line of the edited ribbon (for the editor selection line).</summary>
        public void FmEditorBakedRoadCenterline(int[] ribbonEnc, int seedCell, int seedTri, List<Vector3> pts)
        {
            if (pts == null) return;
            pts.Clear();
            var ribbon = FmBakedRibbonList(ribbonEnc, seedCell, seedTri);
            if (ribbon.Count == 0) return;
            var samples = new List<Vector4>(); // x, y, z, lon
            var o = new float[18];
            foreach (long item in ribbon)
            {
                int cid = (int)(item >> 32), tri = (int)(item & 0xffffffffL);
                var d = _fmCellData[cid];
                if (!FmRoadTriGet(d, tri, o)) continue;
                int bi = 0, bj = 1; float bd = Mathf.Abs(o[9] - o[10]);
                for (int a = 0; a < 3; a++)
                    for (int b2 = a + 1; b2 < 3; b2++)
                    {
                        float dd = Mathf.Abs(o[9 + a] - o[9 + b2]);
                        if (dd > bd) { bd = dd; bi = a; bj = b2; }
                    }
                if (bd < 0.15f) continue;
                float dlf = o[9 + bi] - o[9 + bj];
                float lx = (o[bi * 3] - o[bj * 3]) / dlf, lz = (o[bi * 3 + 2] - o[bj * 3 + 2]) / dlf;
                for (int k = 0; k < 3; k++)
                {
                    float u = (o[9 + k] - 0.5f) * o[15 + k];
                    samples.Add(new Vector4(o[k * 3] - lx * u, o[k * 3 + 1], o[k * 3 + 2] - lz * u, o[12 + k]));
                }
            }
            if (samples.Count == 0) return;
            samples.Sort((a, b) => a.w.CompareTo(b.w));
            float lon0 = samples[0].w, lon1 = samples[samples.Count - 1].w;
            float span = Mathf.Max(1f, lon1 - lon0);
            int bins = Mathf.Clamp(Mathf.CeilToInt(span / 4f), 2, 600);
            float step = span / bins;
            int idx = 0;
            for (int bi = 0; bi < bins; bi++)
            {
                float lo = lon0 + bi * step, hi = lo + step;
                float sx = 0f, sy = 0f, sz = 0f; int n = 0;
                while (idx < samples.Count && samples[idx].w <= hi)
                {
                    if (samples[idx].w >= lo)
                    {
                        sx += samples[idx].x; sy += samples[idx].y; sz += samples[idx].z; n++;
                    }
                    idx++;
                }
                if (n > 0) pts.Add(new Vector3(sx / n, sy / n + 0.9f, sz / n));
            }
        }

        /// <summary>Applies the baked-road edits saved in fullmap_edits.json
        /// right after terrain shaping, before LODs / conform / anchors are
        /// derived from roadTop.</summary>
        void ApplyFmEditorBakedRoads()
        {
            EnsureFmEdits();
            if (_fmEdits == null || _fmEdits.bakedRoads == null || _fmEdits.bakedRoads.Length == 0 || _fmCellData == null) return;
            int n = 0;
            foreach (var e in _fmEdits.bakedRoads)
            {
                if (e == null) continue;
                if (FmEditorApplyBakedRoad(e.ribbon, e.seedCell, e.seedTri, e.widthMul, e.lengthMul, null)) n++;
            }
            Debug.Log($"FullMapEdits: applied {n}/{_fmEdits.bakedRoads.Length} baked road edits");
        }

        /// <summary>Re-conforms cells around edited roads and rebuilds the
        /// streamed ones so width / length edits show live.</summary>
        public void FmEditorRefreshRoadCells(List<int> cellIds)
        {
            if (cellIds == null || cellIds.Count == 0 || _fmCellData == null) return;
            var conf = new HashSet<long>();
            foreach (int cid in cellIds)
            {
                if (cid < 0 || cid >= _fmCellData.Length) continue;
                var d = _fmCellData[cid];
                if (d == null) continue;
                for (int dz = -1; dz <= 1; dz++)
                for (int di = -1; di <= 1; di++)
                {
                    int ci = d.ci + di, cz = d.cz + dz;
                    if (ci < 0 || cz < 0 || ci >= FM_COLS || cz >= FM_ROWS) continue;
                    long k = ((long)cz << 32) | (uint)ci;
                    if (!conf.Add(k)) continue;
                    FmEditorConformCell(ci, cz);
                }
            }
            foreach (int cid in cellIds) FmEditorRebuildCellId(cid);
        }

        public bool FmEditorSaveFile(FmEditData data, string path)
        {
            try
            {
                if (data == null) return false;
                data.version = 1;
                if (data.heightPatches == null) data.heightPatches = new FmEditHeightPatch[0];
                if (data.objects == null) data.objects = new FmEditObject[0];
                if (data.roads == null) data.roads = new FmEditRoad[0];
                if (data.textures == null) data.textures = new FmEditTexture[0];
                if (data.mapObjects == null) data.mapObjects = new FmEditMapObj[0];
                if (data.bakedRoads == null) data.bakedRoads = new FmEditBakedRoad[0];
                string json = JsonUtility.ToJson(data);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, json);
                Debug.Log($"FullMapEdits: saved {json.Length} bytes to {path}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("FullMapEdits: save failed: " + e.Message);
                return false;
            }
        }
    }
}
