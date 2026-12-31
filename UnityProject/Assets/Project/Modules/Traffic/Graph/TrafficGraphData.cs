using System;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Unmanaged lane descriptor stored in flat NativeArray for Burst Jobs.
    /// </summary>
    public struct LaneData
    {
        public int LaneIndex;
        public int SegmentIndex;
        public long ParentSegmentId;
        public ulong OsmWayId;
        public int RelativeLaneIndex;
        public int TravelDirection;         // +1 forward, -1 backward
        public float Width;
        public float Length;
        public float SpeedLimitMps;
        public uint TurnMask;

        public float3 EntryPosition;
        public float3 ExitPosition;
        public float3 EntryForward;
        public float3 ExitForward;

        public int DownstreamJunctionIndex; // -1 if none
        public int UpstreamJunctionIndex;   // -1 if none
        public int AdjacentLeftLaneIndex;   // Same-direction lane on same segment to the left (-1 if none)
        public int AdjacentRightLaneIndex;  // Same-direction lane on same segment to the right (-1 if none)

        public int CenterlineStart;
        public int CenterlineCount;
        public int TransitionStart;
        public int TransitionCount;

        public byte ApproachGroup;          // Signal phase group at downstream junction (0..3)
        public byte AllowedVehicleMask;     // VehicleTypeMask
        public byte Flags;                  // LaneFlags
        public sbyte Layer;
        internal byte DemandTier;           // 0..3; each tier doubles demand per lane/feasible slot.
        internal int DemandWeight => 1 << DemandTier;

        public int SubLaneCount => Width >= 3.20f ? 3 : (Width >= 2.40f ? 2 : 1);
        public bool AllowsSubLane => Width >= 2.40f;
        public bool AllowsRightFiltering => Width >= 3.35f;
    }

    /// <summary>
    /// Precomputed legal connection from an incoming lane to an outgoing lane across a junction.
    /// Analogous to TM:PE RoutingManager LaneTransitionData, enriched with Bezier curve & conflict mask.
    /// </summary>
    public struct LaneTransition
    {
        public int TransitionIndex;
        public int FromLaneIndex;
        public int ToLaneIndex;
        public int JunctionIndex;
        public int LocalJunctionTransitionIndex; // 0..63 index within the junction for ConflictMask
        public byte TurnType;                    // TurnKind
        public byte ApproachGroup;               // 0..3 matching incoming lane
        public byte PriorityRank;                // 3 = Roundabout circulating, 2 = Main/Straight, 1 = Turn, 0 = Yield/Stop
        public int CurvePointStart;
        public int CurvePointCount;
        public float CurveLength;
        public ulong ConflictMask;               // Bit i set => conflicts with local transition i at same junction
    }

    /// <summary>
    /// Unmanaged junction descriptor with signal phase grouping metadata.
    /// </summary>
    public struct JunctionData
    {
        public int JunctionIndex;
        public ulong JunctionId;
        public ulong OsmNodeId;
        public float3 Position;
        public sbyte Layer;
        public byte ControlType;        // TrafficControlKind
        public float SignalCycleTime;
        public int SignalIndex;         // Index into JunctionLights (-1 if not signaled)
        public int PhaseCount;          // Number of approach groups (1..4)
        public int TransitionStart;
        public int TransitionCount;
        public int IncomingLaneStart;
        public int IncomingLaneCount;
        public int NearbyJunctionIndex; // Closest same-layer junction within 16m (-1 if none)

        public TrafficControlKind ControlKind => (TrafficControlKind)ControlType;
    }

    /// <summary>
    /// Per-lane real-time traffic measurement data (TM:PE TrafficMeasurementManager equivalent).
    /// </summary>
    public struct LaneTrafficStats
    {
        public float RelativeMeanSpeed; // 0..1 smoothed EMA of (avgSpeed / speedLimit)
        public float OccupiedLength;    // Sum of vehicle lengths currently on lane
        public float TailClearance;     // Free space from lane entry (dist=0) to rearmost vehicle's back bumper
        public int VehicleCount;
        public int WaitingCount;        // Vehicles nearly stopped within stop zone
        public int FlowCount;           // Vehicles actively moving through green stop zone
    }

    /// <summary>
    /// Live signal state for one signaled junction.
    /// </summary>
    public struct JunctionLightState
    {
        public int JunctionIndex;
        public int ActivePhase;         // 0 .. PhaseCount - 1
        public int PhaseCount;
        public byte CurrentColor;       // SignalColor (Green, Yellow, AllRed)
        public float PhaseElapsed;
        public float MinGreenTime;
        public float MaxGreenTime;
        public float YellowTime;
        public float AllRedTime;
        public float WaitFlowBalance;
        public float LastGreenFlow;
        public float LastRedWait;
    }

    /// <summary>
    /// Unmanaged container holding the immutable precomputed road & routing graph.
    /// Must be disposed when simulation resets or shuts down.
    /// </summary>
    public sealed class TrafficGraphData : IDisposable
    {
        public double OriginLatitude;
        public double OriginLongitude;
        public double OriginElevation;
        public float ScaleCorrection;
        public float3 BoundsMin;
        public float3 BoundsMax;
        public float MaxNetworkSpeedMps;

        public NativeArray<LaneData> Lanes;
        public NativeArray<float3> LaneCenterlinePoints;
        public NativeArray<float> LaneCenterlineCumDist;

        public NativeArray<LaneTransition> Transitions;
        public NativeArray<float3> TransitionCurvePoints;
        public NativeArray<float> TransitionCurveCumDist;

        public NativeArray<JunctionData> Junctions;
        public NativeArray<int> JunctionIncomingLanes;
        public NativeArray<int> JunctionTransitionIndices;

        public NativeArray<int> BoundaryEntryLanes;
        public NativeArray<int> BoundaryExitLanes;
        public NativeArray<int> DrivableLanes;
        public NativeArray<int> CoreDrivableLanes;

        public int SignaledJunctionCount;
        public int SegmentCount;

        public bool IsCreated => Lanes.IsCreated;

        public void Dispose()
        {
            if (Lanes.IsCreated) Lanes.Dispose();
            if (LaneCenterlinePoints.IsCreated) LaneCenterlinePoints.Dispose();
            if (LaneCenterlineCumDist.IsCreated) LaneCenterlineCumDist.Dispose();
            if (Transitions.IsCreated) Transitions.Dispose();
            if (TransitionCurvePoints.IsCreated) TransitionCurvePoints.Dispose();
            if (TransitionCurveCumDist.IsCreated) TransitionCurveCumDist.Dispose();
            if (Junctions.IsCreated) Junctions.Dispose();
            if (JunctionIncomingLanes.IsCreated) JunctionIncomingLanes.Dispose();
            if (JunctionTransitionIndices.IsCreated) JunctionTransitionIndices.Dispose();
            if (BoundaryEntryLanes.IsCreated) BoundaryEntryLanes.Dispose();
            if (BoundaryExitLanes.IsCreated) BoundaryExitLanes.Dispose();
            if (DrivableLanes.IsCreated) DrivableLanes.Dispose();
            if (CoreDrivableLanes.IsCreated) CoreDrivableLanes.Dispose();
        }
    }

    /// <summary>
    /// Burst-compatible static geometry & graph query helpers.
    /// </summary>
    public static class TrafficGraphQueries
    {
        public static void EvaluatePolyline(
            in NativeArray<float3> points,
            in NativeArray<float> cumDist,
            int start,
            int count,
            float distance,
            float3 fallbackPos,
            float3 fallbackFwd,
            out float3 position,
            out float3 forward)
        {
            if (count <= 0)
            {
                position = fallbackPos;
                forward = fallbackFwd;
                return;
            }
            if (count == 1)
            {
                position = points[start];
                forward = fallbackFwd;
                return;
            }

            float totalLen = cumDist[start + count - 1];
            float d = math.clamp(distance, 0f, totalLen);

            // Binary search for segment containing d
            int lo = 0;
            int hi = count - 2;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (cumDist[start + mid] <= d)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            int idx = start + lo;
            float3 p0 = points[idx];
            float3 p1 = points[idx + 1];
            float d0 = cumDist[idx];
            float d1 = cumDist[idx + 1];
            float segLen = d1 - d0;
            float t = segLen > 0.0001f ? math.clamp((d - d0) / segLen, 0f, 1f) : 0f;

            position = math.lerp(p0, p1, t);
            float3 dir = p1 - p0;
            float lenSq = math.lengthsq(dir);
            forward = lenSq > 1e-6f ? dir * math.rsqrt(lenSq) : fallbackFwd;
        }

        public static int FindTransitionIndex(
            in NativeArray<LaneData> lanes,
            in NativeArray<LaneTransition> transitions,
            int fromLaneIndex,
            int toLaneIndex)
        {
            if (fromLaneIndex < 0 || fromLaneIndex >= lanes.Length || toLaneIndex < 0)
                return -1;

            LaneData lane = lanes[fromLaneIndex];
            int end = lane.TransitionStart + lane.TransitionCount;
            for (int i = lane.TransitionStart; i < end; i++)
            {
                if (transitions[i].ToLaneIndex == toLaneIndex)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Computes lateral offset (meters, right-positive) for a vehicle sub-lane.
        /// - Motorbike: 3 sub-lanes (-0.32W / 0 / +0.34W) on >=3.20m lanes, 2 sub-lanes (-0.24W / +0.24W) on 2.40..3.20m.
        /// - Car (VietnamUrban on >=3.35m lanes): shifted slightly left (-0.12W) leaving right curb sub-lane 2 open for filtering.
        /// - Truck / Bus: centered (0.0m).
        /// </summary>
        public static float ComputeSubLaneOffset(
            LaneData lane,
            VehicleType type,
            VehicleSpec spec,
            byte subLaneIndex,
            TrafficProfile profile = TrafficProfile.VietnamUrban)
        {
            float offset = 0f;
            if (spec.CanUseSubLane != 0)
            {
                int subCount = lane.SubLaneCount;
                if (subCount >= 3)
                {
                    int idx = subLaneIndex % 3;
                    if (idx == 0) offset = -math.min(1.18f, lane.Width * 0.32f);
                    else if (idx == 1) offset = 0f;
                    else offset = math.min(1.22f, lane.Width * 0.34f);
                }
                else if (subCount == 2)
                {
                    float halfOffset = math.min(0.80f, lane.Width * 0.24f);
                    offset = (subLaneIndex & 1) == 0 ? -halfOffset : halfOffset;
                }
            }
            else if (profile == TrafficProfile.VietnamUrban && type == VehicleType.Car && lane.AllowsRightFiltering)
            {
                offset = -math.min(0.45f, lane.Width * 0.12f);
            }

            if (offset > 0f && lane.AdjacentRightLaneIndex < 0)
            {
                float maxCurbOffset = math.max(0f, lane.Width * 0.5f - spec.Width * 0.5f - 0.35f);
                offset = math.min(offset, maxCurbOffset);
            }

            return offset;
        }

        /// <summary>
        /// Sub-lane occupancy bitmask (3 bits: 0b001 left, 0b010 center, 0b100 right):
        /// - Motorbike on >=3.2m: 0b001 / 0b010 / 0b100; on 2.4..3.2m: 0b001 / 0b010.
        /// - Car (VietnamUrban on >=3.35m): 0b011 (occupies left + center, allowing motorbike right-filtering in 0b100).
        /// - Truck / Bus / Narrow Car: 0b111 (occupies entire lane).
        /// </summary>
        public static byte ComputeSubLaneMask(
            LaneData lane,
            VehicleType type,
            VehicleSpec spec,
            byte subLaneIndex,
            TrafficProfile profile = TrafficProfile.VietnamUrban)
        {
            if (spec.CanUseSubLane != 0)
            {
                int subCount = lane.SubLaneCount;
                if (subCount >= 3)
                {
                    return (byte)(1 << (subLaneIndex % 3));
                }
                if (subCount == 2)
                {
                    return (byte)(1 << (subLaneIndex & 1));
                }
                return 0b111;
            }

            if (profile == TrafficProfile.VietnamUrban && type == VehicleType.Car && lane.AllowsRightFiltering)
            {
                return 0b011;
            }

            return 0b111;
        }

        /// <summary>
        /// Returns the live signal color for a given approach group at a signaled junction.
        /// </summary>
        public static SignalColor GetSignalColorForApproach(in JunctionLightState light, byte approachGroup)
        {
            if (light.PhaseCount <= 1) return SignalColor.Green;
            int group = approachGroup % light.PhaseCount;
            if (group != light.ActivePhase) return SignalColor.Red;
            return (SignalColor)light.CurrentColor;
        }
    }
}
