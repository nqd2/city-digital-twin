using System;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Configuration options for VoronoiMesoCoordinator.
    /// </summary>
    [Serializable]
    public struct MesoCoordinatorOptions
    {
        public bool Enabled;
        public bool EnableFlowPacing;
        public bool EnableLanePreparation;
        public bool EnableGapCooperation;
        public double GoalHorizonSec;
        public double CommitmentExpirySec;
        public double RequestExpirySec;
        public float DownstreamSaturationClearanceMeters;
        public float DownstreamSlowSpeedRatio;
        public float SustainedBlockageSec;
        public float UpstreamSpillbackClearanceMeters;
        public float GrowingQueueTriggerMeters;
        public float MinPacingSpeedFactor;
        public float MaxPacingSpeedFactor;
        public float MinPacingSpeedMps;
        public float BaseLaneChangeLookaheadMeters;
        public float MaxLaneChangeLookaheadMeters;
        public float SafeGapMarginMeters;
        public float YieldSpeedOffsetMps;
        public float BaseHelperSearchRearMeters;
        public float MaxHelperSearchRearMeters;
        public float HelperSearchFrontMeters;
        public int FeedbackHistoryCapacity;

        public static MesoCoordinatorOptions Default => new MesoCoordinatorOptions
        {
            Enabled = true,
            EnableFlowPacing = true,
            EnableLanePreparation = true,
            EnableGapCooperation = true,
            GoalHorizonSec = 0.75,
            CommitmentExpirySec = 15.0,
            RequestExpirySec = 2.0,
            DownstreamSaturationClearanceMeters = 15.0f,
            DownstreamSlowSpeedRatio = 0.45f,
            SustainedBlockageSec = 1.0f,
            UpstreamSpillbackClearanceMeters = 35.0f,
            GrowingQueueTriggerMeters = 20.0f,
            MinPacingSpeedFactor = 0.72f,
            MaxPacingSpeedFactor = 0.90f,
            MinPacingSpeedMps = 3.5f,
            BaseLaneChangeLookaheadMeters = 55.0f,
            MaxLaneChangeLookaheadMeters = 140.0f,
            SafeGapMarginMeters = 1.5f,
            YieldSpeedOffsetMps = 2.5f,
            BaseHelperSearchRearMeters = 18.0f,
            MaxHelperSearchRearMeters = 45.0f,
            HelperSearchFrontMeters = 6.0f,
            FeedbackHistoryCapacity = 256
        };
    }

    /// <summary>
    /// Internal callback interface allowing decomposed meso policies and services
    /// to emit goals and feedback without per-step delegate allocations.
    /// </summary>
    internal interface IMesoGoalDispatchSink
    {
        void AssignGoal(in MesoGoal goal);
        void ClearGoal(int vehicleIndex);
        bool HasActiveGoal(int vehicleIndex);
        void RecordFeedback(in MesoGoalFeedback feedback);
    }
}
