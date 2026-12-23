using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Real forest / woodland / park / orchard polygons extracted from the
    /// OSM XML extracts (Tools/extract_fullmap_forests.js) into
    /// Resources/Data/fullmap_forests.json. This is the same open land-cover
    /// data Google Maps draws forest green from, so oak placement can follow
    /// actual forest instead of only procedural noise.
    ///
    /// Coordinates are FullMap world metres (X east, Z north, Y up), the same
    /// projection as fullmap.bytes (Tools/verify_fullmap_osm.js).
    /// </summary>
    public static class FullMapForests
    {
        [Serializable] public class FmForestPoly
        {
            public int k;          // kind index into FmForestFile.kinds
            public float w = 1f;    // forest weight 0..1
            public float[] o;      // outer ring, flat [x0,z0,x1,z1,...]
            public float[] h;      // all hole rings concatenated
            public int[] hc;       // vertices per hole ring
        }

        [Serializable] public class FmForestTile
        {
            public string tile;
            public FmForestPoly[] polys;
        }

        [Serializable] public class FmForestFile
        {
            public string[] kinds;
            public FmForestTile[] tiles;
        }

        // World rect of the FullMap (fullmap.bytes layout, see
        // Tools/convert_fullmap.js / verify_fullmap_osm.js).
        public const float WorldX0 = -10400f, WorldX1 = 10400f;
        public const float WorldZ0 = -15234.96f, WorldZ1 = 13000f;
        public const float TileW = 5200f, TileH = 5200f, RowFTileH = 2234.96f;

        struct Poly
        {
            public float w;
            public float[] rings;   // flat xz of every ring (outer first)
            public int[] ringStart; // start index (in floats) per ring
            public int[] ringLen;   // vertex count per ring
            public float minX, minZ, maxX, maxZ;
        }

        static bool _loaded;
        // Keyed by packed tile index (row * 4 + col) to keep the per-tree hot
        // path allocation-free (no string tile names).
        static readonly Dictionary<int, List<Poly>> _byTile = new Dictionary<int, List<Poly>>();
        static string[] _kinds = Array.Empty<string>();
        static int _polyCount;
        static float _areaM2;

        public static int PolyCount { get { EnsureLoaded(); return _polyCount; } }
        public static float AreaKm2 { get { EnsureLoaded(); return _areaM2 / 1e6f; } }
        public static string[] Kinds { get { EnsureLoaded(); return _kinds; } }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            var json = Resources.Load<TextAsset>("Data/fullmap_forests");
            if (json == null) { Debug.LogWarning("FullMapForests: Resources/Data/fullmap_forests.json missing"); return; }
            FmForestFile file = null;
            try { file = JsonUtility.FromJson<FmForestFile>(json.text); }
            catch (Exception e) { Debug.LogWarning("FullMapForests: parse failed " + e.Message); }
            if (file == null || file.tiles == null) return;
            _kinds = file.kinds ?? Array.Empty<string>();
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
                    int holeVerts = 0;
                    if (p.h != null && p.hc != null) for (int i = 0; i < p.hc.Length; i++) holeVerts += p.hc[i];
                    var rings = new float[p.o.Length + (p.h != null ? p.h.Length : 0)];
                    Array.Copy(p.o, rings, p.o.Length);
                    if (p.h != null) Array.Copy(p.h, 0, rings, p.o.Length, p.h.Length);
                    int ringCount = 1 + (p.hc != null ? p.hc.Length : 0);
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
                    list.Add(new Poly { w = Mathf.Clamp01(p.w), rings = rings, ringStart = starts, ringLen = lens, minX = mnx, minZ = mnz, maxX = mxx, maxZ = mxz });
                    _polyCount++;
                    // Shoe-lace area of the outer ring (minus holes).
                    _areaM2 += Math.Abs(RingArea(rings, 0, nverts));
                    for (int i = 1; i < ringCount; i++) _areaM2 -= Math.Abs(RingArea(rings, starts[i], lens[i]));
                }
                _byTile[tileKey] = list;
            }
            _areaM2 = Mathf.Max(0f, _areaM2);
            Debug.Log($"FullMapForests: {_polyCount} polygons, {AreaKm2:F1} km2 across {_byTile.Count} tiles ({string.Join(",", _kinds)})");
        }

        static float RingArea(float[] pts, int start, int n)
        {
            float a = 0f;
            int s = start;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = pts[s + i * 2], zi = pts[s + i * 2 + 1];
                float xj = pts[s + j * 2], zj = pts[s + j * 2 + 1];
                a += xj * zi - xi * zj;
            }
            return a * 0.5f;
        }

        /// <summary>Packed tile index (row*4+col) containing a world position.</summary>
        public static int TileIndexAt(float x, float z)
        {
            int col = Mathf.Clamp((int)Mathf.Floor((x - WorldX0) / TileW), 0, 3);
            float dNorth = WorldZ1 - z;
            int row;
            if (dNorth < TileH * 5f) row = Mathf.Clamp((int)Mathf.Floor(Mathf.Max(0f, dNorth) / TileH), 0, 4);
            else row = 5;
            return row * 4 + col;
        }

        /// <summary>Tile id ("A1".."F4") containing a world position (debug/UI).</summary>
        public static string TileAt(float x, float z)
        {
            int k = TileIndexAt(x, z);
            return (char)('A' + k / 4) + ((k % 4) + 1).ToString();
        }

        static int TileKey(string tile)
        {
            if (string.IsNullOrEmpty(tile) || tile.Length < 2) return -1;
            int row = tile[0] - 'A';
            int col = tile[1] - '1';
            if (row < 0 || row > 5 || col < 0 || col > 3) return -1;
            return row * 4 + col;
        }

        /// <summary>
        /// Forest weight at a world position: 0 = no forest polygon,
        /// otherwise the polygon weight (0.35 protected area .. 1.0 wood).
        /// Allocation-free (packed tile index lookup).
        /// </summary>
        public static float WeightAt(float x, float z)
        {
            EnsureLoaded();
            if (_byTile.Count == 0) return 0f;
            if (!_byTile.TryGetValue(TileIndexAt(x, z), out var list)) return 0f;
            float best = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) continue;
                // Even-odd across outer + holes: holes are separate rings and
                // XOR out naturally regardless of winding.
                bool inside = false;
                for (int r = 0; r < p.ringStart.Length; r++)
                    if (PointInRing(p.rings, p.ringStart[r], p.ringLen[r], x, z)) inside = !inside;
                if (inside && p.w > best) best = p.w;
            }
            return best;
        }

        public static bool Inside(float x, float z) => WeightAt(x, z) > 0f;

        /// <summary>
        /// Smoothed forest weight (5 taps over ~44 m): feathers hard OSM
        /// polygon edges across the coarse terrain grid (27 m LOD0 / 41 m LOD1)
        /// so forest colour and forest-floor blending fade in instead of
        /// drawing dark square patches on hillsides.
        /// </summary>
        public static float WeightSoftAt(float x, float z)
        {
            float w = WeightAt(x, z) * 0.40f;
            w += WeightAt(x + 22f, z + 22f) * 0.15f;
            w += WeightAt(x - 22f, z + 22f) * 0.15f;
            w += WeightAt(x + 22f, z - 22f) * 0.15f;
            w += WeightAt(x - 22f, z - 22f) * 0.15f;
            return w;
        }

        /// <summary>True when any forest polygon bbox overlaps a world XZ rect
        /// (used per 650 m cell to decide whether it needs forest density).</summary>
        public static bool OverlapsRect(float x0, float z0, float x1, float z1)
        {
            EnsureLoaded();
            if (_byTile.Count == 0) return false;
            // A rect can touch up to a handful of tiles; test each centre and
            // corner tile id.
            for (int i = 0; i <= 1; i++)
            {
                for (int j = 0; j <= 1; j++)
                {
                    float x = i == 0 ? x0 : x1, z = j == 0 ? z0 : z1;
                    if (!_byTile.TryGetValue(TileIndexAt(x, z), out var list)) continue;
                    for (int p = 0; p < list.Count; p++)
                    {
                        var q = list[p];
                        if (q.minX <= x1 && q.maxX >= x0 && q.minZ <= z1 && q.maxZ >= z0) return true;
                    }
                }
            }
            return false;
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
