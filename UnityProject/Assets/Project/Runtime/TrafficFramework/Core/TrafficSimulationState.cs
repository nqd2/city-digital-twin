using System;
using Project.Traffic.Framework.Meso;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Per-vehicle kinematic state stored in SoA NativeArray.
    /// </summary>
    public struct VehicleKinematics
    {
        public float Speed;                 // m/s
        public float Acceleration;          // m/s^2
        public int LaneIndex;               // Current lane index
        public float DistanceAlongLane;     // Meters from lane entry (0 .. lane.Length)
        public int TransitionIndex;         // >= 0 while traversing junction Bezier curve, -1 when on lane
        public float DistanceAlongCurve;    // Meters along active transition curve
        public byte SubLaneIndex;           // 0..2 for motorbikes on wide lanes
        public float LateralOffset;         // Current smooth lateral offset (meters)
        public float TargetLateralOffset;   // Target lateral offset (sublane / lane change)
        public float3 Position;             // World position
        public float3 Forward;              // Normalized world forward
    }

    /// <summary>
    /// Per-vehicle behavioral & junction transit state (TM:PE-inspired).
    /// </summary>
    public struct VehicleBehaviorState
    {
        public uint TripId;                 // Unique per-trip ID to distinguish slot reuse from teleports
        public byte TransitState;           // VehicleTransitState
        public byte RecklessFlag;           // 1 = aggressive driver (higher speed, tighter gap)
        public byte ReachedDestination;     // 1 = completed trip, ready for recycle
        public byte NeedsReroute;           // 1 = waiting for A* route assignment
        public float SpeedPreference;       // Personal driving style multiplier (0.85 .. 1.15)
        public float CooperationWillingness; // Deterministic per-trip cooperation trait [0..1]
        public float WaitTimer;             // Continuous time spent stopped (s)
        public float BlockTimer;            // Continuous time blocked at junction (s)
        public float LaneChangeCooldown;    // Time remaining before next DLS evaluation (s)
        public float ColorTint;             // Per-vehicle subtle brightness variation (0.8 .. 1.15)
        public int PlannedTransitionIndex;  // Next transition index across downstream junction (-1 if none)
    }

    /// <summary>
    /// Per-vehicle route slice header indexing into TrafficSimulationState.RouteLaneBuffer.
    /// </summary>
    public struct VehicleRouteHeader
    {
        public int CurrentStep;             // Current index in [0 .. RouteLength - 1]
        public int RouteLength;             // Number of lanes in route (0 = no route)
        public int DestinationLaneIndex;
    }

    /// <summary>
    /// Entry in the per-lane sorted vehicle table used for O(1) car-following & gap checks.
    /// </summary>
    public struct LaneVehicleEntry : IComparable<LaneVehicleEntry>
    {
        public int VehicleId;
        public float DistanceAlongLane;
        public float Speed;
        public float Length;
        public byte SubLaneMask;

        public int CompareTo(LaneVehicleEntry other)
        {
            return DistanceAlongLane.CompareTo(other.DistanceAlongLane);
        }
    }

    /// <summary>
    /// Entry representing a vehicle currently inside or immediately entering a junction.
    /// Used by priority/conflict checks in VehicleMicroSimJob.
    /// </summary>
    public struct JunctionVehicleEntry
    {
        public int VehicleId;
        public int TransitionIndex;
        public int LocalTransitionIndex;
        public byte PriorityRank;
        public byte IsInsideJunction;       // 1 = TraversingJunction, 0 = ApproachingJunction
        public float EtaSeconds;            // Estimated time to reach junction conflict point
    }

    /// <summary>
    /// Unmanaged Struct-of-Arrays (SoA) simulation state container.
    /// All NativeArrays are preallocated with fixed capacity to guarantee 0 B GC alloc per simulation step.
    /// </summary>
    public sealed class TrafficSimulationState : IDisposable
    {
        public const int MaxRouteLength = 64;
        public const int MaxJunctionTrackedVehicles = 16;

        public int Capacity { get; private set; }
        public int LaneCount { get; private set; }
        public int JunctionCount { get; private set; }
        public int SignaledJunctionCount { get; private set; }

        // Vehicle SoA buffers
        public NativeArray<byte> Active;
        public NativeArray<VehicleType> Types;
        public NativeArray<VehicleKinematics> Kinematics;
        public NativeArray<VehicleBehaviorState> Behavior;
        public NativeArray<VehicleRouteHeader> RouteHeaders;
        public NativeArray<int> RouteLaneBuffer; // Length = Capacity * MaxRouteLength

        // External decision-provider control overrides & cadence cooldowns (Stage 2.5 -> Stage 3 & 4)
        public NativeArray<VehicleControlOverride> ControlOverrides;
        public NativeArray<float> DecisionCooldowns;

        // Per-lane ordered occupancy & traffic telemetry
        public NativeArray<int> LaneVehicleStart;
        public NativeArray<int> LaneVehicleCount;
        public NativeArray<LaneVehicleEntry> SortedLaneVehicles;
        public NativeArray<LaneTrafficStats> LaneStats;

        // Per-junction active/approaching vehicle list for conflict checks
        public NativeArray<int> JunctionVehicleCount; // Length = JunctionCount
        public NativeArray<JunctionVehicleEntry> JunctionVehicles; // Length = JunctionCount * MaxJunctionTrackedVehicles

        // 2D Spatial Hash Grid for race-free Burst OBB hitbox checks (Length = TableSize / Capacity)
        public NativeArray<int> SpatialCellHead;
        public NativeArray<int> SpatialVehicleNext;
        public NativeArray<SpatialVehicleEntry> SpatialEntries;

        // Signaled junction state
        public NativeArray<JunctionLightState> JunctionLights;

        // Exact stop-line exit events (populated only when meso coordination is enabled)
        public NativeQueue<StopLineCrossEvent> StopLineEvents;

        // Render output buffers (populated by Burst job, read by TrafficVisualRenderer)
        public NativeArray<float4x4> InstanceMatrices;
        public NativeArray<float4> InstanceColors;
        public NativeArray<byte> InstanceVisible;

        public bool IsCreated => Active.IsCreated;

        public TrafficSimulationState(TrafficGraphData graph, TrafficConfig config, int capacity, Allocator allocator = Allocator.Persistent)
        {
            Capacity = math.max(16, capacity);
            LaneCount = graph.Lanes.Length;
            JunctionCount = graph.Junctions.Length;
            SignaledJunctionCount = graph.SignaledJunctionCount;

            Active = new NativeArray<byte>(Capacity, allocator);
            Types = new NativeArray<VehicleType>(Capacity, allocator);
            Kinematics = new NativeArray<VehicleKinematics>(Capacity, allocator);
            Behavior = new NativeArray<VehicleBehaviorState>(Capacity, allocator);
            RouteHeaders = new NativeArray<VehicleRouteHeader>(Capacity, allocator);
            RouteLaneBuffer = new NativeArray<int>(Capacity * MaxRouteLength, allocator);

            ControlOverrides = new NativeArray<VehicleControlOverride>(Capacity, allocator);
            DecisionCooldowns = new NativeArray<float>(Capacity, allocator);
            for (int i = 0; i < Capacity; i++)
            {
                ControlOverrides[i] = VehicleControlOverride.None;
                DecisionCooldowns[i] = 0f;
            }

            LaneVehicleStart = new NativeArray<int>(math.max(1, LaneCount), allocator);
            LaneVehicleCount = new NativeArray<int>(math.max(1, LaneCount), allocator);
            SortedLaneVehicles = new NativeArray<LaneVehicleEntry>(Capacity, allocator);
            LaneStats = new NativeArray<LaneTrafficStats>(math.max(1, LaneCount), allocator);

            for (int i = 0; i < LaneCount; i++)
            {
                LaneStats[i] = new LaneTrafficStats
                {
                    RelativeMeanSpeed = 1.0f,
                    OccupiedLength = 0f,
                    TailClearance = graph.Lanes[i].Length,
                    VehicleCount = 0,
                    WaitingCount = 0,
                    FlowCount = 0
                };
            }

            JunctionVehicleCount = new NativeArray<int>(math.max(1, JunctionCount), allocator);
            JunctionVehicles = new NativeArray<JunctionVehicleEntry>(math.max(1, JunctionCount) * MaxJunctionTrackedVehicles, allocator);

            SpatialCellHead = new NativeArray<int>(SpatialHitboxGrid.TableSize, allocator);
            SpatialVehicleNext = new NativeArray<int>(Capacity, allocator);
            SpatialEntries = new NativeArray<SpatialVehicleEntry>(Capacity, allocator);
            for (int c = 0; c < SpatialHitboxGrid.TableSize; c++) SpatialCellHead[c] = -1;
            for (int i = 0; i < Capacity; i++) SpatialVehicleNext[i] = -1;

            JunctionLights = new NativeArray<JunctionLightState>(math.max(1, SignaledJunctionCount), allocator);
            InitializeLights(graph, config);

            StopLineEvents = new NativeQueue<StopLineCrossEvent>(allocator);

            InstanceMatrices = new NativeArray<float4x4>(Capacity, allocator);
            InstanceColors = new NativeArray<float4>(Capacity, allocator);
            InstanceVisible = new NativeArray<byte>(Capacity, allocator);
        }

        private void InitializeLights(TrafficGraphData graph, TrafficConfig config)
        {
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0 || jd.SignalIndex >= SignaledJunctionCount)
                    continue;

                float phaseMin = math.max(3f, config.MinGreenTime);
                float phaseMax = math.max(phaseMin + 2f, config.MaxGreenTime);
                // Stagger initial elapsed slightly by junction index for natural green wave variety
                float stagger = (j * 2.3f) % phaseMin;

                JunctionLights[jd.SignalIndex] = new JunctionLightState
                {
                    JunctionIndex = j,
                    ActivePhase = j % math.max(1, jd.PhaseCount),
                    PhaseCount = math.max(1, jd.PhaseCount),
                    CurrentColor = (byte)SignalColor.Green,
                    PhaseElapsed = stagger,
                    MinGreenTime = phaseMin,
                    MaxGreenTime = phaseMax,
                    YellowTime = math.max(1.0f, config.YellowTime),
                    AllRedTime = math.max(0.3f, config.AllRedTime),
                    WaitFlowBalance = math.max(0.1f, config.AdaptiveWaitFlowBalance),
                    LastGreenFlow = 0f,
                    LastRedWait = 0f
                };
            }
        }

        public void Dispose()
        {
            if (Active.IsCreated) Active.Dispose();
            if (Types.IsCreated) Types.Dispose();
            if (Kinematics.IsCreated) Kinematics.Dispose();
            if (Behavior.IsCreated) Behavior.Dispose();
            if (RouteHeaders.IsCreated) RouteHeaders.Dispose();
            if (RouteLaneBuffer.IsCreated) RouteLaneBuffer.Dispose();
            if (ControlOverrides.IsCreated) ControlOverrides.Dispose();
            if (DecisionCooldowns.IsCreated) DecisionCooldowns.Dispose();
            if (LaneVehicleStart.IsCreated) LaneVehicleStart.Dispose();
            if (LaneVehicleCount.IsCreated) LaneVehicleCount.Dispose();
            if (SortedLaneVehicles.IsCreated) SortedLaneVehicles.Dispose();
            if (LaneStats.IsCreated) LaneStats.Dispose();
            if (JunctionVehicleCount.IsCreated) JunctionVehicleCount.Dispose();
            if (JunctionVehicles.IsCreated) JunctionVehicles.Dispose();
            if (SpatialCellHead.IsCreated) SpatialCellHead.Dispose();
            if (SpatialVehicleNext.IsCreated) SpatialVehicleNext.Dispose();
            if (SpatialEntries.IsCreated) SpatialEntries.Dispose();
            if (JunctionLights.IsCreated) JunctionLights.Dispose();
            if (StopLineEvents.IsCreated) StopLineEvents.Dispose();
            if (InstanceMatrices.IsCreated) InstanceMatrices.Dispose();
            if (InstanceColors.IsCreated) InstanceColors.Dispose();
            if (InstanceVisible.IsCreated) InstanceVisible.Dispose();
        }
    }
}
