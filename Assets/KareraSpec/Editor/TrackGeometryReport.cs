using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Development tool: measures and validates the geometry of every track in
    /// Resources/Data/tracks.json using the same TrackProfile the game builds.
    /// Prints one "GEOM &lt;trackId&gt; ..." line per metric plus a PASS/FAIL summary.
    /// Run via: -executeMethod KareraSpec.Editor.TrackGeometryReport.RunAll
    /// The tool never throws for a bad track: each track is reported and isolated.
    /// </summary>
    public static class TrackGeometryReport
    {
        // Validation thresholds.
        const float MinRadiusThreshold = 12f;   // m
        const float MaxGradeThreshold = 0.07f;  // 7 %
        const float ClosureGapThreshold = 0.5f; // m
        // Measurement constants.
        const float SelfClearSeparation = 80f;  // m along the track
        const float StraightRadius = 100f;      // m: samples above this radius count as straight
        const float Epsilon = 1e-5f;            // heading delta treated as zero

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void RunAll()
        {
            try
            {
                GameData.Load();
            }
            catch (Exception e)
            {
                Debug.Log($"GEOM SUMMARY FAIL could not load GameData: {e.GetType().Name}: {e.Message}");
                return;
            }

            var tracks = GameData.Tracks;
            if (tracks == null || tracks.Length == 0)
            {
                Debug.Log("GEOM SUMMARY FAIL no tracks loaded from Resources/Data/tracks.json");
                return;
            }

            int pass = 0, fail = 0;
            foreach (var def in tracks)
            {
                bool ok;
                try
                {
                    ok = ReportTrack(def);
                }
                catch (Exception e)
                {
                    Debug.Log($"GEOM {TrackId(def)} FAIL unexpected {e.GetType().Name}: {e.Message}");
                    ok = false;
                }
                if (ok) pass++; else fail++;
            }

            Debug.Log($"GEOM SUMMARY tracks={tracks.Length} pass={pass} fail={fail}");
        }

        /// <summary>Measures one track. Returns true when every threshold check passes.</summary>
        static bool ReportTrack(TrackDef def)
        {
            string id = TrackId(def);
            if (def == null)
            {
                Debug.Log($"GEOM {id} FAIL null track definition");
                return false;
            }

            int controlPoints = def.points != null ? def.points.Length : 0;
            TrackProfile p = null;
            string buildError = null;
            try
            {
                p = TrackProfile.Build(def);
            }
            catch (Exception e)
            {
                buildError = $"{e.GetType().Name}: {e.Message}";
            }

            if (p == null || p.Points == null || p.Heading == null || p.HalfWidth == null ||
                p.Count < 2 || !(p.Length > 0f) || !(p.Ds > 0f) || !float.IsFinite(p.Ds))
            {
                // Still print every metric line so the report shape is uniform.
                Log(id, $"length n/a controlPoints {controlPoints}");
                Log(id, "minRadius n/a at s n/a p1Radius n/a curvatureRadius n/a");
                Log(id, "headingTurns n/a straightRatio n/a");
                Log(id, "maxGrade n/a p995Grade n/a maxSecondDiff10m n/a");
                Log(id, "elevation min n/a max n/a range n/a");
                Log(id, "selfClearance n/a closureGap n/a");
                Log(id, "widthScale min n/a max n/a maxAdjacentJump n/a");
                Log(id, $"summary minRadius>=12m FAIL maxGrade<=7% FAIL selfClearance>0 FAIL closureGap<0.5m FAIL => FAIL ({buildError ?? "profile has no usable samples"})");
                return false;
            }

            int n = p.Count;
            Vector3[] pts = p.Points;
            float[] headings = p.Heading;
            float[] halfWidths = p.HalfWidth;

            // --- Turn radii from wrapped heading deltas (R = Ds / |delta|) ---
            var radii = new List<float>(n);
            double absHeadingSum = 0.0;
            int straightSamples = 0;
            float minRadius = float.PositiveInfinity;
            float minRadiusS = float.NaN;
            for (int i = 0; i < n; i++)
            {
                if (def.sprint && i == n - 1) continue; // open track: no wrap pair
                float d = WrapAngle(headings[(i + 1) % n] - headings[i]);
                if (!float.IsFinite(d)) continue;
                double ad = Math.Abs(d);
                absHeadingSum += ad;
                if (ad < Epsilon)
                {
                    straightSamples++; // zero heading change => infinite radius
                    continue;
                }
                float r = (float)(p.Ds / ad);
                if (!float.IsFinite(r)) continue;
                radii.Add(r);
                if (r < minRadius) { minRadius = r; minRadiusS = i * p.Ds; }
            }
            // Cross-check against the box-blurred curvature the game actually drives on.
            float maxAbsCurv = 0f;
            if (p.Curvature != null)
                foreach (float c in p.Curvature) if (float.IsFinite(c) && Mathf.Abs(c) > maxAbsCurv) maxAbsCurv = Mathf.Abs(c);
            float curvRadius = maxAbsCurv > 0f ? 1f / maxAbsCurv : float.PositiveInfinity;
            int straightAbove = 0;
            foreach (float r in radii) if (r > StraightRadius) straightAbove++;
            float straightRatio = (straightSamples + straightAbove) / (float)n;
            float p1Radius = Percentile(radii, 0.01f);
            double headingTurns = absHeadingSum / (Math.PI * 2.0);

            // --- Grade (|dy| / Ds) ---
            var grades = new List<float>(n);
            float maxGrade = 0f;
            for (int i = 0; i < n; i++)
            {
                if (def.sprint && i == n - 1) continue; // open track: no wrap pair (was a fake 3000% grade)
                float dy = pts[(i + 1) % n].y - pts[i].y;
                float g = Mathf.Abs(dy) / p.Ds;
                if (!float.IsFinite(g)) continue;
                grades.Add(g);
                if (g > maxGrade) maxGrade = g;
            }
            float p995Grade = Percentile(grades, 0.995f);

            // --- Max second difference of Y over a 10 m window ---
            int w = Mathf.Max(1, Mathf.RoundToInt(10f / p.Ds));
            float maxSecondDiff = 0f;
            for (int i = 0; i < n; i++)
            {
                float yPrev = def.sprint ? pts[Mathf.Clamp(i - w, 0, n - 1)].y : pts[((i - w) % n + n) % n].y;
                float yNext = def.sprint ? pts[Mathf.Clamp(i + w, 0, n - 1)].y : pts[(i + w) % n].y;
                float second = Mathf.Abs(yNext - 2f * pts[i].y + yPrev);
                if (float.IsFinite(second) && second > maxSecondDiff) maxSecondDiff = second;
            }

            // --- Elevation range ---
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                float y = pts[i].y;
                if (!float.IsFinite(y)) continue;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            float elevRange = float.IsFinite(minY) && float.IsFinite(maxY) ? maxY - minY : float.NaN;

            // --- Self-clearance: closest approach between samples > 80 m apart along the track ---
            int sepSamples = Mathf.CeilToInt(SelfClearSeparation / p.Ds);
            bool hasDistantPairs = n > 2 * sepSamples;
            float selfClearance = float.NaN;
            if (hasDistantPairs)
            {
                float best = float.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    Vector3 pi = pts[i];
                    float hwi = float.IsFinite(halfWidths[i]) ? halfWidths[i] : 0f;
                    for (int k = sepSamples + 1; k <= n - sepSamples - 1; k++)
                    {
                        int j = i + k;
                        if (j >= n) { if (def.sprint) break; j -= n; }
                        float dx = pts[j].x - pi.x;
                        float dz = pts[j].z - pi.z;
                        float hwj = float.IsFinite(halfWidths[j]) ? halfWidths[j] : 0f;
                        float clearance = Mathf.Sqrt(dx * dx + dz * dz) - hwi - hwj;
                        if (clearance < best) best = clearance;
                    }
                }
                selfClearance = best;
            }

            // --- Closure gap across the start/finish seam ---
            float closureGap = Vector3.Distance(p.FrameAt(0f).Position, p.FrameAt(p.Length - 0.01f).Position);

            // --- Width scale (HalfWidth / def.halfWidth) ---
            float widthMin = float.NaN, widthMax = float.NaN, widthJump = float.NaN;
            if (def.halfWidth > 0f)
            {
                widthMin = float.PositiveInfinity;
                widthMax = float.NegativeInfinity;
                widthJump = 0f;
                for (int i = 0; i < n; i++)
                {
                    float wi = halfWidths[i] / def.halfWidth;
                    if (!float.IsFinite(wi)) continue;
                    if (wi < widthMin) widthMin = wi;
                    if (wi > widthMax) widthMax = wi;
                    if (def.sprint && i == n - 1) continue;
                    int j = (i + 1) % n;
                    float wj = halfWidths[j] / def.halfWidth;
                    if (!float.IsFinite(wj)) continue;
                    float jump = Mathf.Abs(wj - wi);
                    if (jump > widthJump) widthJump = jump;
                }
                if (!float.IsFinite(widthMin))
                {
                    widthMin = float.NaN; widthMax = float.NaN; widthJump = float.NaN;
                }
            }

            // --- Threshold checks ---
            bool radiusOk = minRadius >= MinRadiusThreshold; // +inf (all straight) passes, NaN fails
            bool gradeOk = float.IsFinite(maxGrade) && maxGrade <= MaxGradeThreshold;
            bool selfOk = float.IsNaN(selfClearance) ? !hasDistantPairs : selfClearance > 0f;
            bool closureOk = def.sprint || closureGap < ClosureGapThreshold; // sprint tracks are open A->B by design
            bool allOk = radiusOk && gradeOk && selfOk && closureOk;

            Log(id, $"length {F(p.Length)} m controlPoints {controlPoints}");
            Log(id, $"minRadius {F(minRadius)} m at s {F(minRadiusS)} m p1Radius {F(p1Radius)} m curvatureRadius {F(curvRadius)} m");
            Log(id, $"headingTurns {headingTurns.ToString("0.###", Inv)} straightRatio {straightRatio.ToString("0.###", Inv)}");
            Log(id, $"maxGrade {Pct(maxGrade)} p995Grade {Pct(p995Grade)} maxSecondDiff10m {F(maxSecondDiff)} m");
            Log(id, $"elevation min {F(minY)} m max {F(maxY)} m range {F(elevRange)} m");
            Log(id, $"selfClearance {F(selfClearance)} m closureGap {F(closureGap)} m");
            Log(id, $"widthScale min {F(widthMin)} max {F(widthMax)} maxAdjacentJump {F(widthJump)}");
            Log(id,
                $"summary minRadius>=12m({F(minRadius)}) {(radiusOk ? "PASS" : "FAIL")} " +
                $"maxGrade<=7%({Pct(maxGrade)}) {(gradeOk ? "PASS" : "FAIL")} " +
                $"selfClearance>0({F(selfClearance)}) {(selfOk ? "PASS" : "FAIL")} " +
                $"closureGap<0.5m({F(closureGap)}) {(closureOk ? "PASS" : "FAIL")} => {(allOk ? "PASS" : "FAIL")}");
            return allOk;
        }

        static string TrackId(TrackDef def) =>
            def != null && !string.IsNullOrEmpty(def.id) ? def.id : "<null>";

        static void Log(string id, string message) => Debug.Log($"GEOM {id} {message}");

        /// <summary>Wraps an angle to (-pi, pi]. Returns non-finite input unchanged.</summary>
        static float WrapAngle(float a)
        {
            if (!float.IsFinite(a)) return a;
            a %= Mathf.PI * 2f;
            if (a > Mathf.PI) a -= Mathf.PI * 2f;
            else if (a < -Mathf.PI) a += Mathf.PI * 2f;
            return a;
        }

        /// <summary>Nearest-rank percentile (1% of a 100-sample track = the 1st smallest). Sorts the list.</summary>
        static float Percentile(List<float> values, float pct)
        {
            if (values == null || values.Count == 0) return float.NaN;
            values.Sort();
            int idx = Mathf.Clamp(Mathf.CeilToInt(pct * values.Count) - 1, 0, values.Count - 1);
            return values[idx];
        }

        static string Pct(float v) => float.IsFinite(v) ? (v * 100f).ToString("0.##", Inv) + "%" : F(v);

        static string F(float v)
        {
            if (float.IsNaN(v)) return "nan";
            if (float.IsPositiveInfinity(v)) return "inf";
            if (float.IsNegativeInfinity(v)) return "-inf";
            return v.ToString("0.##", Inv);
        }
    }
}
