using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>Builds bounded pacing requests and only paces vehicles on dedicated lanes.</summary>
    internal sealed class FlowPacingPolicy
    {
        private readonly MesoFlowTracker _flowTracker;
        private readonly InterRegionRequestProcessor _requestProcessor;
        private readonly RegionOwnershipTracker _ownershipTracker;

        private readonly Dictionary<int, float> _lanePacingSpeedFactor = new Dictionary<int, float>(32);
        private readonly float[] _movementBlockedDurationSec;
        private readonly float[] _movementSpillbackDurationSec;

        public FlowPacingPolicy(
            TrafficGraphData graph,
            MesoFlowTracker flowTracker,
            InterRegionRequestProcessor requestProcessor,
            RegionOwnershipTracker ownershipTracker)
        {
            _flowTracker = flowTracker ?? throw new ArgumentNullException(nameof(flowTracker));
            _requestProcessor = requestProcessor ?? throw new ArgumentNullException(nameof(requestProcessor));
            _ownershipTracker = ownershipTracker ?? throw new ArgumentNullException(nameof(ownershipTracker));

            int trCount = graph.Transitions.IsCreated ? graph.Transitions.Length : 0;
            _movementBlockedDurationSec = new float[trCount];
            _movementSpillbackDurationSec = new float[trCount];
        }

        public void Reset()
        {
            _lanePacingSpeedFactor.Clear();
            Array.Clear(_movementBlockedDurationSec, 0, _movementBlockedDurationSec.Length);
            Array.Clear(_movementSpillbackDurationSec, 0, _movementSpillbackDurationSec.Length);
        }

        public void ClearStepPacingFactors()
        {
            _lanePacingSpeedFactor.Clear();
        }

        public void BuildRegionRequests(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int regionId,
            IReadOnlyList<MovementFlowStats> movements,
            in MesoRegionPolicyOutput policyOut,
            double simTime,
            float dt,
            in MesoCoordinatorOptions options)
        {
            // Movement-based saturation & trend check -> send bounded B -> A pacing requests
            for (int i = 0; i < movements.Count; i++)
            {
                MovementFlowStats m = movements[i];
                int trIdx = m.TransitionIndex;

                bool exitCurrentlyBlocked =
                    m.DownstreamTailClearanceMeters < options.DownstreamSaturationClearanceMeters &&
                    (m.DownstreamMeanRelativeSpeed < options.DownstreamSlowSpeedRatio ||
                     m.DownstreamTailClearanceMeters < 6.0f);
                if (m.IsQueueDraining && m.DownstreamTailClearanceMeters >= 6.0f)
                {
                    exitCurrentlyBlocked = false;
                }

                bool isRed = m.SignalState == SignalColor.Red || m.SignalState == SignalColor.AllRed;
                float incomingTailClearance = _flowTracker.GetDownstreamTailClearance(state, m.Key.FromLaneIndex);
                bool spillbackCurrentlyGrowing = isRed &&
                                                 m.QueueLengthMeters >= options.GrowingQueueTriggerMeters &&
                                                 m.IsQueueGrowing &&
                                                 incomingTailClearance < options.UpstreamSpillbackClearanceMeters;

                float blockedDur;
                float spillbackDur;
                if (trIdx >= 0 && trIdx < _movementBlockedDurationSec.Length)
                {
                    blockedDur = exitCurrentlyBlocked ? (_movementBlockedDurationSec[trIdx] + dt) : 0f;
                    spillbackDur = spillbackCurrentlyGrowing ? (_movementSpillbackDurationSec[trIdx] + dt) : 0f;
                    _movementBlockedDurationSec[trIdx] = blockedDur;
                    _movementSpillbackDurationSec[trIdx] = spillbackDur;
                }
                else
                {
                    blockedDur = exitCurrentlyBlocked ? options.SustainedBlockageSec : 0f;
                    spillbackDur = spillbackCurrentlyGrowing ? options.SustainedBlockageSec : 0f;
                }

                float sustainedThreshold = math.max(0.05f, options.SustainedBlockageSec);
                bool downstreamPhysicallyBlocked = blockedDur >= sustainedThreshold;
                bool redSpillbackHazard = spillbackDur >= sustainedThreshold;

                if (!downstreamPhysicallyBlocked && !redSpillbackHazard)
                    continue;

                float severity = 0.25f;
                if (downstreamPhysicallyBlocked)
                {
                    severity = math.max(severity,
                        1.0f - math.clamp(m.DownstreamTailClearanceMeters / math.max(1f, options.DownstreamSaturationClearanceMeters), 0f, 1f));
                }
                if (redSpillbackHazard)
                {
                    float spillSeverity = 1.0f - math.clamp(incomingTailClearance / math.max(1f, options.UpstreamSpillbackClearanceMeters), 0f, 1f);
                    severity = math.max(severity, math.clamp(spillSeverity, 0.25f, 0.85f));
                }

                float minFactor = downstreamPhysicallyBlocked
                    ? options.MinPacingSpeedFactor
                    : math.max(options.MinPacingSpeedFactor, 0.78f);
                float speedFactor = math.lerp(options.MaxPacingSpeedFactor, minFactor, severity);
                if (policyOut.HasOverride)
                {
                    if (!policyOut.AllowFlowPacing) continue;
                    speedFactor = math.clamp(speedFactor * policyOut.PacingSpeedFactor, minFactor, 1.0f);
                }

                RegisterLanePacingFactor(m.Key.FromLaneIndex, speedFactor);
                _requestProcessor.EmitUpstreamPacingRequests(
                    graph, regionId, m.Key.FromLaneIndex, m.Key.ToLaneIndex,
                    incomingTailClearance, severity, speedFactor, simTime, in options);
            }
        }

        public void ApplyBoundedDedicatedLanePacing(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficProfile profile,
            float globalMaxSpeedMps,
            double simTime,
            in MesoCoordinatorOptions options,
            MesoStepTelemetryCollector telemetry,
            IMesoGoalDispatchSink sink)
        {
            int reqCount = _requestProcessor.Count;
            for (int i = 0; i < reqCount; i++)
            {
                InterRegionRequest req = _requestProcessor[i];
                if (!req.IsActiveAt(simTime) || req.Kind != MesoRequestKind.PaceApproachDemand)
                    continue;

                if (req.TargetIncomingLaneIndex >= 0)
                {
                    RegisterLanePacingFactor(req.TargetIncomingLaneIndex, req.RecommendedSpeedFactor);
                }
            }

            if (_lanePacingSpeedFactor.Count == 0) return;

            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;
                // Preserve higher-priority lane-change / yield goals already assigned this step
                if (sink.HasActiveGoal(v)) continue;

                VehicleKinematics kin = state.Kinematics[v];
                if (kin.TransitionIndex >= 0 || kin.LaneIndex < 0 || kin.LaneIndex >= graph.Lanes.Length)
                    continue;

                if (!_lanePacingSpeedFactor.TryGetValue(kin.LaneIndex, out float speedFactor))
                    continue;

                // STRICT RULE: Never pace vehicles on a shared lane where through traffic would be blocked!
                if (!_flowTracker.IsLaneDedicated(kin.LaneIndex))
                {
                    telemetry.RecordPacingSuppressedSharedLane();
                    continue;
                }

                // Do not pace vehicles practically at the stop line on green
                LaneData lane = graph.Lanes[kin.LaneIndex];
                float distToEnd = lane.Length - kin.DistanceAlongLane;
                if (distToEnd < 10.0f) continue;

                // Driver-relative desired speed (preserves SpeedPreference/RecklessFlag and avoids harsh uniform caps)
                VehicleSpec spec = VehicleSpec.Get(state.Types[v], profile);
                VehicleBehaviorState beh = state.Behavior[v];
                float speedCap = math.min(lane.SpeedLimitMps, math.min(spec.MaxSpeedMps, globalMaxSpeedMps));
                float driverDesired = math.max(2.0f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference * (beh.RecklessFlag != 0 ? 1.18f : 1.0f));
                float targetSpeed = math.max(options.MinPacingSpeedMps, math.min(speedCap, driverDesired * math.clamp(speedFactor, options.MinPacingSpeedFactor, 1.0f)));
                // Do not spam pacing goals on vehicles already stopped/crawling inside a physical queue
                if (kin.Speed < 1.5f && beh.WaitTimer > 0.5f) continue;

                uint tripId = beh.TripId;
                int ownerRegion = _ownershipTracker.GetVehicleOwnerRegion(v);

                sink.AssignGoal(new MesoGoal(
                    v, tripId, 0UL, ownerRegion, -1,
                    MesoGoalKind.PaceApproach, targetSpeed, kin.LaneIndex,
                    simTime, simTime + options.GoalHorizonSec,
                    state.Behavior[v].WaitTimer, 1.0f));
                telemetry.RecordPacingGoalsIssued();
            }
        }

        private void RegisterLanePacingFactor(int laneIndex, float speedFactor)
        {
            if (laneIndex < 0) return;
            if (_lanePacingSpeedFactor.TryGetValue(laneIndex, out float prev))
            {
                _lanePacingSpeedFactor[laneIndex] = math.min(prev, speedFactor);
            }
            else
            {
                _lanePacingSpeedFactor[laneIndex] = speedFactor;
            }
        }
    }
}
