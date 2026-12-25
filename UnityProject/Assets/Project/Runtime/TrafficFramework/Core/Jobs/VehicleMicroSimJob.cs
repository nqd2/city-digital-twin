using Project.Traffic.Framework.Meso;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Stage 4 (Burst Parallel):
    /// Core microscopic vehicle simulation job:
    /// - O(1) sublane-aware leader lookup (same lane + peek across junction into next lane)
    /// - Intelligent Driver Model (IDM) longitudinal car-following (with optional external VehicleControlOverride)
    /// - TM:PE-inspired MayChangeSegment junction rules (Signal, Blocked-Junction, Priority/Conflict TTC, Anti-Deadlock)
    /// - Smooth Bezier curve traversal across junctions & lateral offset interpolation
    /// - Direct GPU-instancing TRS matrix & color output (0 B GC)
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

            // Write single-mesh unit-box TRS matrix (unit box spans y in [0, 1], centered in XZ)
            float3 fwd = kin.Forward;
            if (math.lengthsq(fwd) < 1e-6f) fwd = new float3(0f, 0f, 1f);
            fwd = math.normalize(fwd);
            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            float3 scale = new float3(spec.Width, spec.Height, spec.Length);

            // Slight vertical lift (0.04m) so vehicles sit cleanly above road markings without z-fighting
            float3 renderPos = kin.Position + new float3(0f, 0.04f, 0f);
            InstanceMatrices[v] = float4x4.TRS(renderPos, rot, scale);

            float4 col = spec.BaseColor * beh.ColorTint;
            col.w = 1.0f;
            // Subtle braking feedback: slightly warmer/redder tint when sharply decelerating or stopped at signal
            if (kin.Acceleration < -2.0f || beh.TransitState == (byte)VehicleTransitState.WaitingSignal)
            {
                col.x = math.min(1f, col.x * 1.08f);
                col.y *= 0.88f;
                col.z *= 0.88f;
            }
            InstanceColors[v] = col;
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
            FindLeaderOnLaneAndAhead(
                v, laneIdx, kin.DistanceAlongLane, spec.Length, mySubMask,
                plannedTr, nextLaneIdx,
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
                // VietnamUrban right-side motorbike filtering: if stuck behind a slow/stopped vehicle on a wide lane (>=3.35m),
                // check if right curb sub-lane 2 (0b100) is open and shift smoothly right to filter past!
                if (Profile == TrafficProfile.VietnamUrban &&
                    vType == VehicleType.Motorbike &&
                    lane.AllowsRightFiltering &&
                    kin.SubLaneIndex != 2 &&
                    gapToLeader < 10.0f &&
                    leaderSpeed < desiredSpeed * 0.65f &&
                    IsSubLaneClear(v, laneIdx, kin.DistanceAlongLane, 0b100, rearMargin: 3.0f, frontMargin: 8.0f))
                {
                    kin.SubLaneIndex = 2;
                    kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, 2, Profile);
                    mySubMask = 0b100;
                    FindLeaderOnLaneAndAhead(
                        v, laneIdx, kin.DistanceAlongLane, spec.Length, mySubMask,
                        plannedTr, nextLaneIdx,
                        out gapToLeader, out leaderSpeed);
                }
                else
                {
                    kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, kin.SubLaneIndex, Profile);
                }
            }

            // 2. Compute longitudinal acceleration (external override or default IDM)
            bool hasLongOverride = (ov.OverrideFlags & VehicleControlOverride.FlagLongitudinal) != 0;
            float accel = ComputeLongitudinalAcceleration(
                in ov, hasLongOverride, kin.Speed, desiredSpeed, speedCap, gapToLeader, leaderSpeed, in spec);

            // 3. Evaluate TM:PE-inspired Junction Rules when approaching end of lane
            float distToStopLine = math.max(0f, lane.Length - kin.DistanceAlongLane - spec.Length * 0.5f);
            float brakingDist = (kin.Speed * kin.Speed) / (2.0f * math.max(1.0f, spec.ComfortDeceleration));
            byte newTransitState = (byte)VehicleTransitState.Cruising;

            if (plannedTr >= 0 && distToStopLine <= math.max(18.0f, brakingDist + 10.0f))
            {
                LaneTransition tr = Transitions[plannedTr];
                newTransitState = (byte)VehicleTransitState.ApproachingJunction;

                // Cornering target speed approaching non-straight transitions (unless explicit Acceleration/Stop override)
                bool applyCornerLimit = !hasLongOverride ||
                                        ov.LongitudinalMode == (byte)LongitudinalControlMode.UseDefault ||
                                        ov.LongitudinalMode == (byte)LongitudinalControlMode.TargetSpeed;
                if (applyCornerLimit && tr.TurnType != (byte)TurnKind.Straight)
                {
                    float turnMaxSpeed = ComputeCornerSpeedLimit(in tr, spec.Length, lane.SpeedLimitMps);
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
                    if (jIdx >= 0 && jIdx < Junctions.Length)
                    {
                        JunctionData jd = Junctions[jIdx];

                        // 3a. Traffic Signal Check
                        if (jd.ControlType == (byte)TrafficControlKind.TrafficSignal &&
                            jd.SignalIndex >= 0 && jd.SignalIndex < JunctionLights.Length)
                        {
                            JunctionLightState light = JunctionLights[jd.SignalIndex];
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
                        float blockBypassLimit = isNonStraightTurn ? (DeadlockTimeoutSec * 2.5f) : DeadlockTimeoutSec;
                        if (!mustStop && EnableBlockedJunctionCheck != 0 &&
                            distToStopLine <= 16.0f &&
                            nextLaneIdx >= 0 && nextLaneIdx < LaneStats.Length &&
                            beh.BlockTimer < blockBypassLimit)
                        {
                            float neededClearance = spec.Length + (isNonStraightTurn ? 1.8f : 1.4f);
                            if (LaneStats[nextLaneIdx].TailClearance < neededClearance &&
                                Lanes[nextLaneIdx].Length >= neededClearance + 2.0f)
                            {
                                mustStop = true;
                                stopReason = (byte)VehicleTransitState.BlockedJunction;
                            }
                        }

                        // 3c. Priority & Conflict Detection (Uncontrolled / Yield / Stop / Roundabout / Unprotected Left)
                        if (!mustStop && EnablePriorityRules != 0 &&
                            distToStopLine <= 16.0f &&
                            tr.ConflictMask != 0UL &&
                            beh.BlockTimer < DeadlockTimeoutSec)
                        {
                            bool checkPriority = (jd.ControlType != (byte)TrafficControlKind.TrafficSignal) ||
                                                 (tr.TurnType == (byte)TurnKind.Left) ||
                                                 (tr.TurnType == (byte)TurnKind.UTurn);

                            if (checkPriority && HasHigherPriorityConflict(v, jIdx, tr, distToStopLine, kin.Speed))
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
                    float stopAccel = ComputeIdmAcceleration(kin.Speed, desiredSpeed, stopGap, 0f, stopSpec);
                    accel = math.min(accel, stopAccel);

                    if (distToStopLine <= 1.5f && kin.Speed < 3.0f)
                    {
                        accel = math.min(accel, -spec.MaxBraking);
                    }
                }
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
                TrafficGraphQueries.EvaluatePolyline(
                    LaneCenterlinePoints, LaneCenterlineCumDist,
                    lane.CenterlineStart, lane.CenterlineCount,
                    nextDist, lane.EntryPosition, lane.EntryForward,
                    out float3 basePos, out float3 baseFwd);

                if (math.abs(latDiff) > 0.08f && kin.Speed > 1.0f)
                {
                    float yawRatio = math.clamp(latDiff * 0.14f, -0.22f, 0.22f);
                    float3 baseRight = new float3(baseFwd.z, 0f, -baseFwd.x);
                    baseFwd = math.normalizesafe(baseFwd + baseRight * yawRatio, baseFwd);
                }

                float maxTurnDegPerSec = ComputeMaxTurnDegPerSec(spec.Length);
                float3 smoothFwd = RotateForwardSmooth(kin.Forward, baseFwd, DeltaTime, maxTurnDegPerSec);
                float3 right = new float3(smoothFwd.z, 0f, -smoothFwd.x);
                kin.Position = basePos + right * kin.LateralOffset;
                kin.Forward = smoothFwd;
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

                TrafficGraphQueries.EvaluatePolyline(
                    TransitionCurvePoints, TransitionCurveCumDist,
                    tr.CurvePointStart, tr.CurvePointCount,
                    kin.DistanceAlongCurve, lane.ExitPosition, lane.ExitForward,
                    out float3 curvePos, out float3 curveFwd);

                if (math.abs(latDiff) > 0.08f && kin.Speed > 1.0f)
                {
                    float yawRatio = math.clamp(latDiff * 0.14f, -0.22f, 0.22f);
                    float3 curveRight = new float3(curveFwd.z, 0f, -curveFwd.x);
                    curveFwd = math.normalizesafe(curveFwd + curveRight * yawRatio, curveFwd);
                }

                float maxTurnDegPerSec = ComputeMaxTurnDegPerSec(spec.Length);
                float3 smoothFwd = RotateForwardSmooth(kin.Forward, curveFwd, DeltaTime, maxTurnDegPerSec);
                float3 right = new float3(smoothFwd.z, 0f, -smoothFwd.x);
                kin.Position = curvePos + right * kin.LateralOffset;
                kin.Forward = smoothFwd;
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

            float turnCap = ComputeCornerSpeedLimit(in tr, spec.Length, toLane.SpeedLimitMps);

            float speedCap = math.min(turnCap, math.min(spec.MaxSpeedMps, GlobalMaxSpeedMps));
            float desiredSpeed = math.max(2.5f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference);

            // Check leader at start of target lane AND 2D OBB hitboxes of other vehicles inside/entering the junction
            byte targetSubMask = TrafficGraphQueries.ComputeSubLaneMask(toLane, vType, spec, kin.SubLaneIndex, Profile);
            float distRemainingOnCurve = math.max(0f, tr.CurveLength - kin.DistanceAlongCurve);
            float gapToLeader = 60.0f;
            float leaderSpeed = desiredSpeed;

            if (toLaneIdx >= 0 && toLaneIdx < LaneVehicleCount.Length)
            {
                int start = LaneVehicleStart[toLaneIdx];
                int count = LaneVehicleCount[toLaneIdx];
                for (int i = 0; i < count; i++)
                {
                    LaneVehicleEntry e = SortedLaneVehicles[start + i];
                    if ((e.SubLaneMask & targetSubMask) == 0) continue;
                    gapToLeader = math.max(0.1f, distRemainingOnCurve + (e.DistanceAlongLane - e.Length * 0.5f) - spec.Length * 0.5f);
                    leaderSpeed = e.Speed;
                    break;
                }
            }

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
            float accel = ComputeLongitudinalAcceleration(
                in ov, hasLongOverride, kin.Speed, desiredSpeed, speedCap, gapToLeader, leaderSpeed, in spec);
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
                TrafficGraphQueries.EvaluatePolyline(
                    TransitionCurvePoints, TransitionCurveCumDist,
                    tr.CurvePointStart, tr.CurvePointCount,
                    nextCurveDist, toLane.EntryPosition, toLane.EntryForward,
                    out float3 curvePos, out float3 curveFwd);

                if (math.abs(latDiff) > 0.08f && kin.Speed > 1.0f)
                {
                    float yawRatio = math.clamp(latDiff * 0.14f, -0.22f, 0.22f);
                    float3 curveRight = new float3(curveFwd.z, 0f, -curveFwd.x);
                    curveFwd = math.normalizesafe(curveFwd + curveRight * yawRatio, curveFwd);
                }

                float maxTurnDegPerSec = ComputeMaxTurnDegPerSec(spec.Length);
                float3 smoothFwd = RotateForwardSmooth(kin.Forward, curveFwd, DeltaTime, maxTurnDegPerSec);
                float3 right = new float3(smoothFwd.z, 0f, -smoothFwd.x);
                kin.Position = curvePos + right * kin.LateralOffset;
                kin.Forward = smoothFwd;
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

                TrafficGraphQueries.EvaluatePolyline(
                    LaneCenterlinePoints, LaneCenterlineCumDist,
                    toLane.CenterlineStart, toLane.CenterlineCount,
                    overshoot, toLane.EntryPosition, toLane.EntryForward,
                    out float3 basePos, out float3 baseFwd);

                if (math.abs(latDiff) > 0.08f && kin.Speed > 1.0f)
                {
                    float yawRatio = math.clamp(latDiff * 0.14f, -0.22f, 0.22f);
                    float3 baseRight = new float3(baseFwd.z, 0f, -baseFwd.x);
                    baseFwd = math.normalizesafe(baseFwd + baseRight * yawRatio, baseFwd);
                }

                float maxTurnDegPerSec = ComputeMaxTurnDegPerSec(spec.Length);
                float3 smoothFwd = RotateForwardSmooth(kin.Forward, baseFwd, DeltaTime, maxTurnDegPerSec);
                float3 right = new float3(smoothFwd.z, 0f, -smoothFwd.x);
                kin.Position = basePos + right * kin.LateralOffset;
                kin.Forward = smoothFwd;
            }
        }

        private float ComputeLongitudinalAcceleration(
            in VehicleControlOverride ov,
            bool hasLongOverride,
            float currentSpeed,
            float defaultDesiredSpeed,
            float speedCap,
            float gapToLeader,
            float leaderSpeed,
            in VehicleSpec spec)
        {
            if (!hasLongOverride || ov.LongitudinalMode == (byte)LongitudinalControlMode.UseDefault)
            {
                return ComputeIdmAcceleration(currentSpeed, defaultDesiredSpeed, gapToLeader, leaderSpeed, in spec);
            }

            LongitudinalControlMode mode = (LongitudinalControlMode)ov.LongitudinalMode;
            if (mode == LongitudinalControlMode.TargetSpeed)
            {
                float targetV = math.clamp(ov.TargetSpeedMps, 0f, speedCap);
                if (targetV <= 0.05f)
                {
                    return currentSpeed > 0.05f
                        ? -math.min(spec.MaxBraking, math.max(spec.ComfortDeceleration, currentSpeed / math.max(0.2f, DeltaTime)))
                        : 0f;
                }

                float idmAccel = ComputeIdmAcceleration(currentSpeed, math.max(0.5f, targetV), gapToLeader, leaderSpeed, in spec);
                if (currentSpeed > targetV + 0.1f)
                {
                    float brakeToTarget = (targetV - currentSpeed) / math.max(0.25f, DeltaTime * 4f);
                    idmAccel = math.min(idmAccel, math.max(-spec.ComfortDeceleration, brakeToTarget));
                }
                return math.clamp(idmAccel, -spec.MaxBraking, spec.MaxAcceleration);
            }

            if (mode == LongitudinalControlMode.Acceleration)
            {
                float a = math.clamp(ov.AccelerationMps2, -spec.MaxBraking, spec.MaxAcceleration);
                if (currentSpeed >= speedCap && a > 0f)
                {
                    a = 0f;
                }
                return a;
            }

            // LongitudinalControlMode.Stop
            if (currentSpeed <= 0.05f) return 0f;
            float stopDecel = math.min(spec.MaxBraking, math.max(spec.ComfortDeceleration, currentSpeed / math.max(0.2f, DeltaTime)));
            return -stopDecel;
        }

        private bool IsSubLaneClear(int myVehicleId, int laneIdx, float myDist, byte targetSubMask, float rearMargin, float frontMargin)
        {
            int start = LaneVehicleStart[laneIdx];
            int count = LaneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry e = SortedLaneVehicles[start + i];
                if (e.VehicleId == myVehicleId) continue;
                if ((e.SubLaneMask & targetSubMask) == 0) continue;
                float diff = e.DistanceAlongLane - myDist;
                if (diff > -rearMargin && diff < frontMargin)
                    return false;
            }
            return true;
        }

        private void FindLeaderOnLaneAndAhead(
            int myVehicleId,
            int laneIdx,
            float myDist,
            float myLength,
            byte mySubMask,
            int plannedTr,
            int nextLaneIdx,
            out float gap,
            out float leaderSpeed)
        {
            gap = 60.0f;
            leaderSpeed = 30.0f;
            float myFront = myDist + myLength * 0.5f;

            // 1. Search sorted slice of current lane
            int start = LaneVehicleStart[laneIdx];
            int count = LaneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry e = SortedLaneVehicles[start + i];
                if (e.VehicleId == myVehicleId) continue;
                if (e.DistanceAlongLane <= myDist) continue;
                if ((e.SubLaneMask & mySubMask) == 0) continue;

                float g = (e.DistanceAlongLane - e.Length * 0.5f) - myFront;
                gap = math.max(0.05f, g);
                leaderSpeed = e.Speed;
                return;
            }

            // 2. No leader on current lane -> peek into next lane across planned transition (up to 60m)
            if (plannedTr >= 0 && nextLaneIdx >= 0 && nextLaneIdx < LaneVehicleCount.Length)
            {
                float distToNextLaneEntry = (Lanes[laneIdx].Length - myFront) + Transitions[plannedTr].CurveLength;
                if (distToNextLaneEntry < 55.0f)
                {
                    int nStart = LaneVehicleStart[nextLaneIdx];
                    int nCount = LaneVehicleCount[nextLaneIdx];
                    for (int i = 0; i < nCount; i++)
                    {
                        LaneVehicleEntry e = SortedLaneVehicles[nStart + i];
                        if ((e.SubLaneMask & mySubMask) == 0) continue;

                        float g = distToNextLaneEntry + (e.DistanceAlongLane - e.Length * 0.5f);
                        if (g < gap)
                        {
                            gap = math.max(0.05f, g);
                            leaderSpeed = e.Speed;
                        }
                        return;
                    }
                }
            }
        }

        private bool HasHigherPriorityConflict(
            int myVehicleId,
            int junctionIdx,
            in LaneTransition myTr,
            float distToStopLine,
            float mySpeed)
        {
            int count = JunctionVehicleCount[junctionIdx];
            if (count <= 0) return false;

            float myEta = mySpeed > 0.5f ? (distToStopLine / mySpeed) : (distToStopLine <= 5.0f ? 1.5f : 8.0f);
            int baseSlot = junctionIdx * TrafficSimulationState.MaxJunctionTrackedVehicles;

            for (int i = 0; i < count; i++)
            {
                JunctionVehicleEntry other = JunctionVehicles[baseSlot + i];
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
            int nearbyJunc = Junctions[junctionIdx].NearbyJunctionIndex;
            if (nearbyJunc >= 0 && nearbyJunc < JunctionVehicleCount.Length)
            {
                int nCount = JunctionVehicleCount[nearbyJunc];
                int nBase = nearbyJunc * TrafficSimulationState.MaxJunctionTrackedVehicles;
                for (int i = 0; i < nCount; i++)
                {
                    JunctionVehicleEntry other = JunctionVehicles[nBase + i];
                    if (other.VehicleId == myVehicleId) continue;
                    if (other.IsInsideJunction != 0 && other.PriorityRank >= myTr.PriorityRank)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Curvature-aware cornering speed limit so tight turns on narrow alleys slow trucks/cars naturally
        /// instead of pivoting sharply at 27 km/h across centerlines.
        /// </summary>
        private float ComputeCornerSpeedLimit(in LaneTransition tr, float vehicleLength, float laneSpeedLimit)
        {
            if (tr.TurnType == (byte)TurnKind.Straight)
                return laneSpeedLimit;
            if (tr.TurnType == (byte)TurnKind.UTurn)
                return 3.8f;

            float estAngleRad = 1.45f; // fallback ~83 deg
            if (tr.CurvePointCount >= 3)
            {
                float3 fStart = TransitionCurvePoints[tr.CurvePointStart + 1] - TransitionCurvePoints[tr.CurvePointStart];
                float3 fEnd = TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1] - TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 2];
                fStart.y = 0f;
                fEnd.y = 0f;
                if (math.lengthsq(fStart) > 1e-5f && math.lengthsq(fEnd) > 1e-5f)
                {
                    float dot = math.clamp(math.dot(math.normalize(fStart), math.normalize(fEnd)), -1f, 1f);
                    estAngleRad = math.max(0.25f, math.acos(dot));
                }
            }

            float estRadius = math.max(1.5f, tr.CurveLength / estAngleRad);
            // Realistic urban lateral comfort accel (~2.6 m/s^2 for cars, lower for longer trucks/buses)
            float lengthFactor = math.clamp(4.2f / math.max(3.5f, vehicleLength), 0.55f, 1.05f);
            float lateralAccel = 2.6f * lengthFactor;
            return math.clamp(math.sqrt(lateralAccel * estRadius), 2.5f, math.min(laneSpeedLimit, 7.2f));
        }

        private static float ComputeMaxTurnDegPerSec(float vehicleLength)
        {
            return math.clamp(165f * (4.2f / math.max(3.5f, vehicleLength)), 72f, 165f);
        }

        /// <summary>
        /// Smoothly rotates current XZ forward toward targetFwd capped at maxDegPerSec (eliminates abrupt heading snaps).
        /// </summary>
        private static float3 RotateForwardSmooth(float3 currentFwd, float3 targetFwd, float dt, float maxDegPerSec)
        {
            float3 cur = new float3(currentFwd.x, 0f, currentFwd.z);
            float3 tgt = new float3(targetFwd.x, 0f, targetFwd.z);
            float curLenSq = math.lengthsq(cur);
            float tgtLenSq = math.lengthsq(tgt);
            if (tgtLenSq < 1e-6f) return curLenSq > 1e-6f ? cur * math.rsqrt(curLenSq) : new float3(0f, 0f, 1f);
            tgt *= math.rsqrt(tgtLenSq);
            if (curLenSq < 1e-6f) return tgt;
            cur *= math.rsqrt(curLenSq);

            float dot = math.clamp(math.dot(cur, tgt), -1f, 1f);
            float angle = math.acos(dot);
            float maxStep = math.radians(maxDegPerSec) * math.max(0.001f, dt);
            if (angle <= maxStep || angle < 1e-4f)
                return tgt;

            float crossY = cur.x * tgt.z - cur.z * tgt.x;
            float sign = crossY >= 0f ? 1f : -1f;
            float sinA = math.sin(maxStep * sign);
            float cosA = math.cos(maxStep * sign);
            // Rotate cur around Y in XZ plane: x' = x*cos - z*sin, z' = x*sin + z*cos (matches crossY = cur.x*tgt.z - cur.z*tgt.x > 0)
            float3 rotated = new float3(cur.x * cosA - cur.z * sinA, 0f, cur.x * sinA + cur.z * cosA);
            return math.normalizesafe(rotated, tgt);
        }

        /// <summary>
        /// Intelligent Driver Model (IDM) longitudinal acceleration.
        /// </summary>
        private static float ComputeIdmAcceleration(
            float v,
            float v0,
            float gap,
            float vLeader,
            in VehicleSpec spec)
        {
            float freeTerm = math.pow(math.max(0f, v) / math.max(0.5f, v0), 4.0f);
            if (gap >= 55.0f)
            {
                return spec.MaxAcceleration * (1.0f - freeTerm);
            }

            float deltaV = v - vLeader;
            float sStar = spec.MinGap + math.max(0f, v * spec.TimeHeadway + (v * deltaV) / (2.0f * math.sqrt(spec.MaxAcceleration * spec.ComfortDeceleration)));
            float interaction = sStar / math.max(0.15f, gap);
            return spec.MaxAcceleration * (1.0f - freeTerm - interaction * interaction);
        }
    }
}
