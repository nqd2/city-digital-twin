using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Traffic.Adapters
{
    /// <summary>
    /// Computes width-tapered lane centerlines and smooth cubic Bezier turn curves
    /// for segments narrowed by <see cref="RoadWidthTaperSolver"/>.
    /// </summary>
    internal static class TaperedLaneCurveBuilder
    {
        public static List<Vector3> BuildTaperedLaneCenterline(
            CanonicalLane lane,
            CanonicalRoadSegment parentSeg,
            RoadWidthTaperSolver taperSolver)
        {
            const float maxStepMeters = 3.0f;
            var poly = parentSeg.Polyline;
            var densified = new List<Vector3>(poly.Length * 2);
            densified.Add(poly[0]);

            for (int i = 1; i < poly.Length; i++)
            {
                Vector3 a = poly[i - 1];
                Vector3 b = poly[i];
                float segLen = Vector3.Distance(a, b);
                if (segLen > maxStepMeters)
                {
                    int steps = Mathf.CeilToInt(segLen / maxStepMeters);
                    for (int s = 1; s < steps; s++)
                    {
                        densified.Add(Vector3.Lerp(a, b, s / (float)steps));
                    }
                }
                densified.Add(b);
            }

            int n = densified.Count;
            var cumDist = new float[n];
            cumDist[0] = 0f;
            for (int i = 1; i < n; i++)
            {
                cumDist[i] = cumDist[i - 1] + Vector3.Distance(densified[i - 1], densified[i]);
            }

            float totalLen = cumDist[n - 1];
            bool isOneway = parentSeg.Oneway != OnewayType.TwoWay;
            float baseLat = ComputeBaseLaneLateralOffset(lane, parentSeg);

            var result = new List<Vector3>(n);
            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = densified[1] - densified[0];
                else if (i == n - 1) fwd = densified[n - 1] - densified[n - 2];
                else fwd = densified[i + 1] - densified[i - 1];

                fwd = FlattenNormalizeOrFallback(fwd, Vector3.forward);
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                float taperedLat = taperSolver.EvaluateScaledLateralOffset(
                    parentSeg.SegmentId, cumDist[i], totalLen, baseLat, isOneway);
                result.Add(densified[i] + right * taperedLat);
            }

            if (lane.TravelDirection < 0)
            {
                result.Reverse();
            }

            return result;
        }

        public static List<Vector3> SynthesizeSmoothTurnCurve(
            Vector3 p0,
            Vector3 f0,
            Vector3 p3,
            Vector3 f1)
        {
            const int segments = 6;
            Vector3 dir0 = FlattenNormalizeOrFallback(f0, p3 - p0);
            Vector3 dir1 = FlattenNormalizeOrFallback(f1, p3 - p0);
            float dist = Vector3.Distance(p0, p3);
            float h = Mathf.Clamp(dist * 0.45f, 0.25f, 12.0f);
            Vector3 p1 = p0 + dir0 * h;
            Vector3 p2 = p3 - dir1 * h;

            var pts = new List<Vector3>(segments + 1);
            for (int i = 0; i <= segments; i++)
            {
                float t = i / (float)segments;
                float u = 1f - t;
                pts.Add(u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3);
            }
            return pts;
        }

        public static Vector3 FlattenNormalizeOrFallback(Vector3 v, Vector3 fallback)
        {
            v.y = 0f;
            if (v.sqrMagnitude > 1e-6f) return v.normalized;
            fallback.y = 0f;
            return fallback.sqrMagnitude > 1e-6f ? fallback.normalized : Vector3.forward;
        }

        private static float ComputeBaseLaneLateralOffset(CanonicalLane lane, CanonicalRoadSegment parentSeg)
        {
            if (parentSeg.Oneway == OnewayType.TwoWay)
            {
                float laneW = lane.TravelDirection > 0
                    ? (parentSeg.ForwardWidth > 0f && parentSeg.ForwardLaneCount > 0
                        ? parentSeg.ForwardWidth / parentSeg.ForwardLaneCount
                        : lane.Width)
                    : (parentSeg.BackwardWidth > 0f && parentSeg.BackwardLaneCount > 0
                        ? parentSeg.BackwardWidth / parentSeg.BackwardLaneCount
                        : lane.Width);
                float sign = lane.TravelDirection > 0 ? 1f : -1f;
                return sign * (lane.RelativeLaneIndex + 0.5f) * laneW;
            }

            int count = lane.TravelDirection > 0 ? parentSeg.ForwardLaneCount : parentSeg.BackwardLaneCount;
            if (count <= 0) count = Mathf.Max(1, parentSeg.TotalLaneCount);
            float totalW = parentSeg.TotalWidth > 0f ? parentSeg.TotalWidth : (lane.Width * count);
            float owLaneW = totalW / count;
            return -totalW * 0.5f + (lane.RelativeLaneIndex + 0.5f) * owLaneW;
        }
    }
}
