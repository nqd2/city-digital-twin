using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class ChunkDataSourceTests
    {
        private sealed class FakeOsmProvider : IOsmDataProvider
        {
            private readonly string _xml;
            public int CallCount { get; private set; }

            public FakeOsmProvider(string xml) => _xml = xml;

            public Task<string> FetchOsmDataAsync(
                GeoAreaRequest request,
                IProgress<float> progress = null,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CallCount++;
                return Task.FromResult(_xml);
            }
        }

        [Test]
        public void RoadNetworkPartitionSource_NguyenTrai_PreservesExactTotalFeatureCountsWithZeroDuplicates()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            Assert.IsTrue(File.Exists(osmPath), $"Missing fixture: {osmPath}");

            RoadNetworkData monolithic = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f); // 128m splits the 400m area into multiple chunks
            var source = new RoadNetworkPartitionSource(monolithic, grid);

            Assert.Greater(source.AvailableChunks.Count, 1, "Expected multiple chunks for nguyen_trai_r200.");

            var seenSegs = new HashSet<long>();
            var seenLanes = new HashSet<string>(StringComparer.Ordinal);
            var seenJuncs = new HashSet<ulong>();
            int totalBuildings = 0;
            int totalWater = 0;
            int totalLand = 0;
            int totalTrees = 0;
            int totalHaloSegs = 0;

            foreach (ChunkCoord coord in source.AvailableChunks)
            {
                ChunkPayload payload = source.LoadChunkAsync(coord).GetAwaiter().GetResult();
                foreach (var s in payload.OwnedNetwork.Segments)
                    Assert.IsTrue(seenSegs.Add(s.SegmentId), $"Duplicate segment {s.SegmentId} across chunks.");
                foreach (var l in payload.OwnedNetwork.Lanes)
                    Assert.IsTrue(seenLanes.Add(l.LaneId), $"Duplicate lane {l.LaneId} across chunks.");
                foreach (var j in payload.OwnedNetwork.Junctions)
                    Assert.IsTrue(seenJuncs.Add(j.JunctionId), $"Duplicate junction {j.JunctionId} across chunks.");

                totalBuildings += payload.OwnedNetwork.Buildings.Count;
                totalWater += payload.OwnedNetwork.WaterBodies.Count;
                totalLand += payload.OwnedNetwork.LandAreas.Count;
                totalTrees += payload.OwnedNetwork.Trees.Count;
                totalHaloSegs += payload.BoundaryHaloSegments.Count;
            }

            Assert.AreEqual(monolithic.Segments.Count, seenSegs.Count);
            Assert.AreEqual(monolithic.Lanes.Count, seenLanes.Count);
            Assert.AreEqual(monolithic.Junctions.Count, seenJuncs.Count);
            Assert.AreEqual(monolithic.Buildings.Count, totalBuildings);
            Assert.AreEqual(monolithic.WaterBodies.Count, totalWater);
            Assert.AreEqual(monolithic.LandAreas.Count, totalLand);
            Assert.AreEqual(monolithic.Trees.Count, totalTrees);
            Assert.Greater(totalHaloSegs, 0, "Expected cross-chunk boundary halo segments.");
        }

        [Test]
        public void OsmTileChunkDataSource_RespectsWorldOriginAndCancellation()
        {
            const string xml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <bounds minlat='20.990' minlon='105.800' maxlat='20.995' maxlon='105.805'/>
  <node id='1' lat='20.990500' lon='105.800500'/>
  <node id='2' lat='20.990800' lon='105.800500'/>
  <way id='10'>
    <nd ref='1'/><nd ref='2'/>
    <tag k='highway' v='residential'/>
  </way>
</osm>";
            var origin = new CoordinateTransform(20.990, 105.800);
            var grid = new WorldChunkGrid(256f, origin);
            var provider = new FakeOsmProvider(xml);
            var source = new OsmTileChunkDataSource(grid, provider);

            ChunkPayload payload = source.LoadChunkAsync(new ChunkCoord(0, 0)).GetAwaiter().GetResult();
            Assert.AreEqual(1, provider.CallCount);
            Assert.AreEqual(1, payload.OwnedNetwork.Segments.Count);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Throws<OperationCanceledException>(() =>
                    source.LoadChunkAsync(new ChunkCoord(0, 0), cts.Token).GetAwaiter().GetResult());
            }
        }
    }
}
