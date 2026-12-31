using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Stateless builder for upcoming junction context (signals, blocked-target clearance,
    /// priority conflicts) and route/transition lookahead observations.
    /// </summary>
    internal static class JunctionContextObservationBuilder
    {
        public static JunctionObservation BuildJunctionObservation(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            int vehicleId)
        {
            VehicleType vType = state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleRouteHeader route = state.RouteHeaders[vehicleId];

            int activeTr = -1;
            int nextLaneIdx = -1;
            float distToStopLine = 0f;
            byte approachGroup = 0;
            int jIdx = -1;

            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                activeTr = kin.TransitionIndex;
                LaneTransition tr = graph.Transitions[activeTr];
                nextLaneIdx = tr.ToLaneIndex;
                approachGroup = tr.ApproachGroup;
                jIdx = tr.JunctionIndex;
                distToStopLine = 0f;
            }
            else
            {
                int laneIdx = kin.LaneIndex;
                if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                    return JunctionObservation.None;

                LaneData lane = graph.Lanes[laneIdx];
                distToStopLine = math.max(0f, lane.Length - kin.DistanceAlongLane - spec.Length * 0.5f);
                approachGroup = lane.ApproachGroup;

                ResolvePlannedTransition(graph, state, vehicleId, laneIdx, in route, out activeTr, out nextLaneIdx);
                if (activeTr >= 0 && activeTr < graph.Transitions.Length)
                {
                    jIdx = graph.Transitions[activeTr].JunctionIndex;
                    approachGroup = graph.Transitions[activeTr].ApproachGroup;
                }
                else
                {
                    jIdx = lane.DownstreamJunctionIndex;
                }
            }

            if (jIdx < 0 || jIdx >= graph.Junctions.Length)
                return JunctionObservation.None;

            JunctionData jd = graph.Junctions[jIdx];
            TrafficControlKind controlKind = (TrafficControlKind)jd.ControlType;

            SignalColor signalColor = SignalColor.Green;
            float phaseElapsed = 0f;
            bool isRedOrYellow = false;

            if (controlKind == TrafficControlKind.TrafficSignal &&
                jd.SignalIndex >= 0 && jd.SignalIndex < state.JunctionLights.Length)
            {
                JunctionLightState light = state.JunctionLights[jd.SignalIndex];
                signalColor = TrafficGraphQueries.GetSignalColorForApproach(in light, approachGroup);
                phaseElapsed = light.PhaseElapsed;
                isRedOrYellow = signalColor == SignalColor.Red ||
                                signalColor == SignalColor.AllRed ||
                                signalColor == SignalColor.Yellow;
            }

            TurnKind turnKind = TurnKind.Straight;
            byte priorityRank = 2;
            bool hasConflict = false;

            if (activeTr >= 0 && activeTr < graph.Transitions.Length)
            {
                LaneTransition tr = graph.Transitions[activeTr];
                turnKind = (TurnKind)tr.TurnType;
                priorityRank = tr.PriorityRank;

                if (tr.ConflictMask != 0UL)
                {
                    bool checkPriority = (controlKind != TrafficControlKind.TrafficSignal) ||
                                         (turnKind == TurnKind.Left) ||
                                         (turnKind == TurnKind.UTurn);
                    if (checkPriority)
                    {
                        hasConflict = HasHigherPriorityConflict(graph, state, vehicleId, jIdx, in tr, distToStopLine, kin.Speed);
                    }
                }
            }

            bool isTargetBlocked = false;
            if (nextLaneIdx >= 0 && nextLaneIdx < state.LaneStats.Length && nextLaneIdx < graph.Lanes.Length)
            {
                float neededClearance = spec.Length + 1.4f;
                isTargetBlocked = state.LaneStats[nextLaneIdx].TailClearance < neededClearance &&
                                  graph.Lanes[nextLaneIdx].Length >= neededClearance + 2.0f;
            }

            return new JunctionObservation(
                hasUpcomingJunction: true,
                junctionIndex: jIdx,
                distanceToStopLine: distToStopLine,
                controlKind: controlKind,
                signalColor: signalColor,
                phaseElapsed: phaseElapsed,
                isRedOrYellow: isRedOrYellow,
                turnKind: turnKind,
                priorityRank: priorityRank,
                isTargetLaneBlocked: isTargetBlocked,
                hasHigherPriorityConflict: hasConflict);
        }

        public static RouteObservation BuildRouteObservation(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId)
        {
            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleRouteHeader route = state.RouteHeaders[vehicleId];
            int laneIdx = VehiclePerceptionBuilder.ResolveCurrentLaneIndex(graph, in kin);

            int plannedTr = -1;
            int nextLaneIdx = -1;
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                plannedTr = kin.TransitionIndex;
                nextLaneIdx = graph.Transitions[plannedTr].ToLaneIndex;
            }
            else if (laneIdx >= 0 && laneIdx < graph.Lanes.Length)
            {
                ResolvePlannedTransition(graph, state, vehicleId, laneIdx, in route, out plannedTr, out nextLaneIdx);
            }

            Vector3 destPos = Vector3.zero;
            if (route.DestinationLaneIndex >= 0 && route.DestinationLaneIndex < graph.Lanes.Length)
            {
                destPos = (Vector3)graph.Lanes[route.DestinationLaneIndex].ExitPosition;
            }

            Vector3 lookahead = ComputeLookaheadWaypoint(graph, in kin, laneIdx, plannedTr, nextLaneIdx, 15.0f);

            IReadOnlyList<TransitionOption> available = Array.Empty<TransitionOption>();
            if (laneIdx >= 0 && laneIdx < graph.Lanes.Length)
            {
                LaneData lane = graph.Lanes[laneIdx];
                if (lane.TransitionCount > 0)
                {
                    byte myTypeMask = (byte)VehicleSpec.ToMask(state.Types[vehicleId]);
                    var options = new List<TransitionOption>(lane.TransitionCount);
                    for (int i = 0; i < lane.TransitionCount; i++)
                    {
                        int trIdx = lane.TransitionStart + i;
                        LaneTransition tr = graph.Transitions[trIdx];
                        int toIdx = tr.ToLaneIndex;
                        if (toIdx < 0 || toIdx >= graph.Lanes.Length)
                            continue;
                        if ((graph.Lanes[toIdx].AllowedVehicleMask & myTypeMask) == 0)
                            continue;

                        float relSpeed = 1f;
                        float tailClear = 0f;
                        int vCount = 0;
                        if (toIdx < state.LaneStats.Length)
                        {
                            LaneTrafficStats st = state.LaneStats[toIdx];
                            relSpeed = st.RelativeMeanSpeed;
                            tailClear = st.TailClearance;
                            vCount = st.VehicleCount;
                        }

                        options.Add(new TransitionOption(
                            transitionIndex: trIdx,
                            toLaneIndex: toIdx,
                            turnKind: (TurnKind)tr.TurnType,
                            priorityRank: tr.PriorityRank,
                            targetLaneRelativeSpeed: relSpeed,
                            targetLaneTailClearance: tailClear,
                            targetLaneVehicleCount: vCount));
                    }
                    if (options.Count > 0)
                    {
                        available = options;
                    }
                }
            }

            return new RouteObservation(
                currentStep: route.CurrentStep,
                routeLength: route.RouteLength,
                destinationLaneIndex: route.DestinationLaneIndex,
                destinationPosition: destPos,
                lookaheadWaypoint: lookahead,
                plannedTransitionIndex: plannedTr,
                nextLaneIndex: nextLaneIdx,
                availableTransitions: available);
        }

        public static void ResolvePlannedTransition(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId,
            int laneIdx,
            in VehicleRouteHeader route,
            out int plannedTr,
            out int nextLaneIdx)
        {
            plannedTr = -1;
            nextLaneIdx = -1;

            if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                return;

            LaneData lane = graph.Lanes[laneIdx];
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            if (route.RouteLength > 0 && route.CurrentStep + 1 < route.RouteLength)
            {
                nextLaneIdx = state.RouteLaneBuffer[routeBase + route.CurrentStep + 1];
                plannedTr = TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneIdx, nextLaneIdx);
            }

            if (plannedTr < 0)
            {
                int behTr = state.Behavior[vehicleId].PlannedTransitionIndex;
                if (behTr >= lane.TransitionStart && behTr < lane.TransitionStart + lane.TransitionCount)
                {
                    plannedTr = behTr;
                    nextLaneIdx = graph.Transitions[plannedTr].ToLaneIndex;
                    return;
                }
            }

            if (plannedTr < 0 && lane.TransitionCount > 0 && laneIdx != route.DestinationLaneIndex)
            {
                int pickOffset = (vehicleId + route.CurrentStep) % lane.TransitionCount;
                plannedTr = lane.TransitionStart + pickOffset;
                nextLaneIdx = graph.Transitions[plannedTr].ToLaneIndex;
            }
        }

        private static Vector3 ComputeLookaheadWaypoint(
            TrafficGraphData graph,
            in VehicleKinematics kin,
            int laneIdx,
            int plannedTr,
            int nextLaneIdx,
            float lookaheadMeters)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                LaneTransition tr = graph.Transitions[kin.TransitionIndex];
                float targetDist = kin.DistanceAlongCurve + lookaheadMeters;
                if (targetDist <= tr.CurveLength || tr.ToLaneIndex < 0 || tr.ToLaneIndex >= graph.Lanes.Length)
                {
                    LaneData fallbackLane = graph.Lanes[tr.ToLaneIndex];
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.TransitionCurvePoints, graph.TransitionCurveCumDist,
                        tr.CurvePointStart, tr.CurvePointCount,
                        math.min(targetDist, tr.CurveLength),
                        fallbackLane.EntryPosition, fallbackLane.EntryForward,
                        out float3 pos, out _);
                    return (Vector3)pos;
                }

                float spill = targetDist - tr.CurveLength;
                LaneData nextLane = graph.Lanes[tr.ToLaneIndex];
                TrafficGraphQueries.EvaluatePolyline(
                    graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                    nextLane.CenterlineStart, nextLane.CenterlineCount,
                    math.min(spill, nextLane.Length),
                    nextLane.EntryPosition, nextLane.EntryForward,
                    out float3 nextPos, out _);
                return (Vector3)nextPos;
            }

            if (laneIdx < 0 || laneIdx >= graph.Lanes.Length)
                return (Vector3)kin.Position;

            LaneData lane = graph.Lanes[laneIdx];
            float target = kin.DistanceAlongLane + lookaheadMeters;
            if (target <= lane.Length || plannedTr < 0 || plannedTr >= graph.Transitions.Length)
            {
                TrafficGraphQueries.EvaluatePolyline(
                    graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                    lane.CenterlineStart, lane.CenterlineCount,
                    math.min(target, lane.Length),
                    lane.EntryPosition, lane.EntryForward,
                    out float3 pos, out _);
                return (Vector3)pos;
            }

            float overshoot = target - lane.Length;
            LaneTransition pTr = graph.Transitions[plannedTr];
            if (overshoot <= pTr.CurveLength || nextLaneIdx < 0 || nextLaneIdx >= graph.Lanes.Length)
            {
                TrafficGraphQueries.EvaluatePolyline(
                    graph.TransitionCurvePoints, graph.TransitionCurveCumDist,
                    pTr.CurvePointStart, pTr.CurvePointCount,
                    math.min(overshoot, pTr.CurveLength),
                    lane.ExitPosition, lane.ExitForward,
                    out float3 cPos, out _);
                return (Vector3)cPos;
            }

            float spillNext = overshoot - pTr.CurveLength;
            LaneData dstLane = graph.Lanes[nextLaneIdx];
            TrafficGraphQueries.EvaluatePolyline(
                graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                dstLane.CenterlineStart, dstLane.CenterlineCount,
                math.min(spillNext, dstLane.Length),
                dstLane.EntryPosition, dstLane.EntryForward,
                out float3 nPos, out _);
            return (Vector3)nPos;
        }

        private static bool HasHigherPriorityConflict(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int myVehicleId,
            int junctionIdx,
            in LaneTransition myTr,
            float distToStopLine,
            float mySpeed)
        {
            if (junctionIdx < 0 || junctionIdx >= state.JunctionVehicleCount.Length)
                return false;

            int count = state.JunctionVehicleCount[junctionIdx];
            if (count > 0)
            {
                float myEta = mySpeed > 0.5f ? (distToStopLine / mySpeed) : (distToStopLine <= 5.0f ? 1.5f : 8.0f);
                int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;

                for (int i = 0; i < count; i++)
                {
                    JunctionVehicleEntry other = state.JunctionVehicles[baseSlot + i];
                    if (other.VehicleId == myVehicleId) continue;
                    if (other.LocalTransitionIndex < 0 || other.LocalTransitionIndex >= 64) continue;

                    if ((myTr.ConflictMask & (1UL << other.LocalTransitionIndex)) == 0UL)
                        continue;

                    if (other.IsInsideJunction != 0)
                        return true;

                    if (other.PriorityRank > myTr.PriorityRank && other.EtaSeconds < 3.0f)
                        return true;

                    if (other.PriorityRank == myTr.PriorityRank && other.EtaSeconds < 2.6f)
                    {
                        if (other.EtaSeconds + 0.35f < myEta ||
                            (math.abs(other.EtaSeconds - myEta) <= 0.35f && other.VehicleId < myVehicleId))
                        {
                            return true;
                        }
                    }
                }
            }

            int nearbyJunc = graph.Junctions[junctionIdx].NearbyJunctionIndex;
            if (nearbyJunc >= 0 && nearbyJunc < state.JunctionVehicleCount.Length)
            {
                int nCount = state.JunctionVehicleCount[nearbyJunc];
                int nBase = nearbyJunc * TrafficSimulationState.MaxJunctionTrackedVehicles;
                for (int i = 0; i < nCount; i++)
                {
                    JunctionVehicleEntry other = state.JunctionVehicles[nBase + i];
                    if (other.VehicleId == myVehicleId) continue;
                    if (other.IsInsideJunction != 0 && other.PriorityRank >= myTr.PriorityRank)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
