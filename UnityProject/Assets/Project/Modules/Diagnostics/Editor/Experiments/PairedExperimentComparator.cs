using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor.Experiments
{
    internal static class PairedExperimentComparator
    {
        internal static PairedComparisonResult Compare(
            uint seed,
            ExperimentRunResult baseline,
            ExperimentRunResult treatment)
        {
            double delta = baseline.TotalDelaySec - treatment.TotalDelaySec;
            double reductionPct = baseline.TotalDelaySec > 1e-6
                ? (delta / baseline.TotalDelaySec) * 100.0
                : 0.0;
            bool totalDelayPassed = baseline.TotalDelaySec > 1e-6 && reductionPct >= 5.0;
            bool cutoffPassed = treatment.Cutoff.TotalUnfinished <= baseline.Cutoff.TotalUnfinished;
            bool hasIncomplete = baseline.IncompleteAfterDrainCount > 0 || treatment.IncompleteAfterDrainCount > 0;
            bool hasEarlyDisappear = baseline.DisappearedEarlyCount > 0 || treatment.DisappearedEarlyCount > 0;

            var baseMoves = new Dictionary<int, MovementDelayReport>();
            var treatMoves = new Dictionary<int, MovementDelayReport>();
            var moveIds = new SortedSet<int>();

            for (int i = 0; i < baseline.MovementReports.Count; i++)
            {
                var r = baseline.MovementReports[i];
                baseMoves[r.MovementId] = r;
                moveIds.Add(r.MovementId);
            }
            for (int i = 0; i < treatment.MovementReports.Count; i++)
            {
                var r = treatment.MovementReports[i];
                treatMoves[r.MovementId] = r;
                moveIds.Add(r.MovementId);
            }

            bool allP95Passed = true;
            var comparisons = new List<MovementComparisonLine>();
            foreach (int mid in moveIds)
            {
                baseMoves.TryGetValue(mid, out MovementDelayReport bm);
                treatMoves.TryGetValue(mid, out MovementDelayReport tm);
                double allowed = bm.P95DelaySec + math.max(2.0, 0.05 * bm.P95DelaySec);
                double p95Delta = tm.P95DelaySec - bm.P95DelaySec;
                bool movePassed = tm.P95DelaySec <= allowed &&
                                  bm.IncompleteCount == 0 && tm.IncompleteCount == 0 &&
                                  bm.EarlyDisappearCount == 0 && tm.EarlyDisappearCount == 0;
                if (!movePassed) allP95Passed = false;

                comparisons.Add(new MovementComparisonLine
                {
                    MovementId = mid,
                    MovementLabel = !string.IsNullOrEmpty(bm.MovementLabel) ? bm.MovementLabel : tm.MovementLabel,
                    BaselineP95Sec = bm.P95DelaySec,
                    TreatmentP95Sec = tm.P95DelaySec,
                    AllowedP95Sec = allowed,
                    DeltaP95Sec = p95Delta,
                    BaselineIncomplete = bm.IncompleteCount,
                    TreatmentIncomplete = tm.IncompleteCount,
                    BaselineEarlyDisappear = bm.EarlyDisappearCount,
                    TreatmentEarlyDisappear = tm.EarlyDisappearCount,
                    Passed = movePassed
                });
            }

            return new PairedComparisonResult
            {
                Seed = seed,
                Baseline = baseline,
                Treatment = treatment,
                TotalDelayDeltaSec = delta,
                TotalDelayReductionPercent = reductionPct,
                TotalDelayGatePassed = totalDelayPassed,
                CutoffUnfinishedGatePassed = cutoffPassed,
                AllMovementsP95Passed = allP95Passed,
                HasIncompleteTripsAfterDrain = hasIncomplete,
                AllGatesPassed = totalDelayPassed && cutoffPassed && allP95Passed && !hasIncomplete && !hasEarlyDisappear,
                MovementComparisons = comparisons
            };
        }
    }
}
