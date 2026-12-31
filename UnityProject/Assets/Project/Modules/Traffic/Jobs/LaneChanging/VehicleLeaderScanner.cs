using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Burst-compatible, zero-GC sublane clearance checks, same-lane & next-lane leader scanning,
    /// on-curve target-lane leader scanning, and VietnamUrban right-curb motorbike filtering.
    /// </summary>
    internal static class VehicleLeaderScanner
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsSubLaneClear(
            int myVehicleId,
            int laneIdx,
            float myDist,
            byte targetSubMask,
            float rearMargin,
            float frontMargin,
            in NativeArray<int> laneVehicleStart,
            in NativeArray<int> laneVehicleCount,
            in NativeArray<LaneVehicleEntry> sortedLaneVehicles)
        {
            int start = laneVehicleStart[laneIdx];
            int count = laneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry e = sortedLaneVehicles[start + i];
                if (e.VehicleId == myVehicleId) continue;
                if ((e.SubLaneMask & targetSubMask) == 0) continue;
                float diff = e.DistanceAlongLane - myDist;
                if (diff > -rearMargin && diff < frontMargin)
                    return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void FindLeaderOnLaneAndAhead(
            int myVehicleId,
            int laneIdx,
            float myDist,
            float myLength,
            byte mySubMask,
            int plannedTr,
            int nextLaneIdx,
            in NativeArray<LaneData> lanes,
            in NativeArray<LaneTransition> transitions,
            in NativeArray<int> laneVehicleStart,
            in NativeArray<int> laneVehicleCount,
            in NativeArray<LaneVehicleEntry> sortedLaneVehicles,
            out float gap,
            out float leaderSpeed)
        {
            gap = 60.0f;
            leaderSpeed = 30.0f;
            float myFront = myDist + myLength * 0.5f;

            // 1. Search sorted slice of current lane
            int start = laneVehicleStart[laneIdx];
            int count = laneVehicleCount[laneIdx];
            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry e = sortedLaneVehicles[start + i];
                if (e.VehicleId == myVehicleId) continue;
                if (e.DistanceAlongLane <= myDist) continue;
                if ((e.SubLaneMask & mySubMask) == 0) continue;

                float g = (e.DistanceAlongLane - e.Length * 0.5f) - myFront;
                gap = math.max(0.05f, g);
                leaderSpeed = e.Speed;
                return;
            }

            // 2. No leader on current lane -> peek into next lane across planned transition (up to 60m)
            if (plannedTr >= 0 && nextLaneIdx >= 0 && nextLaneIdx < laneVehicleCount.Length)
            {
                float distToNextLaneEntry = (lanes[laneIdx].Length - myFront) + transitions[plannedTr].CurveLength;
                if (distToNextLaneEntry < 55.0f)
                {
                    int nStart = laneVehicleStart[nextLaneIdx];
                    int nCount = laneVehicleCount[nextLaneIdx];
                    for (int i = 0; i < nCount; i++)
                    {
                        LaneVehicleEntry e = sortedLaneVehicles[nStart + i];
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void FindLeaderOnTargetLaneFromCurve(
            int toLaneIdx,
            float distRemainingOnCurve,
            float myLength,
            byte targetSubMask,
            float defaultLeaderSpeed,
            in NativeArray<int> laneVehicleStart,
            in NativeArray<int> laneVehicleCount,
            in NativeArray<LaneVehicleEntry> sortedLaneVehicles,
            out float gapToLeader,
            out float leaderSpeed)
        {
            gapToLeader = 60.0f;
            leaderSpeed = defaultLeaderSpeed;

            if (toLaneIdx >= 0 && toLaneIdx < laneVehicleCount.Length)
            {
                int start = laneVehicleStart[toLaneIdx];
                int count = laneVehicleCount[toLaneIdx];
                for (int i = 0; i < count; i++)
                {
                    LaneVehicleEntry e = sortedLaneVehicles[start + i];
                    if ((e.SubLaneMask & targetSubMask) == 0) continue;
                    gapToLeader = math.max(0.1f, distRemainingOnCurve + (e.DistanceAlongLane - e.Length * 0.5f) - myLength * 0.5f);
                    leaderSpeed = e.Speed;
                    break;
                }
            }
        }

        /// <summary>
        /// VietnamUrban right-side motorbike filtering: if stuck behind a slow/stopped vehicle on a wide lane (>=3.35m),
        /// shifts smoothly into right curb sub-lane 2 (0b100) when clear and refreshes leader clearance.
        /// Otherwise updates TargetLateralOffset for the current sub-lane.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryApplyRightCurbFiltering(
            int vehicleId,
            int laneIdx,
            in LaneData lane,
            VehicleType vType,
            in VehicleSpec spec,
            TrafficProfile profile,
            float desiredSpeed,
            int plannedTr,
            int nextLaneIdx,
            in NativeArray<LaneData> lanes,
            in NativeArray<LaneTransition> transitions,
            in NativeArray<int> laneVehicleStart,
            in NativeArray<int> laneVehicleCount,
            in NativeArray<LaneVehicleEntry> sortedLaneVehicles,
            ref VehicleKinematics kin,
            ref byte mySubMask,
            ref float gapToLeader,
            ref float leaderSpeed)
        {
            if (profile == TrafficProfile.VietnamUrban &&
                vType == VehicleType.Motorbike &&
                lane.AllowsRightFiltering &&
                kin.SubLaneIndex != 2 &&
                gapToLeader < 10.0f &&
                leaderSpeed < desiredSpeed * 0.65f &&
                IsSubLaneClear(
                    vehicleId, laneIdx, kin.DistanceAlongLane, 0b100, rearMargin: 3.0f, frontMargin: 8.0f,
                    in laneVehicleStart, in laneVehicleCount, in sortedLaneVehicles))
            {
                kin.SubLaneIndex = 2;
                kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, 2, profile);
                mySubMask = 0b100;
                FindLeaderOnLaneAndAhead(
                    vehicleId, laneIdx, kin.DistanceAlongLane, spec.Length, mySubMask,
                    plannedTr, nextLaneIdx, in lanes, in transitions,
                    in laneVehicleStart, in laneVehicleCount, in sortedLaneVehicles,
                    out gapToLeader, out leaderSpeed);
                return true;
            }

            kin.TargetLateralOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, kin.SubLaneIndex, profile);
            return false;
        }
    }
}
