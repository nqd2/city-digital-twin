using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Foundation.Spatial;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class OfflineChunkStoreTests
    {
        private const double HanoiOriginLat = 21.028511;
        private const double HanoiOriginLon = 105.854444;

        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "hanoi_offline_store_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, recursive: true); }
                catch { /* best-effort temp cleanup */ }
            }
        }

        [Test]
        public void CoordinateTransform_HanoiCenterAndExtremes_StayWellBelowTwoCentimeterSeamThreshold()
        {
            var transform = new CoordinateTransform(HanoiOriginLat, HanoiOriginLon, 0.0);
            var grid = new WorldChunkGrid(WorldChunkGrid.DefaultChunkSizeMeters, transform);

            var testPoints = new[]
            {
                (Lat: HanoiOriginLat, Lon: HanoiOriginLon, Label: "HoanKiemOrigin"),
                (Lat: 20.5645154, Lon: 105.2889615, Label: "SW"),
                (Lat: 20.5645154, Lon: 106.0200407, Label: "SE"),
                (Lat: 21.3854176, Lon: 105.2889615, Label: "NW"),
                (Lat: 21.3854176, Lon: 106.0200407, Label: "NE")
            };

            foreach (var pt in testPoints)
            {
                Vector3 local = transform.Forward(pt.Lat, pt.Lon, 0.0);
                transform.Inverse(local, out double roundLat, out double roundLon);
                double roundTripErr = CoordinateTransform.HaversineDistanceMeters(pt.Lat, pt.Lon, roundLat, roundLon);
                Assert.LessOrEqual(roundTripErr, 0.02,
                    $"Round-trip error at {pt.Label} ({pt.Lat},{pt.Lon}) was {roundTripErr:F5} m (limit 0.02 m).");

                // Verify adjacent 256m chunk seam continuity is exact (0.0 mm gap)
                ChunkCoord coord = grid.WorldToChunk(local);
                ChunkBounds2D left = grid.GetChunkBounds(coord);
                ChunkBounds2D right = grid.GetChunkBounds(new ChunkCoord(coord.X + 1, coord.Z));
                Assert.AreEqual(0.0f, Mathf.Abs(left.MaxX - right.MinX), 1e-6f,
                    $"Non-zero X seam gap adjacent to {pt.Label}.");
                ChunkBounds2D north = grid.GetChunkBounds(new ChunkCoord(coord.X, coord.Z + 1));
                Assert.AreEqual(0.0f, Mathf.Abs(left.MaxZ - north.MinZ), 1e-6f,
                    $"Non-zero Z seam gap adjacent to {pt.Label}.");
            }
        }

        [Test]
        public void BakeAndLoad_PreservesCaseSensitiveTags_SingleOwnerLongMultiChunkRoad_AndElementLocator()
        {
            var transform = new CoordinateTransform(HanoiOriginLat, HanoiOriginLon, 0.0);
            string storeDir = Path.Combine(_tempDir, "baked_store");

            // Build synthetic OSMP v1 stream:
            // - A 1,200m straight primary road along Z=100 from X=0 to X=1200 crossing 5 x 256m chunks: (0,0)..(4,0)
            // - A cross road at X=1200 forming junction node 1002 + a turn restriction relation 5001
            // - A building footprint at (100, 100) containing a standalone POI node 2001 with case-sensitive tags "Name" vs "name"
            // - A tagged vertex node 1001 (traffic_signals) and an untagged way vertex node 1003
            // - A distant node 3001 at (1000, 1000) creating valid roadless empty chunks inside [min..max] bounds (e.g. (2,2))
            // - A long non-road railway line crossing multiple chunks to verify PartIndex >= 1 clipped slices
            byte[] osmpBytes = BuildSyntheticOsmpBytes(transform);

            OfflineStoreBakeReport report;
            using (var ms = new MemoryStream(osmpBytes, writable: false))
            {
                report = OfflineChunkStore.BakeFromProjectedStream(
                    ms,
                    storeDir,
                    WorldChunkGrid.DefaultChunkSizeMeters,
                    RoadWidthCalibrationMode.VietnamUrbanRealistic);
            }

            Assert.GreaterOrEqual(report.TotalRoadSegments, 2);
            Assert.Greater(report.TotalBuildings, 0);
            Assert.Greater(report.ElementCount, 0);

            using (var store = new OfflineChunkStore(storeDir))
            {
                Assert.AreEqual(report.IndexedChunkCount, store.VerifyAllChunkChecksums(),
                    "Every baked chunk checksum must verify cleanly.");

                // 1. Check SegmentId formula matches unsplit way ordering (way 4001 -> SubIndex 0)
                long expectedLongSegId = CanonicalRoadSegment.CreateStableId(4001UL, 0);
                var foundOwners = new List<ChunkCoord>();
                var allSegmentIds = new HashSet<long>();
                var allBuildingIds = new HashSet<ulong>();

                foreach (ChunkCoord coord in store.IndexedChunks)
                {
                    ChunkPayload payload = store.LoadChunkAsync(coord).GetAwaiter().GetResult();
                    for (int i = 0; i < payload.OwnedNetwork.Segments.Count; i++)
                    {
                        long sid = payload.OwnedNetwork.Segments[i].SegmentId;
                        Assert.IsTrue(allSegmentIds.Add(sid), $"Duplicate logical owner for SegmentId {sid}!");
                        if (sid == expectedLongSegId) foundOwners.Add(coord);
                    }

                    for (int i = 0; i < payload.OwnedNetwork.Buildings.Count; i++)
                    {
                        ulong bid = payload.OwnedNetwork.Buildings[i].OsmWayId;
                        Assert.IsTrue(allBuildingIds.Add(bid), $"Duplicate logical owner for building {bid}!");
                    }
                }

                Assert.AreEqual(1, foundOwners.Count,
                    "1,200m multi-chunk road segment must have EXACTLY one logical owner chunk.");
                ChunkCoord longRoadOwner = foundOwners[0];

                // 2. Verify all 5 crossed chunks (0,0)..(4,0) reference longRoadOwner in OwnerDependencies (except the owner itself)
                for (int cx = 0; cx <= 4; cx++)
                {
                    var crossed = new ChunkCoord(cx, 0);
                    Assert.IsTrue(store.TryGetIndexEntry(crossed, out OfflineChunkIndexEntry entry),
                        $"Crossed chunk {crossed} must be indexed.");
                    if (crossed != longRoadOwner)
                    {
                        CollectionAssert.Contains(entry.OwnerDependencies, longRoadOwner,
                            $"Crossed chunk {crossed} must list owner {longRoadOwner} in OwnerDependencies.");
                    }
                }

                // 3. Verify lossless case-sensitive tags ("Name" vs "name") & POI->Building parent link
                Assert.IsTrue(store.TryLocateElement(OsmElementKind.Node, 2001UL, out ChunkCoord poiChunk, out _));
                ChunkPayload poiPayload = store.LoadChunkAsync(poiChunk).GetAwaiter().GetResult();
                LosslessOsmFeatureRecord poiRec = null;
                LosslessOsmFeatureRecord untaggedVertex = null;
                for (int i = 0; i < poiPayload.RawFeatures.Count; i++)
                {
                    var rf = poiPayload.RawFeatures[i];
                    if (rf.Kind == OsmElementKind.Node && rf.OsmId == 2001UL) poiRec = rf;
                    if (rf.Kind == OsmElementKind.Node && rf.OsmId == 1003UL) untaggedVertex = rf;
                }

                Assert.IsNotNull(poiRec, "Standalone tagged POI node 2001 must be preserved.");
                Assert.IsTrue(poiRec.TryGetTagCaseSensitive("Name", out string upperName));
                Assert.IsTrue(poiRec.TryGetTagCaseSensitive("name", out string lowerName));
                Assert.AreEqual("CaseUpper", upperName);
                Assert.AreEqual("caseLower", lowerName);
                Assert.AreEqual(7u, poiRec.Version);
                Assert.AreEqual(OsmElementKind.Way, poiRec.ParentKind);
                Assert.AreEqual(6001UL, poiRec.ParentOsmId, "POI inside building 6001 must link to parent building.");
                Assert.IsNull(untaggedVertex, "Untagged way vertex node 1003 must NOT become a fake feature.");

                // 4. Verify non-road long railway line (way 7001) emitted derived PartIndex >= 1 slices across crossed chunks
                var railwayPartIndices = new List<ushort>();
                foreach (ChunkCoord coord in store.IndexedChunks)
                {
                    ChunkPayload p = store.LoadChunkAsync(coord).GetAwaiter().GetResult();
                    for (int i = 0; i < p.RawFeatures.Count; i++)
                    {
                        var rf = p.RawFeatures[i];
                        if (rf.Kind == OsmElementKind.Way && rf.OsmId == 7001UL)
                        {
                            railwayPartIndices.Add(rf.PartIndex);
                        }
                    }
                }
                Assert.Contains((ushort)0, railwayPartIndices, "Railway must have primary owner PartIndex=0.");
                Assert.IsTrue(railwayPartIndices.Exists(pi => pi >= 1), "Multi-chunk railway must emit PartIndex >= 1 visual slices.");

                // 5. Verify O(log N) disk element locator for node, way, and relation
                Assert.IsTrue(store.TryLocateElement(OsmElementKind.Way, 4001UL, out ChunkCoord wayChunk, out Vector3 wayPos));
                Assert.AreEqual(longRoadOwner, wayChunk);
                Assert.AreEqual(100f, wayPos.z, 0.5f);
                Assert.IsTrue(store.TryLocateElement(OsmElementKind.Relation, 5001UL, out _, out _));

                // 6. Verify a roadless chunk inside [min..max] (at (600m, 600m)) returns a valid empty ChunkPayload; outside returns CanProvideChunk == false
                var emptyInside = store.Grid.WorldToChunkXZ(600f, 600f);
                Assert.IsTrue(store.CanProvideChunk(emptyInside));
                Assert.IsFalse(store.HasIndexedPayload(emptyInside));
                ChunkPayload emptyPayload = store.LoadChunkAsync(emptyInside).GetAwaiter().GetResult();
                Assert.IsTrue(emptyPayload.IsEmpty);
                Assert.IsFalse(store.CanProvideChunk(new ChunkCoord(999, 999)));
            }
        }

        [Test]
        public void CorruptPack_VersionMismatch_UnverifiedStatus_AndCancelledLoad_FailCleanlyWithoutNetworkFallback()
        {
            var transform = new CoordinateTransform(HanoiOriginLat, HanoiOriginLon, 0.0);
            string storeDir = Path.Combine(_tempDir, "corrupt_store");
            using (var ms = new MemoryStream(BuildSyntheticOsmpBytes(transform), writable: false))
            {
                OfflineChunkStore.BakeFromProjectedStream(ms, storeDir, WorldChunkGrid.DefaultChunkSizeMeters);
            }

            // 1. Cancelled load throws OperationCanceledException
            using (var store = new OfflineChunkStore(storeDir))
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Throws<OperationCanceledException>(() =>
                    store.LoadChunkAsync(store.IndexedChunks[0], cts.Token).GetAwaiter().GetResult());
            }

            // 2. Corrupt 1 byte inside chunks.pack -> throws InvalidDataException
            string packPath = Path.Combine(storeDir, OfflineChunkStore.PackFileName);
            byte[] packOrig = File.ReadAllBytes(packPath);
            byte[] packCorrupt = (byte[])packOrig.Clone();
            packCorrupt[Math.Min(packCorrupt.Length - 1, 20)] ^= 0xFF;
            File.WriteAllBytes(packPath, packCorrupt);

            using (var store = new OfflineChunkStore(storeDir))
            {
                Assert.Throws<InvalidDataException>(() =>
                    store.LoadChunkAsync(store.IndexedChunks[0]).GetAwaiter().GetResult());
            }
            File.WriteAllBytes(packPath, packOrig);

            // 3. Unverified snapshot_status -> throws InvalidDataException on open
            string manifestPath = Path.Combine(storeDir, OfflineChunkStore.ManifestFileName);
            string manifestOrig = File.ReadAllText(manifestPath, Encoding.UTF8);
            File.WriteAllText(manifestPath, manifestOrig.Replace("\"verified\"", "\"unverified\""), Encoding.UTF8);
            Assert.Throws<InvalidDataException>(() => new OfflineChunkStore(storeDir));

            // 4. Schema version mismatch -> throws InvalidDataException on open
            File.WriteAllText(manifestPath, manifestOrig.Replace("\"schema_version\": 1", "\"schema_version\": 99"), Encoding.UTF8);
            Assert.Throws<InvalidDataException>(() => new OfflineChunkStore(storeDir));
        }

        [Test]
        public void SlowDiskIo_HoldsSimulationStepWithoutBurningSteps_AndFarJumpCancelsStaleGeneration()
        {
            var grid = new WorldChunkGrid(256f, new CoordinateTransform(HanoiOriginLat, HanoiOriginLon, 0.0));
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowSource = new GatedChunkDataSource(grid, gate.Task);

            var mgrGo = new GameObject("OfflineHoldGateMgr");
            var trafficGo = new GameObject("OfflineHoldGateTraffic");
            var worldRoot = new GameObject("OfflineHoldGateRoot");

            try
            {
                var trafficMgr = trafficGo.AddComponent<TrafficSimulationManager>();
                trafficMgr.AutoStart = false;
                trafficMgr.VehicleCount = 6;
                trafficMgr.Config.RandomSeed = 12345u;

                var streamingMgr = mgrGo.AddComponent<WorldStreamingManager>();
                streamingMgr.AutoStart = false;
                streamingMgr.WorldRoot = worldRoot.transform;
                streamingMgr.TrafficManager = trafficMgr;
                streamingMgr.Policy.Lod0RadiusMeters = 200f;
                streamingMgr.Policy.Lod1RadiusMeters = 400f;
                streamingMgr.Policy.SimEnterRadiusMeters = 200f;
                streamingMgr.Policy.SimExitRadiusMeters = 320f;
                streamingMgr.Budget.FrameUploadBudgetMs = 20f;

                streamingMgr.InitializeWithDataSource(slowSource);
                int initialGen = streamingMgr.Controller.RequestGeneration;

                // Seed a local road network on trafficMgr so we can verify session.Advance burns 0 steps while I/O is blocked
                RoadNetworkData starterNet = BuildSimpleTwoLaneSegment(0f, 0f, 120f, 0f, 9001UL, 10UL, 11UL);
                trafficMgr.InitializeSimulation(starterNet);
                int stepBefore = trafficMgr.Engine.StepIndex;

                // First StepStreaming dispatches async load for (0,0) which is blocked on `gate`
                var anchor = new StreamingAnchorState(new Vector3(64f, 0f, 64f));
                streamingMgr.StepStreaming(anchor);
                Assert.IsTrue(streamingMgr.IsWaitingForSimulationData, "Must report waiting while disk I/O gate is held.");

                int executedWhileBlocked = trafficMgr.Session.Advance(0.10f, 1.0f, 1f / 30f, maxSubSteps: 4);
                Assert.AreEqual(0, executedWhileBlocked, "Simulation must execute 0 steps while required chunks are still loading.");
                Assert.AreEqual(stepBefore, trafficMgr.Engine.StepIndex);

                // Far-jump cancels old generation and discards stale completions
                streamingMgr.JumpToCoordinate(HanoiOriginLat + 0.05, HanoiOriginLon + 0.05);
                Assert.Greater(streamingMgr.Controller.RequestGeneration, initialGen,
                    "Far-jump must increment RequestGeneration.");
                Assert.AreEqual(streamingMgr.Controller.RequestGeneration, streamingMgr.LastViewerJumpGeneration);
                Assert.AreEqual(1, streamingMgr.TotalViewerJumps);
                Assert.IsTrue(streamingMgr.IsWaitingForSimulationData, "Destination chunks are still loading after far-jump.");

                // Release I/O gate; stale old-generation task must be ignored, destination loads complete, and stepping resumes!
                gate.TrySetResult(true);

                // Jump back to origin (0,0) where our synthetic gated source serves road data
                streamingMgr.JumpToCoordinate(HanoiOriginLat, HanoiOriginLon);
                var originAnchor = new StreamingAnchorState(new Vector3(64f, 0f, 64f));

                int executedAfterReady = 0;
                for (int i = 0; i < 40; i++)
                {
                    streamingMgr.StepStreaming(originAnchor);
                    if (!streamingMgr.IsWaitingForSimulationData)
                    {
                        executedAfterReady = trafficMgr.Session.Advance(0.05f, 1.0f, 1f / 30f, maxSubSteps: 4);
                        if (executedAfterReady > 0) break;
                    }
                    Thread.Sleep(5);
                }

                Assert.IsFalse(streamingMgr.IsWaitingForSimulationData, "Waiting state must clear once destination chunks finish loading.");
                Assert.Greater(executedAfterReady, 0, "Simulation must resume stepping once chunks are ready.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mgrGo);
                UnityEngine.Object.DestroyImmediate(trafficGo);
                UnityEngine.Object.DestroyImmediate(worldRoot);
            }
        }

        [Test]
        public void ChunkPayload_BuildHaloContextNetwork_DoesNotMutateOwnedMetadata()
        {
            var expectedBounds = new Bounds(new Vector3(12.5f, 3.25f, -24.75f), new Vector3(256f, 48f, 256f));
            var ownedMeta = new MapMetadata
            {
                SourceHash = "src-hash-abc123",
                CacheKey = "cache-key-xyz789",
                SourceContentHash = "content-hash-def456",
                DatasetVersion = "dataset-v2026.12",
                TimestampUtc = "2026-12-30T12:34:56Z",
                OriginLatitude = HanoiOriginLat,
                OriginLongitude = HanoiOriginLon,
                OriginElevation = 14.25,
                RadiusMeters = 512.5f,
                ScaleCorrection = 0.9334f,
                BoundingBoxLocal = expectedBounds,
                SegmentCount = 1,
                LaneCount = 2,
                JunctionCount = 1,
                RestrictionCount = 1,
                BuildingCount = 1,
                WaterBodyCount = 1,
                LandAreaCount = 1,
                TreeCount = 1,
                AttributionNotice = "Custom Test Attribution"
            };

            RoadNetworkData owned = BuildSimpleTwoLaneSegment(10f, 20f, 110f, 20f, 41001UL, 501UL, 502UL);
            owned.Junctions.Add(new CanonicalJunction
            {
                JunctionId = 501UL,
                OsmNodeId = 501UL,
                Position = new Vector3(10f, 0f, 20f)
            });
            owned.Restrictions.Add(new TurnRestriction
            {
                RelationId = 61001UL,
                RestrictionType = RestrictionType.NoLeftTurn,
                FromWayId = 41001UL,
                ViaNodeId = 501UL,
                ToWayId = 41002UL,
                IsBanned = true
            });
            owned.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 71001UL,
                FootprintLocal = new[]
                {
                    new Vector3(20f, 0f, 30f),
                    new Vector3(30f, 0f, 30f),
                    new Vector3(30f, 0f, 40f),
                    new Vector3(20f, 0f, 40f)
                }
            });
            owned.WaterBodies.Add(new CanonicalWaterBody
            {
                OsmId = 81001UL,
                IsArea = true,
                OuterPolygonLocal = new[]
                {
                    new Vector3(50f, 0f, 50f),
                    new Vector3(70f, 0f, 50f),
                    new Vector3(70f, 0f, 70f),
                    new Vector3(50f, 0f, 70f)
                }
            });
            owned.LandAreas.Add(new CanonicalLandArea
            {
                OsmId = 82001UL,
                OuterPolygonLocal = new[]
                {
                    new Vector3(80f, 0f, 80f),
                    new Vector3(95f, 0f, 80f),
                    new Vector3(95f, 0f, 95f),
                    new Vector3(80f, 0f, 95f)
                }
            });
            owned.Trees.Add(new CanonicalTree
            {
                OsmNodeId = 83001UL,
                Position = new Vector3(15f, 0f, 25f),
                HeightMeters = 6f,
                CanopyRadius = 2.5f
            });
            owned.Metadata = ownedMeta;
            owned.BuildIndexes();

            var haloSegA = new CanonicalRoadSegment
            {
                SegmentId = CanonicalRoadSegment.CreateStableId(41002UL, 0),
                OsmWayId = 41002UL,
                RoadName = "Halo Avenue A",
                RoadClass = RoadClass.Secondary,
                TotalWidth = 7f,
                Polyline = new[] { new Vector3(110f, 0f, 20f), new Vector3(220f, 0f, 20f) },
                OsmNodeIds = new[] { 502UL, 503UL },
                Length = 110f
            };
            var haloSegB = new CanonicalRoadSegment
            {
                SegmentId = CanonicalRoadSegment.CreateStableId(41003UL, 0),
                OsmWayId = 41003UL,
                RoadName = "Halo Avenue B",
                RoadClass = RoadClass.Residential,
                TotalWidth = 6f,
                Polyline = new[] { new Vector3(10f, 0f, 20f), new Vector3(10f, 0f, 120f) },
                OsmNodeIds = new[] { 501UL, 504UL },
                Length = 100f
            };
            var haloJunc = new CanonicalJunction
            {
                JunctionId = 502UL,
                OsmNodeId = 502UL,
                Position = new Vector3(110f, 0f, 20f)
            };

            var coord = new ChunkCoord(0, 0);
            var bounds = new ChunkBounds2D(0f, 256f, 0f, 256f);
            var payload = new ChunkPayload(
                coord,
                bounds,
                owned,
                boundaryHaloSegments: new[] { haloSegA, haloSegB },
                boundaryHaloJunctions: new[] { haloJunc });

            RoadNetworkData combined = payload.BuildHaloContextNetwork();

            Assert.IsNotNull(combined);
            Assert.IsNotNull(combined.Metadata);
            Assert.AreNotSame(payload.OwnedNetwork.Metadata, combined.Metadata,
                "Combined halo view must use a cloned MapMetadata instance.");

            // Verify combined view cloned all provenance/spatial fields and updated counts.
            Assert.AreEqual("src-hash-abc123", combined.Metadata.SourceHash);
            Assert.AreEqual("cache-key-xyz789", combined.Metadata.CacheKey);
            Assert.AreEqual("content-hash-def456", combined.Metadata.SourceContentHash);
            Assert.AreEqual("dataset-v2026.12", combined.Metadata.DatasetVersion);
            Assert.AreEqual("2026-12-30T12:34:56Z", combined.Metadata.TimestampUtc);
            Assert.AreEqual(HanoiOriginLat, combined.Metadata.OriginLatitude, 1e-9);
            Assert.AreEqual(HanoiOriginLon, combined.Metadata.OriginLongitude, 1e-9);
            Assert.AreEqual(14.25, combined.Metadata.OriginElevation, 1e-9);
            Assert.AreEqual(512.5f, combined.Metadata.RadiusMeters, 1e-5f);
            Assert.AreEqual(0.9334f, combined.Metadata.ScaleCorrection, 1e-5f);
            Assert.AreEqual(expectedBounds, combined.Metadata.BoundingBoxLocal);
            Assert.AreEqual("Custom Test Attribution", combined.Metadata.AttributionNotice);
            Assert.AreEqual(3, combined.Metadata.SegmentCount);
            Assert.AreEqual(2, combined.Metadata.LaneCount);
            Assert.AreEqual(2, combined.Metadata.JunctionCount);
            Assert.AreEqual(1, combined.Metadata.RestrictionCount);
            Assert.AreEqual(1, combined.Metadata.BuildingCount);
            Assert.AreEqual(1, combined.Metadata.WaterBodyCount);
            Assert.AreEqual(1, combined.Metadata.LandAreaCount);
            Assert.AreEqual(1, combined.Metadata.TreeCount);

            // Simulate adding a halo building to the combined view and re-indexing; owned metadata must stay isolated.
            combined.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 71002UL,
                FootprintLocal = new[]
                {
                    new Vector3(260f, 0f, 30f),
                    new Vector3(270f, 0f, 30f),
                    new Vector3(270f, 0f, 40f),
                    new Vector3(260f, 0f, 40f)
                }
            });
            combined.BuildIndexes();
            Assert.AreEqual(2, combined.Metadata.BuildingCount);

            // Assert EVERY single field on OwnedNetwork.Metadata remains completely unchanged.
            MapMetadata after = payload.OwnedNetwork.Metadata;
            Assert.AreSame(ownedMeta, after);
            Assert.AreEqual("src-hash-abc123", after.SourceHash);
            Assert.AreEqual("cache-key-xyz789", after.CacheKey);
            Assert.AreEqual("content-hash-def456", after.SourceContentHash);
            Assert.AreEqual("dataset-v2026.12", after.DatasetVersion);
            Assert.AreEqual("2026-12-30T12:34:56Z", after.TimestampUtc);
            Assert.AreEqual(HanoiOriginLat, after.OriginLatitude, 1e-9);
            Assert.AreEqual(HanoiOriginLon, after.OriginLongitude, 1e-9);
            Assert.AreEqual(14.25, after.OriginElevation, 1e-9);
            Assert.AreEqual(512.5f, after.RadiusMeters, 1e-5f);
            Assert.AreEqual(0.9334f, after.ScaleCorrection, 1e-5f);
            Assert.AreEqual(expectedBounds, after.BoundingBoxLocal);
            Assert.AreEqual(1, after.SegmentCount);
            Assert.AreEqual(2, after.LaneCount);
            Assert.AreEqual(1, after.JunctionCount);
            Assert.AreEqual(1, after.RestrictionCount);
            Assert.AreEqual(1, after.BuildingCount);
            Assert.AreEqual(1, after.WaterBodyCount);
            Assert.AreEqual(1, after.LandAreaCount);
            Assert.AreEqual(1, after.TreeCount);
            Assert.AreEqual("Custom Test Attribution", after.AttributionNotice);

            // Null OwnedNetwork.Metadata case: must not throw NullReferenceException and must leave OwnedNetwork.Metadata == null.
            RoadNetworkData ownedNullMeta = BuildSimpleTwoLaneSegment(0f, 0f, 80f, 0f, 42001UL, 601UL, 602UL);
            ownedNullMeta.Buildings.Add(new CanonicalBuilding { OsmWayId = 72001UL });
            ownedNullMeta.Metadata = null;

            var nullMetaPayload = new ChunkPayload(
                coord,
                bounds,
                ownedNullMeta,
                boundaryHaloSegments: new[] { haloSegA },
                boundaryHaloJunctions: new[] { haloJunc });

            RoadNetworkData combinedFromNull = null;
            Assert.DoesNotThrow(() => combinedFromNull = nullMetaPayload.BuildHaloContextNetwork(),
                "BuildHaloContextNetwork must handle OwnedNetwork.Metadata == null without throwing.");
            Assert.IsNull(nullMetaPayload.OwnedNetwork.Metadata,
                "OwnedNetwork.Metadata must remain null when originally null.");
            Assert.IsNotNull(combinedFromNull);
            Assert.IsNotNull(combinedFromNull.Metadata);
            Assert.AreEqual(2, combinedFromNull.Metadata.SegmentCount);
            Assert.AreEqual(1, combinedFromNull.Metadata.JunctionCount);
            Assert.AreEqual(1, combinedFromNull.Metadata.BuildingCount);
        }

        [Test]
        public void StreamingAssetsHanoiMap_OpensAndReadsChunksCleanly_WithBinaryCodecCompatibility()
        {
            string hanoiMapDir = Path.Combine(Application.streamingAssetsPath, "HanoiMap");
            Assert.IsTrue(Directory.Exists(hanoiMapDir),
                $"Expected StreamingAssets offline store at '{hanoiMapDir}'.");

            using (var store = new OfflineChunkStore(hanoiMapDir))
            {
                Assert.AreEqual(OfflineChunkStore.ManifestFormat, store.Manifest.format);
                Assert.AreEqual((int)OfflineChunkStore.SupportedSchemaVersion, store.Manifest.schema_version);
                Assert.AreEqual(OfflineChunkStore.VerifiedStatus, store.Manifest.snapshot_status);
                Assert.Greater(store.IndexedChunkCount, 0);
                Assert.Greater(store.ElementCount, 0);

                var sampleCoords = new List<ChunkCoord>();
                var originCoord = new ChunkCoord(0, 0);
                if (store.HasIndexedPayload(originCoord))
                {
                    sampleCoords.Add(originCoord);
                }
                ChunkCoord firstIndexed = store.IndexedChunks[0];
                if (!sampleCoords.Contains(firstIndexed))
                {
                    sampleCoords.Add(firstIndexed);
                }
                ChunkCoord midIndexed = store.IndexedChunks[store.IndexedChunks.Count / 2];
                if (!sampleCoords.Contains(midIndexed))
                {
                    sampleCoords.Add(midIndexed);
                }

                bool verifiedElementLocator = false;
                for (int i = 0; i < sampleCoords.Count; i++)
                {
                    ChunkCoord coord = sampleCoords[i];
                    ChunkPayload full = store.LoadChunkAsync(coord).GetAwaiter().GetResult();
                    Assert.IsNotNull(full);
                    Assert.AreEqual(coord, full.Coord);
                    Assert.IsNotNull(full.OwnedNetwork);
                    Assert.IsNotNull(full.OwnedNetwork.Metadata);

                    int origSegCount = full.OwnedNetwork.Metadata.SegmentCount;
                    int origJuncCount = full.OwnedNetwork.Metadata.JunctionCount;
                    int origBldgCount = full.OwnedNetwork.Metadata.BuildingCount;

                    RoadNetworkData haloCtx = full.BuildHaloContextNetwork();
                    Assert.IsNotNull(haloCtx);
                    Assert.AreNotSame(full.OwnedNetwork.Metadata, haloCtx.Metadata);
                    Assert.AreEqual(origSegCount, full.OwnedNetwork.Metadata.SegmentCount);
                    Assert.AreEqual(origJuncCount, full.OwnedNetwork.Metadata.JunctionCount);
                    Assert.AreEqual(origBldgCount, full.OwnedNetwork.Metadata.BuildingCount);

                    ChunkPayload trafficSlice = store.LoadTrafficSliceAsync(coord).GetAwaiter().GetResult();
                    Assert.IsNotNull(trafficSlice);
                    Assert.AreEqual(0, trafficSlice.RawFeatures.Count);
                    Assert.AreEqual(full.OwnedNetwork.Segments.Count, trafficSlice.OwnedNetwork.Segments.Count);

                    if (!verifiedElementLocator && full.OwnedNetwork.Segments.Count > 0)
                    {
                        ulong wayId = full.OwnedNetwork.Segments[0].OsmWayId;
                        if (wayId != 0UL)
                        {
                            Assert.IsTrue(store.TryLocateElement(OsmElementKind.Way, wayId, out _, out _),
                                $"Expected elements.idx to locate owned road way {wayId} from chunk {coord}.");
                            verifiedElementLocator = true;
                        }
                    }
                }

                // Also verify visual context loading succeeds cleanly on the first sampled chunk without mutating owned metadata.
                ChunkCoord visualCoord = sampleCoords[0];
                ChunkPayload visual = store.LoadVisualChunkAsync(visualCoord).GetAwaiter().GetResult();
                Assert.IsNotNull(visual);
                Assert.AreEqual(visual.OwnedNetwork.Segments.Count, visual.OwnedNetwork.Metadata.SegmentCount);
                Assert.AreEqual(visual.OwnedNetwork.Buildings.Count, visual.OwnedNetwork.Metadata.BuildingCount);
                Assert.IsNotNull(visual.BuildHaloContextNetwork());
            }
        }

        private sealed class GatedChunkDataSource : IChunkDataSource
        {
            private readonly Task _gate;
            private readonly ChunkPayload _originPayload;

            public WorldChunkGrid Grid { get; }

            public GatedChunkDataSource(WorldChunkGrid grid, Task gate)
            {
                Grid = grid;
                _gate = gate;
                var coord = new ChunkCoord(0, 0);
                RoadNetworkData net = BuildSimpleTwoLaneSegment(20f, 40f, 180f, 40f, 8001UL, 100UL, 101UL);
                _originPayload = new ChunkPayload(coord, grid.GetChunkBounds(coord), net);
            }

            public bool CanProvideChunk(ChunkCoord coord) => coord.X >= -200 && coord.X <= 200 && coord.Z >= -200 && coord.Z <= 200;

            public async Task<ChunkPayload> LoadChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _gate.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (coord == new ChunkCoord(0, 0))
                {
                    return _originPayload;
                }

                return new ChunkPayload(coord, Grid.GetChunkBounds(coord), new RoadNetworkData());
            }
        }

        private static RoadNetworkData BuildSimpleTwoLaneSegment(
            float x0, float z0, float x1, float z1,
            ulong wayId, ulong nodeA, ulong nodeB)
        {
            var net = new RoadNetworkData();
            long segId = CanonicalRoadSegment.CreateStableId(wayId, 0);
            float len = Vector2.Distance(new Vector2(x0, z0), new Vector2(x1, z1));
            var seg = new CanonicalRoadSegment
            {
                SegmentId = segId,
                OsmWayId = wayId,
                RoadName = "Test Street",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                TotalWidth = 7f,
                ForwardWidth = 3.5f,
                BackwardWidth = 3.5f,
                SpeedLimitMps = 13.9f,
                Polyline = new[] { new Vector3(x0, 0f, z0), new Vector3(x1, 0f, z1) },
                OsmNodeIds = new[] { nodeA, nodeB },
                Length = len
            };
            var fwd = new CanonicalLane
            {
                LaneId = CanonicalLane.GenerateLaneId(segId, 1, 0),
                ParentSegmentId = segId,
                OsmWayId = wayId,
                RelativeLaneIndex = 0,
                TravelDirection = 1,
                Width = 3.5f,
                SpeedLimitMps = 13.9f,
                TurnMask = TurnDirection.All,
                Centerline = new[] { new Vector3(x0, 0f, z0 - 1.75f), new Vector3(x1, 0f, z1 - 1.75f) },
                Length = len
            };
            var bwd = new CanonicalLane
            {
                LaneId = CanonicalLane.GenerateLaneId(segId, -1, 0),
                ParentSegmentId = segId,
                OsmWayId = wayId,
                RelativeLaneIndex = 0,
                TravelDirection = -1,
                Width = 3.5f,
                SpeedLimitMps = 13.9f,
                TurnMask = TurnDirection.All,
                Centerline = new[] { new Vector3(x1, 0f, z1 + 1.75f), new Vector3(x0, 0f, z0 + 1.75f) },
                Length = len
            };
            seg.ForwardLaneIds.Add(fwd.LaneId);
            seg.BackwardLaneIds.Add(bwd.LaneId);
            net.Segments.Add(seg);
            net.Lanes.Add(fwd);
            net.Lanes.Add(bwd);
            net.BuildIndexes();
            return net;
        }

        private static byte[] BuildSyntheticOsmpBytes(CoordinateTransform transform)
        {
            var nodes = new List<ProjectedOsmNode>();
            ProjectedOsmNode MakeNode(ulong id, uint ver, float x, float z, params LosslessOsmTag[] tags)
            {
                transform.Inverse(new Vector3(x, 0f, z), out double lat, out double lon);
                return new ProjectedOsmNode
                {
                    Id = id,
                    Version = ver,
                    InScope = true,
                    Latitude = lat,
                    Longitude = lon,
                    LocalX = x,
                    LocalZ = z,
                    Tags = tags ?? Array.Empty<LosslessOsmTag>()
                };
            }

            // Long 1,200m road nodes along Z=100 (X=0 -> X=1200 crossing chunks (0,0)..(4,0))
            nodes.Add(MakeNode(1001UL, 2u, 0f, 100f, new LosslessOsmTag("highway", "traffic_signals")));
            nodes.Add(MakeNode(1003UL, 1u, 600f, 100f)); // untagged way vertex node
            nodes.Add(MakeNode(1002UL, 3u, 1200f, 100f));
            // Cross road at X=1200
            nodes.Add(MakeNode(1004UL, 1u, 1200f, 0f));
            nodes.Add(MakeNode(1005UL, 1u, 1200f, 200f));

            // Building 6001 footprint around (100, 100) + POI 2001 strictly inside it
            nodes.Add(MakeNode(601UL, 1u, 80f, 120f));
            nodes.Add(MakeNode(602UL, 1u, 120f, 120f));
            nodes.Add(MakeNode(603UL, 1u, 120f, 160f));
            nodes.Add(MakeNode(604UL, 1u, 80f, 160f));
            nodes.Add(MakeNode(2001UL, 7u, 100f, 140f,
                new LosslessOsmTag("amenity", "cafe"),
                new LosslessOsmTag("Name", "CaseUpper"),
                new LosslessOsmTag("name", "caseLower")));

            // Long non-road railway line crossing chunks (0,1)..(3,1)
            nodes.Add(MakeNode(701UL, 1u, 50f, 320f));
            nodes.Add(MakeNode(702UL, 1u, 900f, 320f));

            // Distant corner node so (2,2) is a valid roadless empty chunk inside store bounds
            nodes.Add(MakeNode(3001UL, 1u, 1000f, 1000f));

            var ways = new List<ProjectedOsmWay>
            {
                new ProjectedOsmWay
                {
                    Id = 4001UL,
                    Version = 4u,
                    InScope = true,
                    NodeRefs = new[] { 1001UL, 1003UL, 1002UL },
                    Tags = new[]
                    {
                        new LosslessOsmTag("highway", "primary"),
                        new LosslessOsmTag("name", "Long Multi-Chunk Avenue")
                    }
                },
                new ProjectedOsmWay
                {
                    Id = 4002UL,
                    Version = 1u,
                    InScope = true,
                    NodeRefs = new[] { 1004UL, 1002UL, 1005UL },
                    Tags = new[]
                    {
                        new LosslessOsmTag("highway", "secondary"),
                        new LosslessOsmTag("name", "East Cross Street")
                    }
                },
                new ProjectedOsmWay
                {
                    Id = 6001UL,
                    Version = 2u,
                    InScope = true,
                    NodeRefs = new[] { 601UL, 602UL, 603UL, 604UL, 601UL },
                    Tags = new[]
                    {
                        new LosslessOsmTag("building", "yes"),
                        new LosslessOsmTag("building:levels", "4")
                    }
                },
                new ProjectedOsmWay
                {
                    Id = 7001UL,
                    Version = 1u,
                    InScope = true,
                    NodeRefs = new[] { 701UL, 702UL },
                    Tags = new[]
                    {
                        new LosslessOsmTag("railway", "rail")
                    }
                }
            };

            var relations = new List<ProjectedOsmRelation>
            {
                new ProjectedOsmRelation
                {
                    Id = 5001UL,
                    Version = 1u,
                    InScope = true,
                    Members = new[]
                    {
                        new LosslessOsmMember(OsmElementKind.Way, 4001UL, "from"),
                        new LosslessOsmMember(OsmElementKind.Node, 1002UL, "via"),
                        new LosslessOsmMember(OsmElementKind.Way, 4002UL, "to")
                    },
                    Tags = new[]
                    {
                        new LosslessOsmTag("type", "restriction"),
                        new LosslessOsmTag("restriction", "no_left_turn")
                    }
                }
            };

            var header = new ProjectedOsmHeader
            {
                SnapshotId = "2026-12-27T00:00:00Z",
                SourcePbfSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                Attribution = "© OpenStreetMap contributors (ODbL)",
                OriginLatitude = HanoiOriginLat,
                OriginLongitude = HanoiOriginLon,
                ScaleCorrection = transform.ScaleCorrectionFactor
            };

            using (var ms = new MemoryStream())
            {
                ProjectedOsmBinarySource.WriteProjectedBinary(ms, header, nodes, ways, relations);
                return ms.ToArray();
            }
        }
    }
}
