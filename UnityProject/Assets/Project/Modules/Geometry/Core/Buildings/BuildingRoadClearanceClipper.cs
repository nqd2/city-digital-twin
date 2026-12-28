using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# worker-safe building footprint clearance clipper.
    /// Trims grounded building walls back from overlapping layer-0 vehicular road corridors
    /// using guarded Sutherland-Hodgman half-plane clipping so raw OSM building/road overlaps
    /// never slice across asphalt carriageways or lane markings.
    /// </summary>
    public static class BuildingRoadClearanceClipper
    {
        public const float DefaultClearanceMarginMeters = 0.25f;
        public const float MinRetainedAreaRatio = 0.55f;
        public const float MinRetainedAreaSqMeters = 6.0f;
        public const float ElevatedClearanceMinHeight = 2.5f;

        private struct ClipCandidate
        {
            public Vector2 Origin;
            public Vector2 NormalTowardBuilding;
            public float SafeHalfWidth;
            public float IntrusionDepth;
        }

        public static Vector3[] ClipAgainstRoads(
            CanonicalBuilding building,
            Vector3[] cleanPts,
            IReadOnlyList<CanonicalRoadSegment> roadSegments,
            out bool wasClipped,
            float clearanceMargin = -1f)
        {
            wasClipped = false;
            if (building == null || cleanPts == null || cleanPts.Length < 3 ||
                roadSegments == null || roadSegments.Count == 0 ||
                building.MinHeight >= ElevatedClearanceMinHeight)
            {
                return cleanPts;
            }

            float origArea = Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(cleanPts));
            if (origArea < MinRetainedAreaSqMeters) return cleanPts;

            // Negative clearanceMargin selects automatic two-tier clearance:
            // prefer a road-class sidewalk setback, falling back to asphalt-only clearance
            // when a tight building would lose more than 45% of its footprint.
            if (clearanceMargin < 0f)
            {
                Vector3[] swResult = TryClipWithMargin(
                    cleanPts, roadSegments, origArea, explicitMargin: -1f, out bool swClipped, out bool swRejected);
                if (!swRejected)
                {
                    wasClipped = swClipped;
                    return swResult;
                }

                return TryClipWithMargin(
                    cleanPts, roadSegments, origArea, DefaultClearanceMarginMeters, out wasClipped, out _);
            }

            return TryClipWithMargin(
                cleanPts, roadSegments, origArea, clearanceMargin, out wasClipped, out _);
        }

        public static float GetPreferredSidewalkMargin(CanonicalRoadSegment seg)
        {
            if (seg == null || seg.IsNarrowAlley) return DefaultClearanceMarginMeters;
            switch (seg.RoadClass)
            {
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return 0.27f + 1.50f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 0.27f + 1.30f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return 0.27f + 1.00f;
                default:
                    return DefaultClearanceMarginMeters;
            }
        }

        private static Vector3[] TryClipWithMargin(
            Vector3[] cleanPts,
            IReadOnlyList<CanonicalRoadSegment> roadSegments,
            float origArea,
            float explicitMargin,
            out bool wasClipped,
            out bool anyRejectedForArea)
        {
            wasClipped = false;
            anyRejectedForArea = false;

            ComputeBoundsXZ(cleanPts, out Vector2 bMin, out Vector2 bMax, out Vector2 centroid);
            var candidates = new List<ClipCandidate>(4);

            for (int s = 0; s < roadSegments.Count; s++)
            {
                var seg = roadSegments[s];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (IsNonVehicular(seg.RoadClass))
                    continue;

                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth : 4.6f) * 0.5f;
                float margin = explicitMargin < 0f ? GetPreferredSidewalkMargin(seg) : Mathf.Max(0f, explicitMargin);
                float safeHalfW = halfW + margin;

                for (int i = 0; i < seg.Polyline.Length - 1; i++)
                {
                    Vector2 a = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    Vector2 b = new Vector2(seg.Polyline[i + 1].x, seg.Polyline[i + 1].z);
                    Vector2 ab = b - a;
                    float lenSq = ab.sqrMagnitude;
                    if (lenSq < 1e-4f) continue;

                    float segMinX = Mathf.Min(a.x, b.x) - safeHalfW;
                    float segMaxX = Mathf.Max(a.x, b.x) + safeHalfW;
                    float segMinZ = Mathf.Min(a.y, b.y) - safeHalfW;
                    float segMaxZ = Mathf.Max(a.y, b.y) + safeHalfW;
                    if (bMax.x < segMinX || bMin.x > segMaxX || bMax.y < segMinZ || bMin.y > segMaxZ)
                        continue;

                    float len = Mathf.Sqrt(lenSq);
                    Vector2 dir = ab / len;
                    Vector2 leftN = new Vector2(-dir.y, dir.x);
                    float centroidSigned = Vector2.Dot(centroid - a, leftN);
                    if (Mathf.Abs(centroidSigned) < safeHalfW * 0.12f)
                        continue; // Road passes directly through the building center; never delete the building.

                    Vector2 n = centroidSigned >= 0f ? leftN : -leftN;

                    float maxIntrusion = MeasureIntrusionInSpan(cleanPts, a, dir, n, len, safeHalfW);
                    if (maxIntrusion > 0.05f)
                    {
                        candidates.Add(new ClipCandidate
                        {
                            Origin = a,
                            NormalTowardBuilding = n,
                            SafeHalfWidth = safeHalfW,
                            IntrusionDepth = maxIntrusion
                        });
                    }
                }
            }

            if (candidates.Count == 0) return cleanPts;

            // Clip deepest encroachments first for deterministic results across adjacent sub-segments.
            candidates.Sort((x, y) => y.IntrusionDepth.CompareTo(x.IntrusionDepth));

            var poly = new List<Vector2>(cleanPts.Length + 4);
            for (int i = 0; i < cleanPts.Length; i++)
                poly.Add(new Vector2(cleanPts[i].x, cleanPts[i].z));

            float minAllowedArea = Mathf.Max(MinRetainedAreaSqMeters, origArea * MinRetainedAreaRatio);
            var buffer = new List<Vector2>(poly.Count + 4);

            for (int c = 0; c < candidates.Count; c++)
            {
                ClipCandidate cand = candidates[c];
                buffer.Clear();
                ClipAgainstHalfPlane(poly, cand.Origin, cand.NormalTowardBuilding, cand.SafeHalfWidth, buffer);
                RemoveNearDuplicateVertices(buffer);
                if (buffer.Count < 3)
                {
                    anyRejectedForArea = true;
                    continue;
                }

                float newArea = Mathf.Abs(ComputeSignedArea2D(buffer));
                if (newArea < minAllowedArea)
                {
                    anyRejectedForArea = true;
                    continue;
                }

                if (newArea + 0.05f < Mathf.Abs(ComputeSignedArea2D(poly)))
                {
                    poly.Clear();
                    poly.AddRange(buffer);
                    wasClipped = true;
                }
            }

            if (!wasClipped) return cleanPts;

            float baseY = cleanPts[0].y;
            var result = new Vector3[poly.Count];
            for (int i = 0; i < poly.Count; i++)
                result[i] = new Vector3(poly[i].x, baseY, poly[i].y);

            FootprintObbSolver.EnsureCounterClockwiseXZ(result);
            return result;
        }

        private static bool IsNonVehicular(RoadClass rc)
        {
            return rc == RoadClass.Footway ||
                   rc == RoadClass.Cycleway ||
                   rc == RoadClass.Pedestrian ||
                   rc == RoadClass.Track ||
                   rc == RoadClass.Other;
        }

        private static void ComputeBoundsXZ(Vector3[] pts, out Vector2 min, out Vector2 max, out Vector2 centroid)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            Vector2 sum = Vector2.zero;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 p = new Vector2(pts[i].x, pts[i].z);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
                sum += p;
            }
            centroid = sum / pts.Length;
        }

        private static float MeasureIntrusionInSpan(
            Vector3[] pts,
            Vector2 a,
            Vector2 dir,
            Vector2 normalTowardBuilding,
            float segLen,
            float safeHalfW)
        {
            const float endPad = 0.5f;
            float maxIntrusion = 0f;
            int n = pts.Length;

            for (int i = 0; i < n; i++)
            {
                Vector2 p0 = new Vector2(pts[i].x, pts[i].z);
                float along0 = Vector2.Dot(p0 - a, dir);
                float perp0 = Vector2.Dot(p0 - a, normalTowardBuilding);
                if (along0 >= -endPad && along0 <= segLen + endPad && perp0 < safeHalfW)
                {
                    maxIntrusion = Mathf.Max(maxIntrusion, safeHalfW - perp0);
                }

                // Also catch long building walls crossing a road even if both endpoints lie outside safeHalfW.
                Vector2 p1 = new Vector2(pts[(i + 1) % n].x, pts[(i + 1) % n].z);
                float along1 = Vector2.Dot(p1 - a, dir);
                float perp1 = Vector2.Dot(p1 - a, normalTowardBuilding);
                bool spansAlong = Mathf.Max(along0, along1) >= 0f && Mathf.Min(along0, along1) <= segLen;
                if (spansAlong && ((perp0 < safeHalfW && perp1 >= safeHalfW) || (perp1 < safeHalfW && perp0 >= safeHalfW)))
                {
                    float denom = perp1 - perp0;
                    if (Mathf.Abs(denom) > 1e-5f)
                    {
                        float t = Mathf.Clamp01((safeHalfW - perp0) / denom);
                        float alongCross = Mathf.Lerp(along0, along1, t);
                        if (alongCross >= -endPad && alongCross <= segLen + endPad)
                        {
                            maxIntrusion = Mathf.Max(maxIntrusion, 0.2f);
                        }
                    }
                }
            }

            return maxIntrusion;
        }

        private static void ClipAgainstHalfPlane(
            List<Vector2> input,
            Vector2 origin,
            Vector2 normal,
            float threshold,
            List<Vector2> output)
        {
            int count = input.Count;
            if (count == 0) return;

            Vector2 prev = input[count - 1];
            float prevDist = Vector2.Dot(prev - origin, normal) - threshold;
            bool prevInside = prevDist >= 0f;

            for (int i = 0; i < count; i++)
            {
                Vector2 curr = input[i];
                float currDist = Vector2.Dot(curr - origin, normal) - threshold;
                bool currInside = currDist >= 0f;

                if (currInside != prevInside)
                {
                    float denom = prevDist - currDist;
                    float t = Mathf.Abs(denom) > 1e-6f ? Mathf.Clamp01(prevDist / denom) : 0.5f;
                    output.Add(Vector2.Lerp(prev, curr, t));
                }

                if (currInside)
                {
                    output.Add(curr);
                }

                prev = curr;
                prevDist = currDist;
                prevInside = currInside;
            }
        }

        private static void RemoveNearDuplicateVertices(List<Vector2> poly)
        {
            for (int i = poly.Count - 1; i >= 0 && poly.Count > 2; i--)
            {
                int prev = (i - 1 + poly.Count) % poly.Count;
                if ((poly[i] - poly[prev]).sqrMagnitude < 1e-4f)
                    poly.RemoveAt(i);
            }
        }

        private static float ComputeSignedArea2D(List<Vector2> poly)
        {
            float sum = 0f;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % n];
                sum += a.x * b.y - b.x * a.y;
            }
            return sum * 0.5f;
        }
    }
}
