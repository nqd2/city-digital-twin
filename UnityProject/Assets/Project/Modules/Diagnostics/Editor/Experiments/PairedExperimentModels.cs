using System.Collections.Generic;
using System.Text;
using Project.Traffic;
using Project.Traffic.Meso;

namespace Project.Diagnostics.Editor.Experiments
{
    /// <summary>
    /// Deterministic scheduled trip shared identically between Baseline and Treatment runs.
    /// </summary>
    public sealed class ScheduledTripSpec
    {
        public int ScheduleIndex;
        public double ScheduledTimeSec;
        public int OriginLaneIndex;
        public int DestinationLaneIndex;
        public int MovementId;
        public string MovementLabel;
        public VehicleType VehicleType;
        public byte SubLaneIndex;
        public float SpeedPreference;
        public float CooperationWillingness;
        public byte RecklessFlag;
        public int[] ExplicitRoute;

        public ScheduledTripSpec Clone()
        {
            return new ScheduledTripSpec
            {
                ScheduleIndex = ScheduleIndex,
                ScheduledTimeSec = ScheduledTimeSec,
                OriginLaneIndex = OriginLaneIndex,
                DestinationLaneIndex = DestinationLaneIndex,
                MovementId = MovementId,
                MovementLabel = MovementLabel,
                VehicleType = VehicleType,
                SubLaneIndex = SubLaneIndex,
                SpeedPreference = SpeedPreference,
                CooperationWillingness = CooperationWillingness,
                RecklessFlag = RecklessFlag,
                ExplicitRoute = ExplicitRoute != null ? (int[])ExplicitRoute.Clone() : null
            };
        }
    }

    /// <summary>
    /// Per-trip outcome record retained even if the trip never finished before drain horizon.
    /// </summary>
    public struct TripOutcomeRecord
    {
        public int ScheduleIndex;
        public int MovementId;
        public uint AssignedTripId;
        public double ScheduledTimeSec;
        public double SpawnedTimeSec;
        public double CompletedTimeSec;
        public double FreeFlowTravelTimeSec;
        public double ActualOrCensoredTravelTimeSec;
        public double DelaySec;
        public bool WasSpawned;
        public bool IsCompleted;
        public bool ReachedIntendedDestination;
        public bool CompletedBeforeCutoff;
        public int FinalLaneIndex;
    }

    /// <summary>
    /// Snapshot captured at the exact cutoff timestamp before stopping new demand and draining.
    /// Separates vehicles queued outside the boundary from vehicles already inside the network.
    /// </summary>
    public struct CutoffSnapshot
    {
        public double CutoffSimTimeSec;
        public int DemandScheduledByCutoff;
        public int CompletedBeforeCutoff;
        public int EarlyDisappearedBeforeCutoff;
        public int QueuedOutsideBoundary;
        public int InNetworkUnfinished;
        public int TotalUnfinished => QueuedOutsideBoundary + InNetworkUnfinished;
    }

    /// <summary>
    /// Per-movement delay statistics computed across all trips in a movement.
    /// </summary>
    public struct MovementDelayReport
    {
        public int MovementId;
        public string MovementLabel;
        public int ScheduledCount;
        public int CompletedCount;
        public int EarlyDisappearCount;
        public int IncompleteCount;
        public double TotalDelaySec;
        public double MeanDelaySec;
        public double P95DelaySec;
    }

    /// <summary>
    /// Full outcome report for a single experiment arm (Baseline or Treatment).
    /// </summary>
    public sealed class ExperimentRunResult
    {
        public string Label;
        public uint Seed;
        public bool MesoEnabled;
        public double CutoffSimTimeSec;
        public double EndSimTimeSec;
        public int TotalScheduledTrips;
        public int CompletedTrips;
        public int DisappearedEarlyCount;
        public int IncompleteAfterDrainCount;
        public int IncompleteOutsideBoundaryCount;
        public int IncompleteInNetworkCount;
        public double CompletedOnlyDelaySec;
        public double IncompleteAccruedDelaySec;
        public double TotalDelaySec;
        public double MeanDelaySec;
        public CutoffSnapshot Cutoff;
        public MesoTelemetrySnapshot MesoTelemetry;
        public List<MovementDelayReport> MovementReports = new List<MovementDelayReport>();
        public List<TripOutcomeRecord> TripOutcomes = new List<TripOutcomeRecord>();
    }

