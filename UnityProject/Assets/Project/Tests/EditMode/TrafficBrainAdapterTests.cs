using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BrainFrameWork;
using NUnit.Framework;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Project.Runtime.Traffic.BrainAdapter;
using Project.Traffic.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Comprehensive EditMode tests for Project.Runtime.Traffic.BrainAdapter, all 5 BrainFramework
    /// wrapper improvements (BrainRuntimeExtensions, SafeBrainScopeRunner, KnowledgeVersionBridge,
    /// HysteresisBrainSelectorBase, BrainDecisionTelemetry), and OsmRoadNetworkMapAdapter.
    /// </summary>
    [TestFixture]
    public class TrafficBrainAdapterTests
    {
        private sealed class FakeObservationProvider : ITrafficObservationProvider
        {
            public int StepIndex { get; set; }
            public double SimulationTimeSec { get; set; }
            public float DeltaTimeSec { get; set; } = 1f / 30f;
            public TrafficProfile Profile { get; set; } = TrafficProfile.VietnamUrban;

            public EgoObservation Ego { get; set; }
            public LaneObservation Lane { get; set; }
            public LeaderObservation Leader { get; set; } = LeaderObservation.None;
            public JunctionObservation Junction { get; set; } = JunctionObservation.None;
            public RouteObservation Route { get; set; } = RouteObservation.Empty;
            public IReadOnlyList<NeighborObservation> Neighbors { get; set; } = Array.Empty<NeighborObservation>();

            public int EgoCalls { get; private set; }
            public int NeighborsCalls { get; private set; }

            public bool IsVehicleActive(int vehicleId) => true;

            public EgoObservation GetEgoObservation(int vehicleId)
            {
                EgoCalls++;
                return Ego;
            }

            public LaneObservation GetLaneObservation(int vehicleId) => Lane;
            public LeaderObservation GetLeaderObservation(int vehicleId) => Leader;
            public JunctionObservation GetJunctionObservation(int vehicleId) => Junction;
            public RouteObservation GetRouteObservation(int vehicleId) => Route;

            public IReadOnlyList<NeighborObservation> GetNeighborObservations(int vehicleId, float maxRangeMeters = 25f)
            {
                NeighborsCalls++;
                return Neighbors;
            }
        }

        private sealed class ControllableHysteresisSelector : HysteresisBrainSelectorBase
        {
            public string DesiredBrainId { get; set; }
            public bool NextIsUrgent { get; set; }

            protected override string EvaluateDesiredBrain(
                BrainContext context,
                IReadOnlyList<string> brainIds,
                string currentBrainId,
                out bool isUrgent)
            {
                isUrgent = NextIsUrgent;
                return PickIfRegistered(brainIds, DesiredBrainId);
            }
        }

        [Test]
        public void TrafficWorldSnapshot_LazyEvaluation_TracksOnlyReadQueries_AndSkipsUnusedNeighbors()
        {
            TrafficMapDescriptor road = TrafficMapBuilder.CreateTwoWayRoad(length: 120f, lanesPerDirection: 1);
            using (var engine = new TrafficSimulationEngine(
                road, 0, 14f, TrafficConfig.Default, initialCapacity: 16, spawnInitialFleet: false))
            {
                int leader = engine.SpawnVehicleManual(VehicleType.Car, 0, 60f, 8f, destinationLaneIndex: 0, computeAStarRoute: false);
                int ego = engine.SpawnVehicleManual(VehicleType.Car, 0, 30f, 10f, destinationLaneIndex: 0, computeAStarRoute: false);
                Assert.GreaterOrEqual(leader, 0);
                engine.Step(1f / 30f);

                var scope = new BrainScope<BrainContext, LongitudinalCommand>("test.lazy");
                scope.RegisterBrain("cruise", ctx =>
                {
                    EgoObservation egoObs = ctx.Read(TrafficQueries.Ego);
                    LeaderObservation leaderObs = ctx.Read(TrafficQueries.Leader);
                    return LongitudinalCommand.Cruise(leaderObs.HasLeader ? leaderObs.LeaderSpeedMps : egoObs.DesiredSpeedMps);
                });
                scope.RegisterSelector((ctx, ids) =>
                {
                    ctx.Read(TrafficQueries.Ego);
                    ctx.Read(TrafficQueries.Junction);
                    return "cruise";
                });

                var snapshot = new TrafficWorldSnapshot("snap:lazy:1", ego, engine.ObservationProvider, neighborScanRange: 30f);

                SafeBrainStepOutcome<LongitudinalCommand> outcome = SafeBrainScopeRunner.StepSnapshotSafe(
                    scope,
                    snapshot,
                    LongitudinalCommand.Default,
                    knowledgeVersion: 11L,
                    sealSnapshotAfterStep: true);

                Assert.IsTrue(outcome.Succeeded);
                Assert.IsNotNull(outcome.Report);
                Assert.AreEqual("cruise", outcome.Report.BrainId);
                Assert.AreEqual(11L, outcome.Report.KnowledgeVersion);

                // SelectorReads records ONLY Ego & Junction
                CollectionAssert.AreEquivalent(
                    new[] { TrafficQueries.Ego.Id, TrafficQueries.Junction.Id },
                    outcome.Report.SelectorReads);

                // BrainReads records ONLY Ego & Leader
                CollectionAssert.AreEquivalent(
                    new[] { TrafficQueries.Ego.Id, TrafficQueries.Leader.Id },
                    outcome.Report.BrainReads);

                // Lazy evaluation flags: Neighbors, Lane, Route were never computed
                Assert.IsTrue(snapshot.WasEgoComputed);
                Assert.IsTrue(snapshot.WasJunctionComputed);
                Assert.IsTrue(snapshot.WasLeaderComputed);
                Assert.IsFalse(snapshot.WasNeighborsComputed, "Unused Neighbors query must never be computed.");
                Assert.IsFalse(snapshot.WasLaneComputed, "Unused Lane query must never be computed.");
                Assert.IsFalse(snapshot.WasRouteComputed, "Unused Route query must never be computed.");

                // Caching: Ego read twice (selector + brain) but evaluated on provider only once
                Assert.AreEqual(4, snapshot.TotalReadCalls);
                Assert.AreEqual(3, snapshot.TotalProviderEvaluations);
                Assert.IsTrue(snapshot.IsSealed);
            }
        }

        [Test]
        public void MultiScopeIndependence_LongitudinalOnly_KeepsDefaultBurstLateralAndRouting()
        {
            // 2-lane road (L0 = left, L1 = right) feeding into exit segment (L2, L3) with L1 -> L2 connected for DLS
            var builder = new TrafficMapBuilder();
            builder.AddRoadSegment(
                new Vector3(0f, 0f, 0f), new Vector3(120f, 0f, 0f),
                forwardLanes: 2, backwardLanes: 0,
                out List<string> seg0Fwd, out _,
                laneWidth: 3.5f, speedLimitMps: 15f, idPrefix: "s0");
            builder.AddRoadSegment(
                new Vector3(126f, 0f, 0f), new Vector3(200f, 0f, 0f),
                forwardLanes: 2, backwardLanes: 0,
                out List<string> seg1Fwd, out _,
                laneWidth: 3.5f, speedLimitMps: 15f, idPrefix: "s1");

            TrafficJunctionDescriptor junc = builder.AddJunction(1UL, new Vector3(123f, 0f, 0f), TrafficControlKind.None);
            builder.ConnectLanes(junc, seg0Fwd[0], seg1Fwd[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(junc, seg0Fwd[1], seg1Fwd[1], TrafficTurnDirection.Straight);
            builder.ConnectLanes(junc, seg0Fwd[1], seg1Fwd[0], TrafficTurnDirection.Straight);
            TrafficMapDescriptor map = builder.Build();

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = true;

            // Attach ONLY longitudinal scope (LateralScope = null, RoutingScope = null)
            var longScope = new BrainScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal);
            longScope.RegisterBrain("steady_cruise", ctx =>
            {
                ctx.Read(TrafficQueries.Ego);
                return LongitudinalCommand.Cruise(11.0f);
            });

            var provider = new BrainFrameworkDecisionProvider(
                longitudinalScope: longScope,
                lateralScope: null,
                routingScope: null);

            using (var engine = new TrafficSimulationEngine(
                map, 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int blocker = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 55f, initialSpeed: 0f,
                    destinationLaneIndex: 2, computeAStarRoute: false);
                int testCar = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 20f, initialSpeed: 10f,
                    destinationLaneIndex: 2, computeAStarRoute: false);
                engine.AssignRouteManual(testCar, 0, 2);

                engine.SetDecisionProvider(provider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                bool switchedToAdjacentByBurstDls = false;
                for (int step = 0; step < 150; step++)
                {
                    VehicleKinematics bk = engine.State.Kinematics[blocker];
                    bk.Speed = 0f;
                    bk.DistanceAlongLane = 55f;
                    engine.State.Kinematics[blocker] = bk;

                    engine.Step(1f / 30f);

                    if (engine.State.Kinematics[testCar].LaneIndex == 1)
                    {
                        switchedToAdjacentByBurstDls = true;
                        break;
                    }
                }

                Assert.IsTrue(provider.TryGetLastTrace(testCar, out VehicleDecisionTrace trace));
                Assert.IsNotNull(trace.LongitudinalOutcome);
                Assert.IsNull(trace.LateralOutcome, "Lateral scope must remain unset.");
                Assert.IsNull(trace.RoutingOutcome, "Routing scope must remain unset.");
                Assert.IsTrue(trace.DecisionSet.Longitudinal.HasOverride);
                Assert.IsFalse(trace.DecisionSet.Lateral.HasOverride);
                Assert.IsFalse(trace.DecisionSet.Routing.HasOverride);

                Assert.IsTrue(switchedToAdjacentByBurstDls,
                    "With only LongitudinalScope active, default Burst DLS must still switch around the stopped blocker.");
            }
        }

        [Test]
        public void DynamicBrainSelector_SwitchesBrainOnRedLightAndCongestion()
        {
            // Part A: Red light urgent switch on a signaled crossroad
            TrafficMapDescriptor crossroad = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 75f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 14f,
                controlKind: TrafficControlKind.TrafficSignal,
                signalCycleTime: 60f);

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.MinGreenTime = 30f;
            cfg.MaxGreenTime = 60f;
            cfg.EnableDynamicLaneSelection = false;

            BrainScope<BrainContext, LongitudinalCommand> longScope =
                SampleTrafficBrainPresets.CreateDefaultLongitudinalScope(minDwellSeconds: 1.5f);

            var provider = new BrainFrameworkDecisionProvider(longitudinalScope: longScope);

            using (var engine = new TrafficSimulationEngine(
                crossroad, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Find an incoming lane with a straight transition across junction 0
                int inLane = -1;
                int outLane = -1;
                for (int i = 0; i < engine.Graph.Lanes.Length; i++)
                {
                    LaneData l = engine.Graph.Lanes[i];
                    if (l.TransitionCount > 0)
                    {
                        inLane = i;
                        outLane = engine.Graph.Transitions[l.TransitionStart].ToLaneIndex;
                        break;
                    }
                }

                Assert.GreaterOrEqual(inLane, 0);
                LaneData laneData = engine.Graph.Lanes[inLane];

                // Force Green for inLane's approach group -> free flow selects AggressiveCruiseBrain
                JunctionLightState light = engine.State.JunctionLights[0];
                light.ActivePhase = laneData.ApproachGroup;
                light.CurrentColor = (byte)SignalColor.Green;
                light.PhaseElapsed = 0f;
                engine.State.JunctionLights[0] = light;

                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, inLane, distanceAlongLane: 10f, initialSpeed: 12f,
                    destinationLaneIndex: outLane, computeAStarRoute: false);
                engine.AssignRouteManual(car, inLane, outLane);

                engine.SetDecisionProvider(provider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int s = 0; s < 10; s++)
                {
                    engine.Step(1f / 30f);
                }

                Assert.IsTrue(provider.TryGetLastTrace(car, out VehicleDecisionTrace greenTrace));
                Assert.AreEqual(AggressiveCruiseBrain.DefaultBrainId, greenTrace.LongitudinalOutcome.BrainId,
                    "Free-flowing green approach should select AggressiveCruiseBrain.");
                float speedUnderGreen = engine.State.Kinematics[car].Speed;
                Assert.Greater(speedUnderGreen, 7.5f);

                // Now position car near stop line (distToStopLine ~ 8.8m <= 12m/15m) and flip signal to Red -> urgent switch to CautiousCruiseBrain + Stop
                VehicleKinematics kNear = engine.State.Kinematics[car];
                kNear.DistanceAlongLane = Mathf.Max(5f, laneData.Length - 11f);
                kNear.Speed = 9f;
                engine.State.Kinematics[car] = kNear;

                light = engine.State.JunctionLights[0];
                light.ActivePhase = (byte)((laneData.ApproachGroup + 1) % Math.Max(2, (int)engine.Graph.Junctions[0].PhaseCount));
                light.CurrentColor = (byte)SignalColor.Green;
                light.PhaseElapsed = 0f;
                engine.State.JunctionLights[0] = light;

                for (int s = 0; s < 60; s++)
                {
                    // Keep phase red for inLane during test window
                    light = engine.State.JunctionLights[0];
                    light.PhaseElapsed = 0f;
                    engine.State.JunctionLights[0] = light;

                    engine.Step(1f / 30f);
                }

                Assert.IsTrue(provider.TryGetLastTrace(car, out VehicleDecisionTrace redTrace));
                Assert.AreEqual(CautiousCruiseBrain.DefaultBrainId, redTrace.LongitudinalOutcome.BrainId,
                    "Approaching a red light must urgently switch BrainId to CautiousCruiseBrain.");
                Assert.Less(engine.State.Kinematics[car].Speed, 0.5f,
                    "Vehicle must brake to a stop in response to CautiousCruiseBrain on red light.");
            }

            // Part B: Congestion on a straight corridor switches brain from aggressive -> cautious
            TrafficMapDescriptor straight = TrafficMapBuilder.CreateMultiLaneCorridor(
                segmentCount: 1, segmentLength: 260f, forwardLanes: 1, backwardLanes: 0, speedLimitMps: 14f);

            BrainScope<BrainContext, LongitudinalCommand> congScope =
                SampleTrafficBrainPresets.CreateDefaultLongitudinalScope(minDwellSeconds: 0.2f);
            var congProvider = new BrainFrameworkDecisionProvider(longitudinalScope: congScope);

            using (var engine = new TrafficSimulationEngine(
                straight, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 10f, initialSpeed: 12f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                engine.SetDecisionProvider(congProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                // Free-flow step
                engine.Step(1f / 30f);
                Assert.IsTrue(congProvider.TryGetLastTrace(car, out VehicleDecisionTrace openTrace));
                Assert.AreEqual(AggressiveCruiseBrain.DefaultBrainId, openTrace.LongitudinalOutcome.BrainId);

                // Inject severe congestion on the lane (RelativeMeanSpeed = 0.25 <= 0.45 threshold)
                // and pin a slow leader ahead so BuildLaneOccupancyJob EMA stays congested too
                int slowLeader = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 85f, initialSpeed: 1.5f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                for (int s = 0; s < 40; s++)
                {
                    LaneTrafficStats st = engine.State.LaneStats[0];
                    st.RelativeMeanSpeed = 0.20f;
                    engine.State.LaneStats[0] = st;

                    VehicleKinematics lk = engine.State.Kinematics[slowLeader];
                    lk.Speed = 1.5f;
                    engine.State.Kinematics[slowLeader] = lk;

                    engine.Step(1f / 30f);
                }

                Assert.IsTrue(congProvider.TryGetLastTrace(car, out VehicleDecisionTrace congTrace));
                Assert.AreEqual(CautiousCruiseBrain.DefaultBrainId, congTrace.LongitudinalOutcome.BrainId,
                    "Heavy lane congestion must switch BrainId to CautiousCruiseBrain.");
                Assert.Less(congTrace.DecisionSet.Longitudinal.TargetSpeedMps, 12.0f,
                    "CautiousCruiseBrain must lower target cruise speed under congestion.");
            }
        }

        [Test]
        public void SafeBrainScopeRunner_OnNullSelector_PreservesKnowledgeVersion_AndSealsSnapshot()
        {
            var fakeProvider = new FakeObservationProvider
            {
                StepIndex = 5,
                SimulationTimeSec = 1.25,
                Ego = new EgoObservation(
                    vehicleId: 3, tripId: 1u, vehicleType: VehicleType.Car,
                    position: Vector3.zero, forward: Vector3.forward, velocity: Vector3.zero,
                    speed: 5f, acceleration: 0f, length: 4.4f, width: 1.9f, radius: 2.2f,
                    maxSpeedMps: 15f, desiredSpeedMps: 12f, lateralOffset: 0f, subLaneIndex: 0,
                    transitState: VehicleTransitState.Cruising, waitTimer: 0f, blockTimer: 0f)
            };

            BrainContext capturedSelectorContext = null;

            var scope = new BrainScope<BrainContext, LongitudinalCommand>("test.nullsel");
            scope.RegisterBrain("b1", ctx => LongitudinalCommand.Cruise(10f));
            scope.RegisterSelector((ctx, ids) =>
            {
                capturedSelectorContext = ctx;
                ctx.Read(TrafficQueries.Ego);
                return null; // Intentionally skip brain execution
            });

            var snapshot = new TrafficWorldSnapshot("snap:null:1", 3, fakeProvider);
            const long expectedKnowledgeVersion = 98765L;

            SafeBrainStepOutcome<LongitudinalCommand> outcome = SafeBrainScopeRunner.StepSnapshotSafe(
                scope,
                snapshot,
                fallbackResult: LongitudinalCommand.Stop(),
                knowledgeVersion: expectedKnowledgeVersion,
                sealSnapshotAfterStep: true);

            Assert.IsTrue(outcome.Succeeded);
            Assert.IsTrue(outcome.WasSkippedBySelector, "Null selector return must flag WasSkippedBySelector == true.");
            Assert.IsTrue(outcome.UsedFallback);
            Assert.AreEqual(LongitudinalControlMode.Stop, outcome.EffectiveResult.Mode);
            Assert.AreEqual(expectedKnowledgeVersion, outcome.PreservedKnowledgeVersion,
                "SafeBrainScopeRunner must preserve KnowledgeVersion even when upstream BrainReport nulls it on skip.");
            Assert.IsTrue(snapshot.IsSealed, "TrafficWorldSnapshot must be sealed after StepSnapshotSafe completes.");

            // Direct read on sealed snapshot must throw InvalidOperationException (preventing leaked BrainContext reads)
            Assert.Throws<InvalidOperationException>(() => snapshot.Read(TrafficQueries.Ego));

            // Captured selector BrainContext must also throw InvalidOperationException
            Assert.IsNotNull(capturedSelectorContext);
            Assert.Throws<InvalidOperationException>(() => capturedSelectorContext.Read(TrafficQueries.Ego));
        }

        [Test]
        public void SafeBrainScopeRunner_OnException_IsolatesErrorAndUsesFallback()
        {
            var fakeProvider = new FakeObservationProvider { StepIndex = 1, SimulationTimeSec = 0.5 };

            // Case 1: Brain throws exception
            var brainErrorScope = new BrainScope<BrainContext, LongitudinalCommand>("test.brain_err");
            brainErrorScope.RegisterBrain("exploding", ctx => throw new InvalidOperationException("brain boom"));

            Exception reportedBrainEx = null;
            var snap1 = new TrafficWorldSnapshot("snap:err:1", 0, fakeProvider);

            SafeBrainStepOutcome<LongitudinalCommand> outcome1 = SafeBrainScopeRunner.StepSnapshotSafe(
                brainErrorScope,
                snap1,
                fallbackResult: LongitudinalCommand.Stop(),
                knowledgeVersion: 7L,
                onError: ex => reportedBrainEx = ex,
                sealSnapshotAfterStep: true);

            Assert.IsFalse(outcome1.Succeeded);
            Assert.IsTrue(outcome1.UsedFallback);
            Assert.IsFalse(outcome1.WasSkippedBySelector);
            Assert.AreEqual(LongitudinalControlMode.Stop, outcome1.EffectiveResult.Mode);
            Assert.AreEqual(7L, outcome1.PreservedKnowledgeVersion);
            Assert.IsNotNull(outcome1.Exception);
            Assert.AreSame(outcome1.Exception, reportedBrainEx);
            StringAssert.Contains("brain boom", outcome1.Exception.Message);
            Assert.IsTrue(snap1.IsSealed);

            // Case 2: Selector throws exception
            var selErrorScope = new BrainScope<BrainContext, LongitudinalCommand>("test.sel_err");
            selErrorScope.RegisterBrain("ok", ctx => LongitudinalCommand.Cruise(8f));
            selErrorScope.RegisterSelector((ctx, ids) => throw new ArgumentException("selector boom"));

            Exception reportedSelEx = null;
            var snap2 = new TrafficWorldSnapshot("snap:err:2", 0, fakeProvider);

            SafeBrainStepOutcome<LongitudinalCommand> outcome2 = SafeBrainScopeRunner.StepSnapshotSafe(
                selErrorScope,
                snap2,
                fallbackResult: LongitudinalCommand.Default,
                knowledgeVersion: 9L,
                onError: ex => reportedSelEx = ex,
                sealSnapshotAfterStep: true);

            Assert.IsFalse(outcome2.Succeeded);
            Assert.IsTrue(outcome2.UsedFallback);
            Assert.AreEqual(LongitudinalControlMode.UseDefault, outcome2.EffectiveResult.Mode);
            Assert.IsNotNull(reportedSelEx);
            StringAssert.Contains("selector boom", reportedSelEx.Message);
            Assert.IsTrue(snap2.IsSealed);
        }

        [Test]
        public void BrainRuntimeExtensions_TryGetScopeAndHasScope_HandlesMissingScopesSafely()
        {
            // Null runtime safety
            BrainRuntime nullRuntime = null;
            Assert.IsFalse(nullRuntime.HasScope<BrainContext, LongitudinalCommand>("any"));
            Assert.IsFalse(nullRuntime.TryGetScope<BrainContext, LongitudinalCommand>("any", out var nullScope));
            Assert.IsNull(nullScope);

            var go = new GameObject("TestBrainRuntimeExtensions");
            try
            {
                BrainRuntime runtime = go.AddComponent<BrainRuntime>();

                // Missing / whitespace IDs do not throw
                Assert.IsFalse(runtime.HasScope<BrainContext, LongitudinalCommand>("missing.scope"));
                Assert.IsFalse(runtime.HasScope<BrainContext, LongitudinalCommand>(""));
                Assert.IsFalse(runtime.TryGetScope<BrainContext, LongitudinalCommand>("missing.scope", out var missing));
                Assert.IsNull(missing);

                // GetOrCreateScope creates once and returns same instance on second call
                BrainScope<BrainContext, LongitudinalCommand> created =
                    runtime.GetOrCreateScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal);
                Assert.IsNotNull(created);
                Assert.IsTrue(runtime.HasScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal));

                Assert.IsTrue(runtime.TryGetScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal, out var fetched));
                Assert.AreSame(created, fetched);

                BrainScope<BrainContext, LongitudinalCommand> second =
                    runtime.GetOrCreateScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal);
                Assert.AreSame(created, second);

                // Mismatched generic signature returns false cleanly without throwing
                Assert.IsFalse(runtime.HasScope<BrainContext, LateralCommand>(TrafficScopeIds.Longitudinal));
                Assert.IsFalse(runtime.TryGetScope<BrainContext, LateralCommand>(TrafficScopeIds.Longitudinal, out var wrongTyped));
                Assert.IsNull(wrongTyped);

                // GetOrCreateScope with mismatched generic signature throws InvalidOperationException
                Assert.Throws<InvalidOperationException>(() =>
                    runtime.GetOrCreateScope<BrainContext, LateralCommand>(TrafficScopeIds.Longitudinal));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void KnowledgeVersionBridge_ParsesMemoryAndHashesSha256Deterministically()
        {
            // 1. Direct string parsing & deterministic hashing
            Assert.AreEqual(0L, KnowledgeVersionBridge.ParseOrHashVersion(null));
            Assert.AreEqual(0L, KnowledgeVersionBridge.ParseOrHashVersion("   "));
            Assert.AreEqual(0L, KnowledgeVersionBridge.ParseOrHashVersion("memory:0"));
            Assert.AreEqual(42L, KnowledgeVersionBridge.ParseOrHashVersion("memory:42"));
            Assert.IsNull(KnowledgeVersionBridge.ParseOrHashNullable(""));
            Assert.AreEqual(42L, KnowledgeVersionBridge.ParseOrHashNullable("memory:42"));

            long hashA1 = KnowledgeVersionBridge.ParseOrHashVersion("sha256:0123456789abcdef");
            long hashA2 = KnowledgeVersionBridge.ParseOrHashVersion("sha256:0123456789abcdef");
            long hashB = KnowledgeVersionBridge.ParseOrHashVersion("sha256:fedcba9876543210");
            Assert.Greater(hashA1, 0L);
            Assert.AreEqual(hashA1, hashA2, "SHA-256 version string must hash deterministically.");
            Assert.AreNotEqual(hashA1, hashB, "Distinct SHA-256 strings must hash to distinct numeric versions.");

            // 2. KnowledgeStore<T> wrapper ("memory:N")
            var store = new KnowledgeStore<string>("initial", initialVersion: 5L);
            var memBridge = new KnowledgeVersionBridge<string>(store);
            Assert.AreEqual("memory:5", memBridge.CurrentVersionString);
            Assert.AreEqual(5L, memBridge.CurrentNumericVersion);
            Assert.AreEqual(5L, memBridge.GetNullableNumericVersion());
            Assert.AreEqual("initial", memBridge.CurrentValue);

            memBridge.Replace("updated");
            Assert.AreEqual("memory:6", memBridge.CurrentVersionString);
            Assert.AreEqual(6L, memBridge.CurrentNumericVersion);
            Assert.AreEqual("updated", memBridge.CurrentValue);

            // 3. FileKnowledgeSource<T> wrapper ("sha256:...")
            string tempFile = Path.Combine(Path.GetTempPath(), "traffic-kv-bridge-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var utf8NoBom = new UTF8Encoding(false);
                File.WriteAllText(tempFile, "policy-v1", utf8NoBom);
                var fileSource = new FileKnowledgeSource<string>(
                    tempFile,
                    bytes => utf8NoBom.GetString(bytes.ToArray()));

                var fileBridge = new KnowledgeVersionBridge<string>(fileSource, readImmediately: true);
                Assert.AreEqual("policy-v1", fileBridge.CurrentValue);
                StringAssert.StartsWith("sha256:", fileBridge.CurrentVersionString);
                long v1Numeric = fileBridge.CurrentNumericVersion;
                Assert.Greater(v1Numeric, 0L);
                Assert.AreEqual(KnowledgeVersionBridge.ParseOrHashVersion(fileBridge.CurrentVersionString), v1Numeric);

                // Re-reading unchanged content produces identical numeric version
                fileBridge.Refresh();
                Assert.AreEqual(v1Numeric, fileBridge.CurrentNumericVersion);

                // Updating file content changes SHA-256 and numeric version deterministically
                File.WriteAllText(tempFile, "policy-v2", utf8NoBom);
                fileBridge.Refresh();
                Assert.AreEqual("policy-v2", fileBridge.CurrentValue);
                Assert.AreNotEqual(v1Numeric, fileBridge.CurrentNumericVersion);
                Assert.Greater(fileBridge.CurrentNumericVersion, 0L);

                // Replace is not permitted on read-only FileKnowledgeSource
                Assert.Throws<InvalidOperationException>(() => fileBridge.Replace("illegal"));
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }

        [Test]
        public void HysteresisBrainSelectorBase_PreventsChatteringWithinDwellWindow_AndAllowsUrgentBypass()
        {
            double fakeTime = 0.0;
            uint tripId = 1u;

            var fakeProvider = new FakeObservationProvider();
            void UpdateEgo(uint currentTrip)
            {
                fakeProvider.SimulationTimeSec = fakeTime;
                fakeProvider.Ego = new EgoObservation(
                    vehicleId: 7, tripId: currentTrip, vehicleType: VehicleType.Car,
                    position: Vector3.zero, forward: Vector3.forward, velocity: Vector3.zero,
                    speed: 10f, acceleration: 0f, length: 4.4f, width: 1.9f, radius: 2.2f,
                    maxSpeedMps: 15f, desiredSpeedMps: 12f, lateralOffset: 0f, subLaneIndex: 0,
                    transitState: VehicleTransitState.Cruising, waitTimer: 0f, blockTimer: 0f);
            }

            var selector = new ControllableHysteresisSelector
            {
                MinDwellSeconds = 2.0f,
                TimeProvider = () => fakeTime
            };

            var scope = new BrainScope<BrainContext, LongitudinalCommand>("test.hysteresis");
            scope.RegisterBrain("a", ctx => LongitudinalCommand.Cruise(8f));
            scope.RegisterBrain("b", ctx => LongitudinalCommand.Cruise(12f));
            scope.RegisterBrain("urgent", ctx => LongitudinalCommand.Stop());
            scope.RegisterSelector(selector.Select);

            string RunAt(double t, string desired, bool urgent, uint currentTrip)
            {
                fakeTime = t;
                selector.DesiredBrainId = desired;
                selector.NextIsUrgent = urgent;
                UpdateEgo(currentTrip);
                var snap = new TrafficWorldSnapshot($"snap:{t:F2}:{currentTrip}", 7, fakeProvider);
                SafeBrainStepOutcome<LongitudinalCommand> res = SafeBrainScopeRunner.StepSnapshotSafe(
                    scope, snap, LongitudinalCommand.Default);
                Assert.IsTrue(res.Succeeded);
                return res.BrainId;
            }

            // Initial selection at t=0.0 picks "a"
            Assert.AreEqual("a", RunAt(0.0, "a", urgent: false, tripId));

            // Within 2.0s dwell window, non-urgent requests to switch to "b" are suppressed
            Assert.AreEqual("a", RunAt(0.5, "b", urgent: false, tripId),
                "Hysteresis must prevent switching within minDwellSeconds.");
            Assert.AreEqual("a", RunAt(1.9, "b", urgent: false, tripId),
                "Hysteresis must continue holding current brain until dwell window expires.");

            // Once elapsed >= 2.0s, non-urgent switch to "b" succeeds
            Assert.AreEqual("b", RunAt(2.1, "b", urgent: false, tripId),
                "Non-urgent switch must be allowed after minDwellSeconds has elapsed.");

            // Immediately after switching to "b", an urgent safety event bypasses dwell window
            Assert.AreEqual("urgent", RunAt(2.2, "urgent", urgent: true, tripId),
                "Urgent flag must immediately bypass minDwellSeconds.");

            // New TripId (recycled vehicle slot) resets dwell tracking and selects immediately
            Assert.AreEqual("a", RunAt(2.3, "a", urgent: false, currentTrip: 2u),
                "Changing TripId must reset dwell history for the recycled vehicle slot.");
        }

        [Test]
        public void BrainDecisionTelemetry_AggregatesCountsReadsErrorsAndLatency()
        {
            var fakeProvider = new FakeObservationProvider
            {
                StepIndex = 1,
                SimulationTimeSec = 0.1,
                Ego = new EgoObservation(
                    vehicleId: 1, tripId: 1u, vehicleType: VehicleType.Car,
                    position: Vector3.zero, forward: Vector3.forward, velocity: Vector3.zero,
                    speed: 6f, acceleration: 0f, length: 4.4f, width: 1.9f, radius: 2.2f,
                    maxSpeedMps: 14f, desiredSpeedMps: 12f, lateralOffset: 0f, subLaneIndex: 0,
                    transitState: VehicleTransitState.Cruising, waitTimer: 0f, blockTimer: 0f)
            };

            var telemetry = new BrainDecisionTelemetry();

            // 1. Successful longitudinal step reading Ego (selector) and Leader (brain)
            var longScope = new BrainScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal);
            longScope.RegisterBrain("cautious", ctx =>
            {
                ctx.Read(TrafficQueries.Leader);
                return LongitudinalCommand.Cruise(6f);
            });
            longScope.RegisterSelector((ctx, ids) =>
            {
                ctx.Read(TrafficQueries.Ego);
                return "cautious";
            });
            var out1 = SafeBrainScopeRunner.StepSnapshotSafe(
                longScope, new TrafficWorldSnapshot("t1", 1, fakeProvider), LongitudinalCommand.Default);
            telemetry.Record(out1);

            // 2. Skipped lateral step (null selector) reading Lane
            var latScope = new BrainScope<BrainContext, LateralCommand>(TrafficScopeIds.Lateral);
            latScope.RegisterBrain("keep", ctx => LateralCommand.KeepLane());
            latScope.RegisterSelector((ctx, ids) =>
            {
                ctx.Read(TrafficQueries.Lane);
                return null;
            });
            var out2 = SafeBrainScopeRunner.StepSnapshotSafe(
                latScope, new TrafficWorldSnapshot("t2", 1, fakeProvider), LateralCommand.Default);
            telemetry.Record(out2);

            // 3. Failing routing step (exception)
            var routeScope = new BrainScope<BrainContext, RoutingCommand>(TrafficScopeIds.Routing);
            routeScope.RegisterBrain("boom", ctx => throw new InvalidOperationException("route error"));
            var out3 = SafeBrainScopeRunner.StepSnapshotSafe(
                routeScope, new TrafficWorldSnapshot("t3", 1, fakeProvider), RoutingCommand.Default);
            telemetry.Record(out3);

            Assert.AreEqual(3L, telemetry.TotalSteps);
            Assert.AreEqual(1L, telemetry.TotalErrors);
            Assert.AreEqual(2L, telemetry.TotalFallbacks);
            Assert.AreEqual(1L, telemetry.TotalSkips);
            Assert.GreaterOrEqual(telemetry.TotalLatencyMs, 0.0);
            Assert.GreaterOrEqual(telemetry.MaxLatencyMs, 0.0);
            Assert.GreaterOrEqual(telemetry.MeanLatencyMs, 0.0);
            Assert.GreaterOrEqual(telemetry.MaxLatencyMs + 1e-9, telemetry.MeanLatencyMs);

            Assert.AreEqual(1L, telemetry.GetBrainSelectionCount("cautious"));
            Assert.AreEqual(1L, telemetry.GetQueryReadCount(TrafficQueries.Ego.Id));
            Assert.AreEqual(1L, telemetry.GetQueryReadCount(TrafficQueries.Leader.Id));
            Assert.AreEqual(1L, telemetry.GetQueryReadCount(TrafficQueries.Lane.Id));
            Assert.AreEqual(1L, telemetry.SelectorQueryReadCounts[TrafficQueries.Ego.Id]);
            Assert.AreEqual(1L, telemetry.BrainQueryReadCounts[TrafficQueries.Leader.Id]);

            IReadOnlyDictionary<string, ScopeTelemetrySnapshot> scopes = telemetry.ScopeStats;
            Assert.AreEqual(3, scopes.Count);
            Assert.AreEqual(1L, scopes[TrafficScopeIds.Longitudinal].TotalSteps);
            Assert.AreEqual(0L, scopes[TrafficScopeIds.Longitudinal].ErrorCount);
            Assert.AreEqual(1L, scopes[TrafficScopeIds.Lateral].SkipCount);
            Assert.AreEqual(1L, scopes[TrafficScopeIds.Routing].ErrorCount);

            string summary = telemetry.BuildSummaryString();
            StringAssert.Contains("Steps=3", summary);
            StringAssert.Contains("Errors=1", summary);
            StringAssert.Contains("Skips=1", summary);

            telemetry.Reset();
            Assert.AreEqual(0L, telemetry.TotalSteps);
            Assert.AreEqual(0L, telemetry.TotalErrors);
            Assert.AreEqual(0L, telemetry.TotalFallbacks);
            Assert.AreEqual(0L, telemetry.TotalSkips);
            Assert.AreEqual(0, telemetry.ScopeStats.Count);
        }

        [Test]
        public void OsmRoadNetworkMapAdapter_ConvertsCanonicalRoadNetworkLosslessly()
        {
            var net = new RoadNetworkData();
            net.Metadata.OriginLatitude = 21.028511;
            net.Metadata.OriginLongitude = 105.854444;
            net.Metadata.OriginElevation = 12.5;
            net.Metadata.RadiusMeters = 250f;
            net.Metadata.ScaleCorrection = 1.02f;
            net.Metadata.BoundingBoxLocal = new Bounds(new Vector3(10f, 0f, -5f), new Vector3(200f, 4f, 180f));

            var seg1 = new CanonicalRoadSegment
            {
                SegmentId = 10,
                OsmWayId = 1001UL,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = 1,
                BackwardLaneCount = 0,
                TotalWidth = 3.5f,
                SpeedLimitMps = 13.9f,
                IsBridge = false,
                IsRoundabout = false,
                Layer = 0,
                PolylineLocal = new[] { new Vector3(-50f, 0f, 0f), new Vector3(-6f, 0f, 0f) }
            };
            var seg2 = new CanonicalRoadSegment
            {
                SegmentId = 20,
                OsmWayId = 1002UL,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalWidth = 6.0f,
                SpeedLimitMps = 8.3f,
                IsBridge = true,
                IsRoundabout = true,
                Layer = 1,
                PolylineLocal = new[] { new Vector3(6f, 0f, 0f), new Vector3(60f, 0f, 0f) }
            };
            net.Segments.Add(seg1);
            net.Segments.Add(seg2);

            var laneIn = new CanonicalLane
            {
                LaneId = "L_10_fwd_0",
                ParentSegmentId = 10,
                OsmWayId = 1001UL,
                RelativeLaneIndex = 0,
                TravelDirection = 1,
                Width = 3.5f,
                SpeedLimitMps = 13.9f,
                TurnMask = TurnDirection.Straight | TurnDirection.Right,
                Centerline = new[] { new Vector3(-50f, 0f, 0f), new Vector3(-28f, 0f, 0f), new Vector3(-6f, 0f, 0f) },
                Length = 44f,
                SuccessorLaneIds = new List<string> { "L_20_fwd_0" },
                PredecessorLaneIds = new List<string>()
            };
            var laneOut = new CanonicalLane
            {
                LaneId = "L_20_fwd_0",
                ParentSegmentId = 20,
                OsmWayId = 1002UL,
                RelativeLaneIndex = 0,
                TravelDirection = 1,
                Width = 3.0f,
                SpeedLimitMps = 8.3f,
                TurnMask = TurnDirection.All,
                Centerline = new[] { new Vector3(6f, 0f, 0f), new Vector3(33f, 0f, 0f), new Vector3(60f, 0f, 0f) },
                Length = 54f,
                SuccessorLaneIds = new List<string>(),
                PredecessorLaneIds = new List<string> { "L_10_fwd_0" }
            };
            net.Lanes.Add(laneIn);
            net.Lanes.Add(laneOut);

            var curve = new[]
            {
                new Vector3(-6f, 0f, 0f),
                new Vector3(0f, 0f, 0f),
                new Vector3(6f, 0f, 0f)
            };
            var junc = new CanonicalJunction
            {
                JunctionId = 77UL,
                OsmNodeId = 50077UL,
                Position = Vector3.zero,
                Layer = 0,
                ControlType = TrafficControlType.TrafficSignal,
                SignalCycleTime = 45f,
                IncomingLaneIds = new List<string> { "L_10_fwd_0" },
                OutgoingLaneIds = new List<string> { "L_20_fwd_0" },
                TurnConnections = new List<LaneTurnConnection>
                {
                    new LaneTurnConnection
                    {
                        ConnectionId = LaneTurnConnection.GenerateId("L_10_fwd_0", "L_20_fwd_0"),
                        FromLaneId = "L_10_fwd_0",
                        ToLaneId = "L_20_fwd_0",
                        TurnType = TurnDirection.Straight,
                        CurveGeometry = curve,
                        Length = 12f
                    }
                }
            };
            net.Junctions.Add(junc);

            net.Restrictions.Add(new TurnRestriction
            {
                RelationId = 9001UL,
                FromWayId = 1001UL,
                ViaNodeId = 50077UL,
                ToWayId = 1099UL,
                RestrictionType = RestrictionType.NoLeftTurn,
                IsBanned = true
            });

            // Convert both via static helper and ITrafficMapSource interface
            ITrafficMapSource adapter = new OsmRoadNetworkMapAdapter(net);
            TrafficMapDescriptor desc = adapter.BuildMapDescriptor();

            // Metadata
            Assert.AreEqual(21.028511, desc.Metadata.OriginLatitude, 1e-6);
            Assert.AreEqual(105.854444, desc.Metadata.OriginLongitude, 1e-6);
            Assert.AreEqual(12.5, desc.Metadata.OriginElevation, 1e-6);
            Assert.AreEqual(250f, desc.Metadata.RadiusMeters, 1e-4f);
            Assert.AreEqual(1.02f, desc.Metadata.ScaleCorrection, 1e-4f);
            Assert.AreEqual(net.Metadata.BoundingBoxLocal, desc.Metadata.BoundingBoxLocal);

            // Segments
            Assert.AreEqual(2, desc.Segments.Count);
            Assert.IsTrue(desc.TryGetSegment(10, out TrafficSegmentDescriptor dSeg1));
            Assert.AreEqual(TrafficRoadClass.Primary, dSeg1.RoadClass);
            Assert.IsTrue(dSeg1.IsOneway);
            Assert.IsTrue(desc.TryGetSegment(20, out TrafficSegmentDescriptor dSeg2));
            Assert.AreEqual(TrafficRoadClass.Service, dSeg2.RoadClass);
            Assert.IsFalse(dSeg2.IsOneway);
            Assert.IsTrue(dSeg2.IsBridge);
            Assert.IsTrue(dSeg2.IsRoundabout);
            Assert.AreEqual((sbyte)1, dSeg2.Layer);

            // Lanes
            Assert.AreEqual(2, desc.Lanes.Count);
            Assert.IsTrue(desc.TryGetLane("L_10_fwd_0", out TrafficLaneDescriptor dLaneIn));
            Assert.AreEqual(1001UL, dLaneIn.OsmWayId);
            Assert.AreEqual(3.5f, dLaneIn.Width, 1e-4f);
            Assert.AreEqual(13.9f, dLaneIn.SpeedLimitMps, 1e-4f);
            Assert.AreEqual((uint)(TurnDirection.Straight | TurnDirection.Right), dLaneIn.AllowedTurnMask);
            Assert.AreEqual(3, dLaneIn.CenterlinePoints.Count);
            Assert.IsTrue(dLaneIn.IsBoundaryEntry);
            Assert.IsFalse(dLaneIn.IsBoundaryExit);
            Assert.IsFalse(dLaneIn.IsMinorService);
            CollectionAssert.AreEqual(new[] { "L_20_fwd_0" }, dLaneIn.SuccessorLaneIds);

            Assert.IsTrue(desc.TryGetLane("L_20_fwd_0", out TrafficLaneDescriptor dLaneOut));
            Assert.IsTrue(dLaneOut.IsBoundaryExit);
            Assert.IsTrue(dLaneOut.IsMinorService);
            Assert.IsTrue(dLaneOut.IsRoundabout);
            Assert.AreEqual((sbyte)1, dLaneOut.Layer);

            // Junctions & TurnConnections
            Assert.AreEqual(1, desc.Junctions.Count);
            Assert.IsTrue(desc.TryGetJunction(77UL, out TrafficJunctionDescriptor dJunc));
            Assert.AreEqual(50077UL, dJunc.OsmNodeId);
            Assert.AreEqual(TrafficControlKind.TrafficSignal, dJunc.ControlKind);
            Assert.AreEqual(45f, dJunc.SignalCycleTime, 1e-4f);
            Assert.AreEqual(1, dJunc.TurnConnections.Count);
            Assert.AreEqual(TrafficTurnDirection.Straight, dJunc.TurnConnections[0].TurnDirection);
            Assert.AreEqual(3, dJunc.TurnConnections[0].CurvePoints.Count);

            // Restrictions
            Assert.AreEqual(1, desc.Restrictions.Count);
            TrafficTurnRestrictionDescriptor dRestr = desc.Restrictions[0];
            Assert.AreEqual(9001UL, dRestr.RestrictionId);
            Assert.AreEqual(1001UL, dRestr.FromOsmWayId);
            Assert.AreEqual(1099UL, dRestr.ToOsmWayId);
            Assert.AreEqual(50077UL, dRestr.ViaOsmNodeId);
            Assert.AreEqual(77UL, dRestr.ViaJunctionId);
            Assert.IsTrue(dRestr.IsProhibitory);
            Assert.IsFalse(dRestr.IsMandatory);

            // Verify converted descriptor compiles cleanly into unmanaged TrafficGraphData
            using (TrafficGraphData graph = TrafficGraphBuilder.Build(desc, Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated);
                Assert.AreEqual(2, graph.Lanes.Length);
                Assert.AreEqual(1, graph.SignaledJunctionCount);
            }
        }

        [Test]
        public void OsmRoadNetworkMapAdapter_ExcludesFootways_AndDemoCurvesAreMonotonicWithoutCrossLaneJumps()
        {
            // (a) Explicit non-vehicular RoadClass -> TrafficRoadClass mapping
            Assert.AreEqual(TrafficRoadClass.Footway, OsmRoadNetworkMapAdapter.MapRoadClass(RoadClass.Footway));
            Assert.AreEqual(TrafficRoadClass.Pedestrian, OsmRoadNetworkMapAdapter.MapRoadClass(RoadClass.Pedestrian));
            Assert.AreEqual(TrafficRoadClass.Cycleway, OsmRoadNetworkMapAdapter.MapRoadClass(RoadClass.Cycleway));

            // (b) Validate real DemoRoadNetwork.asset if present in project
            RoadNetworkAsset demoAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(
                "Assets/Project/Scenes/DemoRoadNetwork.asset");
            if (demoAsset == null || demoAsset.Data == null)
            {
                Assert.Inconclusive("DemoRoadNetwork.asset not found; verified RoadClass mappings.");
                return;
            }

            TrafficMapDescriptor desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(demoAsset.Data);
            Assert.IsNotNull(desc);

            using (TrafficGraphData graph = TrafficGraphBuilder.Build(desc, Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated);
                Assert.Greater(graph.Transitions.Length, 0);

                // 1. Every transition curve must be monotonic without backwards hairpin loops (dot >= -0.05)
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    int start = tr.CurvePointStart;
                    int count = tr.CurvePointCount;
                    Assert.GreaterOrEqual(count, 2, $"Transition {t} must have at least 2 curve points.");

                    float3 prevDir = float3.zero;
                    bool hasPrev = false;
                    for (int k = 1; k < count; k++)
                    {
                        float3 d = graph.TransitionCurvePoints[start + k] - graph.TransitionCurvePoints[start + k - 1];
                        d.y = 0f;
                        float lenSq = math.lengthsq(d);
                        if (lenSq < 1e-4f) continue;

                        float3 dir = d * math.rsqrt(lenSq);
                        if (hasPrev)
                        {
                            float dot = math.dot(prevDir, dir);
                            Assert.GreaterOrEqual(dot, -0.05f,
                                $"Transition {t} (lane {tr.FromLaneIndex}->{tr.ToLaneIndex}) has a backwards hairpin loop: dot={dot:F3}");
                        }
                        prevDir = dir;
                        hasPrev = true;
                    }
                }

                // 2. Zero Footway/Pedestrian/Cycleway lanes in DrivableLanes, and AllowedVehicleMask == 0
                var nonVehicularIndices = new HashSet<int>();
                for (int i = 0; i < desc.Lanes.Count; i++)
                {
                    TrafficLaneDescriptor l = desc.Lanes[i];
                    if (l != null &&
                        desc.TryGetSegment(l.ParentSegmentId, out TrafficSegmentDescriptor seg) &&
                        seg != null &&
                        TrafficGraphBuilder.IsNonVehicularRoadClass(seg.RoadClass))
                    {
                        nonVehicularIndices.Add(i);
                        Assert.AreEqual((byte)VehicleTypeMask.None, graph.Lanes[i].AllowedVehicleMask,
                            $"Non-vehicular lane '{l.LaneId}' ({seg.RoadClass}) must have AllowedVehicleMask == 0.");
                        Assert.AreEqual(0, graph.Lanes[i].TransitionCount,
                            $"Non-vehicular lane '{l.LaneId}' ({seg.RoadClass}) must emit 0 transitions.");
                    }
                }

                for (int i = 0; i < graph.DrivableLanes.Length; i++)
                {
                    int laneIdx = graph.DrivableLanes[i];
                    Assert.IsFalse(nonVehicularIndices.Contains(laneIdx),
                        $"Non-vehicular lane index {laneIdx} must never appear in DrivableLanes.");
                }

                // 3. Reconstruct left-to-right lane rank & group count from AdjacentLeft/AdjacentRight chains
                int laneCount = graph.Lanes.Length;
                var laneRank = new int[laneCount];
                var laneGroupCount = new int[laneCount];
                for (int i = 0; i < laneCount; i++)
                {
                    int rank = 0;
                    int cur = graph.Lanes[i].AdjacentLeftLaneIndex;
                    int guard = 0;
                    while (cur >= 0 && cur < laneCount && guard < 32)
                    {
                        rank++;
                        cur = graph.Lanes[cur].AdjacentLeftLaneIndex;
                        guard++;
                    }

                    int rightCount = 0;
                    cur = graph.Lanes[i].AdjacentRightLaneIndex;
                    guard = 0;
                    while (cur >= 0 && cur < laneCount && guard < 32)
                    {
                        rightCount++;
                        cur = graph.Lanes[cur].AdjacentRightLaneIndex;
                        guard++;
                    }

                    laneRank[i] = rank;
                    laneGroupCount[i] = rank + 1 + rightCount;
                }

                // Verify no Straight transition between two 3+-lane segments jumps >= 2 lanes laterally
                // unless dead-end fallback was required (TransitionCount == 1)
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    if (tr.TurnType != (byte)TurnKind.Straight) continue;

                    int srcCount = laneGroupCount[tr.FromLaneIndex];
                    int dstCount = laneGroupCount[tr.ToLaneIndex];
                    if (srcCount < 3 || dstCount < 3) continue;

                    // Dead-end safety fallback emits a single transition when all aligned candidates were absent
                    if (graph.Lanes[tr.FromLaneIndex].TransitionCount <= 1) continue;

                    float expectedRank = (laneRank[tr.FromLaneIndex] / (float)(srcCount - 1)) * (dstCount - 1);
                    float delta = math.abs(laneRank[tr.ToLaneIndex] - expectedRank);
                    Assert.LessOrEqual(delta, 1.0f,
                        $"Straight transition {t} ({tr.FromLaneIndex}[rank {laneRank[tr.FromLaneIndex]}/{srcCount}] -> " +
                        $"{tr.ToLaneIndex}[rank {laneRank[tr.ToLaneIndex]}/{dstCount}]) jumped laterally by {delta:F2} lanes.");
                }
            }
        }

        [Test]
        public void NguyenTrai_RandomStart_PlacesFullFleetBeforeMovement()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/NguyenTrai200mRoadNetwork.asset");
            var cfg = TrafficConfig.Default;
            cfg.StrictBoundaryToBoundaryFlow = true;
            cfg.RandomizeInitialFleet = true;
            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data), 3000, 13.9f, cfg))
            {
                Assert.AreEqual(3000, engine.Metrics.ActiveVehicles);
                Assert.AreEqual(0f, engine.Metrics.SimulationTimeSec);
                var positions = new HashSet<float3>();
                var lanes = new HashSet<int>();
                for (int i = 0; i < 3000; i++)
                {
                    var k = engine.State.Kinematics[i];
                    var lane = engine.Graph.Lanes[k.LaneIndex];
                    Assert.AreEqual(0f, k.Speed);
                    Assert.AreEqual(1, engine.State.InstanceVisible[i]);
                    Assert.IsTrue(positions.Add(k.Position));
                    Assert.IsTrue(k.DistanceAlongLane > 0f && k.DistanceAlongLane < lane.Length);
                    Assert.AreNotEqual(0, lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(engine.State.Types[i]));
                    lanes.Add(k.LaneIndex);
                }
                Assert.Greater(lanes.Count, engine.Graph.BoundaryEntryLanes.Length);
                Debug.Log($"[RandomFleet] t=0: {positions.Count} vehicles on {lanes.Count} lanes, motorbikes={engine.Metrics.MotorbikeCount}, cars={engine.Metrics.CarCount}");
                for (int i = 0; i < 30; i++) engine.Step(1f / 30f);
                Assert.Greater(engine.Metrics.AverageSpeedKmh, 0f);
                engine.RespawnAll();
                Assert.AreEqual(3000, engine.Metrics.ActiveVehicles);
                Assert.AreEqual(0f, engine.Metrics.AverageSpeedKmh);
            }
        }

        [TestCase(400, 800)]
        [TestCase(200, 3000)]
        public void NguyenTrai_StrictOuterRimBoundaryFlow_HasZeroInteriorSpawnsOrDespawns(int radius, int target)
        {
            string assetPath = $"Assets/Project/Scenes/NguyenTrai{radius}mRoadNetwork.asset";
            var networkAsset = UnityEditor.AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(assetPath);
            Assert.IsNotNull(networkAsset, $"Expected {assetPath} to exist.");
            Assert.IsNotNull(networkAsset.Data, "RoadNetworkData must not be null.");
            Assert.AreEqual((float)radius, networkAsset.Data.Metadata.RadiusMeters, 1.0f, "Expected correct radius for Nguyễn Trãi map.");

            TrafficMapDescriptor desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(networkAsset.Data);
            var cfg = TrafficConfig.Default;
            cfg.StrictBoundaryToBoundaryFlow = true;

            float minOuterRimDist = radius * 0.80f;

            using (var engine = new TrafficSimulationEngine(desc, target, 13.9f, cfg, initialCapacity: target + 256, spawnInitialFleet: true))
            {
                Assert.GreaterOrEqual(engine.State.Capacity, target);
                Assert.AreEqual(target, engine.TargetVehicleCount);
                Assert.Greater(engine.Graph.BoundaryEntryLanes.Length, 0, "Expected outer-rim BoundaryEntryLanes > 0.");
                Assert.Greater(engine.Graph.BoundaryExitLanes.Length, 0, "Expected outer-rim BoundaryExitLanes > 0.");

                var entrySet = new HashSet<int>();
                for (int i = 0; i < engine.Graph.BoundaryEntryLanes.Length; i++)
                {
                    int l = engine.Graph.BoundaryEntryLanes[i];
                    entrySet.Add(l);
                    float3 p = engine.Graph.Lanes[l].EntryPosition;
                    float dist = math.sqrt(p.x * p.x + p.z * p.z);
                    Assert.GreaterOrEqual(dist, minOuterRimDist,
                        $"BoundaryEntryLane {l} is inside the map at r={dist:F1}m (< {minOuterRimDist:F0}m).");
                }

                var exitSet = new HashSet<int>();
                for (int i = 0; i < engine.Graph.BoundaryExitLanes.Length; i++)
                {
                    int l = engine.Graph.BoundaryExitLanes[i];
                    exitSet.Add(l);
                    float3 p = engine.Graph.Lanes[l].ExitPosition;
                    float dist = math.sqrt(p.x * p.x + p.z * p.z);
                    Assert.GreaterOrEqual(dist, minOuterRimDist,
                        $"BoundaryExitLane {l} is inside the map at r={dist:F1}m (< {minOuterRimDist:F0}m).");
                }

                var provider = new BrainFrameworkDecisionProvider(
                    longitudinalScope: SampleTrafficBrainPresets.CreateDefaultLongitudinalScope(),
                    lateralScope: SampleTrafficBrainPresets.CreateDefaultLateralScope(),
                    routingScope: SampleTrafficBrainPresets.CreateDefaultRoutingScope(),
                    controlledVehicleTypes: VehicleTypeMask.All,
                    neighborScanRangeMeters: 25f);
                engine.SetDecisionProvider(provider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0.066f,
                    EnableStaggeredUpdates = true,
                    MaxControlledVehicles = int.MaxValue
                });

                int cap = engine.State.Capacity;
                var prevActive = new byte[cap];
                var prevTripId = new uint[cap];
                var prevLane = new int[cap];
                var originSegBySlot = new long[cap];

                int totalSpawns = 0;
                int interiorSpawns = 0;
                int totalDespawns = 0;
                int interiorDespawns = 0;
                int peakActive = 0;

                // Record initial wave
                for (int v = 0; v < cap; v++)
                {
                    if (engine.State.Active[v] != 0)
                    {
                        int laneIdx = engine.State.Kinematics[v].LaneIndex;
                        prevActive[v] = 1;
                        prevTripId[v] = engine.State.Behavior[v].TripId;
                        prevLane[v] = laneIdx;
                        originSegBySlot[v] = engine.Graph.Lanes[laneIdx].ParentSegmentId;
                        totalSpawns++;
                        if (!entrySet.Contains(laneIdx)) interiorSpawns++;
                    }
                }

                // Simulate 1200 steps @ 0.05s = 60s of urban traffic
                const int steps = 1200;
                for (int s = 0; s < steps; s++)
                {
                    engine.Step(0.05f);
                    if (engine.Metrics.ActiveVehicles > peakActive) peakActive = engine.Metrics.ActiveVehicles;

                    for (int v = 0; v < cap; v++)
                    {
                        byte act = engine.State.Active[v];
                        uint tid = act != 0 ? engine.State.Behavior[v].TripId : 0u;

                        if (prevActive[v] != 0 && (act == 0 || tid != prevTripId[v]))
                        {
                            // Vehicle despawned (completed trip)
                            totalDespawns++;
                            int lastLane = prevLane[v];
                            if (!exitSet.Contains(lastLane))
                            {
                                interiorDespawns++;
                            }
                        }

                        if (act != 0 && (prevActive[v] == 0 || tid != prevTripId[v]))
                        {
                            // Newly spawned vehicle
                            int spawnLane = engine.State.Kinematics[v].LaneIndex;
                            totalSpawns++;
                            originSegBySlot[v] = engine.Graph.Lanes[spawnLane].ParentSegmentId;
                            if (!entrySet.Contains(spawnLane))
                            {
                                interiorSpawns++;
                            }
                        }

                        prevActive[v] = act;
                        prevTripId[v] = tid;
                        prevLane[v] = act != 0 ? engine.State.Kinematics[v].LaneIndex : -1;
                    }
                }

                Debug.Log($"[NguyenTrai{radius}mVerify] Entries={engine.Graph.BoundaryEntryLanes.Length}, Exits={engine.Graph.BoundaryExitLanes.Length}, " +
                          $"PeakActive={peakActive}, FinalActive={engine.Metrics.ActiveVehicles}, TotalSpawns={totalSpawns}, InteriorSpawns={interiorSpawns}, " +
                          $"TotalDespawns={totalDespawns}, InteriorDespawns={interiorDespawns}, CompletedTrips={engine.Metrics.TotalCompletedTrips}, " +
                          $"MeanSpeedKmh={engine.Metrics.AverageSpeedKmh:F1}, LastStepMs={engine.Metrics.LastStepDurationMs:F2}, " +
                          $"BrainErrors={provider.Telemetry.TotalErrors}, BrainFallbacks={provider.Telemetry.TotalFallbacks}");

                Assert.AreEqual(0, interiorSpawns, "All vehicles must spawn strictly on outer-rim BoundaryEntryLanes.");
                Assert.AreEqual(0, interiorDespawns, "All vehicles must despawn strictly on outer-rim BoundaryExitLanes.");
                Assert.Greater(totalSpawns, 50, "Expected continuous outer-rim spawning.");
                Assert.Greater(engine.Metrics.TotalCompletedTrips, 0, "Expected vehicles to complete cross-map trips to another outer rim.");
                Assert.AreEqual(0L, provider.Telemetry.TotalErrors, "Expected 0 BrainFramework errors.");
                Assert.AreEqual(0L, provider.Telemetry.TotalFallbacks, "Expected 0 BrainFramework fallbacks.");
            }
        }
    }
}
