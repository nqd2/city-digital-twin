using System;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Directed incoming approach -> outgoing exit movement identifier across a junction.
    /// </summary>
    public readonly struct MovementKey : IEquatable<MovementKey>
    {
        public readonly int JunctionIndex;
        public readonly int FromLaneIndex;
        public readonly int ToLaneIndex;
        public readonly byte TurnType;

        public MovementKey(int junctionIndex, int fromLaneIndex, int toLaneIndex, byte turnType)
        {
            JunctionIndex = junctionIndex;
            FromLaneIndex = fromLaneIndex;
            ToLaneIndex = toLaneIndex;
            TurnType = turnType;
        }

        public TurnKind TurnKind => (TurnKind)TurnType;

        public bool Equals(MovementKey other)
        {
            return JunctionIndex == other.JunctionIndex &&
                   FromLaneIndex == other.FromLaneIndex &&
                   ToLaneIndex == other.ToLaneIndex &&
                   TurnType == other.TurnType;
        }

        public override bool Equals(object obj)
        {
            return obj is MovementKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + JunctionIndex;
                hash = hash * 31 + FromLaneIndex;
                hash = hash * 31 + ToLaneIndex;
                hash = hash * 31 + TurnType;
                return hash;
            }
        }

        public static bool operator ==(MovementKey left, MovementKey right) => left.Equals(right);
        public static bool operator !=(MovementKey left, MovementKey right) => !left.Equals(right);

        public override string ToString()
        {
            return $"J{JunctionIndex}:{FromLaneIndex}->{ToLaneIndex}({TurnKind})";
        }
    }

    /// <summary>
    /// Per-movement real-time flow, queue extent, queue trend, downstream clearance, and read-only signal snapshot.
    /// DischargeRateVehPerSec is measured strictly from stop-line exit crossing events (never LaneTrafficStats.FlowCount).
    /// QueueLengthMeters propagates upstream across connected predecessor lanes (no 45 m cap).
    /// </summary>
    public struct MovementFlowStats
    {
        public MovementKey Key;
        public int TransitionIndex;
        public int RegionId;
        public byte ApproachGroup;

        /// <summary>
        /// True when all outgoing transitions from FromLaneIndex share a single turn type
        /// (e.g., dedicated left-turn bay or straight-only lane).
        /// False when multiple turn movements share the lane (e.g., shared through/left lane).
        /// </summary>
        public bool IsDedicatedLane;

        /// <summary>
        /// True when FromLaneIndex has exactly one outgoing legal transition.
        /// </summary>
        public bool IsSingleExitLane;

        /// <summary>
        /// Exact stop-line exit crossing events observed for this movement inside the rolling discharge window.
        /// </summary>
        public int ExitCrossingsInWindow;

        /// <summary>
        /// Measured stop-line discharge rate (vehicles/second) over the rolling window.
        /// </summary>
        public float DischargeRateVehPerSec;

        /// <summary>
        /// Cumulative stop-line exit crossings since tracker creation or Reset().
        /// </summary>
        public int TotalExitCrossings;

        /// <summary>
        /// Number of active vehicles currently approaching this movement (from lane or upstream feeders routed to it).
        /// </summary>
        public int IncomingArrivalCount;

        /// <summary>
        /// Lane-level physical queue tail length extending upstream from the stop line across connected predecessor lanes.
        /// Not capped at 45 m. For shared lanes, this describes the combined physical queue blocking the approach;
        /// do NOT sum across sibling movements sharing the same FromLaneIndex.
        /// </summary>
        public float QueueLengthMeters;

        /// <summary>
        /// Lane-level total queued vehicles across FromLaneIndex and connected upstream predecessor lanes.
        /// For shared lanes, do NOT sum across sibling movements; use MovementQueuedVehicleCount for per-movement demand.
        /// </summary>
        public int QueuedVehicleCount;

        /// <summary>
        /// Route-attributed stopped/queued vehicles on FromLaneIndex whose PlannedTransitionIndex matches this exact movement.
        /// Disjoint across sibling movements sharing the same lane (safe to sum).
        /// </summary>
        public int MovementQueuedVehicleCount;

        /// <summary>
        /// True when FromLaneIndex serves multiple turn movements (QueueLengthMeters/QueuedVehicleCount are shared lane context).
        /// </summary>
        public bool IsSharedLaneQueue;

        /// <summary>
        /// OLS trend slope of QueueLengthMeters (m/s). Positive = growing, negative = draining.
        /// </summary>
        public float QueueLengthTrendMps;

        /// <summary>
        /// OLS trend slope of QueuedVehicleCount (veh/s). Positive = growing, negative = draining.
        /// </summary>
        public float QueueCountTrendVehPerSec;

        /// <summary>
        /// Free space at the entry of the downstream exit lane ToLaneIndex (meters).
        /// </summary>
        public float DownstreamTailClearanceMeters;

        /// <summary>
        /// Smoothed relative mean speed (0..1) on the downstream exit lane ToLaneIndex.
        /// </summary>
        public float DownstreamMeanRelativeSpeed;

        /// <summary>
        /// Read-only live signal state for this movement's approach group.
        /// </summary>
        public SignalColor SignalState;

        /// <summary>
        /// Read-only elapsed time (seconds) in the current signal phase.
        /// </summary>
        public float SignalElapsedSec;

        public bool IsQueueGrowing => QueueLengthTrendMps > 0.15f || QueueCountTrendVehPerSec > 0.05f;
        public bool IsQueueDraining => QueueLengthTrendMps < -0.15f || QueueCountTrendVehPerSec < -0.05f;
        public bool IsDownstreamSaturated => DownstreamTailClearanceMeters < 15.0f;
    }

    /// <summary>
    /// Tuning options for MesoFlowTracker rolling windows and upstream queue propagation.
    /// </summary>
    [Serializable]
    public struct MesoFlowTrackerOptions
    {
        public float DischargeWindowSec;
        public float TrendWindowSec;
        public float TrendSampleIntervalSec;
        public float StoppedSpeedThresholdMps;
        public float MaxQueueTraceDistanceMeters;
        public float MaxQueueGapMeters;
        public int CrossingRingCapacity;
        public int TrendRingCapacity;

        public static MesoFlowTrackerOptions Default => new MesoFlowTrackerOptions
        {
            DischargeWindowSec = 10.0f,
            TrendWindowSec = 5.0f,
            TrendSampleIntervalSec = 0.25f,
            StoppedSpeedThresholdMps = 1.5f,
            MaxQueueTraceDistanceMeters = 350.0f,
            MaxQueueGapMeters = 12.0f,
            CrossingRingCapacity = 128,
            TrendRingCapacity = 32
        };
    }
}
