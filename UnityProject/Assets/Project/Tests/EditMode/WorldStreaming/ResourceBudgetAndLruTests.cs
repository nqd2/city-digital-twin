using System.IO;
using System.Threading;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class ResourceBudgetAndLruTests
    {
        [Test]
        public void WorldStreamingController_EnforcesLruChunkCap_AndDisposesCleanly()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            Assert.GreaterOrEqual(source.AvailableChunks.Count, 4, "Need >= 4 chunks to test LRU eviction.");

            var policy = ChunkResidencyPolicy.Default;
            policy.Lod0RadiusMeters = 180f;
            policy.Lod1RadiusMeters = 400f;
            policy.HysteresisMarginMeters = 20f;

            var budget = ChunkResourceBudget.Default;
            budget.FrameUploadBudgetMs = 15.0f;
            budget.MaxResidentChunks = 2; // Tight LRU cap
            budget.MaxConcurrentWorkerBuilds = 2;

            var root = new GameObject("LruTestRoot");
            try
            {
                using (var controller = new WorldStreamingController(source, root.transform, policy, budget))
                {
                    var anchor = new StreamingAnchorState(grid.GetChunkCenter(source.AvailableChunks[0]));
                    for (int step = 0; step < 40; step++)
                    {
                        controller.Tick(anchor);
                        Assert.LessOrEqual(controller.Telemetry.TotalResidentCount, budget.MaxResidentChunks,
                            $"LRU cap exceeded at step {step}");
                        if (controller.Telemetry.TotalLoadsCompleted >= 2) break;
                        Thread.Sleep(5);
                    }

                    Assert.Greater(controller.Telemetry.TotalLoadsCompleted, 0, "Expected at least 1 chunk loaded.");
                    Assert.LessOrEqual(controller.Telemetry.TotalResidentCount, budget.MaxResidentChunks);
                }

                // After Dispose(), zero chunk roots may remain
                Assert.AreEqual(0, root.transform.childCount, "Dispose must destroy all streamed chunk roots.");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
