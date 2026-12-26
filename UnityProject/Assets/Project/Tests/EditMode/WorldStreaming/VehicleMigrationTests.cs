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
            string osmPath = Path.Combine(Application.dataPath, "Project/Tests/TestData/OSM/nguyen_trai_r200.osm");
            RoadNetworkData monolithic = OsmToRoadNetworkParser.ParseFile(osmPath);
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
                var initialMeso = new VoronoiMesoCoordinator(engine.Graph, new MesoCoordinatorOptions());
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
                    mesoFactory: g => new VoronoiMesoCoordinator(g, new MesoCoordinatorOptions()));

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
    }
}
