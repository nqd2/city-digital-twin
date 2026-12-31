using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using Unity.Collections;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class CrossChunkTopologyTests
    {
        [Test]
        public void StitchedAllChunks_MatchesMonolithicTopologyAndTrafficGraph_RegardlessOfLoadOrder()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData monolithic = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(monolithic, grid);

            // Load chunks in forward order
            var graphForward = new CrossChunkTopologyGraph();
            foreach (ChunkCoord coord in source.AvailableChunks)
            {
                graphForward.RegisterChunk(source.LoadChunkAsync(coord).GetAwaiter().GetResult());
            }

            // Load chunks in reverse order
            var graphReverse = new CrossChunkTopologyGraph();
            for (int i = source.AvailableChunks.Count - 1; i >= 0; i--)
            {
                graphReverse.RegisterChunk(source.LoadChunkAsync(source.AvailableChunks[i]).GetAwaiter().GetResult());
            }

            RoadNetworkData stitchedFwd = graphForward.BuildStitchedNetwork();
            RoadNetworkData stitchedRev = graphReverse.BuildStitchedNetwork();

            Assert.AreEqual(monolithic.Segments.Count, stitchedFwd.Segments.Count);
            Assert.AreEqual(monolithic.Lanes.Count, stitchedFwd.Lanes.Count);
            Assert.AreEqual(monolithic.Junctions.Count, stitchedFwd.Junctions.Count);

            Assert.AreEqual(stitchedFwd.Segments.Count, stitchedRev.Segments.Count);
            Assert.AreEqual(stitchedFwd.Lanes.Count, stitchedRev.Lanes.Count);
            Assert.AreEqual(stitchedFwd.Junctions.Count, stitchedRev.Junctions.Count);

            // Verify compiled TrafficGraphData parity (exact lane & transition counts)
            using (var monoGraph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(monolithic), Allocator.Persistent))
            using (var fwdGraph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(stitchedFwd), Allocator.Persistent))
            using (var revGraph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(stitchedRev), Allocator.Persistent))
            {
                Assert.AreEqual(monoGraph.Lanes.Length, fwdGraph.Lanes.Length);
                Assert.AreEqual(monoGraph.Transitions.Length, fwdGraph.Transitions.Length);
                Assert.AreEqual(fwdGraph.Lanes.Length, revGraph.Lanes.Length);
                Assert.AreEqual(fwdGraph.Transitions.Length, revGraph.Transitions.Length);
            }
        }

        [Test]
        public void PartialUnloadAndReload_MaintainsValidTrafficGraphWithoutDanglingReferences()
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

            int fullSegCount = topology.BuildStitchedNetwork().Segments.Count;

            // Unload one border chunk and verify stitched network compiles cleanly with zero dangling lanes
            ChunkCoord removed = source.AvailableChunks[0];
            Assert.IsTrue(topology.UnregisterChunk(removed));

            RoadNetworkData partial = topology.BuildStitchedNetwork();
            Assert.Less(partial.Segments.Count, fullSegCount);

            foreach (var j in partial.Junctions)
            {
                foreach (string lid in j.IncomingLaneIds)
                    Assert.IsTrue(partial.LaneMap.ContainsKey(lid), $"Dangling incoming lane {lid}");
                foreach (string lid in j.OutgoingLaneIds)
                    Assert.IsTrue(partial.LaneMap.ContainsKey(lid), $"Dangling outgoing lane {lid}");
            }

            using (var partialGraph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(partial), Allocator.Persistent))
            {
                Assert.Greater(partialGraph.Lanes.Length, 0);
            }

            // Reload chunk and verify full restoration
            topology.RegisterChunk(source.LoadChunkAsync(removed).GetAwaiter().GetResult());
            Assert.AreEqual(fullSegCount, topology.BuildStitchedNetwork().Segments.Count);
        }
    }
}
