using System;
using System.Collections.Generic;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;

namespace Project.Import.Osm
{
    /// <summary>
    /// Translates extracted OSM road ways, raw nodes, and turn restriction relations into
    /// source-agnostic <see cref="RoadTopologyBuilder"/> inputs.
    /// </summary>
    public static class OsmRoadMapper
    {
        public static List<RoadWayInput> MapWays(IReadOnlyList<OsmRoadFeature> roadFeatures)
        {
            var ways = new List<RoadWayInput>(roadFeatures != null ? roadFeatures.Count : 0);
            if (roadFeatures == null) return ways;

            for (int i = 0; i < roadFeatures.Count; i++)
            {
                OsmRoadFeature road = roadFeatures[i];
                if (road == null) continue;

                RoadClass roadClass = RoadClassExtensions.ParseHighwayTag(road.HighwayTag);
                OnewayType oneway = ParseOnewayTag(road.OnewayTag, road.JunctionTag, roadClass);
                bool isRoundabout = road.JunctionTag != null &&
                                    road.JunctionTag.Equals("roundabout", StringComparison.OrdinalIgnoreCase);

                string turnLanesFwd = !string.IsNullOrEmpty(road.TurnLanesForwardTag)
                    ? road.TurnLanesForwardTag
                    : (oneway != OnewayType.Backward ? road.TurnLanesTag : null);

                string turnLanesBwd = !string.IsNullOrEmpty(road.TurnLanesBackwardTag)
                    ? road.TurnLanesBackwardTag
                    : (oneway == OnewayType.Backward ? road.TurnLanesTag : null);

                ways.Add(new RoadWayInput
                {
                    WayId = road.WayId,
                    RoadName = road.RoadName ?? "",
                    RoadClass = roadClass,
                    AlleyKind = ClassifyAlley(road, roadClass),
                    Oneway = oneway,
                    Layer = road.Layer,
                    IsBridge = road.IsBridge,
                    IsTunnel = road.IsTunnel,
                    IsRoundabout = isRoundabout,
                    ExplicitForwardLanes = TryParseInt(road.LanesForwardTag),
                    ExplicitBackwardLanes = TryParseInt(road.LanesBackwardTag),
                    ExplicitTotalLanes = TryParseInt(road.LanesTag),
                    ExplicitWidthMeters = TryParsePositiveWidth(road.WidthTag),
                    ExplicitSpeedLimitMps = TryParsePositiveSpeed(road.MaxSpeedTag),
                    ForwardTurnHints = ParseTurnLanesHints(turnLanesFwd),
                    BackwardTurnHints = ParseTurnLanesHints(turnLanesBwd),
                    RawNodeRefs = road.RawNodeRefs,
                    ValidNodeIds = road.ValidNodeIds,
                    PolylinePoints = road.PolylinePoints
                });
            }

            return ways;
        }

        private static ServiceAlleyKind ClassifyAlley(OsmRoadFeature road, RoadClass roadClass)
        {
            if (roadClass != RoadClass.Service) return ServiceAlleyKind.None;

            bool alley = string.Equals(road.ServiceTag, "alley", StringComparison.OrdinalIgnoreCase);
            bool excludesCars = string.Equals(road.MotorcarTag, "no", StringComparison.OrdinalIgnoreCase);
            bool destinationCars = string.Equals(road.MotorcarTag, "destination", StringComparison.OrdinalIgnoreCase);
            bool allowsBikes = string.Equals(road.MotorcycleTag, "yes", StringComparison.OrdinalIgnoreCase);
            if (excludesCars && (alley || allowsBikes)) return ServiceAlleyKind.MotorbikeOnly;
            if (destinationCars && (alley || allowsBikes)) return ServiceAlleyKind.Shared;
            return alley ? ServiceAlleyKind.Shared : ServiceAlleyKind.None;
        }

        public static Dictionary<ulong, JunctionNodeInput> MapJunctionNodes(IReadOnlyDictionary<ulong, RawOsmNode> rawNodes)
        {
            var nodes = new Dictionary<ulong, JunctionNodeInput>(rawNodes != null ? rawNodes.Count : 0);
            if (rawNodes == null) return nodes;

            foreach (var kvp in rawNodes)
            {
                RawOsmNode rawNode = kvp.Value;
                if (rawNode == null) continue;

                nodes[kvp.Key] = new JunctionNodeInput(
                    kvp.Key,
                    rawNode.LocalPosition,
                    ResolveTrafficControl(rawNode));
            }

            return nodes;
        }

        public static List<TurnRestrictionInput> MapRestrictions(IReadOnlyList<OsmRestrictionFeature> features)
        {
            var restrictions = new List<TurnRestrictionInput>(features != null ? features.Count : 0);
            if (features == null) return restrictions;

            for (int i = 0; i < features.Count; i++)
            {
                OsmRestrictionFeature f = features[i];
                if (f == null) continue;

                if (TryParseRestrictionTag(f.RestrictionTag, out RestrictionType type, out bool isBanned))
                {
                    restrictions.Add(new TurnRestrictionInput
                    {
                        RelationId = f.RelationId,
                        RestrictionType = type,
                        FromWayId = f.FromWayId,
                        ViaNodeId = f.ViaNodeId,
                        ToWayId = f.ToWayId,
                        IsBanned = isBanned
                    });
                }
            }

            return restrictions;
        }

