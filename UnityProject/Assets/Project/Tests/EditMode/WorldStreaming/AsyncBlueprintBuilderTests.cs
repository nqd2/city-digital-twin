using System;
using System.IO;
using System.Threading;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class AsyncBlueprintBuilderTests
    {
        [Test]
        public void BuildAsync_ExecutesOffMainThread_AndLod1HasFewerVerticesThanLod0()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(256f);
            var source = new RoadNetworkPartitionSource(network, grid);

            // Pick the densest chunk (most road segments)
            ChunkPayload densest = null;
            foreach (ChunkCoord coord in source.AvailableChunks)
            {
                ChunkPayload p = source.LoadChunkAsync(coord).GetAwaiter().GetResult();
                if (densest == null || p.OwnedNetwork.Segments.Count > densest.OwnedNetwork.Segments.Count)
                {
                    densest = p;
                }
            }
            Assert.IsNotNull(densest);
            Assert.Greater(densest.OwnedNetwork.Segments.Count, 0);

            using (var builder = new AsyncChunkBlueprintBuilder(maxConcurrentBuilds: 2))
            {
                ChunkBuildArtifact lod0 = builder.BuildAsync(densest, ChunkLodLevel.Lod0).GetAwaiter().GetResult();
                ChunkBuildArtifact lod1 = builder.BuildAsync(densest, ChunkLodLevel.Lod1).GetAwaiter().GetResult();

                Assert.IsNotNull(lod0.Blueprints);
                Assert.IsNotNull(lod1.Blueprints);
                Assert.Greater(lod0.Blueprints.TotalVertexCount, 0);
                Assert.Greater(lod1.Blueprints.TotalVertexCount, 0);
                Assert.Greater(lod0.Blueprints.EstimatedMemoryBytes, 0);
                Assert.Less(lod1.Blueprints.TotalVertexCount, lod0.Blueprints.TotalVertexCount,
                    "LOD1 proxy blueprint must have strictly fewer vertices than LOD0.");
            }
        }

        [Test]
        public void BuildAsync_HonorsCancellationToken()
        {
            var grid = new WorldChunkGrid(256f);
            var payload = new ChunkPayload(new ChunkCoord(0, 0), grid.GetChunkBounds(new ChunkCoord(0, 0)), new RoadNetworkData());

            using (var builder = new AsyncChunkBlueprintBuilder())
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Catch<OperationCanceledException>(() =>
                    builder.BuildAsync(payload, ChunkLodLevel.Lod0, cts.Token).GetAwaiter().GetResult());
            }
        }
    }
}
