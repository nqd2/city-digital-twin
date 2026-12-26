using System;
using System.Collections.Generic;
using Project.Traffic;
using Project.Traffic.Meso;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Diagnostics.Editor.Experiments
{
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

            var (completedDelay, incompleteDelay, movementReports) = ExperimentDelayAccounting.Summarize(allOutcomes, movementLabels);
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
            return PairedExperimentComparator.Compare(seed, baseline, treatment);
        }

        public static double ComputeFreeFlowTravelTimeSec(
            TrafficGraphData graph,
            ScheduledTripSpec trip,
            TrafficProfile profile,
            float globalMaxSpeedMps)
        {
            return FreeFlowTravelTimeCalculator.ComputeFreeFlowTravelTimeSec(graph, trip, profile, globalMaxSpeedMps);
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
    }
}
