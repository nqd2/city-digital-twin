using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork
{
    /// <summary>
    /// Pure-geometry width taper solver for same-axis vehicular road width reductions
    /// (e.g. a 21m 6-lane Primary segment narrowing into a 10.5m 3-lane Primary segment).
    /// Shared across road ribbons, markings, junction surfaces, sidewalks, and traffic lane adaptation.
    /// </summary>
    public sealed class RoadWidthTaperSolver
    {
        public const float MinDeltaToTaper = 0.85f;
        public const float MinTaperLength = 18.0f;
        public const float MaxTaperLength = 35.0f;
        public const float MaxTaperLengthRatio = 0.45f;
        public const float SameAxisMinDot = 0.85f;
        public const float MaxPinchHealLength = 90.0f;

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

            // Pre-pass: heal short pinched arterial connectors (e.g. untagged OSM junction links)
            // sandwiched between two wider same-axis arterial continuations so neither the connector
            // nor its wider neighbors pinch into an hourglass bottleneck.
            var effectiveOffsets = new Dictionary<long, Vector2>(segMap.Count);
            foreach (var kv in segMap)
            {
                GetBaseOffsets(kv.Value, out float bl, out float br);
                effectiveOffsets[kv.Key] = new Vector2(bl, br);
            }

            var healedSegments = new HashSet<long>();
            for (int pass = 0; pass < 2; pass++)
            {
                bool anyHealed = false;
                foreach (var seg in segMap.Values)
                {
                    if (!IsArterialCorridor(seg.RoadClass)) continue;
                    float segLen = ComputePolylineLengthXZ(seg.Polyline);
                    if (segLen <= 0.5f || segLen > MaxPinchHealLength) continue;

                    Vector2 cur = effectiveOffsets[seg.SegmentId];
                    if (TryFindSameAxisWiderNeighbor(seg, atEnd: false, data, segMap, effectiveOffsets, out float sLeft, out float sRight) &&
                        TryFindSameAxisWiderNeighbor(seg, atEnd: true, data, segMap, effectiveOffsets, out float eLeft, out float eRight))
                    {
                        float healedLeft = Mathf.Max(cur.x, Mathf.Min(sLeft, eLeft));
                        float healedRight = Mathf.Max(cur.y, Mathf.Min(sRight, eRight));
                        if (healedLeft > cur.x + MinDeltaToTaper * 0.5f || healedRight > cur.y + MinDeltaToTaper * 0.5f)
                        {
                            effectiveOffsets[seg.SegmentId] = new Vector2(healedLeft, healedRight);
                            healedSegments.Add(seg.SegmentId);
                            anyHealed = true;
                        }
                    }
                }
                if (!anyHealed) break;
            }

            foreach (var seg in segMap.Values)
            {
                Vector2 eff = effectiveOffsets[seg.SegmentId];
                float baseLeft = eff.x;
                float baseRight = eff.y;
                float segLen = ComputePolylineLengthXZ(seg.Polyline);
                bool wasHealed = healedSegments.Contains(seg.SegmentId);
                if (segLen < 8.0f && !wasHealed) continue;

                var taper = new SegmentTaper
                {
                    BaseLeftOff = baseLeft,
                    BaseRightOff = baseRight,
                    StartLeftOff = baseLeft,
                    StartRightOff = baseRight,
                    EndLeftOff = baseLeft,
                    EndRightOff = baseRight,
                    StartTaperLen = wasHealed ? 0.2f : 0f,
                    EndTaperLen = 0f
                };

                if (segLen >= 8.0f && TryFindSameAxisNarrowerNeighbor(seg, atEnd: false, data, segMap, effectiveOffsets, out float sLeft, out float sRight))
                {
                    taper.StartLeftOff = sLeft;
                    taper.StartRightOff = sRight;
                    taper.StartTaperLen = ComputeTaperLength(segLen);
                }

                if (segLen >= 8.0f && TryFindSameAxisNarrowerNeighbor(seg, atEnd: true, data, segMap, effectiveOffsets, out float eLeft, out float eRight))
                {
                    taper.EndLeftOff = eLeft;
                    taper.EndRightOff = eRight;
                    taper.EndTaperLen = ComputeTaperLength(segLen);
                }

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

            leftOff = taper.BaseLeftOff;
            rightOff = taper.BaseRightOff;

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

        /// <summary>
        /// Evaluates a tapered lateral offset (meters from centerline; positive = right of forward, negative = left)
        /// at arc-length <paramref name="distAlong"/> given an untapered <paramref name="baseOffset"/>.
        /// Matches both two-way split offsets and one-way span interpolation.
        /// </summary>
        public float EvaluateScaledLateralOffset(
            long segmentId,
            float distAlong,
            float totalLen,
            float baseOffset,
            bool isOneway)
        {
            if (!_tapers.TryGetValue(segmentId, out var taper) || totalLen <= 1e-3f)
                return baseOffset;

            EvaluateOffsets(segmentId, distAlong, totalLen, taper.BaseLeftOff, taper.BaseRightOff, out float curLeft, out float curRight);

            if (isOneway)
            {
                float baseSpan = taper.BaseLeftOff + taper.BaseRightOff;
                if (baseSpan <= 1e-3f) return baseOffset;
                float u = Mathf.Clamp01((baseOffset + taper.BaseLeftOff) / baseSpan);
                return Mathf.Lerp(-curLeft, curRight, u);
            }

            if (baseOffset > 0f && taper.BaseRightOff > 1e-3f)
                return baseOffset * (curRight / taper.BaseRightOff);
            if (baseOffset < 0f && taper.BaseLeftOff > 1e-3f)
                return baseOffset * (curLeft / taper.BaseLeftOff);
            return baseOffset;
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
            Dictionary<long, Vector2> effectiveOffsets,
            out float targetLeftOff,
            out float targetRightOff)
        {
            Vector2 selfEff = effectiveOffsets[seg.SegmentId];
            targetLeftOff = selfEff.x;
            targetRightOff = selfEff.y;

            Vector3 myEndpoint = atEnd ? seg.Polyline[seg.Polyline.Length - 1] : seg.Polyline[0];
            Vector3 myTangent = atEnd
                ? FlattenNormalize(seg.Polyline[seg.Polyline.Length - 1] - seg.Polyline[seg.Polyline.Length - 2])
                : FlattenNormalize(seg.Polyline[1] - seg.Polyline[0]);

            if (myTangent.sqrMagnitude < 0.5f) return false;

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
            bool foundContinuation = false;
            float bestLeft = targetLeftOff;
            float bestRight = targetRightOff;
            float bestSpan = -1f;

            // First find the actual primary same-axis continuation at this junction regardless of width.
            // Never fall through past a straight-ahead same-width arterial continuation to a narrower
            // shallow-angle slip road or side street (e.g. a 25-degree turn ramp at dot ~ 0.87-0.95).
            foreach (long otherId in matchedJunc.ConnectedSegmentIds)
            {
                if (otherId == seg.SegmentId || !segMap.TryGetValue(otherId, out var other)) continue;
                if (other.Layer != seg.Layer) continue;

                float dStart = SqrDistXZ(other.Polyline[0], matchedJunc.Position);
                float dEnd = SqrDistXZ(other.Polyline[other.Polyline.Length - 1], matchedJunc.Position);
                bool otherStartsHere = dStart <= dEnd;

                Vector3 otherAwayDir = otherStartsHere
                    ? FlattenNormalize(other.Polyline[1] - other.Polyline[0])
                    : FlattenNormalize(other.Polyline[other.Polyline.Length - 2] - other.Polyline[other.Polyline.Length - 1]);

                Vector3 myAwayDir = atEnd ? -myTangent : myTangent;
                float continuationDot = -Vector3.Dot(myAwayDir, otherAwayDir);
                if (continuationDot < SameAxisMinDot) continue;

                Vector3 otherForward = otherStartsHere ? otherAwayDir : -otherAwayDir;
                bool sameOrientation = Vector3.Dot(myTangent, otherForward) >= 0f;

                Vector2 oEff = effectiveOffsets[other.SegmentId];
                float mappedLeft = sameOrientation ? oEff.x : oEff.y;
                float mappedRight = sameOrientation ? oEff.y : oEff.x;
                float span = mappedLeft + mappedRight;

                bool clearlyBetterAlign = !foundContinuation || continuationDot > bestAlign + 0.02f;
                bool tiePreferWider = foundContinuation && Mathf.Abs(continuationDot - bestAlign) <= 0.02f && span > bestSpan;
                if (clearlyBetterAlign || tiePreferWider)
                {
                    bestAlign = continuationDot;
                    bestSpan = span;
                    bestLeft = mappedLeft;
                    bestRight = mappedRight;
                    foundContinuation = true;
                }
            }

            if (foundContinuation &&
                (bestLeft < targetLeftOff - MinDeltaToTaper || bestRight < targetRightOff - MinDeltaToTaper))
            {
                targetLeftOff = Mathf.Min(targetLeftOff, bestLeft);
                targetRightOff = Mathf.Min(targetRightOff, bestRight);
                return true;
            }
            return false;
        }

        private static bool TryFindSameAxisWiderNeighbor(
            CanonicalRoadSegment seg,
            bool atEnd,
            RoadNetworkData data,
            Dictionary<long, CanonicalRoadSegment> segMap,
            Dictionary<long, Vector2> effectiveOffsets,
            out float neighborLeftOff,
            out float neighborRightOff)
        {
            Vector2 selfEff = effectiveOffsets[seg.SegmentId];
            neighborLeftOff = selfEff.x;
            neighborRightOff = selfEff.y;

            Vector3 myEndpoint = atEnd ? seg.Polyline[seg.Polyline.Length - 1] : seg.Polyline[0];
            Vector3 myTangent = atEnd
                ? FlattenNormalize(seg.Polyline[seg.Polyline.Length - 1] - seg.Polyline[seg.Polyline.Length - 2])
                : FlattenNormalize(seg.Polyline[1] - seg.Polyline[0]);
            if (myTangent.sqrMagnitude < 0.5f) return false;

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
            bool foundWider = false;
            float bestLeft = neighborLeftOff;
            float bestRight = neighborRightOff;

            foreach (long otherId in matchedJunc.ConnectedSegmentIds)
            {
                if (otherId == seg.SegmentId || !segMap.TryGetValue(otherId, out var other)) continue;
                if (other.Layer != seg.Layer || !IsArterialCorridor(other.RoadClass)) continue;
                if (other.Oneway != seg.Oneway) continue;

                float dStart = SqrDistXZ(other.Polyline[0], matchedJunc.Position);
                float dEnd = SqrDistXZ(other.Polyline[other.Polyline.Length - 1], matchedJunc.Position);
                bool otherStartsHere = dStart <= dEnd;

                Vector3 otherAwayDir = otherStartsHere
                    ? FlattenNormalize(other.Polyline[1] - other.Polyline[0])
                    : FlattenNormalize(other.Polyline[other.Polyline.Length - 2] - other.Polyline[other.Polyline.Length - 1]);

                Vector3 myAwayDir = atEnd ? -myTangent : myTangent;
                float continuationDot = -Vector3.Dot(myAwayDir, otherAwayDir);
                if (continuationDot < bestAlign) continue;

                Vector3 otherForward = otherStartsHere ? otherAwayDir : -otherAwayDir;
                bool sameOrientation = Vector3.Dot(myTangent, otherForward) >= 0f;

                Vector2 oEff = effectiveOffsets[other.SegmentId];
                float mappedLeft = sameOrientation ? oEff.x : oEff.y;
                float mappedRight = sameOrientation ? oEff.y : oEff.x;

                if (mappedLeft > selfEff.x + MinDeltaToTaper || mappedRight > selfEff.y + MinDeltaToTaper)
                {
                    bestAlign = continuationDot;
                    bestLeft = Mathf.Max(selfEff.x, mappedLeft);
                    bestRight = Mathf.Max(selfEff.y, mappedRight);
                    foundWider = true;
                }
            }

            if (foundWider)
            {
                neighborLeftOff = bestLeft;
                neighborRightOff = bestRight;
                return true;
            }
            return false;
        }

        private static bool IsArterialCorridor(RoadClass rc)
        {
            return rc == RoadClass.Motorway ||
                   rc == RoadClass.Trunk ||
                   rc == RoadClass.Primary ||
                   rc == RoadClass.Secondary ||
                   rc == RoadClass.Tertiary;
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

        private static float ComputePolylineLengthXZ(Vector3[] poly)
        {
            if (poly == null || poly.Length < 2) return 0f;
            float len = 0f;
            for (int i = 1; i < poly.Length; i++)
            {
                float dx = poly[i].x - poly[i - 1].x;
                float dz = poly[i].z - poly[i - 1].z;
                len += Mathf.Sqrt(dx * dx + dz * dz);
            }
            return len;
        }

        private static Vector3 FlattenNormalize(Vector3 v)
        {
            v.y = 0f;
            float magSq = v.sqrMagnitude;
            if (magSq < 1e-8f) return Vector3.zero;
            return v / Mathf.Sqrt(magSq);
        }

        private static float SqrDistXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }
    }
}
