using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Clean-room Jobs + Burst Traffic Simulation Performance & Stress Benchmarking Suite.
    /// Measures frame time (Mean/P95/P99) and GC allocations for 50, 100, 500, 1000, and 2000 vehicles.
    /// </summary>
    [TestFixture]
    [Category("Benchmark")]
    public class TrafficBenchmarkTests
    {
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

        [Serializable]
        private class BenchmarkResultsWrapper
        {
            public BenchmarkMetrics[] Results;
        }

        private static readonly List<BenchmarkMetrics> AllResults = new List<BenchmarkMetrics>();

        [OneTimeTearDown]
        public void SaveBenchmarkResults()
        {
            if (AllResults.Count == 0) return;

            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "TestResults");
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            string jsonPath = Path.Combine(outDir, "benchmark_results.json");
            var wrapper = new BenchmarkResultsWrapper { Results = AllResults.ToArray() };
            File.WriteAllText(jsonPath, JsonUtility.ToJson(wrapper, true));
            UnityEngine.Debug.Log($"[TrafficBenchmarkTests] Benchmark results saved to: {jsonPath}");
        }

        private static RoadNetworkData CreateGridBenchmarkNetwork(int gridSize = 6, float blockLength = 120f, int lanesPerDir = 2)
        {
            var net = new RoadNetworkData();
            net.Metadata.OriginLatitude = 21.028511;
            net.Metadata.OriginLongitude = 105.854444;

            var junctions = new CanonicalJunction[gridSize, gridSize];
            ulong nextNodeId = 1;
            for (int gx = 0; gx < gridSize; gx++)
            {
                for (int gz = 0; gz < gridSize; gz++)
                {
                    var j = new CanonicalJunction
                    {
                        JunctionId = nextNodeId,
                        OsmNodeId = nextNodeId,
                        Position = new Vector3(gx * blockLength, 0f, gz * blockLength),
                        ControlType = ((gx + gz) % 2 == 0) ? TrafficControlType.TrafficSignal : TrafficControlType.Uncontrolled,
                        SignalCycleTime = 45f
                    };
                    junctions[gx, gz] = j;
                    net.Junctions.Add(j);
                    nextNodeId++;
                }
            }

            long segId = 1000;
            ulong wayId = 2000;
            float margin = 8f;

            void AddRoadPair(int ax, int az, int bx, int bz)
            {
                Vector3 pA = junctions[ax, az].Position;
                Vector3 pB = junctions[bx, bz].Position;
                Vector3 dir = (pB - pA).normalized;
                Vector3 right = new Vector3(dir.z, 0f, -dir.x);

                var seg = new CanonicalRoadSegment
                {
                    SegmentId = segId,
                    OsmWayId = wayId,
                    RoadClass = RoadClass.Primary,
                    Oneway = OnewayType.TwoWay,
                    ForwardLaneCount = lanesPerDir,
                    BackwardLaneCount = lanesPerDir,
                    TotalWidth = lanesPerDir * 2 * 3.5f,
                    SpeedLimitMps = 13.9f,
                    PolylineLocal = new[] { pA, pB }
                };
                net.Segments.Add(seg);

                for (int l = 0; l < lanesPerDir; l++)
                {
                    float offset = (l + 0.5f) * 3.5f;
                    // Forward A -> B
                    Vector3 fStart = pA + dir * margin + right * offset;
                    Vector3 fEnd = pB - dir * margin + right * offset;
                    var fLane = new CanonicalLane
                    {
                        LaneId = CanonicalLane.GenerateLaneId(segId, 1, l),
                        ParentSegmentId = segId,
                        OsmWayId = wayId,
                        RelativeLaneIndex = l,
                        TravelDirection = 1,
                        Width = 3.5f,
                        SpeedLimitMps = 13.9f,
                        TurnMask = TurnDirection.All,
                        Centerline = new[] { fStart, (fStart + fEnd) * 0.5f, fEnd },
                        Length = Vector3.Distance(fStart, fEnd)
                    };
                    net.Lanes.Add(fLane);
                    junctions[ax, az].OutgoingLaneIds.Add(fLane.LaneId);
                    junctions[bx, bz].IncomingLaneIds.Add(fLane.LaneId);

                    // Backward B -> A
                    Vector3 bStart = pB - dir * margin - right * offset;
                    Vector3 bEnd = pA + dir * margin - right * offset;
                    var bLane = new CanonicalLane
                    {
                        LaneId = CanonicalLane.GenerateLaneId(segId, -1, l),
                        ParentSegmentId = segId,
                        OsmWayId = wayId,
                        RelativeLaneIndex = l,
                        TravelDirection = -1,
                        Width = 3.5f,
                        SpeedLimitMps = 13.9f,
                        TurnMask = TurnDirection.All,
                        Centerline = new[] { bStart, (bStart + bEnd) * 0.5f, bEnd },
                        Length = Vector3.Distance(bStart, bEnd)
                    };
                    net.Lanes.Add(bLane);
                    junctions[bx, bz].OutgoingLaneIds.Add(bLane.LaneId);
                    junctions[ax, az].IncomingLaneIds.Add(bLane.LaneId);
                }

                segId++;
                wayId++;
            }

            for (int gx = 0; gx < gridSize; gx++)
            {
                for (int gz = 0; gz < gridSize; gz++)
                {
                    if (gx + 1 < gridSize) AddRoadPair(gx, gz, gx + 1, gz);
                    if (gz + 1 < gridSize) AddRoadPair(gx, gz, gx, gz + 1);
                }
            }

            // Connect incoming lanes to all non-U-turn outgoing lanes at each junction
            var laneMap = net.Lanes.ToDictionary(l => l.LaneId);
            foreach (var j in net.Junctions)
            {
                foreach (var inId in j.IncomingLaneIds)
                {
                    var inL = laneMap[inId];
                    foreach (var outId in j.OutgoingLaneIds)
                    {
                        var outL = laneMap[outId];
                        if (inL.ParentSegmentId == outL.ParentSegmentId) continue; // No U-turn
                        if (inL.RelativeLaneIndex == outL.RelativeLaneIndex)
                        {
                            inL.SuccessorLaneIds.Add(outId);
                            outL.PredecessorLaneIds.Add(inId);
                        }
                    }
                }
            }

            return net;
        }

        private BenchmarkMetrics RunBenchmark(RoadNetworkData network, string fixtureName, int vehicleCount, int warmupFrames = 15, int measureFrames = 80)
        {
            var cfg = TrafficConfig.Default;
            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(network), vehicleCount, 13.9f, cfg, initialCapacity: Mathf.Max(2048, vehicleCount + 128)))
            {
                for (int w = 0; w < warmupFrames; w++)
                {
                    engine.Step(1f / 30f);
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                int gcBefore = GC.CollectionCount(0);
                long memBefore = GC.GetTotalMemory(false);

                var frameTimes = new double[measureFrames];
                var sw = new Stopwatch();
                for (int f = 0; f < measureFrames; f++)
                {
                    sw.Restart();
                    engine.Step(1f / 30f);
                    sw.Stop();
                    frameTimes[f] = sw.Elapsed.TotalMilliseconds;
                }

                long memAfter = GC.GetTotalMemory(false);
                int gcDelta = GC.CollectionCount(0) - gcBefore;

                Array.Sort(frameTimes);
                double mean = frameTimes.Average();
                double p95 = frameTimes[Mathf.Clamp((int)(measureFrames * 0.95), 0, measureFrames - 1)];
                double p99 = frameTimes[Mathf.Clamp((int)(measureFrames * 0.99), 0, measureFrames - 1)];
                double gcKbPerFrame = Math.Max(0.0, (memAfter - memBefore) / 1024.0 / measureFrames);

                var metrics = new BenchmarkMetrics
                {
                    VehicleCount = engine.ActiveVehicleCount,
                    FixtureName = fixtureName,
                    MeasuredFrames = measureFrames,
                    MeanFrameTimeMs = Math.Round(mean, 3),
                    MinFrameTimeMs = Math.Round(frameTimes[0], 3),
                    MaxFrameTimeMs = Math.Round(frameTimes[measureFrames - 1], 3),
                    P95FrameTimeMs = Math.Round(p95, 3),
                    P99FrameTimeMs = Math.Round(p99, 3),
                    SimulationFps = mean > 0.001 ? Math.Round(1000.0 / mean, 1) : 9999.0,
                    ThroughputVehiclesPerSec = mean > 0.001 ? Math.Round(engine.ActiveVehicleCount * (1000.0 / mean), 0) : 0.0,
                    GcAllocKbPerFrame = Math.Round(gcKbPerFrame, 3),
                    GcCollectionCount = gcDelta,
                    TotalMemoryBytes = memAfter,
                    HardwareSummary = $"{SystemInfo.processorType} ({SystemInfo.processorCount} threads), RAM {SystemInfo.systemMemorySize} MB, Unity {Application.unityVersion}",
                    TimestampUtc = DateTime.UtcNow.ToString("o")
                };

                AllResults.Add(metrics);
                UnityEngine.Debug.Log(
                    $"[Benchmark] {fixtureName} | Vehicles={metrics.VehicleCount} | Mean={metrics.MeanFrameTimeMs:F3}ms | " +
                    $"P95={metrics.P95FrameTimeMs:F3}ms | P99={metrics.P99FrameTimeMs:F3}ms | GC={metrics.GcAllocKbPerFrame:F2}KB/f | " +
                    $"AvgSpeed={engine.Metrics.AverageSpeedKmh:F1}km/h");
                return metrics;
            }
        }

        [Test]
        public void Benchmark_50_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 50);
            Assert.Less(m.MeanFrameTimeMs, 16.0, "50 vehicles must simulate well within 16ms budget.");
        }

        [Test]
        public void Benchmark_100_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 100);
            Assert.Less(m.MeanFrameTimeMs, 16.0, "100 vehicles must simulate well within 16ms budget.");
        }

        [Test]
        public void Benchmark_500_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 500);
            Assert.Less(m.MeanFrameTimeMs, 16.0, "500 vehicles must simulate within 16ms budget.");
        }

        [Test]
        public void Benchmark_1000_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 7);
            var m = RunBenchmark(net, "SyntheticGrid7x7", 1000);
            Assert.Less(m.MeanFrameTimeMs, 16.0, "1000 vehicles must simulate within 16ms budget.");
        }

        [Test]
        public void Benchmark_2000_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 8);
            var m = RunBenchmark(net, "SyntheticGrid8x8", 2000);
            Assert.Less(m.MeanFrameTimeMs, 25.0, "2000 vehicles must simulate smoothly under 25ms.");
        }
    }
}
