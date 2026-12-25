using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Map.Extraction;
using Project.Map.Osm;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Output entry of <see cref="SegmentSplitter"/> pairing a canonical segment with its parsed turn:lanes masks.
    /// </summary>
    public struct SplitSegmentEntry
    {
        public CanonicalRoadSegment Segment;
        public TurnDirection[] ForwardTurns;
        public TurnDirection[] BackwardTurns;
    }

    /// <summary>
    /// Splits extracted OSM road ways at shared grade-layer junction nodes into <see cref="CanonicalRoadSegment"/>s
    /// and resolves road class, directionality, lane counts, width, speed limit, and turn masks.
    /// </summary>
    public static class SegmentSplitter
    {
        public static List<SplitSegmentEntry> SplitRoadSegments(
            IReadOnlyList<OsmRoadFeature> roadFeatures,
            GeoAreaRequest? request,
            RoadNetworkData network,
            out Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>> nodeJunctionRegistry)
        {
            var entries = new List<SplitSegmentEntry>();
            nodeJunctionRegistry = new Dictionary<(ulong nodeId, sbyte layer), List<CanonicalRoadSegment>>();

            if (roadFeatures == null || roadFeatures.Count == 0)
            {
                return entries;
            }

            // First pass: index nodes shared by 2+ road ways on the same grade layer.
            // Ways on different layers NEVER share a junction (T-12 Grade Separation).
            var nodeWaysOnLayer = new Dictionary<(ulong nodeId, sbyte layer), HashSet<ulong>>();
            foreach (var road in roadFeatures)
            {
                foreach (var refId in road.RawNodeRefs)
                {
                    var key = (refId, road.Layer);
                    if (!nodeWaysOnLayer.TryGetValue(key, out var set))
                    {
                        set = new HashSet<ulong>();
                        nodeWaysOnLayer[key] = set;
                    }
                    set.Add(road.WayId);
                }
            }

            RoadWidthCalibrationMode widthMode = request.HasValue
                ? RoadWidthProfile.ResolveMode(request.Value.ProfileId)
                : RoadWidthCalibrationMode.StrictOsm;
            float widthScale = (request.HasValue && request.Value.RoadWidthScale > 0.01f)
                ? request.Value.RoadWidthScale
                : 1.0f;

            foreach (var road in roadFeatures)
            {
                if (road.ValidNodeIds == null || road.ValidNodeIds.Count < 2) continue;

                RoadClass roadClass = RoadClassExtensions.ParseHighwayTag(road.HighwayTag);
                OnewayType oneway = OnewayHelper.ParseOnewayTag(road.OnewayTag, road.JunctionTag, roadClass);

                ResolveLaneCounts(road, roadClass, oneway, widthMode,
                    out int forwardLanes, out int backwardLanes, out int totalLanes, out SourceConfidence laneConf);

                ResolveWidth(road, roadClass, oneway, totalLanes, laneConf == SourceConfidence.Explicit, widthMode, widthScale,
                    out float totalWidth, out SourceConfidence widthConf);

                float forwardWidth = totalLanes > 0 ? (totalWidth * forwardLanes / totalLanes) : 0f;
                float backwardWidth = totalLanes > 0 ? (totalWidth * backwardLanes / totalLanes) : 0f;

                ResolveSpeedLimit(road, roadClass, out float speedLimitMps, out SourceConfidence speedConf);

                string turnLanesFwd = !string.IsNullOrEmpty(road.TurnLanesForwardTag)
                    ? road.TurnLanesForwardTag
                    : (oneway != OnewayType.Backward ? road.TurnLanesTag : null);

                string turnLanesBwd = !string.IsNullOrEmpty(road.TurnLanesBackwardTag)
                    ? road.TurnLanesBackwardTag
                    : (oneway == OnewayType.Backward ? road.TurnLanesTag : null);

                TurnDirection[] fwdTurns = TurnDirectionHelper.ParseTurnLanes(turnLanesFwd, forwardLanes);
                TurnDirection[] bwdTurns = TurnDirectionHelper.ParseTurnLanes(turnLanesBwd, backwardLanes);

                // Slice the way at intermediate junction nodes into sub-segments
                SliceAtJunctionNodes(road, nodeWaysOnLayer, out var subNodeSlices, out var subPolySlices);

                bool isRoundabout = road.JunctionTag != null &&
                                    road.JunctionTag.Equals("roundabout", StringComparison.OrdinalIgnoreCase);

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
                        IsRoundabout = isRoundabout,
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

        private static void ResolveLaneCounts(
            OsmRoadFeature road,
            RoadClass roadClass,
            OnewayType oneway,
            RoadWidthCalibrationMode widthMode,
            out int forwardLanes,
            out int backwardLanes,
            out int totalLanes,
            out SourceConfidence laneConf)
        {
            int parsedFwd = 0;
            int parsedBwd = 0;
            int parsedTot = 0;
            bool hasFwd = !string.IsNullOrEmpty(road.LanesForwardTag) && int.TryParse(road.LanesForwardTag, out parsedFwd);
            bool hasBwd = !string.IsNullOrEmpty(road.LanesBackwardTag) && int.TryParse(road.LanesBackwardTag, out parsedBwd);
            bool hasTot = !string.IsNullOrEmpty(road.LanesTag) && int.TryParse(road.LanesTag, out parsedTot);

            if (hasFwd && hasBwd)
            {
                forwardLanes = Math.Max(1, parsedFwd);
                backwardLanes = Math.Max(1, parsedBwd);
                totalLanes = forwardLanes + backwardLanes;
                laneConf = SourceConfidence.Explicit;
            }
            else if (hasTot)
            {
                totalLanes = Math.Max(1, parsedTot);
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
            OsmRoadFeature road,
            RoadClass roadClass,
            OnewayType oneway,
            int totalLanes,
            bool hasExplicitLanes,
            RoadWidthCalibrationMode widthMode,
            float widthScale,
            out float totalWidth,
            out SourceConfidence widthConf)
        {
            totalWidth = 0.0f;
            widthConf = SourceConfidence.Inferred;

            if (!string.IsNullOrEmpty(road.WidthTag))
            {
                float parsedWidth = OsmTagReader.ParseWidthValue(road.WidthTag);
                if (parsedWidth > 0.0f)
                {
                    totalWidth = parsedWidth;
                    widthConf = SourceConfidence.Explicit;
                    return;
                }
            }

            totalWidth = RoadWidthProfile.ResolveInferredWidth(
                roadClass,
                oneway,
                totalLanes,
                hasExplicitLanes,
                widthMode,
                widthScale);
            widthConf = SourceConfidence.Inferred;
        }

        private static void ResolveSpeedLimit(
            OsmRoadFeature road,
            RoadClass roadClass,
            out float speedLimitMps,
            out SourceConfidence speedConf)
        {
            speedLimitMps = 0.0f;
            speedConf = SourceConfidence.Inferred;

            if (!string.IsNullOrEmpty(road.MaxSpeedTag))
            {
                float parsedSpeed = OsmTagReader.ParseSpeedValue(road.MaxSpeedTag);
                if (parsedSpeed > 0.0f)
                {
                    speedLimitMps = parsedSpeed;
                    speedConf = SourceConfidence.Explicit;
                    return;
                }
            }

            speedLimitMps = roadClass.GetDefaultSpeedLimitMps();
            speedConf = SourceConfidence.Inferred;
        }

        private static void SliceAtJunctionNodes(
            OsmRoadFeature road,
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
