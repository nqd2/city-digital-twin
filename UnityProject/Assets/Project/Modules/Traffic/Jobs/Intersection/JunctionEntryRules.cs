using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Unmanaged result of evaluating TM:PE-inspired junction entry rules on approach.
    /// </summary>
    internal struct JunctionRuleResult
    {
        public byte TransitState;
        public float MaxAccel;
        public bool MustStop;
    }

    /// <summary>
    /// Burst-compatible, zero-GC junction entry rule evaluator:
    /// traffic signals (Red/AllRed/Yellow), blocked-junction exit clearance,
    /// priority/conflict TTC checks (including nearby linked multi-node junctions),
    /// and anti-deadlock timeouts.
    /// </summary>
    internal static class JunctionEntryRules
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static JunctionRuleResult EvaluateApproachingJunction(
            int vehicleId,
            in LaneData lane,
            in LaneTransition tr,
            int nextLaneIdx,
            in VehicleSpec spec,
            in VehicleControlOverride ov,
            bool hasLongOverride,
            in VehicleKinematics kin,
            in VehicleBehaviorState beh,
            float desiredSpeed,
            float distToStopLine,
            float currentAccel,
            byte enableBlockedJunctionCheck,
            byte enablePriorityRules,
            float deadlockTimeoutSec,
            in NativeArray<LaneData> lanes,
            in NativeArray<float3> transitionCurvePoints,
            in NativeArray<JunctionData> junctions,
            in NativeArray<JunctionLightState> junctionLights,
            in NativeArray<LaneTrafficStats> laneStats,
            in NativeArray<int> junctionVehicleCount,
            in NativeArray<JunctionVehicleEntry> junctionVehicles)
        {
            float accel = currentAccel;
            byte newTransitState = (byte)VehicleTransitState.ApproachingJunction;

            // Cornering target speed approaching non-straight transitions (unless explicit Acceleration/Stop override)
            bool applyCornerLimit = !hasLongOverride ||
                                    ov.LongitudinalMode == (byte)LongitudinalControlMode.UseDefault ||
                                    ov.LongitudinalMode == (byte)LongitudinalControlMode.TargetSpeed;
            if (applyCornerLimit && tr.TurnType != (byte)TurnKind.Straight)
            {
                float turnMaxSpeed = VehicleLongitudinalModel.ComputeCornerSpeedLimit(
                    in tr, in transitionCurvePoints, spec.Length, lane.SpeedLimitMps);
                if (kin.Speed > turnMaxSpeed && distToStopLine < 16.0f)
                {
                    float cornerDecel = (turnMaxSpeed * turnMaxSpeed - kin.Speed * kin.Speed) / (2.0f * math.max(1.5f, distToStopLine));
                    accel = math.min(accel, math.max(-spec.MaxBraking, cornerDecel));
                }
            }

            JunctionControlIntent jIntent = hasLongOverride
                ? (JunctionControlIntent)ov.JunctionIntent
                : JunctionControlIntent.RespectRules;

            bool mustStop = false;
            byte stopReason = (byte)VehicleTransitState.ApproachingJunction;

            if (jIntent != JunctionControlIntent.ForceProceed)
            {
                int jIdx = tr.JunctionIndex;
                if (jIdx >= 0 && jIdx < junctions.Length)
                {
                    JunctionData jd = junctions[jIdx];

                    // 3a. Traffic Signal Check
                    if (jd.ControlType == (byte)TrafficControlKind.TrafficSignal &&
                        jd.SignalIndex >= 0 && jd.SignalIndex < junctionLights.Length)
                    {
                        JunctionLightState light = junctionLights[jd.SignalIndex];
                        SignalColor sig = TrafficGraphQueries.GetSignalColorForApproach(light, tr.ApproachGroup);

                        if (sig == SignalColor.Red || sig == SignalColor.AllRed)
                        {
                            // Reckless drivers still respect red unless already practically past stop line
                            if (distToStopLine > 0.2f || kin.Speed < 3.0f)
                            {
                                mustStop = true;
                                stopReason = (byte)VehicleTransitState.WaitingSignal;
                            }
                        }
                        else if (sig == SignalColor.Yellow)
                        {
                            // Stop on yellow if vehicle can brake comfortably before the stop line
                            float comfortableStop = (kin.Speed * kin.Speed) / (2.0f * spec.ComfortDeceleration * 1.25f);
                            if (distToStopLine > comfortableStop + 1.0f && beh.RecklessFlag == 0)
                            {
                                mustStop = true;
                                stopReason = (byte)VehicleTransitState.WaitingSignal;
                            }
                        }
                    }

                    // 3b. Blocked Junction Check (do not enter intersection if target lane entry is full)
                    bool isNonStraightTurn = tr.TurnType != (byte)TurnKind.Straight;
                    float blockBypassLimit = isNonStraightTurn ? (deadlockTimeoutSec * 2.5f) : deadlockTimeoutSec;
                    if (!mustStop && enableBlockedJunctionCheck != 0 &&
                        distToStopLine <= 16.0f &&
                        nextLaneIdx >= 0 && nextLaneIdx < laneStats.Length &&
                        beh.BlockTimer < blockBypassLimit)
                    {
                        float neededClearance = spec.Length + (isNonStraightTurn ? 1.8f : 1.4f);
                        if (laneStats[nextLaneIdx].TailClearance < neededClearance &&
                            lanes[nextLaneIdx].Length >= neededClearance + 2.0f)
                        {
                            mustStop = true;
                            stopReason = (byte)VehicleTransitState.BlockedJunction;
                        }
                    }

                    // 3c. Priority & Conflict Detection (Uncontrolled / Yield / Stop / Roundabout / Unprotected Left)
                    if (!mustStop && enablePriorityRules != 0 &&
                        distToStopLine <= 16.0f &&
                        tr.ConflictMask != 0UL &&
                        beh.BlockTimer < deadlockTimeoutSec)
                    {
                        bool checkPriority = (jd.ControlType != (byte)TrafficControlKind.TrafficSignal) ||
                                             (tr.TurnType == (byte)TurnKind.Left) ||
                                             (tr.TurnType == (byte)TurnKind.UTurn);

                        if (checkPriority && HasHigherPriorityConflict(
                                vehicleId, jIdx, in tr, distToStopLine, kin.Speed,
                                in junctions, in junctionVehicleCount, in junctionVehicles))
                        {
                            mustStop = true;
                            stopReason = (byte)VehicleTransitState.WaitingPriority;
                        }
                    }
                }

                if (!mustStop && jIntent == JunctionControlIntent.ForceYield)
                {
                    mustStop = true;
                    stopReason = (byte)VehicleTransitState.WaitingPriority;
                }
            }

            if (mustStop)
            {
                newTransitState = stopReason;
                // Aim bumper cleanly 0.5m before the stop line using tight stop-line IDM spec
                VehicleSpec stopSpec = spec;
                stopSpec.MinGap = 0.5f;
                stopSpec.TimeHeadway = 0.8f;
                float stopGap = math.max(0.05f, distToStopLine);
                float stopAccel = VehicleLongitudinalModel.ComputeIdmAcceleration(
                    kin.Speed, desiredSpeed, stopGap, 0f, in stopSpec);
                accel = math.min(accel, stopAccel);

                if (distToStopLine <= 1.5f && kin.Speed < 3.0f)
                {
                    accel = math.min(accel, -spec.MaxBraking);
                }
            }

            return new JunctionRuleResult
            {
                TransitState = newTransitState,
                MaxAccel = accel,
                MustStop = mustStop
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasHigherPriorityConflict(
            int myVehicleId,
            int junctionIdx,
            in LaneTransition myTr,
            float distToStopLine,
            float mySpeed,
            in NativeArray<JunctionData> junctions,
            in NativeArray<int> junctionVehicleCount,
            in NativeArray<JunctionVehicleEntry> junctionVehicles)
        {
            int count = junctionVehicleCount[junctionIdx];
            if (count <= 0) return false;

            float myEta = mySpeed > 0.5f ? (distToStopLine / mySpeed) : (distToStopLine <= 5.0f ? 1.5f : 8.0f);
            int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;

            for (int i = 0; i < count; i++)
            {
                JunctionVehicleEntry other = junctionVehicles[baseSlot + i];
                if (other.VehicleId == myVehicleId) continue;
                if (other.LocalTransitionIndex < 0 || other.LocalTransitionIndex >= 64) continue;

                // Only care about geometrically conflicting transitions
                if ((myTr.ConflictMask & (1UL << other.LocalTransitionIndex)) == 0UL)
                    continue;

                // Always yield to a vehicle already physically inside the junction on a conflicting curve
                if (other.IsInsideJunction != 0)
                    return true;

                // Yield to approaching vehicle with higher priority rank arriving soon
                if (other.PriorityRank > myTr.PriorityRank && other.EtaSeconds < 3.0f)
                    return true;

                // Equal priority: yield to vehicle arriving meaningfully sooner (deterministic tie-break on ID)
                if (other.PriorityRank == myTr.PriorityRank && other.EtaSeconds < 2.6f)
                {
                    if (other.EtaSeconds + 0.35f < myEta ||
                        (math.abs(other.EtaSeconds - myEta) <= 0.35f && other.VehicleId < myVehicleId))
                    {
                        return true;
                    }
                }
            }

            // Also check nearby linked multi-node junction (< 16m) for any vehicle actively traversing inside it
            int nearbyJunc = junctions[junctionIdx].NearbyJunctionIndex;
            if (nearbyJunc >= 0 && nearbyJunc < junctionVehicleCount.Length)
            {
                int nCount = junctionVehicleCount[nearbyJunc];
                int nBase = nearbyJunc * TrafficSimulationState.MaxJunctionTrackedVehicles;
                for (int i = 0; i < nCount; i++)
                {
                    JunctionVehicleEntry other = junctionVehicles[nBase + i];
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
