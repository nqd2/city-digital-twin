using System.Collections.Generic;
using Project.Runtime.MapData;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Pure-geometry width taper solver for same-axis vehicular road width reductions
    /// (e.g. a 21m 6-lane Primary segment narrowing into a 10.5m 3-lane Primary segment).
    /// Shared across RoadGeometryGenerator (asphalt + markings) and SidewalkAndKerbGenerator (kerb + sidewalk)
    /// with zero UnityEditor dependencies so it moves cleanly into Runtime Geometry Core.
    /// </summary>
    public sealed class RoadWidthTaperSolver
    {
        public const float MinDeltaToTaper = 0.85f;
        public const float MinTaperLength = 18.0f;
        public const float MaxTaperLength = 35.0f;
        public const float MaxTaperLengthRatio = 0.45f;
        public const float SameAxisMinDot = 0.85f;

        public struct SegmentTaper
        {
            public float BaseLeftOff;
            public float BaseRightOff;
            public float StartLeftOff;
            public float StartRightOff;
            public float EndLeftOff;
            public float EndRightOff;
            public float StartTaperLen;
            public float EndTaperLen;

            public bool HasStartTaper => StartTaperLen > 0.1f;
            public bool HasEndTaper => EndTaperLen > 0.1f;
            public bool HasAnyTaper => HasStartTaper || HasEndTaper;
        }

        private readonly Dictionary<long, SegmentTaper> _tapers = new Dictionary<long, SegmentTaper>();

        public static RoadWidthTaperSolver Build(RoadNetworkData data)
        {
            var solver = new RoadWidthTaperSolver();
            if (data?.Segments == null || data.Junctions == null) return solver;

            var segMap = new Dictionary<long, CanonicalRoadSegment>(data.Segments.Count);
            foreach (var seg in data.Segments)
            {
                if (seg != null && IsVehicularGround(seg))
                {
                    segMap[seg.SegmentId] = seg;
                }
            }

            foreach (var seg in segMap.Values)
            {
                GetBaseOffsets(seg, out float baseLeft, out float baseRight);
                float segLen = ComputePolylineLength(seg.Polyline);
                if (segLen < 8.0f) continue;

                var taper = new SegmentTaper
                {
                    BaseLeftOff = baseLeft,
                    BaseRightOff = baseRight,
                    StartLeftOff = baseLeft,
                    StartRightOff = baseRight,
                    EndLeftOff = baseLeft,
                    EndRightOff = baseRight,
                    StartTaperLen = 0f,
                    EndTaperLen = 0f
                };

                // Inspect start junction
                if (TryFindSameAxisNarrowerNeighbor(seg, atEnd: false, data, segMap, out float sLeft, out float sRight))
                {
                    taper.StartLeftOff = sLeft;
                    taper.StartRightOff = sRight;
                    taper.StartTaperLen = ComputeTaperLength(segLen);
                }

                // Inspect end junction
                if (TryFindSameAxisNarrowerNeighbor(seg, atEnd: true, data, segMap, out float eLeft, out float eRight))
                {
                    taper.EndLeftOff = eLeft;
                    taper.EndRightOff = eRight;
                    taper.EndTaperLen = ComputeTaperLength(segLen);
                }

                // Prevent start & end tapers from overlapping on medium-length segments
                if (taper.HasStartTaper && taper.HasEndTaper && taper.StartTaperLen + taper.EndTaperLen > segLen * 0.9f)
                {
                    float half = segLen * 0.45f;
                    taper.StartTaperLen = Mathf.Min(taper.StartTaperLen, half);
                    taper.EndTaperLen = Mathf.Min(taper.EndTaperLen, half);
                }

                if (taper.HasAnyTaper)
                {
                    solver._tapers[seg.SegmentId] = taper;
                }
            }

            return solver;
        }

        public bool HasTaper(long segmentId) => _tapers.ContainsKey(segmentId);

        public bool TryGetTaper(long segmentId, out SegmentTaper taper) => _tapers.TryGetValue(segmentId, out taper);

        public void EvaluateOffsets(
            long segmentId,
            float distAlong,
            float totalLen,
            float baseLeft,
            float baseRight,
            out float leftOff,
            out float rightOff)
        {
            leftOff = baseLeft;
            rightOff = baseRight;
            if (!_tapers.TryGetValue(segmentId, out var taper) || totalLen <= 1e-3f)
                return;

            if (taper.HasStartTaper && distAlong < taper.StartTaperLen)
            {
                float u = Mathf.Clamp01(distAlong / taper.StartTaperLen);
                float s = SmoothStep(u);
                leftOff = Mathf.Lerp(taper.StartLeftOff, taper.BaseLeftOff, s);
                rightOff = Mathf.Lerp(taper.StartRightOff, taper.BaseRightOff, s);
            }

            if (taper.HasEndTaper && distAlong > totalLen - taper.EndTaperLen)
            {
                float u = Mathf.Clamp01((distAlong - (totalLen - taper.EndTaperLen)) / taper.EndTaperLen);
                float s = SmoothStep(u);
                leftOff = Mathf.Lerp(leftOff, taper.EndLeftOff, s);
                rightOff = Mathf.Lerp(rightOff, taper.EndRightOff, s);
            }
        }

        public float EvaluateMaxHalfWidth(long segmentId, float distAlong, float totalLen, float baseHalfWidth)
        {
            if (!_tapers.TryGetValue(segmentId, out var taper))
                return baseHalfWidth;

            EvaluateOffsets(segmentId, distAlong, totalLen, taper.BaseLeftOff, taper.BaseRightOff, out float l, out float r);
            return Mathf.Max(l, r);
        }

        public static void GetBaseOffsets(CanonicalRoadSegment seg, out float leftOff, out float rightOff)
        {
            float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
            rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
            leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
        }

        private static bool TryFindSameAxisNarrowerNeighbor(
            CanonicalRoadSegment seg,
            bool atEnd,
            RoadNetworkData data,
            Dictionary<long, CanonicalRoadSegment> segMap,
            out float targetLeftOff,
            out float targetRightOff)
        {
            GetBaseOffsets(seg, out targetLeftOff, out targetRightOff);

            Vector3 myEndpoint = atEnd ? seg.Polyline[seg.Polyline.Length - 1] : seg.Polyline[0];
            Vector3 myTangent = atEnd
                ? FlattenNormalize(seg.Polyline[seg.Polyline.Length - 1] - seg.Polyline[seg.Polyline.Length - 2])
                : FlattenNormalize(seg.Polyline[1] - seg.Polyline[0]);

            if (myTangent.sqrMagnitude < 0.5f) return false;

            // Locate matching junction within 1.0m of myEndpoint
            CanonicalJunction matchedJunc = null;
            float bestDistSq = 1.0f;
            for (int j = 0; j < data.Junctions.Count; j++)
            {
                var junc = data.Junctions[j];
                if (junc == null || junc.Layer != seg.Layer || junc.ConnectedSegmentIds == null) continue;
                float dSq = SqrDistXZ(junc.Position, myEndpoint);
                if (dSq < bestDistSq && junc.ConnectedSegmentIds.Contains(seg.SegmentId))
                {
                    bestDistSq = dSq;
                    matchedJunc = junc;
                }
            }
            if (matchedJunc == null) return false;

            float bestAlign = SameAxisMinDot;
            bool foundNarrower = false;
            float bestLeft = targetLeftOff;
            float bestRight = targetRightOff;

            foreach (long otherId in matchedJunc.ConnectedSegmentIds)
            {
                if (otherId == seg.SegmentId || !segMap.TryGetValue(otherId, out var other)) continue;
                if (other.Layer != seg.Layer) continue;

                // Determine which end of 'other' touches this junction
                float dStart = SqrDistXZ(other.Polyline[0], matchedJunc.Position);
                float dEnd = SqrDistXZ(other.Polyline[other.Polyline.Length - 1], matchedJunc.Position);
                bool otherStartsHere = dStart <= dEnd;

                // Direction going OUT of the junction along 'other'
                Vector3 otherAwayDir = otherStartsHere
                    ? FlattenNormalize(other.Polyline[1] - other.Polyline[0])
                    : FlattenNormalize(other.Polyline[other.Polyline.Length - 2] - other.Polyline[other.Polyline.Length - 1]);

                // Direction going OUT of the junction along 'mySeg'
                Vector3 myAwayDir = atEnd ? -myTangent : myTangent;

                // Continuation along the same straight axis means away directions are anti-parallel (dot < -SameAxisMinDot)
                float continuationDot = -Vector3.Dot(myAwayDir, otherAwayDir);
                if (continuationDot < bestAlign) continue;

                // Check whether 'other' polyline runs in the same direction as 'seg' to align left/right sides
                Vector3 otherForward = otherStartsHere ? otherAwayDir : -otherAwayDir;
                bool sameOrientation = Vector3.Dot(myTangent, otherForward) >= 0f;

                GetBaseOffsets(other, out float oLeft, out float oRight);
                float mappedLeft = sameOrientation ? oLeft : oRight;
                float mappedRight = sameOrientation ? oRight : oLeft;

                if (mappedLeft < targetLeftOff - MinDeltaToTaper || mappedRight < targetRightOff - MinDeltaToTaper)
                {
                    bestAlign = continuationDot;
                    bestLeft = Mathf.Min(targetLeftOff, mappedLeft);
                    bestRight = Mathf.Min(targetRightOff, mappedRight);
                    foundNarrower = true;
                }
            }

            if (foundNarrower)
            {
                targetLeftOff = bestLeft;
                targetRightOff = bestRight;
                return true;
            }
            return false;
        }

        private static bool IsVehicularGround(CanonicalRoadSegment seg)
        {
            if (seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) return false;
            return seg.RoadClass != RoadClass.Footway
                && seg.RoadClass != RoadClass.Cycleway
                && seg.RoadClass != RoadClass.Pedestrian
                && seg.RoadClass != RoadClass.Track
                && seg.RoadClass != RoadClass.Other;
        }

        private static float ComputeTaperLength(float segLen)
        {
            return Mathf.Clamp(segLen * MaxTaperLengthRatio, Mathf.Min(MinTaperLength, segLen * 0.45f), MaxTaperLength);
        }

        private static float SmoothStep(float u) => u * u * (3f - 2f * u);

        private static float ComputePolylineLength(Vector3[] poly)
        {
            float sum = 0f;
            for (int i = 1; i < poly.Length; i++)
            {
                Vector3 d = poly[i] - poly[i - 1];
                d.y = 0f;
                sum += d.magnitude;
            }
            return sum;
        }

        private static Vector3 FlattenNormalize(Vector3 v)
        {
            v.y = 0f;
            float sq = v.sqrMagnitude;
            return sq > 1e-6f ? v / Mathf.Sqrt(sq) : Vector3.zero;
        }

        private static float SqrDistXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }
    }
}
