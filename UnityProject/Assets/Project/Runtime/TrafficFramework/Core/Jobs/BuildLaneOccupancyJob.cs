using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Stage 1 (Burst):
    /// 1. Builds per-lane sorted vehicle lists (SortedLaneVehicles) for O(1) car-following & gap checks.
    /// 2. Updates TM:PE-style LaneTrafficStats (EMA RelativeMeanSpeed, TailClearance, Flow/Wait counts).
    /// 3. Populates per-junction active/approaching vehicle lists for priority/conflict checks.
    /// </summary>
    [BurstCompile]
    public struct BuildLaneOccupancyJob : IJob
    {
        public int VehicleCapacity;
        public float DeltaTime;
        public TrafficProfile Profile;

        [ReadOnly] public NativeArray<LaneData> Lanes;
        [ReadOnly] public NativeArray<LaneTransition> Transitions;
        [ReadOnly] public NativeArray<JunctionData> Junctions;

        [ReadOnly] public NativeArray<byte> Active;
        [ReadOnly] public NativeArray<VehicleType> Types;
        [ReadOnly] public NativeArray<VehicleKinematics> Kinematics;
        [ReadOnly] public NativeArray<VehicleBehaviorState> Behavior;

        public NativeArray<int> LaneVehicleStart;
        public NativeArray<int> LaneVehicleCount;
        public NativeArray<LaneVehicleEntry> SortedLaneVehicles;
        public NativeArray<LaneTrafficStats> LaneStats;

        public NativeArray<int> JunctionVehicleCount;
        public NativeArray<JunctionVehicleEntry> JunctionVehicles;

        public NativeArray<int> SpatialCellHead;
        public NativeArray<int> SpatialVehicleNext;
        public NativeArray<SpatialVehicleEntry> SpatialEntries;

        public void Execute()
        {
            int laneCount = Lanes.Length;
            int juncCount = Junctions.Length;

            // 1. Reset counts
            for (int l = 0; l < laneCount; l++)
            {
                LaneVehicleCount[l] = 0;
            }
            for (int j = 0; j < juncCount; j++)
            {
                JunctionVehicleCount[j] = 0;
            }
            for (int c = 0; c < SpatialCellHead.Length; c++)
            {
                SpatialCellHead[c] = -1;
            }

            // 2. Pass 1: Count vehicles per lane, register junction occupants/approachers & populate 2D spatial hash grid
            for (int v = 0; v < VehicleCapacity; v++)
            {
                if (Active[v] == 0)
                {
                    SpatialVehicleNext[v] = -1;
                    continue;
                }

                VehicleKinematics kin = Kinematics[v];
                VehicleBehaviorState beh = Behavior[v];
                VehicleSpec spec = VehicleSpec.Get(Types[v], Profile);

                float2 posXZ = kin.Position.xz;
                float2 fwdXZ = math.normalizesafe(kin.Forward.xz, new float2(0f, 1f));
                byte insideJunc = (byte)(kin.TransitionIndex >= 0 && kin.TransitionIndex < Transitions.Length ? 1 : 0);
                SpatialEntries[v] = new SpatialVehicleEntry
                {
                    VehicleId = v,
                    LaneIndex = kin.LaneIndex,
                    PosXZ = posXZ,
                    FwdXZ = fwdXZ,
                    HalfLength = spec.Length * 0.5f,
                    HalfWidth = spec.Width * 0.5f,
                    Speed = kin.Speed,
                    IsInsideJunction = insideJunc
                };
                int bucket = SpatialHitboxGrid.HashCell(SpatialHitboxGrid.CellCoord(posXZ.x), SpatialHitboxGrid.CellCoord(posXZ.y));
                SpatialVehicleNext[v] = SpatialCellHead[bucket];
                SpatialCellHead[bucket] = v;

                if (kin.TransitionIndex >= 0 && kin.TransitionIndex < Transitions.Length)
                {
                    // Vehicle is currently traversing a junction Bezier curve
                    LaneTransition tr = Transitions[kin.TransitionIndex];
                    int jIdx = tr.JunctionIndex;
                    if (jIdx >= 0 && jIdx < juncCount)
                    {
                        int curCount = JunctionVehicleCount[jIdx];
                        if (curCount < TrafficSimulationState.MaxJunctionTrackedVehicles)
                        {
                            int slot = jIdx * TrafficSimulationState.MaxJunctionTrackedVehicles + curCount;
                            JunctionVehicles[slot] = new JunctionVehicleEntry
                            {
                                VehicleId = v,
                                TransitionIndex = kin.TransitionIndex,
                                LocalTransitionIndex = tr.LocalJunctionTransitionIndex,
                                PriorityRank = tr.PriorityRank,
                                IsInsideJunction = 1,
                                EtaSeconds = 0f
                            };
                            JunctionVehicleCount[jIdx] = curCount + 1;
                        }
                    }
                    continue;
                }

                int laneIdx = kin.LaneIndex;
                if (laneIdx >= 0 && laneIdx < laneCount)
                {
                    LaneVehicleCount[laneIdx] = LaneVehicleCount[laneIdx] + 1;

                    // Register vehicles approaching downstream junction within 28m for priority/conflict resolution
                    LaneData lane = Lanes[laneIdx];
                    float distToEnd = math.max(0f, lane.Length - kin.DistanceAlongLane);
                    int plannedTr = beh.PlannedTransitionIndex;
                    if (distToEnd <= 28.0f && plannedTr >= 0 && plannedTr < Transitions.Length)
                    {
                        LaneTransition tr = Transitions[plannedTr];
                        int jIdx = tr.JunctionIndex;
                        if (jIdx >= 0 && jIdx < juncCount)
                        {
                            int curCount = JunctionVehicleCount[jIdx];
                            if (curCount < TrafficSimulationState.MaxJunctionTrackedVehicles)
                            {
                                float eta = kin.Speed > 0.5f ? (distToEnd / kin.Speed) : (distToEnd <= 6.0f ? 1.5f : 10.0f);
                                int slot = jIdx * TrafficSimulationState.MaxJunctionTrackedVehicles + curCount;
                                JunctionVehicles[slot] = new JunctionVehicleEntry
                                {
                                    VehicleId = v,
                                    TransitionIndex = plannedTr,
                                    LocalTransitionIndex = tr.LocalJunctionTransitionIndex,
                                    PriorityRank = tr.PriorityRank,
                                    IsInsideJunction = 0,
                                    EtaSeconds = eta
                                };
                                JunctionVehicleCount[jIdx] = curCount + 1;
                            }
                        }
                    }
                }
            }

            // 3. Prefix sum into LaneVehicleStart
            int running = 0;
            for (int l = 0; l < laneCount; l++)
            {
                LaneVehicleStart[l] = running;
                running += LaneVehicleCount[l];
                LaneVehicleCount[l] = 0; // Reuse as write cursor
            }

            // 4. Scatter on-lane vehicles into SortedLaneVehicles
            for (int v = 0; v < VehicleCapacity; v++)
            {
                if (Active[v] == 0) continue;

                VehicleKinematics kin = Kinematics[v];
                if (kin.TransitionIndex >= 0) continue;

                int laneIdx = kin.LaneIndex;
                if (laneIdx < 0 || laneIdx >= laneCount) continue;

                LaneData lane = Lanes[laneIdx];
                VehicleType vType = Types[v];
                VehicleSpec spec = VehicleSpec.Get(vType, Profile);
                byte subMask = TrafficGraphQueries.ComputeSubLaneMask(lane, vType, spec, kin.SubLaneIndex, Profile);

                int offset = LaneVehicleStart[laneIdx] + LaneVehicleCount[laneIdx];
                SortedLaneVehicles[offset] = new LaneVehicleEntry
                {
                    VehicleId = v,
                    DistanceAlongLane = kin.DistanceAlongLane,
                    Speed = kin.Speed,
                    Length = spec.Length,
                    SubLaneMask = subMask
                };
                LaneVehicleCount[laneIdx] = LaneVehicleCount[laneIdx] + 1;
            }

            // 5. Sort each lane slice by DistanceAlongLane (ascending) and compute LaneTrafficStats
            float emaAlpha = math.clamp(DeltaTime * 0.65f, 0.02f, 0.25f);

            for (int l = 0; l < laneCount; l++)
            {
                int start = LaneVehicleStart[l];
                int count = LaneVehicleCount[l];
                LaneData lane = Lanes[l];
                LaneTrafficStats prevStats = LaneStats[l];

                if (count == 0)
                {
                    // Decay smoothly back toward free-flow relative speed = 1.0
                    float relSpeed = math.lerp(prevStats.RelativeMeanSpeed, 1.0f, emaAlpha * 0.5f);
                    LaneStats[l] = new LaneTrafficStats
                    {
                        RelativeMeanSpeed = math.clamp(relSpeed, 0.05f, 1.0f),
                        OccupiedLength = 0f,
                        TailClearance = lane.Length,
                        VehicleCount = 0,
                        WaitingCount = 0,
                        FlowCount = 0
                    };
                    continue;
                }

                // Insertion sort (optimal for small per-lane slices)
                for (int i = 1; i < count; i++)
                {
                    LaneVehicleEntry key = SortedLaneVehicles[start + i];
                    int j = i - 1;
                    while (j >= 0 && SortedLaneVehicles[start + j].DistanceAlongLane > key.DistanceAlongLane)
                    {
                        SortedLaneVehicles[start + j + 1] = SortedLaneVehicles[start + j];
                        j--;
                    }
                    SortedLaneVehicles[start + j + 1] = key;
                }

                float sumSpeed = 0f;
                float occLen = 0f;
                int waiting = 0;
                int flowing = 0;
                float stopZoneStart = math.max(0f, lane.Length - 45.0f);

                for (int i = 0; i < count; i++)
                {
                    LaneVehicleEntry e = SortedLaneVehicles[start + i];
                    sumSpeed += e.Speed;
                    occLen += e.Length;

                    if (e.DistanceAlongLane >= stopZoneStart)
                    {
                        if (e.Speed < 1.2f)
                            waiting++;
                        else
                            flowing++;
                    }
                }

                LaneVehicleEntry rearmost = SortedLaneVehicles[start];
                float tailClearance = math.max(0f, rearmost.DistanceAlongLane - rearmost.Length * 0.5f);

                float avgSpeed = sumSpeed / count;
                float speedLimit = math.max(1.5f, lane.SpeedLimitMps);
                float instantRel = math.clamp(avgSpeed / speedLimit, 0.05f, 1.0f);
                float smoothRel = math.lerp(prevStats.RelativeMeanSpeed, instantRel, emaAlpha);

                LaneStats[l] = new LaneTrafficStats
                {
                    RelativeMeanSpeed = math.clamp(smoothRel, 0.05f, 1.0f),
                    OccupiedLength = occLen,
                    TailClearance = tailClearance,
                    VehicleCount = count,
                    WaitingCount = waiting,
                    FlowCount = flowing
                };
            }
        }
    }
}
