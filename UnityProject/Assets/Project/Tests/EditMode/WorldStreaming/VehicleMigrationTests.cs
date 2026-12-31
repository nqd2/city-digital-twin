using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Traffic.Meso;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class VehicleMigrationTests
    {
        [Test]
        public void EpochSwap_MigratesSurvivingVehiclesByCanonicalLane_RebindsVoronoiMeso_AndPreservesZeroAllocBurstStep()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData monolithic = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(monolithic, grid);
            var topology = new CrossChunkTopologyGraph();
            foreach (ChunkCoord coord in source.AvailableChunks)
            {
                topology.RegisterChunk(source.LoadChunkAsync(coord).GetAwaiter().GetResult());
            }

            // Start engine on initial subset (all chunks except the last one)
            var initialChunks = new List<ChunkCoord>();
            for (int i = 0; i < source.AvailableChunks.Count - 1; i++)
            {
                initialChunks.Add(source.AvailableChunks[i]);
            }

            RoadNetworkData initialNet = topology.BuildStitchedNetwork(initialChunks);
            TrafficMapDescriptor initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(initialNet);

            var config = TrafficConfig.Default;
            config.RandomSeed = 12345u;

            using (var engine = new TrafficSimulationEngine(initialDesc, targetVehicleCount: 60, globalMaxSpeedMps: 13.9f, config))
            {
                // Attach Voronoi Meso coordinator on initial graph
                var initialMeso = new VoronoiMesoCoordinator(engine.Graph);
                engine.SetMesoCoordinator(initialMeso);

                for (int s = 0; s < 10; s++) engine.Step(1f / 30f);

                // Record pre-swap active TripIds
                var preTripIds = new HashSet<uint>();
                for (int v = 0; v < engine.State.Capacity; v++)
                {
                    if (engine.State.Active[v] != 0) preTripIds.Add(engine.State.Behavior[v].TripId);
                }
                Assert.Greater(preTripIds.Count, 0, "Expected active vehicles before epoch swap.");

                // Trigger epoch swap expanding to ALL chunks via SimulationResidencyCoordinator
                var policy = ChunkResidencyPolicy.Default;
                policy.SimEnterRadiusMeters = 1000f;
                policy.SimExitRadiusMeters = 1200f;

                var coordinator = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: 0,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                bool swapped = coordinator.TickAtStepBoundary(
                    new StreamingAnchorState(Vector3.zero), grid, in policy, topology, engine);

                Assert.IsTrue(swapped, "Expected epoch swap when simulation window expanded.");
                Assert.AreEqual(1, coordinator.CurrentEpochNumber);
                Assert.Greater(coordinator.LastMigrationResult.MigratedVehicles, 0,
                    "Surviving vehicles must migrate into epoch N+1.");
                Assert.IsNotNull(engine.MesoCoordinator, "VoronoiMesoCoordinator must be re-bound on epoch N+1.");

                // Verify every migrated vehicle retained a pre-swap TripId and valid finite kinematics
                for (int v = 0; v < engine.State.Capacity; v++)
                {
                    if (engine.State.Active[v] == 0) continue;
                    var kin = engine.State.Kinematics[v];
                    Assert.GreaterOrEqual(kin.LaneIndex, 0);
                    Assert.Less(kin.LaneIndex, engine.Graph.Lanes.Length);
                    Assert.IsTrue(math.all(math.isfinite(kin.Position)), "Migrated vehicle position must be finite.");
                    Assert.IsTrue(preTripIds.Contains(engine.State.Behavior[v].TripId),
                        "Migrated vehicle must preserve its pre-swap TripId.");
                }

                // Step with Meso re-bound
                for (int s = 0; s < 10; s++) engine.Step(1f / 30f);

                // Verify pure Burst hot loop remains 0 B/step after epoch swap
                engine.ClearMesoCoordinator();
                engine.Step(1f / 30f); // warm-up
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int s = 0; s < 10; s++) engine.Step(1f / 30f);
                long after = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(0L, after - before, "Burst hot loop must allocate 0 bytes/step after epoch swap.");
            }
        }

        [Test]
        public void EpochSwap_MidJunctionTraversal_At25_50_90Percent_PreservesPoseCurveRouteAndIdentityAcrossSlotAndLaneReordering()
        {
            // Build base 4-way unsignaled crossroad (contains both +1 forward and -1 backward lanes on 4 arms)
            TrafficMapDescriptor baseDesc = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 75f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.None);

            // Build an equivalent descriptor with REVERSED lane & segment order + extra disposable peripheral segment
            // so epoch N+1 permutes every LaneIndex and TransitionIndex and compacts vehicle slots.
            TrafficMapDescriptor reorderedDesc = BuildPermutedCrossroadDescriptor(baseDesc, includeExtraDummySegment: false);
            TrafficMapDescriptor initialWithDummyDesc = BuildPermutedCrossroadDescriptor(baseDesc, includeExtraDummySegment: true);

            float[] targetRatios = { 0.25f, 0.50f, 0.90f };

            // Test straight, left turn, right turn, and opposite (-1) travel direction transitions!
            using (TrafficGraphData probeGraph = TrafficGraphBuilder.Build(initialWithDummyDesc, Allocator.Persistent))
            {
                var selectedTransitions = SelectRepresentativeJunctionTransitions(probeGraph);
                Assert.GreaterOrEqual(selectedTransitions.Count, 4,
                    "Expected straight, left, right, and backward-direction transitions in 4-way crossroad.");

                foreach (var trCase in selectedTransitions)
                {
                    foreach (float targetRatio in targetRatios)
                    {
                        VerifyMidJunctionSwapCase(
                            initialWithDummyDesc,
                            reorderedDesc,
                            trCase.Label,
                            trCase.FromSegmentId,
                            trCase.FromTravelDir,
                            trCase.ToSegmentId,
                            trCase.ToTravelDir,
                            targetRatio);
                    }
                }
            }
        }

        private struct TransitionTestCase
        {
            public string Label;
            public long FromSegmentId;
            public int FromTravelDir;
            public long ToSegmentId;
            public int ToTravelDir;
        }

        private static List<TransitionTestCase> SelectRepresentativeJunctionTransitions(TrafficGraphData graph)
        {
            var results = new List<TransitionTestCase>();
            bool gotStraight = false, gotLeft = false, gotRight = false, gotBackwardDir = false;

            for (int t = 0; t < graph.Transitions.Length; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.CurveLength < 4.0f) continue;

                LaneData fromLane = graph.Lanes[tr.FromLaneIndex];
                LaneData toLane = graph.Lanes[tr.ToLaneIndex];
                if (fromLane.ParentSegmentId == 9999L || toLane.ParentSegmentId == 9999L) continue;

                float crossY = fromLane.ExitForward.x * toLane.EntryForward.z - fromLane.ExitForward.z * toLane.EntryForward.x;
                float dot = fromLane.ExitForward.x * toLane.EntryForward.x + fromLane.ExitForward.z * toLane.EntryForward.z;

                if (!gotStraight && fromLane.TravelDirection == 1 && dot > 0.9f)
                {
                    gotStraight = true;
                    results.Add(new TransitionTestCase
                    {
                        Label = "Forward_Straight",
                        FromSegmentId = fromLane.ParentSegmentId,
                        FromTravelDir = fromLane.TravelDirection,
                        ToSegmentId = toLane.ParentSegmentId,
                        ToTravelDir = toLane.TravelDirection
                    });
                }
                else if (!gotLeft && fromLane.TravelDirection == 1 && dot < 0.5f && dot > -0.5f && crossY > 0.5f)
                {
                    gotLeft = true;
                    results.Add(new TransitionTestCase
                    {
                        Label = "Forward_TurnA",
                        FromSegmentId = fromLane.ParentSegmentId,
                        FromTravelDir = fromLane.TravelDirection,
                        ToSegmentId = toLane.ParentSegmentId,
                        ToTravelDir = toLane.TravelDirection
                    });
                }
                else if (!gotRight && fromLane.TravelDirection == 1 && dot < 0.5f && dot > -0.5f && crossY < -0.5f)
                {
                    gotRight = true;
                    results.Add(new TransitionTestCase
                    {
                        Label = "Forward_TurnB",
                        FromSegmentId = fromLane.ParentSegmentId,
                        FromTravelDir = fromLane.TravelDirection,
                        ToSegmentId = toLane.ParentSegmentId,
                        ToTravelDir = toLane.TravelDirection
                    });
                }
                else if (!gotBackwardDir && fromLane.TravelDirection == -1 && math.abs(crossY) > 0.5f)
                {
                    gotBackwardDir = true;
                    results.Add(new TransitionTestCase
                    {
                        Label = "BackwardDir_Turn",
                        FromSegmentId = fromLane.ParentSegmentId,
                        FromTravelDir = fromLane.TravelDirection,
                        ToSegmentId = toLane.ParentSegmentId,
                        ToTravelDir = toLane.TravelDirection
                    });
                }
            }

            return results;
        }

        private static TrafficMapDescriptor BuildPermutedCrossroadDescriptor(
            TrafficMapDescriptor source,
            bool includeExtraDummySegment)
        {
            var copy = new TrafficMapDescriptor
            {
                Metadata = source.Metadata
            };

            if (includeExtraDummySegment)
            {
                copy.Segments.Add(new TrafficSegmentDescriptor
                {
                    SegmentId = 9999L,
                    OsmWayId = 9999UL,
                    RoadClass = TrafficRoadClass.Residential,
                    IsOneway = true,
                    SpeedLimitMps = 10f,
                    ForwardLaneCount = 1
                });
                copy.Lanes.Add(new TrafficLaneDescriptor
                {
                    LaneId = "dummy_seg_9999_fwd_0",
                    ParentSegmentId = 9999L,
                    OsmWayId = 9999UL,
                    RelativeLaneIndex = 0,
                    TravelDirection = 1,
                    Width = 3.5f,
                    SpeedLimitMps = 10f,
                    AllowedTurnMask = 0xFFu,
                    CenterlinePoints = new List<Vector3> { new Vector3(300f, 0f, 300f), new Vector3(360f, 0f, 300f) },
                    EntryPosition = new Vector3(300f, 0f, 300f),
                    ExitPosition = new Vector3(360f, 0f, 300f),
                    EntryForward = Vector3.right,
                    ExitForward = Vector3.right,
                    IsBoundaryEntry = true,
                    IsBoundaryExit = true
                });
            }

            // Reverse segments & lanes if !includeExtraDummySegment so LaneIndex order differs completely!
            if (includeExtraDummySegment)
            {
                copy.Segments.AddRange(source.Segments);
                copy.Lanes.AddRange(source.Lanes);
            }
            else
            {
                for (int i = source.Segments.Count - 1; i >= 0; i--) copy.Segments.Add(source.Segments[i]);
                for (int i = source.Lanes.Count - 1; i >= 0; i--) copy.Lanes.Add(source.Lanes[i]);
            }

            copy.Junctions.AddRange(source.Junctions);
            copy.Restrictions.AddRange(source.Restrictions);
            copy.BuildIndexes();
            return copy;
        }

        private static int FindCanonicalLane(TrafficGraphData graph, long segId, int travelDir, int relIdx = 0)
        {
            for (int i = 0; i < graph.Lanes.Length; i++)
            {
                LaneData l = graph.Lanes[i];
                if (l.ParentSegmentId == segId && l.TravelDirection == travelDir && l.RelativeLaneIndex == relIdx)
                    return i;
            }
            return -1;
        }

        private static void VerifyMidJunctionSwapCase(
            TrafficMapDescriptor initialDesc,
            TrafficMapDescriptor swappedDesc,
            string label,
            long fromSegId,
            int fromDir,
            long toSegId,
            int toDir,
            float targetCurveRatio)
        {
            const float dt = 1f / 30f;
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 12345u;
            cfg.EnableDynamicLaneSelection = false;

            using (var swappedEngine = new TrafficSimulationEngine(initialDesc, 0, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: false))
            using (var controlEngine = new TrafficSimulationEngine(initialDesc, 0, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: false))
            {
                swappedEngine.AutoManageDemand = false;
                controlEngine.AutoManageDemand = false;

                int dummyLane = FindCanonicalLane(swappedEngine.Graph, 9999L, 1, 0);
                int fromLane = FindCanonicalLane(swappedEngine.Graph, fromSegId, fromDir, 0);
                int toLane = FindCanonicalLane(swappedEngine.Graph, toSegId, toDir, 0);
                Assert.GreaterOrEqual(dummyLane, 0);
                Assert.GreaterOrEqual(fromLane, 0);
                Assert.GreaterOrEqual(toLane, 0);

                // Slot 0 gets a dummy vehicle on segment 9999 (which leaves the window on swap),
                // so our test Car starts in odd slot 1 and compacts into even slot 0 on swap!
                int dummySlotA = swappedEngine.SpawnVehicleExact(
                    VehicleType.Motorbike, dummyLane, 5f, 4f, 0, dummyLane, 1.0f, 0.5f, 0, new[] { dummyLane }, false);
                int dummySlotB = controlEngine.SpawnVehicleExact(
                    VehicleType.Motorbike, dummyLane, 5f, 4f, 0, dummyLane, 1.0f, 0.5f, 0, new[] { dummyLane }, false);
                Assert.AreEqual(0, dummySlotA);
                Assert.AreEqual(0, dummySlotB);

                float startDist = math.max(1f, swappedEngine.Graph.Lanes[fromLane].Length - 4.0f);
                int carSlotA = swappedEngine.SpawnVehicleExact(
                    VehicleType.Car, fromLane, startDist, 7.5f, 0, toLane, 1.0f, 0.5f, 0, new[] { fromLane, toLane }, false);
                int carSlotB = controlEngine.SpawnVehicleExact(
                    VehicleType.Car, fromLane, startDist, 7.5f, 0, toLane, 1.0f, 0.5f, 0, new[] { fromLane, toLane }, false);
                Assert.AreEqual(1, carSlotA);
                Assert.AreEqual(1, carSlotB);

                uint expectedTripId = swappedEngine.State.Behavior[carSlotA].TripId;

                // Step both engines identically until the Car reaches targetCurveRatio inside the junction curve.
                bool reachedRatio = false;
                for (int step = 0; step < 90; step++)
                {
                    swappedEngine.Step(dt);
                    controlEngine.Step(dt);

                    VehicleKinematics k = swappedEngine.State.Kinematics[carSlotA];
                    if (k.TransitionIndex >= 0)
                    {
                        float curveLen = swappedEngine.Graph.Transitions[k.TransitionIndex].CurveLength;
                        if (curveLen > 0.1f && (k.DistanceAlongCurve / curveLen) >= targetCurveRatio)
                        {
                            reachedRatio = true;
                            break;
                        }
                    }
                }

                Assert.IsTrue(reachedRatio, $"[{label}@{targetCurveRatio:P0}] Car did not reach target junction curve progress.");

                // Instant 1: Pre-swap snapshot
                VehicleKinematics preKin = swappedEngine.State.Kinematics[carSlotA];
                VehicleBehaviorState preBeh = swappedEngine.State.Behavior[carSlotA];
                Assert.GreaterOrEqual(preKin.TransitionIndex, 0);
                Assert.AreEqual((byte)VehicleTransitState.TraversingJunction, preBeh.TransitState);

                // Force epoch swap into permuted graph (where dummy segment 9999 is absent -> slot 1 compacts to slot 0, and lane indices permute!)
                TrafficGraphData candidateGraph = TrafficGraphBuilder.Build(swappedDesc, Allocator.Persistent);
                TrafficGraphMigrationResult mig = swappedEngine.SwapGraphAndMigrate(candidateGraph);
                Assert.AreEqual(1, mig.MigratedVehicles, $"[{label}@{targetCurveRatio:P0}] Expected Car to migrate.");
                Assert.AreEqual(1, mig.RetiredVehicles, $"[{label}@{targetCurveRatio:P0}] Expected dummy slot-0 vehicle to retire.");

                // Locate migrated Car by TripId (must NOT rely on old slot index!)
                int migratedSlot = -1;
                for (int v = 0; v < swappedEngine.State.Capacity; v++)
                {
                    if (swappedEngine.State.Active[v] != 0 && swappedEngine.State.Behavior[v].TripId == expectedTripId)
                    {
                        migratedSlot = v;
                        break;
                    }
                }
                Assert.AreEqual(0, migratedSlot, $"[{label}@{targetCurveRatio:P0}] Expected Car to compact from slot 1 to slot 0.");

                // Instant 2: Immediately after swap, BEFORE stepping physics
                VehicleKinematics postImmediateKin = swappedEngine.State.Kinematics[migratedSlot];
                VehicleBehaviorState postImmediateBeh = swappedEngine.State.Behavior[migratedSlot];

                Assert.GreaterOrEqual(postImmediateKin.TransitionIndex, 0,
                    $"[{label}@{targetCurveRatio:P0}] Mid-junction vehicle lost its active TransitionIndex on graph swap!");
                Assert.AreEqual((byte)VehicleTransitState.TraversingJunction, postImmediateBeh.TransitState,
                    $"[{label}@{targetCurveRatio:P0}] Mid-junction vehicle lost TraversingJunction state on graph swap!");

                float immediatePosError = math.distance(preKin.Position, postImmediateKin.Position);
                Assert.LessOrEqual(immediatePosError, 0.01f,
                    $"[{label}@{targetCurveRatio:P0}] Immediate swap position jumped by {immediatePosError:F4} m (limit 0.01 m)!");

                float dotHeading = math.clamp(math.dot(math.normalizesafe(preKin.Forward), math.normalizesafe(postImmediateKin.Forward)), -1f, 1f);
                float immediateAngleDeg = math.degrees(math.acos(dotHeading));
                Assert.LessOrEqual(immediateAngleDeg, 0.5f,
                    $"[{label}@{targetCurveRatio:P0}] Immediate swap heading jumped by {immediateAngleDeg:F3} deg (limit 0.5 deg)!");

                float3 matrixPos = swappedEngine.State.InstanceMatrices[migratedSlot].c3.xyz;
                float renderMatrixError = math.distance(postImmediateKin.Position + new float3(0f, 0.04f, 0f), matrixPos);
                Assert.LessOrEqual(renderMatrixError, 0.01f,
                    $"[{label}@{targetCurveRatio:P0}] Render InstanceMatrix was not updated to restored junction pose ({renderMatrixError:F4} m)!");

                // Default Car visual color bucket must remain anchored to TripId across odd (1) -> even (0) slot compaction!
                int preBucket = Project.Visualization.Rendering.TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Car, preBeh.TripId);
                int postBucket = Project.Visualization.Rendering.TrafficVisualRenderer.ResolveVehicleBucket(VehicleType.Car, postImmediateBeh.TripId);
                Assert.AreEqual(preBucket, postBucket,
                    $"[{label}@{targetCurveRatio:P0}] Car visual color bucket changed after slot compaction!");

                // Instant 3: One physics step after swap vs control engine (no swap)
                swappedEngine.Step(dt);
                controlEngine.Step(dt);

                int swappedAfterSlot = -1;
                for (int v = 0; v < swappedEngine.State.Capacity; v++)
                {
                    if (swappedEngine.State.Active[v] != 0 && swappedEngine.State.Behavior[v].TripId == expectedTripId)
                    {
                        swappedAfterSlot = v;
                        break;
                    }
                }
                Assert.GreaterOrEqual(swappedAfterSlot, 0);

                VehicleKinematics step1Swapped = swappedEngine.State.Kinematics[swappedAfterSlot];
                VehicleKinematics step1Control = controlEngine.State.Kinematics[carSlotB];
                Assert.IsTrue(math.all(math.isfinite(step1Swapped.Position)));

                float step1VsControlError = math.distance(step1Control.Position, step1Swapped.Position);
                Assert.LessOrEqual(step1VsControlError, 0.02f,
                    $"[{label}@{targetCurveRatio:P0}] First physics step after swap diverged from unswapped control by {step1VsControlError:F4} m!");
            }
        }

        [Test]
        public void SwapGraphAndMigrate_RejectsBrokenActiveTraversal_AndRollsBackOnInjectedMesoFailureWithoutLeaks()
        {
            TrafficMapDescriptor fullCrossroad = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 75f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.None);

            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 12345u;
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(fullCrossroad, 0, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: false))
            {
                engine.AutoManageDemand = false;
                engine.SetMesoCoordinator(new VoronoiMesoCoordinator(engine.Graph));

                LaneTransition tr = engine.Graph.Transitions[0];
                int fromLane = tr.FromLaneIndex;
                int toLane = tr.ToLaneIndex;
                long outgoingSegId = engine.Graph.Lanes[toLane].ParentSegmentId;

                float startDist = math.max(1f, engine.Graph.Lanes[fromLane].Length - 3.5f);
                int slot = engine.SpawnVehicleExact(
                    VehicleType.Car, fromLane, startDist, 7.5f, 0, toLane, 1.0f, 0.5f, 0, new[] { fromLane, toLane }, false);
                Assert.AreEqual(0, slot);

                // Drive into middle of junction curve
                for (int s = 0; s < 60; s++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Kinematics[slot].TransitionIndex >= 0 &&
                        engine.State.Kinematics[slot].DistanceAlongCurve >= tr.CurveLength * 0.4f)
                    {
                        break;
                    }
                }
                Assert.GreaterOrEqual(engine.State.Kinematics[slot].TransitionIndex, 0);

                uint savedTripId = engine.State.Behavior[slot].TripId;
                float3 savedPos = engine.State.Kinematics[slot].Position;
                int savedLaneCount = engine.Graph.Lanes.Length;
                IMesoCoordinator savedMeso = engine.MesoCoordinator;

                // 1. Build a broken candidate descriptor that drops the active turn's outgoing segment!
                var brokenDesc = new TrafficMapDescriptor { Metadata = fullCrossroad.Metadata };
                foreach (var seg in fullCrossroad.Segments)
                {
                    if (seg.SegmentId != outgoingSegId) brokenDesc.Segments.Add(seg);
                }
                foreach (var l in fullCrossroad.Lanes)
                {
                    if (l.ParentSegmentId != outgoingSegId) brokenDesc.Lanes.Add(l);
                }
                brokenDesc.Junctions.AddRange(fullCrossroad.Junctions);
                brokenDesc.BuildIndexes();

                TrafficGraphData brokenCandidate = TrafficGraphBuilder.Build(brokenDesc, Allocator.Persistent);
                TrafficGraphMigrationResult rejected = engine.SwapGraphAndMigrate(brokenCandidate);
                Assert.IsTrue(rejected.WasRejected, "Candidate missing outgoing lane of active junction traversal must be rejected.");
                Assert.IsFalse(brokenCandidate.IsCreated, "Rejected candidate graph native buffers must be disposed once.");
                Assert.AreEqual(savedLaneCount, engine.Graph.Lanes.Length, "Old graph must stay active after rejection.");
                Assert.AreSame(savedMeso, engine.MesoCoordinator, "Existing MesoCoordinator must remain intact after rejection.");
                Assert.AreEqual(savedTripId, engine.State.Behavior[slot].TripId);
                Assert.LessOrEqual(math.distance(savedPos, engine.State.Kinematics[slot].Position), 1e-5f);

                // 2. Inject failure inside mesoRebuildFactory on a valid candidate graph and verify clean rollback
                TrafficGraphData validCandidate = TrafficGraphBuilder.Build(fullCrossroad, Allocator.Persistent);
                Assert.Throws<InvalidOperationException>(() =>
                {
                    engine.SwapGraphAndMigrate(validCandidate, _ => throw new InvalidOperationException("Injected Meso failure"));
                });
                Assert.IsFalse(validCandidate.IsCreated, "Failed candidate graph must be disposed on exception rollback.");
                Assert.IsTrue(engine.Graph.IsCreated, "Live engine graph must survive exception rollback.");
                Assert.AreSame(savedMeso, engine.MesoCoordinator);

                // Engine must continue stepping cleanly after both rollbacks!
                for (int s = 0; s < 15; s++) engine.Step(1f / 30f);
                Assert.AreEqual(1, engine.ActiveVehicleCount);
            }
        }

        [Test]
        public void SpawnProtectionVolume_BlocksVisibleAutomaticBirths_DefersWhenAllEntriesProtected_AndPreservesBrakingTint()
        {
            TrafficMapDescriptor crossroad = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 90f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.None);

            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 12345u;

            // 1. Partial protection volume covering near origin (radius 45m around (-75, 0, 0)):
            //    verify automatic demand spawns ONLY outside the protected envelope!
            using (var engine = new TrafficSimulationEngine(crossroad, targetVehicleCount: 18, globalMaxSpeedMps: 13.9f, cfg, spawnInitialFleet: false))
            {
                engine.AutoManageDemand = true;
                Matrix4x4 proj = Matrix4x4.Perspective(50f, 16f / 9f, 1f, 60f);
                Matrix4x4 view = Matrix4x4.TRS(new Vector3(-75f, 12f, -25f), Quaternion.LookRotation(Vector3.forward), Vector3.one).inverse;
                Matrix4x4 vpMat = proj * view;
                float4x4 vp = new float4x4(
                    new float4(vpMat.m00, vpMat.m10, vpMat.m20, vpMat.m30),
                    new float4(vpMat.m01, vpMat.m11, vpMat.m21, vpMat.m31),
                    new float4(vpMat.m02, vpMat.m12, vpMat.m22, vpMat.m32),
                    new float4(vpMat.m03, vpMat.m13, vpMat.m23, vpMat.m33));

                var vol = SpawnProtectionVolume.FromViewProjectionMatrix(
                    in vp,
                    new float3(-75f, 12f, -25f),
                    new float3(-75f, 0f, 0f),
                    float3.zero,
                    frustumMarginMeters: 6f,
                    nearExclusionRadiusMeters: 22f);
                engine.CurrentSpawnProtection = vol;

                var knownTrips = new HashSet<uint>();
                for (int s = 0; s < 25; s++)
                {
                    engine.Step(1f / 30f);
                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        uint tid = engine.State.Behavior[v].TripId;
                        if (knownTrips.Add(tid))
                        {
                            VehicleKinematics kin = engine.State.Kinematics[v];
                            VehicleSpec spec = VehicleSpec.Get(engine.State.Types[v], cfg.Profile);
                            Assert.IsFalse(
                                vol.IntersectsVehicleSpawnBox(kin.Position, kin.Forward, spec.Length, spec.Width, spec.Height),
                                $"Newly spawned TripId {tid} appeared inside protected camera volume at {kin.Position}!");
                        }
                    }
                }
                Assert.Greater(knownTrips.Count, 0, "Expected vehicles to spawn on safe unprotected entry arms.");

                // 2. Cover ALL arms with a wide exclusion radius -> must defer rather than spawning in view!
                var totalCover = vol;
                totalCover.NearExclusionRadiusMeters = 500f;
                engine.CurrentSpawnProtection = totalCover;
                int beforeCount = engine.ActiveVehicleCount;
                engine.TargetVehicleCount = beforeCount + 10;
                engine.Step(1f / 30f);
                Assert.Greater(engine.LastStepDeferredProtectedSpawns, 0, "Expected spawn deferral when all candidate origins are inside camera protection.");

                // 3. Braking tint & AI role bucket check: braking modifies InstanceColors without altering TripId bucket
                for (int v = 0; v < engine.State.Capacity; v++)
                {
                    if (engine.State.Active[v] == 0) continue;
                    var k = engine.State.Kinematics[v];
                    k.Acceleration = -4.5f;
                    var b = engine.State.Behavior[v];
                    var sp = VehicleSpec.Get(engine.State.Types[v], cfg.Profile);
                    VehicleKinematicsIntegrator.ComputeRenderInstance(in k, in b, in sp, out _, out float4 brakeCol);
                    Assert.Greater(brakeCol.x, sp.BaseColor.x * b.ColorTint * 1.02f, "Braking feedback tint must remain active.");
                    break;
                }
            }
        }
    }
}
