using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.TrafficAI.BrainAdapter;

namespace Project.TrafficAI.Meso
{
    /// <summary>
    /// Inspector-configurable BrainFramework scope for Voronoi meso region policies.
    /// Discovered automatically by BrainRuntimeEditor without modifying ThirdParty/BrainFramework.
    /// </summary>
    [Serializable]
    public sealed class MesoRegionScope : ConfiguredBrainScope<BrainContext, MesoRegionPolicyOutput>
    {
        public MesoRegionScope()
        {
        }
    }

    /// <summary>
    /// Diagnostic trace capturing the most recent BrainFramework evaluation for a single Voronoi region.
    /// </summary>
    public sealed class MesoRegionDecisionTrace
    {
        public int RegionId { get; }
        public string SnapshotId { get; }
        public int StepIndex { get; }
        public double SimulationTimeSec { get; }
        public MesoRegionSnapshot Snapshot { get; }
        public SafeBrainStepOutcome<MesoRegionPolicyOutput> Outcome { get; }
        public MesoRegionPolicyOutput EffectivePolicy { get; }

        public MesoRegionDecisionTrace(
            int regionId,
            string snapshotId,
            int stepIndex,
            double simulationTimeSec,
            MesoRegionSnapshot snapshot,
            SafeBrainStepOutcome<MesoRegionPolicyOutput> outcome,
            MesoRegionPolicyOutput effectivePolicy)
        {
            RegionId = regionId;
            SnapshotId = snapshotId;
            StepIndex = stepIndex;
            SimulationTimeSec = simulationTimeSec;
            Snapshot = snapshot;
            Outcome = outcome;
            EffectivePolicy = effectivePolicy;
        }
    }

    /// <summary>
    /// Bridges Project.Traffic.Meso.IMesoRegionPolicy to optional BrainFrameWork
    /// region policy scopes (either a shared default scope or per-region custom scopes).
    ///
    /// Guarantees:
    /// - Zero modifications to ThirdParty/BrainFramework/.
    /// - Read-only observation surface via lazy cached, sealed MesoRegionSnapshot.
    /// - Exception isolation & deterministic fallback to MesoRegionPolicyOutput.Default
    ///   (letting VoronoiMesoCoordinator keep its baseline policy) when a selector skips,
    ///   returns null, or throws, or when a brain throws or returns an uninitialized output.
    /// - Accurate tracking of evaluations, reads, provider evaluations, skips, fallbacks, and errors.
    /// </summary>
    public sealed class MesoRegionBrainAdapter : IMesoRegionPolicy
    {
        private readonly Dictionary<int, BrainScope<BrainContext, MesoRegionPolicyOutput>> _regionScopes =
            new Dictionary<int, BrainScope<BrainContext, MesoRegionPolicyOutput>>();

        private readonly Dictionary<int, IMesoRegionObservationProvider> _regionProviders =
            new Dictionary<int, IMesoRegionObservationProvider>();

        private readonly Dictionary<int, MesoRegionDecisionTrace> _tracesByRegion =
            new Dictionary<int, MesoRegionDecisionTrace>();

        public BrainScope<BrainContext, MesoRegionPolicyOutput> DefaultScope { get; set; }
        public Func<int, MesoRegionPolicyInput, IMesoRegionObservationProvider> ObservationProviderFactory { get; set; }
        public Func<long?> KnowledgeVersionProvider { get; set; }
        public Action<Exception> OnBrainError { get; set; }

        public BrainDecisionTelemetry Telemetry { get; }
        public MesoRegionDecisionTrace LastTrace { get; private set; }
        public MesoRegionSnapshot LastSnapshot { get; private set; }

        public long TotalEvaluations { get; private set; }
        public long TotalReads { get; private set; }
        public long TotalProviderEvaluations { get; private set; }
        public long TotalSkips { get; private set; }
        public long TotalFallbacks { get; private set; }
        public long TotalErrors { get; private set; }

        public bool HasAnyScope => DefaultScope != null || _regionScopes.Count > 0;

