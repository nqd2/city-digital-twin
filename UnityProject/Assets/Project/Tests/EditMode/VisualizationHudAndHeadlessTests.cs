using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// P6 verification suite proving:
    /// 1. TrafficSimulationSession executes cleanly headless (zero Camera, HUD, or Renderer).
    /// 2. TrafficHudPresenter captures immutable TrafficHudState snapshots with Viewer == null
    ///    and dispatches all user commands safely without null-refs or exposing NativeArrays.
    /// 3. TrafficSimulationHud preserves its [MovedFrom] attribute, serialized Manager/Viewer fields,
    ///    and .meta GUID so Unity scene YAML/binary references stay intact.
    /// </summary>
    [TestFixture]
    public class VisualizationHudAndHeadlessTests
    {
        private readonly List<UnityEngine.Object> _createdObjects = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                var obj = _createdObjects[i];
                if (obj == null) continue;

                if (obj is GameObject go)
                {
                    var host = go.GetComponent<TrafficSimulationHostBehaviour>();
                    if (host != null)
                    {
                        host.ClearSimulation();
                    }
                }

                UnityEngine.Object.DestroyImmediate(obj);
            }
            _createdObjects.Clear();
        }

        [Test]
        public void TrafficSimulationSession_RunsCleanlyHeadless_ForFixedTicks_WithoutCameraHudOrRenderer()
        {
            RoadNetworkData network = ParseSyntheticFixture("simple_crossroad.osm");
            TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(network);
            Assert.IsNotNull(descriptor);
            Assert.Greater(descriptor.Lanes.Count, 0);

            TrafficConfig config = TrafficConfig.Default;
            config.RandomSeed = 42u;

            using (var session = new TrafficSimulationSession())
            {
                bool initialized = session.Initialize(
                    descriptor,
                    vehicleCount: 16,
                    targetSpeedMps: 12.0f,
                    config: config,
                    spawnInitialFleet: true,
                    raiseInitializedEvent: false);

                Assert.IsTrue(initialized, "Headless TrafficSimulationSession must initialize cleanly.");
                Assert.IsTrue(session.IsInitialized);
                Assert.Greater(session.ActiveVehicleCount, 0, "Headless session must spawn active vehicles.");
                Assert.IsTrue(session.Engine.Graph.IsCreated);

                const float dt = 1f / 30f;
                int executedSteps = 0;
                for (int tick = 0; tick < 60; tick++)
                {
                    executedSteps += session.Advance(dt, timeScale: 1.0f, fixedStepSec: dt);
                }

                Assert.AreEqual(60, executedSteps, "Headless session must execute 60 fixed ticks.");
                TrafficSimulationMetrics metrics = session.Metrics;
                Assert.Greater(metrics.ActiveVehicles, 0, "Vehicles must remain active after headless simulation.");
                Assert.Greater(metrics.AverageSpeedKmh, 0f, "Vehicles must accelerate and move during headless ticks.");
                Assert.IsFalse(float.IsNaN(metrics.AverageSpeedKmh), "Average speed must be finite.");
                Assert.GreaterOrEqual(metrics.LastStepDurationMs, 0f);

                // Validate kinematics finite and non-negative
                TrafficSimulationState state = session.Engine.State;
                int moving = 0;
                for (int i = 0; i < state.Capacity; i++)
                {
                    if (state.Active[i] == 0) continue;
                    VehicleKinematics kin = state.Kinematics[i];
                    Assert.IsFalse(float.IsNaN(kin.Speed) || float.IsInfinity(kin.Speed));
                    Assert.GreaterOrEqual(kin.Speed, 0f);
                    Assert.GreaterOrEqual(kin.DistanceAlongLane, 0f);
                    if (kin.Speed > 0.1f) moving++;
                }
                Assert.Greater(moving, 0, "At least one vehicle must be moving after 60 headless ticks.");

                // Pause & single-step cleanly headless
                session.SetPaused(true);
                Assert.AreEqual(0, session.Advance(dt, 1.0f, dt), "Paused session must execute 0 steps.");
                session.StepOnce(dt);
                Assert.IsTrue(session.IsPaused, "StepOnce must keep session paused.");

                session.Clear();
                Assert.IsFalse(session.IsInitialized);
                Assert.AreEqual(0, session.ActiveVehicleCount);
            }
        }

        [Test]
        public void TrafficHudPresenter_WithNullViewer_CapturesStateAndDispatchesAllCommandsSafely()
        {
            var managerObj = new GameObject("Headless_TrafficManager");
            _createdObjects.Add(managerObj);
            var manager = managerObj.AddComponent<TrafficSimulationManager>();
            manager.AutoStart = false;
            manager.RenderVehicles = false;
            manager.VehicleCount = 16;
            manager.TargetSpeedMps = 12.0f;
            manager.Config.RandomSeed = 101u;

            RoadNetworkData network = ParseSyntheticFixture("simple_crossroad.osm");
            manager.InitializeSimulation(network);
            Assert.IsTrue(manager.IsInitialized);

            // Advance a few headless ticks directly via Session so metrics populate
            for (int i = 0; i < 10; i++)
            {
                manager.Session.Advance(1f / 30f, 1f, 1f / 30f);
            }

            var presenter = new TrafficHudPresenter(manager, viewer: null);
            presenter.RecordFrameDelta(1f / 60f);

            TrafficHudState state = presenter.CaptureState();
            Assert.IsTrue(state.HasManager);
            Assert.IsFalse(state.HasViewer);
            Assert.Greater(state.ActiveVehicles, 0);
            Assert.AreEqual(16, state.TargetVehicles);
            Assert.IsFalse(state.IsPaused);
            Assert.IsFalse(state.IsCursorLocked);
            Assert.AreEqual("--", state.CardinalDirection);
            Assert.AreEqual(Vector3.zero, state.CameraPosition);
            Assert.IsFalse(string.IsNullOrEmpty(state.FormatTrafficStatsLine()));
            Assert.IsFalse(string.IsNullOrEmpty(state.FormatFleetDetails()));
            Assert.IsFalse(string.IsNullOrEmpty(state.FormatF3TelemetryLine()));
            Assert.AreEqual("Pause [P]", state.PauseButtonLabel);

            // Playback commands
            presenter.TogglePause();
            Assert.IsTrue(manager.IsPaused);
            Assert.AreEqual("Resume [P]", presenter.CaptureState().PauseButtonLabel);

            presenter.StepOnce();
            Assert.IsTrue(manager.IsPaused);

            presenter.TogglePause();
            Assert.IsFalse(manager.IsPaused);

            // Slider & parameter commands
            presenter.SetTimeScale(2.25f);
            Assert.AreEqual(2.25f, manager.TimeScale, 1e-4f);

            int updatedCount = presenter.SetTargetVehicleCount(30);
            Assert.AreEqual(30, updatedCount);
            Assert.AreEqual(30, manager.VehicleCount);

            int snappedCount = presenter.SetTargetVehicleCountSnapped(46f);
            Assert.AreEqual(50, snappedCount);
            Assert.AreEqual(50, manager.VehicleCount);

            presenter.SetMotorbikeRatio(0.60f);
            Assert.AreEqual(0.60f, manager.Config.MotorbikeRatio, 1e-4f);
            Assert.AreEqual(0.28f, manager.Config.CarRatio, 1e-4f);

            // TM:PE rule toggles
            presenter.SetAdaptiveSignals(false);
            presenter.SetDynamicLaneSelection(false);
            presenter.SetCongestionRouting(false);
            presenter.SetBlockedJunctionCheck(false);
            Assert.IsFalse(manager.Config.EnableAdaptiveSignals);
            Assert.IsFalse(manager.Config.EnableDynamicLaneSelection);
            Assert.IsFalse(manager.Config.EnableCongestionRouting);
            Assert.IsFalse(manager.Config.EnableBlockedJunctionCheck);

            // Visual toggles
            presenter.SetShowSignalBeacons(false);
            presenter.SetNoTextureLaneView(true);
            presenter.SetShowCongestionHeatmap(true);
            presenter.SetShowSampleRoutes(true);
            presenter.SetShowJunctionCurves(true);
            Assert.IsFalse(manager.ShowSignalBeacons);
            Assert.IsTrue(manager.NoTextureLaneView);
            Assert.IsTrue(manager.ShowCongestionHeatmap);
            Assert.IsTrue(manager.ShowSampleRoutes);
            Assert.IsTrue(manager.ShowJunctionCurves);

            bool toggledWireframe = presenter.ToggleNoTextureLaneView();
            Assert.IsFalse(toggledWireframe);
            Assert.IsFalse(manager.NoTextureLaneView);

            // Profile & Respawn commands
            presenter.ApplyProfile(TrafficProfile.InternationalHighway);
            Assert.AreEqual(TrafficProfile.InternationalHighway, manager.Config.Profile);
            presenter.Respawn();
            Assert.Greater(manager.ActiveVehicleCount, 0);

            // Camera commands with Viewer == null must safely no-op without throwing
            Assert.DoesNotThrow(() => presenter.ApplyCameraPreset(ViewerPreset.StreetLevel));
            Assert.DoesNotThrow(() => presenter.ApplyCameraPreset(ViewerPreset.Overview));
            Assert.DoesNotThrow(() => presenter.ApplyCameraPreset(ViewerPreset.TopDown));
            Assert.DoesNotThrow(() => presenter.SetFlySpeed(64f));

            TrafficHudState afterState = presenter.CaptureState();
            Assert.AreEqual(TrafficProfile.InternationalHighway, afterState.Profile);
            Assert.AreEqual(2.25f, afterState.TimeScale, 1e-4f);
            Assert.AreEqual(50, afterState.TargetVehicles);
            Assert.IsFalse(afterState.HasViewer);
        }

        [Test]
        public void TrafficHudPresenter_WithNullManagerAndViewer_NoOpsAllCommandsAndCapturesSafeDefaults()
        {
            var presenter = new TrafficHudPresenter(manager: null, viewer: null);

            TrafficHudState state = presenter.CaptureState();
            Assert.IsFalse(state.HasManager);
            Assert.IsFalse(state.HasViewer);
            Assert.AreEqual(0, state.ActiveVehicles);
            Assert.AreEqual(0, state.TargetVehicles);
            Assert.AreEqual("--", state.CardinalDirection);

            Assert.DoesNotThrow(() =>
            {
                presenter.TogglePause();
                presenter.StepOnce();
                presenter.Respawn();
                presenter.ApplyProfile(TrafficProfile.VietnamUrban);
                presenter.SetTimeScale(1.5f);
                presenter.SetTargetVehicleCount(100);
                presenter.SetTargetVehicleCountSnapped(123f);
                presenter.SetMotorbikeRatio(0.5f);
                presenter.SetAdaptiveSignals(true);
                presenter.SetDynamicLaneSelection(true);
                presenter.SetCongestionRouting(true);
                presenter.SetBlockedJunctionCheck(true);
                presenter.SetShowSignalBeacons(true);
                presenter.SetNoTextureLaneView(true);
                presenter.ToggleNoTextureLaneView();
                presenter.SetShowCongestionHeatmap(true);
                presenter.SetShowSampleRoutes(true);
                presenter.SetShowJunctionCurves(true);
                presenter.ApplyCameraPreset(ViewerPreset.Overview);
                presenter.SetFlySpeed(32f);
            });
        }

        [Test]
        public void TrafficHudPresenter_InitializeSceneBindingsOnce_WhenMainCameraIsNull_NoOpsCleanly()
        {
            // Temporarily disable any active cameras in the EditMode scene to guarantee Camera.main == null
            UnityEngine.Camera[] existingCameras = UnityEngine.Object.FindObjectsOfType<UnityEngine.Camera>();
            var previouslyEnabled = new List<UnityEngine.Camera>(existingCameras.Length);
            try
            {
                for (int i = 0; i < existingCameras.Length; i++)
                {
                    if (existingCameras[i].enabled)
                    {
                        existingCameras[i].enabled = false;
                        previouslyEnabled.Add(existingCameras[i]);
                    }
                }

                Assert.IsNull(UnityEngine.Camera.main, "Camera.main must be null for headless camera-attachment test.");

                var hostObj = new GameObject("Headless_HudHost");
                _createdObjects.Add(hostObj);
                var manager = hostObj.AddComponent<TrafficSimulationManager>();
                manager.AutoStart = false;

                var presenter = new TrafficHudPresenter(manager, viewer: null);
                Assert.IsFalse(presenter.HasAttemptedSceneLookup);

                Assert.DoesNotThrow(() => presenter.InitializeSceneBindingsOnce(hostObj.transform, autoAttachViewerToMainCamera: true));
                Assert.IsTrue(presenter.HasAttemptedSceneLookup);
                Assert.AreSame(manager, presenter.Manager);
                Assert.IsNull(presenter.Viewer, "Viewer must stay null cleanly when Camera.main is absent.");
            }
            finally
            {
                for (int i = 0; i < previouslyEnabled.Count; i++)
                {
                    if (previouslyEnabled[i] != null)
                    {
                        previouslyEnabled[i].enabled = true;
                    }
                }
            }
        }

        [Test]
        public void TrafficHudState_IsImmutableSnapshot_AndNeverExposesNativeArraysOrEngineInternals()
        {
            Type stateType = typeof(TrafficHudState);
            Assert.IsTrue(stateType.IsValueType, "TrafficHudState must be a value type (readonly struct).");

            BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo[] fields = stateType.GetFields(flags);
            Assert.Greater(fields.Length, 20, "TrafficHudState should capture full HUD snapshot fields.");

            foreach (FieldInfo field in fields)
            {
                Assert.IsTrue(field.IsInitOnly, $"TrafficHudState.{field.Name} must be readonly.");
                AssertNotEngineOrNativeType(field.FieldType, $"field {field.Name}");
            }

            foreach (PropertyInfo prop in stateType.GetProperties(flags))
            {
                Assert.IsNull(prop.SetMethod, $"TrafficHudState.{prop.Name} must not have a setter.");
                AssertNotEngineOrNativeType(prop.PropertyType, $"property {prop.Name}");
            }
        }

        [Test]
        public void TrafficSimulationHud_PreservesMovedFromAttribute_SerializedFields_AndMetaGuid()
        {
            Type hudType = typeof(TrafficSimulationHud);
            Assert.AreEqual("Project.Visualization.UI", hudType.Namespace);
            Assert.AreEqual("TrafficSimulationHud", hudType.Name);

            // Preserve [MovedFrom] attribute for scene serialization backwards-compatibility
            var movedFromAttr = hudType.GetCustomAttribute<MovedFromAttribute>(inherit: false);
            Assert.IsNotNull(movedFromAttr, "TrafficSimulationHud must preserve its [MovedFrom] attribute.");

            CustomAttributeData movedFromData = hudType.CustomAttributes
                .FirstOrDefault(a => a.AttributeType == typeof(MovedFromAttribute));
            Assert.IsNotNull(movedFromData);
            string ctorArgsJoined = string.Join("|", movedFromData.ConstructorArguments.Select(a => a.Value?.ToString() ?? string.Empty));
            StringAssert.Contains("Project.Runtime.Traffic", ctorArgsJoined, "[MovedFrom] must reference Project.Runtime.Traffic.");
            StringAssert.Contains("TrafficSimulationHud", ctorArgsJoined, "[MovedFrom] must reference TrafficSimulationHud.");

            // Preserve serialized Manager & Viewer fields and inspector configuration fields
            AssertPublicField(hudType, "Manager", typeof(TrafficSimulationHostBehaviour));
            AssertPublicField(hudType, "Viewer", typeof(MinecraftViewerController));
            AssertPublicField(hudType, "ToggleKey", typeof(KeyCode));
            AssertPublicField(hudType, "ToggleF3Key", typeof(KeyCode));
            AssertPublicField(hudType, "ToggleWireframeKey", typeof(KeyCode));
            AssertPublicField(hudType, "StartDrawerExpanded", typeof(bool));
            AssertPublicField(hudType, "ShowF3Info", typeof(bool));
            AssertPublicField(hudType, "AutoAttachViewerToMainCamera", typeof(bool));

            // Preserve exact .meta GUID so zero Unity scene PPtrs break
            string metaPath = Path.GetFullPath(Path.Combine(
                Application.dataPath,
                "Project/Modules/Visualization/UI/TrafficSimulationHud.cs.meta"));
            Assert.IsTrue(File.Exists(metaPath), $"Expected meta file at {metaPath}");
            string metaContent = File.ReadAllText(metaPath);
            StringAssert.Contains("guid: 7c8eda23c258e5e4b925311aebf41438", metaContent,
                "TrafficSimulationHud.cs.meta GUID must remain 7c8eda23c258e5e4b925311aebf41438.");
        }

        private static void AssertPublicField(Type type, string fieldName, Type expectedFieldType)
        {
            FieldInfo field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
            Assert.IsNotNull(field, $"{type.Name} must preserve public serialized field '{fieldName}'.");
            Assert.AreEqual(expectedFieldType, field.FieldType, $"{type.Name}.{fieldName} must have type {expectedFieldType.Name}.");
        }

        private static void AssertNotEngineOrNativeType(Type memberType, string label)
        {
            if (memberType.IsGenericType)
            {
                Type genericDef = memberType.GetGenericTypeDefinition();
                Assert.AreNotEqual(typeof(NativeArray<>), genericDef, $"TrafficHudState {label} must never expose NativeArray.");
            }

            string ns = memberType.Namespace ?? string.Empty;
            Assert.IsFalse(ns.StartsWith("Unity.Collections", StringComparison.Ordinal),
                $"TrafficHudState {label} must not expose Unity.Collections type '{memberType.FullName}'.");
            Assert.AreNotEqual(typeof(TrafficSimulationEngine), memberType, $"TrafficHudState {label} must not expose TrafficSimulationEngine.");
            Assert.AreNotEqual(typeof(TrafficSimulationState), memberType, $"TrafficHudState {label} must not expose TrafficSimulationState.");
            Assert.AreNotEqual(typeof(TrafficGraphData), memberType, $"TrafficHudState {label} must not expose TrafficGraphData.");
        }

        private static RoadNetworkData ParseSyntheticFixture(string fileName)
        {
            string fixturePath = FindSyntheticFixturePath(fileName);
            var parser = new OsmToRoadNetworkParser();
            RoadNetworkData data = parser.ParseFile(fixturePath);
            Assert.IsNotNull(data, $"Failed to parse synthetic fixture '{fileName}'.");
            return data;
        }

        private static string FindSyntheticFixturePath(string fileName)
        {
            string[] candidateRoots =
            {
                Path.Combine(Application.dataPath, "../../TestData/Synthetic"),
                Path.Combine(Application.dataPath, "../TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "../TestData/Synthetic")
            };

            for (int i = 0; i < candidateRoots.Length; i++)
            {
                string fullPath = Path.Combine(candidateRoots[i], fileName);
                if (File.Exists(fullPath))
                {
                    return Path.GetFullPath(fullPath);
                }
            }

            string current = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(current))
            {
                string testPath = Path.Combine(current, "TestData", "Synthetic", fileName);
                if (File.Exists(testPath))
                {
                    return Path.GetFullPath(testPath);
                }
                DirectoryInfo parent = Directory.GetParent(current);
                if (parent == null) break;
                current = parent.FullName;
            }

            throw new FileNotFoundException($"Cannot locate synthetic fixture: {fileName}");
        }
    }
}
