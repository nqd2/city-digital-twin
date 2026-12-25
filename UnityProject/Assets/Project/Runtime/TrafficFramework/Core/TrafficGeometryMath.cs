using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Pure geometry, polyline trimming, Bezier transition synthesis, and 2D intersection helpers
    /// used by TrafficGraphBuilder during graph compilation.
    /// </summary>
    internal static class TrafficGeometryMath
    {
        private const int DefaultCurveSamples = 7;

        public static float3 SampleTempPolyline(List<float3> pts, List<float> cum, float dist)
        {
            int n = pts.Count;
            if (n <= 1) return n == 1 ? pts[0] : float3.zero;
            if (dist <= 0f) return pts[0];
            float total = cum[n - 1];
            if (dist >= total) return pts[n - 1];

            for (int i = 0; i < n - 1; i++)
            {
                float d0 = cum[i];
                float d1 = cum[i + 1];
                if (dist <= d1)
                {
                    float seg = d1 - d0;
                    float t = seg > 1e-4f ? math.clamp((dist - d0) / seg, 0f, 1f) : 0f;
                    return math.lerp(pts[i], pts[i + 1], t);
                }
            }
            return pts[n - 1];
        }

        public static void AppendTrimmedPolyline(
            List<float3> rawPts,
            List<float> rawCum,
            float startDist,
            float endDist,
            List<float3> outPts,
            List<float> outCum,
            out int outCount,
            out float outLen,
            out float3 effEntryPos,
            out float3 effExitPos,
            out float3 effEntryFwd,
            out float3 effExitFwd)
        {
            int startIdx = outPts.Count;
            float3 startPt = SampleTempPolyline(rawPts, rawCum, startDist);
            float3 endPt = SampleTempPolyline(rawPts, rawCum, endDist);

            outPts.Add(startPt);
            outCum.Add(0f);

            float cum = 0f;
            float3 prev = startPt;
            for (int p = 1; p < rawPts.Count - 1; p++)
            {
                float d = rawCum[p];
                if (d > startDist + 0.05f && d < endDist - 0.05f)
                {
                    float3 cur = rawPts[p];
                    cum += math.distance(prev, cur);
                    outPts.Add(cur);
                    outCum.Add(cum);
                    prev = cur;
                }
            }

            cum += math.distance(prev, endPt);
            outPts.Add(endPt);
            outCum.Add(cum);

            outCount = outPts.Count - startIdx;
            outLen = math.max(0.1f, cum);
            effEntryPos = outPts[startIdx];
            effExitPos = outPts[outPts.Count - 1];
            effEntryFwd = NormalizeXZ(outPts[startIdx + 1] - outPts[startIdx]);
            effExitFwd = NormalizeXZ(outPts[outPts.Count - 1] - outPts[outPts.Count - 2]);
        }

        public static float AppendTransitionCurve(
            float3 p0,
            float3 f0,
            float3 p3,
            float3 f1,
            TrafficTurnConnectionDescriptor conn,
            List<float3> outPts,
            List<float> outCum)
        {
            float chord = math.distance(p0, p3);
            f0 = NormalizeXZ(f0);
            f1 = NormalizeXZ(f1);
            float turnDot = math.dot(f0, f1);

            if (conn != null && conn.CurvePoints != null && conn.CurvePoints.Count >= 2 && IsCurveMonotonicAndSmooth(conn.CurvePoints))
            {
                float3 cStart = (float3)conn.CurvePoints[0];
                float3 cEnd = (float3)conn.CurvePoints[conn.CurvePoints.Count - 1];
                bool endpointsMatch = math.distancesq(p0, cStart) < 0.25f && math.distancesq(p3, cEnd) < 0.25f;
                if (endpointsMatch)
                {
                    int startIdx = outPts.Count;
                    float cum = 0f;
                    float3 prev = cStart;
                    outPts.Add(prev);
                    outCum.Add(0f);
                    for (int k = 1; k < conn.CurvePoints.Count; k++)
                    {
                        float3 cur = (float3)conn.CurvePoints[k];
                        cum += math.distance(prev, cur);
                        outPts.Add(cur);
                        outCum.Add(cum);
                        prev = cur;
                    }
                    int count = outPts.Count - startIdx;
                    if (IsCurveMonotonicAndNoLoop(outPts, startIdx, count, p0, p3, f0, f1, cum, chord, turnDot))
                    {
                        return math.max(0.05f, cum);
                    }
                    // Roll back looping precomputed curve and synthesize clean geometry below
                    outPts.RemoveRange(startIdx, count);
                    outCum.RemoveRange(startIdx, count);
                }
            }

            // Synthesize guaranteed monotonic, non-looping curve from src.ExitPosition to dst.EntryPosition
            float3 delta = p3 - p0;
            delta.y = 0f;
            float forwardProj = math.dot(delta, f0);
            float targetProj = math.dot(delta, f1);

            // Straight continuation where untrimmed inner-bend endpoints overlap slightly backwards:
            // never emit a 180-degree reversed chord; emit a tiny forward-aligned micro-bridge instead.
            if (turnDot > 0.78f && (chord < 0.35f || forwardProj <= 0.15f))
            {
                if (forwardProj <= 0.15f && chord < 1.2f)
                {
                    float3 avgFwd = NormalizeXZ(f0 + f1);
                    float3 mid = (p0 + p3) * 0.5f;
                    return EmitStraightChord(mid, mid + avgFwd * 0.05f, 0.05f, outPts, outCum);
                }
                return EmitStraightChord(p0, p3, chord, outPts, outCum);
            }

            if (chord < 0.35f)
            {
                float3 avgFwd = NormalizeXZ(f0 + f1);
                if (math.lengthsq(avgFwd) < 1e-4f) avgFwd = f0;
                float3 mid = (p0 + p3) * 0.5f;
                return EmitStraightChord(mid, mid + avgFwd * 0.05f, 0.05f, outPts, outCum);
            }

            float handleScale = turnDot < 0f ? 0.22f : 0.34f;
            float h0 = math.clamp(chord * handleScale, 0.25f, 7.0f);
            float h1 = h0;

            if (turnDot > 0.78f)
            {
                // Straight continuation: never overshoot Bezier handles backwards
                float minProj = math.min(forwardProj, targetProj);
                h0 = math.min(h0, math.max(0.15f, minProj * 0.35f));
                h1 = h0;
            }
            else if (turnDot > -0.70f)
            {
                // Turning maneuver: solve exact ray intersection p0 + t0*f0 == p3 - t1*f1 in XZ.
                // When both t0 > 0 and t1 > 0, placing control points inside the convex corner triangle
                // guarantees a smooth, monotonic, loop-free arc matching the exact turn angle.
                float denom = f0.x * f1.z - f0.z * f1.x;
                if (math.abs(denom) > 0.12f)
                {
                    float t0 = (delta.x * f1.z - delta.z * f1.x) / denom;
                    float t1 = -(f0.x * delta.z - f0.z * delta.x) / denom;
                    if (t0 > 0.15f && t1 > 0.15f && t0 < chord * 2.5f && t1 < chord * 2.5f)
                    {
                        float maxH = math.min(7.0f, chord * 0.65f);
                        h0 = math.clamp(t0 * 0.65f, 0.20f, maxH);
                        h1 = math.clamp(t1 * 0.65f, 0.20f, maxH);
                    }
                    else if (t0 <= 0.15f || t1 <= 0.15f)
                    {
                        // Residual tight stub that could not be trimmed further: blend forward without curling backwards
                        float3 midFwd = NormalizeXZ(f0 + f1);
                        float3 mid = (p0 + p3) * 0.5f;
                        if (forwardProj < 0f && targetProj < 0f && chord < 4.5f)
                        {
                            // Collapse backward-overlapping right-turn stub into a short forward-turning 3-point fillet
                            outPts.Add(mid - midFwd * 0.10f);
                            outCum.Add(0f);
                            outPts.Add(mid);
                            outCum.Add(0.10f);
                            outPts.Add(mid + f1 * 0.10f);
                            outCum.Add(0.20f);
                            return 0.20f;
                        }
                        h0 = math.clamp(math.max(0.2f, forwardProj * 0.35f), 0.2f, 3.5f);
                        h1 = math.clamp(math.max(0.2f, targetProj * 0.35f), 0.2f, 3.5f);
                    }
                }
            }

            float3 p1 = p0 + f0 * h0;
            float3 p2 = p3 - f1 * h1;

            int bezStart = outPts.Count;
            float totalLen = 0f;
            float3 prevPt = p0;
            outPts.Add(p0);
            outCum.Add(0f);

            for (int s = 1; s < DefaultCurveSamples; s++)
            {
                float t = s / (float)(DefaultCurveSamples - 1);
                float u = 1f - t;
                float3 pt = (u * u * u) * p0
                          + (3f * u * u * t) * p1
                          + (3f * u * t * t) * p2
                          + (t * t * t) * p3;
                totalLen += math.distance(prevPt, pt);
                outPts.Add(pt);
                outCum.Add(totalLen);
                prevPt = pt;
            }

            int bezCount = outPts.Count - bezStart;
            if (!IsCurveMonotonicAndNoLoop(outPts, bezStart, bezCount, p0, p3, f0, f1, totalLen, chord, turnDot))
            {
                outPts.RemoveRange(bezStart, bezCount);
                outCum.RemoveRange(bezStart, bezCount);
                return EmitStraightChord(p0, p3, chord, outPts, outCum);
            }

            return math.max(0.05f, totalLen);
        }

        public static bool CurvesIntersectXZ(
            List<float3> pts, int startA, int countA,
            List<float3> ptsB, int startB, int countB)
        {
            if (countA < 2 || countB < 2) return false;

            int segCountA = countA - 1;
            int segCountB = countB - 1;
            for (int i = 0; i < segCountA; i++)
            {
                float2 a1 = pts[startA + i].xz;
                float2 a2 = pts[startA + i + 1].xz;
                for (int j = 0; j < segCountB; j++)
                {
                    float2 b1 = ptsB[startB + j].xz;
                    float2 b2 = ptsB[startB + j + 1].xz;
                    if (SegmentsIntersect2D(a1, a2, b1, b2, out float t, out float u))
                    {
                        bool atCurveEndpointA = (i == 0 && t < 0.05f) || (i == segCountA - 1 && t > 0.95f);
                        bool atCurveEndpointB = (j == 0 && u < 0.05f) || (j == segCountB - 1 && u > 0.95f);
                        if (!(atCurveEndpointA && atCurveEndpointB))
                            return true;
                    }
                }
            }
            return false;
        }

        public static float3 ResolveEntryPosition(TrafficLaneDescriptor lane)
        {
            if (lane.CenterlinePoints != null && lane.CenterlinePoints.Count > 0 && math.lengthsq((float3)lane.EntryPosition) < 1e-6f)
            {
                return (float3)lane.CenterlinePoints[0];
            }
            return (float3)lane.EntryPosition;
        }

        public static float3 ResolveExitPosition(TrafficLaneDescriptor lane)
        {
            if (lane.CenterlinePoints != null && lane.CenterlinePoints.Count > 0 && math.lengthsq((float3)lane.ExitPosition) < 1e-6f)
            {
                return (float3)lane.CenterlinePoints[lane.CenterlinePoints.Count - 1];
            }
            return (float3)lane.ExitPosition;
        }

        public static float3 ResolveEntryForward(TrafficLaneDescriptor lane)
        {
            float3 fwd = (float3)lane.EntryForward;
            if (math.lengthsq(fwd) < 1e-6f && lane.CenterlinePoints != null && lane.CenterlinePoints.Count >= 2)
            {
                fwd = (float3)lane.CenterlinePoints[1] - (float3)lane.CenterlinePoints[0];
            }
            return fwd;
        }

        public static float3 ResolveExitForward(TrafficLaneDescriptor lane)
        {
            float3 fwd = (float3)lane.ExitForward;
            if (math.lengthsq(fwd) < 1e-6f && lane.CenterlinePoints != null && lane.CenterlinePoints.Count >= 2)
            {
                int n = lane.CenterlinePoints.Count;
                fwd = (float3)lane.CenterlinePoints[n - 1] - (float3)lane.CenterlinePoints[n - 2];
            }
            return fwd;
        }

        public static float AngularDiffModPi(float a, float b)
        {
            float diff = math.abs(a - b);
            return math.min(diff, math.PI - diff);
        }

        public static float3 NormalizeXZ(float3 v)
        {
            v.y = 0f;
            float lenSq = math.lengthsq(v);
            return lenSq > 1e-6f ? v * math.rsqrt(lenSq) : new float3(0f, 0f, 1f);
        }

        private static float EmitStraightChord(float3 p0, float3 p3, float chord, List<float3> outPts, List<float> outCum)
        {
            float len = math.max(0.05f, chord);
            outPts.Add(p0);
            outCum.Add(0f);
            outPts.Add(p3);
            outCum.Add(len);
            return len;
        }

        private static bool IsCurveMonotonicAndNoLoop(
            List<float3> pts,
            int startIdx,
            int count,
            float3 p0,
            float3 p3,
            float3 f0,
            float3 f1,
            float totalLen,
            float chord,
            float turnDot)
        {
            if (count < 2) return false;
            if (turnDot > -0.2f && chord > 0.25f && totalLen > chord * 2.2f)
            {
                return false;
            }

            float3 prevDir = float3.zero;
            bool hasPrev = false;
            float3 firstDir = float3.zero;
            float3 lastDir = float3.zero;
            for (int i = 1; i < count; i++)
            {
                float3 d = pts[startIdx + i] - pts[startIdx + i - 1];
                d.y = 0f;
                float lenSq = math.lengthsq(d);
                if (lenSq < 1e-4f) continue;
                float3 dir = d * math.rsqrt(lenSq);
                if (!hasPrev)
                {
                    firstDir = dir;
                }
                else if (math.dot(prevDir, dir) < -0.05f)
                {
                    return false;
                }
                prevDir = dir;
                lastDir = dir;
                hasPrev = true;
            }
            if (!hasPrev) return false;

            // Reject curves whose entry or exit tangent snaps backwards relative to the source/target lane
            if (turnDot > -0.70f)
            {
                if (math.dot(firstDir, f0) < -0.15f || math.dot(lastDir, f1) < -0.15f)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsCurveMonotonicAndSmooth(List<Vector3> pts)
        {
            if (pts == null || pts.Count < 2) return false;
            float3 prevDir = float3.zero;
            bool hasPrev = false;
            for (int i = 1; i < pts.Count; i++)
            {
                float3 d = (float3)pts[i] - (float3)pts[i - 1];
                d.y = 0f;
                float lenSq = math.lengthsq(d);
                if (lenSq < 1e-4f) continue;
                float3 dir = d * math.rsqrt(lenSq);
                if (hasPrev && math.dot(prevDir, dir) < 0.15f)
                {
                    return false; // Sharp reversal or self-loop cusp -> regenerate smooth curve
                }
                prevDir = dir;
                hasPrev = true;
            }
            return hasPrev;
        }

        private static bool SegmentsIntersect2D(float2 a1, float2 a2, float2 b1, float2 b2, out float t, out float u)
        {
            t = 0f;
            u = 0f;
            float2 r = a2 - a1;
            float2 s = b2 - b1;
            float rxs = r.x * s.y - r.y * s.x;
            float2 diff = b1 - a1;
            float qpxr = diff.x * r.y - diff.y * r.x;

            if (math.abs(rxs) < 1e-5f)
            {
                return false;
            }

            t = (diff.x * s.y - diff.y * s.x) / rxs;
            u = qpxr / rxs;
            return t >= -1e-4f && t <= 1.0001f && u >= -1e-4f && u <= 1.0001f;
        }
    }
}
