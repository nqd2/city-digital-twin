using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.TrafficAI.BrainAdapter;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace Project.TrafficAI.Meso
{
    /// <summary>
    /// Reusable live observation provider bridging a running VoronoiMesoCoordinator (flow metrics,
    /// active shared commitments, and incoming inter-region advisory requests) to MesoRegionSnapshot.
    /// Every query is loaded lazily on first read per region step and snapshotted cleanly so traces
    /// never alias mutable scratch buffers.
    /// </summary>
    public sealed class CoordinatorRegionObservationProvider : IMesoRegionObservationProvider
    {
        private readonly VoronoiMesoCoordinator _coordinator;
        private readonly MesoFlowTrackerRegionObservationProvider _flowProvider;
        private readonly List<MesoCommitment> _commitmentsBuffer = new List<MesoCommitment>(32);
        private readonly List<InterRegionRequest> _requestsBuffer = new List<InterRegionRequest>(32);

        private MesoRegionPolicyInput _policyInput;
        private bool _commitmentsLoaded;
        private int _loadedCommitmentsRegionId = -1;
        private bool _requestsLoaded;
        private int _loadedRequestsRegionId = -1;

        public int RegionId => _policyInput.RegionId;
        public int StepIndex => _policyInput.StepIndex;
        public double SimulationTimeSec => _policyInput.SimulationTimeSec;
        public float DeltaTimeSec => _policyInput.DeltaTimeSec;

        public CoordinatorRegionObservationProvider(VoronoiMesoCoordinator coordinator)
        {
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            if (coordinator.FlowTracker == null)
                throw new ArgumentException("Coordinator FlowTracker must not be null.", nameof(coordinator));

            _flowProvider = new MesoFlowTrackerRegionObservationProvider(coordinator.FlowTracker);
        }

        /// <summary>
        /// Refreshes step metadata and clears lazy caches before a new region snapshot is evaluated.
        /// Does NOT eagerly scan movements, commitments, or inter-region requests.
        /// </summary>
        public void PrepareStep(in MesoRegionPolicyInput policyInput)
        {
            _policyInput = policyInput;
            _commitmentsLoaded = false;
            _loadedCommitmentsRegionId = -1;
            _requestsLoaded = false;
            _loadedRequestsRegionId = -1;
            _flowProvider.PrepareStep(in policyInput);
        }

        public IReadOnlyList<MovementFlowStats> GetMovementFlowStats(int regionId)
        {
            return _flowProvider.GetMovementFlowStats(regionId);
        }

        public MesoQueueTrendSummary GetQueueTrend(int regionId)
        {
            return _flowProvider.GetQueueTrend(regionId);
        }

        public IReadOnlyList<MesoCommitment> GetActiveCommitments(int regionId)
        {
            if (!_commitmentsLoaded || _loadedCommitmentsRegionId != regionId)
            {
                _commitmentsBuffer.Clear();
                _coordinator.GetActiveCommitmentsForRegion(regionId, _commitmentsBuffer);
                _loadedCommitmentsRegionId = regionId;
                _commitmentsLoaded = true;
            }

            return _commitmentsBuffer.Count == 0
                ? Array.Empty<MesoCommitment>()
                : _commitmentsBuffer.ToArray();
        }

        public IReadOnlyList<InterRegionRequest> GetIncomingRequests(int regionId)
        {
            if (!_requestsLoaded || _loadedRequestsRegionId != regionId)
            {
                _requestsBuffer.Clear();
                _coordinator.GetActiveRequestsForRegion(regionId, _requestsBuffer, _policyInput.SimulationTimeSec);
                _loadedRequestsRegionId = regionId;
                _requestsLoaded = true;
            }

            return _requestsBuffer.Count == 0
                ? Array.Empty<InterRegionRequest>()
                : _requestsBuffer.ToArray();
        }

        public MesoRegionPolicyInput GetPolicyInput(int regionId)
        {
            return _flowProvider.GetPolicyInput(regionId);
        }

        public MesoRegionSignalSummary GetSignalState(int regionId)
        {
            return _flowProvider.GetSignalState(regionId);
        }
    }

    /// <summary>
    /// Opt-in MonoBehaviour host attaching VoronoiMesoCoordinator (and an optional BrainFramework
    /// region policy scope via MesoRegionBrainAdapter) to a TrafficSimulationManager.
    ///
    /// Design guarantees:
    /// - Strictly opt-in: no existing scene or TrafficSimulationManager default is modified.
    /// - Zero interference with TrafficBrainHost / AttachedDecisionProvider (uses engine.SetMesoCoordinator only).
    /// - Safe across enable/disable, destroy, and repeated TrafficSimulationManager.InitializeSimulation() reinits.
    /// - Optional BrainFramework integration: does NOT require a BrainRuntime component unless UseBrainPolicyScope is enabled.
    /// - Live region observations: when a BrainScope is active, MesoRegionSnapshot lazily reads real movement flow,
    ///   queue trend, active commitments, incoming inter-region requests, and read-only signal state.
    /// </summary>
    [MovedFrom(true, "Project.Runtime.Traffic.BrainAdapter.Meso", "Project.Runtime.Traffic.BrainAdapter", "TrafficMesoHost")]
    [DisallowMultipleComponent]
    public sealed class TrafficMesoHost : MonoBehaviour
    {
        [Header("Simulation Binding")]
        public TrafficSimulationHostBehaviour SimulationManager;
        [Tooltip("When true, binds automatically in OnEnable/Start and whenever SimulationManager re-initializes.")]
        public bool AutoBindOnEnable = true;

        [Header("Voronoi & Meso Coordinator Options")]
        public VoronoiBuilderOptions BuilderOptions = VoronoiBuilderOptions.Default;
        [Tooltip("Experimental (opt-in): enable dedicated-lane flow pacing. Disabled by default at host level because pacing has not yet passed the paired A/B congestion gate.")]
        public bool EnableExperimentalFlowPacing = false;
        public MesoCoordinatorOptions CoordinatorOptions = CreateDefaultHostCoordinatorOptions();
        public MesoFlowTrackerOptions FlowOptions = MesoFlowTrackerOptions.Default;

        [Header("Optional BrainFramework Region Policy")]
        [Tooltip("Opt-in: attach a BrainFrameWork region policy scope via MesoRegionBrainAdapter. Leave false for built-in rule-based meso policy.")]
        public bool UseBrainPolicyScope = false;
        [Tooltip("Optional BrainRuntime containing a ConfiguredBrainScope<BrainContext, MesoRegionPolicyOutput> matching RegionPolicyScopeId.")]
        public BrainRuntime BrainRuntime;
        public string RegionPolicyScopeId = MesoScopeIds.RegionPolicy;

        public VoronoiMesoCoordinator Coordinator { get; private set; }
        public VoronoiRegionMap RegionMap => Coordinator != null ? Coordinator.RegionMap : null;
        public MesoFlowTracker FlowTracker => Coordinator != null ? Coordinator.FlowTracker : null;
        public MesoRegionBrainAdapter BrainAdapter { get; private set; }
        public CoordinatorRegionObservationProvider LiveObservationProvider { get; private set; }
        public BrainDecisionTelemetry BrainTelemetry => BrainAdapter != null ? BrainAdapter.Telemetry : null;
        public MesoTelemetrySnapshot Telemetry => Coordinator != null ? Coordinator.Telemetry : default;

        public bool IsBound => _boundEngine != null && _boundEngine.IsInitialized && Coordinator != null &&
                               ReferenceEquals(_boundEngine.MesoCoordinator, Coordinator);
        public bool IsSubscribedToManager => _subscribedManager != null;

        public Func<long?> KnowledgeVersionProvider
        {
            get => _knowledgeVersionProvider;
            set
            {
                _knowledgeVersionProvider = value;
                if (BrainAdapter != null)
                {
                    BrainAdapter.KnowledgeVersionProvider = value;
                }
            }
        }

        private bool _hasStarted;
        private TrafficSimulationHostBehaviour _subscribedManager;
        private TrafficSimulationEngine _boundEngine;
        private Func<long?> _knowledgeVersionProvider;
        private BrainScope<BrainContext, MesoRegionPolicyOutput> _explicitDefaultScope;
        private readonly Dictionary<int, BrainScope<BrainContext, MesoRegionPolicyOutput>> _explicitRegionScopes =
            new Dictionary<int, BrainScope<BrainContext, MesoRegionPolicyOutput>>();

        private void OnEnable()
        {
            ResolveManagerAndSubscribe();
            if (AutoBindOnEnable && SimulationManager != null && SimulationManager.IsInitialized)
            {
                BindToSimulation(SimulationManager.Engine);
            }
        }

        private void Start()
        {
            _hasStarted = true;
            ResolveManagerAndSubscribe();
            if (!AutoBindOnEnable)
                return;

            if (!IsBound && SimulationManager != null && SimulationManager.IsInitialized)
            {
                BindToSimulation(SimulationManager.Engine);
            }
            else if (IsBound && UseBrainPolicyScope && _explicitDefaultScope == null &&
                     BrainAdapter != null && BrainAdapter.DefaultScope == null)
            {
                // Retry after all GameObject Awake() methods (including BrainRuntime.Awake) have completed.
                RefreshBrainAdapterBindings();
            }
        }

        private void OnDisable()
        {
            UnsubscribeFromManager();
            UnbindFromSimulation();
        }

        private void OnDestroy()
        {
            UnsubscribeFromManager();
            UnbindFromSimulation();
        }

        /// <summary>
        /// Safely rebinds this host to a different TrafficSimulationManager at runtime.
        /// Unsubscribes from any previous manager and detaches cleanly from its engine.
        /// </summary>
        public void SetSimulationManager(TrafficSimulationHostBehaviour manager)
        {
            if (ReferenceEquals(SimulationManager, manager) && ReferenceEquals(_subscribedManager, manager))
                return;

            UnsubscribeFromManager();
            UnbindFromSimulation();

            SimulationManager = manager;
            if (isActiveAndEnabled && manager != null)
            {
                SubscribeToManager(manager);
                if (AutoBindOnEnable && manager.IsInitialized)
                {
                    BindToSimulation(manager.Engine);
                }
            }
        }

        /// <summary>
        /// Attaches a fresh VoronoiMesoCoordinator to SimulationManager's currently initialized engine.
        /// </summary>
        public void BindToSimulation()
        {
            ResolveManagerAndSubscribe();
            if (SimulationManager == null)
            {
                Debug.LogWarning("[TrafficMesoHost] Cannot bind: TrafficSimulationManager is not assigned.");
                return;
            }

            if (!SimulationManager.IsInitialized)
            {
                // Will auto-bind when OnSimulationInitialized fires.
                return;
            }

            BindToSimulation(SimulationManager.Engine);
        }

        /// <summary>
        /// Builds a fresh VoronoiMesoCoordinator for the given engine's graph and attaches it safely.
        /// Safe to call repeatedly across reinitializations; detaches any prior engine owned by this host.
        /// Does NOT modify AttachedDecisionProvider or ColorVehiclesByBrain.
        /// </summary>
        public void BindToSimulation(TrafficSimulationEngine engine)
        {
            if (engine == null || !engine.IsInitialized)
            {
                Debug.LogWarning("[TrafficMesoHost] Cannot bind: TrafficSimulationEngine is null or not initialized.");
                return;
            }

            // Detach cleanly from any previous engine we owned without disturbing unrelated coordinators.
            UnbindFromSimulation();

            VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(engine.Graph, BuilderOptions);
            var coordinator = new VoronoiMesoCoordinator(
                engine.Graph,
                regionMap,
                BuildEffectiveCoordinatorOptions(),
                FlowOptions);

            var liveProvider = new CoordinatorRegionObservationProvider(coordinator);
            var adapter = new MesoRegionBrainAdapter(
                observationProviderFactory: (regionId, input) =>
                {
                    liveProvider.PrepareStep(in input);
                    return liveProvider;
                },
                knowledgeVersionProvider: _knowledgeVersionProvider,
                onBrainError: HandleBrainError);

            Coordinator = coordinator;
            LiveObservationProvider = liveProvider;
            BrainAdapter = adapter;

            ConfigureBrainScopesOnAdapter(adapter);
            ApplyAdapterToCoordinatorIfActive();

            engine.SetMesoCoordinator(coordinator);
            _boundEngine = engine;
        }

        /// <summary>
        /// Detaches this host's coordinator from its bound engine (if still initialized and still owned
        /// by this host). Never clears a coordinator attached externally by other code, and never
        /// touches the engine's per-vehicle DecisionProvider.
        /// </summary>
        public void UnbindFromSimulation()
        {
            if (_boundEngine != null &&
                Coordinator != null &&
                _boundEngine.IsInitialized &&
                ReferenceEquals(_boundEngine.MesoCoordinator, Coordinator))
            {
                _boundEngine.ClearMesoCoordinator();
            }

            _boundEngine = null;
            Coordinator = null;
            LiveObservationProvider = null;
            BrainAdapter = null;
        }

        /// <summary>
        /// Sets an optional default BrainFramework region policy scope from code.
        /// Passing null clears the explicit default scope and falls back to BrainRuntime (if enabled)
        /// or the built-in rule-based coordinator policy.
        /// </summary>
        public void SetRegionPolicyScope(BrainScope<BrainContext, MesoRegionPolicyOutput> scope)
        {
            _explicitDefaultScope = scope;
            RefreshBrainAdapterBindings();
        }

        /// <summary>
        /// Sets an optional per-region BrainFramework policy scope from code.
        /// Passing null removes that region's override.
        /// </summary>
        public void SetRegionPolicyScope(int regionId, BrainScope<BrainContext, MesoRegionPolicyOutput> scope)
        {
            if (scope == null)
                _explicitRegionScopes.Remove(regionId);
            else
                _explicitRegionScopes[regionId] = scope;

            RefreshBrainAdapterBindings();
        }

        /// <summary>
        /// Clears all explicit BrainFramework region policy scopes and disables Brain policy lookup
        /// until re-enabled via UseBrainPolicyScope or SetRegionPolicyScope.
        /// </summary>
        public void ClearRegionPolicyScopes()
        {
            _explicitDefaultScope = null;
            _explicitRegionScopes.Clear();
            UseBrainPolicyScope = false;

            if (BrainAdapter != null)
            {
                BrainAdapter.DefaultScope = null;
            }

            if (Coordinator != null)
            {
                Coordinator.ClearRegionPolicies();
            }
        }

        /// <summary>
        /// Enables or disables meso decision emission at runtime without destroying commitments or stats.
        /// </summary>
        public void SetMesoEnabled(bool enabled)
        {
            CoordinatorOptions.Enabled = enabled;
            if (Coordinator != null)
            {
                Coordinator.IsEnabled = enabled;
            }
        }

        /// <summary>
        /// Explicitly enables or disables experimental dedicated-lane flow pacing at the host level.
        /// Pacing defaults to off because it has not yet passed the paired A/B congestion gate.
        /// </summary>
        public void SetExperimentalFlowPacing(bool enabled)
        {
            EnableExperimentalFlowPacing = enabled;
            CoordinatorOptions.EnableFlowPacing = enabled;
            SyncOptionsToCoordinator();
        }

        /// <summary>
        /// Pushes Inspector-edited CoordinatorOptions (gated by EnableExperimentalFlowPacing) to the active coordinator.
        /// </summary>
        public void SyncOptionsToCoordinator()
        {
            if (Coordinator != null)
            {
                Coordinator.Options = BuildEffectiveCoordinatorOptions();
            }
        }

        private MesoCoordinatorOptions BuildEffectiveCoordinatorOptions()
        {
            MesoCoordinatorOptions opts = CoordinatorOptions;
            opts.EnableFlowPacing = EnableExperimentalFlowPacing;
            return opts;
        }

        private static MesoCoordinatorOptions CreateDefaultHostCoordinatorOptions()
        {
            MesoCoordinatorOptions opts = MesoCoordinatorOptions.Default;
            opts.EnableFlowPacing = false;
            return opts;
        }

        /// <summary>
        /// Resets coordinator state (goals, commitments, requests, refusals, flow tracker)
        /// and clears BrainFramework policy telemetry.
        /// </summary>
        public void ResetCoordinator()
        {
            Coordinator?.Reset();
            BrainAdapter?.ResetTelemetry();
        }

        private void HandleSimulationInitialized(TrafficSimulationEngine engine)
        {
            if (!AutoBindOnEnable)
                return;

            BindToSimulation(engine);
        }

        private void ResolveManagerAndSubscribe()
        {
            if (SimulationManager == null)
            {
                SimulationManager = GetComponent<TrafficSimulationHostBehaviour>();
            }

            if (SimulationManager != null)
            {
                SubscribeToManager(SimulationManager);
            }
        }

        private void SubscribeToManager(TrafficSimulationHostBehaviour manager)
        {
            if (manager == null || ReferenceEquals(_subscribedManager, manager))
                return;

            UnsubscribeFromManager();
            manager.OnSimulationInitialized += HandleSimulationInitialized;
            _subscribedManager = manager;
        }

        private void UnsubscribeFromManager()
        {
            if (_subscribedManager != null)
            {
                _subscribedManager.OnSimulationInitialized -= HandleSimulationInitialized;
                _subscribedManager = null;
            }
        }

        private void RefreshBrainAdapterBindings()
        {
            if (Coordinator == null || BrainAdapter == null)
                return;

            // Rebuild adapter cleanly if explicit per-region scopes were removed.
            var adapter = new MesoRegionBrainAdapter(
                observationProviderFactory: (regionId, input) =>
                {
                    LiveObservationProvider.PrepareStep(in input);
                    return LiveObservationProvider;
                },
                knowledgeVersionProvider: _knowledgeVersionProvider,
                onBrainError: HandleBrainError);

            BrainAdapter = adapter;
            ConfigureBrainScopesOnAdapter(adapter);
            ApplyAdapterToCoordinatorIfActive();
        }

        private void ConfigureBrainScopesOnAdapter(MesoRegionBrainAdapter adapter)
        {
            BrainScope<BrainContext, MesoRegionPolicyOutput> defaultScope = _explicitDefaultScope;

            if (defaultScope == null && UseBrainPolicyScope)
            {
                if (BrainRuntime == null)
                {
                    BrainRuntime = GetComponent<BrainRuntime>();
                }

                if (BrainRuntime != null)
                {
                    string scopeId = string.IsNullOrWhiteSpace(RegionPolicyScopeId)
                        ? MesoScopeIds.RegionPolicy
                        : RegionPolicyScopeId;

                    if (!BrainRuntime.TryGetScope(scopeId, out defaultScope) && _hasStarted)
                    {
                        Debug.LogWarning(
                            $"[TrafficMesoHost] BrainRuntime has no compatible scope '{scopeId}' " +
                            "(BrainContext -> MesoRegionPolicyOutput). Continuing with default rule-based meso policy.");
                    }
                }
                else if (_hasStarted)
                {
                    Debug.LogWarning(
                        "[TrafficMesoHost] UseBrainPolicyScope is enabled, but no BrainRuntime is assigned. " +
                        "Continuing with default rule-based meso policy.");
                }
            }

            adapter.DefaultScope = defaultScope;

            foreach (KeyValuePair<int, BrainScope<BrainContext, MesoRegionPolicyOutput>> kv in _explicitRegionScopes)
            {
                adapter.SetRegionScope(kv.Key, kv.Value);
            }
        }

        private void ApplyAdapterToCoordinatorIfActive()
        {
            if (Coordinator == null)
                return;

            Coordinator.ClearRegionPolicies();
            if (BrainAdapter != null && BrainAdapter.HasAnyScope)
            {
                Coordinator.SetDefaultRegionPolicy(BrainAdapter);
            }
        }

        private static void HandleBrainError(Exception ex)
        {
            if (ex != null)
            {
                Debug.LogError(
                    $"[TrafficMesoHost] Region BrainFramework policy error (fallback to baseline meso policy): {ex}");
            }
        }
    }
}
