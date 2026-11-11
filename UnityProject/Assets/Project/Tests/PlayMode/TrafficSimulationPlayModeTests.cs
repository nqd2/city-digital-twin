using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Unity.Entities;

namespace Project.Tests.PlayMode
{
    /// <summary>
    /// PlayMode lifecycle, vehicle simulation, and car-following behavior verification suite (T-13, T-16, T-17).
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

            // Ensure DefaultGameObjectInjectionWorld exists in test runner environment
            if (World.DefaultGameObjectInjectionWorld == null)
            {
                var world = new World("PlayModeSimulationWorld");
                World.DefaultGameObjectInjectionWorld = world;
                var simGroup = world.GetOrCreateSystemManaged<SimulationSystemGroup>();
                simGroup.AddSystemToUpdateList(world.GetOrCreateSystem<TrafficLightCycleSystem>());
                simGroup.AddSystemToUpdateList(world.GetOrCreateSystem<VehicleSimulationSystem>());
            }

            _managerObj = new GameObject("PlayMode_TrafficSimulationManager");
            _manager = _managerObj.AddComponent<TrafficSimulationManager>();
            _manager.AutoStart = false;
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
        [Description("T-17: Spawns 20 vehicle agents, executes ECS simulation, and verifies active movement")]
        public IEnumerator T17_VehicleSimulation_SpawnsAndMovesOnValidLanes()
        {
            string fixturePath = GetFixturePath("simple_crossroad.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            Assert.IsNotNull(network);

            _manager.VehicleCount = 20;
            _manager.TargetSpeedMps = 10.0f; // ~36 km/h
            _manager.InitializeSimulation(network);

            Assert.IsTrue(_manager.IsInitialized, "Simulation manager must be initialized.");
            Assert.AreEqual(20, _manager.ActiveVehicleCount, "Exactly 20 vehicle entities should be spawned.");
            Assert.IsTrue(_manager.ActiveGraphBlob.IsCreated, "Active unmanaged graph blob must exist.");

            // Run simulation across multiple frames
            for (int f = 0; f < 10; f++)
            {
                yield return null;
            }

            // Verify vehicle entities in EntityManager
            var em = World.DefaultGameObjectInjectionWorld.EntityManager;
            var query = em.CreateEntityQuery(typeof(VehicleData));
            var vehicleEntities = query.ToEntityArray(Unity.Collections.Allocator.Temp);

            Assert.AreEqual(20, vehicleEntities.Length, "Entity query should return all 20 vehicle entities.");

            int movingCount = 0;
            foreach (var ent in vehicleEntities)
            {
                var vData = em.GetComponentData<VehicleData>(ent);
                Assert.GreaterOrEqual(vData.Speed, 0f, "Vehicle actual speed must be non-negative.");
                Assert.GreaterOrEqual(vData.CurrentLanePos, 0f, "Vehicle lane position must be non-negative.");
                if (vData.Speed > 0f) movingCount++;
            }

            Assert.Greater(movingCount, 0, "Vehicles should actively be navigating the directed lane graph.");
            vehicleEntities.Dispose();

            // Clean shutdown
            _manager.ClearSimulation();
            Assert.AreEqual(0, _manager.ActiveVehicleCount, "Active vehicle count should be 0 after clear.");
        }

        [UnityTest]
        [Description("T-13: Traffic light cycle system runs and updates phase countdown at signaled junctions")]
        public IEnumerator T13_TrafficLight_CyclesPhases()
        {
            string fixturePath = GetFixturePath("banned_turn.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            Assert.IsNotNull(network);

            _manager.VehicleCount = 5;
            _manager.InitializeSimulation(network);

            var em = World.DefaultGameObjectInjectionWorld.EntityManager;
            var query = em.CreateEntityQuery(typeof(TrafficLightData));
            var lightEntities = query.ToEntityArray(Unity.Collections.Allocator.Temp);

            Assert.Greater(lightEntities.Length, 0, "At least 1 traffic light controller must exist for signaled junction.");

            Entity targetLightEntity = lightEntities[0];
            var initialData = em.GetComponentData<TrafficLightData>(targetLightEntity);
            Assert.IsTrue(initialData.IsRunning);
            float initialCountdown = initialData.Countdown;

            lightEntities.Dispose();

            // Advance simulation for 0.3 seconds
            yield return new WaitForSeconds(0.3f);

            var updatedData = em.GetComponentData<TrafficLightData>(targetLightEntity);
            Assert.Less(updatedData.Countdown, initialCountdown, "Countdown must decrement over simulated time.");

            _manager.ClearSimulation();
        }

        [UnityTest]
        [Description("T-16: Ten consecutive Initialize/Clear cycles leave zero leaked BlobAssets or orphaned entities")]
        public IEnumerator T16_Regeneration_TenCycles_ZeroBlobLeak()
        {
            string fixturePath = GetFixturePath("multilane_split.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            var em = World.DefaultGameObjectInjectionWorld.EntityManager;
            var vehicleQuery = em.CreateEntityQuery(typeof(VehicleData));

            for (int cycle = 0; cycle < 10; cycle++)
            {
                _manager.VehicleCount = 15;
                _manager.InitializeSimulation(network);
                Assert.AreEqual(15, _manager.ActiveVehicleCount);

                yield return null;

                _manager.ClearSimulation();
                Assert.AreEqual(0, _manager.ActiveVehicleCount);
                Assert.AreEqual(0, vehicleQuery.CalculateEntityCount(), $"Orphaned vehicle entities found on cycle {cycle}!");
                Assert.IsFalse(_manager.ActiveGraphBlob.IsCreated, "BlobAsset must be properly disposed after ClearSimulation().");
            }
        }
    }
}
