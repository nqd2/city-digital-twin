using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Stateless builder for per-vehicle ego, lane, leader, and local spatial neighbor observations.
    /// Mirrors VehicleMicroSimJob's exact leader-detection logic and performs O(k) local neighborhood scans.
    /// </summary>
    internal static class VehiclePerceptionBuilder
    {
        public static bool IsVehicleActive(TrafficGraphData graph, TrafficSimulationState state, int vehicleId)
        {
            if (state == null || !state.IsCreated || graph == null || !graph.IsCreated)
                return false;
            if (vehicleId < 0 || vehicleId >= state.Capacity)
                return false;
            return state.Active[vehicleId] != 0 && state.Behavior[vehicleId].ReachedDestination == 0;
        }

        public static EgoObservation BuildEgoObservation(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            int vehicleId)
        {
            VehicleType vType = state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleBehaviorState beh = state.Behavior[vehicleId];

            float desiredSpeed = ComputeDesiredSpeed(graph, globalMaxSpeedMps, in spec, in kin, in beh);
            float radius = ComputeRadius(in spec);
            Vector3 pos = (Vector3)kin.Position;
            Vector3 fwd = (Vector3)kin.Forward;
            Vector3 vel = fwd * kin.Speed;

            return new EgoObservation(
                vehicleId: vehicleId,
                tripId: beh.TripId,
                vehicleType: vType,
                position: pos,
                forward: fwd,
                velocity: vel,
                speed: kin.Speed,
                acceleration: kin.Acceleration,
                length: spec.Length,
                width: spec.Width,
                radius: radius,
                maxSpeedMps: math.min(spec.MaxSpeedMps, globalMaxSpeedMps),
                desiredSpeedMps: desiredSpeed,
                lateralOffset: kin.LateralOffset,
                subLaneIndex: kin.SubLaneIndex,
                transitState: (VehicleTransitState)beh.TransitState,
                waitTimer: beh.WaitTimer,
                blockTimer: beh.BlockTimer);
        }

        public static LaneObservation BuildLaneObservation(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId)
        {
            VehicleKinematics kin = state.Kinematics[vehicleId];
            int laneIdx = ResolveCurrentLaneIndex(graph, in kin);
            if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                return default;

            LaneData lane = graph.Lanes[laneIdx];
            LaneTrafficStats stats = state.LaneStats[laneIdx];

            bool hasLeft = lane.AdjacentLeftLaneIndex >= 0 && lane.AdjacentLeftLaneIndex < graph.Lanes.Length;
            bool hasRight = lane.AdjacentRightLaneIndex >= 0 && lane.AdjacentRightLaneIndex < graph.Lanes.Length;

            AdjacentLaneSummary leftSummary = hasLeft
                ? BuildAdjacentSummary(graph, state, lane.AdjacentLeftLaneIndex)
                : AdjacentLaneSummary.None;

            AdjacentLaneSummary rightSummary = hasRight
                ? BuildAdjacentSummary(graph, state, lane.AdjacentRightLaneIndex)
                : AdjacentLaneSummary.None;

            float distAlong = kin.TransitionIndex >= 0 ? lane.Length : kin.DistanceAlongLane;
            float remaining = math.max(0f, lane.Length - distAlong);

            return new LaneObservation(
                laneIndex: laneIdx,
                segmentIndex: lane.SegmentIndex,
                length: lane.Length,
                width: lane.Width,
                speedLimitMps: lane.SpeedLimitMps,
                distanceAlongLane: distAlong,
                remainingDistance: remaining,
                subLaneCount: lane.SubLaneCount,
                allowsRightFiltering: lane.AllowsRightFiltering,
                relativeMeanSpeed: stats.RelativeMeanSpeed,
                vehicleCount: stats.VehicleCount,
                hasLeftLane: hasLeft,
                hasRightLane: hasRight,
                leftLane: leftSummary,
                rightLane: rightSummary);
        }

        public static LeaderObservation BuildLeaderObservation(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            int vehicleId)
        {
            VehicleType vType = state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleRouteHeader route = state.RouteHeaders[vehicleId];

            // Case 1: Vehicle is currently traversing a junction Bezier curve -> check target lane entry
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                LaneTransition tr = graph.Transitions[kin.TransitionIndex];
                int toLaneIdx = tr.ToLaneIndex;
                if (toLaneIdx >= 0 && toLaneIdx < graph.Lanes.Length && toLaneIdx < state.LaneVehicleCount.Length)
                {
                    LaneData toLane = graph.Lanes[toLaneIdx];
                    byte targetSubMask = TrafficGraphQueries.ComputeSubLaneMask(toLane, vType, spec, kin.SubLaneIndex, config.Profile);
                    float distRemainingOnCurve = math.max(0f, tr.CurveLength - kin.DistanceAlongCurve);

                    int start = state.LaneVehicleStart[toLaneIdx];
                    int count = state.LaneVehicleCount[toLaneIdx];
                    for (int i = 0; i < count; i++)
                    {
                        LaneVehicleEntry e = state.SortedLaneVehicles[start + i];
                        if (e.VehicleId == vehicleId) continue;
                        if ((e.SubLaneMask & targetSubMask) == 0) continue;

                        float gap = math.max(0.1f, distRemainingOnCurve + (e.DistanceAlongLane - e.Length * 0.5f) - spec.Length * 0.5f);
                        return new LeaderObservation(true, gap, e.Speed, false, true, e.VehicleId);
                    }
                }
                return LeaderObservation.None;
            }

            // Case 2: Vehicle is on a lane
            int laneIdx = kin.LaneIndex;
            if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                return LeaderObservation.None;

            LaneData lane = graph.Lanes[laneIdx];
            byte mySubMask = TrafficGraphQueries.ComputeSubLaneMask(lane, vType, spec, kin.SubLaneIndex, config.Profile);
            float myFront = kin.DistanceAlongLane + spec.Length * 0.5f;

            // 2a. Search sorted slice of current lane
            int laneStart = state.LaneVehicleStart[laneIdx];
            int laneCount = state.LaneVehicleCount[laneIdx];
            for (int i = 0; i < laneCount; i++)
            {
                LaneVehicleEntry e = state.SortedLaneVehicles[laneStart + i];
                if (e.VehicleId == vehicleId) continue;
                if (e.DistanceAlongLane <= kin.DistanceAlongLane) continue;
                if ((e.SubLaneMask & mySubMask) == 0) continue;

                float g = math.max(0.05f, (e.DistanceAlongLane - e.Length * 0.5f) - myFront);
                return new LeaderObservation(true, g, e.Speed, true, false, e.VehicleId);
            }

            // 2b. Peek into next lane across planned transition (up to 55m entry distance)
            JunctionContextObservationBuilder.ResolvePlannedTransition(
                graph, state, vehicleId, laneIdx, in route, out int plannedTr, out int nextLaneIdx);
            if (plannedTr >= 0 && nextLaneIdx >= 0 && nextLaneIdx < state.LaneVehicleCount.Length)
            {
                float distToNextLaneEntry = (lane.Length - myFront) + graph.Transitions[plannedTr].CurveLength;
                if (distToNextLaneEntry < 55.0f)
                {
                    int nStart = state.LaneVehicleStart[nextLaneIdx];
                    int nCount = state.LaneVehicleCount[nextLaneIdx];
                    for (int i = 0; i < nCount; i++)
                    {
                        LaneVehicleEntry e = state.SortedLaneVehicles[nStart + i];
                        if (e.VehicleId == vehicleId) continue;
                        if ((e.SubLaneMask & mySubMask) == 0) continue;

                        float g = math.max(0.05f, distToNextLaneEntry + (e.DistanceAlongLane - e.Length * 0.5f));
                        if (g < 60.0f)
                        {
                            return new LeaderObservation(true, g, e.Speed, false, true, e.VehicleId);
                        }
                        break;
                    }
                }
            }

            return LeaderObservation.None;
        }

        public static IReadOnlyList<NeighborObservation> BuildNeighborObservations(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            HashSet<int> seenNeighbors,
            int vehicleId,
            float maxRangeMeters)
        {
            VehicleKinematics egoKin = state.Kinematics[vehicleId];
            VehicleRouteHeader egoRoute = state.RouteHeaders[vehicleId];
            int egoLaneIdx = ResolveCurrentLaneIndex(graph, in egoKin);
            Vector3 egoPos = (Vector3)egoKin.Position;
            Vector3 egoFwd = (Vector3)egoKin.Forward;
            float rangeSq = maxRangeMeters * maxRangeMeters;

            seenNeighbors.Clear();
            seenNeighbors.Add(vehicleId);
            List<NeighborObservation> results = null;

            // 1. Current lane, left/right adjacent lanes, and planned next lane
            int upcomingJuncIdx = -1;
            if (egoKin.TransitionIndex >= 0 && egoKin.TransitionIndex < graph.Transitions.Length)
            {
                LaneTransition tr = graph.Transitions[egoKin.TransitionIndex];
                upcomingJuncIdx = tr.JunctionIndex;
                ScanLaneNeighbors(graph, state, in config, seenNeighbors, tr.ToLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                ScanLaneNeighbors(graph, state, in config, seenNeighbors, tr.FromLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
            else if (egoLaneIdx >= 0 && egoLaneIdx < graph.Lanes.Length)
            {
                LaneData curLane = graph.Lanes[egoLaneIdx];
                ScanLaneNeighbors(graph, state, in config, seenNeighbors, egoLaneIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                if (curLane.AdjacentLeftLaneIndex >= 0)
                {
                    ScanLaneNeighbors(graph, state, in config, seenNeighbors, curLane.AdjacentLeftLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }
                if (curLane.AdjacentRightLaneIndex >= 0)
                {
                    ScanLaneNeighbors(graph, state, in config, seenNeighbors, curLane.AdjacentRightLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                JunctionContextObservationBuilder.ResolvePlannedTransition(
                    graph, state, vehicleId, egoLaneIdx, in egoRoute, out int plannedTr, out int nextLaneIdx);
                if (nextLaneIdx >= 0)
                {
                    ScanLaneNeighbors(graph, state, in config, seenNeighbors, nextLaneIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                upcomingJuncIdx = (plannedTr >= 0 && plannedTr < graph.Transitions.Length)
                    ? graph.Transitions[plannedTr].JunctionIndex
                    : curLane.DownstreamJunctionIndex;
            }

            // 2. Vehicles tracked at upcoming junction (plus its incoming lanes & nearby linked junction)
            if (upcomingJuncIdx >= 0 && upcomingJuncIdx < graph.Junctions.Length)
            {
                ScanJunctionNeighbors(graph, state, in config, seenNeighbors, upcomingJuncIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);

                JunctionData jd = graph.Junctions[upcomingJuncIdx];
                int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
                for (int k = jd.IncomingLaneStart; k < incEnd; k++)
                {
                    int incLane = graph.JunctionIncomingLanes[k];
                    ScanLaneNeighbors(graph, state, in config, seenNeighbors, incLane, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                if (jd.NearbyJunctionIndex >= 0 && jd.NearbyJunctionIndex < graph.Junctions.Length)
                {
                    ScanJunctionNeighbors(graph, state, in config, seenNeighbors, jd.NearbyJunctionIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }
            }

            return results != null ? (IReadOnlyList<NeighborObservation>)results : Array.Empty<NeighborObservation>();
        }

        public static int ResolveCurrentLaneIndex(TrafficGraphData graph, in VehicleKinematics kin)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                return graph.Transitions[kin.TransitionIndex].FromLaneIndex;
            }
            return kin.LaneIndex;
        }

        private static void ScanLaneNeighbors(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            HashSet<int> seenNeighbors,
            int laneIdx,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (laneIdx < 0 || laneIdx >= state.LaneVehicleCount.Length)
                return;

            int start = state.LaneVehicleStart[laneIdx];
            int count = state.LaneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                int otherId = state.SortedLaneVehicles[start + i].VehicleId;
                TryAddNeighbor(graph, state, in config, seenNeighbors, otherId, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
        }

        private static void ScanJunctionNeighbors(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            HashSet<int> seenNeighbors,
            int junctionIdx,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (junctionIdx < 0 || junctionIdx >= state.JunctionVehicleCount.Length)
                return;

            int count = state.JunctionVehicleCount[junctionIdx];
            int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;
            for (int i = 0; i < count; i++)
            {
                int otherId = state.JunctionVehicles[baseSlot + i].VehicleId;
                TryAddNeighbor(graph, state, in config, seenNeighbors, otherId, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
        }

        private static void TryAddNeighbor(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            HashSet<int> seenNeighbors,
            int otherId,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (!seenNeighbors.Add(otherId))
                return;
            if (!IsVehicleActive(graph, state, otherId))
                return;

            VehicleKinematics otherKin = state.Kinematics[otherId];
            Vector3 otherPos = (Vector3)otherKin.Position;
            Vector3 rel = otherPos - egoPos;
            if (rel.sqrMagnitude > rangeSq)
                return;

            VehicleType otherType = state.Types[otherId];
            VehicleSpec otherSpec = VehicleSpec.Get(otherType, config.Profile);
            Vector3 otherFwd = (Vector3)otherKin.Forward;
            Vector3 otherVel = otherFwd * otherKin.Speed;
            int otherLane = ResolveCurrentLaneIndex(graph, in otherKin);
            bool isSameLane = otherLane >= 0 && otherLane == egoLaneIdx && otherKin.TransitionIndex < 0;
            bool isOncoming = Vector3.Dot(egoFwd, otherFwd) < -0.5f;

            if (results == null)
            {
                results = new List<NeighborObservation>(8);
            }

            results.Add(new NeighborObservation(
                vehicleId: otherId,
                vehicleType: otherType,
                position: otherPos,
                velocity: otherVel,
                speed: otherKin.Speed,
                radius: ComputeRadius(in otherSpec),
                relativeOffset: rel,
                laneIndex: otherLane,
                isSameLane: isSameLane,
                isOncoming: isOncoming));
        }

        private static AdjacentLaneSummary BuildAdjacentSummary(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int laneIdx)
        {
            LaneData adj = graph.Lanes[laneIdx];
            LaneTrafficStats stats = state.LaneStats[laneIdx];
            return new AdjacentLaneSummary(
                laneIndex: laneIdx,
                width: adj.Width,
                speedLimitMps: adj.SpeedLimitMps,
                relativeMeanSpeed: stats.RelativeMeanSpeed,
                vehicleCount: stats.VehicleCount,
                tailClearance: stats.TailClearance);
        }

        private static float ComputeDesiredSpeed(
            TrafficGraphData graph,
            float globalMaxSpeedMps,
            in VehicleSpec spec,
            in VehicleKinematics kin,
            in VehicleBehaviorState beh)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                LaneTransition tr = graph.Transitions[kin.TransitionIndex];
                LaneData toLane = graph.Lanes[tr.ToLaneIndex];
                float turnCap = tr.TurnType == (byte)TurnKind.Straight
                    ? toLane.SpeedLimitMps
                    : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                float curveCap = math.min(turnCap, math.min(spec.MaxSpeedMps, globalMaxSpeedMps));
                return math.max(2.5f, curveCap * spec.SpeedLimitFactor * beh.SpeedPreference);
            }

            int laneIdx = kin.LaneIndex;
            float laneLimit = (laneIdx >= 0 && laneIdx < graph.Lanes.Length)
                ? graph.Lanes[laneIdx].SpeedLimitMps
                : globalMaxSpeedMps;

            float speedCap = math.min(laneLimit, math.min(spec.MaxSpeedMps, globalMaxSpeedMps));
            float desiredSpeed = math.max(2.0f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference);
            if (beh.RecklessFlag != 0) desiredSpeed *= 1.18f;
            return desiredSpeed;
        }

        private static float ComputeRadius(in VehicleSpec spec)
        {
            return 0.5f * math.sqrt(spec.Length * spec.Length + spec.Width * spec.Width);
        }
    }
}
