using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using Project.Traffic.Framework.Meso;

namespace Project.Runtime.Traffic.BrainAdapter.Meso
{
    /// <summary>
    /// Read-only observation source backing a MesoRegionSnapshot for a single Voronoi region step.
    /// Exposes no route modification, signal override, or direct vehicle steering hooks.
    /// </summary>
    public interface IMesoRegionObservationProvider
    {
        int RegionId { get; }
        int StepIndex { get; }
        double SimulationTimeSec { get; }
        float DeltaTimeSec { get; }

        IReadOnlyList<MovementFlowStats> GetMovementFlowStats(int regionId);
        MesoQueueTrendSummary GetQueueTrend(int regionId);
        IReadOnlyList<MesoCommitment> GetActiveCommitments(int regionId);
        IReadOnlyList<InterRegionRequest> GetIncomingRequests(int regionId);
        MesoRegionPolicyInput GetPolicyInput(int regionId);
        MesoRegionSignalSummary GetSignalState(int regionId);
    }

    /// <summary>
    /// Lightweight read-only provider wrapping a single MesoRegionPolicyInput when a full
    /// MesoFlowTracker / coordinator state feed is not attached.
    /// </summary>
    public sealed class PolicyInputRegionObservationProvider : IMesoRegionObservationProvider
    {
        private readonly MesoRegionPolicyInput _input;

        public int RegionId => _input.RegionId;
        public int StepIndex => _input.StepIndex;
        public double SimulationTimeSec => _input.SimulationTimeSec;
        public float DeltaTimeSec => _input.DeltaTimeSec;

        public PolicyInputRegionObservationProvider(in MesoRegionPolicyInput input)
        {
            _input = input;
        }

        public IReadOnlyList<MovementFlowStats> GetMovementFlowStats(int regionId)
        {
            return Array.Empty<MovementFlowStats>();
        }

        public MesoQueueTrendSummary GetQueueTrend(int regionId)
        {
            return new MesoQueueTrendSummary(
                maxQueueLengthMeters: _input.MaxQueueLengthMeters,
                maxQueueTrendMetersPerSec: _input.MaxQueueTrendMetersPerSec,
                isAnyQueueGrowing: _input.MaxQueueTrendMetersPerSec > 0.15f,
                isAnyQueueDraining: _input.MaxQueueTrendMetersPerSec < -0.15f,
                hasDedicatedLaneQueue: false,
                minDownstreamClearanceMeters: _input.MinDownstreamClearanceMeters,
                isCongested: _input.IsCongested);
        }

        public IReadOnlyList<MesoCommitment> GetActiveCommitments(int regionId)
        {
            return Array.Empty<MesoCommitment>();
        }

        public IReadOnlyList<InterRegionRequest> GetIncomingRequests(int regionId)
        {
            return Array.Empty<InterRegionRequest>();
        }

        public MesoRegionPolicyInput GetPolicyInput(int regionId)
        {
            return _input;
        }

        public MesoRegionSignalSummary GetSignalState(int regionId)
        {
            return MesoRegionSignalSummary.FromHint(_input.ActiveSignalHint);
        }
    }

    /// <summary>
    /// Lazy, per-step cached, sealable IWorldSnapshot for a single Voronoi meso region.
    ///
    /// Boxing & allocation discipline:
    /// - Reference-type queries (movement stats, commitments, requests) never box.
    /// - Value-type queries (queue trend, policy input, signal state) cache a single boxed object
    ///   slot on FIRST lazy evaluation only — repeated reads across selector + brain incur zero
    ///   extra boxing, and unread queries incur zero boxing and zero provider calls.
    /// - Read-audit tracking uses a compact integer bitmask and fixed int counters (no object dictionary).
    /// </summary>
    public sealed class MesoRegionSnapshot : IWorldSnapshot
    {
        private readonly IMesoRegionObservationProvider _provider;
        private readonly int _regionId;

        private bool _isSealed;
        private int _computedMask;

        // Per-query read counters (fixed ints, zero heap/boxing overhead)
        private int _readsMovementFlowStats;
        private int _readsQueueTrend;
        private int _readsActiveCommitments;
        private int _readsIncomingRequests;
        private int _readsPolicyInput;
        private int _readsSignalState;

        // Reference-type cached query values (zero boxing)
        private IReadOnlyList<MovementFlowStats> _movementFlowStats;
        private IReadOnlyList<MesoCommitment> _activeCommitments;
        private IReadOnlyList<InterRegionRequest> _incomingRequests;

