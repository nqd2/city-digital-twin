using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Thread-local simulation clock bridge allowing selectors (such as HysteresisBrainSelectorBase)
    /// to read the active TrafficWorldSnapshot's SimulationTimeSec without adding extra query reads
    /// to BrainReport.SelectorReads.
    /// </summary>
    internal static class TrafficSnapshotClock
    {
        [ThreadStatic] private static string _lastSnapshotId;
        [ThreadStatic] private static double _lastSimulationTimeSec;
        [ThreadStatic] private static bool _hasValue;

        public static void Record(string snapshotId, double simulationTimeSec)
        {
            _lastSnapshotId = snapshotId;
            _lastSimulationTimeSec = simulationTimeSec;
            _hasValue = true;
        }

        public static bool TryGetSimulationTime(string snapshotId, out double simulationTimeSec)
        {
            if (_hasValue && string.Equals(_lastSnapshotId, snapshotId, StringComparison.Ordinal))
            {
                simulationTimeSec = _lastSimulationTimeSec;
                return true;
            }

            simulationTimeSec = 0.0;
            return false;
        }
    }

    /// <summary>
    /// Lazy, per-step cached IWorldSnapshot implementation backed by ITrafficObservationProvider.
    /// Each of the 6 TrafficQueries is computed at most once per snapshot instance and cached.
    /// Call Seal() after the decision step completes to block any dangling/unclosed BrainContext reads.
    /// </summary>
    public sealed class TrafficWorldSnapshot : IWorldSnapshot
    {
        private readonly ITrafficObservationProvider _provider;
        private readonly int _vehicleId;
        private readonly float _neighborScanRange;

        private bool _isSealed;

        private bool _hasEgo;
        private EgoObservation _ego;

        private bool _hasLane;
        private LaneObservation _lane;

        private bool _hasLeader;
        private LeaderObservation _leader;

        private bool _hasJunction;
        private JunctionObservation _junction;

        private bool _hasRoute;
        private RouteObservation _route;

        private bool _hasNeighbors;
        private IReadOnlyList<NeighborObservation> _neighbors;

        public string Id { get; }
        public int VehicleId => _vehicleId;
        public float NeighborScanRange => _neighborScanRange;
        public int StepIndex => _provider.StepIndex;
        public double SimulationTimeSec => _provider.SimulationTimeSec;
        public float DeltaTimeSec => _provider.DeltaTimeSec;
        public TrafficProfile Profile => _provider.Profile;
        public bool IsSealed => _isSealed;

        public bool WasEgoComputed => _hasEgo;
        public bool WasLaneComputed => _hasLane;
        public bool WasLeaderComputed => _hasLeader;
        public bool WasJunctionComputed => _hasJunction;
        public bool WasRouteComputed => _hasRoute;
        public bool WasNeighborsComputed => _hasNeighbors;

        public int TotalReadCalls { get; private set; }
        public int TotalProviderEvaluations { get; private set; }

        public TrafficWorldSnapshot(
            string id,
            int vehicleId,
            ITrafficObservationProvider provider,
            float neighborScanRange = 25f)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("A snapshot ID is required.", nameof(id));

            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            Id = id;
            _vehicleId = vehicleId;
            _neighborScanRange = neighborScanRange > 0f ? neighborScanRange : 0f;

            TrafficSnapshotClock.Record(Id, _provider.SimulationTimeSec);
        }

        /// <summary>
        /// Permanently seals this snapshot after step completion so no unclosed BrainContext
        /// can read stale simulation state after the step finishes.
        /// </summary>
        public void Seal()
        {
            _isSealed = true;
        }

        public T Read<T>(WorldQuery<T> query)
        {
            if (_isSealed)
            {
                throw new InvalidOperationException(
                    $"TrafficWorldSnapshot '{Id}' has been sealed after step completion and can no longer be read.");
            }

            if (query == null)
                throw new ArgumentNullException(nameof(query));

            TotalReadCalls++;
            TrafficSnapshotClock.Record(Id, _provider.SimulationTimeSec);

            if (ReferenceEquals(query, TrafficQueries.Ego))
            {
                if (!_hasEgo)
                {
                    _ego = _provider.GetEgoObservation(_vehicleId);
                    _hasEgo = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_ego;
            }

            if (ReferenceEquals(query, TrafficQueries.Lane))
            {
                if (!_hasLane)
                {
                    _lane = _provider.GetLaneObservation(_vehicleId);
                    _hasLane = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_lane;
            }

            if (ReferenceEquals(query, TrafficQueries.Leader))
            {
                if (!_hasLeader)
                {
                    _leader = _provider.GetLeaderObservation(_vehicleId);
                    _hasLeader = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_leader;
            }

            if (ReferenceEquals(query, TrafficQueries.Junction))
            {
                if (!_hasJunction)
                {
                    _junction = _provider.GetJunctionObservation(_vehicleId);
                    _hasJunction = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_junction;
            }

            if (ReferenceEquals(query, TrafficQueries.Route))
            {
                if (!_hasRoute)
                {
                    _route = _provider.GetRouteObservation(_vehicleId);
                    _hasRoute = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_route;
            }

            if (ReferenceEquals(query, TrafficQueries.Neighbors))
            {
                if (!_hasNeighbors)
                {
                    _neighbors = _provider.GetNeighborObservations(_vehicleId, _neighborScanRange)
                        ?? Array.Empty<NeighborObservation>();
                    _hasNeighbors = true;
                    TotalProviderEvaluations++;
                }

                return (T)(object)_neighbors;
            }

            throw new ArgumentException(
                $"Unknown WorldQuery '{query.Id}' for TrafficWorldSnapshot '{Id}'. Use static tokens from TrafficQueries.",
                nameof(query));
        }
    }
}
