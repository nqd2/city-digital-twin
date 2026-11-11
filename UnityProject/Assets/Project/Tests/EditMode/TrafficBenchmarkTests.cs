using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Unity.Entities;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// M6-03 Performance and Stress Benchmarking Suite.
    /// Evaluates ECS vehicle simulation throughput, frame times, Burst job execution,
    /// and GC allocations under 50, 100, and 500 vehicle agents.
    /// </summary>
    [TestFixture]
    [Category("Benchmark")]
    public class TrafficBenchmarkTests
    {
        private GameObject _managerObj;
        private TrafficSimulationManager _manager;
        private OsmToRoadNetworkParser _parser;

        [Serializable]
        public class BenchmarkMetrics
        {
            public int VehicleCount;
            public string FixtureName;
            public int MeasuredFrames;
            public double MeanFrameTimeMs;
            public double MinFrameTimeMs;
            public double MaxFrameTimeMs;
            public double P95FrameTimeMs;
            public double P99FrameTimeMs;
            public double SimulationFps;
            public double ThroughputVehiclesPerSec;
            public double GcAllocKbPerFrame;
            public int GcCollectionCount;
            public long TotalMemoryBytes;
            public string HardwareSummary;
            public string TimestampUtc;
        }

        private static readonly List<BenchmarkMetrics> AllResults = new List<BenchmarkMetrics>();

        [SetUp]
        public void Setup()
        {
            _parser = new OsmToRoadNetworkParser();

            if (World.DefaultGameObjectInjectionWorld == null)
            {
                var world = new World("BenchmarkSimulationWorld");
                World.DefaultGameObjectInjectionWorld = world;
                var simGroup = world.GetOrCreateSystemManaged<SimulationSystemGroup>();
                simGroup.AddSystemToUpdateList(world.GetOrCreateSystem<TrafficLightCycleSystem>());
                simGroup.AddSystemToUpdateList(world.GetOrCreateSystem<VehicleSimulationSystem>());
            }

            _managerObj = new GameObject("Benchmark_TrafficSimulationManager");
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
                UnityEngine.Object.DestroyImmediate(_managerObj);
            }
        }

        [OneTimeTearDown]
        public void SaveBenchmarkResults()
        {
            if (AllResults.Count == 0) return;

            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "TestResults");
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            string jsonPath = Path.Combine(outDir, "benchmark_results.json");
            var wrapper = new BenchmarkResultsWrapper { Results = AllResults.ToArray() };
            string json = JsonUtility.ToJson(wrapper, true);
            File.WriteAllText(jsonPath, json);
            UnityEngine.Debug.Log($"[TrafficBenchmarkTests] Benchmark results saved to: {jsonPath}");
        }

        [Serializable]
        private class BenchmarkResultsWrapper
        {
            public BenchmarkMetrics[] Results;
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

            throw new FileNotFoundException($"Cannot locate fixture: {fileName}");
        }

        private static RoadNetworkData CreateBenchmarkNetwork(int numSegments = 60, int lanesPerSegment = 2)
        {
            var network = new RoadNetworkData();
            network.Metadata.OriginLatitude = 50.7753;
            network.Metadata.OriginLongitude = 6.0839;

            for (int s = 0; s < numSegments; s++)
            {
                long segId = 1000 + s;
                ulong osmWayId = (ulong)(2000 + s);
                float xOffset = (s % 10) * 100.0f;
                float zOffset = (s / 10) * 100.0f;

                var seg = new CanonicalRoadSegment
                {
                    SegmentId = segId,
                    OsmWayId = osmWayId,
                    SubSegmentIndex = 0,
                    RoadName = $"Benchmark Arterial {s}",
                    RoadClass = RoadClass.Primary,
                    Oneway = OnewayType.TwoWay,
                    ForwardLaneCount = lanesPerSegment / 2,
                    BackwardLaneCount = lanesPerSegment / 2,
                    TotalLaneCount = lanesPerSegment,
                    TotalWidth = lanesPerSegment * 3.5f,
                    ForwardWidth = (lanesPerSegment / 2) * 3.5f,
                    BackwardWidth = (lanesPerSegment / 2) * 3.5f,
                    SpeedLimitMps = 13.88f,
                    Layer = 0,
                    Polyline = new[]
                    {
                        new Vector3(xOffset, 0, zOffset),
                        new Vector3(xOffset + 80f, 0, zOffset),
                        new Vector3(xOffset + 100f, 0, zOffset)
                    },
                    OsmNodeIds = new ulong[] { (ulong)(s * 10 + 1), (ulong)(s * 10 + 2), (ulong)(s * 10 + 3) },
                    Length = 100f
                };

                for (int l = 0; l < seg.ForwardLaneCount; l++)
                {
                    string laneId = CanonicalLane.GenerateLaneId(seg.SegmentId, +1, l);
                    seg.ForwardLaneIds.Add(laneId);
                    network.Lanes.Add(new CanonicalLane
                    {
                        LaneId = laneId,
                        ParentSegmentId = seg.SegmentId,
                        OsmWayId = osmWayId,
                        RelativeLaneIndex = l,
                        TravelDirection = +1,
                        Width = 3.5f,
                        SpeedLimitMps = 13.88f,
                        Centerline = new[]
                        {
                            new Vector3(xOffset, 0, zOffset + (l + 0.5f) * 3.5f),
                            new Vector3(xOffset + 100f, 0, zOffset + (l + 0.5f) * 3.5f)
                        },
                        Length = 100f
                    });
                }

                for (int l = 0; l < seg.BackwardLaneCount; l++)
                {
                    string laneId = CanonicalLane.GenerateLaneId(seg.SegmentId, -1, l);
                    seg.BackwardLaneIds.Add(laneId);
                    network.Lanes.Add(new CanonicalLane
                    {
                        LaneId = laneId,
                        ParentSegmentId = seg.SegmentId,
                        OsmWayId = osmWayId,
                        RelativeLaneIndex = l,
                        TravelDirection = -1,
                        Width = 3.5f,
                        SpeedLimitMps = 13.88f,
                        Centerline = new[]
                        {
                            new Vector3(xOffset + 100f, 0, zOffset - (l + 0.5f) * 3.5f),
                            new Vector3(xOffset, 0, zOffset - (l + 0.5f) * 3.5f)
                        },
                        Length = 100f
                    });
                }

                network.Segments.Add(seg);
            }

            network.BuildIndexes();
            return network;
        }

        private BenchmarkMetrics ExecuteBenchmark(string networkDesc, int targetVehicles, int measuredFrames = 200, RoadNetworkData customNetwork = null)
        {
            RoadNetworkData network = customNetwork ?? CreateBenchmarkNetwork(Math.Max(30, (targetVehicles / 4) + 10), 2);
            Assert.IsNotNull(network);

            _manager.VehicleCount = targetVehicles;
            _manager.TargetSpeedMps = 11.1f; // 40 km/h
            _manager.InitializeSimulation(network);

            Assert.IsTrue(_manager.IsInitialized);
            int actualVehicles = _manager.ActiveVehicleCount;
            Assert.AreEqual(targetVehicles, actualVehicles, $"Exactly {targetVehicles} vehicles should be spawned.");

            var world = World.DefaultGameObjectInjectionWorld;

            // 1. Warm-up phase (JIT & Burst AOT compilation stabilization)
            for (int w = 0; w < 30; w++)
            {
                world.Update();
            }

            // 2. Measure memory & GC baseline
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            long gcBefore = GC.GetTotalMemory(false);
            int gcCountBefore = GC.CollectionCount(0);

            // 3. Execution profiling
            var frameTimes = new List<double>(measuredFrames);
            var sw = new Stopwatch();

            for (int f = 0; f < measuredFrames; f++)
            {
                sw.Restart();
                world.Update();
                sw.Stop();
                frameTimes.Add(sw.Elapsed.TotalMilliseconds);
            }

            long gcAfter = GC.GetTotalMemory(false);
            int gcCountAfter = GC.CollectionCount(0);

            long totalGcAllocBytes = Math.Max(0, gcAfter - gcBefore);
            double gcAllocKbPerFrame = (double)totalGcAllocBytes / (double)measuredFrames / 1024.0;

            frameTimes.Sort();
            double meanMs = frameTimes.Average();
            double minMs = frameTimes.First();
            double maxMs = frameTimes.Last();
            double p95Ms = frameTimes[(int)(measuredFrames * 0.95)];
            double p99Ms = frameTimes[(int)(measuredFrames * 0.99)];
            double fps = meanMs > 0.0 ? (1000.0 / meanMs) : 9999.0;
            double throughput = meanMs > 0.0 ? (actualVehicles / (meanMs / 1000.0)) : 0.0;

            var metrics = new BenchmarkMetrics
            {
                VehicleCount = actualVehicles,
                FixtureName = networkDesc,
                MeasuredFrames = measuredFrames,
                MeanFrameTimeMs = Math.Round(meanMs, 4),
                MinFrameTimeMs = Math.Round(minMs, 4),
                MaxFrameTimeMs = Math.Round(maxMs, 4),
                P95FrameTimeMs = Math.Round(p95Ms, 4),
                P99FrameTimeMs = Math.Round(p99Ms, 4),
                SimulationFps = Math.Round(fps, 1),
                ThroughputVehiclesPerSec = Math.Round(throughput, 1),
                GcAllocKbPerFrame = Math.Round(gcAllocKbPerFrame, 4),
                GcCollectionCount = gcCountAfter - gcCountBefore,
                TotalMemoryBytes = gcAfter,
                HardwareSummary = $"{SystemInfo.processorType} | {SystemInfo.systemMemorySize} MB RAM | {SystemInfo.graphicsDeviceName}",
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };

            AllResults.Add(metrics);

            UnityEngine.Debug.Log($"[BENCHMARK] {actualVehicles} Vehicles | Mean: {metrics.MeanFrameTimeMs} ms ({metrics.SimulationFps} FPS) | P95: {metrics.P95FrameTimeMs} ms | GC: {metrics.GcAllocKbPerFrame} KB/f | Throughput: {metrics.ThroughputVehiclesPerSec} veh/s");

            _manager.ClearSimulation();
            return metrics;
        }

        [Test]
        [Description("M6-03: Baseline stress benchmark under 50 active vehicle agents")]
        public void Benchmark_050_Vehicles()
        {
            var m = ExecuteBenchmark("Arterial Grid (50 Vehicles)", 50, 200);
            Assert.AreEqual(50, m.VehicleCount, "Exactly 50 vehicles should be active in 50-target scenario.");
            Assert.Less(m.MeanFrameTimeMs, 16.67, "Simulation time for 50 vehicles should be well below 16.6ms (60 FPS budget).");
        }

        [Test]
        [Description("M6-03: Medium load benchmark under 100 active vehicle agents")]
        public void Benchmark_100_Vehicles()
        {
            var m = ExecuteBenchmark("Arterial Grid (100 Vehicles)", 100, 200);
            Assert.AreEqual(100, m.VehicleCount, "Exactly 100 vehicles should be active in 100-target scenario.");
            Assert.Less(m.MeanFrameTimeMs, 33.33, "Simulation time for 100 vehicles should be well below 33.3ms (30 FPS budget).");
        }

        [Test]
        [Description("M6-03: High stress benchmark under 500 active vehicle agents")]
        public void Benchmark_500_Vehicles()
        {
            var m = ExecuteBenchmark("Arterial Grid (500 Vehicles)", 500, 200);
            Assert.AreEqual(500, m.VehicleCount, "Exactly 500 vehicles should be active in 500-target scenario.");
            Assert.Less(m.MeanFrameTimeMs, 50.0, "Simulation time for 500 vehicles should remain within acceptable real-time bounds.");
        }
    }
}
