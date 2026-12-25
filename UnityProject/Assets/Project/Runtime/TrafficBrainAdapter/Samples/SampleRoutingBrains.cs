using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Routing brain that follows the simulator's Burst A* planned route without overriding transitions.
    /// </summary>
    [Serializable]
    public sealed class FollowPlannedRouteBrain : Brain<BrainContext, RoutingCommand>
    {
        public const string DefaultBrainId = "follow-route";

        public FollowPlannedRouteBrain()
        {
        }

        public override RoutingCommand Evaluate(BrainContext observation)
        {
            return RoutingCommand.Default;
        }
    }

    /// <summary>
    /// Routing brain that inspects RouteObservation.AvailableTransitions and picks the legal outgoing
    /// transition whose target lane has the best combined TargetLaneRelativeSpeed and TargetLaneTailClearance.
    /// </summary>
    [Serializable]
    public sealed class LeastCongestedTurnBrain : Brain<BrainContext, RoutingCommand>
    {
        public const string DefaultBrainId = "least-congested";

        [SerializeField, Min(0f)] private float relativeSpeedWeight = 1.0f;
        [SerializeField, Min(0f)] private float tailClearanceWeight = 0.05f;
        [SerializeField, Min(1f)] private float maxClearanceBonusMeters = 25.0f;
        [SerializeField, Min(0f)] private float minImprovementMargin = 0.20f;

        public LeastCongestedTurnBrain()
        {
        }

        public override RoutingCommand Evaluate(BrainContext observation)
        {
            RouteObservation route = observation.Read(TrafficQueries.Route);
            IReadOnlyList<TransitionOption> transitions = route.AvailableTransitions;

            if (transitions == null || transitions.Count <= 1)
            {
                return RoutingCommand.Default;
            }

            int bestTransitionIndex = -1;
            float bestScore = float.NegativeInfinity;
            float plannedScore = float.NegativeInfinity;
            bool foundPlanned = false;

            for (int i = 0; i < transitions.Count; i++)
            {
                TransitionOption option = transitions[i];
                float clearanceBonus = Mathf.Min(Mathf.Max(0f, option.TargetLaneTailClearance), maxClearanceBonusMeters);
                float score = (option.TargetLaneRelativeSpeed * relativeSpeedWeight) +
                              (clearanceBonus * tailClearanceWeight);

                if (option.TransitionIndex == route.PlannedTransitionIndex)
                {
                    plannedScore = score;
                    foundPlanned = true;
                }

                if (option.TurnKind == TurnKind.UTurn)
                {
                    continue;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTransitionIndex = option.TransitionIndex;
                }
            }

            if (bestTransitionIndex < 0)
            {
                return RoutingCommand.Default;
            }

            if (foundPlanned &&
                bestTransitionIndex == route.PlannedTransitionIndex)
            {
                return RoutingCommand.Default;
            }

            if (foundPlanned && bestScore < plannedScore + minImprovementMargin)
            {
                return RoutingCommand.Default;
            }

            return RoutingCommand.UseTransition(bestTransitionIndex);
        }
    }

    /// <summary>
    /// Hysteresis-stabilized routing selector that switches to "least-congested" when the upcoming
    /// junction target lane is blocked or heavily congested, otherwise stays on "follow-route".
    /// </summary>
    [Serializable]
    public sealed class JunctionFlowSelector : HysteresisBrainSelectorBase
    {
        [SerializeField] private string followRouteBrainId = FollowPlannedRouteBrain.DefaultBrainId;
        [SerializeField] private string leastCongestedBrainId = LeastCongestedTurnBrain.DefaultBrainId;

        [SerializeField, Range(0f, 1f)] private float congestedTargetSpeedThreshold = 0.35f;
        [SerializeField, Min(1f)] private float lowTargetClearanceMeters = 5.0f;
        [SerializeField, Min(2f)] private float approachDistanceMeters = 35.0f;

        public JunctionFlowSelector()
        {
        }

        protected override string EvaluateDesiredBrain(
            BrainContext context,
            IReadOnlyList<string> brainIds,
            string currentBrainId,
            out bool isUrgent)
        {
            JunctionObservation junction = context.Read(TrafficQueries.Junction);
            RouteObservation route = context.Read(TrafficQueries.Route);

            if (route.AvailableTransitions == null || route.AvailableTransitions.Count <= 1)
            {
                isUrgent = false;
                return PickIfRegistered(brainIds, followRouteBrainId, leastCongestedBrainId);
            }

            if (junction.HasUpcomingJunction && junction.DistanceToStopLine <= approachDistanceMeters)
            {
                if (junction.IsTargetLaneBlocked)
                {
                    isUrgent = true;
                    return PickIfRegistered(brainIds, leastCongestedBrainId, followRouteBrainId);
                }

                IReadOnlyList<TransitionOption> transitions = route.AvailableTransitions;
                for (int i = 0; i < transitions.Count; i++)
                {
                    TransitionOption option = transitions[i];
                    if (option.TransitionIndex == route.PlannedTransitionIndex)
                    {
                        if (option.TargetLaneRelativeSpeed <= congestedTargetSpeedThreshold ||
                            option.TargetLaneTailClearance <= lowTargetClearanceMeters)
                        {
                            isUrgent = false;
                            return PickIfRegistered(brainIds, leastCongestedBrainId, followRouteBrainId);
                        }

                        break;
                    }
                }
            }

            isUrgent = false;
            return PickIfRegistered(brainIds, followRouteBrainId, leastCongestedBrainId);
        }
    }
}