        // Value-type cached query values (typed fields + single-box cache slot for repeated Read<T> calls)
        private MesoQueueTrendSummary _queueTrend;
        private object _boxedQueueTrend;

        private MesoRegionPolicyInput _policyInput;
        private object _boxedPolicyInput;

        private MesoRegionSignalSummary _signalState;
        private object _boxedSignalState;

        public string Id { get; }
        public int RegionId => _regionId;
        public int StepIndex => _provider.StepIndex;
        public double SimulationTimeSec => _provider.SimulationTimeSec;
        public float DeltaTimeSec => _provider.DeltaTimeSec;
        public bool IsSealed => _isSealed;

        public int ComputedQueryMask => _computedMask;
        public bool WasMovementFlowStatsComputed => (_computedMask & MesoQueries.BitMovementFlowStats) != 0;
        public bool WasQueueTrendComputed => (_computedMask & MesoQueries.BitQueueTrend) != 0;
        public bool WasActiveCommitmentsComputed => (_computedMask & MesoQueries.BitActiveCommitments) != 0;
        public bool WasIncomingRequestsComputed => (_computedMask & MesoQueries.BitIncomingRequests) != 0;
        public bool WasPolicyInputComputed => (_computedMask & MesoQueries.BitPolicyInput) != 0;
        public bool WasSignalStateComputed => (_computedMask & MesoQueries.BitSignalState) != 0;

        public int TotalReadCalls { get; private set; }
        public int TotalProviderEvaluations { get; private set; }

        public MesoRegionSnapshot(
            string id,
            int regionId,
            IMesoRegionObservationProvider provider)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("A snapshot ID is required.", nameof(id));

            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            Id = id;
            _regionId = regionId;
        }

        public static MesoRegionSnapshot FromPolicyInput(in MesoRegionPolicyInput input)
        {
            string id = $"meso:{input.StepIndex}:r{input.RegionId}";
            return new MesoRegionSnapshot(id, input.RegionId, new PolicyInputRegionObservationProvider(in input));
        }

        /// <summary>
        /// Permanently seals this snapshot after step completion so no unclosed BrainContext
        /// can read stale region state after the simulation step finishes.
        /// </summary>
        public void Seal()
        {
            _isSealed = true;
        }

        public int GetReadCount(string queryId)
        {
            if (string.IsNullOrEmpty(queryId))
                return 0;

            if (string.Equals(queryId, MesoQueries.MovementFlowStats.Id, StringComparison.Ordinal))
                return _readsMovementFlowStats;
            if (string.Equals(queryId, MesoQueries.QueueTrend.Id, StringComparison.Ordinal))
                return _readsQueueTrend;
            if (string.Equals(queryId, MesoQueries.ActiveCommitments.Id, StringComparison.Ordinal))
                return _readsActiveCommitments;
            if (string.Equals(queryId, MesoQueries.IncomingRequests.Id, StringComparison.Ordinal))
                return _readsIncomingRequests;
            if (string.Equals(queryId, MesoQueries.PolicyInput.Id, StringComparison.Ordinal))
                return _readsPolicyInput;
            if (string.Equals(queryId, MesoQueries.SignalState.Id, StringComparison.Ordinal))
                return _readsSignalState;

            return 0;
        }

