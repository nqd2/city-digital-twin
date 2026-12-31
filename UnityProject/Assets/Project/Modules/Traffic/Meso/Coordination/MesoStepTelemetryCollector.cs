namespace Project.Traffic.Meso
{
    /// <summary>Owns cumulative event counters and the gauges refreshed at the end of each step.</summary>
    internal sealed class MesoStepTelemetryCollector
    {
        private MesoTelemetrySnapshot _snapshot;

        public MesoTelemetrySnapshot Snapshot => _snapshot;

        public void Reset(int regionCount)
        {
            _snapshot = new MesoTelemetrySnapshot { RegionCount = regionCount };
        }

        public void RefreshCounts(int regions, int goals, int commitments, int requests)
        {
            _snapshot.RegionCount = regions;
            _snapshot.ActiveGoalCount = goals;
            _snapshot.ActiveCommitmentCount = commitments;
            _snapshot.ActiveInterRegionRequestCount = requests;
        }

        public void RecordOwnershipTransfer() => _snapshot.OwnershipTransferCount++;
        public void RecordCommitmentHandoff() => _snapshot.CommitmentHandoffCount++;
        public void RecordCompletedCommitment() => _snapshot.CompletedCommitmentCount++;
        public void RecordExpiredCommitment() => _snapshot.ExpiredCommitmentCount++;
        public void RecordDeferredUnsafe() => _snapshot.DeferredUnsafeCount++;
        public void RecordRefusalSuppressed() => _snapshot.RefusalSuppressedCount++;
        public void RecordRejectedUnwilling() => _snapshot.RejectedUnwillingCount++;
        public void RecordAccepted() => _snapshot.AcceptedCount++;
        public void RecordPacingSuppressedSharedLane() => _snapshot.PacingSuppressedSharedLaneCount++;
        public void RecordPacingGoalsIssued() => _snapshot.PacingGoalsIssuedCount++;
        public void RecordPhysicalGapConfirm() => _snapshot.PhysicalGapConfirmCount++;
    }
}