        public MesoRegionBrainAdapter(
            BrainScope<BrainContext, MesoRegionPolicyOutput> defaultScope = null,
            Func<int, MesoRegionPolicyInput, IMesoRegionObservationProvider> observationProviderFactory = null,
            Func<long?> knowledgeVersionProvider = null,
            Action<Exception> onBrainError = null,
            BrainDecisionTelemetry telemetry = null)
        {
            DefaultScope = defaultScope;
            ObservationProviderFactory = observationProviderFactory;
            KnowledgeVersionProvider = knowledgeVersionProvider;
            OnBrainError = onBrainError;
            Telemetry = telemetry ?? new BrainDecisionTelemetry();
        }

        public void SetRegionScope(int regionId, BrainScope<BrainContext, MesoRegionPolicyOutput> scope)
        {
            if (scope == null)
            {
                _regionScopes.Remove(regionId);
                return;
            }

            _regionScopes[regionId] = scope;
        }

        public bool RemoveRegionScope(int regionId)
        {
            return _regionScopes.Remove(regionId);
        }

        /// <summary>Remove per-region overrides without resetting the default, telemetry or traces.</summary>
        public void ClearRegionScopes()
        {
            _regionScopes.Clear();
        }

        public BrainScope<BrainContext, MesoRegionPolicyOutput> GetRegionScope(int regionId)
        {
            if (_regionScopes.TryGetValue(regionId, out BrainScope<BrainContext, MesoRegionPolicyOutput> scope))
                return scope;

            return DefaultScope;
        }

        public void SetRegionObservationProvider(int regionId, IMesoRegionObservationProvider provider)
        {
            if (provider == null)
            {
                _regionProviders.Remove(regionId);
                return;
            }

            _regionProviders[regionId] = provider;
        }

        public bool RemoveRegionObservationProvider(int regionId)
        {
            return _regionProviders.Remove(regionId);
        }

        public MesoRegionPolicyOutput EvaluateRegion(in MesoRegionPolicyInput input)
        {
            return EvaluateRegionDetailed(in input, out _);
        }

        public MesoRegionPolicyOutput EvaluateRegionDetailed(
            in MesoRegionPolicyInput input,
            out SafeBrainStepOutcome<MesoRegionPolicyOutput> outcome)
        {
            BrainScope<BrainContext, MesoRegionPolicyOutput> scope = GetRegionScope(input.RegionId);
            if (scope == null)
            {
                outcome = null;
                TotalEvaluations++;
                TotalSkips++;
                TotalFallbacks++;
                return MesoRegionPolicyOutput.Default;
            }

            IMesoRegionObservationProvider provider = ResolveProvider(in input);
            string snapshotId = $"meso:{input.StepIndex}:r{input.RegionId}";
            var snapshot = new MesoRegionSnapshot(snapshotId, input.RegionId, provider);

            return ExecuteWithSnapshot(scope, snapshot, input.RegionId, input.StepIndex, input.SimulationTimeSec, out outcome);
        }

