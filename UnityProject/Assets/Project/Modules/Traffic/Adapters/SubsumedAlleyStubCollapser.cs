using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.Traffic;
using UnityEngine;

namespace Project.Traffic.Adapters
{
    /// <summary>
    /// Collapses short alley stubs subsumed inside a wider arterial (typically split by a
    /// crossing footpath) into their continuing same-way alley segment before setback synthesis.
    /// </summary>
    internal static class SubsumedAlleyStubCollapser
    {
        private const float MaxStubLengthMeters = 4.5f;

        public static void Collapse(
            RoadNetworkData source,
            TrafficMapDescriptor map,
            Dictionary<string, TrafficLaneDescriptor> lanes)
        {
            var redirect = new Dictionary<string, string>(StringComparer.Ordinal);
            var removedSegments = new HashSet<long>();
            var restricted = new HashSet<ulong>();
            foreach (var restriction in map.Restrictions) restricted.Add(restriction.ViaOsmNodeId);

            foreach (var junction in map.Junctions)
            {
                if (junction.ControlKind != TrafficControlKind.None || restricted.Contains(junction.OsmNodeId) ||
                    !source.TryGetJunction(junction.JunctionId, out var node)) continue;

                CanonicalRoadSegment stub = null, road = null;
                int count = 0;
                foreach (long id in node.ConnectedSegmentIds)
                {
                    if (!source.TryGetSegment(id, out var seg) ||
                        TrafficGraphBuilder.IsNonVehicularRoadClass(OsmRoadNetworkMapAdapter.MapRoadClass(seg.RoadClass))) continue;
                    count++;
                    if (seg.Length < MaxStubLengthMeters) stub = seg;
                    else road = seg;
                }
                if (count != 2 || stub == null || road == null || stub.OsmWayId == 0 ||
                    stub.OsmWayId != road.OsmWayId || stub.Layer != road.Layer || stub.Layer != 0 ||
                    stub.RoadClass != road.RoadClass || stub.AlleyKind != road.AlleyKind ||
                    stub.IsRoundabout || stub.IsBridge || stub.IsTunnel || road.IsBridge || road.IsTunnel ||
                    stub.ForwardLaneCount > 1 || stub.BackwardLaneCount > 1 ||
                    stub.ForwardLaneCount != road.ForwardLaneCount || stub.BackwardLaneCount != road.BackwardLaneCount ||
                    stub.TotalWidth <= 0f || stub.TotalWidth >= 8.5f || stub.Length <= 0f) continue;

                bool forwardEntry = stub.EndNodeId == node.OsmNodeId && road.StartNodeId == node.OsmNodeId;
                if (!forwardEntry && (stub.StartNodeId != node.OsmNodeId || road.EndNodeId != node.OsmNodeId)) continue;
                ulong mouthId = forwardEntry ? stub.StartNodeId : stub.EndNodeId;
                if (!source.TryGetJunction(mouthId, out var mouth)) continue;
                if (!IsSubsumedByCrossingArterial(source, mouth, stub)) continue;

                // Validate both directions before mutating either. Incomplete streaming
                // windows must retain the original lane IDs until both sides are present.
                if (!CanJoinDirection(stub.ForwardLaneIds, road.ForwardLaneIds, forwardEntry, stub.ForwardLaneCount, lanes, junction) ||
                    !CanJoinDirection(stub.BackwardLaneIds, road.BackwardLaneIds, !forwardEntry, stub.BackwardLaneCount, lanes, junction))
                {
                    continue;
                }

                JoinDirection(stub.ForwardLaneIds, road.ForwardLaneIds, forwardEntry, lanes, junction, redirect);
                JoinDirection(stub.BackwardLaneIds, road.BackwardLaneIds, !forwardEntry, lanes, junction, redirect);
                removedSegments.Add(stub.SegmentId);
            }

            if (redirect.Count == 0) return;

            map.Lanes.RemoveAll(l => redirect.ContainsKey(l.LaneId));
            map.Segments.RemoveAll(s => removedSegments.Contains(s.SegmentId));
            RemapReferences(map, redirect);
        }

