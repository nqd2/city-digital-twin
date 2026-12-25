using System;
using System.Collections.Generic;
using System.Text;
using Project.Traffic;
using Project.Traffic.Meso;
using Unity.Collections;
using Unity.Mathematics;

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

    /// <summary>
    /// Runs deterministic paired A/B traffic experiments with an external boundary queue,
    /// cutoff snapshot, demand stop, drain tail, and uncensored delay/P95 reporting.
    /// Never shrinks TargetVehicleCount or drops waiting trips.
    /// </summary>
    public static class PairedExperimentRunner
    {
        private sealed class ActiveTripTracker
        {
            public ScheduledTripSpec Spec;
            public int Slot;
            public uint TripId;
            public double SpawnedTimeSec;
            public double FreeFlowTravelTimeSec;
            public int LastLaneIndex;
            public int LastTransitionIndex;
            public float LastDistanceAlongLane;
        }

        public static PairedComparisonResult RunPaired(
            TrafficMapDescriptor mapDescriptor,
            TrafficConfig baseConfig,
            IReadOnlyList<ScheduledTripSpec> schedule,
            PairedExperimentConfig expConfig,
            Func<TrafficSimulationEngine, IMesoCoordinator> treatmentCoordinatorFactory,
            Func<IMesoCoordinator, MesoTelemetrySnapshot> telemetryReader = null)
        {
            if (mapDescriptor == null) throw new ArgumentNullException(nameof(mapDescriptor));
            if (schedule == null) throw new ArgumentNullException(nameof(schedule));
            if (expConfig == null) throw new ArgumentNullException(nameof(expConfig));
            if (treatmentCoordinatorFactory == null) throw new ArgumentNullException(nameof(treatmentCoordinatorFactory));

            TrafficConfig runConfig = baseConfig;
            if (expConfig.ForceFixedTimeSignals)
            {
                runConfig.EnableAdaptiveSignals = false;
            }

            ExperimentRunResult baseline = RunSingle(
                "Baseline",
                mapDescriptor,
                runConfig,
                schedule,
                expConfig,
                coordinatorFactory: null,
                telemetryReader: null);

            ExperimentRunResult treatment = RunSingle(
                "Treatment",
                mapDescriptor,
                runConfig,
                schedule,
                expConfig,
                treatmentCoordinatorFactory,
                telemetryReader);

            return Compare(runConfig.RandomSeed, baseline, treatment);
        }

        public static ExperimentRunResult RunSingle(
            string label,
            TrafficMapDescriptor mapDescriptor,
            TrafficConfig config,
            IReadOnlyList<ScheduledTripSpec> schedule,
            PairedExperimentConfig expConfig,
            Func<TrafficSimulationEngine, IMesoCoordinator> coordinatorFactory,
            Func<IMesoCoordinator, MesoTelemetrySnapshot> telemetryReader = null)
        {
            if (mapDescriptor == null) throw new ArgumentNullException(nameof(mapDescriptor));
            if (schedule == null) throw new ArgumentNullException(nameof(schedule));
            if (expConfig == null) throw new ArgumentNullException(nameof(expConfig));

            var sortedSchedule = new List<ScheduledTripSpec>(schedule.Count);
            for (int i = 0; i < schedule.Count; i++)
            {
                sortedSchedule.Add(schedule[i].Clone());
            }
            sortedSchedule.Sort((a, b) =>
            {
                int cmp = a.ScheduledTimeSec.CompareTo(b.ScheduledTimeSec);
                return cmp != 0 ? cmp : a.ScheduleIndex.CompareTo(b.ScheduleIndex);
            });

            int maxCap = math.max(expConfig.VehicleCapacity, sortedSchedule.Count + 64);
            using var engine = new TrafficSimulationEngine(
                mapDescriptor,
                targetVehicleCount: 0,
                globalMaxSpeedMps: expConfig.GlobalMaxSpeedMps,
                config: config,
                initialCapacity: maxCap,
                spawnInitialFleet: false);

            engine.AutoManageDemand = false;
            engine.TargetVehicleCount = 0;

            IMesoCoordinator coordinator = coordinatorFactory?.Invoke(engine);
            if (coordinator != null)
            {
                engine.SetMesoCoordinator(coordinator);
            }

            var movementLabels = new Dictionary<int, string>();
            var freeFlowBySchedule = new Dictionary<int, double>(sortedSchedule.Count);
            float dt = math.clamp(expConfig.DeltaTimeSec, 0.005f, 0.1f);
            double cutoffTime = math.max(0.0, expConfig.CutoffSimTimeSec);
            double maxEndTime = cutoffTime + math.max(0.0, expConfig.MaxDrainHorizonSec);

            for (int i = 0; i < sortedSchedule.Count; i++)
            {
                ScheduledTripSpec spec = sortedSchedule[i];
                if (spec.OriginLaneIndex < 0 || spec.OriginLaneIndex >= engine.Graph.Lanes.Length)
                    throw new ArgumentOutOfRangeException(nameof(schedule), $"Trip {spec.ScheduleIndex} has invalid OriginLaneIndex={spec.OriginLaneIndex}.");
                if (spec.DestinationLaneIndex < 0 || spec.DestinationLaneIndex >= engine.Graph.Lanes.Length)
                    throw new ArgumentOutOfRangeException(nameof(schedule), $"Trip {spec.ScheduleIndex} has invalid DestinationLaneIndex={spec.DestinationLaneIndex}.");
                if (double.IsNaN(spec.ScheduledTimeSec) || double.IsInfinity(spec.ScheduledTimeSec) || spec.ScheduledTimeSec < 0.0)
                    throw new ArgumentException($"Trip {spec.ScheduleIndex} has invalid ScheduledTimeSec={spec.ScheduledTimeSec}.", nameof(schedule));
                if (spec.ScheduledTimeSec > cutoffTime + 1e-6)
                    throw new ArgumentException($"Trip {spec.ScheduleIndex} is scheduled at {spec.ScheduledTimeSec:F3}s past CutoffSimTimeSec={cutoffTime:F3}s (no silent post-cutoff drops).", nameof(schedule));
                if (!movementLabels.ContainsKey(spec.MovementId))
                {
                    movementLabels[spec.MovementId] = string.IsNullOrEmpty(spec.MovementLabel)
                        ? $"M{spec.MovementId}"
                        : spec.MovementLabel;
                }
                freeFlowBySchedule[spec.ScheduleIndex] = ComputeFreeFlowTravelTimeSec(
                    engine.Graph,
                    spec,
                    config.Profile,
                    expConfig.GlobalMaxSpeedMps);
            }

            var externalQueues = new Dictionary<int, Queue<ScheduledTripSpec>>();
            var activeBySlot = new Dictionary<int, ActiveTripTracker>();
            var completedRecords = new List<TripOutcomeRecord>(sortedSchedule.Count);
            var completedBySchedule = new HashSet<int>();
            var finishedSlots = new List<int>(16);
            int completedReachedDestCount = 0;
            int disappearedEarlyCount = 0;

            int nextDemandIdx = 0;
            bool cutoffCaptured = false;
            CutoffSnapshot cutoff = default;

            while (true)
            {
                double now = engine.SimulationTimeSec;

                // Stop accepting new demand at cutoff; only queue trips scheduled strictly <= cutoffTime
                while (nextDemandIdx < sortedSchedule.Count &&
                       sortedSchedule[nextDemandIdx].ScheduledTimeSec <= cutoffTime &&
                       sortedSchedule[nextDemandIdx].ScheduledTimeSec <= now + 1e-6)
                {
                    ScheduledTripSpec spec = sortedSchedule[nextDemandIdx++];
                    if (!externalQueues.TryGetValue(spec.OriginLaneIndex, out Queue<ScheduledTripSpec> q))
                    {
                        q = new Queue<ScheduledTripSpec>();
                        externalQueues[spec.OriginLaneIndex] = q;
                    }
                    q.Enqueue(spec);
                }

                // Admit queued trips into entry lanes when physical clearance exists (never drop waiting trips)
                AdmitQueuedTrips(engine, externalQueues, activeBySlot, freeFlowBySchedule, expConfig, now);

                // Capture cutoff snapshot once we reach cutoffTime
                if (!cutoffCaptured && now >= cutoffTime - 1e-6)
                {
                    cutoffCaptured = true;
                    cutoff = new CutoffSnapshot
                    {
                        CutoffSimTimeSec = now,
                        DemandScheduledByCutoff = nextDemandIdx,
                        CompletedBeforeCutoff = completedReachedDestCount,
                        EarlyDisappearedBeforeCutoff = disappearedEarlyCount,
                        QueuedOutsideBoundary = CountQueued(externalQueues),
                        InNetworkUnfinished = activeBySlot.Count
                    };
                }

                // Snapshot last known kinematics for all active tracked trips BEFORE stepping
                foreach (var kv in activeBySlot)
                {
                    int slot = kv.Key;
                    ActiveTripTracker tracker = kv.Value;
                    if (engine.State.Active[slot] != 0 && engine.State.Behavior[slot].TripId == tracker.TripId)
                    {
                        VehicleKinematics kin = engine.State.Kinematics[slot];
                        tracker.LastLaneIndex = kin.LaneIndex;
                        tracker.LastTransitionIndex = kin.TransitionIndex;
                        tracker.LastDistanceAlongLane = kin.DistanceAlongLane;
                    }
                }

                // Advance one step
                engine.Step(dt);

                // Detect completed or early-retired trips (slot became inactive or TripId changed)
                double postTime = engine.SimulationTimeSec;
                if (activeBySlot.Count > 0)
                {
                    finishedSlots.Clear();
                    foreach (var kv in activeBySlot)
                    {
                        int slot = kv.Key;
                        ActiveTripTracker tracker = kv.Value;
                        bool stillSameTrip = engine.State.Active[slot] != 0 &&
                                             engine.State.Behavior[slot].TripId == tracker.TripId;
                        if (!stillSameTrip)
                        {
                            finishedSlots.Add(slot);
                            int destLane = tracker.Spec.DestinationLaneIndex;
                            int finalLane = tracker.LastLaneIndex;
                            int finalTr = tracker.LastTransitionIndex;

                            // Prefer post-step final kinematics when the slot still holds the retired trip's metadata
                            if (engine.State.Behavior[slot].TripId == tracker.TripId)
                            {
                                VehicleKinematics postKin = engine.State.Kinematics[slot];
                                finalLane = postKin.LaneIndex;
                                finalTr = postKin.TransitionIndex;
                            }

                            bool reachedDest = finalLane == destLane && finalTr < 0;
                            if (!reachedDest && finalTr >= 0 && finalTr < engine.Graph.Transitions.Length)
                            {
                                reachedDest = engine.Graph.Transitions[finalTr].ToLaneIndex == destLane;
                            }
                            if (reachedDest) completedReachedDestCount++;
                            else disappearedEarlyCount++;

                            double actual = math.max(0.0, postTime - tracker.Spec.ScheduledTimeSec);
                            double delay = math.max(0.0, actual - tracker.FreeFlowTravelTimeSec);
                            completedRecords.Add(new TripOutcomeRecord
                            {
                                ScheduleIndex = tracker.Spec.ScheduleIndex,
                                MovementId = tracker.Spec.MovementId,
                                AssignedTripId = tracker.TripId,
                                ScheduledTimeSec = tracker.Spec.ScheduledTimeSec,
                                SpawnedTimeSec = tracker.SpawnedTimeSec,
                                CompletedTimeSec = postTime,
                                FreeFlowTravelTimeSec = tracker.FreeFlowTravelTimeSec,
                                ActualOrCensoredTravelTimeSec = actual,
                                DelaySec = delay,
                                WasSpawned = true,
                                IsCompleted = reachedDest,
                                ReachedIntendedDestination = reachedDest,
                                CompletedBeforeCutoff = !cutoffCaptured && reachedDest,
                                FinalLaneIndex = finalLane
                            });
                            completedBySchedule.Add(tracker.Spec.ScheduleIndex);
                        }
                    }
                    for (int i = 0; i < finishedSlots.Count; i++)
                    {
                        activeBySlot.Remove(finishedSlots[i]);
                    }
                }

                bool allDemandEnqueued = nextDemandIdx >= sortedSchedule.Count ||
                                         sortedSchedule[nextDemandIdx].ScheduledTimeSec > cutoffTime;
                bool allFinished = allDemandEnqueued && CountQueued(externalQueues) == 0 && activeBySlot.Count == 0;
                if (cutoffCaptured && (allFinished || postTime >= maxEndTime - 1e-6))
                {
                    break;
                }
            }

            double endTime = engine.SimulationTimeSec;
            if (!cutoffCaptured)
            {
                cutoff = new CutoffSnapshot
                {
                    CutoffSimTimeSec = endTime,
                    DemandScheduledByCutoff = nextDemandIdx,
                    CompletedBeforeCutoff = completedReachedDestCount,
                    EarlyDisappearedBeforeCutoff = disappearedEarlyCount,
                    QueuedOutsideBoundary = CountQueued(externalQueues),
                    InNetworkUnfinished = activeBySlot.Count
                };
            }

            // Record any incomplete (censored) trips honestly so they are never hidden from results
            var allOutcomes = new List<TripOutcomeRecord>(completedRecords);
            int incompleteInNetwork = 0;
            foreach (var kv in activeBySlot)
            {
                incompleteInNetwork++;
                ActiveTripTracker tr = kv.Value;
                double elapsed = math.max(0.0, endTime - tr.Spec.ScheduledTimeSec);
                double accruedDelay = math.max(0.0, elapsed - tr.FreeFlowTravelTimeSec);
                allOutcomes.Add(new TripOutcomeRecord
                {
                    ScheduleIndex = tr.Spec.ScheduleIndex,
                    MovementId = tr.Spec.MovementId,
                    AssignedTripId = tr.TripId,
                    ScheduledTimeSec = tr.Spec.ScheduledTimeSec,
                    SpawnedTimeSec = tr.SpawnedTimeSec,
                    CompletedTimeSec = double.NaN,
                    FreeFlowTravelTimeSec = tr.FreeFlowTravelTimeSec,
                    ActualOrCensoredTravelTimeSec = elapsed,
                    DelaySec = accruedDelay,
                    WasSpawned = true,
                    IsCompleted = false,
                    ReachedIntendedDestination = false,
                    CompletedBeforeCutoff = false,
                    FinalLaneIndex = tr.LastLaneIndex
                });
            }

            int incompleteOutside = 0;
            foreach (var kv in externalQueues)
            {
                foreach (ScheduledTripSpec spec in kv.Value)
                {
                    incompleteOutside++;
                    double ff = freeFlowBySchedule[spec.ScheduleIndex];
                    double elapsed = math.max(0.0, endTime - spec.ScheduledTimeSec);
                    double accruedDelay = math.max(0.0, elapsed - ff);
                    allOutcomes.Add(new TripOutcomeRecord
                    {
                        ScheduleIndex = spec.ScheduleIndex,
                        MovementId = spec.MovementId,
                        AssignedTripId = 0u,
                        ScheduledTimeSec = spec.ScheduledTimeSec,
                        SpawnedTimeSec = double.NaN,
                        CompletedTimeSec = double.NaN,
                        FreeFlowTravelTimeSec = ff,
                        ActualOrCensoredTravelTimeSec = elapsed,
                        DelaySec = accruedDelay,
                        WasSpawned = false,
                        IsCompleted = false,
                        ReachedIntendedDestination = false,
                        CompletedBeforeCutoff = false,
                        FinalLaneIndex = -1
                    });
                }
            }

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

            double totalDelay = completedDelay + incompleteDelay;
            MesoTelemetrySnapshot telemetry = default;
            if (coordinator != null && telemetryReader != null)
            {
                telemetry = telemetryReader(coordinator);
            }

            return new ExperimentRunResult
            {
                Label = label,
                Seed = config.RandomSeed,
                MesoEnabled = coordinator != null,
                CutoffSimTimeSec = cutoff.CutoffSimTimeSec,
                EndSimTimeSec = endTime,
                TotalScheduledTrips = nextDemandIdx,
                CompletedTrips = completedReachedDestCount,
                DisappearedEarlyCount = disappearedEarlyCount,
                IncompleteAfterDrainCount = incompleteInNetwork + incompleteOutside,
                IncompleteOutsideBoundaryCount = incompleteOutside,
                IncompleteInNetworkCount = incompleteInNetwork,
                CompletedOnlyDelaySec = completedDelay,
                IncompleteAccruedDelaySec = incompleteDelay,
                TotalDelaySec = totalDelay,
                MeanDelaySec = allOutcomes.Count > 0 ? totalDelay / allOutcomes.Count : 0.0,
                Cutoff = cutoff,
                MesoTelemetry = telemetry,
                MovementReports = movementReports,
                TripOutcomes = allOutcomes
            };
        }

        public static PairedComparisonResult Compare(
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

        public static double ComputeFreeFlowTravelTimeSec(
            TrafficGraphData graph,
            ScheduledTripSpec trip,
            TrafficProfile profile,
            float globalMaxSpeedMps)
        {
            if (graph == null || !graph.IsCreated || trip == null)
                return 0.0;

            int[] route = trip.ExplicitRoute;
            if (route == null || route.Length == 0)
            {
                route = FindFastestFreeFlowRoute(graph, trip.OriginLaneIndex, trip.DestinationLaneIndex, profile, trip.VehicleType, globalMaxSpeedMps, trip.SpeedPreference, trip.RecklessFlag);
            }
            if (route == null || route.Length == 0)
                return 0.0;

            VehicleSpec vSpec = VehicleSpec.Get(trip.VehicleType, profile);
            double totalTime = 0.0;

            for (int i = 0; i < route.Length; i++)
            {
                int laneIdx = route[i];
                if (laneIdx < 0 || laneIdx >= graph.Lanes.Length) continue;
                LaneData lane = graph.Lanes[laneIdx];

                float speedCap = math.min(lane.SpeedLimitMps, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                float cruise = math.max(2.0f, speedCap * vSpec.SpeedLimitFactor * math.clamp(trip.SpeedPreference, 0.5f, 1.5f));
                if (trip.RecklessFlag != 0) cruise *= 1.18f;

                float effectiveLen = i == 0
                    ? math.max(0.1f, lane.Length - math.min(2.0f, lane.Length * 0.1f))
                    : math.max(0.1f, lane.Length);
                totalTime += effectiveLen / cruise;

                if (i + 1 < route.Length)
                {
                    int nextLaneIdx = route[i + 1];
                    int trIdx = TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneIdx, nextLaneIdx);
                    if (trIdx >= 0)
                    {
                        LaneTransition tr = graph.Transitions[trIdx];
                        LaneData nextLane = graph.Lanes[nextLaneIdx];
                        float turnCap = tr.TurnType == (byte)TurnKind.Straight
                            ? nextLane.SpeedLimitMps
                            : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                        float turnSpeedCap = math.min(turnCap, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                        float turnSpeed = math.max(2.5f, turnSpeedCap * vSpec.SpeedLimitFactor * math.clamp(trip.SpeedPreference, 0.5f, 1.5f));
                        totalTime += math.max(0.1f, tr.CurveLength) / turnSpeed;
                    }
                }
            }

            return totalTime;
        }

        private static void AdmitQueuedTrips(
            TrafficSimulationEngine engine,
            Dictionary<int, Queue<ScheduledTripSpec>> externalQueues,
            Dictionary<int, ActiveTripTracker> activeBySlot,
            Dictionary<int, double> freeFlowBySchedule,
            PairedExperimentConfig expConfig,
            double now)
        {
            foreach (var kv in externalQueues)
            {
                int laneIdx = kv.Key;
                Queue<ScheduledTripSpec> q = kv.Value;
                if (q.Count == 0) continue;
                if (laneIdx < 0 || laneIdx >= engine.Graph.Lanes.Length) continue;

                ScheduledTripSpec head = q.Peek();
                LaneData lane = engine.Graph.Lanes[laneIdx];
                VehicleSpec vSpec = VehicleSpec.Get(head.VehicleType, engine.Config.Profile);
                float spawnDist = math.min(2.0f, math.max(0.1f, lane.Length * 0.1f));
                float neededFront = spawnDist + vSpec.Length * 0.5f + expConfig.MinimumEntryClearanceMarginMeters;

                if (!HasEntryClearance(engine, laneIdx, head.VehicleType, head.SubLaneIndex, neededFront))
                    continue;

                float initSpeed = math.min(lane.SpeedLimitMps * 0.6f, vSpec.MaxSpeedMps * 0.6f);
                int slot = engine.SpawnVehicleExact(
                    head.VehicleType,
                    laneIdx,
                    spawnDist,
                    initSpeed,
                    head.SubLaneIndex,
                    head.DestinationLaneIndex,
                    head.SpeedPreference,
                    head.CooperationWillingness,
                    head.RecklessFlag,
                    head.ExplicitRoute,
                    computeAStarRoute: true);

                if (slot < 0) continue;

                q.Dequeue();
                activeBySlot[slot] = new ActiveTripTracker
                {
                    Spec = head,
                    Slot = slot,
                    TripId = engine.State.Behavior[slot].TripId,
                    SpawnedTimeSec = now,
                    FreeFlowTravelTimeSec = freeFlowBySchedule[head.ScheduleIndex],
                    LastLaneIndex = laneIdx,
                    LastTransitionIndex = -1,
                    LastDistanceAlongLane = spawnDist
                };
            }
        }

        private static bool HasEntryClearance(
            TrafficSimulationEngine engine,
            int laneIdx,
            VehicleType type,
            byte subLane,
            float neededFront)
        {
            LaneData lane = engine.Graph.Lanes[laneIdx];
            VehicleSpec spec = VehicleSpec.Get(type, engine.Config.Profile);
            byte mySubMask = TrafficGraphQueries.ComputeSubLaneMask(lane, type, spec, subLane, engine.Config.Profile);

            // Check live vehicle slots on this lane directly so admission is accurate even before the first step
            int cap = engine.State.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (engine.State.Active[v] == 0) continue;
                VehicleKinematics kin = engine.State.Kinematics[v];
                if (kin.TransitionIndex >= 0 || kin.LaneIndex != laneIdx) continue;

                VehicleType otherType = engine.State.Types[v];
                VehicleSpec otherSpec = VehicleSpec.Get(otherType, engine.Config.Profile);
                byte otherMask = TrafficGraphQueries.ComputeSubLaneMask(lane, otherType, otherSpec, kin.SubLaneIndex, engine.Config.Profile);
                if ((otherMask & mySubMask) == 0) continue;

                float otherBack = kin.DistanceAlongLane - otherSpec.Length * 0.5f;
                if (otherBack < neededFront)
                {
                    return false;
                }
            }
            return true;
        }

        private static int CountQueued(Dictionary<int, Queue<ScheduledTripSpec>> queues)
        {
            int count = 0;
            foreach (var kv in queues) count += kv.Value.Count;
            return count;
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

        private static int[] FindFastestFreeFlowRoute(
            TrafficGraphData graph,
            int startLane,
            int goalLane,
            TrafficProfile profile,
            VehicleType vehicleType,
            float globalMaxSpeedMps,
            float speedPreference,
            byte recklessFlag)
        {
            if (startLane < 0 || startLane >= graph.Lanes.Length) return Array.Empty<int>();
            if (startLane == goalLane || goalLane < 0 || goalLane >= graph.Lanes.Length)
                return new[] { startLane };

            VehicleSpec vSpec = VehicleSpec.Get(vehicleType, profile);
            byte typeMask = (byte)VehicleSpec.ToMask(vehicleType);
            float pref = math.clamp(speedPreference, 0.5f, 1.5f);

            int laneCount = graph.Lanes.Length;
            var dist = new double[laneCount];
            var prev = new int[laneCount];
            var visited = new bool[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                dist[i] = double.PositiveInfinity;
                prev[i] = -1;
            }

            dist[startLane] = 0.0;
            for (int iter = 0; iter < laneCount; iter++)
            {
                int cur = -1;
                double best = double.PositiveInfinity;
                for (int i = 0; i < laneCount; i++)
                {
                    if (!visited[i] && dist[i] < best)
                    {
                        best = dist[i];
                        cur = i;
                    }
                }
                if (cur < 0 || cur == goalLane) break;
                visited[cur] = true;

                LaneData lane = graph.Lanes[cur];
                float speedCap = math.min(lane.SpeedLimitMps, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps));
                float cruise = math.max(2.0f, speedCap * vSpec.SpeedLimitFactor * pref * (recklessFlag != 0 ? 1.18f : 1.0f));
                double laneCost = math.max(0.1f, lane.Length) / cruise;

                int end = lane.TransitionStart + lane.TransitionCount;
                for (int t = lane.TransitionStart; t < end; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    int next = tr.ToLaneIndex;
                    if (next < 0 || next >= laneCount || visited[next]) continue;
                    LaneData nextLane = graph.Lanes[next];
                    if ((nextLane.AllowedVehicleMask & typeMask) == 0) continue;

                    float turnCap = tr.TurnType == (byte)TurnKind.Straight
                        ? nextLane.SpeedLimitMps
                        : (tr.TurnType == (byte)TurnKind.UTurn ? 5.2f : 8.0f);
                    float turnSpeed = math.max(2.5f, math.min(turnCap, math.min(vSpec.MaxSpeedMps, globalMaxSpeedMps)) * vSpec.SpeedLimitFactor * pref);
                    double edgeCost = laneCost + math.max(0.1f, tr.CurveLength) / turnSpeed;
                    double cand = best + edgeCost;
                    if (cand < dist[next])
                    {
                        dist[next] = cand;
                        prev[next] = cur;
                    }
                }
            }

            if (double.IsInfinity(dist[goalLane]))
                return new[] { startLane };

            var path = new List<int>();
            for (int step = goalLane; step >= 0; step = prev[step])
            {
                path.Add(step);
                if (step == startLane) break;
            }
            path.Reverse();
            return path.ToArray();
        }
    }
}
