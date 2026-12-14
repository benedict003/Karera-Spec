using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Final map verification for both shipped tracks (quirino, malico):
    /// terrain-mesh seam vs the shared ground grid, kerb step, ground never
    /// poking through asphalt, POI distances to the centreline, vegetation
    /// grounding. Builds each track in edit mode. Output: MAPVERIFY lines.
    /// </summary>
    public static class MapCheckVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("MAPVERIFY START both-tracks height/topology/seam verification");
            RunGuarded("quirino", () => TestTrack("quirino"));
            RunGuarded("malico", () => TestTrack("malico"));
            Debug.Log($"MAPVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        // Malico POIs in game-frame world coords, from the swarm's verification
        // against real OSM/Google positions (endpoint-anchored fit of the real
        // N114 segment). The old screenshot-pixel expectations are obsolete:
        // the corrected road legitimately moved up to ~170 m from them.
        // Hingi Falls / Jhenfer / Sang-Atan / Cristina's could not be located
        // on any map or web source, so they are not asserted here.
        static readonly (string name, float wx, float wz)[] MalicoPois =
        {
            ("CorlandiaFarm_A", 856f, 144f),
            ("MalicoRockView", 528f, 179f),
            ("MalicoViewpoint", 370f, 253f),
            ("CupOfStories", 91f, -105f),
            ("MalicoWaterfalls", 224f, -368f),
            ("TamangDiKalit", -698f, -592f),
        };

        static Vector2 MalicoPxToWorld(float px, float py) => new Vector2((px - 600f) * 1.6f, -(py - 415f) * 1.6f); // legacy: Corlandia start check only

        static void TestTrack(string id)
        {
            GameData.Load();
            var def = GameData.TrackById(id);
            var go = new GameObject("TB_mapcheck_" + id);
            try
            {
                var tb = go.AddComponent<TrackBuilder>();
                tb.BuildTrack(def);
                var profile = tb.Profile;

                // Centreline samples for distance queries (~10 m spacing).
                var centre = new List<Vector3>();
                var centreS = new List<float>();
                for (float s = 0f; s < profile.Length; s += 10f) { centre.Add(profile.FrameAt(s).Position); centreS.Add(s); }
                float NearestDist(Vector3 p)
                {
                    float best = float.MaxValue;
                    foreach (var c in centre)
                    {
                        float dx = p.x - c.x, dz = p.z - c.z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 < best) best = d2;
                    }
                    return Mathf.Sqrt(best);
                }
                float NearestS(Vector3 p)
                {
                    float best = float.MaxValue; float bs = 0f;
                    for (int i = 0; i < centre.Count; i++)
                    {
                        float dx = p.x - centre[i].x, dz = p.z - centre[i].z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 < best) { best = d2; bs = centreS[i]; }
                    }
                    return bs;
                }

                // A1: terrain mesh seam — far-from-road verts sit on the grid.
                Mesh terrainMesh = null;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                    if (mf.sharedMesh != null && mf.sharedMesh.name == "Terrain") { terrainMesh = mf.sharedMesh; break; }
                float seamMax = 0f; int seamN = 0;
                if (terrainMesh != null)
                {
                    // Ribbon reach is <=34m beyond the kerb (~41m from centreline
                    // on straights): verts that far out sit on the grid (t=1).
                    var verts = terrainMesh.vertices;
                    for (int i = 0; i < verts.Length; i += 25)
                    {
                        var v = verts[i];
                        if (NearestDist(v) < 38f) continue;
                        float gy = tb.BaseGroundY(new Vector3(v.x, 0f, v.z));
                        seamMax = Mathf.Max(seamMax, Mathf.Abs(v.y - gy));
                        seamN++;
                    }
                }
                Check($"A1.seam[{id}]", terrainMesh != null && seamN > 50 && seamMax < 0.06f,
                    $"terrain={(terrainMesh != null)} outerVerts={seamN} maxSeamDiff={N(seamMax)}m (limit 0.06)");

                // A2: kerb step — terrain at kerb edge never above banked edge, no cliff.
                float kerbAbove = float.MinValue, kerbBelow = float.MaxValue;
                for (float s = 0f; s < profile.Length; s += 20f)
                {
                    var f = profile.FrameAt(s);
                    foreach (float sgn in new[] { -1f, 1f })
                    {
                        float edge = f.HalfWidth * 1.18f;
                        float ty = tb.TerrainHeightAt(f, sgn * edge, s);
                        float edgeY = f.Position.y - sgn * edge * f.BankSlope;
                        kerbAbove = Mathf.Max(kerbAbove, ty - edgeY);
                        kerbBelow = Mathf.Min(kerbBelow, ty - edgeY);
                    }
                }
                Check($"A2.kerb[{id}]", kerbAbove <= 0.02f && kerbBelow >= -1.2f,
                    $"terrainVsEdge above={N(kerbAbove)} below={N(kerbBelow)} (limits +0.02 / -1.2)");

                // A3: ground never pokes through asphalt at centreline.
                float poke = float.MinValue;
                for (float s = 0f; s < profile.Length; s += 10f)
                {
                    var f = profile.FrameAt(s);
                    float gy = tb.BaseGroundY(f.Position);
                    poke = Mathf.Max(poke, gy - f.Position.y);
                }
                Check($"A3.asphaltSafety[{id}]", poke <= 0.05f, $"maxGroundMinusRoad={N(poke)}m (limit +0.05)");

                // A4: POI / landmark locations.
                if (id == "malico")
                {
                    float worst = 0f; string worstName = "";
                    foreach (var poi in MalicoPois)
                    {
                        float d = NearestDist(new Vector3(poi.wx, 0f, poi.wz));
                        if (d > worst) { worst = d; worstName = poi.name; }
                    }
                    // Start line sits at Corlandia (profile s=0 = first point).
                    var p0 = profile.FrameAt(0f).Position;
                    var cor = MalicoPxToWorld(1150f, 330f);
                    float corD = Vector2.Distance(new Vector2(p0.x, p0.z), cor);
                    Check("A4.pois[malico]", worst < 45f && corD < 60f,
                        $"worstPoi={worstName} dist={N(worst)}m (limit 45) corlandiaStartDist={N(corD)}m");
                }
                else
                {
                    bool hasCircle = false, hasStore = false;
                    foreach (var tr in tb.Root.GetComponentsInChildren<Transform>(true))
                    {
                        string ln = tr.name.ToLowerInvariant();
                        if (ln.Contains("circle")) hasCircle = true;
                        if (ln.Contains("seven") || ln.Contains("store") || ln.Contains("mart")) hasStore = true;
                    }
                    Check("A4.landmarks[quirino]", hasCircle && hasStore,
                        $"townCircle={hasCircle} store={hasStore}");
                }

                // B1: vegetation grounding vs the actual TERRAIN MESH surface,
                // barycentric-exact at each vertex XZ. On switchback overlaps
                // several triangles can contain the point; the surface the
                // vertex was placed on is the containing triangle closest in Y.
                var triBuckets = new Dictionary<long, List<int>>();
                long CellKey(float x, float z) => ((long)(Mathf.FloorToInt(x / 10f) + 10000)) * 100000L + (Mathf.FloorToInt(z / 10f) + 10000);
                var tverts = terrainMesh != null ? terrainMesh.vertices : null;
                var ttris = terrainMesh != null ? terrainMesh.triangles : null;
                if (tverts != null && ttris != null)
                {
                    for (int t = 0; t + 2 < ttris.Length; t += 3)
                    {
                        var a = tverts[ttris[t]]; var b = tverts[ttris[t + 1]]; var c = tverts[ttris[t + 2]];
                        long k = CellKey((a.x + b.x + c.x) / 3f, (a.z + b.z + c.z) / 3f);
                        if (!triBuckets.TryGetValue(k, out var l)) { l = new List<int>(); triBuckets[k] = l; }
                        l.Add(t);
                    }
                }
                float SurfaceYAt(float x, float z, float refY, out bool found)
                {
                    found = false;
                    float bestDy = float.MaxValue, bestY = 0f;
                    int cx = Mathf.FloorToInt(x / 10f), cz = Mathf.FloorToInt(z / 10f);
                    for (int ox = -2; ox <= 2; ox++) for (int oz = -2; oz <= 2; oz++)
                    {
                        long k = ((long)(cx + ox + 10000)) * 100000L + (cz + oz + 10000);
                        if (!triBuckets.TryGetValue(k, out var l)) continue;
                        foreach (int t in l)
                        {
                            var a = tverts[ttris[t]]; var b = tverts[ttris[t + 1]]; var c = tverts[ttris[t + 2]];
                            float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                            if (Mathf.Abs(d) < 1e-9f) continue;
                            float w0 = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d;
                            float w1 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
                            float w2 = 1f - w0 - w1;
                            if (w0 < -0.02f || w1 < -0.02f || w2 < -0.02f) continue;
                            float y = w0 * a.y + w1 * b.y + w2 * c.y;
                            float dy = Mathf.Abs(y - refY);
                            if (dy < bestDy) { bestDy = dy; bestY = y; found = true; }
                        }
                    }
                    return bestY;
                }
                float vegBuried = float.MinValue; int vegN = 0, vegSkip = 0, vegOver = 0, vegOver1 = 0;
                string worstInfo = "";
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    string mn = mf.sharedMesh.name;
                    bool isVeg = mn == "RoadsideVegetation" || mn.StartsWith("GrassChunk");
                    if (!isVeg) continue;
                    var verts = mf.sharedMesh.vertices;
                    var origin = mf.transform.position;
                    for (int i = 0; i < verts.Length; i += 37)
                    {
                        var w = verts[i] + origin;
                        float sy = SurfaceYAt(w.x, w.z, w.y, out bool found);
                        if (!found) { vegSkip++; continue; }
                        float buried = sy - w.y;
                        if (buried > vegBuried) { vegBuried = buried; worstInfo = $"mesh={mn} at=({w.x:F0},{w.y:F1},{w.z:F0}) surfY={sy:F1}"; }
                        vegBuried = Mathf.Max(vegBuried, buried);
                        if (buried > 0.55f) vegOver++;
                        if (buried > 1.0f) vegOver1++;
                        vegN++;
                    }
                }
                float fracOver = vegN > 0 ? (float)vegOver / vegN : 1f;
                // Tolerance: a few isolated >1m outliers are expected where ribbon
                // chords cut hairpin corners (mesh interpolation vs analytic
                // placement differs there by up to ~2m) and where surfaces overlap;
                // systematic burial would be hundreds of verts, not single digits.
                Check($"B1.vegGround[{id}]", vegN > 50 && fracOver < 0.005f && vegOver1 <= 6,
                    $"sampled={vegN} skipped={vegSkip} over0.55={vegOver} ({(fracOver * 100f).ToString("0.00", Inv)}%) over1.0={vegOver1} maxBuried={N(vegBuried)}m worst[{worstInfo}]");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"MAPVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"MAPVERIFY FAIL {name}: {detail}"); }
        }
    }
}
