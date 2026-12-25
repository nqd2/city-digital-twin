using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Lateral brain that holds the vehicle's current lane (or delegates to Burst DLS when
    /// useDefaultFallback is true).
    /// </summary>
    [Serializable]
    public sealed class KeepLaneBrain : Brain<BrainContext, LateralCommand>
    {
        public const string DefaultBrainId = "keep-lane";

        [SerializeField] private bool useDefaultFallback = false;

        public KeepLaneBrain()
        {
        }

        public override LateralCommand Evaluate(BrainContext observation)
        {
            observation.Read(TrafficQueries.Lane);
            return useDefaultFallback ? LateralCommand.Default : LateralCommand.KeepLane();
        }
    }

    /// <summary>
    /// Lateral brain that switches to an adjacent same-direction lane when that lane offers
    /// a meaningfully higher RelativeMeanSpeed and sufficient TailClearance.
    /// </summary>
    [Serializable]
    public sealed class CongestionOvertakeBrain : Brain<BrainContext, LateralCommand>
    {
        public const string DefaultBrainId = "overtake";

        [SerializeField, Range(0.05f, 0.8f)] private float minSpeedAdvantage = 0.15f;
        [SerializeField, Min(1f)] private float minTailClearanceMeters = 6.0f;
        [SerializeField, Min(1f)] private float minRemainingDistanceMeters = 18.0f;
        [SerializeField, Min(0f)] private float minSpeedForLaneChangeMps = 2.5f;
        [SerializeField] private bool respectSafetyGap = true;

        public CongestionOvertakeBrain()
        {
        }

        public override LateralCommand Evaluate(BrainContext observation)
        {
            EgoObservation ego = observation.Read(TrafficQueries.Ego);
            LaneObservation lane = observation.Read(TrafficQueries.Lane);

            if (ego.Speed < minSpeedForLaneChangeMps ||
                lane.RemainingDistance < minRemainingDistanceMeters)
            {
                return LateralCommand.KeepLane();
            }

            float leftGain = float.NegativeInfinity;
            if (lane.HasLeftLane &&
                lane.LeftLane.IsValid &&
                lane.LeftLane.TailClearance >= minTailClearanceMeters)
            {
                leftGain = lane.LeftLane.RelativeMeanSpeed - lane.RelativeMeanSpeed;
            }

            float rightGain = float.NegativeInfinity;
            if (lane.HasRightLane &&
                lane.RightLane.IsValid &&
                lane.RightLane.TailClearance >= minTailClearanceMeters)
            {
                rightGain = lane.RightLane.RelativeMeanSpeed - lane.RelativeMeanSpeed;
            }

            if (leftGain >= minSpeedAdvantage && leftGain >= rightGain)
            {
                return LateralCommand.ChangeLeft(respectSafetyGap);
            }

            if (rightGain >= minSpeedAdvantage)
            {
                return LateralCommand.ChangeRight(respectSafetyGap);
            }

            return LateralCommand.KeepLane();
        }
    }

    /// <summary>
    /// Hysteresis-stabilized lateral selector that chooses "overtake" when the current lane
    /// is congested and an adjacent lane is clearly faster with adequate clearance, otherwise "keep-lane".
    /// </summary>
    [Serializable]
    public sealed class LaneDensitySelector : HysteresisBrainSelectorBase
    {
        [SerializeField] private string keepLaneBrainId = KeepLaneBrain.DefaultBrainId;
        [SerializeField] private string overtakeBrainId = CongestionOvertakeBrain.DefaultBrainId;

        [SerializeField, Range(0f, 1f)] private float congestedRelativeSpeedThreshold = 0.60f;
        [SerializeField, Range(0.05f, 0.8f)] private float minAdjacentSpeedAdvantage = 0.15f;
        [SerializeField, Min(1f)] private float minTailClearanceMeters = 6.0f;
        [SerializeField, Min(1f)] private float minRemainingDistanceMeters = 18.0f;
        [SerializeField, Min(0f)] private float minSpeedForOvertakeMps = 2.5f;

        public LaneDensitySelector()
        {
        }

        protected override string EvaluateDesiredBrain(
            BrainContext context,
            IReadOnlyList<string> brainIds,
            string currentBrainId,
            out bool isUrgent)
        {
            EgoObservation ego = context.Read(TrafficQueries.Ego);
            LaneObservation lane = context.Read(TrafficQueries.Lane);

            if (ego.Speed < minSpeedForOvertakeMps ||
                lane.RemainingDistance < minRemainingDistanceMeters)
            {
                isUrgent = true;
                return PickIfRegistered(brainIds, keepLaneBrainId, overtakeBrainId);
            }

            isUrgent = false;

            if (lane.RelativeMeanSpeed <= congestedRelativeSpeedThreshold)
            {
                float targetSpeed = lane.RelativeMeanSpeed + minAdjacentSpeedAdvantage;

                bool leftBetter = lane.HasLeftLane &&
                    lane.LeftLane.IsValid &&
                    lane.LeftLane.TailClearance >= minTailClearanceMeters &&
                    lane.LeftLane.RelativeMeanSpeed >= targetSpeed;

                bool rightBetter = lane.HasRightLane &&
                    lane.RightLane.IsValid &&
                    lane.RightLane.TailClearance >= minTailClearanceMeters &&
                    lane.RightLane.RelativeMeanSpeed >= targetSpeed;

                if (leftBetter || rightBetter)
                {
                    return PickIfRegistered(brainIds, overtakeBrainId, keepLaneBrainId);
                }
            }

            return PickIfRegistered(brainIds, keepLaneBrainId, overtakeBrainId);
        }
    }
}
