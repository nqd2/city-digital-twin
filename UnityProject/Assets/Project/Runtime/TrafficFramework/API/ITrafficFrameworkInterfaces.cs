using System.Collections.Generic;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Read-only observation query surface exposed to external decision providers / AI adapters.
    /// </summary>
    public interface ITrafficObservationProvider
    {
        int StepIndex { get; }
        double SimulationTimeSec { get; }
        float DeltaTimeSec { get; }
        TrafficProfile Profile { get; }

        bool IsVehicleActive(int vehicleId);
        EgoObservation GetEgoObservation(int vehicleId);
        LaneObservation GetLaneObservation(int vehicleId);
        LeaderObservation GetLeaderObservation(int vehicleId);
        JunctionObservation GetJunctionObservation(int vehicleId);
        RouteObservation GetRouteObservation(int vehicleId);
        IReadOnlyList<NeighborObservation> GetNeighborObservations(int vehicleId, float maxRangeMeters = 25f);
    }

    /// <summary>
    /// External per-vehicle decision provider hook invoked during Stage 2.5 of TrafficSimulationEngine.Step.
    /// </summary>
    public interface ITrafficDecisionProvider
    {
        bool ShouldControlVehicle(int vehicleId, VehicleType type);
        VehicleDecisionSet EvaluateVehicle(int vehicleId, ITrafficObservationProvider observations);
        void OnStepCompleted(int stepIndex, double simTimeSec);
    }

    /// <summary>
    /// Execution cadence and budget options for an attached ITrafficDecisionProvider.
    /// </summary>
    public struct TrafficDecisionOptions
    {
        /// <summary>
        /// Minimum simulated time (seconds) between evaluations for the same vehicle.
        /// 0 evaluates on every simulation step.
        /// </summary>
        public float DecisionIntervalSec;

        /// <summary>
        /// When true and DecisionIntervalSec > 0, initial cooldowns are staggered across vehicle slots
        /// to spread decision CPU cost evenly across simulation steps.
        /// </summary>
        public bool EnableStaggeredUpdates;

        /// <summary>
        /// Maximum number of active vehicles evaluated by the decision provider per step.
        /// </summary>
        public int MaxControlledVehicles;

        public static TrafficDecisionOptions Default => new TrafficDecisionOptions
        {
            DecisionIntervalSec = 0f,
            EnableStaggeredUpdates = true,
            MaxControlledVehicles = int.MaxValue
        };
    }
}