    /// <summary>
    /// Paired A/B comparison output evaluating the exact agreed acceptance criteria:
    ///   1. Total delay reduced by >= 5% (including slow-moving delay vs free-flow).
    ///   2. Per-movement P95 delay increase <= max(2s, 5% baseline P95).
    ///   3. Cutoff unfinished vehicle count does not increase.
    ///   4. No censored/incomplete trips remain after drain horizon before declaring pass.
    /// </summary>
    public sealed class PairedComparisonResult
    {
        public uint Seed;
        public ExperimentRunResult Baseline;
        public ExperimentRunResult Treatment;
        public double TotalDelayDeltaSec;
        public double TotalDelayReductionPercent;
        public bool TotalDelayGatePassed;
        public bool CutoffUnfinishedGatePassed;
        public bool AllMovementsP95Passed;
        public bool HasIncompleteTripsAfterDrain;
        public bool AllGatesPassed;
        public List<MovementComparisonLine> MovementComparisons = new List<MovementComparisonLine>();

        public string FormatReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Paired A/B Seed={Seed} | AllGatesPassed={AllGatesPassed}");
            sb.AppendLine($"  TotalDelay: Base={Baseline.TotalDelaySec:F2}s, Treat={Treatment.TotalDelaySec:F2}s, " +
                          $"Reduction={TotalDelayReductionPercent:F2}% (need >=5.00%) [{(TotalDelayGatePassed ? "PASS" : "FAIL")}]");
            sb.AppendLine($"  Cutoff@{Baseline.Cutoff.CutoffSimTimeSec:F1}s Unfinished: " +
                          $"Base={Baseline.Cutoff.TotalUnfinished} (out={Baseline.Cutoff.QueuedOutsideBoundary}, in={Baseline.Cutoff.InNetworkUnfinished}), " +
                          $"Treat={Treatment.Cutoff.TotalUnfinished} (out={Treatment.Cutoff.QueuedOutsideBoundary}, in={Treatment.Cutoff.InNetworkUnfinished}) " +
                          $"[{(CutoffUnfinishedGatePassed ? "PASS" : "FAIL")}]");
            sb.AppendLine($"  IncompleteAfterDrain@{Baseline.EndSimTimeSec:F1}s/{Treatment.EndSimTimeSec:F1}s: " +
                          $"Base={Baseline.IncompleteAfterDrainCount} (out={Baseline.IncompleteOutsideBoundaryCount}, in={Baseline.IncompleteInNetworkCount}), " +
                          $"Treat={Treatment.IncompleteAfterDrainCount} (out={Treatment.IncompleteOutsideBoundaryCount}, in={Treatment.IncompleteInNetworkCount}) | " +
                          $"EarlyDisappear(B/T)={Baseline.DisappearedEarlyCount}/{Treatment.DisappearedEarlyCount}");
            for (int i = 0; i < MovementComparisons.Count; i++)
            {
                MovementComparisonLine m = MovementComparisons[i];
                sb.AppendLine($"  Move[{m.MovementLabel}]: BaseP95={m.BaselineP95Sec:F2}s, TreatP95={m.TreatmentP95Sec:F2}s, " +
                              $"Allowed={m.AllowedP95Sec:F2}s, Delta={m.DeltaP95Sec:+0.00;-0.00;0.00}s, " +
                              $"Incomp(B/T)={m.BaselineIncomplete}/{m.TreatmentIncomplete}" +
                              $"{(m.BaselineEarlyDisappear > 0 || m.TreatmentEarlyDisappear > 0 ? $", Early(B/T)={m.BaselineEarlyDisappear}/{m.TreatmentEarlyDisappear}" : string.Empty)} " +
                              $"[{(m.Passed ? "PASS" : "FAIL")}]");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Per-movement paired P95 comparison entry.
    /// </summary>
    public struct MovementComparisonLine
    {
        public int MovementId;
        public string MovementLabel;
        public double BaselineP95Sec;
        public double TreatmentP95Sec;
        public double AllowedP95Sec;
        public double DeltaP95Sec;
        public int BaselineIncomplete;
        public int TreatmentIncomplete;
        public int BaselineEarlyDisappear;
        public int TreatmentEarlyDisappear;
        public bool Passed;
    }

    /// <summary>
    /// Deterministic configuration for a paired A/B experiment run.
    /// </summary>
    public sealed class PairedExperimentConfig
    {
        public float DeltaTimeSec = 0.05f;
        public float GlobalMaxSpeedMps = 16.0f;
        public double CutoffSimTimeSec = 120.0;
        public double MaxDrainHorizonSec = 180.0;
        public int VehicleCapacity = 512;
        public float MinimumEntryClearanceMarginMeters = 2.0f;
        public bool ForceFixedTimeSignals = true;
    }
}
