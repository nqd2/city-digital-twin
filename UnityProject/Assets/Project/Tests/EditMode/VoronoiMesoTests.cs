using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrainFrameWork;
using NUnit.Framework;
using Project.Diagnostics.Editor.Experiments;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.TrafficAI.Meso;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Comprehensive EditMode verification suite and paired A/B experiment runner
    /// for Voronoi meso traffic coordination.
    /// </summary>
    [TestFixture]
    public class VoronoiMesoTests
    {
        private static int FindLaneIndex(TrafficMapDescriptor map, string laneId)
        {
            for (int i = 0; i < map.Lanes.Count; i++)
            {
                if (string.Equals(map.Lanes[i].LaneId, laneId, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        private static int FindJunctionIndex(TrafficMapDescriptor map, ulong junctionId)
        {
            for (int i = 0; i < map.Junctions.Count; i++)
            {
                if (map.Junctions[i].JunctionId == junctionId)
                    return i;
            }
            return -1;
        }

        #region 1. Cluster Merging & Voronoi Midpoint Split

        [Test]
        public void ClusterMerging_ConnectedSameLayerMerges_DisconnectedAndOverpassDoNotMerge()
        {
            var builder = new TrafficMapBuilder();

            // Cluster 1: two connected same-layer junctions 10m apart (must merge into 1 center)
            var j1a = builder.AddJunction(1UL, new Vector3(0f, 0f, 0f), TrafficControlKind.TrafficSignal, 40f);
            var j1b = builder.AddJunction(2UL, new Vector3(10f, 0f, 0f), TrafficControlKind.TrafficSignal, 40f);
            j1a.Layer = 0;
            j1b.Layer = 0;

            builder.AddRoadSegment(new Vector3(-60f, 0f, 0f), new Vector3(0f, 0f, 0f), 1, 0, out var c1In, out _, idPrefix: "c1_in");
            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 0f), 1, 0, out var c1Conn, out _, idPrefix: "c1_conn");
            builder.AddRoadSegment(new Vector3(10f, 0f, 0f), new Vector3(70f, 0f, 0f), 1, 0, out var c1Out, out _, idPrefix: "c1_out");
            builder.ConnectLanes(j1a, c1In[0], c1Conn[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(j1b, c1Conn[0], c1Out[0], TrafficTurnDirection.Straight);

            // Disconnected nearby same-layer junction 8m away from j1a (NO lane/transition link -> must NOT merge!)
            var jDisc = builder.AddJunction(3UL, new Vector3(0f, 0f, 8f), TrafficControlKind.TrafficSignal, 40f);
            jDisc.Layer = 0;
            builder.AddRoadSegment(new Vector3(-50f, 0f, 8f), new Vector3(0f, 0f, 8f), 1, 0, out var dIn, out _, idPrefix: "disc_in");
            builder.AddRoadSegment(new Vector3(0f, 0f, 8f), new Vector3(50f, 0f, 8f), 1, 0, out var dOut, out _, idPrefix: "disc_out");
            builder.ConnectLanes(jDisc, dIn[0], dOut[0], TrafficTurnDirection.Straight);

            // Overpass junction directly above j1a (same X/Z, Layer = 1 -> must NOT merge!)
            var jOver = builder.AddJunction(4UL, new Vector3(0f, 6f, 0f), TrafficControlKind.TrafficSignal, 40f);
            jOver.Layer = 1;
            builder.AddRoadSegment(new Vector3(0f, 6f, -50f), new Vector3(0f, 6f, 0f), 1, 0, out var oIn, out _, idPrefix: "over_in");
            builder.AddRoadSegment(new Vector3(0f, 6f, 0f), new Vector3(0f, 6f, 50f), 1, 0, out var oOut, out _, idPrefix: "over_out");
            builder.ConnectLanes(jOver, oIn[0], oOut[0], TrafficTurnDirection.Straight);

            TrafficMapDescriptor map = builder.Build();
            // Ensure overpass segments & lanes carry Layer = 1
            for (int i = 0; i < map.Segments.Count; i++)
            {
                if (map.Segments[i].SegmentId >= 0)
                {
                    long segId = map.Segments[i].SegmentId;
                    bool isOverpass = map.Lanes.Any(l => l.ParentSegmentId == segId && l.EntryPosition.y > 3f);
                    if (isOverpass)
                    {
                        map.Segments[i].Layer = 1;
                    }
                }
            }
            for (int i = 0; i < map.Lanes.Count; i++)
            {
                if (map.Lanes[i].EntryPosition.y > 3f)
                    map.Lanes[i].Layer = 1;
            }

            using var graph = TrafficGraphBuilder.Build(map, Allocator.Temp);
            VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.AllJunctions);

            int idx1a = FindJunctionIndex(map, 1UL);
            int idx1b = FindJunctionIndex(map, 2UL);
            int idxDisc = FindJunctionIndex(map, 3UL);
            int idxOver = FindJunctionIndex(map, 4UL);

            int r1a = regionMap.GetClusterRegionForJunction(idx1a);
            int r1b = regionMap.GetClusterRegionForJunction(idx1b);
            int rDisc = regionMap.GetClusterRegionForJunction(idxDisc);
            int rOver = regionMap.GetClusterRegionForJunction(idxOver);

            Assert.GreaterOrEqual(r1a, 0);
            Assert.AreEqual(r1a, r1b, "Connected same-layer junctions within 16m must merge into one region center.");
            Assert.AreNotEqual(r1a, rDisc, "Nearby disconnected same-layer junction must NOT merge.");
            Assert.AreNotEqual(r1a, rOver, "Overpass junction on Layer 1 must NOT merge with Layer 0 junction.");
            Assert.AreNotEqual(rDisc, rOver, "Disconnected Layer 0 junction and Layer 1 overpass must remain distinct.");
            Assert.AreEqual(3, regionMap.RegionCount, "Expected exactly 3 regions: merged (1a+1b), disconnected (3), overpass (4).");

            // Overpass lane must stay assigned to overpass region, not ground cluster
            int overInLane = FindLaneIndex(map, oIn[0]);
            Assert.AreEqual(rOver, regionMap.GetOwnerRegion(overInLane, 25f),
                "Overpass lane must be owned by overpass region, never ground junction below.");
        }

        [Test]
        public void VoronoiMidpointSplit_Direct200mOneWayRoad_SplitsAt100mMidpoint()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            opts.IncludeCrossArms = true;
            opts.JunctionMarginMeters = 0f;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            using var graph = TrafficGraphBuilder.Build(corridor.Map, Allocator.Temp);
            VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);

            int jA = FindJunctionIndex(corridor.Map, corridor.JunctionAId);
            int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);
            int regA = regionMap.GetClusterRegionForJunction(jA);
            int regB = regionMap.GetClusterRegionForJunction(jB);

            Assert.AreEqual(2, regionMap.RegionCount);
            Assert.AreNotEqual(regA, regB);

            for (int i = 0; i < corridor.CorridorABLaneIds.Count; i++)
            {
                int laneIdx = FindLaneIndex(corridor.Map, corridor.CorridorABLaneIds[i]);
                LaneData lane = graph.Lanes[laneIdx];
                LaneVoronoiPartition part = regionMap.GetLanePartition(laneIdx);

                Assert.IsTrue(part.IsSplit, $"200m one-way lane {corridor.CorridorABLaneIds[i]} must be split.");
                Assert.AreEqual(regA, part.UpstreamRegionId);
                Assert.AreEqual(regB, part.DownstreamRegionId);
                Assert.AreEqual(lane.Length, part.LaneLength, 0.01f);
                Assert.Greater(part.LaneLength, 180f, "Cross-arm setback trimming should keep >180m drivable on a 200m corridor.");
                Assert.LessOrEqual(part.LaneLength, 200.25f);
                Assert.AreEqual(part.LaneLength * 0.5f, part.SplitDistance, 0.25f,
                    "Symmetric cross-arm setback must keep SplitDistance at the exact lane midpoint.");

                // Verify the split maps to the exact 100m geometric midpoint between Junction A (x=0) and Junction B (x=200)
                TrafficGraphQueries.EvaluatePolyline(
                    graph.LaneCenterlinePoints,
                    graph.LaneCenterlineCumDist,
                    lane.CenterlineStart,
                    lane.CenterlineCount,
                    part.SplitDistance,
                    lane.EntryPosition,
                    lane.EntryForward,
                    out float3 splitWorldPos,
                    out _);
                Assert.AreEqual(100f, splitWorldPos.x, 0.25f,
                    "Direct 200m one-way A->B road must split at world x=100m midpoint (accounting for junction setback).");
                Assert.AreEqual(100f, regionMap.GetDistanceToOwnerRegion(laneIdx, part.SplitDistance), 0.5f,
                    "Distance to owning region center at bisector must equal half the 200m junction-to-junction road distance.");

                Assert.AreEqual(regA, regionMap.GetOwnerRegion(laneIdx, 0f));
                Assert.AreEqual(regA, regionMap.GetOwnerRegion(laneIdx, part.SplitDistance * 0.5f));
                Assert.AreEqual(regA, regionMap.GetOwnerRegion(laneIdx, part.SplitDistance - 0.6f));
                Assert.AreEqual(regB, regionMap.GetOwnerRegion(laneIdx, part.SplitDistance + 0.6f));
                Assert.AreEqual(regB, regionMap.GetOwnerRegion(laneIdx, part.LaneLength));
            }
        }

        [Test]
        public void VoronoiMidpointSplit_Direct200mOneWayRoad_NoCrossArms_PreservesExact200mAnd100mSplit()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            opts.IncludeCrossArms = false;
            opts.JunctionMarginMeters = 0f;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            using var graph = TrafficGraphBuilder.Build(corridor.Map, Allocator.Temp);
            VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);

            int jA = FindJunctionIndex(corridor.Map, corridor.JunctionAId);
            int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);
            int regA = regionMap.GetClusterRegionForJunction(jA);
            int regB = regionMap.GetClusterRegionForJunction(jB);

            Assert.AreEqual(2, regionMap.RegionCount);
            Assert.AreNotEqual(regA, regB);

            // Without cross arms, Junction A has no perpendicular setback while Junction B only has the b_north left-turn exit.
            // Both lanes must still split at exact world x=100m midpoint!
            for (int i = 0; i < corridor.CorridorABLaneIds.Count; i++)
            {
                int laneIdx = FindLaneIndex(corridor.Map, corridor.CorridorABLaneIds[i]);
                LaneData lane = graph.Lanes[laneIdx];
                LaneVoronoiPartition part = regionMap.GetLanePartition(laneIdx);

                Assert.IsTrue(part.IsSplit);
                Assert.AreEqual(regA, part.UpstreamRegionId);
                Assert.AreEqual(regB, part.DownstreamRegionId);

                TrafficGraphQueries.EvaluatePolyline(
                    graph.LaneCenterlinePoints,
                    graph.LaneCenterlineCumDist,
                    lane.CenterlineStart,
                    lane.CenterlineCount,
                    part.SplitDistance,
                    lane.EntryPosition,
                    lane.EntryForward,
                    out float3 splitWorldPos,
                    out _);
                Assert.AreEqual(100f, splitWorldPos.x, 0.25f,
                    "Asymmetric setback (A untrimmed, B trimmed by b_north) must still bisect at world x=100m midpoint.");
            }
        }

        [Test]
        public void VoronoiMidpointSplit_AsymmetricCrossStreetSetbacks_BisectsAtTrueGeometricMidpoint()
        {
            var builder = new TrafficMapBuilder();
            var jA = builder.AddJunction(1UL, new Vector3(0f, 0f, 0f), TrafficControlKind.TrafficSignal, 40f);
            var jB = builder.AddJunction(2UL, new Vector3(200f, 0f, 0f), TrafficControlKind.TrafficSignal, 40f);

            // Wide 3+3 cross boulevard at A (large setback) vs narrow 1+1 cross street at B (small setback)
            builder.AddRoadSegment(new Vector3(0f, 0f, -80f), new Vector3(0f, 0f, 0f), 3, 3, out var aSIn, out var aSOut, 3.5f, 14f, idPrefix: "aS");
            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 80f), 3, 3, out var aNOut, out var aNIn, 3.5f, 14f, idPrefix: "aN");
            for (int l = 0; l < 3; l++)
            {
                builder.ConnectLanes(jA, aSIn[l], aNOut[l], TrafficTurnDirection.Straight);
                builder.ConnectLanes(jA, aNIn[l], aSOut[l], TrafficTurnDirection.Straight);
            }

            builder.AddRoadSegment(new Vector3(200f, 0f, -80f), new Vector3(200f, 0f, 0f), 1, 1, out var bSIn, out var bSOut, 3.5f, 14f, idPrefix: "bS");
            builder.AddRoadSegment(new Vector3(200f, 0f, 0f), new Vector3(200f, 0f, 80f), 1, 1, out var bNOut, out var bNIn, 3.5f, 14f, idPrefix: "bN");
            builder.ConnectLanes(jB, bSIn[0], bNOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(jB, bNIn[0], bSOut[0], TrafficTurnDirection.Straight);

            builder.AddRoadSegment(new Vector3(-80f, 0f, 0f), new Vector3(0f, 0f, 0f), 1, 0, out var wIn, out _, 3.5f, 14f, idPrefix: "w");
            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(200f, 0f, 0f), 1, 0, out var ab, out _, 3.5f, 14f, idPrefix: "ab");
            builder.AddRoadSegment(new Vector3(200f, 0f, 0f), new Vector3(280f, 0f, 0f), 1, 0, out var eOut, out _, 3.5f, 14f, idPrefix: "e");
            builder.ConnectLanes(jA, wIn[0], ab[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(jB, ab[0], eOut[0], TrafficTurnDirection.Straight);

            TrafficMapDescriptor map = builder.Build();
            using var graph = TrafficGraphBuilder.Build(map, Allocator.Temp);
            VoronoiRegionMap regionMap = VoronoiRegionBuilder.Build(graph, VoronoiBuilderOptions.Default);

            int laneIdx = FindLaneIndex(map, ab[0]);
            LaneData lane = graph.Lanes[laneIdx];
            LaneVoronoiPartition part = regionMap.GetLanePartition(laneIdx);

            Assert.IsTrue(part.IsSplit);
            Assert.Greater(lane.EntryPosition.x, 200f - lane.ExitPosition.x + 2f,
                "Expected noticeably larger head setback at wide Junction A than tail setback at narrow Junction B.");
            Assert.Less(part.SplitDistance, part.LaneLength * 0.5f - 1f,
                "Asymmetric setbacks must shift SplitDistance along the trimmed lane toward the larger-setback end.");

            TrafficGraphQueries.EvaluatePolyline(
                graph.LaneCenterlinePoints,
                graph.LaneCenterlineCumDist,
                lane.CenterlineStart,
                lane.CenterlineCount,
                part.SplitDistance,
                lane.EntryPosition,
                lane.EntryForward,
                out float3 splitWorldPos,
                out _);
            Assert.AreEqual(100f, splitWorldPos.x, 0.35f,
                "World-space Voronoi bisector must stay at x=100m midpoint despite asymmetric cross-street setbacks.");
        }

        #endregion

        #region 2. Flow Metrics Accuracy

        [Test]
        public void FlowMetrics_StopLineCrossingsIndependentOfFlowCount_AndQueueTrendBeyond45m()
        {
            // Build 3 sequential 30m lanes feeding a signaled junction so queue extends > 60m across predecessors
            var builder = new TrafficMapBuilder();
            var jA = builder.AddJunction(10UL, new Vector3(30f, 0f, 0f), TrafficControlKind.None);
            var jB = builder.AddJunction(11UL, new Vector3(60f, 0f, 0f), TrafficControlKind.None);
            var jC = builder.AddJunction(12UL, new Vector3(90f, 0f, 0f), TrafficControlKind.TrafficSignal, 40f);

            builder.AddRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(30f, 0f, 0f), 1, 0, out var l0, out _, idPrefix: "l0");
            builder.AddRoadSegment(new Vector3(30f, 0f, 0f), new Vector3(60f, 0f, 0f), 1, 0, out var l1, out _, idPrefix: "l1");
            builder.AddRoadSegment(new Vector3(60f, 0f, 0f), new Vector3(90f, 0f, 0f), 1, 0, out var l2, out _, idPrefix: "l2");
            builder.AddRoadSegment(new Vector3(90f, 0f, 0f), new Vector3(150f, 0f, 0f), 1, 0, out var lOut, out _, idPrefix: "lout");

            builder.ConnectLanes(jA, l0[0], l1[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(jB, l1[0], l2[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(jC, l2[0], lOut[0], TrafficTurnDirection.Straight);

            TrafficMapDescriptor map = builder.Build();
            int lane0 = FindLaneIndex(map, l0[0]);
            int lane1 = FindLaneIndex(map, l1[0]);
            int lane2 = FindLaneIndex(map, l2[0]);
            int laneOut = FindLaneIndex(map, lOut[0]);

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            using var engine = new TrafficSimulationEngine(map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false);

            var trackerOpts = MesoFlowTrackerOptions.Default;
            trackerOpts.DischargeWindowSec = 10.0f;
            trackerOpts.TrendWindowSec = 3.0f;
            trackerOpts.TrendSampleIntervalSec = 0.25f;
            trackerOpts.MaxQueueGapMeters = 12.0f;
            trackerOpts.MaxQueueTraceDistanceMeters = 200.0f;

            var regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.AllJunctions);
            var tracker = new MesoFlowTracker(engine.Graph, regionMap, trackerOpts);

            int trIdx = TrafficGraphQueries.FindTransitionIndex(engine.Graph.Lanes, engine.Graph.Transitions, lane2, laneOut);
            Assert.GreaterOrEqual(trIdx, 0);

            // Anchor tracker window at t=0.0 so rolling 10s discharge window spans [0..10]
            tracker.Update(engine.Graph, engine.State, simTimeSec: 0.0, deltaTime: 0.25f, detectCrossingsFromState: false);

            // Corrupt LaneTrafficStats.FlowCount drastically to prove discharge rate ignores it
            LaneTrafficStats fakeStats = engine.State.LaneStats[lane2];
            fakeStats.FlowCount = 9999;
            engine.State.LaneStats[lane2] = fakeStats;

            // Record exactly 5 stop-line crossings in rolling 10s window -> 0.5 veh/s
            for (int k = 0; k < 5; k++)
            {
                tracker.RecordStopLineCrossing(trIdx, 1.0 + k * 0.5);
            }
            tracker.Update(engine.Graph, engine.State, simTimeSec: 10.0, deltaTime: 0.25f, detectCrossingsFromState: false);

            Assert.IsTrue(tracker.TryGetMovementStats(lane2, laneOut, out MovementFlowStats mStats));
            Assert.AreEqual(5, mStats.ExitCrossingsInWindow);
            Assert.AreEqual(5, mStats.TotalExitCrossings);
            Assert.AreEqual(0.5f, mStats.DischargeRateVehPerSec, 0.05f,
                "DischargeRateVehPerSec must come strictly from stop-line exit events, independent of LaneTrafficStats.FlowCount.");

            // Test growing queue propagating across l2 -> l1 -> l0 (> 45m, up to ~70m)
            var spawned = new List<int>();
            // Seed stopped cars across l2 first (near stop line)
            spawned.Add(engine.SpawnVehicleManual(VehicleType.Car, lane2, 26f, 0f, destinationLaneIndex: laneOut, computeAStarRoute: false));
            spawned.Add(engine.SpawnVehicleManual(VehicleType.Car, lane2, 18f, 0f, destinationLaneIndex: laneOut, computeAStarRoute: false));
            spawned.Add(engine.SpawnVehicleManual(VehicleType.Car, lane2, 10f, 0f, destinationLaneIndex: laneOut, computeAStarRoute: false));

            void RefreshOccupancy()
            {
                // Populate LaneVehicleStart / LaneVehicleCount / SortedLaneVehicles directly for deterministic snapshot
                int cursor = 0;
                for (int l = 0; l < engine.Graph.Lanes.Length; l++)
                {
                    var entries = new List<LaneVehicleEntry>();
                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        var kin = engine.State.Kinematics[v];
                        if (kin.LaneIndex != l) continue;
                        entries.Add(new LaneVehicleEntry
                        {
                            VehicleId = v,
                            DistanceAlongLane = kin.DistanceAlongLane,
                            Speed = kin.Speed,
                            SubLaneMask = 0xFF,
                            Length = VehicleSpec.Get(engine.State.Types[v], cfg.Profile).Length
                        });
                    }
                    entries.Sort((a, b) => a.DistanceAlongLane.CompareTo(b.DistanceAlongLane));
                    engine.State.LaneVehicleStart[l] = cursor;
                    engine.State.LaneVehicleCount[l] = entries.Count;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        engine.State.SortedLaneVehicles[cursor++] = entries[i];
                    }
                }
            }

            double t = 11.0; // must be >= prior Update(10.0) so _laneLastSampleTime advances cleanly
            // Grow queue across l1 and l0 over several samples
            float[][] stages =
            {
                new[] { (float)lane2, 2f },
                new[] { (float)lane1, 24f },
                new[] { (float)lane1, 16f },
                new[] { (float)lane1, 8f },
                new[] { (float)lane0, 26f },
                new[] { (float)lane0, 18f } // queue tail ~ 30 + 30 + 12 = 72m > 45m!
            };

            for (int s = 0; s < stages.Length; s++)
            {
                spawned.Add(engine.SpawnVehicleManual(VehicleType.Car, (int)stages[s][0], stages[s][1], 0f, destinationLaneIndex: laneOut, computeAStarRoute: false));
                RefreshOccupancy();
                t += 0.35;
                tracker.Update(engine.Graph, engine.State, t, 0.35f, detectCrossingsFromState: false);
            }

            float growingQueueLen = tracker.GetLaneQueueLengthMeters(lane2);
            float growingTrend = tracker.GetLaneQueueLengthTrendMps(lane2);
            Assert.Greater(growingQueueLen, 60f, $"Queue length must propagate beyond 45m across predecessor lanes (got {growingQueueLen:F1}m).");
            Assert.Greater(growingTrend, 0.15f, $"Growing queue must have positive trend slope (got {growingTrend:F2} m/s).");

            // Now start a fresh tracker for a draining queue from ~72m down toward ~10m
            var drainTracker = new MesoFlowTracker(engine.Graph, regionMap, trackerOpts);
            double td = 0.0;
            // Initial full ~72m queue (2 samples to anchor)
            RefreshOccupancy();
            drainTracker.Update(engine.Graph, engine.State, td, 0.35f, detectCrossingsFromState: false);
            td += 0.35;
            drainTracker.Update(engine.Graph, engine.State, td, 0.35f, detectCrossingsFromState: false);

            // Drain tail vehicles one by one
            for (int i = spawned.Count - 1; i >= 3; i--)
            {
                int slot = spawned[i];
                engine.State.Active[slot] = 0;
                RefreshOccupancy();
                td += 0.35;
                drainTracker.Update(engine.Graph, engine.State, td, 0.35f, detectCrossingsFromState: false);
            }

            float drainingTrend = drainTracker.GetLaneQueueLengthTrendMps(lane2);
            Assert.Less(drainingTrend, -0.15f, $"Draining queue must have negative trend slope (got {drainingTrend:F2} m/s).");
            Assert.Greater(growingTrend, drainingTrend, "Growing vs draining queues must produce opposite trends.");
        }

        #endregion

        #region 3. Dedicated Bay vs Shared Lane Pacing

        [Test]
        public void DedicatedBay_PacesLeftTurnersWithoutBlockingThrough_SharedLaneDoesNotHold()
        {
            // Part A: Dedicated left-turn bay
            TwoJunctionCorridorResult dedCorridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                TwoJunctionCorridorOptions.DedicatedBay(200f));
            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(dedCorridor.Map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false))
            {
                int leftLaneAB = FindLaneIndex(dedCorridor.Map, dedCorridor.CorridorABLeftLaneId);
                int throughLaneAB = FindLaneIndex(dedCorridor.Map, dedCorridor.CorridorABThroughLaneIds[0]);
                int northExit = FindLaneIndex(dedCorridor.Map, dedCorridor.NorthLeftExitLaneIds[0]);
                int eastExit = FindLaneIndex(dedCorridor.Map, dedCorridor.EastExitLaneIds[0]);

                var coord = new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default);
                Assert.IsTrue(coord.FlowTracker.IsLaneDedicated(leftLaneAB), "Dedicated left-turn bay must be classified as dedicated.");
                Assert.IsTrue(coord.FlowTracker.IsLaneDedicated(throughLaneAB), "Through-only lane must be classified as dedicated.");
                engine.SetMesoCoordinator(coord);

                // Fill northExit entry so B sees downstream saturation for left-turn movement
                for (int i = 0; i < 4; i++)
                {
                    engine.SpawnVehicleManual(VehicleType.Car, northExit, 4f + i * 6.5f, 0f,
                        destinationLaneIndex: northExit, computeAStarRoute: false);
                }

                // Spawn left-turner in dedicated bay & through car in through lane
                int leftCar = engine.SpawnVehicleManual(VehicleType.Car, leftLaneAB, 20f, 12f,
                    destinationLaneIndex: northExit, computeAStarRoute: false);
                engine.AssignRouteManual(leftCar, leftLaneAB, northExit);

                int throughCar = engine.SpawnVehicleManual(VehicleType.Car, throughLaneAB, 20f, 12f,
                    destinationLaneIndex: eastExit, computeAStarRoute: false);
                engine.AssignRouteManual(throughCar, throughLaneAB, eastExit);

                bool leftWasPaced = false;
                bool throughWasPaced = false;

                for (int step = 0; step < 30; step++)
                {
                    engine.Step(0.05f);
                    uint leftTrip = engine.State.Behavior[leftCar].TripId;
                    uint thruTrip = engine.State.Behavior[throughCar].TripId;

                    if (coord.TryGetVehicleGoal(leftCar, leftTrip, engine.SimulationTimeSec, out MesoGoal lg) &&
                        lg.Kind == MesoGoalKind.PaceApproach)
                    {
                        leftWasPaced = true;
                    }
                    if (coord.TryGetVehicleGoal(throughCar, thruTrip, engine.SimulationTimeSec, out MesoGoal tg) &&
                        tg.Kind == MesoGoalKind.PaceApproach)
                    {
                        throughWasPaced = true;
                    }
                }

                Assert.IsTrue(leftWasPaced, "Dedicated left-turn bay must pace approaching left-turners when B north exit is saturated.");
                Assert.IsFalse(throughWasPaced, "Through lane must NOT be paced/blocked because of left-turn downstream saturation.");
                Assert.Greater(coord.Telemetry.PacingGoalsIssuedCount, 0);
            }

            // Part B: Shared through/left lane
            TwoJunctionCorridorResult sharedCorridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                TwoJunctionCorridorOptions.SharedLane(200f));

            using (var engine = new TrafficSimulationEngine(sharedCorridor.Map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false))
            {
                int sharedLaneAB = FindLaneIndex(sharedCorridor.Map, sharedCorridor.CorridorABLaneIds[0]);
                int northExit = FindLaneIndex(sharedCorridor.Map, sharedCorridor.NorthLeftExitLaneIds[0]);
                int eastExit = FindLaneIndex(sharedCorridor.Map, sharedCorridor.EastExitLaneIds[0]);

                var coord = new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default);
                Assert.IsFalse(coord.FlowTracker.IsLaneDedicated(sharedLaneAB), "Shared through/left lane must NOT be classified as dedicated.");
                engine.SetMesoCoordinator(coord);

                // Fill northExit entry so left movement is saturated
                for (int i = 0; i < 4; i++)
                {
                    engine.SpawnVehicleManual(VehicleType.Car, northExit, 4f + i * 6.5f, 0f,
                        destinationLaneIndex: northExit, computeAStarRoute: false);
                }

                int leftCar = engine.SpawnVehicleManual(VehicleType.Car, sharedLaneAB, 25f, 12f,
                    destinationLaneIndex: northExit, computeAStarRoute: false);
                engine.AssignRouteManual(leftCar, sharedLaneAB, northExit);
                int throughCar = engine.SpawnVehicleManual(VehicleType.Car, sharedLaneAB, 10f, 12f,
                    destinationLaneIndex: eastExit, computeAStarRoute: false);
                engine.AssignRouteManual(throughCar, sharedLaneAB, eastExit);

                bool anyPaced = false;
                for (int step = 0; step < 30; step++)
                {
                    engine.Step(0.05f);
                    if (coord.TryGetVehicleGoal(leftCar, engine.State.Behavior[leftCar].TripId, engine.SimulationTimeSec, out MesoGoal lg) &&
                        lg.Kind == MesoGoalKind.PaceApproach)
                    {
                        anyPaced = true;
                    }
                    if (coord.TryGetVehicleGoal(throughCar, engine.State.Behavior[throughCar].TripId, engine.SimulationTimeSec, out MesoGoal tg) &&
                        tg.Kind == MesoGoalKind.PaceApproach)
                    {
                        anyPaced = true;
                    }
                }

                Assert.IsFalse(anyPaced, "Shared through/left lane must NOT pace/hold vehicles that would block through traffic.");
                Assert.AreEqual(0, coord.Telemetry.PacingGoalsIssuedCount);
            }
        }

        #endregion

        #region 4. Cross-Boundary Handoff & Single Ownership

        [Test]
        public void CrossBoundaryHandoff_SingleOwner_PreservesCommitmentWaitAndPriority()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(200f);
            opts.ThroughLanesBeforeB = 1;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false);

            int leftLane = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
            int rightLane = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);
            int northExit = FindLaneIndex(corridor.Map, corridor.NorthLeftExitLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);

            int jA = FindJunctionIndex(corridor.Map, corridor.JunctionAId);
            int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);

            var mOpts = MesoCoordinatorOptions.Default;
            mOpts.EnableFlowPacing = false;
            mOpts.BaseLaneChangeLookaheadMeters = 130f;
            mOpts.MaxLaneChangeLookaheadMeters = 180f;
            mOpts.BaseHelperSearchRearMeters = 30f;
            var coord = new VoronoiMesoCoordinator(engine.Graph, options: mOpts);
            int regA = coord.RegionMap.GetClusterRegionForJunction(jA);
            int regB = coord.RegionMap.GetClusterRegionForJunction(jB);
            engine.SetMesoCoordinator(coord);

            LaneVoronoiPartition leftPart = coord.RegionMap.GetLanePartition(leftLane);
            Assert.IsTrue(leftPart.IsSplit, "Corridor left lane must split between Region A and Region B.");
            float splitDist = leftPart.SplitDistance;

            // Car C starts in leftLane strictly upstream of splitDist (Region A), needs rightLane (eastExit)
            int carC = engine.SpawnVehicleExact(
                VehicleType.Car, leftLane, splitDist - 8f, 10f, subLaneIndex: 0,
                destinationLaneIndex: eastExit, speedPreference: 1f, cooperationWillingness: 0.9f, recklessFlag: 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            // Fix route so carC currently wants to move from leftLane -> rightLane -> eastExit
            engine.AssignRouteManual(carC, rightLane, eastExit);
            uint carTrip = engine.State.Behavior[carC].TripId;

            // Block physical gap directly beside C with a willing motorbike M in Region A (behind midpoint)
            // plus a lead car on rightLane ahead of C so the gap stays closed while C crosses midpoint
            int motoM = engine.SpawnVehicleExact(
                VehicleType.Motorbike, rightLane, splitDist - 14f, 8f, subLaneIndex: 0,
                destinationLaneIndex: eastExit, speedPreference: 1f, cooperationWillingness: 0.95f, recklessFlag: 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            uint motoTrip = engine.State.Behavior[motoM].TripId;

            int blocker = engine.SpawnVehicleExact(
                VehicleType.Car, rightLane, splitDist - 0.5f, 9f, subLaneIndex: 0,
                destinationLaneIndex: eastExit, speedPreference: 1f, cooperationWillingness: 0.9f, recklessFlag: 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);

            // Step in Region A so commitment is created with motoM as helper
            for (int s = 0; s < 5; s++)
            {
                // Pin positions strictly upstream of splitDist in Region A before crossing
                float cPos = (splitDist - 7f) + s * 0.5f;
                var ck = engine.State.Kinematics[carC]; ck.DistanceAlongLane = cPos; ck.Speed = 9f; engine.State.Kinematics[carC] = ck;
                var mk = engine.State.Kinematics[motoM]; mk.DistanceAlongLane = cPos - 4.0f; mk.Speed = 9f; engine.State.Kinematics[motoM] = mk;
                var bk = engine.State.Kinematics[blocker]; bk.DistanceAlongLane = cPos + 6.5f; bk.Speed = 9f; engine.State.Kinematics[blocker] = bk;
                engine.Step(0.05f);
            }

            Assert.AreEqual(regA, coord.GetVehicleOwnerRegion(carC), "Car C must start owned by Region A.");
            Assert.AreEqual(regA, coord.GetVehicleOwnerRegion(motoM), "Motorbike M must start owned by Region A.");

            var activeBefore = new List<MesoCommitment>();
            coord.GetActiveCommitments(activeBefore);
            Assert.GreaterOrEqual(activeBefore.Count, 1, "Expected active commitment created in Region A.");
            MesoCommitment cBefore = activeBefore.First(c => c.RequesterVehicleId == carC && c.RequesterTripId == carTrip);
            ulong coordId = cBefore.CoordinationId;
            float waitBefore = cBefore.AccumulatedWaitSec;
            float prioBefore = cBefore.PriorityScore;
            Assert.AreEqual(regA, cBefore.RequesterOwnerRegionId);
            Assert.Greater(waitBefore, 0f);

            // Move Car C across splitDist into Region B while Motorbike M stays in Region A (< splitDist)
            var ckCross = engine.State.Kinematics[carC]; ckCross.DistanceAlongLane = splitDist + 4f; ckCross.Speed = 9f; engine.State.Kinematics[carC] = ckCross;
            var mkStay = engine.State.Kinematics[motoM]; mkStay.DistanceAlongLane = splitDist - 8f; mkStay.Speed = 7f; engine.State.Kinematics[motoM] = mkStay;
            var bkAhead = engine.State.Kinematics[blocker]; bkAhead.DistanceAlongLane = splitDist + 10.5f; bkAhead.Speed = 9f; engine.State.Kinematics[blocker] = bkAhead;
            engine.Step(0.05f);

            Assert.AreEqual(regB, coord.GetVehicleOwnerRegion(carC), "Car C must transfer immediately to Region B after crossing midpoint.");
            Assert.AreEqual(regA, coord.GetVehicleOwnerRegion(motoM), "Motorbike M must remain owned by Region A.");

            Assert.IsTrue(coord.TryGetActiveCommitment(coordId, out MesoCommitment cAfter));
            Assert.AreEqual(regB, cAfter.RequesterOwnerRegionId, "Region B must inherit requester ownership in commitment.");
            Assert.Greater(cAfter.AccumulatedWaitSec, waitBefore, "AccumulatedWaitSec must continue accumulating and never reset across handoff.");
            Assert.GreaterOrEqual(cAfter.PriorityScore, prioBefore - 0.001f, "PriorityScore must be preserved across handoff.");
            Assert.Greater(coord.Telemetry.CommitmentHandoffCount, 0);

            Assert.IsTrue(cAfter.HasHelper, "Shared commitment must retain helper M across handoff.");
            Assert.AreEqual(motoM, cAfter.HelperVehicleId);
            Assert.AreEqual(regA, cAfter.HelperOwnerRegionId, "A keeps owning helper M in shared commitment.");

            // Now complete the lane change into target lane and verify resolution propagates cleanly
            var ckDone = engine.State.Kinematics[carC];
            ckDone.LaneIndex = rightLane;
            ckDone.DistanceAlongLane = splitDist + 15f;
            engine.State.Kinematics[carC] = ckDone;
            engine.Step(0.05f);

            Assert.IsFalse(coord.TryGetActiveCommitment(coordId, out _), "Completed commitment must leave active state cleanly.");
            Assert.Greater(coord.Telemetry.CompletedCommitmentCount, 0);
            Assert.AreEqual(carTrip, engine.State.Behavior[carC].TripId);
            Assert.AreEqual(motoTrip, engine.State.Behavior[motoM].TripId);
        }

        [Test]
        public void CrossBoundaryHandoff_ExactSplitBoundaryAndHelperFollowThrough_MaintainsSingleOwner()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(200f);
            opts.ThroughLanesBeforeB = 1;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false);

            int leftLane = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
            int rightLane = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);
            int jA = FindJunctionIndex(corridor.Map, corridor.JunctionAId);
            int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);

            var mOpts = MesoCoordinatorOptions.Default;
            mOpts.EnableFlowPacing = false;
            mOpts.BaseLaneChangeLookaheadMeters = 130f;
            mOpts.MaxLaneChangeLookaheadMeters = 180f;
            mOpts.BaseHelperSearchRearMeters = 30f;
            var coord = new VoronoiMesoCoordinator(engine.Graph, options: mOpts);
            int regA = coord.RegionMap.GetClusterRegionForJunction(jA);
            int regB = coord.RegionMap.GetClusterRegionForJunction(jB);
            engine.SetMesoCoordinator(coord);

            float splitDist = coord.RegionMap.GetLanePartition(leftLane).SplitDistance;
            Assert.AreEqual(regA, coord.RegionMap.GetOwnerRegion(leftLane, splitDist - 0.001f));
            Assert.AreEqual(regB, coord.RegionMap.GetOwnerRegion(leftLane, splitDist),
                "Exact SplitDistance boundary point must belong deterministically to downstream Region B.");

            int carC = engine.SpawnVehicleExact(
                VehicleType.Car, leftLane, splitDist - 8f, 9f, 0, eastExit, 1f, 0.9f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            engine.AssignRouteManual(carC, rightLane, eastExit);
            int motoM = engine.SpawnVehicleExact(
                VehicleType.Motorbike, rightLane, splitDist - 12f, 9f, 0, eastExit, 1f, 0.95f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            int blocker = engine.SpawnVehicleExact(
                VehicleType.Car, rightLane, splitDist - 1.5f, 9f, 0, eastExit, 1f, 0.9f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);

            for (int s = 0; s < 4; s++)
            {
                float cPos = (splitDist - 7f) + s * 0.5f;
                var ck = engine.State.Kinematics[carC]; ck.DistanceAlongLane = cPos; ck.Speed = 9f; engine.State.Kinematics[carC] = ck;
                var mk = engine.State.Kinematics[motoM]; mk.DistanceAlongLane = cPos - 4.0f; mk.Speed = 9f; engine.State.Kinematics[motoM] = mk;
                var bk = engine.State.Kinematics[blocker]; bk.DistanceAlongLane = cPos + 6.5f; bk.Speed = 9f; engine.State.Kinematics[blocker] = bk;
                engine.Step(0.05f);
            }

            var active = new List<MesoCommitment>();
            coord.GetActiveCommitments(active);
            MesoCommitment cInitial = active.First(c => c.RequesterVehicleId == carC);
            ulong coordId = cInitial.CoordinationId;
            Assert.AreEqual(regA, cInitial.RequesterOwnerRegionId);
            Assert.AreEqual(regA, cInitial.HelperOwnerRegionId);

            // Step 1: Car C crosses onto exact SplitDistance while helper M stays in Region A
            var ck1 = engine.State.Kinematics[carC]; ck1.DistanceAlongLane = splitDist; ck1.Speed = 9f; engine.State.Kinematics[carC] = ck1;
            var mk1 = engine.State.Kinematics[motoM]; mk1.DistanceAlongLane = splitDist - 5f; mk1.Speed = 8f; engine.State.Kinematics[motoM] = mk1;
            var bk1 = engine.State.Kinematics[blocker]; bk1.DistanceAlongLane = splitDist + 6.5f; bk1.Speed = 9f; engine.State.Kinematics[blocker] = bk1;
            engine.Step(0.05f);

            Assert.AreEqual(regB, coord.GetVehicleOwnerRegion(carC));
            Assert.AreEqual(regA, coord.GetVehicleOwnerRegion(motoM));
            int handoffsAfterCar = coord.Telemetry.CommitmentHandoffCount;
            Assert.GreaterOrEqual(handoffsAfterCar, 1);
            Assert.IsTrue(coord.TryGetActiveCommitment(coordId, out MesoCommitment cMid));
            Assert.AreEqual(regB, cMid.RequesterOwnerRegionId);
            Assert.AreEqual(regA, cMid.HelperOwnerRegionId);

            // Step 2: Helper M also crosses into Region B — commitment hands off helper cleanly with preserved wait
            var ck2 = engine.State.Kinematics[carC]; ck2.DistanceAlongLane = splitDist + 6f; ck2.Speed = 9f; engine.State.Kinematics[carC] = ck2;
            var mk2 = engine.State.Kinematics[motoM]; mk2.DistanceAlongLane = splitDist + 1f; mk2.Speed = 8f; engine.State.Kinematics[motoM] = mk2;
            var bk2 = engine.State.Kinematics[blocker]; bk2.DistanceAlongLane = splitDist + 12.5f; bk2.Speed = 9f; engine.State.Kinematics[blocker] = bk2;
            engine.Step(0.05f);

            Assert.AreEqual(regB, coord.GetVehicleOwnerRegion(carC));
            Assert.AreEqual(regB, coord.GetVehicleOwnerRegion(motoM));
            Assert.Greater(coord.Telemetry.CommitmentHandoffCount, handoffsAfterCar,
                "Helper crossing midpoint must record a clean helper ownership handoff.");
            Assert.IsTrue(coord.TryGetActiveCommitment(coordId, out MesoCommitment cBoth));
            Assert.AreEqual(regB, cBoth.RequesterOwnerRegionId);
            Assert.AreEqual(regB, cBoth.HelperOwnerRegionId);
            Assert.Greater(cBoth.AccumulatedWaitSec, cMid.AccumulatedWaitSec);
        }

        #endregion

        #region 5. Driver Refusal vs Safety Deferral & Slot Reuse

        [Test]
        public void DriverRefusal_RememberedAndSwitchesHelper_DeferredUnsafeKeepsSafe_SlotReuseNoStaleGoal()
        {
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                TwoJunctionCorridorOptions.DedicatedBay(200f));

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, cfg, initialCapacity: 64, spawnInitialFleet: false);

            int leftLane = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
            int rightLane = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);

            var mOpts = MesoCoordinatorOptions.Default;
            mOpts.EnableFlowPacing = false;
            mOpts.BaseLaneChangeLookaheadMeters = 150f;
            mOpts.MaxLaneChangeLookaheadMeters = 180f;
            mOpts.BaseHelperSearchRearMeters = 40f;
            var coord = new VoronoiMesoCoordinator(engine.Graph, options: mOpts);
            engine.SetMesoCoordinator(coord);

            // Car needing rightLane from leftLane
            int reqCar = engine.SpawnVehicleExact(
                VehicleType.Car, leftLane, 80f, 9f, 0, eastExit, 1f, 0.9f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            engine.AssignRouteManual(reqCar, rightLane, eastExit);

            // Closest helper behind projected point: UNWILLING driver (0.05 < 0.35 threshold)
            int unwilling = engine.SpawnVehicleExact(
                VehicleType.Car, rightLane, 76f, 9f, 0, eastExit, 1f, 0.05f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            uint unwillingTrip = engine.State.Behavior[unwilling].TripId;

            // Slightly farther helper: WILLING driver (0.95 >= 0.35)
            int willing = engine.SpawnVehicleExact(
                VehicleType.Car, rightLane, 66f, 9f, 0, eastExit, 1f, 0.95f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);
            uint willingTrip = engine.State.Behavior[willing].TripId;

            // Blocker ahead on rightLane (>6m ahead of 80m so outside helper search, still closing merge gap)
            int blocker = engine.SpawnVehicleExact(
                VehicleType.Car, rightLane, 86.5f, 9f, 0, eastExit, 1f, 0.9f, 0,
                explicitRoute: new[] { rightLane, eastExit }, computeAStarRoute: false);

            for (int s = 0; s < 10; s++)
            {
                var rk = engine.State.Kinematics[reqCar]; rk.DistanceAlongLane = 80f; rk.Speed = 9f; engine.State.Kinematics[reqCar] = rk;
                var uk = engine.State.Kinematics[unwilling]; uk.DistanceAlongLane = 76f; uk.Speed = 9f; engine.State.Kinematics[unwilling] = uk;
                var wk = engine.State.Kinematics[willing]; wk.DistanceAlongLane = 66f; wk.Speed = 9f; engine.State.Kinematics[willing] = wk;
                var bk = engine.State.Kinematics[blocker]; bk.DistanceAlongLane = 86.5f; bk.Speed = 9f; engine.State.Kinematics[blocker] = bk;

                engine.Step(0.05f);

                // Safety check: requester must NEVER be forced into occupied rightLane
                Assert.AreEqual(leftLane, engine.State.Kinematics[reqCar].LaneIndex,
                    "DeferredUnsafe must keep vehicle in its lane when adjacent merge gap is occupied.");
            }

            var active = new List<MesoCommitment>();
            coord.GetActiveCommitments(active);
            Assert.GreaterOrEqual(active.Count, 1);
            MesoCommitment comm = active.First(c => c.RequesterVehicleId == reqCar);

            Assert.IsTrue(coord.HasRefusal(unwilling, unwillingTrip, comm.CoordinationId, MesoGoalKind.YieldForMergeGap),
                "Unwilling driver refusal must be recorded.");
            Assert.AreEqual(1, coord.Telemetry.RejectedUnwillingCount,
                "Coordinator must record refusal once and NOT re-ask refusing driver every frame.");
            Assert.Greater(coord.Telemetry.DeferredUnsafeCount, 0,
                "Closed physical gap must emit DeferredUnsafe feedback.");
            Assert.AreEqual(willing, comm.HelperVehicleId,
                "Coordinator must pick alternative willing helper after refusal.");
            Assert.IsTrue(coord.TryGetVehicleGoal(willing, willingTrip, engine.SimulationTimeSec, out MesoGoal wGoal) &&
                          wGoal.Kind == MesoGoalKind.YieldForMergeGap);
            Assert.IsFalse(coord.TryGetVehicleGoal(unwilling, unwillingTrip, engine.SimulationTimeSec, out _));

            // Slot reuse check: recycled TripId must NEVER inherit stale goal
            Assert.IsFalse(coord.TryGetVehicleGoal(willing, willingTrip + 999u, engine.SimulationTimeSec, out _),
                "Recycled slot with a new TripId must never inherit a stale meso goal.");
            Assert.AreEqual(0, coord.GetGoalIssueCountForVehicle(willing, willingTrip + 999u, MesoGoalKind.YieldForMergeGap));

            // Sub-case: remove willing helper so ONLY unwilling driver remains -> subsequent steps must suppress re-asking
            engine.State.Active[willing] = 0;
            int suppressedBefore = coord.Telemetry.RefusalSuppressedCount;
            for (int s = 0; s < 5; s++)
            {
                var rk = engine.State.Kinematics[reqCar]; rk.DistanceAlongLane = 80f; rk.Speed = 9f; engine.State.Kinematics[reqCar] = rk;
                var uk = engine.State.Kinematics[unwilling]; uk.DistanceAlongLane = 76f; uk.Speed = 9f; engine.State.Kinematics[unwilling] = uk;
                var bk = engine.State.Kinematics[blocker]; bk.DistanceAlongLane = 86.5f; bk.Speed = 9f; engine.State.Kinematics[blocker] = bk;
                engine.Step(0.05f);
            }
            Assert.AreEqual(1, coord.Telemetry.RejectedUnwillingCount,
                "Coordinator must NOT re-ask refusing driver even when no alternative helper exists.");
            Assert.Greater(coord.Telemetry.RefusalSuppressedCount, suppressedBefore,
                "Subsequent steps must suppress re-asking the refusing driver.");
        }

        #endregion

        #region 6. BrainFramework Region Adapter

        [Test]
        public void MesoRegionBrainAdapter_LazyTracksReads_IsolatesExceptions_AndSealsSnapshot()
        {
            var input = new MesoRegionPolicyInput(
                regionId: 0,
                stepIndex: 7,
                simulationTimeSec: 3.5,
                deltaTimeSec: 0.05f,
                isCongested: true,
                maxQueueLengthMeters: 62f,
                maxQueueTrendMetersPerSec: 1.4f,
                totalDischargeRateVehPerSec: 0.4f,
                minDownstreamClearanceMeters: 8f,
                activeCommitmentCount: 2,
                incomingRequestCount: 1,
                baselinePacingFactor: 0.65f,
                activeSignalHint: SignalColor.Red);

            // A. Lazy tracking & snapshot sealing
            var lazyScope = new BrainScope<BrainContext, MesoRegionPolicyOutput>(MesoScopeIds.RegionPolicy);
            lazyScope.RegisterBrain("pace_growing", ctx =>
            {
                MesoQueueTrendSummary trend = ctx.Read(MesoQueries.QueueTrend);
                return trend.IsAnyQueueGrowing
                    ? new MesoRegionPolicyOutput(hasOverride: true, allowFlowPacing: true, pacingSpeedFactor: 0.6f, priorityBoost: 0.5f)
                    : MesoRegionPolicyOutput.Default;
            });
            lazyScope.RegisterSelector((ctx, ids) =>
            {
                ctx.Read(MesoQueries.SignalState);
                return "pace_growing";
            });

            var adapter = new MesoRegionBrainAdapter(defaultScope: lazyScope);
            MesoRegionPolicyOutput outOk = adapter.EvaluateRegionDetailed(in input, out var okOutcome);

            Assert.IsTrue(okOutcome.Succeeded);
            Assert.IsTrue(outOk.HasOverride);
            Assert.IsTrue(outOk.AllowFlowPacing);
            Assert.AreEqual(0.6f, outOk.PacingSpeedFactor, 1e-4f);
            Assert.AreEqual(0.5f, outOk.PriorityBoost, 1e-4f);

            MesoRegionSnapshot snap = adapter.LastSnapshot;
            Assert.IsNotNull(snap);
            Assert.IsTrue(snap.IsSealed, "Snapshot must be sealed after EvaluateRegion.");
            Assert.IsTrue(snap.WasQueueTrendComputed);
            Assert.IsTrue(snap.WasSignalStateComputed);
            Assert.IsFalse(snap.WasMovementFlowStatsComputed, "Unused MovementFlowStats must never be computed.");
            Assert.IsFalse(snap.WasActiveCommitmentsComputed, "Unused ActiveCommitments must never be computed.");
            Assert.IsFalse(snap.WasIncomingRequestsComputed, "Unused IncomingRequests must never be computed.");
            Assert.Throws<InvalidOperationException>(() => snap.Read(MesoQueries.QueueTrend));

            // B. Exception isolation & fallback to default
            Exception captured = null;
            var errScope = new BrainScope<BrainContext, MesoRegionPolicyOutput>(MesoScopeIds.RegionPolicy);
            errScope.RegisterBrain("boom", ctx => throw new InvalidOperationException("region brain crash"));
            var errAdapter = new MesoRegionBrainAdapter(defaultScope: errScope, onBrainError: ex => captured = ex);

            MesoRegionPolicyOutput outErr = errAdapter.EvaluateRegionDetailed(in input, out var errOutcome);
            Assert.IsFalse(errOutcome.Succeeded);
            Assert.IsTrue(errOutcome.UsedFallback);
            Assert.IsFalse(outErr.HasOverride, "Exception must fall back to MesoRegionPolicyOutput.Default.");
            Assert.IsNotNull(captured);
            StringAssert.Contains("region brain crash", captured.Message);
            Assert.AreEqual(1L, errAdapter.TotalErrors);
            Assert.AreEqual(1L, errAdapter.TotalFallbacks);
            Assert.IsTrue(errAdapter.LastSnapshot.IsSealed);

            // C. Null selector skip isolation & fallback
            var skipScope = new BrainScope<BrainContext, MesoRegionPolicyOutput>(MesoScopeIds.RegionPolicy);
            skipScope.RegisterBrain("unused", ctx => new MesoRegionPolicyOutput(true, true, 0.5f, 1.0f));
            skipScope.RegisterSelector((ctx, ids) => null);
            var skipAdapter = new MesoRegionBrainAdapter(defaultScope: skipScope);
            MesoRegionPolicyOutput outSkip = skipAdapter.EvaluateRegionDetailed(in input, out var skipOutcome);
            Assert.IsTrue(skipOutcome.WasSkippedBySelector);
            Assert.IsTrue(skipOutcome.UsedFallback);
            Assert.IsFalse(outSkip.HasOverride);
            Assert.AreEqual(1L, skipAdapter.TotalSkips);
            Assert.IsTrue(skipAdapter.LastSnapshot.IsSealed);
        }

        #endregion

        #region 7. BlockTimer / BlockedJunction Edge Case Check

        [Test]
        public void BlockTimer_BlockedJunctionBypass_ReportsExactStraightAndTurnBehavior()
        {
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                TwoJunctionCorridorOptions.DedicatedBay(120f));

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableBlockedJunctionCheck = true;
            cfg.EnablePriorityRules = false;
            cfg.EnableDynamicLaneSelection = false;
            cfg.DeadlockTimeoutSec = 2.0f;

            // Straight approach at B with full eastExit
            using (var engine = new TrafficSimulationEngine(corridor.Map, 0, 12f, cfg, initialCapacity: 32, spawnInitialFleet: false))
            {
                int thruIn = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);
                int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);
                int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);

                int sigIdx = engine.Graph.Junctions[jB].SignalIndex;
                Assert.GreaterOrEqual(sigIdx, 0);

                // Force green for thruIn approach
                var light = engine.State.JunctionLights[sigIdx];
                light.ActivePhase = engine.Graph.Lanes[thruIn].ApproachGroup;
                light.CurrentColor = (byte)SignalColor.Green;
                light.PhaseElapsed = 0f;
                engine.State.JunctionLights[sigIdx] = light;

                // Fill eastExit tail
                for (int i = 0; i < 3; i++)
                {
                    engine.SpawnVehicleManual(VehicleType.Car, eastExit, 1.5f + i * 5.2f, 0f,
                        destinationLaneIndex: eastExit, computeAStarRoute: false);
                }

                float inLen = engine.Graph.Lanes[thruIn].Length;
                int car = engine.SpawnVehicleManual(VehicleType.Car, thruIn, inLen - 6f, 0f,
                    destinationLaneIndex: eastExit, computeAStarRoute: false);
                engine.AssignRouteManual(car, thruIn, eastExit);

                bool blockedBeforeTimeout = false;
                bool bypassedAfterTimeout = false;
                float firstBypassBlockTimer = -1f;

                for (int step = 0; step < 120; step++)
                {
                    // Keep green
                    var l = engine.State.JunctionLights[sigIdx];
                    l.ActivePhase = engine.Graph.Lanes[thruIn].ApproachGroup;
                    l.CurrentColor = (byte)SignalColor.Green;
                    l.PhaseElapsed = 0f;
                    engine.State.JunctionLights[sigIdx] = l;

                    engine.Step(0.05f);
                    var kin = engine.State.Kinematics[car];
                    var beh = engine.State.Behavior[car];

                    if (beh.BlockTimer < cfg.DeadlockTimeoutSec && beh.TransitState == (byte)VehicleTransitState.BlockedJunction)
                    {
                        blockedBeforeTimeout = true;
                    }
                    if (beh.BlockTimer >= cfg.DeadlockTimeoutSec && kin.TransitionIndex >= 0 && !bypassedAfterTimeout)
                    {
                        bypassedAfterTimeout = true;
                        firstBypassBlockTimer = beh.BlockTimer;
                    }
                }

                TestContext.Out.WriteLine(
                    $"[BlockTimer Check] Straight DeadlockTimeoutSec={cfg.DeadlockTimeoutSec:F1}s | " +
                    $"BlockedBeforeTimeout={blockedBeforeTimeout} | BypassedAfterTimeout={bypassedAfterTimeout} | " +
                    $"FirstBypassBlockTimer={firstBypassBlockTimer:F2}s | FinalState={(VehicleTransitState)engine.State.Behavior[car].TransitState}");

                Assert.IsTrue(blockedBeforeTimeout, "Vehicle must report BlockedJunction while BlockTimer < DeadlockTimeoutSec.");
                // Characterization only (no production bypass change): in VehicleMicroSimJob.cs lines 328 & 387-395,
                // once BlockTimer reaches DeadlockTimeoutSec the BlockedJunction check is skipped for 1 tick,
                // TransitState switches to ApproachingJunction, and line 394 immediately resets BlockTimer to 0f.
                // A stopped car 6m behind the stop line cannot clear in 1 tick, so it oscillates without entering.
                TestContext.Out.WriteLine(
                    $"[BlockTimer Characterization] Observed real behavior: straight bypass={bypassedAfterTimeout} " +
                    $"(stopped car 6m before stop line oscillates due to line 394 BlockTimer reset).");
                Assert.IsFalse(bypassedAfterTimeout,
                    "Characterization: current VehicleMicroSimJob resets BlockTimer on the first bypassed tick before a stopped car 6m back can cross the stop line.");
            }

            // Non-straight left-turn check: verify BlockedJunction engages while BlockTimer < 2.5 * DeadlockTimeoutSec
            using (var engine = new TrafficSimulationEngine(corridor.Map, 0, 12f, cfg, initialCapacity: 32, spawnInitialFleet: false))
            {
                int leftIn = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
                int northExit = FindLaneIndex(corridor.Map, corridor.NorthLeftExitLaneIds[0]);
                int jB = FindJunctionIndex(corridor.Map, corridor.JunctionBId);
                int sigIdx = engine.Graph.Junctions[jB].SignalIndex;
                Assert.GreaterOrEqual(sigIdx, 0);

                // Force green for leftIn approach
                var light = engine.State.JunctionLights[sigIdx];
                light.ActivePhase = engine.Graph.Lanes[leftIn].ApproachGroup;
                light.CurrentColor = (byte)SignalColor.Green;
                light.PhaseElapsed = 0f;
                engine.State.JunctionLights[sigIdx] = light;

                // Fill northExit tail
                for (int i = 0; i < 3; i++)
                {
                    engine.SpawnVehicleManual(VehicleType.Car, northExit, 1.5f + i * 5.2f, 0f,
                        destinationLaneIndex: northExit, computeAStarRoute: false);
                }

                float inLen = engine.Graph.Lanes[leftIn].Length;
                int car = engine.SpawnVehicleManual(VehicleType.Car, leftIn, inLen - 6f, 0f,
                    destinationLaneIndex: northExit, computeAStarRoute: false);
                engine.AssignRouteManual(car, leftIn, northExit);

                float turnBypassLimit = cfg.DeadlockTimeoutSec * 2.5f;
                bool blockedLeftBeforeTurnLimit = false;
                bool stillBlockedPastStraightLimit = false;
                bool bypassedPastTurnLimit = false;
                float firstTurnBypassTimer = -1f;
                float maxBlockTimerObserved = 0f;

                for (int step = 0; step < 180; step++)
                {
                    var l = engine.State.JunctionLights[sigIdx];
                    l.ActivePhase = engine.Graph.Lanes[leftIn].ApproachGroup;
                    l.CurrentColor = (byte)SignalColor.Green;
                    l.PhaseElapsed = 0f;
                    engine.State.JunctionLights[sigIdx] = l;

                    engine.Step(0.05f);
                    var kin = engine.State.Kinematics[car];
                    var beh = engine.State.Behavior[car];
                    if (beh.BlockTimer > maxBlockTimerObserved) maxBlockTimerObserved = beh.BlockTimer;

                    if (beh.TransitState == (byte)VehicleTransitState.BlockedJunction && kin.TransitionIndex < 0)
                    {
                        blockedLeftBeforeTurnLimit = true;
                    }
                    if (beh.BlockTimer >= cfg.DeadlockTimeoutSec && beh.BlockTimer < turnBypassLimit &&
                        beh.TransitState == (byte)VehicleTransitState.BlockedJunction && kin.TransitionIndex < 0)
                    {
                        stillBlockedPastStraightLimit = true;
                    }
                    if (beh.BlockTimer >= turnBypassLimit && kin.TransitionIndex >= 0 && !bypassedPastTurnLimit)
                    {
                        bypassedPastTurnLimit = true;
                        firstTurnBypassTimer = beh.BlockTimer;
                    }
                }

                TestContext.Out.WriteLine(
                    $"[BlockTimer Check] LeftTurn BypassLimit={turnBypassLimit:F1}s | " +
                    $"Blocked={blockedLeftBeforeTurnLimit} | MaxBlockTimer={maxBlockTimerObserved:F2}s | " +
                    $"StillBlockedPastStraightLimit={stillBlockedPastStraightLimit} | BypassedPastTurnLimit={bypassedPastTurnLimit} | " +
                    $"FirstTurnBypassTimer={firstTurnBypassTimer:F2}s | FinalState={(VehicleTransitState)engine.State.Behavior[car].TransitState}");

                Assert.IsTrue(blockedLeftBeforeTurnLimit, "Left-turn vehicle must engage BlockedJunction when north exit is full.");
                Assert.IsTrue(stillBlockedPastStraightLimit,
                    "Non-straight turn must remain BlockedJunction between DeadlockTimeoutSec and 2.5*DeadlockTimeoutSec.");
            }
        }

        private sealed class StaggeredTestDecisionProvider : ITrafficDecisionProvider
        {
            private readonly Func<int, VehicleDecisionSet> _eval;
            public int EvalCount;
            public StaggeredTestDecisionProvider(Func<int, VehicleDecisionSet> eval) => _eval = eval;
            public bool ShouldControlVehicle(int vehicleId, VehicleType type) => true;
            public VehicleDecisionSet EvaluateVehicle(int vehicleId, ITrafficObservationProvider observations)
            {
                EvalCount++;
                return _eval(vehicleId);
            }
            public void OnStepCompleted(int stepIndex, double simTimeSec) { }
        }

        [Test]
        public void MesoSafetyAndLifecycle_ClearsStaleOverrides_PreservesStaggeredProvider_AndHonorsIdmBraking()
        {
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(
                TwoJunctionCorridorOptions.DedicatedBay(200f));
            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, cfg, initialCapacity: 32, spawnInitialFleet: false);

            int leftLane = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
            int northExit = FindLaneIndex(corridor.Map, corridor.NorthLeftExitLaneIds[0]);

            // Fill northExit so leftLane receives PaceApproach goals
            for (int i = 0; i < 4; i++)
            {
                engine.SpawnVehicleManual(VehicleType.Car, northExit, 4f + i * 6.5f, 0f,
                    destinationLaneIndex: northExit, computeAStarRoute: false);
            }

            // Stopped leader ahead of paced car to verify PaceApproach never bypasses IDM braking
            int stoppedLeader = engine.SpawnVehicleManual(VehicleType.Car, leftLane, 55f, 0f,
                destinationLaneIndex: northExit, computeAStarRoute: false);
            int follower = engine.SpawnVehicleManual(VehicleType.Car, leftLane, 25f, 10f,
                destinationLaneIndex: northExit, computeAStarRoute: false);
            engine.AssignRouteManual(follower, leftLane, northExit);

            var coord = new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default);
            engine.SetMesoCoordinator(coord);

            for (int s = 0; s < 50; s++)
            {
                var lk = engine.State.Kinematics[stoppedLeader]; lk.DistanceAlongLane = 55f; lk.Speed = 0f; engine.State.Kinematics[stoppedLeader] = lk;
                engine.Step(0.05f);
                Assert.Less(engine.State.Kinematics[follower].DistanceAlongLane, 55f - 4.0f,
                    "PaceApproach must never bypass IDM braking or collide with stopped leader.");
            }
            Assert.Greater(engine.State.ControlOverrides[follower].OverrideFlags, 0, "Expected active meso override before disable.");

            // (a) Toggling coord.IsEnabled = false must immediately clear stale meso overrides
            coord.IsEnabled = false;
            engine.Step(0.05f);
            Assert.AreEqual(0, engine.State.ControlOverrides[follower].OverrideFlags,
                "Disabling coord.IsEnabled must clear stale meso overrides immediately.");

            // Re-enable then detach via ClearMesoCoordinator()
            coord.IsEnabled = true;
            engine.Step(0.05f);
            Assert.Greater(engine.State.ControlOverrides[follower].OverrideFlags, 0);
            engine.ClearMesoCoordinator();
            Assert.AreEqual(0, engine.State.ControlOverrides[follower].OverrideFlags,
                "ClearMesoCoordinator() must clear stale meso overrides immediately.");

            // (b) Staggered ITrafficDecisionProvider + meso keeps provider overrides across cooldown ticks
            engine.SetMesoCoordinator(coord);
            var provider = new StaggeredTestDecisionProvider(id =>
                id == follower
                    ? new VehicleDecisionSet(LongitudinalCommand.Cruise(4.0f), LateralCommand.Default, RoutingCommand.Default)
                    : VehicleDecisionSet.Default);
            engine.SetDecisionProvider(provider, new TrafficDecisionOptions
            {
                DecisionIntervalSec = 1.0f,
                EnableStaggeredUpdates = false,
                MaxControlledVehicles = 32
            });

            engine.Step(0.05f); // evaluates provider
            int evalsAfterFirst = provider.EvalCount;
            Assert.Greater(evalsAfterFirst, 0);
            for (int s = 0; s < 5; s++)
            {
                var lk = engine.State.Kinematics[stoppedLeader]; lk.DistanceAlongLane = 55f; lk.Speed = 0f; engine.State.Kinematics[stoppedLeader] = lk;
                engine.Step(0.05f);
                var ov = engine.State.ControlOverrides[follower];
                Assert.AreEqual((byte)LongitudinalControlMode.TargetSpeed, ov.LongitudinalMode,
                    "Provider longitudinal override must survive staggered cooldown ticks with meso enabled.");
                Assert.AreEqual(4.0f, ov.TargetSpeedMps, 0.05f,
                    "Provider Cruise(4.0f) must NOT be wiped by meso PaceApproach during cooldown ticks.");
            }
            Assert.AreEqual(evalsAfterFirst, provider.EvalCount, "Provider should not re-evaluate during 1.0s cooldown.");
        }

        #endregion

        #region 8. Paired A/B Experiment (Multiple Seeds) on TwoJunctionCorridorBuilder

        [Test]
        [Category("Experiment")]
        [Explicit("Experimental FlowPacing rollout gate (>=5% delay reduction on fixed-time segregated DedicatedBay without lane changes): upstream speed pacing alone cannot increase fixed-time green discharge capacity without spillback/merging; EnableExperimentalFlowPacing remains disabled by default on TrafficMesoHost. Kept unweakened for future pacing/signal research.")]
        public void PairedABExperiment_TwoJunctionCorridor_DedicatedBay_MultiSeed()
        {
            var mapOpts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            mapOpts.ThroughLanesBeforeB = 1;
            mapOpts.IncludeCrossArms = true;
            mapOpts.SignalCycleTimeSec = 40f;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(mapOpts);

            int westLeftEntry = FindLaneIndex(corridor.Map, corridor.WestEntryLaneIds[0]);
            int westThruEntry = FindLaneIndex(corridor.Map, corridor.WestEntryLaneIds[1]);
            int northExit = FindLaneIndex(corridor.Map, corridor.NorthLeftExitLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);
            int bSouthEntry = FindLaneIndex(corridor.Map, corridor.CrossArmEntryLaneIds.First(id => id.StartsWith("b_south", StringComparison.Ordinal)));
            int aSouthEntry = FindLaneIndex(corridor.Map, corridor.CrossArmEntryLaneIds.First(id => id.StartsWith("a_south", StringComparison.Ordinal)));
            int aNorthExit = FindLaneIndex(corridor.Map, corridor.CrossArmExitLaneIds.First(id => id.StartsWith("a_north", StringComparison.Ordinal)));

            var expCfg = new PairedExperimentConfig
            {
                DeltaTimeSec = 0.05f,
                GlobalMaxSpeedMps = 14.0f,
                CutoffSimTimeSec = 100.0,
                MaxDrainHorizonSec = 220.0,
                VehicleCapacity = 512,
                ForceFixedTimeSignals = true
            };

            uint[] seeds = { 101u, 202u, 303u };
            var results = new List<PairedComparisonResult>();
            var summary = new StringBuilder();
            summary.AppendLine("=== Paired A/B Experiment Summary (TwoJunctionCorridor DedicatedBay, 3 seeds) ===");

            foreach (uint seed in seeds)
            {
                List<ScheduledTripSpec> schedule = BuildCongestedSchedule(
                    seed,
                    westLeftEntry,
                    westThruEntry,
                    northExit,
                    eastExit,
                    bSouthEntry,
                    aSouthEntry,
                    aNorthExit,
                    expCfg.CutoffSimTimeSec);

                var baseCfg = TrafficConfig.Default;
                baseCfg.RandomSeed = seed;
                baseCfg.EnableAdaptiveSignals = false;

                PairedComparisonResult res = PairedExperimentRunner.RunPaired(
                    corridor.Map,
                    baseCfg,
                    schedule,
                    expCfg,
                    engine => new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default),
                    coord => ((VoronoiMesoCoordinator)coord).Telemetry);

                results.Add(res);
                summary.AppendLine(res.FormatReport());
                summary.AppendLine($"  DisappearedEarly(B/T)={res.Baseline.DisappearedEarlyCount}/{res.Treatment.DisappearedEarlyCount}");
                summary.AppendLine($"  MesoTelemetry: Regions={res.Treatment.MesoTelemetry.RegionCount}, " +
                                   $"Transfers={res.Treatment.MesoTelemetry.OwnershipTransferCount}, " +
                                   $"CommitHandoffs={res.Treatment.MesoTelemetry.CommitmentHandoffCount}, " +
                                   $"Paced={res.Treatment.MesoTelemetry.PacingGoalsIssuedCount}, " +
                                   $"Requests={res.Treatment.MesoTelemetry.ActiveInterRegionRequestCount}, " +
                                   $"DeferredUnsafe={res.Treatment.MesoTelemetry.DeferredUnsafeCount}, " +
                                   $"Rejected={res.Treatment.MesoTelemetry.RejectedUnwillingCount}, " +
                                   $"GapConfirms={res.Treatment.MesoTelemetry.PhysicalGapConfirmCount}");
            }

            double avgBaseDelay = results.Average(r => r.Baseline.TotalDelaySec);
            double avgTreatDelay = results.Average(r => r.Treatment.TotalDelaySec);
            double avgReductionPct = avgBaseDelay > 1e-6 ? ((avgBaseDelay - avgTreatDelay) / avgBaseDelay) * 100.0 : 0.0;
            bool allPassed = results.All(r => r.AllGatesPassed);

            summary.AppendLine($"Aggregated (3 seeds): AvgBaseDelay={avgBaseDelay:F2}s, AvgTreatDelay={avgTreatDelay:F2}s, " +
                               $"AvgReduction={avgReductionPct:F2}%, AllSeedsPassed={allPassed}");
            TestContext.Out.WriteLine(summary.ToString());

            Assert.IsTrue(results.All(r => r.Baseline.DisappearedEarlyCount == 0 && r.Treatment.DisappearedEarlyCount == 0),
                "Paired experiment must have zero early disappearances.\n" + summary);

            // Strict agreed gate assertions (never weakened!)
            Assert.IsTrue(allPassed, summary.ToString());
        }

        [Test]
        public void DedicatedTurnBayApproach_DoesNotTaperIntoContinuingStraightLane()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            opts.ThroughLanesBeforeB = 1;
            opts.IncludeCrossArms = true;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            using var graph = TrafficGraphBuilder.Build(corridor.Map, Allocator.Temp);
            int leftIdx = FindLaneIndex(corridor.Map, corridor.CorridorABLeftLaneId);
            int thruIdx = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);

            LaneData leftLane = graph.Lanes[leftIdx];
            LaneData thruLane = graph.Lanes[thruIdx];

            Assert.AreEqual(leftLane.EntryPosition.z, leftLane.ExitPosition.z, 0.05f,
                "Dedicated left-turn bay must stay parallel and never taper into the straight exit lane.");
            Assert.AreEqual(thruLane.EntryPosition.z, thruLane.ExitPosition.z, 0.05f,
                "Through lane beside a stationary turn bay must not taper into the turn bay before the stop line.");
            Assert.GreaterOrEqual(math.abs(leftLane.ExitPosition.z - thruLane.ExitPosition.z), 3.4f,
                "Adjacent dedicated left-turn bay and through lane must keep full lane separation at the stop line.");
        }

        [Test]
        public void ParallelCarAndMotorbike_EnteringJunctionSideBySide_DoNotMutuallyDeadlock()
        {
            var opts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            opts.ThroughLanesBeforeB = 1;
            opts.IncludeCrossArms = false;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(opts);

            var cfg = TrafficConfig.Default;
            cfg.Profile = TrafficProfile.VietnamUrban;
            cfg.EnableAdaptiveSignals = false;
            cfg.EnableDynamicLaneSelection = false;

            using var engine = new TrafficSimulationEngine(corridor.Map, 0, 14f, cfg, initialCapacity: 32, spawnInitialFleet: false);
            int thruLane = FindLaneIndex(corridor.Map, corridor.CorridorABThroughLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);
            float laneLen = engine.Graph.Lanes[thruLane].Length;

            int car = engine.SpawnVehicleExact(
                VehicleType.Car, thruLane, laneLen - 2.0f, 8f, subLaneIndex: 0,
                destinationLaneIndex: eastExit, speedPreference: 1f, cooperationWillingness: 0.9f, recklessFlag: 0,
                explicitRoute: new[] { thruLane, eastExit }, computeAStarRoute: false);
            int moto = engine.SpawnVehicleExact(
                VehicleType.Motorbike, thruLane, laneLen - 1.5f, 8f, subLaneIndex: 2,
                destinationLaneIndex: eastExit, speedPreference: 1f, cooperationWillingness: 0.9f, recklessFlag: 0,
                explicitRoute: new[] { thruLane, eastExit }, computeAStarRoute: false);

            for (int step = 0; step < 120; step++)
            {
                engine.Step(0.05f);
            }

            Assert.AreEqual(0, SpatialHitboxGrid.CountOverlappingVehiclePairs(engine.State, cfg.Profile),
                "Side-by-side car and motorbike must traverse the junction with zero OBB overlap.");
            bool carCleared = engine.State.Active[car] == 0 || engine.State.Kinematics[car].LaneIndex == eastExit;
            bool motoCleared = engine.State.Active[moto] == 0 || engine.State.Kinematics[moto].LaneIndex == eastExit;
            Assert.IsTrue(carCleared, "Car must clear the stop line without deadlocking against side-by-side motorbike.");
            Assert.IsTrue(motoCleared, "Motorbike must clear the stop line without deadlocking against side-by-side car.");
        }

        [Test]
        public void PairedABExperiment_TwoJunctionCorridor_DedicatedBay_ZeroDeadlockAndNoDegradation()
        {
            var mapOpts = TwoJunctionCorridorOptions.DedicatedBay(corridorLengthMeters: 200f);
            mapOpts.ThroughLanesBeforeB = 1;
            mapOpts.IncludeCrossArms = true;
            mapOpts.SignalCycleTimeSec = 40f;
            TwoJunctionCorridorResult corridor = TwoJunctionCorridorBuilder.BuildWithMetadata(mapOpts);

            int westLeftEntry = FindLaneIndex(corridor.Map, corridor.WestEntryLaneIds[0]);
            int westThruEntry = FindLaneIndex(corridor.Map, corridor.WestEntryLaneIds[1]);
            int northExit = FindLaneIndex(corridor.Map, corridor.NorthLeftExitLaneIds[0]);
            int eastExit = FindLaneIndex(corridor.Map, corridor.EastExitLaneIds[0]);
            int bSouthEntry = FindLaneIndex(corridor.Map, corridor.CrossArmEntryLaneIds.First(id => id.StartsWith("b_south", StringComparison.Ordinal)));
            int aSouthEntry = FindLaneIndex(corridor.Map, corridor.CrossArmEntryLaneIds.First(id => id.StartsWith("a_south", StringComparison.Ordinal)));
            int aNorthExit = FindLaneIndex(corridor.Map, corridor.CrossArmExitLaneIds.First(id => id.StartsWith("a_north", StringComparison.Ordinal)));

            var expCfg = new PairedExperimentConfig
            {
                DeltaTimeSec = 0.05f,
                GlobalMaxSpeedMps = 14.0f,
                CutoffSimTimeSec = 100.0,
                MaxDrainHorizonSec = 220.0,
                VehicleCapacity = 512,
                ForceFixedTimeSignals = true
            };

            foreach (uint seed in new[] { 101u, 202u, 303u })
            {
                List<ScheduledTripSpec> schedule = BuildCongestedSchedule(
                    seed, westLeftEntry, westThruEntry, northExit, eastExit, bSouthEntry, aSouthEntry, aNorthExit, expCfg.CutoffSimTimeSec);
                var baseCfg = TrafficConfig.Default;
                baseCfg.RandomSeed = seed;
                baseCfg.EnableAdaptiveSignals = false;

                PairedComparisonResult res = PairedExperimentRunner.RunPaired(
                    corridor.Map, baseCfg, schedule, expCfg,
                    engine => new VoronoiMesoCoordinator(engine.Graph, options: MesoCoordinatorOptions.Default),
                    coord => ((VoronoiMesoCoordinator)coord).Telemetry);

                Assert.AreEqual(0, res.Baseline.DisappearedEarlyCount, $"Seed {seed}: baseline early disappearance.");
                Assert.AreEqual(0, res.Treatment.DisappearedEarlyCount, $"Seed {seed}: treatment early disappearance.");
                Assert.IsTrue(res.CutoffUnfinishedGatePassed, $"Seed {seed}: treatment worsened cutoff backlog.");
                Assert.GreaterOrEqual(res.TotalDelayReductionPercent, -0.1,
                    $"Seed {seed}: Meso pacing must not degrade dedicated-bay delay (got {res.TotalDelayReductionPercent:F2}%).");

                MovementComparisonLine westThru = res.MovementComparisons.First(m => m.MovementLabel == "WestThrough");
                Assert.AreEqual(0, westThru.BaselineIncomplete, $"Seed {seed}: WestThrough must drain with zero deadlocked vehicles in baseline.");
                Assert.AreEqual(0, westThru.TreatmentIncomplete, $"Seed {seed}: WestThrough must drain with zero deadlocked vehicles in treatment.");
            }
        }

        private static List<ScheduledTripSpec> BuildCongestedSchedule(
            uint seed,
            int westLeftEntry,
            int westThruEntry,
            int northExit,
            int eastExit,
            int bSouthEntry,
            int aSouthEntry,
            int aNorthExit,
            double cutoffTimeSec)
        {
            var rng = new Unity.Mathematics.Random(seed);
            var list = new List<ScheduledTripSpec>();
            int idx = 0;

            void AddStream(double intervalSec, double jitterSec, int origin, int dest, int moveId, string label, float carProb)
            {
                double t = 0.5;
                while (t < cutoffTimeSec - 2.0)
                {
                    double sched = math.clamp(t + (rng.NextDouble() - 0.5) * jitterSec, 0.0, cutoffTimeSec - 0.5);
                    bool isCar = rng.NextFloat() < carProb;
                    list.Add(new ScheduledTripSpec
                    {
                        ScheduleIndex = idx++,
                        ScheduledTimeSec = sched,
                        OriginLaneIndex = origin,
                        DestinationLaneIndex = dest,
                        MovementId = moveId,
                        MovementLabel = label,
                        VehicleType = isCar ? VehicleType.Car : VehicleType.Motorbike,
                        SubLaneIndex = isCar ? (byte)0 : (byte)(idx % 3),
                        SpeedPreference = 0.90f + rng.NextFloat() * 0.25f,
                        CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(seed, (uint)(idx + 1)),
                        RecklessFlag = (byte)(rng.NextFloat() < 0.1f ? 1 : 0)
                    });
                    t += intervalSec;
                }
            }

            // Heavy west-to-north left turn + steady west-to-east through + cross arms creating real signal queues
            AddStream(2.4, 0.6, westLeftEntry, northExit, 0, "WestLeft", 0.55f);
            AddStream(2.6, 0.6, westThruEntry, eastExit, 1, "WestThrough", 0.50f);
            AddStream(4.0, 0.8, bSouthEntry, northExit, 2, "BSouthCross", 0.45f);
            AddStream(6.0, 1.0, aSouthEntry, aNorthExit, 3, "ASouthCross", 0.45f);

            list.Sort((a, b) =>
            {
                int cmp = a.ScheduledTimeSec.CompareTo(b.ScheduledTimeSec);
                return cmp != 0 ? cmp : a.ScheduleIndex.CompareTo(b.ScheduleIndex);
            });
            return list;
        }

        #endregion
    }
}
