using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Concrete ITrafficObservationProvider backed directly by TrafficGraphData and TrafficSimulationState.
    /// Mirrors VehicleMicroSimJob's exact leader, signal, blocked-junction, and priority-conflict logic,
    /// and performs an O(k) local spatial neighbor scan without iterating the full vehicle array.
    /// </summary>
    public sealed class TrafficWorldObservationProvider : ITrafficObservationProvider
    {
        private readonly TrafficGraphData _graph;
        private readonly TrafficSimulationState _state;
        private readonly HashSet<int> _seenNeighbors = new HashSet<int>();

        private TrafficConfig _config;
        private float _globalMaxSpeedMps;
        private int _stepIndex;
        private double _simulationTimeSec;
        private float _deltaTimeSec;

        public int StepIndex => _stepIndex;
        public double SimulationTimeSec => _simulationTimeSec;
        public float DeltaTimeSec => _deltaTimeSec;
        public TrafficProfile Profile => _config.Profile;

        public TrafficWorldObservationProvider(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficConfig config,
            float globalMaxSpeedMps)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _state = state ?? throw new ArgumentNullException(nameof(state));
            _config = config;
            _globalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
        }

        public void BeginStep(
            int stepIndex,
            double simulationTimeSec,
            float deltaTimeSec,
            TrafficConfig config,
            float globalMaxSpeedMps)
        {
            _stepIndex = stepIndex;
            _simulationTimeSec = simulationTimeSec;
            _deltaTimeSec = deltaTimeSec;
            _config = config;
            _globalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
        }

        public bool IsVehicleActive(int vehicleId)
        {
            if (_state == null || !_state.IsCreated || _graph == null || !_graph.IsCreated)
                return false;
            if (vehicleId < 0 || vehicleId >= _state.Capacity)
                return false;
            return _state.Active[vehicleId] != 0 && _state.Behavior[vehicleId].ReachedDestination == 0;
        }

        public EgoObservation GetEgoObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return default;

            VehicleType vType = _state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, _config.Profile);
            VehicleKinematics kin = _state.Kinematics[vehicleId];
            VehicleBehaviorState beh = _state.Behavior[vehicleId];

            float desiredSpeed = ComputeDesiredSpeed(vType, in spec, in kin, in beh);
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
                maxSpeedMps: math.min(spec.MaxSpeedMps, _globalMaxSpeedMps),
                desiredSpeedMps: desiredSpeed,
                lateralOffset: kin.LateralOffset,
                subLaneIndex: kin.SubLaneIndex,
                transitState: (VehicleTransitState)beh.TransitState,
                waitTimer: beh.WaitTimer,
                blockTimer: beh.BlockTimer);
        }

        public LaneObservation GetLaneObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return default;

            VehicleKinematics kin = _state.Kinematics[vehicleId];
            int laneIdx = ResolveCurrentLaneIndex(in kin);
            if (laneIdx < 0 || laneIdx >= _graph.Lanes.Length)
                return default;

            LaneData lane = _graph.Lanes[laneIdx];
            LaneTrafficStats stats = _state.LaneStats[laneIdx];

            bool hasLeft = lane.AdjacentLeftLaneIndex >= 0 && lane.AdjacentLeftLaneIndex < _graph.Lanes.Length;
            bool hasRight = lane.AdjacentRightLaneIndex >= 0 && lane.AdjacentRightLaneIndex < _graph.Lanes.Length;

            AdjacentLaneSummary leftSummary = hasLeft
                ? BuildAdjacentSummary(lane.AdjacentLeftLaneIndex)
                : AdjacentLaneSummary.None;

            AdjacentLaneSummary rightSummary = hasRight
                ? BuildAdjacentSummary(lane.AdjacentRightLaneIndex)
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

        public LeaderObservation GetLeaderObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return LeaderObservation.None;

            VehicleType vType = _state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, _config.Profile);
            VehicleKinematics kin = _state.Kinematics[vehicleId];
            VehicleRouteHeader route = _state.RouteHeaders[vehicleId];

            // Case 1: Vehicle is currently traversing a junction Bezier curve -> check target lane entry
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                LaneTransition tr = _graph.Transitions[kin.TransitionIndex];
                int toLaneIdx = tr.ToLaneIndex;
                if (toLaneIdx >= 0 && toLaneIdx < _graph.Lanes.Length && toLaneIdx < _state.LaneVehicleCount.Length)
                {
                    LaneData toLane = _graph.Lanes[toLaneIdx];
                    byte targetSubMask = TrafficGraphQueries.ComputeSubLaneMask(toLane, vType, spec, kin.SubLaneIndex, _config.Profile);
                    float distRemainingOnCurve = math.max(0f, tr.CurveLength - kin.DistanceAlongCurve);

                    int start = _state.LaneVehicleStart[toLaneIdx];
                    int count = _state.LaneVehicleCount[toLaneIdx];
                    for (int i = 0; i < count; i++)
                    {
                        LaneVehicleEntry e = _state.SortedLaneVehicles[start + i];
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
            if (laneIdx < 0 || laneIdx >= _graph.Lanes.Length)
                return LeaderObservation.None;

            LaneData lane = _graph.Lanes[laneIdx];
            byte mySubMask = TrafficGraphQueries.ComputeSubLaneMask(lane, vType, spec, kin.SubLaneIndex, _config.Profile);
            float myFront = kin.DistanceAlongLane + spec.Length * 0.5f;

            // 2a. Search sorted slice of current lane
            int laneStart = _state.LaneVehicleStart[laneIdx];
            int laneCount = _state.LaneVehicleCount[laneIdx];
            for (int i = 0; i < laneCount; i++)
            {
                LaneVehicleEntry e = _state.SortedLaneVehicles[laneStart + i];
                if (e.VehicleId == vehicleId) continue;
                if (e.DistanceAlongLane <= kin.DistanceAlongLane) continue;
                if ((e.SubLaneMask & mySubMask) == 0) continue;

                float g = math.max(0.05f, (e.DistanceAlongLane - e.Length * 0.5f) - myFront);
                return new LeaderObservation(true, g, e.Speed, true, false, e.VehicleId);
            }

            // 2b. Peek into next lane across planned transition (up to 55m entry distance)
            ResolvePlannedTransition(vehicleId, laneIdx, in route, out int plannedTr, out int nextLaneIdx);
            if (plannedTr >= 0 && nextLaneIdx >= 0 && nextLaneIdx < _state.LaneVehicleCount.Length)
            {
                float distToNextLaneEntry = (lane.Length - myFront) + _graph.Transitions[plannedTr].CurveLength;
                if (distToNextLaneEntry < 55.0f)
                {
                    int nStart = _state.LaneVehicleStart[nextLaneIdx];
                    int nCount = _state.LaneVehicleCount[nextLaneIdx];
                    for (int i = 0; i < nCount; i++)
                    {
                        LaneVehicleEntry e = _state.SortedLaneVehicles[nStart + i];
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

        public JunctionObservation GetJunctionObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return JunctionObservation.None;

            VehicleType vType = _state.Types[vehicleId];
            VehicleSpec spec = VehicleSpec.Get(vType, _config.Profile);
            VehicleKinematics kin = _state.Kinematics[vehicleId];
            VehicleRouteHeader route = _state.RouteHeaders[vehicleId];

            int activeTr = -1;
            int nextLaneIdx = -1;
            float distToStopLine = 0f;
            byte approachGroup = 0;
            int jIdx = -1;

            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                activeTr = kin.TransitionIndex;
                LaneTransition tr = _graph.Transitions[activeTr];
                nextLaneIdx = tr.ToLaneIndex;
                approachGroup = tr.ApproachGroup;
                jIdx = tr.JunctionIndex;
                distToStopLine = 0f;
            }
            else
            {
                int laneIdx = kin.LaneIndex;
                if (laneIdx < 0 || laneIdx >= _graph.Lanes.Length)
                    return JunctionObservation.None;

                LaneData lane = _graph.Lanes[laneIdx];
                distToStopLine = math.max(0f, lane.Length - kin.DistanceAlongLane - spec.Length * 0.5f);
                approachGroup = lane.ApproachGroup;

                ResolvePlannedTransition(vehicleId, laneIdx, in route, out activeTr, out nextLaneIdx);
                if (activeTr >= 0 && activeTr < _graph.Transitions.Length)
                {
                    jIdx = _graph.Transitions[activeTr].JunctionIndex;
                    approachGroup = _graph.Transitions[activeTr].ApproachGroup;
                }
                else
                {
                    jIdx = lane.DownstreamJunctionIndex;
                }
            }

            if (jIdx < 0 || jIdx >= _graph.Junctions.Length)
                return JunctionObservation.None;

            JunctionData jd = _graph.Junctions[jIdx];
            TrafficControlKind controlKind = (TrafficControlKind)jd.ControlType;

            SignalColor signalColor = SignalColor.Green;
            float phaseElapsed = 0f;
            bool isRedOrYellow = false;

            if (controlKind == TrafficControlKind.TrafficSignal &&
                jd.SignalIndex >= 0 && jd.SignalIndex < _state.JunctionLights.Length)
            {
                JunctionLightState light = _state.JunctionLights[jd.SignalIndex];
                signalColor = TrafficGraphQueries.GetSignalColorForApproach(in light, approachGroup);
                phaseElapsed = light.PhaseElapsed;
                isRedOrYellow = signalColor == SignalColor.Red ||
                                signalColor == SignalColor.AllRed ||
                                signalColor == SignalColor.Yellow;
            }

            TurnKind turnKind = TurnKind.Straight;
            byte priorityRank = 2;
            bool hasConflict = false;

            if (activeTr >= 0 && activeTr < _graph.Transitions.Length)
            {
                LaneTransition tr = _graph.Transitions[activeTr];
                turnKind = (TurnKind)tr.TurnType;
                priorityRank = tr.PriorityRank;

                if (tr.ConflictMask != 0UL)
                {
                    bool checkPriority = (controlKind != TrafficControlKind.TrafficSignal) ||
                                         (turnKind == TurnKind.Left) ||
                                         (turnKind == TurnKind.UTurn);
                    if (checkPriority)
                    {
                        hasConflict = HasHigherPriorityConflict(vehicleId, jIdx, in tr, distToStopLine, kin.Speed);
                    }
                }
            }

            bool isTargetBlocked = false;
            if (nextLaneIdx >= 0 && nextLaneIdx < _state.LaneStats.Length && nextLaneIdx < _graph.Lanes.Length)
            {
                float neededClearance = spec.Length + 1.4f;
                isTargetBlocked = _state.LaneStats[nextLaneIdx].TailClearance < neededClearance &&
                                  _graph.Lanes[nextLaneIdx].Length >= neededClearance + 2.0f;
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

        public RouteObservation GetRouteObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return RouteObservation.Empty;

            VehicleKinematics kin = _state.Kinematics[vehicleId];
            VehicleRouteHeader route = _state.RouteHeaders[vehicleId];
            int laneIdx = ResolveCurrentLaneIndex(in kin);

            int plannedTr = -1;
            int nextLaneIdx = -1;
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                plannedTr = kin.TransitionIndex;
                nextLaneIdx = _graph.Transitions[plannedTr].ToLaneIndex;
            }
            else if (laneIdx >= 0 && laneIdx < _graph.Lanes.Length)
            {
                ResolvePlannedTransition(vehicleId, laneIdx, in route, out plannedTr, out nextLaneIdx);
            }

            Vector3 destPos = Vector3.zero;
            if (route.DestinationLaneIndex >= 0 && route.DestinationLaneIndex < _graph.Lanes.Length)
            {
                destPos = (Vector3)_graph.Lanes[route.DestinationLaneIndex].ExitPosition;
            }

            Vector3 lookahead = ComputeLookaheadWaypoint(in kin, laneIdx, plannedTr, nextLaneIdx, 15.0f);

            IReadOnlyList<TransitionOption> available = Array.Empty<TransitionOption>();
            if (laneIdx >= 0 && laneIdx < _graph.Lanes.Length)
            {
                LaneData lane = _graph.Lanes[laneIdx];
                if (lane.TransitionCount > 0)
                {
                    byte myTypeMask = (byte)VehicleSpec.ToMask(_state.Types[vehicleId]);
                    var options = new List<TransitionOption>(lane.TransitionCount);
                    for (int i = 0; i < lane.TransitionCount; i++)
                    {
                        int trIdx = lane.TransitionStart + i;
                        LaneTransition tr = _graph.Transitions[trIdx];
                        int toIdx = tr.ToLaneIndex;
                        if (toIdx < 0 || toIdx >= _graph.Lanes.Length)
                            continue;
                        if ((_graph.Lanes[toIdx].AllowedVehicleMask & myTypeMask) == 0)
                            continue;

                        float relSpeed = 1f;
                        float tailClear = 0f;
                        int vCount = 0;
                        if (toIdx < _state.LaneStats.Length)
                        {
                            LaneTrafficStats st = _state.LaneStats[toIdx];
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

        public IReadOnlyList<NeighborObservation> GetNeighborObservations(int vehicleId, float maxRangeMeters = 25f)
        {
            if (!IsVehicleActive(vehicleId) || maxRangeMeters <= 0f)
                return Array.Empty<NeighborObservation>();

            VehicleKinematics egoKin = _state.Kinematics[vehicleId];
            VehicleRouteHeader egoRoute = _state.RouteHeaders[vehicleId];
            int egoLaneIdx = ResolveCurrentLaneIndex(in egoKin);
            Vector3 egoPos = (Vector3)egoKin.Position;
            Vector3 egoFwd = (Vector3)egoKin.Forward;
            float rangeSq = maxRangeMeters * maxRangeMeters;

            _seenNeighbors.Clear();
            _seenNeighbors.Add(vehicleId);
            List<NeighborObservation> results = null;

            // 1. Current lane, left/right adjacent lanes, and planned next lane
            int upcomingJuncIdx = -1;
            if (egoKin.TransitionIndex >= 0 && egoKin.TransitionIndex < _graph.Transitions.Length)
            {
                LaneTransition tr = _graph.Transitions[egoKin.TransitionIndex];
                upcomingJuncIdx = tr.JunctionIndex;
                ScanLaneNeighbors(tr.ToLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                ScanLaneNeighbors(tr.FromLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
            else if (egoLaneIdx >= 0 && egoLaneIdx < _graph.Lanes.Length)
            {
                LaneData curLane = _graph.Lanes[egoLaneIdx];
                ScanLaneNeighbors(egoLaneIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                if (curLane.AdjacentLeftLaneIndex >= 0)
                {
                    ScanLaneNeighbors(curLane.AdjacentLeftLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }
                if (curLane.AdjacentRightLaneIndex >= 0)
                {
                    ScanLaneNeighbors(curLane.AdjacentRightLaneIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                ResolvePlannedTransition(vehicleId, egoLaneIdx, in egoRoute, out int plannedTr, out int nextLaneIdx);
                if (nextLaneIdx >= 0)
                {
                    ScanLaneNeighbors(nextLaneIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                upcomingJuncIdx = (plannedTr >= 0 && plannedTr < _graph.Transitions.Length)
                    ? _graph.Transitions[plannedTr].JunctionIndex
                    : curLane.DownstreamJunctionIndex;
            }

            // 2. Vehicles tracked at upcoming junction (plus its incoming lanes & nearby linked junction)
            if (upcomingJuncIdx >= 0 && upcomingJuncIdx < _graph.Junctions.Length)
            {
                ScanJunctionNeighbors(upcomingJuncIdx, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);

                JunctionData jd = _graph.Junctions[upcomingJuncIdx];
                int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
                for (int k = jd.IncomingLaneStart; k < incEnd; k++)
                {
                    int incLane = _graph.JunctionIncomingLanes[k];
                    ScanLaneNeighbors(incLane, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }

                if (jd.NearbyJunctionIndex >= 0 && jd.NearbyJunctionIndex < _graph.Junctions.Length)
                {
                    ScanJunctionNeighbors(jd.NearbyJunctionIndex, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
                }
            }

            return results != null ? (IReadOnlyList<NeighborObservation>)results : Array.Empty<NeighborObservation>();
        }

        private void ScanLaneNeighbors(
            int laneIdx,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (laneIdx < 0 || laneIdx >= _state.LaneVehicleCount.Length)
                return;

            int start = _state.LaneVehicleStart[laneIdx];
            int count = _state.LaneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                int otherId = _state.SortedLaneVehicles[start + i].VehicleId;
                TryAddNeighbor(otherId, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
        }

        private void ScanJunctionNeighbors(
            int junctionIdx,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (junctionIdx < 0 || junctionIdx >= _state.JunctionVehicleCount.Length)
                return;

            int count = _state.JunctionVehicleCount[junctionIdx];
            int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;
            for (int i = 0; i < count; i++)
            {
                int otherId = _state.JunctionVehicles[baseSlot + i].VehicleId;
                TryAddNeighbor(otherId, egoLaneIdx, egoPos, egoFwd, rangeSq, ref results);
            }
        }

        private void TryAddNeighbor(
            int otherId,
            int egoLaneIdx,
            Vector3 egoPos,
            Vector3 egoFwd,
            float rangeSq,
            ref List<NeighborObservation> results)
        {
            if (!_seenNeighbors.Add(otherId))
                return;
            if (!IsVehicleActive(otherId))
                return;

            VehicleKinematics otherKin = _state.Kinematics[otherId];
            Vector3 otherPos = (Vector3)otherKin.Position;
            Vector3 rel = otherPos - egoPos;
            if (rel.sqrMagnitude > rangeSq)
                return;

            VehicleType otherType = _state.Types[otherId];
            VehicleSpec otherSpec = VehicleSpec.Get(otherType, _config.Profile);
            Vector3 otherFwd = (Vector3)otherKin.Forward;
            Vector3 otherVel = otherFwd * otherKin.Speed;
            int otherLane = ResolveCurrentLaneIndex(in otherKin);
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

        private AdjacentLaneSummary BuildAdjacentSummary(int laneIdx)
        {
            LaneData adj = _graph.Lanes[laneIdx];
            LaneTrafficStats stats = _state.LaneStats[laneIdx];
            return new AdjacentLaneSummary(
                laneIndex: laneIdx,
                width: adj.Width,
                speedLimitMps: adj.SpeedLimitMps,
                relativeMeanSpeed: stats.RelativeMeanSpeed,
                vehicleCount: stats.VehicleCount,
                tailClearance: stats.TailClearance);
        }

        private int ResolveCurrentLaneIndex(in VehicleKinematics kin)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                return _graph.Transitions[kin.TransitionIndex].FromLaneIndex;
            }
            return kin.LaneIndex;
        }

        private void ResolvePlannedTransition(
            int vehicleId,
            int laneIdx,
            in VehicleRouteHeader route,
            out int plannedTr,
            out int nextLaneIdx)
        {
            plannedTr = -1;
            nextLaneIdx = -1;

            if (laneIdx < 0 || laneIdx >= _graph.Lanes.Length)
                return;

            LaneData lane = _graph.Lanes[laneIdx];
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            if (route.RouteLength > 0 && route.CurrentStep + 1 < route.RouteLength)
            {
                nextLaneIdx = _state.RouteLaneBuffer[routeBase + route.CurrentStep + 1];
                plannedTr = TrafficGraphQueries.FindTransitionIndex(_graph.Lanes, _graph.Transitions, laneIdx, nextLaneIdx);
            }

            if (plannedTr < 0)
            {
                int behTr = _state.Behavior[vehicleId].PlannedTransitionIndex;
                if (behTr >= lane.TransitionStart && behTr < lane.TransitionStart + lane.TransitionCount)
                {
                    plannedTr = behTr;
                    nextLaneIdx = _graph.Transitions[plannedTr].ToLaneIndex;
                    return;
                }
            }

            if (plannedTr < 0 && lane.TransitionCount > 0 && laneIdx != route.DestinationLaneIndex)
            {
                int pickOffset = (vehicleId + route.CurrentStep) % lane.TransitionCount;
                plannedTr = lane.TransitionStart + pickOffset;
                nextLaneIdx = _graph.Transitions[plannedTr].ToLaneIndex;
            }
        }

        private float ComputeDesiredSpeed(
            VehicleType vType,
            in VehicleSpec spec,
            in VehicleKinematics kin,
            in VehicleBehaviorState beh)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                LaneTransition tr = _graph.Transitions[kin.TransitionIndex];
                LaneData toLane = _graph.Lanes[tr.ToLaneIndex];
                float turnCap = tr.TurnType == (byte)TurnKind.Straight
                    ? toLane.SpeedLimitMps
                    : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                float curveCap = math.min(turnCap, math.min(spec.MaxSpeedMps, _globalMaxSpeedMps));
                return math.max(2.5f, curveCap * spec.SpeedLimitFactor * beh.SpeedPreference);
            }

            int laneIdx = kin.LaneIndex;
            float laneLimit = (laneIdx >= 0 && laneIdx < _graph.Lanes.Length)
                ? _graph.Lanes[laneIdx].SpeedLimitMps
                : _globalMaxSpeedMps;

            float speedCap = math.min(laneLimit, math.min(spec.MaxSpeedMps, _globalMaxSpeedMps));
            float desiredSpeed = math.max(2.0f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference);
            if (beh.RecklessFlag != 0) desiredSpeed *= 1.18f;
            return desiredSpeed;
        }

        private Vector3 ComputeLookaheadWaypoint(
            in VehicleKinematics kin,
            int laneIdx,
            int plannedTr,
            int nextLaneIdx,
            float lookaheadMeters)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < _graph.Transitions.Length)
            {
                LaneTransition tr = _graph.Transitions[kin.TransitionIndex];
                float targetDist = kin.DistanceAlongCurve + lookaheadMeters;
                if (targetDist <= tr.CurveLength || tr.ToLaneIndex < 0 || tr.ToLaneIndex >= _graph.Lanes.Length)
                {
                    LaneData fallbackLane = _graph.Lanes[tr.ToLaneIndex];
                    TrafficGraphQueries.EvaluatePolyline(
                        _graph.TransitionCurvePoints, _graph.TransitionCurveCumDist,
                        tr.CurvePointStart, tr.CurvePointCount,
                        math.min(targetDist, tr.CurveLength),
                        fallbackLane.EntryPosition, fallbackLane.EntryForward,
                        out float3 pos, out _);
                    return (Vector3)pos;
                }

                float spill = targetDist - tr.CurveLength;
                LaneData nextLane = _graph.Lanes[tr.ToLaneIndex];
                TrafficGraphQueries.EvaluatePolyline(
                    _graph.LaneCenterlinePoints, _graph.LaneCenterlineCumDist,
                    nextLane.CenterlineStart, nextLane.CenterlineCount,
                    math.min(spill, nextLane.Length),
                    nextLane.EntryPosition, nextLane.EntryForward,
                    out float3 nextPos, out _);
                return (Vector3)nextPos;
            }

            if (laneIdx < 0 || laneIdx >= _graph.Lanes.Length)
                return (Vector3)kin.Position;

            LaneData lane = _graph.Lanes[laneIdx];
            float target = kin.DistanceAlongLane + lookaheadMeters;
            if (target <= lane.Length || plannedTr < 0 || plannedTr >= _graph.Transitions.Length)
            {
                TrafficGraphQueries.EvaluatePolyline(
                    _graph.LaneCenterlinePoints, _graph.LaneCenterlineCumDist,
                    lane.CenterlineStart, lane.CenterlineCount,
                    math.min(target, lane.Length),
                    lane.EntryPosition, lane.EntryForward,
                    out float3 pos, out _);
                return (Vector3)pos;
            }

            float overshoot = target - lane.Length;
            LaneTransition pTr = _graph.Transitions[plannedTr];
            if (overshoot <= pTr.CurveLength || nextLaneIdx < 0 || nextLaneIdx >= _graph.Lanes.Length)
            {
                TrafficGraphQueries.EvaluatePolyline(
                    _graph.TransitionCurvePoints, _graph.TransitionCurveCumDist,
                    pTr.CurvePointStart, pTr.CurvePointCount,
                    math.min(overshoot, pTr.CurveLength),
                    lane.ExitPosition, lane.ExitForward,
                    out float3 cPos, out _);
                return (Vector3)cPos;
            }

            float spillNext = overshoot - pTr.CurveLength;
            LaneData dstLane = _graph.Lanes[nextLaneIdx];
            TrafficGraphQueries.EvaluatePolyline(
                _graph.LaneCenterlinePoints, _graph.LaneCenterlineCumDist,
                dstLane.CenterlineStart, dstLane.CenterlineCount,
                math.min(spillNext, dstLane.Length),
                dstLane.EntryPosition, dstLane.EntryForward,
                out float3 nPos, out _);
            return (Vector3)nPos;
        }

        private bool HasHigherPriorityConflict(
            int myVehicleId,
            int junctionIdx,
            in LaneTransition myTr,
            float distToStopLine,
            float mySpeed)
        {
            if (junctionIdx < 0 || junctionIdx >= _state.JunctionVehicleCount.Length)
                return false;

            int count = _state.JunctionVehicleCount[junctionIdx];
            if (count > 0)
            {
                float myEta = mySpeed > 0.5f ? (distToStopLine / mySpeed) : (distToStopLine <= 5.0f ? 1.5f : 8.0f);
                int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;

                for (int i = 0; i < count; i++)
                {
                    JunctionVehicleEntry other = _state.JunctionVehicles[baseSlot + i];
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

            int nearbyJunc = _graph.Junctions[junctionIdx].NearbyJunctionIndex;
            if (nearbyJunc >= 0 && nearbyJunc < _state.JunctionVehicleCount.Length)
            {
                int nCount = _state.JunctionVehicleCount[nearbyJunc];
                int nBase = nearbyJunc * TrafficSimulationState.MaxJunctionTrackedVehicles;
                for (int i = 0; i < nCount; i++)
                {
                    JunctionVehicleEntry other = _state.JunctionVehicles[nBase + i];
                    if (other.VehicleId == myVehicleId) continue;
                    if (other.IsInsideJunction != 0 && other.PriorityRank >= myTr.PriorityRank)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static float ComputeRadius(in VehicleSpec spec)
        {
            return 0.5f * math.sqrt(spec.Length * spec.Length + spec.Width * spec.Width);
        }
    }
}
