using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Concrete ITrafficObservationProvider backed directly by TrafficGraphData and TrafficSimulationState.
    /// Mirrors VehicleMicroSimJob's exact leader, signal, blocked-junction, and priority-conflict logic,
    /// delegating per-vehicle perception to VehiclePerceptionBuilder and junction/route context to
    /// JunctionContextObservationBuilder.
    /// </summary>
    public sealed class TrafficWorldObservationProvider : ITrafficObservationProvider
    {
        private readonly TrafficGraphData _graph;
        private readonly TrafficSimulationState _state;
        private readonly HashSet<int> _seenNeighbors = new HashSet<int>();

        private TrafficConfig _config;
        private float _globalMaxSpeedMps;
        private int _stepIndex;
        private double _simulationTimeSec;
        private float _deltaTimeSec;

        public int StepIndex => _stepIndex;
        public double SimulationTimeSec => _simulationTimeSec;
        public float DeltaTimeSec => _deltaTimeSec;
        public TrafficProfile Profile => _config.Profile;

        public TrafficWorldObservationProvider(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficConfig config,
            float globalMaxSpeedMps)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _state = state ?? throw new ArgumentNullException(nameof(state));
            _config = config;
            _globalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
        }

        public void BeginStep(
            int stepIndex,
            double simulationTimeSec,
            float deltaTimeSec,
            TrafficConfig config,
            float globalMaxSpeedMps)
        {
            _stepIndex = stepIndex;
            _simulationTimeSec = simulationTimeSec;
            _deltaTimeSec = deltaTimeSec;
            _config = config;
            _globalMaxSpeedMps = math.max(3.0f, globalMaxSpeedMps);
        }

        public bool IsVehicleActive(int vehicleId)
        {
            return VehiclePerceptionBuilder.IsVehicleActive(_graph, _state, vehicleId);
        }

        public EgoObservation GetEgoObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return default;

            return VehiclePerceptionBuilder.BuildEgoObservation(_graph, _state, in _config, _globalMaxSpeedMps, vehicleId);
        }

        public LaneObservation GetLaneObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return default;

            return VehiclePerceptionBuilder.BuildLaneObservation(_graph, _state, vehicleId);
        }

        public LeaderObservation GetLeaderObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return LeaderObservation.None;

            return VehiclePerceptionBuilder.BuildLeaderObservation(_graph, _state, in _config, vehicleId);
        }

        public JunctionObservation GetJunctionObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return JunctionObservation.None;

            return JunctionContextObservationBuilder.BuildJunctionObservation(_graph, _state, in _config, vehicleId);
        }

        public RouteObservation GetRouteObservation(int vehicleId)
        {
            if (!IsVehicleActive(vehicleId))
                return RouteObservation.Empty;

            return JunctionContextObservationBuilder.BuildRouteObservation(_graph, _state, vehicleId);
        }

        public IReadOnlyList<NeighborObservation> GetNeighborObservations(int vehicleId, float maxRangeMeters = 25f)
        {
            if (!IsVehicleActive(vehicleId) || maxRangeMeters <= 0f)
                return Array.Empty<NeighborObservation>();

            return VehiclePerceptionBuilder.BuildNeighborObservations(
                _graph, _state, in _config, _seenNeighbors, vehicleId, maxRangeMeters);
        }
    }
}
