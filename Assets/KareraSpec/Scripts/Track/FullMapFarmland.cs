using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Real farm-field polygons extracted from the OSM XML extracts
    /// (Tools/extract_fullmap_farmland.js) into Resources/Data/fullmap_farmland.json
    /// and sorted into three kinds:
    ///   corn     - upland field, mean elevation >= 150 m, mean slope <= 22 deg
    ///              (rainfed upland corn: flat upland plains, rolling hills
    ///              and mountain-side fields up to ~22 deg)
    ///   paddy    - lowland flooded field, OSM crop=rice or (elev < 150 m, slope <= 4 deg)
    ///   farmland - any other OSM landuse=farmland field (lowland fields
    ///              outside the flat paddy band, very steep plots > 22 deg)
    /// OSM has no corn/maize crop tags in this area (only one crop=rice way),
    /// so the corn / paddy split is a terrain rule (Cagayan Valley: rice on
    /// the flat irrigated valley floor, corn on the uplands and hills;
    /// NVSU 2016 / DA: Quirino corn is mostly on sloping upland ground). See
    /// Docs/AgentsCookbook.md "Farm fields and corn".
    /// Coordinates are FullMap world metres (X east, Z north, Y up), the same
    /// projection as fullmap.bytes (Tools/verify_fullmap_osm.js).
    /// </summary>
    public static class FullMapFarmland
    {
        [Serializable] public class FarmPoly
        {
            public int k;          // kind index into FarmFile.kinds
            public float e;        // mean elevation (m)
            public float s;        // mean slope (deg)
            public float a;        // area (m2)
            public float[] o;      // outer ring, flat [x0,z0,x1,z1,...]
            public float[] h;      // all hole rings concatenated
            public int[] hc;       // vertices per hole ring
        }

        [Serializable] public class FarmTile
        {
            public string tile;
            public FarmPoly[] polys;
        }

        [Serializable] public class FarmFile
        {
            public string[] kinds;
            public FarmTile[] tiles;
        }

        // A loaded polygon with rings merged into one flat array.
        public struct Poly
        {
            public int kind;
            public float area;
            public float[] rings;   // flat xz of every ring (outer first)
            public int[] ringStart; // start index (in floats) per ring
            public int[] ringLen;   // vertex count per ring
            public float minX, minZ, maxX, maxZ;
        }

        static bool _loaded;
        static readonly Dictionary<int, List<Poly>> _byTile = new Dictionary<int, List<Poly>>();
        static string[] _kinds = Array.Empty<string>();
        static int _cornKind = 0, _paddyKind = 1;
        static int _polyCount;
        static readonly int[] _kindCount = new int[8];
        static readonly float[] _kindArea = new float[8];
        static float _areaM2;
        static int _cornCount;
        static float _cornAreaM2;

        /// <summary>Kind index of "corn" in the JSON kinds array (0 in the shipped file).</summary>
        public static int CornKind { get { EnsureLoaded(); return _cornKind; } }
        public static int PaddyKind { get { EnsureLoaded(); return _paddyKind; } }
        public static int PolyCount { get { EnsureLoaded(); return _polyCount; } }
        public static int CornCount { get { EnsureLoaded(); return _cornCount; } }
        public static float CornAreaKm2 { get { EnsureLoaded(); return _cornAreaM2 / 1e6f; } }
        public static float AreaKm2 { get { EnsureLoaded(); return _areaM2 / 1e6f; } }
        public static int KindCount(int kind) { EnsureLoaded(); return kind >= 0 && kind < _kindCount.Length ? _kindCount[kind] : 0; }
        public static float KindAreaKm2(int kind) { EnsureLoaded(); return kind >= 0 && kind < _kindArea.Length ? _kindArea[kind] / 1e6f : 0f; }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            var json = Resources.Load<TextAsset>("Data/fullmap_farmland");
            if (json == null) { Debug.LogWarning("FullMapFarmland: Resources/Data/fullmap_farmland.json missing"); return; }
            FarmFile file = null;
            try { file = JsonUtility.FromJson<FarmFile>(json.text); }
            catch (Exception e) { Debug.LogWarning("FullMapFarmland: parse failed " + e.Message); }
            if (file == null || file.tiles == null) return;
            _kinds = file.kinds ?? Array.Empty<string>();
            _cornKind = Mathf.Max(0, Array.IndexOf(_kinds, "corn"));
            _paddyKind = Mathf.Max(0, Array.IndexOf(_kinds, "paddy"));
            foreach (var t in file.tiles)
            {
                if (t == null || t.polys == null || string.IsNullOrEmpty(t.tile)) continue;
                int tileKey = TileKey(t.tile);
                if (tileKey < 0) continue;
                var list = new List<Poly>(t.polys.Length);
                foreach (var p in t.polys)
                {
                    if (p == null || p.o == null || p.o.Length < 8) continue;
                    int nverts = p.o.Length / 2;
                    var rings = new float[p.o.Length + (p.h != null ? p.h.Length : 0)];
                    Array.Copy(p.o, rings, p.o.Length);
                    if (p.h != null) Array.Copy(p.h, 0, rings, p.o.Length, p.h.Length);
                    int holeN = p.hc != null ? p.hc.Length : 0;
                    int ringCount = 1 + holeN;
                    var starts = new int[ringCount];
                    var lens = new int[ringCount];
                    starts[0] = 0; lens[0] = nverts;
                    int at = nverts;
                    for (int i = 1; i < ringCount; i++)
                    {
                        starts[i] = at * 2;
                        lens[i] = p.hc[i - 1];
                        at += p.hc[i - 1];
                    }
                    float mnx = float.MaxValue, mnz = float.MaxValue, mxx = float.MinValue, mxz = float.MinValue;
                    for (int i = 0; i < p.o.Length; i += 2)
                    {
                        float x = p.o[i], z = p.o[i + 1];
                        if (x < mnx) mnx = x; if (x > mxx) mxx = x;
                        if (z < mnz) mnz = z; if (z > mxz) mxz = z;
                    }
                    int k = Mathf.Clamp(p.k, 0, _kindCount.Length - 1);
                    list.Add(new Poly { kind = k, area = p.a, rings = rings, ringStart = starts, ringLen = lens, minX = mnx, minZ = mnz, maxX = mxx, maxZ = mxz });
                    _polyCount++;
                    _kindCount[k]++;
                    _kindArea[k] += Mathf.Max(0f, p.a);
                    _areaM2 += Mathf.Max(0f, p.a);
                    if (k == _cornKind) { _cornCount++; _cornAreaM2 += Mathf.Max(0f, p.a); }
                }
                _byTile[tileKey] = list;
            }
            string parts = "";
            for (int k = 0; k < _kinds.Length; k++) parts += $"{(parts.Length > 0 ? ", " : "")}{_kinds[k]} {_kindCount[k]} ({_kindArea[k] / 1e6f:F1} km2)";
            Debug.Log($"FullMapFarmland: {_polyCount} fields, {AreaKm2:F1} km2 across {_byTile.Count} tiles ({parts})");
        }

        static int TileKey(string tile)
        {
            if (string.IsNullOrEmpty(tile) || tile.Length < 2) return -1;
            int row = tile[0] - 'A';
            int col = tile[1] - '1';
            if (row < 0 || row > 5 || col < 0 || col > 3) return -1;
            return row * 4 + col;
        }

        static bool TileRect(int tileKey, out float x0, out float z0, out float x1, out float z1)
        {
            int row = tileKey / 4, col = tileKey % 4;
            x0 = FullMapForests.WorldX0 + col * FullMapForests.TileW;
            x1 = x0 + FullMapForests.TileW;
            z1 = FullMapForests.WorldZ1 - row * FullMapForests.TileH;
            z0 = z1 - (row == 5 ? FullMapForests.RowFTileH : FullMapForests.TileH);
            return true;
        }

        /// <summary>
        /// Farm-field kind at a world position: -1 = no field polygon, else the
        /// kind index (corn 0, paddy 1, farmland 2). Overlapping polygons resolve
        /// to the lowest kind index (corn first). Allocation-free.
        /// </summary>
        public static int KindAt(float x, float z)
        {
            EnsureLoaded();
            if (_byTile.Count == 0) return -1;
            if (!_byTile.TryGetValue(FullMapForests.TileIndexAt(x, z), out var list)) return -1;
            int best = int.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p.kind >= best) continue;
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) continue;
                if (InRings(p, x, z)) best = p.kind;
            }
            return best == int.MaxValue ? -1 : best;
        }

        public static bool CornAt(float x, float z)
        {
            EnsureLoaded();
            if (_byTile.Count == 0) return false;
            if (!_byTile.TryGetValue(FullMapForests.TileIndexAt(x, z), out var list)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p.kind != _cornKind) continue;
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) continue;
                if (InRings(p, x, z)) return true;
            }
            return false;
        }

        /// <summary>True when any field polygon of this kind has its bbox over a world rect.</summary>
        public static bool OverlapsRect(float x0, float z0, float x1, float z1, int kind)
        {
            EnsureLoaded();
            if (_byTile.Count == 0) return false;
            for (int key = 0; key < 24; key++)
            {
                if (!_byTile.TryGetValue(key, out var list)) continue;
                TileRect(key, out float tx0, out float tz0, out float tx1, out float tz1);
                if (tx1 < x0 || tx0 > x1 || tz1 < z0 || tz0 > z1) continue;
                for (int p = 0; p < list.Count; p++)
                {
                    var q = list[p];
                    if (q.kind != kind) continue;
                    if (q.minX <= x1 && q.maxX >= x0 && q.minZ <= z1 && q.maxZ >= z0) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Collects every polygon of the given kind whose bbox overlaps the world
        /// rect (corn scatter per 650 m cell). The list is cleared first; the
        /// Poly values point at the loaded ring arrays (no copies).
        /// </summary>
        public static void QueryRect(float x0, float z0, float x1, float z1, int kind, List<Poly> into)
        {
            into.Clear();
            EnsureLoaded();
            if (_byTile.Count == 0) return;
            for (int key = 0; key < 24; key++)
            {
                if (!_byTile.TryGetValue(key, out var list)) continue;
                TileRect(key, out float tx0, out float tz0, out float tx1, out float tz1);
                if (tx1 < x0 || tx0 > x1 || tz1 < z0 || tz0 > z1) continue;
                for (int p = 0; p < list.Count; p++)
                {
                    var q = list[p];
                    if (q.kind != kind) continue;
                    if (q.minX <= x1 && q.maxX >= x0 && q.minZ <= z1 && q.maxZ >= z0) into.Add(q);
                }
            }
        }

        /// <summary>Point-in-polygon for a loaded field polygon (outer ring minus holes).</summary>
        public static bool Inside(in Poly p, float x, float z)
        {
            if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) return false;
            return InRings(p, x, z);
        }

        static bool InRings(in Poly p, float x, float z)
        {
            bool inside = false;
            for (int r = 0; r < p.ringStart.Length; r++)
                if (PointInRing(p.rings, p.ringStart[r], p.ringLen[r], x, z)) inside = !inside;
            return inside;
        }

        static bool PointInRing(float[] pts, int start, int n, float x, float z)
        {
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = pts[start + i * 2], zi = pts[start + i * 2 + 1];
                float xj = pts[start + j * 2], zj = pts[start + j * 2 + 1];
                if (((zi > z) != (zj > z)) && (x < (xj - xi) * (z - zi) / (zj - zi) + xi)) inside = !inside;
            }
            return inside;
        }
    }
}
