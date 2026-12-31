using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor.Experiments
{
    internal static class ExperimentDelayAccounting
    {
        internal static (double Completed, double Incomplete, List<MovementDelayReport> Movements) Summarize(
            List<TripOutcomeRecord> allOutcomes, Dictionary<int, string> movementLabels)
        {
            double completedDelay = 0.0;
            double incompleteDelay = 0.0;
            var delaysByMovement = new Dictionary<int, List<double>>();
            var completedCountByMovement = new Dictionary<int, int>();
            var earlyCountByMovement = new Dictionary<int, int>();
            var incompleteCountByMovement = new Dictionary<int, int>();

            for (int i = 0; i < allOutcomes.Count; i++)
            {
                TripOutcomeRecord rec = allOutcomes[i];
                if (rec.IsCompleted) completedDelay += rec.DelaySec;
                else incompleteDelay += rec.DelaySec;

                if (!delaysByMovement.TryGetValue(rec.MovementId, out List<double> list))
                {
                    list = new List<double>();
                    delaysByMovement[rec.MovementId] = list;
                    completedCountByMovement[rec.MovementId] = 0;
                    earlyCountByMovement[rec.MovementId] = 0;
                    incompleteCountByMovement[rec.MovementId] = 0;
                }
                list.Add(rec.DelaySec);
                if (rec.IsCompleted) completedCountByMovement[rec.MovementId]++;
                else if (rec.WasSpawned && !double.IsNaN(rec.CompletedTimeSec) && !rec.ReachedIntendedDestination) earlyCountByMovement[rec.MovementId]++;
                else incompleteCountByMovement[rec.MovementId]++;
            }

            var movementReports = new List<MovementDelayReport>();
            var sortedMoveIds = new List<int>(delaysByMovement.Keys);
            sortedMoveIds.Sort();
            for (int i = 0; i < sortedMoveIds.Count; i++)
            {
                int mid = sortedMoveIds[i];
                List<double> delays = delaysByMovement[mid];
                delays.Sort();
                double sum = 0.0;
                for (int j = 0; j < delays.Count; j++) sum += delays[j];
                movementReports.Add(new MovementDelayReport
                {
                    MovementId = mid,
                    MovementLabel = movementLabels.TryGetValue(mid, out string mLabel) ? mLabel : $"M{mid}",
                    ScheduledCount = delays.Count,
                    CompletedCount = completedCountByMovement[mid],
                    EarlyDisappearCount = earlyCountByMovement[mid],
                    IncompleteCount = incompleteCountByMovement[mid],
                    TotalDelaySec = sum,
                    MeanDelaySec = delays.Count > 0 ? sum / delays.Count : 0.0,
                    P95DelaySec = ComputePercentile(delays, 0.95)
                });
            }

            return (completedDelay, incompleteDelay, movementReports);
        }

        private static double ComputePercentile(List<double> sortedValues, double p)
        {
            if (sortedValues == null || sortedValues.Count == 0) return 0.0;
            if (sortedValues.Count == 1) return sortedValues[0];

            double clamped = math.clamp(p, 0.0, 1.0);
            double rank = clamped * (sortedValues.Count - 1);
            int lo = (int)Math.Floor(rank);
            int hi = (int)Math.Ceiling(rank);
            if (lo == hi) return sortedValues[lo];
            double frac = rank - lo;
            return sortedValues[lo] + (sortedValues[hi] - sortedValues[lo]) * frac;
        }
    }
}
