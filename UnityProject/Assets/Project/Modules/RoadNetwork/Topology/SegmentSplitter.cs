using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Output entry of <see cref="SegmentSplitter"/> pairing a canonical segment with its resolved per-lane turn masks.
    /// </summary>
    internal struct SplitSegmentEntry
    {
        public CanonicalRoadSegment Segment;
        public TurnDirection[] ForwardTurns;
        public TurnDirection[] BackwardTurns;
    }

    /// <summary>
    /// Splits source-agnostic road ways at shared grade-layer junction nodes into <see cref="CanonicalRoadSegment"/>s
    /// and resolves lane counts, width, speed limit, and per-lane turn masks.
    /// </summary>
    internal static class SegmentSplitter
    {
        public static List<SplitSegmentEntry> SplitRoadSegments(
            IReadOnlyList<RoadWayInput> roadWays,
            RoadTopologyBuildOptions options,
            RoadNetworkData network,
            out Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>> nodeJunctionRegistry)
        {
            var entries = new List<SplitSegmentEntry>();
            nodeJunctionRegistry = new Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>>();

            if (roadWays == null || roadWays.Count == 0)
            {
                return entries;
            }

            // First pass: index nodes shared by 2+ road ways on the same grade layer.
            // Ways on different layers NEVER share a junction (T-12 Grade Separation).
            var nodeWaysOnLayer = new Dictionary<(ulong nodeId, sbyte layer), HashSet<ulong>>();
            for (int r = 0; r < roadWays.Count; r++)
            {
                RoadWayInput road = roadWays[r];
                if (road == null || road.RawNodeRefs == null) continue;

                for (int n = 0; n < road.RawNodeRefs.Count; n++)
                {
                    ulong refId = road.RawNodeRefs[n];
                    var key = (refId, road.Layer);
                    if (!nodeWaysOnLayer.TryGetValue(key, out var set))
                    {
                        set = new HashSet<ulong>();
                        nodeWaysOnLayer[key] = set;
                    }
                    set.Add(road.WayId);
                }
            }

            RoadWidthCalibrationMode widthMode = options.WidthCalibrationMode;
            float widthScale = options.RoadWidthScale > 0.01f ? options.RoadWidthScale : 1.0f;

            for (int r = 0; r < roadWays.Count; r++)
            {
                RoadWayInput road = roadWays[r];
                if (road == null || road.ValidNodeIds == null || road.ValidNodeIds.Count < 2) continue;

                RoadClass roadClass = road.RoadClass;
                OnewayType oneway = road.Oneway;

                ResolveLaneCounts(road, roadClass, oneway, widthMode,
                    out int forwardLanes, out int backwardLanes, out int totalLanes, out SourceConfidence laneConf);

                ResolveWidth(road, roadClass, oneway, totalLanes, laneConf == SourceConfidence.Explicit, widthMode, widthScale,
                    out float totalWidth, out SourceConfidence widthConf);

                float forwardWidth = totalLanes > 0 ? (totalWidth * forwardLanes / totalLanes) : 0f;
                float backwardWidth = totalLanes > 0 ? (totalWidth * backwardLanes / totalLanes) : 0f;

                ResolveSpeedLimit(road, roadClass, out float speedLimitMps, out SourceConfidence speedConf);

                TurnDirection[] fwdTurns = NormalizeTurnMasks(road.ForwardTurnHints, forwardLanes);
                TurnDirection[] bwdTurns = NormalizeTurnMasks(road.BackwardTurnHints, backwardLanes);

                // Slice the way at intermediate junction nodes into sub-segments
                SliceAtJunctionNodes(road, nodeWaysOnLayer, out var subNodeSlices, out var subPolySlices);

                for (int sliceIdx = 0; sliceIdx < subNodeSlices.Count; sliceIdx++)
                {
                    var sliceNodes = subNodeSlices[sliceIdx];
                    var slicePolys = subPolySlices[sliceIdx];

                    float length = 0.0f;
                    for (int i = 0; i < slicePolys.Count - 1; i++)
                    {
                        length += Vector3.Distance(slicePolys[i], slicePolys[i + 1]);
                    }

                    var segment = new CanonicalRoadSegment
                    {
                        SegmentId = CanonicalRoadSegment.CreateStableId(road.WayId, sliceIdx),
                        OsmWayId = road.WayId,
                        SubSegmentIndex = sliceIdx,
                        RoadName = road.RoadName ?? "",
                        RoadClass = roadClass,
                        AlleyKind = widthMode == RoadWidthCalibrationMode.VietnamUrbanRealistic && roadClass == RoadClass.Service
                            ? road.AlleyKind : ServiceAlleyKind.None,
                        Oneway = oneway,
                        ForwardLaneCount = forwardLanes,
                        BackwardLaneCount = backwardLanes,
                        TotalLaneCount = totalLanes,
                        TotalWidth = totalWidth,
                        ForwardWidth = forwardWidth,
                        BackwardWidth = backwardWidth,
                        SpeedLimitMps = speedLimitMps,
                        Layer = road.Layer,
                        IsBridge = road.IsBridge,
                        IsTunnel = road.IsTunnel,
                        IsRoundabout = road.IsRoundabout,
                        Polyline = slicePolys.ToArray(),
                        OsmNodeIds = sliceNodes.ToArray(),
                        Length = length,
                        LaneConfidence = laneConf,
                        WidthConfidence = widthConf,
                        SpeedConfidence = speedConf
                    };

                    network.Segments.Add(segment);
                    entries.Add(new SplitSegmentEntry
                    {
                        Segment = segment,
                        ForwardTurns = fwdTurns,
                        BackwardTurns = bwdTurns
                    });

                    RegisterJunctionEndpoint(nodeJunctionRegistry, segment.StartNodeId, segment.Layer, segment);
                    RegisterJunctionEndpoint(nodeJunctionRegistry, segment.EndNodeId, segment.Layer, segment);
                }
            }

            return entries;
        }

        private static TurnDirection[] NormalizeTurnMasks(TurnDirection[] hints, int expectedCount)
        {
            TurnDirection[] turns = new TurnDirection[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                turns[i] = TurnDirection.All; // Default allow all if unspecified
            }

            if (hints == null || hints.Length == 0) return turns;

            int count = Math.Min(hints.Length, expectedCount);
            for (int i = 0; i < count; i++)
            {
                if (hints[i] != TurnDirection.None)
                {
                    turns[i] = hints[i];
                }
            }

            return turns;
        }

        private static void ResolveLaneCounts(
            RoadWayInput road,
            RoadClass roadClass,
            OnewayType oneway,
            RoadWidthCalibrationMode widthMode,
            out int forwardLanes,
            out int backwardLanes,
            out int totalLanes,
            out SourceConfidence laneConf)
        {
            if (road.ExplicitForwardLanes.HasValue && road.ExplicitBackwardLanes.HasValue)
            {
                forwardLanes = Math.Max(1, road.ExplicitForwardLanes.Value);
                backwardLanes = Math.Max(1, road.ExplicitBackwardLanes.Value);
                totalLanes = forwardLanes + backwardLanes;
                laneConf = SourceConfidence.Explicit;
            }
            else if (road.ExplicitTotalLanes.HasValue)
            {
                totalLanes = Math.Max(1, road.ExplicitTotalLanes.Value);
                laneConf = SourceConfidence.Explicit;

                if (oneway == OnewayType.Forward)
                {
                    forwardLanes = totalLanes;
                    backwardLanes = 0;
                }
                else if (oneway == OnewayType.Backward)
                {
                    forwardLanes = 0;
                    backwardLanes = totalLanes;
                }
                else
                {
                    if (totalLanes % 2 == 0)
                    {
                        forwardLanes = totalLanes / 2;
                        backwardLanes = totalLanes / 2;
                    }
                    else
                    {
                        forwardLanes = (totalLanes + 1) / 2;
                        backwardLanes = totalLanes / 2;
                    }
                }
            }
            else
            {
                totalLanes = RoadWidthProfile.GetDefaultTotalLanes(roadClass, oneway, widthMode);
                laneConf = SourceConfidence.Inferred;

                if (oneway == OnewayType.Forward)
                {
                    forwardLanes = totalLanes;
                    backwardLanes = 0;
                }
                else if (oneway == OnewayType.Backward)
                {
                    forwardLanes = 0;
                    backwardLanes = totalLanes;
                }
                else
                {
                    forwardLanes = Math.Max(1, totalLanes / 2);
                    backwardLanes = Math.Max(1, totalLanes / 2);
                    totalLanes = forwardLanes + backwardLanes;
                }
            }
        }

        private static void ResolveWidth(
            RoadWayInput road,
            RoadClass roadClass,
            OnewayType oneway,
            int totalLanes,
            bool hasExplicitLanes,
            RoadWidthCalibrationMode widthMode,
            float widthScale,
            out float totalWidth,
            out SourceConfidence widthConf)
        {
            if (road.ExplicitWidthMeters.HasValue && road.ExplicitWidthMeters.Value > 0.0f)
            {
                totalWidth = road.ExplicitWidthMeters.Value;
                widthConf = SourceConfidence.Explicit;
                return;
            }

            totalWidth = RoadWidthProfile.ResolveInferredWidth(
                roadClass,
                oneway,
                totalLanes,
                hasExplicitLanes,
                widthMode,
                widthScale,
                road.AlleyKind);
            widthConf = SourceConfidence.Inferred;
        }

        private static void ResolveSpeedLimit(
            RoadWayInput road,
            RoadClass roadClass,
            out float speedLimitMps,
            out SourceConfidence speedConf)
        {
            if (road.ExplicitSpeedLimitMps.HasValue && road.ExplicitSpeedLimitMps.Value > 0.0f)
            {
                speedLimitMps = road.ExplicitSpeedLimitMps.Value;
                speedConf = SourceConfidence.Explicit;
                return;
            }

            speedLimitMps = roadClass.GetDefaultSpeedLimitMps();
            speedConf = SourceConfidence.Inferred;
        }

        private static void SliceAtJunctionNodes(
            RoadWayInput road,
            Dictionary<(ulong nodeId, sbyte layer), HashSet<ulong>> nodeWaysOnLayer,
            out List<List<ulong>> subNodeSlices,
            out List<List<Vector3>> subPolySlices)
        {
            subNodeSlices = new List<List<ulong>>();
            subPolySlices = new List<List<Vector3>>();

            var curNodes = new List<ulong> { road.ValidNodeIds[0] };
            var curPolys = new List<Vector3> { road.PolylinePoints[0] };

            for (int i = 1; i < road.ValidNodeIds.Count; i++)
            {
                curNodes.Add(road.ValidNodeIds[i]);
                curPolys.Add(road.PolylinePoints[i]);

                bool isJunctionNode = nodeWaysOnLayer.TryGetValue((road.ValidNodeIds[i], road.Layer), out var waySet) && waySet.Count >= 2;
                if (isJunctionNode && i < road.ValidNodeIds.Count - 1)
                {
                    subNodeSlices.Add(curNodes);
                    subPolySlices.Add(curPolys);

                    curNodes = new List<ulong> { road.ValidNodeIds[i] };
                    curPolys = new List<Vector3> { road.PolylinePoints[i] };
                }
            }

            subNodeSlices.Add(curNodes);
            subPolySlices.Add(curPolys);
        }

        private static void RegisterJunctionEndpoint(
            Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>> registry,
            ulong nodeId,
            sbyte layer,
            CanonicalRoadSegment segment)
        {
            var key = (nodeId, layer);
            if (!registry.TryGetValue(key, out var list))
            {
                list = new List<CanonicalRoadSegment>();
                registry[key] = list;
            }
            list.Add(segment);
        }
    }
}