        private static TrafficControlType ResolveTrafficControl(RawOsmNode rawNode)
        {
            if (rawNode.Tags != null && rawNode.Tags.TryGetValue("highway", out string hwTag) && !string.IsNullOrEmpty(hwTag))
            {
                if (hwTag.Equals("traffic_signals", StringComparison.OrdinalIgnoreCase))
                    return TrafficControlType.TrafficSignal;
                if (hwTag.Equals("stop", StringComparison.OrdinalIgnoreCase))
                    return TrafficControlType.Stop;
                if (hwTag.Equals("give_way", StringComparison.OrdinalIgnoreCase))
                    return TrafficControlType.Yield;
            }

            return TrafficControlType.Uncontrolled;
        }

        private static OnewayType ParseOnewayTag(string onewayValue, string junctionValue, RoadClass roadClass)
        {
            // Roundabouts are implicitly oneway forward
            if (!string.IsNullOrEmpty(junctionValue) && junctionValue.Trim().ToLowerInvariant() == "roundabout")
            {
                return OnewayType.Forward;
            }

            if (!string.IsNullOrEmpty(onewayValue))
            {
                switch (onewayValue.Trim().ToLowerInvariant())
                {
                    case "yes":
                    case "1":
                    case "true":
                        return OnewayType.Forward;
                    case "-1":
                    case "reverse":
                        return OnewayType.Backward;
                    case "no":
                    case "0":
                    case "false":
                        return OnewayType.TwoWay;
                    case "reversible":
                    case "alternating":
                        return OnewayType.Reversible;
                }
            }

            // Motorways are implicitly oneway forward unless explicitly tagged otherwise
            if (roadClass == RoadClass.Motorway || roadClass == RoadClass.MotorwayLink)
            {
                return OnewayType.Forward;
            }

            return OnewayType.TwoWay;
        }

        private static int? TryParseInt(string value)
        {
            if (!string.IsNullOrEmpty(value) && int.TryParse(value, out int parsed))
            {
                return parsed;
            }
            return null;
        }

        private static float? TryParsePositiveWidth(string widthTag)
        {
            if (string.IsNullOrEmpty(widthTag)) return null;
            float parsed = OsmTagReader.ParseWidthValue(widthTag);
            return parsed > 0.0f ? parsed : (float?)null;
        }

        private static float? TryParsePositiveSpeed(string maxSpeedTag)
        {
            if (string.IsNullOrEmpty(maxSpeedTag)) return null;
            float parsed = OsmTagReader.ParseSpeedValue(maxSpeedTag);
            return parsed > 0.0f ? parsed : (float?)null;
        }

        private static TurnDirection[] ParseTurnLanesHints(string turnLanesTag)
        {
            if (string.IsNullOrEmpty(turnLanesTag)) return null;

            string[] tokens = turnLanesTag.Split('|');
            TurnDirection[] hints = new TurnDirection[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                hints[i] = ParseTurnToken(tokens[i]);
            }

            return hints;
        }

        private static TurnDirection ParseTurnToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return TurnDirection.None;

            TurnDirection result = TurnDirection.None;
            string[] subTokens = token.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var sub in subTokens)
            {
                switch (sub.Trim().ToLowerInvariant())
                {
                    case "through":
                    case "straight":
                        result |= TurnDirection.Straight;
                        break;
                    case "left":
                        result |= TurnDirection.Left;
                        break;
                    case "right":
                        result |= TurnDirection.Right;
                        break;
                    case "slight_left":
                        result |= TurnDirection.SlightLeft;
                        break;
                    case "slight_right":
                        result |= TurnDirection.SlightRight;
                        break;
                    case "sharp_left":
                        result |= TurnDirection.SharpLeft;
                        break;
                    case "sharp_right":
                        result |= TurnDirection.SharpRight;
                        break;
                    case "u_turn":
                    case "reverse":
                        result |= TurnDirection.UTurn;
                        break;
                    case "none":
                        break;
                }
            }

            return result;
        }

        private static bool TryParseRestrictionTag(string restrictionValue, out RestrictionType type, out bool isBanned)
        {
            type = RestrictionType.NoLeftTurn;
            isBanned = true;

            if (string.IsNullOrEmpty(restrictionValue)) return false;

            switch (restrictionValue.Trim().ToLowerInvariant())
            {
                case "no_left_turn":
                    type = RestrictionType.NoLeftTurn;
                    isBanned = true;
                    return true;
                case "no_right_turn":
                    type = RestrictionType.NoRightTurn;
                    isBanned = true;
                    return true;
                case "no_straight_on":
                    type = RestrictionType.NoStraightOn;
                    isBanned = true;
                    return true;
                case "no_u_turn":
                    type = RestrictionType.NoUTurn;
                    isBanned = true;
                    return true;
                case "only_left_turn":
                    type = RestrictionType.OnlyLeftTurn;
                    isBanned = false;
                    return true;
                case "only_right_turn":
                    type = RestrictionType.OnlyRightTurn;
                    isBanned = false;
                    return true;
                case "only_straight_on":
                    type = RestrictionType.OnlyStraightOn;
                    isBanned = false;
                    return true;
                default:
                    return false;
            }
        }
    }
}
