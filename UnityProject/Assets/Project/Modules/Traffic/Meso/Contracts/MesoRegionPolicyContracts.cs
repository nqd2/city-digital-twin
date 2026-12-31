using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Optional read-only input passed to a pluggable per-region policy (e.g., BrainFramework adapter).
    /// Exposes no route mutation or signal override capabilities.
    /// </summary>
    public readonly struct MesoRegionPolicyInput
    {
        public readonly int RegionId;
        public readonly int StepIndex;
        public readonly double SimulationTimeSec;
        public readonly float DeltaTimeSec;
        public readonly bool IsCongested;
        public readonly float MaxQueueLengthMeters;
        public readonly float MaxQueueTrendMetersPerSec;
        public readonly float TotalDischargeRateVehPerSec;
        public readonly float MinDownstreamClearanceMeters;
        public readonly int ActiveCommitmentCount;
        public readonly int IncomingRequestCount;
        public readonly float BaselinePacingFactor;
        public readonly SignalColor ActiveSignalHint;

        public MesoRegionPolicyInput(
            int regionId,
            int stepIndex,
            double simulationTimeSec,
            float deltaTimeSec,
            bool isCongested,
            float maxQueueLengthMeters,
            float maxQueueTrendMetersPerSec,
            float totalDischargeRateVehPerSec,
            float minDownstreamClearanceMeters,
            int activeCommitmentCount,
            int incomingRequestCount,
            float baselinePacingFactor,
            SignalColor activeSignalHint)
        {
            RegionId = regionId;
            StepIndex = stepIndex;
            SimulationTimeSec = simulationTimeSec;
            DeltaTimeSec = deltaTimeSec;
            IsCongested = isCongested;
            MaxQueueLengthMeters = maxQueueLengthMeters;
            MaxQueueTrendMetersPerSec = maxQueueTrendMetersPerSec;
            TotalDischargeRateVehPerSec = totalDischargeRateVehPerSec;
            MinDownstreamClearanceMeters = minDownstreamClearanceMeters;
            ActiveCommitmentCount = activeCommitmentCount;
            IncomingRequestCount = incomingRequestCount;
            BaselinePacingFactor = baselinePacingFactor;
            ActiveSignalHint = activeSignalHint;
        }
    }

    /// <summary>
    /// Bounded advisory output returned by an optional per-region policy.
    /// Cannot override routes, signals, or safety checks.
    /// </summary>
    public readonly struct MesoRegionPolicyOutput
    {
        public readonly bool HasOverride;
        public readonly bool AllowFlowPacing;
        public readonly float PacingSpeedFactor;
        public readonly float PriorityBoost;

        public static MesoRegionPolicyOutput Default => new MesoRegionPolicyOutput(false, true, 1.0f, 0.0f);

        public MesoRegionPolicyOutput(
            bool hasOverride,
            bool allowFlowPacing,
            float pacingSpeedFactor,
            float priorityBoost)
        {
            HasOverride = hasOverride;
            AllowFlowPacing = allowFlowPacing;
            PacingSpeedFactor = math.clamp(pacingSpeedFactor, 0.35f, 1.0f);
            PriorityBoost = math.clamp(priorityBoost, 0.0f, 2.0f);
        }
    }

    /// <summary>
    /// Optional pluggable region-level policy hook (implemented by BrainAdapter without coupling TrafficFramework to BrainFramework).
    /// </summary>
    public interface IMesoRegionPolicy
    {
        MesoRegionPolicyOutput EvaluateRegion(in MesoRegionPolicyInput input);
    }
}