        public T Read<T>(WorldQuery<T> query)
        {
            if (_isSealed)
            {
                throw new InvalidOperationException(
                    $"MesoRegionSnapshot '{Id}' has been sealed after step completion and can no longer be read.");
            }

            if (query == null)
                throw new ArgumentNullException(nameof(query));

            if (ReferenceEquals(query, MesoQueries.MovementFlowStats))
            {
                TotalReadCalls++;
                _readsMovementFlowStats++;
                if ((_computedMask & MesoQueries.BitMovementFlowStats) == 0)
                {
                    _movementFlowStats = _provider.GetMovementFlowStats(_regionId)
                        ?? Array.Empty<MovementFlowStats>();
                    _computedMask |= MesoQueries.BitMovementFlowStats;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_movementFlowStats;
            }

            if (ReferenceEquals(query, MesoQueries.QueueTrend))
            {
                TotalReadCalls++;
                _readsQueueTrend++;
                if ((_computedMask & MesoQueries.BitQueueTrend) == 0)
                {
                    _queueTrend = _provider.GetQueueTrend(_regionId);
                    _boxedQueueTrend = _queueTrend;
                    _computedMask |= MesoQueries.BitQueueTrend;
                    TotalProviderEvaluations++;
                }

                return (T)_boxedQueueTrend;
            }

            if (ReferenceEquals(query, MesoQueries.ActiveCommitments))
            {
                TotalReadCalls++;
                _readsActiveCommitments++;
                if ((_computedMask & MesoQueries.BitActiveCommitments) == 0)
                {
                    _activeCommitments = _provider.GetActiveCommitments(_regionId)
                        ?? Array.Empty<MesoCommitment>();
                    _computedMask |= MesoQueries.BitActiveCommitments;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_activeCommitments;
            }

            if (ReferenceEquals(query, MesoQueries.IncomingRequests))
            {
                TotalReadCalls++;
                _readsIncomingRequests++;
                if ((_computedMask & MesoQueries.BitIncomingRequests) == 0)
                {
                    _incomingRequests = _provider.GetIncomingRequests(_regionId)
                        ?? Array.Empty<InterRegionRequest>();
                    _computedMask |= MesoQueries.BitIncomingRequests;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_incomingRequests;
            }

            if (ReferenceEquals(query, MesoQueries.PolicyInput))
            {
                TotalReadCalls++;
                _readsPolicyInput++;
                if ((_computedMask & MesoQueries.BitPolicyInput) == 0)
                {
                    _policyInput = _provider.GetPolicyInput(_regionId);
                    _boxedPolicyInput = _policyInput;
                    _computedMask |= MesoQueries.BitPolicyInput;
                    TotalProviderEvaluations++;
                }

                return (T)_boxedPolicyInput;
            }

            if (ReferenceEquals(query, MesoQueries.SignalState))
            {
                TotalReadCalls++;
                _readsSignalState++;
                if ((_computedMask & MesoQueries.BitSignalState) == 0)
                {
                    _signalState = _provider.GetSignalState(_regionId);
                    _boxedSignalState = _signalState;
                    _computedMask |= MesoQueries.BitSignalState;
                    TotalProviderEvaluations++;
                }

                return (T)_boxedSignalState;
            }

            throw new ArgumentException(
                $"Unknown WorldQuery '{query.Id}' for MesoRegionSnapshot '{Id}'. Use static tokens from MesoQueries.",
                nameof(query));
        }

        /// <summary>
        /// Zero-boxing typed helper for code holding a concrete MesoRegionSnapshot directly.
        /// Still records the lazy evaluation and read-audit counters consistently with Read&lt;T&gt;.
        /// </summary>
        public MesoQueueTrendSummary ReadQueueTrend()
        {
            EnsureNotSealed();
            TotalReadCalls++;
            _readsQueueTrend++;
            if ((_computedMask & MesoQueries.BitQueueTrend) == 0)
            {
                _queueTrend = _provider.GetQueueTrend(_regionId);
                _boxedQueueTrend = _queueTrend;
                _computedMask |= MesoQueries.BitQueueTrend;
                TotalProviderEvaluations++;
            }

            return _queueTrend;
        }

        /// <summary>
        /// Zero-boxing typed helper for code holding a concrete MesoRegionSnapshot directly.
        /// </summary>
        public MesoRegionPolicyInput ReadPolicyInput()
        {
            EnsureNotSealed();
            TotalReadCalls++;
            _readsPolicyInput++;
            if ((_computedMask & MesoQueries.BitPolicyInput) == 0)
            {
                _policyInput = _provider.GetPolicyInput(_regionId);
                _boxedPolicyInput = _policyInput;
                _computedMask |= MesoQueries.BitPolicyInput;
                TotalProviderEvaluations++;
            }

            return _policyInput;
        }

        /// <summary>
        /// Zero-boxing typed helper for code holding a concrete MesoRegionSnapshot directly.
        /// </summary>
        public MesoRegionSignalSummary ReadSignalState()
        {
            EnsureNotSealed();
            TotalReadCalls++;
            _readsSignalState++;
            if ((_computedMask & MesoQueries.BitSignalState) == 0)
            {
                _signalState = _provider.GetSignalState(_regionId);
                _boxedSignalState = _signalState;
                _computedMask |= MesoQueries.BitSignalState;
                TotalProviderEvaluations++;
            }

            return _signalState;
        }

        private void EnsureNotSealed()
        {
            if (_isSealed)
            {
                throw new InvalidOperationException(
                    $"MesoRegionSnapshot '{Id}' has been sealed after step completion and can no longer be read.");
            }
        }
    }
}
