using System;
using System.Collections.Generic;
using System.Diagnostics;
using Project.Traffic.Meso;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Summary of an atomic step-boundary graph epoch swap and vehicle state migration.
    /// </summary>
    public readonly struct TrafficGraphMigrationResult
    {
        public readonly int MigratedVehicles;
        public readonly int RetiredVehicles;
        public readonly int NewLaneCount;
        public readonly int NewJunctionCount;

        public TrafficGraphMigrationResult(int migratedVehicles, int retiredVehicles, int newLaneCount, int newJunctionCount)
        {
            MigratedVehicles = migratedVehicles;
            RetiredVehicles = retiredVehicles;
            NewLaneCount = newLaneCount;
            NewJunctionCount = newJunctionCount;
        }
    }
    /// <summary>
    /// Pure C# clean-room traffic simulation engine (no MonoBehaviour, OSM, or BrainFramework dependency).
    /// Orchestrates the 5-stage Burst-compiled simulation pipeline (plus optional Stage 2.5 external decision hook):
    ///   1. BuildLaneOccupancyJob  (Per-lane ordered vehicle lists + TrafficMeasurement EMA)
    ///   2. UpdateTrafficLightsJob (Green/Yellow/AllRed + TM:PE Adaptive Flow/Wait)
    ///   2.5 [Optional] ITrafficDecisionProvider evaluation -> State.ControlOverrides
    ///   3. DynamicLaneSelectionJob (Lookahead 2-4 steps + MOBIL gap check or Lateral override)
    ///   4. VehicleMicroSimJob     (IDM car-following / Longitudinal & Routing override, Bezier junctions, Render matrices)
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
        private int _stepIndex;
        private double _simTimeSec;
        private readonly Stopwatch _stepWatch = new Stopwatch();

        private TrafficWorldObservationProvider _observationProvider;
        private readonly TrafficDecisionBridge _decisionBridge = new TrafficDecisionBridge();
        private readonly TrafficFleetSpawner _fleetSpawner = new TrafficFleetSpawner();
        private IMesoCoordinator _mesoCoordinator;
        private bool _mesoAppliedLastStep;

        public bool IsInitialized => Graph != null && Graph.IsCreated && State != null && State.IsCreated;
        public int ActiveVehicleCount => Metrics.ActiveVehicles;
        public ITrafficDecisionProvider DecisionProvider => _decisionBridge.Provider;
        public ITrafficObservationProvider ObservationProvider => _observationProvider;
        public TrafficDecisionOptions DecisionOptions => _decisionBridge.Options;
        public IMesoCoordinator MesoCoordinator => _mesoCoordinator;
        public int StepIndex => _stepIndex;
        public double SimulationTimeSec => _simTimeSec;

        public TrafficSimulationEngine(
            ITrafficMapSource mapSource,
            int targetVehicleCount,
            float globalMaxSpeedMps,
            TrafficConfig config,
            int initialCapacity = 2048,
            bool spawnInitialFleet = true)
            : this(
                mapSource != null ? mapSource.BuildMapDescriptor() : throw new ArgumentNullException(nameof(mapSource)),
                targetVehicleCount,
                globalMaxSpeedMps,
                config,
                initialCapacity,
                spawnInitialFleet)
        {
        }

        public TrafficSimulationEngine(
            TrafficMapDescriptor mapDescriptor,
            int targetVehicleCount,
            float globalMaxSpeedMps,
            TrafficConfig config,
            int initialCapacity = 2048,
            bool spawnInitialFleet = true)
        {
            if (mapDescriptor == null)
                throw new ArgumentNullException(nameof(mapDescriptor));

            Config = config;
            GlobalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
            TargetVehicleCount = math.max(0, targetVehicleCount);
            AutoManageDemand = spawnInitialFleet;
            _rng = new Unity.Mathematics.Random(config.RandomSeed == 0u ? 1u : config.RandomSeed);

            Graph = TrafficGraphBuilder.Build(mapDescriptor, Allocator.Persistent);
            int capacity = math.max(MinCapacity, math.max(initialCapacity, targetVehicleCount + 64));
            State = new TrafficSimulationState(Graph, config, capacity, Allocator.Persistent);
            Pathfinder = new TrafficPathfinder(Graph.Lanes.Length, Allocator.Persistent);
            _pathRequestBatch = new NativeArray<PathfindRequest>(math.max(128, capacity), Allocator.Persistent);
            _observationProvider = new TrafficWorldObservationProvider(Graph, State, Config, GlobalMaxSpeedMps);

            if (spawnInitialFleet && TargetVehicleCount > 0 && Graph.DrivableLanes.Length > 0)
            {
                try
                {
                    _fleetSpawner.SpawnInitialVehicles(
                        Graph, State, Pathfinder, _pathRequestBatch,
                        in Config, GlobalMaxSpeedMps, ref _rng, ref _tripCounter,
                        _decisionBridge.ComputeInitialCooldown, TargetVehicleCount);
                }
                catch { Dispose(); throw; }
            }

            _observationProvider.BeginStep(_stepIndex, _simTimeSec, 0f, Config, GlobalMaxSpeedMps);
            RefreshMetrics(0f);
        }

        /// <summary>
        /// Attaches an external per-vehicle decision provider evaluated during Stage 2.5 of Step().
        /// Pass null to clear and resume pure Burst simulation.
        /// </summary>
        public void SetDecisionProvider(ITrafficDecisionProvider provider, TrafficDecisionOptions options = default)
        {
            _decisionBridge.SetProvider(provider, options, State);
        }

        /// <summary>
        /// Detaches the external decision provider and clears all vehicle control overrides
        /// so pure zero-allocation Burst simulation resumes immediately.
        /// </summary>
        public void ClearDecisionProvider()
        {
            _decisionBridge.Clear(State);
        }

        /// <summary>
        /// Attaches an optional Voronoi meso coordinator invoked ONCE per step after Stages 1-2
        /// and before Stage 2.5 per-vehicle decision evaluation. Pass null to disable.
        /// </summary>
        public void SetMesoCoordinator(IMesoCoordinator coordinator)
        {
            if (coordinator == null)
            {
                ClearMesoCoordinator();
                return;
            }

            _mesoCoordinator = coordinator;
            if (State != null && State.IsCreated && State.StopLineEvents.IsCreated)
            {
                State.StopLineEvents.Clear();
            }
        }

        /// <summary>
        /// Detaches the meso coordinator and clears any overrides it applied.
        /// </summary>
        public void ClearMesoCoordinator()
        {
            _mesoCoordinator = null;
            _mesoAppliedLastStep = false;
            if (State != null && State.IsCreated)
            {
                ClearMesoStateOverrides();
            }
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
                JunctionVehicles = State.JunctionVehicles,
                SpatialCellHead = State.SpatialCellHead,
                SpatialVehicleNext = State.SpatialVehicleNext,
                SpatialEntries = State.SpatialEntries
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

            bool hasMeso = _mesoCoordinator != null && _mesoCoordinator.IsEnabled;
            bool hasDecisionProvider = _decisionBridge.HasProvider;
            if (!hasMeso && _mesoAppliedLastStep)
            {
                _mesoAppliedLastStep = false;
                ClearMesoStateOverrides();
            }

            if (hasMeso || hasDecisionProvider)
            {
                // Complete Stage 1 & 2 before meso coordinator and/or Stage 2.5 reads live occupancy, lane stats, and traffic lights
                deps.Complete();
                if (hasMeso)
                {
                    var mesoCtx = new MesoStepContext(
                        Graph, State, Config, GlobalMaxSpeedMps,
                        _stepIndex, _simTimeSec, clampedDt, State.StopLineEvents);
                    _mesoCoordinator.StepRegions(in mesoCtx);
                    ApplyMesoGoals();
                    _mesoAppliedLastStep = true;
                }
                if (hasDecisionProvider)
                {
                    _observationProvider.BeginStep(_stepIndex, _simTimeSec, clampedDt, Config, GlobalMaxSpeedMps);
                    _decisionBridge.EvaluateStep(State, _observationProvider, clampedDt, preserveExistingWhenDefault: hasMeso);
                }
                deps = default;
            }

            // Stage 3: Dynamic Lane Selection (TM:PE-inspired lookahead 2-4 steps, or Lateral override)
            if (Config.EnableDynamicLaneSelection || hasDecisionProvider || hasMeso)
            {
                var dlsJob = new DynamicLaneSelectionJob
                {
                    DeltaTime = clampedDt,
                    EnableDls = (byte)(Config.EnableDynamicLaneSelection ? 1 : 0),
                    Profile = Config.Profile,
                    Lanes = Graph.Lanes,
                    Transitions = Graph.Transitions,
                    LaneVehicleStart = State.LaneVehicleStart,
                    LaneVehicleCount = State.LaneVehicleCount,
                    SortedLaneVehicles = State.SortedLaneVehicles,
                    LaneStats = State.LaneStats,
                    Active = State.Active,
                    Types = State.Types,
                    ControlOverrides = State.ControlOverrides,
                    Kinematics = State.Kinematics,
                    Behavior = State.Behavior,
                    RouteHeaders = State.RouteHeaders,
                    RouteLaneBuffer = State.RouteLaneBuffer
                };
                deps = dlsJob.Schedule(State.Capacity, 64, deps);
            }

            if (hasMeso && State.StopLineEvents.IsCreated)
            {
                State.StopLineEvents.Clear();
            }

            // Stage 4: Microscopic Vehicle Kinematics, IDM / Overrides, Junction Control & GPU Instancing Matrix Generation
            var moveJob = new VehicleMicroSimJob
            {
                DeltaTime = clampedDt,
                GlobalMaxSpeedMps = GlobalMaxSpeedMps,
                DeadlockTimeoutSec = math.max(3.0f, Config.DeadlockTimeoutSec),
                EnableBlockedJunctionCheck = (byte)(Config.EnableBlockedJunctionCheck ? 1 : 0),
                EnablePriorityRules = (byte)(Config.EnablePriorityRules ? 1 : 0),
                StrictBoundaryToBoundaryFlow = (byte)(Config.StrictBoundaryToBoundaryFlow ? 1 : 0),
                RecordStopLineEvents = (byte)(hasMeso ? 1 : 0),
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
                SpatialCellHead = State.SpatialCellHead,
                SpatialVehicleNext = State.SpatialVehicleNext,
                SpatialEntries = State.SpatialEntries,
                Active = State.Active,
                Types = State.Types,
                ControlOverrides = State.ControlOverrides,
                RouteLaneBuffer = State.RouteLaneBuffer,
                Kinematics = State.Kinematics,
                Behavior = State.Behavior,
                RouteHeaders = State.RouteHeaders,
                InstanceMatrices = State.InstanceMatrices,
                InstanceColors = State.InstanceColors,
                InstanceVisible = State.InstanceVisible,
                StopLineEvents = State.StopLineEvents.AsParallelWriter()
            };
            deps = moveJob.Schedule(State.Capacity, 64, deps);
            deps.Complete();

            // Stage 5: Trip Lifecycle (Despawn completed, maintain TargetVehicleCount) & Budgeted A* Pathfinding
            ProcessTripLifecycleAndPathfinding();

            _stepIndex++;
            _simTimeSec += clampedDt;
            _observationProvider.BeginStep(_stepIndex, _simTimeSec, clampedDt, Config, GlobalMaxSpeedMps);

            if (hasMeso)
            {
                _mesoCoordinator.OnStepCompleted(_stepIndex, _simTimeSec);
            }

            _decisionBridge.OnStepCompleted(_stepIndex, _simTimeSec);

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
            if (!IsInitialized) return -1;
            return _fleetSpawner.SpawnVehicleManual(
                Graph, State, Pathfinder, _pathRequestBatch,
                in Config, ref _tripCounter, _decisionBridge.ComputeInitialCooldown,
                type, laneIndex, distanceAlongLane, initialSpeed,
                subLaneIndex, destinationLaneIndex, computeAStarRoute);
        }

        /// <summary>
        /// Explicitly assigns a lane-by-lane route to a vehicle slot (for deterministic unit tests).
        /// </summary>
        public void AssignRouteManual(int vehicleId, params int[] laneSequence)
        {
            if (!IsInitialized) return;
            TrafficFleetSpawner.AssignRouteManual(Graph, State, vehicleId, laneSequence);
        }

        /// <summary>
        /// Spawns a vehicle with exact deterministic driver traits and optional explicit route
        /// (used by paired A/B experiments without mutating the engine RNG stream).
        /// Returns slot index or -1 if no slot is free.
        /// </summary>
        public int SpawnVehicleExact(
            VehicleType type,
            int laneIndex,
            float distanceAlongLane,
            float initialSpeed,
            byte subLaneIndex,
            int destinationLaneIndex,
            float speedPreference,
            float cooperationWillingness,
            byte recklessFlag,
            int[] explicitRoute = null,
            bool computeAStarRoute = true)
        {
            if (!IsInitialized || laneIndex < 0 || laneIndex >= Graph.Lanes.Length)
                return -1;

            int slot = SpawnVehicleManual(
                type,
                laneIndex,
                distanceAlongLane,
                initialSpeed,
                subLaneIndex,
                destinationLaneIndex,
                computeAStarRoute: explicitRoute == null && computeAStarRoute);

            if (slot < 0) return -1;

            VehicleBehaviorState beh = State.Behavior[slot];
            beh.SpeedPreference = math.clamp(speedPreference, 0.5f, 1.5f);
            beh.CooperationWillingness = math.clamp(cooperationWillingness, 0f, 1f);
            beh.RecklessFlag = recklessFlag != 0 ? (byte)1 : (byte)0;
            State.Behavior[slot] = beh;

            if (explicitRoute != null && explicitRoute.Length > 0)
            {
                AssignRouteManual(slot, explicitRoute);
            }

            return slot;
        }

        private readonly struct CanonicalLaneKey : IEquatable<CanonicalLaneKey>
        {
            public readonly long ParentSegmentId;
            public readonly int TravelDirection;
            public readonly int RelativeLaneIndex;

            public CanonicalLaneKey(in LaneData lane)
            {
                ParentSegmentId = lane.ParentSegmentId;
                TravelDirection = lane.TravelDirection;
                RelativeLaneIndex = lane.RelativeLaneIndex;
            }

            public bool Equals(CanonicalLaneKey other) =>
                ParentSegmentId == other.ParentSegmentId &&
                TravelDirection == other.TravelDirection &&
                RelativeLaneIndex == other.RelativeLaneIndex;

            public override bool Equals(object obj) => obj is CanonicalLaneKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = ParentSegmentId.GetHashCode();
                    h = (h * 397) ^ TravelDirection;
                    h = (h * 397) ^ RelativeLaneIndex;
                    return h;
                }
            }
        }

        private struct MigratingVehicleSnapshot
        {
            public VehicleType Type;
            public VehicleKinematics Kinematics;
            public VehicleBehaviorState Behavior;
            public CanonicalLaneKey LaneKey;
            public bool HasDestKey;
            public CanonicalLaneKey DestKey;
        }

        /// <summary>
        /// Atomically swaps this engine to a newly compiled <paramref name="newGraph"/> at a clean step boundary
        /// (zero active Burst jobs), migrates surviving vehicles by canonical (SegmentId, Direction, RelativeLaneIndex)
        /// preserving TripId, speed, and traits, retires vehicles whose lanes left the simulation window,
        /// disposes the previous epoch's unmanaged buffers, and optionally re-binds a fresh Meso coordinator.
        /// Takes ownership of <paramref name="newGraph"/>.
        /// </summary>
        public TrafficGraphMigrationResult SwapGraphAndMigrate(
            TrafficGraphData newGraph,
            Func<TrafficGraphData, IMesoCoordinator> mesoRebuildFactory = null)
        {
            if (newGraph == null || !newGraph.IsCreated)
                throw new ArgumentNullException(nameof(newGraph));
            if (!IsInitialized)
                throw new InvalidOperationException("Cannot swap graph on an uninitialized or disposed TrafficSimulationEngine.");

            int newLaneCount = newGraph.Lanes.Length;
            var newLaneMap = new Dictionary<CanonicalLaneKey, int>(newLaneCount);
            for (int i = 0; i < newLaneCount; i++)
            {
                var key = new CanonicalLaneKey(newGraph.Lanes[i]);
                if (!newLaneMap.ContainsKey(key))
                {
                    newLaneMap[key] = i;
                }
            }

            // 1. Capture active vehicles from current epoch
            var snapshots = new List<MigratingVehicleSnapshot>();
            int oldCap = State.Capacity;
            int oldLaneCount = Graph.Lanes.Length;
            for (int v = 0; v < oldCap; v++)
            {
                if (State.Active[v] == 0) continue;
                VehicleKinematics kin = State.Kinematics[v];
                if (kin.LaneIndex < 0 || kin.LaneIndex >= oldLaneCount) continue;

                VehicleRouteHeader hdr = State.RouteHeaders[v];
                bool hasDest = hdr.DestinationLaneIndex >= 0 && hdr.DestinationLaneIndex < oldLaneCount;
                snapshots.Add(new MigratingVehicleSnapshot
                {
                    Type = State.Types[v],
                    Kinematics = kin,
                    Behavior = State.Behavior[v],
                    LaneKey = new CanonicalLaneKey(Graph.Lanes[kin.LaneIndex]),
                    HasDestKey = hasDest,
                    DestKey = hasDest ? new CanonicalLaneKey(Graph.Lanes[hdr.DestinationLaneIndex]) : default
                });
            }

            // 2. Allocate new unmanaged state & pathfinder for epoch N+1 before releasing epoch N
            TrafficGraphData oldGraph = Graph;
            TrafficSimulationState oldState = State;
            TrafficPathfinder oldPathfinder = Pathfinder;
            bool hadMeso = _mesoCoordinator != null;

            TrafficSimulationState newState = null;
            TrafficPathfinder newPathfinder = null;
            try
            {
                newState = new TrafficSimulationState(newGraph, Config, oldCap, Allocator.Persistent);
                newPathfinder = new TrafficPathfinder(newLaneCount, Allocator.Persistent);
            }
            catch
            {
                newState?.Dispose();
                newPathfinder?.Dispose();
                throw;
            }

            Graph = newGraph;
            State = newState;
            Pathfinder = newPathfinder;
            _observationProvider = new TrafficWorldObservationProvider(Graph, State, Config, GlobalMaxSpeedMps);
            _decisionBridge.ResetCache();

            // 3. Dispose epoch N native buffers cleanly
            oldPathfinder?.Dispose();
            oldState?.Dispose();
            oldGraph?.Dispose();

            // 4. Migrate surviving vehicles & retire those outside the new simulation window
            int migrated = 0;
            int retired = 0;
            int nextSlot = 0;
            uint savedTripCounter = _tripCounter;

            for (int i = 0; i < snapshots.Count; i++)
            {
                MigratingVehicleSnapshot snap = snapshots[i];
                if (nextSlot >= State.Capacity || !newLaneMap.TryGetValue(snap.LaneKey, out int newLaneIdx))
                {
                    retired++;
                    continue;
                }

                LaneData targetLane = Graph.Lanes[newLaneIdx];
                float clampedDist = math.clamp(
                    snap.Kinematics.DistanceAlongLane,
                    0.1f,
                    math.max(0.1f, targetLane.Length - 0.1f));

                int goalLane = -1;
                if (snap.HasDestKey && newLaneMap.TryGetValue(snap.DestKey, out int mappedDest) && mappedDest != newLaneIdx)
                {
                    goalLane = mappedDest;
                }
                else if (Graph.DrivableLanes.Length > 0)
                {
                    goalLane = _fleetSpawner.PickDestinationLane(Graph, in Config, ref _rng, newLaneIdx, snap.Type);
                }

                _fleetSpawner.InitializeVehicleSlot(
                    Graph, State, in Config, GlobalMaxSpeedMps, ref _rng, ref _tripCounter,
                    _decisionBridge.ComputeInitialCooldown,
                    nextSlot, snap.Type, newLaneIdx, clampedDist, snap.Kinematics.SubLaneIndex,
                    goalLane, startWithCruiseSpeed: false);

                // Restore exact continuous kinematic & behavioral identity
                VehicleKinematics restoredKin = State.Kinematics[nextSlot];
                restoredKin.Speed = snap.Kinematics.Speed;
                restoredKin.Acceleration = snap.Kinematics.Acceleration;
                restoredKin.LateralOffset = snap.Kinematics.LateralOffset;
                restoredKin.TargetLateralOffset = snap.Kinematics.TargetLateralOffset;
                restoredKin.TransitionIndex = -1;
                restoredKin.DistanceAlongCurve = 0f;
                State.Kinematics[nextSlot] = restoredKin;

                VehicleBehaviorState restoredBeh = State.Behavior[nextSlot];
                restoredBeh.TripId = snap.Behavior.TripId;
                restoredBeh.SpeedPreference = snap.Behavior.SpeedPreference;
                restoredBeh.CooperationWillingness = snap.Behavior.CooperationWillingness;
                restoredBeh.RecklessFlag = snap.Behavior.RecklessFlag;
                restoredBeh.ColorTint = snap.Behavior.ColorTint;
                restoredBeh.NeedsReroute = 1;
                restoredBeh.ReachedDestination = 0;
                State.Behavior[nextSlot] = restoredBeh;

                migrated++;
                nextSlot++;
            }

            if (_tripCounter < savedTripCounter) _tripCounter = savedTripCounter;

            // 5. Re-bind or clear Meso coordinator so Voronoi regions match epoch N+1
            if (mesoRebuildFactory != null)
            {
                SetMesoCoordinator(mesoRebuildFactory(Graph));
            }
            else if (hadMeso)
            {
                ClearMesoCoordinator();
            }

            _observationProvider.BeginStep(_stepIndex, _simTimeSec, 0f, Config, GlobalMaxSpeedMps);
            RefreshMetrics(0f);

            return new TrafficGraphMigrationResult(migrated, retired, Graph.Lanes.Length, Graph.Junctions.Length);
        }

        public void RespawnAll()
        {
            if (!IsInitialized) return;

            for (int i = 0; i < State.Capacity; i++)
            {
                State.Active[i] = 0;
                State.InstanceVisible[i] = 0;
                State.ControlOverrides[i] = VehicleControlOverride.None;
                State.DecisionCooldowns[i] = 0f;
            }
            _decisionBridge.ResetCache();
            if (State.StopLineEvents.IsCreated)
            {
                State.StopLineEvents.Clear();
            }
            _mesoCoordinator?.Reset();
            _totalCompletedTrips = 0;
            if (TargetVehicleCount > 0 && Graph.DrivableLanes.Length > 0)
            {
                _fleetSpawner.SpawnInitialVehicles(
                    Graph, State, Pathfinder, _pathRequestBatch,
                    in Config, GlobalMaxSpeedMps, ref _rng, ref _tripCounter,
                    _decisionBridge.ComputeInitialCooldown, TargetVehicleCount);
            }
            RefreshMetrics(0f);
        }

        public void Dispose()
        {
            _mesoCoordinator = null;
            _mesoAppliedLastStep = false;
            _decisionBridge.Detach();
            _observationProvider = null;
            if (_pathRequestBatch.IsCreated) _pathRequestBatch.Dispose();
            Pathfinder?.Dispose();
            Pathfinder = null;
            State?.Dispose();
            State = null;
            Graph?.Dispose();
            Graph = null;
        }

        private void ClearMesoStateOverrides()
        {
            if (State.StopLineEvents.IsCreated)
            {
                State.StopLineEvents.Clear();
            }
            if (!_decisionBridge.HasProvider)
            {
                for (int i = 0; i < State.Capacity; i++)
                {
                    State.ControlOverrides[i] = VehicleControlOverride.None;
                }
            }
            else
            {
                _decisionBridge.RestoreCachedOverrides(State);
            }
        }

        private void ApplyMesoGoals()
        {
            int cap = State.Capacity;
            double simTime = _simTimeSec;
            for (int v = 0; v < cap; v++)
            {
                if (State.Active[v] == 0)
                {
                    State.ControlOverrides[v] = VehicleControlOverride.None;
                    continue;
                }

                uint tripId = State.Behavior[v].TripId;
                if (_mesoCoordinator.TryGetVehicleGoal(v, tripId, simTime, out MesoGoal goal) &&
                    goal.Matches(v, tripId, simTime))
                {
                    State.ControlOverrides[v] = goal.ToSafeControlOverride();
                }
                else
                {
                    State.ControlOverrides[v] = VehicleControlOverride.None;
                }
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
                    State.ControlOverrides[v] = VehicleControlOverride.None;
                    State.DecisionCooldowns[v] = 0f;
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
                            : _fleetSpawner.PickDestinationLane(Graph, in Config, ref _rng, kin.LaneIndex, State.Types[v]);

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
                            State.ControlOverrides[v] = VehicleControlOverride.None;
                            State.DecisionCooldowns[v] = 0f;
                            activeCount--;
                            toRemove--;
                        }
                    }
                }

                // 3. Spawn new O-D trips up to desired count (budgeted per step for smooth frame times)
                int spawnCap = Config.StrictBoundaryToBoundaryFlow && Graph.BoundaryEntryLanes.Length > 0
                    ? math.max(8, Graph.BoundaryEntryLanes.Length)
                    : math.max(4, budget - batchCount);
                int maxSpawnsThisStep = math.min(desired - activeCount, spawnCap);
                if (maxSpawnsThisStep > 0 && Graph.DrivableLanes.Length > 0)
                {
                    int spawned = 0;
                    for (int v = 0; v < cap && spawned < maxSpawnsThisStep; v++)
                    {
                        if (State.Active[v] != 0) continue;

                        int originLane = _fleetSpawner.PickOriginLaneWithClearance(
                            Graph, State, in Config, ref _rng, out VehicleType vType, out byte subLane);
                        if (originLane < 0) break;

                        int goalLane = _fleetSpawner.PickDestinationLane(Graph, in Config, ref _rng, originLane, vType);
                        _fleetSpawner.InitializeVehicleSlot(
                            Graph, State, in Config, GlobalMaxSpeedMps, ref _rng, ref _tripCounter,
                            _decisionBridge.ComputeInitialCooldown,
                            v, vType, originLane, 2.0f, subLane, goalLane, startWithCruiseSpeed: false);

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
                _fleetSpawner.ExecutePathBatchWithRetry(
                    Graph, State, Pathfinder, _pathRequestBatch,
                    in Config, ref _rng, ref _tripCounter, batchCount, maxRetries: 1);
            }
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
    }
}
