using Unity.Mathematics;

namespace Project.Traffic.Meso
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
}
