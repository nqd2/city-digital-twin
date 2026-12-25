using System;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic.Framework.Meso
{
    /// <summary>
    /// Allowed goal kinds issued by a Voronoi meso region controller.
    /// Deliberately excludes route changes and traffic signal overrides.
    /// </summary>
    public enum MesoGoalKind : byte
    {
        None = 0,
        PrepareLaneLeft = 1,
        PrepareLaneRight = 2,
        YieldForMergeGap = 3,
        PaceApproach = 4,
        ClearJunction = 5
    }

    /// <summary>
    /// Driver / micro-simulation response to a meso coordination goal.
    /// Distinguishes safety deferral from driver refusal.
    /// </summary>
    public enum MesoGoalResponse : byte
    {
        None = 0,
        Accepted = 1,
        DeferredUnsafe = 2,
        RejectedUnwilling = 3,
        Completed = 4,
        Expired = 5
    }

    /// <summary>
    /// Lifecycle state of a shared meso commitment tracked across regions.
    /// </summary>
    public enum MesoCommitmentStatus : byte
    {
        Active = 0,
        Completed = 1,
        Rejected = 2,
        Expired = 3,
        CancelledSafe = 4
    }

    /// <summary>
    /// Inter-region advisory request sent between neighboring Voronoi controllers.
    /// Receiving controller retains sole authority over vehicles inside its region.
    /// </summary>
    public enum MesoRequestKind : byte
    {
        None = 0,
        PaceApproachDemand = 1,
        EarlyLanePrepareDemand = 2,
        CreateMergeGapDemand = 3
    }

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
    /// Tagged coordination goal assigned to a single vehicle for its current trip.
    /// Always validate (VehicleId, TripId, ExpirySimTimeSec) to prevent stale reuse on recycled slots.
    /// </summary>
    public readonly struct MesoGoal
    {
        public readonly int VehicleId;
        public readonly uint TripId;
        public readonly ulong CoordinationId;
        public readonly int OwnerRegionId;
        public readonly int PartnerVehicleId;
        public readonly MesoGoalKind Kind;
        public readonly float TargetSpeedMps;
        public readonly int TargetLaneIndex;
        public readonly double IssuedSimTimeSec;
        public readonly double ExpirySimTimeSec;
        public readonly float AccumulatedWaitSec;
        public readonly float PriorityScore;

        public bool IsValid => VehicleId >= 0 && TripId != 0u && Kind != MesoGoalKind.None;

        public static MesoGoal None => new MesoGoal(
            -1, 0u, 0UL, -1, -1, MesoGoalKind.None, 0f, -1, 0.0, 0.0, 0f, 0f);

        public MesoGoal(
            int vehicleId,
            uint tripId,
            ulong coordinationId,
            int ownerRegionId,
            int partnerVehicleId,
            MesoGoalKind kind,
            float targetSpeedMps,
            int targetLaneIndex,
            double issuedSimTimeSec,
            double expirySimTimeSec,
            float accumulatedWaitSec,
            float priorityScore)
        {
            VehicleId = vehicleId;
            TripId = tripId;
            CoordinationId = coordinationId;
            OwnerRegionId = ownerRegionId;
            PartnerVehicleId = partnerVehicleId;
            Kind = kind;
            TargetSpeedMps = math.max(0f, targetSpeedMps);
            TargetLaneIndex = targetLaneIndex;
            IssuedSimTimeSec = issuedSimTimeSec;
            ExpirySimTimeSec = expirySimTimeSec;
            AccumulatedWaitSec = math.max(0f, accumulatedWaitSec);
            PriorityScore = math.max(0f, priorityScore);
        }

        public bool Matches(int vehicleId, uint tripId, double simTimeSec)
        {
            return IsValid &&
                   VehicleId == vehicleId &&
                   TripId == tripId &&
                   simTimeSec <= ExpirySimTimeSec;
        }

        /// <summary>
        /// Converts this goal into a micro-safe VehicleControlOverride.
        /// Never sets FlagRouting and never disables safety gaps or junction rules.
        /// </summary>
        public VehicleControlOverride ToSafeControlOverride()
        {
            if (!IsValid) return VehicleControlOverride.None;

            switch (Kind)
            {
                case MesoGoalKind.PrepareLaneLeft:
                    return new VehicleControlOverride
                    {
                        OverrideFlags = VehicleControlOverride.FlagLateral,
                        LongitudinalMode = (byte)LongitudinalControlMode.UseDefault,
                        JunctionIntent = (byte)JunctionControlIntent.RespectRules,
                        LateralIntent = (byte)LateralControlIntent.ChangeLeft,
                        RespectSafetyGap = 1,
                        PreferredTransitionIndex = -1
                    };

                case MesoGoalKind.PrepareLaneRight:
                    return new VehicleControlOverride
                    {
                        OverrideFlags = VehicleControlOverride.FlagLateral,
                        LongitudinalMode = (byte)LongitudinalControlMode.UseDefault,
                        JunctionIntent = (byte)JunctionControlIntent.RespectRules,
                        LateralIntent = (byte)LateralControlIntent.ChangeRight,
                        RespectSafetyGap = 1,
                        PreferredTransitionIndex = -1
                    };

                case MesoGoalKind.YieldForMergeGap:
                case MesoGoalKind.PaceApproach:
                    return new VehicleControlOverride
                    {
                        OverrideFlags = VehicleControlOverride.FlagLongitudinal,
                        LongitudinalMode = (byte)LongitudinalControlMode.TargetSpeed,
                        JunctionIntent = (byte)JunctionControlIntent.RespectRules,
                        TargetSpeedMps = math.max(0.5f, TargetSpeedMps),
                        LateralIntent = (byte)LateralControlIntent.UseDefault,
                        RespectSafetyGap = 1,
                        PreferredTransitionIndex = -1
                    };

                case MesoGoalKind.ClearJunction:
                    return new VehicleControlOverride
                    {
                        OverrideFlags = VehicleControlOverride.FlagLongitudinal,
                        LongitudinalMode = (byte)LongitudinalControlMode.TargetSpeed,
                        JunctionIntent = (byte)JunctionControlIntent.RespectRules,
                        TargetSpeedMps = math.max(1.0f, TargetSpeedMps),
                        LateralIntent = (byte)LateralControlIntent.UseDefault,
                        RespectSafetyGap = 1,
                        PreferredTransitionIndex = -1
                    };

                default:
                    return VehicleControlOverride.None;
            }
        }
    }

    /// <summary>
    /// Recorded response from a vehicle/driver to a meso goal on a simulation step.
    /// </summary>
    public readonly struct MesoGoalFeedback
    {
        public readonly int VehicleId;
        public readonly uint TripId;
        public readonly ulong CoordinationId;
        public readonly int OwnerRegionId;
        public readonly MesoGoalKind Kind;
        public readonly MesoGoalResponse Response;
        public readonly double SimTimeSec;
        public readonly float CurrentSpeedMps;
        public readonly bool PhysicalGapConfirmed;

        public MesoGoalFeedback(
            int vehicleId,
            uint tripId,
            ulong coordinationId,
            int ownerRegionId,
            MesoGoalKind kind,
            MesoGoalResponse response,
            double simTimeSec,
            float currentSpeedMps,
            bool physicalGapConfirmed)
        {
            VehicleId = vehicleId;
            TripId = tripId;
            CoordinationId = coordinationId;
            OwnerRegionId = ownerRegionId;
            Kind = kind;
            Response = response;
            SimTimeSec = simTimeSec;
            CurrentSpeedMps = currentSpeedMps;
            PhysicalGapConfirmed = physicalGapConfirmed;
        }
    }

    /// <summary>
    /// Shared commitment between a requesting vehicle (e.g., car C needing a lane change)
    /// and an optional cooperating helper vehicle (e.g., motorbike M yielding a gap).
    /// Survives ownership transfer when either vehicle crosses a Voronoi midpoint boundary.
    /// </summary>
    public struct MesoCommitment
    {
        public ulong CoordinationId;
        public int RequesterVehicleId;
        public uint RequesterTripId;
        public int RequesterOwnerRegionId;
        public int HelperVehicleId;
        public uint HelperTripId;
        public int HelperOwnerRegionId;
        public int OriginRegionId;
        public int TargetLaneIndex;
        public double CreatedSimTimeSec;
        public double ExpirySimTimeSec;
        public float AccumulatedWaitSec;
        public float PriorityScore;
        public MesoCommitmentStatus Status;
        public MesoGoalResponse LastRequesterResponse;
        public MesoGoalResponse LastHelperResponse;
        public bool PhysicalGapObserved;

        public bool IsActive => Status == MesoCommitmentStatus.Active;
        public bool HasHelper => HelperVehicleId >= 0 && HelperTripId != 0u;

        public bool InvolvesRegion(int regionId)
        {
            return regionId >= 0 &&
                   (RequesterOwnerRegionId == regionId ||
                    HelperOwnerRegionId == regionId ||
                    OriginRegionId == regionId);
        }
    }

    /// <summary>
    /// Advisory request sent from one Voronoi region controller to a neighbor.
    /// </summary>
    public struct InterRegionRequest
    {
        public ulong RequestId;
        public int FromRegionId;
        public int ToRegionId;
        public int TargetIncomingLaneIndex;
        public int TargetExitLaneIndex;
        public ulong RelatedCoordinationId;
        public MesoRequestKind Kind;
        public float Severity;
        public float RecommendedSpeedFactor;
        public double IssuedSimTimeSec;
        public double ExpirySimTimeSec;

        public bool IsActiveAt(double simTimeSec)
        {
            return RequestId != 0UL && Kind != MesoRequestKind.None && simTimeSec <= ExpirySimTimeSec;
        }
    }

    /// <summary>
    /// Deterministic key identifying a driver's refusal for a specific coordination or request.
    /// Prevents repeatedly asking the same unwilling driver every frame.
    /// </summary>
    public readonly struct MesoRefusalKey : IEquatable<MesoRefusalKey>
    {
        public readonly int VehicleId;
        public readonly uint TripId;
        public readonly ulong CoordinationId;
        public readonly ulong RequestId;
        public readonly MesoGoalKind Kind;

        public MesoRefusalKey(
            int vehicleId,
            uint tripId,
            ulong coordinationId,
            ulong requestId,
            MesoGoalKind kind)
        {
            VehicleId = vehicleId;
            TripId = tripId;
            CoordinationId = coordinationId;
            RequestId = requestId;
            Kind = kind;
        }

        public bool Equals(MesoRefusalKey other)
        {
            return VehicleId == other.VehicleId &&
                   TripId == other.TripId &&
                   CoordinationId == other.CoordinationId &&
                   RequestId == other.RequestId &&
                   Kind == other.Kind;
        }

        public override bool Equals(object obj) => obj is MesoRefusalKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = VehicleId;
                hash = (hash * 397) ^ (int)TripId;
                hash = (hash * 397) ^ CoordinationId.GetHashCode();
                hash = (hash * 397) ^ RequestId.GetHashCode();
                hash = (hash * 397) ^ (int)Kind;
                return hash;
            }
        }
    }

    /// <summary>
    /// Deterministic per-trip driver trait helpers (zero RNG mutation).
    /// </summary>
    public static class MesoDriverTraits
    {
        /// <summary>
        /// Computes a stable cooperation willingness in [0..1] for a given seed and trip ID.
        /// Never re-rolled per frame.
        /// </summary>
        public static float ComputeCooperationWillingness(uint randomSeed, uint tripId)
        {
            uint x = randomSeed ^ (tripId * 0x9E3779B9u);
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return (x & 0x00FFFFFFu) / 16777215.0f;
        }

        /// <summary>
        /// Minimum willingness threshold for accepting a cooperative yield request.
        /// Higher priority requests do NOT force unwilling drivers; they only give
        /// modest social urgency while staying strictly bounded.
        /// </summary>
        public static bool AcceptsYieldRequest(float cooperationWillingness, bool recklessFlag)
        {
            float clamped = math.clamp(cooperationWillingness, 0f, 1f);
            float threshold = recklessFlag ? 0.65f : 0.35f;
            return clamped >= threshold;
        }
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
