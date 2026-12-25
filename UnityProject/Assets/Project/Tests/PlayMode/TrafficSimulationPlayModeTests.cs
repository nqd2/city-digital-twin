using System.Collections;
using System.IO;
using NUnit.Framework;
using Project.Bootstrap;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.Traffic;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    /// <summary>
    /// PlayMode lifecycle, vehicle simulation, signal cycling, and zero-leak verification suite (T-13, T-16, T-17).
    /// </summary>
    [TestFixture]
    public class TrafficSimulationPlayModeTests
    {
        private GameObject _managerObj;
        private TrafficSimulationManager _manager;
        private OsmToRoadNetworkParser _parser;

        [SetUp]
        public void Setup()
        {
            _parser = new OsmToRoadNetworkParser();
            _managerObj = new GameObject("PlayMode_TrafficSimulationManager");
            _manager = _managerObj.AddComponent<TrafficSimulationManager>();
            _manager.AutoStart = false;
            _manager.RenderVehicles = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (_manager != null)
            {
                _manager.ClearSimulation();
            }
            if (_managerObj != null)
            {
                Object.DestroyImmediate(_managerObj);
            }
        }

        private static string GetFixturePath(string fileName)
        {
            string[] candidateRoots = new[]
            {
                Path.Combine(Application.dataPath, "../../TestData/Synthetic"),
                Path.Combine(Application.dataPath, "../TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "../TestData/Synthetic")
            };

            foreach (var dir in candidateRoots)
            {
                string fullPath = Path.Combine(dir, fileName);
                if (File.Exists(fullPath)) return Path.GetFullPath(fullPath);
            }

            string current = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(current))
            {
                string testPath = Path.Combine(current, "TestData", "Synthetic", fileName);
                if (File.Exists(testPath)) return Path.GetFullPath(testPath);
                var parent = Directory.GetParent(current);
                if (parent == null) break;
                current = parent.FullName;
            }

            throw new FileNotFoundException($"Cannot locate synthetic fixture: {fileName}");
        }

        [UnityTest]
        [Description("T-17: Spawns vehicle agents, executes Jobs+Burst simulation in PlayMode, and verifies active movement")]
        public IEnumerator T17_VehicleSimulation_SpawnsAndMovesOnValidLanes()
        {
            string fixturePath = GetFixturePath("simple_crossroad.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            Assert.IsNotNull(network);

            _manager.VehicleCount = 20;
            _manager.TargetSpeedMps = 12.0f;
            _manager.InitializeSimulation(network);

            Assert.IsTrue(_manager.IsInitialized, "Simulation manager must be initialized.");
            Assert.Greater(_manager.ActiveVehicleCount, 0, "Vehicles must be spawned on valid lanes.");
            Assert.IsTrue(_manager.Engine.Graph.IsCreated, "Unmanaged TrafficGraphData must be created.");

            // Run simulation across multiple PlayMode frames
            for (int f = 0; f < 15; f++)
            {
                yield return null;
            }

            int movingCount = 0;
            var state = _manager.Engine.State;
            for (int i = 0; i < state.Capacity; i++)
            {
                if (state.Active[i] == 0) continue;
                var kin = state.Kinematics[i];
                Assert.GreaterOrEqual(kin.Speed, 0f, "Vehicle speed must be non-negative.");
                Assert.GreaterOrEqual(kin.DistanceAlongLane, 0f, "Vehicle distance along lane must be non-negative.");
                if (kin.Speed > 0.1f) movingCount++;
            }

            Assert.Greater(movingCount, 0, "Vehicles should actively be navigating the directed lane graph.");

            _manager.ClearSimulation();
            Assert.AreEqual(0, _manager.ActiveVehicleCount, "Active vehicle count should be 0 after clear.");
            Assert.IsFalse(_manager.IsInitialized);
        }

        [UnityTest]
        [Description("T-13: Traffic light simulation advances elapsed time at signaled junctions")]
        public IEnumerator T13_TrafficLight_CyclesPhases()
        {
            string fixturePath = GetFixturePath("banned_turn.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            Assert.IsNotNull(network);

            _manager.VehicleCount = 8;
            _manager.InitializeSimulation(network);

            Assert.Greater(_manager.Engine.Graph.SignaledJunctionCount, 0,
                "At least 1 traffic light controller must exist for signaled junction.");

            float initialElapsed = _manager.Engine.State.JunctionLights[0].PhaseElapsed;

            yield return new WaitForSeconds(0.25f);

            float updatedElapsed = _manager.Engine.State.JunctionLights[0].PhaseElapsed;
            Assert.Greater(updatedElapsed, initialElapsed, "Signal phase elapsed timer must advance over simulated time.");

            _manager.ClearSimulation();
        }

        [UnityTest]
        [Description("T-16: Ten consecutive Initialize/Clear cycles leave zero leaked NativeArrays")]
        public IEnumerator T16_Regeneration_TenCycles_ZeroLeak()
        {
            string fixturePath = GetFixturePath("multilane_split.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            for (int cycle = 0; cycle < 10; cycle++)
            {
                _manager.VehicleCount = 15;
                _manager.InitializeSimulation(network);
                Assert.IsTrue(_manager.IsInitialized);
                Assert.Greater(_manager.ActiveVehicleCount, 0);

                yield return null;

                _manager.ClearSimulation();
                Assert.AreEqual(0, _manager.ActiveVehicleCount);
                Assert.IsFalse(_manager.IsInitialized, $"Engine must be disposed after ClearSimulation() on cycle {cycle}.");
            }
        }

        [UnityTest]
        [Description("Verifies responsive uGUI HUD hierarchy (CanvasScaler, ScrollRect + Mask + ContentSizeFitter) and MinecraftViewerController in PlayMode")]
        public IEnumerator PlayMode_HudAndMinecraftViewer_InitializeAndRespondCleanly()
        {
            string fixturePath = GetFixturePath("simple_crossroad.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            _manager.VehicleCount = 12;
            _manager.InitializeSimulation(network);

            var camObj = new GameObject("PlayMode_ViewerCamera");
            camObj.tag = "MainCamera";
            camObj.AddComponent<Camera>();
            var viewer = camObj.AddComponent<MinecraftViewerController>();
            viewer.TrafficManager = _manager;

            var hud = _managerObj.AddComponent<TrafficSimulationHud>();
            hud.Manager = _manager;
            hud.Viewer = viewer;

            yield return null;
            yield return null;

            Assert.IsNotNull(hud.CanvasRoot, "uGUI TrafficHudCanvas must be created automatically.");
            var scaler = hud.CanvasRoot.GetComponent<UnityEngine.UI.CanvasScaler>();
            Assert.IsNotNull(scaler, "CanvasScaler must exist on HUD root.");
            Assert.AreEqual(UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize, scaler.uiScaleMode,
                "CanvasScaler must use ScaleWithScreenSize to prevent edge clipping.");

            var scrollRect = hud.CanvasRoot.GetComponentInChildren<UnityEngine.UI.ScrollRect>(true);
            Assert.IsNotNull(scrollRect, "ControlDrawer must include a ScrollRect.");
            Assert.IsNotNull(scrollRect.viewport, "ScrollRect viewport must be assigned.");
            Assert.IsNotNull(scrollRect.viewport.GetComponent<UnityEngine.UI.Mask>(), "Viewport must include Mask.");
            Assert.IsNotNull(scrollRect.content, "ScrollRect content must be assigned.");
            Assert.IsNotNull(scrollRect.content.GetComponent<UnityEngine.UI.ContentSizeFitter>(),
                "ScrollRect content must include ContentSizeFitter for proper scrolling.");

            // Toggle drawer & presets cleanly
            Assert.IsTrue(hud.IsDrawerExpanded);
            hud.ToggleDrawer();
            Assert.IsFalse(hud.IsDrawerExpanded);
            hud.ToggleDrawer();
            Assert.IsTrue(hud.IsDrawerExpanded);

            viewer.ApplyPreset(ViewerPreset.TopDown);
            Assert.AreEqual(ViewerPreset.TopDown, viewer.ActivePreset);
            Assert.Greater(camObj.transform.position.y, 90f);

            Object.DestroyImmediate(camObj);
            Object.DestroyImmediate(hud);
        }
    }
}
