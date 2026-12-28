using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Import.Osm;
using Project.Map.Extraction;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEditor;
using UnityEngine;
using static Project.Diagnostics.Editor.MapGeometryAudit;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class MapGeometryAuditTests
    {
        private const long Alley = 58271227969536L;
        private const ulong House = 1040719543UL;
        private const long West = 14418131746819L, Middle = 72274479284224L, East = 85967059812352L;

        [TestCase("layer", "2", 2)]
        [TestCase("bridge", "yes", 1)]
        [TestCase("tunnel", "yes", -1)]
        [TestCase("name", "ground", 0)]
        public void BuildingLayer_SurvivesExtractionAndMapping(string tag, string value, int expected)
        {
            var doc = new OsmRawDocument();
            var way = new RawOsmWay { Id = 42, Tags = { ["building"] = "yes", [tag] = value } };
            doc.Ways.Add(way);
            foreach (var p in new[] { P(0, 0), P(0, 2), P(2, 0) })
            {
                ulong id = (ulong)doc.Nodes.Count + 1;
                doc.Nodes.Add(id, new RawOsmNode { Id = id, LocalPosition = p });
                way.NodeRefs.Add(id);
            }
            way.NodeRefs.Add(1);
            var building = OsmBuildingMapper.MapBuildings(OsmBuildingExtractor.Extract(doc)).Single();
            Assert.AreEqual(expected, building.Layer);
        }

        [TestCase(ChunkLodLevel.Lod0)]
        [TestCase(ChunkLodLevel.Lod1)]
        public void ConcaveFootprint_ReportsUnionAndSignedDepthOnlyOnSameGrade(ChunkLodLevel lod)
        {
            var road = Segment(1, 11, 12, P(-10, 0), P(10, 0), 4);
            var network = new RoadNetworkData { Segments = { road } };
            var building = new CanonicalBuilding
            {
                FootprintLocal = new[] { P(0, .5f), P(4, .5f), P(4, 1), P(1, 1), P(1, 3), P(0, 3) }
            };
            foreach (sbyte grade in new sbyte[] { 1, -1 })
            {
                road.Layer = grade;
                road.IsBridge = grade > 0;
                road.IsTunnel = grade < 0;
                var ribbon = Ribbon(network, road.SegmentId, lod);
                Assert.IsNotNull(ribbon);
                building.Layer = 0;
                var different = Measure(road, ribbon, building);
                Assert.AreEqual(Conflict.Clean, different.Cause);
                Assert.AreEqual(0, different.AreaM2);
                building.Layer = grade;
                // Add a second, partially overlapping strip entirely within the first.
                // A triangle sum counts these 1.5 m² twice. A convex hull fills the notch.
                ribbon.AddUpwardQuad(P(-1, -1), P(3, -1), P(-1, 1), P(3, 1));
                var same = Measure(road, ribbon, building);
                Assert.That(same.AreaM2, Is.EqualTo(3).Within(1e-6));
                Assert.That(same.SignedDistanceM, Is.EqualTo(-1.5).Within(1e-6));
                Assert.That(same.SourceCenterlineDistanceM, Is.EqualTo(0.5).Within(1e-6));
                Assert.AreEqual(Conflict.InferredWidthOverhang, same.Cause);
            }
        }

        [TestCase(0, 0)]
        [TestCase(3, 3)]
        public void BoundaryContactAndClearance_AreNotOverlap(int gap, int expected)
        {
            var road = Segment(1, 11, 12, P(-10, 0), P(10, 0), 4);
            var network = new RoadNetworkData { Segments = { road } };
            var house = new CanonicalBuilding { FootprintLocal = new[] { P(0, 2 + gap), P(5, 2 + gap), P(0, 7 + gap) } };
            var result = Measure(road, Ribbon(network, 1, ChunkLodLevel.Lod0), house);
            Assert.AreEqual(Conflict.Clean, result.Cause);
            Assert.AreEqual(0, result.AreaM2);
            Assert.That(result.SignedDistanceM, Is.EqualTo(expected).Within(1e-6));
        }

        [TestCase(ChunkLodLevel.Lod0, 6.926, 1.866)]
        [TestCase(ChunkLodLevel.Lod1, 1.075, 0.0)]
        public void FrozenAlley_WidthExperimentPreservesSourceCorner(ChunkLodLevel lod, double wideArea, double narrowArea)
        {
            var network = FrozenNetwork();
            var original = network.SegmentMap[Alley];
            var building = network.Buildings.Single(b => b.OsmWayId == House);
            Assert.AreEqual(889148376UL, original.OsmWayId);
            Assert.AreEqual(SourceConfidence.Inferred, original.WidthConfidence);
            Assert.AreEqual(4.6f, original.TotalWidth);
            Assert.AreEqual(9582158746UL, building.OsmNodeIds[3]);
            // The verified service=alley, motorcar=no, motorcycle=yes tags motivate this
            // counterfactual; 2 m is not a surveyed width. Keep the frozen asset untouched.
            var narrow = JsonUtility.FromJson<CanonicalRoadSegment>(JsonUtility.ToJson(original));
            narrow.TotalWidth = 2f;
            narrow.ForwardWidth = narrow.BackwardWidth = 1f;
            CollectionAssert.AreEqual(original.Polyline, narrow.Polyline);
            var variant = CopyNetwork(network);
            variant.Segments[variant.Segments.IndexOf(original)] = narrow;
            var before = Measure(original, Ribbon(network, Alley, lod), building, 2);
            var after = Measure(narrow, Ribbon(variant, Alley, lod), building, 2);
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"MapGeometryAudit {lod} segment={Alley} way={original.OsmWayId} building={House} source_m={before.SourceCenterlineDistanceM:F6} before_width_m={original.TotalWidth:F1} before_area_m2={before.AreaM2:F6} before_signed_m={before.SignedDistanceM:F6} before={before.Cause} after_width_m={narrow.TotalWidth:F1} after_area_m2={after.AreaM2:F6} after_signed_m={after.SignedDistanceM:F6} after={after.Cause}"));
            Assert.That(before.SourceCenterlineDistanceM, Is.EqualTo(.223).Within(.001));
            Assert.AreEqual(before.SourceCenterlineDistanceM, after.SourceCenterlineDistanceM);
            Assert.AreEqual(Conflict.InferredWidthOverhang, before.Cause);
            Assert.That(before.AreaM2, Is.EqualTo(wideArea).Within(.005));
            Assert.That(after.AreaM2, Is.EqualTo(narrowArea).Within(.005));
            Assert.Less(after.AreaM2, before.AreaM2);
            Assert.Greater(after.SignedDistanceM, before.SignedDistanceM);
            // The coarse proxy cuts the corner. A clean LOD1 does not resolve the source conflict.
            Assert.AreEqual(lod == ChunkLodLevel.Lod0 ? Conflict.RawSourceFootprintConflict : Conflict.Clean, after.Cause);
            Assert.AreEqual(4.6f, original.TotalWidth);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FrozenEndpointPairs_AreSourceDisconnectedInBothLoadOrders(bool reverse)
        {
            var source = FrozenNetwork();
            var graph = Partition(source, 128, reverse);
            var stitched = graph.BuildStitchedNetwork();
            Assert.AreEqual(220003231UL, source.SegmentMap[West].OsmWayId);
            Assert.AreEqual(1102821034UL, source.SegmentMap[Middle].OsmWayId);
            Assert.AreEqual(1311753232UL, source.SegmentMap[East].OsmWayId);
            CheckPair(West, Middle, 10091720079UL, 5716338016UL, 4.869);
            CheckPair(Middle, East, 10091720081UL, 12141939220UL, 6.523);
            CollectionAssert.AreEquivalent(source.SegmentMap.Keys, stitched.SegmentMap.Keys);
            CollectionAssert.AreEquivalent(source.Restrictions, stitched.Restrictions);
            foreach (long id in new[] { West, Middle, East, Alley })
            foreach (var lod in new[] { ChunkLodLevel.Lod0, ChunkLodLevel.Lod1 })
                Assert.IsTrue(HasRibbonParity(source, graph, id, lod), $"{id} {lod}");

            void CheckPair(long a, long b, ulong nodeA, ulong nodeB, double expected)
            {
                var gap = EndpointGaps(source, stitched, a, b).Single();
                TestContext.Out.WriteLine(FormattableString.Invariant(
                    $"MapGeometryAudit reverse={reverse} segments={a},{b} nodes={gap.NodeA},{gap.NodeB} gap_m={gap.DistanceM:F6} kind={gap.Kind}"));
                Assert.AreEqual(nodeA, gap.NodeA);
                Assert.AreEqual(nodeB, gap.NodeB);
                Assert.That(gap.DistanceM, Is.EqualTo(expected).Within(.002));
                Assert.AreEqual(GapKind.ValidCulDeSacOrSourceUnconnectedWays, gap.Kind);
            }
        }

        [Test]
        public void EndpointGaps_DistinguishBarrierGradeThresholdAndDroppedConnection()
        {
            var a = Segment(1, 11, 12, P(-20, 0), P(0, 0), 4);
            var b = Segment(2, 13, 14, P(5, 0), P(30, 0), 4);
            var network = new RoadNetworkData { Segments = { a, b } };
            var barriers = new HashSet<ulong> { 13 };
            Assert.AreEqual(GapKind.BarrierSeparated, EndpointGaps(network, network, 1, 2, barriers).Single().Kind);
            b.Layer = 1;
            Assert.IsEmpty(EndpointGaps(network, network, 1, 2));
            b.Layer = 0;
            b.Polyline[0] = P(10, 0);
            Assert.IsEmpty(EndpointGaps(network, network, 1, 2));
            b.Polyline[0] = a.EndPosition;
            b.OsmNodeIds[0] = a.EndNodeId;
            network.Junctions.Add(Junction(a, b));
            var stitched = Partition(network, 16, false).BuildStitchedNetwork();
            Assert.IsEmpty(EndpointGaps(network, stitched, 1, 2));
            stitched.Junctions.Single().ConnectedSegmentIds.Remove(b.SegmentId);
            Assert.AreEqual(GapKind.ChunkStitchingRegression, EndpointGaps(network, stitched, 1, 2).Single().Kind);
        }

        [TestCase(ChunkLodLevel.Lod0, false)]
        [TestCase(ChunkLodLevel.Lod0, true)]
        [TestCase(ChunkLodLevel.Lod1, false)]
        [TestCase(ChunkLodLevel.Lod1, true)]
        public void NegativeEdgesAndCorners_HaloMatchesWholeNetwork(ChunkLodLevel lod, bool reverse)
        {
            // Diagonal crosses (-32,-32) and (-16,-16). A separate east-west ribbon
            // crosses a negative cell edge. The narrow continuation forces an LOD0 taper.
            var a = Segment(1, 11, 12, P(-44, -44), P(-8, -8), 8);
            var b = Segment(2, 12, 13, P(-8, -8), P(28, 28), 2);
            var c = Segment(3, 14, 15, P(-30, -4), P(-2, -4), 4);
            var source = new RoadNetworkData { Segments = { a, b, c }, Junctions = { Junction(a, b) } };
            var graph = Partition(source, 16, reverse);
            Assert.IsTrue(graph.TryGetPayload(new ChunkCoord(-2, -2), out var owner));
            CollectionAssert.Contains(owner.BoundaryHaloSegments, b);
            Assert.AreEqual(12UL, owner.BoundaryHaloJunctions.Single().JunctionId);
            var stitched = graph.BuildStitchedNetwork();
            CollectionAssert.AreEqual(new long[] { 1, 2 }, stitched.Junctions.Single().ConnectedSegmentIds);
            Assert.IsEmpty(EndpointGaps(source, stitched, 1, 2));
            foreach (var segment in source.Segments)
                Assert.IsTrue(HasRibbonParity(source, graph, segment.SegmentId, lod), segment.SegmentId.ToString());
            if (lod == ChunkLodLevel.Lod0)
            {
                // Negative control: stripping the halo must make the comparison fail.
                graph.RegisterChunk(new ChunkPayload(owner.Coord, owner.Bounds, CopyNetwork(owner.OwnedNetwork)));
                Assert.IsFalse(HasRibbonParity(source, graph, 1, lod));
            }
        }

        private static RoadNetworkData FrozenNetwork()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset");
            Assert.IsNotNull(asset);
            return CopyNetwork(asset.Data);
        }

        // BuildIndexes updates metadata counts. Give each scenario private lists, indexes
        // and metadata while sharing only immutable input features.
        private static RoadNetworkData CopyNetwork(RoadNetworkData source) => new RoadNetworkData
        {
            Segments = source.Segments.ToList(), Junctions = source.Junctions.ToList(),
            Lanes = source.Lanes.ToList(), Restrictions = source.Restrictions.ToList(),
            Buildings = source.Buildings.ToList()
        };

        private static CrossChunkTopologyGraph Partition(RoadNetworkData source, float size, bool reverse)
        {
            var chunks = new RoadNetworkPartitionSource(source, new WorldChunkGrid(size));
            var graph = new CrossChunkTopologyGraph();
            var order = chunks.AvailableChunks.AsEnumerable();
            foreach (var coord in reverse ? order.Reverse() : order)
            {
                Assert.IsTrue(chunks.TryGetImmediatePayload(coord, out var payload));
                graph.RegisterChunk(payload);
            }
            return graph;
        }

        private static CanonicalJunction Junction(CanonicalRoadSegment a, CanonicalRoadSegment b) =>
            new CanonicalJunction
            {
                JunctionId = a.EndNodeId, OsmNodeId = a.EndNodeId, Position = a.EndPosition,
                ConnectedSegmentIds = { a.SegmentId, b.SegmentId }
            };

        private static Vector3 P(float x, float z) => new Vector3(x, 0, z);

        private static CanonicalRoadSegment Segment(long id, ulong start, ulong end, Vector3 a, Vector3 b, float width) =>
            new CanonicalRoadSegment
            {
                SegmentId = id, RoadClass = RoadClass.Residential, WidthConfidence = SourceConfidence.Inferred,
                TotalWidth = width, ForwardWidth = width / 2, BackwardWidth = width / 2,
                Polyline = new[] { a, b }, OsmNodeIds = new[] { start, end }, Length = Vector3.Distance(a, b)
            };
    }
}
