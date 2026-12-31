using System;
using System.Collections.Generic;
using NUnit.Framework;
using Project.Diagnostics.Editor.Experiments;
using Project.Traffic;
using Project.Traffic.Meso;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Regression tests for PairedExperimentRunner accounting:
    /// - Wrong-end retirements are never counted as completed (cutoff, movement, or aggregate).
    /// - Affected movements and aggregate gates fail closed on early loss or censoring.
    /// - Drain loop never hangs waiting for retired slots.
    /// </summary>
    [TestFixture]
    public class MesoExperimentAccountingTests
    {
        private static int FindLaneIndex(TrafficMapDescriptor map, string laneId)
        {
            for (int i = 0; i < map.Lanes.Count; i++)
            {
                if (string.Equals(map.Lanes[i].LaneId, laneId, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        [Test]
        public void WrongEndRetirement_NeverCountedAsCompleted_FailsMovementAndAggregateGate_DoesNotHang()
        {
            var builder = new TrafficMapBuilder();
            var jA = builder.AddJunction(1UL, new Vector3(40f, 0f, 0f), TrafficControlKind.None);

            // Origin feeds a 40m dead-end lane (no outgoing transitions), while a separate unreachable destination lane exists.
            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(40f, 0f, 0f), 1, 0, out var entrySeg, out _, idPrefix: "entry");
            builder.AddRoadSegment(new Vector3(40f, 0f, 0f), new Vector3(65f, 0f, 0f), 1, 0, out var deadEndSeg, out _, idPrefix: "dead");
            builder.AddRoadSegment(new Vector3(0f, 0f, 60f), new Vector3(60f, 0f, 60f), 1, 0, out var goodOrigin, out _, idPrefix: "good_o");
            builder.AddRoadSegment(new Vector3(60f, 0f, 60f), new Vector3(100f, 0f, 60f), 1, 0, out var goodDest, out _, idPrefix: "good_d");
            var jB = builder.AddJunction(2UL, new Vector3(60f, 0f, 60f), TrafficControlKind.None);

            builder.ConnectLanes(jA, entrySeg[0], deadEndSeg[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(jB, goodOrigin[0], goodDest[0], TrafficTurnDirection.Straight);

            TrafficMapDescriptor map = builder.Build();
            int deadOriginIdx = FindLaneIndex(map, entrySeg[0]);
            int deadEndIdx = FindLaneIndex(map, deadEndSeg[0]);
            int goodOriginIdx = FindLaneIndex(map, goodOrigin[0]);
            int goodDestIdx = FindLaneIndex(map, goodDest[0]);

            var schedule = new List<ScheduledTripSpec>
            {
                // Trip 0 retires at deadEndIdx instead of intended goodDestIdx (wrong-end early retirement before cutoff!)
                new ScheduledTripSpec
                {
                    ScheduleIndex = 0,
                    ScheduledTimeSec = 0.0,
                    OriginLaneIndex = deadOriginIdx,
                    DestinationLaneIndex = goodDestIdx,
                    MovementId = 0,
                    MovementLabel = "WrongEnd",
                    VehicleType = VehicleType.Car,
                    SubLaneIndex = 0,
                    SpeedPreference = 1.0f,
                    CooperationWillingness = 0.8f,
                    ExplicitRoute = new[] { deadOriginIdx, deadEndIdx }
                },
                // Trip 1 reaches goodDestIdx legitimately before cutoff
                new ScheduledTripSpec
                {
                    ScheduleIndex = 1,
                    ScheduledTimeSec = 0.0,
                    OriginLaneIndex = goodOriginIdx,
                    DestinationLaneIndex = goodDestIdx,
                    MovementId = 1,
                    MovementLabel = "CleanTrip",
                    VehicleType = VehicleType.Car,
                    SubLaneIndex = 0,
                    SpeedPreference = 1.0f,
                    CooperationWillingness = 0.8f,
                    ExplicitRoute = new[] { goodOriginIdx, goodDestIdx }
                }
            };

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;
            cfg.RandomSeed = 42u;

            var expCfg = new PairedExperimentConfig
            {
                DeltaTimeSec = 0.05f,
                GlobalMaxSpeedMps = 14f,
                CutoffSimTimeSec = 25.0,
                MaxDrainHorizonSec = 20.0,
                VehicleCapacity = 32,
                ForceFixedTimeSignals = true
            };

            PairedComparisonResult paired = PairedExperimentRunner.RunPaired(
                map,
                cfg,
                schedule,
                expCfg,
                engine => new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default),
                coord => ((VoronoiMesoCoordinator)coord).Telemetry);

            ExperimentRunResult b = paired.Baseline;
            Assert.AreEqual(2, b.TotalScheduledTrips);
            Assert.AreEqual(1, b.CompletedTrips, "Wrong-end retirement must NOT be counted as completed.");
            Assert.AreEqual(1, b.DisappearedEarlyCount, "Wrong-end retirement must be counted in DisappearedEarlyCount.");
            Assert.AreEqual(0, b.IncompleteAfterDrainCount, "Runner must retire early-lost slot cleanly and not hang.");
            Assert.Less(b.EndSimTimeSec, expCfg.CutoffSimTimeSec + 5.0, "Drain must finish promptly once slots retire.");

            // Cutoff accounting identity
            Assert.AreEqual(1, b.Cutoff.CompletedBeforeCutoff);
            Assert.AreEqual(1, b.Cutoff.EarlyDisappearedBeforeCutoff);
            Assert.AreEqual(b.Cutoff.DemandScheduledByCutoff,
                b.Cutoff.CompletedBeforeCutoff + b.Cutoff.EarlyDisappearedBeforeCutoff +
                b.Cutoff.QueuedOutsideBoundary + b.Cutoff.InNetworkUnfinished);

            // Final accounting identity
            Assert.AreEqual(b.TotalScheduledTrips, b.CompletedTrips + b.DisappearedEarlyCount + b.IncompleteAfterDrainCount);

            // Movement-level accounting & fail-closed gate
            MovementDelayReport wrongMove = b.MovementReports.Find(m => m.MovementId == 0);
            Assert.AreEqual(0, wrongMove.CompletedCount, "Wrong-end movement must report 0 completed.");
            Assert.AreEqual(1, wrongMove.EarlyDisappearCount, "Wrong-end movement must report 1 early disappearance.");

            MovementComparisonLine wrongCmp = paired.MovementComparisons.Find(m => m.MovementId == 0);
            Assert.AreEqual(1, wrongCmp.BaselineEarlyDisappear);
            Assert.IsFalse(wrongCmp.Passed, "Movement comparison must fail closed when early disappearances occur.");
            Assert.IsFalse(paired.AllGatesPassed, "Aggregate gate must fail closed when early disappearances occur.");
            StringAssert.Contains("Early(B/T)=1/1", paired.FormatReport());
        }

        [Test]
        public void CensoredTripPastDrainHorizon_FailsMovementAndAggregateGate()
        {
            var builder = new TrafficMapBuilder();
            var jA = builder.AddJunction(1UL, new Vector3(120f, 0f, 0f), TrafficControlKind.None);
            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(120f, 0f, 0f), 1, 0, out var l0, out _, speedLimitMps: 6f, idPrefix: "slow0");
            builder.AddRoadSegment(new Vector3(120f, 0f, 0f), new Vector3(240f, 0f, 0f), 1, 0, out var l1, out _, speedLimitMps: 6f, idPrefix: "slow1");
            builder.ConnectLanes(jA, l0[0], l1[0], TrafficTurnDirection.Straight);

            TrafficMapDescriptor map = builder.Build();
            int startIdx = FindLaneIndex(map, l0[0]);
            int destIdx = FindLaneIndex(map, l1[0]);

            var schedule = new List<ScheduledTripSpec>
            {
                new ScheduledTripSpec
                {
                    ScheduleIndex = 0,
                    ScheduledTimeSec = 0.0,
                    OriginLaneIndex = startIdx,
                    DestinationLaneIndex = destIdx,
                    MovementId = 0,
                    MovementLabel = "LongSlow",
                    VehicleType = VehicleType.Car,
                    SubLaneIndex = 0,
                    SpeedPreference = 0.8f,
                    CooperationWillingness = 0.8f,
                    ExplicitRoute = new[] { startIdx, destIdx }
                }
            };

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            var expCfg = new PairedExperimentConfig
            {
                DeltaTimeSec = 0.05f,
                GlobalMaxSpeedMps = 6f,
                CutoffSimTimeSec = 5.0,
                MaxDrainHorizonSec = 5.0, // total 10s << ~50s travel time
                VehicleCapacity = 16,
                ForceFixedTimeSignals = true
            };

            PairedComparisonResult paired = PairedExperimentRunner.RunPaired(
                map,
                cfg,
                schedule,
                expCfg,
                engine => new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default));

            Assert.AreEqual(0, paired.Baseline.CompletedTrips);
            Assert.AreEqual(0, paired.Baseline.DisappearedEarlyCount);
            Assert.AreEqual(1, paired.Baseline.IncompleteAfterDrainCount);
            Assert.AreEqual(1, paired.Baseline.IncompleteInNetworkCount);
            Assert.IsTrue(paired.HasIncompleteTripsAfterDrain);
            Assert.IsFalse(paired.MovementComparisons[0].Passed, "Censored movement must fail closed.");
            Assert.IsFalse(paired.AllGatesPassed, "Censored run must never pass.");
        }
    }
}
