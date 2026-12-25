using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using BrainFrameWork;
using NUnit.Framework;
using Project.Runtime.Traffic;
using Project.Runtime.Traffic.BrainAdapter;
using Project.Runtime.Traffic.BrainAdapter.Meso;
using Project.Traffic.Framework;
using Project.Traffic.Framework.Meso;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Focused EditMode lifecycle tests for TrafficMesoHost:
    /// - Attach and automatic reinitialization when TrafficSimulationManager rebuilds its engine
    /// - Coexistence with an existing ITrafficDecisionProvider (no clearing or color side effects)
    /// - Live region observation data, lazy query caching, and snapshot sealing for optional BrainScope
    /// - Exception / null-selector / missing-BrainRuntime fallback without crashing simulation
    /// - Safe disable/teardown that never detaches an externally owned coordinator
    /// - Safe SetSimulationManager rebinding & unsubscription
    /// </summary>
    [TestFixture]
    public class TrafficMesoHostTests
    {
        private sealed class CountingDecisionProvider : ITrafficDecisionProvider
        {
            public int EvaluateCalls { get; private set; }
            public int CompletedSteps { get; private set; }

            public bool ShouldControlVehicle(int vehicleId, VehicleType type) => true;

            public VehicleDecisionSet EvaluateVehicle(int vehicleId, ITrafficObservationProvider observations)
            {
                EvaluateCalls++;
                return VehicleDecisionSet.Default;
            }

            public void OnStepCompleted(int stepIndex, double simTimeSec)
            {
                CompletedSteps++;
            }
        }

        private static TrafficSimulationManager CreateManager(GameObject go)
        {
            var mgr = go.AddComponent<TrafficSimulationManager>();
            mgr.AutoStart = false;
            mgr.RenderVehicles = false;
            mgr.ShowSignalBeacons = false;
            mgr.VehicleCount = 0;
            mgr.TargetSpeedMps = 13.9f;
            return mgr;
        }

        private static void CleanupGameObject(GameObject go)
        {
            if (go == null) return;
            var managers = go.GetComponents<TrafficSimulationManager>();
            for (int i = 0; i < managers.Length; i++)
            {
                if (managers[i] != null) managers[i].ClearSimulation();
            }
            UnityEngine.Object.DestroyImmediate(go);
        }

        [Test]
        public void BindAndReinitialize_RebuildsCoordinatorAndAttachesToNewEngine()
        {
            var go = new GameObject("TrafficMesoHost_ReinitTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.AutoBindOnEnable = true;
                host.UseBrainPolicyScope = false;

                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f)));
                host.BindToSimulation();

                Assert.IsTrue(host.IsBound, "Host should bind to the initialized engine.");
                Assert.IsNotNull(host.Coordinator);
                Assert.IsNotNull(host.RegionMap);
                Assert.GreaterOrEqual(host.RegionMap.RegionCount, 2, "Two-junction corridor should yield >= 2 regions.");
                Assert.AreSame(host.Coordinator, mgr.Engine.MesoCoordinator);

                VoronoiMesoCoordinator firstCoordinator = host.Coordinator;
                TrafficSimulationEngine firstEngine = mgr.Engine;

                mgr.StepOnce(1f / 30f);

                // Reinitialize manager with a different map layout; host must rebuild via OnSimulationInitialized.
                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.SharedLane(200f)));

                Assert.IsTrue(host.IsBound, "Host should re-bind automatically after reinitialization.");
                Assert.AreNotSame(firstEngine, mgr.Engine);
                Assert.AreNotSame(firstCoordinator, host.Coordinator, "Coordinator must be rebuilt for the new graph.");
                Assert.AreSame(host.Coordinator, mgr.Engine.MesoCoordinator);

                // Toggling enabled preserves binding while pausing coordinator emission.
                host.SetMesoEnabled(false);
                Assert.IsFalse(host.Coordinator.IsEnabled);
                Assert.IsTrue(host.IsBound);
                host.SetMesoEnabled(true);
                Assert.IsTrue(host.Coordinator.IsEnabled);

                host.ResetCoordinator();
                Assert.AreEqual(0, host.Telemetry.ActiveGoalCount);
            }
            finally
            {
                CleanupGameObject(go);
            }
        }

        [Test]
        public void CoexistsWithDecisionProvider_WithoutClearingOrInterfering()
        {
            var go = new GameObject("TrafficMesoHost_CoexistTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                TrafficMapDescriptor map = TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f));
                mgr.InitializeSimulation(map);

                var fakeProvider = new CountingDecisionProvider();
                mgr.AttachDecisionProvider(fakeProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = int.MaxValue
                });

                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.UseBrainPolicyScope = false;
                host.BindToSimulation();

                Assert.IsTrue(host.IsBound);
                Assert.AreSame(fakeProvider, mgr.AttachedDecisionProvider);
                Assert.AreSame(fakeProvider, mgr.Engine.DecisionProvider);
                Assert.AreSame(host.Coordinator, mgr.Engine.MesoCoordinator);
                Assert.IsFalse(mgr.ColorVehiclesByBrain, "TrafficMesoHost must never alter ColorVehiclesByBrain.");

                int v = mgr.Engine.SpawnVehicleManual(VehicleType.Car, 0, 10f, 8f, destinationLaneIndex: 0, computeAStarRoute: false);
                Assert.GreaterOrEqual(v, 0);

                mgr.StepOnce(1f / 30f);
                mgr.StepOnce(1f / 30f);

                Assert.Greater(fakeProvider.EvaluateCalls, 0, "DecisionProvider must keep evaluating alongside meso.");
                Assert.GreaterOrEqual(fakeProvider.CompletedSteps, 2);

                host.UnbindFromSimulation();

                Assert.IsFalse(host.IsBound);
                Assert.IsNull(mgr.Engine.MesoCoordinator);
                Assert.AreSame(fakeProvider, mgr.AttachedDecisionProvider, "Unbinding meso must keep DecisionProvider attached.");
                Assert.AreSame(fakeProvider, mgr.Engine.DecisionProvider);
                Assert.IsFalse(mgr.ColorVehiclesByBrain);
            }
            finally
            {
                CleanupGameObject(go);
            }
        }

        [Test]
        public void BrainPolicyScope_ReceivesLiveRegionData_LazyCachesAndSealsSnapshot()
        {
            var go = new GameObject("TrafficMesoHost_LiveScopeTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                    TwoJunctionCorridorOptions.DedicatedBay(200f));
                mgr.InitializeSimulation(corridor.Map);

                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.UseBrainPolicyScope = false;
                host.BindToSimulation();

                // Spawn a vehicle on a drivable lane so live movement stats exist in the coordinator.
                int entryLane = mgr.Engine.Graph.DrivableLanes.Length > 0 ? mgr.Engine.Graph.DrivableLanes[0] : 0;
                mgr.Engine.SpawnVehicleManual(VehicleType.Car, entryLane, 10f, 6f, destinationLaneIndex: entryLane, computeAStarRoute: false);
                mgr.StepOnce(1f / 30f);

                int maxSeenMovements = 0;
                bool sawSignalSummary = false;

                var scope = new BrainScope<BrainContext, MesoRegionPolicyOutput>(MesoScopeIds.RegionPolicy);
                scope.RegisterBrain("live_reader", ctx =>
                {
                    IReadOnlyList<MovementFlowStats> movements = ctx.Read(MesoQueries.MovementFlowStats);
                    if (movements != null && movements.Count > maxSeenMovements)
                        maxSeenMovements = movements.Count;

                    MesoQueueTrendSummary trendFirst = ctx.Read(MesoQueries.QueueTrend);
                    MesoQueueTrendSummary trendSecond = ctx.Read(MesoQueries.QueueTrend);
                    MesoRegionSignalSummary sig = ctx.Read(MesoQueries.SignalState);
                    sawSignalSummary = sig.HasGreenMovement || sig.HasRedMovement || sig.YellowMovementCount > 0;

                    float pacing = trendFirst.IsAnyQueueGrowing || trendSecond.IsCongested ? 0.8f : 1.0f;
                    return new MesoRegionPolicyOutput(true, true, pacing, 0.25f);
                });

                host.SetRegionPolicyScope(scope);
                mgr.StepOnce(1f / 30f);

                Assert.IsNotNull(host.BrainAdapter);
                Assert.GreaterOrEqual(host.BrainAdapter.TotalEvaluations, host.RegionMap.RegionCount);
                Assert.AreEqual(0L, host.BrainAdapter.TotalErrors);
                Assert.Greater(maxSeenMovements, 0, "BrainScope should receive live MovementFlowStats from MesoFlowTracker.");
                Assert.IsTrue(sawSignalSummary, "BrainScope should receive live read-only signal state.");

                MesoRegionSnapshot lastSnap = host.BrainAdapter.LastSnapshot;
                Assert.IsNotNull(lastSnap);
                Assert.IsTrue(lastSnap.IsSealed, "MesoRegionSnapshot must be sealed unconditionally after step completion.");
                Assert.IsTrue(lastSnap.WasMovementFlowStatsComputed);
                Assert.IsTrue(lastSnap.WasQueueTrendComputed);
                Assert.IsTrue(lastSnap.WasSignalStateComputed);
                Assert.IsFalse(lastSnap.WasActiveCommitmentsComputed, "Unread commitments query must not be evaluated.");
                Assert.IsFalse(lastSnap.WasIncomingRequestsComputed, "Unread incoming requests query must not be evaluated.");
                Assert.AreEqual(4, lastSnap.TotalReadCalls, "Expected 4 reads (MovementFlowStats + 2x QueueTrend + SignalState).");
                Assert.AreEqual(3, lastSnap.TotalProviderEvaluations, "Second QueueTrend read must hit lazy cache.");
                Assert.Throws<InvalidOperationException>(() => lastSnap.Read(MesoQueries.QueueTrend));

                host.ClearRegionPolicyScopes();
                Assert.IsFalse(host.UseBrainPolicyScope);
                Assert.IsNull(host.BrainAdapter.DefaultScope);
            }
            finally
            {
                CleanupGameObject(go);
            }
        }

        [Test]
        public void BrainPolicyScope_NullSelectorExceptionAndMissingRuntime_FallBackSafely()
        {
            var go = new GameObject("TrafficMesoHost_FallbackTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f)));

                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.UseBrainPolicyScope = true;
                host.BrainRuntime = null;
                host.RegionPolicyScopeId = "meso.missing.scope";

                // Missing BrainRuntime with UseBrainPolicyScope=true must warn on Start retry and keep default meso safely.
                LogAssert.Expect(LogType.Warning, new Regex("UseBrainPolicyScope is enabled, but no BrainRuntime is assigned"));
                MethodInfo startMethod = typeof(TrafficMesoHost).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(startMethod, "TrafficMesoHost.Start method should exist.");
                startMethod.Invoke(host, null);
                Assert.IsTrue(host.IsBound);
                Assert.IsNotNull(host.Coordinator);
                Assert.IsNull(host.BrainAdapter.DefaultScope);

                // Null-returning selector: skips cleanly with zero errors and seals snapshot.
                var skipScope = new BrainScope<BrainContext, MesoRegionPolicyOutput>("meso.skip.test");
                skipScope.RegisterBrain("unused", ctx => new MesoRegionPolicyOutput(true, false, 0.5f, 1.0f));
                skipScope.RegisterSelector((ctx, ids) =>
                {
                    ctx.Read(MesoQueries.PolicyInput);
                    return null;
                });

                host.SetRegionPolicyScope(skipScope);
                mgr.StepOnce(1f / 30f);

                Assert.Greater(host.BrainAdapter.TotalSkips, 0L);
                Assert.Greater(host.BrainAdapter.TotalFallbacks, 0L);
                Assert.AreEqual(0L, host.BrainAdapter.TotalErrors);
                Assert.IsTrue(host.BrainAdapter.LastSnapshot.IsSealed);

                // Throwing brain: isolates exception, logs error, falls back cleanly, seals snapshot.
                var throwingScope = new BrainScope<BrainContext, MesoRegionPolicyOutput>("meso.throw.test");
                throwingScope.RegisterBrain("boom", ctx =>
                {
                    ctx.Read(MesoQueries.PolicyInput);
                    throw new InvalidOperationException("Simulated meso brain fault");
                });

                host.BrainAdapter.ResetTelemetry();
                host.SetRegionPolicyScope(throwingScope);
                int expectedErrors = Math.Max(1, host.RegionMap.RegionCount);
                for (int i = 0; i < expectedErrors; i++)
                {
                    LogAssert.Expect(LogType.Error, new Regex("Region BrainFramework policy error"));
                }
                mgr.StepOnce(1f / 30f);

                Assert.Greater(host.BrainAdapter.TotalErrors, 0L);
                Assert.Greater(host.BrainAdapter.TotalFallbacks, 0L);
                Assert.IsTrue(host.BrainAdapter.LastSnapshot.IsSealed);
            }
            finally
            {
                CleanupGameObject(go);
            }
        }

        [Test]
        public void DisableAndDestroy_NeverDetachesExternallyOwnedCoordinator()
        {
            var go = new GameObject("TrafficMesoHost_OwnershipTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f)));

                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.UseBrainPolicyScope = false;
                host.BindToSimulation();
                Assert.IsTrue(host.IsBound);

                // Externally replace the coordinator with one not owned by TrafficMesoHost.
                var externalCoordinator = new VoronoiMesoCoordinator(mgr.Engine.Graph);
                mgr.Engine.SetMesoCoordinator(externalCoordinator);

                Assert.IsFalse(host.IsBound, "Host must report IsBound=false when replaced externally.");

                host.UnbindFromSimulation();
                Assert.AreSame(externalCoordinator, mgr.Engine.MesoCoordinator,
                    "UnbindFromSimulation must not clear an externally owned coordinator.");

                UnityEngine.Object.DestroyImmediate(host);
                Assert.AreSame(externalCoordinator, mgr.Engine.MesoCoordinator,
                    "OnDisable/OnDestroy must not clear an externally owned coordinator.");
            }
            finally
            {
                CleanupGameObject(go);
            }
        }

        [Test]
        public void SetSimulationManager_UnsubscribesOldManagerAndRebindsNewManager()
        {
            var goA = new GameObject("TrafficMesoHost_MgrA");
            var goB = new GameObject("TrafficMesoHost_MgrB");
            try
            {
                TrafficSimulationManager mgrA = CreateManager(goA);
                TrafficSimulationManager mgrB = CreateManager(goB);
                TrafficMapDescriptor map = TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f));
                mgrA.InitializeSimulation(map);
                mgrB.InitializeSimulation(map);

                var host = goA.AddComponent<TrafficMesoHost>();
                host.AutoBindOnEnable = true;
                host.UseBrainPolicyScope = false;
                host.SetSimulationManager(mgrA);

                Assert.IsTrue(host.IsBound);
                Assert.AreSame(host.Coordinator, mgrA.Engine.MesoCoordinator);

                host.SetSimulationManager(mgrB);

                Assert.IsNull(mgrA.Engine.MesoCoordinator, "Previous manager must be detached when rebinding.");
                Assert.AreSame(host.Coordinator, mgrB.Engine.MesoCoordinator, "New manager must receive the host coordinator.");

                // Reinitializing mgrA must NOT pull host away from mgrB.
                VoronoiMesoCoordinator boundOnB = host.Coordinator;
                mgrA.InitializeSimulation(map);
                Assert.IsNull(mgrA.Engine.MesoCoordinator, "Old manager subscription must be removed.");
                Assert.AreSame(boundOnB, mgrB.Engine.MesoCoordinator);
                Assert.AreSame(boundOnB, host.Coordinator);
            }
            finally
            {
                CleanupGameObject(goA);
                CleanupGameObject(goB);
            }
        }

        [Test]
        public void FlowPacing_DefaultOffAtHostLevel_AndExplicitlyOptIn()
        {
            var go = new GameObject("TrafficMesoHost_PacingOptInTest");
            try
            {
                TrafficSimulationManager mgr = CreateManager(go);
                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f)));

                var host = go.AddComponent<TrafficMesoHost>();
                host.SimulationManager = mgr;
                host.UseBrainPolicyScope = false;

                // Default at host level MUST be off for safety.
                Assert.IsFalse(host.EnableExperimentalFlowPacing, "Host flow pacing must default to off.");
                Assert.IsFalse(host.CoordinatorOptions.EnableFlowPacing, "Host CoordinatorOptions.EnableFlowPacing must default to off.");

                host.BindToSimulation();
                Assert.IsTrue(host.IsBound);
                Assert.IsFalse(host.Coordinator.Options.EnableFlowPacing,
                    "Bound coordinator must have flow pacing disabled by default at host level.");

                // Even if CoordinatorOptions.EnableFlowPacing is toggled directly, the explicit host flag gates it.
                host.CoordinatorOptions.EnableFlowPacing = true;
                host.SyncOptionsToCoordinator();
                Assert.IsFalse(host.Coordinator.Options.EnableFlowPacing,
                    "Flow pacing must remain off unless EnableExperimentalFlowPacing is explicitly opted in.");

                // Explicit opt-in via SetExperimentalFlowPacing(true).
                host.SetExperimentalFlowPacing(true);
                Assert.IsTrue(host.EnableExperimentalFlowPacing);
                Assert.IsTrue(host.Coordinator.Options.EnableFlowPacing);

                // Reinitialize preserves explicit opt-in.
                mgr.InitializeSimulation(TwoJunctionCorridorBuilder.Build(TwoJunctionCorridorOptions.DedicatedBay(200f)));
                Assert.IsTrue(host.Coordinator.Options.EnableFlowPacing);

                // Explicit opt-out restores safe off state without detaching.
                host.SetExperimentalFlowPacing(false);
                Assert.IsFalse(host.EnableExperimentalFlowPacing);
                Assert.IsFalse(host.Coordinator.Options.EnableFlowPacing);
                Assert.IsTrue(host.IsBound);
            }
            finally
            {
                CleanupGameObject(go);
            }
        }
    }
}
