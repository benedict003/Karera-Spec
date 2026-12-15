using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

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
        public float BankSlope;   // superelevation rise/run across the road (signed)
    }

    /// <summary>
    /// Distance-indexed track profile. Direct port of shared/src/track.ts
    /// buildProfile/frameAt: centripetal Catmull-Rom (alpha=0.5) through the
    /// control points, resampled at ~1 m, curvature box-blurred (radius 6).
    /// </summary>
    public class TrackProfile
    {
        public TrackDef Def;
        public bool IsSprint; // open point-to-point: Wrap clamps instead of looping
        public float Length;
        public int Count;
        public float Ds;
        public Vector3[] Points;
        public float[] HalfWidth;
        public float[] Curvature;
        public float[] Bank; // superelevation per sample (single definition, used by road + ground)
        public float[] Heading;
        public float MinX, MaxX, MinZ, MaxZ, MinY, MaxY;

        public float Wrap(float s)
        {
            if (!float.IsFinite(s) || Length <= 0f) return 0f;
            if (IsSprint) return Mathf.Clamp(s, 0f, Length);
            float m = s % Length;
            return m < 0f ? m + Length : m;
        }

        int Idx(int i) => IsSprint ? Mathf.Clamp(i, 0, Count - 1) : ((i % Count) + Count) % Count;

        (Vector3 pos, float heading, float curv, float hw, float bank) Sample(float s)
        {
            float u = Wrap(s) / Ds;
            int i0;
            float f;
            if (IsSprint)
            {
                u = Mathf.Clamp(u, 0f, Count - 1f);
                i0 = Mathf.Min(Mathf.FloorToInt(u), Count - 2);
                f = u - i0;
            }
            else
            {
                i0 = Mathf.FloorToInt(u);
                f = u - i0;
                i0 = ((i0 % Count) + Count) % Count;
            }
            int i1 = Idx(i0 + 1);
            float h0 = Heading[i0], h1 = Heading[i1];
            float dh = WrapAngle(h1 - h0);
            return (
                Vector3.Lerp(Points[i0], Points[i1], f),
                h0 + dh * f,
                Mathf.Lerp(Curvature[i0], Curvature[i1], f),
                Mathf.Lerp(HalfWidth[i0], HalfWidth[i1], f),
                Bank != null ? Mathf.Lerp(Bank[i0], Bank[i1], f) : 0f);
        }

        public TrackFrame FrameAt(float s)
        {
            var (pos, heading, curv, hw, bank) = Sample(s);
            var ahead = Sample(s + 5f).pos;
            var behind = Sample(s - 5f).pos;
            // Superelevation: stored per-sample bank (wide-window averaged
            // curvature, capped at 8%) — one definition shared by the road
            // ribbon and the ground build, so they can never disagree at a
            // corner. Legacy heading-window fallback for safety.
            float bankSlope = Bank != null ? bank
                : Mathf.Clamp(WrapAngle(Sample(s + 12f).heading - Sample(s - 12f).heading) / 24f * 2.0f, -0.08f, 0.08f);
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
                BankSlope = bankSlope,
            };
        }

        /// <summary>Closest centreline distance/lateral offset to a world position, searching around a hint.</summary>
        public void ClosestS(Vector3 worldPos, float hintS, out float s, out float lateral)
        {
            int centre = Mathf.Clamp(Mathf.RoundToInt(Wrap(hintS) / Ds), 0, Count - 1);
            float bestD = float.MaxValue;
            int bestIdx = centre;
            for (int k = -90; k <= 90; k++)
            {
                int idx = Idx(centre + k);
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
            // LerpUnclamped is essential: a1/a3 ratios leave [0,1] by design
            // (extrapolation past p1/p2). Unity's Vector3.Lerp clamps t, which
            // silently collapsed every segment onto its chord p1->p2 (the spline
            // was dead code; corners only existed at control points).
            Vector3 a1 = Vector3.LerpUnclamped(p0, p1, (tt - t0) / Mathf.Max(t1 - t0, EPS));
            Vector3 a2 = Vector3.LerpUnclamped(p1, p2, (tt - t1) / Mathf.Max(t2 - t1, EPS));
            Vector3 a3 = Vector3.LerpUnclamped(p2, p3, (tt - t2) / Mathf.Max(t3 - t2, EPS));
            Vector3 b1 = Vector3.LerpUnclamped(a1, a2, (tt - t0) / Mathf.Max(t2 - t0, EPS));
            Vector3 b2 = Vector3.LerpUnclamped(a2, a3, (tt - t1) / Mathf.Max(t3 - t1, EPS));
            return Vector3.LerpUnclamped(b1, b2, (tt - t1) / Mathf.Max(t2 - t1, EPS));
        }

        public static TrackProfile Build(TrackDef def)
        {
            if (def != null && def.IsFullMap) return BuildFullMapRoute(def);
            var prof = new TrackProfile { Def = def, IsSprint = def.sprint };
            var pts = def.points;
            int n = pts.Length;
            var cp = new Vector3[n];
            var cpw = new float[n];
            for (int i = 0; i < n; i++) { cp[i] = new Vector3(pts[i].x, pts[i].elevation, pts[i].z); cpw[i] = pts[i].widthScale; }
            // Corner rounding at genuine bends (turn > 40 deg): replace the apex
            // with tangent points at Rt*tan(turn/2) along both legs (clamped to
            // 45% of each leg), so every hairpin/junction gets radius ~= Rt
            // (13 m sprint hairpins, 14 m loop junctions) independent of leg
            // length. Without this the interpolating spline concentrates the
            // whole turn at the apex sample (measured R~4-5 m at 90-130 deg
            // corners — inner asphalt edge folds over itself). The arc segments
            // (Pin->Mid->Pout) are flagged so densification never chords them.
            var segCut = new List<bool>();
            {
                float Rt = prof.IsSprint ? 13f : 14f;
                // Signed turns (deg) at the raw control points, for the arc
                // exemption below: a point that turns moderately (40-50 deg)
                // on a short leg while a neighbour turns the same way is a
                // SAMPLE along a real bend (Malico GLB stations on R13-19 m
                // hairpins), not an isolated corner - cutting it with an
                // Rt tangent arc deletes measured centreline by 2-4 m.
                // Sharp (>50 deg) coarse samples still round: skipping those
                // let the spline pinch to R4.4 m (measured 2026-12-15), so
                // the exemption is deliberately narrow.
                var rawTurn = new float[n];
                for (int i = 0; i < n; i++)
                {
                    int pv = prof.IsSprint ? Mathf.Max(i - 1, 0) : (i - 1 + n) % n;
                    int nx = prof.IsSprint ? Mathf.Min(i + 1, n - 1) : (i + 1) % n;
                    if (pv == i || nx == i) continue;
                    Vector3 din0 = cp[i] - cp[pv], dout0 = cp[nx] - cp[i];
                    float li = din0.magnitude, lo = dout0.magnitude;
                    if (li < 1e-4f || lo < 1e-4f) continue;
                    float cosA0 = Mathf.Clamp(Vector3.Dot(din0, dout0) / (li * lo), -1f, 1f);
                    float phi0 = Mathf.Acos(cosA0) * Mathf.Rad2Deg;
                    float crossY = din0.z * dout0.x - din0.x * dout0.z;
                    rawTurn[i] = crossY >= 0f ? phi0 : -phi0;
                }
                bool SameSenseTurn(int j, float sign, float thresh)
                {
                    float t = rawTurn[j];
                    return Mathf.Abs(t) > thresh && Mathf.Sign(t) == sign;
                }
                var cc = new List<Vector3>(n);
                var cw = new List<float>(n);
                for (int i = 0; i < n; i++)
                {
                    int prev = prof.IsSprint ? Mathf.Max(i - 1, 0) : (i - 1 + n) % n;
                    int next = prof.IsSprint ? Mathf.Min(i + 1, n - 1) : (i + 1) % n;
                    bool corner = false;
                    Vector3 pIn = default, pMid = default, pOut = default;
                    float wIn = 0f, wOut = 0f;
                    if (prev != i && next != i)
                    {
                        Vector3 din = cp[i] - cp[prev];
                        Vector3 dout = cp[next] - cp[i];
                        float lenIn = din.magnitude, lenOut = dout.magnitude;
                        if (lenIn > 4f && lenOut > 4f)
                        {
                            float cosA = Mathf.Clamp(Vector3.Dot(din, dout) / (lenIn * lenOut), -1f, 1f);
                            float phi = Mathf.Acos(cosA); // turn angle
                            float phiDeg = phi * Mathf.Rad2Deg;
                            float signI = Mathf.Sign(rawTurn[i]);
                            bool arcSample = phiDeg <= 50f && lenIn <= 25f && lenOut <= 25f
                                && (SameSenseTurn(prev, signI, 35f) || SameSenseTurn(next, signI, 35f));
                            if (phi > 40f * Mathf.Deg2Rad && !arcSample)
                            {
                                // Equal tangent lengths both sides (a true tangent
                                // arc). A bare Pin->Pout chord makes the spline
                                // turn ~100deg AT each chord end on >120deg bends
                                // (measured R~3.5m pinch + elevation bunching), so
                                // emit the arc midpoint as well: Pin -> Mid -> Pout.
                                float d = Mathf.Min(Rt * Mathf.Tan(phi * 0.5f), 0.45f * lenIn, 0.45f * lenOut);
                                if (d > 2f)
                                {
                                    corner = true;
                                    Vector3 vin = din / lenIn, vout = dout / lenOut;
                                    pIn = cp[i] - vin * d;
                                    pOut = cp[i] + vout * d;
                                    float R = d / Mathf.Tan(phi * 0.5f);
                                    var bis = new Vector3(vout.x - vin.x, 0f, vout.z - vin.z);
                                    Vector3 centre = cp[i] + bis.normalized * (R / Mathf.Cos(phi * 0.5f));
                                    centre.y = cp[i].y;
                                    var toApex = cp[i] - centre; toApex.y = 0f;
                                    pMid = centre + toApex.normalized * R;
                                    pMid.y = (pIn.y + pOut.y) * 0.5f;
                                    // Elevation redistribution: the cut arc replaces
                                    // (dIn+dOut) of leg with a much shorter arc, so
                                    // leg-interpolated heights would bunch the whole
                                    // drop into the arc (measured 17% grade spike at
                                    // hairpin apexes). Distribute each side's drop
                                    // over its FINAL path length (leg remainder +
                                    // half arc) instead.
                                    float arcLen = R * phi;
                                    float inRem = lenIn - d, outRem = lenOut - d;
                                    float ePin = cp[prev].y + (cp[i].y - cp[prev].y) * (inRem / Mathf.Max(inRem + arcLen * 0.5f, 0.01f));
                                    float ePout = cp[i].y + (cp[next].y - cp[i].y) * (arcLen * 0.5f / Mathf.Max(outRem + arcLen * 0.5f, 0.01f));
                                    pIn.y = ePin;
                                    pOut.y = ePout;
                                    pMid.y = (ePin + ePout) * 0.5f;
                                    float tIn = (lenIn - d) / lenIn, tOut = d / lenOut;
                                    wIn = cpw[prev] + (cpw[i] - cpw[prev]) * tIn;
                                    wOut = cpw[i] + (cpw[next] - cpw[i]) * tOut;
                                }
                            }
                        }
                    }
                    if (corner)
                    {
                        cc.Add(pIn); cw.Add(wIn); segCut.Add(true);
                        cc.Add(pMid); cw.Add((wIn + wOut) * 0.5f); segCut.Add(true);
                        cc.Add(pOut); cw.Add(wOut); segCut.Add(false);
                    }
                    else { cc.Add(cp[i]); cw.Add(cpw[i]); segCut.Add(false); }
                }
                cp = cc.ToArray(); cpw = cw.ToArray();
                n = cp.Length;
            }
            // Pre-densify long legs to a uniform grid (sprint 15 m, loop 30 m,
            // linear-interpolated elevation/width) so spline corner rounding is
            // governed by spacing — uniform hairpin radii — instead of by
            // whichever leg happened to be longest. On the loop this also stops
            // the spline cutting real street junctions by tens of metres where
            // the digitised leg was 200-450 m (verified vs OSM centreline).
            {
                float maxSeg = prof.IsSprint ? 20f : 30f;
                var dc = new List<Vector3>(n * 2);
                var dw = new List<float>(n * 2);
                int segN = prof.IsSprint ? n - 1 : n;
                for (int i = 0; i < segN; i++)
                {
                    int j = prof.IsSprint ? i + 1 : (i + 1) % n;
                    dc.Add(cp[i]); dw.Add(cpw[i]);
                    float segLen = cp[i].DistanceTo(cp[j]);
                    // Never chord across a corner-cut segment: its straight
                    // midpoint would flatten the rounded arc back into a kink.
                    int steps = (segCut != null && i < segCut.Count && segCut[i]) ? 1
                        : Mathf.Max(1, Mathf.CeilToInt(segLen / maxSeg));
                    for (int k = 1; k < steps; k++)
                    {
                        float t = (float)k / steps;
                        dc.Add(Vector3.Lerp(cp[i], cp[j], t));
                        dw.Add(cpw[i] + (cpw[j] - cpw[i]) * t);
                    }
                }
                if (prof.IsSprint) { dc.Add(cp[n - 1]); dw.Add(cpw[n - 1]); }
                cp = dc.ToArray(); cpw = dw.ToArray();
                n = cp.Length;
            }
            // Snakey-smooth sprint roads: one Chaikin pass on the (now uniform)
            // sprint polyline lightly pre-smooths the corner arcs before the
            // spline runs. Endpoints preserved.
            // (Loop tracks: never — their points are exact OSM nodes.)
            if (prof.IsSprint && def.smoothPasses > 4)
            {
                // Arc-aware Chaikin: where the polyline itself turns sharply
                // (>35 deg at the far vertex) the source point is a sampled
                // point ON a real bend (Malico hairpins - GLB stations every
                // ~21 m on R13-19 m arcs) and must survive verbatim; cutting
                // quarter-points there pulls the centreline ~0.5-1.6 m inside
                // the measured road. Straights/gentle curves still get the
                // quarter-point smoothing.
                var chaikinTurn = new float[cp.Length];
                for (int i = 1; i < cp.Length - 1; i++)
                {
                    Vector3 din = cp[i] - cp[i - 1], dout = cp[i + 1] - cp[i];
                    float li = din.magnitude, lo = dout.magnitude;
                    if (li < 1e-4f || lo < 1e-4f) continue;
                    float cosA = Mathf.Clamp(Vector3.Dot(din, dout) / (li * lo), -1f, 1f);
                    chaikinTurn[i] = Mathf.Acos(cosA) * Mathf.Rad2Deg;
                }
                int cuts = 1;
                for (int c = 0; c < cuts; c++)
                {
                    var nc = new List<Vector3>(cp.Length * 2);
                    var nw = new List<float>(cp.Length * 2);
                    nc.Add(cp[0]); nw.Add(cpw[0]);
                    for (int i = 0; i < cp.Length - 1; i++)
                    {
                        if (chaikinTurn[i + 1] > 35f)
                        {
                            nc.Add(cp[i + 1]); nw.Add(cpw[i + 1]);
                            continue;
                        }
                        nc.Add(cp[i] * 0.75f + cp[i + 1] * 0.25f);
                        nw.Add(cpw[i] * 0.75f + cpw[i + 1] * 0.25f);
                        nc.Add(cp[i] * 0.25f + cp[i + 1] * 0.75f);
                        nw.Add(cpw[i] * 0.25f + cpw[i + 1] * 0.75f);
                    }
                    nc.Add(cp[cp.Length - 1]); nw.Add(cpw[cpw.Length - 1]);
                    cp = nc.ToArray(); cpw = nw.ToArray();
                }
                n = cp.Length;
            }

            const int SPS = 128;
            var dense = new List<Vector3>(n * SPS);
            var denseW = new List<float>(n * SPS);
            if (prof.IsSprint)
            {
                // Open spline A->B: segments between consecutive control points,
                // endpoint-duplicated tangents at both ends, final point appended.
                for (int i = 0; i < n - 1; i++)
                {
                    Vector3 p0 = cp[Mathf.Max(i - 1, 0)], p1 = cp[i], p2 = cp[i + 1], p3 = cp[Mathf.Min(i + 2, n - 1)];
                    float w1 = cpw[i], w2 = cpw[i + 1];
                    for (int k = 0; k < SPS; k++)
                    {
                        float t = (float)k / SPS;
                        dense.Add(CatmullRom(p0, p1, p2, p3, t));
                        denseW.Add(w1 + (w2 - w1) * t);
                    }
                }
                dense.Add(cp[n - 1]);
                denseW.Add(cpw[n - 1]);
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    Vector3 p0 = cp[(i - 1 + n) % n], p1 = cp[i], p2 = cp[(i + 1) % n], p3 = cp[(i + 2) % n];
                    float w1 = cpw[i], w2 = cpw[(i + 1) % n];
                    for (int k = 0; k < SPS; k++)
                    {
                        float t = (float)k / SPS;
                        dense.Add(CatmullRom(p0, p1, p2, p3, t));
                        denseW.Add(w1 + (w2 - w1) * t);
                    }
                }
            }
            int m = dense.Count;
            var cum = new double[m + 1];
            float length;
            if (prof.IsSprint)
            {
                for (int i = 0; i < m - 1; i++) cum[i + 1] = cum[i] + dense[i].DistanceTo(dense[i + 1]);
                cum[m] = cum[m - 1];
                length = (float)cum[m - 1];
            }
            else
            {
                for (int i = 0; i < m; i++) cum[i + 1] = cum[i] + dense[i].DistanceTo(dense[(i + 1) % m]);
                length = (float)cum[m];
            }
            // Sprint: one extra sample so the last sample sits exactly AT
            // Length (loop tracks never reach their final metre either, but
            // they wrap — a sprint finish needs ClosestS to reach Length).
            int count = prof.IsSprint ? Mathf.Max(64, Mathf.RoundToInt(length) + 1) : Mathf.Max(64, Mathf.RoundToInt(length));
            float ds = prof.IsSprint ? length / (count - 1) : length / count;
            var xs = new Vector3[count];
            var ws = new float[count];
            int cursor = 0;
            for (int i = 0; i < count; i++)
            {
                float target = i * ds;
                while (cursor < m - 1 && cum[cursor + 1] < target) cursor++;
                double segLen = cum[cursor + 1] - cum[cursor];
                float t = segLen > 1e-6 ? (float)((target - cum[cursor]) / segLen) : 0f;
                int nxtD = prof.IsSprint ? Mathf.Min(cursor + 1, m - 1) : (cursor + 1) % m;
                xs[i] = Vector3.Lerp(dense[cursor], dense[nxtD], t);
                ws[i] = Mathf.Lerp(denseW[cursor], denseW[nxtD], t);
            }
            // Centripetal Catmull-Rom can leave near-cusp kinks (1-2 samples) at
            // sharp control angles. A binomial [1 4 6 4 1] filter is exact on
            // constant-radius arcs (heading is linear there) but spreads those
            // isolated direction spikes over a few metres, so the road mesh,
            // physics and AI all get a rounder, drivable corner instead of a
            // pinch. Four passes; wrap-around keeps the loop seam continuous.
            // Sprint endpoints mirror instead of clamp: clamping replicated the
            // end sample and bunched spacing to 0.33 m at A/B (and pulled the
            // endpoint ~2 m off the design point).
            int IdxB(int i)
            {
                if (!prof.IsSprint) return ((i % count) + count) % count;
                if (i < 0) return Mathf.Min(-i, count - 1);
                if (i >= count) return Mathf.Min(2 * (count - 1) - i, count - 1);
                return i;
            }
            // NOTE: capping this at the commented 4 passes (tried
            // 2026-12-15) improved centreline deviation ~0.4 m but let the
            // spline pinch at coarse-sampled hairpins (Malico min radius
            // 7.0 -> 5.3 m): the extra passes are load-bearing pinch
            // protection at 21 m GLB sampling. Keep the data values.
            int smoothPasses = def.smoothPasses > 0 ? def.smoothPasses : 4;
            for (int pass = 0; pass < smoothPasses; pass++)
            {
                var sm = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    sm[i] = (xs[IdxB(i - 2)] + 4f * xs[IdxB(i - 1)]
                           + 6f * xs[i] + 4f * xs[IdxB(i + 1)] + xs[IdxB(i + 2)]) / 16f;
                }
                System.Array.Copy(sm, xs, count);
            }
            // Second uniform arc-length resample AFTER smoothing: binomial
            // smoothing bunches samples at corners (0.69 m spacing there) and
            // shrinks total length, so FrameAt(s) would drift metres behind
            // nominal s. Re-resample to uniform ds and recompute Length/Ds.
            {
                int segN2 = prof.IsSprint ? count - 1 : count;
                var cum2 = new double[segN2 + 1];
                for (int i = 0; i < segN2; i++)
                {
                    int a = prof.IsSprint ? i : i % count;
                    int b = prof.IsSprint ? i + 1 : (i + 1) % count;
                    cum2[i + 1] = cum2[i] + xs[a].DistanceTo(xs[b]);
                }
                float len2 = (float)cum2[segN2];
                float ds2 = prof.IsSprint ? len2 / (count - 1) : len2 / count;
                var xs2 = new Vector3[count];
                var ws2 = new float[count];
                int cur2 = 0;
                for (int i = 0; i < count; i++)
                {
                    float target = i * ds2;
                    while (cur2 < segN2 - 1 && cum2[cur2 + 1] < target) cur2++;
                    double sl = cum2[cur2 + 1] - cum2[cur2];
                    float t = sl > 1e-6 ? (float)((target - cum2[cur2]) / sl) : 0f;
                    int a = prof.IsSprint ? cur2 : cur2 % count;
                    int b = prof.IsSprint ? Mathf.Min(cur2 + 1, count - 1) : (cur2 + 1) % count;
                    xs2[i] = Vector3.Lerp(xs[a], xs[b], t);
                    ws2[i] = Mathf.Lerp(ws[a], ws[b], t);
                }
                xs = xs2; ws = ws2; length = len2; ds = ds2;
            }
            // Heading by central difference (no half-sample lag), one-sided at
            // sprint ends.
            int IdxC(int i) => prof.IsSprint ? Mathf.Clamp(i, 0, count - 1) : ((i % count) + count) % count;
            var heading = new float[count];
            var hw = new float[count];
            for (int i = 0; i < count; i++)
            {
                var pn = xs[IdxC(i + 1)] - xs[IdxC(i - 1)];
                heading[i] = Mathf.Atan2(pn.x, pn.z);
                hw[i] = def.halfWidth * ws[i];
            }
            // Curvature from heading change over +/-1 sample divided by actual
            // arc distance, Gaussian-blurred (sigma 2.5 samples) instead of the
            // old flat-top box blur that hid apex spikes from bots/ground.
            var curvRaw = new float[count];
            for (int i = 0; i < count; i++)
            {
                int p = IdxC(i - 1), q = IdxC(i + 1);
                // Unwrapped step count between p and q around i (2 normally, 1 at sprint ends).
                int span = prof.IsSprint ? (q - p) : 2;
                curvRaw[i] = WrapAngle(heading[q] - heading[p]) / Mathf.Max(span, 1) / ds;
            }
            var curv = new float[count];
            const int GR = 7;
            float gsig = 2.5f;
            var gw = new float[2 * GR + 1];
            float gwSum = 0f;
            for (int k = -GR; k <= GR; k++) { gw[k + GR] = Mathf.Exp(-(k * k) / (2f * gsig * gsig)); gwSum += gw[k + GR]; }
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = -GR; k <= GR; k++) sum += curvRaw[IdxB(i + k)] * gw[k + GR];
                curv[i] = sum / gwSum;
            }
            // Bank: wide (+/-10 m) average of the blurred curvature x1.5,
            // clamped at the 8% rural maximum. Stored once; road, base grid
            // and clearance all consume this same array.
            var bankArr = new float[count];
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = -10; k <= 10; k++) sum += curv[IdxB(i + k)];
                bankArr[i] = Mathf.Clamp(sum / 21f * 1.5f, -0.08f, 0.08f);
            }
            prof.Length = length; prof.Count = count; prof.Ds = ds;
            prof.Points = xs; prof.HalfWidth = hw; prof.Curvature = curv; prof.Heading = heading; prof.Bank = bankArr;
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

        // Raw-polyline profile for the Full Map: follows the real road control
        // points (extracted from the TerraPrinter/OSM road ribbons) station by
        // station with no corner rounding / Catmull-Rom smoothing, so spawn,
        // bots, progress and minimap stay on the actual road alignment.
        static TrackProfile BuildFullMapRoute(TrackDef def)
        {
            var prof = new TrackProfile { Def = def, IsSprint = true };
            var pts = def.points;
            if (pts == null || pts.Length == 0)
            {
                prof.Length = 1f; prof.Count = 2; prof.Ds = 1f;
                prof.Points = new[] { Vector3.zero, Vector3.forward };
                prof.HalfWidth = new[] { def.halfWidth, def.halfWidth };
                prof.Curvature = new float[2]; prof.Bank = new float[2]; prof.Heading = new float[2];
                return prof;
            }
            int n = pts.Length;
            var cp = new Vector3[n];
            var cpw = new float[n];
            for (int i = 0; i < n; i++)
            {
                cp[i] = new Vector3(pts[i].x, pts[i].elevation, pts[i].z);
                cpw[i] = pts[i].widthScale > 0.01f ? pts[i].widthScale : 1f;
            }
            var cum = new double[n];
            for (int i = 1; i < n; i++) cum[i] = cum[i - 1] + Vector3.Distance(cp[i - 1], cp[i]);
            double total = cum[n - 1];
            if (total < 1.0) total = 1.0;
            float ds = 2f;
            int count = Mathf.Max(2, Mathf.RoundToInt((float)total / ds) + 1);
            ds = (float)total / (count - 1);
            var xs = new Vector3[count];
            var ws = new float[count];
            int seg = 0;
            for (int i = 0; i < count; i++)
            {
                double target = (double)i * total / (count - 1);
                while (seg < n - 2 && cum[seg + 1] < target) seg++;
                double sl = cum[seg + 1] - cum[seg];
                float t = sl > 1e-6 ? (float)((target - cum[seg]) / sl) : 0f;
                xs[i] = Vector3.Lerp(cp[seg], cp[seg + 1], Mathf.Clamp01(t));
                ws[i] = Mathf.Lerp(cpw[seg], cpw[seg + 1], Mathf.Clamp01(t));
            }
            int Idx(int i) => Mathf.Clamp(i, 0, count - 1);
            var heading = new float[count];
            var hw = new float[count];
            for (int i = 0; i < count; i++)
            {
                var pn = xs[Idx(i + 1)] - xs[Idx(i - 1)];
                heading[i] = Mathf.Atan2(pn.x, pn.z);
                hw[i] = def.halfWidth * ws[i];
            }
            var curvRaw = new float[count];
            for (int i = 0; i < count; i++)
            {
                int p = Idx(i - 1), q = Idx(i + 1);
                int span = Mathf.Max(1, q - p);
                curvRaw[i] = WrapAngle(heading[q] - heading[p]) / span / ds;
            }
            var curv = new float[count];
            const int GR = 5;
            float gsig = 2.0f, gwSum = 0f;
            var gw = new float[2 * GR + 1];
            for (int k = -GR; k <= GR; k++) { gw[k + GR] = Mathf.Exp(-(k * k) / (2f * gsig * gsig)); gwSum += gw[k + GR]; }
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = -GR; k <= GR; k++) sum += curvRaw[Idx(i + k)] * gw[k + GR];
                curv[i] = sum / gwSum;
            }
            prof.Length = (float)total; prof.Count = count; prof.Ds = ds;
            prof.Points = xs; prof.HalfWidth = hw; prof.Curvature = curv; prof.Heading = heading;
            prof.Bank = new float[count]; // real OSM roads: no synthetic banking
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

    [Serializable]
    public class SceneryRoad
    {
        public float width;
        public float[] coords; // flat [x0,z0,x1,z1,...] scaled metres
    }

    [Serializable]
    public class SceneryRoadData
    {
        public SceneryRoad[] roads;
    }

    /// <summary>Builds the drivable road mesh (with colliders), kerbs, rails, ground, props and start line from a TrackProfile.</summary>
    public partial class TrackBuilder : MonoBehaviour
    {
        public TrackProfile Profile { get; private set; }
        public GameObject Root { get; private set; }
        public GameObject GroundPlane { get; private set; }
        // Shared far-ground height field (world-space grid). The terrain
        // ribbon's outer edge and the distant ground mesh both sample this
        // exact grid, so the roadside connects to the far ground with no
        // step anywhere on the map (see BaseGroundY). Mountain tracks use a
        // finer cell (10 m) so ridges and peaks have real silhouette detail.
        float _baseCell = 16f;
        float _ridgeDetailAmp = 4f;
        float[] _baseH;
        float[] _baseNear; // per-cell distance to nearest road sample (build-time)
        float[] _baseRock; // per-cell exposed-rock factor 0..1 (slope + distance fade)
        int _baseNX, _baseNZ;
        Vector3 _baseOrigin;
        readonly List<Material> _mats = new List<Material>();
        readonly List<Transform> _houseRoots = new List<Transform>();
        readonly List<Vector3> _sceneryRoadPts = new List<Vector3>();
        readonly List<Vector4> _mountainRockDiscs = new List<Vector4>(); // x, z, footprint radius, kind
        readonly List<ReflectionProbe> _reflectionProbes = new List<ReflectionProbe>();
        MeshCollider _terrainCol;
        float _horizonAmp = 1f; // Phase 4 far-hill/ridge amplitude by theme
        // Ground-field shaping by theme (set in BuildTrack): how far the road's
        // own elevation influence extends before the base landscape takes over,
        // and how soon/too much the horizon hills ramp up with distance from
        // the road. Mountain themes (peaks/malico) bench the road into steep
        // slopes that rise right beside it, like the real Malico photos.
        float _roadInflFull = 80f, _roadInflFade = 260f, _hillRampNear = 240f, _hillRampFar = 700f, _hillGain = 105f;
        // Mountain bench cross-section (peaks theme): the road is cut into the
        // slope with a steep rock wall on the uphill side and a fill
        // embankment on the valley side, so it hugs the mountain instead of
        // sitting on a wide flat shelf.
        // Valley-side fill slope: gentle enough that a car can drive back up
        // onto the road from the grass (grass grip mu ~0.44; 0.26 ~ 15 deg).
        float _cutSlope = 0.9f, _fillSlope = 0.22f;
        bool _benchWall;
        // Flat road-level shoulder width before the roadside slope cone
        // begins (shared by the fine terrain ribbon and the base ground grid).
        const float BenchShoulder = 2.0f;
        // Real-DEM vertical gain. Malico is built at true 1:1 scale (since
        // the 2026-12-15 real-scale correction): horizontal metres and DEM
        // elevation metres are the same unit, so the gain is exactly 1 and
        // mountain altitudes are the real ones. (The old compressed build
        // used 5.5 on a 0.466x horizontal fit, which made slopes ~12x too
        // steep - towering walls, but not the real mountain.)
        float _demGain = 1.0f;
        // How far the carved road-cut wall holds before the natural mountain
        // surface is released to follow the real DEM relief (so peaks can rise
        // above the road-cut cone instead of being capped by it).
        const float CutHoldDist = 3f;
        const float CutReleaseDist = 16f;
        // How far the carved rock wall extends horizontally from the kerb edge
        // before blending into the natural mountain slope. Wider = a bigger
        // cliff face right beside the road.
        float _cutWallWide = 2.4f;
        // Pre-road (natural) height field, 16 m grid: the ribbon's bench wall
        // and the far ground both derive from it.
        float[] _baseNat;
        readonly HashSet<string> _propSizeLogged = new HashSet<string>();

        Material Mat(Color c, bool doubleSided = false)
        {
            var m = MatUtil.CreateLite(c); // lightweight diffuse for large-area track surfaces
            if (doubleSided && m.HasProperty("_Cull")) m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mats.Add(m);
            return m;
        }

        public void SetVisible(bool v) { if (Root != null) Root.SetActive(v); }

        public bool HasTrack => Root != null;

        /// <summary>Destroy the built track and free its grids. Used when the
        /// game returns to the menu: StartRace rebuilds the whole track from
        /// scratch anyway, so keeping it hidden would only waste RAM.</summary>
        public void ReleaseTrack()
        {
            ReleaseFullMap();
            if (Root != null) { Destroy(Root); Root = null; }
            foreach (var m in _mats) if (m != null) Destroy(m);
            _mats.Clear();
            _baseH = null; _baseNat = null; _baseNear = null; _baseRock = null;
            _terrainCol = null;
        }

        public TrackProfile BuildTrack(TrackDef def)
        {
            if (def != null && def.IsFullMap) return BuildFullMapTrack(def);
            Profile = TrackProfile.Build(def);
            _sceneryRoadPts.Clear();
            _horizonAmp = def.theme == "canyon" ? 1.2f : def.theme == "peaks" ? 1.45f : def.theme == "coast" ? 0.8f : 0.85f;
            if (def.theme == "peaks")
            {
                // Mountain-pass shaping (from Malico Street View photos): road
                // benched into the slope with a cut wall right beside it.
                _benchWall = true;
                _roadInflFull = 15f; _roadInflFade = 110f;
                _hillRampNear = 8f; _hillRampFar = 220f; _hillGain = 250f;
                // Finer far-ground grid + ridged crag detail for mountain relief.
                _baseCell = 10f;
                _ridgeDetailAmp = 12f;
            }
            else
            {
                _benchWall = false;
                _roadInflFull = 80f; _roadInflFade = 260f;
                _hillRampNear = 240f; _hillRampFar = 700f; _hillGain = 105f;
                _baseCell = 16f;
                _ridgeDetailAmp = 4f;
            }
            BuildBaseGroundGrid();
            if (Root != null) Destroy(Root);
            foreach (var m in _mats) if (m != null) Destroy(m);
            _mats.Clear();
            Root = new GameObject($"Track_{def.id}");
            Root.transform.SetParent(transform, false);
            var pal = def.palette ?? new PaletteDef();
            BuildGround(def, pal);
            BuildHorizonRidge(def, pal);
            BuildRoad(pal);
            BuildKerbsAndLines(pal);
            BuildRailings(def);
            BuildTerrain(def, pal);
            BuildPitLane(def);
            BuildStartLine(def, pal);
            BuildCheckpoints(def, pal);
            BuildProps(def, pal);
            // Roadside content (village houses, town buildings, gas stations,
            // banana plants, Philippine trees, roadside vegetation, landmarks,
            // street props, parked vehicles, scenery side streets) runs on ALL
            // maps so every track has the same roadside topology.
            BuildVillageHouses(def); BuildTownBuildings(def); BuildGasStations(def); BuildBananaPlants(def); BuildPhilippineTrees(def); BuildRoadsideVegetation(def); BuildLandmarksAndGuides(def); BuildStreetProps(def); BuildParkedVehicles(def);
            // Scenery side streets: Quirino uses OSM ways (Quirino world coords);
            // Malico uses the village street network from the attached
            // TerraPrinter GLB tile. Both are true to their own map frames.
            if (def.id == "quirino" || def.id == "malico") BuildSceneryRoads(def, pal);
            // Stylized rock fields covering the mountain slopes/ridges (built
            // after the scenery roads so rocks keep clear of side streets).
            BuildMountainRocks(def);
            // Malico mountain nature: fill the slopes with the Low-poly Nature
            // Pack (trees, bushes, plants, stones, logs, mushrooms) and patchy
            // meadow grass, with near-detail / far-low-quality chunk LODs.
            if (def.id == "malico") BuildMalicoNatureFill(def);
            // Grounding pass: analytic TerrainHeightAt can sit metres off the
            // actual terrain triangles (ribbon chords between lateral columns,
            // 16 m base grid), which showed as props floating beside the road.
            SnapSceneryToTerrain();
            // Far-prop culling (trees/rocks beyond fog range): renderers +
            // colliders toggled by camera distance (see PropCuller).
            var culler = Root.AddComponent<PropCuller>();
            foreach (var f in Root.GetComponentsInChildren<TreeFall>(true))
                culler.Register(f.transform.parent != null ? f.transform.parent : f.transform);
            foreach (var r in Root.GetComponentsInChildren<RockPush>(true))
                culler.Register(r.transform);
            foreach (var h in _houseRoots) culler.Register(h);
            // (Mountain rock chunks run their own near/far LOD + fog-range
            // visibility via RockChunkLod, so they are not registered here.)
            // Phase 2 probes: light-probe lattice along the centreline plus
            // reflection cubemaps (rendered once per race by GameManager
            // after sky/fog/ambient are set; see RenderReflectionProbes).
            BuildLightingProbes();
            Debug.Log($"TrackBuilder: {def.id} length={Profile.Length:0} m samples={Profile.Count}");
            return Profile;
        }

        // Phase 2 probes. Tracks are built at runtime, so real baked
        // lightmaps are not viable; instead: a light-probe lattice every
        // 60 m along the centreline (per-object SH for the moving cars,
        // fed by the trilight ambient until an editor bake exists) and
        // three reflection cubemaps rendered ONCE per race (128^2 on weak
        // GPUs, 256^2 otherwise) so URP Lit paint/props pick up sky+ground
        // reflections instead of looking matte. No per-frame probe cost.
        void BuildLightingProbes()
        {
            _reflectionProbes.Clear();
            // Light-probe lattice: probePositions has no runtime setter in
            // Unity 6 (Editor-only), so the lattice is created in Editor
            // builds as the foundation for a future bake. Player builds rely
            // on the trilight ambient SH plus the reflection probes below.
            int lightCount = 0;
#if UNITY_EDITOR
            var lpgGo = new GameObject("LightProbes");
            lpgGo.transform.SetParent(Root.transform, false);
            var lpg = lpgGo.AddComponent<LightProbeGroup>();
            var positions = new List<Vector3>();
            for (float s = 0f; s < Profile.Length; s += 60f)
                positions.Add(Profile.FrameAt(s).Position + Vector3.up * 3f);
            if (positions.Count > 0) lpg.probePositions = positions.ToArray();
            lightCount = positions.Count;
#endif

            bool weakGpu = SystemInfo.graphicsMemorySize < 2500;
            float[] fracs = { 0.2f, 0.5f, 0.8f };
            for (int i = 0; i < fracs.Length; i++)
            {
                var go = new GameObject($"ReflectionProbe{i + 1}");
                go.transform.SetParent(Root.transform, false);
                go.transform.position = Profile.FrameAt(fracs[i] * Profile.Length).Position + Vector3.up * 4f;
                var rp = go.AddComponent<ReflectionProbe>();
                rp.mode = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
                rp.refreshMode = UnityEngine.Rendering.ReflectionProbeRefreshMode.ViaScripting; // OnDemand equivalent
                rp.resolution = weakGpu ? 128 : 256;
                rp.clearFlags = UnityEngine.Rendering.ReflectionProbeClearFlags.Skybox;
                rp.nearClipPlane = 0.5f;
                rp.farClipPlane = 220f; // at the fog start; enough for local reflections
                rp.boxProjection = false;
                rp.blendDistance = 600f;
                rp.importance = i + 1;
                _reflectionProbes.Add(rp);
            }
            Debug.Log($"TrackBuilder: lighting probes light={lightCount} reflection={_reflectionProbes.Count} res={(weakGpu ? 128 : 256)}");
        }

        /// <summary>Render the reflection cubemaps once (called by GameManager
        /// after sky/fog/ambient are applied). No-op in edit-mode builds so
        /// headless verification never triggers a cubemap render.</summary>
        public void RenderReflectionProbes()
        {
            if (!Application.isPlaying) return;
            foreach (var rp in _reflectionProbes)
            {
                if (rp == null) continue;
                try { rp.RenderProbe(); }
                catch (System.Exception e) { Debug.LogWarning($"TrackBuilder: reflection probe render failed: {e.Message}"); }
            }
        }

        Vector3 P(TrackFrame f, float offsetTimesHw, float yOff)
        {
            float off = offsetTimesHw * f.HalfWidth;
            // Banked (superelevated) cross-section: outside of the bend rises
            // by BankSlope per metre across the road.
            return f.Position + f.Right * off + Vector3.up * (yOff - off * f.BankSlope);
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
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            // White vertex colours by default (Karera/Lite multiplies them;
            // authored colours, e.g. terrain, are set by their builders).
            if (mesh.colors == null)
            {
                var cols = new Color[verts.Count];
                for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                mesh.colors = cols;
            }
            mesh.RecalculateNormals();
            var go = new GameObject(name);
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (collider) go.AddComponent<MeshCollider>().sharedMesh = mesh;
            return go;
        }

        static string SurfaceTagForTheme(string theme)
        {
            return theme == "canyon" ? "SurfaceDirt" : "SurfaceGrass";
        }

        /// <summary>World-space far-ground height, exactly matching the
        /// "Ground" mesh surface (same grid, same triangle split). The roadside
        /// terrain ribbon settles onto this value at its outer edge, so the
        /// whole map is one connected surface.</summary>
        public float BaseGroundY(Vector3 world)
        {
            if (_fmReady) return FullMapHeightAt(world.x, world.z);
            if (_baseH == null) return GroundBaseY;
            return SampleGroundGrid(_baseH, world);
        }

        /// <summary>Natural (pre-road-bench) mountain height: the field the
        /// bench wall is carved out of. Same grid/sampling as BaseGroundY.</summary>
        float NaturalGroundY(Vector3 world)
        {
            if (_baseNat == null) return BaseGroundY(world);
            return SampleGroundGrid(_baseNat, world);
        }

        /// <summary>Diagnostics for the topology harness: natural ground and
        /// raw Malico DEM (NaN outside the tile) at a world position.</summary>
        public float DebugNaturalY(Vector3 world) => NaturalGroundY(world);
        public float DebugDemY(Vector3 world)
        {
            float demY = SampleMalicoDem(world.x, world.z, out float wgt);
            return wgt > 0f ? demY : float.NaN;
        }

        float SampleGroundGrid(float[] grid, Vector3 world)
        {
            float fx = Mathf.Clamp((world.x - _baseOrigin.x) / _baseCell, 0f, _baseNX - 1.001f);
            float fz = Mathf.Clamp((world.z - _baseOrigin.z) / _baseCell, 0f, _baseNZ - 1.001f);
            int ix = (int)fx, iz = (int)fz;
            float tx = fx - ix, tz = fz - iz;
            float h00 = grid[iz * _baseNX + ix];
            float h10 = grid[iz * _baseNX + ix + 1];
            float h01 = grid[(iz + 1) * _baseNX + ix];
            float h11 = grid[(iz + 1) * _baseNX + ix + 1];
            // Same diagonal split (00-11) as the ground mesh triangles.
            if (tx >= tz) return h00 + (h10 - h00) * tx + (h11 - h10) * tz;
            return h00 + (h11 - h01) * tx + (h01 - h00) * tz;
        }

        // Deterministic value noise + ridged fBm (mountain flanks), following
        // the standard procedural recipe: 1/f octaves with a ridged transform
        // (1-|n|) for sharp crests and domain warping to break the grid axis.
        static float Hash01(float x, float z)
        {
            float h = Mathf.Sin(x * 127.1f + z * 311.7f) * 43758.5453f;
            return h - Mathf.Floor(h);
        }

        static float ValueNoise(float x, float z)
        {
            int xi = Mathf.FloorToInt(x), zi = Mathf.FloorToInt(z);
            float tx = x - xi, tz = z - zi;
            float u = tx * tx * (3f - 2f * tx), v = tz * tz * (3f - 2f * tz);
            float a = Hash01(xi, zi), b = Hash01(xi + 1, zi);
            float c = Hash01(xi, zi + 1), d = Hash01(xi + 1, zi + 1);
            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        }

        static float RidgedFbm(float x, float z, int octaves)
        {
            float sum = 0f, wsum = 0f, amp = 0.5f, freq = 1f;
            for (int o = 0; o < octaves; o++)
            {
                float n = ValueNoise(x * freq, z * freq);
                n = 1f - Mathf.Abs(2f * n - 1f); // ridged: crest at the noise fold
                n *= n;                          // sharper crests, wide valleys
                sum += n * amp; wsum += amp;
                amp *= 0.5f; freq *= 2.03f;
            }
            return sum / Mathf.Max(wsum, 1e-5f);
        }

        // Large patchy mountain meadows ("some mountains have large grass
        // fields"): low-frequency masks shared by the terrain vertex tint, the
        // meadow grass scatter and the nature-pack understory so the fields
        // line up visually. Returns 0..1.
        static float MeadowMask(float wx, float wz)
        {
            float n1 = ValueNoise(wx * 0.0046f + 31.7f, wz * 0.0046f - 12.3f);
            float n2 = ValueNoise(wx * 0.0125f - 4.1f, wz * 0.0125f + 9.2f);
            return SmoothStepEdge(0.43f, 0.60f, n1 * 0.72f + n2 * 0.28f);
        }

        static Color MeadowTint(float wx, float wz)
        {
            float m = MeadowMask(wx, wz);
            if (m <= 0.001f) return Color.white;
            float accent = ValueNoise(wx * 0.021f + 3.3f, wz * 0.021f - 7.7f);
            // Ground material tint is strongly green; push the field vertex
            // colours toward deep lush green vs sun-dried golden grass so the
            // large patchy fields read clearly on the mountain sides.
            Color lush = new Color(0.72f, 1.02f, 0.62f);
            Color hay = new Color(1.45f, 1.18f, 0.55f);
            Color field = Color.Lerp(lush, hay, SmoothStepEdge(0.34f, 0.66f, accent));
            return Color.Lerp(Color.white, field, m * 0.95f);
        }

        float MountainRidge(float wx, float wz)
        {
            // Domain warp: push the noise grid around with a lower-frequency
            // field so ridges meander instead of following the sample axes.
            float wvx = ValueNoise(wx * 0.0011f + 5.2f, wz * 0.0011f - 3.1f) - 0.5f;
            float wvz = ValueNoise(wx * 0.0011f - 7.7f, wz * 0.0011f + 1.3f) - 0.5f;
            float rx = wx + wvx * 160f, rz = wz + wvz * 160f;
            return RidgedFbm(rx * 0.0022f, rz * 0.0022f, 4);
        }

        // Natural (pre-road) mountain height at a world XZ: rolling base +
        // far hills + the real Malico DEM inside its tile. The road bench is
        // carved into this field afterwards, so slopes rise beside the road.
        float NaturalGroundAt(float wx, float wz, float nearest, float roadY)
        {
            float roll = Mathf.Sin(wx * 0.011f + 1.3f) * Mathf.Sin(wz * 0.0083f - 0.7f) * 1.6f
                       + Mathf.Sin(wx * 0.021f - 0.4f) * 0.8f
                       + Mathf.Sin(wz * 0.017f + 2.0f) * 0.7f;
            float hillAmp = SmoothStepEdge(_hillRampNear, _hillRampFar, nearest) * _horizonAmp;
            if (_benchWall)
            {
                // Ridged fBm with no dead flat zones: every direction away
                // from the road climbs into a mountain flank (the old
                // positive-only wave left whole regions pinned at base height).
                float ridge = MountainRidge(wx, wz);
                roll += ridge * _hillGain * hillAmp;
            }
            else
            {
                float hillWave = Mathf.Sin(wx * 0.0042f + 1.7f) * Mathf.Sin(wz * 0.0036f - 0.6f) * 0.6f
                               + Mathf.Sin((wx + wz) * 0.0021f - 0.3f) * 0.4f;
                float hillPos = Mathf.Max(0f, hillWave);
                roll += hillPos * hillPos * _hillGain * hillAmp;
            }
            float h = (_benchWall ? roadY : GroundBaseY) + roll;
            // Real mountain topology: the DEM is the natural surface inside its
            // tile (feathered at the rect edges). True scale beside the road;
            // ridges grow farther out like the printed topology model.
            if (Profile.Def != null && Profile.Def.id == "malico" && _demH != null)
            {
                float demY = SampleMalicoDem(wx, wz, out float demW);
                if (demW > 0f)
                {
                    // True 1:1 scale: DEM deviations apply at face value
                    // (_demGain = 1), so peaks, slopes and valleys beside the
                    // road are the real altitudes and gradients.
                    float dev = demY - roadY;
                    if (dev > 0f) dev *= _demGain;
                    h = Mathf.Lerp(h, roadY + dev, demW);
                }
            }
            return h;
        }

        // Road bench cross-section at distance d past the kerb: a flat
        // road-level shoulder (BenchShoulder), then the ground is kept inside
        // a slope cone around the road edge before blending into the natural
        // terrain - a steep cut wall into the mountain on the uphill side
        // (cutSlope) and a gentle, climbable fill embankment on the valley
        // side (fillSlope, well inside tyre grip). No ditch: the ground
        // always meets the road edge so a car that leaves the road can simply
        // drive back onto it.
        static float BenchWallY(float startY, float naturalY, float d, float cutSlope, float fillSlope, float wallWide)
        {
            if (d <= 0f) return startY;
            float rise = Mathf.Max(0f, d - BenchShoulder);
            float blend = SmoothStepEdge(0f, wallWide, d);
            float mixed = Mathf.Lerp(startY, naturalY, blend);
            float lo = startY - fillSlope * rise;
            float hi = startY + cutSlope * rise;
            return Mathf.Clamp(mixed, lo, hi);
        }


        // Malico real-DEM heightfield (Resources/Data/malico_dem_full.txt),
        // extracted from the user's TerraPrinter GLB tile (Copernicus DEM,
        // lon 120.830126-120.885782, lat 16.145064-16.185475). Elevations are
        // true metres above sea level and the track frame is 1:1, so the DEM
        // is sampled at face value. Inside the tile rect the ground field
        // blends from the procedural shaping to the real mountain topology,
        // but only OUTSIDE the road's bench corridor — so the road stays
        // benched into the real slope beside it instead of sitting on
        // invented swells. The asphalt safety clamp still runs afterwards,
        // so DEM can never poke through the road.
        static float[] _demH;
        static int _demNX, _demNZ;
        static double _demLon0, _demLat0, _demLon1, _demLat1;
        static bool _demTried;

        static void LoadMalicoDem()
        {
            if (_demTried) return;
            _demTried = true;
            var ta = Resources.Load<TextAsset>("Data/malico_dem_full");
            if (ta == null) ta = Resources.Load<TextAsset>("Data/malico_dem");
            if (ta == null) { Debug.LogWarning("TrackBuilder: malico_dem.txt missing — procedural mountains only"); return; }
            try
            {
                var lines = ta.text.Split('\n');
                var hdr = lines[1].Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                _demLon0 = double.Parse(hdr[0], ci); _demLat0 = double.Parse(hdr[1], ci);
                _demLon1 = double.Parse(hdr[2], ci); _demLat1 = double.Parse(hdr[3], ci);
                _demNX = int.Parse(hdr[4], ci); _demNZ = int.Parse(hdr[5], ci);
                _demH = new float[_demNX * _demNZ];
                int k = 0;
                for (int li = 2; li < lines.Length && k < _demH.Length; li++)
                {
                    foreach (var tok in lines[li].Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (k >= _demH.Length) break;
                        _demH[k++] = float.Parse(tok, ci);
                    }
                }
                if (k < _demH.Length) { _demH = null; Debug.LogWarning("TrackBuilder: malico_dem.txt truncated"); }
                else Debug.Log($"TrackBuilder: malico DEM loaded {_demNX}x{_demNZ} from {ta.name}");
            }
            catch (Exception e) { _demH = null; Debug.LogWarning($"TrackBuilder: malico_dem parse failed: {e.Message}"); }
        }

        // DEM height (game Y) at a world XZ, plus a 0..1 feather weight by
        // distance inside the tile rect (game metres). The track frame is
        // 1:1 real scale: game = A + 1.0 * R(-2.24deg) * (geo - ref) with
        // A = (856, 144) the same anchor the old 0.46638x fit used, so
        // rx/rz below are plain metre offsets from the anchor.
        float SampleMalicoDem(float wx, float wz, out float edgeW)
        {
            edgeW = 0f;
            if (_demH == null) return 0f;
            float rx = wx - 856f, rz = wz - 144f;
            double c = System.Math.Cos(-2.24 * System.Math.PI / 180.0), s = System.Math.Sin(-2.24 * System.Math.PI / 180.0);
            double dx = c * rx + s * rz, dy = -s * rx + c * rz;
            double lon = 120.85 + (dx + 2508.2) / 106921.5;
            double lat = 16.16 + (dy + 1321.3) / 110574.0;
            double edgeLonM = System.Math.Min(lon - _demLon0, _demLon1 - lon) * 106921.5;
            double edgeLatM = System.Math.Min(lat - _demLat0, _demLat1 - lat) * 110574.0;
            double edge = System.Math.Min(edgeLonM, edgeLatM);
            if (edge < 0) return 0f;
            edgeW = SmoothStepEdge(0f, 120f, (float)edge);
            double fx = (lon - _demLon0) / (_demLon1 - _demLon0) * (_demNX - 1);
            double fz = (lat - _demLat0) / (_demLat1 - _demLat0) * (_demNZ - 1);
            int ix = Mathf.Clamp(Mathf.FloorToInt((float)fx), 0, _demNX - 2);
            int iz = Mathf.Clamp(Mathf.FloorToInt((float)fz), 0, _demNZ - 2);
            float tx = Mathf.Clamp01((float)(fx - ix)), tz = Mathf.Clamp01((float)(fz - iz));
            int a = iz * _demNX + ix;
            float h00 = _demH[a], h10 = _demH[a + 1], h01 = _demH[a + _demNX], h11 = _demH[a + _demNX + 1];
            return (h00 + (h10 - h00) * tx) + ((h01 + (h11 - h01) * tx) - (h00 + (h10 - h00) * tx)) * tz;
        }

        void BuildBaseGroundGrid()
        {
            LoadMalicoDem();
            const float margin = 550f; // Phase 4: room for horizon hills to rise
            _baseOrigin = new Vector3(Profile.MinX - margin, 0f, Profile.MinZ - margin);
            _baseNX = Mathf.CeilToInt((Profile.MaxX - Profile.MinX + margin * 2f) / _baseCell) + 1;
            _baseNZ = Mathf.CeilToInt((Profile.MaxZ - Profile.MinZ + margin * 2f) / _baseCell) + 1;
            _baseH = new float[_baseNX * _baseNZ];
            _baseNear = new float[_baseNX * _baseNZ];
            _baseNat = new float[_baseNX * _baseNZ];
            // Road influence samples every ~12 m (elevation varies slowly).
            int stride = Mathf.Max(1, Mathf.RoundToInt(12f / Profile.Ds));
            int ns = (Profile.Count + stride - 1) / stride;
            // Sprint road continuations (scenic asphalt past A/B) are shaped
            // into the ground field too, so their benches/cut slopes blend
            // into the terrain at the finish line with no floating ramp.
            int maxSamples = ns + (Profile.IsSprint ? 2 * (Mathf.CeilToInt(RoadContinuationLen / 6f) + 1) : 0);
            var sx = new float[maxSamples]; var sy = new float[maxSamples];
            var sz = new float[maxSamples]; var shw = new float[maxSamples];
            var shd = new float[maxSamples]; var sbank = new float[maxSamples];
            for (int i = 0; i < ns; i++)
            {
                int pi = Mathf.Min(i * stride, Profile.Count - 1);
                var p = Profile.Points[pi];
                sx[i] = p.x; sy[i] = p.y; sz[i] = p.z; shw[i] = Profile.HalfWidth[pi]; shd[i] = Profile.Heading[pi];
                sbank[i] = Profile.Bank != null ? Profile.Bank[pi] : Mathf.Clamp(Profile.Curvature[pi] * 2f, -0.08f, 0.08f);
            }
            if (Profile.IsSprint)
            {
                for (int e = 0; e < 2; e++)
                {
                    float sEnd = e == 0 ? 0f : Profile.Length;
                    bool fwd = e == 1;
                    for (float a = 6f; a <= RoadContinuationLen + 0.01f; a += 6f)
                    {
                        if (ns >= sx.Length) break;
                        var cf = ContinuationFrame(sEnd, fwd, a);
                        sx[ns] = cf.Position.x; sy[ns] = cf.Position.y; sz[ns] = cf.Position.z;
                        shw[ns] = cf.HalfWidth; shd[ns] = cf.HeadingRad; sbank[ns] = cf.BankSlope;
                        ns++;
                    }
                }
            }
            float baseY = GroundBaseY;
            // Elevation averaging radius: small enough that right beside a
            // road the field is that road's height (not the average of far
            // arms), large enough to stay smooth where arms meet.
            const float sigma = 60f;
            for (int z = 0; z < _baseNZ; z++)
            {
                float wz = _baseOrigin.z + z * _baseCell;
                for (int x = 0; x < _baseNX; x++)
                {
                    float wx = _baseOrigin.x + x * _baseCell;
                    float wsum = 0f, ysum = 0f, bestD2 = float.MaxValue, bestHw = 0f, minSurf = float.MaxValue;
                    int bestI = 0;
                    for (int i = 0; i < ns; i++)
                    {
                        float dx = wx - sx[i], dz = wz - sz[i];
                        float d2 = dx * dx + dz * dz;
                        if (d2 < bestD2) { bestD2 = d2; bestHw = shw[i]; bestI = i; }
                        float q = d2 / (sigma * sigma);
                        float w = 1f / (1f + q * q); // smooth rational falloff
                        wsum += w; ysum += w * sy[i];
                        // Lowest banked asphalt surface of any nearby arm (lateral
                        // clamped at the kerb: no extrapolation beyond the road).
                        // Rim widened +16m beyond the kerb so grid nodes between
                        // switchback legs (25-35m apart, different heights) are
                        // clamped by the LOWEST arm — otherwise 16m-cell
                        // interpolation between arms poked through the lower
                        // road by up to ~0.8m (found in MapCheckVerify).
                        float rim = shw[i] * 1.18f + 16f;
                        if (d2 < rim * rim)
                        {
                            float hd = shd[i];
                            var right = new Vector3(Mathf.Cos(hd), 0f, -Mathf.Sin(hd));
                            float lat = Mathf.Clamp(Vector3.Dot(right, new Vector3(wx - sx[i], 0f, wz - sz[i])), -shw[i], shw[i]);
                            float bank = sbank[i];
                            minSurf = Mathf.Min(minSurf, sy[i] - lat * bank);
                        }
                    }
                    float roadY = wsum > 1e-5f ? ysum / wsum : baseY;
                    float nearest = Mathf.Sqrt(bestD2);
                    // Banked surface of the NEAREST road sample: the bench
                    // cross-section anchors to this (not the broad weighted
                    // average, which on stacked switchbacks mixes in the lower
                    // legs and drags the ground metres below the road it sits
                    // beside).
                    float roadNearY = roadY;
                    {
                        float nhd = shd[bestI];
                        var nright = new Vector3(Mathf.Cos(nhd), 0f, -Mathf.Sin(nhd));
                        float nlat = Mathf.Clamp(Vector3.Dot(nright, new Vector3(wx - sx[bestI], 0f, wz - sz[bestI])), -shw[bestI], shw[bestI]);
                        roadNearY = sy[bestI] - nlat * sbank[bestI];
                    }
                    // Natural mountain surface first (procedural + real DEM),
                    // then carve the road bench into it.
                    float natY = NaturalGroundAt(wx, wz, nearest, roadY);
                    float h;
                    if (_benchWall)
                    {
                        float edge = bestHw * 1.18f;
                        float d = Mathf.Max(0f, nearest - edge);
                        // Same cross-section as the fine terrain ribbon
                        // (BenchWallY) near the road: flat road-level shoulder,
                        // then a 42-degree cut wall on the uphill side and a
                        // gentle climbable fill on the valley side. The cut
                        // wall cap is released further out so the real-DEM
                        // peaks tower above the road cut like real life.
                        float rise = Mathf.Max(0f, d - BenchShoulder);
                        float benchY = Mathf.Lerp(roadNearY, natY, SmoothStepEdge(0f, 28f, d));
                        benchY = Mathf.Max(benchY, roadNearY - _fillSlope * rise);
                        float cutHi = roadNearY + _cutSlope * rise;
                        if (benchY > cutHi)
                        {
                            float cutW = SmoothStepEdge(CutHoldDist, CutReleaseDist, d);
                            benchY = Mathf.Lerp(cutHi, benchY, cutW);
                        }
                        h = benchY;
                    }
                    else
                    {
                        // Full road height within _roadInflFull of the road,
                        // fading to the rolling base by _roadInflFade.
                        float infl = 1f - SmoothStepEdge(_roadInflFull, _roadInflFade, nearest);
                        h = Mathf.Lerp(natY, roadY, infl);
                    }
                    // Safety: under/next to the asphalt the ground must stay
                    // below the lowest nearby road surface (never poke through
                    // it). Fade reaches a full grid cell past the edge so every
                    // triangle that can contain a road point is clamped.
                    if (minSurf < float.MaxValue)
                    {
                        // Keep the grid safely under the asphalt without
                        // ripping it away from the road edge: the old 1 m drop
                        // over 3..24 m left the ground hanging a metre below
                        // the kerb on tight bends where the fine ribbon is
                        // short, so leaving the road meant falling off a ledge.
                        float roadClampW = 1f - SmoothStepEdge(4f, 24f, nearest - bestHw);
                        h = Mathf.Lerp(h, Mathf.Min(h, minSurf - 0.35f), roadClampW);
                    }
                    _baseH[z * _baseNX + x] = h;
                    _baseNat[z * _baseNX + x] = natY;
                    _baseNear[z * _baseNX + x] = nearest;
                }
            }
            // Rocky micro-relief on the mountain flanks: ridged crags + fine
            // roughness added to the ground grid, faded to zero within ~16 m of
            // the road so the bench, kerb seam and climbable return slopes are
            // untouched. Gives peaks real ridges and gullies instead of smooth
            // interpolated DEM cells.
            if (_ridgeDetailAmp > 0f)
            {
                for (int z = 0; z < _baseNZ; z++)
                {
                    float wz = _baseOrigin.z + z * _baseCell;
                    for (int x = 0; x < _baseNX; x++)
                    {
                        int idx = z * _baseNX + x;
                        // Fade in only beyond the terrain ribbon's maximum
                        // reach from the centreline (edge ~8.5 m + 34 m ≈
                        // 42.5 m): crags under the ribbon made its 2 m-station
                        // chords diverge from the 10-16 m grid triangles by
                        // more than the 0.9 m outer tuck could bury (seam
                        // hover up to ~0.7 m, mesh-measured). Beyond the
                        // ribbon the grid IS the surface, so crags are safe.
                        float mask = SmoothStepEdge(44f, 80f, _baseNear[idx]);
                        if (mask <= 0.0001f) continue;
                        float wx = _baseOrigin.x + x * _baseCell;
                        float ridge = RidgedFbm(wx * 0.0135f + 7.3f, wz * 0.0135f - 2.9f, 3); // sharp crests
                        float fine = ValueNoise(wx * 0.058f + 13.1f, wz * 0.058f + 5.7f) - 0.5f;
                        _baseH[idx] += mask * ((ridge - 0.48f) * _ridgeDetailAmp + fine * 2.6f);
                    }
                }
            }
            // Exposed-rock factor per cell for the far-ground vertex tint:
            // steep cells far from the road read as bare rock/earth (the real
            // Malico ridges are heavily dissected with brown-grey exposed
            // slopes), fading out near the road so the ribbon seam stays clean.
            _baseRock = new float[_baseH.Length];
            for (int z = 0; z < _baseNZ; z++)
            {
                for (int x = 0; x < _baseNX; x++)
                {
                    int idx = z * _baseNX + x;
                    float slx = Mathf.Abs(_baseH[z * _baseNX + Mathf.Min(x + 1, _baseNX - 1)] - _baseH[z * _baseNX + Mathf.Max(x - 1, 0)]) / (2f * _baseCell);
                    float slz = Mathf.Abs(_baseH[Mathf.Min(z + 1, _baseNZ - 1) * _baseNX + x] - _baseH[Mathf.Max(z - 1, 0) * _baseNX + x]) / (2f * _baseCell);
                    float slope = Mathf.Max(slx, slz);
                    _baseRock[idx] = SmoothStepEdge(0.62f, 1.45f, slope) * SmoothStepEdge(15f, 60f, _baseNear[idx]); // thresholds x1.9 for amplified DEM relief + crag detail (prevents full-map rock flood)
                }
            }
        }

        void BuildGround(TrackDef def, PaletteDef pal)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var cols = new List<Color>();
            var tris = new List<int>();
            var rockTint = new Color(0.62f, 0.57f, 0.50f); // exposed rock/earth absolute tint (multiplied over the ground texture+material tint)
            for (int z = 0; z < _baseNZ; z++)
            {
                float wz = _baseOrigin.z + z * _baseCell;
                for (int x = 0; x < _baseNX; x++)
                {
                    float wx = _baseOrigin.x + x * _baseCell;
                    verts.Add(new Vector3(wx, _baseH[z * _baseNX + x], wz));
                    uvs.Add(new Vector2(wx / 9f, wz / 9f)); // same 9 m tile as the ribbon
                    float rf = _baseRock != null ? _baseRock[z * _baseNX + x] : 0f;
                    Color gc = Color.Lerp(Color.white, rockTint, rf);
                    if (def.theme == "peaks")
                    {
                        Color mt = MeadowTint(wx, wz);
                        gc = new Color(gc.r * mt.r, gc.g * mt.g, gc.b * mt.b, gc.a);
                    }
                    cols.Add(gc);
                }
            }
            for (int z = 0; z < _baseNZ - 1; z++)
            {
                for (int x = 0; x < _baseNX - 1; x++)
                {
                    int i00 = z * _baseNX + x, i10 = i00 + 1, i01 = i00 + _baseNX, i11 = i01 + 1;
                    // Upward winding, 00-11 diagonal (matches BaseGroundY).
                    tris.Add(i00); tris.Add(i11); tris.Add(i10);
                    tris.Add(i00); tris.Add(i01); tris.Add(i11);
                }
            }
            var mesh = new Mesh { name = "Ground" };
            mesh.indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.colors = cols.ToArray();
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            var ground = new GameObject("Ground");
            GroundPlane = ground;
            ground.tag = SurfaceTagForTheme(def.theme);
            ground.transform.SetParent(Root.transform, false);
            ground.AddComponent<MeshFilter>().sharedMesh = mesh;
            var gmat = Mat(pal.Ground());
            var gtex = GroundTex();
            if (gtex != null)
            {
                MatUtil.SetMainTex(gmat, gtex);
                var rc = pal.Ground();
                float lum = (rc.r + rc.g + rc.b) / 3f;
                if (lum > 0.001f)
                    gmat.color = new Color(Mathf.Clamp(rc.r / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.g / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.b / lum * 0.92f, 0f, 1.15f));
            }
            ground.AddComponent<MeshRenderer>().sharedMaterial = gmat;
            ground.AddComponent<MeshCollider>().sharedMesh = mesh; // drivable off-road
        }

        static Texture2D _groundTex;
        static bool _groundTried;

        static Texture2D GroundTex()
        {
            if (_groundTried) return _groundTex;
            _groundTried = true;
            _groundTex = Resources.Load<Texture2D>("Textures/ground_grass_diff_1k");
            if (_groundTex != null)
            {
                _groundTex.wrapMode = TextureWrapMode.Repeat;
                _groundTex.anisoLevel = 8; // Phase 8: sharper at grazing angles
            }
            return _groundTex;
        }

        static Texture2D _asphaltTex;
        static bool _asphaltTried;

        static Texture2D AsphaltTex()
        {
            if (_asphaltTried) return _asphaltTex;
            _asphaltTried = true;
            // Cement (concrete) road surface — Poly Haven "Brushed Concrete"
            // CC0 diffuse. Philippine highways/mountain roads are concrete.
            _asphaltTex = Resources.Load<Texture2D>("Textures/cement_road");
            if (_asphaltTex == null) _asphaltTex = Resources.Load<Texture2D>("Textures/asphalt_02_diff_1k");
            if (_asphaltTex != null)
            {
                _asphaltTex.wrapMode = TextureWrapMode.Repeat;
                _asphaltTex.anisoLevel = 4;
            }
            return _asphaltTex;
        }

        // Roadside village houses (Kenney CC0 suburban/modular FBX in
        // Resources/Models/Houses): placed along the village segments of
        // the Quirino loop (Gundaway/Zamora near start, Burgos south,
        // Santo Domingo east), sized to ~5-6.5 m tall with bounds-fitted
        // box colliders so they cannot be driven through.
        // Village houses from the LowPoly House 20 Pack (fallback: Kenney houses).
        // Densified frontage in the village clusters + second rows behind, rural
        // scatter along the whole lap, and frontage along the non-playable OSM
        // scenery side streets — every house kept Euclidean-clear of the playable
        // road (any arm) and of the road it fronts, deduped on a 9 m grid.
        void BuildVillageHouses(TrackDef def)
        {
            _houseRoots.Clear();
            var rng = new System.Random(def.propSeed + 4242);
            float R01() => (float)rng.NextDouble();
            var group = new GameObject("VillageHouses");
            group.transform.SetParent(Root.transform, false);
            var variants = HousePackFactory.GetVariants();
            if (variants == null || variants.Length == 0)
            {
                BuildVillageHousesKenney(def, group, rng);
                return;
            }

            float L = Profile.Length;
            // 1 m centreline samples for Euclidean road clearance (any arm).
            var centreSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < L; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                centreSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            ((Vector3 pos, float hw, TrackFrame frame, float s) smp, float dist) NearestSample(Vector3 pos, int stride = 1)
            {
                int bi = 0; float best = float.MaxValue;
                for (int i = 0; i < centreSamples.Count; i += stride)
                {
                    var d = centreSamples[i].pos - pos; d.y = 0f;
                    float sq = d.sqrMagnitude;
                    if (sq < best) { best = sq; bi = i; }
                }
                return (centreSamples[bi], Mathf.Sqrt(best));
            }
            Vector3 PushClearOfRoad(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    var (smp, dist) = NearestSample(pos);
                    nearFrame = smp.frame; nearS = smp.s;
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            float GroundYAt(Vector3 wp)
            {
                var (smp, _) = NearestSample(wp, 5);
                float latOff = Vector3.Dot(smp.frame.Right, wp - smp.frame.Position);
                // Far from the playable road TerrainHeightAt would answer for
                // the perpendicular FOOT on the frame line, not for wp (the
                // foot can be 100s of m away along the road in open country,
                // metres off in height). Beyond the ribbon reach the correct
                // surface is the shared ground field at wp itself.
                if (Mathf.Abs(latOff) > 40f) return BaseGroundY(wp);
                return TerrainHeightAt(smp.frame, latOff, smp.s);
            }

            // Dedupe on a grid so main-road / rural / scenery houses never overlap/stack.
            // Mountain villages use a finer 8 m grid (dense frontage); town loops 12 m.
            float cellM = def.theme == "peaks" ? 8f : 12f;
            var occupied = new HashSet<long>();
            long CellKey(int cx, int cz) => ((long)cx << 32) | (uint)cz;
            bool CellFree(Vector3 p)
            {
                int cx = Mathf.RoundToInt(p.x / cellM), cz = Mathf.RoundToInt(p.z / cellM);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (occupied.Contains(CellKey(cx + dx, cz + dz))) return false;
                return true;
            }
            void MarkCell(Vector3 p) => occupied.Add(CellKey(Mathf.RoundToInt(p.x / cellM), Mathf.RoundToInt(p.z / cellM)));

            int placed = 0;
            Physics.SyncTransforms(); // house raycast grounding below needs current colliders
            // avoidPt/avoidBase: also keep the footprint clear of this point
            // (the centreline point of the road being fronted).
            bool PlaceHouse(Vector3 pos, float yawDeg, float targetH, Vector3 avoidPt, float avoidBase)
            {
                var v = variants[rng.Next(variants.Length)];
                float sf = targetH / Mathf.Max(v.Height, 0.1f);
                sf = Mathf.Min(sf, 12f / Mathf.Max(v.Size.x, 0.1f), 15f / Mathf.Max(v.Size.z, 0.1f));
                sf = Mathf.Clamp(sf, 0.15f, 3f);
                float boundR = 0.5f * Mathf.Sqrt(v.Size.x * v.Size.x + v.Size.z * v.Size.z) * sf;
                pos = PushClearOfRoad(pos, boundR + 3.0f, out _, out _);
                {
                    var away = pos - avoidPt; away.y = 0f;
                    float needD = avoidBase + boundR + 2.4f;
                    float d = away.magnitude;
                    if (d < needD && d > 0.01f) pos += away.normalized * (needD - d);
                }
                if (!CellFree(pos)) return false;
                // Rocky mountain: hard cap at 6 houses (-80% from 31):
                // the real Malico is a handful of buildings on a rocky slope.
                if (def.theme == "peaks" && placed >= 6) return false;
                pos.y = GroundYAt(pos) - 0.25f;
                // Rule: no objects where high ground rises beside the road
                // (the bare cut wall of a rocky mountain).
                {
                    var (hsmp, _) = NearestSample(pos, 3);
                    float hlat = Vector3.Dot(hsmp.frame.Right, pos - hsmp.frame.Position);
                    if (OnBenchWallSide(hsmp.frame, hlat, hsmp.s)) return false;
                }
                // Definitive grounding: snap to the actual terrain mesh surface
                // (analytic height can leave houses buried/floating where the
                // ribbon mesh interpolation differs, esp. far scenery streets).
                // Mask excludes layer 8 (house/building colliders) so grounding
                // never snaps onto a neighbouring roof (stacked houses); rocks excluded too.
                if (Physics.Raycast(pos + Vector3.up * 30f, Vector3.down, out var hit, 80f, ~(1 << 8), QueryTriggerInteraction.Ignore)
                    && hit.collider.GetComponentInParent<RockPush>() == null)
                {
                    // Steep-slope gate: on >44deg ground a flat-floored house would
                    // float downhill / bury uphill by metres — skip the spot.
                    if (hit.normal.y < 0.72f) return false;
                    pos.y = hit.point.y - 0.25f;
                }
                var go = new GameObject("House");
                go.transform.SetParent(group.transform, false);
                go.transform.position = pos;
                go.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                go.transform.localScale = Vector3.one * sf;
                foreach (var part in v.Parts)
                {
                    var ch = new GameObject("HousePart");
                    ch.transform.SetParent(go.transform, false);
                    ch.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var r = ch.AddComponent<MeshRenderer>();
                    r.sharedMaterials = part.Materials;
                    r.shadowCastingMode = ShadowCastingMode.Off; // scenery shadow pass is the big iGPU cost
                }
                var bc = go.AddComponent<BoxCollider>();
                bc.size = v.Size;
                bc.center = new Vector3(0f, v.Size.y * 0.5f, 0f);
                go.layer = 8; // excluded from grounding raycasts (no roof-stacking)
                _houseRoots.Add(go.transform);
                MarkCell(pos);
                placed++;
                return true;
            }

            // 1) Village frontages (Gundaway hub / Zamora / Burgos / Santo Domingo):
            //    dense alternating rows close to the kerb + a second row behind.
            //    Mountain tracks (satellite-verified): the real road is mostly
            //    empty — keep ONE village cluster around the summit/viewpoint
            //    stretch (Malico village ~73 households) instead of three.
            bool mountain = def.theme == "peaks";
            var clusters = mountain
                ? new[] { (0.004f, 0.24f) }
                : new[] { (0.00f, 0.30f), (0.44f, 0.56f), (0.80f, 0.95f) };
            // Malico village fill from the user's TerraPrinter tile
            // (malico-map.3mf, Buildings object): 9 real OSM buildings NW of
            // the village centre, placed at their exact 1:1 game-frame
            // positions (model->lon/lat via tile rect, then the sprint's
            // endpoint-anchored fit at scale 1.0 about anchor (856,144)).
            // Yaw/height from footprint PCA.
            if (mountain)
            {
                var tileBld = new[]
                {
                    (363.7f, 604.8f, 117f, 5.2f), (379.6f, 612.5f, 32f, 5.1f),
                    (371.9f, 648.7f, 105f, 4.4f), (386.0f, 634.8f, 10f, 6.1f),
                    (362.6f, 637.0f, 117f, 4.3f), (355.8f, 661.4f, 95f, 4.5f),
                    (360.5f, 618.5f, 109f, 4.4f), (345.5f, 603.3f, 19f, 4.6f),
                    (351.7f, 597.9f, 88f, 4.9f),
                };
                foreach (var (bx, bz, byaw, bh) in tileBld)
                {
                    var want = new Vector3(bx, 0f, bz);
                    int bi = 0; float bd = float.MaxValue;
                    for (int pi = 0; pi < Profile.Count; pi++)
                    {
                        var d = Profile.Points[pi] - want; d.y = 0f;
                        if (d.sqrMagnitude < bd) { bd = d.sqrMagnitude; bi = pi; }
                    }
                    float bs = bi * Profile.Ds;
                    var bf = Profile.FrameAt(bs);
                    var bpos = new Vector3(bx, 0f, bz);
                    float blat = Vector3.Dot(bf.Right, bpos - bf.Position);
                    bpos.y = TerrainHeightAt(bf, blat, bs) - 0.25f;
                    PlaceHouse(bpos, byaw, bh, bf.Position, bf.HalfWidth);
                }
            }
            foreach (var (f0, f1) in clusters)
            {
                float s = f0 * L + 12f;
                float sEnd = f1 * L;
                int side = rng.Next(2) == 0 ? -1 : 1;
                while (s < sEnd)
                {
                    float sw = Profile.Wrap(s);
                    var f = Profile.FrameAt(sw);
                    float headingDeg = f.HeadingRad * Mathf.Rad2Deg;
                    float lat = side * (f.HalfWidth + (mountain ? 6f : 7f) + R01() * 5f);
                    Vector3 pos = f.Position + f.Right * lat;
                    pos.y = TerrainHeightAt(f, lat, sw) - 0.25f;
                    PlaceHouse(pos, headingDeg + (side > 0 ? -90f : 90f) + (R01() - 0.5f) * 14f, 4.8f + R01() * 2.8f, f.Position, f.HalfWidth);
                    if (R01() < (mountain ? 0.2f : 0.5f))
                    {
                        float lat2 = side * (f.HalfWidth + 14f + R01() * 6f);
                        Vector3 pos2 = f.Position + f.Right * lat2 + f.ForwardXZ * (5f + R01() * 6f);
                        pos2.y = TerrainHeightAt(f, lat2, sw) - 0.25f;
                        PlaceHouse(pos2, headingDeg + (side > 0 ? -90f : 90f) + (R01() - 0.5f) * 30f, 4.8f + R01() * 2.8f, f.Position, f.HalfWidth);
                    }
                    side = -side;
                    // Rocky mountains stay sparse: wider frontage spacing.
                    s += mountain ? 16f + R01() * 8f : 14f + R01() * 8f;
                }
            }

            // 2) Rural scatter along the whole lap (isolated farmhouses in the
            //    fields). Mountain roads stay near-empty (satellite: isolated
            //    farms only), so the scatter step roughly triples there.
            float scatterStep = mountain ? 220f : 38f;
            float scatterVar = mountain ? 150f : 30f;
            for (float s = 20f; s < L - 10f; s += scatterStep + R01() * scatterVar)
            {
                if (R01() < (mountain ? 0.65f : 0.3f)) continue;
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                float side = R01() < 0.5f ? -1f : 1f;
                float lat = side * (f.HalfWidth + 11f + R01() * 14f);
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, sw) - 0.25f;
                PlaceHouse(pos, f.HeadingRad * Mathf.Rad2Deg + (side > 0 ? -90f : 90f) + (R01() - 0.5f) * 40f, 4.6f + R01() * 2.6f, f.Position, f.HalfWidth);
            }

            // 3) Scenery (non-playable) OSM side streets: houses fronting them,
            //    denser near the playable loop / village clusters, sparser far out.
            int sceneryPlaced = 0;
            // Scenery side streets are Quirino OSM data — only front them with
            // houses on Quirino itself (elsewhere they would scatter through
            // unrelated mountain/interior terrain near the world origin).
            var sceneryAsset = def.id == "quirino" ? Resources.Load<TextAsset>("Data/scenery_roads") : null;
            if (sceneryAsset != null)
            {
                var data = JsonUtility.FromJson<SceneryRoadData>(sceneryAsset.text);
                if (data != null && data.roads != null)
                {
                    foreach (var road in data.roads)
                    {
                        if (road.coords == null || road.coords.Length < 4) continue;
                        float halfWs = Mathf.Max(road.width, 2f) * 0.5f;
                        var pts = new List<Vector3>();
                        for (int i = 0; i + 1 < road.coords.Length; i += 2)
                            pts.Add(new Vector3(road.coords[i], 0f, road.coords[i + 1]));
                        if (pts.Count < 2) continue;
                        var cum = new List<float> { 0f };
                        for (int i = 1; i < pts.Count; i++) cum.Add(cum[i - 1] + Vector3.Distance(pts[i - 1], pts[i]));
                        float total = cum[cum.Count - 1];
                        int seg = 1;
                        for (float d = 14f + R01() * 12f; d < total - 6f; d += 20f + R01() * 16f)
                        {
                            while (seg < pts.Count - 1 && cum[seg] < d) seg++;
                            float segLen = Mathf.Max(cum[seg] - cum[seg - 1], 0.01f);
                            float t = Mathf.Clamp01((d - cum[seg - 1]) / segLen);
                            Vector3 p = Vector3.Lerp(pts[seg - 1], pts[seg], t);
                            Vector3 dir = pts[seg] - pts[seg - 1]; dir.y = 0f;
                            if (dir.sqrMagnitude < 1e-6f) continue;
                            dir.Normalize();
                            var perp = new Vector3(-dir.z, 0f, dir.x);
                            float sideSign = R01() < 0.5f ? -1f : 1f;
                            Vector3 cand = p + perp * (sideSign * (halfWs + 4.5f + R01() * 4f));
                            var (_, distToRoad) = NearestSample(cand, 3);
                            float prob = distToRoad < 55f ? 0.9f : distToRoad < 130f ? 0.65f : 0.35f;
                            if (R01() > prob) continue;
                            cand.y = GroundYAt(cand) - 0.25f;
                            float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg + (sideSign > 0 ? -90f : 90f) + (R01() - 0.5f) * 16f;
                            if (PlaceHouse(cand, yaw, 4.6f + R01() * 2.8f, p, halfWs)) sceneryPlaced++;
                        }
                    }
                }
            }
            Debug.Log($"TrackBuilder: placed {placed} village houses on {def.id} ({sceneryPlaced} along scenery roads)");
        }

        void BuildVillageHousesKenney(TrackDef def, GameObject group, System.Random rng)
        {
            string[] modelNames =
            {
                "building-type-a", "building-type-c", "building-type-e", "building-type-g",
                "building-type-i", "building-type-k", "building-type-m", "building-type-o",
                "building-type-q", "building-type-s", "building-type-u",
                "building-sample-house-a", "building-sample-house-b", "building-sample-house-c",
            };
            var prefabs = new List<GameObject>();
            foreach (var n in modelNames)
            {
                var p = Resources.Load<GameObject>("Models/Houses/" + n);
                if (p != null) prefabs.Add(p);
            }
            if (prefabs.Count == 0)
            {
                Debug.LogWarning("TrackBuilder: no house prefabs found under Resources/Models/Houses");
                return;
            }
            // GPU instancing for house materials (shared assets): same
            // mesh+material instances batch into instanced draws.
            foreach (var p in prefabs)
                foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                    foreach (var m in r.sharedMaterials)
                        if (m != null) m.enableInstancing = true;
            // Native-size verification (logged once per prefab at build).
            foreach (var p in prefabs)
            {
                var rends = p.GetComponentsInChildren<Renderer>(true);
                if (rends.Length == 0) continue;
                var b = rends[0].bounds;
                for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
                Debug.Log($"HouseSize {p.name}: native {b.size.x:F2} x {b.size.y:F2} x {b.size.z:F2} m (W x H x D)");
            }
            float L = Profile.Length;
            // (startFrac, endFrac) village clusters along the lap.
            var clusters = new[] { (0.00f, 0.30f), (0.44f, 0.56f), (0.80f, 0.95f) };
            int placed = 0;
            foreach (var (f0, f1) in clusters)
            {
                float s = f0 * L + 15f;
                float sEnd = f1 * L;
                int side = rng.Next(2) == 0 ? -1 : 1;
                while (s < sEnd)
                {
                    var f = Profile.FrameAt(Profile.Wrap(s));
                    float lat = side * (f.HalfWidth + 7f + (float)rng.NextDouble() * 6f);
                    Vector3 pos = f.Position + f.Right * lat;
                    pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.30f;
                    var prefab = prefabs[rng.Next(prefabs.Count)];
                    var house = Instantiate(prefab, group.transform, false);
                    house.name = "House";
                    FixFoliageMaterials(house); // garden trees embedded in house prefabs
                    var rends = house.GetComponentsInChildren<Renderer>(true);
                    if (rends.Length == 0) { Destroy(house); s += 40f; continue; }
                    var bounds = rends[0].bounds;
                    for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
                    if (bounds.size.y < 0.1f) { Destroy(house); s += 40f; continue; }
                    foreach (var r in rends) r.shadowCastingMode = ShadowCastingMode.Off; // scenery shadow pass is the big iGPU cost
                    var bc = house.AddComponent<BoxCollider>();
                    bc.size = bounds.size;
                    bc.center = bounds.center;
                    house.layer = 8; // excluded from grounding raycasts (no roof-stacking)
                    // Preserve authored proportions: native height clamped to a
                    // realistic house range (3.6-7.2 m) with +-8% variation.
                    float targetH = Mathf.Clamp(bounds.size.y * (0.92f + (float)rng.NextDouble() * 0.16f), 3.6f, 7.2f);
                    float sf = Mathf.Clamp(targetH / bounds.size.y, 0.5f, 2.5f);
                    house.transform.position = pos;
                    float headingDeg = f.HeadingRad * Mathf.Rad2Deg;
                    house.transform.rotation = Quaternion.Euler(0f, headingDeg + (side > 0 ? -90f : 90f), 0f);
                    house.transform.localScale = Vector3.one * sf;
                    _houseRoots.Add(house.transform);
                    placed++;
                    side = -side;
                    s += 16f + (float)rng.NextDouble() * 13f;
                }
            }
            Debug.Log($"TrackBuilder: placed {placed} village houses on {def.id}");
        }

        // Banana plants (Banana Plant 01 pack, LOD0): groves beside the road in
        // the fields + scattered singles. Pass-through like all trees: trigger-only
        // TreeFall (topples, sheds 15 mph), never a solid trunk.
        void BuildBananaPlants(TrackDef def)
        {
            var variant = BananaFactory.GetVariant();
            if (variant == null) return;
            var group = new GameObject("BananaPlants");
            group.transform.SetParent(Root.transform, false);
            var rng = new System.Random(def.propSeed + 555);
            float R01() => (float)rng.NextDouble();
            float L = Profile.Length;
            int placed = 0;
            void PlaceBanana(float s, float lat)
            {
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, sw) - 0.05f;
                // Rule: no objects where high ground rises beside the road.
                if (OnBenchWallSide(f, lat, sw)) return;
                float targetH = 3f + R01() * 1.4f;
                float sf = targetH / Mathf.Max(variant.Height, 0.1f);
                var root = new GameObject("BananaPlant");
                root.transform.SetParent(group.transform, false);
                root.transform.position = pos;
                root.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                root.transform.localScale = Vector3.one * sf;
                foreach (var part in variant.Parts)
                {
                    var ch = new GameObject("BananaPart");
                    ch.transform.SetParent(root.transform, false);
                    ch.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var r = ch.AddComponent<MeshRenderer>();
                    r.sharedMaterials = part.Materials;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
                var tcol = new GameObject("TrunkTrigger");
                tcol.transform.SetParent(root.transform, false);
                var trig = tcol.AddComponent<CapsuleCollider>();
                trig.isTrigger = true;
                trig.radius = 0.45f / sf;
                trig.height = 2.2f / sf;
                trig.center = new Vector3(0f, 1.1f / sf, 0f);
                var fall = tcol.AddComponent<TreeFall>();
                fall.treeHeight = targetH;
                placed++;
            }
            // Groves beside the road (banana stands in the fields / behind homes).
            for (float s = 30f; s < L - 20f; s += 55f + R01() * 35f)
            {
                if (R01() < 0.4f) continue;
                var f0 = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                float baseLatAbs = f0.HalfWidth + 8.5f + R01() * 7f;
                int n = 3 + (int)(R01() * 4f);
                for (int k = 0; k < n; k++)
                    PlaceBanana(s + (R01() - 0.5f) * 10f, side * (baseLatAbs + (R01() - 0.5f) * 3.5f));
            }
            // Scattered singles deeper in the fields.
            for (float s = 15f; s < L - 10f; s += 26f)
            {
                if (R01() < 0.74f) continue;
                var f = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                PlaceBanana(s, side * (f.HalfWidth + 18f + R01() * 38f));
            }
            Debug.Log($"TrackBuilder: planted {placed} banana plants on {def.id}");
        }

        // Town buildings from fbx_files (flat-tinted blocks): a few larger
        // buildings set back in each settlement cluster as skyline/backdrop.
        void BuildTownBuildings(TrackDef def)
        {
            var variants = BuildingFactory.GetVariants();
            if (variants == null || variants.Length == 0) return;
            var group = new GameObject("TownBuildings");
            group.transform.SetParent(Root.transform, false);
            var rng = new System.Random(def.propSeed + 777);
            float R01() => (float)rng.NextDouble();
            float L = Profile.Length;
            var spots = new[] { 0.03f, 0.10f, 0.18f, 0.27f, 0.47f, 0.52f, 0.55f, 0.83f, 0.88f, 0.93f };
            // Euclidean clearance vs nearest centreline point (any arm), so a
            // large block on a bend can never intrude into the racing surface.
            var tbSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < L; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                tbSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            Vector3 ClearBuilding(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    int bi = 0; float best = float.MaxValue;
                    for (int i = 0; i < tbSamples.Count; i++)
                    {
                        var d = tbSamples[i].pos - pos; d.y = 0f;
                        float sq = d.sqrMagnitude;
                        if (sq < best) { best = sq; bi = i; }
                    }
                    var smp = tbSamples[bi];
                    nearFrame = smp.frame; nearS = smp.s;
                    float dist = Mathf.Sqrt(best);
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            int placed = 0;
            for (int i = 0; i < spots.Length; i++)
            {
                // Rocky mountains: a single town building, not ten.
                if (def.theme == "peaks" && i != 0) continue;
                float s = spots[i] * L;
                var f = Profile.FrameAt(Profile.Wrap(s));
                float side = i % 2 == 0 ? -1f : 1f;
                var v = variants[rng.Next(variants.Length)];
                float targetH = 8.5f + R01() * 5f;
                float sf = targetH / Mathf.Max(v.Height, 0.1f);
                sf = Mathf.Min(sf, 20f / Mathf.Max(v.Size.x, 0.1f), 24f / Mathf.Max(v.Size.z, 0.1f));
                float boundR = 0.5f * Mathf.Sqrt(v.Size.x * v.Size.x + v.Size.z * v.Size.z) * sf;
                float latAbs = Mathf.Max(f.HalfWidth + 13f + R01() * 5f, f.HalfWidth + boundR + 3.0f);
                float lat = side * latAbs;
                Vector3 pos = f.Position + f.Right * lat;
                pos = ClearBuilding(pos, boundR + 3.0f, out var bf2, out float bs2);
                pos.y = TerrainHeightAt(bf2, Vector3.Dot(bf2.Right, pos - bf2.Position), bs2) - 0.3f;
                // Rule: no objects where high ground rises beside the road.
                if (OnBenchWallSide(bf2, Vector3.Dot(bf2.Right, pos - bf2.Position), bs2)) continue;
                if (Physics.Raycast(pos + Vector3.up * 30f, Vector3.down, out var thit, 80f, ~(1 << 8), QueryTriggerInteraction.Ignore)
                    && thit.collider.GetComponentInParent<RockPush>() == null)
                    pos.y = thit.point.y - 0.3f;
                var go = new GameObject("TownBuilding");
                go.transform.SetParent(group.transform, false);
                go.transform.position = pos;
                go.transform.rotation = Quaternion.Euler(0f, f.HeadingRad * Mathf.Rad2Deg + (side > 0 ? -90f : 90f) + (R01() - 0.5f) * 20f, 0f);
                go.transform.localScale = Vector3.one * sf;
                foreach (var part in v.Parts)
                {
                    var ch = new GameObject("BuildingPart");
                    ch.transform.SetParent(go.transform, false);
                    ch.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var r = ch.AddComponent<MeshRenderer>();
                    r.sharedMaterials = part.Materials;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
                var bc = go.AddComponent<BoxCollider>();
                bc.size = v.Size;
                bc.center = new Vector3(0f, v.Size.y * 0.5f, 0f);
                go.layer = 8; // excluded from grounding raycasts (no roof-stacking)
                _houseRoots.Add(go.transform);
                placed++;
            }
            Debug.Log($"TrackBuilder: placed {placed} town buildings (fbx_files) on {def.id}");
        }

        // Gas stations at real OSM locations around the Cabarroguis loop
        // (amenity=fuel; game coords via the generator transform
        // x=(lon-121.520)*106700, z=-(lat-16.487)*110574 at 1:1 scale).
        // Pushed Euclidean-clear of the playable road by bounding radius.
        void BuildGasStations(TrackDef def)
        {
            var variant = GasStationFactory.GetVariant();
            if (variant == null) return;
            var group = new GameObject("GasStations");
            group.transform.SetParent(Root.transform, false);
            var rng = new System.Random(def.propSeed + 999);
            float R01() => (float)rng.NextDouble();
            var stations = new[]
            {
                ("Golden Gas Station", 2796.4f, -3078.6f),
                ("Royal Gas Station", 262.2f, -4179.8f),
                ("Jehovah Jireh Gas Station", 294.2f, -3598.4f),
                ("Petron", 389.2f, -3487.6f),
                ("JC Gas", 1370.8f, -3213.2f),
                ("Total", 302.0f, -2960.6f),
                ("Fuel station", 256.2f, -2141.2f),
                ("Fuel station", 777.8f, -3331.4f),
            };
            var samples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < Profile.Length; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                samples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            ((Vector3 pos, float hw, TrackFrame frame, float s) smp, float dist) Nearest(Vector3 pos, int stride = 1)
            {
                int bi = 0; float best = float.MaxValue;
                for (int i = 0; i < samples.Count; i += stride)
                {
                    var d = samples[i].pos - pos; d.y = 0f;
                    float sq = d.sqrMagnitude;
                    if (sq < best) { best = sq; bi = i; }
                }
                return (samples[bi], Mathf.Sqrt(best));
            }
            // Scenery-road segments (most OSM fuel stations front the neighbouring
            // highway, which is a scenery road in-game, not the race loop).
            var scenerySegs = new List<(Vector3 a, Vector3 b, float halfW)>();
            var gasSceneryAsset = Resources.Load<TextAsset>("Data/scenery_roads");
            if (gasSceneryAsset != null)
            {
                var sdata = JsonUtility.FromJson<SceneryRoadData>(gasSceneryAsset.text);
                if (sdata != null && sdata.roads != null)
                {
                    foreach (var road in sdata.roads)
                    {
                        if (road.coords == null || road.coords.Length < 4) continue;
                        float halfWs2 = Mathf.Max(road.width, 2f) * 0.5f;
                        for (int i = 0; i + 2 < road.coords.Length; i += 2)
                        {
                            Vector3 pa = new Vector3(road.coords[i], 0f, road.coords[i + 1]);
                            Vector3 pb = new Vector3(road.coords[i + 2], 0f, road.coords[i + 3]);
                            scenerySegs.Add((pa, pb, halfWs2));
                        }
                    }
                }
            }
            float GroundYScenery(Vector3 wp)
            {
                var (smp, _) = Nearest(wp, 5);
                float latOff = Vector3.Dot(smp.frame.Right, wp - smp.frame.Position);
                if (Mathf.Abs(latOff) > 40f) return BaseGroundY(wp); // far-field: see GroundYAt
                return TerrainHeightAt(smp.frame, latOff, smp.s);
            }
            int placed = 0;
            foreach (var (stationName, gx, gz) in stations)
            {
                float targetH = 6.2f * (0.92f + R01() * 0.16f);
                float sf = targetH / Mathf.Max(variant.Height, 0.1f);
                sf = Mathf.Min(sf, 30f / Mathf.Max(variant.Size.x, 0.1f), 30f / Mathf.Max(variant.Size.z, 0.1f));
                float boundR = 0.5f * Mathf.Sqrt(variant.Size.x * variant.Size.x + variant.Size.z * variant.Size.z) * sf;
                Vector3 pos = new Vector3(gx, 0f, gz);
                // Nearest road overall (playable samples + scenery segments,
                // segment-aware): snap the station centre to desired frontage
                // distance (road half-width + bounding radius + 1 m forecourt).
                Vector3 roadPt = pos; float roadHalfW = 3.6f; Vector3 roadDir = Vector3.forward; float roadDist = float.MaxValue;
                {
                    var (smp0, d0) = Nearest(pos, 2);
                    roadDist = d0; roadPt = smp0.pos; roadHalfW = smp0.hw; roadDir = smp0.frame.ForwardXZ;
                }
                foreach (var seg in scenerySegs)
                {
                    Vector3 ab = seg.b - seg.a; ab.y = 0f;
                    float len2 = ab.sqrMagnitude;
                    float t = len2 > 1e-6f ? Mathf.Clamp01(Vector3.Dot(pos - seg.a, ab) / len2) : 0f;
                    Vector3 cp = seg.a + ab * t;
                    float d = Vector3.Distance(new Vector3(pos.x, 0f, pos.z), cp);
                    if (d < roadDist) { roadDist = d; roadPt = cp; roadHalfW = seg.halfW; roadDir = len2 > 1e-6f ? ab.normalized : Vector3.forward; }
                }
                float nearDist = roadDist;
                float desired = roadHalfW + boundR + 2.5f;
                Vector3 toStation = pos - roadPt; toStation.y = 0f;
                pos = toStation.sqrMagnitude > 0.01f
                    ? roadPt + toStation.normalized * desired
                    : roadPt + new Vector3(-roadDir.z, 0f, roadDir.x) * desired;
                // Final playable-road clearance check (never intrude the race surface).
                for (int iter = 0; iter < 4; iter++)
                {
                    var (smp, dist) = Nearest(pos);
                    float need = smp.hw + boundR + 2.5f;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                pos.y = GroundYScenery(pos) - 0.15f;
                // Rule: no objects where high ground rises beside the road.
                {
                    var (gsmp, _) = Nearest(pos, 2);
                    float glat = Vector3.Dot(gsmp.frame.Right, pos - gsmp.frame.Position);
                    if (OnBenchWallSide(gsmp.frame, glat, gsmp.s)) continue;
                }
                if (Physics.Raycast(pos + Vector3.up * 30f, Vector3.down, out var legit, 80f, ~(1 << 8), QueryTriggerInteraction.Ignore)
                    && legit.collider.GetComponentInParent<RockPush>() == null)
                    pos.y = legit.point.y - 0.15f;
                float yaw = Mathf.Atan2(roadPt.x - pos.x, roadPt.z - pos.z) * Mathf.Rad2Deg + (R01() - 0.5f) * 16f;
                var go = new GameObject($"GasStation_{stationName}");
                go.transform.SetParent(group.transform, false);
                go.transform.position = pos;
                go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                go.transform.localScale = Vector3.one * sf;
                foreach (var part in variant.Parts)
                {
                    var ch = new GameObject("GasStationPart");
                    ch.transform.SetParent(go.transform, false);
                    ch.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var r = ch.AddComponent<MeshRenderer>();
                    r.sharedMaterials = part.Materials;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
                var bc = go.AddComponent<BoxCollider>();
                bc.size = variant.Size;
                bc.center = new Vector3(0f, variant.Size.y * 0.5f, 0f);
                go.layer = 8; // excluded from grounding raycasts (no roof-stacking)
                _houseRoots.Add(go.transform); // distance-culled like houses
                placed++;
                Debug.Log($"GasStation {stationName}: OSM game ({gx:F0},{gz:F0}) placed ({pos.x:F0},{pos.z:F0}) roadDist {nearDist:F0} m scale {sf:F2}");
            }
            Debug.Log($"TrackBuilder: placed {placed} gas stations (OSM locations) on {def.id}");
        }

        // Merged static roadside ground cover (grass tufts + bushes) along the
        // playable road and the scenery side streets: ONE mesh, one draw call,
        // vertex-coloured — fills the empty verges without per-prop GameObjects
        // (interactive trees/houses stay individual + distance-culled).
        void BuildRoadsideVegetation(TrackDef def)
        {
            Physics.SyncTransforms(); // GroundCoverY raycasts the terrain collider
            var rng = new System.Random(def.propSeed + 2024);
            float R01() => (float)rng.NextDouble();
            var verts = new List<Vector3>();
            var cols = new List<Color>();
            var tris = new List<int>();
            void Tri(Vector3 a, Vector3 b, Vector3 c, Color col)
            {
                int i0 = verts.Count;
                verts.Add(a); verts.Add(b); verts.Add(c);
                cols.Add(col); cols.Add(col); cols.Add(col);
                tris.Add(i0); tris.Add(i0 + 1); tris.Add(i0 + 2);
            }
            var tuftBase = new Color(0.16f, 0.32f, 0.11f);
            var tuftTip = new Color(0.42f, 0.62f, 0.24f);
            var bushCol = new Color(0.20f, 0.40f, 0.16f);
            void Tuft(Vector3 pos, float scale, float yawDeg)
            {
                float hgt = 0.5f * scale;
                var cc = Color.Lerp(tuftBase, tuftTip, R01() * 0.5f);
                for (int k = 0; k < 3; k++)
                {
                    float a = (yawDeg + k * 60f) * Mathf.Deg2Rad;
                    var right = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    var fwd = new Vector3(-right.z, 0f, right.x);
                    float wdt = 0.28f * scale;
                    Vector3 bl = pos - right * wdt, br = pos + right * wdt;
                    Vector3 tip = pos + fwd * (0.10f * scale) + Vector3.up * hgt;
                    Tri(bl, br, tip, cc);
                    Tri(br, bl, tip, cc);
                }
            }
            void Bush(Vector3 pos, float scale, float yawDeg)
            {
                var cc = Color.Lerp(bushCol, new Color(0.32f, 0.52f, 0.20f), R01());
                float r = 0.8f * scale;
                var top = pos + Vector3.up * (0.75f * scale);
                var bot = pos - Vector3.up * (0.15f * scale);
                var eq = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    float a = (yawDeg + k * 90f) * Mathf.Deg2Rad;
                    eq[k] = pos + new Vector3(Mathf.Cos(a) * r, 0.18f * scale, Mathf.Sin(a) * r);
                }
                for (int k = 0; k < 4; k++)
                {
                    int n = (k + 1) % 4;
                    Tri(eq[k], eq[n], top, cc);
                    Tri(eq[n], eq[k], bot, cc);
                }
            }
            float L = Profile.Length;
            for (float s = 2f; s < L; s += 2.4f)
            {
                if (R01() < 0.35f) continue;
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                float side = R01() < 0.5f ? -1f : 1f;
                // Roadside offsets follow the road frame: base on the kerb
                // outer edge (1.18 * HalfWidth) like the grass-pack paths.
                float lat = side * (f.HalfWidth * 1.18f + 2.8f + R01() * 1.8f);
                if (TooSteepForGroundCover(f, lat, sw)) continue;
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = GroundCoverY(f, lat, sw) - 0.03f;
                Tuft(pos, 0.8f + R01() * 0.7f, R01() * 360f);
            }
            for (float s = 6f; s < L; s += 9f)
            {
                if (R01() < 0.3f) continue;
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                float side = R01() < 0.5f ? -1f : 1f;
                float lat = side * (f.HalfWidth * 1.18f + 4.4f + R01() * 3.5f);
                if (TooSteepForGroundCover(f, lat, sw)) continue;
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = GroundCoverY(f, lat, sw) - 0.05f;
                Bush(pos, 0.8f + R01() * 0.9f, R01() * 360f);
            }
            int sceneryTufts = 0, sceneryBushes = 0;
            var sceneryAsset = Resources.Load<TextAsset>("Data/scenery_roads");
            if (sceneryAsset != null)
            {
                var data = JsonUtility.FromJson<SceneryRoadData>(sceneryAsset.text);
                if (data != null && data.roads != null)
                {
                    float GroundYScenery(Vector3 wp)
                    {
                        int bestI = 0; float bestD2 = float.MaxValue;
                        for (int k = 0; k < Profile.Count; k += 5)
                        {
                            float dx = Profile.Points[k].x - wp.x, dz = Profile.Points[k].z - wp.z;
                            float d2 = dx * dx + dz * dz;
                            if (d2 < bestD2) { bestD2 = d2; bestI = k; }
                        }
                        float cs = bestI * Profile.Ds;
                        var f = Profile.FrameAt(cs);
                        float latOff = Vector3.Dot(f.Right, wp - f.Position);
                        if (Mathf.Abs(latOff) > 40f) return BaseGroundY(wp); // far-field: see GroundYAt
                        return TerrainHeightAt(f, latOff, cs);
                    }
                    foreach (var road in data.roads)
                    {
                        if (road.coords == null || road.coords.Length < 4) continue;
                        float halfWs = Mathf.Max(road.width, 2f) * 0.5f;
                        var pts = new List<Vector3>();
                        for (int i = 0; i + 1 < road.coords.Length; i += 2)
                            pts.Add(new Vector3(road.coords[i], 0f, road.coords[i + 1]));
                        for (int i = 1; i < pts.Count; i++)
                        {
                            Vector3 a = pts[i - 1], b = pts[i];
                            float segLen = Vector3.Distance(a, b);
                            if (segLen < 0.01f) continue;
                            Vector3 dir = (b - a) / segLen;
                            var perp = new Vector3(-dir.z, 0f, dir.x);
                            int steps = Mathf.Max(1, Mathf.FloorToInt(segLen / 4f));
                            for (int k2 = 0; k2 < steps; k2++)
                            {
                                if (R01() < 0.4f) continue;
                                float t = (k2 + R01()) / steps;
                                Vector3 p = Vector3.Lerp(a, b, t);
                                float sideS = R01() < 0.5f ? -1f : 1f;
                                Vector3 tp = p + perp * (sideS * (halfWs + 0.9f + R01() * 1.4f));
                                tp.y = GroundYScenery(tp) - 0.03f;
                                Tuft(tp, 0.8f + R01() * 0.7f, R01() * 360f);
                                sceneryTufts++;
                                if (R01() < 0.12f)
                                {
                                    Vector3 bp = p + perp * (sideS * (halfWs + 2.2f + R01() * 2.5f));
                                    bp.y = GroundYScenery(bp) - 0.05f;
                                    Bush(bp, 0.8f + R01() * 0.9f, R01() * 360f);
                                    sceneryBushes++;
                                }
                            }
                        }
                    }
                }
            }
            // Grass Pack tufts (8 blade variants) as chunked merged meshes:
            // 60 m chunks keep tris local for frustum culling + PropCuller
            // distance culling. Tufts start beyond the kerb outer edge
            // (1.18*HalfWidth) — never on asphalt or kerb.
            {
                var grassVariants = GrassPackFactory.GetVariants();
                if (grassVariants != null && grassVariants.Length > 0)
                {
                    var gmat = grassVariants[0].Parts[0].Materials[0];
                    const float chunkLen = 60f;
                    int nChunks = Mathf.Max(1, Mathf.CeilToInt(L / chunkLen));
                    var chunkData = new Dictionary<int, List<(PineVariant v, Vector3 pos, float yaw, float sc)>>();
                    void AddGrass(float s, float side, float latAbs, float sc)
                    {
                        float sw = Profile.Wrap(s);
                        var f = Profile.FrameAt(sw);
                        if (TooSteepForGroundCover(f, side * latAbs, sw)) return;
                        Vector3 pos = f.Position + f.Right * (side * latAbs);
                        pos.y = GroundCoverY(f, side * latAbs, sw) - 0.03f;
                        int ci = Mathf.Clamp(Mathf.FloorToInt(sw / chunkLen), 0, nChunks - 1);
                        if (!chunkData.TryGetValue(ci, out var l)) { l = new List<(PineVariant, Vector3, float, float)>(); chunkData[ci] = l; }
                        l.Add((grassVariants[rng.Next(grassVariants.Length)], pos, R01() * 360f, sc));
                    }
                    // Dense verge band just beyond the kerb.
                    for (float s = 1f; s < L; s += 1.1f + R01() * 0.7f)
                    {
                        if (R01() < 0.18f) continue;
                        var f0 = Profile.FrameAt(Profile.Wrap(s));
                        float side = R01() < 0.5f ? -1f : 1f;
                        float latAbs = f0.HalfWidth * 1.18f + 0.25f + Mathf.Pow(R01(), 1.6f) * 4.2f;
                        AddGrass(s, side, latAbs, 1.05f + R01() * 0.55f);
                    }
                    // Field scatter.
                    for (float s = 6f; s < L; s += 7f + R01() * 6f)
                    {
                        if (R01() < 0.4f) continue;
                        var f0 = Profile.FrameAt(Profile.Wrap(s));
                        float side = R01() < 0.5f ? -1f : 1f;
                        float latAbs = f0.HalfWidth * 1.18f + 6f + Mathf.Pow(R01(), 1.3f) * 26f;
                        AddGrass(s, side, latAbs, 1.25f + R01() * 0.55f);
                    }
                    int grassPlaced = 0, grassTris = 0;
                    var ggroup = new GameObject("GrassPackTufts");
                    ggroup.transform.SetParent(Root.transform, false);
                    foreach (var kv in chunkData)
                    {
                        int ci = kv.Key;
                        var centre = Profile.FrameAt(Profile.Wrap(ci * chunkLen + chunkLen * 0.5f)).Position;
                        var gv = new List<Vector3>(); var guv = new List<Vector2>(); var gt = new List<int>(); var gcol = new List<Color>();
                        foreach (var (v, pos, yaw, sc) in kv.Value)
                        {
                            var part = v.Parts[0];
                            var src = part.Mesh;
                            if (src == null || src.vertexCount == 0) continue;
                            var mtx = Matrix4x4.TRS(pos - centre, Quaternion.Euler(0f, yaw, 0f), Vector3.one * sc);
                            int b = gv.Count;
                            var sv = src.vertices;
                            var suv = src.uv;
                            // Phase 8 per-instance tint (brightness + green<->yellow
                            // hue) in RGB; alpha = blade-height fraction for the
                            // Lite shader's wind sway weight.
                            float tb = 0.82f + R01() * 0.38f;
                            float th = R01();
                            float srcH = Mathf.Max(v.Size.y, 0.05f);
                            var tint = new Color(tb * (0.92f + 0.16f * th), tb, tb * (1.05f - 0.18f * th), 1f);
                            for (int vi = 0; vi < sv.Length; vi++)
                            {
                                gv.Add(mtx.MultiplyPoint3x4(sv[vi]));
                                guv.Add(suv != null && suv.Length == sv.Length ? suv[vi] : Vector2.zero);
                                var tc = tint;
                                tc.a = Mathf.Clamp01(sv[vi].y / srcH);
                                gcol.Add(tc);
                            }
                            var idx = src.GetIndices(0);
                            if (idx == null || idx.Length == 0) idx = src.triangles;
                            if (idx == null) continue;
                            for (int ii = 0; ii < idx.Length; ii++) gt.Add(b + idx[ii]);
                            grassTris += idx.Length / 3;
                            grassPlaced++;
                        }
                        if (gv.Count == 0 || gt.Count == 0) continue;
                        var gm = new Mesh { name = $"GrassChunk{ci}" };
                        if (gv.Count > 65000) gm.indexFormat = IndexFormat.UInt32;
                        gm.vertices = gv.ToArray();
                        gm.uv = guv.ToArray();
                        gm.colors = gcol.ToArray();
                        gm.triangles = gt.ToArray();
                        gm.RecalculateNormals();
                        var ggo = new GameObject($"GrassChunk{ci}");
                        ggo.transform.SetParent(ggroup.transform, false);
                        ggo.transform.position = centre;
                        ggo.AddComponent<MeshFilter>().sharedMesh = gm;
                        var gr = ggo.AddComponent<MeshRenderer>();
                        gr.sharedMaterial = gmat;
                        gr.shadowCastingMode = ShadowCastingMode.Off;
                        _houseRoots.Add(ggo.transform); // PropCuller distance-managed
                    }
                    Debug.Log($"TrackBuilder: grass pack tufts on {def.id}: {grassPlaced} instances ({grassTris} tris in {chunkData.Count} chunks)");
                }
            }
            if (verts.Count == 0) return;
            var mesh = new Mesh { name = "RoadsideVegetation" };
            // 83k+ vertices on long tracks: must opt into 32-bit indices or
            // every index past 65535 wraps onto the wrong vertex.
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = verts.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.uv = new Vector2[verts.Count]; // Lite shader samples TEXCOORD0; supply zeros
            mesh.colors = cols.ToArray();
            mesh.RecalculateNormals();
            Debug.Log($"RoadsideVegetation mesh: verts={verts.Count} cols={cols.Count} meshCols={(mesh.colors != null ? mesh.colors.Length : -1)} firstCol={(mesh.colors != null && mesh.colors.Length > 0 ? mesh.colors[0].ToString() : "null")}");
            var go = new GameObject("RoadsideVegetation");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var rend = go.AddComponent<MeshRenderer>();
            rend.sharedMaterial = MatUtil.CreateLite(Color.white);
            rend.shadowCastingMode = ShadowCastingMode.Off;
            Debug.Log($"RoadsideVegetation shader: {rend.sharedMaterial.shader.name}");
            Debug.Log($"TrackBuilder: roadside vegetation on {def.id}: {verts.Count / 3} tris ({sceneryTufts} scenery tufts, {sceneryBushes} scenery bushes)");
        }

        // Philippine trees from the forest nature pack, matched by canopy form:
        // lush dense round = Mango / Duhat / Narra / Yakal / Dao; regular open
        // spreading = Sampalok (tamarind) / Kamanchile / Kamagong / Kalumpit /
        // Mahogany; bare deciduous = Molave / Banaba; spruce conifer = Almaciga;
        // small compact = Star Apple / Benegad. Roadside fruit trees near
        // settlements/farms, rain/mahogany shade trees along the road, native
        // forest scatter + groves deep in the fields. Trigger-only pass-through.
        void BuildPhilippineTrees(TrackDef def)
        {
            // Malico uses the attached Low-poly Nature Pack for ALL trees (the
            // mountain fill layer builds them in BuildMalicoNatureFill).
            if (def.id == "malico") return;
            var lush = TreePackFactory.Get("Tree_average_lush");
            var regular = TreePackFactory.Get("Tree_average_regular");
            var bare = TreePackFactory.Get("Tree_average_bare");
            var small = TreePackFactory.Get("Tree_small_regular");
            var spruce1 = TreePackFactory.Get("Tree_Spruce_small_01");
            var spruce2 = TreePackFactory.Get("Tree_Spruce_small_02");
            var bush = TreePackFactory.Get("Bush_average");
            var flowerRed = TreePackFactory.Get("Flower_bush_red");
            var flowerWhite = TreePackFactory.Get("Flower_bush_white");
            var mangoVariants = new List<PineVariant>();
            foreach (var mv in new[] { TreePackFactory.GetMango(1), TreePackFactory.GetMango(2), TreePackFactory.GetMango(3) })
                if (mv != null) mangoVariants.Add(mv);
            var acacia = TreePackFactory.GetAcacia();
            var palm = TreePackFactory.GetPalm();
            if (lush == null && regular == null)
            {
                Debug.LogWarning("TrackBuilder: tree pack missing, skipping Philippine trees");
                return;
            }
            var group = new GameObject("PhilippineTrees");
            group.transform.SetParent(Root.transform, false);
            var rng = new System.Random(def.propSeed + 424242);
            float R01() => (float)rng.NextDouble();
            PineVariant PickMango() => mangoVariants.Count > 0 ? mangoVariants[rng.Next(mangoVariants.Count)] : lush;
            float L = Profile.Length;
            var samples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < L; qs += 2f)
            {
                var qf = Profile.FrameAt(qs);
                samples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            Vector3 PushClearOfRoad(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    int bi = 0; float best = float.MaxValue;
                    for (int i = 0; i < samples.Count; i++)
                    {
                        var d = samples[i].pos - pos; d.y = 0f;
                        float sq = d.sqrMagnitude;
                        if (sq < best) { best = sq; bi = i; }
                    }
                    var smp = samples[bi];
                    nearFrame = smp.frame; nearS = smp.s;
                    float dist = Mathf.Sqrt(best);
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            int placedFruit = 0, placedShade = 0, placedForest = 0, placedBush = 0;
            void PlacePackTree(PineVariant v, Vector3 pos, float targetH, bool trigger)
            {
                if (v == null) return;
                float sf = targetH / Mathf.Max(v.Height, 0.1f);
                var root = new GameObject("PackTree");
                root.transform.SetParent(group.transform, false);
                root.transform.position = pos;
                root.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                root.transform.localScale = Vector3.one * sf;
                foreach (var part in v.Parts)
                {
                    var ch = new GameObject("PackTreePart");
                    ch.transform.SetParent(root.transform, false);
                    ch.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var r = ch.AddComponent<MeshRenderer>();
                    r.sharedMaterials = part.Materials;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
                if (trigger)
                {
                    var tcol = new GameObject("TrunkTrigger");
                    tcol.transform.SetParent(root.transform, false);
                    var trig = tcol.AddComponent<CapsuleCollider>();
                    trig.isTrigger = true;
                    trig.radius = 0.45f / sf;
                    trig.height = 3.2f / sf;
                    trig.center = new Vector3(0f, 1.6f / sf, 0f);
                    var fall = tcol.AddComponent<TreeFall>();
                    fall.treeHeight = targetH;
                }
                else _houseRoots.Add(root.transform); // culler-managed (visual bushes)
            }
            void RoadsideTree(float s, float side, float latAbs, PineVariant v, float hMin, float hMax, float clearBeyond, bool trigger = true)
            {
                var f = Profile.FrameAt(Profile.Wrap(s));
                Vector3 pos = f.Position + f.Right * (side * latAbs);
                pos = PushClearOfRoad(pos, clearBeyond, out var nf, out float ns);
                pos.y = TerrainHeightAt(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns) - 0.15f;
                // Rule: no objects where high ground rises beside the road
                // (bare cut wall of the mountain).
                if (OnBenchWallSide(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns)) return;
                PlacePackTree(v, pos, hMin + R01() * (hMax - hMin), trigger);
            }

            // Fruit trees (Mango / Sampalok / Duhat / Star Apple / Kamanchile)
            // near settlements and farm edges along the road.
            for (float s = 8f; s < L - 8f; s += 12f + R01() * 7f)
            {
                if (R01() < 0.30f) continue;
                var f0 = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                float roll = R01();
                PineVariant v; float hMin, hMax;
                if (roll < 0.34f) { v = PickMango(); hMin = 6.5f; hMax = 9.5f; } // Mango (real pack variants)
                else if (roll < 0.52f) { v = regular; hMin = 9f; hMax = 13f; } // Sampalok (tamarind)
                else if (roll < 0.70f) { v = lush; hMin = 8f; hMax = 12f; }    // Duhat
                else if (roll < 0.86f) { v = small; hMin = 6f; hMax = 9f; }    // Star Apple
                else { v = regular; hMin = 7f; hMax = 10f; }                   // Kamanchile
                RoadsideTree(s, side, f0.HalfWidth + 7.5f + R01() * 7f, v, hMin, hMax, 4.6f);
                placedFruit++;
            }
            // Shade trees (Rain Tree / Mahogany) along the road.
            for (float s = 25f; s < L - 20f; s += 36f + R01() * 24f)
            {
                if (R01() < 0.35f) continue;
                var f0 = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                bool rain = R01() < 0.55f;
                var shadeV = rain ? (acacia ?? lush) : regular;
                float shadeH0 = rain ? (acacia != null ? 7.5f : 13f) : 12f;
                float shadeH1 = rain ? (acacia != null ? 10f : 17f) : 16f;
                RoadsideTree(s, side, f0.HalfWidth + 8.5f + R01() * 7f, shadeV, shadeH0, shadeH1, 4.6f);
                placedShade++;
            }
            // Flowering bushes at the verge (visual only).
            for (float s = 14f; s < L - 10f; s += 19f)
            {
                if (R01() < 0.45f) continue;
                var f0 = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                RoadsideTree(s, side, f0.HalfWidth + 4.8f + R01() * 2.2f,
                    R01() < 0.5f ? flowerRed : flowerWhite, 0.8f, 1.3f, 3.2f, false);
                placedBush++;
            }
            // Coconut palms along the road (villages + rural stretches).
            int placedPalm = 0;
            if (palm != null)
            {
                for (float s = 12f; s < L - 10f; s += 19f + R01() * 13f)
                {
                    if (R01() < 0.35f) continue;
                    var f0 = Profile.FrameAt(Profile.Wrap(s));
                    float side = R01() < 0.5f ? -1f : 1f;
                    RoadsideTree(s, side, f0.HalfWidth + 7f + R01() * 5.5f, palm, 9f, 14f, 4.5f);
                    placedPalm++;
                }
            }
            // Native forest scatter deep in the fields.
            for (float s = 10f; s < L - 10f; s += 13f + R01() * 8f)
            {
                if (R01() < 0.48f) continue;
                var f0 = Profile.FrameAt(Profile.Wrap(s));
                float side = R01() < 0.5f ? -1f : 1f;
                float roll = R01();
                PineVariant v; float hMin, hMax;
                if (roll < 0.16f) { v = lush; hMin = 12f; hMax = 16f; }                        // Narra
                else if (roll < 0.26f) { v = bare; hMin = 11f; hMax = 15f; }                    // Molave (deciduous)
                else if (roll < 0.40f) { v = R01() < 0.5f ? spruce1 : spruce2; hMin = 13f; hMax = 18f; } // Almaciga (conifer)
                else if (roll < 0.53f) { v = lush; hMin = 15f; hMax = 19f; }                    // Yakal (emergent)
                else if (roll < 0.65f) { v = regular; hMin = 11f; hMax = 15f; }                 // Kamagong
                else if (roll < 0.75f) { v = bare; hMin = 10f; hMax = 14f; }                    // Banaba (deciduous)
                else if (roll < 0.84f) { v = lush; hMin = 13f; hMax = 17f; }                    // Dao
                else if (roll < 0.92f) { v = regular; hMin = 11f; hMax = 15f; }                 // Kalumpit
                else { v = small; hMin = 7f; hMax = 10f; }                                     // Benegad
                RoadsideTree(s, side, f0.HalfWidth + 18f + R01() * 45f, v, hMin, hMax, 4.6f);
                placedForest++;
            }
            // Forest groves (Capitol Forest-style patches).
            for (int g = 0; g < 9; g++)
            {
                float cs = R01() * L;
                float side = R01() < 0.5f ? -1f : 1f;
                int n = 14 + (int)(R01() * 10f);
                for (int k = 0; k < n; k++)
                {
                    float ss = cs + (R01() - 0.5f) * 50f;
                    var f0 = Profile.FrameAt(Profile.Wrap(ss));
                    float latAbs = f0.HalfWidth + 20f + R01() * 40f;
                    var v = R01() < 0.35f ? lush : (R01() < 0.5f ? regular : spruce1);
                    float h = v == spruce1 ? 13f + R01() * 5f : 11f + R01() * 6f;
                    RoadsideTree(ss, side, latAbs, v, h, h, 4.6f);
                    placedForest++;
                }
            }
            Debug.Log($"TrackBuilder: Philippine trees on {def.id}: {placedFruit} fruit (mango/tamarind/duhat/star apple/kamanchile), {placedShade} shade (rain tree/mahogany), {placedPalm} coconut palms, {placedForest} native forest (narra/molave/almaciga/yakal/kamagong/banaba/dao/kalumpit/benegad), {placedBush} flower bushes");
        }

        // Landmarks + guide props for the Quirino loop (procedural low-poly,
        // shared lite materials): church at Gundaway, school, water tower at
        // Santo Domingo, basketball court at Burgos, market stalls along the
        // village segment, the town circle (Dr. B. Cu Circle in the real
        // Cabarroguis map projects onto s~12228 on the 1:1 loop), a 7-Eleven-style
        // convenience store (market side, s~2148). (Road-edge railings on bend
        // outsides are built by BuildRailings from the road-tool railing models.)
        void BuildLandmarksAndGuides(TrackDef def)
        {
            var group = new GameObject("Landmarks");
            group.transform.SetParent(Root.transform, false);
            var matCache = new Dictionary<Color, Material>();
            Material M(Color c)
            {
                if (!matCache.TryGetValue(c, out var m)) { m = Mat(c); matCache[c] = m; }
                return m;
            }
            GameObject Box(Transform parent, string name, Vector3 localPos, Vector3 size, Color c, Quaternion? localRot = null, bool collide = false)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = name;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                if (localRot != null) go.transform.localRotation = localRot.Value;
                go.transform.localScale = size;
                go.GetComponent<MeshRenderer>().sharedMaterial = M(c);
                if (!collide) { var col = go.GetComponent<Collider>(); if (col != null) Destroy(col); }
                return go;
            }
            GameObject Cyl(Transform parent, string name, Vector3 localPos, Vector3 scale, Color c, bool collide = false)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                go.name = name;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localScale = scale;
                go.GetComponent<MeshRenderer>().sharedMaterial = M(c);
                if (!collide) { var col = go.GetComponent<Collider>(); if (col != null) Destroy(col); }
                return go;
            }
            // Euclidean road clearance for landmarks/fences: bend chords and
            // adjacent hairpin arms can pull a centreline-offset prop onto the
            // asphalt — these must never hinder the racing surface or finishing.
            var roadSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < Profile.Length; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                roadSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            Vector3 ClearOfRoad(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    int bi = 0; float best = float.MaxValue;
                    for (int i = 0; i < roadSamples.Count; i++)
                    {
                        var d = roadSamples[i].pos - pos; d.y = 0f;
                        float sq = d.sqrMagnitude;
                        if (sq < best) { best = sq; bi = i; }
                    }
                    var smp = roadSamples[bi];
                    nearFrame = smp.frame; nearS = smp.s;
                    float dist = Mathf.Sqrt(best);
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            // Arc position of the centreline sample nearest a real-world
            // (game-frame) position — anchors landmarks to their actual OSM
            // locations instead of stale hardcoded s values.
            float NearestS(Vector3 world)
            {
                int bi = 0; float best = float.MaxValue;
                for (int i = 0; i < roadSamples.Count; i++)
                {
                    var d = roadSamples[i].pos - world; d.y = 0f;
                    float sq = d.sqrMagnitude;
                    if (sq < best) { best = sq; bi = i; }
                }
                return roadSamples[bi].s;
            }
            float BendSagitta(float s, float halfLen)
            {
                float h1 = Profile.FrameAt(Profile.Wrap(s - 10f)).HeadingRad * Mathf.Rad2Deg;
                float h2 = Profile.FrameAt(Profile.Wrap(s + 10f)).HeadingRad * Mathf.Rad2Deg;
                float d = Mathf.Abs(Mathf.DeltaAngle(h1, h2)) * Mathf.Deg2Rad;
                if (d < 0.01f) return 0f;
                float R = 20f / d;
                float a = Mathf.Min(halfLen, R * 0.9f);
                return R - Mathf.Sqrt(Mathf.Max(R * R - a * a, 0f));
            }

            Transform RootAt(float s, float lat, float yawExtraDeg = 0f, float needBeyondEdge = 0f)
            {
                s = Profile.Wrap(s);
                var f = Profile.FrameAt(s);
                var root = new GameObject("Landmark");
                root.transform.SetParent(group.transform, false);
                Vector3 pos = f.Position + f.Right * lat;
                if (needBeyondEdge > 0f)
                {
                    pos = ClearOfRoad(pos, needBeyondEdge, out var nf, out float ns);
                    pos.y = TerrainHeightAt(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns) - 0.15f;
                }
                else pos.y = TerrainHeightAt(f, lat, s) - 0.15f;
                root.transform.position = pos;
                root.transform.rotation = Quaternion.Euler(0f, f.HeadingRad * Mathf.Rad2Deg + yawExtraDeg, 0f);
                _houseRoots.Add(root.transform); // culler-managed like houses
                return root.transform;
            }
            var white = new Color(0.92f, 0.90f, 0.85f);
            var roofRed = new Color(0.45f, 0.18f, 0.14f);
            var wood = new Color(0.45f, 0.33f, 0.20f);
            float hw = Profile.FrameAt(0f).HalfWidth;

            // Church (Gundaway, left side near start). Real Saint Mark Parish
            // Church sits across the Maharlika corridor north of the loop's
            // north edge — anchored to its OSM position (game 592,-3472).
            {
                float churchS = def.id == "quirino" ? NearestS(new Vector3(592f, 0f, -3472f)) : 150f;
                var r = RootAt(churchS, -(hw + 13f), 0f, 12.5f);
                Box(r, "ChurchNave", new Vector3(0f, 2.4f, 0f), new Vector3(8f, 4.8f, 16f), white, collide: true);
                Box(r, "ChurchRoofL", new Vector3(-2.05f, 5.9f, 0f), new Vector3(5.4f, 0.28f, 17f), roofRed, Quaternion.Euler(0f, 0f, 38f));
                Box(r, "ChurchRoofR", new Vector3(2.05f, 5.9f, 0f), new Vector3(5.4f, 0.28f, 17f), roofRed, Quaternion.Euler(0f, 0f, -38f));
                Box(r, "ChurchTower", new Vector3(0f, 5.2f, 9.2f), new Vector3(3.2f, 10.4f, 3.2f), white, collide: true);
                Cyl(r, "ChurchSpire", new Vector3(0f, 11.6f, 9.2f), new Vector3(3.6f, 2.6f, 3.6f), roofRed);
                var gold = new Color(0.8f, 0.65f, 0.2f);
                Box(r, "CrossV", new Vector3(0f, 14.0f, 9.2f), new Vector3(0.18f, 1.9f, 0.18f), gold);
                Box(r, "CrossH", new Vector3(0f, 14.3f, 9.2f), new Vector3(1.15f, 0.18f, 0.18f), gold);
            }
            // School / municipal hall. Real Zamora Elementary School is east
            // of the west leg (game 242,-1986) — anchored there, east side.
            {
                float schoolS = def.id == "quirino" ? NearestS(new Vector3(242f, 0f, -1986f)) : 330f;
                var r = RootAt(schoolS, def.id == "quirino" ? -(hw + 12f) : hw + 12f, 0f, 11f);
                Box(r, "Hall", new Vector3(0f, 3f, 0f), new Vector3(16f, 6f, 9f), new Color(0.88f, 0.82f, 0.68f), collide: true);
                Box(r, "HallRoof", new Vector3(0f, 6.3f, 0f), new Vector3(17f, 0.4f, 10f), new Color(0.5f, 0.22f, 0.16f));
                var glass = new Color(0.15f, 0.18f, 0.22f);
                Box(r, "HallWinL", new Vector3(-8.06f, 4f, 0f), new Vector3(0.12f, 1.2f, 8f), glass);
                Box(r, "HallWinR", new Vector3(8.06f, 4f, 0f), new Vector3(0.12f, 1.2f, 8f), glass);
                Cyl(r, "Flagpole", new Vector3(9f, 4.5f, 4f), new Vector3(0.22f, 9f, 0.22f), new Color(0.6f, 0.62f, 0.65f));
                Box(r, "Flag", new Vector3(9.85f, 8.2f, 4f), new Vector3(1.7f, 0.95f, 0.08f), new Color(0.15f, 0.3f, 0.7f));
            }
            // Water tower (Santo Domingo segment).
            {
                var r = RootAt(Profile.Length * 0.865f, -(hw + 15f));
                var legMat = new Color(0.4f, 0.38f, 0.35f);
                foreach (var sx in new[] { -1.5f, 1.5f })
                    foreach (var sz in new[] { -1.5f, 1.5f })
                        Cyl(r, "TowerLeg", new Vector3(sx, 4.5f, sz), new Vector3(0.35f, 9f, 0.35f), legMat);
                Cyl(r, "TowerTank", new Vector3(0f, 10.5f, 0f), new Vector3(5.4f, 3.4f, 5.4f), new Color(0.55f, 0.65f, 0.72f));
                Cyl(r, "TowerCap", new Vector3(0f, 12.6f, 0f), new Vector3(6f, 0.8f, 6f), new Color(0.3f, 0.35f, 0.4f));
            }
            // Basketball court (Burgos segment).
            {
                var r = RootAt(Profile.Length * 0.50f, hw + 11f);
                Box(r, "Court", new Vector3(0f, 0.08f, 0f), new Vector3(11f, 0.16f, 16f), new Color(0.12f, 0.35f, 0.38f));
                var pole = new Color(0.8f, 0.4f, 0.15f);
                foreach (var sz in new[] { -7f, 7f })
                {
                    Cyl(r, "HoopPole", new Vector3(0f, 2.2f, sz), new Vector3(0.2f, 4.4f, 0.2f), pole);
                    Box(r, "Backboard", new Vector3(0f, 3.6f, sz), new Vector3(2.2f, 1.3f, 0.14f), white);
                }
            }
            // Market stalls along the Gundaway village segment.
            {
                var awnings = new[] { new Color(0.75f, 0.25f, 0.2f), new Color(0.2f, 0.45f, 0.7f), new Color(0.25f, 0.6f, 0.3f) };
                int ai = 0;
                for (float s = 45f; s < 200f; s += 26f)
                {
                    float side = ai % 2 == 0 ? -1f : 1f;
                    var r = RootAt(s, side * (hw + 6.5f), 0f, 4.5f);
                    Box(r, "StallCounter", new Vector3(0f, 1f, 0f), new Vector3(3f, 2f, 2.2f), wood, collide: true);
                    Box(r, "StallAwning", new Vector3(0f, 2.9f, 0f), new Vector3(3.6f, 0.15f, 3f), awnings[ai % 3], Quaternion.Euler(0f, 0f, 10f));
                    ai++;
                }
            }
            // Town circle (like the real Dr. B. Cu Circle in Cabarroguis):
            // round plaza, central monument, flag and hedge ring.
            {
                // Real Dr. B. Cu Circle: game (650,-2466), just south of the
                // north edge — NOT on the east leg where 6113f put it.
                float circleS = def.id == "quirino" ? NearestS(new Vector3(650f, 0f, -2466f)) : Profile.Length * 0.30f;
                float hwHere = Profile.FrameAt(Profile.Wrap(circleS)).HalfWidth;
                var r = RootAt(circleS, hwHere + 15f, 0f, 15f);
                var pave = new Color(0.72f, 0.70f, 0.66f);
                var paveDark = new Color(0.55f, 0.53f, 0.50f);
                var hedge = new Color(0.20f, 0.40f, 0.16f);
                Cyl(r, "CirclePave", new Vector3(0f, 0.10f, 0f), new Vector3(18f, 0.10f, 18f), pave);
                Cyl(r, "CircleRing", new Vector3(0f, 0.14f, 0f), new Vector3(19f, 0.06f, 19f), paveDark);
                Cyl(r, "CircleIsland", new Vector3(0f, 0.30f, 0f), new Vector3(7f, 0.22f, 7f), new Color(0.30f, 0.50f, 0.22f));
                // Hedge ring around the island.
                for (int k = 0; k < 10; k++)
                {
                    float a = k * Mathf.PI * 2f / 10f;
                    Box(r, "CircleHedge", new Vector3(Mathf.Cos(a) * 4.1f, 0.62f, Mathf.Sin(a) * 4.1f), new Vector3(1.8f, 0.5f, 1.0f), hedge, Quaternion.Euler(0f, -a * Mathf.Rad2Deg + 90f, 0f));
                }
                // Monument: pedestal + column + bust + finial.
                Box(r, "MonPedestal", new Vector3(0f, 0.95f, 0f), new Vector3(2.4f, 1.2f, 2.4f), paveDark, collide: true);
                Box(r, "MonColumn", new Vector3(0f, 3.2f, 0f), new Vector3(1.1f, 3.4f, 1.1f), white, collide: true);
                Box(r, "MonBust", new Vector3(0f, 5.25f, 0f), new Vector3(0.8f, 0.9f, 0.8f), new Color(0.62f, 0.48f, 0.30f));
                Cyl(r, "MonFinial", new Vector3(0f, 6.0f, 0f), new Vector3(0.9f, 0.5f, 0.9f), new Color(0.80f, 0.66f, 0.22f));
                // Flagpole with the Philippine tricolour.
                Cyl(r, "CircleFlagpole", new Vector3(-3.1f, 4.5f, 1.4f), new Vector3(0.18f, 9f, 0.18f), new Color(0.6f, 0.62f, 0.65f));
                Box(r, "CircleFlagBlue", new Vector3(-3.1f, 8.3f, 2.25f), new Vector3(0.06f, 0.55f, 1.6f), new Color(0.12f, 0.25f, 0.65f));
                Box(r, "CircleFlagRed", new Vector3(-3.1f, 7.75f, 2.25f), new Vector3(0.06f, 0.55f, 1.6f), new Color(0.70f, 0.15f, 0.12f));
                Box(r, "CircleFlagWhite", new Vector3(-3.1f, 8.02f, 1.55f), new Vector3(0.06f, 0.55f, 0.22f), white);
            }
            // 7-Eleven-style convenience store (striped sign, glass front,
            // canopy) on the market side of the loop.
            {
                float storeS = def.id == "quirino" ? 2148f : Profile.Length * 0.60f;
                float hwStore = Profile.FrameAt(Profile.Wrap(storeS)).HalfWidth;
                var r = RootAt(storeS, hwStore + 11f, 0f, 12f);
                var wall = new Color(0.93f, 0.93f, 0.91f);
                var glass = new Color(0.12f, 0.16f, 0.20f);
                var stripeG = new Color(0.10f, 0.55f, 0.22f);
                var stripeO = new Color(0.95f, 0.55f, 0.08f);
                var stripeR = new Color(0.80f, 0.12f, 0.10f);
                Box(r, "StoreBody", new Vector3(0f, 2.1f, 0f), new Vector3(9f, 4.2f, 7f), wall, collide: true);
                Box(r, "StoreRoof", new Vector3(0f, 4.35f, 0f), new Vector3(9.6f, 0.3f, 7.6f), new Color(0.75f, 0.75f, 0.73f));
                // Glass storefront facing the road (local -X side).
                Box(r, "StoreGlass", new Vector3(-4.53f, 1.6f, 0f), new Vector3(0.1f, 2.6f, 5.6f), glass);
                Box(r, "StoreDoor", new Vector3(-4.58f, 1.3f, -1.6f), new Vector3(0.08f, 2.1f, 1.1f), new Color(0.25f, 0.30f, 0.34f));
                // Canopy over the entrance.
                Box(r, "StoreCanopy", new Vector3(-5.6f, 3.25f, 0f), new Vector3(2.4f, 0.18f, 6.4f), stripeG);
                // Fascia sign band with the green/orange/red stripes.
                Box(r, "StoreSignBase", new Vector3(-4.56f, 4.0f, 0f), new Vector3(0.14f, 0.9f, 7.2f), white);
                Box(r, "StoreSignG", new Vector3(-4.64f, 4.28f, 0f), new Vector3(0.06f, 0.18f, 7.0f), stripeG);
                Box(r, "StoreSignO", new Vector3(-4.64f, 4.05f, 0f), new Vector3(0.06f, 0.18f, 7.0f), stripeO);
                Box(r, "StoreSignR", new Vector3(-4.64f, 3.82f, 0f), new Vector3(0.06f, 0.18f, 7.0f), stripeR);
                // Big "7" on the sign (two bars).
                Box(r, "SevenTop", new Vector3(-4.69f, 4.28f, 1.8f), new Vector3(0.06f, 0.16f, 1.3f), new Color(0.12f, 0.12f, 0.12f));
                Box(r, "SevenDiag", new Vector3(-4.69f, 4.07f, 2.25f), new Vector3(0.06f, 0.6f, 0.16f), new Color(0.12f, 0.12f, 0.12f), Quaternion.Euler(18f, 0f, 0f));
                // Pole sign by the road.
                Cyl(r, "StorePole", new Vector3(-7.2f, 2.6f, -3.4f), new Vector3(0.24f, 5.2f, 0.24f), new Color(0.55f, 0.57f, 0.60f));
                Box(r, "StorePoleSign", new Vector3(-7.2f, 5.6f, -3.4f), new Vector3(0.18f, 1.5f, 2.6f), white);
                Box(r, "StorePoleG", new Vector3(-7.3f, 6.0f, -3.4f), new Vector3(0.06f, 0.34f, 2.4f), stripeG);
                Box(r, "StorePoleO", new Vector3(-7.3f, 5.6f, -3.4f), new Vector3(0.06f, 0.34f, 2.4f), stripeO);
                Box(r, "StorePoleR", new Vector3(-7.3f, 5.2f, -3.4f), new Vector3(0.06f, 0.34f, 2.4f), stripeR);
            }
        }

        // Imported Kenney prop materials come in with cyan/teal foliage
        // (e.g. leafsGreen = (0.44, 0.90, 0.84)) which reads as "blue trees".
        // Foliage-named materials that are blue/cyan-dominant are swapped for
        // a shared green replacement (never mutating the imported asset).
        static readonly Dictionary<int, Material> _foliageFixes = new Dictionary<int, Material>();

        static readonly Dictionary<int, Material> _woodFixes = new Dictionary<int, Material>();

        // Pale wood (Kenney woodBark (0.95,0.74,0.62) reads pinkish-white in the
        // sun) -> deep brown clone. Only applied to wood/bark/trunk-named
        // materials on treeish nodes, and only when already pale (lum > 0.5).
        static Material WoodDark(Material m)
        {
            if (m == null) return m;
            string ln = m.name.ToLowerInvariant();
            if (!ln.Contains("wood") && !ln.Contains("bark") && !ln.Contains("trunk")) return m;
            bool hasBase = m.HasProperty("_BaseColor");
            bool hasColor = m.HasProperty("_Color");
            if (!hasBase && !hasColor) return m;
            int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m);
            if (_woodFixes.TryGetValue(id, out var cached)) return cached;
            Color c = hasBase ? m.GetColor("_BaseColor") : m.GetColor("_Color");
            if (c.grayscale <= 0.5f) return m; // already dark enough
            var dark = new Color(c.r * 0.50f, c.g * 0.42f, c.b * 0.34f, c.a);
            var nm = new Material(m) { name = m.name + "_DarkWood" };
            if (nm.HasProperty("_Color")) nm.SetColor("_Color", dark);
            if (nm.HasProperty("_BaseColor")) nm.SetColor("_BaseColor", dark);
            nm.color = dark;
            _woodFixes[id] = nm;
            return nm;
        }

        static Material FoliageGreen(Material m)
        {
            if (m == null) return m;
            // URP Lit materials expose _BaseColor (not _Color): accept either.
            // (Requiring _Color silently disabled the flip in player builds,
            // leaving Kenney trees cyan there while editor audits looked clean.)
            bool hasBase = m.HasProperty("_BaseColor");
            bool hasColor = m.HasProperty("_Color");
            if (!hasBase && !hasColor) return m;
            int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m);
            if (_foliageFixes.TryGetValue(id, out var cached)) return cached;
            Color c = hasBase ? m.GetColor("_BaseColor") : m.GetColor("_Color");
            // Only blue/cyan-dominant colours are flipped: the imported tree
            // leaf materials are (0.44, 0.90, 0.84) teal, while trunk tan is
            // untouched and genuinely blue props are never passed here.
            if (!(c.b > c.g * 0.85f && c.b > c.r * 1.15f)) return m; // widened: light-cyan variants (high r) also flip
            float lum = Mathf.Max(0.15f, c.grayscale);
            var green = new Color(Mathf.Clamp01(lum * 0.45f), Mathf.Clamp01(lum * 1.0f), Mathf.Clamp01(lum * 0.35f), c.a);
            var nm = new Material(m) { name = m.name + "_Green" };
            // Write every colour property the shader may expose (Material.color
            // only maps to one of them - URP Lit uses _BaseColor, not _Color).
            if (nm.HasProperty("_Color")) nm.SetColor("_Color", green);
            if (nm.HasProperty("_BaseColor")) nm.SetColor("_BaseColor", green);
            nm.color = green;
            _foliageFixes[id] = nm;
            return nm;
        }

        static void FixFoliageMaterials(GameObject go)
        {
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                // Only renderers that belong to a tree/palm/bush/plant node
                // (prefabs embed trees among other props): never touch houses,
                // flags, awnings or vehicles that happen to be blue.
                bool treeish = false;
                for (var tr = r.transform; tr != null; tr = tr.parent)
                {
                    string nm = tr.name.ToLowerInvariant();
                    if (nm.Contains("tree") || nm.Contains("palm") || nm.Contains("bush") || nm.Contains("plant") || nm.Contains("rock") || nm.Contains("flower") || nm.Contains("pine") || nm.Contains("spruce") || nm.Contains("cone") || nm.Contains("cypress") || nm.Contains("leaf") || nm.Contains("canopy"))
                    { treeish = true; break; }
                    if (tr == go.transform) break;
                }
                if (!treeish) continue;
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var fixedM = FoliageGreen(mats[i]);
                    if (ReferenceEquals(fixedM, mats[i])) fixedM = WoodDark(mats[i]);
                    if (!ReferenceEquals(fixedM, mats[i]))
                    {
                        mats[i] = fixedM; changed = true;
                        var c0 = mats[i].color;
                        Debug.Log($"TrackBuilder: foliage fixed on '{r.transform.name}' (root '{go.name}') -> ({c0.r:F2},{c0.g:F2},{c0.b:F2})");
                    }
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        // Measured-prop placement: instantiate at origin, measure native
        // bounds (logged once per prefab for real-size verification), fit
        // collider/shadow by mode, scale to a real-world target height.
        Transform PlaceProp(GameObject prefab, Transform parent, Vector3 pos, float yawDeg, float targetH, bool collide, bool castShadow)
        {
            if (prefab == null) return null;
            var go = Instantiate(prefab, parent, false);
            // Imported tree/palm leaf materials come in teal ("blue trees");
            // flip them to green. Other props (flags, awnings, cars) keep
            // their real colours.
            FixFoliageMaterials(go);
            var rends = go.GetComponentsInChildren<Renderer>(true);
            if (rends.Length == 0) { Destroy(go); return null; }
            var bounds = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
            if (bounds.size.y < 0.05f) { Destroy(go); return null; }
            if (_propSizeLogged.Add(go.name))
                Debug.Log($"PropSize {go.name}: native {bounds.size.x:F2} x {bounds.size.y:F2} x {bounds.size.z:F2} m (W x H x D)");
            foreach (var r in rends) r.shadowCastingMode = castShadow ? ShadowCastingMode.On : ShadowCastingMode.Off;
            if (collide)
            {
                var bc = go.AddComponent<BoxCollider>();
                bc.size = bounds.size;
                bc.center = bounds.center;
            }
            float sf = targetH / bounds.size.y;
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            go.transform.localScale = Vector3.one * sf;
            _houseRoots.Add(go.transform); // culler-managed
            return go.transform;
        }

        // Attached street-light FBX (street+light.fbx): two complete lamp
        // variants in one file plus a ground plane and 3 light components that
        // must not be instantiated. Extracts one clean variant, re-pivots it to
        // the pole base and places it beside the kerb with the arm reaching
        // over the road edge.
        Transform SpawnStreetLight(GameObject raw, int variant, Transform parent, Vector3 pos, float yawDeg, float targetH)
        {
            if (raw == null) return null;
            var go = Instantiate(raw, parent, false);
            go.name = variant == 0 ? "StreetLightCurved" : "StreetLightRing";
            var keep = variant == 0
                ? new[] { "Cylinder.004", "Cylinder.003", "Cylinder.005", "Cylinder.006", "Cylinder.013" }
                : new[] { "Cylinder.010", "Circle", "Cylinder.011", "Cylinder.012", "Cylinder.015" };
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue; // already destroyed with a parent node
                bool k = false;
                for (int i = 0; i < keep.Length; i++) if (r.name == keep[i]) { k = true; break; }
                if (!k) DestroyImmediate(r.gameObject);
            }
            foreach (var l in go.GetComponentsInChildren<Light>(true))
            {
                if (l == null) continue;
                DestroyImmediate(l.gameObject);
            }
            // The FBX also carries a camera (with background/foreground film
            // attributes); an active Camera per lamp clone wrecked rendering.
            foreach (var c in go.GetComponentsInChildren<Camera>(true))
            {
                if (c == null) continue;
                DestroyImmediate(c.gameObject);
            }
            foreach (var al in go.GetComponentsInChildren<AudioListener>(true))
            {
                if (al == null) continue;
                DestroyImmediate(al.gameObject);
            }
            var rends = go.GetComponentsInChildren<Renderer>(true);
            if (rends.Length == 0) { DestroyImmediate(go); return null; }
            var b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
            // Pole base = pivot of the model root.
            string poleName = variant == 0 ? "Cylinder.004" : "Cylinder.010";
            Vector3 poleC = b.center;
            for (int i = 0; i < rends.Length; i++)
                if (rends[i].name == poleName) { var pb = rends[i].bounds; poleC = new Vector3(pb.center.x, 0f, pb.center.z); break; }
            Vector3 offset = new Vector3(poleC.x - go.transform.position.x, b.min.y - go.transform.position.y, poleC.z - go.transform.position.z);
            for (int i = go.transform.childCount - 1; i >= 0; i--)
            {
                var ch = go.transform.GetChild(i);
                if (ch.GetComponentInChildren<Renderer>(true) != null) ch.position -= offset;
            }
            rends = go.GetComponentsInChildren<Renderer>(true);
            b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
            float sf = targetH / Mathf.Max(b.size.y, 0.05f);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            go.transform.localScale = Vector3.one * sf;
            foreach (var r in rends) r.shadowCastingMode = ShadowCastingMode.Off;
            _houseRoots.Add(go.transform); // culler-managed
            return go.transform;
        }

        // Street props + nature fill for Quirino (Kenney CC0 City Kit Roads
        // + Nature Kit): streetlights along village segments, warning signs
        // on bend outsides, cone clusters, and broadleaf/palm tree + rock
        // scatter across the fields (lamps/signs/rocks visual-only; trees are
        // trigger-only pass-through with TreeFall, never solid).
        void BuildStreetProps(TrackDef def)
        {
            var group = new GameObject("StreetProps");
            group.transform.SetParent(Root.transform, false);
            GameObject Load(string n)
            {
                var p = Resources.Load<GameObject>("Models/Props/" + n);
                if (p == null) Debug.LogWarning($"TrackBuilder: prop prefab missing Props/{n}");
                else foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                    foreach (var m in r.sharedMaterials)
                        if (m != null) m.enableInstancing = true;
                return p;
            }
            var lampA = Load("light-curved");
            var lampB = Load("light-square");
            var streetLight = Load("street-light");
            var signStop = Load("road-sign-stop");
            var signWarn = Load("road-sign-warning");
            var cone = Load("construction-cone"); // fallback if the road-tool cone is missing
            RoadToolFactory.Ensure();
            Mesh roadConeMesh = RoadToolFactory.ConeMesh;
            Material roadConeOrange = null, roadConeWhite = null;
            if (roadConeMesh != null)
            {
                roadConeOrange = MatUtil.Create(new Color(0.95f, 0.36f, 0.08f), 0f, 0.25f);
                roadConeOrange.name = "RoadConeOrange"; roadConeOrange.enableInstancing = true; _mats.Add(roadConeOrange);
                roadConeWhite = MatUtil.Create(new Color(0.95f, 0.94f, 0.90f), 0f, 0.30f);
                roadConeWhite.name = "RoadConeWhite"; roadConeWhite.enableInstancing = true; _mats.Add(roadConeWhite);
            }
            bool malicoNature = def.id == "malico";
            var treeNames = new[] { "tree_palm", "tree_palmTall", "tree_palmBend", "tree_oak", "tree_default", "tree_fat", "tree_tall", "tree_simple" };
            var trees = new List<GameObject>();
            var rockNames = new[] { "rock_largeA", "rock_largeB", "rock_largeC", "rock_smallA", "rock_smallB", "rock_smallC" };
            var rocks = new List<GameObject>();
            if (!malicoNature)
            {
                foreach (var n in treeNames) { var p = Load(n); if (p != null) trees.Add(p); }
                foreach (var n in rockNames) { var p = Load(n); if (p != null) rocks.Add(p); }
            }

            var rng = new System.Random(def.propSeed + 777);
            float R01() => (float)rng.NextDouble();
            int lamps = 0, signs = 0, cones = 0, scatter = 0;

            // Streetlights along the whole road, alternating sides. When the
            // attached street-light model is present it replaces the old kit
            // lamps: placed at the edge of the road (1.7 m past the kerb), arm
            // reaching over the road edge, alternating the curved and ring
            // variants; otherwise falls back to the Kenney lamps.
            for (float s = 25f; s < Profile.Length - 10f; s += 44f)
            {
                float side = (lamps % 2 == 0) ? -1f : 1f;
                var f = Profile.FrameAt(Profile.Wrap(s));
                if (streetLight != null)
                {
                    float latEdge = side * (f.HalfWidth * 1.18f + 1.7f);
                    Vector3 posEdge = f.Position + f.Right * latEdge;
                    posEdge.y = TerrainHeightAt(f, latEdge, Profile.Wrap(s)) - 0.1f;
                    if (OnBenchWallSide(f, latEdge, Profile.Wrap(s))) continue;
                    if (SpawnStreetLight(streetLight, lamps % 2, group.transform, posEdge,
                            f.HeadingRad * Mathf.Rad2Deg + (side > 0 ? 0f : 180f), 7.0f) != null) lamps++;
                    continue;
                }
                float lat = side * (f.HalfWidth + 5.6f);
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.1f;
                if (OnBenchWallSide(f, lat, Profile.Wrap(s))) continue;
                var prefab = (lamps % 2 == 0 ? lampA : lampB) ?? lampA ?? lampB;
                if (PlaceProp(prefab, group.transform, pos, f.HeadingRad * Mathf.Rad2Deg + (side > 0 ? -90f : 90f), 5.5f, false, false) != null) lamps++;
            }
            // Stop sign near start + street sign at the hub.
            {
                var f = Profile.FrameAt(18f);
                float lat = f.HalfWidth + 5.2f;
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, 18f) - 0.1f;
                if (PlaceProp(signStop, group.transform, pos, f.HeadingRad * Mathf.Rad2Deg + 180f, 2.6f, false, false) != null) signs++;
            }
            // Warning signs on bend outsides (same bend detection as fences).
            for (float s = 14f; s < Profile.Length - 14f; s += 10f)
            {
                float h1 = Profile.FrameAt(s - 14f).HeadingRad * Mathf.Rad2Deg;
                float h2 = Profile.FrameAt(s + 14f).HeadingRad * Mathf.Rad2Deg;
                float dh = Mathf.DeltaAngle(h1, h2);
                if (Mathf.Abs(dh) < 25f) continue;
                float outside = dh > 0f ? -1f : 1f;
                var f = Profile.FrameAt(Profile.Wrap(s));
                float lat = outside * (f.HalfWidth + 6.8f);
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.1f;
                if (OnBenchWallSide(f, lat, Profile.Wrap(s))) { s += 30f; continue; }
                if (PlaceProp(signWarn, group.transform, pos, f.HeadingRad * Mathf.Rad2Deg + 180f, 2.8f, false, false) != null) signs++;
                s += 30f;
            }
            // Pylons (road-tool traffic cones) lined up along the ROAD SIDE, not
            // on the carriageway: two rows of 5 on the shoulder just past the
            // asphalt edge (alternating sides), visual-only like the old cones.
            int coneCluster = 0;
            foreach (float frac in new[] { 0.25f, 0.62f })
            {
                float side = coneCluster % 2 == 0 ? 1f : -1f;
                for (int k = 0; k < 5; k++)
                {
                    float cs = Profile.Wrap(frac * Profile.Length + k * 3.2f);
                    var f = Profile.FrameAt(cs);
                    float edge = f.HalfWidth * 1.18f;
                    float lat = side * (edge + 0.72f);
                    Vector3 pos = f.Position + f.Right * lat;
                    pos.y = TerrainHeightAt(f, lat, cs) - 0.02f;
                    if (OnBenchWallSide(f, lat, cs)) continue;
                    if (roadConeMesh != null)
                    {
                        var go = new GameObject("RoadConePylon");
                        go.transform.SetParent(group.transform, false);
                        go.transform.position = pos;
                        go.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                        go.transform.localScale = Vector3.one * 1.15f; // ~0.78 m tall
                        go.AddComponent<MeshFilter>().sharedMesh = roadConeMesh;
                        var rend = go.AddComponent<MeshRenderer>();
                        rend.sharedMaterial = roadConeOrange;
                        rend.shadowCastingMode = ShadowCastingMode.Off;
                        if (RoadToolFactory.ConeBandMesh != null)
                        {
                            var band = new GameObject("ConeBand");
                            band.transform.SetParent(go.transform, false);
                            band.AddComponent<MeshFilter>().sharedMesh = RoadToolFactory.ConeBandMesh;
                            var br = band.AddComponent<MeshRenderer>();
                            br.sharedMaterial = roadConeWhite;
                            br.shadowCastingMode = ShadowCastingMode.Off;
                        }
                        _houseRoots.Add(go.transform);
                        cones++;
                    }
                    else if (cone != null && PlaceProp(cone, group.transform, pos, R01() * 360f, 0.75f, false, false) != null) cones++;
                }
                coneCluster++;
            }
            // Pass-through conversion for Kenney scatter trees: strip any prefab
            // colliders, add a trigger-only TreeFall (topples, sheds 15 mph).
            void MakePassThroughTree(Transform placedTree)
            {
                foreach (var c in placedTree.GetComponentsInChildren<Collider>(true)) Destroy(c);
                float inv = 1f / Mathf.Max(placedTree.lossyScale.x, 0.01f);
                var tcol = new GameObject("TrunkTrigger");
                tcol.transform.SetParent(placedTree, false);
                var trig = tcol.AddComponent<CapsuleCollider>();
                trig.isTrigger = true;
                trig.radius = 0.4f * inv;
                trig.height = 3.2f * inv;
                trig.center = new Vector3(0f, 1.6f * inv, 0f);
                tcol.AddComponent<TreeFall>();
            }

            // Nature scatter across the fields (palms/oaks/rocks), no shadow
            // casting, distance-culled like other props. Rocks stay visual-only;
            // trees get a trigger-only TreeFall (prefab colliders stripped):
            // pass-through like the pines, toppling and shedding 15 mph on a
            // firm hit instead of ghosting through silently or blocking.
            // (Malico: skipped - the whole map uses the attached Nature Pack.)
            if (!malicoNature)
            for (float s = 8f; s < Profile.Length - 8f; s += 18f + R01() * 16f)
            {
                float side = R01() < 0.5f ? -1f : 1f;
                var f = Profile.FrameAt(Profile.Wrap(s));
                float lat = side * (f.HalfWidth + 16f + Mathf.Pow(R01(), 1.3f) * 70f);
                Vector3 pos = f.Position + f.Right * lat;
                if (OnBenchWallSide(f, lat, Profile.Wrap(s))) continue;
                bool isTree = R01() < 0.68f && trees.Count > 0;
                if (isTree)
                {
                    pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.25f;
                    var placedTree = PlaceProp(trees[rng.Next(trees.Count)], group.transform, pos, R01() * 360f, 6f + R01() * 3.5f, false, false);
                    if (placedTree != null)
                    {
                        scatter++;
                        MakePassThroughTree(placedTree);
                    }
                }
                else if (rocks.Count > 0)
                {
                    pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.15f;
                    if (PlaceProp(rocks[rng.Next(rocks.Count)], group.transform, pos, R01() * 360f, 0.7f + R01() * 1.5f, false, false) != null) scatter++;
                }
            }
            // Near-road tree band: denser Kenney trees just off the playable road
            // (trunk Euclidean-clear >= edge + 2.2 m from the nearest centreline
            // point on any arm; pass-through TreeFall like the field scatter).
            if (!malicoNature && trees.Count > 0)
            {
                var vegSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
                for (float qs = 0f; qs < Profile.Length; qs += 2f)
                {
                    var qf = Profile.FrameAt(qs);
                    vegSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
                }
                Vector3 ClearNear(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
                {
                    nearFrame = default; nearS = 0f;
                    for (int iter = 0; iter < 4; iter++)
                    {
                        int bi = 0; float best = float.MaxValue;
                        for (int i = 0; i < vegSamples.Count; i++)
                        {
                            var d = vegSamples[i].pos - pos; d.y = 0f;
                            float sq = d.sqrMagnitude;
                            if (sq < best) { best = sq; bi = i; }
                        }
                        var smp = vegSamples[bi];
                        nearFrame = smp.frame; nearS = smp.s;
                        float dist = Mathf.Sqrt(best);
                        float need = smp.hw + needBeyondEdge;
                        if (dist >= need) break;
                        Vector3 away = pos - smp.pos; away.y = 0f;
                        if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                        pos += away.normalized * (need - dist);
                    }
                    return pos;
                }
                for (float s = 10f; s < Profile.Length - 10f; s += 15f + R01() * 9f)
                {
                    float side = R01() < 0.5f ? -1f : 1f;
                    var f = Profile.FrameAt(Profile.Wrap(s));
                    float lat = side * (f.HalfWidth + 6.5f + R01() * 5f);
                    Vector3 pos = f.Position + f.Right * lat;
                    pos = ClearNear(pos, 4.8f, out var nf3, out float ns3);
                    pos.y = TerrainHeightAt(nf3, Vector3.Dot(nf3.Right, pos - nf3.Position), ns3) - 0.25f;
                    var placedTree = PlaceProp(trees[rng.Next(trees.Count)], group.transform, pos, R01() * 360f, 5.5f + R01() * 3f, false, false);
                    if (placedTree != null)
                    {
                        scatter++;
                        MakePassThroughTree(placedTree);
                    }
                }
            }
            Debug.Log($"TrackBuilder: street props on {def.id}: {lamps} lamps, {signs} signs, {cones} cones, {scatter} nature scatter");
        }

        // Parked vehicles for lively streets: Kenney Car Kit cars/vans/trucks
        // parked along village edges (bounds-measured, real target heights),
        // procedural motorcycles/tricycles (2.1 m long, tricycle 2.3 m wide
        // with sidecar), and parked jeepneys at hub/Burgos/Santo Domingo.
        // All registered with the distance culler; colliders on. Placement is
        // enforced clear of the asphalt in Euclidean terms (nearest centreline
        // point anywhere on the loop, incl. vehicle half-width and bend
        // sagitta for its length) — a centreline offset alone lets bend chords
        // and adjacent hairpin arms put car bodies in the road.
        void BuildParkedVehicles(TrackDef def)
        {
            var group = new GameObject("ParkedVehicles");
            group.transform.SetParent(Root.transform, false);
            var rng = new System.Random(def.propSeed + 31337);
            float R01() => (float)rng.NextDouble();
            var matCache = new Dictionary<Color, Material>();
            Material M(Color c)
            {
                if (!matCache.TryGetValue(c, out var m)) { m = Mat(c); matCache[c] = m; }
                return m;
            }

            // Euclidean road-clearance helpers over 1 m centreline samples.
            var centreSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < Profile.Length; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                centreSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            ((Vector3 pos, float hw, TrackFrame frame, float s) smp, float dist) NearestSample(Vector3 pos)
            {
                int bi = 0; float best = float.MaxValue;
                for (int i = 0; i < centreSamples.Count; i++)
                {
                    var d = centreSamples[i].pos - pos; d.y = 0f;
                    float sq = d.sqrMagnitude;
                    if (sq < best) { best = sq; bi = i; }
                }
                return (centreSamples[bi], Mathf.Sqrt(best));
            }
            Vector3 ClearOfRoad(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    var (smp, dist) = NearestSample(pos);
                    nearFrame = smp.frame; nearS = smp.s;
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            bool ClearFloor(Vector3 pos, float needBeyondEdge)
            {
                var (smp, dist) = NearestSample(pos);
                return dist >= smp.hw + needBeyondEdge;
            }
            // How far a straight vehicle's ends swing toward the inside of a
            // bend relative to its centre (chord sagitta over the bend radius
            // estimated from heading change over +-16 m).
            float Sagitta(float s, float halfLen)
            {
                float h1 = Profile.FrameAt(Profile.Wrap(s - 16f)).HeadingRad * Mathf.Rad2Deg;
                float h2 = Profile.FrameAt(Profile.Wrap(s + 16f)).HeadingRad * Mathf.Rad2Deg;
                float d = Mathf.Abs(Mathf.DeltaAngle(h1, h2)) * Mathf.Deg2Rad;
                if (d < 0.01f) return 0f;
                float R = 32f / d;
                float a = Mathf.Min(halfLen, R * 0.9f);
                return R - Mathf.Sqrt(Mathf.Max(R * R - a * a, 0f));
            }
            // Scenery-road segments: parked vehicles must also stay clear of
            // side-street junctions (clear of the race road can still sit in a
            // junction apron where a scenery road crosses).
            var parkScenerySegs = new List<(Vector3 a, Vector3 b, float halfW)>();
            var parkSceneryAsset = Resources.Load<TextAsset>("Data/scenery_roads");
            if (parkSceneryAsset != null)
            {
                var pdata = JsonUtility.FromJson<SceneryRoadData>(parkSceneryAsset.text);
                if (pdata != null && pdata.roads != null)
                {
                    foreach (var road in pdata.roads)
                    {
                        if (road.coords == null || road.coords.Length < 4) continue;
                        float halfWsP = Mathf.Max(road.width, 2f) * 0.5f;
                        for (int i = 0; i + 2 < road.coords.Length; i += 2)
                        {
                            Vector3 pa = new Vector3(road.coords[i], 0f, road.coords[i + 1]);
                            Vector3 pb = new Vector3(road.coords[i + 2], 0f, road.coords[i + 3]);
                            parkScenerySegs.Add((pa, pb, halfWsP));
                        }
                    }
                }
            }
            Vector3 PushClearOfScenery(Vector3 pos, float needBeyond)
            {
                for (int iter = 0; iter < 3; iter++)
                {
                    float bestD = float.MaxValue; Vector3 bestPt = pos; float bestHalf = 0f;
                    foreach (var seg in parkScenerySegs)
                    {
                        Vector3 ab = seg.b - seg.a; ab.y = 0f;
                        float len2 = ab.sqrMagnitude;
                        float t = len2 > 1e-6f ? Mathf.Clamp01(Vector3.Dot(pos - seg.a, ab) / len2) : 0f;
                        Vector3 cp = seg.a + ab * t;
                        float d = Vector3.Distance(new Vector3(pos.x, 0f, pos.z), cp);
                        if (d < bestD) { bestD = d; bestPt = cp; bestHalf = seg.halfW; }
                    }
                    float needS = bestHalf + needBeyond;
                    if (bestD >= needS || bestD > 200f) break;
                    Vector3 away = pos - bestPt; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = Vector3.forward;
                    pos += away.normalized * (needS - bestD);
                }
                return pos;
            }
            int skipped = 0;

            // --- Cars/vans/trucks along village segments ---
            var carDefs = new (string name, float targetH)[]
            {
                ("sedan", 1.45f), ("suv", 1.75f), ("van", 1.95f),
                ("truck", 2.6f), ("delivery", 2.3f), ("hatchback-sports", 1.45f),
            };
            var carPrefabs = new List<(GameObject prefab, float targetH, float halfW, float halfL)>();
            foreach (var (n, th) in carDefs)
            {
                var p = Resources.Load<GameObject>("Models/Props/" + n);
                if (p == null) { Debug.LogWarning($"TrackBuilder: vehicle prefab missing Props/{n}"); continue; }
                var rends = p.GetComponentsInChildren<Renderer>(true);
                if (rends.Length == 0) continue;
                foreach (var r in rends)
                    foreach (var m in r.sharedMaterials)
                        if (m != null) m.enableInstancing = true;
                var bounds = rends[0].bounds;
                for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
                if (bounds.size.y < 0.05f) continue;
                float sf = th / bounds.size.y;
                carPrefabs.Add((p, th, bounds.size.x * sf * 0.5f, bounds.size.z * sf * 0.5f));
            }
            // Rocky mountain: parked vehicles only around the one village.
            var clusters = def.theme == "peaks"
                ? new[] { (0.00f, 0.24f) }
                : new[] { (0.00f, 0.30f), (0.44f, 0.56f), (0.80f, 0.95f) };
            int cars = 0;
            if (carPrefabs.Count > 0)
            {
                foreach (var (f0, f1) in clusters)
                {
                    for (float s = f0 * Profile.Length + 25f; s < f1 * Profile.Length; s += 34f + R01() * 30f)
                    {
                        if (R01() < 0.3f) continue;
                        float side = R01() < 0.5f ? -1f : 1f;
                        var f = Profile.FrameAt(Profile.Wrap(s));
                        float lat = side * (f.HalfWidth + 3.6f + R01() * 1.0f);
                        Vector3 pos = f.Position + f.Right * lat;
                        pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.05f;
                        var (prefab, th, halfW, halfL) = carPrefabs[rng.Next(carPrefabs.Count)];
                        // Centre must stay halfW + 0.9 m beyond the asphalt edge
                        // from the NEAREST centreline point (any arm of the loop),
                        // plus bend sagitta for the vehicle's length. Below the
                        // hard floor (body surface >0.35 m beyond the edge) the
                        // spot is pinched by both arms — skip rather than block.
                        float need = halfW + 3.4f + Sagitta(s, halfL);
                        pos = ClearOfRoad(pos, need, out var nf, out float ns);
                        pos = PushClearOfScenery(pos, halfW + 2.0f);
                        if (!ClearFloor(pos, halfW + 2.0f)) { skipped++; continue; }
                        pos.y = TerrainHeightAt(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns) - 0.05f;
                        // Rule: no objects where high ground rises beside the road.
                        if (OnBenchWallSide(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns)) { skipped++; continue; }
                        float yaw = f.HeadingRad * Mathf.Rad2Deg + (R01() < 0.85f ? 0f : 180f) + (R01() - 0.5f) * 6f;
                        if (PlaceProp(prefab, group.transform, pos, yaw, th, true, false) != null) cars++;
                    }
                }
            }

            // --- Procedural motorcycles / tricycles (real size ~2.1 m) ---
            GameObject Wheel(Transform parent, Vector3 pos, float diam, float thick, Color c)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                go.name = "Wheel";
                go.transform.SetParent(parent, false);
                go.transform.localPosition = pos;
                go.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                go.transform.localScale = new Vector3(diam, thick, diam);
                go.GetComponent<MeshRenderer>().sharedMaterial = M(c);
                var col = go.GetComponent<Collider>(); if (col != null) Destroy(col);
                return go;
            }
            GameObject Part(Transform parent, string name, PrimitiveType type, Vector3 localPos, Vector3 scale, Color c, Quaternion? rot = null)
            {
                var go = GameObject.CreatePrimitive(type);
                go.name = name;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                if (rot != null) go.transform.localRotation = rot.Value;
                go.transform.localScale = scale;
                go.GetComponent<MeshRenderer>().sharedMaterial = M(c);
                var col = go.GetComponent<Collider>(); if (col != null) Destroy(col);
                return go;
            }
            var tireC = new Color(0.10f, 0.10f, 0.11f);
            var hubC = new Color(0.62f, 0.64f, 0.66f);
            var darkC = new Color(0.16f, 0.16f, 0.18f);
            var bikeColors = new[]
            {
                new Color(0.75f, 0.2f, 0.18f), new Color(0.18f, 0.3f, 0.75f),
                new Color(0.15f, 0.15f, 0.16f), new Color(0.2f, 0.55f, 0.3f),
                new Color(0.85f, 0.7f, 0.15f),
            };
            int bikes = 0;
            foreach (var (f0, f1) in clusters)
            {
                for (float s = f0 * Profile.Length + 18f; s < f1 * Profile.Length; s += 24f + R01() * 14f)
                {
                    if (R01() < 0.45f) continue;
                    float side = R01() < 0.5f ? -1f : 1f;
                    var f = Profile.FrameAt(Profile.Wrap(s));
                    float lat = side * (f.HalfWidth + 2.6f + R01() * 1.3f);
                    Vector3 pos = f.Position + f.Right * lat;
                    pos.y = TerrainHeightAt(f, lat, Profile.Wrap(s)) - 0.03f;
                    bool trike = R01() < 0.3f;
                    // Same Euclidean clearance as the cars. Tricycles are the
                    // sneaky case: the sidecar reaches 1.6 m from the root on
                    // one side, so a root at edge+1.3 put the sidecar body on
                    // the asphalt whenever the yaw faced it toward the road.
                    float bikeHalfW = trike ? 1.65f : 0.35f;
                    float bikeNeed = bikeHalfW + 2.9f + Sagitta(s, 1.1f);
                    pos = ClearOfRoad(pos, bikeNeed, out var bf, out float bs);
                    pos = PushClearOfScenery(pos, bikeHalfW + 1.9f);
                    if (!ClearFloor(pos, bikeHalfW + 1.9f)) { skipped++; continue; }
                    pos.y = TerrainHeightAt(bf, Vector3.Dot(bf.Right, pos - bf.Position), bs) - 0.03f;
                    // Rule: no objects where high ground rises beside the road.
                    if (OnBenchWallSide(bf, Vector3.Dot(bf.Right, pos - bf.Position), bs)) { skipped++; continue; }
                    var root = new GameObject(trike ? "Tricycle" : "Motorcycle");
                    root.transform.SetParent(group.transform, false);
                    root.transform.position = pos;
                    float yaw = f.HeadingRad * Mathf.Rad2Deg + (R01() < 0.5f ? 0f : 180f) + (R01() - 0.5f) * 10f;
                    root.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(0f, 0f, trike ? 0f : (R01() < 0.6f ? 7f : -7f));
                    var bc = root.AddComponent<BoxCollider>();
                    bc.size = new Vector3(trike ? 2.3f : 0.6f, 1.25f, 2.15f);
                    bc.center = new Vector3(trike ? 0.45f : 0f, 0.62f, 0f);
                    var bodyC = bikeColors[rng.Next(bikeColors.Length)];
                    Wheel(root.transform, new Vector3(0f, 0.31f, 0.85f), 0.62f, 0.10f, tireC);
                    Wheel(root.transform, new Vector3(0f, 0.31f, -0.75f), 0.62f, 0.10f, tireC);
                    Wheel(root.transform, new Vector3(0f, 0.31f, 0.85f), 0.30f, 0.13f, hubC);
                    Wheel(root.transform, new Vector3(0f, 0.31f, -0.75f), 0.30f, 0.13f, hubC);
                    Part(root.transform, "Frame", PrimitiveType.Cube, new Vector3(0f, 0.62f, -0.1f), new Vector3(0.26f, 0.34f, 1.35f), bodyC);
                    Part(root.transform, "Seat", PrimitiveType.Cube, new Vector3(0f, 0.84f, -0.3f), new Vector3(0.3f, 0.16f, 0.85f), darkC);
                    Part(root.transform, "Fork", PrimitiveType.Cube, new Vector3(0f, 0.72f, 0.72f), new Vector3(0.08f, 0.9f, 0.08f), hubC, Quaternion.Euler(-28f, 0f, 0f));
                    Part(root.transform, "Handlebar", PrimitiveType.Cylinder, new Vector3(0f, 1.08f, 0.58f), new Vector3(0.07f, 0.58f, 0.07f), darkC, Quaternion.Euler(0f, 0f, 90f));
                    Part(root.transform, "Headlight", PrimitiveType.Sphere, new Vector3(0f, 0.95f, 0.9f), new Vector3(0.17f, 0.17f, 0.17f), new Color(0.9f, 0.85f, 0.6f));
                    Part(root.transform, "Exhaust", PrimitiveType.Cylinder, new Vector3(0.19f, 0.32f, -0.4f), new Vector3(0.09f, 0.85f, 0.09f), hubC, Quaternion.Euler(90f, 0f, 0f));
                    if (trike)
                    {
                        Part(root.transform, "SidecarBody", PrimitiveType.Cube, new Vector3(0.95f, 0.62f, -0.25f), new Vector3(0.95f, 0.8f, 1.5f), bodyC);
                        Wheel(root.transform, new Vector3(1.15f, 0.28f, -0.5f), 0.55f, 0.09f, tireC);
                        foreach (var px in new[] { 0.62f, 1.28f })
                            foreach (var pz in new[] { -0.85f, 0.35f })
                                Part(root.transform, "CanopyPost", PrimitiveType.Cylinder, new Vector3(px, 1.5f, pz), new Vector3(0.07f, 1.05f, 0.07f), hubC);
                        Part(root.transform, "Canopy", PrimitiveType.Cube, new Vector3(0.95f, 2.05f, -0.25f), new Vector3(1.25f, 0.08f, 1.8f), new Color(0.85f, 0.83f, 0.78f));
                    }
                    _houseRoots.Add(root.transform);
                    bikes++;
                }
            }

            // --- Parked jeepneys (hub / Burgos / Santo Domingo) ---
            int jeeps = 0;
            var jeepSpots = new[] { (60f, 1f), (Profile.Length * 0.50f, -1f), (Profile.Length * 0.87f, 1f) };
            var jeepColors = new[] { new Color(0.75f, 0.25f, 0.18f), new Color(0.18f, 0.35f, 0.75f), new Color(0.85f, 0.65f, 0.15f) };
            for (int ji = 0; ji < jeepSpots.Length; ji++)
            {
                var (js, jside) = jeepSpots[ji];
                var f = Profile.FrameAt(Profile.Wrap(js));
                float lat = jside * (f.HalfWidth + 5.2f);
                Vector3 pos = f.Position + f.Right * lat;
                pos.y = TerrainHeightAt(f, lat, Profile.Wrap(js)) - 0.03f;
                // Jeepney body is 2.4 m wide / 7.2 m long: enforce the same
                // Euclidean clearance (half-width + margin + bend sagitta).
                pos = ClearOfRoad(pos, 1.25f + 3.2f + Sagitta(js, 3.6f), out var jf, out float jns);
                pos = PushClearOfScenery(pos, 1.25f + 2.0f);
                pos.y = TerrainHeightAt(jf, Vector3.Dot(jf.Right, pos - jf.Position), jns) - 0.03f;
                // Rule: no objects where high ground rises beside the road.
                if (OnBenchWallSide(jf, Vector3.Dot(jf.Right, pos - jf.Position), jns)) continue;
                var root = new GameObject("Jeepney");
                root.transform.SetParent(group.transform, false);
                root.transform.position = pos;
                root.transform.rotation = Quaternion.Euler(0f, f.HeadingRad * Mathf.Rad2Deg + (jside > 0 ? 180f : 0f), 0f);
                var bc = root.AddComponent<BoxCollider>();
                bc.size = new Vector3(2.4f, 2.2f, 7.2f);
                bc.center = new Vector3(0f, 1.1f, 0f);
                var jc = jeepColors[ji % jeepColors.Length];
                var chrome = new Color(0.72f, 0.74f, 0.76f);
                Part(root.transform, "JeepBody", PrimitiveType.Cube, new Vector3(0f, 1.3f, -0.4f), new Vector3(2.3f, 1.5f, 5.6f), jc);
                Part(root.transform, "JeepHood", PrimitiveType.Cube, new Vector3(0f, 1.0f, 3.1f), new Vector3(2.2f, 0.9f, 1.5f), chrome);
                Part(root.transform, "JeepRoof", PrimitiveType.Cube, new Vector3(0f, 2.12f, -0.4f), new Vector3(2.5f, 0.15f, 6.0f), new Color(0.92f, 0.92f, 0.9f));
                Part(root.transform, "JeepWindowsL", PrimitiveType.Cube, new Vector3(-1.16f, 1.6f, -0.4f), new Vector3(0.06f, 0.55f, 4.8f), darkC);
                Part(root.transform, "JeepWindowsR", PrimitiveType.Cube, new Vector3(1.16f, 1.6f, -0.4f), new Vector3(0.06f, 0.55f, 4.8f), darkC);
                Part(root.transform, "JeepSign", PrimitiveType.Cube, new Vector3(0f, 2.45f, 2.4f), new Vector3(1.7f, 0.42f, 0.08f), new Color(0.9f, 0.85f, 0.6f));
                foreach (var wx in new[] { -1.05f, 1.05f })
                    foreach (var wz in new[] { -2.2f, 2.3f })
                        Wheel(root.transform, new Vector3(wx, 0.42f, wz), 0.84f, 0.3f, tireC);
                _houseRoots.Add(root.transform);
                jeeps++;
            }
            Debug.Log($"TrackBuilder: parked vehicles on {def.id}: {cars} cars, {bikes} motorcycles/tricycles, {jeeps} jeepneys, {skipped} skipped (no clear roadside space)");
        }

        Material RoadMaterial(PaletteDef pal)
        {
            var roadMat = Mat(pal.Road(), true);
            var tex = AsphaltTex();
            if (tex != null)
            {
                MatUtil.SetMainTex(roadMat, tex);
                if (roadMat.HasProperty("_Smoothness")) roadMat.SetFloat("_Smoothness", 0.25f);
                // Per-track tint from the (darkened) palette hue at near-full
                // texture brightness — avoids the washed-out pale road.
                var rc = pal.Road();
                float lum = (rc.r + rc.g + rc.b) / 3f;
                if (lum > 0.001f) roadMat.color = new Color(rc.r / lum * 0.92f, rc.g / lum * 0.92f, rc.b / lum * 0.92f);
            }
            return roadMat;
        }

        // Non-playable scenery roads (display only, no colliders): village
        // side streets and junction branches that continue past the race
        // loop into the barangays, ending at fences/trees so the world
        // reads as a connected road network while the race route stays
        // the obvious main line. Built as (s, lateral) ribbons off the
        // main centreline, textured like the main road.
        void BuildSceneryRoads(TrackDef def, PaletteDef pal)
        {
            var group = new GameObject("SceneryRoads");
            group.transform.SetParent(Root.transform, false);
            _sceneryRoadPts.Clear();
            var mat = RoadMaterial(pal);
            // edgeYAt (optional): per-edge ground height sampler. With it each
            // ribbon EDGE vertex drapes to the ground at its own XZ instead of
            // inheriting the centre height flat across the road - on a cross
            // slope a flat ribbon floats one edge and buries the other by
            // slope*halfWidth (measured up to metres on the side streets).
            void RibbonWorld(string name, List<Vector3> centres, float halfW, Func<Vector3, float> edgeYAt = null)
            {
                if (centres.Count < 2) return;
                // Remember side-street centreline points so mountain rocks keep
                // clear of the scenery roads (and the houses fronting them).
                for (int ci = 0; ci < centres.Count; ci += 2) _sceneryRoadPts.Add(centres[ci]);
                var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>();
                float dist = 0f;
                for (int i = 0; i < centres.Count; i++)
                {
                    Vector3 dir = i == 0 ? centres[1] - centres[0]
                        : i == centres.Count - 1 ? centres[i] - centres[i - 1]
                        : centres[i + 1] - centres[i - 1];
                    dir.y = 0f;
                    if (dir.sqrMagnitude < 1e-6f) dir = Vector3.forward;
                    dir.Normalize();
                    Vector3 perp = new Vector3(-dir.z, 0f, dir.x);
                    if (i > 0) dist += Vector3.Distance(centres[i - 1], centres[i]);
                    float vv = dist / 12f;
                    Vector3 eL = centres[i] - perp * halfW;
                    Vector3 eR = centres[i] + perp * halfW;
                    if (edgeYAt != null) { eL.y = edgeYAt(eL); eR.y = edgeYAt(eR); }
                    v.Add(eL);
                    v.Add(eR);
                    uv.Add(new Vector2(0f, vv));
                    uv.Add(new Vector2(1f, vv));
                    if (i > 0)
                    {
                        int a = (i - 1) * 2, b = a + 1, c2 = i * 2, d2 = c2 + 1;
                        t.Add(a); t.Add(b); t.Add(c2);
                        t.Add(b); t.Add(d2); t.Add(c2);
                    }
                }
                var mesh = new Mesh { name = name };
                mesh.SetVertices(v);
                mesh.SetTriangles(t, 0);
                mesh.uv = uv.ToArray();
                var cols = new Color[v.Count];
                for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                mesh.colors = cols;
                mesh.RecalculateNormals();
                var go = new GameObject(name);
                go.transform.SetParent(group.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var rend = go.AddComponent<MeshRenderer>();
                rend.sharedMaterial = mat;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                // No collider: display only (terrain underneath stays drivable).
            }

            // (Invented branches replaced by real OSM side roads below.)

            // Real side roads from OpenStreetMap (baked to
            // Data/scenery_roads.json at the same 1:1 scale/origin as the
            // Quirino centreline): neighbouring highway ways near the loop,
            // ribbon-built at true alignment as display-only roads.
            int built = 0; float totalLen = 0f;
            string sceneryName = def != null && def.id == "malico" ? "Data/malico_scenery_roads" : "Data/scenery_roads";
            var sceneryAsset = Resources.Load<TextAsset>(sceneryName);
            if (sceneryAsset != null)
            {
                var data = JsonUtility.FromJson<SceneryRoadData>(sceneryAsset.text);
                if (data != null && data.roads != null)
                {
                    float GroundY(Vector3 wp)
                    {
                        int bestI = 0; float bestD2 = float.MaxValue;
                        for (int k = 0; k < Profile.Count; k += 5)
                        {
                            float dx = Profile.Points[k].x - wp.x, dz = Profile.Points[k].z - wp.z;
                            float d2 = dx * dx + dz * dz;
                            if (d2 < bestD2) { bestD2 = d2; bestI = k; }
                        }
                        float cs = bestI * Profile.Ds;
                        var f = Profile.FrameAt(cs);
                        float latOff = Vector3.Dot(f.Right, wp - f.Position);
                        if (Mathf.Abs(latOff) > 40f) return BaseGroundY(wp) + 0.015f; // far-field: see GroundYAt
                        return TerrainHeightAt(f, latOff, cs) + 0.015f;
                    }
                    foreach (var road in data.roads)
                    {
                        if (road.coords == null || road.coords.Length < 4) continue;
                        var raw = new List<Vector3>();
                        for (int i = 0; i + 1 < road.coords.Length; i += 2)
                            raw.Add(new Vector3(road.coords[i], 0f, road.coords[i + 1]));
                        // Subdivide long segments (<=6 m) with per-point terrain
                        // heights so the ribbon hugs the ground instead of
                        // chord-ing over dips as a floating slab.
                        var centres = new List<Vector3>();
                        for (int i = 0; i < raw.Count; i++)
                        {
                            if (i > 0)
                            {
                                float segLen = Vector3.Distance(raw[i - 1], raw[i]);
                                int steps = Mathf.Max(1, Mathf.CeilToInt(segLen / 6f));
                                for (int k = 1; k < steps; k++)
                                {
                                    var mid = Vector3.Lerp(raw[i - 1], raw[i], k / (float)steps);
                                    mid.y = GroundY(mid);
                                    centres.Add(mid);
                                }
                            }
                            var wp = raw[i];
                            wp.y = GroundY(wp);
                            centres.Add(wp);
                        }
                        if (centres.Count >= 2)
                        {
                            RibbonWorld("SceneryRoad", centres, Mathf.Max(road.width, 2f) * 0.5f, wp => GroundY(wp));
                            built++;
                            for (int i = 1; i < centres.Count; i++) totalLen += Vector3.Distance(centres[i - 1], centres[i]);
                        }
                    }
                }
            }
            else Debug.LogWarning($"TrackBuilder: {sceneryName} missing");
            Debug.Log($"TrackBuilder: scenery side roads on {def.id}: {built} ways, {totalLen:0} m");
        }

        // Adaptive ribbon stations: ~2 m on straights, down to 0.5 m where the
        // road bends (heading change per quad held near 3 deg), so hairpin
        // edges/lines stay smooth instead of faceting at a fixed 2 m step.
        List<float> RoadStations()
        {
            var ss = new List<float>();
            float s = 0f;
            ss.Add(0f);
            while (s < Profile.Length - 0.01f)
            {
                var f = Profile.FrameAt(s);
                float c = Mathf.Abs(f.Curvature);
                float step = c > 1e-4f ? Mathf.Clamp(0.05f / c, 0.5f, 2f) : 2f;
                s += step;
                if (s >= Profile.Length) { ss.Add(Profile.Length); break; }
                ss.Add(s);
            }
            return ss;
        }

        void BuildRoad(PaletteDef pal)
        {
            var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>();
            // Shared-vertex strip (one vertex pair per station): normals
            // interpolate across quads instead of flat per-quad facets, both in
            // shading and in the driving collider. Asphalt/concrete spans the
            // full 1.18xHalfWidth (former kerb zone): no red-white kerb strips,
            // plain road edge like real highways.
            var stations = RoadStations();
            for (int i = 0; i < stations.Count; i++)
            {
                var f = Profile.FrameAt(stations[i]);
                v.Add(P(f, -1.18f, 0.02f));
                v.Add(P(f, 1.18f, 0.02f));
                float vv = stations[i] / 12f;
                uv.Add(new Vector2(0f, vv));
                uv.Add(new Vector2(1f, vv));
                if (i > 0)
                {
                    int a = (i - 1) * 2, b = a + 1, c2 = i * 2, d = c2 + 1;
                    // Same winding as Quad(): (left_i, left_next, right_next), (left_i, right_next, right_i)
                    t.Add(a); t.Add(c2); t.Add(d);
                    t.Add(a); t.Add(d); t.Add(b);
                }
            }
            var roadMat = RoadMaterial(pal);
            var roadGo = MeshObj("Road", v, t, roadMat, true);
            roadGo.tag = "SurfaceDry";
            var roadMesh = roadGo.GetComponent<MeshFilter>().sharedMesh;
            if (roadMesh != null && uv.Count == v.Count) roadMesh.uv = uv.ToArray();
            // On a sprint the asphalt keeps going past both timing lines
            // (backward from A, forward from B) so the pass reads as a road
            // that runs on into the mountains instead of dead-ending in grass.
            // Rockfall props at the far end close it off (BuildStartLine).
            if (Profile.IsSprint)
            {
                BuildRoadContinuation(pal, 0f, false);
                BuildRoadContinuation(pal, Profile.Length, true);
            }
        }

        // How far the scenic asphalt runs past each end of a sprint.
        const float RoadContinuationLen = 80f;

        // Sprint continuation grade: gentle (<= ~6%), clamped from the road's
        // own slope at the timing line so the asphalt keeps going instead of
        // ramping straight up the hillside. The ground field is benched to
        // this same profile (BuildBaseGroundGrid), so the mountain is cut
        // around the continuation and its shoulders connect all the way.
        float ContinuationGrade(float sEnd, bool forward)
        {
            var f = Profile.FrameAt(sEnd);
            return Mathf.Clamp(f.Slope, -0.06f, 0.06f) * (forward ? 1f : -1f);
        }

        TrackFrame ContinuationFrame(float sEnd, bool forward, float along)
        {
            var f = Profile.FrameAt(sEnd);
            Vector3 dir = forward ? f.ForwardXZ : -f.ForwardXZ;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) dir = Vector3.forward;
            dir.Normalize();
            Vector3 right = new Vector3(dir.z, 0f, -dir.x); // driver's right along dir
            float grade = ContinuationGrade(sEnd, forward);
            float joint = SmoothStepEdge(0f, 12f, along);
            return new TrackFrame
            {
                Position = new Vector3(f.Position.x + dir.x * along, f.Position.y + grade * along, f.Position.z + dir.z * along),
                ForwardXZ = dir,
                Right = right,
                HeadingRad = Mathf.Atan2(dir.x, dir.z),
                Curvature = 0f,
                HalfWidth = f.HalfWidth,
                Slope = grade,
                Forward = new Vector3(dir.x, grade, dir.z).normalized,
                BankSlope = f.BankSlope * (1f - joint),
            };
        }

        // Height of the road continuation centerline at `along` metres past
        // the sprint end (matches the road mesh; used by the rockfall props).
        float ContinuationY(float sEnd, bool forward, float along)
        {
            var f = Profile.FrameAt(sEnd);
            return f.Position.y + ContinuationGrade(sEnd, forward) * along;
        }

        // Analytic continuation shoulder/cut-fill surface: same cross-section
        // as TerrainHeightAt, measured from the straight continuation frame.
        float ContinuationTerrainY(TrackFrame cf, float signedOffset, float sEnd, float reach)
        {
            float edge = cf.HalfWidth * 1.18f;
            float d = Mathf.Max(0f, Mathf.Abs(signedOffset) - edge);
            float blendDist = Mathf.Max(reach, 0.5f);
            float t = Mathf.Clamp01(d / blendDist);
            float smooth = t * t * (3f - 2f * t);
            float edgeSigned = Mathf.Clamp(signedOffset, -edge, edge);
            float edgeY = cf.Position.y - edgeSigned * cf.BankSlope;
            Vector3 world = cf.Position + cf.Right * signedOffset;
            float farY = BaseGroundY(world);
            float y;
            if (_benchWall)
            {
                y = BenchWallY(edgeY, farY, d, _cutSlope, _fillSlope, _cutWallWide);
                y = Mathf.Lerp(y, farY, smooth);
                // The ground grid releases its cut cone at 3-16 m while the
                // ribbon cone-clamps over the full reach, so uphill the grid
                // could sit ~2 m ABOVE the ribbon mid-band (grid poking
                // through the shoulder). Never let the ribbon fall below
                // the far grid: ride 3 cm over it mid-band, converging at
                // the outer edge (smooth=1 already equals farY there).
                if (y < farY) y = farY + 0.03f * (1f - smooth);
            }
            else
            {
                y = Mathf.Lerp(edgeY, farY, smooth);
                float mid = Mathf.Sin(t * Mathf.PI);
                y += (Mathf.Sin(sEnd * 0.045f + signedOffset * 0.11f) * 0.6f
                    + Mathf.Sin(sEnd * 0.013f - signedOffset * 0.05f) * 1.1f
                    + Mathf.Sin((sEnd + signedOffset) * 0.021f) * 0.8f) * mid * 0.12f;
            }
            return ApplyRoadClearance(y, world, sEnd, 1f - smooth);
        }

        // Terrain ribbon around a sprint continuation: fine shoulder, cut wall
        // and fill embankment that meet the asphalt edge exactly and converge
        // onto BaseGroundY at the outer columns (same 34 m profile as the
        // main Terrain mesh, so the seam at the timing line is continuous).
        void BuildContinuationTerrain(PaletteDef pal, float sEnd, bool forward)
        {
            var fEnd = Profile.FrameAt(sEnd);
            float fsEnd = FarScale(fEnd.Curvature);
            float reach = 34f * fsEnd;
            float[] extras = { 34f, 29f, 24f, 16f, 10f, 6f, 3f, 2f, 1.2f, 0f }; // 29: halve outer-band chord error vs grid; 2: resolve the bench kink at BenchShoulder=2
            float dirSign = forward ? 1f : -1f;
            var verts = new List<Vector3>();
            var cols = new List<Color>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            bool useGroundTex = GroundTex() != null;
            Color baseGround = pal.Ground();
            Color dirt = baseGround * 0.62f;

            void QuadC(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Color c0, Color c1, Color c2, Color c3, Vector2 u0, Vector2 u1, Vector2 u2, Vector2 u3)
            {
                int b = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
                cols.Add(c0); cols.Add(c1); cols.Add(c2); cols.Add(c3);
                uvs.Add(u0); uvs.Add(u1); uvs.Add(u2); uvs.Add(u3);
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
            }
            Vector2 UVAt(float signedOff, float sLabel) => new Vector2(signedOff / 9f, sLabel / 9f);
            Vector3 TP(TrackFrame cf, float signedOff, float sLabel)
            {
                var p = cf.Position + cf.Right * signedOff;
                p.y = ContinuationTerrainY(cf, signedOff, sEnd, reach);
                float edge = cf.HalfWidth * 1.18f;
                float dB = Mathf.Max(0f, Mathf.Abs(signedOff) - edge);
                p.y -= 0.06f * (1f - Mathf.Clamp01(dB / 2.5f));
                // Same outer tuck as the main ribbon (see BuildTerrain TP):
                // bury the last 10 m of reach under the far-ground grid.
                float tuckT = Mathf.Clamp01((dB - (reach - 10f)) / 10f);
                if (tuckT > 0f) p.y -= 0.9f * tuckT * tuckT * (3f - 2f * tuckT);
                return p;
            }
            Color ColAt(TrackFrame cf, float signedOff, float sLabel, float edge)
            {
                float edgeDist = Mathf.Abs(signedOff);
                float variation = 0.82f + 0.18f * (0.5f + 0.5f * Mathf.Sin(sLabel * 0.11f + signedOff * 0.23f));
                float dCol = Mathf.Max(0f, edgeDist - edge);
                float farT = Mathf.Clamp01((dCol - reach * 0.5f) / Mathf.Max(reach * 0.5f, 2f));
                farT = farT * farT * (3f - 2f * farT);
                variation = Mathf.Lerp(variation, 1f, farT);
                float aoT = Mathf.Clamp01(dCol / 5f);
                float contact = Mathf.Lerp(0.80f, 1f, aoT * aoT * (3f - 2f * aoT));
                float gy = ContinuationTerrainY(cf, signedOff, sEnd, reach);
                float hollow = Mathf.Clamp01((cf.Position.y - gy) / 7f);
                variation *= Mathf.Lerp(contact * (1f - 0.22f * hollow), 1f, farT);
                float dirtF = edgeDist < 10f ? 0.35f : edgeDist < 14f ? 0.15f : 0f;
                float slopeR = Mathf.Abs(BaseGroundY(cf.Position + cf.Right * (signedOff + 6f)) - BaseGroundY(cf.Position + cf.Right * (signedOff - 6f))) / 12f;
                float wxp = cf.Position.x + cf.Right.x * signedOff, wzp = cf.Position.z + cf.Right.z * signedOff;
                float macro = ValueNoise(wxp * 0.0052f + 3.7f, wzp * 0.0052f - 1.9f);
                float mid = ValueNoise(wxp * 0.019f - 6.3f, wzp * 0.019f + 2.4f);
                float steep = SmoothStepEdge(0.62f, 1.45f, slopeR);
                float highBand = SmoothStepEdge(8f, 50f, gy - cf.Position.y);
                float rockF = Mathf.Clamp01(steep * 0.80f + steep * highBand * 0.25f + steep * (mid - 0.5f) * 0.30f) * (1f - farT) * 0.88f;
                if (useGroundTex)
                {
                    float pr = Mathf.Lerp(0.94f + 0.09f * Mathf.Sin(sLabel * 0.047f + signedOff * 0.17f), 1f, farT);
                    float pb = Mathf.Lerp(0.95f + 0.08f * Mathf.Sin(sLabel * 0.031f - signedOff * 0.13f + 2.1f), 1f, farT);
                    var gc = new Color(variation * pr, variation, variation * pb);
                    float patch = SmoothStepEdge(0.34f, 0.66f, macro);
                    var tint = Color.Lerp(new Color(0.78f, 0.95f, 0.78f), new Color(1.12f, 1.04f, 0.84f), patch);
                    float mott = 0.93f + 0.14f * mid;
                    gc = new Color(
                        gc.r * Mathf.Lerp(tint.r * mott, 1f, farT),
                        gc.g * Mathf.Lerp(tint.g * mott, 1f, farT),
                        gc.b * Mathf.Lerp(tint.b * mott, 1f, farT));
                    var rockCol = Color.Lerp(new Color(0.57f, 0.52f, 0.45f), new Color(0.68f, 0.64f, 0.57f), mid);
                    gc = Color.Lerp(gc, rockCol, rockF);
                    gc = Color.Lerp(gc, new Color(0.74f, 0.62f, 0.48f), dirtF);
                    if (Profile.Def != null && Profile.Def.theme == "peaks")
                    {
                        Color mt = MeadowTint(wxp, wzp);
                        gc = new Color(gc.r * mt.r, gc.g * mt.g, gc.b * mt.b, gc.a);
                    }
                    return gc;
                }
                var c = baseGround * variation;
                c = Color.Lerp(c, new Color(0.45f, 0.42f, 0.38f), rockF);
                c = Color.Lerp(c, dirt, dirtF);
                if (Profile.Def != null && Profile.Def.theme == "peaks")
                {
                    Color mt = MeadowTint(wxp, wzp);
                    c = new Color(c.r * mt.r, c.g * mt.g, c.b * mt.b, c.a);
                }
                return c;
            }

            int n = Mathf.CeilToInt(RoadContinuationLen / 2f);
            for (int i = 0; i < n; i++)
            {
                float a0 = i * 2f, a1 = (i + 1) * 2f;
                var cf0 = ContinuationFrame(sEnd, forward, a0);
                var cf1 = ContinuationFrame(sEnd, forward, a1);
                float edge0 = cf0.HalfWidth * 1.16f, edge1 = cf1.HalfWidth * 1.16f;
                var offs0 = new List<float>();
                var offs1 = new List<float>();
                for (int k = 0; k < extras.Length; k++)
                {
                    float ex = extras[k] > 0f ? extras[k] * fsEnd : extras[k];
                    offs0.Add(-(edge0 + ex)); offs1.Add(-(edge1 + ex));
                }
                for (int k = extras.Length - 1; k >= 0; k--)
                {
                    float ex = extras[k] > 0f ? extras[k] * fsEnd : extras[k];
                    offs0.Add(edge0 + ex); offs1.Add(edge1 + ex);
                }
                float sl0 = sEnd + dirSign * a0, sl1 = sEnd + dirSign * a1;
                for (int j = 0; j < offs0.Count - 1; j++)
                {
                    QuadC(
                        TP(cf0, offs0[j], sl0), TP(cf1, offs1[j], sl1), TP(cf1, offs1[j + 1], sl1), TP(cf0, offs0[j + 1], sl0),
                        ColAt(cf0, offs0[j], sl0, edge0), ColAt(cf1, offs1[j], sl1, edge1), ColAt(cf1, offs1[j + 1], sl1, edge1), ColAt(cf0, offs0[j + 1], sl0, edge0),
                        UVAt(offs0[j], sl0), UVAt(offs1[j], sl1), UVAt(offs1[j + 1], sl1), UVAt(offs0[j + 1], sl0));
                }
            }
            var mesh = new Mesh { name = forward ? "TerrainContinuationB" : "TerrainContinuationA" };
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            if (uvs.Count == verts.Count) mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            var go = new GameObject(forward ? "TerrainContinuationB" : "TerrainContinuationA");
            go.transform.SetParent(Root.transform, false);
            go.tag = SurfaceTagForTheme(Profile.Def != null ? Profile.Def.theme : "");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var terrMat = Mat(Color.white, true);
            if (useGroundTex)
            {
                MatUtil.SetMainTex(terrMat, GroundTex());
                var rc = pal.Ground();
                float lum = (rc.r + rc.g + rc.b) / 3f;
                if (lum > 0.001f)
                    terrMat.color = new Color(Mathf.Clamp(rc.r / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.g / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.b / lum * 0.92f, 0f, 1.15f));
            }
            go.AddComponent<MeshRenderer>().sharedMaterial = terrMat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh; // drivable shoulder/cut
        }

        void BuildRoadContinuation(PaletteDef pal, float sEnd, bool forward)
        {
            var f = Profile.FrameAt(sEnd);
            Vector3 dir = forward ? f.ForwardXZ : -f.ForwardXZ;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();
            float hw = f.HalfWidth * 1.18f;
            var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>();
            int n = Mathf.CeilToInt(RoadContinuationLen / 3f);
            for (int i = 0; i <= n; i++)
            {
                float a = i * (RoadContinuationLen / n);
                var cf = ContinuationFrame(sEnd, forward, a);
                // Same cross-section as the last road station (bank eases to
                // flat over 12 m); +0.02 sits the asphalt on the terrain edge.
                Vector3 pl = cf.Position - cf.Right * hw;
                Vector3 pr = cf.Position + cf.Right * hw;
                float bank = hw * cf.BankSlope;
                pl.y += 0.02f + bank;
                pr.y += 0.02f - bank;
                v.Add(pl);
                v.Add(pr);
                float vv = a / 12f;
                uv.Add(new Vector2(0f, vv));
                uv.Add(new Vector2(1f, vv));
                if (i > 0)
                {
                    int a0 = (i - 1) * 2, b = a0 + 1, c2 = i * 2, d = c2 + 1;
                    t.Add(a0); t.Add(c2); t.Add(d);
                    t.Add(a0); t.Add(d); t.Add(b);
                }
            }
            var go = MeshObj(forward ? "RoadContinuationB" : "RoadContinuationA", v, t, RoadMaterial(pal), true);
            go.tag = "SurfaceDry";
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            if (mesh != null && uv.Count == v.Count) mesh.uv = uv.ToArray();
            BuildContinuationTerrain(pal, sEnd, forward);
        }

        void BuildKerbsAndLines(PaletteDef pal)
        {
            var vLine = new List<Vector3>(); var tLine = new List<int>();
            var vDash = new List<Vector3>(); var tDash = new List<int>();
            var vYellow = new List<Vector3>(); var tYellow = new List<int>();
            var vBike = new List<Vector3>(); var tBike = new List<int>();
            float clsNarrow = 0f, clsMedium = 0f, clsWide = 0f;
            var stations = RoadStations();
            for (int i = 0; i < stations.Count - 1; i++)
            {
                float s0 = stations[i], s1 = stations[i + 1];
                var f0 = Profile.FrameAt(s0);
                var f1 = Profile.FrameAt(s1);
                float segLen = s1 - s0;
                // Dashes: 4 m on / 4 m off by arc position (segments are
                // adaptive now, so the old fixed 2 m index pattern is gone).
                bool dashOn = ((s0 + s1) * 0.5f % 8f) < 4f;
                // (Red-white kerb strips removed: the concrete road surface now
                // spans the full width to 1.18xHalfWidth, plain edge like real roads.)
                // Edge lines: absolute 0.12 m bands inset 0.15-0.27 m from the
                // asphalt edge (real roads: ~0.12 m edge line inside the shoulder).
                {
                    float hw0 = f0.HalfWidth, hw1 = f1.HalfWidth;
                    float e0a = (hw0 - 0.27f) / hw0, e0b = (hw0 - 0.15f) / hw0;
                    float e1a = (hw1 - 0.27f) / hw1, e1b = (hw1 - 0.15f) / hw1;
                    Quad(vLine, tLine, P(f0, -e0a, 0.05f), P(f1, -e1a, 0.05f), P(f1, -e1b, 0.05f), P(f0, -e0b, 0.05f));
                    Quad(vLine, tLine, P(f0, e0b, 0.05f), P(f1, e1b, 0.05f), P(f1, e1a, 0.05f), P(f0, e0a, 0.05f));
                    // Diverse road classes by effective half-width (per segment,
                    // so one track can mix classes where the real road does):
                    //  narrow  hw < 5.0          : centre dashes only
                    //  medium  5.0 <= hw < 6.9   : + bike-lane divider lines (1.9 m from edge)
                    //  wide    hw >= 6.9         : double-yellow centre + dashed dividers at +-hw/2 (4 lanes)
                    // Thresholds are absolute metres: Malico's 9.7 m hairpin aprons
                    // stay "narrow" mountain road; Quirino mixes all three classes.
                    float hwAvg = 0.5f * (hw0 + hw1);
                    if (hwAvg >= 6.9f) clsWide += segLen;
                    else if (hwAvg >= 5.0f) clsMedium += segLen;
                    else clsNarrow += segLen;
                    if (hwAvg >= 6.9f)
                    {
                        Quad(vYellow, tYellow, P(f0, -0.24f / hw0, 0.055f), P(f1, -0.24f / hw1, 0.055f), P(f1, -0.10f / hw1, 0.055f), P(f0, -0.10f / hw0, 0.055f));
                        Quad(vYellow, tYellow, P(f0, 0.10f / hw0, 0.055f), P(f1, 0.10f / hw1, 0.055f), P(f1, 0.24f / hw1, 0.055f), P(f0, 0.24f / hw0, 0.055f));
                        if (dashOn)
                        {
                            Quad(vDash, tDash, P(f0, -0.5f, 0.05f), P(f1, -0.5f, 0.05f), P(f1, -0.5f + 0.12f / hw1, 0.05f), P(f0, -0.5f + 0.12f / hw0, 0.05f));
                            Quad(vDash, tDash, P(f0, 0.5f - 0.12f / hw0, 0.05f), P(f1, 0.5f - 0.12f / hw1, 0.05f), P(f1, 0.5f, 0.05f), P(f0, 0.5f, 0.05f));
                        }
                    }
                    else
                    {
                        if (dashOn)
                        {
                            float c0 = 0.09f / hw0, c1 = 0.09f / hw1;
                            Quad(vDash, tDash, P(f0, -c0, 0.05f), P(f1, -c1, 0.05f), P(f1, c1, 0.05f), P(f0, c0, 0.05f));
                        }
                        if (hwAvg >= 5.0f)
                        {
                            float b0 = (hw0 - 1.9f) / hw0, b1 = (hw1 - 1.9f) / hw1;
                            float bw0 = 0.06f / hw0, bw1 = 0.06f / hw1;
                            Quad(vBike, tBike, P(f0, -(b0 + bw0), 0.05f), P(f1, -(b1 + bw1), 0.05f), P(f1, -(b1 - bw1), 0.05f), P(f0, -(b0 - bw0), 0.05f));
                            Quad(vBike, tBike, P(f0, (b0 - bw0), 0.05f), P(f1, (b1 - bw1), 0.05f), P(f1, (b1 + bw1), 0.05f), P(f0, (b0 + bw0), 0.05f));
                        }
                    }
                }
            }
            var white = Mat(new Color(0.93f, 0.92f, 0.87f), true);
            MeshObj("EdgeLines", vLine, tLine, white, false);
            MeshObj("CentreDashes", vDash, tDash, white, false);
            if (vYellow.Count > 0) MeshObj("CentreYellow", vYellow, tYellow, Mat(new Color(0.85f, 0.62f, 0.15f), true), false);
            if (vBike.Count > 0) MeshObj("BikeLines", vBike, tBike, white, false);
            Debug.Log($"TrackBuilder: road classes on {Profile.Def?.id}: narrow {clsNarrow:0}m, medium(bike) {clsMedium:0}m, wide(4-lane) {clsWide:0}m");
        }

        // Guardrails on dangerous stretches: wherever the ground just past the
        // shoulder falls away from the road (the fill embankment of a mountain
        // bench, a cliff edge), a steel W-beam runs along the edge on posts.
        //
        // Collision follows the established fixes for racing-game barriers
        // (Unity/rFactor/kart-physics guidance):
        //  - ONE welded, watertight collider per continuous run - segmented
        //    colliders cause "ghost collisions" on the end face of the next
        //    box, which stop cars dead;
        //  - zero-friction material with a touch of bounce so the car slides;
        //  - the wall reaches below the road edge and above the beam so the
        //    bumper always meets a flat face, never an open rim;
        //  - the vehicle controller does NOT apply its wall ricochet to it
        //    (GuardRail marker), so tangential speed is never scrubbed.
        // Kept clear of the timing lines and the pit-lane side.
        void BuildRailings(TrackDef def)
        {
            var stations = RoadStations();
            if (stations.Count < 2) return;
            var group = new GameObject("Railings");
            group.transform.SetParent(Root.transform, false);
            var vCol = new List<Vector3>(); var tCol = new List<int>();
            var slide = new PhysicsMaterial("GuardRailSlide")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounciness = 0.08f,
                bounceCombine = PhysicsMaterialCombine.Maximum,
            };
            // Brushed steel W-beam guardrail material (CC0 ambientCG Metal009 color + normal).
            Material metalMat = MatUtil.Create(new Color(0.58f, 0.61f, 0.67f), 0.80f, 0.54f);
            metalMat.name = "GuardRailSteel"; metalMat.enableInstancing = true;
            if (metalMat.HasProperty("_Cull")) metalMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            var metalColorTex = Resources.Load<Texture2D>("Textures/railing_metal_color");
            if (metalColorTex != null)
            {
                metalColorTex.wrapMode = TextureWrapMode.Repeat; metalColorTex.anisoLevel = 8;
                MatUtil.SetMainTex(metalMat, metalColorTex);
            }
            var metalNormalTex = Resources.Load<Texture2D>("Textures/railing_metal_normal");
            if (metalNormalTex != null)
            {
                metalNormalTex.wrapMode = TextureWrapMode.Repeat; metalNormalTex.anisoLevel = 8;
                if (metalMat.HasProperty("_BumpMap")) metalMat.SetTexture("_BumpMap", metalNormalTex);
                if (metalMat.HasProperty("_BumpScale")) metalMat.SetFloat("_BumpScale", 0.9f);
                metalMat.EnableKeyword("_NORMALMAP");
            }
            _mats.Add(metalMat);
            var farMat = MatUtil.CreateLite(Color.white);
            farMat.name = "GuardRailFarMetal"; farMat.enableInstancing = true;
            if (farMat.HasProperty("_Cull")) farMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mats.Add(farMat);

            const float latBeyond = 0.35f; // road-facing crest sits just past the asphalt edge
            const float wallThick = 0.25f;
            const float colTop = 0.90f;
            const float beamHalf = 0.15f;      // 0.30 m tall W-beam
            const float beamDepth = 0.075f;    // corrugation depth
            const float lowerBeamY = 0.36f;    // lower beam 0.21..0.51 m
            const float upperBeamY = 0.72f;    // upper beam 0.57..0.87 m (double-rail guardrail)
            const float postTopY = 0.92f;
            const float postSpacing = 2.0f;
            const float postBehind = 0.15f;
            int railSegs = 0, barrierChunks = 0, postTotal = 0;

            // W-beam cross-section profile: two rounded crests toward the road
            // (t = +-0.5) and a central/edge valley further back (cos wave).
            int PN = 17;
            float[] pt = new float[PN], pdLat = new float[PN], pnOut = new float[PN], pnUp = new float[PN];
            for (int k = 0; k < PN; k++)
            {
                float t = -1f + 2f * k / (PN - 1);
                pt[k] = t * beamHalf;
                float wave = 0.5f * (1f + Mathf.Cos(2f * Mathf.PI * t));
                pdLat[k] = beamDepth * wave;
                float deriv = -beamDepth * Mathf.Sin(2f * Mathf.PI * t) * Mathf.PI;
                float nx = -beamHalf, ny = deriv;
                float nl = Mathf.Sqrt(nx * nx + ny * ny);
                pnOut[k] = nx / nl;
                pnUp[k] = ny / nl;
            }

            bool IsPitBlocked(int sideDir, float sm)
            {
                if (sideDir <= 0 || def.pits == null) return false;
                foreach (var pit in def.pits)
                    if (sm > pit.start - 15f && sm < pit.end + 15f) return true;
                return false;
            }

            void AddBox(List<Vector3> V, List<Vector3> N, List<Vector2> U, List<int> T,
                        Vector3 c, Vector3 ax, Vector3 ay, Vector3 az, float hx, float hy, float hz)
            {
                Vector3[] axes = { ax, ay, az };
                float[] hs = { hx, hy, hz };
                for (int f = 0; f < 6; f++)
                {
                    int ai = f >> 1;
                    float sign = (f & 1) == 0 ? 1f : -1f;
                    Vector3 normal = axes[ai] * sign;
                    int b0 = (ai + 1) % 3, b1 = (ai + 2) % 3;
                    Vector3 cf = c + normal * hs[ai];
                    Vector3 p0 = cf + axes[b0] * hs[b0] + axes[b1] * hs[b1];
                    Vector3 p1 = cf - axes[b0] * hs[b0] + axes[b1] * hs[b1];
                    Vector3 p2 = cf - axes[b0] * hs[b0] - axes[b1] * hs[b1];
                    Vector3 p3 = cf + axes[b0] * hs[b0] - axes[b1] * hs[b1];
                    int i = V.Count;
                    V.Add(p0); V.Add(p1); V.Add(p2); V.Add(p3);
                    for (int q = 0; q < 4; q++) N.Add(normal);
                    float su = hs[b0] * 1.4f, sv = hs[b1] * 1.4f;
                    U.Add(new Vector2(0f, 0f)); U.Add(new Vector2(su, 0f)); U.Add(new Vector2(su, sv)); U.Add(new Vector2(0f, sv));
                    T.Add(i); T.Add(i + 1); T.Add(i + 2);
                    T.Add(i); T.Add(i + 2); T.Add(i + 3);
                }
            }

            void BuildGuardRailVisual(float sA, float sB, int sideDir, float postAnchorS, bool includeStartBoundaryPost)
            {
                float len = Mathf.Max(sB - sA, 0.05f);
                var verts = new List<Vector3>(); var norms = new List<Vector3>();
                var uvs = new List<Vector2>(); var tris = new List<int>();
                // ---- twin W-beam rails: corrugated strip swept along the curved road edge ----
                int rSteps = Mathf.Max(2, Mathf.CeilToInt(len / 0.8f));
                float[] beamCenters = { lowerBeamY, upperBeamY };
                for (int b = 0; b < 2; b++)
                {
                    float bc = beamCenters[b];
                    int baseIdx = verts.Count;
                    for (int j = 0; j <= rSteps; j++)
                    {
                        float s = sA + len * j / rSteps;
                        var f = Profile.FrameAt(Profile.Wrap(s));
                        Vector3 outward = f.Right * sideDir;
                        float edge = f.HalfWidth * 1.18f;
                        float latFront = edge + latBeyond;
                        float yBase = f.Position.y - sideDir * edge * f.BankSlope - 0.035f;
                        float u = s * 0.9f;
                        for (int k = 0; k < PN; k++)
                        {
                            float lat = latFront + pdLat[k];
                            Vector3 pos = f.Position + outward * lat;
                            pos.y = yBase + bc + pt[k];
                            verts.Add(pos);
                            norms.Add((outward * pnOut[k] + Vector3.up * pnUp[k]).normalized);
                            uvs.Add(new Vector2(u, 0.1f + (k / (float)(PN - 1)) * 0.55f));
                        }
                    }
                    for (int j = 0; j < rSteps; j++)
                    {
                        int a0 = baseIdx + j * PN, b0 = a0 + PN;
                        for (int k = 0; k < PN - 1; k++)
                        {
                            int a = a0 + k, b1 = a0 + k + 1, c = b0 + k + 1, d = b0 + k;
                            tris.Add(a); tris.Add(b1); tris.Add(c);
                            tris.Add(a); tris.Add(c); tris.Add(d);
                        }
                    }
                }
                // ---- posts, base plates and anchor bolts on a run-anchored 2 m grid ----
                float firstPost = postAnchorS + 0.35f;
                int kStart = Mathf.Max(0, Mathf.CeilToInt((sA - 0.001f - firstPost) / postSpacing));
                for (int k = kStart; ; k++)
                {
                    float ps = firstPost + k * postSpacing;
                    if (ps > sB + 0.001f) break;
                    if (ps < sA - 0.001f) continue;
                    if (ps <= sA + 0.001f && !includeStartBoundaryPost) continue;
                    var f = Profile.FrameAt(Profile.Wrap(ps));
                    Vector3 outward = f.Right * sideDir;
                    Vector3 tang = f.ForwardXZ;
                    float edge = f.HalfWidth * 1.18f;
                    float yBase = f.Position.y - sideDir * edge * f.BankSlope - 0.035f;
                    float latPost = edge + latBeyond + postBehind;
                    Vector3 center = f.Position + outward * latPost;
                    center.y = yBase;
                    // base plate: 0.30 m along road x 0.26 m lateral x 0.03 m tall
                    AddBox(verts, norms, uvs, tris, center + Vector3.up * 0.015f, tang, outward, Vector3.up,
                           0.15f, 0.13f, 0.015f);
                    // square post: 0.09 x 0.08 m, up to postTopY
                    float postH = postTopY - 0.03f;
                    AddBox(verts, norms, uvs, tris, center + Vector3.up * (0.03f + postH * 0.5f), tang, outward, Vector3.up,
                           0.045f, 0.04f, postH * 0.5f);
                    // 4 anchor bolts on the base plate corners
                    for (int bi = 0; bi < 4; bi++)
                    {
                        float ot = ((bi & 1) == 0 ? -1f : 1f) * 0.10f;
                        float ol = ((bi & 2) == 0 ? -1f : 1f) * 0.085f;
                        Vector3 boltC = center + tang * ot + outward * ol + Vector3.up * 0.047f;
                        AddBox(verts, norms, uvs, tris, boltC, tang, outward, Vector3.up, 0.018f, 0.018f, 0.015f);
                    }
                    postTotal++;
                }

                Vector3 min = verts[0], max = verts[0];
                for (int i = 1; i < verts.Count; i++)
                {
                    Vector3 v = verts[i];
                    if (v.x < min.x) min.x = v.x; if (v.x > max.x) max.x = v.x;
                    if (v.y < min.y) min.y = v.y; if (v.y > max.y) max.y = v.y;
                    if (v.z < min.z) min.z = v.z; if (v.z > max.z) max.z = v.z;
                }
                Vector3 nCenter = (min + max) * 0.5f;
                for (int i = 0; i < verts.Count; i++) verts[i] -= nCenter;
                var nearMesh = new Mesh { name = "GuardRailNear" };
                if (verts.Count > 65000) nearMesh.indexFormat = IndexFormat.UInt32;
                nearMesh.SetVertices(verts);
                nearMesh.SetNormals(norms);
                nearMesh.SetUVs(0, uvs);
                nearMesh.SetTriangles(tris, 0);
                nearMesh.RecalculateTangents(); // for the brushed-steel normal map
                nearMesh.RecalculateBounds();

                // ---- far LOD: two cheap metal ribbons (lower + upper rail) + thin post quads ----
                int fSteps = Mathf.Max(1, Mathf.CeilToInt(len / 4f));
                float fStep = len / fSteps;
                var fv = new List<Vector3>(); var fn = new List<Vector3>(); var fc = new List<Color>(); var ft = new List<int>();
                Color beamBotC = new Color(0.34f, 0.37f, 0.41f, 1f);
                Color beamTopC = new Color(0.50f, 0.53f, 0.57f, 1f);
                Color postC = new Color(0.25f, 0.27f, 0.30f, 1f);
                float[] beamBottoms = { lowerBeamY - beamHalf, upperBeamY - beamHalf };
                float[] beamTops = { lowerBeamY + beamHalf, upperBeamY + beamHalf };
                for (int b = 0; b < 2; b++)
                {
                    int fb = fv.Count;
                    for (int j = 0; j <= fSteps; j++)
                    {
                        float s = sA + j * fStep;
                        var f = Profile.FrameAt(Profile.Wrap(s));
                        Vector3 outward = f.Right * sideDir;
                        float edge = f.HalfWidth * 1.18f;
                        float yBase = f.Position.y - sideDir * edge * f.BankSlope - 0.035f;
                        Vector3 pBase = f.Position + outward * (edge + latBeyond);
                        fv.Add(new Vector3(pBase.x, yBase + beamBottoms[b], pBase.z)); fn.Add(-outward); fc.Add(beamBotC);
                        fv.Add(new Vector3(pBase.x, yBase + beamTops[b], pBase.z)); fn.Add(-outward); fc.Add(beamTopC);
                    }
                    for (int j = 0; j < fSteps; j++)
                    {
                        int a = fb + j * 2, b2 = a + 2;
                        ft.Add(a); ft.Add(a + 1); ft.Add(b2 + 1);
                        ft.Add(a); ft.Add(b2 + 1); ft.Add(b2);
                    }
                }
                // far posts (thin vertical quads on the same post grid)
                for (int k = kStart; ; k++)
                {
                    float ps = firstPost + k * postSpacing;
                    if (ps > sB + 0.001f) break;
                    if (ps < sA - 0.001f) continue;
                    if (ps <= sA + 0.001f && !includeStartBoundaryPost) continue;
                    var f = Profile.FrameAt(Profile.Wrap(ps));
                    Vector3 outward = f.Right * sideDir;
                    Vector3 tang = f.ForwardXZ;
                    float edge = f.HalfWidth * 1.18f;
                    float yBase = f.Position.y - sideDir * edge * f.BankSlope - 0.035f;
                    Vector3 basePos = f.Position + outward * (edge + latBeyond + postBehind);
                    basePos.y = yBase;
                    Vector3 wv = tang * 0.05f;
                    int i0 = fv.Count;
                    fv.Add(basePos - wv); fv.Add(basePos + wv);
                    fv.Add(basePos + Vector3.up * postTopY + wv); fv.Add(basePos + Vector3.up * postTopY - wv);
                    for (int q = 0; q < 4; q++) { fn.Add(-outward); fc.Add(postC); }
                    ft.Add(i0); ft.Add(i0 + 1); ft.Add(i0 + 2);
                    ft.Add(i0); ft.Add(i0 + 2); ft.Add(i0 + 3);
                }
                Vector3 fmin = fv[0], fmax = fv[0];
                for (int i = 1; i < fv.Count; i++)
                {
                    Vector3 v = fv[i];
                    if (v.x < fmin.x) fmin.x = v.x; if (v.x > fmax.x) fmax.x = v.x;
                    if (v.y < fmin.y) fmin.y = v.y; if (v.y > fmax.y) fmax.y = v.y;
                    if (v.z < fmin.z) fmin.z = v.z; if (v.z > fmax.z) fmax.z = v.z;
                }
                Vector3 fCenter = (fmin + fmax) * 0.5f;
                for (int i = 0; i < fv.Count; i++) fv[i] -= fCenter;
                var farMesh = new Mesh { name = "GuardRailFar" };
                farMesh.SetVertices(fv);
                farMesh.SetNormals(fn);
                farMesh.SetColors(fc);
                farMesh.SetTriangles(ft, 0);
                farMesh.RecalculateBounds();

                var go = new GameObject("GuardRailChunk");
                go.transform.SetParent(group.transform, false);
                go.transform.position = nCenter;
                var nearGo = new GameObject("Near");
                nearGo.transform.SetParent(go.transform, false);
                nearGo.AddComponent<MeshFilter>().sharedMesh = nearMesh;
                var nr = nearGo.AddComponent<MeshRenderer>();
                nr.sharedMaterial = metalMat;
                nr.shadowCastingMode = ShadowCastingMode.Off;
                var farGo = new GameObject("Far");
                farGo.transform.SetParent(go.transform, false);
                farGo.transform.position = fCenter;
                farGo.AddComponent<MeshFilter>().sharedMesh = farMesh;
                var fr = farGo.AddComponent<MeshRenderer>();
                fr.sharedMaterial = farMat;
                fr.shadowCastingMode = ShadowCastingMode.Off;
                fr.enabled = false;
                var lod = go.AddComponent<RockChunkLod>();
                lod.nearRenderer = nr;
                lod.farRenderer = fr;
                lod.nearDist = 65f;
                lod.farDist = 100f;
                lod.showDist = 560f;
                lod.hideDist = 680f;
                barrierChunks++;
            }

            for (int side = -1; side <= 1; side += 2)
            {
                int n = stations.Count - 1;
                var danger = new bool[n];
                var guide = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    float s0 = stations[i], s1 = stations[i + 1];
                    float sm = 0.5f * (s0 + s1);
                    if (sm < 10f || sm > Profile.Length - 10f) continue;
                    if (IsPitBlocked(side, sm)) continue;
                    var f0 = Profile.FrameAt(s0);
                    var f1 = Profile.FrameAt(s1);
                    float e0 = f0.HalfWidth * 1.18f + latBeyond;
                    float e1 = f1.HalfWidth * 1.18f + latBeyond;
                    float drop0 = (f0.Position.y - side * e0 * f0.BankSlope) - TerrainHeightAt(f0, side * (e0 + 5f), s0);
                    float drop1 = (f1.Position.y - side * e1 * f1.BankSlope) - TerrainHeightAt(f1, side * (e1 + 5f), s1);
                    danger[i] = Mathf.Min(drop0, drop1) >= 2.2f;
                    if (sm >= 16f && sm <= Profile.Length - 16f)
                    {
                        float h1 = Profile.FrameAt(sm - 14f).HeadingRad * Mathf.Rad2Deg;
                        float h2 = Profile.FrameAt(sm + 14f).HeadingRad * Mathf.Rad2Deg;
                        float dh = Mathf.DeltaAngle(h1, h2);
                        if (Mathf.Abs(dh) >= 28f)
                        {
                            float outside = dh > 0f ? -1f : 1f;
                            if (Mathf.Abs(side - outside) < 0.5f) guide[i] = true;
                        }
                    }
                }
                int i0 = 0;
                while (i0 < n)
                {
                    if (!danger[i0] && !guide[i0]) { i0++; continue; }
                    int i1 = i0;
                    while (i1 + 1 < n && (danger[i1 + 1] || guide[i1 + 1])) i1++;
                    BuildRun(side, i0, i1);
                    i0 = i1 + 1;
                }
            }

            void BuildRun(int sideDir, int i0, int i1)
            {
                // ---- collision prism: welded verts shared across stations ----
                int baseIdx = vCol.Count;
                for (int j = i0; j <= i1 + 1; j++)
                {
                    var f = Profile.FrameAt(stations[j]);
                    float e = f.HalfWidth * 1.18f + latBeyond;
                    float o = e / f.HalfWidth;
                    float oB = (e + wallThick) / f.HalfWidth;
                    vCol.Add(P(f, sideDir * o, -1.2f));
                    vCol.Add(P(f, sideDir * o, colTop));
                    vCol.Add(P(f, sideDir * oB, colTop));
                    vCol.Add(P(f, sideDir * oB, -1.2f));
                }
                int segs = i1 - i0 + 1;
                for (int j = 0; j < segs; j++)
                {
                    int a = baseIdx + j * 4, b = a + 4;
                    IQuad(tCol, a + 0, b + 0, b + 1, a + 1);
                    IQuad(tCol, a + 1, b + 1, b + 2, a + 2);
                    IQuad(tCol, a + 2, b + 2, b + 3, a + 3);
                }
                int first = baseIdx, last = baseIdx + segs * 4;
                IQuad(tCol, first + 0, first + 1, first + 2, first + 3);
                IQuad(tCol, last + 0, last + 1, last + 2, last + 3);
                railSegs += segs;

                // ---- continuous curved W-beam visuals, split into <=34 m LOD chunks ----
                float postAnchor = stations[i0];
                int iv0 = i0;
                bool firstChunk = true;
                while (iv0 <= i1)
                {
                    int iv1 = iv0;
                    while (iv1 < i1 && stations[iv1 + 2] - stations[iv0] <= 34f) iv1++;
                    BuildGuardRailVisual(stations[iv0], stations[iv1 + 1], sideDir, postAnchor, firstChunk);
                    firstChunk = false;
                    iv0 = iv1 + 1;
                }
            }

            if (vCol.Count > 0)
            {
                var mesh = new Mesh { name = "GuardRailCollider" };
                mesh.SetVertices(vCol);
                mesh.SetTriangles(tCol, 0);
                var go = new GameObject("GuardRailCollider");
                go.transform.SetParent(Root.transform, false);
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.sharedMaterial = slide;
                go.AddComponent<GuardRail>();
            }
            if (railSegs > 0)
                Debug.Log($"TrackBuilder: railings on {def.id}: {railSegs} edge segments in {barrierChunks} connected curved W-beam guardrail chunks ({postTotal} posts)");
        }

        // Vertical band quad (b0 bottom, t0 top at station A; b1/t1 at B).
        static void Strip(List<Vector3> v, List<int> t, Vector3 b0, Vector3 t0, Vector3 b1, Vector3 t1)
        {
            int k = v.Count;
            v.Add(b0); v.Add(t0); v.Add(t1); v.Add(b1);
            t.Add(k); t.Add(k + 1); t.Add(k + 2);
            t.Add(k); t.Add(k + 2); t.Add(k + 3);
        }

        // Quad over already-welded vertex indices.
        static void IQuad(List<int> t, int a, int b, int c, int d)
        {
            t.Add(a); t.Add(b); t.Add(c);
            t.Add(a); t.Add(c); t.Add(d);
        }

        float GroundBaseY => Profile.MinY - 0.45f;

        static float TerrainNoise(float s, float off)
        {
            return Mathf.Sin(s * 0.045f + off * 0.11f) * 0.6f
                 + Mathf.Sin(s * 0.013f - off * 0.05f) * 1.1f
                 + Mathf.Sin((s + off) * 0.021f) * 0.8f;
        }

        /// <summary>Shaped roadside ground height: matches road elevation at the kerb,
        /// rolls gently mid-shoulder, and settles onto the shared ground field
        /// (BaseGroundY) at the ribbon's outer edge. Because that field follows
        /// the road elevation near the road, the roadside is one continuous
        /// cut/fill surface with no low/high steps, and it connects exactly to
        /// the distant ground mesh. Used by the terrain mesh and prop placement
        /// so nothing floats or sinks.</summary>
        // Ribbon reach scale by curvature: on tight bends the far terrain
        // columns would fan across the neighbouring leg/road if they kept
        // full width, so the falloff compresses toward the road there.
        public static float FarScale(float curv) // public for the editor road/ground audit
        {
            float c = Mathf.Clamp01((Mathf.Abs(curv) - 0.004f) / 0.022f);
            // Never compress below 70% reach (~24 m): the bench needs room to
            // blend into the far ground, and the ribbon must cover the base
            // grid's road-clearance band around neighbouring switchback arms
            // (otherwise tight bends drop straight from the kerb to that grid,
            // leaving a steep bank beside the road).
            return 1f - 0.30f * c;
        }

        // HLSL-style smoothstep (edge0..edge1 in world units). Note: Unity's
        // Mathf.SmoothStep(from, to, t) is different - t is a 0..1 factor.
        static float SmoothStepEdge(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        public float TerrainHeightAt(TrackFrame f, float signedOffset, float s)
        {
            if (_fmReady)
            {
                Vector3 wp = f.Position + f.Right * signedOffset;
                return FullMapHeightAt(wp.x, wp.z);
            }
            float edge = f.HalfWidth * 1.18f;
            float d = Mathf.Max(0f, Mathf.Abs(signedOffset) - edge);
            float reach = 34f * FarScale(f.Curvature); // ribbon's actual lateral reach
            float blendDist = Mathf.Max(reach, 0.5f); // outer column lands exactly on the ground field
            float t = Mathf.Clamp01(d / blendDist);
            float smooth = t * t * (3f - 2f * t);
            // Start from the banked road-edge height so road->shoulder is a
            // single smooth falloff with no step at the kerb line.
            float edgeSigned = Mathf.Clamp(signedOffset, -edge, edge);
            float edgeY = f.Position.y - edgeSigned * f.BankSlope;
            // Settle onto the shared ground field (same grid the distant
            // ground mesh draws, so the seam is exact) which itself follows
            // the road elevation near the road.
            Vector3 world = f.Position + f.Right * signedOffset;
            float farY = BaseGroundY(world);
            float y;
            if (_benchWall)
            {
                // Carve the same wall section as the ground grid, but at the
                // ribbon's fine lateral resolution so the rock face sits right
                // beside the kerb. Reference the shared grid (farY) rather
                // than the raw natural field: on switchbacks the grid is
                // pulled toward the neighbouring arm, and blending a wall
                // built from the raw natural field down to it produced a
                // berm-and-cliff right beside the road.
                y = BenchWallY(edgeY, farY, d, _cutSlope, _fillSlope, _cutWallWide);
                y = Mathf.Lerp(y, farY, smooth);
                // The ground grid releases its cut cone at 3-16 m while the
                // ribbon cone-clamps over the full reach, so uphill the grid
                // could sit ~2 m ABOVE the ribbon mid-band (grid poking
                // through the shoulder). Never let the ribbon fall below
                // the far grid: ride 3 cm over it mid-band, converging at
                // the outer edge (smooth=1 already equals farY there).
                if (y < farY) y = farY + 0.03f * (1f - smooth);
            }
            else
            {
                y = Mathf.Lerp(edgeY, farY, smooth);
                float mid = Mathf.Sin(t * Mathf.PI); // 0 at kerb and far edge, peak mid-shoulder
                // Gentle roll mid-shoulder (zero at both ends keeps the seam and
                // the kerb continuous).
                y += TerrainNoise(s, signedOffset) * mid * 0.12f;
            }
            // Never let the shoulder rise above a nearby road: on tight bends
            // fan triangles can land over the neighbouring arm of the same road.
            // Faded out at the far edge (smooth=1) so the ground seam stays exact.
            return ApplyRoadClearance(y, world, s, 1f - smooth);
        }

        // Ground cover should not sprout from the steep rock face of the bench
        // cut: sample the shaped surface just either side and reject slopes
        // above ~39 degrees (also keeps vegetation off stretched mesh chords).
        bool TooSteepForGroundCover(TrackFrame f, float lat, float s, float maxSlope = 0.8f)
        {
            float a = TerrainHeightAt(f, lat - 1.2f, s);
            float b = TerrainHeightAt(f, lat + 1.2f, s);
            return Mathf.Abs(b - a) > maxSlope * 2.4f;
        }

        // True on the uphill cut wall beside the road: the ground there climbs
        // steeply above the kerb line. Trees, rocks and props are kept off it
        // so the benched mountainside reads as a bare rock face.
        bool OnBenchWallSide(TrackFrame f, float lat, float s)
        {
            float edge = f.HalfWidth * 1.18f;
            float alat = Mathf.Abs(lat);
            if (alat < edge) return false;
            float rise = TerrainHeightAt(f, lat, s) - f.Position.y;
            if (rise < 1.2f) return false;
            if (alat < edge + 12f && rise > 2.2f) return true;
            return TooSteepForGroundCover(f, lat, s, 0.85f);
        }

        // Exact ground-cover height: on steep walls the analytic surface can
        // sit metres off the actual ribbon triangle (the mesh is a chord
        // between lateral columns), so ground cover is dropped onto the
        // terrain collider when it exists, picking the surface nearest the
        // analytic height (overlapping switchback arms are ignored).
        float GroundCoverY(TrackFrame f, float lat, float s)
        {
            float analytic = TerrainHeightAt(f, lat, s);
            if (_terrainCol == null) return analytic;
            Vector3 w = f.Position + f.Right * lat;
            var hits = Physics.RaycastAll(new Ray(new Vector3(w.x, analytic + 6f, w.z), Vector3.down), 12f);
            float best = analytic, bestDy = float.MaxValue;
            foreach (var hit in hits)
            {
                if (hit.collider != _terrainCol) continue;
                float dy = Mathf.Abs(hit.point.y - analytic);
                if (dy < bestDy) { bestDy = dy; best = hit.point.y; }
            }
            return best;
        }

        // Post-build grounding pass: drop every scenery root that hovers above
        // the real terrain collider surface onto it. The analytic height used at
        // placement time can be up to a couple of metres off the actual mesh
        // (the ribbon is a chord between lateral columns; the far ground is a 16
        // m grid), which read as objects floating beside the road. Objects on or
        // over the carriageway are never touched, and nothing is ever raised.
        void SnapSceneryToTerrain()
        {
            if (_terrainCol == null || Profile == null) return;
            var groundCol = GroundPlane != null ? GroundPlane.GetComponent<Collider>() : null;
            var groups = new[] { "Props", "PhilippineTrees", "VillageHouses", "TownBuildings",
                "ParkedVehicles", "StreetProps", "BananaPlants", "GasStations", "Landmarks", "Checkpoints" };
            int moved = 0;
            float maxDrop = 0f;
            string worst = "";
            bool OverRoad(Vector3 p)
            {
                float best = float.MaxValue; int bi = 0;
                for (int i = 0; i < Profile.Count; i += 2)
                {
                    var c = Profile.Points[i];
                    float dx = p.x - c.x, dz = p.z - c.z;
                    float d = dx * dx + dz * dz;
                    if (d < best) { best = d; bi = i; }
                }
                return Mathf.Sqrt(best) < Profile.HalfWidth[bi] * 1.30f + 0.6f;
            }
            foreach (var gname in groups)
            {
                var g = Root.transform.Find(gname);
                if (g == null) continue;
                foreach (Transform ch in g)
                {
                    if (!ch.gameObject.activeInHierarchy) continue;
                    var p = ch.position;
                    if (OverRoad(p)) continue;
                    var hits = Physics.RaycastAll(p + Vector3.up * 40f, Vector3.down, 100f, ~0, QueryTriggerInteraction.Ignore);
                    float surf = float.MinValue;
                    bool found = false;
                    foreach (var h in hits)
                    {
                        if (h.collider != _terrainCol && h.collider != groundCol) continue;
                        if (h.point.y > p.y + 0.5f) continue; // surface above the root: buried, leave it
                        if (h.point.y > surf) { surf = h.point.y; found = true; }
                    }
                    if (!found) continue;
                    float drop = p.y - surf;
                    if (drop < 0.15f || drop > 12f) continue; // touching/sunk or suspicious: leave (0.15: analytic-vs-mesh chord residuals of 0.15-0.45 m read as floating)
                    ch.position = new Vector3(p.x, surf + 0.02f, p.z);
                    moved++;
                    if (drop > maxDrop) { maxDrop = drop; worst = $"{gname}/{ch.name} at ({p.x:F0},{p.z:F0}) dropped {drop:F1}m"; }
                }
            }
            if (moved > 0) Debug.Log($"TrackBuilder: snapped {moved} floating scenery roots to terrain (max {maxDrop:0.0} m; worst {worst})");
        }

        // Lowers y so it stays under the banked asphalt of any *other* arm of
        // the road that happens to be nearby (inside of hairpins, where the
        // fanned shoulder can land on top of the neighbouring arm). The very
        // arm the terrain belongs to is excluded near its own s so the kerb
        // seam is never disturbed. Every term is continuous in world position
        // (min of continuous functions), so no steps appear along the road.
        float ApplyRoadClearance(float y, Vector3 world, float s, float fade)
        {
            if (Profile == null || Profile.Count == 0 || fade <= 0f) return y;
            int ci = Mathf.RoundToInt(Profile.Wrap(s) / Profile.Ds);
            float result = y;
            // +-60 m window; weights taper out toward the window edge so
            // nothing jumps when a sample enters the window.
            for (int k = -60; k <= 60; k++)
            {
                int idx = ((ci + k) % Profile.Count + Profile.Count) % Profile.Count;
                var cp = Profile.Points[idx];
                float dx = world.x - cp.x, dz = world.z - cp.z;
                float d2 = dx * dx + dz * dz;
                float rim = Profile.HalfWidth[idx] * 1.18f;
                if (d2 >= (rim + 2f) * (rim + 2f)) continue;
                float dist = Mathf.Sqrt(d2);
                float w = 1f - SmoothStepEdge(rim, rim + 2f, dist);           // full over asphalt+kerb
                w *= 1f - SmoothStepEdge(48f, 60f, Mathf.Abs(k));             // window taper
                w *= SmoothStepEdge(15f, 35f, Mathf.Abs(k));                  // exclude own arm near s
                w *= fade;
                if (w <= 0f) continue;
                float hd = Profile.Heading[idx];
                var right = new Vector3(Mathf.Cos(hd), 0f, -Mathf.Sin(hd));
                // Clamp at the kerb: never extrapolate the banked surface past
                // the road edge (that caused ~1 m errors at hairpins).
                float lat = Mathf.Clamp(Vector3.Dot(right, world - cp), -Profile.HalfWidth[idx], Profile.HalfWidth[idx]);
                float bank = Profile.Bank != null ? Profile.Bank[idx] : Mathf.Clamp(Profile.Curvature[idx] * 2f, -0.08f, 0.08f);
                float surf = cp.y - lat * bank;
                result = Mathf.Min(result, Mathf.Lerp(y, Mathf.Min(y, surf - 0.30f), w)); // matches the ground grid's minSurf-0.35 target (was -0.10: a ~0.25 m step where ribbon converges to grid on switchbacks)
            }
            return result;
        }

        // Phase 4 distant ridge ring: silhouette hills beyond the far-ground
        // grid so every direction ends in a hazy ridge line instead of flat
        // green running into the fog. Two rows (base buried below ground,
        // top at the ridge profile); vertex colours pre-blend toward the fog
        // colour and the Lite shader's distance fog (now ending at 1500 m)
        // does the rest. Display-only: no collider, no shadows.
        void BuildHorizonRidge(TrackDef def, PaletteDef pal)
        {
            float cx = (Profile.MinX + Profile.MaxX) * 0.5f;
            float cz = (Profile.MinZ + Profile.MaxZ) * 0.5f;
            float dx = Profile.MaxX - Profile.MinX, dz = Profile.MaxZ - Profile.MinZ;
            float radius = 0.5f * Mathf.Sqrt(dx * dx + dz * dz) + 960f;
            float seed = (def.propSeed % 628) * 0.01f;
            Color fog = pal.Fog();
            Color rockFog = Color.Lerp(new Color(0.52f, 0.50f, 0.46f), fog, 0.5f);
            float baseY = GroundBaseY - 80f;
            float ridgeH = def.theme == "peaks" ? 260f : 170f;

            // BuildRing: one jagged mountain silhouette ring; ridged-fBm adds
            // sharp crests on top of the broad sine profile so the skyline reads
            // as real layered ranges instead of smooth sine bumps.
            void BuildRing(string name, float radiusMul, float heightMul, float seedOff, Color topCol, Color botCol, Color crestCol, int seg)
            {
                var verts = new List<Vector3>();
                var cols = new List<Color>();
                var tris = new List<int>();
                float maxTop = GroundBaseY;
                float r = radius * radiusMul;
                for (int i = 0; i <= seg; i++)
                {
                    float th = i / (float)seg * Mathf.PI * 2f;
                    float sd = seed + seedOff;
                    float v = 0.42f + 0.26f * Mathf.Sin(th * 3f + sd) + 0.20f * Mathf.Sin(th * 7f + sd * 1.7f) + 0.12f * Mathf.Sin(th * 13f + sd * 2.3f);
                    float jag = RidgedFbm(Mathf.Cos(th) * 2.7f + sd * 1.3f, Mathf.Sin(th) * 2.7f - sd * 0.9f, 4);
                    v = Mathf.Clamp01(v + 0.34f * (jag - 0.35f));
                    float topY = GroundBaseY + v * (ridgeH * _horizonAmp * heightMul);
                    if (topY > maxTop) maxTop = topY;
                    var p = new Vector3(cx + Mathf.Cos(th) * r, 0f, cz + Mathf.Sin(th) * r);
                    verts.Add(new Vector3(p.x, baseY, p.z));
                    cols.Add(botCol);
                    verts.Add(new Vector3(p.x, topY, p.z));
                    cols.Add(Color.Lerp(topCol, crestCol, v * 0.6f));
                }
                for (int i = 0; i < seg; i++)
                {
                    int b0 = i * 2, t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
                    tris.Add(b0); tris.Add(b1); tris.Add(t1);
                    tris.Add(b0); tris.Add(t1); tris.Add(t0);
                }
                var mesh = new Mesh { name = name };
                mesh.indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.SetVertices(verts);
                mesh.SetColors(cols);
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals();
                var go = new GameObject(name);
                go.transform.SetParent(Root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var rend = go.AddComponent<MeshRenderer>();
                rend.sharedMaterial = Mat(Color.white, true);
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.receiveShadows = false;
                rend.lightProbeUsage = LightProbeUsage.Off;
                rend.reflectionProbeUsage = ReflectionProbeUsage.Off;
                Debug.Log($"TrackBuilder: {name} radius={r:0} maxTop={maxTop:0} amp={_horizonAmp}");
            }

            // Outer far range (mostly haze-blue) and a closer darker forested
            // ridge for layered aerial depth.
            Color outerTop = Color.Lerp(Color.Lerp(pal.Ground(), fog, 0.48f), fog, 0.34f) * 0.82f;
            BuildRing("HorizonRidge", 1f, 1f, 0f, outerTop, outerTop * 0.5f, Color.Lerp(rockFog, fog, 0.35f), 220);
            Color midTop = Color.Lerp(Color.Lerp(pal.Ground(), fog, 0.26f), fog, 0.16f) * 0.78f;
            BuildRing("HorizonRidgeMid", 0.66f, 0.58f, 2.7f, midTop, midTop * 0.55f, Color.Lerp(rockFog, fog, 0.20f), 180);
        }

        void BuildTerrain(TrackDef def, PaletteDef pal)
        {
            // Terrain starts slightly under the kerb band (1.16*HalfWidth) so the
            // two meshes overlap and no crack can open at the seam; the asphalt
            // ends at 1.0 and the kerb covers 1.0..1.18, so this never touches
            // the driving surface.
            float[] extras = { 34f, 29f, 24f, 16f, 10f, 6f, 3f, 2f, 1.2f, 0f }; // 29: halve outer-band chord error vs grid; 2: resolve the bench kink at BenchShoulder=2
            var verts = new List<Vector3>();
            var cols = new List<Color>();
            var uvs = new List<Vector2>();
            bool useGroundTex = GroundTex() != null;
            bool peaksTheme = def.theme == "peaks";
            var tris = new List<int>();
            Color baseGround = pal.Ground();
            Color dirt = baseGround * 0.62f;

            void QuadC(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Color c0, Color c1, Color c2, Color c3, Vector2 u0, Vector2 u1, Vector2 u2, Vector2 u3)
            {
                int b = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
                cols.Add(c0); cols.Add(c1); cols.Add(c2); cols.Add(c3);
                uvs.Add(u0); uvs.Add(u1); uvs.Add(u2); uvs.Add(u3);
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
            }
            Vector2 UVAt(float signedOff, float s) => new Vector2(signedOff / 9f, s / 9f); // 9 m ground-texture tile
            Vector3 TP(TrackFrame f, float signedOff, float s)
            {
                var p = f.Position + f.Right * signedOff;
                p.y = TerrainHeightAt(f, signedOff, s);
                // Tuck the mesh slightly below the kerb at the seam so bend
                // chords can never poke over the road surface (placement keeps
                // using TerrainHeightAt, so props are unaffected).
                float edge = f.HalfWidth * 1.18f;
                float dB = Mathf.Max(0f, Mathf.Abs(signedOff) - edge);
                p.y -= 0.06f * (1f - Mathf.Clamp01(dB / 2.5f));
                // Tuck the outer columns UNDER the far-ground grid over the
                // last 10 m of reach: the ribbon's outer verts sit exactly on
                // the analytic grid, but its 2 m-station triangles and the
                // grid's 10-16 m triangles triangulate the same surface
                // differently, so the ribbon edge could hover up to ~0.7 m
                // above the ground mesh along grid creases (measured
                // mesh-exact, worst on Malico's craggy grid). Burying the
                // edge overlaps the two surfaces - no crack, no floating
                // lip - while the analytic field (props) is unchanged and
                // columns inside 24 m past the kerb are untouched.
                float reach = 34f * FarScale(f.Curvature);
                float tuckT = Mathf.Clamp01((dB - (reach - 10f)) / 10f);
                if (tuckT > 0f) p.y -= 0.9f * tuckT * tuckT * (3f - 2f * tuckT);
                return p;
            }
            Color ColAt(TrackFrame f, float signedOff, float s, float edge, float reach)
            {
                float edgeDist = Mathf.Abs(signedOff);
                float variation = 0.82f + 0.18f * (0.5f + 0.5f * Mathf.Sin(s * 0.11f + signedOff * 0.23f));
                // Converge to the exact far-ground colour at the ribbon edge
                // so the terrain/ground seam disappears (reach-aware: on tight
                // bends the ribbon is short and must still converge).
                float dCol = Mathf.Max(0f, edgeDist - edge);
                float farT = Mathf.Clamp01((dCol - reach * 0.5f) / Mathf.Max(reach * 0.5f, 2f));
                farT = farT * farT * (3f - 2f * farT);
                variation = Mathf.Lerp(variation, 1f, farT);
                // Baked AO (computed once at build, free at runtime): contact
                // darkening just outside the kerb grounds the road into the
                // terrain, and ground below road height reads as a shaded
                // hollow. Converges to 1 with farT so the far-ground seam
                // stays invisible.
                float aoT = Mathf.Clamp01(dCol / 5f);
                float contact = Mathf.Lerp(0.80f, 1f, aoT * aoT * (3f - 2f * aoT));
                float gy = TerrainHeightAt(f, signedOff, s);
                float hollow = Mathf.Clamp01((f.Position.y - gy) / 7f);
                variation *= Mathf.Lerp(contact * (1f - 0.22f * hollow), 1f, farT);
                // Dirt shoulder tint near the kerb fading into the field.
                float dirtF = edgeDist < 10f ? 0.35f : edgeDist < 14f ? 0.15f : 0f;
                // Exposed-rock tint on steep faces (cut slopes beside mountain
                // roads read bare rock/earth, not grass), faded out by farT so
                // the far-ground seam (neutral white there) stays exact.
                float slopeR = Mathf.Abs(BaseGroundY(f.Position + f.Right * (signedOff + 6f)) - BaseGroundY(f.Position + f.Right * (signedOff - 6f))) / 12f;
                float wxp = f.Position.x + f.Right.x * signedOff, wzp = f.Position.z + f.Right.z * signedOff;
                float macro = ValueNoise(wxp * 0.0052f + 3.7f, wzp * 0.0052f - 1.9f); // forest/grass patches
                float mid = ValueNoise(wxp * 0.019f - 6.3f, wzp * 0.019f + 2.4f);    // rock breakup
                float steep = SmoothStepEdge(0.62f, 1.45f, slopeR);                    // matches _baseRock
                float highBand = SmoothStepEdge(8f, 50f, gy - f.Position.y);           // higher = rockier
                float rockF = Mathf.Clamp01(steep * 0.80f + steep * highBand * 0.25f + steep * (mid - 0.5f) * 0.30f) * (1f - farT) * 0.88f;
                if (useGroundTex)
                {
                    // Texture carries the colour: vertex colours become neutral
                    // variation (dirt-brown near the kerb), tint comes from material.
                    // Phase 8: chromatic patch variation (warm/cool drift) that
                    // converges to neutral with farT so the seam stays invisible.
                    float pr = Mathf.Lerp(0.94f + 0.09f * Mathf.Sin(s * 0.047f + signedOff * 0.17f), 1f, farT);
                    float pb = Mathf.Lerp(0.95f + 0.08f * Mathf.Sin(s * 0.031f - signedOff * 0.13f + 2.1f), 1f, farT);
                    var gc = new Color(variation * pr, variation, variation * pb);
                    // Forest (deep cool green) vs sun-dried grass (warm olive)
                    // macro patches + fine mottling, converging to neutral.
                    float patch = SmoothStepEdge(0.34f, 0.66f, macro);
                    var tint = Color.Lerp(new Color(0.78f, 0.95f, 0.78f), new Color(1.12f, 1.04f, 0.84f), patch);
                    float mott = 0.93f + 0.14f * mid;
                    gc = new Color(
                        gc.r * Mathf.Lerp(tint.r * mott, 1f, farT),
                        gc.g * Mathf.Lerp(tint.g * mott, 1f, farT),
                        gc.b * Mathf.Lerp(tint.b * mott, 1f, farT));
                    var rockCol = Color.Lerp(new Color(0.57f, 0.52f, 0.45f), new Color(0.68f, 0.64f, 0.57f), mid);
                    gc = Color.Lerp(gc, rockCol, rockF); // bare rock/earth on steep faces
                    gc = Color.Lerp(gc, new Color(0.74f, 0.62f, 0.48f), dirtF);
                    if (peaksTheme)
                    {
                        Color mt = MeadowTint(wxp, wzp);
                        gc = new Color(gc.r * mt.r, gc.g * mt.g, gc.b * mt.b, gc.a);
                    }
                    return gc;
                }
                var c = baseGround * variation;
                c = Color.Lerp(c, new Color(0.45f, 0.42f, 0.38f), rockF);
                c = Color.Lerp(c, dirt, dirtF);
                if (peaksTheme)
                {
                    Color mt = MeadowTint(wxp, wzp);
                    c = new Color(c.r * mt.r, c.g * mt.g, c.b * mt.b, c.a);
                }
                return c;
            }

            // 2 m steps match the road ribbon resolution so terrain chords track
            // the road's curvature/banking instead of cutting across it.
            int n = Mathf.CeilToInt(Profile.Length / 2f);
            for (int i = 0; i < n; i++)
            {
                float s0 = i * 2f, s1 = (i + 1) * 2f;
                var f0 = Profile.FrameAt(s0);
                var f1 = Profile.FrameAt(s1);
                // Start just under the kerb band (1.16) so the surfaces overlap.
                float edge0 = f0.HalfWidth * 1.16f, edge1 = f1.HalfWidth * 1.16f;
                // Columns must run strictly left->right so every triangle winds upward.
                // (The previous order flipped the left shoulder faces downward — no
                // collision from above there, and the car fell through to under the road.)
                var offs0 = new List<float>();
                var offs1 = new List<float>();
                // Far columns compressed on tight bends (FarScale) so the
                // ribbon never fans across the neighbouring leg/road.
                float fs0 = FarScale(f0.Curvature), fs1 = FarScale(f1.Curvature);
                float reach0 = 34f * fs0, reach1 = 34f * fs1;
                for (int k = 0; k < extras.Length; k++)
                {
                    float ex0 = extras[k] > 0f ? extras[k] * fs0 : extras[k];
                    float ex1 = extras[k] > 0f ? extras[k] * fs1 : extras[k];
                    offs0.Add(-(edge0 + ex0)); offs1.Add(-(edge1 + ex1));
                }
                for (int k = extras.Length - 1; k >= 0; k--)
                {
                    float ex0 = extras[k] > 0f ? extras[k] * fs0 : extras[k];
                    float ex1 = extras[k] > 0f ? extras[k] * fs1 : extras[k];
                    offs0.Add(edge0 + ex0); offs1.Add(edge1 + ex1);
                }
                for (int j = 0; j < offs0.Count - 1; j++)
                {
                    QuadC(
                        TP(f0, offs0[j], s0), TP(f1, offs1[j], s1), TP(f1, offs1[j + 1], s1), TP(f0, offs0[j + 1], s0),
                        ColAt(f0, offs0[j], s0, edge0, reach0), ColAt(f1, offs1[j], s1, edge1, reach1), ColAt(f1, offs1[j + 1], s1, edge1, reach1), ColAt(f0, offs0[j + 1], s0, edge0, reach0),
                        UVAt(offs0[j], s0), UVAt(offs1[j], s1), UVAt(offs1[j + 1], s1), UVAt(offs0[j + 1], s0));
                }
            }
            var mesh = new Mesh { name = "Terrain" };
            // The fine terrain ribbon has ~77k vertices on Malico; without a
            // 32-bit index buffer the tail of the track (finish approach)
            // wraps indices and leaves the ribbon missing under/next to the
            // road (ground grid ~1-2 m below the asphalt edge).
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            if (uvs.Count == verts.Count) mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            var go = new GameObject("Terrain");
            go.transform.SetParent(Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.tag = SurfaceTagForTheme(def.theme);
            // Textured ground (9 m tile) tinted by the palette hue like the road;
            // vertex colours carry neutral variation + dirt shoulder. Without
            // the texture, vertex colours are absolute palette colours instead.
            var terrMat = Mat(Color.white, true);
            if (useGroundTex)
            {
                MatUtil.SetMainTex(terrMat, GroundTex());
                var rc = pal.Ground();
                float lum = (rc.r + rc.g + rc.b) / 3f;
                if (lum > 0.001f)
                    terrMat.color = new Color(Mathf.Clamp(rc.r / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.g / lum * 0.92f, 0f, 1.15f), Mathf.Clamp(rc.b / lum * 0.92f, 0f, 1.15f));
            }
            go.AddComponent<MeshRenderer>().sharedMaterial = terrMat;
            _terrainCol = go.AddComponent<MeshCollider>();
            _terrainCol.sharedMesh = mesh; // drivable off-road surface
        }

        void BuildCheckpoints(TrackDef def, PaletteDef pal)
        {
            int count = Mathf.Clamp(Mathf.RoundToInt(Profile.Length / 425f), 3, 6);
            var poleMat = Mat(new Color(0.22f, 0.23f, 0.25f));
            var bannerMat = Mat(pal.Accent());
            var lineMat = Mat(Color.white);
            var flagMats = new[] { Mat(pal.Accent()), Mat(Color.white), Mat(pal.KerbA()) };
            var group = new GameObject("Checkpoints");
            group.transform.SetParent(Root.transform, false);
            // Pole clearance: centreline-offset poles can chord onto the asphalt
            // at bends — enforce Euclidean distance from the nearest centreline
            // point (any arm) before placing each pole.
            var cpSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < Profile.Length; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                cpSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            Vector3 ClearPole(Vector3 pos, float needBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                for (int iter = 0; iter < 4; iter++)
                {
                    int bi = 0; float best = float.MaxValue;
                    for (int i = 0; i < cpSamples.Count; i++)
                    {
                        var d = cpSamples[i].pos - pos; d.y = 0f;
                        float sq = d.sqrMagnitude;
                        if (sq < best) { best = sq; bi = i; }
                    }
                    var smp = cpSamples[bi];
                    nearFrame = smp.frame; nearS = smp.s;
                    float dist = Mathf.Sqrt(best);
                    float need = smp.hw + needBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            int lastCp = Profile.IsSprint ? count : count - 1; // sprint: finish line at B
            for (int i = 1; i <= lastCp; i++)
            {
                float s = Profile.Length * i / count;
                // Nudge the checkpoint to the flattest sample within +-30 m so
                // lines/gantries never straddle a hairpin apex (the old fixed
                // fractions landed Malico's exactly on its tightest apex).
                // Sprint finish at B stays exactly at Length.
                bool isSprintFinish = Profile.IsSprint && i == lastCp;
                if (!isSprintFinish)
                {
                    float bestS = s, bestC = float.MaxValue;
                    for (float ds2 = -30f; ds2 <= 30f; ds2 += 2f)
                    {
                        float cand = Profile.Wrap(s + ds2);
                        float ac = Mathf.Abs(Profile.FrameAt(cand).Curvature);
                        if (ac < bestC) { bestC = ac; bestS = cand; }
                    }
                    s = bestS;
                }
                var f = Profile.FrameAt(s);
                float yaw = f.HeadingRad * Mathf.Rad2Deg;
                // Full road frame orientation (pitch from grade, roll from
                // banking): a yaw-only flat cube floats/buries its ends by
                // ~0.4 m where the checkpoint sits on banked asphalt.
                var frameRot = Quaternion.LookRotation(f.Forward, Vector3.up + f.Right * f.BankSlope);
                // Ground line across the road marking the checkpoint.
                var line = GameObject.CreatePrimitive(PrimitiveType.Cube);
                line.name = $"Checkpoint{i}Line";
                line.transform.SetParent(group.transform, false);
                line.transform.position = f.Position + Vector3.up * 0.02f;
                line.transform.rotation = frameRot;
                line.transform.localScale = new Vector3(f.HalfWidth * 2.36f, 0.04f, 0.55f);
                line.GetComponent<MeshRenderer>().sharedMaterial = lineMat;
                var lc = line.GetComponent<Collider>(); if (lc != null) Destroy(lc);
                // Poles (collidable, bounce off them realistically) with a flag
                // on top each. Kept >=1.2 m beyond the edge (Euclidean, any arm):
                // a car hugging the kerb can never clip one invisibly, and a pole
                // can never hinder crossing the checkpoint/finish line.
                foreach (float side in new[] { -1f, 1f })
                {
                    var polePos = f.Position + f.Right * (side * (f.HalfWidth + 3.9f));
                    polePos = ClearPole(polePos, 3.9f, out var pf, out float ps);
                    polePos.y = TerrainHeightAt(pf, Vector3.Dot(pf.Right, polePos - pf.Position), ps);
                    var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    pole.name = $"Checkpoint{i}Pole";
                    pole.transform.SetParent(group.transform, false);
                    pole.transform.position = polePos + Vector3.up * 2.1f;
                    pole.transform.localScale = new Vector3(0.34f, 2.1f, 0.34f);
                    pole.GetComponent<MeshRenderer>().sharedMaterial = poleMat;
                    var flag = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    flag.name = $"Checkpoint{i}Flag";
                    flag.transform.SetParent(group.transform, false);
                    flag.transform.position = polePos + f.Right * (side * 0.55f) + Vector3.up * 3.95f;
                    flag.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    flag.transform.localScale = new Vector3(0.9f, 0.5f, 0.04f);
                    flag.GetComponent<MeshRenderer>().sharedMaterial = flagMats[i % 3];
                    var fc = flag.GetComponent<Collider>(); if (fc != null) Destroy(fc);
                }
                // Banner across the track.
                var banner = GameObject.CreatePrimitive(PrimitiveType.Cube);
                banner.name = $"Checkpoint{i}Banner";
                banner.transform.SetParent(group.transform, false);
                banner.transform.position = f.Position + Vector3.up * 4.15f;
                banner.transform.rotation = frameRot;
                banner.transform.localScale = new Vector3(f.HalfWidth * 2f + 8.6f, 0.55f, 0.18f);
                banner.GetComponent<MeshRenderer>().sharedMaterial = bannerMat;
                var bc = banner.GetComponent<Collider>(); if (bc != null) Destroy(bc);
                // Bunting flags hanging under the banner.
                int nFlags = Mathf.Max(5, Mathf.FloorToInt(f.HalfWidth * 2f / 1.1f));
                for (int k = 0; k < nFlags; k++)
                {
                    float off = -f.HalfWidth + 0.6f + k * 1.1f;
                    var bflag = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    bflag.name = $"Checkpoint{i}Bunting";
                    bflag.transform.SetParent(group.transform, false);
                    bflag.transform.position = f.Position + f.Right * off + Vector3.up * (3.55f - off * f.BankSlope);
                    float tilt = k % 2 == 0 ? 9f : -9f;
                    bflag.transform.rotation = Quaternion.Euler(0f, yaw, tilt);
                    bflag.transform.localScale = new Vector3(0.62f, 0.68f, 0.04f);
                    bflag.GetComponent<MeshRenderer>().sharedMaterial = flagMats[(k + i) % 3];
                    var fc2 = bflag.GetComponent<Collider>(); if (fc2 != null) Destroy(fc2);
                }
            }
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
            MeshObj("PitLane", v, t, Mat(new Color(0.28f, 0.28f, 0.3f), true), true).tag = "SurfaceDry";
        }

        void BuildStartLine(TrackDef def, PaletteDef pal)
        {
            var f = Profile.FrameAt(0f);
            float yaw = f.HeadingRad * Mathf.Rad2Deg;
            var frameRot = Quaternion.LookRotation(f.Forward, Vector3.up + f.Right * f.BankSlope);
            var rng = new System.Random(def.propSeed + 777);
            float R01() => (float)rng.NextDouble();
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
                    float offC = -f.HalfWidth + (c + 0.5f) * w;
                    var p = f.Position + f.Right * offC + f.ForwardXZ * ((r - 0.5f) * 1.1f);
                    cube.transform.position = p + Vector3.up * (0.02f - offC * f.BankSlope);
                    cube.transform.rotation = frameRot;
                    cube.transform.localScale = new Vector3(w * 0.96f, 0.05f, 1.05f);
                    cube.GetComponent<MeshRenderer>().sharedMaterial = (r + c) % 2 == 0 ? black : white;
                    var col = cube.GetComponent<Collider>(); if (col != null) Destroy(col);
                }
            // Gantry banner. Posts are pushed clear of the asphalt on any arm
            // (the start can sit near a bend whose inner leg runs close by).
            var postMat = Mat(new Color(0.25f, 0.26f, 0.28f));
            foreach (float side in new[] { -1f, 1f })
            {
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
                post.name = "GantryPost";
                post.transform.SetParent(Root.transform, false);
                var postPos = f.Position + f.Right * (side * (f.HalfWidth + 2.6f));
                for (int iter = 0; iter < 4; iter++)
                {
                    float bestD2 = float.MaxValue; int bestIdx = 0;
                    for (int pi = 0; pi < Profile.Count; pi++)
                    {
                        var cp2 = Profile.Points[pi];
                        float dx = postPos.x - cp2.x, dz = postPos.z - cp2.z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 < bestD2) { bestD2 = d2; bestIdx = pi; }
                    }
                    float need = Profile.HalfWidth[bestIdx] * 1.18f + 0.8f;
                    float dist = Mathf.Sqrt(bestD2);
                    if (dist >= need) break;
                    var away = postPos - Profile.Points[bestIdx]; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = f.Right * side;
                    postPos += away.normalized * (need - dist + 0.05f);
                }
                float postLat = Vector3.Dot(f.Right, postPos - f.Position);
                float postY = TerrainHeightAt(f, postLat, 0f);
                post.transform.position = new Vector3(postPos.x, postY + 2.6f, postPos.z);
                post.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                post.transform.localScale = new Vector3(0.35f, 5.2f, 0.35f);
                post.GetComponent<MeshRenderer>().sharedMaterial = postMat;
                var col = post.GetComponent<Collider>(); if (col != null) Destroy(col);
            }
            var banner = GameObject.CreatePrimitive(PrimitiveType.Cube);
            banner.name = "GantryBanner";
            banner.transform.SetParent(Root.transform, false);
            banner.transform.position = f.Position + Vector3.up * 5.1f;
            banner.transform.rotation = frameRot;
            banner.transform.localScale = new Vector3(f.HalfWidth * 2f + 5.8f, 0.9f, 0.3f);
            banner.GetComponent<MeshRenderer>().sharedMaterial = Mat(pal.Accent());
            var bcol = banner.GetComponent<Collider>(); if (bcol != null) Destroy(bcol);

            // Scenic road-end rockfall: the asphalt continues past the
            // timing lines (BuildRoadContinuation) and is closed off at the
            // far end by boulders, so the pass reads as a real mountain road
            // that runs into the hills but is blocked beyond the race.
            if (Profile.IsSprint)
            {
                var rockMat2 = Mat(new Color(0.52f, 0.44f, 0.36f));
                void EndRock(float s, bool forward, float along, float lat)
                {
                    var ef = Profile.FrameAt(Profile.Wrap(s));
                    Vector3 dir = forward ? ef.ForwardXZ : -ef.ForwardXZ;
                    dir.y = 0f;
                    if (dir.sqrMagnitude < 1e-6f) return;
                    dir.Normalize();
                    Vector3 right = new Vector3(dir.z, 0f, -dir.x);
                    float hw = ef.HalfWidth * 1.18f;
                    var pos = ef.Position + dir * along + right * (lat * hw);
                    float y = Mathf.Lerp(ef.Position.y + 0.02f, ContinuationY(s, forward, along) + 0.06f, SmoothStepEdge(0f, 12f, along));
                    float sy = 2.4f + R01() * 1.6f;
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    go.name = "RoadEndRock";
                    go.transform.SetParent(Root.transform, false);
                    go.transform.position = new Vector3(pos.x, y + sy * 0.42f, pos.z);
                    go.transform.rotation = Quaternion.Euler((R01() - 0.5f) * 16f, R01() * 360f, (R01() - 0.5f) * 16f);
                    go.transform.localScale = new Vector3(2.8f + R01() * 1.8f, sy, 2.8f + R01() * 1.8f);
                    go.GetComponent<MeshRenderer>().sharedMaterial = rockMat2;
                    go.AddComponent<MeshCollider>();
                    var push = go.AddComponent<RockPush>();
                    push.isBig = true;
                    push.massKg = 4000f;
                    push.pushThresholdMps = 6f;
                    push.radiusWorld = 2.2f;
                    push.contactDistance = 4.8f;
                }
                void Rockfall(float s, bool forward)
                {
                    float a = RoadContinuationLen - 4f;
                    for (int i = -2; i <= 2; i++) EndRock(s, forward, a, i * 0.5f);
                    for (int i = -1; i <= 1; i += 2) EndRock(s, forward, a - 6f, i * 0.75f);
                    EndRock(s, forward, a - 6f, 0f);
                    EndRock(s, forward, a - 1f, -1.3f);
                    EndRock(s, forward, a - 1f, 1.3f);
                }
                Rockfall(0f, false);          // behind the start line (A)
                Rockfall(Profile.Length, true); // past the finish line (B)
            }
        }

        void BuildProps(TrackDef def, PaletteDef pal)
        {
            // Dense roadside planting on the shaped terrain. Trunks and boulders keep
            // their colliders (you hit them); canopies and bushes are visual only.
            var rng = new System.Random(def.propSeed + 999);
            var bushMat = Mat(new Color(0.22f, 0.42f, 0.2f));
            var rockMat = Mat(new Color(0.55f, 0.44f, 0.36f));
            var group = new GameObject("Props");
            group.transform.SetParent(Root.transform, false);

            bool InPitLane(float s, float side, float extra)
            {
                if (side <= 0f || def.pits == null || def.pits.Length == 0) return false;
                var pit = def.pits[0];
                return s > pit.start - 25f && s < pit.end + 25f && extra < 8f;
            }
            Vector3 GroundPos(TrackFrame f, float side, float offAbs, float s, out float groundY)
            {
                groundY = TerrainHeightAt(f, side * offAbs, s);
                var p = f.Position + f.Right * (side * offAbs);
                p.y = groundY;
                return p;
            }

            // Keep the start line (s=0) and, on sprints, the finish line
            // (s=Length) free of props so the road isn't blocked where the
            // race begins/ends. Returns true if s is within the exclusion
            // zone of either line.
            bool NearStartFinish(float s)
            {
                const float zone = 22f; // metres either side of each line
                if (s < zone) return true;
                if (Profile.IsSprint && s > Profile.Length - zone) return true;
                return false;
            }

            // Euclidean clearance enforcement against the centreline curve.
            // A prop placed perpendicular at its own s can land far closer to
            // the *adjacent arm* of a tight bend than its lateral offset
            // suggests (the inside of the bend chords across), which put
            // trunks and rocks almost on the asphalt at apexes despite metres
            // of intended offset. Push each prop out until its true distance
            // to the curve clears the edge by the requested margin.
            var centreSamples = new List<(Vector3 pos, float hw, TrackFrame frame, float s)>();
            for (float qs = 0f; qs < Profile.Length; qs += 1f)
            {
                var qf = Profile.FrameAt(qs);
                centreSamples.Add((qf.Position, qf.HalfWidth, qf, qs));
            }
            // Local-window search around the placement s (samples are 1 m):
            // a global scan is O(track length) per prop and far too slow on
            // the 14 km Quirino loop. +-180 m covers bend chords/hairpins.
            Vector3 PushOut(Vector3 pos, float hintS, float minBeyondEdge, out TrackFrame nearFrame, out float nearS)
            {
                nearFrame = default; nearS = 0f;
                int hintIdx = Mathf.RoundToInt(Profile.Wrap(hintS)) % centreSamples.Count;
                for (int iter = 0; iter < 3; iter++)
                {
                    float best = float.MaxValue; int bi = hintIdx;
                    for (int k = -180; k <= 180; k++)
                    {
                        int i = ((hintIdx + k) % centreSamples.Count + centreSamples.Count) % centreSamples.Count;
                        var d = centreSamples[i].pos - pos; d.y = 0f;
                        float sq = d.sqrMagnitude;
                        if (sq < best) { best = sq; bi = i; }
                    }
                    var smp = centreSamples[bi];
                    nearFrame = smp.frame; nearS = smp.s;
                    float dist = Mathf.Sqrt(best);
                    float need = smp.hw + minBeyondEdge;
                    if (dist >= need) break;
                    Vector3 away = pos - smp.pos; away.y = 0f;
                    if (away.sqrMagnitude < 1e-4f) away = smp.frame.Right;
                    pos += away.normalized * (need - dist);
                }
                return pos;
            }
            float AdjustedY(Vector3 pos, TrackFrame f, float s)
            {
                return TerrainHeightAt(f, Vector3.Dot(f.Right, pos - f.Position), s);
            }

            // Roadside pine rows/checkpoint/corner shortcut trees. On Malico all
            // trees are replaced by the attached Low-poly Nature Pack species
            // (pine / cypress / columnar / broadleaf / dead trees), keeping the
            // same placement, TreeFall triggers and rock deconfliction.
            bool malicoNature = def.id == "malico";
            NatureSpecies nPine = null, nCypress = null, nColumnar = null, nBroadleaf = null, nDead = null, nBigDead = null;
            Material natureTreeMat = null;
            if (malicoNature)
            {
                NaturePackFactory.Ensure();
                nPine = NaturePackFactory.Get("pine");
                nCypress = NaturePackFactory.Get("cypress");
                nColumnar = NaturePackFactory.Get("columnar");
                nBroadleaf = NaturePackFactory.Get("broadleaf");
                nDead = NaturePackFactory.Get("dead");
                nBigDead = NaturePackFactory.Get("bigdead");
                natureTreeMat = NaturePackFactory.Mat();
            }
            var pineVariants = malicoNature ? null : PineTreeFactory.GetVariants();
            int pineCount = 0;
            var pinePositions = new List<Vector3>(); // for rock deconfliction below
            int pineCap = Mathf.Max(480, Mathf.RoundToInt(Profile.Length / 5f)); // scales with track length (480 on short tracks)

            float R01() => (float)rng.NextDouble();

            void AddPine(float s, float side, float extra, float treeScale)
            {
                if (pineCount >= pineCap) return;
                if (NearStartFinish(s)) return;
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                float offAbs = f.HalfWidth * 1.18f + extra;
                if (InPitLane(sw, side, offAbs - f.HalfWidth)) return;
                var pos = GroundPos(f, side, offAbs, sw, out float gy);
                // Bend chords can pull the true road clearance well below the
                // intended offset — enforce it in Euclidean terms. 6.4 m past
                // the edge keeps the trunk trigger (<=0.45 m wide) plus a
                // kerb-hugging car's side (~0.9 m) well clear of the asphalt,
                // with generous run-off room at corner apexes.
                pos = PushOut(pos, sw, 6.4f, out var nf, out float ns);
                pos.y = AdjustedY(pos, nf, ns);
                // Keep off the bare cut wall of the benched mountainside.
                if (OnBenchWallSide(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns)) return;
                pinePositions.Add(pos);
                if (malicoNature)
                {
                    float roll = R01();
                    NatureSpecies sp = roll < 0.40f ? nPine : roll < 0.62f ? nCypress : roll < 0.88f ? nColumnar
                                     : roll < 0.96f ? nBroadleaf : roll < 0.99f ? nDead : nBigDead;
                    if (sp == null) return;
                    float sf = Mathf.Clamp(treeScale * 0.72f, 0.55f, 1.0f) * (0.92f + R01() * 0.16f);
                    if (sp == nBroadleaf) sf *= 0.88f; // wide canopy: keep clear of the road view
                    float stretch = 0.94f + R01() * 0.14f;
                    var ntree = new GameObject("NaturePackTree");
                    ntree.transform.SetParent(group.transform, false);
                    ntree.transform.position = pos - Vector3.up * 0.22f;
                    ntree.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                    ntree.transform.localScale = new Vector3(sf, sf * stretch, sf);
                    ntree.AddComponent<MeshFilter>().sharedMesh = sp.Detail;
                    var nrend = ntree.AddComponent<MeshRenderer>();
                    nrend.sharedMaterial = natureTreeMat;
                    nrend.shadowCastingMode = ShadowCastingMode.On;
                    var ncol = new GameObject("TrunkTrigger");
                    ncol.transform.SetParent(ntree.transform, false);
                    ncol.transform.localPosition = Vector3.up * 1.0f;
                    var ntrig = ncol.AddComponent<CapsuleCollider>();
                    ntrig.isTrigger = true;
                    ntrig.radius = 0.42f;
                    ntrig.height = 3.0f;
                    ntrig.center = new Vector3(0f, 0.25f, 0f);
                    var nfall = ncol.AddComponent<TreeFall>();
                    nfall.treeHeight = sp.Height * sf * stretch;
                    pineCount++;
                    return;
                }
                var variant = pineVariants[rng.Next(pineVariants.Length)];
                var treeRoot = new GameObject("PineTree");
                treeRoot.transform.SetParent(group.transform, false);
                treeRoot.transform.position = pos - Vector3.up * 0.30f; // sunk into mesh: analytic height vs mesh interpolation can differ ~0.2m
                treeRoot.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                float scaleY = treeScale * (0.92f + R01() * 0.16f);
                treeRoot.transform.localScale = new Vector3(treeScale, scaleY, treeScale);
                foreach (var part in variant.Parts)
                {
                    var partGo = new GameObject("PinePart");
                    partGo.transform.SetParent(treeRoot.transform, false);
                    partGo.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                    var rend = partGo.AddComponent<MeshRenderer>();
                    rend.sharedMaterials = part.Materials;
                    rend.shadowCastingMode = ShadowCastingMode.On; // cascades cull casters beyond 170 m; low-poly tris are cheap
                }
                var colGo = new GameObject("TrunkTrigger");
                colGo.transform.SetParent(treeRoot.transform, false);
                colGo.transform.localPosition = Vector3.up * 1.0f;
                // Trigger ONLY — no solid trunk collider: trees are pass-through
                // (the car can never get stuck on a trunk), TreeFall topples the
                // tree and sheds 15 mph on a firm hit. Radius 0.36 local
                // (~0.35-0.55 m at tree scales) reads as trunk contact without
                // a wide invisible zone — earlier 0.5 read as hitting thin air
                // beside the visible trunk.
                var trig = colGo.AddComponent<CapsuleCollider>();
                trig.isTrigger = true;
                trig.radius = 0.36f;
                trig.height = 2.8f;
                trig.center = new Vector3(0f, 0.2f, 0f);
                var fall = colGo.AddComponent<TreeFall>();
                fall.treeHeight = variant.Height * scaleY;
                pineCount++;
            }

            // 1) Continuous roadside rows, alternating sides (~10-13 m per side
            //    on short tracks; step scales up on long tracks so the cap
            //    covers the whole lap instead of running out part-way).
            float rowStep = Mathf.Max(6.3f, Profile.Length / 900f);
            float sCursor = 4f; int rowIndex = 0;
            while (sCursor < Profile.Length - 4f)
            {
                float side = rowIndex % 2 == 0 ? -1f : 1f;
                AddPine(sCursor, side, 4.2f + R01() * 3.2f, 0.85f + R01() * 0.55f);
                sCursor += rowStep * (0.82f + R01() * 0.36f);
                rowIndex++;
            }

            // 2) Checkpoint clusters: dense rows flanking each gate so cutting
            //    around the poles or across the inside meets trunks.
            int cpCount = Mathf.Max(Mathf.Clamp(Mathf.RoundToInt(Profile.Length / 425f), 3, 6), Mathf.Clamp(Mathf.RoundToInt(Profile.Length / 1100f), 0, 14));
            for (int ci = 1; ci < cpCount; ci++)
            {
                float sc = Profile.Length * ci / cpCount;
                for (float ds = -20f; ds <= 20f; ds += 3.1f + R01() * 1.2f)
                    foreach (float side in new[] { -1f, 1f })
                        AddPine(sc + ds, side, 4.4f + R01() * 4.2f, 0.85f + R01() * 0.6f);
            }

            // 3) Corner clusters on bends (heading change over ±12 m): apex cutting
            //    is the classic shortcut — plant both sides of the bend.
            for (float s = 18f; s < Profile.Length - 18f; s += 9f)
            {
                float h1 = Profile.FrameAt(s - 12f).HeadingRad * Mathf.Rad2Deg;
                float h2 = Profile.FrameAt(s + 12f).HeadingRad * Mathf.Rad2Deg;
                if (Mathf.Abs(Mathf.DeltaAngle(h1, h2)) < 20f) continue;
                for (float ds = -8f; ds <= 8f; ds += 3.6f + R01())
                    foreach (float side in new[] { -1f, 1f })
                        AddPine(s + ds, side, 4.2f + R01() * 4.6f, 0.85f + R01() * 0.6f);
            }

            // 4) Background scatter for depth (sparser, larger, farther out).
            int scatterCount = Mathf.Clamp(Mathf.RoundToInt(Profile.Length / 55f), 55, 260);
            for (int i = 0; i < scatterCount; i++)
            {
                float side = i % 2 == 0 ? -1f : 1f;
                AddPine(R01() * Profile.Length, side, 8f + Mathf.Pow(R01(), 1.3f) * 38f, 0.95f + R01() * 0.65f);
            }
            Debug.Log(malicoNature
                ? $"TrackBuilder: planted {pineCount} nature-pack trees along {def.name} ({Profile.Length:0} m)"
                : $"TrackBuilder: planted {pineCount} pines along {def.name} ({Profile.Length:0} m)");

            // Pushable rocks (low-poly rock set): small ones line the road edge
            // (easy to shove, 10 mph shed per hit); big ones block the shortcut
            // lines at checkpoint gates and corner insides (very heavy: budge
            // slowly under a shove, shed speed by momentum share, but a car
            // can always grind one along). All rocks slide when shoved and
            // respawn once the player is far away (RockPush).
            var rockVariants = RockFactory.GetVariants();
            if (rockVariants != null && rockVariants.Length > 0)
            {
                int placedRocks = 0;
                int rockCap = Mathf.Max(420, Mathf.RoundToInt(Profile.Length / 16f)); // scales with track length

                void AddRock(float s, float side, float extra, float targetH, bool big)
                {
                    if (placedRocks >= rockCap) return;
                    if (NearStartFinish(s)) return;
                    targetH *= 0.8f; // all rocks 20% smaller (small/medium/large)
                    // Deconflict with pines (especially big rocks): retry a few
                    // metres along the track before giving up.
                    float clearance = big ? 3.4f : 1.6f; // keep rock/trunk colliders from layering into one passable zone
                    float sw = 0f, offAbs = 0f;
                    Vector3 pos = default;
                    bool placed = false;
                    for (int attempt = 0; attempt < 3 && !placed; attempt++)
                    {
                        sw = Profile.Wrap(s + attempt * 2.7f);
                        var f = Profile.FrameAt(sw);
                        offAbs = f.HalfWidth * 1.18f + extra;
                        if (InPitLane(sw, side, offAbs - f.HalfWidth)) return;
                        pos = GroundPos(f, side, offAbs, sw, out float gy);
                        // Same bend-chord clearance as the pines: big rocks
                        // (radius up to ~1.8 m) get a wider margin so their
                        // surface still clears the edge at apexes.
                        pos = PushOut(pos, sw, big ? 6.8f : 5.6f, out var nf, out float ns);
                        pos.y = AdjustedY(pos, nf, ns);
                        // Keep off the bare cut wall of the benched mountainside.
                        if (OnBenchWallSide(nf, Vector3.Dot(nf.Right, pos - nf.Position), ns)) continue;
                        placed = true;
                        foreach (var pp in pinePositions)
                        {
                            float dx = pos.x - pp.x, dz = pos.z - pp.z;
                            if (dx * dx + dz * dz < clearance * clearance) { placed = false; break; }
                        }
                    }
                    if (!placed) return;
                    var variant = rockVariants[rng.Next(rockVariants.Length)];
                    float sc = targetH / Mathf.Max(variant.Height, 0.01f);
                    var go = new GameObject(big ? "BigRock" : "Rock");
                    go.transform.SetParent(group.transform, false);
                    go.transform.position = pos - Vector3.up * (0.16f * targetH + 0.12f);
                    go.transform.rotation = Quaternion.Euler(0f, R01() * 360f, 0f);
                    go.transform.localScale = Vector3.one * sc;
                    go.AddComponent<MeshFilter>().sharedMesh = variant.Mesh;
                    var rend = go.AddComponent<MeshRenderer>();
                    rend.sharedMaterials = variant.Materials;
                    rend.shadowCastingMode = ShadowCastingMode.On;
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = variant.Mesh;
                    // Solid core sphere matched to the rock's bulk: guarantees
                    // bumper contact for every rock (mesh concavities and
                    // sub-chassis-height rocks otherwise let the car roll
                    // through/over them with no collision at all).
                    var core = go.AddComponent<SphereCollider>();
                    core.radius = variant.Width * 0.5f;
                    core.center = new Vector3(0f, variant.Height * 0.45f, 0f);
                    // No trigger sphere: solid mesh contact + the continuous
                    // drag check handle hits (triggers here caused phantom
                    // slowdowns while still on the asphalt).
                    var push = go.AddComponent<RockPush>();
                    push.isBig = big;
                    // Weight from size: ellipsoid volume of the scaled rock
                    // at rock density (2600 kg/m3, 45% fill for irregular mesh),
                    // so push resistance grows with the rock's actual bulk.
                    float wWorld = variant.Width * sc;
                    float rockVolume = (4f / 3f) * Mathf.PI * (wWorld * 0.5f) * (wWorld * 0.5f) * (targetH * 0.5f);
                    push.massKg = Mathf.Max(8f, 2600f * rockVolume * 0.45f);
                    // FX/slowdown registration needs a real approach speed
                    // (measured pre-solver via relativeVelocity in RockPush);
                    // slower contact still shoves via drag/creep, so every
                    // rock is pushable — the old hard speed gates made big
                    // rocks feel unhittable/unpushable at normal ram speeds.
                    push.pushThresholdMps = big ? 4f : 2.5f;
                    push.radiusWorld = variant.Width * sc * 0.5f;
                    push.contactDistance = push.radiusWorld + 2.6f;
                    placedRocks++;
                }

                // Small rocks close to the road edge, alternating sides.
                // Step scales on long tracks so the cap covers the whole lap.
                float rockStep = Mathf.Max(9f, Profile.Length / 500f);
                float rs = 5f; int rIdx = 0;
                while (rs < Profile.Length - 5f)
                {
                    float side = rIdx % 2 == 0 ? -1f : 1f;
                    AddRock(rs, side, 2.4f + R01() * 1.4f, 0.5f + R01() * 0.55f, false);
                    rs += rockStep * (0.72f + R01() * 0.55f);
                    rIdx++;
                }

                // Big boulders on the shortcut lines: flanking checkpoint gates…
                for (int ci = 1; ci < cpCount; ci++)
                {
                    float scp = Profile.Length * ci / cpCount;
                    for (int k = 0; k < 6; k++)
                    {
                        float side = R01() < 0.5f ? -1f : 1f;
                        AddRock(scp - 18f + R01() * 36f, side, 2.8f + R01() * 5.5f, 1.15f + R01() * 0.75f, true);
                    }
                }

                // …and on corner insides/outsides where apex cutting happens.
                for (float s = 18f; s < Profile.Length - 18f; s += 9f)
                {
                    float h1 = Profile.FrameAt(s - 12f).HeadingRad * Mathf.Rad2Deg;
                    float h2 = Profile.FrameAt(s + 12f).HeadingRad * Mathf.Rad2Deg;
                    if (Mathf.Abs(Mathf.DeltaAngle(h1, h2)) < 20f) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        float side = R01() < 0.5f ? -1f : 1f;
                        AddRock(s - 8f + R01() * 16f, side, 2.8f + R01() * 4.8f, 1.15f + R01() * 0.7f, true);
                    }
                }
                Debug.Log($"TrackBuilder: placed {placedRocks} pushable rocks along {def.name}");
            }
            else
            {
                // Fallback: plain sphere boulders (rock model unavailable).
                int rockCount = def.theme == "canyon" ? 70 : 50;
                for (int i = 0; i < rockCount; i++)
                {
                    float s = (float)rng.NextDouble() * Profile.Length;
                    if (NearStartFinish(s)) continue;
                    float side = i % 2 == 0 ? 1f : -1f;
                    var f = Profile.FrameAt(s);
                    float extra = 2.5f + Mathf.Pow((float)rng.NextDouble(), 1.3f) * 45f;
                    if (InPitLane(s, side, extra)) continue;
                    float offAbs = f.HalfWidth * 1.18f + extra;
                    if (OnBenchWallSide(f, side * offAbs, s)) continue;
                    var pos = GroundPos(f, side, offAbs, s, out float gy);
                    float sc = (def.theme == "canyon" ? 1.1f : 0.8f) + (float)rng.NextDouble() * 2.2f;
                    var rock = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    rock.name = "Rock"; // collider kept: solid boulder
                    rock.transform.SetParent(group.transform, false);
                    rock.transform.position = pos + Vector3.up * (sc * 0.30f);
                    rock.transform.rotation = Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f);
                    rock.transform.localScale = new Vector3(sc * 1.6f, sc * 0.85f, sc * 1.2f);
                    rock.GetComponent<MeshRenderer>().sharedMaterial = rockMat;
                }
            }

            // Bushes close to the road edge (visual only, drive-through).
            for (int i = 0; i < 60; i++)
            {
                float s = (float)rng.NextDouble() * Profile.Length;
                if (NearStartFinish(s)) continue;
                float side = i % 2 == 0 ? -1f : 1f;
                var f = Profile.FrameAt(s);
                float extra = 1.2f + (float)rng.NextDouble() * 7f;
                if (InPitLane(s, side, extra)) continue;
                float offAbs = f.HalfWidth * 1.18f + extra;
                if (OnBenchWallSide(f, side * offAbs, s)) continue;
                var pos = GroundPos(f, side, offAbs, s, out float gy);
                float bsc = 0.7f + (float)rng.NextDouble() * 0.8f;
                var bush = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                bush.name = "Bush";
                bush.transform.SetParent(group.transform, false);
                bush.transform.position = pos + Vector3.up * (0.35f * bsc);
                bush.transform.localScale = new Vector3(1.1f, 0.75f, 1.1f) * bsc;
                bush.GetComponent<MeshRenderer>().sharedMaterial = bushMat;
                var bc = bush.GetComponent<Collider>(); if (bc != null) Destroy(bc);
            }
        }

        // ------------------------------------------------------------------
        // Stylized mountain rocks (PolyOne Free Stylized Rock pack)
        // 11 low-poly rock meshes sharing one atlas texture. They are merged
        // into a handful of world-chunked combined meshes with per-rock
        // vertex tints (Karera/Lite does texture * vertex colour + cheap
        // lambert/shadow/fog) so the whole mountain range gets rocky slopes,
        // ridges and boulder fields with very few draw calls and zero
        // per-object physics. Visual-only: nothing here blocks the car.
        // ------------------------------------------------------------------
        static Mesh[] _stylizedRockMeshes;
        static bool _stylizedRocksTried;

        static Mesh[] StylizedRockMeshes()
        {
            if (_stylizedRocksTried) return _stylizedRockMeshes;
            _stylizedRocksTried = true;
            var list = new List<Mesh>();
            for (int i = 1; i <= 11; i++)
            {
                var prefab = Resources.Load<GameObject>($"Models/Props/stylized-rock-{i:00}");
                if (prefab == null) continue;
                var mf = prefab.GetComponentInChildren<MeshFilter>(true);
                if (mf != null && mf.sharedMesh != null) list.Add(mf.sharedMesh);
            }
            _stylizedRockMeshes = list.ToArray();
            return _stylizedRockMeshes;
        }

        static Texture2D _mountainRockTex;
        static bool _mountainRockTexTried;

        static Texture2D MountainRockTex()
        {
            if (_mountainRockTexTried) return _mountainRockTex;
            _mountainRockTexTried = true;
            _mountainRockTex = Resources.Load<Texture2D>("Textures/stylized_rock_color");
            if (_mountainRockTex != null)
            {
                _mountainRockTex.wrapMode = TextureWrapMode.Clamp; // UV atlas: clamp avoids edge bleed
                _mountainRockTex.filterMode = FilterMode.Trilinear;
                _mountainRockTex.anisoLevel = 8; // crisp rock detail at grazing distances
                _mountainRockTex.mipMapBias = -0.35f; // keep far rocks sharp instead of mushy
            }
            return _mountainRockTex;
        }

        class RockChunkBuilder
        {
            public readonly List<Vector3> verts = new List<Vector3>();
            public readonly List<Vector3> normals = new List<Vector3>();
            public readonly List<Vector2> uvs = new List<Vector2>();
            public readonly List<Color> cols = new List<Color>();
            public readonly List<int> tris = new List<int>();
            public int count;
        }

        class RockChunkPair
        {
            public readonly RockChunkBuilder near = new RockChunkBuilder(); // all rocks
            public readonly RockChunkBuilder far = new RockChunkBuilder();  // large rocks only (>= 5 m)
        }

        void BuildMountainRocks(TrackDef def)
        {
            _mountainRockDiscs.Clear();
            var meshes = StylizedRockMeshes();
            if (meshes == null || meshes.Length < 11)
            {
                Debug.LogWarning($"TrackBuilder: stylized rock meshes missing ({(meshes != null ? meshes.Length : 0)}/11)");
                return;
            }
            bool peaks = def.theme == "peaks";
            bool canyon = def.theme == "canyon";
            var rng = new System.Random(def.propSeed + 90210);
            float R01() => (float)rng.NextDouble();

            // Shared material: lightweight textured diffuse (texture + vertex
            // tint, sun + shadow + fog), tracked in _mats for ReleaseTrack.
            var mat = MatUtil.CreateLite(Color.white);
            mat.name = "StylizedMountainRock";
            mat.SetColor("_Color", new Color(0.97f, 0.94f, 0.89f, 1f));
            if (mat.HasProperty("_FillLight")) mat.SetFloat("_FillLight", 0.30f);
            var tex = MountainRockTex();
            if (tex != null) MatUtil.SetMainTex(mat, tex);
            _mats.Add(mat);

            // Source mesh data cached once (avoids per-rock mesh array allocs).
            int nv = meshes.Length;
            var mVerts = new Vector3[nv][];
            var mNormals = new Vector3[nv][];
            var mUvs = new Vector2[nv][];
            var mTris = new int[nv][];
            var mSizes = new Vector3[nv];
            var mCenters = new Vector3[nv];
            var mExtents = new Vector3[nv];
            var mMinY = new float[nv];
            var mMaxY = new float[nv];
            for (int i = 0; i < nv; i++)
            {
                var m = meshes[i];
                mVerts[i] = m.vertices;
                mNormals[i] = m.normals;
                mUvs[i] = m.uv;
                mTris[i] = m.triangles;
                var b = m.bounds;
                mSizes[i] = b.size;
                mCenters[i] = b.center;
                mExtents[i] = b.extents;
                mMinY[i] = b.center.y - b.extents.y;
                mMaxY[i] = b.center.y + b.extents.y;
            }

            // Road centreline samples for exact clearance (ribbon reach is
            // 34 m at most, plus kerb, so rocks stay well outside that).
            var roadPts = new List<Vector2>();
            int rStride = Mathf.Max(1, Profile.Count / 1200);
            for (int i = 0; i < Profile.Count; i += rStride)
                roadPts.Add(new Vector2(Profile.Points[i].x, Profile.Points[i].z));
            if (Profile.IsSprint)
            {
                // Keep boulders clear of the scenic continuation roads too.
                for (int e = 0; e < 2; e++)
                {
                    float sEnd = e == 0 ? 0f : Profile.Length;
                    bool fwd = e == 1;
                    for (float a = 4f; a <= RoadContinuationLen + 0.01f; a += 6f)
                    {
                        var cf = ContinuationFrame(sEnd, fwd, a);
                        roadPts.Add(new Vector2(cf.Position.x, cf.Position.z));
                    }
                }
            }

            // Scenery-road centreline samples (capped) for side-street clearance.
            var sceneryPts = new List<Vector2>();
            if (_sceneryRoadPts.Count > 0)
            {
                int sStride = Mathf.Max(1, _sceneryRoadPts.Count / 900);
                for (int i = 0; i < _sceneryRoadPts.Count; i += sStride)
                    sceneryPts.Add(new Vector2(_sceneryRoadPts[i].x, _sceneryRoadPts[i].z));
            }

            float avgRoadY = 0f;
            int ySamples = 0;
            for (int i = 0; i < Profile.Count; i += 4) { avgRoadY += Profile.Points[i].y; ySamples++; }
            avgRoadY /= Mathf.Max(1, ySamples);

            float gx0 = _baseOrigin.x + 20f, gx1 = _baseOrigin.x + (_baseNX - 1) * _baseCell - 20f;
            float gz0 = _baseOrigin.z + 20f, gz1 = _baseOrigin.z + (_baseNZ - 1) * _baseCell - 20f;
            // Spatial chunks sized to ~7x7 cells over the map (tens of draw
            // calls total instead of hundreds; each chunk still frustum- and
            // distance-culled).
            float mapSpan = Mathf.Max((_baseNX - 1) * _baseCell, (_baseNZ - 1) * _baseCell);
            float chunkSize = Mathf.Max(180f, mapSpan / (peaks ? 7f : 6f));
            var chunks = new Dictionary<long, RockChunkPair>();
            var placed = new List<Vector4>(); // x, z, footprint radius, kind
            int placedCount = 0, placedTris = 0, placedFarTris = 0;
            int maxRocks = peaks ? 4200 : 2000;

            float NearDist(List<Vector2> pts, float x, float z)
            {
                float best = float.MaxValue;
                for (int i = 0; i < pts.Count; i++)
                {
                    float dx = pts[i].x - x, dz = pts[i].y - z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < best) best = d2;
                }
                return Mathf.Sqrt(best);
            }

            float GroundSlope(Vector3 p, out Vector3 normal)
            {
                const float e = 2.5f;
                float hl = BaseGroundY(new Vector3(p.x - e, 0f, p.z));
                float hr = BaseGroundY(new Vector3(p.x + e, 0f, p.z));
                float hd = BaseGroundY(new Vector3(p.x, 0f, p.z - e));
                float hu = BaseGroundY(new Vector3(p.x, 0f, p.z + e));
                float dx = (hr - hl) / (2f * e), dz = (hu - hd) / (2f * e);
                normal = new Vector3(-dx, 1f, -dz).normalized;
                return Mathf.Sqrt(dx * dx + dz * dz);
            }

            // Rock variant pools (indices into stylized-rock-01..11).
            // 03=detailed flat slab (1438 tris), 04=detailed block (600),
            // 05=tall block (316), 02=round boulder (206), 01=flat boulder (212),
            // 09=spire (68), 07/06/08/11/10=low-poly boulders/shards (36-56)
            // - scaled huge these cover big mountain areas for almost no tris.
            // Larger / far-visible rocks lean on the sculpted meshes (01-05,
            // 09) so distant mountains stay detailed and readable; the tiny
            // 36-68 tri shapes are kept mostly for small near scatter.
            int[] massiveV = { 2, 3, 4, 6, 5, 1, 0 };
            float[] massiveW = { 0.11f, 0.16f, 0.14f, 0.16f, 0.14f, 0.14f, 0.15f };
            int[] mediumV = { 6, 5, 7, 8, 10, 0, 1, 4, 3 };
            float[] mediumW = { 0.23f, 0.18f, 0.12f, 0.11f, 0.07f, 0.10f, 0.07f, 0.07f, 0.05f };
            int[] satV = { 6, 5, 7, 8, 10, 0, 1, 3, 4 };
            float[] satW = { 0.20f, 0.16f, 0.12f, 0.12f, 0.06f, 0.12f, 0.09f, 0.05f, 0.08f };
            int[] smallV = { 6, 7, 10, 9, 5, 0, 1, 8 };
            float[] smallW = { 0.16f, 0.16f, 0.16f, 0.14f, 0.10f, 0.10f, 0.10f, 0.08f };

            int Pick(int[] variants, float[] weights)
            {
                float total = 0f;
                for (int i = 0; i < weights.Length; i++) total += weights[i];
                float r = R01() * total;
                for (int i = 0; i < variants.Length; i++)
                {
                    r -= weights[i];
                    if (r <= 0f) return variants[i];
                }
                return variants[variants.Length - 1];
            }

            Color RockTint()
            {
                float b = 0.93f + R01() * 0.07f;
                float r = R01();
                Color c;
                if (r < 0.34f) c = new Color(0.99f, 0.94f, 0.88f);       // warm limestone
                else if (r < 0.60f) c = new Color(0.93f, 0.93f, 0.93f);  // neutral grey
                else if (r < 0.78f) c = new Color(0.84f, 0.89f, 0.95f);  // cool slate
                else if (r < 0.90f) c = new Color(0.99f, 0.90f, 0.79f);  // sun-warmed tan
                else c = new Color(0.84f, 0.92f, 0.81f);                 // mossy rock
                return new Color(c.r * b, c.g * b, c.b * b, 1f);
            }

            void AppendRock(RockChunkBuilder cb, int variant, Matrix4x4 M, Matrix4x4 nM, Color tint)
            {
                var sv = mVerts[variant]; var sn = mNormals[variant];
                var su = mUvs[variant]; var st = mTris[variant];
                int baseIndex = cb.verts.Count;
                float y0 = mMinY[variant], yInv = 1f / Mathf.Max(mMaxY[variant] - y0, 1e-4f);
                for (int i = 0; i < sv.Length; i++)
                {
                    Vector3 v = sv[i];
                    cb.verts.Add(M.MultiplyPoint3x4(v));
                    Vector3 nn = i < sn.Length ? nM.MultiplyVector(sn[i]) : Vector3.up;
                    float mag = nn.magnitude;
                    cb.normals.Add(mag > 1e-5f ? nn / mag : Vector3.up);
                    cb.uvs.Add(i < su.Length ? su[i] : Vector2.zero);
                    // Bake soft vertical AO into vertex colour (darker base,
                    // bright top): grounds rocks on slopes and gives distant
                    // silhouettes more depth at zero runtime cost.
                    float hN = Mathf.Clamp01((v.y - y0) * yInv);
                    float grad = 0.72f + 0.28f * (hN * hN * (3f - 2f * hN));
                    cb.cols.Add(new Color(tint.r * grad, tint.g * grad, tint.b * grad, 1f));
                }
                for (int i = 0; i < st.Length; i++) cb.tris.Add(baseIndex + st[i]);
            }

            bool PlaceRock(float x, float z, float targetH, int[] pool, float[] weights, int kind,
                           float embedMin, float embedMax, bool spacing, float spacingMul,
                           out float outH, out float outR)
            {
                outH = 0f; outR = 0f;
                if (placedCount >= maxRocks) return false;
                if (x < gx0 || x > gx1 || z < gz0 || z > gz1) return false;
                int variant = Pick(pool, weights);
                Vector3 bs = mSizes[variant];
                float s = targetH / Mathf.Max(bs.y, 0.02f);
                float wx = 0.86f + R01() * 0.34f, wz = 0.86f + R01() * 0.34f;
                float sx = s * wx, sy = s, sz = s * wz;
                // Cap max horizontal extent by tier (huge slabs still cover
                // big areas but cannot swallow the road corridor).
                float cap = peaks ? (kind == 2 ? 50f : kind == 1 ? 28f : 10f)
                                  : (kind == 2 ? 26f : kind == 1 ? 15f : 7f);
                float horiz = Mathf.Max(bs.x * sx, bs.z * sz);
                if (horiz > cap) { float f = cap / horiz; sx *= f; sy *= f; sz *= f; }
                float H = bs.y * sy;
                float footR = 0.5f * Mathf.Max(bs.x * sx, bs.z * sz);

                // Keep well off the road ribbon (max reach 34 m + kerb).
                float baseClear = peaks ? 40f : 45f;
                if (NearDist(roadPts, x, z) < baseClear + footR) return false;
                if (sceneryPts.Count > 0 && NearDist(sceneryPts, x, z) < 18f + footR * 0.85f) return false;

                if (spacing)
                {
                    for (int i = 0; i < placed.Count; i++)
                    {
                        var pq = placed[i];
                        float dx = pq.x - x, dz = pq.y - z;
                        float minD = (pq.z + footR) * spacingMul;
                        if (dx * dx + dz * dz < minD * minD) return false;
                    }
                }

                Vector3 p = new Vector3(x, 0f, z);
                Vector3 nrm;
                GroundSlope(p, out nrm);
                float gC = BaseGroundY(p);
                // Sample the downhill ground around the footprint so big rocks
                // on steep slopes are embedded into the hillside (no floating
                // downhill gaps) instead of resting only on the centre point.
                float gr = footR * 0.42f;
                float gmin = gC;
                gmin = Mathf.Min(gmin, BaseGroundY(new Vector3(x + gr, 0f, z)));
                gmin = Mathf.Min(gmin, BaseGroundY(new Vector3(x - gr, 0f, z)));
                gmin = Mathf.Min(gmin, BaseGroundY(new Vector3(x, 0f, z + gr)));
                gmin = Mathf.Min(gmin, BaseGroundY(new Vector3(x, 0f, z - gr)));
                float drop = Mathf.Max(0f, gC - gmin);
                float embed = Mathf.Lerp(embedMin, embedMax, R01());
                float bottomY = gC - embed * H - 0.40f * Mathf.Min(drop, H * 0.75f);

                float yaw = R01() * 360f;
                Vector3 upTarget = Vector3.Slerp(Vector3.up, nrm, 0.5f);
                Quaternion q = Quaternion.FromToRotation(Vector3.up, upTarget)
                               * Quaternion.Euler(0f, yaw, 0f)
                               * Quaternion.Euler((R01() - 0.5f) * 10f, 0f, (R01() - 0.5f) * 10f);
                // Lowest point of the transformed native bounds:
                // pos.y = bottomY - minYt puts that point exactly at bottomY.
                Vector3 bc = mCenters[variant], be = mExtents[variant];
                float minYt = float.MaxValue;
                for (int ix = -1; ix <= 1; ix += 2)
                for (int iy = -1; iy <= 1; iy += 2)
                for (int iz = -1; iz <= 1; iz += 2)
                {
                    Vector3 corner = new Vector3(bc.x + ix * be.x, bc.y + iy * be.y, bc.z + iz * be.z);
                    Vector3 cs = new Vector3(corner.x * sx, corner.y * sy, corner.z * sz);
                    float yy = (q * cs).y;
                    if (yy < minYt) minYt = yy;
                }
                Vector3 pos = new Vector3(x, bottomY - minYt, z);
                Matrix4x4 M = Matrix4x4.TRS(pos, q, new Vector3(sx, sy, sz));
                Matrix4x4 nM = Matrix4x4.TRS(Vector3.zero, q, new Vector3(1f / sx, 1f / sy, 1f / sz));

                int ci = Mathf.FloorToInt((x - _baseOrigin.x) / chunkSize);
                int cj = Mathf.FloorToInt((z - _baseOrigin.z) / chunkSize);
                long key = ((long)(ci + 10000) << 32) | (uint)(cj + 10000);
                if (!chunks.TryGetValue(key, out var pair)) { pair = new RockChunkPair(); chunks[key] = pair; }
                Color tint = RockTint();
                AppendRock(pair.near, variant, M, nM, tint);
                pair.near.count++;
                int triCount = mTris[variant].Length / 3;
                placedTris += triCount;
                // Far mesh keeps the big boulders (>= 5 m) that actually read
                // from a distance; tiny scatter is near-only detail.
                if (H >= 5f)
                {
                    AppendRock(pair.far, variant, M, nM, tint);
                    pair.far.count++;
                    placedFarTris += triCount;
                }
                placedCount++;
                placed.Add(new Vector4(x, z, footR, kind));
                _mountainRockDiscs.Add(new Vector4(x, z, footR, kind));
                outH = H; outR = footR;
                return true;
            }

            // Weighted mountain-site sampler: prefers steep/rocky cells,
            // higher elevations and clustered outcrop noise bands, and
            // concentrates rocks in the mountain flanks visible beside the
            // route (40-430 m from the road) instead of the far grid margin.
            float maxRoadDist = peaks ? 430f : 480f;
            bool FindSite(float minSlope, float rockThreshold, float highBias,
                          float clusterFreq, float patchFreq, out float x, out float z)
            {
                x = z = 0f;
                for (int t = 0; t < 22; t++)
                {
                    float px = _baseOrigin.x + Mathf.Lerp(0.03f, 0.97f, R01()) * (_baseNX - 1) * _baseCell;
                    float pz = _baseOrigin.z + Mathf.Lerp(0.03f, 0.97f, R01()) * (_baseNZ - 1) * _baseCell;
                    if (px < gx0 || px > gx1 || pz < gz0 || pz > gz1) continue;
                    int ix = Mathf.Clamp(Mathf.FloorToInt((px - _baseOrigin.x) / _baseCell), 0, _baseNX - 1);
                    int iz = Mathf.Clamp(Mathf.FloorToInt((pz - _baseOrigin.z) / _baseCell), 0, _baseNZ - 1);
                    int gi = iz * _baseNX + ix;
                    float rocky = _baseRock != null ? _baseRock[gi] : 0f;
                    // Grid nearest-road distance: reject the road corridor and
                    // the far map margin; exact Euclidean check happens in
                    // PlaceRock.
                    float nd = _baseNear != null ? _baseNear[gi] : 48f;
                    if (nd < 24f || nd > maxRoadDist) continue;
                    Vector3 p = new Vector3(px, 0f, pz);
                    Vector3 nrm;
                    float slope = GroundSlope(p, out nrm);
                    if (slope < minSlope && rocky < rockThreshold) continue;
                    float gy = BaseGroundY(p);
                    float high = SmoothStepEdge(6f, 70f, gy - avgRoadY);
                    float clus = ValueNoise(px * clusterFreq + 13.7f, pz * clusterFreq - 7.9f);
                    float patch = ValueNoise(px * patchFreq - 5.1f, pz * patchFreq + 3.3f);
                    float rockW = Mathf.Clamp01(slope * 0.75f + rocky * 0.75f);
                    // Full density on the near flanks, fading toward the band edge.
                    float prox = 1f - 0.78f * SmoothStepEdge(maxRoadDist * 0.45f, maxRoadDist, nd);
                    float w = (0.28f + 0.72f * SmoothStepEdge(0.40f, 0.66f, clus))
                            * (0.42f + 0.58f * SmoothStepEdge(0.36f, 0.68f, patch))
                            * (0.42f + 0.58f * rockW)
                            * Mathf.Lerp(1f, 0.35f + 0.65f * high, highBias)
                            * prox;
                    if (R01() > w) continue;
                    x = px; z = pz;
                    return true;
                }
                return false;
            }

            // 1) Massive anchor boulders: giant outcrops on steep or rocky
            //    slopes, mostly on the high flanks and ridges.
            int anchorTarget = peaks ? 520 : 140;
            float anchorHMin = peaks ? 11f : 5.5f, anchorHMax = peaks ? 30f : 15f;
            for (int n = 0; n < anchorTarget; n++)
            {
                for (int attempt = 0; attempt < 55; attempt++)
                {
                    if (!FindSite(0.26f, 0.18f, 0.46f, 0.016f, 0.0048f, out float cx, out float cz)) continue;
                    float th = Mathf.Lerp(anchorHMin, anchorHMax, Mathf.Pow(R01(), 1.7f));
                    if (!PlaceRock(cx, cz, th, massiveV, massiveW, 2, 0.20f, 0.32f, true, 0.62f,
                                   out float ah, out float ar)) continue;
                    // Satellite boulders clustered around the anchor so each
                    // outcrop reads as a natural boulder field covering area.
                    int satellites = 3 + (R01() < 0.40f ? 1 : 0);
                    for (int sp = 0; sp < satellites; sp++)
                    {
                        for (int sa = 0; sa < 8; sa++)
                        {
                            float ang = R01() * Mathf.PI * 2f;
                            float dist = Mathf.Min(ar * (0.45f + R01() * 1.20f), 32f);
                            float sx2 = cx + Mathf.Cos(ang) * dist, sz2 = cz + Mathf.Sin(ang) * dist;
                            float sth = Mathf.Clamp(ah * (0.38f + R01() * 0.34f), 3.5f, peaks ? 16f : 8f);
                            if (PlaceRock(sx2, sz2, sth, satV, satW, 1, 0.14f, 0.26f, false, 0f,
                                          out _, out _)) break;
                        }
                    }
                    break;
                }
            }

            // 2) Medium boulders scattered across the flanks.
            int mediumTarget = peaks ? 680 : 420;
            for (int n = 0; n < mediumTarget; n++)
            {
                for (int attempt = 0; attempt < 45; attempt++)
                {
                    if (!FindSite(0.13f, 0.05f, 0.28f, 0.020f, 0.0055f, out float cx, out float cz)) continue;
                    float th = Mathf.Lerp(peaks ? 3.6f : 2.2f, peaks ? 11.5f : 6.5f, Mathf.Pow(R01(), 1.4f));
                    if (PlaceRock(cx, cz, th, mediumV, mediumW, 1, 0.14f, 0.26f, true, 0.38f,
                                  out _, out _)) break;
                }
            }

            // 3) Small rocks/shards spread widely so the ground itself reads
            //    as rocky mountain terrain.
            int smallTarget = peaks ? 850 : 600;
            for (int n = 0; n < smallTarget; n++)
            {
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    if (!FindSite(0.04f, 0f, 0.12f, 0.028f, 0.0068f, out float cx, out float cz)) continue;
                    float th = Mathf.Lerp(1.1f, peaks ? 4.2f : 2.8f, Mathf.Pow(R01(), 1.3f));
                    if (PlaceRock(cx, cz, th, smallV, smallW, 0, 0.10f, 0.20f, true, 0.30f,
                                  out _, out _)) break;
                }
            }

            // Merge each spatial chunk into a near mesh (all rocks, shadows
            // on) and a far mesh (large boulders only, shadows off); vertices
            // are stored relative to each mesh's centre so bounds stay tight.
            Mesh ChunkMesh(RockChunkBuilder cb, string meshName, out Vector3 center)
            {
                center = Vector3.zero;
                if (cb == null || cb.verts.Count == 0) return null;
                Vector3 min = cb.verts[0], max = cb.verts[0];
                for (int i = 1; i < cb.verts.Count; i++)
                {
                    Vector3 v = cb.verts[i];
                    if (v.x < min.x) min.x = v.x; if (v.x > max.x) max.x = v.x;
                    if (v.y < min.y) min.y = v.y; if (v.y > max.y) max.y = v.y;
                    if (v.z < min.z) min.z = v.z; if (v.z > max.z) max.z = v.z;
                }
                center = (min + max) * 0.5f;
                for (int i = 0; i < cb.verts.Count; i++) cb.verts[i] -= center;
                var mesh = new Mesh { name = meshName };
                if (cb.verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(cb.verts);
                mesh.SetNormals(cb.normals);
                mesh.SetUVs(0, cb.uvs);
                mesh.SetColors(cb.cols);
                mesh.SetTriangles(cb.tris, 0);
                mesh.RecalculateBounds();
                return mesh;
            }

            var rocksRoot = new GameObject("MountainRocks");
            rocksRoot.transform.SetParent(Root.transform, false);
            int chunkMeshes = 0;
            foreach (var kv in chunks)
            {
                var pair = kv.Value;
                Mesh nearMesh = ChunkMesh(pair.near, "MountainRockChunkNear", out Vector3 nearCenter);
                if (nearMesh == null) continue;
                Mesh farMesh = ChunkMesh(pair.far, "MountainRockChunkFar", out Vector3 farCenter);

                var go = new GameObject("MountainRockChunk");
                go.transform.SetParent(rocksRoot.transform, false);
                go.transform.position = nearCenter;

                var nearGo = new GameObject("Near");
                nearGo.transform.SetParent(go.transform, false);
                nearGo.AddComponent<MeshFilter>().sharedMesh = nearMesh;
                var nearRend = nearGo.AddComponent<MeshRenderer>();
                nearRend.sharedMaterial = mat;
                nearRend.shadowCastingMode = ShadowCastingMode.On;
                nearRend.receiveShadows = true;

                Renderer farRend = null;
                if (farMesh != null)
                {
                    var farGo = new GameObject("Far");
                    farGo.transform.SetParent(go.transform, false);
                    farGo.transform.position = farCenter;
                    farGo.AddComponent<MeshFilter>().sharedMesh = farMesh;
                    var fr = farGo.AddComponent<MeshRenderer>();
                    fr.sharedMaterial = mat;
                    fr.shadowCastingMode = ShadowCastingMode.Off;
                    fr.receiveShadows = true;
                    fr.enabled = false;
                    farRend = fr;
                }

                var lod = go.AddComponent<RockChunkLod>();
                lod.nearRenderer = nearRend;
                lod.farRenderer = farRend;
                lod.nearDist = 260f;
                lod.farDist = 310f;
                lod.showDist = 1950f;
                lod.hideDist = 2150f;
                chunkMeshes++;
            }
            Debug.Log($"TrackBuilder: mountain rocks on {def.id}: {placedCount} rocks, near {placedTris} tris / far {placedFarTris} tris, {chunkMeshes} chunks" +
                      (canyon ? " (canyon)" : ""));
        }
        class VegMeshBuilder
        {
            public readonly List<Vector3> verts = new List<Vector3>();
            public readonly List<Vector3> normals = new List<Vector3>();
            public readonly List<Color> cols = new List<Color>();
            public readonly List<Vector2> uvs = new List<Vector2>();
            public readonly List<int> tris = new List<int>();
        }

        class VegChunkPair
        {
            public readonly VegMeshBuilder near = new VegMeshBuilder();
            public readonly VegMeshBuilder far = new VegMeshBuilder();
        }

        // Malico mountain nature: fills the slopes around the road band with
        // the attached Low-poly Nature Pack (trees, bushes, rosettes/grass
        // clumps, leafy plants, flowers, reeds, stones, logs, roots,
        // mushrooms) and adds patchy meadow grass. All of it is merged into
        // spatial chunks with a NEAR high-detail mesh (shadows, full pack
        // meshes) and a FAR low-quality mesh (tiny 5-16 tri tree/bush/stone
        // proxies, tiny plants/grass dropped) switched by RockChunkLod.
        void BuildMalicoNatureFill(TrackDef def)
        {
            NaturePackFactory.Ensure();
            var sPine = NaturePackFactory.Get("pine");
            var sCypress = NaturePackFactory.Get("cypress");
            var sColumnar = NaturePackFactory.Get("columnar");
            var sBroadleaf = NaturePackFactory.Get("broadleaf");
            var sDead = NaturePackFactory.Get("dead");
            var sBigDead = NaturePackFactory.Get("bigdead");
            var sBush1 = NaturePackFactory.Get("bush1");
            var sBush2 = NaturePackFactory.Get("bush2");
            var sPlant2 = NaturePackFactory.Get("plant2");
            var sRosette = NaturePackFactory.Get("rosette");
            var sLowleaf = NaturePackFactory.Get("lowleaf");
            var sFlower = NaturePackFactory.Get("flower");
            var sReeds = NaturePackFactory.Get("reeds");
            var sGrassTuft = NaturePackFactory.Get("grasstuft");
            var sStone1 = NaturePackFactory.Get("stone1");
            var sStone2 = NaturePackFactory.Get("stone2");
            var sStone3 = NaturePackFactory.Get("stone3");
            var sMush1 = NaturePackFactory.Get("mushroom1");
            var sMush2 = NaturePackFactory.Get("mushroom2");
            var sLog = NaturePackFactory.Get("log");
            var sRoot = NaturePackFactory.Get("root");
            if (sPine == null || sCypress == null || sColumnar == null || sBroadleaf == null)
            {
                Debug.LogWarning("TrackBuilder: Malico nature pack meshes unavailable - skipping mountain nature fill");
                return;
            }
            var natureMat = NaturePackFactory.Mat();
            var grassVars = GrassPackFactory.GetVariants();
            var gData = new List<(Vector3[] v, Vector2[] uv, int[] tris, float h, float w)>();
            if (grassVars != null)
            {
                foreach (var gv in grassVars)
                {
                    if (gv == null || gv.Parts == null || gv.Parts.Length == 0) continue;
                    var gm = gv.Parts[0].Mesh;
                    if (gm == null || gm.vertexCount == 0) continue;
                    var vv = gm.vertices; var uv = gm.uv; var tt = gm.triangles;
                    if (vv == null || tt == null || tt.Length == 0) continue;
                    gData.Add((vv, uv, tt, gv.Height, gv.Size.x > gv.Size.z ? gv.Size.x : gv.Size.z));
                }
            }
            bool hasGrass = gData.Count > 0;
            var grassFarMat = MatUtil.CreateLite(Color.white);
            grassFarMat.name = "MalicoMeadowGrassFar";
            if (grassFarMat.HasProperty("_Cull")) grassFarMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            if (grassFarMat.HasProperty("_WindStrength")) grassFarMat.SetFloat("_WindStrength", 0.045f);
            grassFarMat.enableInstancing = true;
            _mats.Add(grassFarMat);
            var grassNearMat = GrassPackFactory.Mat();

            var rng = new System.Random(def.propSeed + 884422);
            float R01() => (float)rng.NextDouble();

            Physics.SyncTransforms(); // exact ribbon height raycasts for roadside grass

            float mapSpan = Mathf.Max((_baseNX - 1) * _baseCell, (_baseNZ - 1) * _baseCell);
            float nChunkSize = Mathf.Max(220f, mapSpan / 8f); // ~290 m chunks for nature LOD
            float gChunkSize = 140f;                         // grass LOD chunks (fewer draw calls)
            float gx0 = _baseOrigin.x + 20f, gx1 = _baseOrigin.x + (_baseNX - 1) * _baseCell - 20f;
            float gz0 = _baseOrigin.z + 20f, gz1 = _baseOrigin.z + (_baseNZ - 1) * _baseCell - 20f;
            const float maxRoadDist = 620f; // fill the mountains well beyond the road edge

            var sceneryPts = new List<Vector2>();
            if (_sceneryRoadPts.Count > 0)
            {
                int sStride = Mathf.Max(1, _sceneryRoadPts.Count / 900);
                for (int i = 0; i < _sceneryRoadPts.Count; i += sStride)
                    sceneryPts.Add(new Vector2(_sceneryRoadPts[i].x, _sceneryRoadPts[i].z));
            }
            float NearDist(List<Vector2> pts, float x, float z)
            {
                float best = float.MaxValue;
                for (int i = 0; i < pts.Count; i++)
                {
                    float dx = pts[i].x - x, dz = pts[i].y - z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < best) best = d2;
                }
                return Mathf.Sqrt(best);
            }
            float GroundSlopeAt(Vector3 p, out Vector3 normal)
            {
                const float e = 2.5f;
                float hl = BaseGroundY(new Vector3(p.x - e, 0f, p.z));
                float hr = BaseGroundY(new Vector3(p.x + e, 0f, p.z));
                float hd = BaseGroundY(new Vector3(p.x, 0f, p.z - e));
                float hu = BaseGroundY(new Vector3(p.x, 0f, p.z + e));
                float dx = (hr - hl) / (2f * e), dz = (hu - hd) / (2f * e);
                normal = new Vector3(-dx, 1f, -dz).normalized;
                return Mathf.Sqrt(dx * dx + dz * dz);
            }
            bool RockBlocked(float x, float z, float rad)
            {
                int n = _mountainRockDiscs.Count;
                for (int i = 0; i < n; i++)
                {
                    var d = _mountainRockDiscs[i];
                    float dx = d.x - x, dz = d.y - z;
                    float rr = d.z * 0.88f + rad;
                    if (dx * dx + dz * dz < rr * rr) return true;
                }
                return false;
            }
            bool SceneryBlocked(float x, float z, float clearance)
            {
                if (sceneryPts.Count == 0 || clearance <= 0f) return false;
                return NearDist(sceneryPts, x, z) < clearance;
            }
            long ChunkKey(float x, float z, float cs)
            {
                int ci = Mathf.FloorToInt((x - _baseOrigin.x) / cs);
                int cj = Mathf.FloorToInt((z - _baseOrigin.z) / cs);
                return ((long)(ci + 10000) << 32) | (uint)(cj + 10000);
            }

            var natureChunks = new Dictionary<long, VegChunkPair>();
            var grassChunks = new Dictionary<long, VegChunkPair>();
            int natureItems = 0, natureNearTris = 0, natureFarTris = 0;
            int grassTufts = 0, grassNearTris = 0, grassFarTris = 0;
            int mountainTrees = 0, understory = 0;

            Color RandomTint()
            {
                float b = 0.86f + R01() * 0.22f;
                float hue = R01();
                Color c = Color.Lerp(new Color(1.02f, 0.99f, 0.87f), new Color(0.88f, 1.04f, 0.88f), hue);
                return new Color(c.r * b, c.g * b, c.b * b, 1f);
            }
            void AppendVeg(VegMeshBuilder b, Vector3[] sv, Vector3[] sn, Color[] sc, int[] st,
                           Vector3 pos, Quaternion rot, float sx, float sy, float sz, Color tint)
            {
                int baseIdx = b.verts.Count;
                Matrix4x4 m = Matrix4x4.TRS(pos, rot, new Vector3(sx, sy, sz));
                Matrix4x4 nm = Matrix4x4.TRS(Vector3.zero, rot, new Vector3(1f / sx, 1f / sy, 1f / sz));
                int n = sv.Length;
                for (int i = 0; i < n; i++)
                {
                    b.verts.Add(m.MultiplyPoint3x4(sv[i]));
                    Vector3 nn = sn != null && i < sn.Length ? nm.MultiplyVector(sn[i]) : Vector3.up;
                    float mag = nn.magnitude;
                    b.normals.Add(mag > 1e-5f ? nn / mag : Vector3.up);
                    Color c = sc != null && i < sc.Length ? sc[i] : Color.white;
                    b.cols.Add(new Color(c.r * tint.r, c.g * tint.g, c.b * tint.b, 1f));
                }
                if (st != null) for (int i = 0; i < st.Length; i++) b.tris.Add(baseIdx + st[i]);
            }
            void PlaceNature(NatureSpecies sp, float x, float z, float y, float scale, float yStretch, float yaw)
            {
                if (sp == null || sp.Detail == null) return;
                Color tint = RandomTint();
                Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
                Vector3 pos = new Vector3(x, y, z);
                long key = ChunkKey(x, z, nChunkSize);
                if (!natureChunks.TryGetValue(key, out var pair)) { pair = new VegChunkPair(); natureChunks[key] = pair; }
                AppendVeg(pair.near, sp.DVerts, sp.DNormals, sp.DColors, sp.DTris, pos, rot, scale, scale * yStretch, scale, tint);
                natureNearTris += sp.DetailTris;
                natureItems++;
                if (sp.Proxy != null)
                {
                    AppendVeg(pair.far, sp.PVerts, sp.PNormals, sp.PColors, sp.PTris, pos, rot, scale, scale * yStretch, scale, tint);
                    natureFarTris += sp.ProxyTris;
                }
            }
            void AddGrassCard(VegMeshBuilder b, Vector3 basePos, Vector3 axis, float width, float height, Color cBot, Color cTop)
            {
                int i0 = b.verts.Count;
                Vector3 bl = basePos - axis * (width * 0.5f);
                Vector3 br = basePos + axis * (width * 0.5f);
                Vector3 tl = bl + Vector3.up * (height * 1.05f) + axis * (width * 0.12f);
                Vector3 tr = br + Vector3.up * (height * 1.05f) - axis * (width * 0.12f);
                b.verts.Add(bl); b.verts.Add(br); b.verts.Add(tr); b.verts.Add(tl);
                for (int k = 0; k < 4; k++) { b.normals.Add(Vector3.up); b.uvs.Add(Vector2.zero); }
                b.cols.Add(cBot); b.cols.Add(cBot); b.cols.Add(cTop); b.cols.Add(cTop);
                b.tris.Add(i0); b.tris.Add(i0 + 1); b.tris.Add(i0 + 2);
                b.tris.Add(i0); b.tris.Add(i0 + 2); b.tris.Add(i0 + 3);
            }
            void AddGrassTuft(float x, float z, float y, float scale, float yaw)
            {
                if (!hasGrass) return;
                int gi = rng.Next(gData.Count);
                var gd = gData[gi];
                float tb = 0.82f + R01() * 0.38f;
                float th = R01();
                Color tint = new Color(tb * (0.92f + 0.16f * th), tb, tb * (1.05f - 0.18f * th), 1f);
                Vector3 pos = new Vector3(x, y, z);
                long key = ChunkKey(x, z, gChunkSize);
                if (!grassChunks.TryGetValue(key, out var pair)) { pair = new VegChunkPair(); grassChunks[key] = pair; }
                int b = pair.near.verts.Count;
                Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
                Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one * scale);
                float srcH = Mathf.Max(gd.h, 0.05f);
                int nv = gd.v.Length;
                for (int i = 0; i < nv; i++)
                {
                    pair.near.verts.Add(m.MultiplyPoint3x4(gd.v[i]));
                    pair.near.normals.Add(Vector3.up);
                    pair.near.uvs.Add(gd.uv != null && i < gd.uv.Length ? gd.uv[i] : Vector2.zero);
                    var tc = tint;
                    tc.a = Mathf.Clamp01(gd.v[i].y / srcH);
                    pair.near.cols.Add(tc);
                }
                for (int i = 0; i < gd.tris.Length; i++) pair.near.tris.Add(b + gd.tris[i]);
                grassNearTris += gd.tris.Length / 3;
                // Far low-quality proxy: two crossed tapered cards (4 tris).
                float H = srcH * scale;
                float Wd = Mathf.Max(0.45f * H, 0.38f * gd.w * scale);
                float yr = yaw * Mathf.Deg2Rad;
                Vector3 ax1 = new Vector3(Mathf.Cos(yr), 0f, Mathf.Sin(yr));
                Vector3 ax2 = new Vector3(-ax1.z, 0f, ax1.x);
                Color cBot = new Color(tint.r * 0.72f, tint.g * 0.78f, tint.b * 0.70f, 0.12f);
                Color cTop = new Color(Mathf.Min(1f, tint.r * 1.05f), Mathf.Min(1f, tint.g * 1.05f), Mathf.Min(1f, tint.b * 1.02f), 1f);
                AddGrassCard(pair.far, pos, ax1, Wd, H, cBot, cTop);
                AddGrassCard(pair.far, pos, ax2, Wd, H, cBot, cTop);
                grassFarTris += 4;
                grassTufts++;
            }

            // 1) Extra roadside grass on Malico (denser verge band beyond kerb).
            for (float s = 3f; s < Profile.Length - 3f; s += 0.85f + R01() * 0.55f)
            {
                if (R01() < 0.28f) continue;
                float sw = Profile.Wrap(s);
                var f = Profile.FrameAt(sw);
                float side = R01() < 0.5f ? -1f : 1f;
                float edge = f.HalfWidth * 1.18f;
                float latAbs = edge + 0.28f + Mathf.Pow(R01(), 1.7f) * 4.4f;
                float lat = side * latAbs;
                if (OnBenchWallSide(f, lat, sw) || TooSteepForGroundCover(f, lat, sw, 1.05f)) continue;
                Vector3 p = f.Position + f.Right * lat;
                float y = GroundCoverY(f, lat, sw) - 0.02f;
                AddGrassTuft(p.x, p.z, y, 0.95f + R01() * 0.65f, R01() * 360f);
            }

            // 2) Large patchy mountain grass fields (meadow mask matches the
            // warm/lush terrain field tint painted in BuildGround/BuildTerrain).
            int fieldGrassTarget = 3800;
            int fieldGrassPlaced = 0, fieldAttempts = 0;
            while (fieldGrassPlaced < fieldGrassTarget && fieldAttempts < fieldGrassTarget * 45)
            {
                fieldAttempts++;
                float px = Mathf.Lerp(gx0, gx1, R01());
                float pz = Mathf.Lerp(gz0, gz1, R01());
                int ix = Mathf.Clamp(Mathf.FloorToInt((px - _baseOrigin.x) / _baseCell), 0, _baseNX - 1);
                int iz = Mathf.Clamp(Mathf.FloorToInt((pz - _baseOrigin.z) / _baseCell), 0, _baseNZ - 1);
                int gi = iz * _baseNX + ix;
                float nd = _baseNear != null ? _baseNear[gi] : 80f;
                if (nd < 68f || nd > maxRoadDist) continue;
                float mm = MeadowMask(px, pz);
                bool stray = R01() < 0.05f;
                if (!stray && mm < 0.12f) continue;
                if (!stray && R01() > Mathf.Lerp(0.25f, 1f, mm) * (0.85f + 0.30f * SmoothStepEdge(80f, 260f, nd))) continue;
                Vector3 p = new Vector3(px, 0f, pz);
                Vector3 nrm; float slope = GroundSlopeAt(p, out nrm);
                if (slope > 1.05f) continue;
                if (RockBlocked(px, pz, 0.75f)) continue;
                if (SceneryBlocked(px, pz, 6.5f)) continue;
                float gy = BaseGroundY(p);
                AddGrassTuft(px, pz, gy - 0.03f, 1.10f + R01() * 0.90f, R01() * 360f);
                fieldGrassPlaced++;
            }

            // 3) Mountain forest fill: nature-pack trees scattered over the
            // slopes in natural forest bands, kept clear of roads, rocks, steep
            // cliffs and open meadow cores.
            var treeGrid = new Dictionary<long, List<Vector2>>();
            long CellKey(int cx, int cz) => ((long)(cx + 10000) << 32) | (uint)(cz + 10000);
            bool TreeTooClose(float x, float z, float minD)
            {
                int cx = Mathf.FloorToInt(x / 6f), cz = Mathf.FloorToInt(z / 6f);
                float md = minD * minD;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (treeGrid.TryGetValue(CellKey(cx + dx, cz + dz), out var lst))
                            for (int k = 0; k < lst.Count; k++)
                            {
                                float ddx = lst[k].x - x, ddz = lst[k].y - z;
                                if (ddx * ddx + ddz * ddz < md) return true;
                            }
                return false;
            }
            void AddTreePos(float x, float z)
            {
                int cx = Mathf.FloorToInt(x / 6f), cz = Mathf.FloorToInt(z / 6f);
                long k = CellKey(cx, cz);
                if (!treeGrid.TryGetValue(k, out var lst)) { lst = new List<Vector2>(); treeGrid[k] = lst; }
                lst.Add(new Vector2(x, z));
            }
            int treeTarget = 5600, treeAttempts = 0;
            while (mountainTrees < treeTarget && treeAttempts < treeTarget * 50)
            {
                treeAttempts++;
                float px = Mathf.Lerp(gx0, gx1, R01());
                float pz = Mathf.Lerp(gz0, gz1, R01());
                int ix = Mathf.Clamp(Mathf.FloorToInt((px - _baseOrigin.x) / _baseCell), 0, _baseNX - 1);
                int iz = Mathf.Clamp(Mathf.FloorToInt((pz - _baseOrigin.z) / _baseCell), 0, _baseNZ - 1);
                int gi = iz * _baseNX + ix;
                float nd = _baseNear != null ? _baseNear[gi] : 80f;
                if (nd < 68f || nd > maxRoadDist) continue;
                float clus = ValueNoise(px * 0.014f + 21.3f, pz * 0.014f - 9.1f);
                float patch = ValueNoise(px * 0.005f - 2.7f, pz * 0.005f + 4.4f);
                float w = (0.25f + 0.75f * SmoothStepEdge(0.36f, 0.64f, clus))
                        * (0.45f + 0.55f * SmoothStepEdge(0.34f, 0.66f, patch))
                        * (0.85f + 0.30f * SmoothStepEdge(80f, 260f, nd));
                if (R01() > w) continue;
                float mm = MeadowMask(px, pz);
                if (mm > 0.55f && R01() < 0.65f) continue; // keep large fields mostly open
                Vector3 p = new Vector3(px, 0f, pz);
                Vector3 nrm; float slope = GroundSlopeAt(p, out nrm);
                if (slope > 1.12f) continue;
                if (RockBlocked(px, pz, 1.7f)) continue;
                if (SceneryBlocked(px, pz, 8f)) continue;
                if (TreeTooClose(px, pz, 3.1f)) continue;
                float gy = BaseGroundY(p);
                float roll = R01();
                NatureSpecies sp = roll < 0.40f ? sPine : roll < 0.62f ? sCypress : roll < 0.90f ? sColumnar
                                 : roll < 0.98f ? sBroadleaf : roll < 0.998f ? sDead : sBigDead;
                float hMin = sp == sBroadleaf ? 8f : sp == sCypress ? 8f : sp == sPine ? 9f : 10f;
                float hMax = sp == sBroadleaf ? 15f : sp == sCypress ? 16f : sp == sPine ? 17f : 17f;
                if (sp == sDead) { hMin = 8f; hMax = 15f; }
                float targetH = Mathf.Lerp(hMin, hMax, Mathf.Pow(R01(), 1.2f));
                float scale = targetH / Mathf.Max(sp.Height, 0.1f);
                float stretch = 0.94f + R01() * 0.14f;
                PlaceNature(sp, px, pz, gy - 0.22f, scale, stretch, R01() * 360f);
                AddTreePos(px, pz);
                mountainTrees++;
            }

            // 4) Mountain understory: bushes, leafy plants, grass rosettes,
            // stones, logs, roots, mushrooms, flowers and reeds (full detail
            // near, omitted or blob-proxied far).
            int underTarget = 7000, underAttempts = 0;
            while (understory < underTarget && underAttempts < underTarget * 45)
            {
                underAttempts++;
                float px = Mathf.Lerp(gx0, gx1, R01());
                float pz = Mathf.Lerp(gz0, gz1, R01());
                int ix = Mathf.Clamp(Mathf.FloorToInt((px - _baseOrigin.x) / _baseCell), 0, _baseNX - 1);
                int iz = Mathf.Clamp(Mathf.FloorToInt((pz - _baseOrigin.z) / _baseCell), 0, _baseNZ - 1);
                int gi = iz * _baseNX + ix;
                float nd = _baseNear != null ? _baseNear[gi] : 80f;
                if (nd < 68f || nd > maxRoadDist) continue;
                float mm = MeadowMask(px, pz);
                float forest = ValueNoise(px * 0.018f + 7.7f, pz * 0.018f - 3.3f);
                float uw = (0.22f + 0.50f * SmoothStepEdge(0.35f, 0.65f, forest) + 0.55f * mm)
                         * (0.85f + 0.30f * SmoothStepEdge(80f, 260f, nd));
                if (R01() > Mathf.Clamp01(uw)) continue;
                Vector3 p = new Vector3(px, 0f, pz);
                Vector3 nrm; float slope = GroundSlopeAt(p, out nrm);
                if (slope > 1.20f) continue;
                if (RockBlocked(px, pz, 0.85f)) continue;
                if (SceneryBlocked(px, pz, 7f)) continue;
                float gy = BaseGroundY(p);
                float roll = R01();
                NatureSpecies sp; float scale; float yStretch = 0.90f + R01() * 0.22f; float yOff = -0.04f;
                if (roll < 0.16f)
                {
                    sp = R01() < 0.35f ? sBush1 : sBush2;
                    scale = 0.34f + R01() * 0.48f;
                    yStretch = 0.82f + R01() * 0.28f; yOff = -0.07f;
                }
                else if (roll < 0.68f)
                {
                    float r2 = R01();
                    sp = r2 < 0.40f ? sRosette : r2 < 0.75f ? sLowleaf : sGrassTuft;
                    scale = 0.32f + R01() * 0.50f;
                    yStretch = 0.85f + R01() * 0.32f; yOff = -0.03f;
                }
                else if (roll < 0.76f)
                {
                    sp = sPlant2;
                    scale = 0.38f + R01() * 0.50f;
                    yStretch = 0.86f + R01() * 0.28f; yOff = -0.05f;
                }
                else if (roll < 0.88f)
                {
                    float r2 = R01();
                    sp = r2 < 0.34f ? sStone1 : r2 < 0.68f ? sStone2 : sStone3;
                    scale = 0.65f + R01() * 1.30f;
                    yStretch = 0.85f + R01() * 0.30f; yOff = -0.22f * scale;
                }
                else if (roll < 0.91f)
                {
                    sp = sLog; scale = 0.70f + R01() * 0.60f; yStretch = 1f; yOff = -0.08f;
                }
                else if (roll < 0.935f)
                {
                    sp = sRoot; scale = 0.60f + R01() * 0.60f; yStretch = 0.9f + R01() * 0.2f; yOff = -0.06f;
                }
                else if (roll < 0.965f)
                {
                    sp = R01() < 0.55f ? sMush1 : sMush2;
                    scale = 0.45f + R01() * 0.55f; yStretch = 0.9f + R01() * 0.2f; yOff = -0.03f;
                }
                else if (roll < 0.98f)
                {
                    sp = sFlower; scale = 0.55f + R01() * 0.55f; yStretch = 0.9f + R01() * 0.2f; yOff = -0.03f;
                }
                else
                {
                    sp = sReeds; scale = 0.45f + R01() * 0.45f; yStretch = 0.9f + R01() * 0.2f; yOff = -0.03f;
                }
                if (sp == null) continue;
                PlaceNature(sp, px, pz, gy + yOff, scale, yStretch, R01() * 360f);
                understory++;
            }

            // Merge both layers into chunked meshes with near/far LOD switches.
            Mesh MakeVegMesh(VegMeshBuilder b, string meshName, bool recalcNormals, out Vector3 center)
            {
                center = Vector3.zero;
                if (b.verts.Count == 0) return null;
                Vector3 min = b.verts[0], max = b.verts[0];
                for (int i = 1; i < b.verts.Count; i++)
                {
                    Vector3 v = b.verts[i];
                    if (v.x < min.x) min.x = v.x; if (v.x > max.x) max.x = v.x;
                    if (v.y < min.y) min.y = v.y; if (v.y > max.y) max.y = v.y;
                    if (v.z < min.z) min.z = v.z; if (v.z > max.z) max.z = v.z;
                }
                center = (min + max) * 0.5f;
                for (int i = 0; i < b.verts.Count; i++) b.verts[i] -= center;
                var mesh = new Mesh { name = meshName };
                if (b.verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(b.verts);
                if (!recalcNormals && b.normals.Count == b.verts.Count) mesh.SetNormals(b.normals);
                if (b.uvs.Count == b.verts.Count) mesh.SetUVs(0, b.uvs);
                if (b.cols.Count == b.verts.Count) mesh.SetColors(b.cols);
                mesh.SetTriangles(b.tris, 0);
                if (recalcNormals) mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
            int FinishChunks(Dictionary<long, VegChunkPair> chunks, string prefix, Transform parent,
                             Material nearMat, Material farMat, float nearDist, float farDist,
                             float showDist, float hideDist, bool nearRecalcNormals,
                             bool nearShadows, bool nearReceiveShadows)
            {
                int count = 0;
                foreach (var kv in chunks)
                {
                    var pair = kv.Value;
                    var nearMesh = MakeVegMesh(pair.near, prefix + "Near", nearRecalcNormals, out Vector3 nc);
                    if (nearMesh == null) continue;
                    var farMesh = MakeVegMesh(pair.far, prefix + "Far", false, out Vector3 fc);
                    var go = new GameObject(prefix + "Chunk");
                    go.transform.SetParent(parent, false);
                    go.transform.position = nc;
                    var nearGo = new GameObject("Near");
                    nearGo.transform.SetParent(go.transform, false);
                    nearGo.AddComponent<MeshFilter>().sharedMesh = nearMesh;
                    var nr = nearGo.AddComponent<MeshRenderer>();
                    nr.sharedMaterial = nearMat;
                    nr.shadowCastingMode = nearShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    nr.receiveShadows = nearReceiveShadows;
                    Renderer farRend = null;
                    if (farMesh != null)
                    {
                        var farGo = new GameObject("Far");
                        farGo.transform.SetParent(go.transform, false);
                        farGo.transform.position = fc;
                        farGo.AddComponent<MeshFilter>().sharedMesh = farMesh;
                        var fr = farGo.AddComponent<MeshRenderer>();
                        fr.sharedMaterial = farMat;
                        fr.shadowCastingMode = ShadowCastingMode.Off;
                        fr.receiveShadows = nearReceiveShadows;
                        fr.enabled = false;
                        farRend = fr;
                    }
                    var lod = go.AddComponent<RockChunkLod>();
                    lod.nearRenderer = nr;
                    lod.farRenderer = farRend;
                    lod.nearDist = nearDist;
                    lod.farDist = farDist;
                    lod.showDist = showDist;
                    lod.hideDist = hideDist;
                    count++;
                }
                return count;
            }

            var natureRoot = new GameObject("MalicoNaturePack");
            natureRoot.transform.SetParent(Root.transform, false);
            var meadowRoot = new GameObject("MalicoMeadowGrass");
            meadowRoot.transform.SetParent(Root.transform, false);
            int natureChunksMade = FinishChunks(natureChunks, "MalicoNature", natureRoot.transform,
                natureMat, natureMat, 150f, 200f, 1100f, 1250f, false, true, true);
            int grassChunksMade = FinishChunks(grassChunks, "MalicoMeadow", meadowRoot.transform,
                grassNearMat, grassFarMat, 70f, 110f, 470f, 560f, true, false, false);
            Debug.Log($"TrackBuilder: malico nature pack: {natureItems} items ({mountainTrees} mountain trees, {understory} understory), near {natureNearTris} tris / far {natureFarTris} tris, {natureChunksMade} chunks");
            Debug.Log($"TrackBuilder: malico meadow grass: {grassTufts} tufts, near {grassNearTris} tris / far {grassFarTris} tris, {grassChunksMade} chunks");
        }

    }
}
