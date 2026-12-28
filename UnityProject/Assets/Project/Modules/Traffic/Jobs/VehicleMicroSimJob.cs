using Project.Traffic.Meso;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 4 (Burst Parallel):
    /// Core microscopic vehicle simulation job orchestrating 4 Burst-safe static helpers:
    /// - VehicleLeaderScanner (sublane-aware leader lookup, target-lane peek, VietnamUrban filtering)
    /// - VehicleLongitudinalModel (IDM car-following, overrides, curvature-aware corner speed limit)
    /// - JunctionEntryRules (signal, blocked-junction, priority/conflict TTC, anti-deadlock)
    /// - VehicleKinematicsIntegrator (polyline pose, lateral yaw, heading smoothing, GPU-instancing TRS)
    /// </summary>
    [BurstCompile]
    public struct VehicleMicroSimJob : IJobParallelFor
    {
        public float DeltaTime;
        public float GlobalMaxSpeedMps;
        public float DeadlockTimeoutSec;
        public TrafficProfile Profile;
        public byte EnableBlockedJunctionCheck;
        public byte EnablePriorityRules;
        public byte StrictBoundaryToBoundaryFlow;
        public byte RecordStopLineEvents;

        [ReadOnly] public NativeArray<LaneData> Lanes;
        [ReadOnly] public NativeArray<float3> LaneCenterlinePoints;
        [ReadOnly] public NativeArray<float> LaneCenterlineCumDist;
        [ReadOnly] public NativeArray<LaneTransition> Transitions;
        [ReadOnly] public NativeArray<float3> TransitionCurvePoints;
        [ReadOnly] public NativeArray<float> TransitionCurveCumDist;
        [ReadOnly] public NativeArray<JunctionData> Junctions;

        [ReadOnly] public NativeArray<int> LaneVehicleStart;
        [ReadOnly] public NativeArray<int> LaneVehicleCount;
        [ReadOnly] public NativeArray<LaneVehicleEntry> SortedLaneVehicles;
        [ReadOnly] public NativeArray<LaneTrafficStats> LaneStats;
        [ReadOnly] public NativeArray<int> JunctionVehicleCount;
        [ReadOnly] public NativeArray<JunctionVehicleEntry> JunctionVehicles;
        [ReadOnly] public NativeArray<JunctionLightState> JunctionLights;

        [ReadOnly] public NativeArray<int> SpatialCellHead;
        [ReadOnly] public NativeArray<int> SpatialVehicleNext;
        [ReadOnly] public NativeArray<SpatialVehicleEntry> SpatialEntries;

        [ReadOnly] public NativeArray<byte> Active;
        [ReadOnly] public NativeArray<VehicleType> Types;
        [ReadOnly] public NativeArray<VehicleControlOverride> ControlOverrides;

        [NativeDisableParallelForRestriction]
        public NativeArray<int> RouteLaneBuffer;

        public NativeArray<VehicleKinematics> Kinematics;
        public NativeArray<VehicleBehaviorState> Behavior;
        public NativeArray<VehicleRouteHeader> RouteHeaders;

        public NativeArray<float4x4> InstanceMatrices;
        public NativeArray<float4> InstanceColors;
        public NativeArray<byte> InstanceVisible;
        public NativeQueue<StopLineCrossEvent>.ParallelWriter StopLineEvents;

        public void Execute(int v)
        {
            if (Active[v] == 0)
            {
                InstanceVisible[v] = 0;
                return;
            }

            VehicleType vType = Types[v];
            VehicleSpec spec = VehicleSpec.Get(vType, Profile);
            VehicleKinematics kin = Kinematics[v];
            VehicleBehaviorState beh = Behavior[v];
            VehicleRouteHeader route = RouteHeaders[v];
            VehicleControlOverride ov = ControlOverrides[v];

            if (beh.ReachedDestination != 0)
            {
                InstanceVisible[v] = 0;
                return;
            }

            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < Transitions.Length)
            {
                SimulateOnJunctionCurve(v, vType, spec, in ov, ref kin, ref beh, ref route);
            }
            else
            {
                SimulateOnLane(v, vType, spec, in ov, ref kin, ref beh, ref route);
            }

            Kinematics[v] = kin;
            Behavior[v] = beh;
            RouteHeaders[v] = route;

            if (beh.ReachedDestination != 0)
            {
                InstanceVisible[v] = 0;
                return;
            }

            VehicleKinematicsIntegrator.ComputeRenderInstance(
                in kin, in beh, in spec,
                out float4x4 instanceMatrix, out float4 instanceColor);
            InstanceMatrices[v] = instanceMatrix;
            InstanceColors[v] = instanceColor;
            InstanceVisible[v] = 1;
        }

        private void SimulateOnLane(
            int v,
            VehicleType vType,
            VehicleSpec spec,
            in VehicleControlOverride ov,
            ref VehicleKinematics kin,
            ref VehicleBehaviorState beh,
            ref VehicleRouteHeader route)
        {
            int laneIdx = kin.LaneIndex;
            if (laneIdx < 0 || laneIdx >= Lanes.Length)
            {
                beh.ReachedDestination = 1;
                return;
            }

            LaneData lane = Lanes[laneIdx];
            float speedCap = math.min(lane.SpeedLimitMps, math.min(spec.MaxSpeedMps, GlobalMaxSpeedMps));
            float desiredSpeed = math.max(2.0f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference);
            if (beh.RecklessFlag != 0) desiredSpeed *= 1.18f;

            // Resolve planned transition: check Routing override first, then route buffer, then fallback
            byte myTypeMask = (byte)VehicleSpec.ToMask(vType);
            int routeBase = v * TrafficSimulationState.MaxRouteLength;
            int plannedTr = -1;
            int nextLaneIdx = -1;

            bool hasRoutingOverride = false;
            if ((ov.OverrideFlags & VehicleControlOverride.FlagRouting) != 0 &&
                ov.PreferredTransitionIndex >= lane.TransitionStart &&
                ov.PreferredTransitionIndex < lane.TransitionStart + lane.TransitionCount)
            {
                int candToLane = Transitions[ov.PreferredTransitionIndex].ToLaneIndex;
                if (candToLane >= 0 && candToLane < Lanes.Length &&
                    (Lanes[candToLane].AllowedVehicleMask & myTypeMask) != 0 &&
                    (StrictBoundaryToBoundaryFlow == 0 || (Lanes[candToLane].Flags & (byte)LaneFlags.DeadEndTrap) == 0))
                {
                    hasRoutingOverride = true;
                }
            }

            if (hasRoutingOverride)
            {
                plannedTr = ov.PreferredTransitionIndex;
                nextLaneIdx = Transitions[plannedTr].ToLaneIndex;
                if (route.RouteLength > 0 && route.CurrentStep + 1 < route.RouteLength)
                {
                    RouteLaneBuffer[routeBase + route.CurrentStep + 1] = nextLaneIdx;
                }
            }
            else
            {
                if (route.RouteLength > 0 && route.CurrentStep + 1 < route.RouteLength)
                {
                    nextLaneIdx = RouteLaneBuffer[routeBase + route.CurrentStep + 1];
                    plannedTr = TrafficGraphQueries.FindTransitionIndex(Lanes, Transitions, laneIdx, nextLaneIdx);
                }

                // Fallback if route has no explicit next step but we haven't reached destination yet
                if (plannedTr < 0 && lane.TransitionCount > 0 && laneIdx != route.DestinationLaneIndex)
                {
                    int startOffset = (v + route.CurrentStep) % lane.TransitionCount;
                    for (int attempt = 0; attempt < lane.TransitionCount; attempt++)
                    {
                        int candTr = lane.TransitionStart + ((startOffset + attempt) % lane.TransitionCount);
                        int candTo = Transitions[candTr].ToLaneIndex;
                        if (candTo >= 0 && candTo < Lanes.Length &&
                            (Lanes[candTo].AllowedVehicleMask & myTypeMask) != 0 &&
                            (StrictBoundaryToBoundaryFlow == 0 || (Lanes[candTo].Flags & (byte)LaneFlags.DeadEndTrap) == 0))
                        {
                            plannedTr = candTr;
                            nextLaneIdx = candTo;
                            break;
                        }
                    }
                }
            }
            beh.PlannedTransitionIndex = plannedTr;

            // 1. Find physical leader ahead (sublane-aware) on current lane, or peek into next lane across junction
            byte mySubMask = TrafficGraphQueries.ComputeSubLaneMask(lane, vType, spec, kin.SubLaneIndex, Profile);
            VehicleLeaderScanner.FindLeaderOnLaneAndAhead(
                v, laneIdx, kin.DistanceAlongLane, spec.Length, mySubMask,
                plannedTr, nextLaneIdx,
                in Lanes, in Transitions, in LaneVehicleStart, in LaneVehicleCount, in SortedLaneVehicles,
                out float gapToLeader, out float leaderSpeed);

            // 1b. 2D Spatial Hash OBB hitbox check for crossing/merging vehicles & overlapping adjacent lanes
            SpatialHitboxGrid.QueryForwardClearance(
                v, laneIdx, myIsInsideJunction: 0,
                kin.Position.xz, kin.Forward.xz, spec.Length * 0.5f, spec.Width * 0.5f, kin.Speed,
                SpatialCellHead, SpatialVehicleNext, SpatialEntries,
                out bool obbBlocked, out float obbGap, out float obbLeaderSpeed, out bool obbForceStop);
            if (obbBlocked && obbGap < gapToLeader)
            {
                gapToLeader = math.max(0f, obbGap);
                leaderSpeed = obbLeaderSpeed;
            }

            bool hasLateralOverride = (ov.OverrideFlags & VehicleControlOverride.FlagLateral) != 0;
            if (hasLateralOverride)
            {
                if (ov.LateralIntent == (byte)LateralControlIntent.SetLateralOffset)
                {
                    float maxOff = lane.Width * 0.45f;
                    kin.TargetLateralOffset = math.clamp(ov.TargetLateralOffset, -maxOff, maxOff);
                }
                else
                {
                    kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, kin.SubLaneIndex, Profile);
                }
            }
            else
            {
                VehicleLeaderScanner.TryApplyRightCurbFiltering(
                    v, laneIdx, in lane, vType, in spec, Profile, desiredSpeed,
                    plannedTr, nextLaneIdx,
                    in Lanes, in Transitions, in LaneVehicleStart, in LaneVehicleCount, in SortedLaneVehicles,
                    ref kin, ref mySubMask, ref gapToLeader, ref leaderSpeed);
            }

            // 2. Compute longitudinal acceleration (external override or default IDM)
            bool hasLongOverride = (ov.OverrideFlags & VehicleControlOverride.FlagLongitudinal) != 0;
            float accel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in ov, hasLongOverride, kin.Speed, desiredSpeed, speedCap, gapToLeader, leaderSpeed, in spec, DeltaTime);

            // 3. Evaluate TM:PE-inspired Junction Rules when approaching end of lane
            float distToStopLine = math.max(0f, lane.Length - kin.DistanceAlongLane - spec.Length * 0.5f);
            float brakingDist = (kin.Speed * kin.Speed) / (2.0f * math.max(1.0f, spec.ComfortDeceleration));
            byte newTransitState = (byte)VehicleTransitState.Cruising;

            if (plannedTr >= 0 && distToStopLine <= math.max(18.0f, brakingDist + 10.0f))
            {
                LaneTransition tr = Transitions[plannedTr];
                JunctionRuleResult jRule = JunctionEntryRules.EvaluateApproachingJunction(
                    v, in lane, in tr, nextLaneIdx, in spec, in ov, hasLongOverride, in kin, in beh,
                    desiredSpeed, distToStopLine, accel,
                    EnableBlockedJunctionCheck, EnablePriorityRules, DeadlockTimeoutSec,
                    in Lanes, in TransitionCurvePoints, in Junctions, in JunctionLights,
                    in LaneStats, in JunctionVehicleCount, in JunctionVehicles);
                newTransitState = jRule.TransitState;
                accel = jRule.MaxAccel;
            }

            // Update wait & deadlock timers
            beh.TransitState = newTransitState;
            if (kin.Speed < 0.4f)
            {
                beh.WaitTimer += DeltaTime;
                if (newTransitState == (byte)VehicleTransitState.BlockedJunction ||
                    newTransitState == (byte)VehicleTransitState.WaitingPriority)
                {
                    beh.BlockTimer += DeltaTime;
                }
                else
                {
                    beh.BlockTimer = 0f;
                }
            }
            else
            {
                beh.WaitTimer = 0f;
                beh.BlockTimer = math.max(0f, beh.BlockTimer - DeltaTime * 2f);
            }

            // 4. Integrate kinematics
            accel = math.clamp(accel, -spec.MaxBraking, spec.MaxAcceleration);
            float newSpeed = math.max(0f, kin.Speed + accel * DeltaTime);
            // Prevent creeping across red stop line
            if ((newTransitState == (byte)VehicleTransitState.WaitingSignal ||
                 newTransitState == (byte)VehicleTransitState.WaitingPriority ||
                 newTransitState == (byte)VehicleTransitState.BlockedJunction) &&
                distToStopLine <= 0.8f)
            {
                newSpeed = 0f;
            }

            float stepDist = 0.5f * (kin.Speed + newSpeed) * DeltaTime;
            float nextDist = kin.DistanceAlongLane + stepDist;

            // Clamp behind physical leader / 2D OBB hitbox to guarantee zero penetration
            if (obbForceStop)
            {
                stepDist = 0f;
                nextDist = kin.DistanceAlongLane;
                newSpeed = 0f;
            }
            else if (gapToLeader < stepDist + 0.35f)
            {
                stepDist = math.max(0f, gapToLeader - 0.35f);
                nextDist = kin.DistanceAlongLane + stepDist;
                newSpeed = math.min(newSpeed, leaderSpeed);
            }

            kin.Speed = newSpeed;
            kin.Acceleration = accel;

            // Smooth lateral offset interpolation scaled with forward speed (no sideways sliding while stopped)
            float latDiff = kin.TargetLateralOffset - kin.LateralOffset;
            float maxLatStep = math.clamp(kin.Speed * 0.28f, 0.35f, 1.55f) * DeltaTime;
            kin.LateralOffset += math.clamp(latDiff, -maxLatStep, maxLatStep);

            if (nextDist < lane.Length)
            {
                kin.DistanceAlongLane = nextDist;
                VehicleKinematicsIntegrator.ApplyPolylinePose(
                    in LaneCenterlinePoints, in LaneCenterlineCumDist,
                    lane.CenterlineStart, lane.CenterlineCount,
                    nextDist, lane.EntryPosition, lane.EntryForward,
                    latDiff, spec.Length, DeltaTime, ref kin);
            }
            else
            {
                // Reached end of lane: either complete trip or enter junction Bezier curve
                bool atDest = (laneIdx == route.DestinationLaneIndex) &&
                              (route.RouteLength == 0 || route.CurrentStep >= route.RouteLength - 1) &&
                              !hasRoutingOverride;

                if (atDest || plannedTr < 0)
                {
                    beh.ReachedDestination = 1;
                    return;
                }

                float overshoot = nextDist - lane.Length;
                LaneTransition tr = Transitions[plannedTr];

                if (RecordStopLineEvents != 0)
                {
                    StopLineEvents.Enqueue(new StopLineCrossEvent
                    {
                        VehicleId = v,
                        TripId = beh.TripId,
                        FromLaneIndex = laneIdx,
                        ToLaneIndex = tr.ToLaneIndex,
                        TransitionIndex = plannedTr,
                        JunctionIndex = tr.JunctionIndex,
                        TurnType = tr.TurnType,
                        ApproachGroup = tr.ApproachGroup
                    });
                }

                kin.TransitionIndex = plannedTr;
                kin.DistanceAlongCurve = math.min(overshoot, tr.CurveLength * 0.99f);
                beh.TransitState = (byte)VehicleTransitState.TraversingJunction;
                beh.BlockTimer = 0f;

                VehicleKinematicsIntegrator.ApplyPolylinePose(
                    in TransitionCurvePoints, in TransitionCurveCumDist,
                    tr.CurvePointStart, tr.CurvePointCount,
                    kin.DistanceAlongCurve, lane.ExitPosition, lane.ExitForward,
                    latDiff, spec.Length, DeltaTime, ref kin);
            }
        }

        private void SimulateOnJunctionCurve(
            int v,
            VehicleType vType,
            VehicleSpec spec,
            in VehicleControlOverride ov,
            ref VehicleKinematics kin,
            ref VehicleBehaviorState beh,
            ref VehicleRouteHeader route)
        {
            LaneTransition tr = Transitions[kin.TransitionIndex];
            int toLaneIdx = tr.ToLaneIndex;
            LaneData toLane = Lanes[toLaneIdx];

            float turnCap = VehicleLongitudinalModel.ComputeCornerSpeedLimit(
                in tr, in TransitionCurvePoints, spec.Length, toLane.SpeedLimitMps);

            float speedCap = math.min(turnCap, math.min(spec.MaxSpeedMps, GlobalMaxSpeedMps));
            float desiredSpeed = math.max(2.5f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference);

            // Check leader at start of target lane AND 2D OBB hitboxes of other vehicles inside/entering the junction
            byte targetSubMask = TrafficGraphQueries.ComputeSubLaneMask(toLane, vType, spec, kin.SubLaneIndex, Profile);
            float distRemainingOnCurve = math.max(0f, tr.CurveLength - kin.DistanceAlongCurve);
            VehicleLeaderScanner.FindLeaderOnTargetLaneFromCurve(
                toLaneIdx, distRemainingOnCurve, spec.Length, targetSubMask, desiredSpeed,
                in LaneVehicleStart, in LaneVehicleCount, in SortedLaneVehicles,
                out float gapToLeader, out float leaderSpeed);

            SpatialHitboxGrid.QueryForwardClearance(
                v, kin.LaneIndex, myIsInsideJunction: 1,
                kin.Position.xz, kin.Forward.xz, spec.Length * 0.5f, spec.Width * 0.5f, kin.Speed,
                SpatialCellHead, SpatialVehicleNext, SpatialEntries,
                out bool obbBlocked, out float obbGap, out float obbLeaderSpeed, out bool obbForceStop);
            if (obbBlocked && obbGap < gapToLeader)
            {
                gapToLeader = math.max(0f, obbGap);
                leaderSpeed = obbLeaderSpeed;
            }

            bool hasLongOverride = (ov.OverrideFlags & VehicleControlOverride.FlagLongitudinal) != 0;
            float accel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in ov, hasLongOverride, kin.Speed, desiredSpeed, speedCap, gapToLeader, leaderSpeed, in spec, DeltaTime);
            accel = math.clamp(accel, -spec.MaxBraking, spec.MaxAcceleration);

            float newSpeed = math.max(0f, kin.Speed + accel * DeltaTime);
            float stepDist = 0.5f * (kin.Speed + newSpeed) * DeltaTime;
            if (obbForceStop)
            {
                stepDist = 0f;
                newSpeed = 0f;
            }
            else if (gapToLeader < stepDist + 0.35f)
            {
                stepDist = math.max(0f, gapToLeader - 0.35f);
                newSpeed = math.min(newSpeed, leaderSpeed);
            }

            kin.Speed = newSpeed;
            kin.Acceleration = accel;
            beh.TransitState = (byte)VehicleTransitState.TraversingJunction;
            if (newSpeed < 0.4f)
            {
                beh.WaitTimer += DeltaTime;
            }
            else
            {
                beh.WaitTimer = 0f;
            }

            bool hasSetOffset = (ov.OverrideFlags & VehicleControlOverride.FlagLateral) != 0 &&
                                ov.LateralIntent == (byte)LateralControlIntent.SetLateralOffset;
            float targetOffset = hasSetOffset
                ? math.clamp(ov.TargetLateralOffset, -toLane.Width * 0.45f, toLane.Width * 0.45f)
                : TrafficGraphQueries.ComputeSubLaneOffset(toLane, vType, spec, kin.SubLaneIndex, Profile);
            kin.TargetLateralOffset = targetOffset;
            float latDiff = targetOffset - kin.LateralOffset;
            float maxLatStep = math.clamp(kin.Speed * 0.28f, 0.35f, 1.55f) * DeltaTime;
            kin.LateralOffset += math.clamp(latDiff, -maxLatStep, maxLatStep);

            float nextCurveDist = kin.DistanceAlongCurve + stepDist;
            if (nextCurveDist < tr.CurveLength)
            {
                kin.DistanceAlongCurve = nextCurveDist;
                VehicleKinematicsIntegrator.ApplyPolylinePose(
                    in TransitionCurvePoints, in TransitionCurveCumDist,
                    tr.CurvePointStart, tr.CurvePointCount,
                    nextCurveDist, toLane.EntryPosition, toLane.EntryForward,
                    latDiff, spec.Length, DeltaTime, ref kin);
            }
            else
            {
                // Completed junction curve -> enter target lane smoothly
                float overshoot = math.min(nextCurveDist - tr.CurveLength, toLane.Length * 0.95f);
                kin.LaneIndex = toLaneIdx;
                kin.DistanceAlongLane = overshoot;
                kin.TransitionIndex = -1;
                kin.DistanceAlongCurve = 0f;
                beh.TransitState = (byte)VehicleTransitState.Cruising;

                // Advance route pointer if next route step matches toLaneIdx
                if (route.CurrentStep + 1 < route.RouteLength)
                {
                    int routeBase = v * TrafficSimulationState.MaxRouteLength;
                    if (RouteLaneBuffer[routeBase + route.CurrentStep + 1] == toLaneIdx)
                    {
                        route.CurrentStep++;
                    }
                    else
                    {
                        beh.NeedsReroute = 1;
                    }
                }

                VehicleKinematicsIntegrator.ApplyPolylinePose(
                    in LaneCenterlinePoints, in LaneCenterlineCumDist,
                    toLane.CenterlineStart, toLane.CenterlineCount,
                    overshoot, toLane.EntryPosition, toLane.EntryForward,
                    latDiff, spec.Length, DeltaTime, ref kin);
            }
        }
    }
}
