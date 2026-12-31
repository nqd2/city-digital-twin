using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Multi-region Voronoi meso coordinator facade that sits above the Burst micro simulation:
    /// - Exactly one owning region per active vehicle at all times (instant transfer at road-length midpoint).
    /// - Shared commitments survive ownership handoff across regions with preserved wait time and priority.
    /// - Movement-based trend control (distinguishes growing vs draining queues; uses exact stop-line crossings).
    /// - Bounded B -> A pacing requests: only paces vehicles on DEDICATED lanes (never blocks shared lanes).
    /// - Distinguishes safety deferral (DeferredUnsafe) from driver refusal (RejectedUnwilling) and verifies
    ///   physical gap opening via lane occupancy checks before issuing lane-change goals.
    /// </summary>
    public sealed class VoronoiMesoCoordinator : IMesoCoordinator, IMesoGoalDispatchSink
    {
        private readonly TrafficGraphData _graph;
        private readonly VoronoiRegionMap _regionMap;
        private readonly MesoFlowTracker _flowTracker;
        private MesoCoordinatorOptions _options;

        private readonly Dictionary<int, IMesoRegionPolicy> _regionPolicies = new Dictionary<int, IMesoRegionPolicy>();
        private IMesoRegionPolicy _defaultRegionPolicy;

        private readonly RegionOwnershipTracker _ownershipTracker;
        private readonly CommitmentStore _commitmentStore;
        private readonly VehicleHandoffService _handoffService;
        private readonly InterRegionRequestProcessor _requestProcessor;
        private readonly RegionPolicyEvaluator _regionPolicyEvaluator;
        private readonly FlowPacingPolicy _flowPacingPolicy;
        private readonly GapCooperationPolicy _gapCooperationPolicy;
        private readonly LanePreparationPolicy _lanePreparationPolicy;

        private MesoGoal[] _vehicleGoals = Array.Empty<MesoGoal>();
        private readonly List<MesoGoalFeedback> _feedbackHistory = new List<MesoGoalFeedback>(256);
        private int _feedbackWriteCursor;
        private readonly MesoStepTelemetryCollector _telemetry = new MesoStepTelemetryCollector();

        public bool IsEnabled
        {
            get => _options.Enabled;
            set => _options.Enabled = value;
        }

        public MesoCoordinatorOptions Options
        {
            get => _options;
            set => _options = value;
        }

        public VoronoiRegionMap RegionMap => _regionMap;
        public MesoFlowTracker FlowTracker => _flowTracker;
        public MesoTelemetrySnapshot Telemetry => _telemetry.Snapshot;
        public int RefusalCount => _commitmentStore.RefusalCount;

        public VoronoiMesoCoordinator(
            TrafficGraphData graph,
            VoronoiRegionMap regionMap = null,
            MesoCoordinatorOptions? options = null,
            MesoFlowTrackerOptions? flowOptions = null)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _regionMap = regionMap ?? VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);
            _options = options ?? MesoCoordinatorOptions.Default;
            _flowTracker = new MesoFlowTracker(graph, _regionMap, flowOptions ?? MesoFlowTrackerOptions.Default);

            _ownershipTracker = new RegionOwnershipTracker(_regionMap);
            _commitmentStore = new CommitmentStore();
            _handoffService = new VehicleHandoffService(_ownershipTracker, _commitmentStore);
            _requestProcessor = new InterRegionRequestProcessor(_regionMap);
            _flowPacingPolicy = new FlowPacingPolicy(
                graph, _flowTracker, _requestProcessor, _ownershipTracker);
            _regionPolicyEvaluator = new RegionPolicyEvaluator(
                _regionMap, _flowTracker, _commitmentStore, _requestProcessor);
            _gapCooperationPolicy = new GapCooperationPolicy(_commitmentStore, _ownershipTracker);
            _lanePreparationPolicy = new LanePreparationPolicy(
                _commitmentStore, _ownershipTracker, _gapCooperationPolicy);

            _telemetry.Reset(_regionMap.RegionCount);
        }

        public void SetDefaultRegionPolicy(IMesoRegionPolicy policy)
        {
            _defaultRegionPolicy = policy;
        }

        public void SetRegionPolicy(int regionId, IMesoRegionPolicy policy)
        {
            if (regionId < 0) return;
            if (policy == null) _regionPolicies.Remove(regionId);
            else _regionPolicies[regionId] = policy;
        }

        public void ClearRegionPolicies()
        {
            _defaultRegionPolicy = null;
            _regionPolicies.Clear();
        }

        public void Reset()
        {
            _flowTracker.Reset();
            Array.Clear(_vehicleGoals, 0, _vehicleGoals.Length);
            _ownershipTracker.Reset();
            _commitmentStore.Reset();
            _requestProcessor.Reset();
            _flowPacingPolicy.Reset();
            _feedbackHistory.Clear();
            _feedbackWriteCursor = 0;
            _telemetry.Reset(_regionMap.RegionCount);
        }

        public void StepRegions(in MesoStepContext context)
        {
            if (!_options.Enabled || context.Graph == null || context.State == null)
                return;

            TrafficGraphData graph = context.Graph;
            TrafficSimulationState state = context.State;
            double simTime = context.SimulationTimeSec;
            float dt = context.DeltaTimeSec;

            EnsureCapacity(state.Capacity);

            // 1. Drain any exact stop-line crossings still queued (safe if OnStepCompleted didn't drain yet)
            DrainStopLineEvents(context.StopLineEvents, simTime);

            // 2. Update movement-based flow metrics ONCE per step from the single consistent snapshot
            _flowTracker.Update(graph, state, simTime, dt, detectCrossingsFromState: false);

            // 3. Reconcile ownership (instant midpoint transfer) and clean up recycled/completed slots
            _handoffService.ReconcileOwnershipAndHandoffs(
                graph, state, simTime, _telemetry, this);

            // 4. Reset per-step goals (commitments persist across steps!)
            for (int v = 0; v < state.Capacity; v++)
            {
                _vehicleGoals[v] = MesoGoal.None;
            }
            _flowPacingPolicy.ClearStepPacingFactors();

            // 5. Evaluate each region once: trend analysis, optional policy hook, and B -> A requests
            _regionPolicyEvaluator.EvaluateRegionsAndBuildRequests(
                graph, state, context.StepIndex, simTime, dt, in _options,
                _regionPolicies, _defaultRegionPolicy, _flowPacingPolicy);

            // 6. Advance existing shared commitments (wait accumulation, expiry, completion, physical gap check)
            if (_options.EnableLanePreparation || _options.EnableGapCooperation)
            {
                _lanePreparationPolicy.UpdateLanePreparationsAndCommitments(
                    graph, state, context.Config.Profile, simTime, dt, in _options,
                    _regionPolicyEvaluator.Outputs, _telemetry, this);
            }

            // 7. Apply bounded pacing on DEDICATED lanes (never hold shared lanes!) and green clearance
            if (_options.EnableFlowPacing)
            {
                _flowPacingPolicy.ApplyBoundedDedicatedLanePacing(
                    graph, state, context.Config.Profile, context.GlobalMaxSpeedMps, simTime,
                    in _options, _telemetry, this);
            }

            // 8. Prune finished commitments to keep coordination history bounded, then refresh telemetry counts
            _commitmentStore.PruneInactiveIfNeeded();
            RefreshTelemetryCounts(simTime);
        }

        public bool TryGetVehicleGoal(int vehicleId, uint tripId, double simTimeSec, out MesoGoal goal)
        {
            if (!_options.Enabled ||
                vehicleId < 0 ||
                vehicleId >= _vehicleGoals.Length ||
                tripId == 0u)
            {
                goal = MesoGoal.None;
                return false;
            }

            MesoGoal candidate = _vehicleGoals[vehicleId];
            if (candidate.Matches(vehicleId, tripId, simTimeSec))
            {
                goal = candidate;
                return true;
            }

            goal = MesoGoal.None;
            return false;
        }

        public void OnStepCompleted(int stepIndex, double simTimeSec)
        {
            // Stop-line events are drained at the start of the next StepRegions call
            // or explicitly via DrainStopLineEvents from engine/tests if desired.
        }

        public void DrainStopLineEvents(NativeQueue<StopLineCrossEvent> events, double simTimeSec)
        {
            if (!events.IsCreated) return;
            while (events.TryDequeue(out StopLineCrossEvent ev))
            {
                if (ev.TransitionIndex >= 0)
                {
                    _flowTracker.RecordStopLineCrossing(ev.TransitionIndex, simTimeSec);
                }
            }
        }

        public int GetVehicleOwnerRegion(int vehicleId) => _ownershipTracker.GetVehicleOwnerRegion(vehicleId);

        public bool TryGetActiveCommitment(ulong coordinationId, out MesoCommitment commitment) =>
            _commitmentStore.TryGetActiveCommitment(coordinationId, out commitment);

        public void GetActiveCommitments(List<MesoCommitment> output) =>
            _commitmentStore.GetActiveCommitments(output);

        public void GetActiveCommitmentsForRegion(int regionId, List<MesoCommitment> output) =>
            _commitmentStore.GetActiveCommitmentsForRegion(regionId, output);

        public void GetActiveRequestsForRegion(int regionId, List<InterRegionRequest> output, double simTimeSec) =>
            _requestProcessor.GetActiveRequestsForRegion(regionId, output, simTimeSec);

        public void GetRecentFeedback(List<MesoGoalFeedback> output)
        {
            if (output == null) return;
            output.Clear();
            output.AddRange(_feedbackHistory);
        }

        public bool HasRefusal(int vehicleId, uint tripId, ulong coordinationId, MesoGoalKind kind, ulong requestId = 0UL) =>
            _commitmentStore.HasRefusal(vehicleId, tripId, coordinationId, kind, requestId);

        public int GetGoalIssueCountForVehicle(int vehicleId, uint tripId, MesoGoalKind kind) =>
            _commitmentStore.GetGoalIssueCountForVehicle(vehicleId, tripId, kind);

        void IMesoGoalDispatchSink.AssignGoal(in MesoGoal goal)
        {
            if (!goal.IsValid || goal.VehicleId < 0 || goal.VehicleId >= _vehicleGoals.Length)
                return;

            _vehicleGoals[goal.VehicleId] = goal;
            _commitmentStore.IncrementGoalIssueCount(goal.VehicleId, goal.TripId, goal.Kind);
        }

        void IMesoGoalDispatchSink.ClearGoal(int vehicleIndex)
        {
            if ((uint)vehicleIndex < (uint)_vehicleGoals.Length)
                _vehicleGoals[vehicleIndex] = MesoGoal.None;
        }

        // Dispatch precedence is based on this step's assignments, not the public expiry check.
        bool IMesoGoalDispatchSink.HasActiveGoal(int vehicleIndex) =>
            (uint)vehicleIndex < (uint)_vehicleGoals.Length && _vehicleGoals[vehicleIndex].IsValid;

        void IMesoGoalDispatchSink.RecordFeedback(in MesoGoalFeedback feedback)
        {
            int cap = math.max(16, _options.FeedbackHistoryCapacity);
            if (_feedbackHistory.Count < cap)
            {
                _feedbackHistory.Add(feedback);
            }
            else
            {
                _feedbackHistory[_feedbackWriteCursor] = feedback;
                _feedbackWriteCursor = (_feedbackWriteCursor + 1) % cap;
            }
        }

        private void EnsureCapacity(int capacity)
        {
            _ownershipTracker.EnsureCapacity(capacity);

            if (_vehicleGoals.Length >= capacity) return;

            int oldLen = _vehicleGoals.Length;
            Array.Resize(ref _vehicleGoals, capacity);
            for (int i = oldLen; i < capacity; i++)
            {
                _vehicleGoals[i] = MesoGoal.None;
            }
        }

        private void RefreshTelemetryCounts(double simTime)
        {
            int activeGoals = 0;
            for (int v = 0; v < _vehicleGoals.Length; v++)
            {
                if (_vehicleGoals[v].IsValid && simTime <= _vehicleGoals[v].ExpirySimTimeSec)
                    activeGoals++;
            }

            _telemetry.RefreshCounts(_regionMap.RegionCount, activeGoals,
                _commitmentStore.CountAllActive(), _requestProcessor.CountAllActive(simTime));
        }
    }
}
