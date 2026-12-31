using System;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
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
}
