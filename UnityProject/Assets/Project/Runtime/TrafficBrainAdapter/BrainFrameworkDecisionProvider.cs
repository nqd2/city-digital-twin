using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Diagnostic trace capturing the most recent BrainFramework evaluation for a single vehicle.
    /// </summary>
    public sealed class VehicleDecisionTrace
    {
        public int VehicleId { get; }
        public string SnapshotId { get; }
        public int StepIndex { get; }
        public double SimulationTimeSec { get; }
        public SafeBrainStepOutcome<LongitudinalCommand> LongitudinalOutcome { get; }
        public SafeBrainStepOutcome<LateralCommand> LateralOutcome { get; }
        public SafeBrainStepOutcome<RoutingCommand> RoutingOutcome { get; }
        public VehicleDecisionSet DecisionSet { get; }

        public VehicleDecisionTrace(
            int vehicleId,
            string snapshotId,
            int stepIndex,
            double simulationTimeSec,
            SafeBrainStepOutcome<LongitudinalCommand> longitudinalOutcome,
            SafeBrainStepOutcome<LateralCommand> lateralOutcome,
            SafeBrainStepOutcome<RoutingCommand> routingOutcome,
            VehicleDecisionSet decisionSet)
        {
            VehicleId = vehicleId;
            SnapshotId = snapshotId;
            StepIndex = stepIndex;
            SimulationTimeSec = simulationTimeSec;
            LongitudinalOutcome = longitudinalOutcome;
            LateralOutcome = lateralOutcome;
            RoutingOutcome = routingOutcome;
            DecisionSet = decisionSet;
        }
    }

    /// <summary>
    /// Bridges Project.Traffic.Framework's Stage 2.5 ITrafficDecisionProvider hook to up to three
    /// orthogonal BrainFrameWork scopes (Longitudinal, Lateral, Routing) sharing a single lazy
    /// TrafficWorldSnapshot per vehicle evaluation step.
    /// </summary>
    public sealed class BrainFrameworkDecisionProvider : ITrafficDecisionProvider
    {
        private readonly Dictionary<int, VehicleDecisionTrace> _tracesByVehicle =
            new Dictionary<int, VehicleDecisionTrace>();

        public BrainScope<BrainContext, LongitudinalCommand> LongitudinalScope { get; }
        public BrainScope<BrainContext, LateralCommand> LateralScope { get; }
        public BrainScope<BrainContext, RoutingCommand> RoutingScope { get; }

        public VehicleTypeMask ControlledVehicleTypes { get; set; }
        public float NeighborScanRangeMeters { get; set; }
        public Func<long?> KnowledgeVersionProvider { get; set; }
        public Action<Exception> OnBrainError { get; set; }

        public BrainDecisionTelemetry Telemetry { get; }
        public VehicleDecisionTrace LastTrace { get; private set; }
        public int LastCompletedStepIndex { get; private set; }
        public double LastCompletedSimTimeSec { get; private set; }

        public bool HasAnyScope =>
            LongitudinalScope != null || LateralScope != null || RoutingScope != null;

        public event Action<int, double> StepCompleted;

        public BrainFrameworkDecisionProvider(
            BrainScope<BrainContext, LongitudinalCommand> longitudinalScope = null,
            BrainScope<BrainContext, LateralCommand> lateralScope = null,
            BrainScope<BrainContext, RoutingCommand> routingScope = null,
            VehicleTypeMask controlledVehicleTypes = VehicleTypeMask.All,
            float neighborScanRangeMeters = 25f,
            Func<long?> knowledgeVersionProvider = null,
            Action<Exception> onBrainError = null,
            BrainDecisionTelemetry telemetry = null)
        {
            LongitudinalScope = longitudinalScope;
            LateralScope = lateralScope;
            RoutingScope = routingScope;
            ControlledVehicleTypes = controlledVehicleTypes;
            NeighborScanRangeMeters = neighborScanRangeMeters > 0f ? neighborScanRangeMeters : 0f;
            KnowledgeVersionProvider = knowledgeVersionProvider;
            OnBrainError = onBrainError;
            Telemetry = telemetry ?? new BrainDecisionTelemetry();
        }

        public bool ShouldControlVehicle(int vehicleId, VehicleType type)
        {
            if (!HasAnyScope)
                return false;

            return (ControlledVehicleTypes & VehicleSpec.ToMask(type)) != VehicleTypeMask.None;
        }

        public VehicleDecisionSet EvaluateVehicle(int vehicleId, ITrafficObservationProvider observations)
        {
            if (observations == null || !HasAnyScope)
                return VehicleDecisionSet.Default;

            string snapshotId = $"{observations.StepIndex}:{vehicleId}";
            var snapshot = new TrafficWorldSnapshot(
                snapshotId,
                vehicleId,
                observations,
                NeighborScanRangeMeters);

            long? knowledgeVersion = KnowledgeVersionProvider != null
                ? KnowledgeVersionProvider()
                : null;

            LongitudinalCommand longitudinal = LongitudinalCommand.Default;
            LateralCommand lateral = LateralCommand.Default;
            RoutingCommand routing = RoutingCommand.Default;

            SafeBrainStepOutcome<LongitudinalCommand> longitudinalOutcome = null;
            SafeBrainStepOutcome<LateralCommand> lateralOutcome = null;
            SafeBrainStepOutcome<RoutingCommand> routingOutcome = null;

            try
            {
                if (LongitudinalScope != null)
                {
                    longitudinalOutcome = SafeBrainScopeRunner.StepSnapshotSafe(
                        LongitudinalScope,
                        snapshot,
                        LongitudinalCommand.Default,
                        knowledgeVersion,
                        OnBrainError,
                        sealSnapshotAfterStep: false);

                    longitudinal = longitudinalOutcome.EffectiveResult;
                    Telemetry.Record(LongitudinalScope.Id, longitudinalOutcome);
                }

                if (LateralScope != null)
                {
                    lateralOutcome = SafeBrainScopeRunner.StepSnapshotSafe(
                        LateralScope,
                        snapshot,
                        LateralCommand.Default,
                        knowledgeVersion,
                        OnBrainError,
                        sealSnapshotAfterStep: false);

                    lateral = lateralOutcome.EffectiveResult;
                    Telemetry.Record(LateralScope.Id, lateralOutcome);
                }

                if (RoutingScope != null)
                {
                    routingOutcome = SafeBrainScopeRunner.StepSnapshotSafe(
                        RoutingScope,
                        snapshot,
                        RoutingCommand.Default,
                        knowledgeVersion,
                        OnBrainError,
                        sealSnapshotAfterStep: false);

                    routing = routingOutcome.EffectiveResult;
                    Telemetry.Record(RoutingScope.Id, routingOutcome);
                }
            }
            finally
            {
                snapshot.Seal();
            }

            var decisionSet = new VehicleDecisionSet(longitudinal, lateral, routing);
            var trace = new VehicleDecisionTrace(
                vehicleId,
                snapshotId,
                observations.StepIndex,
                observations.SimulationTimeSec,
                longitudinalOutcome,
                lateralOutcome,
                routingOutcome,
                decisionSet);

            LastTrace = trace;
            _tracesByVehicle[vehicleId] = trace;
            return decisionSet;
        }

        public void OnStepCompleted(int stepIndex, double simTimeSec)
        {
            LastCompletedStepIndex = stepIndex;
            LastCompletedSimTimeSec = simTimeSec;
            StepCompleted?.Invoke(stepIndex, simTimeSec);
        }

        public bool TryGetLastTrace(int vehicleId, out VehicleDecisionTrace trace)
        {
            return _tracesByVehicle.TryGetValue(vehicleId, out trace);
        }

        public void ClearTraces()
        {
            LastTrace = null;
            _tracesByVehicle.Clear();
        }
    }
}
