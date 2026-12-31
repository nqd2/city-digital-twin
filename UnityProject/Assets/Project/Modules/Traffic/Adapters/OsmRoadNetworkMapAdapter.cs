using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.Traffic;
using UnityEngine;

namespace Project.Traffic.Adapters
{
    /// <summary>
    /// Lossless adapter converting canonical OSM-derived RoadNetworkData / RoadNetworkAsset
    /// into the map-agnostic Project.Traffic.TrafficMapDescriptor contract.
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
        /// When <paramref name="applyWidthTaper"/> is true, lanes on segments narrowed by
        /// <see cref="RoadWidthTaperSolver"/> follow the exact SmoothStep visual taper ramp and
        /// adjacent turn connections are smoothly re-synthesized to match.
        /// </summary>
        public static TrafficMapDescriptor ToMapDescriptor(
            RoadNetworkData roadNetwork,
            bool applyWidthTaper = false)
        {
            if (roadNetwork == null)
            {
                throw new ArgumentNullException(nameof(roadNetwork));
            }

            roadNetwork.BuildIndexes();

            RoadWidthTaperSolver taperSolver = applyWidthTaper ? RoadWidthTaperSolver.Build(roadNetwork) : null;
            var laneDescById = applyWidthTaper
                ? new Dictionary<string, TrafficLaneDescriptor>(roadNetwork.Lanes != null ? roadNetwork.Lanes.Count : 0, StringComparer.Ordinal)
                : null;
            var taperedLaneIds = applyWidthTaper ? new HashSet<string>(StringComparer.Ordinal) : null;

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
                        IsNarrowAlley = seg.IsNarrowAlley,
                        AllowedVehicleMask = seg.AlleyKind == ServiceAlleyKind.MotorbikeOnly
                            ? VehicleTypeMask.Motorbike : VehicleTypeMask.All,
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

                    List<Vector3> centerlinePts;
                    Vector3 entryPos = lane.EntryPosition;
                    Vector3 exitPos = lane.ExitPosition;
                    Vector3 entryFwd = lane.EntryForward;
                    Vector3 exitFwd = lane.ExitForward;

                    if (taperSolver != null && parentSeg != null &&
                        parentSeg.Polyline != null && parentSeg.Polyline.Length >= 2 &&
                        taperSolver.HasTaper(lane.ParentSegmentId))
                    {
                        centerlinePts = TaperedLaneCurveBuilder.BuildTaperedLaneCenterline(lane, parentSeg, taperSolver);
                        if (centerlinePts.Count >= 2)
                        {
                            entryPos = centerlinePts[0];
                            exitPos = centerlinePts[centerlinePts.Count - 1];
                            entryFwd = TaperedLaneCurveBuilder.FlattenNormalizeOrFallback(centerlinePts[1] - centerlinePts[0], lane.EntryForward);
                            exitFwd = TaperedLaneCurveBuilder.FlattenNormalizeOrFallback(
                                centerlinePts[centerlinePts.Count - 1] - centerlinePts[centerlinePts.Count - 2],
                                lane.ExitForward);
                            taperedLaneIds.Add(lane.LaneId);
                        }
                    }
                    else
                    {
                        centerlinePts = lane.Centerline != null && lane.Centerline.Length > 0
                            ? new List<Vector3>(lane.Centerline)
                            : new List<Vector3>();
                    }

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
                        CenterlinePoints = centerlinePts,
                        EntryPosition = entryPos,
                        ExitPosition = exitPos,
                        EntryForward = entryFwd,
                        ExitForward = exitFwd,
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
                    if (laneDescById != null && !string.IsNullOrEmpty(laneDesc.LaneId))
                    {
                        laneDescById[laneDesc.LaneId] = laneDesc;
                    }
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

                            List<Vector3> curvePts;
                            if (taperedLaneIds != null &&
                                (taperedLaneIds.Contains(conn.FromLaneId) || taperedLaneIds.Contains(conn.ToLaneId)) &&
                                laneDescById.TryGetValue(conn.FromLaneId, out var fromLane) &&
                                laneDescById.TryGetValue(conn.ToLaneId, out var toLane))
                            {
                                curvePts = TaperedLaneCurveBuilder.SynthesizeSmoothTurnCurve(
                                    fromLane.ExitPosition, fromLane.ExitForward,
                                    toLane.EntryPosition, toLane.EntryForward);
                            }
                            else
                            {
                                curvePts = conn.CurveGeometry != null && conn.CurveGeometry.Length > 0
                                    ? new List<Vector3>(conn.CurveGeometry)
                                    : new List<Vector3>();
                            }

                            turnConnections.Add(new TrafficTurnConnectionDescriptor
                            {
                                FromLaneId = conn.FromLaneId,
                                ToLaneId = conn.ToLaneId,
                                TurnDirection = MapTurnDirection(conn.TurnType),
                                IsAllowed = true,
                                CurvePoints = curvePts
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

            if (applyWidthTaper)
            {
                SubsumedAlleyStubCollapser.Collapse(roadNetwork, descriptor, laneDescById);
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
            Vector3 focusCenter = default(Vector3)) =>
            BoulevardDescriptorFilter.Filter(source, focusRadiusMeters, focusCenter);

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
