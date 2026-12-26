using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Generates directed forward and backward <see cref="CanonicalLane"/> centerlines for road segments.
    /// </summary>
    internal static class LaneTopologyBuilder
    {
        public static void BuildLanes(IReadOnlyList<SplitSegmentEntry> segmentEntries, RoadNetworkData network)
        {
            if (segmentEntries == null || network == null) return;

            for (int i = 0; i < segmentEntries.Count; i++)
            {
                var entry = segmentEntries[i];
                var segment = entry.Segment;

                // Create Forward Lanes (Travel Direction: +1, following polyline)
                float fwdLaneWidth = segment.ForwardLaneCount > 0
                    ? (segment.ForwardWidth / segment.ForwardLaneCount)
                    : segment.RoadClass.GetDefaultLaneWidth();

                for (int l = 0; l < segment.ForwardLaneCount; l++)
                {
                    string laneId = CanonicalLane.GenerateLaneId(segment.SegmentId, +1, l);
                    float offset = ComputeLateralOffset(+1, l, segment.ForwardLaneCount, fwdLaneWidth, segment.Oneway, segment.TotalWidth);
                    Vector3[] laneCenterline = OffsetPolyline(segment.Polyline, offset);

                    var lane = new CanonicalLane
                    {
                        LaneId = laneId,
                        ParentSegmentId = segment.SegmentId,
                        OsmWayId = segment.OsmWayId,
                        RelativeLaneIndex = l,
                        TravelDirection = +1,
                        Width = fwdLaneWidth,
                        SpeedLimitMps = segment.SpeedLimitMps,
                        TurnMask = entry.ForwardTurns[l],
                        Centerline = laneCenterline,
                        Length = ComputePolylineLength(laneCenterline),
                        Confidence = segment.LaneConfidence
                    };

                    segment.ForwardLaneIds.Add(laneId);
                    network.Lanes.Add(lane);
                }

                // Create Backward Lanes (Travel Direction: -1)
                float bwdLaneWidth = segment.BackwardLaneCount > 0
                    ? (segment.BackwardWidth / segment.BackwardLaneCount)
                    : segment.RoadClass.GetDefaultLaneWidth();

                for (int l = 0; l < segment.BackwardLaneCount; l++)
                {
                    string laneId = CanonicalLane.GenerateLaneId(segment.SegmentId, -1, l);
                    float offset = ComputeLateralOffset(-1, l, segment.BackwardLaneCount, bwdLaneWidth, segment.Oneway, segment.TotalWidth);
                    Vector3[] laneCenterline = OffsetPolyline(segment.Polyline, offset);

                    // Reverse centerline order so index 0 is entrance, index last is exit
                    Array.Reverse(laneCenterline);

                    var lane = new CanonicalLane
                    {
                        LaneId = laneId,
                        ParentSegmentId = segment.SegmentId,
                        OsmWayId = segment.OsmWayId,
                        RelativeLaneIndex = l,
                        TravelDirection = -1,
                        Width = bwdLaneWidth,
                        SpeedLimitMps = segment.SpeedLimitMps,
                        TurnMask = entry.BackwardTurns[l],
                        Centerline = laneCenterline,
                        Length = ComputePolylineLength(laneCenterline),
                        Confidence = segment.LaneConfidence
                    };

                    segment.BackwardLaneIds.Add(laneId);
                    network.Lanes.Add(lane);
                }
            }
        }

        public static float ComputeLateralOffset(int direction, int laneIndex, int laneCount, float laneWidth, OnewayType oneway, float totalWidth)
        {
            if (oneway == OnewayType.Forward)
            {
                // Leftmost is at -totalWidth / 2
                return -totalWidth * 0.5f + (laneIndex + 0.5f) * laneWidth;
            }
            if (oneway == OnewayType.Backward)
            {
                // One-way backward: lanes span [-totalWidth/2, +totalWidth/2]
                return -totalWidth * 0.5f + (laneIndex + 0.5f) * laneWidth;
            }

            // Two-way road: divider at 0
            if (direction > 0)
            {
                // Forward lanes to the right: positive offset
                return (laneIndex + 0.5f) * laneWidth;
            }

            // Backward lanes to the left: negative offset
            return -(laneIndex + 0.5f) * laneWidth;
        }

        public static Vector3[] OffsetPolyline(Vector3[] polyline, float lateralOffset)
        {
            if (polyline == null || polyline.Length == 0) return Array.Empty<Vector3>();
            if (polyline.Length == 1 || Math.Abs(lateralOffset) < 1e-4f)
            {
                Vector3[] copy = new Vector3[polyline.Length];
                Array.Copy(polyline, copy, polyline.Length);
                return copy;
            }

            Vector3[] result = new Vector3[polyline.Length];
            for (int i = 0; i < polyline.Length; i++)
            {
                Vector3 forward;
                if (i == 0) forward = (polyline[1] - polyline[0]).normalized;
                else if (i == polyline.Length - 1) forward = (polyline[i] - polyline[i - 1]).normalized;
                else forward = (polyline[i + 1] - polyline[i - 1]).normalized;

                // Unity Left-Handed: Cross(Up, Forward) = Right
                Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
                result[i] = polyline[i] + right * lateralOffset;
            }

            return result;
        }

        public static float ComputePolylineLength(Vector3[] points)
        {
            if (points == null || points.Length < 2) return 0f;
            float sum = 0f;
            for (int i = 0; i < points.Length - 1; i++)
            {
                sum += Vector3.Distance(points[i], points[i + 1]);
            }
            return sum;
        }
    }
}
