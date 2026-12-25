using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Stage 3 (Burst Parallel):
    /// TM:PE-inspired Dynamic Lane Selection (DLS) with optional external LateralControlIntent override.
    /// Vehicles without a lateral override run pure Burst lookahead + MOBIL gap check unchanged.
    /// </summary>
    [BurstCompile]
    public struct DynamicLaneSelectionJob : IJobParallelFor
    {
        public float DeltaTime;
        public byte EnableDls;
        public TrafficProfile Profile;

        [ReadOnly] public NativeArray<LaneData> Lanes;
        [ReadOnly] public NativeArray<LaneTransition> Transitions;
        [ReadOnly] public NativeArray<int> LaneVehicleStart;
        [ReadOnly] public NativeArray<int> LaneVehicleCount;
        [ReadOnly] public NativeArray<LaneVehicleEntry> SortedLaneVehicles;
        [ReadOnly] public NativeArray<LaneTrafficStats> LaneStats;

        [ReadOnly] public NativeArray<byte> Active;
        [ReadOnly] public NativeArray<VehicleType> Types;
        [ReadOnly] public NativeArray<VehicleControlOverride> ControlOverrides;

        public NativeArray<VehicleKinematics> Kinematics;
        public NativeArray<VehicleBehaviorState> Behavior;
        public NativeArray<VehicleRouteHeader> RouteHeaders;

        [NativeDisableParallelForRestriction]
        public NativeArray<int> RouteLaneBuffer;

        public void Execute(int v)
        {
            if (Active[v] == 0) return;

            VehicleControlOverride ov = ControlOverrides[v];
            if ((ov.OverrideFlags & VehicleControlOverride.FlagLateral) != 0)
            {
                ExecuteLateralOverride(v, in ov);
                return;
            }

            if (EnableDls == 0) return;

            VehicleBehaviorState beh = Behavior[v];
            if (beh.LaneChangeCooldown > 0f)
            {
                beh.LaneChangeCooldown = math.max(0f, beh.LaneChangeCooldown - DeltaTime);
                Behavior[v] = beh;
                return;
            }

            VehicleKinematics kin = Kinematics[v];
            // Only evaluate when cruising on a lane at moving speed, not inside a junction or stopped
            if (kin.TransitionIndex >= 0 || kin.Speed < 2.0f) return;

            int curLaneIdx = kin.LaneIndex;
            if (curLaneIdx < 0 || curLaneIdx >= Lanes.Length) return;

            LaneData curLane = Lanes[curLaneIdx];
            // Need enough distance before junction to execute a clean lane change
            float distToEnd = curLane.Length - kin.DistanceAlongLane;
            if (distToEnd < 14.0f || kin.DistanceAlongLane < 4.0f) return;

            int leftLane = curLane.AdjacentLeftLaneIndex;
            int rightLane = curLane.AdjacentRightLaneIndex;
            if (leftLane < 0 && rightLane < 0) return;

            // Check if current lane is actually slowed down or blocked ahead
            VehicleType vType = Types[v];
            VehicleSpec spec = VehicleSpec.Get(vType, Profile);
            byte myTypeMask = (byte)VehicleSpec.ToMask(vType);
            byte mySubMask = TrafficGraphQueries.ComputeSubLaneMask(curLane, vType, spec, kin.SubLaneIndex, Profile);
            float curScore = EvaluateLaneDesirability(curLaneIdx, kin.DistanceAlongLane, kin.Speed, vType, spec, mySubMask);

            // If current lane is already flowing freely (> 0.85), no need to weave unnecessarily
            if (curScore > 0.85f)
            {
                beh.LaneChangeCooldown = 1.0f;
                Behavior[v] = beh;
                return;
            }

            VehicleRouteHeader route = RouteHeaders[v];
            int routeBase = v * TrafficSimulationState.MaxRouteLength;
            int nextRouteLane = (route.CurrentStep + 1 < route.RouteLength)
                ? RouteLaneBuffer[routeBase + route.CurrentStep + 1]
                : -1;
            int next2RouteLane = (route.CurrentStep + 2 < route.RouteLength)
                ? RouteLaneBuffer[routeBase + route.CurrentStep + 2]
                : -1;

            int bestCandidate = -1;
            int bestNextOverride = nextRouteLane;
            float bestScore = curScore + 0.15f; // Hysteresis threshold to avoid ping-ponging
            float lateralJumpSign = 0f;

            // Evaluate Left adjacent lane
            if (leftLane >= 0 && leftLane < Lanes.Length)
            {
                if (TryEvaluateCandidate(
                        leftLane, curLane, kin, vType, spec, myTypeMask,
                        nextRouteLane, next2RouteLane,
                        out float score, out int nextOverride))
                {
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestCandidate = leftLane;
                        bestNextOverride = nextOverride;
                        lateralJumpSign = 1f; // Switching left => vehicle starts visually to the right of new centerline
                    }
                }
            }

            // Evaluate Right adjacent lane
            if (rightLane >= 0 && rightLane < Lanes.Length)
            {
                if (TryEvaluateCandidate(
                        rightLane, curLane, kin, vType, spec, myTypeMask,
                        nextRouteLane, next2RouteLane,
                        out float score, out int nextOverride))
                {
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestCandidate = rightLane;
                        bestNextOverride = nextOverride;
                        lateralJumpSign = -1f; // Switching right => vehicle starts visually to the left of new centerline
                    }
                }
            }

            if (bestCandidate >= 0)
            {
                ApplyLaneSwitch(
                    v, bestCandidate, curLane, lateralJumpSign, bestNextOverride, 2.8f,
                    vType, spec, ref kin, ref beh, in route, routeBase);
                Kinematics[v] = kin;
                Behavior[v] = beh;
            }
            else
            {
                beh.LaneChangeCooldown = 1.2f;
                Behavior[v] = beh;
            }
        }

        private void ExecuteLateralOverride(int v, in VehicleControlOverride ov)
        {
            VehicleBehaviorState beh = Behavior[v];
            if (beh.LaneChangeCooldown > 0f)
            {
                beh.LaneChangeCooldown = math.max(0f, beh.LaneChangeCooldown - DeltaTime);
            }

            VehicleKinematics kin = Kinematics[v];
            if (kin.TransitionIndex >= 0)
            {
                Behavior[v] = beh;
                return;
            }

            int curLaneIdx = kin.LaneIndex;
            if (curLaneIdx < 0 || curLaneIdx >= Lanes.Length)
            {
                Behavior[v] = beh;
                return;
            }

            LaneData curLane = Lanes[curLaneIdx];
            VehicleType vType = Types[v];
            VehicleSpec spec = VehicleSpec.Get(vType, Profile);
            LateralControlIntent intent = (LateralControlIntent)ov.LateralIntent;

            if (intent == LateralControlIntent.KeepLane)
            {
                Behavior[v] = beh;
                return;
            }

            if (intent == LateralControlIntent.SetLateralOffset)
            {
                float maxOff = curLane.Width * 0.45f;
                kin.TargetLateralOffset = math.clamp(ov.TargetLateralOffset, -maxOff, maxOff);
                Kinematics[v] = kin;
                Behavior[v] = beh;
                return;
            }

            if (intent == LateralControlIntent.SetSubLane)
            {
                int subCount = math.max(1, curLane.SubLaneCount);
                byte targetSub = (byte)math.clamp((int)ov.TargetSubLaneIndex, 0, subCount - 1);
                if (targetSub != kin.SubLaneIndex)
                {
                    byte targetMask = TrafficGraphQueries.ComputeSubLaneMask(curLane, vType, spec, targetSub, Profile);
                    bool canShift = ov.RespectSafetyGap == 0 ||
                                    IsSubLaneClear(v, curLaneIdx, kin.DistanceAlongLane, targetMask, 3.0f, 6.0f);
                    if (canShift)
                    {
                        kin.SubLaneIndex = targetSub;
                        kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(curLane, vType, spec, targetSub, Profile);
                        Kinematics[v] = kin;
                    }
                }
                Behavior[v] = beh;
                return;
            }

            if (intent == LateralControlIntent.ChangeLeft || intent == LateralControlIntent.ChangeRight)
            {
                if (beh.LaneChangeCooldown > 0f || kin.Speed < 2.0f)
                {
                    Behavior[v] = beh;
                    return;
                }

                float distToEnd = curLane.Length - kin.DistanceAlongLane;
                if (distToEnd < 8.0f || kin.DistanceAlongLane < 2.0f)
                {
                    Behavior[v] = beh;
                    return;
                }

                int targetLaneIdx = intent == LateralControlIntent.ChangeLeft
                    ? curLane.AdjacentLeftLaneIndex
                    : curLane.AdjacentRightLaneIndex;
                float lateralJumpSign = intent == LateralControlIntent.ChangeLeft ? 1f : -1f;

                if (targetLaneIdx < 0 || targetLaneIdx >= Lanes.Length)
                {
                    Behavior[v] = beh;
                    return;
                }

                LaneData candLane = Lanes[targetLaneIdx];
                byte myTypeMask = (byte)VehicleSpec.ToMask(vType);
                if ((candLane.AllowedVehicleMask & myTypeMask) == 0)
                {
                    Behavior[v] = beh;
                    return;
                }

                float norm = curLane.Length > 0.1f ? math.clamp(kin.DistanceAlongLane / curLane.Length, 0f, 0.98f) : 0f;
                float projDist = norm * candLane.Length;
                byte candSubMask = TrafficGraphQueries.ComputeSubLaneMask(candLane, vType, spec, kin.SubLaneIndex, Profile);

                if (ov.RespectSafetyGap != 0 && !HasSafeLaneChangeGap(targetLaneIdx, projDist, kin.Speed, spec, candSubMask))
                {
                    Behavior[v] = beh;
                    return;
                }

                VehicleRouteHeader route = RouteHeaders[v];
                int routeBase = v * TrafficSimulationState.MaxRouteLength;
                int nextRouteLane = (route.CurrentStep + 1 < route.RouteLength)
                    ? RouteLaneBuffer[routeBase + route.CurrentStep + 1]
                    : -1;
                int next2RouteLane = (route.CurrentStep + 2 < route.RouteLength)
                    ? RouteLaneBuffer[routeBase + route.CurrentStep + 2]
                    : -1;

                int nextOverride = nextRouteLane;
                bool hasRouteContinuity = ResolveRouteContinuity(targetLaneIdx, candLane, nextRouteLane, next2RouteLane, out nextOverride);
                if (!hasRouteContinuity)
                {
                    if (ov.RespectSafetyGap != 0)
                    {
                        Behavior[v] = beh;
                        return;
                    }
                    beh.NeedsReroute = 1;
                    nextOverride = -1;
                }

                ApplyLaneSwitch(
                    v, targetLaneIdx, curLane, lateralJumpSign, nextOverride, 3.0f,
                    vType, spec, ref kin, ref beh, in route, routeBase);
                Kinematics[v] = kin;
                Behavior[v] = beh;
                return;
            }

            Behavior[v] = beh;
        }

        private void ApplyLaneSwitch(
            int v,
            int targetLaneIdx,
            in LaneData curLane,
            float lateralJumpSign,
            int nextOverride,
            float cooldownSec,
            VehicleType vType,
            in VehicleSpec spec,
            ref VehicleKinematics kin,
            ref VehicleBehaviorState beh,
            in VehicleRouteHeader route,
            int routeBase)
        {
            LaneData newLane = Lanes[targetLaneIdx];
            float normalizedDist = curLane.Length > 0.1f ? math.clamp(kin.DistanceAlongLane / curLane.Length, 0f, 0.98f) : 0f;
            float newDist = normalizedDist * newLane.Length;

            // Preserve visual continuity by offsetting LateralOffset by lane spacing, then smoothly interpolating to target
            float laneSpacing = (curLane.Width + newLane.Width) * 0.5f;
            kin.LaneIndex = targetLaneIdx;
            kin.DistanceAlongLane = newDist;
            kin.LateralOffset = kin.LateralOffset + lateralJumpSign * laneSpacing;
            kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(newLane, vType, spec, kin.SubLaneIndex, Profile);

            // Update route buffer so downstream transitions match the new lane
            if (route.CurrentStep < route.RouteLength)
            {
                RouteLaneBuffer[routeBase + route.CurrentStep] = targetLaneIdx;
                if (route.CurrentStep + 1 < route.RouteLength && nextOverride >= 0)
                {
                    RouteLaneBuffer[routeBase + route.CurrentStep + 1] = nextOverride;
                }
            }

            beh.PlannedTransitionIndex = nextOverride >= 0
                ? TrafficGraphQueries.FindTransitionIndex(Lanes, Transitions, targetLaneIdx, nextOverride)
                : -1;
            beh.LaneChangeCooldown = cooldownSec;
        }

        private bool ResolveRouteContinuity(
            int candLaneIdx,
            in LaneData candLane,
            int nextRouteLane,
            int next2RouteLane,
            out int nextLaneOverride)
        {
            nextLaneOverride = nextRouteLane;
            if (nextRouteLane < 0 || nextRouteLane >= Lanes.Length)
                return true;

            int directTr = TrafficGraphQueries.FindTransitionIndex(Lanes, Transitions, candLaneIdx, nextRouteLane);
            if (directTr >= 0)
                return true;

            // Check if candidate lane connects to a sibling lane on the same segment as nextRouteLane
            int targetSegIdx = Lanes[nextRouteLane].SegmentIndex;
            int trEnd = candLane.TransitionStart + candLane.TransitionCount;
            for (int t = candLane.TransitionStart; t < trEnd; t++)
            {
                int toLane = Transitions[t].ToLaneIndex;
                if (toLane >= 0 && toLane < Lanes.Length && Lanes[toLane].SegmentIndex == targetSegIdx)
                {
                    if (next2RouteLane < 0 ||
                        TrafficGraphQueries.FindTransitionIndex(Lanes, Transitions, toLane, next2RouteLane) >= 0)
                    {
                        nextLaneOverride = toLane;
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TryEvaluateCandidate(
            int candLaneIdx,
            LaneData curLane,
            VehicleKinematics kin,
            VehicleType vType,
            VehicleSpec spec,
            byte myTypeMask,
            int nextRouteLane,
            int next2RouteLane,
            out float score,
            out int nextLaneOverride)
        {
            score = -1f;
            nextLaneOverride = nextRouteLane;

            LaneData candLane = Lanes[candLaneIdx];
            if ((candLane.AllowedVehicleMask & myTypeMask) == 0)
                return false;

            if (!ResolveRouteContinuity(candLaneIdx, in candLane, nextRouteLane, next2RouteLane, out nextLaneOverride))
                return false;

            // Compute projected distance on candidate lane
            float norm = curLane.Length > 0.1f ? math.clamp(kin.DistanceAlongLane / curLane.Length, 0f, 0.98f) : 0f;
            float projDist = norm * candLane.Length;

            // MOBIL-style front & rear safety gap check on candidate lane
            byte candSubMask = TrafficGraphQueries.ComputeSubLaneMask(candLane, vType, spec, kin.SubLaneIndex, Profile);
            if (!HasSafeLaneChangeGap(candLaneIdx, projDist, kin.Speed, spec, candSubMask))
                return false;

            score = EvaluateLaneDesirability(candLaneIdx, projDist, kin.Speed, vType, spec, candSubMask);
            return true;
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

        private bool HasSafeLaneChangeGap(int laneIdx, float myDist, float mySpeed, VehicleSpec spec, byte mySubMask)
        {
            int start = LaneVehicleStart[laneIdx];
            int count = LaneVehicleCount[laneIdx];
            float halfLen = spec.Length * 0.5f;

            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry other = SortedLaneVehicles[start + i];
                if ((other.SubLaneMask & mySubMask) == 0) continue;

                float otherHalf = other.Length * 0.5f;
                if (other.DistanceAlongLane >= myDist)
                {
                    float frontGap = (other.DistanceAlongLane - otherHalf) - (myDist + halfLen);
                    float requiredFront = spec.MinGap + math.max(0f, (mySpeed - other.Speed) * 0.9f) + 1.5f;
                    if (frontGap < requiredFront) return false;
                }
                else
                {
                    float rearGap = (myDist - halfLen) - (other.DistanceAlongLane + otherHalf);
                    float requiredRear = spec.MinGap + math.max(0f, (other.Speed - mySpeed) * 1.1f) + 1.5f;
                    if (rearGap < requiredRear) return false;
                }
            }

            return true;
        }

        private float EvaluateLaneDesirability(int laneIdx, float myDist, float mySpeed, VehicleType vType, VehicleSpec spec, byte mySubMask)
        {
            LaneData lane = Lanes[laneIdx];
            LaneTrafficStats stats = LaneStats[laneIdx];

            // Find distance to nearest leader ahead on this lane
            float leaderDist = 50.0f;
            float leaderSpeed = lane.SpeedLimitMps;
            int start = LaneVehicleStart[laneIdx];
            int count = LaneVehicleCount[laneIdx];
            float myFront = myDist + spec.Length * 0.5f;

            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry other = SortedLaneVehicles[start + i];
                if ((other.SubLaneMask & mySubMask) == 0) continue;
                if (other.DistanceAlongLane > myDist + 0.01f)
                {
                    leaderDist = math.max(0.1f, (other.DistanceAlongLane - other.Length * 0.5f) - myFront);
                    leaderSpeed = other.Speed;
                    break;
                }
            }

            float gapScore = math.clamp(leaderDist / 40.0f, 0f, 1f);
            float leaderSpeedScore = math.clamp(leaderSpeed / math.max(1.5f, lane.SpeedLimitMps), 0f, 1f);
            float bias = 0f;
            if (Profile == TrafficProfile.VietnamUrban)
            {
                // Soft Vietnam urban lane preference: motorbikes prefer right lanes, 4-wheel vehicles prefer left lanes
                if (vType == VehicleType.Motorbike && lane.AdjacentRightLaneIndex < 0 && lane.AdjacentLeftLaneIndex >= 0)
                    bias = 0.06f;
                else if (vType != VehicleType.Motorbike && lane.AdjacentLeftLaneIndex < 0 && lane.AdjacentRightLaneIndex >= 0)
                    bias = 0.06f;
            }
            return 0.45f * stats.RelativeMeanSpeed + 0.35f * gapScore + 0.20f * leaderSpeedScore + bias;
        }
    }
}
