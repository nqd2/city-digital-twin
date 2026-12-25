using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using Project.Traffic.Framework.Meso;

namespace Project.Runtime.Traffic.BrainAdapter.Meso
{
    /// <summary>
    /// Canonical BrainScope identifiers for optional Voronoi meso region policy brains.
    /// </summary>
    public static class MesoScopeIds
    {
        public const string RegionPolicy = "traffic.meso.region_policy";
    }

    /// <summary>
    /// Immutable read-only summary of queue length, trend, and downstream clearance for a Voronoi region.
    /// Distinguishes growing queues from draining queues using rolling OLS trend slopes.
    /// </summary>
    public readonly struct MesoQueueTrendSummary
    {
        public readonly float MaxQueueLengthMeters;
        public readonly float MaxQueueTrendMetersPerSec;
        public readonly bool IsAnyQueueGrowing;
        public readonly bool IsAnyQueueDraining;
        public readonly bool HasDedicatedLaneQueue;
        public readonly float MinDownstreamClearanceMeters;
        public readonly bool IsCongested;

        public static MesoQueueTrendSummary Empty => new MesoQueueTrendSummary(
            0f, 0f, false, false, false, float.PositiveInfinity, false);

        public MesoQueueTrendSummary(
            float maxQueueLengthMeters,
            float maxQueueTrendMetersPerSec,
            bool isAnyQueueGrowing,
            bool isAnyQueueDraining,
            bool hasDedicatedLaneQueue,
            float minDownstreamClearanceMeters,
            bool isCongested)
        {
            MaxQueueLengthMeters = maxQueueLengthMeters;
            MaxQueueTrendMetersPerSec = maxQueueTrendMetersPerSec;
            IsAnyQueueGrowing = isAnyQueueGrowing;
            IsAnyQueueDraining = isAnyQueueDraining;
            HasDedicatedLaneQueue = hasDedicatedLaneQueue;
            MinDownstreamClearanceMeters = minDownstreamClearanceMeters;
            IsCongested = isCongested;
        }
    }

    /// <summary>
    /// Immutable read-only summary of traffic signal phases inside a Voronoi region.
    /// Region brains may inspect signal timing/state but cannot override signals.
    /// </summary>
    public readonly struct MesoRegionSignalSummary
    {
        public readonly SignalColor ActiveSignalHint;
        public readonly int GreenMovementCount;
        public readonly int YellowMovementCount;
        public readonly int RedMovementCount;

        public bool HasGreenMovement => GreenMovementCount > 0;
        public bool HasRedMovement => RedMovementCount > 0;

        public static MesoRegionSignalSummary FromHint(SignalColor hint)
        {
            int green = hint == SignalColor.Green ? 1 : 0;
            int yellow = hint == SignalColor.Yellow ? 1 : 0;
            int red = (hint == SignalColor.Red || hint == SignalColor.AllRed) ? 1 : 0;
            return new MesoRegionSignalSummary(hint, green, yellow, red);
        }

        public MesoRegionSignalSummary(
            SignalColor activeSignalHint,
            int greenMovementCount,
            int yellowMovementCount,
            int redMovementCount)
        {
            ActiveSignalHint = activeSignalHint;
            GreenMovementCount = greenMovementCount;
            YellowMovementCount = yellowMovementCount;
            RedMovementCount = redMovementCount;
        }
    }

    /// <summary>
    /// Static reference-matched, strictly read-only WorldQuery tokens for Voronoi meso region brains.
    /// Design boundary: exposes traffic flow stats, queue trends, commitments, incoming inter-region
    /// requests, policy input summary, and read-only signal state — NO route mutation or signal overrides.
    /// </summary>
    public static class MesoQueries
    {
        public static readonly WorldQuery<IReadOnlyList<Project.Traffic.Framework.Meso.MovementFlowStats>> MovementFlowStats =
            new WorldQuery<IReadOnlyList<Project.Traffic.Framework.Meso.MovementFlowStats>>("meso.movement_flow_stats");

        public static readonly WorldQuery<MesoQueueTrendSummary> QueueTrend =
            new WorldQuery<MesoQueueTrendSummary>("meso.queue_trend");

        public static readonly WorldQuery<IReadOnlyList<MesoCommitment>> ActiveCommitments =
            new WorldQuery<IReadOnlyList<MesoCommitment>>("meso.active_commitments");

        public static readonly WorldQuery<IReadOnlyList<InterRegionRequest>> IncomingRequests =
            new WorldQuery<IReadOnlyList<InterRegionRequest>>("meso.incoming_requests");

        public static readonly WorldQuery<MesoRegionPolicyInput> PolicyInput =
            new WorldQuery<MesoRegionPolicyInput>("meso.policy_input");

        public static readonly WorldQuery<MesoRegionSignalSummary> SignalState =
            new WorldQuery<MesoRegionSignalSummary>("meso.signal_state");

        /// <summary>
        /// Zero-allocation bit positions matching the 6 MesoQueries tokens for audit tracking.
        /// </summary>
        internal const int BitMovementFlowStats = 1 << 0;
        internal const int BitQueueTrend = 1 << 1;
        internal const int BitActiveCommitments = 1 << 2;
        internal const int BitIncomingRequests = 1 << 3;
        internal const int BitPolicyInput = 1 << 4;
        internal const int BitSignalState = 1 << 5;
        internal const int QueryCount = 6;
    }
}
