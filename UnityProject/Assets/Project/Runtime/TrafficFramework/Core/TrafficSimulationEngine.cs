using System;
using System.Collections.Generic;
using System.Diagnostics;
using Project.Traffic.Framework.Meso;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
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
        private readonly Dictionary<int, int[]> _reachableBoundaryExitsCache = new Dictionary<int, int[]>();

        private TrafficWorldObservationProvider _observationProvider;
        private ITrafficDecisionProvider _decisionProvider;
        private TrafficDecisionOptions _decisionOptions = TrafficDecisionOptions.Default;
        private IMesoCoordinator _mesoCoordinator;
        private bool _mesoAppliedLastStep;
        private VehicleControlOverride[] _lastProviderOverrides = Array.Empty<VehicleControlOverride>();
        private uint[] _lastProviderTripIds = Array.Empty<uint>();

        public bool IsInitialized => Graph != null && Graph.IsCreated && State != null && State.IsCreated;
        public int ActiveVehicleCount => Metrics.ActiveVehicles;
        public ITrafficDecisionProvider DecisionProvider => _decisionProvider;
        public ITrafficObservationProvider ObservationProvider => _observationProvider;
        public TrafficDecisionOptions DecisionOptions => _decisionOptions;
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
                try { SpawnInitialVehicles(TargetVehicleCount); }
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
            if (provider == null)
            {
                ClearDecisionProvider();
                return;
            }

            _decisionProvider = provider;
            _decisionOptions = new TrafficDecisionOptions
            {
                DecisionIntervalSec = math.max(0f, options.DecisionIntervalSec),
                EnableStaggeredUpdates = options.EnableStaggeredUpdates,
                MaxControlledVehicles = options.MaxControlledVehicles > 0 ? options.MaxControlledVehicles : int.MaxValue
            };

            if (State != null && State.IsCreated)
            {
                EnsureProviderCacheCapacity(State.Capacity);
                for (int i = 0; i < State.Capacity; i++)
                {
                    State.ControlOverrides[i] = VehicleControlOverride.None;
                    State.DecisionCooldowns[i] = ComputeInitialDecisionCooldown(i);
                    _lastProviderOverrides[i] = VehicleControlOverride.None;
                    _lastProviderTripIds[i] = 0u;
                }
            }
        }

        /// <summary>
        /// Detaches the external decision provider and clears all vehicle control overrides
        /// so pure zero-allocation Burst simulation resumes immediately.
        /// </summary>
        public void ClearDecisionProvider()
        {
            _decisionProvider = null;
            _decisionOptions = TrafficDecisionOptions.Default;

            if (State != null && State.IsCreated)
            {
                for (int i = 0; i < State.Capacity; i++)
                {
                    State.ControlOverrides[i] = VehicleControlOverride.None;
                    State.DecisionCooldowns[i] = 0f;
                }
            }
            for (int i = 0; i < _lastProviderOverrides.Length; i++)
            {
                _lastProviderOverrides[i] = VehicleControlOverride.None;
                _lastProviderTripIds[i] = 0u;
            }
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
                if (State.StopLineEvents.IsCreated)
                {
                    State.StopLineEvents.Clear();
                }
                if (_decisionProvider == null)
                {
                    for (int i = 0; i < State.Capacity; i++)
                    {
                        State.ControlOverrides[i] = VehicleControlOverride.None;
                    }
                }
                else
                {
                    RestoreCachedProviderOverrides();
                }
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

            bool hasMeso = _mesoCoordinator != null && _mesoCoordinator.IsEnabled;
            bool hasDecisionProvider = _decisionProvider != null;
            if (!hasMeso && _mesoAppliedLastStep)
            {
                _mesoAppliedLastStep = false;
                if (State.StopLineEvents.IsCreated)
                {
                    State.StopLineEvents.Clear();
                }
                if (!hasDecisionProvider)
                {
                    for (int i = 0; i < State.Capacity; i++)
                    {
                        State.ControlOverrides[i] = VehicleControlOverride.None;
                    }
                }
                else
                {
                    RestoreCachedProviderOverrides();
                }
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
                    EvaluateExternalDecisions(clampedDt, preserveExistingWhenDefault: hasMeso);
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

            if (_decisionProvider != null)
            {
                _decisionProvider.OnStepCompleted(_stepIndex, _simTimeSec);
            }

            _stepWatch.Stop();
            RefreshMetrics((float)_stepWatch.Elapsed.TotalMilliseconds);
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

        private void EnsureProviderCacheCapacity(int capacity)
        {
            if (_lastProviderOverrides.Length >= capacity) return;
            int oldLen = _lastProviderOverrides.Length;
            Array.Resize(ref _lastProviderOverrides, capacity);
            Array.Resize(ref _lastProviderTripIds, capacity);
            for (int i = oldLen; i < capacity; i++)
            {
                _lastProviderOverrides[i] = VehicleControlOverride.None;
                _lastProviderTripIds[i] = 0u;
            }
        }

        private void RestoreCachedProviderOverrides()
        {
            int cap = State.Capacity;
            EnsureProviderCacheCapacity(cap);
            for (int v = 0; v < cap; v++)
            {
                if (State.Active[v] != 0 && _lastProviderTripIds[v] == State.Behavior[v].TripId)
                {
                    State.ControlOverrides[v] = _lastProviderOverrides[v];
                }
                else
                {
                    State.ControlOverrides[v] = VehicleControlOverride.None;
                    _lastProviderOverrides[v] = VehicleControlOverride.None;
                    _lastProviderTripIds[v] = 0u;
                }
            }
        }

        private static VehicleControlOverride MergeOverrides(in VehicleControlOverride baseOv, in VehicleControlOverride topOv)
        {
            if (!topOv.HasAny) return baseOv;
            VehicleControlOverride merged = baseOv;
            if (topOv.HasLongitudinal)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagLongitudinal;
                merged.LongitudinalMode = topOv.LongitudinalMode;
                merged.JunctionIntent = topOv.JunctionIntent;
                merged.TargetSpeedMps = topOv.TargetSpeedMps;
                merged.AccelerationMps2 = topOv.AccelerationMps2;
            }
            if (topOv.HasLateral)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagLateral;
                merged.LateralIntent = topOv.LateralIntent;
                merged.TargetSubLaneIndex = topOv.TargetSubLaneIndex;
                merged.RespectSafetyGap = topOv.RespectSafetyGap;
                merged.TargetLateralOffset = topOv.TargetLateralOffset;
            }
            if (topOv.HasRouting)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagRouting;
                merged.PreferredTransitionIndex = topOv.PreferredTransitionIndex;
            }
            return merged;
        }

        private void EvaluateExternalDecisions(float dt, bool preserveExistingWhenDefault)
        {
            float interval = _decisionOptions.DecisionIntervalSec;
            int maxControlled = _decisionOptions.MaxControlledVehicles > 0
                ? _decisionOptions.MaxControlledVehicles
                : int.MaxValue;
            int controlledCount = 0;
            int cap = State.Capacity;
            EnsureProviderCacheCapacity(cap);

            for (int v = 0; v < cap; v++)
            {
                if (State.Active[v] == 0)
                {
                    _lastProviderOverrides[v] = VehicleControlOverride.None;
                    _lastProviderTripIds[v] = 0u;
                    continue;
                }

                uint tripId = State.Behavior[v].TripId;
                if (_lastProviderTripIds[v] != tripId)
                {
                    _lastProviderOverrides[v] = VehicleControlOverride.None;
                    _lastProviderTripIds[v] = tripId;
                }

                VehicleType vType = State.Types[v];
                if (!_decisionProvider.ShouldControlVehicle(v, vType))
                {
                    _lastProviderOverrides[v] = VehicleControlOverride.None;
                    if (!preserveExistingWhenDefault)
                    {
                        State.ControlOverrides[v] = VehicleControlOverride.None;
                    }
                    continue;
                }

                if (controlledCount >= maxControlled)
                {
                    _lastProviderOverrides[v] = VehicleControlOverride.None;
                    if (!preserveExistingWhenDefault)
                    {
                        State.ControlOverrides[v] = VehicleControlOverride.None;
                    }
                    continue;
                }

                controlledCount++;

                if (interval > 0f)
                {
                    float remaining = State.DecisionCooldowns[v] - dt;
                    if (remaining > 0f)
                    {
                        State.DecisionCooldowns[v] = remaining;
                        if (preserveExistingWhenDefault && _lastProviderOverrides[v].HasAny)
                        {
                            // Keep staggered provider override on top of current meso goal during cooldown ticks
                            State.ControlOverrides[v] = MergeOverrides(State.ControlOverrides[v], _lastProviderOverrides[v]);
                        }
                        continue;
                    }
                    State.DecisionCooldowns[v] = interval;
                }

                VehicleDecisionSet decision = _decisionProvider.EvaluateVehicle(v, _observationProvider);
                VehicleControlOverride providerOv = VehicleControlOverride.FromDecisionSet(in decision);
                _lastProviderOverrides[v] = providerOv;
                _lastProviderTripIds[v] = tripId;

                if (!preserveExistingWhenDefault)
                {
                    State.ControlOverrides[v] = providerOv;
                }
                else if (providerOv.HasAny)
                {
                    State.ControlOverrides[v] = MergeOverrides(State.ControlOverrides[v], providerOv);
                }
            }
        }

        private float ComputeInitialDecisionCooldown(int slot)
        {
            if (_decisionProvider == null || !_decisionOptions.EnableStaggeredUpdates || _decisionOptions.DecisionIntervalSec <= 0f)
            {
                return 0f;
            }
            return (slot * 0.033f) % _decisionOptions.DecisionIntervalSec;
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
            State.ControlOverrides[slot] = VehicleControlOverride.None;
            State.DecisionCooldowns[slot] = ComputeInitialDecisionCooldown(slot);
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

            uint tripId = ++_tripCounter;
            State.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = tripId,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = 0,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = 1.0f,
                CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(Config.RandomSeed, tripId),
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
            for (int i = 0; i < _lastProviderOverrides.Length; i++)
            {
                _lastProviderOverrides[i] = VehicleControlOverride.None;
                _lastProviderTripIds[i] = 0u;
            }
            if (State.StopLineEvents.IsCreated)
            {
                State.StopLineEvents.Clear();
            }
            _mesoCoordinator?.Reset();
            _totalCompletedTrips = 0;
            if (TargetVehicleCount > 0 && Graph.DrivableLanes.Length > 0)
            {
                SpawnInitialVehicles(TargetVehicleCount);
            }
            RefreshMetrics(0f);
        }

        private struct InitialPlace
        {
            public int Lane;
            public float Distance;
            public byte SubLane;
            public VehicleType Type;
            public float2 Center, Forward;
            public float HalfLength, HalfWidth;

            public bool Overlaps(InitialPlace other)
            {
                float2 delta = other.Center - Center;
                float reach = HalfLength + HalfWidth + other.HalfLength + other.HalfWidth;
                if (math.lengthsq(delta) > reach * reach) return false;
                return !Separated(delta, other) && !other.Separated(delta, this);
            }

            // Separating axes for oriented footprints, including where two ways overlap.
            private bool Separated(float2 delta, InitialPlace other)
            {
                float2 right = new float2(Forward.y, -Forward.x);
                float c = math.abs(math.dot(Forward, other.Forward));
                float s = math.abs(math.dot(right, other.Forward));
                return math.abs(math.dot(delta, Forward)) >= HalfLength + other.HalfLength * c + other.HalfWidth * s ||
                       math.abs(math.dot(delta, right)) >= HalfWidth + other.HalfWidth * c + other.HalfLength * s;
            }
        }

        private void SpawnRandomFleet(int target)
        {
            // Generate feasible rows first, then sample without replacement. Under heavy
            // demand prefer motorbike rows rather than shortening or stacking vehicles.
            var candidates = new List<InitialPlace>();
            var places = new List<InitialPlace>(target);
            for (int pass = 0; pass < 3 && places.Count < target; pass++)
            {
                candidates.Clear();
                places.Clear();
                foreach (int index in Graph.DrivableLanes)
                {
                    LaneData lane = Graph.Lanes[index];
                    if ((lane.Flags & (byte)LaneFlags.DeadEndTrap) != 0 || lane.Layer != 0) continue;
                    float cursor = _rng.NextFloat(0.5f, 1.7f);
                    while (cursor < lane.Length)
                    {
                        VehicleType type = Config.SampleVehicleType(ref _rng);
                        if (pass > 0 && (pass == 2 || _rng.NextFloat() < 0.7f)) type = VehicleType.Motorbike;
                        if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(type)) == 0) type = VehicleType.Motorbike;
                        if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(type)) == 0) break;
                        VehicleSpec spec = VehicleSpec.Get(type, Config.Profile);
                        if (cursor + spec.Length + 0.5f > lane.Length) break;
                        int columns = spec.CanUseSubLane != 0 ? lane.SubLaneCount : 1;
                        for (byte column = 0; column < columns; column++)
                        {
                            float distance = cursor + spec.Length * 0.5f + _rng.NextFloat(0f, 0.24f);
                            TrafficGraphQueries.EvaluatePolyline(Graph.LaneCenterlinePoints, Graph.LaneCenterlineCumDist,
                                lane.CenterlineStart, lane.CenterlineCount, distance, lane.EntryPosition, lane.EntryForward,
                                out float3 pos, out float3 forward);
                            float offset = TrafficGraphQueries.ComputeSubLaneOffset(lane, type, spec, column, Config.Profile);
                            candidates.Add(new InitialPlace {
                                Lane = index, Distance = distance, SubLane = column, Type = type,
                                Center = pos.xz + new float2(forward.z, -forward.x) * offset,
                                Forward = math.normalizesafe(forward.xz), HalfLength = spec.Length * 0.5f + 0.04f,
                                HalfWidth = spec.Width * 0.5f + 0.03f
                            });
                        }
                        cursor += spec.Length + spec.MinGap + _rng.NextFloat(0f, 0.25f);
                    }
                }
                for (int n = candidates.Count; n > 0 && places.Count < target; n--)
                {
                    int pick = _rng.NextInt(n);
                    InitialPlace place = candidates[pick];
                    candidates[pick] = candidates[n - 1];
                    bool blocked = false;
                    foreach (var used in places)
                        if (place.Overlaps(used)) { blocked = true; break; }
                    if (!blocked) places.Add(place);
                }
            }
            if (places.Count < target)
                throw new InvalidOperationException($"Found only {places.Count} non-overlapping starting positions for {target} vehicles.");

            int batch = 0;
            for (int slot = 0; slot < places.Count; slot++)
            {
                InitialPlace p = places[slot];
                bool atExit = (Graph.Lanes[p.Lane].Flags & (byte)LaneFlags.BoundaryExit) != 0;
                int goal = atExit ? p.Lane : PickDestinationLane(p.Lane);
                InitializeVehicleSlot(slot, p.Type, p.Lane, p.Distance, p.SubLane, goal, startWithCruiseSpeed: false);
                var k = State.Kinematics[slot];
                k.Speed = 0f;
                State.Kinematics[slot] = k;
                if (goal != p.Lane)
                    _pathRequestBatch[batch++] = new PathfindRequest { VehicleId = slot, StartLaneIndex = p.Lane,
                        GoalLaneIndex = goal, VehicleType = p.Type, Seed = ++_tripCounter };
            }
            if (batch > 0) ExecutePathBatchWithRetry(batch, maxRetries: 3);
        }

        private void SpawnInitialVehicles(int count)
        {
            if (Config.RandomizeInitialFleet)
            {
                SpawnRandomFleet(math.min(count, State.Capacity));
                return;
            }
            if (Config.StrictBoundaryToBoundaryFlow && Graph.BoundaryEntryLanes.Length > 0)
            {
                // Spawn only an initial wave right at the outer boundary entry lanes; continuous demand streams the rest in
                int entryCount = Graph.BoundaryEntryLanes.Length;
                int initialWave = math.min(math.min(count, entryCount), State.Capacity);
                int initBatch = 0;
                int spawnedCount = 0;

                for (int i = 0; i < entryCount && spawnedCount < initialWave; i++)
                {
                    int laneIdx = Graph.BoundaryEntryLanes[i];
                    LaneData lane = Graph.Lanes[laneIdx];
                    VehicleType vType = Config.SampleVehicleType(ref _rng);
                    VehicleSpec spec = VehicleSpec.Get(vType, Config.Profile);

                    if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                    {
                        vType = VehicleType.Motorbike;
                        spec = VehicleSpec.Get(vType, Config.Profile);
                    }
                    if (lane.Length < spec.Length + 3.0f) continue;

                    int slot = spawnedCount;
                    byte subLane = SampleSubLane(lane, spec);
                    int goalLane = PickDestinationLane(laneIdx);
                    InitializeVehicleSlot(slot, vType, laneIdx, 2.0f, subLane, goalLane, startWithCruiseSpeed: true);

                    if (initBatch < _pathRequestBatch.Length && goalLane != laneIdx)
                    {
                        _pathRequestBatch[initBatch++] = new PathfindRequest
                        {
                            VehicleId = slot,
                            StartLaneIndex = laneIdx,
                            GoalLaneIndex = goalLane,
                            VehicleType = vType,
                            Seed = ++_tripCounter
                        };
                    }
                    spawnedCount++;
                }

                if (initBatch > 0)
                {
                    ExecutePathBatchWithRetry(initBatch, maxRetries: 3);
                }
                return;
            }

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
            State.ControlOverrides[slot] = VehicleControlOverride.None;
            State.DecisionCooldowns[slot] = ComputeInitialDecisionCooldown(slot);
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

            uint tripId = ++_tripCounter;
            State.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = tripId,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = reckless,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = speedPref,
                CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(Config.RandomSeed, tripId),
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
            bool strictBoundary = Config.StrictBoundaryToBoundaryFlow && Graph.BoundaryEntryLanes.Length > 0;
            bool useBoundary = strictBoundary || (Graph.BoundaryEntryLanes.Length > 0 && _rng.NextFloat() < 0.45f);
            int poolLen = useBoundary ? Graph.BoundaryEntryLanes.Length : corePool.Length;
            if (poolLen == 0) return -1;

            int maxAttempts = strictBoundary ? math.max(12, poolLen) : 12;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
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
            if (Config.StrictBoundaryToBoundaryFlow && Graph.BoundaryExitLanes.Length > 0)
            {
                int[] reachableExits = GetReachableBoundaryExits(originLane);
                if (reachableExits != null && reachableExits.Length > 0)
                {
                    return reachableExits[_rng.NextInt(0, reachableExits.Length)];
                }

                int exitCount = Graph.BoundaryExitLanes.Length;
                int fallback = Graph.BoundaryExitLanes[_rng.NextInt(0, exitCount)];
                for (int attempt = 0; attempt < math.max(12, exitCount); attempt++)
                {
                    int cand = Graph.BoundaryExitLanes[_rng.NextInt(0, exitCount)];
                    if (cand != originLane) return cand;
                }
                return fallback;
            }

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

        private int[] GetReachableBoundaryExits(int originLane)
        {
            if (originLane < 0 || originLane >= Graph.Lanes.Length)
                return Array.Empty<int>();

            if (_reachableBoundaryExitsCache.TryGetValue(originLane, out int[] cached))
                return cached;

            var exitSet = new HashSet<int>();
            for (int i = 0; i < Graph.BoundaryExitLanes.Length; i++)
            {
                exitSet.Add(Graph.BoundaryExitLanes[i]);
            }

            long originSeg = Graph.Lanes[originLane].ParentSegmentId;
            float3 originEntryPos = Graph.Lanes[originLane].EntryPosition;
            const float minCrossMapDistSq = 80f * 80f;
            var visited = new HashSet<int> { originLane };
            var queue = new Queue<int>();
            queue.Enqueue(originLane);

            var distantExits = new List<int>();
            var preferredExits = new List<int>();
            var anyExits = new List<int>();

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                LaneData curLane = Graph.Lanes[cur];

                if (cur != originLane && exitSet.Contains(cur))
                {
                    anyExits.Add(cur);
                    if (curLane.ParentSegmentId != originSeg)
                    {
                        preferredExits.Add(cur);
                        float dx = curLane.ExitPosition.x - originEntryPos.x;
                        float dz = curLane.ExitPosition.z - originEntryPos.z;
                        if (dx * dx + dz * dz >= minCrossMapDistSq)
                        {
                            distantExits.Add(cur);
                        }
                    }
                }

                // Traverse outgoing directed transitions ONLY (matches TrafficPathfinder graph!)
                int trEnd = curLane.TransitionStart + curLane.TransitionCount;
                for (int t = curLane.TransitionStart; t < trEnd; t++)
                {
                    int next = Graph.Transitions[t].ToLaneIndex;
                    if (next >= 0 && next < Graph.Lanes.Length && visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            int[] result = distantExits.Count > 0
                ? distantExits.ToArray()
                : (preferredExits.Count > 0 ? preferredExits.ToArray() : anyExits.ToArray());
            _reachableBoundaryExitsCache[originLane] = result;
            return result;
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
            _mesoCoordinator = null;
            _mesoAppliedLastStep = false;
            _decisionProvider = null;
            _observationProvider = null;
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
