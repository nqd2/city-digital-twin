using System;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Verifies physical safe merge gaps on target lanes via sorted occupancy and selects
    /// willing cooperative helper vehicles while suppressing repeat requests to drivers
    /// who previously refused a coordination.
    /// </summary>
    internal sealed class GapCooperationPolicy
    {
        private readonly CommitmentStore _commitmentStore;
        private readonly RegionOwnershipTracker _ownershipTracker;

        public GapCooperationPolicy(CommitmentStore commitmentStore, RegionOwnershipTracker ownershipTracker)
        {
            _commitmentStore = commitmentStore ?? throw new ArgumentNullException(nameof(commitmentStore));
            _ownershipTracker = ownershipTracker ?? throw new ArgumentNullException(nameof(ownershipTracker));
        }

        public bool HasPhysicalSafeMergeGap(
            TrafficSimulationState state,
            int targetLaneIdx,
            float myDist,
            float mySpeed,
            in VehicleSpec spec,
            byte mySubMask,
            in MesoCoordinatorOptions options,
            out int blockingVehicleId)
        {
            blockingVehicleId = -1;
            int start = state.LaneVehicleStart[targetLaneIdx];
            int count = state.LaneVehicleCount[targetLaneIdx];
            float halfLen = spec.Length * 0.5f;

            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry other = state.SortedLaneVehicles[start + i];
                if ((other.SubLaneMask & mySubMask) == 0) continue;

                float otherHalf = other.Length * 0.5f;
                if (other.DistanceAlongLane >= myDist)
                {
                    float frontGap = (other.DistanceAlongLane - otherHalf) - (myDist + halfLen);
                    float requiredFront = spec.MinGap + math.max(0f, (mySpeed - other.Speed) * 0.9f) + options.SafeGapMarginMeters;
                    if (frontGap < requiredFront)
                    {
                        blockingVehicleId = other.VehicleId;
                        return false;
                    }
                }
                else
                {
                    float rearGap = (myDist - halfLen) - (other.DistanceAlongLane + otherHalf);
                    float requiredRear = spec.MinGap + math.max(0f, (other.Speed - mySpeed) * 1.1f) + options.SafeGapMarginMeters;
                    if (rearGap < requiredRear)
                    {
                        blockingVehicleId = other.VehicleId;
                        return false;
                    }
                }
            }

            return true;
        }

        public void TrySelectCooperativeHelper(
            TrafficSimulationState state,
            int commitIdx,
            int requesterVehicleId,
            int targetLaneIdx,
            float projDist,
            float requesterSpeed,
            double simTime,
            in MesoCoordinatorOptions options,
            ref MesoTelemetrySnapshot telemetry,
            IMesoGoalDispatchSink sink)
        {
            MesoCommitment c = _commitmentStore[commitIdx];
            float rearSearch = math.lerp(
                options.BaseHelperSearchRearMeters,
                options.MaxHelperSearchRearMeters,
                math.clamp(c.PriorityScore / 5.0f, 0f, 1f));

            int start = state.LaneVehicleStart[targetLaneIdx];
            int count = state.LaneVehicleCount[targetLaneIdx];

            int bestHelper = -1;
            float bestDistDiff = float.PositiveInfinity;

            for (int i = count - 1; i >= 0; i--)
            {
                LaneVehicleEntry entry = state.SortedLaneVehicles[start + i];
                int candV = entry.VehicleId;
                if (candV == requesterVehicleId || candV < 0 || candV >= state.Capacity) continue;
                if (state.Active[candV] == 0) continue;

                float diff = projDist - entry.DistanceAlongLane;
                if (diff < -options.HelperSearchFrontMeters || diff > rearSearch) continue;

                uint candTripId = state.Behavior[candV].TripId;
                var refusalKey = new MesoRefusalKey(candV, candTripId, c.CoordinationId, 0UL, MesoGoalKind.YieldForMergeGap);
                if (_commitmentStore.ContainsRefusal(in refusalKey))
                {
                    // Never re-ask a driver who already refused this coordination!
                    telemetry.RefusalSuppressedCount++;
                    continue;
                }

                // Evaluate deterministic per-trip cooperation willingness (NOT re-rolled per frame!)
                VehicleBehaviorState candBeh = state.Behavior[candV];
                bool accepts = MesoDriverTraits.AcceptsYieldRequest(candBeh.CooperationWillingness, candBeh.RecklessFlag != 0);
                if (!accepts)
                {
                    _commitmentStore.AddRefusal(in refusalKey);
                    telemetry.RejectedUnwillingCount++;
                    c.LastHelperResponse = MesoGoalResponse.RejectedUnwilling;
                    _commitmentStore[commitIdx] = c;
                    sink.RecordFeedback(new MesoGoalFeedback(
                        candV, candTripId, c.CoordinationId, _ownershipTracker.GetVehicleOwnerRegion(candV),
                        MesoGoalKind.YieldForMergeGap, MesoGoalResponse.RejectedUnwilling,
                        simTime, entry.Speed, false));
                    continue;
                }

                float absDiff = math.abs(diff);
                if (absDiff < bestDistDiff)
                {
                    bestDistDiff = absDiff;
                    bestHelper = candV;
                }
            }

            if (bestHelper >= 0)
            {
                uint helperTripId = state.Behavior[bestHelper].TripId;
                int helperOwner = _ownershipTracker.GetVehicleOwnerRegion(bestHelper);
                c.HelperVehicleId = bestHelper;
                c.HelperTripId = helperTripId;
                c.HelperOwnerRegionId = helperOwner;
                c.LastHelperResponse = MesoGoalResponse.Accepted;
                _commitmentStore[commitIdx] = c;

                float yieldSpeed = math.max(1.5f, requesterSpeed - options.YieldSpeedOffsetMps);
                sink.AssignGoal(new MesoGoal(
                    bestHelper, helperTripId, c.CoordinationId, helperOwner, requesterVehicleId,
                    MesoGoalKind.YieldForMergeGap, yieldSpeed, targetLaneIdx,
                    simTime, simTime + options.GoalHorizonSec,
                    c.AccumulatedWaitSec, c.PriorityScore));
                telemetry.AcceptedCount++;
                sink.RecordFeedback(new MesoGoalFeedback(
                    bestHelper, helperTripId, c.CoordinationId, helperOwner,
                    MesoGoalKind.YieldForMergeGap, MesoGoalResponse.Accepted,
                    simTime, state.Kinematics[bestHelper].Speed, false));
            }
        }
    }
}
