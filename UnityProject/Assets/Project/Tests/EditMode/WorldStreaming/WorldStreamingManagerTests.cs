using System.IO;
using System.Threading;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Scheduling;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class WorldStreamingManagerTests
    {
        [Test]
        public void WorldStreamingManager_InitializeStepAndShutdown_DisposesAllChunkObjects()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);

            var hostGo = new GameObject("TestWorldStreamingManager");
            var worldRoot = new GameObject("TestWorldRoot");
            try
            {
                var manager = hostGo.AddComponent<WorldStreamingManager>();
                manager.AutoStart = false;
                manager.WorldRoot = worldRoot.transform;
                manager.ChunkSizeMeters = 128f;
                manager.Policy.Lod0RadiusMeters = 180f;
                manager.Policy.Lod1RadiusMeters = 320f;
                manager.Budget.FrameUploadBudgetMs = 15f;

                manager.InitializeWithNetwork(network);
                Assert.IsTrue(manager.IsRunning);

                var anchor = new StreamingAnchorState(Vector3.zero);
                for (int i = 0; i < 30 && manager.Telemetry.TotalResidentCount == 0; i++)
                {
                    manager.StepStreaming(anchor);
                    Thread.Sleep(5);
                }

                Assert.Greater(manager.Telemetry.TotalResidentCount, 0, "Expected at least one resident chunk.");

                manager.Shutdown();
                Assert.IsFalse(manager.IsRunning);
                Assert.AreEqual(0, worldRoot.transform.childCount, "Shutdown must destroy all streamed chunk GameObjects.");
            }
            finally
            {
                Object.DestroyImmediate(hostGo);
                Object.DestroyImmediate(worldRoot);
            }
        }
    }
}
