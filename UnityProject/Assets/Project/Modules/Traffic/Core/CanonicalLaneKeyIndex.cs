using System;
using System.Collections.Generic;

namespace Project.Traffic
{
    internal readonly struct CanonicalLaneKey : IEquatable<CanonicalLaneKey>
    {
        public readonly long ParentSegmentId;
        public readonly int TravelDirection;
        public readonly int RelativeLaneIndex;

        public CanonicalLaneKey(in LaneData lane)
        {
            ParentSegmentId = lane.ParentSegmentId;
            TravelDirection = lane.TravelDirection;
            RelativeLaneIndex = lane.RelativeLaneIndex;
        }

        public CanonicalLaneKey(long parentSegmentId, int travelDirection, int relativeLaneIndex)
        {
            ParentSegmentId = parentSegmentId;
            TravelDirection = travelDirection;
            RelativeLaneIndex = relativeLaneIndex;
        }

        public bool Equals(CanonicalLaneKey other) =>
            ParentSegmentId == other.ParentSegmentId &&
            TravelDirection == other.TravelDirection &&
            RelativeLaneIndex == other.RelativeLaneIndex;

        public override bool Equals(object obj) => obj is CanonicalLaneKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = ParentSegmentId.GetHashCode();
                h = (h * 397) ^ TravelDirection;
                h = (h * 397) ^ RelativeLaneIndex;
                return h;
            }
        }
    }

    /// <summary>
    /// Canonical lane key indexing, verified transition matching, destination resolution,
    /// and route remapping across traffic graph epochs.
    /// </summary>
    internal static class CanonicalLaneKeyIndex
    {
        public static Dictionary<CanonicalLaneKey, int> BuildLaneLookup(TrafficGraphData graph)
        {
            int count = graph.Lanes.Length;
            var map = new Dictionary<CanonicalLaneKey, int>(count);
            for (int i = 0; i < count; i++)
            {
                var key = new CanonicalLaneKey(graph.Lanes[i]);
                if (!map.ContainsKey(key))
                {
                    map[key] = i;
                }
            }
            return map;
        }

        public static int FindVerifiedTransitionIndex(
            TrafficGraphData graph,
            int fromLaneIdx,
            int toLaneIdx,
            ulong expectedJunctionId)
        {
            LaneData lane = graph.Lanes[fromLaneIdx];
            int end = lane.TransitionStart + lane.TransitionCount;
            int match = -1;
            for (int i = lane.TransitionStart; i < end; i++)
            {
                LaneTransition tr = graph.Transitions[i];
                if (tr.ToLaneIndex != toLaneIdx) continue;
                if (expectedJunctionId != 0UL &&
                    tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length &&
                    graph.Junctions[tr.JunctionIndex].JunctionId != expectedJunctionId)
                {
                    continue;
                }
                if (match >= 0) return -1; // Ambiguous duplicate transition
                match = i;
            }
            return match;
        }

        public static int ResolveDestinationLane(
            in VehicleEpochSnapshot snap,
            TrafficGraphData newGraph,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            in TrafficConfig config,
            TrafficFleetSpawner spawner,
            ref Unity.Mathematics.Random candidateRng,
            int anchorLaneIdx)
        {
            if (snap.HasDestKey && newLaneMap.TryGetValue(snap.DestKey, out int mappedDest))
            {
                return mappedDest;
            }

            if (newGraph.DrivableLanes.Length > 0)
            {
                return spawner.PickDestinationLane(newGraph, in config, ref candidateRng, anchorLaneIdx, snap.Type);
            }

            return anchorLaneIdx;
        }

        public static bool WriteTraversalRoute(
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            int slot,
            int newFromIdx,
            int newToIdx,
            int goalLaneIdx,
            CanonicalLaneKey[] oldRemainingKeys)
        {
            int routeBase = slot * TrafficSimulationState.MaxRouteLength;
            newState.RouteLaneBuffer[routeBase + 0] = newFromIdx;
            newState.RouteLaneBuffer[routeBase + 1] = newToIdx;
            int len = 2;

            // Append any valid connected suffix after ToLaneKey from the old route
            if (oldRemainingKeys != null && oldRemainingKeys.Length >= 2)
            {
                int startIdxInOld = -1;
                for (int i = 0; i < oldRemainingKeys.Length; i++)
                {
                    if (newLaneMap.TryGetValue(oldRemainingKeys[i], out int mapped) && mapped == newToIdx)
                    {
                        startIdxInOld = i;
                        break;
                    }
                }

                if (startIdxInOld >= 0)
                {
                    int prevIdx = newToIdx;
                    for (int i = startIdxInOld + 1; i < oldRemainingKeys.Length && len < TrafficSimulationState.MaxRouteLength; i++)
                    {
                        if (!newLaneMap.TryGetValue(oldRemainingKeys[i], out int nextIdx)) break;
                        if (TrafficGraphQueries.FindTransitionIndex(newGraph.Lanes, newGraph.Transitions, prevIdx, nextIdx) < 0)
                            break;
                        newState.RouteLaneBuffer[routeBase + len] = nextIdx;
                        len++;
                        prevIdx = nextIdx;
                    }
                }
            }

            int lastLane = newState.RouteLaneBuffer[routeBase + len - 1];
            newState.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = goalLaneIdx
            };

            return lastLane == goalLaneIdx;
        }

        public static bool WriteOnLaneRoute(
            TrafficGraphData newGraph,
            TrafficSimulationState newState,
            Dictionary<CanonicalLaneKey, int> newLaneMap,
            int slot,
            int newLaneIdx,
            int goalLaneIdx,
            CanonicalLaneKey[] oldRemainingKeys)
        {
            int routeBase = slot * TrafficSimulationState.MaxRouteLength;
            newState.RouteLaneBuffer[routeBase + 0] = newLaneIdx;
            int len = 1;

            if (oldRemainingKeys != null && oldRemainingKeys.Length >= 2)
            {
                int prevIdx = newLaneIdx;
                int startOffset = (newLaneMap.TryGetValue(oldRemainingKeys[0], out int firstMapped) && firstMapped == newLaneIdx) ? 1 : 0;
                for (int i = startOffset; i < oldRemainingKeys.Length && len < TrafficSimulationState.MaxRouteLength; i++)
                {
                    if (!newLaneMap.TryGetValue(oldRemainingKeys[i], out int nextIdx)) break;
                    if (nextIdx == prevIdx) continue;
                    if (TrafficGraphQueries.FindTransitionIndex(newGraph.Lanes, newGraph.Transitions, prevIdx, nextIdx) < 0)
                        break;
                    newState.RouteLaneBuffer[routeBase + len] = nextIdx;
                    len++;
                    prevIdx = nextIdx;
                }
            }

            int lastLane = newState.RouteLaneBuffer[routeBase + len - 1];
            newState.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = goalLaneIdx
            };

            return lastLane == goalLaneIdx;
        }
    }
}
