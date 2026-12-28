using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Map.Osm;

namespace Project.Map.Extraction
{
    /// <summary>
    /// Raw road way extracted from an <see cref="OsmRawDocument"/> before topological splitting
    /// and canonical road-network classification.
    /// </summary>
    public class OsmRoadFeature
    {
        public ulong WayId;
        public string HighwayTag = "";
        public string ServiceTag;
        public string MotorcarTag;
        public string MotorcycleTag;
        public string RoadName = "";
        public string OnewayTag;
        public string JunctionTag;
        public sbyte Layer;
        public bool IsBridge;
        public bool IsTunnel;

        public string LanesTag;
        public string LanesForwardTag;
        public string LanesBackwardTag;
        public string WidthTag;
        public string MaxSpeedTag;
        public string TurnLanesTag;
        public string TurnLanesForwardTag;
        public string TurnLanesBackwardTag;

        public List<ulong> RawNodeRefs = new List<ulong>();
        public List<ulong> ValidNodeIds = new List<ulong>();
        public List<Vector3> PolylinePoints = new List<Vector3>();
    }

    /// <summary>
    /// Filters and extracts linear vehicular/pedestrian road ways from an <see cref="OsmRawDocument"/>.
    /// Has zero dependency on RoadNetwork domain types.
    /// </summary>
    public static class OsmRoadExtractor
    {
        public static bool IsRoadSegmentWay(RawOsmWay rawWay)
        {
            if (rawWay == null || !rawWay.Tags.TryGetValue("highway", out string hw) || string.IsNullOrEmpty(hw))
                return false;

            if (hw.Equals("crossing", StringComparison.OrdinalIgnoreCase) && !rawWay.Tags.ContainsKey("lanes"))
                return false;

            if (hw.Equals("footway", StringComparison.OrdinalIgnoreCase) &&
                rawWay.Tags.TryGetValue("footway", out string fwVal) &&
                fwVal.Equals("crossing", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (rawWay.Tags.TryGetValue("area", out string areaVal) &&
                areaVal.Equals("yes", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (hw.Equals("platform", StringComparison.OrdinalIgnoreCase) ||
                hw.Equals("corridor", StringComparison.OrdinalIgnoreCase) ||
                hw.Equals("elevator", StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        public static List<OsmRoadFeature> Extract(OsmRawDocument doc)
        {
            var results = new List<OsmRoadFeature>();
            if (doc == null) return results;

            foreach (var rawWay in doc.Ways)
            {
                if (!IsRoadSegmentWay(rawWay)) continue;

                sbyte layer = OsmTagReader.ParseLayer(rawWay.Tags, out bool isBridge, out bool isTunnel);

                var validNodeIds = new List<ulong>(rawWay.NodeRefs.Count);
                var polylinePoints = new List<Vector3>(rawWay.NodeRefs.Count);
                foreach (var refId in rawWay.NodeRefs)
                {
                    if (doc.Nodes.TryGetValue(refId, out RawOsmNode node))
                    {
                        validNodeIds.Add(refId);
                        polylinePoints.Add(node.LocalPosition);
                    }
                }

                rawWay.Tags.TryGetValue("highway", out string highwayTag);
                rawWay.Tags.TryGetValue("service", out string serviceTag);
                rawWay.Tags.TryGetValue("motorcar", out string motorcarTag);
                rawWay.Tags.TryGetValue("motorcycle", out string motorcycleTag);
                rawWay.Tags.TryGetValue("name", out string roadName);
                rawWay.Tags.TryGetValue("oneway", out string onewayTag);
                rawWay.Tags.TryGetValue("junction", out string junctionTag);
                rawWay.Tags.TryGetValue("lanes", out string lanesTag);
                rawWay.Tags.TryGetValue("lanes:forward", out string lanesFwdTag);
                rawWay.Tags.TryGetValue("lanes:backward", out string lanesBwdTag);
                rawWay.Tags.TryGetValue("width", out string widthTag);
                rawWay.Tags.TryGetValue("maxspeed", out string maxSpeedTag);
                rawWay.Tags.TryGetValue("turn:lanes", out string turnLanesTag);
                rawWay.Tags.TryGetValue("turn:lanes:forward", out string turnLanesFwdTag);
                rawWay.Tags.TryGetValue("turn:lanes:backward", out string turnLanesBwdTag);

                results.Add(new OsmRoadFeature
                {
                    WayId = rawWay.Id,
                    HighwayTag = highwayTag ?? "",
                    ServiceTag = serviceTag,
                    MotorcarTag = motorcarTag,
                    MotorcycleTag = motorcycleTag,
                    RoadName = roadName ?? "",
                    OnewayTag = onewayTag,
                    JunctionTag = junctionTag,
                    Layer = layer,
                    IsBridge = isBridge,
                    IsTunnel = isTunnel,
                    LanesTag = lanesTag,
                    LanesForwardTag = lanesFwdTag,
                    LanesBackwardTag = lanesBwdTag,
                    WidthTag = widthTag,
                    MaxSpeedTag = maxSpeedTag,
                    TurnLanesTag = turnLanesTag,
                    TurnLanesForwardTag = turnLanesFwdTag,
                    TurnLanesBackwardTag = turnLanesBwdTag,
                    RawNodeRefs = new List<ulong>(rawWay.NodeRefs),
                    ValidNodeIds = validNodeIds,
                    PolylinePoints = polylinePoints
                });
            }

            return results;
        }
    }
}
