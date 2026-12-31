using System.IO;
using BrainFrameWork;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.TrafficAI.BrainAdapter;
using Project.TrafficAI.Meso;
using Project.Visualization.Rendering;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public class TrafficAiBoundaryTests
    {
        [Test]
        public void BrainHost_DoesNotAccessInstanceColorBuffersOrWriteManagerDisplaySettings()
        {
            string source = File.ReadAllText(Path.Combine(Application.dataPath,
                "Project/Modules/TrafficAI/BrainAdapter/TrafficBrainHost.cs"));
            StringAssert.DoesNotContain("InstanceColors", source);
            StringAssert.DoesNotContain("SimulationManager.ColorVehiclesByBrain", source);
        }

        [TestCase(AggressiveCruiseBrain.DefaultBrainId, 0.12f, 0.82f, 1.00f)]
        [TestCase(NormalIdmBrain.DefaultBrainId, 0.20f, 0.88f, 0.36f)]
        [TestCase(CautiousCruiseBrain.DefaultBrainId, 1.00f, 0.36f, 0.12f)]
        [TestCase(CongestionOvertakeBrain.DefaultBrainId, 1.00f, 0.88f, 0.20f)]
        [TestCase("unknown", 0.84f, 0.88f, 0.94f)]
        public void Palette_PreservesDefaultBrainColors(string id, float r, float g, float b)
        {
            Assert.AreEqual(new Color(r, g, b, 1f), BrainRoleColorPalette.ResolveColor(id));
        }

        [Test]
        public void BrainHost_RebindingMovesTheRoleProviderWithoutMutatingInspectorSettings()
        {
            var first = new GameObject("first");
            var second = new GameObject("second");
            try
            {
                var a = first.AddComponent<TrafficSimulationManager>();
                var b = second.AddComponent<TrafficSimulationManager>();
                var host = first.AddComponent<TrafficBrainHost>();
                host.UseBuiltInDemoPreset = false;
                host.EnableLongitudinalScope = host.EnableLateralScope = host.EnableRoutingScope = false;
                host.TintVehiclesByBrain = true;
                host.SimulationManager = a;
                host.BindToSimulation();
                Assert.AreSame(host, a.BrainRoleProvider);
                Assert.IsTrue(a.BrainRoleProvider.IsBrainTintRequested);
                Assert.IsFalse(a.ColorVehiclesByBrain);
                Assert.IsFalse(a.BrainRoleProvider.TryGetVehicleBrainId(0, out _));

                host.SimulationManager = b;
                host.BindToSimulation();
                Assert.IsNull(a.BrainRoleProvider);
                Assert.IsNull(a.AttachedDecisionProvider);
                Assert.AreSame(host, b.BrainRoleProvider);
                Assert.AreSame(host.Provider, b.AttachedDecisionProvider);
                host.UnbindFromSimulation();
                Assert.IsNull(b.BrainRoleProvider);
                Assert.IsNull(b.AttachedDecisionProvider);
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void ScopeRebinding_PreservesAdapterTelemetryAndSealedTraces()
        {
            var go = new GameObject("region-scope-rebinding");
            try
            {
                var corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(TwoJunctionCorridorOptions.DedicatedBay(200f));
                using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, TrafficConfig.Default,
                    initialCapacity: 64, spawnInitialFleet: false);
                var host = go.AddComponent<TrafficMesoHost>();
                host.BindToSimulation(engine);
                var scope = new BrainScope<BrainContext, MesoRegionPolicyOutput>(MesoScopeIds.RegionPolicy);
                scope.RegisterBrain("test", ctx => new MesoRegionPolicyOutput(true, false, 0.8f, 0.5f));
                host.SetRegionPolicyScope(0, scope);
                var adapter = host.BrainAdapter;
                var input = default(MesoRegionPolicyInput);
                adapter.EvaluateRegion(in input);
                Assert.AreEqual(1L, adapter.Telemetry.TotalSteps);
                Assert.IsTrue(adapter.TryGetLastTrace(0, out var trace));
                Assert.IsTrue(trace.Snapshot.IsSealed);

                host.SetRegionPolicyScope(0, null);
                Assert.AreSame(adapter, host.BrainAdapter);
                Assert.IsFalse(adapter.HasAnyScope);
                Assert.AreEqual(1L, host.BrainTelemetry.TotalSteps);
                Assert.IsTrue(adapter.TryGetLastTrace(0, out var retained));
                Assert.AreSame(trace, retained);

                host.SetRegionPolicyScope(scope);
                adapter.ClearRegionScopes();
                Assert.AreSame(scope, adapter.GetRegionScope(0));
                adapter.EvaluateRegion(in input);
                Assert.AreEqual(2L, adapter.TotalEvaluations);
                Assert.AreEqual(2L, host.BrainTelemetry.TotalSteps);
                host.UnbindFromSimulation();
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
