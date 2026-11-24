using System;
using System.Diagnostics;
using Project.Runtime.MapData;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Pure C# clean-room traffic simulation engine (no MonoBehaviour or ECS World dependency).
    /// Orchestrates the 5-stage Burst-compiled simulation pipeline:
    ///   1. BuildLaneOccupancyJob  (Per-lane ordered vehicle lists + TrafficMeasurement EMA)
    ///   2. UpdateTrafficLightsJob (Green/Yellow/AllRed + TM:PE Adaptive Flow/Wait)
    ///   3. DynamicLaneSelectionJob (Lookahead 2-4 steps + MOBIL gap check)
    ///   4. VehicleMicroSimJob     (IDM car-following, Bezier junctions, Blocked/Priority rules, Render matrices)
    ///   5. Budgeted Burst A* Pathfinding + O-D Trip Lifecycle
    /// </summary>
    public sealed class TrafficSimulationEngine : IDisposable
    {
        private const int MinCapacity = 256;

        public TrafficGraphData Graph { get; private set; }
        public TrafficSimulationState State { get; private set; }
        public TrafficPathfinder Pathfinder { get; private set; }
        public TrafficConfig Config;
        public float GlobalMaxSpeedMps;
        public int TargetVehicleCount;
        public bool AutoManageDemand;
        public TrafficSimulationMetrics Metrics { get; private set; }

        private NativeArray<PathfindRequest> _pathRequestBatch;
        private int _pendingPathRequests;
        private Unity.Mathematics.Random _rng;
        private uint _tripCounter;
        private int _totalCompletedTrips;
        private double _simTimeSec;
        private readonly Stopwatch _stepWatch = new Stopwatch();

        public bool IsInitialized => Graph != null && Graph.IsCreated && State != null && State.IsCreated;
        public int ActiveVehicleCount => Metrics.ActiveVehicles;

        public TrafficSimulationEngine(
            RoadNetworkData roadNetwork,
            int targetVehicleCount,
            float globalMaxSpeedMps,
            TrafficConfig config,
            int initialCapacity = 2048,
            bool spawnInitialFleet = true)
        {
            if (roadNetwork == null)
                throw new ArgumentNullException(nameof(roadNetwork));

            Config = config;
            GlobalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
            TargetVehicleCount = math.max(0, targetVehicleCount);
            AutoManageDemand = spawnInitialFleet;
            _rng = new Unity.Mathematics.Random(config.RandomSeed == 0u ? 1u : config.RandomSeed);

            Graph = TrafficGraphBuilder.Build(roadNetwork, Allocator.Persistent);
            int capacity = math.max(MinCapacity, math.max(initialCapacity, targetVehicleCount + 64));
            State = new TrafficSimulationState(Graph, config, capacity, Allocator.Persistent);
            Pathfinder = new TrafficPathfinder(Graph.Lanes.Length, Allocator.Persistent);
            _pathRequestBatch = new NativeArray<PathfindRequest>(math.max(128, capacity), Allocator.Persistent);

            if (spawnInitialFleet && TargetVehicleCount > 0 && Graph.DrivableLanes.Length > 0)
            {
                SpawnInitialVehicles(TargetVehicleCount);
            }

            RefreshMetrics(0f);
        }

        /// <summary>
        /// Advances the entire traffic simulation by dt seconds (clamped for numerical stability).
        /// </summary>
        public void Step(float dt)
        {
            if (!IsInitialized || Graph.Lanes.Length == 0) return;

            float clampedDt = math.clamp(dt, 0.0001f, 0.1f);
            _stepWatch.Restart();

            // Stage 1: Build per-lane sorted occupancy, junction occupants & update TrafficMeasurement EMA
            var occupancyJob = new BuildLaneOccupancyJob
            {
                VehicleCapacity = State.Capacity,
                DeltaTime = clampedDt,
                Profile = Config.Profile,
                Lanes = Graph.Lanes,
                Transitions = Graph.Transitions,
                Junctions = Graph.Junctions,
                Active = State.Active,
                Types = State.Types,
                Kinematics = State.Kinematics,
                Behavior = State.Behavior,
                LaneVehicleStart = State.LaneVehicleStart,
                LaneVehicleCount = State.LaneVehicleCount,
                SortedLaneVehicles = State.SortedLaneVehicles,
                LaneStats = State.LaneStats,
                JunctionVehicleCount = State.JunctionVehicleCount,
                JunctionVehicles = State.JunctionVehicles
            };
            JobHandle deps = occupancyJob.Schedule();

            // Stage 2: Update Traffic Lights (Fixed or TM:PE Adaptive Flow/Wait)
            if (Graph.SignaledJunctionCount > 0)
            {
                var lightJob = new UpdateTrafficLightsJob
                {
                    DeltaTime = clampedDt,
                    EnableAdaptiveSignals = (byte)(Config.EnableAdaptiveSignals ? 1 : 0),
                    MinGreenTime = Config.MinGreenTime,
                    MaxGreenTime = Config.MaxGreenTime,
                    YellowTime = Config.YellowTime,
                    AllRedTime = Config.AllRedTime,
                    WaitFlowBalance = Config.AdaptiveWaitFlowBalance,
                    Junctions = Graph.Junctions,
                    JunctionIncomingLanes = Graph.JunctionIncomingLanes,
                    Lanes = Graph.Lanes,
                    LaneStats = State.LaneStats,
                    JunctionLights = State.JunctionLights
                };
                deps = lightJob.Schedule(Graph.SignaledJunctionCount, 8, deps);
            }

            // Stage 3: Dynamic Lane Selection (TM:PE-inspired lookahead 2-4 steps)
            if (Config.EnableDynamicLaneSelection)
            {
                var dlsJob = new DynamicLaneSelectionJob
                {
                    DeltaTime = clampedDt,
                    EnableDls = 1,
                    Profile = Config.Profile,
                    Lanes = Graph.Lanes,
                    Transitions = Graph.Transitions,
                    LaneVehicleStart = State.LaneVehicleStart,
                    LaneVehicleCount = State.LaneVehicleCount,
                    SortedLaneVehicles = State.SortedLaneVehicles,
                    LaneStats = State.LaneStats,
                    Active = State.Active,
                    Types = State.Types,
                    Kinematics = State.Kinematics,
                    Behavior = State.Behavior,
                    RouteHeaders = State.RouteHeaders,
                    RouteLaneBuffer = State.RouteLaneBuffer
                };
                deps = dlsJob.Schedule(State.Capacity, 64, deps);
            }

            // Stage 4: Microscopic Vehicle Kinematics, IDM, Junction Control & GPU Instancing Matrix Generation
            var moveJob = new VehicleMicroSimJob
            {
                DeltaTime = clampedDt,
                GlobalMaxSpeedMps = GlobalMaxSpeedMps,
                DeadlockTimeoutSec = math.max(3.0f, Config.DeadlockTimeoutSec),
                EnableBlockedJunctionCheck = (byte)(Config.EnableBlockedJunctionCheck ? 1 : 0),
                EnablePriorityRules = (byte)(Config.EnablePriorityRules ? 1 : 0),
                Profile = Config.Profile,
                Lanes = Graph.Lanes,
                LaneCenterlinePoints = Graph.LaneCenterlinePoints,
                LaneCenterlineCumDist = Graph.LaneCenterlineCumDist,
                Transitions = Graph.Transitions,
                TransitionCurvePoints = Graph.TransitionCurvePoints,
                TransitionCurveCumDist = Graph.TransitionCurveCumDist,
                Junctions = Graph.Junctions,
                LaneVehicleStart = State.LaneVehicleStart,
                LaneVehicleCount = State.LaneVehicleCount,
                SortedLaneVehicles = State.SortedLaneVehicles,
                LaneStats = State.LaneStats,
                JunctionVehicleCount = State.JunctionVehicleCount,
                JunctionVehicles = State.JunctionVehicles,
                JunctionLights = State.JunctionLights,
                Active = State.Active,
                Types = State.Types,
                RouteLaneBuffer = State.RouteLaneBuffer,
                Kinematics = State.Kinematics,
                Behavior = State.Behavior,
                RouteHeaders = State.RouteHeaders,
                InstanceMatrices = State.InstanceMatrices,
                InstanceColors = State.InstanceColors,
                InstanceVisible = State.InstanceVisible
            };
            deps = moveJob.Schedule(State.Capacity, 64, deps);
            deps.Complete();

            // Stage 5: Trip Lifecycle (Despawn completed, maintain TargetVehicleCount) & Budgeted A* Pathfinding
            ProcessTripLifecycleAndPathfinding();

            _simTimeSec += clampedDt;
            _stepWatch.Stop();
            RefreshMetrics((float)_stepWatch.Elapsed.TotalMilliseconds);
        }

        /// <summary>
        /// Spawns a specific vehicle at an exact lane/distance for deterministic tests or scenario scripts.
        /// Returns slot index or -1 if full.
        /// </summary>
        public int SpawnVehicleManual(
            VehicleType type,
            int laneIndex,
            float distanceAlongLane,
            float initialSpeed,
            byte subLaneIndex = 0,
            int destinationLaneIndex = -1,
            bool computeAStarRoute = true)
        {
            if (!IsInitialized || laneIndex < 0 || laneIndex >= Graph.Lanes.Length)
                return -1;

            int slot = FindFreeSlot();
            if (slot < 0) return -1;

            LaneData lane = Graph.Lanes[laneIndex];
            VehicleSpec spec = VehicleSpec.Get(type, Config.Profile);
            float dist = math.clamp(distanceAlongLane, 0f, math.max(0.1f, lane.Length - 0.1f));
            float latOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, type, spec, subLaneIndex, Config.Profile);

            TrafficGraphQueries.EvaluatePolyline(
                Graph.LaneCenterlinePoints, Graph.LaneCenterlineCumDist,
                lane.CenterlineStart, lane.CenterlineCount,
                dist, lane.EntryPosition, lane.EntryForward,
                out float3 pos, out float3 fwd);

            float3 right = new float3(fwd.z, 0f, -fwd.x);
            pos += right * latOffset;

            State.Active[slot] = 1;
            State.Types[slot] = type;
            State.Kinematics[slot] = new VehicleKinematics
            {
                Speed = math.max(0f, initialSpeed),
                Acceleration = 0f,
                LaneIndex = laneIndex,
                DistanceAlongLane = dist,
                TransitionIndex = -1,
                DistanceAlongCurve = 0f,
                SubLaneIndex = subLaneIndex,
                LateralOffset = latOffset,
                TargetLateralOffset = latOffset,
                Position = pos,
                Forward = fwd
            };

            State.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = ++_tripCounter,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = 0,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = 1.0f,
                WaitTimer = 0f,
                BlockTimer = 0f,
                LaneChangeCooldown = 0f,
                ColorTint = 1.0f,
                PlannedTransitionIndex = -1
            };

            int goalLane = destinationLaneIndex >= 0 ? destinationLaneIndex : laneIndex;
            State.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = 1,
                DestinationLaneIndex = goalLane
            };
            State.RouteLaneBuffer[slot * TrafficSimulationState.MaxRouteLength] = laneIndex;

            if (computeAStarRoute && goalLane != laneIndex)
            {
                _pathRequestBatch[0] = new PathfindRequest
                {
                    VehicleId = slot,
                    StartLaneIndex = laneIndex,
                    GoalLaneIndex = goalLane,
                    VehicleType = type,
                    Seed = ++_tripCounter
                };
                Pathfinder.ExecuteBatch(
                    _pathRequestBatch, 1, Graph, State.LaneStats,
                    State.RouteHeaders, State.RouteLaneBuffer, State.Behavior,
                    Config.EnableCongestionRouting, Config.Profile);
            }

            // Populate initial render transform immediately
            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            State.InstanceMatrices[slot] = float4x4.TRS(pos + new float3(0f, 0.04f, 0f), rot, new float3(spec.Width, spec.Height, spec.Length));
            State.InstanceColors[slot] = spec.BaseColor;
            State.InstanceVisible[slot] = 1;

            return slot;
        }

        /// <summary>
        /// Explicitly assigns a lane-by-lane route to a vehicle slot (for deterministic unit tests).
        /// </summary>
        public void AssignRouteManual(int vehicleId, params int[] laneSequence)
        {
            if (!IsInitialized || vehicleId < 0 || vehicleId >= State.Capacity || laneSequence == null || laneSequence.Length == 0)
                return;

            int len = math.min(laneSequence.Length, TrafficSimulationState.MaxRouteLength);
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            for (int i = 0; i < len; i++)
            {
                State.RouteLaneBuffer[routeBase + i] = laneSequence[i];
            }

            State.RouteHeaders[vehicleId] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = laneSequence[len - 1]
            };

            var beh = State.Behavior[vehicleId];
            beh.NeedsReroute = 0;
            beh.PlannedTransitionIndex = len > 1
                ? TrafficGraphQueries.FindTransitionIndex(Graph.Lanes, Graph.Transitions, laneSequence[0], laneSequence[1])
                : -1;
            State.Behavior[vehicleId] = beh;
        }

        public void RespawnAll()
        {
            if (!IsInitialized) return;

            for (int i = 0; i < State.Capacity; i++)
            {
                State.Active[i] = 0;
                State.InstanceVisible[i] = 0;
            }
            _totalCompletedTrips = 0;
            if (TargetVehicleCount > 0 && Graph.DrivableLanes.Length > 0)
            {
                SpawnInitialVehicles(TargetVehicleCount);
            }
            RefreshMetrics(0f);
        }

        private void SpawnInitialVehicles(int count)
        {
            var pool = Graph.CoreDrivableLanes.Length > 0 ? Graph.CoreDrivableLanes : Graph.DrivableLanes;
            int drivableCount = pool.Length;
            if (drivableCount == 0) return;

            int target = math.min(count, State.Capacity);
            int batchCount = 0;

            // Track next free spawn distance per lane to avoid overlapping vehicles on spawn
            var laneCursor = new NativeArray<float>(Graph.Lanes.Length, Allocator.Temp);
            for (int l = 0; l < laneCursor.Length; l++) laneCursor[l] = 3.0f;

            try
            {
                int spawned = 0;
                int attempts = 0;
                int maxAttempts = target * 8 + 64;

                while (spawned < target && attempts < maxAttempts)
                {
                    attempts++;
                    int laneIdx = pool[_rng.NextInt(0, drivableCount)];
                    LaneData lane = Graph.Lanes[laneIdx];
                    VehicleType vType = Config.SampleVehicleType(ref _rng);
                    VehicleSpec spec = VehicleSpec.Get(vType, Config.Profile);

                    if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                    {
                        vType = VehicleType.Motorbike;
                        spec = VehicleSpec.Get(vType, Config.Profile);
                    }

                    float cursor = laneCursor[laneIdx];
                    if (cursor + spec.Length + 2.0f > lane.Length)
                        continue;

                    int slot = spawned;
                    byte subLane = SampleSubLane(lane, spec);
                    float dist = cursor;
                    laneCursor[laneIdx] = cursor + spec.Length + spec.MinGap + _rng.NextFloat(3.0f, 10.0f);

                    int goalLane = PickDestinationLane(laneIdx);
                    InitializeVehicleSlot(slot, vType, laneIdx, dist, subLane, goalLane, startWithCruiseSpeed: true);

                    if (batchCount < _pathRequestBatch.Length && goalLane != laneIdx)
                    {
                        _pathRequestBatch[batchCount++] = new PathfindRequest
                        {
                            VehicleId = slot,
                            StartLaneIndex = laneIdx,
                            GoalLaneIndex = goalLane,
                            VehicleType = vType,
                            Seed = ++_tripCounter
                        };
                    }

                    spawned++;
                }

                // Run initial A* routes immediately + retry up to 2 times for unreachable O-D pairs
                if (batchCount > 0)
                {
                    ExecutePathBatchWithRetry(batchCount, maxRetries: 2);
                }
            }
            finally
            {
                laneCursor.Dispose();
            }
        }

        private void ExecutePathBatchWithRetry(int batchCount, int maxRetries)
        {
            Pathfinder.ExecuteBatch(
                _pathRequestBatch, batchCount, Graph, State.LaneStats,
                State.RouteHeaders, State.RouteLaneBuffer, State.Behavior,
                Config.EnableCongestionRouting, Config.Profile);

            for (int retry = 0; retry < maxRetries; retry++)
            {
                int retryCount = 0;
                for (int r = 0; r < batchCount; r++)
                {
                    int v = _pathRequestBatch[r].VehicleId;
                    if (State.Active[v] != 0 && State.RouteHeaders[v].RouteLength <= 1)
                    {
                        int startLane = State.Kinematics[v].LaneIndex;
                        int newGoal = PickDestinationLane(startLane);
                        if (newGoal != startLane)
                        {
                            _pathRequestBatch[retryCount++] = new PathfindRequest
                            {
                                VehicleId = v,
                                StartLaneIndex = startLane,
                                GoalLaneIndex = newGoal,
                                VehicleType = State.Types[v],
                                Seed = ++_tripCounter
                            };
                        }
                    }
                }

                if (retryCount == 0) break;
                batchCount = retryCount;
                Pathfinder.ExecuteBatch(
                    _pathRequestBatch, batchCount, Graph, State.LaneStats,
                    State.RouteHeaders, State.RouteLaneBuffer, State.Behavior,
                    Config.EnableCongestionRouting, Config.Profile);
            }
        }

        private void ProcessTripLifecycleAndPathfinding()
        {
            int cap = State.Capacity;
            int activeCount = 0;
            int batchCount = 0;
            int budget = math.clamp(Config.MaxPathfindsPerStep, 4, _pathRequestBatch.Length);
            int pendingReroutes = 0;

            // 1. Recycle finished vehicles and collect reroute requests
            for (int v = 0; v < cap; v++)
            {
                if (State.Active[v] == 0) continue;

                VehicleBehaviorState beh = State.Behavior[v];
                if (beh.ReachedDestination != 0)
                {
                    State.Active[v] = 0;
                    State.InstanceVisible[v] = 0;
                    _totalCompletedTrips++;
                    continue;
                }

                activeCount++;

                if (beh.NeedsReroute != 0)
                {
                    if (batchCount < budget)
                    {
                        VehicleKinematics kin = State.Kinematics[v];
                        VehicleRouteHeader hdr = State.RouteHeaders[v];
                        int goal = hdr.DestinationLaneIndex >= 0 && hdr.DestinationLaneIndex != kin.LaneIndex
                            ? hdr.DestinationLaneIndex
                            : PickDestinationLane(kin.LaneIndex);

                        _pathRequestBatch[batchCount++] = new PathfindRequest
                        {
                            VehicleId = v,
                            StartLaneIndex = kin.LaneIndex,
                            GoalLaneIndex = goal,
                            VehicleType = State.Types[v],
                            Seed = ++_tripCounter
                        };
                    }
                    else
                    {
                        pendingReroutes++;
                    }
                }
            }

            // 2. Despawn excess / spawn new O-D trips only when continuous demand management is enabled
            if (AutoManageDemand)
            {
                int desired = math.clamp(TargetVehicleCount, 0, cap);
                if (activeCount > desired)
                {
                    int toRemove = activeCount - desired;
                    for (int v = cap - 1; v >= 0 && toRemove > 0; v--)
                    {
                        if (State.Active[v] != 0)
                        {
                            State.Active[v] = 0;
                            State.InstanceVisible[v] = 0;
                            activeCount--;
                            toRemove--;
                        }
                    }
                }

                // 3. Spawn new O-D trips up to desired count (budgeted per step for smooth frame times)
                int maxSpawnsThisStep = math.min(desired - activeCount, math.max(4, budget - batchCount));
                if (maxSpawnsThisStep > 0 && Graph.DrivableLanes.Length > 0)
                {
                    int spawned = 0;
                    for (int v = 0; v < cap && spawned < maxSpawnsThisStep; v++)
                    {
                        if (State.Active[v] != 0) continue;

                        int originLane = PickOriginLaneWithClearance(out VehicleType vType, out byte subLane);
                        if (originLane < 0) break;

                        int goalLane = PickDestinationLane(originLane);
                        InitializeVehicleSlot(v, vType, originLane, 2.0f, subLane, goalLane, startWithCruiseSpeed: false);

                        if (batchCount < budget)
                        {
                            _pathRequestBatch[batchCount++] = new PathfindRequest
                            {
                                VehicleId = v,
                                StartLaneIndex = originLane,
                                GoalLaneIndex = goalLane,
                                VehicleType = vType,
                                Seed = ++_tripCounter
                            };
                        }
                        else
                        {
                            var b = State.Behavior[v];
                            b.NeedsReroute = 1;
                            State.Behavior[v] = b;
                            pendingReroutes++;
                        }

                        spawned++;
                    }
                }
            }

            _pendingPathRequests = pendingReroutes;

            // 4. Execute budgeted A* batch in Burst (with 1 fast retry for unreachable O-D pairs)
            if (batchCount > 0)
            {
                ExecutePathBatchWithRetry(batchCount, maxRetries: 1);
            }
        }

        private void InitializeVehicleSlot(
            int slot,
            VehicleType vType,
            int laneIdx,
            float distAlongLane,
            byte subLane,
            int goalLaneIdx,
            bool startWithCruiseSpeed)
        {
            LaneData lane = Graph.Lanes[laneIdx];
            VehicleSpec spec = VehicleSpec.Get(vType, Config.Profile);
            float latOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, subLane, Config.Profile);

            TrafficGraphQueries.EvaluatePolyline(
                Graph.LaneCenterlinePoints, Graph.LaneCenterlineCumDist,
                lane.CenterlineStart, lane.CenterlineCount,
                distAlongLane, lane.EntryPosition, lane.EntryForward,
                out float3 pos, out float3 fwd);

            float3 right = new float3(fwd.z, 0f, -fwd.x);
            pos += right * latOffset;

            float speedPref = _rng.NextFloat(0.86f, 1.14f);
            float initSpeed = startWithCruiseSpeed
                ? math.min(lane.SpeedLimitMps, math.min(spec.MaxSpeedMps, GlobalMaxSpeedMps)) * _rng.NextFloat(0.45f, 0.85f)
                : math.min(lane.SpeedLimitMps * 0.5f, 6.0f);

            byte reckless = (byte)(_rng.NextFloat() < Config.RecklessDriverRatio ? 1 : 0);
            float tint = _rng.NextFloat(0.82f, 1.12f);

            State.Active[slot] = 1;
            State.Types[slot] = vType;
            State.Kinematics[slot] = new VehicleKinematics
            {
                Speed = initSpeed,
                Acceleration = 0f,
                LaneIndex = laneIdx,
                DistanceAlongLane = distAlongLane,
                TransitionIndex = -1,
                DistanceAlongCurve = 0f,
                SubLaneIndex = subLane,
                LateralOffset = latOffset,
                TargetLateralOffset = latOffset,
                Position = pos,
                Forward = fwd
            };

            State.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = ++_tripCounter,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = reckless,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = speedPref,
                WaitTimer = 0f,
                BlockTimer = 0f,
                LaneChangeCooldown = _rng.NextFloat(0.5f, 2.0f),
                ColorTint = tint,
                PlannedTransitionIndex = -1
            };

            State.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = 1,
                DestinationLaneIndex = goalLaneIdx
            };
            State.RouteLaneBuffer[slot * TrafficSimulationState.MaxRouteLength] = laneIdx;

            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            State.InstanceMatrices[slot] = float4x4.TRS(pos + new float3(0f, 0.04f, 0f), rot, new float3(spec.Width, spec.Height, spec.Length));
            float4 col = spec.BaseColor * tint;
            col.w = 1f;
            State.InstanceColors[slot] = col;
            State.InstanceVisible[slot] = 1;
        }

        private int PickOriginLaneWithClearance(out VehicleType vType, out byte subLane)
        {
            vType = Config.SampleVehicleType(ref _rng);
            VehicleSpec spec = VehicleSpec.Get(vType, Config.Profile);
            subLane = 0;

            var corePool = Graph.CoreDrivableLanes.Length > 0 ? Graph.CoreDrivableLanes : Graph.DrivableLanes;
            bool useBoundary = Graph.BoundaryEntryLanes.Length > 0 && _rng.NextFloat() < 0.45f;
            int poolLen = useBoundary ? Graph.BoundaryEntryLanes.Length : corePool.Length;
            if (poolLen == 0) return -1;

            for (int attempt = 0; attempt < 12; attempt++)
            {
                int laneIdx = useBoundary
                    ? Graph.BoundaryEntryLanes[_rng.NextInt(0, poolLen)]
                    : corePool[_rng.NextInt(0, poolLen)];

                LaneData lane = Graph.Lanes[laneIdx];
                if (lane.Length < spec.Length + 3.0f) continue;

                if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                {
                    vType = VehicleType.Motorbike;
                    spec = VehicleSpec.Get(vType, Config.Profile);
                }

                // Require enough entry clearance so newly spawned vehicle never overlaps an existing queue
                if (State.LaneStats[laneIdx].TailClearance >= spec.Length + 3.0f)
                {
                    subLane = SampleSubLane(lane, spec);
                    return laneIdx;
                }
            }

            return -1;
        }

        private byte SampleSubLane(in LaneData lane, in VehicleSpec spec)
        {
            if (spec.CanUseSubLane == 0 || !lane.AllowsSubLane)
                return 0;

            int count = Config.Profile == TrafficProfile.VietnamUrban
                ? lane.SubLaneCount
                : math.min(2, lane.SubLaneCount);

            if (count >= 3)
            {
                // In Vietnam Urban, weight motorbikes naturally toward the curb/right sub-lane (20% left / 35% mid / 45% right)
                float r = _rng.NextFloat();
                if (r < 0.20f) return 0;
                if (r < 0.55f) return 1;
                return 2;
            }
            if (count == 2)
            {
                return (byte)_rng.NextInt(0, 2);
            }
            return 0;
        }

        private int PickDestinationLane(int originLane)
        {
            var corePool = Graph.CoreDrivableLanes.Length > 0 ? Graph.CoreDrivableLanes : Graph.DrivableLanes;
            bool preferBoundaryExit = Graph.BoundaryExitLanes.Length > 0 && _rng.NextFloat() < 0.4f;
            int poolLen = preferBoundaryExit ? Graph.BoundaryExitLanes.Length : corePool.Length;
            if (poolLen == 0) return originLane;

            for (int attempt = 0; attempt < 8; attempt++)
            {
                int cand = preferBoundaryExit
                    ? Graph.BoundaryExitLanes[_rng.NextInt(0, poolLen)]
                    : corePool[_rng.NextInt(0, poolLen)];
                if (cand != originLane) return cand;
            }

            return corePool[_rng.NextInt(0, corePool.Length)];
        }

        private int FindFreeSlot()
        {
            for (int i = 0; i < State.Capacity; i++)
            {
                if (State.Active[i] == 0) return i;
            }
            return -1;
        }

        private void RefreshMetrics(float lastStepMs)
        {
            int active = 0, moto = 0, car = 0, truck = 0, bus = 0;
            int stopped = 0, waitSig = 0, blocked = 0;
            float sumSpeed = 0f;

            for (int i = 0; i < State.Capacity; i++)
            {
                if (State.Active[i] == 0) continue;
                active++;
                switch (State.Types[i])
                {
                    case VehicleType.Motorbike: moto++; break;
                    case VehicleType.Car: car++; break;
                    case VehicleType.Truck: truck++; break;
                    case VehicleType.Bus: bus++; break;
                }

                float spd = State.Kinematics[i].Speed;
                sumSpeed += spd;
                if (spd < 0.5f) stopped++;

                byte ts = State.Behavior[i].TransitState;
                if (ts == (byte)VehicleTransitState.WaitingSignal) waitSig++;
                else if (ts == (byte)VehicleTransitState.BlockedJunction) blocked++;
            }

            float sumRel = 0f;
            int laneCount = Graph.Lanes.Length;
            for (int l = 0; l < laneCount; l++)
            {
                sumRel += State.LaneStats[l].RelativeMeanSpeed;
            }

            Metrics = new TrafficSimulationMetrics
            {
                ActiveVehicles = active,
                TargetVehicles = TargetVehicleCount,
                MotorbikeCount = moto,
                CarCount = car,
                TruckCount = truck,
                BusCount = bus,
                StoppedVehicles = stopped,
                WaitingSignalVehicles = waitSig,
                BlockedJunctionVehicles = blocked,
                SignaledJunctionCount = Graph.SignaledJunctionCount,
                TotalCompletedTrips = _totalCompletedTrips,
                PendingPathRequests = _pendingPathRequests,
                AverageSpeedMps = active > 0 ? sumSpeed / active : 0f,
                AverageRelativeSpeed = laneCount > 0 ? sumRel / laneCount : 1f,
                LastStepDurationMs = lastStepMs,
                SimulationTimeSec = _simTimeSec
            };
        }

        public void Dispose()
        {
            if (_pathRequestBatch.IsCreated) _pathRequestBatch.Dispose();
            Pathfinder?.Dispose();
            Pathfinder = null;
            State?.Dispose();
            State = null;
            Graph?.Dispose();
            Graph = null;
        }
    }
}