        private static bool IsSubsumedByCrossingArterial(
            RoadNetworkData source,
            CanonicalJunction mouth,
            CanonicalRoadSegment stub)
        {
            foreach (long id in mouth.ConnectedSegmentIds)
            {
                if (source.TryGetSegment(id, out var cross) && cross.Layer == stub.Layer &&
                    !TrafficGraphBuilder.IsNonVehicularRoadClass(OsmRoadNetworkMapAdapter.MapRoadClass(cross.RoadClass)) &&
                    cross.TotalWidth >= stub.TotalWidth + 4f && stub.Length < cross.TotalWidth * 0.5f)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool CanJoinDirection(
            List<string> shortIds,
            List<string> longIds,
            bool entry,
            int expected,
            Dictionary<string, TrafficLaneDescriptor> lanes,
            TrafficJunctionDescriptor junction)
        {
            if (shortIds.Count != expected || longIds.Count != expected) return false;
            if (expected == 0) return true;
            if (!lanes.TryGetValue(shortIds[0], out var a) || !lanes.TryGetValue(longIds[0], out var b)) return false;
            var from = entry ? a : b;
            var to = entry ? b : a;
            return Vector3.Dot(from.ExitForward.normalized, to.EntryForward.normalized) > 0.85f &&
                (from.SuccessorLaneIds.Contains(to.LaneId) || junction.TurnConnections.Exists(
                    c => c.IsAllowed && c.FromLaneId == from.LaneId && c.ToLaneId == to.LaneId));
        }

        private static void JoinDirection(
            List<string> shortIds,
            List<string> longIds,
            bool entry,
            Dictionary<string, TrafficLaneDescriptor> lanes,
            TrafficJunctionDescriptor junction,
            Dictionary<string, string> redirect)
        {
            if (shortIds.Count == 0) return;
            var a = lanes[shortIds[0]];
            var b = lanes[longIds[0]];
            if (entry)
            {
                b.CenterlinePoints.Insert(0, a.EntryPosition);
                b.EntryPosition = a.EntryPosition;
                b.EntryForward = a.EntryForward;
                b.PredecessorLaneIds = a.PredecessorLaneIds;
                b.IsBoundaryEntry = a.IsBoundaryEntry;
                b.RequiresCurbEntry = true;
            }
            else
            {
                b.CenterlinePoints.Add(a.ExitPosition);
                b.ExitPosition = a.ExitPosition;
                b.ExitForward = a.ExitForward;
                b.SuccessorLaneIds = a.SuccessorLaneIds;
                b.IsBoundaryExit = a.IsBoundaryExit;
                b.AllowedTurnMask = a.AllowedTurnMask;
            }
            redirect.Add(a.LaneId, b.LaneId);
            junction.IncomingLaneIds.Remove(entry ? a.LaneId : b.LaneId);
            junction.OutgoingLaneIds.Remove(entry ? b.LaneId : a.LaneId);
            junction.TurnConnections.RemoveAll(c => c.FromLaneId == a.LaneId || c.ToLaneId == a.LaneId ||
                c.FromLaneId == b.LaneId || c.ToLaneId == b.LaneId);
        }

        private static void RemapReferences(TrafficMapDescriptor map, Dictionary<string, string> redirect)
        {
            foreach (var lane in map.Lanes)
            {
                RedirectIds(lane.SuccessorLaneIds, redirect);
                RedirectIds(lane.PredecessorLaneIds, redirect);
            }
            foreach (var junction in map.Junctions)
            {
                RedirectIds(junction.IncomingLaneIds, redirect);
                RedirectIds(junction.OutgoingLaneIds, redirect);
                foreach (var turn in junction.TurnConnections)
                {
                    bool changed = redirect.TryGetValue(turn.FromLaneId, out string from);
                    if (changed) turn.FromLaneId = from;
                    if (redirect.TryGetValue(turn.ToLaneId, out string to))
                    {
                        turn.ToLaneId = to;
                        changed = true;
                    }
                    if (changed) turn.CurvePoints.Clear(); // Synthesize after the new setback is known.
                }
            }
        }

        private static void RedirectIds(List<string> ids, Dictionary<string, string> redirect)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (redirect.TryGetValue(ids[i], out string next)) ids[i] = next;
            }
        }
    }
}
