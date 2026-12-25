using System;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Advances persistent lane-preparation commitments (wait-time accumulation, expiry,
    /// completion, priority escalation) and issues safety-verified lane-change goals or
    /// delegates gap creation to GapCooperationPolicy.
    /// </summary>
    internal sealed class LanePreparationPolicy
    {
        private readonly CommitmentStore _commitmentStore;
        private readonly RegionOwnershipTracker _ownershipTracker;
        private readonly FlowPacingPolicy _flowPacingPolicy;
        private readonly GapCooperationPolicy _gapCooperationPolicy;

        public LanePreparationPolicy(
            CommitmentStore commitmentStore,
            RegionOwnershipTracker ownershipTracker,
            FlowPacingPolicy flowPacingPolicy,
            GapCooperationPolicy gapCooperationPolicy)
        {
            _commitmentStore = commitmentStore ?? throw new ArgumentNullException(nameof(commitmentStore));
            _ownershipTracker = ownershipTracker ?? throw new ArgumentNullException(nameof(ownershipTracker));
            _flowPacingPolicy = flowPacingPolicy ?? throw new ArgumentNullException(nameof(flowPacingPolicy));
            _gapCooperationPolicy = gapCooperationPolicy ?? throw new ArgumentNullException(nameof(gapCooperationPolicy));
        }

        public void UpdateLanePreparationsAndCommitments(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficProfile profile,
            double simTime,
            float dt,
            in MesoCoordinatorOptions options,
            ref MesoTelemetrySnapshot telemetry,
            IMesoGoalDispatchSink sink)
        {
            // First advance existing active commitments
            int commitCount = _commitmentStore.Count;
            for (int i = 0; i < commitCount; i++)
            {
                MesoCommitment c = _commitmentStore[i];
                if (!c.IsActive) continue;

                int reqV = c.RequesterVehicleId;
                if (reqV < 0 || reqV >= state.Capacity ||
                    state.Active[reqV] == 0 ||
                    state.Behavior[reqV].TripId != c.RequesterTripId)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    _commitmentStore[i] = c;
                    telemetry.ExpiredCommitmentCount++;
                    continue;
                }

                // Accumulate wait time and never reset across region handoff!
                c.AccumulatedWaitSec += dt;
                VehicleKinematics reqKin = state.Kinematics[reqV];
                if (reqKin.TransitionIndex < 0 && reqKin.LaneIndex == c.TargetLaneIndex)
                {
                    c.Status = MesoCommitmentStatus.Completed;
                    c.LastRequesterResponse = MesoGoalResponse.Completed;
                    if (c.HasHelper) c.LastHelperResponse = MesoGoalResponse.Completed;
                    _commitmentStore[i] = c;
                    telemetry.CompletedCommitmentCount++;
                    sink.RecordFeedback(new MesoGoalFeedback(
                        reqV, c.RequesterTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Completed, simTime, reqKin.Speed, true));
                    continue;
                }

                if (simTime > c.ExpirySimTimeSec)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    if (c.HasHelper) c.LastHelperResponse = MesoGoalResponse.Expired;
                    _commitmentStore[i] = c;
                    telemetry.ExpiredCommitmentCount++;
                    sink.RecordFeedback(new MesoGoalFeedback(
                        reqV, c.RequesterTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Expired, simTime, reqKin.Speed, false));
                    continue;
                }

                // Check if requester no longer needs a lane change (already compatible with route)
                if (!TryFindNeededLaneChange(graph, state, reqV, out _, out int targetLaneIdx))
                {
                    c.Status = MesoCommitmentStatus.Completed;
                    c.LastRequesterResponse = MesoGoalResponse.Completed;
                    _commitmentStore[i] = c;
                    telemetry.CompletedCommitmentCount++;
                    continue;
                }

                c.TargetLaneIndex = targetLaneIdx;
                float distToEnd = graph.Lanes[reqKin.LaneIndex].Length - reqKin.DistanceAlongLane;
                float priorityBoost = _flowPacingPolicy.GetPriorityBoost(c.RequesterOwnerRegionId);
                c.PriorityScore = ComputePriorityScore(c.AccumulatedWaitSec, distToEnd, priorityBoost);
                _commitmentStore[i] = c;
            }

            // Scan active vehicles for needed lane preparations
            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;
                VehicleKinematics kin = state.Kinematics[v];
                if (kin.TransitionIndex >= 0 || kin.LaneIndex < 0 || kin.LaneIndex >= graph.Lanes.Length)
                    continue;

                if (!TryFindNeededLaneChange(graph, state, v, out MesoGoalKind changeKind, out int targetLaneIdx))
                    continue;

                LaneData curLane = graph.Lanes[kin.LaneIndex];
                float distToEnd = curLane.Length - kin.DistanceAlongLane;
                if (distToEnd < 8.0f) continue;

                uint tripId = state.Behavior[v].TripId;
                int ownerRegion = _ownershipTracker.GetVehicleOwnerRegion(v);
                float initialPriority = ComputePriorityScore(0f, distToEnd, _flowPacingPolicy.GetPriorityBoost(ownerRegion));
                int commitIdx = _commitmentStore.FindOrCreateActiveCommitment(
                    v, tripId, ownerRegion, targetLaneIdx, initialPriority, simTime, options.CommitmentExpirySec);
                MesoCommitment c = _commitmentStore[commitIdx];

                // Higher priority asks for earlier gap creation, NOT tighter unsafe gaps!
                float triggerDist = math.lerp(
                    options.BaseLaneChangeLookaheadMeters,
                    options.MaxLaneChangeLookaheadMeters,
                    math.clamp(c.PriorityScore / 5.0f, 0f, 1f));

                if (distToEnd > triggerDist) continue;

                // Always verify physical gap on targetLaneIdx via actual lane occupancy (never trust consent alone)
                VehicleType vType = state.Types[v];
                VehicleSpec spec = VehicleSpec.Get(vType, profile);
                LaneData tgtLane = graph.Lanes[targetLaneIdx];
                float norm = curLane.Length > 0.1f ? math.clamp(kin.DistanceAlongLane / curLane.Length, 0f, 0.98f) : 0f;
                float projDist = norm * tgtLane.Length;
                byte tgtSubMask = TrafficGraphQueries.ComputeSubLaneMask(tgtLane, vType, spec, kin.SubLaneIndex, profile);

                bool gapIsOpen = _gapCooperationPolicy.HasPhysicalSafeMergeGap(
                    state, targetLaneIdx, projDist, kin.Speed, spec, tgtSubMask, in options, out _);
                if (gapIsOpen)
                {
                    c.PhysicalGapObserved = true;
                    c.LastRequesterResponse = MesoGoalResponse.Accepted;
                    _commitmentStore[commitIdx] = c;

                    if (_commitmentStore.TryMarkGapConfirmed(c.CoordinationId))
                    {
                        telemetry.PhysicalGapConfirmCount++;
                    }

                    // Issue lane-change goal (executed with RespectSafetyGap = 1 by DynamicLaneSelectionJob!)
                    sink.AssignGoal(new MesoGoal(
                        v, tripId, c.CoordinationId, ownerRegion, c.HelperVehicleId,
                        changeKind, kin.Speed, targetLaneIdx,
                        simTime, simTime + options.GoalHorizonSec,
                        c.AccumulatedWaitSec, c.PriorityScore));
                    sink.RecordFeedback(new MesoGoalFeedback(
                        v, tripId, c.CoordinationId, ownerRegion,
                        changeKind, MesoGoalResponse.Accepted, simTime, kin.Speed, true));
                    continue;
                }

                // Gap NOT physically open -> record DeferredUnsafe (never force unsafe merge!)
                c.PhysicalGapObserved = false;
                c.LastRequesterResponse = MesoGoalResponse.DeferredUnsafe;
                _commitmentStore[commitIdx] = c;
                telemetry.DeferredUnsafeCount++;
                sink.RecordFeedback(new MesoGoalFeedback(
                    v, tripId, c.CoordinationId, ownerRegion,
                    changeKind, MesoGoalResponse.DeferredUnsafe, simTime, kin.Speed, false));

                if (!options.EnableGapCooperation) continue;

                // Validate or select a willing helper vehicle M on targetLaneIdx
                if (c.HasHelper)
                {
                    int hV = c.HelperVehicleId;
                    bool helperValid = hV >= 0 && hV < state.Capacity &&
                                       state.Active[hV] != 0 &&
                                       state.Behavior[hV].TripId == c.HelperTripId &&
                                       state.Kinematics[hV].TransitionIndex < 0 &&
                                       state.Kinematics[hV].LaneIndex == targetLaneIdx;

                    if (helperValid)
                    {
                        float yieldSpeed = math.max(1.5f, kin.Speed - options.YieldSpeedOffsetMps);
                        sink.AssignGoal(new MesoGoal(
                            hV, c.HelperTripId, c.CoordinationId, _ownershipTracker.GetVehicleOwnerRegion(hV), v,
                            MesoGoalKind.YieldForMergeGap, yieldSpeed, targetLaneIdx,
                            simTime, simTime + options.GoalHorizonSec,
                            c.AccumulatedWaitSec, c.PriorityScore));
                        continue;
                    }

                    // Helper left target lane; clear so another helper can be selected
                    c.HelperVehicleId = -1;
                    c.HelperTripId = 0u;
                    c.HelperOwnerRegionId = -1;
                    _commitmentStore[commitIdx] = c;
                }

                _gapCooperationPolicy.TrySelectCooperativeHelper(
                    state, commitIdx, v, targetLaneIdx, projDist, kin.Speed, simTime, in options, ref telemetry, sink);
            }
        }

        private static bool TryFindNeededLaneChange(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId,
            out MesoGoalKind kind,
            out int targetLaneIdx)
        {
            kind = MesoGoalKind.None;
            targetLaneIdx = -1;

            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleRouteHeader route = state.RouteHeaders[vehicleId];
            if (route.RouteLength <= 1 || route.CurrentStep + 1 >= route.RouteLength)
                return false;

            int curLaneIdx = kin.LaneIndex;
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            int nextRouteLane = state.RouteLaneBuffer[routeBase + route.CurrentStep + 1];
            if (nextRouteLane < 0 || nextRouteLane >= graph.Lanes.Length)
                return false;

            // Already directly connected from current lane to nextRouteLane?
            if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, curLaneIdx, nextRouteLane) >= 0)
                return false;

            // Check adjacent same-direction lanes on same segment
            LaneData curLane = graph.Lanes[curLaneIdx];
            byte myTypeMask = (byte)VehicleSpec.ToMask(state.Types[vehicleId]);
            int nextSeg = graph.Lanes[nextRouteLane].SegmentIndex;

            if (curLane.AdjacentLeftLaneIndex >= 0 && curLane.AdjacentLeftLaneIndex < graph.Lanes.Length)
            {
                LaneData leftLane = graph.Lanes[curLane.AdjacentLeftLaneIndex];
                if ((leftLane.AllowedVehicleMask & myTypeMask) != 0 &&
                    LaneConnectsToSegmentOrLane(graph, curLane.AdjacentLeftLaneIndex, nextRouteLane, nextSeg))
                {
                    kind = MesoGoalKind.PrepareLaneLeft;
                    targetLaneIdx = curLane.AdjacentLeftLaneIndex;
                    return true;
                }
            }

            if (curLane.AdjacentRightLaneIndex >= 0 && curLane.AdjacentRightLaneIndex < graph.Lanes.Length)
            {
                LaneData rightLane = graph.Lanes[curLane.AdjacentRightLaneIndex];
                if ((rightLane.AllowedVehicleMask & myTypeMask) != 0 &&
                    LaneConnectsToSegmentOrLane(graph, curLane.AdjacentRightLaneIndex, nextRouteLane, nextSeg))
                {
                    kind = MesoGoalKind.PrepareLaneRight;
                    targetLaneIdx = curLane.AdjacentRightLaneIndex;
                    return true;
                }
            }

            return false;
        }

        private static bool LaneConnectsToSegmentOrLane(
            TrafficGraphData graph,
            int laneIdx,
            int targetLaneIdx,
            int targetSegmentIdx)
        {
            if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneIdx, targetLaneIdx) >= 0)
                return true;

            LaneData lane = graph.Lanes[laneIdx];
            int end = lane.TransitionStart + lane.TransitionCount;
            for (int t = lane.TransitionStart; t < end; t++)
            {
                int toLane = graph.Transitions[t].ToLaneIndex;
                if (toLane >= 0 && toLane < graph.Lanes.Length &&
                    graph.Lanes[toLane].SegmentIndex == targetSegmentIdx)
                {
                    return true;
                }
            }
            return false;
        }

        internal static float ComputePriorityScore(float accumulatedWaitSec, float distToEndMeters, float policyBoost)
        {
            float waitUrgency = math.clamp(accumulatedWaitSec / 4.0f, 0f, 3.0f);
            float distUrgency = math.clamp((60.0f - distToEndMeters) / 25.0f, 0f, 2.0f);
            return 1.0f + waitUrgency + distUrgency + math.max(0f, policyBoost);
        }
    }
}