        /// <summary>
        /// Evaluates the configured BrainScope for the given region against an explicit caller-provided
        /// IMesoRegionObservationProvider (e.g. a live MesoFlowTracker + commitments + requests feed).
        /// </summary>
        public MesoRegionPolicyOutput EvaluateRegionWithProvider(
            IMesoRegionObservationProvider provider,
            out SafeBrainStepOutcome<MesoRegionPolicyOutput> outcome)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));

            BrainScope<BrainContext, MesoRegionPolicyOutput> scope = GetRegionScope(provider.RegionId);
            if (scope == null)
            {
                outcome = null;
                TotalEvaluations++;
                TotalSkips++;
                TotalFallbacks++;
                return MesoRegionPolicyOutput.Default;
            }

            string snapshotId = $"meso:{provider.StepIndex}:r{provider.RegionId}";
            var snapshot = new MesoRegionSnapshot(snapshotId, provider.RegionId, provider);

            return ExecuteWithSnapshot(
                scope,
                snapshot,
                provider.RegionId,
                provider.StepIndex,
                provider.SimulationTimeSec,
                out outcome);
        }

        public bool TryGetLastTrace(int regionId, out MesoRegionDecisionTrace trace)
        {
            return _tracesByRegion.TryGetValue(regionId, out trace);
        }

        public void ClearTraces()
        {
            LastTrace = null;
            LastSnapshot = null;
            _tracesByRegion.Clear();
        }

        public void ResetTelemetry()
        {
            TotalEvaluations = 0L;
            TotalReads = 0L;
            TotalProviderEvaluations = 0L;
            TotalSkips = 0L;
            TotalFallbacks = 0L;
            TotalErrors = 0L;
            Telemetry.Reset();
            ClearTraces();
        }

        private IMesoRegionObservationProvider ResolveProvider(in MesoRegionPolicyInput input)
        {
            if (_regionProviders.TryGetValue(input.RegionId, out IMesoRegionObservationProvider explicitProvider))
                return explicitProvider;

            if (ObservationProviderFactory != null)
            {
                IMesoRegionObservationProvider created = ObservationProviderFactory(input.RegionId, input);
                if (created != null)
                    return created;
            }

            return new PolicyInputRegionObservationProvider(in input);
        }

        private MesoRegionPolicyOutput ExecuteWithSnapshot(
            BrainScope<BrainContext, MesoRegionPolicyOutput> scope,
            MesoRegionSnapshot snapshot,
            int regionId,
            int stepIndex,
            double simulationTimeSec,
            out SafeBrainStepOutcome<MesoRegionPolicyOutput> outcome)
        {
            long? knowledgeVersion = KnowledgeVersionProvider != null
                ? KnowledgeVersionProvider()
                : null;

            try
            {
                outcome = SafeBrainScopeRunner.StepSnapshotSafe(
                    scope,
                    snapshot,
                    MesoRegionPolicyOutput.Default,
                    knowledgeVersion,
                    OnBrainError,
                    sealSnapshotAfterStep: false);
            }
            finally
            {
                // SafeBrainScopeRunner only auto-seals TrafficWorldSnapshot; seal MesoRegionSnapshot here
                // unconditionally so dangling BrainContext references can never read stale state.
                snapshot.Seal();
            }

            MesoRegionPolicyOutput effective = outcome.Succeeded && outcome.EffectiveResult.HasOverride
                ? outcome.EffectiveResult
                : MesoRegionPolicyOutput.Default;

            TotalEvaluations++;
            TotalReads += snapshot.TotalReadCalls;
            TotalProviderEvaluations += snapshot.TotalProviderEvaluations;

            if (!outcome.Succeeded || outcome.Exception != null)
                TotalErrors++;
            if (outcome.WasSkippedBySelector)
                TotalSkips++;
            if (outcome.UsedFallback)
                TotalFallbacks++;

            Telemetry.Record(scope.Id, outcome);

            var trace = new MesoRegionDecisionTrace(
                regionId,
                snapshot.Id,
                stepIndex,
                simulationTimeSec,
                snapshot,
                outcome,
                effective);

            LastSnapshot = snapshot;
            LastTrace = trace;
            _tracesByRegion[regionId] = trace;
            return effective;
        }
    }

    /// <summary>
    /// Reusable read-only provider adapter backed by a live MesoFlowTracker plus optional
    /// commitments and inter-region requests snapshots. Zero coupling to Project.Runtime.MapData
    /// and zero mutation hooks into routing, signals, or vehicle state.
    /// </summary>
    public sealed class MesoFlowTrackerRegionObservationProvider : IMesoRegionObservationProvider
    {
        private readonly MesoFlowTracker _tracker;
        private readonly List<MovementFlowStats> _movementBuffer = new List<MovementFlowStats>();

        private MesoRegionPolicyInput _policyInput;
        private IReadOnlyList<MesoCommitment> _activeCommitments = Array.Empty<MesoCommitment>();
        private IReadOnlyList<InterRegionRequest> _incomingRequests = Array.Empty<InterRegionRequest>();
        private bool _movementsLoaded;
        private int _loadedRegionId = -1;

        public int RegionId => _policyInput.RegionId;
        public int StepIndex => _policyInput.StepIndex;
        public double SimulationTimeSec => _policyInput.SimulationTimeSec;
        public float DeltaTimeSec => _policyInput.DeltaTimeSec;

        public MesoFlowTrackerRegionObservationProvider(MesoFlowTracker tracker)
        {
            _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        }

        /// <summary>
        /// Refreshes this provider for a new simulation step and region before creating a MesoRegionSnapshot.
        /// Call once per region per step; the snapshot then caches every query lazily.
        /// </summary>
        public void PrepareStep(
            in MesoRegionPolicyInput policyInput,
            IReadOnlyList<MesoCommitment> activeCommitments = null,
            IReadOnlyList<InterRegionRequest> incomingRequests = null)
        {
            _policyInput = policyInput;
            _activeCommitments = activeCommitments ?? Array.Empty<MesoCommitment>();
            _incomingRequests = incomingRequests ?? Array.Empty<InterRegionRequest>();
            _movementsLoaded = false;
            _loadedRegionId = -1;
            _movementBuffer.Clear();
        }

        public IReadOnlyList<MovementFlowStats> GetMovementFlowStats(int regionId)
        {
            EnsureMovementsLoaded(regionId);
            return _movementBuffer.Count == 0
                ? Array.Empty<MovementFlowStats>()
                : _movementBuffer.ToArray();
        }

        public MesoQueueTrendSummary GetQueueTrend(int regionId)
        {
            EnsureMovementsLoaded(regionId);

            if (_movementBuffer.Count == 0)
            {
                return new MesoQueueTrendSummary(
                    _policyInput.MaxQueueLengthMeters,
                    _policyInput.MaxQueueTrendMetersPerSec,
                    _policyInput.MaxQueueTrendMetersPerSec > 0.15f,
                    _policyInput.MaxQueueTrendMetersPerSec < -0.15f,
                    false,
                    _policyInput.MinDownstreamClearanceMeters,
                    _policyInput.IsCongested);
            }

            float maxQueueLen = 0f;
            float maxQueueTrend = float.NegativeInfinity;
            bool anyGrowing = false;
            bool anyDraining = false;
            bool hasDedicatedQueue = false;
            float minClearance = float.PositiveInfinity;

            for (int i = 0; i < _movementBuffer.Count; i++)
            {
                MovementFlowStats m = _movementBuffer[i];
                if (m.QueueLengthMeters > maxQueueLen)
                    maxQueueLen = m.QueueLengthMeters;
                if (m.QueueLengthTrendMps > maxQueueTrend)
                    maxQueueTrend = m.QueueLengthTrendMps;
                if (m.IsQueueGrowing)
                    anyGrowing = true;
                if (m.IsQueueDraining)
                    anyDraining = true;
                if (m.IsDedicatedLane && m.QueueLengthMeters > 0f)
                    hasDedicatedQueue = true;
                if (m.DownstreamTailClearanceMeters < minClearance)
                    minClearance = m.DownstreamTailClearanceMeters;
            }

            if (float.IsNegativeInfinity(maxQueueTrend))
                maxQueueTrend = 0f;

            return new MesoQueueTrendSummary(
                maxQueueLen,
                maxQueueTrend,
                anyGrowing,
                anyDraining,
                hasDedicatedQueue,
                minClearance,
                _policyInput.IsCongested || anyGrowing);
        }

        public IReadOnlyList<MesoCommitment> GetActiveCommitments(int regionId)
        {
            return _activeCommitments;
        }

        public IReadOnlyList<InterRegionRequest> GetIncomingRequests(int regionId)
        {
            return _incomingRequests;
        }

        public MesoRegionPolicyInput GetPolicyInput(int regionId)
        {
            return _policyInput;
        }

        public MesoRegionSignalSummary GetSignalState(int regionId)
        {
            EnsureMovementsLoaded(regionId);

            if (_movementBuffer.Count == 0)
                return MesoRegionSignalSummary.FromHint(_policyInput.ActiveSignalHint);

            int green = 0;
            int yellow = 0;
            int red = 0;

            for (int i = 0; i < _movementBuffer.Count; i++)
            {
                switch (_movementBuffer[i].SignalState)
                {
                    case SignalColor.Green:
                        green++;
                        break;
                    case SignalColor.Yellow:
                        yellow++;
                        break;
                    case SignalColor.Red:
                    case SignalColor.AllRed:
                        red++;
                        break;
                }
            }

            return new MesoRegionSignalSummary(_policyInput.ActiveSignalHint, green, yellow, red);
        }

        private void EnsureMovementsLoaded(int regionId)
        {
            if (_movementsLoaded && _loadedRegionId == regionId)
                return;

            _movementBuffer.Clear();
            _tracker.GetRegionMovements(regionId, _movementBuffer);
            _loadedRegionId = regionId;
            _movementsLoaded = true;
        }
    }
}
