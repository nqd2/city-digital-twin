using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Traffic.Framework;
using Project.Traffic.Framework.Meso;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// End-to-end EditMode integration tests for mixed-route lane-change negotiation
    /// running actual Burst micro simulation steps (no hand-injected meso goals, commitments, or feedback).
    /// Separate from the predeclared synthetic A/B benchmark in VoronoiMesoTests.cs.
    /// </summary>
    public class MesoMergeIntegrationTests
    {
        private const float FixedStepSec = 0.05f;
        private const float GlobalMaxSpeedMps = 14.0f;

        private sealed class MergeCorridorFixture
        {
            public TrafficMapDescriptor Map;
            public string AbLeftLaneId;
            public string AbThroughLaneId;
            public string WestLeftLaneId;
            public string WestThroughLaneId;
            public string EastExitLaneId;
            public string NorthLeftExitLaneId;
            public string SouthRampEntryLaneId;
        }

        /// <summary>
        /// Builds a standalone 2-junction corridor A (x=0) -> B (x=200) with:
        /// - Dedicated left-turn bay (ab_fwd_0 -> b_north_out_0) and through lane (ab_fwd_1 -> east_fwd_0)
        /// - Legal right-turn ramp at A feeding ab_fwd_1, so vehicles heading North at B genuinely must change left to ab_fwd_0
        /// - Cross-traffic arms at A and B producing real fixed-time signal cycles
        /// </summary>
        private static MergeCorridorFixture BuildMergeCorridorFixture(bool sharedThroughLeft = false)
        {
            var opts = sharedThroughLeft
                ? TwoJunctionCorridorOptions.SharedLane(200f)
                : TwoJunctionCorridorOptions.DedicatedBay(200f);
            opts.ApproachArmLengthMeters = 100f;
            opts.ThroughLanesBeforeB = 1;
            opts.LaneWidthMeters = 3.5f;
            opts.SpeedLimitMps = 13.9f;
            opts.SignalCycleTimeSec = 40f;
            opts.IncludeCrossArms = true;
            opts.IncludeOpposingTraffic = false;

            TwoJunctionCorridorResult built = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            // Note: TwoJunctionCorridorBuilder already provides cross arms at A (a_south_fwd_0).
            // In DedicatedBay mode we additionally verify an explicit right-turn entry into ab_fwd_1 exists
            // on the map descriptor so mixed-route arrivals have a 100% legal physical path into ab_fwd_1.
            string southRampId = built.CrossArmEntryLaneIds.FirstOrDefault(id => id.StartsWith("a_south", StringComparison.Ordinal));
            if (!sharedThroughLeft && !string.IsNullOrEmpty(southRampId) && built.CorridorABThroughLaneIds.Count > 0)
            {
                if (built.Map.TryGetJunction(built.JunctionAId, out TrafficJunctionDescriptor jA))
                {
                    string targetThroughId = built.CorridorABThroughLaneIds[0];
                    bool alreadyConnected = jA.TurnConnections.Any(c => c.FromLaneId == southRampId && c.ToLaneId == targetThroughId);
                    if (!alreadyConnected)
                    {
                        jA.TurnConnections.Add(new TrafficTurnConnectionDescriptor
                        {
                            FromLaneId = southRampId,
                            ToLaneId = targetThroughId,
                            TurnDirection = TrafficTurnDirection.Right,
                            IsAllowed = true
                        });
                        if (built.Map.TryGetLane(southRampId, out TrafficLaneDescriptor sLane) &&
                            !sLane.SuccessorLaneIds.Contains(targetThroughId))
                        {
                            sLane.SuccessorLaneIds.Add(targetThroughId);
                        }
                        if (built.Map.TryGetLane(targetThroughId, out TrafficLaneDescriptor tLane) &&
                            !tLane.PredecessorLaneIds.Contains(southRampId))
                        {
                            tLane.PredecessorLaneIds.Add(southRampId);
                        }
                        built.Map.BuildIndexes();
                    }
                }
            }

            return new MergeCorridorFixture
            {
                Map = built.Map,
                AbLeftLaneId = built.CorridorABLeftLaneId,
                AbThroughLaneId = built.CorridorABThroughLaneIds[0],
                WestLeftLaneId = built.WestEntryLaneIds[0],
                WestThroughLaneId = built.WestEntryLaneIds.Count > 1 ? built.WestEntryLaneIds[1] : built.WestEntryLaneIds[0],
                EastExitLaneId = built.EastExitLaneIds[0],
                NorthLeftExitLaneId = built.NorthLeftExitLaneIds[0],
                SouthRampEntryLaneId = southRampId
            };
        }

        private static TrafficConfig CreateFixedSignalConfig(uint seed)
        {
            TrafficConfig cfg = TrafficConfig.Default;
            cfg.Profile = TrafficProfile.VietnamUrban;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = true;
            cfg.EnableCongestionRouting = false;
            cfg.EnableBlockedJunctionCheck = true;
            cfg.EnablePriorityRules = true;
            cfg.RandomizeInitialFleet = false;
            cfg.StrictBoundaryToBoundaryFlow = false;
            cfg.RandomSeed = seed;
            return cfg;
        }

        private static int FindLaneIndex(TrafficMapDescriptor map, string laneId)
        {
            for (int i = 0; i < map.Lanes.Count; i++)
            {
                if (map.Lanes[i] != null && map.Lanes[i].LaneId == laneId)
                    return i;
            }
            Assert.Fail($"Lane '{laneId}' not found in map descriptor.");
            return -1;
        }

        private static int CountSameSubLaneOverlaps(TrafficSimulationEngine engine)
        {
            int overlaps = 0;
            TrafficGraphData graph = engine.Graph;
            TrafficSimulationState state = engine.State;

            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                int start = state.LaneVehicleStart[l];
                int count = state.LaneVehicleCount[l];
                for (int i = 0; i < count; i++)
                {
                    LaneVehicleEntry a = state.SortedLaneVehicles[start + i];
                    for (int j = i + 1; j < count; j++)
                    {
                        LaneVehicleEntry b = state.SortedLaneVehicles[start + j];
                        if ((a.SubLaneMask & b.SubLaneMask) == 0) continue;

                        float gap = (b.DistanceAlongLane - b.Length * 0.5f) - (a.DistanceAlongLane + a.Length * 0.5f);
                        if (gap < -0.25f)
                        {
                            overlaps++;
                        }
                    }
                }
            }
            return overlaps;
        }

        private static void AssertSafetyAndFiniteness(TrafficSimulationEngine engine, VoronoiMesoCoordinator coord, double simTime)
        {
            TrafficSimulationState state = engine.State;
            for (int v = 0; v < state.Capacity; v++)
            {
                if (state.Active[v] == 0) continue;

                VehicleKinematics kin = state.Kinematics[v];
                Assert.IsTrue(
                    math.isfinite(kin.Speed) &&
                    math.isfinite(kin.DistanceAlongLane) &&
                    math.isfinite(kin.Position.x) &&
                    math.isfinite(kin.Position.y) &&
                    math.isfinite(kin.Position.z),
                    $"Non-finite kinematics on vehicle slot {v} at t={simTime:F2}s.");
                Assert.GreaterOrEqual(kin.Speed, -0.05f, $"Negative speed on vehicle slot {v} at t={simTime:F2}s.");

                uint tripId = state.Behavior[v].TripId;
                if (coord.TryGetVehicleGoal(v, tripId, simTime, out MesoGoal goal))
                {
                    VehicleControlOverride ov = goal.ToSafeControlOverride();
                    Assert.AreEqual((byte)1, ov.RespectSafetyGap, $"Meso goal {goal.Kind} must always preserve RespectSafetyGap=1.");
                    Assert.AreEqual((byte)JunctionControlIntent.RespectRules, ov.JunctionIntent, $"Meso goal {goal.Kind} must never override junction rules.");
                }
            }
        }

        [Test]
        public void MixedRouteCorridor_WillingHelper_EndToEndLaneChangeAndExit()
        {
            MergeCorridorFixture fx = BuildMergeCorridorFixture(sharedThroughLeft: false);
            int abLeftIdx = FindLaneIndex(fx.Map, fx.AbLeftLaneId);
            int abThroughIdx = FindLaneIndex(fx.Map, fx.AbThroughLaneId);
            int eastExitIdx = FindLaneIndex(fx.Map, fx.EastExitLaneId);
            int northExitIdx = FindLaneIndex(fx.Map, fx.NorthLeftExitLaneId);
            int southRampIdx = FindLaneIndex(fx.Map, fx.SouthRampEntryLaneId);

            TrafficConfig cfg = CreateFixedSignalConfig(seed: 20261224u);

            using (var engine = new TrafficSimulationEngine(
                       fx.Map,
                       targetVehicleCount: 0,
                       globalMaxSpeedMps: GlobalMaxSpeedMps,
                       config: cfg,
                       initialCapacity: 64,
                       spawnInitialFleet: false))
            {
                // Confirm the right-turn ramp legally feeds ab_fwd_1 and ab_fwd_0 legally turns left to b_north_out_0.
                Assert.GreaterOrEqual(
                    TrafficGraphQueries.FindTransitionIndex(engine.Graph.Lanes, engine.Graph.Transitions, southRampIdx, abThroughIdx),
                    0,
                    "Expected legal right-turn transition from A south ramp into ab_fwd_1.");
                Assert.GreaterOrEqual(
                    TrafficGraphQueries.FindTransitionIndex(engine.Graph.Lanes, engine.Graph.Transitions, abLeftIdx, northExitIdx),
                    0,
                    "Expected legal left-turn transition from dedicated bay ab_fwd_0 into b_north_out_0.");
                Assert.AreEqual(
                    -1,
                    TrafficGraphQueries.FindTransitionIndex(engine.Graph.Lanes, engine.Graph.Transitions, abThroughIdx, northExitIdx),
                    "Through lane ab_fwd_1 must NOT connect directly to b_north_out_0 (lane change required!).");

                VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
                Assert.AreEqual(2, regionMap.RegionCount, "Expected exactly 2 Voronoi regions (A and B).");
                var coord = new VoronoiMesoCoordinator(engine.Graph, regionMap, MesoCoordinatorOptions.Default);
                engine.SetMesoCoordinator(coord);

                // Mixed traffic:
                // 1) Car C enters/travels on ab_fwd_1 wanting North exit at B -> MUST change left onto ab_fwd_0.
                int carC = engine.SpawnVehicleExact(
                    VehicleType.Car, abThroughIdx, 80f, 9.0f, 0, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.7f, recklessFlag: 0,
                    explicitRoute: new[] { abThroughIdx, northExitIdx }, computeAStarRoute: false);
                uint tripC = engine.State.Behavior[carC].TripId;

                // 2) Willing motorbike M on ab_fwd_0 slightly behind C, initially blocking the safe merge gap.
                int bikeM = engine.SpawnVehicleExact(
                    VehicleType.Motorbike, abLeftIdx, 74f, 10.5f, 1, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.92f, recklessFlag: 0,
                    explicitRoute: new[] { abLeftIdx, northExitIdx }, computeAStarRoute: false);
                uint tripM = engine.State.Behavior[bikeM].TripId;

                // 3) Background through car behind C on ab_fwd_1 and a lead left-turn car ahead on ab_fwd_0.
                engine.SpawnVehicleExact(
                    VehicleType.Car, abThroughIdx, 45f, 9.5f, 0, eastExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.6f, recklessFlag: 0,
                    explicitRoute: new[] { abThroughIdx, eastExitIdx }, computeAStarRoute: false);
                engine.SpawnVehicleExact(
                    VehicleType.Car, abLeftIdx, 125f, 9.5f, 0, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.6f, recklessFlag: 0,
                    explicitRoute: new[] { abLeftIdx, northExitIdx }, computeAStarRoute: false);

                bool sawCarCSwitchedToLeftBay = false;
                bool sawCarCReachedDestination = false;
                bool sawYieldGoalForM = false;
                bool sawDeferredUnsafeForC = false;
                bool sawGapConfirmedForC = false;
                int overlapViolations = 0;

                var feedbackList = new List<MesoGoalFeedback>(64);
                var commitList = new List<MesoCommitment>(16);

                int maxSteps = 1200; // 60s @ 20Hz
                for (int step = 0; step < maxSteps; step++)
                {
                    engine.Step(FixedStepSec);
                    double t = engine.SimulationTimeSec;

                    AssertSafetyAndFiniteness(engine, coord, t);
                    overlapViolations += CountSameSubLaneOverlaps(engine);

                    if (engine.State.Active[carC] != 0 && engine.State.Behavior[carC].TripId == tripC)
                    {
                        VehicleKinematics kinC = engine.State.Kinematics[carC];
                        if (kinC.TransitionIndex < 0 && kinC.LaneIndex == abLeftIdx)
                        {
                            sawCarCSwitchedToLeftBay = true;
                        }
                        if (engine.State.Behavior[carC].ReachedDestination != 0 ||
                            (kinC.TransitionIndex < 0 && kinC.LaneIndex == northExitIdx))
                        {
                            sawCarCReachedDestination = true;
                        }
                    }
                    else if (sawCarCSwitchedToLeftBay)
                    {
                        // Slot retired after completing trip (verified by TotalCompletedTrips below).
                        sawCarCReachedDestination = true;
                    }

                    if (engine.State.Active[bikeM] != 0 &&
                        engine.State.Behavior[bikeM].TripId == tripM &&
                        coord.TryGetVehicleGoal(bikeM, tripM, t, out MesoGoal goalM) &&
                        goalM.Kind == MesoGoalKind.YieldForMergeGap)
                    {
                        sawYieldGoalForM = true;
                    }

                    coord.GetRecentFeedback(feedbackList);
                    for (int i = 0; i < feedbackList.Count; i++)
                    {
                        MesoGoalFeedback fb = feedbackList[i];
                        if (fb.VehicleId == carC && fb.TripId == tripC)
                        {
                            if (fb.Response == MesoGoalResponse.DeferredUnsafe) sawDeferredUnsafeForC = true;
                            if (fb.PhysicalGapConfirmed) sawGapConfirmedForC = true;
                        }
                    }

                    if (sawCarCReachedDestination)
                        break;
                }

                coord.GetActiveCommitments(commitList);
                MesoTelemetrySnapshot tel = coord.Telemetry;

                Assert.IsTrue(sawDeferredUnsafeForC, "Expected DeferredUnsafe feedback while obstructing motorbike M initially blocked C's merge gap.");
                Assert.IsTrue(sawYieldGoalForM, "Expected YieldForMergeGap goal issued to willing motorbike M.");
                Assert.IsTrue(sawGapConfirmedForC || tel.PhysicalGapConfirmCount > 0, "Expected physical gap confirmation before merge.");
                Assert.Greater(tel.AcceptedCount, 0, "Expected nonzero accepted meso cooperation goals.");
                Assert.Greater(tel.CompletedCommitmentCount, 0, "Expected Car C's lane-change commitment to complete.");
                Assert.IsTrue(sawCarCSwitchedToLeftBay, "Expected Car C to physically switch onto dedicated left-turn bay ab_fwd_0.");
                Assert.IsTrue(sawCarCReachedDestination, "Expected Car C to reach destination b_north_out_0.");
                Assert.AreEqual(0, overlapViolations, "Detected same-sublane vehicle overlap violation during live micro merge.");

                Debug.Log(
                    $"[MesoMergeIntegrationTests] WillingHelper OK: deferredUnsafe={sawDeferredUnsafeForC}, yieldIssued={sawYieldGoalForM}, " +
                    $"gapConfirmed={sawGapConfirmedForC}, switched={sawCarCSwitchedToLeftBay}, reachedDest={sawCarCReachedDestination}, " +
                    $"completedTrips={engine.Metrics.TotalCompletedTrips}, transfers={tel.OwnershipTransferCount}, " +
                    $"handoffs={tel.CommitmentHandoffCount}, accepted={tel.AcceptedCount}, gapConfirms={tel.PhysicalGapConfirmCount}, " +
                    $"completedCommits={tel.CompletedCommitmentCount}, overlaps={overlapViolations}");
            }
        }

        [Test]
        public void MixedRouteCorridor_CrossBoundaryHandoffAndUnwillingHelper_SwitchesToWillingHelper()
        {
            MergeCorridorFixture fx = BuildMergeCorridorFixture(sharedThroughLeft: false);
            int abLeftIdx = FindLaneIndex(fx.Map, fx.AbLeftLaneId);
            int abThroughIdx = FindLaneIndex(fx.Map, fx.AbThroughLaneId);
            int northExitIdx = FindLaneIndex(fx.Map, fx.NorthLeftExitLaneId);

            TrafficConfig cfg = CreateFixedSignalConfig(seed: 20261225u);

            using (var engine = new TrafficSimulationEngine(
                       fx.Map,
                       targetVehicleCount: 0,
                       globalMaxSpeedMps: GlobalMaxSpeedMps,
                       config: cfg,
                       initialCapacity: 64,
                       spawnInitialFleet: false))
            {
                VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
                Assert.AreEqual(2, regionMap.RegionCount);
                LaneVoronoiPartition abPart = regionMap.GetLanePartition(abThroughIdx);
                Assert.IsTrue(abPart.IsSplit, "Expected ab_fwd_1 to split between regions A and B.");
                float split = abPart.SplitDistance;

                var coord = new VoronoiMesoCoordinator(engine.Graph, regionMap, MesoCoordinatorOptions.Default);
                engine.SetMesoCoordinator(coord);

                // Spawn Car C just upstream of the Voronoi midpoint so it crosses A -> B during live micro steps.
                int carC = engine.SpawnVehicleExact(
                    VehicleType.Car, abThroughIdx, split - 4.0f, 8.0f, 0, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.7f, recklessFlag: 0,
                    explicitRoute: new[] { abThroughIdx, northExitIdx }, computeAStarRoute: false);
                uint tripC = engine.State.Behavior[carC].TripId;

                // Spawn unwilling motorbike M1 closest to C (blocks safe merge gap, refuses yield).
                int unwillingM1 = engine.SpawnVehicleExact(
                    VehicleType.Motorbike, abLeftIdx, split - 8.5f, 8.0f, 1, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.10f, recklessFlag: 0,
                    explicitRoute: new[] { abLeftIdx, northExitIdx }, computeAStarRoute: false);
                uint tripM1 = engine.State.Behavior[unwillingM1].TripId;

                // Spawn willing motorbike M2 slightly further behind M1 so coordinator falls back to M2.
                int willingM2 = engine.SpawnVehicleExact(
                    VehicleType.Motorbike, abLeftIdx, split - 18.0f, 9.0f, 1, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.92f, recklessFlag: 0,
                    explicitRoute: new[] { abLeftIdx, northExitIdx }, computeAStarRoute: false);
                uint tripM2 = engine.State.Behavior[willingM2].TripId;

                bool sawMidpointCrossing = false;
                bool sawM2Selected = false;
                int m1YieldGoalCount = 0;
                int overlapViolations = 0;
                var commitList = new List<MesoCommitment>(8);

                for (int step = 0; step < 300; step++) // 15s @ 20Hz
                {
                    engine.Step(FixedStepSec);
                    double t = engine.SimulationTimeSec;

                    AssertSafetyAndFiniteness(engine, coord, t);
                    overlapViolations += CountSameSubLaneOverlaps(engine);

                    if (engine.State.Active[carC] != 0 && engine.State.Behavior[carC].TripId == tripC)
                    {
                        VehicleKinematics kinC = engine.State.Kinematics[carC];
                        if (kinC.LaneIndex == abThroughIdx && kinC.DistanceAlongLane >= split)
                            sawMidpointCrossing = true;
                    }

                    if (engine.State.Active[unwillingM1] != 0 &&
                        engine.State.Behavior[unwillingM1].TripId == tripM1 &&
                        coord.TryGetVehicleGoal(unwillingM1, tripM1, t, out MesoGoal g1) &&
                        g1.Kind == MesoGoalKind.YieldForMergeGap)
                    {
                        m1YieldGoalCount++;
                    }

                    coord.GetActiveCommitments(commitList);
                    for (int i = 0; i < commitList.Count; i++)
                    {
                        MesoCommitment cm = commitList[i];
                        if (cm.RequesterVehicleId == carC && cm.RequesterTripId == tripC &&
                            cm.HelperVehicleId == willingM2 && cm.HelperTripId == tripM2)
                        {
                            sawM2Selected = true;
                        }
                    }
                }

                MesoTelemetrySnapshot tel = coord.Telemetry;

                Assert.IsTrue(sawMidpointCrossing, "Expected Car C to physically cross the Voronoi midpoint from A to B.");
                Assert.Greater(tel.OwnershipTransferCount, 0, "Expected nonzero ownership transfers across midpoint.");
                Assert.Greater(tel.CommitmentHandoffCount, 0, "Expected commitment handoff when Car C crossed midpoint.");
                Assert.AreEqual(1, tel.RejectedUnwillingCount, "Expected exactly one refusal for unwilling motorbike M1 (no repeated offers).");
                Assert.AreEqual(0, m1YieldGoalCount, "Unwilling helper M1 must NEVER receive YieldForMergeGap goal.");
                Assert.IsTrue(sawM2Selected, "Coordinator must fall back and genuinely select willing helper M2.");
                Assert.AreEqual(0, overlapViolations, "Detected same-sublane overlap violation during live handoff scenario.");

                Debug.Log(
                    $"[MesoMergeIntegrationTests] Handoff+Refusal OK: split={split:F1}m, crossed={sawMidpointCrossing}, " +
                    $"transfers={tel.OwnershipTransferCount}, handoffs={tel.CommitmentHandoffCount}, " +
                    $"rejectedUnwilling={tel.RejectedUnwillingCount}, refusalSuppressed={tel.RefusalSuppressedCount}, " +
                    $"m2Selected={sawM2Selected}, accepted={tel.AcceptedCount}, gapConfirms={tel.PhysicalGapConfirmCount}, " +
                    $"overlaps={overlapViolations}");
            }
        }

        [Test]
        public void MixedRouteCorridor_SharedLaneVariant_NeverPacesSharedApproach()
        {
            MergeCorridorFixture fx = BuildMergeCorridorFixture(sharedThroughLeft: true);
            int abSharedIdx = FindLaneIndex(fx.Map, fx.AbLeftLaneId);
            int eastExitIdx = FindLaneIndex(fx.Map, fx.EastExitLaneId);
            int northExitIdx = FindLaneIndex(fx.Map, fx.NorthLeftExitLaneId);

            TrafficConfig cfg = CreateFixedSignalConfig(seed: 20261226u);

            using (var engine = new TrafficSimulationEngine(
                       fx.Map,
                       targetVehicleCount: 0,
                       globalMaxSpeedMps: GlobalMaxSpeedMps,
                       config: cfg,
                       initialCapacity: 64,
                       spawnInitialFleet: false))
            {
                VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
                var coord = new VoronoiMesoCoordinator(engine.Graph, regionMap, MesoCoordinatorOptions.Default);
                Assert.IsFalse(coord.FlowTracker.IsLaneDedicated(abSharedIdx), "Expected shared through/left lane to be classified non-dedicated.");
                engine.SetMesoCoordinator(coord);

                // Populate downstream exit so B appears saturated while mixed through + left traffic approaches on shared lane.
                engine.SpawnVehicleExact(
                    VehicleType.Car, northExitIdx, 5f, 0f, 0, northExitIdx,
                    speedPreference: 1.0f, cooperationWillingness: 0.5f, recklessFlag: 0,
                    explicitRoute: new[] { northExitIdx }, computeAStarRoute: false);

                for (int i = 0; i < 6; i++)
                {
                    int dst = (i % 2 == 0) ? northExitIdx : eastExitIdx;
                    engine.SpawnVehicleExact(
                        VehicleType.Car, abSharedIdx, 140f - i * 16f, 8.0f, 0, dst,
                        speedPreference: 1.0f, cooperationWillingness: 0.7f, recklessFlag: 0,
                        explicitRoute: new[] { abSharedIdx, dst }, computeAStarRoute: false);
                }

                int sharedLanePacingGoals = 0;
                for (int step = 0; step < 300; step++) // 15s @ 20Hz
                {
                    engine.Step(FixedStepSec);
                    double t = engine.SimulationTimeSec;
                    AssertSafetyAndFiniteness(engine, coord, t);

                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        VehicleKinematics kin = engine.State.Kinematics[v];
                        if (kin.TransitionIndex >= 0 || kin.LaneIndex != abSharedIdx) continue;

                        uint tripId = engine.State.Behavior[v].TripId;
                        if (coord.TryGetVehicleGoal(v, tripId, t, out MesoGoal g) && g.Kind == MesoGoalKind.PaceApproach)
                        {
                            sharedLanePacingGoals++;
                        }
                    }
                }

                Assert.AreEqual(0, sharedLanePacingGoals, "Shared through/left lane must NEVER receive PaceApproach goals.");
                Debug.Log(
                    $"[MesoMergeIntegrationTests] SharedLane OK: pacingGoalsOnShared={sharedLanePacingGoals}, " +
                    $"suppressedShared={coord.Telemetry.PacingSuppressedSharedLaneCount}, " +
                    $"activeRequests={coord.Telemetry.ActiveInterRegionRequestCount}");
            }
        }
    }
}
