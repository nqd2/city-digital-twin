using System.IO;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class SimulationResidencyWindowTests
    {
        [Test]
        public void SimulationResidencyWindow_AppliesHysteresis_AndBuildsValidTrafficEpoch()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            var topology = new CrossChunkTopologyGraph();
            foreach (ChunkCoord c in source.AvailableChunks)
            {
                topology.RegisterChunk(source.LoadChunkAsync(c).GetAwaiter().GetResult());
            }

            var policy = ChunkResidencyPolicy.Default;
            policy.SimEnterRadiusMeters = 200f;
            policy.SimExitRadiusMeters = 260f;
            policy.HysteresisMarginMeters = 40f;

            var window = new SimulationResidencyWindow(minTicksBetweenRebuilds: 0);
            var epochBuilder = new TrafficGraphEpochBuilder();

            var anchor0 = new StreamingAnchorState(Vector3.zero);
            Assert.IsTrue(window.Evaluate(anchor0, grid, in policy, topology));
            Assert.Greater(window.ActiveChunkCount, 0);

            using (TrafficGraphEpoch epoch1 = epochBuilder.BuildEpoch(topology, window.ActiveChunks))
            {
                Assert.IsNotNull(epoch1);
                Assert.AreEqual(1, epoch1.EpochNumber);
                Assert.Greater(epoch1.Graph.Lanes.Length, 0);
                window.MarkEpochCommitted(topology.TopologyRevision);
            }

            // Small jitter within hysteresis band must NOT trigger a redundant rebuild
            var jitterAnchor = new StreamingAnchorState(new Vector3(8f, 0f, 5f));
            Assert.IsFalse(window.Evaluate(jitterAnchor, grid, in policy, topology),
                "Small anchor jitter within hysteresis must not trigger epoch rebuild.");
        }
    }
}
