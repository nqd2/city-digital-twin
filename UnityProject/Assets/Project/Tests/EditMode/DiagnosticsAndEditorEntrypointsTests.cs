using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Project.Diagnostics.Editor;
using Project.Diagnostics.Editor.Experiments;
using Project.Geometry.Editor;
using Project.Traffic;
using Project.Traffic.Meso;
using UnityEditor;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Tests.EditMode
{
    public class DiagnosticsAndEditorEntrypointsTests
    {
        private const BindingFlags EntrypointFlags = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
        private const string Brain = "Project.Diagnostics.Editor.TrafficBrainVideoRecorder";
        private const string Audit = "Project.Diagnostics.Editor.TrafficAuditRecorder";
        private const string Topology = "Project.Diagnostics.Editor.LaneTopologyAuditExporter";
        private const string RoadWindow = "Project.Geometry.Editor.RoadNetworkEditorWindow";

        [TestCase(Brain, "RecordBrainDemoMenu", "TrafficFramework/Record Brain Demo Video")]
        [TestCase(Brain, "RecordBrainDemoBatchmode", null)]
        [TestCase(Brain, "RecordBrainDemoDenseMenu", "TrafficFramework/Record Brain Demo Video (Dense 500 Vehicles)")]
        [TestCase(Brain, "RecordBrainDemoDenseBatchmode", null)]
        [TestCase(Brain, "RecordBrainDemoBoulevardMenu", "TrafficFramework/Record Brain Demo Video (Nguyen Trai 100m Boundary Flow)")]
        [TestCase(Brain, "RecordBrainDemoBoulevardBatchmode", null)]
        [TestCase(Brain, "RecordBrainDemoSlideVideoMenu", "TrafficFramework/Record Slide Demo Video (Nguyen Trai Dense Random Spawn)")]
        [TestCase(Brain, "RecordBrainDemoSlideVideoBatchmode", null)]
        [TestCase(Brain, "RecordNguyenTrai200mSlideMenu", "TrafficFramework/Record Slide Demo Video (Nguyen Trai 200m 3000v Random Start)")]
        [TestCase(Brain, "RecordNguyenTrai200mSlideBatchmode", null)]
        [TestCase(Brain, "RecordNguyenTraiDensityBatchmode", null)]
        [TestCase(Brain, "RecordNguyenTraiFullHdBatchmode", null)]
        [TestCase(Audit, "RunAuditAndRecordMenu", "OSM2Unity/Record Traffic Audit Video (Hanoi)")]
        [TestCase(Audit, "RunAuditAndRecordBatchmode", null)]
        [TestCase(Audit, "RunHoanKiem500mAuditMenu", "OSM2Unity/Record Hoan Kiem 500m IRL + Traffic Audit")]
        [TestCase(Audit, "RunHoanKiem500mAuditBatchmode", null)]
        [TestCase(Topology, "ExportNguyenTrai400mMenu", "OSM2Unity/Audit Nguyen Trai 400m Lane Topology (No-Texture PNG)")]
        [TestCase(Topology, "ExportNguyenTrai400mBatchmode", null)]
        [TestCase(Topology, "ExportNguyenTrai400mAfterBatchmode", null)]
        [TestCase(Topology, "RecordAuditAnglesDemoMenu", "OSM2Unity/Record No-Texture Audit Angles Demo (1800 Vehicles)")]
        [TestCase(Topology, "RecordAuditAnglesDemoBatchmode", null)]
        [TestCase(Topology, "RecordAuditAnglesTexturedDemoMenu", "OSM2Unity/Record Textured Audit Angles Demo (1800 Vehicles)")]
        [TestCase(Topology, "RecordAuditAnglesTexturedDemoBatchmode", null)]
        [TestCase(Topology, "PatchDemoSceneFootwaysAndRenderBatchmode", null)]
        [TestCase(Topology, "RebuildAllSidewalksInDemoSceneAndRenderBatchmode", null)]
        [TestCase(Topology, "DiagnoseSidewalksAtJunctionsBatchmode", null)]
        [TestCase(Topology, "DiagnoseShotDisappearancesBatchmode", null)]
        [TestCase(RoadWindow, "OpenWindow", "OSM2Unity/Road Geometry Generator")]
        public void MenuAndBatchmodeMethodsRetainExactEntrypoints(string className, string methodName, string menuPath)
        {
            Assembly assembly = className == RoadWindow
                ? typeof(RoadNetworkEditorWindow).Assembly
                : typeof(TrafficBrainVideoRecorder).Assembly;
            Type facade = assembly.GetType(className);
            Assert.NotNull(facade, className);
            MethodInfo method = ExpectMethod(facade, methodName, typeof(void));
            var menu = method.GetCustomAttributesData().SingleOrDefault(a => a.AttributeType == typeof(MenuItem));
            if (menuPath == null)
                Assert.IsNull(menu);
            else
            {
                Assert.NotNull(menu);
                Assert.AreEqual(menuPath, menu.ConstructorArguments[0].Value);
            }
        }

        [Test]
        public void LaneTopologyPublicApisRetainSignaturesAndDefaults()
        {
            Type facade = typeof(LaneTopologyAuditExporter);
            MethodInfo export = ExpectMethod(facade, "ExportAudit", typeof(void), typeof(string), typeof(string), typeof(int[]));
            MethodInfo record = ExpectMethod(facade, "RecordAuditAnglesDemo", typeof(void), typeof(string), typeof(bool));
            AssertDefault(export, 2, null);
            AssertDefault(record, 1, false);
        }

        [Test]
        public void PairedExperimentPublicApisRetainSignaturesAndDefaults()
        {
            Type facade = typeof(PairedExperimentRunner);
            Assert.AreEqual("Project.Diagnostics.Editor.Experiments.PairedExperimentRunner", facade.FullName);
            Type schedule = typeof(IReadOnlyList<ScheduledTripSpec>);
            Type factory = typeof(Func<TrafficSimulationEngine, IMesoCoordinator>);
            Type telemetry = typeof(Func<IMesoCoordinator, MesoTelemetrySnapshot>);
            MethodInfo paired = ExpectMethod(facade, "RunPaired", typeof(PairedComparisonResult),
                typeof(TrafficMapDescriptor), typeof(TrafficConfig), schedule, typeof(PairedExperimentConfig), factory, telemetry);
            MethodInfo single = ExpectMethod(facade, "RunSingle", typeof(ExperimentRunResult), typeof(string),
                typeof(TrafficMapDescriptor), typeof(TrafficConfig), schedule, typeof(PairedExperimentConfig), factory, telemetry);
            ExpectMethod(facade, "Compare", typeof(PairedComparisonResult), typeof(uint), typeof(ExperimentRunResult), typeof(ExperimentRunResult));
            ExpectMethod(facade, "ComputeFreeFlowTravelTimeSec", typeof(double), typeof(TrafficGraphData),
                typeof(ScheduledTripSpec), typeof(TrafficProfile), typeof(float));
            AssertDefault(paired, 5, null);
            AssertDefault(single, 6, null);
        }

        [Test]
        public void RoadNetworkWindowRetainsMigrationAttributeAndScriptGuid()
        {
            var movedFrom = typeof(RoadNetworkEditorWindow).GetCustomAttributesData()
                .SingleOrDefault(a => a.AttributeType == typeof(MovedFromAttribute));
            Assert.NotNull(movedFrom);
            CollectionAssert.AreEqual(new object[] { true, "Project.Editor", "Project.Editor", "RoadNetworkEditorWindow" },
                movedFrom.ConstructorArguments.Select(a => a.Value).ToArray());
            const string assetPath = "Assets/Project/Modules/Geometry/Editor/Windows/RoadNetworkEditorWindow.cs";
            Assert.AreEqual("9668f0a27336f7f46b8d9a61c000f5e1", AssetDatabase.AssetPathToGUID(assetPath));
        }

        private static MethodInfo ExpectMethod(Type facade, string methodName, Type result, params Type[] arguments)
        {
            Assert.IsTrue(facade.IsPublic, facade.FullName);
            MethodInfo method = facade.GetMethod(methodName, EntrypointFlags, null, arguments, null);
            Assert.NotNull(method, $"{facade.FullName}.{methodName}");
            Assert.AreEqual(result, method.ReturnType);
            Assert.IsFalse(method.IsGenericMethod);
            return method;
        }

        private static void AssertDefault(MethodInfo method, int parameter, object expected)
        {
            ParameterInfo info = method.GetParameters()[parameter];
            Assert.IsTrue(info.IsOptional);
            Assert.AreEqual(expected, info.DefaultValue);
        }
    }
}
