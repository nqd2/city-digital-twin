using System;
using System.Collections.Generic;
using Project.Runtime.MapData;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Lossless adapter converting canonical OSM-derived RoadNetworkData / RoadNetworkAsset
    /// into the map-agnostic Project.Traffic.Framework.TrafficMapDescriptor contract.
    /// </summary>
    public sealed class OsmRoadNetworkMapAdapter : ITrafficMapSource
    {
        private readonly RoadNetworkData _roadNetwork;
        private readonly RoadNetworkAsset _roadNetworkAsset;

        public OsmRoadNetworkMapAdapter(RoadNetworkData roadNetwork)
        {
            _roadNetwork = roadNetwork ?? throw new ArgumentNullException(nameof(roadNetwork));
        }

        public OsmRoadNetworkMapAdapter(RoadNetworkAsset roadNetworkAsset)
        {
            _roadNetworkAsset = roadNetworkAsset ?? throw new ArgumentNullException(nameof(roadNetworkAsset));
        }

        public TrafficMapDescriptor BuildMapDescriptor()
        {
            RoadNetworkData data = _roadNetwork ?? (_roadNetworkAsset != null ? _roadNetworkAsset.Data : null);
            if (data == null)
            {
                throw new InvalidOperationException("Cannot build TrafficMapDescriptor: RoadNetworkData is null.");
            }
            return ToMapDescriptor(data);
        }

        /// <summary>
        /// Converts a RoadNetworkData instance into a standalone TrafficMapDescriptor,
        /// preserving all metadata, segments, lanes, junctions, turn curves, and turn restrictions.
        /// </summary>
        public static TrafficMapDescriptor ToMapDescriptor(RoadNetworkData roadNetwork)
        {
            if (roadNetwork == null)
            {
                throw new ArgumentNullException(nameof(roadNetwork));
            }

            roadNetwork.BuildIndexes();

            var descriptor = new TrafficMapDescriptor
            {
                Metadata = MapMetadata(roadNetwork.Metadata),
                Segments = new List<TrafficSegmentDescriptor>(roadNetwork.Segments != null ? roadNetwork.Segments.Count : 0),
                Lanes = new List<TrafficLaneDescriptor>(roadNetwork.Lanes != null ? roadNetwork.Lanes.Count : 0),
                Junctions = new List<TrafficJunctionDescriptor>(roadNetwork.Junctions != null ? roadNetwork.Junctions.Count : 0),
                Restrictions = new List<TrafficTurnRestrictionDescriptor>(roadNetwork.Restrictions != null ? roadNetwork.Restrictions.Count : 0)
            };

            // 1. Map road segments
            if (roadNetwork.Segments != null)
            {
                for (int i = 0; i < roadNetwork.Segments.Count; i++)
                {
                    var seg = roadNetwork.Segments[i];
                    if (seg == null) continue;

                    descriptor.Segments.Add(new TrafficSegmentDescriptor
                    {
                        SegmentId = seg.SegmentId,
                        OsmWayId = seg.OsmWayId,
                        RoadClass = MapRoadClass(seg.RoadClass),
                        IsOneway = seg.Oneway == OnewayType.Forward || seg.Oneway == OnewayType.Backward,
                        IsRoundabout = seg.IsRoundabout,
                        IsBridge = seg.IsBridge,
                        IsTunnel = seg.IsTunnel,
                        Layer = seg.Layer,
                        SpeedLimitMps = seg.SpeedLimitMps,
                        ForwardLaneCount = seg.ForwardLaneCount,
                        BackwardLaneCount = seg.BackwardLaneCount
                    });
                }
            }

            // 2. Map directed lanes
            if (roadNetwork.Lanes != null)
            {
                for (int i = 0; i < roadNetwork.Lanes.Count; i++)
                {
                    var lane = roadNetwork.Lanes[i];
                    if (lane == null) continue;

                    roadNetwork.TryGetSegment(lane.ParentSegmentId, out var parentSeg);

                    bool hasPreds = lane.PredecessorLaneIds != null && lane.PredecessorLaneIds.Count > 0;
                    bool hasSuccs = lane.SuccessorLaneIds != null && lane.SuccessorLaneIds.Count > 0;
                    bool isMinorService = parentSeg != null &&
                        (parentSeg.RoadClass == RoadClass.LivingStreet || parentSeg.RoadClass == RoadClass.Service);

                    var laneDesc = new TrafficLaneDescriptor
                    {
                        LaneId = lane.LaneId,
                        ParentSegmentId = lane.ParentSegmentId,
                        OsmWayId = lane.OsmWayId,
                        RelativeLaneIndex = lane.RelativeLaneIndex,
                        TravelDirection = lane.TravelDirection,
                        Width = lane.Width,
                        SpeedLimitMps = lane.SpeedLimitMps,
                        AllowedTurnMask = (uint)lane.TurnMask,
                        CenterlinePoints = lane.Centerline != null && lane.Centerline.Length > 0
                            ? new List<Vector3>(lane.Centerline)
                            : new List<Vector3>(),
                        EntryPosition = lane.EntryPosition,
                        ExitPosition = lane.ExitPosition,
                        EntryForward = lane.EntryForward,
                        ExitForward = lane.ExitForward,
                        IsBoundaryEntry = !hasPreds && hasSuccs,
                        IsBoundaryExit = !hasSuccs && hasPreds,
                        IsRoundabout = parentSeg != null && parentSeg.IsRoundabout,
                        Layer = parentSeg != null ? parentSeg.Layer : (sbyte)0,
                        IsMinorService = isMinorService,
                        SuccessorLaneIds = lane.SuccessorLaneIds != null
                            ? new List<string>(lane.SuccessorLaneIds)
                            : new List<string>(),
                        PredecessorLaneIds = lane.PredecessorLaneIds != null
                            ? new List<string>(lane.PredecessorLaneIds)
                            : new List<string>()
                    };

                    descriptor.Lanes.Add(laneDesc);
                }
            }

            // 3. Map junctions and explicit turn connections (also index OsmNodeId -> JunctionId for restrictions)
            var osmNodeToJunctionId = new Dictionary<ulong, ulong>(roadNetwork.Junctions != null ? roadNetwork.Junctions.Count : 0);
            if (roadNetwork.Junctions != null)
            {
                for (int i = 0; i < roadNetwork.Junctions.Count; i++)
                {
                    var junc = roadNetwork.Junctions[i];
                    if (junc == null) continue;

                    if (junc.OsmNodeId != 0UL)
                    {
                        osmNodeToJunctionId[junc.OsmNodeId] = junc.JunctionId;
                    }

                    var turnConnections = new List<TrafficTurnConnectionDescriptor>(
                        junc.TurnConnections != null ? junc.TurnConnections.Count : 0);

                    if (junc.TurnConnections != null)
                    {
                        for (int c = 0; c < junc.TurnConnections.Count; c++)
                        {
                            var conn = junc.TurnConnections[c];
                            if (conn == null) continue;

                            turnConnections.Add(new TrafficTurnConnectionDescriptor
                            {
                                FromLaneId = conn.FromLaneId,
                                ToLaneId = conn.ToLaneId,
                                TurnDirection = MapTurnDirection(conn.TurnType),
                                IsAllowed = true,
                                CurvePoints = conn.CurveGeometry != null && conn.CurveGeometry.Length > 0
                                    ? new List<Vector3>(conn.CurveGeometry)
                                    : new List<Vector3>()
                            });
                        }
                    }

                    descriptor.Junctions.Add(new TrafficJunctionDescriptor
                    {
                        JunctionId = junc.JunctionId,
                        OsmNodeId = junc.OsmNodeId,
                        Position = junc.Position,
                        Layer = junc.Layer,
                        ControlKind = MapControlKind(junc.ControlType),
                        SignalCycleTime = junc.SignalCycleTime,
                        IncomingLaneIds = junc.IncomingLaneIds != null
                            ? new List<string>(junc.IncomingLaneIds)
                            : new List<string>(),
                        OutgoingLaneIds = junc.OutgoingLaneIds != null
                            ? new List<string>(junc.OutgoingLaneIds)
                            : new List<string>(),
                        TurnConnections = turnConnections
                    });
                }
            }

            // 4. Map turn restrictions
            if (roadNetwork.Restrictions != null)
            {
                for (int i = 0; i < roadNetwork.Restrictions.Count; i++)
                {
                    var r = roadNetwork.Restrictions[i];
                    if (r == null) continue;

                    ulong viaJunctionId = osmNodeToJunctionId.TryGetValue(r.ViaNodeId, out ulong resolvedJuncId)
                        ? resolvedJuncId
                        : r.ViaNodeId;

                    descriptor.Restrictions.Add(new TrafficTurnRestrictionDescriptor
                    {
                        RestrictionId = r.RelationId,
                        FromSegmentId = 0L,
                        ToSegmentId = 0L,
                        ViaJunctionId = viaJunctionId,
                        IsProhibitory = r.IsBanned,
                        IsMandatory = !r.IsBanned,
                        FromOsmWayId = r.FromWayId,
                        ToOsmWayId = r.ToWayId,
                        ViaOsmNodeId = r.ViaNodeId
                    });
                }
            }

            descriptor.BuildIndexes();
            return descriptor;
        }

        /// <summary>
        /// Filters a TrafficMapDescriptor down to major multi-lane arterials within focusRadiusMeters
        /// around focusCenter (excluding non-vehicular paths) to concentrate rush-hour traffic on the main boulevard.
        /// </summary>
        public static TrafficMapDescriptor FilterBoulevardDescriptor(
            TrafficMapDescriptor source,
            float focusRadiusMeters = 220f,
            Vector3 focusCenter = default(Vector3))
        {
            if (source == null) return null;

            float maxR = Mathf.Max(40f, focusRadiusMeters) * 1.15f;
            float maxRSq = maxR * maxR;
            float cx = focusCenter.x;
            float cz = focusCenter.z;

            var lanesBySegment = new Dictionary<long, List<TrafficLaneDescriptor>>();
            if (source.Lanes != null)
            {
                for (int i = 0; i < source.Lanes.Count; i++)
                {
                    var lane = source.Lanes[i];
                    if (lane == null) continue;
                    if (!lanesBySegment.TryGetValue(lane.ParentSegmentId, out var segLanes))
                    {
                        segLanes = new List<TrafficLaneDescriptor>(4);
                        lanesBySegment[lane.ParentSegmentId] = segLanes;
                    }
                    segLanes.Add(lane);
                }
            }

            HashSet<long> keptSegmentIds = null;
            HashSet<ulong> keptOsmWayIds = null;
            HashSet<string> keptLaneIds = null;

            for (int pass = 0; pass < 2; pass++)
            {
                bool includeTertiary = pass == 1;
                keptSegmentIds = new HashSet<long>();
                keptOsmWayIds = new HashSet<ulong>();
                keptLaneIds = new HashSet<string>(StringComparer.Ordinal);

                if (source.Segments != null)
                {
                    for (int i = 0; i < source.Segments.Count; i++)
                    {
                        var seg = source.Segments[i];
                        if (seg == null) continue;

                        if (seg.RoadClass == TrafficRoadClass.Footway ||
                            seg.RoadClass == TrafficRoadClass.Pedestrian ||
                            seg.RoadClass == TrafficRoadClass.Cycleway)
                        {
                            continue;
                        }

                        bool isMajorArterial =
                            seg.RoadClass == TrafficRoadClass.Motorway ||
                            seg.RoadClass == TrafficRoadClass.Trunk ||
                            seg.RoadClass == TrafficRoadClass.Primary ||
                            seg.RoadClass == TrafficRoadClass.Secondary ||
                            seg.ForwardLaneCount >= 2 ||
                            seg.BackwardLaneCount >= 2 ||
                            (includeTertiary && seg.RoadClass == TrafficRoadClass.Tertiary);

                        if (!isMajorArterial) continue;

                        if (!lanesBySegment.TryGetValue(seg.SegmentId, out var segLanes) || segLanes.Count == 0)
                            continue;

                        bool withinRadius = false;
                        for (int k = 0; k < segLanes.Count; k++)
                        {
                            var l = segLanes[k];
                            Vector3 mid = (l.EntryPosition + l.ExitPosition) * 0.5f;
                            float dx = mid.x - cx;
                            float dz = mid.z - cz;
                            if (dx * dx + dz * dz <= maxRSq)
                            {
                                withinRadius = true;
                                break;
                            }
                        }

                        if (!withinRadius) continue;

                        keptSegmentIds.Add(seg.SegmentId);
                        if (seg.OsmWayId != 0UL) keptOsmWayIds.Add(seg.OsmWayId);
                        for (int k = 0; k < segLanes.Count; k++)
                        {
                            if (!string.IsNullOrEmpty(segLanes[k].LaneId))
                            {
                                keptLaneIds.Add(segLanes[k].LaneId);
                            }
                        }
                    }
                }

                if (keptLaneIds.Count >= 20)
                {
                    break;
                }
            }

            if (keptLaneIds == null || keptLaneIds.Count == 0)
            {
                return source;
            }

            var filtered = new TrafficMapDescriptor
            {
                Metadata = new TrafficMapMetadata
                {
                    OriginLatitude = source.Metadata != null ? source.Metadata.OriginLatitude : 0.0,
                    OriginLongitude = source.Metadata != null ? source.Metadata.OriginLongitude : 0.0,
                    OriginElevation = source.Metadata != null ? source.Metadata.OriginElevation : 0.0,
                    RadiusMeters = focusRadiusMeters,
                    ScaleCorrection = source.Metadata != null ? source.Metadata.ScaleCorrection : 1.0f,
                    BoundingBoxLocal = new Bounds(focusCenter, new Vector3(focusRadiusMeters * 2f, 20f, focusRadiusMeters * 2f))
                },
                Segments = new List<TrafficSegmentDescriptor>(keptSegmentIds.Count),
                Lanes = new List<TrafficLaneDescriptor>(keptLaneIds.Count),
                Junctions = new List<TrafficJunctionDescriptor>(),
                Restrictions = new List<TrafficTurnRestrictionDescriptor>()
            };

            if (source.Segments != null)
            {
                for (int i = 0; i < source.Segments.Count; i++)
                {
                    var seg = source.Segments[i];
                    if (seg != null && keptSegmentIds.Contains(seg.SegmentId))
                    {
                        filtered.Segments.Add(seg);
                    }
                }
            }

            if (source.Lanes != null)
            {
                for (int i = 0; i < source.Lanes.Count; i++)
                {
                    var lane = source.Lanes[i];
                    if (lane == null || !keptLaneIds.Contains(lane.LaneId)) continue;

                    var keptSuccs = new List<string>();
                    if (lane.SuccessorLaneIds != null)
                    {
                        for (int s = 0; s < lane.SuccessorLaneIds.Count; s++)
                        {
                            string id = lane.SuccessorLaneIds[s];
                            if (keptLaneIds.Contains(id)) keptSuccs.Add(id);
                        }
                    }

                    var keptPreds = new List<string>();
                    if (lane.PredecessorLaneIds != null)
                    {
                        for (int p = 0; p < lane.PredecessorLaneIds.Count; p++)
                        {
                            string id = lane.PredecessorLaneIds[p];
                            if (keptLaneIds.Contains(id)) keptPreds.Add(id);
                        }
                    }

                    filtered.Lanes.Add(new TrafficLaneDescriptor
                    {
                        LaneId = lane.LaneId,
                        ParentSegmentId = lane.ParentSegmentId,
                        OsmWayId = lane.OsmWayId,
                        RelativeLaneIndex = lane.RelativeLaneIndex,
                        TravelDirection = lane.TravelDirection,
                        Width = lane.Width,
                        SpeedLimitMps = lane.SpeedLimitMps,
                        AllowedTurnMask = lane.AllowedTurnMask,
                        CenterlinePoints = lane.CenterlinePoints != null ? new List<Vector3>(lane.CenterlinePoints) : new List<Vector3>(),
                        EntryPosition = lane.EntryPosition,
                        ExitPosition = lane.ExitPosition,
                        EntryForward = lane.EntryForward,
                        ExitForward = lane.ExitForward,
                        IsBoundaryEntry = keptPreds.Count == 0 && keptSuccs.Count > 0,
                        IsBoundaryExit = keptSuccs.Count == 0 && keptPreds.Count > 0,
                        IsRoundabout = lane.IsRoundabout,
                        Layer = lane.Layer,
                        IsMinorService = lane.IsMinorService,
                        SuccessorLaneIds = keptSuccs,
                        PredecessorLaneIds = keptPreds
                    });
                }
            }

            var keptJunctionIds = new HashSet<ulong>();
            if (source.Junctions != null)
            {
                for (int j = 0; j < source.Junctions.Count; j++)
                {
                    var junc = source.Junctions[j];
                    if (junc == null) continue;

                    var keptInc = new List<string>();
                    if (junc.IncomingLaneIds != null)
                    {
                        for (int k = 0; k < junc.IncomingLaneIds.Count; k++)
                        {
                            string id = junc.IncomingLaneIds[k];
                            if (keptLaneIds.Contains(id)) keptInc.Add(id);
                        }
                    }

                    var keptOut = new List<string>();
                    if (junc.OutgoingLaneIds != null)
                    {
                        for (int k = 0; k < junc.OutgoingLaneIds.Count; k++)
                        {
                            string id = junc.OutgoingLaneIds[k];
                            if (keptLaneIds.Contains(id)) keptOut.Add(id);
                        }
                    }

                    var keptConns = new List<TrafficTurnConnectionDescriptor>();
                    if (junc.TurnConnections != null)
                    {
                        for (int c = 0; c < junc.TurnConnections.Count; c++)
                        {
                            var conn = junc.TurnConnections[c];
                            if (conn != null && keptLaneIds.Contains(conn.FromLaneId) && keptLaneIds.Contains(conn.ToLaneId))
                            {
                                keptConns.Add(conn);
                            }
                        }
                    }

                    if (keptInc.Count == 0 && keptOut.Count == 0 && keptConns.Count == 0)
                        continue;

                    keptJunctionIds.Add(junc.JunctionId);
                    filtered.Junctions.Add(new TrafficJunctionDescriptor
                    {
                        JunctionId = junc.JunctionId,
                        OsmNodeId = junc.OsmNodeId,
                        Position = junc.Position,
                        Layer = junc.Layer,
                        ControlKind = junc.ControlKind,
                        SignalCycleTime = junc.SignalCycleTime,
                        IncomingLaneIds = keptInc,
                        OutgoingLaneIds = keptOut,
                        TurnConnections = keptConns
                    });
                }
            }

            if (source.Restrictions != null)
            {
                for (int r = 0; r < source.Restrictions.Count; r++)
                {
                    var rest = source.Restrictions[r];
                    if (rest == null) continue;

                    bool segMatch = (rest.FromSegmentId == 0L || keptSegmentIds.Contains(rest.FromSegmentId)) &&
                                    (rest.ToSegmentId == 0L || keptSegmentIds.Contains(rest.ToSegmentId));
                    bool osmMatch = (rest.FromOsmWayId == 0UL || keptOsmWayIds.Contains(rest.FromOsmWayId)) &&
                                    (rest.ToOsmWayId == 0UL || keptOsmWayIds.Contains(rest.ToOsmWayId));
                    bool viaMatch = rest.ViaJunctionId == 0UL || keptJunctionIds.Contains(rest.ViaJunctionId);

                    if (segMatch && osmMatch && viaMatch)
                    {
                        filtered.Restrictions.Add(rest);
                    }
                }
            }

            filtered.BuildIndexes();
            return filtered;
        }

        private static TrafficMapMetadata MapMetadata(MapMetadata src)
        {
            if (src == null)
            {
                return new TrafficMapMetadata();
            }

            return new TrafficMapMetadata
            {
                OriginLatitude = src.OriginLatitude,
                OriginLongitude = src.OriginLongitude,
                OriginElevation = src.OriginElevation,
                RadiusMeters = src.RadiusMeters,
                ScaleCorrection = src.ScaleCorrection,
                BoundingBoxLocal = src.BoundingBoxLocal
            };
        }

        public static TrafficRoadClass MapRoadClass(RoadClass roadClass)
        {
            switch (roadClass)
            {
                case RoadClass.Motorway:
                case RoadClass.MotorwayLink:
                    return TrafficRoadClass.Motorway;
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                    return TrafficRoadClass.Trunk;
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                    return TrafficRoadClass.Primary;
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return TrafficRoadClass.Secondary;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                    return TrafficRoadClass.Tertiary;
                case RoadClass.Residential:
                    return TrafficRoadClass.Residential;
                case RoadClass.Service:
                    return TrafficRoadClass.Service;
                case RoadClass.Unclassified:
                    return TrafficRoadClass.Unclassified;
                case RoadClass.LivingStreet:
                    return TrafficRoadClass.LivingStreet;
                case RoadClass.Track:
                    return TrafficRoadClass.Track;
                case RoadClass.Pedestrian:
                    return TrafficRoadClass.Pedestrian;
                case RoadClass.Footway:
                    return TrafficRoadClass.Footway;
                case RoadClass.Cycleway:
                    return TrafficRoadClass.Cycleway;
                default:
                    return TrafficRoadClass.Unclassified;
            }
        }

        public static TrafficControlKind MapControlKind(TrafficControlType controlType)
        {
            switch (controlType)
            {
                case TrafficControlType.TrafficSignal:
                    return TrafficControlKind.TrafficSignal;
                case TrafficControlType.Yield:
                    return TrafficControlKind.Yield;
                case TrafficControlType.Stop:
                    return TrafficControlKind.Stop;
                case TrafficControlType.RoundaboutYield:
                    return TrafficControlKind.Roundabout;
                case TrafficControlType.Uncontrolled:
                default:
                    return TrafficControlKind.None;
            }
        }

        public static TrafficTurnDirection MapTurnDirection(TurnDirection turnDirection)
        {
            if ((turnDirection & TurnDirection.UTurn) != 0)
                return TrafficTurnDirection.UTurn;
            if ((turnDirection & TurnDirection.Straight) != 0)
                return TrafficTurnDirection.Straight;
            if ((turnDirection & (TurnDirection.Left | TurnDirection.SharpLeft)) != 0)
                return TrafficTurnDirection.Left;
            if ((turnDirection & TurnDirection.SlightLeft) != 0)
                return TrafficTurnDirection.SlightLeft;
            if ((turnDirection & (TurnDirection.Right | TurnDirection.SharpRight)) != 0)
                return TrafficTurnDirection.Right;
            if ((turnDirection & TurnDirection.SlightRight) != 0)
                return TrafficTurnDirection.SlightRight;

            return TrafficTurnDirection.Straight;
        }
    }
}
