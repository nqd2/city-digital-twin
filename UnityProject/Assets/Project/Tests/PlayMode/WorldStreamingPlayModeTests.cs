using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.WorldStreaming.Scheduling;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    [TestFixture, Category("WorldStreaming")]
    public class WorldStreamingPlayModeTests
    {
        [UnityTest]
        public IEnumerator CameraFlythrough_StreamsChunksAcrossLodTiers_MigratesTrafficEpochs_AndDisposesWithoutLeaks()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            Assert.IsTrue(File.Exists(osmPath), $"Missing OSM fixture: {osmPath}");
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);

            var hostGo = new GameObject("PlayMode_WorldStreamingHost");
            var worldRoot = new GameObject("PlayMode_WorldRoot");
            var anchorGo = new GameObject("PlayMode_CameraAnchor");

            try
            {
                var trafficMgr = hostGo.AddComponent<TrafficSimulationManager>();
                trafficMgr.AutoStart = false;
                trafficMgr.RenderVehicles = false;
                trafficMgr.VehicleCount = 40;
                trafficMgr.InitializeSimulation(network);
                Assert.IsTrue(trafficMgr.IsInitialized);

                var streamingMgr = hostGo.AddComponent<WorldStreamingManager>();
                streamingMgr.AutoStart = false;
                streamingMgr.WorldRoot = worldRoot.transform;
                streamingMgr.TrafficManager = trafficMgr;
                streamingMgr.AnchorTransform = anchorGo.transform;
                streamingMgr.ChunkSizeMeters = 128f;
                streamingMgr.EnableSimulationResidency = true;
                streamingMgr.EnableVoronoiMesoOnSwap = true;
                streamingMgr.MinTicksBetweenSimRebuilds = 2;

                streamingMgr.Policy = new ChunkResidencyPolicy
                {
                    Lod0RadiusMeters = 140f,
                    Lod1RadiusMeters = 320f,
                    HysteresisMarginMeters = 24f,
                    PrefetchLookaheadSeconds = 2.0f,
                    PrefetchMinSpeedMps = 4.0f,
                    PrefetchPriorityBonus = 120f,
                    SimEnterRadiusMeters = 200f,
                    SimExitRadiusMeters = 260f
                };
                streamingMgr.Budget.FrameUploadBudgetMs = 8.0f;
                streamingMgr.Budget.MaxConcurrentWorkerBuilds = 2;
                streamingMgr.Budget.MaxResidentChunks = 16;

                streamingMgr.InitializeWithNetwork(network);

                // Phase 1: Fly across the district (-160 -> 0 -> +160)
                Vector3[] waypoints =
                {
                    new Vector3(-160f, 35f, -160f),
                    new Vector3(0f, 35f, 0f),
                    new Vector3(160f, 35f, 160f)
                };

                int maxObservedResident = 0;
                for (int w = 0; w < waypoints.Length; w++)
                {
                    anchorGo.transform.position = waypoints[w];
                    float deadline = Time.realtimeSinceStartup + 5.0f;
                    int frames = 0;
                    while (Time.realtimeSinceStartup < deadline)
                    {
                        yield return null;
                        frames++;
                        if (streamingMgr.Telemetry.TotalResidentCount > maxObservedResident)
                        {
                            maxObservedResident = streamingMgr.Telemetry.TotalResidentCount;
                        }

                        bool loadedEnough = streamingMgr.Telemetry.TotalLoadsCompleted > 0 &&
                                            streamingMgr.SimulationResidency.CurrentEpochNumber >= 1 &&
                                            frames >= 10;
                        if (loadedEnough) break;
                    }
                }

                Assert.Greater(streamingMgr.Telemetry.TotalLoadsCompleted, 0, "Expected chunks to load during flythrough.");
                Assert.Greater(maxObservedResident, 0, "Expected resident chunks during flythrough.");
                Assert.GreaterOrEqual(streamingMgr.SimulationResidency.CurrentEpochNumber, 1,
                    "Expected at least one live traffic epoch swap during flythrough.");
                Assert.IsTrue(trafficMgr.IsInitialized, "TrafficSimulationManager must remain initialized.");

                // Verify all active vehicles have finite world positions
                var engine = trafficMgr.Engine;
                for (int v = 0; v < engine.State.Capacity; v++)
                {
                    if (engine.State.Active[v] == 0) continue;
                    Assert.IsTrue(math.all(math.isfinite(engine.State.Kinematics[v].Position)),
                        $"Vehicle {v} has non-finite position after streaming epoch swap.");
                }

                // Phase 2: Fly far out of range (+2000m) and verify clean eviction
                anchorGo.transform.position = new Vector3(2000f, 35f, 2000f);
                float evictDeadline = Time.realtimeSinceStartup + 3.0f;
                while (Time.realtimeSinceStartup < evictDeadline && streamingMgr.Telemetry.TotalResidentCount > 0)
                {
                    yield return null;
                }

                Assert.Greater(streamingMgr.Telemetry.TotalEvictionsCompleted, 0,
                    "Expected out-of-range chunks to evict cleanly.");
                Assert.AreEqual(0, streamingMgr.Telemetry.TotalResidentCount,
                    "Expected 0 resident chunks after flying far outside all rings.");

                // Phase 3: Shutdown & verify deferred PlayMode destruction leaves 0 leaked objects
                streamingMgr.Shutdown();
                trafficMgr.ClearSimulation();
                yield return null;
                yield return null;

                Assert.AreEqual(0, worldRoot.transform.childCount,
                    "Shutdown must leave 0 leaked chunk GameObjects under WorldRoot.");
            }
            finally
            {
                Object.Destroy(hostGo);
                Object.Destroy(worldRoot);
                Object.Destroy(anchorGo);
            }
        }

        [UnityTest]
        public IEnumerator CameraFlythrough_PreservesPerTripPoseContinuityAcrossMultipleEpochSwaps()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            Assert.IsTrue(File.Exists(osmPath), $"Missing OSM fixture: {osmPath}");
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);

            var hostGo = new GameObject("PlayMode_ContinuityHost");
            var worldRoot = new GameObject("PlayMode_ContinuityWorldRoot");
            var anchorGo = new GameObject("PlayMode_ContinuityAnchor");

            try
            {
                var trafficMgr = hostGo.AddComponent<TrafficSimulationManager>();
                trafficMgr.AutoStart = false;
                trafficMgr.RenderVehicles = false;
                trafficMgr.VehicleCount = 50;
                trafficMgr.FixedStepSec = 1f / 30f;
                trafficMgr.InitializeSimulation(network);
                trafficMgr.Session.SetPaused(true);

                var streamingMgr = hostGo.AddComponent<WorldStreamingManager>();
                streamingMgr.AutoStart = false;
                streamingMgr.WorldRoot = worldRoot.transform;
                streamingMgr.TrafficManager = trafficMgr;
                streamingMgr.AnchorTransform = anchorGo.transform;
                streamingMgr.ChunkSizeMeters = 128f;
                streamingMgr.EnableSimulationResidency = true;
                streamingMgr.EnableVoronoiMesoOnSwap = true;
                streamingMgr.MinTicksBetweenSimRebuilds = 4;

                streamingMgr.Policy = new ChunkResidencyPolicy
                {
                    Lod0RadiusMeters = 130f,
                    Lod1RadiusMeters = 300f,
                    HysteresisMarginMeters = 20f,
                    PrefetchLookaheadSeconds = 1.5f,
                    PrefetchMinSpeedMps = 4.0f,
                    PrefetchPriorityBonus = 100f,
                    SimEnterRadiusMeters = 140f,
                    SimExitRadiusMeters = 185f
                };

                streamingMgr.InitializeWithNetwork(network);
                anchorGo.transform.position = new Vector3(-120f, 35f, -120f);

                // Settle initial visual chunks
                for (int f = 0; f < 25; f++) yield return null;

                var prevPositions = new Dictionary<uint, float3>(128);
                int lastEpoch = streamingMgr.SimulationResidency.CurrentEpochNumber;
                int epochSwapsObserved = 0;
                float maxSwapBoundaryJump = 0f;

                for (int step = 0; step < 90; step++)
                {
                    float t = step / 89f;
                    anchorGo.transform.position = Vector3.Lerp(
                        new Vector3(-120f, 35f, -120f),
                        new Vector3(120f, 35f, 120f),
                        t);

                    yield return null;

                    // Advance exactly 1 fixed step (1/30s) so physical max displacement per step is <= ~0.75m
                    trafficMgr.Session.StepOnce(1f / 30f);

                    int curEpoch = streamingMgr.SimulationResidency.CurrentEpochNumber;
                    bool swappedThisStep = curEpoch != lastEpoch;
                    if (swappedThisStep) epochSwapsObserved++;
                    lastEpoch = curEpoch;

                    var engine = trafficMgr.Engine;
                    var seen = new HashSet<uint>();
                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        uint tripId = engine.State.Behavior[v].TripId;
                        float3 pos = engine.State.Kinematics[v].Position;
                        seen.Add(tripId);

                        if (prevPositions.TryGetValue(tripId, out float3 prevPos))
                        {
                            float disp = math.distance(prevPos, pos);
                            if (swappedThisStep && disp > maxSwapBoundaryJump)
                            {
                                maxSwapBoundaryJump = disp;
                            }
                            Assert.LessOrEqual(disp, 1.25f,
                                $"TripId {tripId} jumped {disp:F3} m across single 30Hz step (epoch={curEpoch}, swapped={swappedThisStep})!");
                        }
                        prevPositions[tripId] = pos;
                    }

                    var dead = new List<uint>();
                    foreach (var kv in prevPositions)
                    {
                        if (!seen.Contains(kv.Key)) dead.Add(kv.Key);
                    }
                    for (int i = 0; i < dead.Count; i++) prevPositions.Remove(dead[i]);
                }

                Assert.GreaterOrEqual(epochSwapsObserved, 2,
                    "Expected at least 2 epoch swaps across flythrough to exercise multi-swap continuity.");

                streamingMgr.Shutdown();
                trafficMgr.ClearSimulation();
                yield return null;
            }
            finally
            {
                Object.Destroy(hostGo);
                Object.Destroy(worldRoot);
                Object.Destroy(anchorGo);
            }
        }
    }
}
