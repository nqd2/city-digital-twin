using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 6b of TrafficGraphBuilder: classifies LaneData flags and allowed vehicle masks,
    /// applies the circular outer-rim boundary filter, runs reverse-BFS DeadEndTrap reachability
    /// from boundary exits, applies CoreDrivable fallback, and allocates lane-set NativeArrays.
    /// </summary>
    internal static class LaneReachabilityClassifier
    {
        public static void PopulateLanesAndReachability(
            TrafficGraphData graph,
            TrafficMapDescriptor mapDescriptor,
            Allocator allocator,
            in GraphIndexTable index,
            in LaneAdjacencyTable adjacency,
            in JunctionApproachTable approaches,
            in LaneCenterlineTable centerlines,
            in LaneTransitionTable transitions)
        {
            int laneCount = index.LaneCount;
            var allTransitions = transitions.AllTransitions;

            // Build LaneData + Boundary / Drivable / CoreDrivable sets
            var boundaryEntries = new List<int>();
            var boundaryExits = new List<int>();
            var outerBoundaryEntries = new List<int>();
            var outerBoundaryExits = new List<int>();
            var drivable = new List<int>(laneCount);
            var coreDrivable = new List<int>(laneCount);
            float maxNetSpeed = 10f;
            float reqRadius = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.RadiusMeters : 0f;
            float coreLimitSq = reqRadius > 1f ? (reqRadius * 1.15f) * (reqRadius * 1.15f) : float.MaxValue;
            float outerRimMinDistSq = reqRadius > 1f ? (reqRadius * 0.80f) * (reqRadius * 0.80f) : 0f;
            float3 coreCenter = (mapDescriptor.Metadata != null && mapDescriptor.Metadata.BoundingBoxLocal.size.sqrMagnitude > 1f)
                ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.center
                : float3.zero;
            bool isGeoCentered = mapDescriptor.Metadata != null &&
                (math.abs(mapDescriptor.Metadata.OriginLatitude) > 1e-6 || math.abs(mapDescriptor.Metadata.OriginLongitude) > 1e-6);
            float3 rimCenter = isGeoCentered ? float3.zero : coreCenter;

            // Count incoming transitions & detect tight short turning/median crossovers
            var incomingTransitionCount = new int[laneCount];
            var hasNonStraightTurn = new bool[laneCount];
            var hasStraightOut = new bool[laneCount];
            var connectsToWiderRoad = new bool[laneCount];
            for (int i = 0; i < allTransitions.Count; i++)
            {
                var tr = allTransitions[i];
                int src = tr.FromLaneIndex;
                int dst = tr.ToLaneIndex;
                if (dst >= 0 && dst < laneCount) incomingTransitionCount[dst]++;
                if (tr.TurnType == (byte)TurnKind.Straight)
                {
                    if (src >= 0 && src < laneCount) hasStraightOut[src] = true;
                }
                else
                {
                    if (src >= 0 && src < laneCount) hasNonStraightTurn[src] = true;
                    if (dst >= 0 && dst < laneCount) hasNonStraightTurn[dst] = true;
                }

                if (src >= 0 && src < laneCount && dst >= 0 && dst < laneCount)
                {
                    if (adjacency.LaneGroupCount[src] == 1 && adjacency.LaneGroupCount[dst] >= 3) connectsToWiderRoad[src] = true;
                    if (adjacency.LaneGroupCount[dst] == 1 && adjacency.LaneGroupCount[src] >= 3) connectsToWiderRoad[dst] = true;
                }
            }

            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = mapDescriptor.Lanes[i];
                mapDescriptor.TryGetSegment(srcLane.ParentSegmentId, out var srcSeg);
                int segIdx = index.SegmentIdToIndex.TryGetValue(srcLane.ParentSegmentId, out int si) ? si : -1;

                bool isNonVehicular = index.LaneIsNonVehicular[i];
                bool isBoundaryEntry = !isNonVehicular && (srcLane.IsBoundaryEntry || (incomingTransitionCount[i] == 0 && transitions.LaneTransCount[i] > 0));
                bool isBoundaryExit = !isNonVehicular && (srcLane.IsBoundaryExit || (transitions.LaneTransCount[i] == 0 && incomingTransitionCount[i] > 0));

                float3 entryPos = centerlines.EffectiveEntryPos[i];
                float3 exitPos = centerlines.EffectiveExitPos[i];
                float3 midPt = (entryPos + exitPos) * 0.5f;
                float dxCore = midPt.x - coreCenter.x;
                float dzCore = midPt.z - coreCenter.z;
                bool inCoreArea = (dxCore * dxCore + dzCore * dzCore) <= coreLimitSq;
                bool isMinorService = srcLane.IsMinorService ||
                    (srcSeg != null && (srcSeg.RoadClass == TrafficRoadClass.LivingStreet || srcSeg.RoadClass == TrafficRoadClass.Service));

                LaneFlags flags = LaneFlags.None;
                if (isBoundaryEntry) flags |= LaneFlags.BoundaryEntry;
                if (isBoundaryExit) flags |= LaneFlags.BoundaryExit;
                if (inCoreArea) flags |= LaneFlags.CoreArea;
                if (isMinorService) flags |= LaneFlags.MinorService;
                if (srcLane.IsRoundabout || (srcSeg != null && srcSeg.IsRoundabout)) flags |= LaneFlags.Roundabout;
                if (srcSeg != null)
                {
                    if (srcSeg.IsBridge) flags |= LaneFlags.Bridge;
                    if (srcSeg.IsTunnel) flags |= LaneFlags.Tunnel;
                }

                float speedLimit = srcLane.SpeedLimitMps > 1.0f ? srcLane.SpeedLimitMps : 11.1f;
                if (!isNonVehicular && speedLimit > maxNetSpeed) maxNetSpeed = speedLimit;

                // Opposing directions in an alley share one narrow surface; do not widen each to a car lane.
                VehicleTypeMask allowed = srcSeg?.AllowedVehicleMask ?? VehicleTypeMask.All;
                float width = srcSeg != null && srcSeg.IsNarrowAlley && srcLane.Width > 0f
                    ? srcLane.Width
                    : (srcLane.Width > 0.5f ? math.clamp(srcLane.Width, 2.2f, 4.5f) : 3.2f);
                bool isTightShortCrossover = !isBoundaryEntry && !isBoundaryExit && (
                    (adjacency.LaneGroupCount[i] == 1 && centerlines.LaneActualLength[i] < 75.0f && (hasNonStraightTurn[i] || connectsToWiderRoad[i])) ||
                    (centerlines.LaneActualLength[i] < 48.0f && hasNonStraightTurn[i] && (adjacency.LaneGroupCount[i] <= 2 || !hasStraightOut[i]))
                );
                if (isNonVehicular)
                {
                    allowed = VehicleTypeMask.None;
                }
                else if (width < 2.4f || isMinorService || isTightShortCrossover)
                {
                    allowed &= VehicleTypeMask.Motorbike | VehicleTypeMask.Car;
                }

                graph.Lanes[i] = new LaneData
                {
                    LaneIndex = i,
                    SegmentIndex = segIdx,
                    ParentSegmentId = srcLane.ParentSegmentId,
                    OsmWayId = srcLane.OsmWayId,
                    RelativeLaneIndex = srcLane.RelativeLaneIndex,
                    TravelDirection = srcLane.TravelDirection >= 0 ? 1 : -1,
                    Width = width,
                    Length = centerlines.LaneActualLength[i],
                    SpeedLimitMps = speedLimit,
                    TurnMask = srcLane.AllowedTurnMask,
                    EntryPosition = entryPos,
                    ExitPosition = exitPos,
                    EntryForward = centerlines.EffectiveEntryFwd[i],
                    ExitForward = centerlines.EffectiveExitFwd[i],
                    DownstreamJunctionIndex = index.LaneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1,
                    UpstreamJunctionIndex = index.LaneToUpstreamJunc.TryGetValue(i, out int uj) ? uj : -1,
                    AdjacentLeftLaneIndex = adjacency.AdjLeft[i],
                    AdjacentRightLaneIndex = adjacency.AdjRight[i],
                    CenterlineStart = centerlines.LaneCenterStart[i],
                    CenterlineCount = centerlines.LaneCenterCount[i],
                    TransitionStart = transitions.LaneTransStart[i],
                    TransitionCount = transitions.LaneTransCount[i],
                    ApproachGroup = approaches.LaneApproachGroup[i],
                    AllowedVehicleMask = (byte)allowed,
                    Flags = (byte)flags,
                    Layer = srcSeg != null ? srcSeg.Layer : srcLane.Layer,
                    DemandTier = DemandTier(srcSeg?.RoadClass ?? TrafficRoadClass.Unclassified, adjacency.LaneGroupCount[i])
                };

                if (!isNonVehicular && centerlines.LaneActualLength[i] >= 3.0f)
                {
                    drivable.Add(i);
                    if (inCoreArea && transitions.LaneTransCount[i] > 0 && !isMinorService)
                    {
                        coreDrivable.Add(i);
                    }
                    if (isBoundaryEntry)
                    {
                        boundaryEntries.Add(i);
                        if (reqRadius > 1f && !isMinorService)
                        {
                            float edx = entryPos.x - rimCenter.x;
                            float edz = entryPos.z - rimCenter.z;
                            if (edx * edx + edz * edz >= outerRimMinDistSq)
                            {
                                outerBoundaryEntries.Add(i);
                            }
                        }
                    }
                    if (isBoundaryExit)
                    {
                        boundaryExits.Add(i);
                        if (reqRadius > 1f && !isMinorService)
                        {
                            float xdx = exitPos.x - rimCenter.x;
                            float xdz = exitPos.z - rimCenter.z;
                            if (xdx * xdx + xdz * xdz >= outerRimMinDistSq)
                            {
                                outerBoundaryExits.Add(i);
                            }
                        }
                    }
                }
            }

            // On circular OSM maps (reqRadius > 1m), restrict boundary entries/exits strictly to outer-rim lanes
            // so vehicles never spawn or despawn at interior dead-end alleys.
            if (reqRadius > 1f && outerBoundaryEntries.Count > 0 && outerBoundaryExits.Count > 0)
            {
                var outerEntrySet = new HashSet<int>(outerBoundaryEntries);
                var outerExitSet = new HashSet<int>(outerBoundaryExits);
                for (int i = 0; i < laneCount; i++)
                {
                    LaneData ld = graph.Lanes[i];
                    byte f = ld.Flags;
                    if (!outerEntrySet.Contains(i)) f &= unchecked((byte)~LaneFlags.BoundaryEntry);
                    if (!outerExitSet.Contains(i)) f &= unchecked((byte)~LaneFlags.BoundaryExit);
                    ld.Flags = f;
                    graph.Lanes[i] = ld;
                }
                boundaryEntries = outerBoundaryEntries;
                boundaryExits = outerBoundaryExits;
            }

            // Reverse BFS from boundary exits: mark interior dead-end traps that cannot reach any boundary exit
            // and filter boundaryEntries to only those that can reach at least one boundary exit.
            if (boundaryExits.Count > 0)
            {
                boundaryEntries = MarkDeadEndTrapsAndFilterEntries(
                    graph.Lanes,
                    laneCount,
                    allTransitions,
                    boundaryEntries,
                    boundaryExits);
            }

            // Fallback if network has only minor/stub lanes
            if (coreDrivable.Count == 0)
            {
                for (int i = 0; i < drivable.Count; i++)
                {
                    int lIdx = drivable[i];
                    if ((graph.Lanes[lIdx].Flags & (byte)LaneFlags.CoreArea) != 0)
                        coreDrivable.Add(lIdx);
                }
                if (coreDrivable.Count == 0) coreDrivable.AddRange(drivable);
            }

            graph.MaxNetworkSpeedMps = maxNetSpeed;
            graph.BoundaryEntryLanes = new NativeArray<int>(boundaryEntries.Count, allocator);
            for (int i = 0; i < boundaryEntries.Count; i++) graph.BoundaryEntryLanes[i] = boundaryEntries[i];

            graph.BoundaryExitLanes = new NativeArray<int>(boundaryExits.Count, allocator);
            for (int i = 0; i < boundaryExits.Count; i++) graph.BoundaryExitLanes[i] = boundaryExits[i];

            graph.DrivableLanes = new NativeArray<int>(drivable.Count, allocator);
            for (int i = 0; i < drivable.Count; i++) graph.DrivableLanes[i] = drivable[i];

            graph.CoreDrivableLanes = new NativeArray<int>(coreDrivable.Count, allocator);
            for (int i = 0; i < coreDrivable.Count; i++) graph.CoreDrivableLanes[i] = coreDrivable[i];
        }

        // Relative per-lane throughput, not measured traffic counts. Lane count and available
        // row length already contribute separate slots; use parallel lanes as a fallback for
        // roads without an arterial classification. Even the smallest streets retain a ticket.
        private static byte DemandTier(TrafficRoadClass roadClass, int lanesInDirection)
        {
            switch (roadClass)
            {
                case TrafficRoadClass.Motorway:
                case TrafficRoadClass.Trunk:
                case TrafficRoadClass.Primary: return 3;
                case TrafficRoadClass.Secondary: return 2;
                case TrafficRoadClass.Tertiary: return 1;
                case TrafficRoadClass.Unclassified: return lanesInDirection >= 2 ? (byte)2 : (byte)0;
                default: return 0;
            }
        }

        internal static List<int> MarkDeadEndTrapsAndFilterEntries(
            NativeArray<LaneData> lanes,
            int laneCount,
            List<LaneTransition> allTransitions,
            List<int> boundaryEntries,
            List<int> boundaryExits)
        {
            var reverseAdj = new List<int>[laneCount];
            for (int i = 0; i < allTransitions.Count; i++)
            {
                var tr = allTransitions[i];
                if (tr.FromLaneIndex >= 0 && tr.FromLaneIndex < laneCount &&
                    tr.ToLaneIndex >= 0 && tr.ToLaneIndex < laneCount)
                {
                    var list = reverseAdj[tr.ToLaneIndex];
                    if (list == null)
                    {
                        list = new List<int>(4);
                        reverseAdj[tr.ToLaneIndex] = list;
                    }
                    list.Add(tr.FromLaneIndex);
                }
            }

            var canReachExit = new bool[laneCount];
            var bfsQueue = new Queue<int>(boundaryExits.Count * 2);
            for (int i = 0; i < boundaryExits.Count; i++)
            {
                int ex = boundaryExits[i];
                if (!canReachExit[ex])
                {
                    canReachExit[ex] = true;
                    bfsQueue.Enqueue(ex);
                }
            }

            while (bfsQueue.Count > 0)
            {
                int cur = bfsQueue.Dequeue();
                var preds = reverseAdj[cur];
                if (preds == null) continue;
                for (int p = 0; p < preds.Count; p++)
                {
                    int prev = preds[p];
                    if (!canReachExit[prev])
                    {
                        canReachExit[prev] = true;
                        bfsQueue.Enqueue(prev);
                    }
                }
            }

            for (int i = 0; i < laneCount; i++)
            {
                if (!canReachExit[i])
                {
                    LaneData ld = lanes[i];
                    ld.Flags |= (byte)LaneFlags.DeadEndTrap;
                    ld.Flags &= unchecked((byte)~LaneFlags.BoundaryEntry);
                    lanes[i] = ld;
                }
            }

            var reachableEntries = new List<int>(boundaryEntries.Count);
            for (int i = 0; i < boundaryEntries.Count; i++)
            {
                int en = boundaryEntries[i];
                if (canReachExit[en])
                {
                    reachableEntries.Add(en);
                }
            }

            return reachableEntries.Count > 0 ? reachableEntries : boundaryEntries;
        }
    }
}
