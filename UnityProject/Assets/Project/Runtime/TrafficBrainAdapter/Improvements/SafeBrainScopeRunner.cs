using System;
using System.Diagnostics;
using BrainFrameWork;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Enriched execution outcome for a single BrainScope step with exception isolation,
    /// deterministic fallback result, preserved KnowledgeVersion on selector skip, and timing.
    /// </summary>
    public sealed class SafeBrainStepOutcome<TResult>
    {
        public BrainReport<TResult> Report { get; }
        public bool Succeeded { get; }
        public bool UsedFallback { get; }
        public bool WasSkippedBySelector { get; }
        public TResult EffectiveResult { get; }
        public long? PreservedKnowledgeVersion { get; }
        public Exception Exception { get; }
        public double ElapsedMs { get; }

        public string ScopeId { get; }
        public string SnapshotId { get; }
        public string BrainId => Report != null ? Report.BrainId : null;

        public SafeBrainStepOutcome(
            string scopeId,
            string snapshotId,
            BrainReport<TResult> report,
            bool succeeded,
            bool usedFallback,
            bool wasSkippedBySelector,
            TResult effectiveResult,
            long? preservedKnowledgeVersion,
            Exception exception,
            double elapsedMs)
        {
            ScopeId = scopeId;
            SnapshotId = snapshotId;
            Report = report;
            Succeeded = succeeded;
            UsedFallback = usedFallback;
            WasSkippedBySelector = wasSkippedBySelector;
            EffectiveResult = effectiveResult;
            PreservedKnowledgeVersion = preservedKnowledgeVersion;
            Exception = exception;
            ElapsedMs = elapsedMs;
        }
    }

    /// <summary>
    /// Safe execution wrapper around BrainScope.StepSnapshot that works around two upstream
    /// BrainFramework@f90b73c issues without modifying ThirdParty/BrainFramework:
    /// 1. Preserves knowledgeVersion when a selector returns null (upstream hardcodes null in BrainReport).
    /// 2. Seals TrafficWorldSnapshot in finally so an unclosed internal BrainContext cannot read stale
    ///    world state after the step completes (upstream leaves brainContext unclosed on null/unregistered brainId).
    /// 3. Isolates selector/brain runtime exceptions and returns a deterministic fallback command.
    /// </summary>
    public static class SafeBrainScopeRunner
    {
        public static SafeBrainStepOutcome<TResult> StepSnapshotSafe<TResult>(
            BrainScope<BrainContext, TResult> scope,
            IWorldSnapshot snapshot,
            TResult fallbackResult,
            long? knowledgeVersion = null,
            Action<Exception> onError = null,
            bool sealSnapshotAfterStep = true)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            string scopeId = scope.Id;
            string snapshotId = snapshot.Id;
            var stopwatch = Stopwatch.StartNew();

            try
            {
                BrainReport<TResult> report = scope.StepSnapshot(snapshot, knowledgeVersion);
                stopwatch.Stop();

                bool skippedBySelector = report.BrainId == null && !report.HasResult;
                long? preservedVersion = report.KnowledgeVersion.HasValue
                    ? report.KnowledgeVersion
                    : knowledgeVersion;

                if (skippedBySelector || !report.HasResult)
                {
                    return new SafeBrainStepOutcome<TResult>(
                        scopeId: scopeId,
                        snapshotId: snapshotId,
                        report: report,
                        succeeded: true,
                        usedFallback: true,
                        wasSkippedBySelector: skippedBySelector,
                        effectiveResult: fallbackResult,
                        preservedKnowledgeVersion: preservedVersion,
                        exception: null,
                        elapsedMs: stopwatch.Elapsed.TotalMilliseconds);
                }

                return new SafeBrainStepOutcome<TResult>(
                    scopeId: scopeId,
                    snapshotId: snapshotId,
                    report: report,
                    succeeded: true,
                    usedFallback: false,
                    wasSkippedBySelector: false,
                    effectiveResult: report.Result,
                    preservedKnowledgeVersion: preservedVersion,
                    exception: null,
                    elapsedMs: stopwatch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();

                if (sealSnapshotAfterStep && snapshot is TrafficWorldSnapshot failedTrafficSnapshot)
                {
                    failedTrafficSnapshot.Seal();
                }

                onError?.Invoke(ex);

                return new SafeBrainStepOutcome<TResult>(
                    scopeId: scopeId,
                    snapshotId: snapshotId,
                    report: null,
                    succeeded: false,
                    usedFallback: true,
                    wasSkippedBySelector: false,
                    effectiveResult: fallbackResult,
                    preservedKnowledgeVersion: knowledgeVersion,
                    exception: ex,
                    elapsedMs: stopwatch.Elapsed.TotalMilliseconds);
            }
            finally
            {
                if (sealSnapshotAfterStep && snapshot is TrafficWorldSnapshot trafficSnapshot)
                {
                    trafficSnapshot.Seal();
                }
            }
        }
    }
}
