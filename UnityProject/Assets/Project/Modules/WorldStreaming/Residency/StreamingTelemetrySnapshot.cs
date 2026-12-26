namespace Project.WorldStreaming.Residency
{
    /// <summary>
    /// Lightweight read-only telemetry snapshot exposed to HUD panels and diagnostics.
    /// </summary>
    public readonly struct StreamingTelemetrySnapshot
    {
        public readonly int ResidentLod0Count;
        public readonly int ResidentLod1Count;
        public readonly int InFlightWorkerCount;
        public readonly int PendingUploadCount;
        public readonly long EstimatedResidentBytes;
        public readonly float LastFrameUploadMs;
        public readonly int TotalLoadsCompleted;
        public readonly int TotalEvictionsCompleted;
        public readonly int TopologyRevision;

        public int TotalResidentCount => ResidentLod0Count + ResidentLod1Count;

        public StreamingTelemetrySnapshot(
            int residentLod0Count,
            int residentLod1Count,
            int inFlightWorkerCount,
            int pendingUploadCount,
            long estimatedResidentBytes,
            float lastFrameUploadMs,
            int totalLoadsCompleted,
            int totalEvictionsCompleted,
            int topologyRevision)
        {
            ResidentLod0Count = residentLod0Count;
            ResidentLod1Count = residentLod1Count;
            InFlightWorkerCount = inFlightWorkerCount;
            PendingUploadCount = pendingUploadCount;
            EstimatedResidentBytes = estimatedResidentBytes;
            LastFrameUploadMs = lastFrameUploadMs;
            TotalLoadsCompleted = totalLoadsCompleted;
            TotalEvictionsCompleted = totalEvictionsCompleted;
            TopologyRevision = topologyRevision;
        }
    }
}
