using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Conservative longitudinal brain that cruises below desired speed, maintains generous
    /// headway behind leaders, and stops early at red/yellow signals or blocked junctions.
    /// </summary>
    [Serializable]
    public sealed class CautiousCruiseBrain : Brain<BrainContext, LongitudinalCommand>
    {
        public const string DefaultBrainId = "cautious";

        [SerializeField, Range(0.25f, 1.0f)] private float speedFactor = 0.75f;
        [SerializeField, Min(0.5f)] private float minCruiseSpeedMps = 3.0f;
        [SerializeField, Min(1f)] private float stopLineCautionDistance = 12.0f;
        [SerializeField, Min(1f)] private float tightLeaderGapMeters = 4.5f;

        public CautiousCruiseBrain()
        {
        }

        public override LongitudinalCommand Evaluate(BrainContext observation)
        {
            EgoObservation ego = observation.Read(TrafficQueries.Ego);
            LeaderObservation leader = observation.Read(TrafficQueries.Leader);
            JunctionObservation junction = observation.Read(TrafficQueries.Junction);

            if (junction.HasUpcomingJunction && junction.DistanceToStopLine <= stopLineCautionDistance)
            {
                if (junction.IsRedOrYellow)
                    return LongitudinalCommand.Stop(JunctionControlIntent.RespectRules);

                if (junction.IsTargetLaneBlocked || junction.HasHigherPriorityConflict)
                    return LongitudinalCommand.Stop(JunctionControlIntent.ForceYield);
            }

            float baseCap = Mathf.Min(ego.DesiredSpeedMps, ego.MaxSpeedMps);
            float targetSpeed = Mathf.Max(minCruiseSpeedMps, baseCap * speedFactor);
            if (baseCap > 0f && targetSpeed > baseCap)
            {
                targetSpeed = baseCap;
            }

            if (leader.HasLeader)
            {
                if (leader.GapMeters <= tightLeaderGapMeters)
                {
                    float slowSpeed = Mathf.Max(0f, leader.LeaderSpeedMps * 0.85f);
                    return LongitudinalCommand.Cruise(
                        Mathf.Min(targetSpeed, slowSpeed),
                        JunctionControlIntent.RespectRules);
                }

                if (leader.GapMeters <= tightLeaderGapMeters * 2.5f)
                {
                    return LongitudinalCommand.Cruise(
                        Mathf.Min(targetSpeed, Mathf.Max(0f, leader.LeaderSpeedMps)),
                        JunctionControlIntent.RespectRules);
                }
            }

            return LongitudinalCommand.Cruise(targetSpeed, JunctionControlIntent.RespectRules);
        }
    }

    /// <summary>
    /// Balanced longitudinal brain. Defaults to returning LongitudinalCommand.Default so the
    /// native Burst IDM + TM:PE controller runs untouched, or computes balanced cruise targets
    /// when usePureBurstFallback is disabled.
    /// </summary>
    [Serializable]
    public sealed class NormalIdmBrain : Brain<BrainContext, LongitudinalCommand>
    {
        public const string DefaultBrainId = "normal";

        [SerializeField] private bool usePureBurstFallback = true;
        [SerializeField, Min(1f)] private float stopLineDistance = 10.0f;

        public NormalIdmBrain()
        {
        }

        public override LongitudinalCommand Evaluate(BrainContext observation)
        {
            if (usePureBurstFallback)
            {
                observation.Read(TrafficQueries.Ego);
                return LongitudinalCommand.Default;
            }

            EgoObservation ego = observation.Read(TrafficQueries.Ego);
            JunctionObservation junction = observation.Read(TrafficQueries.Junction);

            if (junction.HasUpcomingJunction &&
                junction.IsRedOrYellow &&
                junction.DistanceToStopLine <= stopLineDistance)
            {
                return LongitudinalCommand.Stop(JunctionControlIntent.RespectRules);
            }

            float targetSpeed = Mathf.Min(ego.DesiredSpeedMps, ego.MaxSpeedMps);
            return LongitudinalCommand.Cruise(targetSpeed, JunctionControlIntent.RespectRules);
        }
    }

    /// <summary>
    /// Higher-tempo longitudinal brain for free-flowing corridors that still obeys red/yellow
    /// traffic lights and caps speed safely when closing on a leader.
    /// </summary>
    [Serializable]
    public sealed class AggressiveCruiseBrain : Brain<BrainContext, LongitudinalCommand>
    {
        public const string DefaultBrainId = "aggressive";

        [SerializeField, Range(1.0f, 1.5f)] private float speedBoostFactor = 1.15f;
        [SerializeField, Min(1f)] private float redLightStopDistance = 10.0f;
        [SerializeField, Min(1f)] private float closeLeaderGapMeters = 3.5f;

        public AggressiveCruiseBrain()
        {
        }

        public override LongitudinalCommand Evaluate(BrainContext observation)
        {
            EgoObservation ego = observation.Read(TrafficQueries.Ego);
            LeaderObservation leader = observation.Read(TrafficQueries.Leader);
            JunctionObservation junction = observation.Read(TrafficQueries.Junction);

            if (junction.HasUpcomingJunction &&
                junction.IsRedOrYellow &&
                junction.DistanceToStopLine <= redLightStopDistance)
            {
                return LongitudinalCommand.Stop(JunctionControlIntent.RespectRules);
            }

            float desired = Mathf.Max(ego.DesiredSpeedMps * speedBoostFactor, ego.Speed + 1.0f);
            float targetSpeed = ego.MaxSpeedMps > 0f
                ? Mathf.Min(ego.MaxSpeedMps, desired)
                : desired;

            if (leader.HasLeader && leader.GapMeters <= closeLeaderGapMeters)
            {
                targetSpeed = Mathf.Min(targetSpeed, Mathf.Max(0f, leader.LeaderSpeedMps * 0.95f));
            }

            return LongitudinalCommand.Cruise(targetSpeed, JunctionControlIntent.RespectRules);
        }
    }

    /// <summary>
    /// Hysteresis-stabilized longitudinal brain selector that switches urgently to "cautious"
    /// near red/yellow signals, blocked junctions, or tight leader gaps, and transitions smoothly
    /// between "aggressive", "normal", and "cautious" based on lane flow speed.
    /// </summary>
    [Serializable]
    public sealed class TrafficConditionSpeedSelector : HysteresisBrainSelectorBase
    {
        [SerializeField] private string cautiousBrainId = CautiousCruiseBrain.DefaultBrainId;
        [SerializeField] private string normalBrainId = NormalIdmBrain.DefaultBrainId;
        [SerializeField] private string aggressiveBrainId = AggressiveCruiseBrain.DefaultBrainId;

        [SerializeField, Min(1f)] private float urgentStopLineDistance = 15.0f;
        [SerializeField, Min(1f)] private float urgentLeaderGapMeters = 6.0f;
        [SerializeField, Range(0f, 1f)] private float congestedRelativeSpeed = 0.45f;
        [SerializeField, Range(0f, 1f)] private float freeFlowRelativeSpeed = 0.78f;
        [SerializeField, Min(2f)] private float freeFlowLeaderGapMeters = 16.0f;

        public TrafficConditionSpeedSelector()
        {
        }

        protected override string EvaluateDesiredBrain(
            BrainContext context,
            IReadOnlyList<string> brainIds,
            string currentBrainId,
            out bool isUrgent)
        {
            LaneObservation lane = context.Read(TrafficQueries.Lane);
            JunctionObservation junction = context.Read(TrafficQueries.Junction);
            LeaderObservation leader = context.Read(TrafficQueries.Leader);

            bool junctionHazard = junction.HasUpcomingJunction &&
                junction.DistanceToStopLine <= urgentStopLineDistance &&
                (junction.IsRedOrYellow || junction.IsTargetLaneBlocked || junction.HasHigherPriorityConflict);

            bool tightLeader = leader.HasLeader && leader.GapMeters <= urgentLeaderGapMeters;

            if (junctionHazard || tightLeader)
            {
                isUrgent = true;
                return PickIfRegistered(brainIds, cautiousBrainId, normalBrainId);
            }

            isUrgent = false;

            if (lane.RelativeMeanSpeed <= congestedRelativeSpeed)
            {
                return PickIfRegistered(brainIds, cautiousBrainId, normalBrainId);
            }

            bool openAhead = !leader.HasLeader || leader.GapMeters >= freeFlowLeaderGapMeters;
            if (lane.RelativeMeanSpeed >= freeFlowRelativeSpeed && openAhead)
            {
                return PickIfRegistered(brainIds, aggressiveBrainId, normalBrainId);
            }

            return PickIfRegistered(brainIds, normalBrainId, cautiousBrainId);
        }
    }
}
