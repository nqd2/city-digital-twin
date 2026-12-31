using System;
using System.Collections.Generic;
using Project.Traffic.Meso;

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
}
