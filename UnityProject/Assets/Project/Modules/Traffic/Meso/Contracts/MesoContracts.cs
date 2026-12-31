using Unity.Collections;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Stop-line crossing event emitted by VehicleMicroSimJob only when meso tracking is enabled.
    /// </summary>
    public struct StopLineCrossEvent
    {
        public int VehicleId;
        public uint TripId;
        public int FromLaneIndex;
        public int ToLaneIndex;
        public int TransitionIndex;
        public int JunctionIndex;
        public byte TurnType;
        public byte ApproachGroup;
    }

    /// <summary>
    /// Read-only per-step snapshot context passed ONCE per step to IMesoCoordinator.StepRegions.
    /// </summary>
    public readonly struct MesoStepContext
    {
        public readonly TrafficGraphData Graph;
        public readonly TrafficSimulationState State;
        public readonly TrafficConfig Config;
        public readonly float GlobalMaxSpeedMps;
        public readonly int StepIndex;
        public readonly double SimulationTimeSec;
        public readonly float DeltaTimeSec;
        public readonly NativeQueue<StopLineCrossEvent> StopLineEvents;

        public MesoStepContext(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficConfig config,
            float globalMaxSpeedMps,
            int stepIndex,
            double simulationTimeSec,
            float deltaTimeSec,
            NativeQueue<StopLineCrossEvent> stopLineEvents)
        {
            Graph = graph;
            State = state;
            Config = config;
            GlobalMaxSpeedMps = globalMaxSpeedMps;
            StepIndex = stepIndex;
            SimulationTimeSec = simulationTimeSec;
            DeltaTimeSec = deltaTimeSec;
            StopLineEvents = stopLineEvents;
        }
    }

    /// <summary>
    /// Read-only telemetry summary exposed by a meso coordinator for diagnostics and tests.
    /// </summary>
    public struct MesoTelemetrySnapshot
    {
        public int RegionCount;
        public int ActiveGoalCount;
        public int ActiveCommitmentCount;
        public int CompletedCommitmentCount;
        public int RejectedCommitmentCount;
        public int ExpiredCommitmentCount;
        public int DeferredUnsafeCount;
        public int RejectedUnwillingCount;
        public int AcceptedCount;
        public int RefusalSuppressedCount;
        public int OwnershipTransferCount;
        public int CommitmentHandoffCount;
        public int ActiveInterRegionRequestCount;
        public int PacingGoalsIssuedCount;
        public int PacingSuppressedSharedLaneCount;
        public int PhysicalGapConfirmCount;
    }

    /// <summary>
    /// Optional meso-level coordinator invoked ONCE per simulation step after Stages 1-2
    /// and before Stage 2.5 per-vehicle decision provider.
    /// </summary>
    public interface IMesoCoordinator
    {
        bool IsEnabled { get; }

        void StepRegions(in MesoStepContext context);

        bool TryGetVehicleGoal(int vehicleId, uint tripId, double simTimeSec, out MesoGoal goal);

        void OnStepCompleted(int stepIndex, double simTimeSec);

        void Reset();
    }
}
