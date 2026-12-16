using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// RETIRED 2026-12-16: this suite targets the point-to-point quirino and
    /// malico tracks, which no longer ship (the game is FullMap-only and
    /// tracks.json contains just "fullmap"). VerifyAll skips it; FullMap
    /// grounding is covered by RoadGroundAudit.RunTiles instead. Kept only as
    /// a historical reference for the analytic seam/kerb assertions.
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
        // N114 segment), rescaled to the 1:1 frame about anchor (856,144)
        // by 1/0.46638 on 2026-12-15 (Tools/apply_real_scale.js). The old
        // screenshot-pixel expectations are obsolete: the corrected road
        // legitimately moved up to ~170 m from them.
        // Hingi Falls / Jhenfer / Sang-Atan / Cristina's could not be located
        // on any map or web source, so they are not asserted here.
        static readonly (string name, float wx, float wz)[] MalicoPois =
        {
            ("CorlandiaFarm_A", 856f, 144f),
            ("MalicoRockView", 152.7f, 219.1f),
            ("MalicoViewpoint", -186.1f, 377.7f),
            ("CupOfStories", -784.3f, -389.9f),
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
                // Since the 2026-12-15 road-ground refinement the ribbon's
                // outer columns are deliberately TUCKED up to 0.9 m under the
                // far-ground grid (different triangulations of the same
                // surface could otherwise leave the ribbon edge hovering
                // ~0.7 m above the ground mesh along grid creases; see
                // RoadGroundAudit seam33 mesh-exact check). The seam
                // criterion is therefore one-sided: never ABOVE the grid
                // (+0.06), never buried deeper than the tuck (-1.2).
                Mesh terrainMesh = null;
                foreach (var mf in tb.Root.GetComponentsInChildren<MeshFilter>(true))
                    if (mf.sharedMesh != null && mf.sharedMesh.name == "Terrain") { terrainMesh = mf.sharedMesh; break; }
                float seamMax = float.MinValue, seamMin = float.MaxValue; int seamN = 0;
                if (terrainMesh != null)
                {
                    // Ribbon reach is <=34m beyond the kerb (~41m from centreline
                    // on straights): verts that far out sit on the grid (t=1,
                    // minus the outer tuck).
                    var verts = terrainMesh.vertices;
                    for (int i = 0; i < verts.Length; i += 4)
                    {
                        var v = verts[i];
                        if (NearestDist(v) < 38f) continue;
                        float gy = tb.BaseGroundY(new Vector3(v.x, 0f, v.z));
                        float diff = v.y - gy;
                        seamMax = Mathf.Max(seamMax, diff);
                        seamMin = Mathf.Min(seamMin, diff);
                        seamN++;
                    }
                }
                Check($"A1.seam[{id}]", terrainMesh != null && seamN > 20 && seamMax <= 0.06f && seamMin >= -1.2f,
                    $"terrain={(terrainMesh != null)} outerVerts={seamN} seamDiff [{N(seamMin)},{N(seamMax)}]m (want [-1.2,+0.06]: tucked under grid, never hovering)");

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
                float pokeS = 0f;
                for (float s = 0f; s < profile.Length; s += 10f)
                {
                    var f = profile.FrameAt(s);
                    float gy = tb.BaseGroundY(f.Position);
                    if (gy - f.Position.y > poke) { poke = gy - f.Position.y; pokeS = s; }
                }
                Check($"A3.asphaltSafety[{id}]", poke <= 0.05f, $"maxGroundMinusRoad={N(poke)}m at s={N(pokeS)} (limit +0.05)");

                // A5: road-ground connectivity / returnability. Ground meets the
                // kerb smoothly and the slope back up to the road stays climbable
                // (outward drop rate limited so a car on the grass can drive back
                // onto the road). Samples right beside another switchback leg
                // (>= 15 m along the track) are skipped - the bank between two
                // road levels is inherent, and the car can join the adjacent road.
                bool NearOtherArm(Vector3 w, float ownS, float ownY)
                {
                    for (int i = 0; i < profile.Count; i += 2)
                    {
                        float ps = i * profile.Ds;
                        float along = Mathf.Abs(Mathf.DeltaAngle(0f, (ps - ownS) / profile.Length * 360f)) / 360f * profile.Length;
                        if (along < 15f) continue;
                        var p = profile.Points[i];
                        // A different road level (switchback leg / crossing), not
                        // our own slope's nearby stretch: the ground between two
                        // road levels is a bank nobody is expected to climb.
                        if (Mathf.Abs(p.y - ownY) < 2f) continue;
                        float dx = w.x - p.x, dz = w.z - p.z;
                        // Kerb + road-clearance band (+16 m) + grid interpolation.
                        float rim = profile.HalfWidth[i] * 1.18f + 30f;
                        if (dx * dx + dz * dz < rim * rim) return true;
                    }
                    return false;
                }
                float maxReturn = 0f, maxReturnS = 0f;
                int steepReturn = 0, connSamples = 0;
                string steepAt = "";
                for (float s = 0f; s < profile.Length; s += 10f)
                {
                    var f = profile.FrameAt(s);
                    float edge = f.HalfWidth * 1.18f;
                    foreach (float sgn in new[] { -1f, 1f })
                    {
                        float prevD = 0f;
                        float prevY = tb.TerrainHeightAt(f, sgn * edge, s);
                        for (float d = 0.5f; d <= 12.01f; d += 0.5f)
                        {
                            float y = tb.TerrainHeightAt(f, sgn * (edge + d), s);
                            Vector3 w = f.Position + f.Right * (sgn * (edge + d));
                            if (!NearOtherArm(w, s, f.Position.y))
                            {
                                float climb = (prevY - y) / (d - prevD); // outward drop rate
                                connSamples++;
                                if (climb > 0.45f) { steepReturn++; if (steepAt.Length < 160) steepAt += $"s={s:0.#}{(sgn < 0 ? "L" : "R")}d={d:0.#}:{climb:0.00} "; }
                                if (climb > maxReturn) { maxReturn = climb; maxReturnS = s; }
                            }
                            prevY = y; prevD = d;
                        }
                    }
                }
                Check($"A5.roadGroundConnected[{id}]", connSamples > 100 && steepReturn == 0 && maxReturn <= 0.45f,
                    $"samples={connSamples} steepReturn={steepReturn} maxReturnSlope={N(maxReturn)} at s={N(maxReturnS)} (limit 0.45) [{steepAt}]");

                // A4: POI / landmark locations.
                if (id == "malico")
                {
                    float worst = 0f; string worstName = "";
                    foreach (var poi in MalicoPois)
                    {
                        float d = NearestDist(new Vector3(poi.wx, 0f, poi.wz));
                        if (d > worst) { worst = d; worstName = poi.name; }
                    }
                    // The track is rebuilt from the TerraPrinter GLB road:
                    // it starts at the road's east end and finishes at its
                    // south-west end (both ends of the mapped winding road).
                    // Limits are the old compressed-frame tolerances scaled
                    // by 1/0.46638 (45 m -> 100 m, 20 m -> 45 m): same
                    // relative tolerance in real metres.
                    var pA = profile.FrameAt(0f).Position;
                    var pB = profile.FrameAt(profile.Length).Position;
                    float startD = Vector2.Distance(new Vector2(pA.x, pA.z), new Vector2(1684.3f, -255.7f));
                    float endD = Vector2.Distance(new Vector2(pB.x, pB.z), new Vector2(-420.0f, -812.7f));
                    Check("A4.pois[malico]", worst < 100f && startD < 45f && endD < 45f,
                        $"worstPoi={worstName} dist={N(worst)}m (limit 100) startDist={N(startD)}m endDist={N(endD)}m (limit 45)");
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

                // C1: scenery roots must sit on the terrain surface - no
                // floating trees/rocks/houses beside the road (analytic
                // placement vs mesh chords used to leave some hovering).
                int propN = 0, propFloat = 0;
                float worstHover = float.MinValue;
                string worstProp = "";
                foreach (var gname in new[] { "Props", "PhilippineTrees", "VillageHouses", "TownBuildings", "ParkedVehicles", "StreetProps", "BananaPlants", "GasStations" })
                {
                    var g = tb.Root.transform.Find(gname);
                    if (g == null) continue;
                    foreach (Transform ch in g)
                    {
                        if (!ch.gameObject.activeInHierarchy) continue;
                        var p = ch.position;
                        if (NearestDist(p) < 6f) continue; // on/near the carriageway: handled elsewhere
                        float sy = SurfaceYAt(p.x, p.z, p.y, out bool found);
                        if (!found) continue;
                        float hover = p.y - sy;
                        // A prop snapped onto the base Ground mesh (surface ==
                        // BaseGroundY) is grounded even when a hidden overlapping
                        // ribbon triangle sits below it on switchbacks.
                        float gy = tb.BaseGroundY(p);
                        if (Mathf.Abs(p.y - gy) <= 0.6f) hover = p.y - Mathf.Max(sy, gy);
                        propN++;
                        if (hover > 1.0f) propFloat++;
                        if (hover > worstHover) { worstHover = hover; worstProp = $"{gname}/{ch.name} at s={NearestS(p):0} hover={hover:0.0}m"; }
                    }
                }
                Check($"C1.propGround[{id}]", propN > 20 && propFloat == 0,
                    $"roots={propN} floating>1m={propFloat} worstHover={N(worstHover)}m worst[{worstProp}]");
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
