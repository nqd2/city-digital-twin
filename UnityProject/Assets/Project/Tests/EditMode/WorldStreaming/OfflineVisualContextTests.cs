using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Map.Osm;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public sealed class OfflineVisualContextTests
    {
        private string _directory;
        private OfflineChunkStore _store;
        private static readonly ChunkCoord Origin = new ChunkCoord(0, 0);

        [SetUp]
        public void Bake()
        {
            _directory = Path.Combine(Path.GetTempPath(), "visual_context_" + Guid.NewGuid().ToString("N"));
            var transform = new CoordinateTransform(21.028511, 105.854444, 0);
            var nodes = new List<ProjectedOsmNode>();
            var ways = new List<ProjectedOsmWay>();
            ulong Point(float x, float z)
            {
                transform.Inverse(new Vector3(x, 0f, z), out double lat, out double lon);
                ulong id = (ulong)nodes.Count + 1;
                nodes.Add(new ProjectedOsmNode
                {
                    Id = id, InScope = true, Version = 1, LocalX = x, LocalZ = z,
                    Latitude = lat, Longitude = lon, Tags = Array.Empty<LosslessOsmTag>()
                });
                return id;
            }
            void Way(ulong id, ulong[] points, params LosslessOsmTag[] tags)
            {
                ways.Add(new ProjectedOsmWay { Id = id, InScope = true, Version = 1, NodeRefs = points, Tags = tags });
            }
            void Area(ulong id, float x, float z, string key, string value)
            {
                ulong first = Point(x, z);
                Way(id, new[] { first, Point(x + 12, z), Point(x + 12, z + 15), Point(x, z + 15), first },
                    new LosslessOsmTag(key, value));
            }

            Way(103, new[] { Point(245, 10), Point(245, 240) }, new LosslessOsmTag("highway", "residential"));
            Way(101, new[] { Point(264, 10), Point(264, 240) }, new LosslessOsmTag("highway", "primary"),
                new LosslessOsmTag("bridge", "yes"), new LosslessOsmTag("layer", "1"));
            Way(102, new[] { Point(420, 10), Point(420, 240) }, new LosslessOsmTag("highway", "secondary"));
            // Its midpoint owner is two cells away. Only the north cell lists that dependency.
            Way(104, new[] { Point(10, 267), Point(1400, 267) }, new LosslessOsmTag("highway", "primary"));
            Area(201, 270, 20, "building", "yes");
            Area(202, 270, 70, "natural", "water");
            Area(203, 270, 130, "leisure", "park");
            Area(204, 460, 20, "building", "yes");
            OfflineChunkStore.BakeFromProjectedDocument(new ProjectedOsmDocument
            {
                Header = new ProjectedOsmHeader
                {
                    SnapshotId = "offline-visual-test", OriginLatitude = 21.028511,
                    OriginLongitude = 105.854444, ScaleCorrection = transform.ScaleCorrectionFactor
                },
                Nodes = nodes.ToArray(), Ways = ways.ToArray()
            }, _directory, chunkSizeMeters: 256f);
            _store = new OfflineChunkStore(_directory, maxConcurrentReads: 1);
        }

        [TearDown]
        public void Cleanup()
        {
            _store?.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        [Test]
        public void NearbyDisconnectedFeatures_AreGeometryOnly_AndFarFeaturesAreFiltered()
        {
            var plain = _store.LoadChunkAsync(Origin).GetAwaiter().GetResult();
            var visual = _store.LoadVisualChunkAsync(Origin).GetAwaiter().GetResult();
            var context = visual.BuildHaloContextNetwork();
            CollectionAssert.AreEqual(new ulong[] { 101, 103, 104 }, context.Segments.Select(s => s.OsmWayId));
            var bridge = context.Segments.Single(s => s.OsmWayId == 101);
            Assert.IsTrue(bridge.IsBridge);
            Assert.AreEqual(1, bridge.Layer);
            CollectionAssert.AreEqual(new ulong[] { 201 }, context.Buildings.Select(b => b.OsmWayId));
            CollectionAssert.AreEqual(new ulong[] { 202 }, context.WaterBodies.Select(w => w.OsmId));
            CollectionAssert.AreEqual(new ulong[] { 203 }, context.LandAreas.Select(a => a.OsmId));
            CollectionAssert.AreEqual(new ulong[] { 103 }, visual.OwnedNetwork.Segments.Select(s => s.OsmWayId));
            Assert.AreEqual(1, visual.OwnedNetwork.Metadata.SegmentCount);
            Assert.AreEqual(0, visual.OwnedNetwork.Metadata.BuildingCount);
            Assert.IsNotEmpty(visual.OwnedNetwork.Lanes);
            CollectionAssert.AreEqual(plain.OwnedNetwork.Lanes.Select(l => l.LaneId), visual.OwnedNetwork.Lanes.Select(l => l.LaneId));
            CollectionAssert.AreEqual(plain.RawFeatures.Select(r => r.OsmId), visual.RawFeatures.Select(r => r.OsmId));
            CollectionAssert.AreEqual(plain.BoundaryHaloSegments.Select(s => s.SegmentId), visual.BoundaryHaloSegments.Select(s => s.SegmentId));
            CollectionAssert.AreEqual(plain.OwnerDependencies, visual.OwnerDependencies);
            var topology = new CrossChunkTopologyGraph();
            topology.RegisterChunk(visual);
            Assert.IsFalse(topology.TryGetSegmentOwner(bridge.SegmentId, out _));
            var traffic = _store.LoadTrafficSliceAsync(Origin).GetAwaiter().GetResult();
            Assert.IsEmpty(traffic.RawFeatures);
            Assert.IsFalse(traffic.BuildHaloContextNetwork().TryGetSegment(bridge.SegmentId, out _));
        }

        [Test]
        public void OverlappingLoads_ReuseOnlySourceData_AndHonorCancellationOnCacheHits()
        {
            var first = _store.LoadVisualChunkAsync(Origin).GetAwaiter().GetResult();
            var east = _store.LoadVisualChunkAsync(new ChunkCoord(1, 0)).GetAwaiter().GetResult();
            Assert.IsTrue(east.BuildHaloContextNetwork().Segments.Any(s => s.OsmWayId == 103));
            Assert.IsFalse(east.OwnedNetwork.Segments.Any(s => s.OsmWayId == 103));
            Assert.Catch<OperationCanceledException>(() =>
                _store.LoadVisualChunkAsync(Origin, new CancellationToken(true)).GetAwaiter().GetResult());
            var again = _store.LoadVisualChunkAsync(Origin).GetAwaiter().GetResult();
            Assert.AreSame(first.OwnedNetwork, again.OwnedNetwork, "Overlapping visual requests reuse verified source data.");
            Assert.AreNotSame(first.BuildHaloContextNetwork(), again.BuildHaloContextNetwork(), "A combined view must not become a cache source.");
            CollectionAssert.AreEqual(first.BuildHaloContextNetwork().Segments.Select(s => s.SegmentId),
                again.BuildHaloContextNetwork().Segments.Select(s => s.SegmentId));
            Assert.IsFalse(again.BuildHaloContextNetwork().Buildings.Any(b => b.OsmWayId == 204));
        }
    }
}
