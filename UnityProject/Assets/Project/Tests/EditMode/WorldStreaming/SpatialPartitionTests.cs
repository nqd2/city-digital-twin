using System.Collections.Generic;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class SpatialPartitionTests
    {
        [Test]
        public void HalfOpenBounds_AssignsExactBorderPointsToSingleOwner()
        {
            var grid = new WorldChunkGrid(256f);
            var c0 = new ChunkCoord(0, 0);
            var c1 = new ChunkCoord(1, 0);
            var cNeg = new ChunkCoord(-1, 0);

            ChunkBounds2D b0 = grid.GetChunkBounds(c0);
            ChunkBounds2D b1 = grid.GetChunkBounds(c1);
            ChunkBounds2D bNeg = grid.GetChunkBounds(cNeg);

            // Exact border x=256.0 belongs to chunk (1,0), NOT (0,0).
            Assert.IsFalse(b0.ContainsXZ(256f, 10f));
            Assert.IsTrue(b1.ContainsXZ(256f, 10f));
            Assert.AreEqual(c1, grid.WorldToChunkXZ(256f, 10f));

            // Exact border x=0.0 belongs to chunk (0,0), NOT (-1,0).
            Assert.IsFalse(bNeg.ContainsXZ(0f, 10f));
            Assert.IsTrue(b0.ContainsXZ(0f, 10f));
            Assert.AreEqual(c0, grid.WorldToChunkXZ(0f, 10f));
        }

        [Test]
        public void FeatureOwnerRule_AssignsBuildingAndSegmentDeterministicallyAcrossBorder()
        {
            var grid = new WorldChunkGrid(256f);

            var building = new CanonicalBuilding
            {
                OsmWayId = 1001,
                FootprintLocal = new[]
                {
                    new Vector3(250f, 0f, 10f),
                    new Vector3(264f, 0f, 10f),
                    new Vector3(264f, 0f, 20f),
                    new Vector3(250f, 0f, 20f)
                }
            };
            // Centroid X = 257 -> chunk (1, 0)
            Assert.AreEqual(new ChunkCoord(1, 0), ChunkFeatureOwnerRule.GetOwnerChunk(grid, building));

            var segment = new CanonicalRoadSegment
            {
                SegmentId = 42,
                Polyline = new[] { new Vector3(200f, 0f, 10f), new Vector3(300f, 0f, 10f) }
            };
            // Midpoint X = 250 -> chunk (0, 0)
            Assert.AreEqual(new ChunkCoord(0, 0), ChunkFeatureOwnerRule.GetOwnerChunk(grid, segment));
        }

        [Test]
        public void OsmImportService_WithSharedWorldOrigin_AlignsAdjacentTilesToExactMetricFrame()
        {
            const string tileXml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <bounds minlat='20.990' minlon='105.800' maxlat='20.995' maxlon='105.805'/>
  <node id='1' lat='20.992000' lon='105.802000'/>
  <node id='2' lat='20.992500' lon='105.802000'/>
  <way id='10'>
    <nd ref='1'/><nd ref='2'/>
    <tag k='highway' v='residential'/>
  </way>
</osm>";

            var worldOrigin = new CoordinateTransform(20.990, 105.800);
            var importer = new OsmImportService();

            // Two different tile requests using the same worldOrigin must project node 1 to the exact same Vector3.
            var reqA = new GeoAreaRequest(20.991, 105.801, 200f);
            var reqB = new GeoAreaRequest(20.994, 105.804, 200f);

            RoadNetworkData netA = importer.ImportXml(tileXml, reqA, worldOrigin);
            RoadNetworkData netB = importer.ImportXml(tileXml, reqB, worldOrigin);

            Assert.AreEqual(1, netA.Segments.Count);
            Assert.AreEqual(1, netB.Segments.Count);
            Assert.Less(Vector3.Distance(netA.Segments[0].StartPosition, netB.Segments[0].StartPosition), 1e-4f);
            Assert.Less(Vector3.Distance(netA.Segments[0].EndPosition, netB.Segments[0].EndPosition), 1e-4f);
        }

        [Test]
        public void CollectChunksInRadius_ReturnsDeterministicSortedSquare()
        {
            var grid = new WorldChunkGrid(256f);
            var coords = new List<ChunkCoord>();
            grid.CollectChunksInRadius(new ChunkCoord(2, -1), 1, coords);

            Assert.AreEqual(9, coords.Count);
            for (int i = 1; i < coords.Count; i++)
            {
                Assert.Less(coords[i - 1].CompareTo(coords[i]), 0);
            }
        }
    }
}
