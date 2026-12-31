using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Environment;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public class StreamedRoadEdgeTests
    {
        private static CanonicalRoadSegment Road(long id, Vector3 a, Vector3 b, float width = 14f) =>
            new CanonicalRoadSegment
            {
                SegmentId = id, RoadClass = RoadClass.Primary, Oneway = OnewayType.TwoWay,
                TotalWidth = width, ForwardWidth = width / 2, BackwardWidth = width / 2,
                ForwardLaneCount = 2, BackwardLaneCount = 2, TotalLaneCount = 4,
                Polyline = new[] { a, b }, Length = Vector3.Distance(a, b)
            };

        private static ChunkBlueprintSet Stream(CanonicalRoadSegment owned, params CanonicalRoadSegment[] neighbors)
        {
            var network = new RoadNetworkData();
            network.Segments.Add(owned);
            var context = new RoadNetworkData();
            context.Segments.Add(owned);
            context.Segments.AddRange(neighbors);
            return ChunkMeshBlueprintGenerator.BuildLod0(network, context, -50, 50, -50, 50);
        }

        // Coordinates from the two Cầu Trắng carriageways in (-31,-24). Their east approaches
        // are owned by (-30,-24); neither endpoint gets a same-layer canonical junction.
        [TestCase(false, -7667.43f, -6032.62f)]
        [TestCase(true, -7675.85f, -5999.77f)]
        public void CauTrang_BothLodsCoverOutsideOfBridgeBend(bool inbound, float probeX, float probeZ)
        {
            var bridge = inbound
                ? Road(1, new Vector3(-7678.6514f, 0, -5996.2549f), new Vector3(-7730.9263f, 0, -6034.9355f))
                : Road(1, new Vector3(-7719.4136f, 0, -6065.5146f), new Vector3(-7670.2041f, 0, -6029.082f));
            var approach = inbound
                ? Road(2, new Vector3(-7674.4536f, 0, -5992.7158f), bridge.StartPosition)
                : Road(2, bridge.EndPosition, new Vector3(-7657.8394f, 0, -6018.7554f));
            bridge.OsmNodeIds = new ulong[] { 1, 2 };
            approach.OsmNodeIds = inbound ? new ulong[] { 3, 1 } : new ulong[] { 2, 3 };
            bridge.Oneway = approach.Oneway = OnewayType.Forward;
            bridge.IsBridge = true;
            bridge.Layer = 1;
            var owned = new RoadNetworkData();
            owned.Segments.Add(bridge);
            var halo = new RoadNetworkData();
            halo.Segments.AddRange(new[] { bridge, approach });
            var full = ChunkMeshBlueprintGenerator.BuildLod0(owned, halo, -7936, -7680, -6144, -5888);
            var proxy = ChunkMeshBlueprintGenerator.BuildLod1(owned, -7936, -7680, -6144, -5888,
                haloContext: halo, includeStreets: false);
            var probe = new Vector3(probeX, 0f, probeZ);
            Assert.AreEqual(1, full.RoadRibbons.Count);
            foreach (var mesh in new[] { full.RoadRibbons[0], proxy.Lod1RoadProxy })
            {
                Assert.IsTrue(mesh.Vertices.TrueForAll(v => v.y == 0f), mesh.Name);
                Assert.IsTrue(Covers(mesh, probe), $"{mesh.Name} left grass at {probe}");
            }
            Vector3 node = inbound ? bridge.StartPosition : bridge.EndPosition;
            Vector3 outside = (probe - node).normalized;
            Assert.IsTrue(Covers(full.Sidewalk, node + outside * 8.5f), "Outer walk stops short of the approach.");
            Assert.AreEqual(1, bridge.Layer, "Rendering must not modify traffic topology.");
        }

        private static bool Covers(MeshBlueprint mesh, Vector3 point)
        {
            var indices = mesh.GetSubmeshTriangles(0);
            for (int i = 0; i < indices.Count; i += 3)
            {
                Vector3 a = mesh.Vertices[indices[i]] - point;
                Vector3 b = mesh.Vertices[indices[i + 1]] - point;
                Vector3 c = mesh.Vertices[indices[i + 2]] - point;
                if (Vector3.Cross(a, b).y > 0 && Vector3.Cross(b, c).y > 0 && Vector3.Cross(c, a).y > 0)
                    return true;
            }
            return false;
        }

        [Test]
        public void RiverBridge_SidewalkContinuesAcrossWaterAndBankStaysBelowDeck()
        {
            var data = new RoadNetworkData();
            var bridge = Road(1, Vector3.back * 30, Vector3.forward * 30);
            bridge.IsBridge = true;
            bridge.Layer = 1;
            data.Segments.Add(bridge);
            data.Segments.Add(Road(2, bridge.EndPosition, Vector3.forward * 50));
            data.WaterBodies.Add(new CanonicalWaterBody
            {
                IsArea = false, Width = 18f,
                CenterlineLocal = new[] { Vector3.left * 40, Vector3.right * 40 }
            });
            var full = ChunkMeshBlueprintGenerator.BuildLod0(data, data, -50, 50, -50, 50);
            Assert.IsTrue(full.Sidewalk.Vertices.Exists(v => v.y > 0f && Mathf.Abs(v.z) < 1f));
            Assert.IsTrue(full.WaterEmbankments.Vertices.TrueForAll(v => v.y < 0f));
            Assert.IsTrue(full.WaterEmbankments.Vertices.Exists(v => v.y > ChunkMeshBlueprintGenerator.GroundElevationY));
        }

        [TestCase(0f)]
        [TestCase(0.5f)]
        public void EqualWidthHaloCrossing_ClearsAllPaintAcrossTheFullWidth(float skew)
        {
            var road = Road(1, Vector3.back * 40, Vector3.forward * 40);
            Vector3 axis = new Vector3(1, 0, skew).normalized;
            var cross = Road(2, -axis * 40, axis * 40);
            var chunk = Stream(road, cross);
            Vector3 normal = new Vector3(-axis.z, 0, axis.x);
            Assert.AreEqual(1, chunk.RoadRibbons.Count, "The halo is a constraint, not an owned street.");
            foreach (var mesh in new[] { chunk.YellowMarkings, chunk.WhiteMarkings, chunk.EdgeMarkings })
            {
                Assert.NotNull(mesh);
                Assert.IsTrue(mesh.Vertices.Exists(v => v.z < -20));
                Assert.IsTrue(mesh.Vertices.Exists(v => v.z > 20));
                for (int i = 0; i < mesh.Vertices.Count; i += 4)
                {
                    float side = Mathf.Sign(Vector3.Dot(mesh.Vertices[i], normal));
                    for (int k = i; k < i + 4; k++)
                        Assert.Greater(side * Vector3.Dot(mesh.Vertices[k], normal), 7f, mesh.Name);
                }
            }
        }

        [Test]
        public void BridgeAndParallelRoad_DoNotOpenFalseGaps()
        {
            var road = Road(1, Vector3.back * 40, Vector3.forward * 40);
            var bridge = Road(2, Vector3.left * 40, Vector3.right * 40);
            bridge.Layer = 1;
            var parallel = Road(3, new Vector3(17, 0, 40), new Vector3(17, 0, -40));
            var baseline = Stream(road);
            var chunk = Stream(road, bridge, parallel);
            CollectionAssert.AreEqual(baseline.YellowMarkings.Vertices, chunk.YellowMarkings.Vertices);
            CollectionAssert.AreEqual(baseline.WhiteMarkings.Vertices, chunk.WhiteMarkings.Vertices);
            CollectionAssert.AreEqual(baseline.EdgeMarkings.Vertices, chunk.EdgeMarkings.Vertices);
        }

        [Test]
        public void AsymmetricCarriageway_UsesActualSideForClearanceAndStartCap()
        {
            var road = Road(1, Vector3.zero, Vector3.forward * 40, 10.5f);
            road.OsmNodeIds = new ulong[] { 11, 12 };
            road.BackwardLaneCount = 1;
            road.TotalLaneCount = 3;
            road.BackwardWidth = 3.5f;
            road.ForwardWidth = 7f;
            var context = new RoadNetworkData();
            context.Segments.Add(road);
            var refs = SidewalkLayoutSolver.CollectVehicularRoads(context, null, followRibbon: true);
            Assert.IsTrue(SidewalkLayoutSolver.IsPointOnVehicularRef(new Vector2(6, 20), -1, refs, 0f));
            Assert.IsFalse(SidewalkLayoutSolver.IsPointOnVehicularRef(new Vector2(-4, 20), -1, refs, 0f));
            var caps = Stream(road).JunctionSurfaces[0].Vertices;
            Assert.IsTrue(caps.Exists(v => Mathf.Abs(v.z) < 0.001f && Mathf.Abs(v.x + 3.5f) < 0.001f));
            Assert.IsTrue(caps.Exists(v => Mathf.Abs(v.z) < 0.001f && Mathf.Abs(v.x - 7f) < 0.001f));
        }

        [Test]
        public void UnequalCarriageways_IndependentOwnersMeetAtFreeMedianMidpoint()
        {
            // Facing kerbs are x=5 and x=9, so the seam belongs at 7, not centreline midpoint 8.
            var west = Road(1, Vector3.back * 30, Vector3.forward * 30, 10f);
            var east = Road(2, new Vector3(16, 0, 30), new Vector3(16, 0, -30));
            west.Oneway = east.Oneway = OnewayType.Forward;
            var left = Stream(west, east).Sidewalk.Vertices;
            var right = Stream(east, west).Sidewalk.Vertices;
            Assert.IsTrue(left.Exists(v => Mathf.Abs(v.z) < 1 && Mathf.Abs(v.x - 7) < 0.001f));
            Assert.IsTrue(right.Exists(v => Mathf.Abs(v.z) < 1 && Mathf.Abs(v.x - 7) < 0.001f));
            Assert.IsFalse(left.Exists(v => v.x > 7.001f));
            Assert.IsFalse(right.Exists(v => v.x < 6.999f));
        }

        [Test]
        public void ChunkGroundCarver_DiagonalRiver256m_ZeroWaterOverhang_FullDryCoverage_FastAndCompact()
        {
            const float halfWidth = 12f;
            var riverA = new Vector2(-20f, -20f);
            var riverB = new Vector2(276f, 276f);
            var river = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.River,
                IsArea = false,
                Width = halfWidth * 2f,
                CenterlineLocal = new[]
                {
                    new Vector3(riverA.x, 0f, riverA.y),
                    new Vector3(riverB.x, 0f, riverB.y)
                }
            };
            var waterBodies = new[] { river };

            // Warm up JIT before timing, then take the median of 3 runs to avoid single-run GC jitter.
            _ = ChunkGroundCarver.Build(0f, 256f, 0f, 256f, ChunkMeshBlueprintGenerator.GroundElevationY, waterBodies);

            MeshBlueprint ground = null;
            var samplesMs = new double[3];
            for (int r = 0; r < samplesMs.Length; r++)
            {
                var sw = Stopwatch.StartNew();
                ground = ChunkGroundCarver.Build(0f, 256f, 0f, 256f, ChunkMeshBlueprintGenerator.GroundElevationY, waterBodies);
                sw.Stop();
                samplesMs[r] = sw.Elapsed.TotalMilliseconds;
            }
            System.Array.Sort(samplesMs);
            double medianMs = samplesMs[1];

            Assert.IsNotNull(ground);
            Assert.IsFalse(ground.IsEmpty);

            var tris = ground.GetSubmeshTriangles(0);
            int triCount = tris.Count / 3;
            Assert.Greater(triCount, 0);
            // Naive 0.5m uniform grid on 256m x 256m would be 524,288 triangles; pruned carving must stay compact.
            Assert.Less(triCount, 24000, $"Expected compact quadtree triangle count, got {triCount}.");

            // (a) Zero ground triangles may have any vertex strictly inside water.
            float strictWaterSq = (halfWidth - 1e-3f) * (halfWidth - 1e-3f);
            for (int t = 0; t < tris.Count; t += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    Vector3 v = ground.Vertices[tris[t + k]];
                    float dSq = PolylineMath2D.DistSqPointToSegment(new Vector2(v.x, v.z), riverA, riverB);
                    Assert.GreaterOrEqual(dSq, strictWaterSq,
                        $"Ground vertex ({v.x:F2}, {v.z:F2}) intrudes strictly inside river (dist={Mathf.Sqrt(dSq):F3}m < {halfWidth}m).");
                }
            }

            // (b) Full dry land coverage outside the river + embankment margin (1.0 m).
            // Use non-dyadic probe coordinates so probes do not land exactly on 0.5m quadtree edges or diagonals.
            float dryMargin = halfWidth + WaterEmbankmentClipper.DefaultBankWidth;
            int dryProbesChecked = 0;
            for (float x = 4.17f; x <= 252f; x += 8f)
            {
                for (float z = 4.31f; z <= 252f; z += 8f)
                {
                    float dist = Mathf.Sqrt(PolylineMath2D.DistSqPointToSegment(new Vector2(x, z), riverA, riverB));
                    if (dist < dryMargin) continue;
                    dryProbesChecked++;
                    Assert.IsTrue(Covers(ground, new Vector3(x, 0f, z)),
                        $"Dry land probe ({x:F2}, {z:F2}) at dist {dist:F2}m from river centerline is not covered by carved ground.");
                }
            }
            Assert.Greater(dryProbesChecked, 500);

            // (c) Worker build-time budget (<= 5.0 ms/chunk).
            Assert.LessOrEqual(medianMs, 5.0,
                $"ChunkGroundCarver exceeded 5.0 ms budget (median of 3 runs: {medianMs:F2} ms; samples: {samplesMs[0]:F2}, {samplesMs[1]:F2}, {samplesMs[2]:F2}).");
        }

        [Test]
        public void WaterEmbankmentClipper_RiverTJunction_ZeroEmbankmentInsideNeighbor_AndLod1EmitsAtMinus0025()
        {
            const float mainHalfW = 8f;
            const float branchHalfW = 6f;
            var mainA = new Vector2(-80f, 0f);
            var mainB = new Vector2(80f, 0f);
            var branchA = new Vector2(0f, 0f);
            var branchB = new Vector2(0f, 80f);

            var mainRiver = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.River,
                IsArea = false,
                Width = mainHalfW * 2f,
                CenterlineLocal = new[] { new Vector3(mainA.x, 0f, mainA.y), new Vector3(mainB.x, 0f, mainB.y) }
            };
            var branchCanal = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.Canal,
                IsArea = false,
                Width = branchHalfW * 2f,
                CenterlineLocal = new[] { new Vector3(branchA.x, 0f, branchA.y), new Vector3(branchB.x, 0f, branchB.y) }
            };

            var contextBodies = new[] { mainRiver, branchCanal };

            // Build mainRiver embankments with branchCanal in contextWaterBodies.
            WaterMeshSet mainSet = WaterMeshBuilder.Build(
                new[] { mainRiver }, bankTopY: -0.025f, contextWaterBodies: contextBodies);
            Assert.IsFalse(mainSet.ShorelineEmbankments.IsEmpty);
            AssertNoEmbankmentTriangleStrictlyInsideLinearWater(
                mainSet.ShorelineEmbankments, branchA, branchB, branchHalfW, "mainRiver vs branchCanal");

            // Build branchCanal embankments with mainRiver in contextWaterBodies.
            WaterMeshSet branchSet = WaterMeshBuilder.Build(
                new[] { branchCanal }, bankTopY: -0.025f, contextWaterBodies: contextBodies);
            Assert.IsFalse(branchSet.ShorelineEmbankments.IsEmpty);
            AssertNoEmbankmentTriangleStrictlyInsideLinearWater(
                branchSet.ShorelineEmbankments, mainA, mainB, mainHalfW, "branchCanal vs mainRiver");

            // Verify BuildLod1 emits WaterEmbankments at bankTopY = -0.025f and clips against haloContext.
            var owned = new RoadNetworkData { WaterBodies = { mainRiver } };
            var halo = new RoadNetworkData { WaterBodies = { mainRiver, branchCanal } };
            ChunkBlueprintSet lod1 = ChunkMeshBlueprintGenerator.BuildLod1(
                owned, -80f, 80f, -80f, 80f, haloContext: halo, includeStreets: false);

            Assert.IsNotNull(lod1.WaterEmbankments, "LOD1 must emit WaterEmbankments.");
            Assert.IsFalse(lod1.WaterEmbankments.IsEmpty);
            float maxBankY = lod1.WaterEmbankments.Vertices.Max(v => v.y);
            Assert.AreEqual(-0.025f, maxBankY, 1e-4f, "LOD1 embankment top must sit at bankTopY = -0.025f.");
            AssertNoEmbankmentTriangleStrictlyInsideLinearWater(
                lod1.WaterEmbankments, branchA, branchB, branchHalfW, "LOD1 mainRiver vs branchCanal");
        }

        private static void AssertNoEmbankmentTriangleStrictlyInsideLinearWater(
            MeshBlueprint embankments, Vector2 segA, Vector2 segB, float halfWidth, string label)
        {
            float strictSq = (halfWidth - 0.05f) * (halfWidth - 0.05f);
            var tris = embankments.GetSubmeshTriangles(0);
            Assert.Greater(tris.Count, 0);
            for (int i = 0; i < tris.Count; i += 3)
            {
                Vector3 v0 = embankments.Vertices[tris[i]];
                Vector3 v1 = embankments.Vertices[tris[i + 1]];
                Vector3 v2 = embankments.Vertices[tris[i + 2]];
                Vector2 centroid = new Vector2((v0.x + v1.x + v2.x) / 3f, (v0.z + v1.z + v2.z) / 3f);
                float cDistSq = PolylineMath2D.DistSqPointToSegment(centroid, segA, segB);
                Assert.GreaterOrEqual(cDistSq, strictSq,
                    $"{label}: embankment triangle centroid ({centroid.x:F2}, {centroid.y:F2}) lies strictly inside neighboring water (dist={Mathf.Sqrt(cDistSq):F3}m < {halfWidth}m).");
            }
        }

        [Test]
        public void NarrowAlleyIntersection_EmitsCurvedDroppedKerbReturn_LeavesNonAlleyOpenEndsUnchanged()
        {
            var mainStreet = new CanonicalRoadSegment
            {
                SegmentId = 101,
                RoadClass = RoadClass.Secondary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10f,
                ForwardWidth = 5f,
                BackwardWidth = 5f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Polyline = new[] { new Vector3(-40f, 0f, 0f), new Vector3(40f, 0f, 0f) },
                Length = 80f
            };
            var narrowAlley = new CanonicalRoadSegment
            {
                SegmentId = 202,
                RoadClass = RoadClass.Service,
                AlleyKind = ServiceAlleyKind.MotorbikeOnly,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 2.6f,
                ForwardWidth = 1.3f,
                BackwardWidth = 1.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 25f) },
                Length = 25f
            };
            Assert.LessOrEqual(SidewalkMetrics.GetSidewalkWidth(narrowAlley), 0.1f);

            var baselineData = new RoadNetworkData { Segments = { mainStreet } };
            SidewalkMeshSet baseline = SidewalkMeshBuilder.Build(
                baselineData, ownedSegments: baselineData.Segments, useStreamedProfile: true);

            var withAlleyData = new RoadNetworkData { Segments = { mainStreet, narrowAlley } };
            SidewalkMeshSet withAlley = SidewalkMeshBuilder.Build(
                withAlleyData, ownedSegments: withAlleyData.Segments, useStreamedProfile: true);

            // Curved return segments must turn into the alley mouth (z > mainHalfW + 0.5m) on both left & right sides.
            var alleyMouthKerbVerts = withAlley.Kerb.Vertices
                .Where(v => Mathf.Abs(v.x) <= 4.5f && v.z >= 5.0f)
                .ToList();
            Assert.IsNotEmpty(alleyMouthKerbVerts);
            Assert.IsTrue(alleyMouthKerbVerts.Any(v => v.x < -1.0f && v.z > 5.5f),
                "Expected curved curb return turning into west side of alley mouth.");
            Assert.IsTrue(alleyMouthKerbVerts.Any(v => v.x > 1.0f && v.z > 5.5f),
                "Expected curved curb return turning into east side of alley mouth.");

            // Kerb height must ramp smoothly down toward AlleyRampKerbHeight (0.01f).
            Assert.IsTrue(alleyMouthKerbVerts.Any(v => Mathf.Abs(v.y - SidewalkMetrics.AlleyRampKerbHeight) < 0.005f),
                "Expected dropped-kerb ramp reaching ~0.01 m at alley anchor.");
            Assert.IsTrue(alleyMouthKerbVerts.Any(v => v.y > 0.03f && v.y < SidewalkMetrics.StreamedKerbHeight - 0.02f),
                "Expected intermediate smoothly ramped kerb heights along curved alley return.");

            // Non-alley open endpoints (far ends |x| >= 38m) must remain unchanged relative to baseline.
            var baseFarEndKerb = baseline.Kerb.Vertices.Where(v => Mathf.Abs(v.x) >= 38f).ToList();
            var alleyFarEndKerb = withAlley.Kerb.Vertices.Where(v => Mathf.Abs(v.x) >= 38f).ToList();
            CollectionAssert.AreEqual(baseFarEndKerb, alleyFarEndKerb,
                "Non-alley open endpoints must remain bit-identical.");
            Assert.IsFalse(alleyFarEndKerb.Any(v => Mathf.Abs(v.y - SidewalkMetrics.AlleyRampKerbHeight) < 0.005f));
        }

        [Test]
        public void TryGetBridgeCorner_IsOrderIndependent_AndFallsBackTo1_5mXzToleranceWithoutOsmNodeIds()
        {
            var bridge = Road(10, new Vector3(0f, 0f, 0f), new Vector3(40f, 0f, 0f), width: 14f);
            bridge.IsBridge = true;
            bridge.Layer = 1;
            bridge.Oneway = OnewayType.Forward;
            bridge.OsmNodeIds = new ulong[] { 100, 101 };

            Vector3 across = Vector3.Cross(Vector3.up, Vector3.right).normalized; // (0, 0, -1)

            // Two layer-0 approaches sharing node 100: approachB is better aligned (3 deg) than approachA (10 deg).
            var approachA = Road(20, new Vector3(-30f, 0f, 5.29f), new Vector3(0f, 0f, 0f), width: 14f);
            approachA.OsmNodeIds = new ulong[] { 200, 100 };
            var approachB = Road(30, new Vector3(-30f, 0f, -1.57f), new Vector3(0f, 0f, 0f), width: 14f);
            approachB.OsmNodeIds = new ulong[] { 300, 100 };

            bool okAB = RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, approachA, approachB },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out Vector3 cornerAB);
            bool okBA = RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, approachB, approachA },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out Vector3 cornerBA);

            Assert.IsTrue(okAB);
            Assert.IsTrue(okBA);
            Assert.AreEqual(cornerAB.x, cornerBA.x, 1e-5f);
            Assert.AreEqual(cornerAB.y, cornerBA.y, 1e-5f);
            Assert.AreEqual(cornerAB.z, cornerBA.z, 1e-5f);

            // Exact dot tie-break (+6 deg vs -6 deg): must pick lowest SegmentId regardless of input order.
            var tieHighId = Road(50, new Vector3(-30f, 0f, 3.153f), new Vector3(0f, 0f, 0f), width: 14f);
            tieHighId.OsmNodeIds = new ulong[] { 500, 100 };
            var tieLowId = Road(40, new Vector3(-30f, 0f, -3.153f), new Vector3(0f, 0f, 0f), width: 14f);
            tieLowId.OsmNodeIds = new ulong[] { 400, 100 };

            Assert.IsTrue(RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, tieHighId, tieLowId },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out Vector3 tieCorner1));
            Assert.IsTrue(RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, tieLowId, tieHighId },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out Vector3 tieCorner2));
            Assert.AreEqual(tieCorner1.x, tieCorner2.x, 1e-5f);
            Assert.AreEqual(tieCorner1.z, tieCorner2.z, 1e-5f);

            // OsmNodeIds == null fallback: must match within 1.5 m XZ tolerance and reject > 1.5 m.
            bridge.OsmNodeIds = null;
            var nearApproach = Road(60, new Vector3(-30f, 0f, 3.5f), new Vector3(-0.8f, 0f, 0.5f), width: 14f);
            nearApproach.OsmNodeIds = null;
            Assert.IsTrue(RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, nearApproach },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out Vector3 fallbackCorner),
                "Expected 1.5 m XZ fallback to match approach at ~0.94 m distance when OsmNodeIds == null.");
            Assert.Greater(fallbackCorner.sqrMagnitude, 1f);

            var farApproach = Road(70, new Vector3(-30f, 0f, 3.5f), new Vector3(-1.8f, 0f, 0.5f), width: 14f);
            farApproach.OsmNodeIds = null;
            Assert.IsFalse(RoadRibbonBuilder.TryGetBridgeCorner(
                bridge, atStart: true, across, new List<CanonicalRoadSegment> { bridge, farApproach },
                ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out _),
                "Approach at ~1.87 m (> 1.5 m tolerance) must not match.");
        }
    }
}
