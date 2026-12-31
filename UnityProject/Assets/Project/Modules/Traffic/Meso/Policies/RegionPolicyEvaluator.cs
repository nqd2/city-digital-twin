using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>Evaluates each region once. Its requests must be visible to subsequent regions.</summary>
    internal sealed class RegionPolicyEvaluator
    {
        private readonly VoronoiRegionMap _regionMap;
        private readonly MesoFlowTracker _flowTracker;
        private readonly CommitmentStore _commitmentStore;
        private readonly InterRegionRequestProcessor _requestProcessor;
        private readonly List<MovementFlowStats> _movementScratch = new List<MovementFlowStats>(32);
        private MesoRegionPolicyOutput[] _regionPolicyOutputs;

        public IReadOnlyList<MesoRegionPolicyOutput> Outputs => _regionPolicyOutputs;

        public RegionPolicyEvaluator(
            VoronoiRegionMap regionMap,
            MesoFlowTracker flowTracker,
            CommitmentStore commitmentStore,
            InterRegionRequestProcessor requestProcessor)
        {
            _regionMap = regionMap ?? throw new ArgumentNullException(nameof(regionMap));
            _flowTracker = flowTracker ?? throw new ArgumentNullException(nameof(flowTracker));
            _commitmentStore = commitmentStore ?? throw new ArgumentNullException(nameof(commitmentStore));
            _requestProcessor = requestProcessor ?? throw new ArgumentNullException(nameof(requestProcessor));

            int regionCount = math.max(1, _regionMap.RegionCount);
            _regionPolicyOutputs = new MesoRegionPolicyOutput[regionCount];
        }

        public void EvaluateRegionsAndBuildRequests(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int stepIndex,
            double simTime,
            float dt,
            in MesoCoordinatorOptions options,
            Dictionary<int, IMesoRegionPolicy> regionPolicies,
            IMesoRegionPolicy defaultRegionPolicy,
            FlowPacingPolicy pacing)
        {
            _requestProcessor.BeginStepAndExpire(simTime);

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

                    bool satNow = m.DownstreamTailClearanceMeters < options.DownstreamSaturationClearanceMeters &&
                                  (m.DownstreamMeanRelativeSpeed < options.DownstreamSlowSpeedRatio ||
                                   m.DownstreamTailClearanceMeters < 6.0f);
                    bool growingQueue = m.QueueLengthMeters >= options.GrowingQueueTriggerMeters && m.IsQueueGrowing;
                    if (satNow || growingQueue)
                    {
                        isCongested = true;
                    }
                }

                if (float.IsInfinity(minDownstreamClear)) minDownstreamClear = 100f;
                if (!sawRed && _movementScratch.Count > 0) signalHint = _movementScratch[0].SignalState;

                int regionActiveCommitments = _commitmentStore.CountActiveForRegion(r);
                int incomingReqCount = _requestProcessor.CountActiveForRegion(r, simTime);

                float baselinePacing = isCongested
                    ? math.lerp(options.MaxPacingSpeedFactor, options.MinPacingSpeedFactor,
                        math.clamp(maxQueueLen / 80f, 0f, 1f))
                    : 1.0f;

                MesoRegionPolicyOutput policyOut = MesoRegionPolicyOutput.Default;
                IMesoRegionPolicy policy = regionPolicies.TryGetValue(r, out IMesoRegionPolicy specific)
                    ? specific
                    : defaultRegionPolicy;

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

                // Do not batch these calls after the loop: incoming request counts depend on order.
                pacing.BuildRegionRequests(graph, state, r, _movementScratch, in policyOut, simTime, dt, in options);
            }

            _requestProcessor.WithdrawUnrefreshedPacingRequests();
        }
    }
}
