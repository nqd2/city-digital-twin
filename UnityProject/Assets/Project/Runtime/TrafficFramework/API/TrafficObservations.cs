using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Immutable ego-vehicle kinematic and behavioral observation snapshot.
    /// </summary>
    public readonly struct EgoObservation
    {
        public readonly int VehicleId;
        public readonly uint TripId;
        public readonly VehicleType VehicleType;
        public readonly Vector3 Position;
        public readonly Vector3 Forward;
        public readonly Vector3 Velocity;
        public readonly float Speed;
        public readonly float Acceleration;
        public readonly float Length;
        public readonly float Width;
        public readonly float Radius;
        public readonly float MaxSpeedMps;
        public readonly float DesiredSpeedMps;
        public readonly float LateralOffset;
        public readonly byte SubLaneIndex;
        public readonly VehicleTransitState TransitState;
        public readonly float WaitTimer;
        public readonly float BlockTimer;

        public EgoObservation(
            int vehicleId,
            uint tripId,
            VehicleType vehicleType,
            Vector3 position,
            Vector3 forward,
            Vector3 velocity,
            float speed,
            float acceleration,
            float length,
            float width,
            float radius,
            float maxSpeedMps,
            float desiredSpeedMps,
            float lateralOffset,
            byte subLaneIndex,
            VehicleTransitState transitState,
            float waitTimer,
            float blockTimer)
        {
            VehicleId = vehicleId;
            TripId = tripId;
            VehicleType = vehicleType;
            Position = position;
            Forward = forward;
            Velocity = velocity;
            Speed = speed;
            Acceleration = acceleration;
            Length = length;
            Width = width;
            Radius = radius;
            MaxSpeedMps = maxSpeedMps;
            DesiredSpeedMps = desiredSpeedMps;
            LateralOffset = lateralOffset;
            SubLaneIndex = subLaneIndex;
            TransitState = transitState;
            WaitTimer = waitTimer;
            BlockTimer = blockTimer;
        }
    }

    /// <summary>
    /// Immutable summary of an adjacent same-direction lane.
    /// </summary>
    public readonly struct AdjacentLaneSummary
    {
        public readonly int LaneIndex;
        public readonly float Width;
        public readonly float SpeedLimitMps;
        public readonly float RelativeMeanSpeed;
        public readonly int VehicleCount;
        public readonly float TailClearance;

        public bool IsValid => LaneIndex >= 0;

        public static AdjacentLaneSummary None => new AdjacentLaneSummary(-1, 0f, 0f, 1f, 0, 0f);

        public AdjacentLaneSummary(
            int laneIndex,
            float width,
            float speedLimitMps,
            float relativeMeanSpeed,
            int vehicleCount,
            float tailClearance)
        {
            LaneIndex = laneIndex;
            Width = width;
            SpeedLimitMps = speedLimitMps;
            RelativeMeanSpeed = relativeMeanSpeed;
            VehicleCount = vehicleCount;
            TailClearance = tailClearance;
        }
    }

    /// <summary>
    /// Immutable observation of the vehicle's current lane and immediate adjacent lanes.
    /// </summary>
    public readonly struct LaneObservation
    {
        public readonly int LaneIndex;
        public readonly int SegmentIndex;
        public readonly float Length;
        public readonly float Width;
        public readonly float SpeedLimitMps;
        public readonly float DistanceAlongLane;
        public readonly float RemainingDistance;
        public readonly int SubLaneCount;
        public readonly bool AllowsRightFiltering;
        public readonly float RelativeMeanSpeed;
        public readonly int VehicleCount;
        public readonly bool HasLeftLane;
        public readonly bool HasRightLane;
        public readonly AdjacentLaneSummary LeftLane;
        public readonly AdjacentLaneSummary RightLane;

        public LaneObservation(
            int laneIndex,
            int segmentIndex,
            float length,
            float width,
            float speedLimitMps,
            float distanceAlongLane,
            float remainingDistance,
            int subLaneCount,
            bool allowsRightFiltering,
            float relativeMeanSpeed,
            int vehicleCount,
            bool hasLeftLane,
            bool hasRightLane,
            AdjacentLaneSummary leftLane,
            AdjacentLaneSummary rightLane)
        {
            LaneIndex = laneIndex;
            SegmentIndex = segmentIndex;
            Length = length;
            Width = width;
            SpeedLimitMps = speedLimitMps;
            DistanceAlongLane = distanceAlongLane;
            RemainingDistance = remainingDistance;
            SubLaneCount = subLaneCount;
            AllowsRightFiltering = allowsRightFiltering;
            RelativeMeanSpeed = relativeMeanSpeed;
            VehicleCount = vehicleCount;
            HasLeftLane = hasLeftLane;
            HasRightLane = hasRightLane;
            LeftLane = leftLane;
            RightLane = rightLane;
        }
    }

    /// <summary>
    /// Immutable observation of the immediate physical leader vehicle ahead (sublane-aware).
    /// </summary>
    public readonly struct LeaderObservation
    {
        public readonly bool HasLeader;
        public readonly float GapMeters;
        public readonly float LeaderSpeedMps;
        public readonly bool IsSameLane;
        public readonly bool IsAheadAcrossJunction;
        public readonly int LeaderVehicleId;

        public static LeaderObservation None => new LeaderObservation(false, 60.0f, 30.0f, false, false, -1);

        public LeaderObservation(
            bool hasLeader,
            float gapMeters,
            float leaderSpeedMps,
            bool isSameLane,
            bool isAheadAcrossJunction,
            int leaderVehicleId)
        {
            HasLeader = hasLeader;
            GapMeters = gapMeters;
            LeaderSpeedMps = leaderSpeedMps;
            IsSameLane = isSameLane;
            IsAheadAcrossJunction = isAheadAcrossJunction;
            LeaderVehicleId = leaderVehicleId;
        }
    }

    /// <summary>
    /// Immutable observation of the upcoming downstream junction, signal, blockage, and priority conflicts.
    /// </summary>
    public readonly struct JunctionObservation
    {
        public readonly bool HasUpcomingJunction;
        public readonly int JunctionIndex;
        public readonly float DistanceToStopLine;
        public readonly TrafficControlKind ControlKind;
        public readonly SignalColor SignalColor;
        public readonly float PhaseElapsed;
        public readonly bool IsRedOrYellow;
        public readonly TurnKind TurnKind;
        public readonly byte PriorityRank;
        public readonly bool IsTargetLaneBlocked;
        public readonly bool HasHigherPriorityConflict;

        public static JunctionObservation None => new JunctionObservation(
            false, -1, float.PositiveInfinity, TrafficControlKind.None, SignalColor.Green, 0f, false, TurnKind.Straight, 0, false, false);

        public JunctionObservation(
            bool hasUpcomingJunction,
            int junctionIndex,
            float distanceToStopLine,
            TrafficControlKind controlKind,
            SignalColor signalColor,
            float phaseElapsed,
            bool isRedOrYellow,
            TurnKind turnKind,
            byte priorityRank,
            bool isTargetLaneBlocked,
            bool hasHigherPriorityConflict)
        {
            HasUpcomingJunction = hasUpcomingJunction;
            JunctionIndex = junctionIndex;
            DistanceToStopLine = distanceToStopLine;
            ControlKind = controlKind;
            SignalColor = signalColor;
            PhaseElapsed = phaseElapsed;
            IsRedOrYellow = isRedOrYellow;
            TurnKind = turnKind;
            PriorityRank = priorityRank;
            IsTargetLaneBlocked = isTargetLaneBlocked;
            HasHigherPriorityConflict = hasHigherPriorityConflict;
        }
    }

    /// <summary>
    /// Immutable descriptor for one legal outgoing transition from the vehicle's current lane.
    /// </summary>
    public readonly struct TransitionOption
    {
        public readonly int TransitionIndex;
        public readonly int ToLaneIndex;
        public readonly TurnKind TurnKind;
        public readonly byte PriorityRank;
        public readonly float TargetLaneRelativeSpeed;
        public readonly float TargetLaneTailClearance;
        public readonly int TargetLaneVehicleCount;

        public TransitionOption(
            int transitionIndex,
            int toLaneIndex,
            TurnKind turnKind,
            byte priorityRank,
            float targetLaneRelativeSpeed,
            float targetLaneTailClearance,
            int targetLaneVehicleCount)
        {
            TransitionIndex = transitionIndex;
            ToLaneIndex = toLaneIndex;
            TurnKind = turnKind;
            PriorityRank = priorityRank;
            TargetLaneRelativeSpeed = targetLaneRelativeSpeed;
            TargetLaneTailClearance = targetLaneTailClearance;
            TargetLaneVehicleCount = targetLaneVehicleCount;
        }
    }

    /// <summary>
    /// Immutable observation of the vehicle's active route progress and available outgoing transitions.
    /// </summary>
    public readonly struct RouteObservation
    {
        public readonly int CurrentStep;
        public readonly int RouteLength;
        public readonly int DestinationLaneIndex;
        public readonly Vector3 DestinationPosition;
        public readonly Vector3 LookaheadWaypoint;
        public readonly int PlannedTransitionIndex;
        public readonly int NextLaneIndex;
        public readonly IReadOnlyList<TransitionOption> AvailableTransitions;

        public static RouteObservation Empty => new RouteObservation(
            0, 0, -1, Vector3.zero, Vector3.zero, -1, -1, Array.Empty<TransitionOption>());

        public RouteObservation(
            int currentStep,
            int routeLength,
            int destinationLaneIndex,
            Vector3 destinationPosition,
            Vector3 lookaheadWaypoint,
            int plannedTransitionIndex,
            int nextLaneIndex,
            IReadOnlyList<TransitionOption> availableTransitions)
        {
            CurrentStep = currentStep;
            RouteLength = routeLength;
            DestinationLaneIndex = destinationLaneIndex;
            DestinationPosition = destinationPosition;
            LookaheadWaypoint = lookaheadWaypoint;
            PlannedTransitionIndex = plannedTransitionIndex;
            NextLaneIndex = nextLaneIndex;
            AvailableTransitions = availableTransitions ?? Array.Empty<TransitionOption>();
        }
    }

    /// <summary>
    /// Immutable observation of a nearby neighbor vehicle within local sensor range.
    /// </summary>
    public readonly struct NeighborObservation
    {
        public readonly int VehicleId;
        public readonly VehicleType VehicleType;
        public readonly Vector3 Position;
        public readonly Vector3 Velocity;
        public readonly float Speed;
        public readonly float Radius;
        public readonly Vector3 RelativeOffset;
        public readonly int LaneIndex;
        public readonly bool IsSameLane;
        public readonly bool IsOncoming;

        public NeighborObservation(
            int vehicleId,
            VehicleType vehicleType,
            Vector3 position,
            Vector3 velocity,
            float speed,
            float radius,
            Vector3 relativeOffset,
            int laneIndex,
            bool isSameLane,
            bool isOncoming)
        {
            VehicleId = vehicleId;
            VehicleType = vehicleType;
            Position = position;
            Velocity = velocity;
            Speed = speed;
            Radius = radius;
            RelativeOffset = relativeOffset;
            LaneIndex = laneIndex;
            IsSameLane = isSameLane;
            IsOncoming = isOncoming;
        }
    }
}
