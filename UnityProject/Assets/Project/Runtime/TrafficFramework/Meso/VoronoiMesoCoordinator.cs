using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic.Framework.Meso
{
    /// <summary>
    /// Configuration options for VoronoiMesoCoordinator.
    /// </summary>
    [Serializable]
    public struct MesoCoordinatorOptions
    {
        public bool Enabled;
        public bool EnableFlowPacing;
        public bool EnableLanePreparation;
        public bool EnableGapCooperation;
        public double GoalHorizonSec;
        public double CommitmentExpirySec;
        public double RequestExpirySec;
        public float DownstreamSaturationClearanceMeters;
        public float DownstreamSlowSpeedRatio;
        public float SustainedBlockageSec;
        public float UpstreamSpillbackClearanceMeters;
        public float GrowingQueueTriggerMeters;
        public float MinPacingSpeedFactor;
        public float MaxPacingSpeedFactor;
        public float MinPacingSpeedMps;
        public float BaseLaneChangeLookaheadMeters;
        public float MaxLaneChangeLookaheadMeters;
        public float SafeGapMarginMeters;
        public float YieldSpeedOffsetMps;
        public float BaseHelperSearchRearMeters;
        public float MaxHelperSearchRearMeters;
        public float HelperSearchFrontMeters;
        public int FeedbackHistoryCapacity;

        public static MesoCoordinatorOptions Default => new MesoCoordinatorOptions
        {
            Enabled = true,
            EnableFlowPacing = true,
            EnableLanePreparation = true,
            EnableGapCooperation = true,
            GoalHorizonSec = 0.75,
            CommitmentExpirySec = 15.0,
            RequestExpirySec = 2.0,
            DownstreamSaturationClearanceMeters = 15.0f,
            DownstreamSlowSpeedRatio = 0.45f,
            SustainedBlockageSec = 1.0f,
            UpstreamSpillbackClearanceMeters = 35.0f,
            GrowingQueueTriggerMeters = 20.0f,
            MinPacingSpeedFactor = 0.72f,
            MaxPacingSpeedFactor = 0.90f,
            MinPacingSpeedMps = 3.5f,
            BaseLaneChangeLookaheadMeters = 55.0f,
            MaxLaneChangeLookaheadMeters = 140.0f,
            SafeGapMarginMeters = 1.5f,
            YieldSpeedOffsetMps = 2.5f,
            BaseHelperSearchRearMeters = 18.0f,
            MaxHelperSearchRearMeters = 45.0f,
            HelperSearchFrontMeters = 6.0f,
            FeedbackHistoryCapacity = 256
        };
    }

    /// <summary>
    /// Multi-region Voronoi meso coordinator that sits above the Burst micro simulation:
    /// - Exactly one owning region per active vehicle at all times (instant transfer at road-length midpoint).
    /// - Shared commitments survive ownership handoff across regions with preserved wait time and priority.
    /// - Movement-based trend control (distinguishes growing vs draining queues; uses exact stop-line crossings).
    /// - Bounded B -> A pacing requests: only paces vehicles on DEDICATED lanes (never blocks shared lanes).
    /// - Distinguishes safety deferral (DeferredUnsafe) from driver refusal (RejectedUnwilling) and verifies
    ///   physical gap opening via lane occupancy checks before issuing lane-change goals.
    /// </summary>
    public sealed class VoronoiMesoCoordinator : IMesoCoordinator
    {
        private readonly TrafficGraphData _graph;
        private readonly VoronoiRegionMap _regionMap;
        private readonly MesoFlowTracker _flowTracker;
        private MesoCoordinatorOptions _options;

        private readonly Dictionary<int, IMesoRegionPolicy> _regionPolicies = new Dictionary<int, IMesoRegionPolicy>();
        private IMesoRegionPolicy _defaultRegionPolicy;

        private int[] _vehicleOwnerRegion = Array.Empty<int>();
        private uint[] _vehicleTripId = Array.Empty<uint>();
        private MesoGoal[] _vehicleGoals = Array.Empty<MesoGoal>();

        private readonly struct RequestEdgeKey : IEquatable<RequestEdgeKey>
        {
            public readonly int FromRegionId;
            public readonly int ToRegionId;
            public readonly int TargetIncomingLaneIndex;
            public readonly MesoRequestKind Kind;

            public RequestEdgeKey(int fromRegionId, int toRegionId, int targetIncomingLaneIndex, MesoRequestKind kind)
            {
                FromRegionId = fromRegionId;
                ToRegionId = toRegionId;
                TargetIncomingLaneIndex = targetIncomingLaneIndex;
                Kind = kind;
            }

            public bool Equals(RequestEdgeKey other)
            {
                return FromRegionId == other.FromRegionId &&
                       ToRegionId == other.ToRegionId &&
                       TargetIncomingLaneIndex == other.TargetIncomingLaneIndex &&
                       Kind == other.Kind;
            }

            public override bool Equals(object obj) => obj is RequestEdgeKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = FromRegionId;
                    h = (h * 397) ^ ToRegionId;
                    h = (h * 397) ^ TargetIncomingLaneIndex;
                    h = (h * 397) ^ (int)Kind;
                    return h;
                }
            }
        }

        private const int CommitmentPruneThreshold = 256;

        private readonly List<MesoCommitment> _commitments = new List<MesoCommitment>(64);
        private readonly List<InterRegionRequest> _requests = new List<InterRegionRequest>(64);
        private readonly HashSet<RequestEdgeKey> _refreshedRequestKeys = new HashSet<RequestEdgeKey>(32);
        private readonly HashSet<MesoRefusalKey> _refusals = new HashSet<MesoRefusalKey>();
        private readonly List<MesoRefusalKey> _refusalRemoveScratch = new List<MesoRefusalKey>(16);
        private readonly Dictionary<ulong, int> _commitmentIndexById = new Dictionary<ulong, int>(64);
        private readonly Dictionary<RequestEdgeKey, int> _requestIndexByEdgeKey = new Dictionary<RequestEdgeKey, int>(64);
        private readonly Dictionary<(int vehicleId, uint tripId, MesoGoalKind kind), int> _goalIssueCounts =
            new Dictionary<(int vehicleId, uint tripId, MesoGoalKind kind), int>(64);
        private readonly HashSet<ulong> _gapConfirmedCommitments = new HashSet<ulong>();

        private readonly List<MovementFlowStats> _movementScratch = new List<MovementFlowStats>(32);
        private readonly List<MesoGoalFeedback> _feedbackHistory = new List<MesoGoalFeedback>(256);
        private int _feedbackWriteCursor;

        // Per-region policy outputs and sustained-blockage timers computed once per step
        private MesoRegionPolicyOutput[] _regionPolicyOutputs = Array.Empty<MesoRegionPolicyOutput>();
        private float[] _movementBlockedDurationSec = Array.Empty<float>();
        private float[] _movementSpillbackDurationSec = Array.Empty<float>();
        private readonly Dictionary<int, float> _lanePacingSpeedFactor = new Dictionary<int, float>(32);

        private ulong _nextCoordinationId = 1UL;
        private ulong _nextRequestId = 1UL;
        private MesoTelemetrySnapshot _telemetry;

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
        public MesoTelemetrySnapshot Telemetry => _telemetry;
        public int RefusalCount => _refusals.Count;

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

            int regionCount = math.max(1, _regionMap.RegionCount);
            _regionPolicyOutputs = new MesoRegionPolicyOutput[regionCount];
            int trCount = graph.Transitions.IsCreated ? graph.Transitions.Length : 0;
            _movementBlockedDurationSec = new float[trCount];
            _movementSpillbackDurationSec = new float[trCount];
            _telemetry.RegionCount = _regionMap.RegionCount;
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
            for (int i = 0; i < _vehicleOwnerRegion.Length; i++)
            {
                _vehicleOwnerRegion[i] = -1;
                _vehicleTripId[i] = 0u;
            }
            _commitments.Clear();
            _commitmentIndexById.Clear();
            _requests.Clear();
            _refreshedRequestKeys.Clear();
            _requestIndexByEdgeKey.Clear();
            _refusals.Clear();
            _refusalRemoveScratch.Clear();
            _goalIssueCounts.Clear();
            _gapConfirmedCommitments.Clear();
            _feedbackHistory.Clear();
            _feedbackWriteCursor = 0;
            _lanePacingSpeedFactor.Clear();
            Array.Clear(_movementBlockedDurationSec, 0, _movementBlockedDurationSec.Length);
            Array.Clear(_movementSpillbackDurationSec, 0, _movementSpillbackDurationSec.Length);
            _nextCoordinationId = 1UL;
            _nextRequestId = 1UL;
            _telemetry = new MesoTelemetrySnapshot { RegionCount = _regionMap.RegionCount };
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
            UpdateOwnershipAndHandoffs(graph, state, simTime);

            // 4. Reset per-step goals (commitments persist across steps!)
            for (int v = 0; v < state.Capacity; v++)
            {
                _vehicleGoals[v] = MesoGoal.None;
            }
            _lanePacingSpeedFactor.Clear();

            // 5. Evaluate each region once: trend analysis, optional policy hook, and B -> A requests
            EvaluateRegionsAndBuildRequests(graph, state, context.StepIndex, simTime, dt);

            // 6. Advance existing shared commitments (wait accumulation, expiry, completion, physical gap check)
            if (_options.EnableLanePreparation || _options.EnableGapCooperation)
            {
                UpdateLanePreparationsAndCommitments(graph, state, context.Config.Profile, simTime, dt);
            }

            // 7. Apply bounded pacing on DEDICATED lanes (never hold shared lanes!) and green clearance
            if (_options.EnableFlowPacing)
            {
                ApplyBoundedDedicatedLanePacing(graph, state, context.Config.Profile, context.GlobalMaxSpeedMps, simTime);
            }

            // 8. Prune finished commitments to keep coordination history bounded, then refresh telemetry counts
            PruneInactiveCommitmentsIfNeeded();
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

        public int GetVehicleOwnerRegion(int vehicleId)
        {
            if (vehicleId < 0 || vehicleId >= _vehicleOwnerRegion.Length) return -1;
            return _vehicleOwnerRegion[vehicleId];
        }

        public bool TryGetActiveCommitment(ulong coordinationId, out MesoCommitment commitment)
        {
            if (_commitmentIndexById.TryGetValue(coordinationId, out int idx) &&
                idx >= 0 && idx < _commitments.Count &&
                _commitments[idx].IsActive)
            {
                commitment = _commitments[idx];
                return true;
            }
            commitment = default;
            return false;
        }

        public void GetActiveCommitments(List<MesoCommitment> output)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _commitments.Count; i++)
            {
                if (_commitments[i].IsActive)
                {
                    output.Add(_commitments[i]);
                }
            }
        }

        public void GetActiveCommitmentsForRegion(int regionId, List<MesoCommitment> output)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (c.IsActive && c.InvolvesRegion(regionId))
                {
                    output.Add(c);
                }
            }
        }

        public void GetActiveRequestsForRegion(int regionId, List<InterRegionRequest> output, double simTimeSec)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < _requests.Count; i++)
            {
                InterRegionRequest r = _requests[i];
                if (r.ToRegionId == regionId && r.IsActiveAt(simTimeSec))
                {
                    output.Add(r);
                }
            }
        }

        public void GetRecentFeedback(List<MesoGoalFeedback> output)
        {
            if (output == null) return;
            output.Clear();
            output.AddRange(_feedbackHistory);
        }

        public bool HasRefusal(int vehicleId, uint tripId, ulong coordinationId, MesoGoalKind kind, ulong requestId = 0UL)
        {
            return _refusals.Contains(new MesoRefusalKey(vehicleId, tripId, coordinationId, requestId, kind));
        }

        public int GetGoalIssueCountForVehicle(int vehicleId, uint tripId, MesoGoalKind kind)
        {
            return _goalIssueCounts.TryGetValue((vehicleId, tripId, kind), out int count) ? count : 0;
        }

        private void EnsureCapacity(int capacity)
        {
            if (_vehicleOwnerRegion.Length >= capacity) return;

            int oldLen = _vehicleOwnerRegion.Length;
            Array.Resize(ref _vehicleOwnerRegion, capacity);
            Array.Resize(ref _vehicleTripId, capacity);
            Array.Resize(ref _vehicleGoals, capacity);
            for (int i = oldLen; i < capacity; i++)
            {
                _vehicleOwnerRegion[i] = -1;
                _vehicleTripId[i] = 0u;
                _vehicleGoals[i] = MesoGoal.None;
            }
        }

        private void UpdateOwnershipAndHandoffs(TrafficGraphData graph, TrafficSimulationState state, double simTime)
        {
            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                byte active = state.Active[v];
                uint tripId = active != 0 ? state.Behavior[v].TripId : 0u;
                uint prevTripId = _vehicleTripId[v];
                int prevOwner = _vehicleOwnerRegion[v];

                // Slot became inactive or was recycled for a new trip
                if (active == 0 || (prevTripId != 0u && prevTripId != tripId))
                {
                    if (prevTripId != 0u)
                    {
                        FinalizeCommitmentsForDepartedVehicle(v, prevTripId, simTime);
                        RemoveRefusalsForTrip(v, prevTripId);
                    }
                    _vehicleOwnerRegion[v] = -1;
                    _vehicleTripId[v] = active != 0 ? tripId : 0u;
                    if (v < _vehicleGoals.Length) _vehicleGoals[v] = MesoGoal.None;
                    prevOwner = -1;
                }

                if (active == 0) continue;

                VehicleKinematics kin = state.Kinematics[v];
                int newOwner;
                if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
                {
                    newOwner = _regionMap.GetOwnerRegionForTransition(graph, kin.TransitionIndex);
                }
                else
                {
                    newOwner = _regionMap.GetOwnerRegion(kin.LaneIndex, kin.DistanceAlongLane);
                }

                _vehicleTripId[v] = tripId;
                _vehicleOwnerRegion[v] = newOwner;

                if (prevOwner >= 0 && newOwner >= 0 && prevOwner != newOwner)
                {
                    _telemetry.OwnershipTransferCount++;
                    HandoffCommitmentsForVehicle(v, tripId, newOwner);
                }
            }
        }

        private void HandoffCommitmentsForVehicle(int vehicleId, uint tripId, int newOwnerRegionId)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (!c.IsActive) continue;

                bool changed = false;
                if (c.RequesterVehicleId == vehicleId && c.RequesterTripId == tripId)
                {
                    if (c.RequesterOwnerRegionId != newOwnerRegionId)
                    {
                        c.RequesterOwnerRegionId = newOwnerRegionId;
                        changed = true;
                    }
                }

                if (c.HelperVehicleId == vehicleId && c.HelperTripId == tripId)
                {
                    if (c.HelperOwnerRegionId != newOwnerRegionId)
                    {
                        c.HelperOwnerRegionId = newOwnerRegionId;
                        changed = true;
                    }
                }

                if (changed)
                {
                    _commitments[i] = c;
                    _telemetry.CommitmentHandoffCount++;
                }
            }
        }

        private void FinalizeCommitmentsForDepartedVehicle(int vehicleId, uint oldTripId, double simTime)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (!c.IsActive) continue;

                if (c.RequesterVehicleId == vehicleId && c.RequesterTripId == oldTripId)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                    _telemetry.ExpiredCommitmentCount++;
                    RecordFeedback(new MesoGoalFeedback(
                        vehicleId, oldTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Expired, simTime, 0f, false));
                }
                else if (c.HelperVehicleId == vehicleId && c.HelperTripId == oldTripId)
                {
                    // Helper left/completed; release helper safely without canceling requester's commitment
                    c.HelperVehicleId = -1;
                    c.HelperTripId = 0u;
                    c.HelperOwnerRegionId = -1;
                    c.LastHelperResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                }
            }
        }

        private void RemoveRefusalsForTrip(int vehicleId, uint oldTripId)
        {
            // Zero-allocation removal using reusable scratch list
            if (_refusals.Count > 0)
            {
                _refusalRemoveScratch.Clear();
                foreach (MesoRefusalKey k in _refusals)
                {
                    if (k.VehicleId == vehicleId && k.TripId == oldTripId)
                    {
                        _refusalRemoveScratch.Add(k);
                    }
                }
                for (int i = 0; i < _refusalRemoveScratch.Count; i++)
                {
                    _refusals.Remove(_refusalRemoveScratch[i]);
                }
            }

            // Reclaim per-trip goal issue counters for retired trip (bounded lifetime)
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PrepareLaneLeft));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PrepareLaneRight));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.YieldForMergeGap));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.PaceApproach));
            _goalIssueCounts.Remove((vehicleId, oldTripId, MesoGoalKind.ClearJunction));
        }

        private void PruneInactiveCommitmentsIfNeeded()
        {
            if (_commitments.Count <= CommitmentPruneThreshold) return;

            int write = 0;
            for (int read = 0; read < _commitments.Count; read++)
            {
                MesoCommitment c = _commitments[read];
                if (c.IsActive)
                {
                    _commitments[write++] = c;
                }
                else
                {
                    _gapConfirmedCommitments.Remove(c.CoordinationId);
                }
            }

            if (write < _commitments.Count)
            {
                _commitments.RemoveRange(write, _commitments.Count - write);
                _commitmentIndexById.Clear();
                for (int i = 0; i < _commitments.Count; i++)
                {
                    _commitmentIndexById[_commitments[i].CoordinationId] = i;
                }
            }
        }

        private void EvaluateRegionsAndBuildRequests(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int stepIndex,
            double simTime,
            float dt)
        {
            // Expire old inter-region requests and track which pacing requests remain warranted this step
            _refreshedRequestKeys.Clear();
            for (int i = _requests.Count - 1; i >= 0; i--)
            {
                if (!_requests[i].IsActiveAt(simTime))
                {
                    _requests.RemoveAt(i);
                }
            }
            RebuildRequestIndex();

            int regionCount = _regionMap.RegionCount;
            if (_regionPolicyOutputs.Length < regionCount)
            {
                _regionPolicyOutputs = new MesoRegionPolicyOutput[math.max(1, regionCount)];
            }

            for (int r = 0; r < regionCount; r++)
            {
                _flowTracker.GetRegionMovements(r, _movementScratch);

                bool isCongested = false;
                float maxQueueLen = 0f;
                float maxQueueTrend = 0f;
                float totalDischarge = 0f;
                float minDownstreamClear = float.PositiveInfinity;
                SignalColor signalHint = SignalColor.Green;
                bool sawRed = false;

                for (int i = 0; i < _movementScratch.Count; i++)
                {
                    MovementFlowStats m = _movementScratch[i];
                    totalDischarge += m.DischargeRateVehPerSec;
                    if (m.QueueLengthMeters > maxQueueLen) maxQueueLen = m.QueueLengthMeters;
                    if (m.QueueLengthTrendMps > maxQueueTrend) maxQueueTrend = m.QueueLengthTrendMps;
                    if (m.DownstreamTailClearanceMeters < minDownstreamClear)
                        minDownstreamClear = m.DownstreamTailClearanceMeters;

                    if (m.SignalState == SignalColor.Red || m.SignalState == SignalColor.AllRed)
                    {
                        sawRed = true;
                        signalHint = m.SignalState;
                    }

                    bool satNow = m.DownstreamTailClearanceMeters < _options.DownstreamSaturationClearanceMeters &&
                                  (m.DownstreamMeanRelativeSpeed < _options.DownstreamSlowSpeedRatio ||
                                   m.DownstreamTailClearanceMeters < 6.0f);
                    bool growingQueue = m.QueueLengthMeters >= _options.GrowingQueueTriggerMeters && m.IsQueueGrowing;
                    if (satNow || growingQueue)
                    {
                        isCongested = true;
                    }
                }

                if (float.IsInfinity(minDownstreamClear)) minDownstreamClear = 100f;
                if (!sawRed && _movementScratch.Count > 0) signalHint = _movementScratch[0].SignalState;

                int regionActiveCommitments = 0;
                for (int i = 0; i < _commitments.Count; i++)
                {
                    if (_commitments[i].IsActive && _commitments[i].InvolvesRegion(r))
                        regionActiveCommitments++;
                }

                int incomingReqCount = 0;
                for (int i = 0; i < _requests.Count; i++)
                {
                    if (_requests[i].ToRegionId == r && _requests[i].IsActiveAt(simTime))
                        incomingReqCount++;
                }

                float baselinePacing = isCongested
                    ? math.lerp(_options.MaxPacingSpeedFactor, _options.MinPacingSpeedFactor,
                        math.clamp(maxQueueLen / 80f, 0f, 1f))
                    : 1.0f;

                MesoRegionPolicyOutput policyOut = MesoRegionPolicyOutput.Default;
                IMesoRegionPolicy policy = _regionPolicies.TryGetValue(r, out IMesoRegionPolicy specific)
                    ? specific
                    : _defaultRegionPolicy;

                if (policy != null)
                {
                    var input = new MesoRegionPolicyInput(
                        r, stepIndex, simTime, dt,
                        isCongested, maxQueueLen, maxQueueTrend, totalDischarge,
                        minDownstreamClear, regionActiveCommitments, incomingReqCount,
                        baselinePacing, signalHint);
                    policyOut = policy.EvaluateRegion(in input);
                }

                _regionPolicyOutputs[r] = policyOut;

                // Movement-based saturation & trend check -> send bounded B -> A pacing requests
                for (int i = 0; i < _movementScratch.Count; i++)
                {
                    MovementFlowStats m = _movementScratch[i];
                    int trIdx = m.TransitionIndex;

                    // Structural pacing trigger (#46):
                    // 1. Only treat downstream exit as blocked when physically slow/stopped near entry AND sustained
                    //    for >= SustainedBlockageSec (ignores transient crossings and green startup).
                    // 2. Withdraw immediately on discharge / queue draining.
                    // 3. Abstain from speculative red-only pacing when time-to-release is unknown; only pace for
                    //    sustained demonstrable spillback backing up near the upstream junction.
                    bool exitCurrentlyBlocked =
                        m.DownstreamTailClearanceMeters < _options.DownstreamSaturationClearanceMeters &&
                        (m.DownstreamMeanRelativeSpeed < _options.DownstreamSlowSpeedRatio ||
                         m.DownstreamTailClearanceMeters < 6.0f);
                    if (m.IsQueueDraining && m.DownstreamTailClearanceMeters >= 6.0f)
                    {
                        exitCurrentlyBlocked = false;
                    }

                    bool isRed = m.SignalState == SignalColor.Red || m.SignalState == SignalColor.AllRed;
                    float incomingTailClearance = _flowTracker.GetDownstreamTailClearance(state, m.Key.FromLaneIndex);
                    bool spillbackCurrentlyGrowing = isRed &&
                                                     m.QueueLengthMeters >= _options.GrowingQueueTriggerMeters &&
                                                     m.IsQueueGrowing &&
                                                     incomingTailClearance < _options.UpstreamSpillbackClearanceMeters;

                    float blockedDur = 0f;
                    float spillbackDur = 0f;
                    if (trIdx >= 0 && trIdx < _movementBlockedDurationSec.Length)
                    {
                        blockedDur = exitCurrentlyBlocked ? (_movementBlockedDurationSec[trIdx] + dt) : 0f;
                        spillbackDur = spillbackCurrentlyGrowing ? (_movementSpillbackDurationSec[trIdx] + dt) : 0f;
                        _movementBlockedDurationSec[trIdx] = blockedDur;
                        _movementSpillbackDurationSec[trIdx] = spillbackDur;
                    }
                    else
                    {
                        blockedDur = exitCurrentlyBlocked ? _options.SustainedBlockageSec : 0f;
                        spillbackDur = spillbackCurrentlyGrowing ? _options.SustainedBlockageSec : 0f;
                    }

                    float sustainedThreshold = math.max(0.05f, _options.SustainedBlockageSec);
                    bool downstreamPhysicallyBlocked = blockedDur >= sustainedThreshold;
                    bool redSpillbackHazard = spillbackDur >= sustainedThreshold;

                    if (!downstreamPhysicallyBlocked && !redSpillbackHazard)
                        continue;

                    float severity = 0.25f;
                    if (downstreamPhysicallyBlocked)
                    {
                        severity = math.max(severity,
                            1.0f - math.clamp(m.DownstreamTailClearanceMeters / math.max(1f, _options.DownstreamSaturationClearanceMeters), 0f, 1f));
                    }
                    if (redSpillbackHazard)
                    {
                        float spillSeverity = 1.0f - math.clamp(incomingTailClearance / math.max(1f, _options.UpstreamSpillbackClearanceMeters), 0f, 1f);
                        severity = math.max(severity, math.clamp(spillSeverity, 0.25f, 0.85f));
                    }

                    float minFactor = downstreamPhysicallyBlocked
                        ? _options.MinPacingSpeedFactor
                        : math.max(_options.MinPacingSpeedFactor, 0.78f);
                    float speedFactor = math.lerp(_options.MaxPacingSpeedFactor, minFactor, severity);
                    if (policyOut.HasOverride)
                    {
                        if (!policyOut.AllowFlowPacing) continue;
                        speedFactor = math.clamp(speedFactor * policyOut.PacingSpeedFactor, minFactor, 1.0f);
                    }

                    // Mark local lane pacing factor (only applied later if lane is DEDICATED!)
                    RegisterLanePacingFactor(m.Key.FromLaneIndex, speedFactor);

                    // Send bounded B -> A request to upstream neighbor regions feeding this approach lane
                    EmitUpstreamPacingRequests(graph, state, r, m.Key.FromLaneIndex, m.Key.ToLaneIndex, incomingTailClearance, severity, speedFactor, simTime);
                }
            }

            // Withdraw stale PaceApproachDemand requests immediately once downstream recovers (don't choke green discharge)
            for (int i = _requests.Count - 1; i >= 0; i--)
            {
                InterRegionRequest req = _requests[i];
                if (req.Kind == MesoRequestKind.PaceApproachDemand &&
                    !_refreshedRequestKeys.Contains(ComputeRequestEdgeKey(req.FromRegionId, req.ToRegionId, req.TargetIncomingLaneIndex, req.Kind)))
                {
                    _requests.RemoveAt(i);
                }
            }
            RebuildRequestIndex();
        }

        private void EmitUpstreamPacingRequests(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int fromRegionId,
            int incomingLaneIdx,
            int exitLaneIdx,
            float incomingTailClearance,
            float severity,
            float speedFactor,
            double simTime)
        {
            if (incomingLaneIdx < 0 || incomingLaneIdx >= graph.Lanes.Length) return;

            // Check if the incoming lane itself spans from an upstream region A into fromRegionId B
            if (_regionMap.TryGetBoundaryEdge(incomingLaneIdx, out RegionBoundaryEdge edge) &&
                edge.ToRegionId == fromRegionId &&
                edge.FromRegionId >= 0 &&
                edge.FromRegionId != fromRegionId)
            {
                UpsertInterRegionRequest(
                    edge.FromRegionId, fromRegionId, incomingLaneIdx, exitLaneIdx,
                    0UL, MesoRequestKind.PaceApproachDemand, severity, speedFactor, simTime);
            }

            // Only propagate pacing upstream across the upstream junction (e.g., west_0 before A)
            // when incomingLaneIdx itself is running low on tail clearance and threatens spillback into A!
            if (incomingTailClearance >= _options.UpstreamSpillbackClearanceMeters)
                return;

            // Also inspect predecessor lanes feeding incomingLaneIdx
            LaneData targetLane = graph.Lanes[incomingLaneIdx];
            if (targetLane.UpstreamJunctionIndex >= 0 && targetLane.UpstreamJunctionIndex < graph.Junctions.Length)
            {
                JunctionData upJ = graph.Junctions[targetLane.UpstreamJunctionIndex];
                int end = upJ.IncomingLaneStart + upJ.IncomingLaneCount;
                for (int i = upJ.IncomingLaneStart; i < end; i++)
                {
                    int predLaneIdx = graph.JunctionIncomingLanes[i];
                    if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, predLaneIdx, incomingLaneIdx) >= 0)
                    {
                        int predRegion = _regionMap.GetOwnerRegion(predLaneIdx, 0f);
                        if (predRegion >= 0 && predRegion != fromRegionId)
                        {
                            UpsertInterRegionRequest(
                                predRegion, fromRegionId, predLaneIdx, exitLaneIdx,
                                0UL, MesoRequestKind.PaceApproachDemand, severity, speedFactor, simTime);
                        }
                    }
                }
            }
        }

        private static RequestEdgeKey ComputeRequestEdgeKey(int fromRegionId, int toRegionId, int targetIncomingLane, MesoRequestKind kind)
        {
            return new RequestEdgeKey(fromRegionId, toRegionId, targetIncomingLane, kind);
        }

        private void UpsertInterRegionRequest(
            int toRegionId,
            int fromRegionId,
            int targetIncomingLane,
            int targetExitLane,
            ulong relatedCoordId,
            MesoRequestKind kind,
            float severity,
            float speedFactor,
            double simTime)
        {
            RequestEdgeKey key = ComputeRequestEdgeKey(fromRegionId, toRegionId, targetIncomingLane, kind);
            bool alreadyRefreshedThisStep = !_refreshedRequestKeys.Add(key);
            if (_requestIndexByEdgeKey.TryGetValue(key, out int existingIdx) &&
                existingIdx >= 0 && existingIdx < _requests.Count)
            {
                InterRegionRequest existing = _requests[existingIdx];
                existing.TargetExitLaneIndex = targetExitLane;
                existing.RelatedCoordinationId = relatedCoordId;
                if (alreadyRefreshedThisStep)
                {
                    existing.Severity = math.max(existing.Severity, severity);
                    existing.RecommendedSpeedFactor = math.min(existing.RecommendedSpeedFactor, speedFactor);
                }
                else
                {
                    existing.Severity = severity;
                    existing.RecommendedSpeedFactor = speedFactor;
                }
                existing.ExpirySimTimeSec = simTime + _options.RequestExpirySec;
                _requests[existingIdx] = existing;
                return;
            }

            var req = new InterRegionRequest
            {
                RequestId = _nextRequestId++,
                FromRegionId = fromRegionId,
                ToRegionId = toRegionId,
                TargetIncomingLaneIndex = targetIncomingLane,
                TargetExitLaneIndex = targetExitLane,
                RelatedCoordinationId = relatedCoordId,
                Kind = kind,
                Severity = severity,
                RecommendedSpeedFactor = speedFactor,
                IssuedSimTimeSec = simTime,
                ExpirySimTimeSec = simTime + _options.RequestExpirySec
            };
            _requestIndexByEdgeKey[key] = _requests.Count;
            _requests.Add(req);
        }

        private void RebuildRequestIndex()
        {
            _requestIndexByEdgeKey.Clear();
            for (int i = 0; i < _requests.Count; i++)
            {
                InterRegionRequest r = _requests[i];
                RequestEdgeKey key = ComputeRequestEdgeKey(r.FromRegionId, r.ToRegionId, r.TargetIncomingLaneIndex, r.Kind);
                _requestIndexByEdgeKey[key] = i;
            }
        }

        private void RegisterLanePacingFactor(int laneIndex, float speedFactor)
        {
            if (laneIndex < 0) return;
            if (_lanePacingSpeedFactor.TryGetValue(laneIndex, out float prev))
            {
                _lanePacingSpeedFactor[laneIndex] = math.min(prev, speedFactor);
            }
            else
            {
                _lanePacingSpeedFactor[laneIndex] = speedFactor;
            }
        }

        private void UpdateLanePreparationsAndCommitments(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficProfile profile,
            double simTime,
            float dt)
        {
            // First advance existing active commitments
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (!c.IsActive) continue;

                int reqV = c.RequesterVehicleId;
                if (reqV < 0 || reqV >= state.Capacity ||
                    state.Active[reqV] == 0 ||
                    state.Behavior[reqV].TripId != c.RequesterTripId)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                    _telemetry.ExpiredCommitmentCount++;
                    continue;
                }

                // Accumulate wait time and never reset across region handoff!
                c.AccumulatedWaitSec += dt;
                VehicleKinematics reqKin = state.Kinematics[reqV];
                if (reqKin.TransitionIndex < 0 && reqKin.LaneIndex == c.TargetLaneIndex)
                {
                    c.Status = MesoCommitmentStatus.Completed;
                    c.LastRequesterResponse = MesoGoalResponse.Completed;
                    if (c.HasHelper) c.LastHelperResponse = MesoGoalResponse.Completed;
                    _commitments[i] = c;
                    _telemetry.CompletedCommitmentCount++;
                    RecordFeedback(new MesoGoalFeedback(
                        reqV, c.RequesterTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Completed, simTime, reqKin.Speed, true));
                    continue;
                }

                if (simTime > c.ExpirySimTimeSec)
                {
                    c.Status = MesoCommitmentStatus.Expired;
                    c.LastRequesterResponse = MesoGoalResponse.Expired;
                    if (c.HasHelper) c.LastHelperResponse = MesoGoalResponse.Expired;
                    _commitments[i] = c;
                    _telemetry.ExpiredCommitmentCount++;
                    RecordFeedback(new MesoGoalFeedback(
                        reqV, c.RequesterTripId, c.CoordinationId, c.RequesterOwnerRegionId,
                        MesoGoalKind.None, MesoGoalResponse.Expired, simTime, reqKin.Speed, false));
                    continue;
                }

                // Check if requester no longer needs a lane change (already compatible with route)
                if (!TryFindNeededLaneChange(graph, state, reqV, out MesoGoalKind neededKind, out int targetLaneIdx))
                {
                    c.Status = MesoCommitmentStatus.Completed;
                    c.LastRequesterResponse = MesoGoalResponse.Completed;
                    _commitments[i] = c;
                    _telemetry.CompletedCommitmentCount++;
                    continue;
                }

                c.TargetLaneIndex = targetLaneIdx;
                float distToEnd = graph.Lanes[reqKin.LaneIndex].Length - reqKin.DistanceAlongLane;
                float priorityBoost = c.RequesterOwnerRegionId >= 0 && c.RequesterOwnerRegionId < _regionPolicyOutputs.Length
                    ? _regionPolicyOutputs[c.RequesterOwnerRegionId].PriorityBoost
                    : 0f;
                c.PriorityScore = ComputePriorityScore(c.AccumulatedWaitSec, distToEnd, priorityBoost);
                _commitments[i] = c;
            }

            // Scan active vehicles for needed lane preparations
            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;
                VehicleKinematics kin = state.Kinematics[v];
                if (kin.TransitionIndex >= 0 || kin.LaneIndex < 0 || kin.LaneIndex >= graph.Lanes.Length)
                    continue;

                if (!TryFindNeededLaneChange(graph, state, v, out MesoGoalKind changeKind, out int targetLaneIdx))
                    continue;

                LaneData curLane = graph.Lanes[kin.LaneIndex];
                float distToEnd = curLane.Length - kin.DistanceAlongLane;
                if (distToEnd < 8.0f) continue;

                uint tripId = state.Behavior[v].TripId;
                int ownerRegion = _vehicleOwnerRegion[v];
                int commitIdx = FindOrCreateActiveCommitment(v, tripId, ownerRegion, targetLaneIdx, distToEnd, simTime);
                MesoCommitment c = _commitments[commitIdx];

                // Higher priority asks for earlier gap creation, NOT tighter unsafe gaps!
                float triggerDist = math.lerp(
                    _options.BaseLaneChangeLookaheadMeters,
                    _options.MaxLaneChangeLookaheadMeters,
                    math.clamp(c.PriorityScore / 5.0f, 0f, 1f));

                if (distToEnd > triggerDist) continue;

                // Always verify physical gap on targetLaneIdx via actual lane occupancy (never trust consent alone)
                VehicleType vType = state.Types[v];
                VehicleSpec spec = VehicleSpec.Get(vType, profile);
                LaneData tgtLane = graph.Lanes[targetLaneIdx];
                float norm = curLane.Length > 0.1f ? math.clamp(kin.DistanceAlongLane / curLane.Length, 0f, 0.98f) : 0f;
                float projDist = norm * tgtLane.Length;
                byte tgtSubMask = TrafficGraphQueries.ComputeSubLaneMask(tgtLane, vType, spec, kin.SubLaneIndex, profile);

                bool gapIsOpen = HasPhysicalSafeMergeGap(state, targetLaneIdx, projDist, kin.Speed, spec, tgtSubMask, out _);
                if (gapIsOpen)
                {
                    c.PhysicalGapObserved = true;
                    c.LastRequesterResponse = MesoGoalResponse.Accepted;
                    _commitments[commitIdx] = c;

                    if (_gapConfirmedCommitments.Add(c.CoordinationId))
                    {
                        _telemetry.PhysicalGapConfirmCount++;
                    }

                    // Issue lane-change goal (executed with RespectSafetyGap = 1 by DynamicLaneSelectionJob!)
                    AssignGoal(new MesoGoal(
                        v, tripId, c.CoordinationId, ownerRegion, c.HelperVehicleId,
                        changeKind, kin.Speed, targetLaneIdx,
                        simTime, simTime + _options.GoalHorizonSec,
                        c.AccumulatedWaitSec, c.PriorityScore));
                    RecordFeedback(new MesoGoalFeedback(
                        v, tripId, c.CoordinationId, ownerRegion,
                        changeKind, MesoGoalResponse.Accepted, simTime, kin.Speed, true));
                    continue;
                }

                // Gap NOT physically open -> record DeferredUnsafe (never force unsafe merge!)
                c.PhysicalGapObserved = false;
                c.LastRequesterResponse = MesoGoalResponse.DeferredUnsafe;
                _commitments[commitIdx] = c;
                _telemetry.DeferredUnsafeCount++;
                RecordFeedback(new MesoGoalFeedback(
                    v, tripId, c.CoordinationId, ownerRegion,
                    changeKind, MesoGoalResponse.DeferredUnsafe, simTime, kin.Speed, false));

                if (!_options.EnableGapCooperation) continue;

                // Validate or select a willing helper vehicle M on targetLaneIdx
                if (c.HasHelper)
                {
                    int hV = c.HelperVehicleId;
                    bool helperValid = hV >= 0 && hV < state.Capacity &&
                                       state.Active[hV] != 0 &&
                                       state.Behavior[hV].TripId == c.HelperTripId &&
                                       state.Kinematics[hV].TransitionIndex < 0 &&
                                       state.Kinematics[hV].LaneIndex == targetLaneIdx;

                    if (helperValid)
                    {
                        float yieldSpeed = math.max(1.5f, kin.Speed - _options.YieldSpeedOffsetMps);
                        AssignGoal(new MesoGoal(
                            hV, c.HelperTripId, c.CoordinationId, _vehicleOwnerRegion[hV], v,
                            MesoGoalKind.YieldForMergeGap, yieldSpeed, targetLaneIdx,
                            simTime, simTime + _options.GoalHorizonSec,
                            c.AccumulatedWaitSec, c.PriorityScore));
                        continue;
                    }

                    // Helper left target lane; clear so another helper can be selected
                    c.HelperVehicleId = -1;
                    c.HelperTripId = 0u;
                    c.HelperOwnerRegionId = -1;
                    _commitments[commitIdx] = c;
                }

                TrySelectCooperativeHelper(state, commitIdx, v, targetLaneIdx, projDist, kin.Speed, simTime);
            }
        }

        private void TrySelectCooperativeHelper(
            TrafficSimulationState state,
            int commitIdx,
            int requesterVehicleId,
            int targetLaneIdx,
            float projDist,
            float requesterSpeed,
            double simTime)
        {
            MesoCommitment c = _commitments[commitIdx];
            float rearSearch = math.lerp(
                _options.BaseHelperSearchRearMeters,
                _options.MaxHelperSearchRearMeters,
                math.clamp(c.PriorityScore / 5.0f, 0f, 1f));

            int start = state.LaneVehicleStart[targetLaneIdx];
            int count = state.LaneVehicleCount[targetLaneIdx];

            // Walk closest behind-to-front candidates near projected merge point
            int bestHelper = -1;
            float bestDistDiff = float.PositiveInfinity;

            // Collect ordered candidate indices within search window
            for (int i = count - 1; i >= 0; i--)
            {
                LaneVehicleEntry entry = state.SortedLaneVehicles[start + i];
                int candV = entry.VehicleId;
                if (candV == requesterVehicleId || candV < 0 || candV >= state.Capacity) continue;
                if (state.Active[candV] == 0) continue;

                float diff = projDist - entry.DistanceAlongLane;
                if (diff < -_options.HelperSearchFrontMeters || diff > rearSearch) continue;

                uint candTripId = state.Behavior[candV].TripId;
                var refusalKey = new MesoRefusalKey(candV, candTripId, c.CoordinationId, 0UL, MesoGoalKind.YieldForMergeGap);
                if (_refusals.Contains(refusalKey))
                {
                    // Never re-ask a driver who already refused this coordination!
                    _telemetry.RefusalSuppressedCount++;
                    continue;
                }

                // Evaluate deterministic per-trip cooperation willingness (NOT re-rolled per frame!)
                VehicleBehaviorState candBeh = state.Behavior[candV];
                bool accepts = MesoDriverTraits.AcceptsYieldRequest(candBeh.CooperationWillingness, candBeh.RecklessFlag != 0);
                if (!accepts)
                {
                    _refusals.Add(refusalKey);
                    _telemetry.RejectedUnwillingCount++;
                    c.LastHelperResponse = MesoGoalResponse.RejectedUnwilling;
                    _commitments[commitIdx] = c;
                    RecordFeedback(new MesoGoalFeedback(
                        candV, candTripId, c.CoordinationId, _vehicleOwnerRegion[candV],
                        MesoGoalKind.YieldForMergeGap, MesoGoalResponse.RejectedUnwilling,
                        simTime, entry.Speed, false));
                    continue;
                }

                float absDiff = math.abs(diff);
                if (absDiff < bestDistDiff)
                {
                    bestDistDiff = absDiff;
                    bestHelper = candV;
                }
            }

            if (bestHelper >= 0)
            {
                uint helperTripId = state.Behavior[bestHelper].TripId;
                int helperOwner = _vehicleOwnerRegion[bestHelper];
                c.HelperVehicleId = bestHelper;
                c.HelperTripId = helperTripId;
                c.HelperOwnerRegionId = helperOwner;
                c.LastHelperResponse = MesoGoalResponse.Accepted;
                _commitments[commitIdx] = c;

                float yieldSpeed = math.max(1.5f, requesterSpeed - _options.YieldSpeedOffsetMps);
                AssignGoal(new MesoGoal(
                    bestHelper, helperTripId, c.CoordinationId, helperOwner, requesterVehicleId,
                    MesoGoalKind.YieldForMergeGap, yieldSpeed, targetLaneIdx,
                    simTime, simTime + _options.GoalHorizonSec,
                    c.AccumulatedWaitSec, c.PriorityScore));
                _telemetry.AcceptedCount++;
                RecordFeedback(new MesoGoalFeedback(
                    bestHelper, helperTripId, c.CoordinationId, helperOwner,
                    MesoGoalKind.YieldForMergeGap, MesoGoalResponse.Accepted,
                    simTime, state.Kinematics[bestHelper].Speed, false));
            }
        }

        private void ApplyBoundedDedicatedLanePacing(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficProfile profile,
            float globalMaxSpeedMps,
            double simTime)
        {
            // Incorporate active incoming inter-region pacing requests for each receiving region A
            for (int i = 0; i < _requests.Count; i++)
            {
                InterRegionRequest req = _requests[i];
                if (!req.IsActiveAt(simTime) || req.Kind != MesoRequestKind.PaceApproachDemand)
                    continue;

                if (req.TargetIncomingLaneIndex >= 0)
                {
                    RegisterLanePacingFactor(req.TargetIncomingLaneIndex, req.RecommendedSpeedFactor);
                }
            }

            if (_lanePacingSpeedFactor.Count == 0) return;

            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;
                // Preserve higher-priority lane-change / yield goals already assigned this step
                if (_vehicleGoals[v].IsValid) continue;

                VehicleKinematics kin = state.Kinematics[v];
                if (kin.TransitionIndex >= 0 || kin.LaneIndex < 0 || kin.LaneIndex >= graph.Lanes.Length)
                    continue;

                if (!_lanePacingSpeedFactor.TryGetValue(kin.LaneIndex, out float speedFactor))
                    continue;

                // STRICT RULE: Never pace vehicles on a shared lane where through traffic would be blocked!
                if (!_flowTracker.IsLaneDedicated(kin.LaneIndex))
                {
                    _telemetry.PacingSuppressedSharedLaneCount++;
                    continue;
                }

                // Do not pace vehicles practically at the stop line on green
                LaneData lane = graph.Lanes[kin.LaneIndex];
                float distToEnd = lane.Length - kin.DistanceAlongLane;
                if (distToEnd < 10.0f) continue;

                // Driver-relative desired speed (preserves SpeedPreference/RecklessFlag and avoids harsh uniform caps)
                VehicleSpec spec = VehicleSpec.Get(state.Types[v], profile);
                VehicleBehaviorState beh = state.Behavior[v];
                float speedCap = math.min(lane.SpeedLimitMps, math.min(spec.MaxSpeedMps, globalMaxSpeedMps));
                float driverDesired = math.max(2.0f, speedCap * spec.SpeedLimitFactor * beh.SpeedPreference * (beh.RecklessFlag != 0 ? 1.18f : 1.0f));
                float targetSpeed = math.max(_options.MinPacingSpeedMps, math.min(speedCap, driverDesired * math.clamp(speedFactor, _options.MinPacingSpeedFactor, 1.0f)));
                // Do not spam pacing goals on vehicles already stopped/crawling inside a physical queue
                if (kin.Speed < 1.5f && beh.WaitTimer > 0.5f) continue;

                uint tripId = beh.TripId;
                int ownerRegion = _vehicleOwnerRegion[v];

                AssignGoal(new MesoGoal(
                    v, tripId, 0UL, ownerRegion, -1,
                    MesoGoalKind.PaceApproach, targetSpeed, kin.LaneIndex,
                    simTime, simTime + _options.GoalHorizonSec,
                    state.Behavior[v].WaitTimer, 1.0f));
                _telemetry.PacingGoalsIssuedCount++;
            }
        }

        private int FindOrCreateActiveCommitment(
            int requesterVehicleId,
            uint requesterTripId,
            int ownerRegionId,
            int targetLaneIndex,
            float distToEnd,
            double simTime)
        {
            for (int i = 0; i < _commitments.Count; i++)
            {
                MesoCommitment c = _commitments[i];
                if (c.IsActive &&
                    c.RequesterVehicleId == requesterVehicleId &&
                    c.RequesterTripId == requesterTripId)
                {
                    return i;
                }
            }

            float priorityBoost = ownerRegionId >= 0 && ownerRegionId < _regionPolicyOutputs.Length
                ? _regionPolicyOutputs[ownerRegionId].PriorityBoost
                : 0f;

            var created = new MesoCommitment
            {
                CoordinationId = _nextCoordinationId++,
                RequesterVehicleId = requesterVehicleId,
                RequesterTripId = requesterTripId,
                RequesterOwnerRegionId = ownerRegionId,
                HelperVehicleId = -1,
                HelperTripId = 0u,
                HelperOwnerRegionId = -1,
                OriginRegionId = ownerRegionId,
                TargetLaneIndex = targetLaneIndex,
                CreatedSimTimeSec = simTime,
                ExpirySimTimeSec = simTime + _options.CommitmentExpirySec,
                AccumulatedWaitSec = 0f,
                PriorityScore = ComputePriorityScore(0f, distToEnd, priorityBoost),
                Status = MesoCommitmentStatus.Active,
                LastRequesterResponse = MesoGoalResponse.None,
                LastHelperResponse = MesoGoalResponse.None,
                PhysicalGapObserved = false
            };

            int idx = _commitments.Count;
            _commitments.Add(created);
            _commitmentIndexById[created.CoordinationId] = idx;
            return idx;
        }

        private bool TryFindNeededLaneChange(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId,
            out MesoGoalKind kind,
            out int targetLaneIdx)
        {
            kind = MesoGoalKind.None;
            targetLaneIdx = -1;

            VehicleKinematics kin = state.Kinematics[vehicleId];
            VehicleRouteHeader route = state.RouteHeaders[vehicleId];
            if (route.RouteLength <= 1 || route.CurrentStep + 1 >= route.RouteLength)
                return false;

            int curLaneIdx = kin.LaneIndex;
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            int nextRouteLane = state.RouteLaneBuffer[routeBase + route.CurrentStep + 1];
            if (nextRouteLane < 0 || nextRouteLane >= graph.Lanes.Length)
                return false;

            // Already directly connected from current lane to nextRouteLane?
            if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, curLaneIdx, nextRouteLane) >= 0)
                return false;

            // Check adjacent same-direction lanes on same segment
            LaneData curLane = graph.Lanes[curLaneIdx];
            byte myTypeMask = (byte)VehicleSpec.ToMask(state.Types[vehicleId]);
            int nextSeg = graph.Lanes[nextRouteLane].SegmentIndex;

            if (curLane.AdjacentLeftLaneIndex >= 0 && curLane.AdjacentLeftLaneIndex < graph.Lanes.Length)
            {
                LaneData leftLane = graph.Lanes[curLane.AdjacentLeftLaneIndex];
                if ((leftLane.AllowedVehicleMask & myTypeMask) != 0 &&
                    LaneConnectsToSegmentOrLane(graph, curLane.AdjacentLeftLaneIndex, nextRouteLane, nextSeg))
                {
                    kind = MesoGoalKind.PrepareLaneLeft;
                    targetLaneIdx = curLane.AdjacentLeftLaneIndex;
                    return true;
                }
            }

            if (curLane.AdjacentRightLaneIndex >= 0 && curLane.AdjacentRightLaneIndex < graph.Lanes.Length)
            {
                LaneData rightLane = graph.Lanes[curLane.AdjacentRightLaneIndex];
                if ((rightLane.AllowedVehicleMask & myTypeMask) != 0 &&
                    LaneConnectsToSegmentOrLane(graph, curLane.AdjacentRightLaneIndex, nextRouteLane, nextSeg))
                {
                    kind = MesoGoalKind.PrepareLaneRight;
                    targetLaneIdx = curLane.AdjacentRightLaneIndex;
                    return true;
                }
            }

            return false;
        }

        private static bool LaneConnectsToSegmentOrLane(
            TrafficGraphData graph,
            int laneIdx,
            int targetLaneIdx,
            int targetSegmentIdx)
        {
            if (TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneIdx, targetLaneIdx) >= 0)
                return true;

            LaneData lane = graph.Lanes[laneIdx];
            int end = lane.TransitionStart + lane.TransitionCount;
            for (int t = lane.TransitionStart; t < end; t++)
            {
                int toLane = graph.Transitions[t].ToLaneIndex;
                if (toLane >= 0 && toLane < graph.Lanes.Length &&
                    graph.Lanes[toLane].SegmentIndex == targetSegmentIdx)
                {
                    return true;
                }
            }
            return false;
        }

        private bool HasPhysicalSafeMergeGap(
            TrafficSimulationState state,
            int targetLaneIdx,
            float myDist,
            float mySpeed,
            in VehicleSpec spec,
            byte mySubMask,
            out int blockingVehicleId)
        {
            blockingVehicleId = -1;
            int start = state.LaneVehicleStart[targetLaneIdx];
            int count = state.LaneVehicleCount[targetLaneIdx];
            float halfLen = spec.Length * 0.5f;

            for (int i = 0; i < count; i++)
            {
                LaneVehicleEntry other = state.SortedLaneVehicles[start + i];
                if ((other.SubLaneMask & mySubMask) == 0) continue;

                float otherHalf = other.Length * 0.5f;
                if (other.DistanceAlongLane >= myDist)
                {
                    float frontGap = (other.DistanceAlongLane - otherHalf) - (myDist + halfLen);
                    float requiredFront = spec.MinGap + math.max(0f, (mySpeed - other.Speed) * 0.9f) + _options.SafeGapMarginMeters;
                    if (frontGap < requiredFront)
                    {
                        blockingVehicleId = other.VehicleId;
                        return false;
                    }
                }
                else
                {
                    float rearGap = (myDist - halfLen) - (other.DistanceAlongLane + otherHalf);
                    float requiredRear = spec.MinGap + math.max(0f, (other.Speed - mySpeed) * 1.1f) + _options.SafeGapMarginMeters;
                    if (rearGap < requiredRear)
                    {
                        blockingVehicleId = other.VehicleId;
                        return false;
                    }
                }
            }

            return true;
        }

        private static float ComputePriorityScore(float accumulatedWaitSec, float distToEndMeters, float policyBoost)
        {
            float waitUrgency = math.clamp(accumulatedWaitSec / 4.0f, 0f, 3.0f);
            float distUrgency = math.clamp((60.0f - distToEndMeters) / 25.0f, 0f, 2.0f);
            return 1.0f + waitUrgency + distUrgency + math.max(0f, policyBoost);
        }

        private void AssignGoal(in MesoGoal goal)
        {
            if (!goal.IsValid || goal.VehicleId < 0 || goal.VehicleId >= _vehicleGoals.Length)
                return;

            _vehicleGoals[goal.VehicleId] = goal;
            var key = (goal.VehicleId, goal.TripId, goal.Kind);
            _goalIssueCounts[key] = _goalIssueCounts.TryGetValue(key, out int prev) ? prev + 1 : 1;
        }

        private void RecordFeedback(in MesoGoalFeedback feedback)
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

        private void RefreshTelemetryCounts(double simTime)
        {
            int activeGoals = 0;
            for (int v = 0; v < _vehicleGoals.Length; v++)
            {
                if (_vehicleGoals[v].IsValid && simTime <= _vehicleGoals[v].ExpirySimTimeSec)
                    activeGoals++;
            }

            int activeCommitments = 0;
            for (int i = 0; i < _commitments.Count; i++)
            {
                if (_commitments[i].IsActive) activeCommitments++;
            }

            int activeRequests = 0;
            for (int i = 0; i < _requests.Count; i++)
            {
                if (_requests[i].IsActiveAt(simTime)) activeRequests++;
            }

            _telemetry.RegionCount = _regionMap.RegionCount;
            _telemetry.ActiveGoalCount = activeGoals;
            _telemetry.ActiveCommitmentCount = activeCommitments;
            _telemetry.ActiveInterRegionRequestCount = activeRequests;
        }
    }
}
