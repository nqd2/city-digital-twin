using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Unity.Profiling;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Repeatable Jobs + Burst Traffic Simulation CPU and GC Benchmarking Suite.
    /// Runs warm-up + 10 independent seeded runs per fleet size (50, 100, 500, 1000, 2000 vehicles)
    /// with identical map, seed, timestep, and Burst configuration, reporting Median/Mean/P95/P99
    /// simulation CPU time alongside Unity ProfilerRecorder and exact thread-allocation GC metrics.
    /// </summary>
    [TestFixture]
    [Category("Benchmark")]
    public class TrafficBenchmarkTests
    {
        private const int IndependentRuns = 10;
        private const int WarmupStepsPerRun = 15;
        private const int MeasuredStepsPerRun = 60;
        private const uint FixedBenchmarkSeed = 12345u;
        private const float FixedDeltaTimeSec = 1f / 30f;

        [Serializable]
        public class BenchmarkMetrics
        {
            public int VehicleCount;
            public string FixtureName;
            public int IndependentRuns;
            public int WarmupStepsPerRun;
            public int MeasuredFrames;
            public uint Seed;
            public float TimestepSec;
            public double MedianFrameTimeMs;
            public double MeanFrameTimeMs;
            public double MinFrameTimeMs;
            public double MaxFrameTimeMs;
            public double P95FrameTimeMs;
            public double P99FrameTimeMs;
            public double RunMedianMinMs;
            public double RunMedianMaxMs;
            public double SimulationFps;
            public double ThroughputVehiclesPerSec;
            public double GcAllocKbPerFrame;
            public double ThreadAllocBytesPerFrame;
            public double ProfilerGcBytesPerFrame;
            public double ProfilerGcAllocsPerFrame;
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

        [OneTimeSetUp]
        public void ClearResults()
        {
            AllResults.Clear();
        }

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

            var laneMap = net.Lanes.ToDictionary(l => l.LaneId);
            foreach (var j in net.Junctions)
            {
                foreach (var inId in j.IncomingLaneIds)
                {
                    var inL = laneMap[inId];
                    foreach (var outId in j.OutgoingLaneIds)
                    {
                        var outL = laneMap[outId];
                        if (inL.ParentSegmentId == outL.ParentSegmentId) continue;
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

        private static double Percentile(double[] sorted, double p)
        {
            if (sorted == null || sorted.Length == 0) return 0.0;
            int idx = Mathf.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
            return sorted[idx];
        }

        private BenchmarkMetrics RunBenchmark(
            RoadNetworkData network,
            string fixtureName,
            int vehicleCount,
            int runs = IndependentRuns,
            int warmupFrames = WarmupStepsPerRun,
            int measureFrames = MeasuredStepsPerRun)
        {
            var descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(network);
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = FixedBenchmarkSeed;

            int totalMeasured = runs * measureFrames;
            var allFrameTimes = new double[totalMeasured];
            var runMedians = new double[runs];
            var runTimes = new double[measureFrames];
            var sw = new Stopwatch();

            int activeVehicles = 0;
            float lastAvgSpeedKmh = 0f;
            long totalMemDelta = 0L;
            long totalThreadAllocBytes = 0L;
            long totalProfilerGcBytes = 0L;
            long totalProfilerGcAllocs = 0L;
            int totalGcDelta = 0;
            long lastTotalMem = 0L;

            using var gcBytesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            using var gcCountRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocation In Frame Count");

            int writeIdx = 0;
            for (int r = 0; r < runs; r++)
            {
                using (var engine = new TrafficSimulationEngine(
                    descriptor,
                    vehicleCount,
                    13.9f,
                    cfg,
                    initialCapacity: Mathf.Max(2048, vehicleCount + 128)))
                {
                    for (int w = 0; w < warmupFrames; w++)
                    {
                        engine.Step(FixedDeltaTimeSec);
                    }

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();

                    int gcBefore = GC.CollectionCount(0);
                    long memBefore = GC.GetTotalMemory(false);
                    long threadAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                    long profBytesBefore = gcBytesRecorder.Valid ? gcBytesRecorder.CurrentValue : 0L;
                    long profCountBefore = gcCountRecorder.Valid ? gcCountRecorder.CurrentValue : 0L;

                    for (int f = 0; f < measureFrames; f++)
                    {
                        sw.Restart();
                        engine.Step(FixedDeltaTimeSec);
                        sw.Stop();
                        double ms = sw.Elapsed.TotalMilliseconds;
                        runTimes[f] = ms;
                        allFrameTimes[writeIdx++] = ms;
                    }

                    long profBytesAfter = gcBytesRecorder.Valid ? gcBytesRecorder.CurrentValue : 0L;
                    long profCountAfter = gcCountRecorder.Valid ? gcCountRecorder.CurrentValue : 0L;
                    long threadAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                    long memAfter = GC.GetTotalMemory(false);
                    int gcDelta = GC.CollectionCount(0) - gcBefore;

                    totalMemDelta += Math.Max(0L, memAfter - memBefore);
                    totalThreadAllocBytes += Math.Max(0L, threadAllocAfter - threadAllocBefore);
                    totalProfilerGcBytes += Math.Max(0L, profBytesAfter - profBytesBefore);
                    totalProfilerGcAllocs += Math.Max(0L, profCountAfter - profCountBefore);
                    totalGcDelta += Math.Max(0, gcDelta);
                    lastTotalMem = memAfter;
                    activeVehicles = engine.ActiveVehicleCount;
                    lastAvgSpeedKmh = engine.Metrics.AverageSpeedKmh;

                    Array.Sort(runTimes);
                    runMedians[r] = Percentile(runTimes, 0.50);
                }
            }

            Array.Sort(allFrameTimes);
            Array.Sort(runMedians);

            double median = Percentile(allFrameTimes, 0.50);
            double mean = allFrameTimes.Average();
            double p95 = Percentile(allFrameTimes, 0.95);
            double p99 = Percentile(allFrameTimes, 0.99);
            double gcKbPerFrame = totalMemDelta / 1024.0 / totalMeasured;
            double threadBytesPerFrame = (double)totalThreadAllocBytes / totalMeasured;
            double profilerBytesPerFrame = (double)totalProfilerGcBytes / totalMeasured;
            double profilerAllocsPerFrame = (double)totalProfilerGcAllocs / totalMeasured;

            var metrics = new BenchmarkMetrics
            {
                VehicleCount = activeVehicles,
                FixtureName = fixtureName,
                IndependentRuns = runs,
                WarmupStepsPerRun = warmupFrames,
                MeasuredFrames = totalMeasured,
                Seed = FixedBenchmarkSeed,
                TimestepSec = FixedDeltaTimeSec,
                MedianFrameTimeMs = Math.Round(median, 3),
                MeanFrameTimeMs = Math.Round(mean, 3),
                MinFrameTimeMs = Math.Round(allFrameTimes[0], 3),
                MaxFrameTimeMs = Math.Round(allFrameTimes[totalMeasured - 1], 3),
                P95FrameTimeMs = Math.Round(p95, 3),
                P99FrameTimeMs = Math.Round(p99, 3),
                RunMedianMinMs = Math.Round(runMedians[0], 3),
                RunMedianMaxMs = Math.Round(runMedians[runs - 1], 3),
                SimulationFps = median > 0.001 ? Math.Round(1000.0 / median, 1) : 9999.0,
                ThroughputVehiclesPerSec = median > 0.001 ? Math.Round(activeVehicles * (1000.0 / median), 0) : 0.0,
                GcAllocKbPerFrame = Math.Round(gcKbPerFrame, 3),
                ThreadAllocBytesPerFrame = Math.Round(threadBytesPerFrame, 2),
                ProfilerGcBytesPerFrame = Math.Round(profilerBytesPerFrame, 2),
                ProfilerGcAllocsPerFrame = Math.Round(profilerAllocsPerFrame, 3),
                GcCollectionCount = totalGcDelta,
                TotalMemoryBytes = lastTotalMem,
                HardwareSummary = $"{SystemInfo.processorType} ({SystemInfo.processorCount} threads), RAM {SystemInfo.systemMemorySize} MB, Unity {Application.unityVersion}",
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };

            AllResults.Add(metrics);
            UnityEngine.Debug.Log(
                $"[Benchmark] {fixtureName} | Runs={runs}x{measureFrames} | Vehicles={metrics.VehicleCount} | " +
                $"Median={metrics.MedianFrameTimeMs:F3}ms (RunMed {metrics.RunMedianMinMs:F3}..{metrics.RunMedianMaxMs:F3}ms) | " +
                $"Mean={metrics.MeanFrameTimeMs:F3}ms | P95={metrics.P95FrameTimeMs:F3}ms | P99={metrics.P99FrameTimeMs:F3}ms | " +
                $"ThreadAlloc={metrics.ThreadAllocBytesPerFrame:F1}B/step | ProfGC={metrics.ProfilerGcBytesPerFrame:F1}B/step ({metrics.ProfilerGcAllocsPerFrame:F2} allocs/step) | " +
                $"HeapDelta={metrics.GcAllocKbPerFrame:F2}KB/step | AvgSpeed={lastAvgSpeedKmh:F1}km/h");
            return metrics;
        }

        [Test]
        public void Benchmark_50_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 50);
            Assert.Less(m.MedianFrameTimeMs, 16.0, "50 vehicles median sim step must stay well within 16ms budget.");
            Assert.LessOrEqual(m.ThreadAllocBytesPerFrame, 256.0, "50 vehicles hot sim loop must remain near-zero managed allocation.");
        }

        [Test]
        public void Benchmark_100_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 100);
            Assert.Less(m.MedianFrameTimeMs, 16.0, "100 vehicles median sim step must stay well within 16ms budget.");
            Assert.LessOrEqual(m.ThreadAllocBytesPerFrame, 256.0, "100 vehicles hot sim loop must remain near-zero managed allocation.");
        }

        [Test]
        public void Benchmark_500_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 6);
            var m = RunBenchmark(net, "SyntheticGrid6x6", 500);
            Assert.Less(m.MedianFrameTimeMs, 16.0, "500 vehicles median sim step must stay within 16ms budget.");
            Assert.LessOrEqual(m.ThreadAllocBytesPerFrame, 256.0, "500 vehicles hot sim loop must remain near-zero managed allocation.");
        }

        [Test]
        public void Benchmark_1000_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 7);
            var m = RunBenchmark(net, "SyntheticGrid7x7", 1000);
            Assert.Less(m.MedianFrameTimeMs, 16.0, "1000 vehicles median sim step must stay within 16ms budget.");
            Assert.LessOrEqual(m.ThreadAllocBytesPerFrame, 256.0, "1000 vehicles hot sim loop must remain near-zero managed allocation.");
        }

        [Test]
        public void Benchmark_2000_Vehicles()
        {
            var net = CreateGridBenchmarkNetwork(gridSize: 8);
            var m = RunBenchmark(net, "SyntheticGrid8x8", 2000);
            Assert.Less(m.MedianFrameTimeMs, 25.0, "2000 vehicles median sim step must stay under 25ms.");
            Assert.LessOrEqual(m.ThreadAllocBytesPerFrame, 256.0, "2000 vehicles hot sim loop must remain near-zero managed allocation.");
        }
    }
}
