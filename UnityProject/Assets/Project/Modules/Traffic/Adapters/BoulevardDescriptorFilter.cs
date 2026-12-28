using System;
using System.Collections.Generic;
using Project.Traffic;
using UnityEngine;

namespace Project.Traffic.Adapters
{
    /// <summary>
    /// Filters a <see cref="TrafficMapDescriptor"/> down to major multi-lane arterials
    /// within a focus radius around a center point (excluding non-vehicular paths).
    /// </summary>
    internal static class BoulevardDescriptorFilter
    {
        public static TrafficMapDescriptor Filter(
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

                    var keptSuccs = FilterLaneIds(lane.SuccessorLaneIds, keptLaneIds);
                    var keptPreds = FilterLaneIds(lane.PredecessorLaneIds, keptLaneIds);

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
                        RequiresCurbEntry = lane.RequiresCurbEntry,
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

                    var keptInc = FilterLaneIds(junc.IncomingLaneIds, keptLaneIds);
                    var keptOut = FilterLaneIds(junc.OutgoingLaneIds, keptLaneIds);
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

        private static List<string> FilterLaneIds(List<string> sourceIds, HashSet<string> keptLaneIds)
        {
            var result = new List<string>();
            if (sourceIds == null) return result;
            for (int i = 0; i < sourceIds.Count; i++)
            {
                string id = sourceIds[i];
                if (keptLaneIds.Contains(id)) result.Add(id);
            }
            return result;
        }
    }
}
