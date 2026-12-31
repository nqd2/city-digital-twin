using NUnit.Framework;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Environment;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public sealed class GroundAndSidewalkSkirtTests
    {
        [Test]
        public void SidewalkOuterSkirt_ExtendsBelowRaisedGroundPlane_With16cmKerbHeight()
        {
            var data = new RoadNetworkData();
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 1,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10f,
                ForwardWidth = 5f,
                BackwardWidth = 5f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 40f) }
            });
            data.BuildIndexes();

            var bp = ChunkMeshBlueprintGenerator.BuildLod0(data, data, -64f, 64f, -64f, 64f);
            Assert.IsNotNull(bp.Sidewalk);
            Assert.IsFalse(bp.Sidewalk.IsEmpty);

            float minWalkY = float.MaxValue;
            float maxWalkY = float.MinValue;
            foreach (var v in bp.Sidewalk.Vertices)
            {
                if (v.y < minWalkY) minWalkY = v.y;
                if (v.y > maxWalkY) maxWalkY = v.y;
            }

            Assert.AreEqual(0.16f, maxWalkY, 0.005f, "Sidewalk top should sit at 16 cm Hanoi kerb height.");
            Assert.LessOrEqual(minWalkY, ChunkMeshBlueprintGenerator.GroundElevationY - 0.05f,
                "Sidewalk outer skirt must extend below GroundElevationY so zero gap is visible.");
            Assert.AreEqual(-0.08f, ChunkMeshBlueprintGenerator.GroundElevationY, 0.005f);
        }

        [Test]
        public void ChunkGroundPlane_CarvesLakeInterior_AndKeepsLandAreasBetweenGroundAndRoad()
        {
            var data = new RoadNetworkData();
            data.WaterBodies.Add(new CanonicalWaterBody
            {
                OsmId = 1001,
                Kind = WaterBodyKind.Lake,
                IsArea = true,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-20f, 0f, -20f),
                    new Vector3( 20f, 0f, -20f),
                    new Vector3( 20f, 0f,  20f),
                    new Vector3(-20f, 0f,  20f)
                }
            });
            data.LandAreas.Add(new CanonicalLandArea
            {
                OsmId = 1002,
                Kind = LandAreaKind.Square,
                OuterPolygonLocal = new[]
                {
                    new Vector3(30f, 0f, 30f),
                    new Vector3(50f, 0f, 30f),
                    new Vector3(50f, 0f, 50f),
                    new Vector3(30f, 0f, 50f)
                }
            });
            data.BuildIndexes();

            var bp = ChunkMeshBlueprintGenerator.BuildLod0(data, data, -64f, 64f, -64f, 64f);
            Assert.IsNotNull(bp.GroundPlane);
            Assert.IsFalse(bp.GroundPlane.IsEmpty);

            var tris = bp.GroundPlane.GetSubmeshTriangles(0);
            for (int t = 0; t + 2 < tris.Count; t += 3)
            {
                Vector3 c = (bp.GroundPlane.Vertices[tris[t]] + bp.GroundPlane.Vertices[tris[t + 1]] + bp.GroundPlane.Vertices[tris[t + 2]]) / 3f;
                bool insideLakeCenter = c.x > -16f && c.x < 16f && c.z > -16f && c.z < 16f;
                Assert.IsFalse(insideLakeCenter, $"GroundPlane must carve water interior; found triangle centered at {c}.");
            }

            Assert.IsTrue(bp.LandAreas.TryGetValue(LandAreaKind.Square, out var square));
            foreach (var v in square.Vertices)
            {
                Assert.Greater(v.y, ChunkMeshBlueprintGenerator.GroundElevationY, "Land area must sit above GroundElevationY.");
                Assert.Less(v.y, 0.0f, "Land area must stay strictly below layer-0 roads (0.0m).");
            }
        }

        [Test]
        public void RiverBridgeConnectedToGroundRoads_SitsFlushAtGrade_WhileOverpassStaysElevated()
        {
            var data = new RoadNetworkData();
            var approachA = new CanonicalRoadSegment
            {
                SegmentId = 10, RoadClass = RoadClass.Primary, Oneway = OnewayType.Forward,
                TotalWidth = 14f, ForwardWidth = 14f, Layer = 0, IsBridge = false,
                Polyline = new[] { new Vector3(-80f, 0f, 0f), new Vector3(-30f, 0f, 0f) }
            };
            var riverBridge = new CanonicalRoadSegment
            {
                SegmentId = 11, RoadClass = RoadClass.Primary, Oneway = OnewayType.Forward,
                TotalWidth = 14f, ForwardWidth = 14f, Layer = 1, IsBridge = true,
                Polyline = new[] { new Vector3(-30f, 0f, 0f), new Vector3(30f, 0f, 0f) }
            };
            var approachB = new CanonicalRoadSegment
            {
                SegmentId = 12, RoadClass = RoadClass.Primary, Oneway = OnewayType.Forward,
                TotalWidth = 14f, ForwardWidth = 14f, Layer = 0, IsBridge = false,
                Polyline = new[] { new Vector3(30f, 0f, 0f), new Vector3(80f, 0f, 0f) }
            };
            data.Segments.Add(approachA);
            data.Segments.Add(riverBridge);
            data.Segments.Add(approachB);
            data.BuildIndexes();

            // River bridge (no layer-0 road crossing underneath) sits flush at 0.0m
            Assert.AreEqual(0f, BridgeElevationResolver.ResolveRoadElevation(riverBridge, data.Segments), 0.001f);

            // Adding a layer-0 vehicular road crossing underneath turns it into a true +5m overpass
            var underRoad = new CanonicalRoadSegment
            {
                SegmentId = 13, RoadClass = RoadClass.Secondary, Oneway = OnewayType.TwoWay,
                TotalWidth = 10f, ForwardWidth = 5f, BackwardWidth = 5f, Layer = 0, IsBridge = false,
                Polyline = new[] { new Vector3(0f, 0f, -40f), new Vector3(0f, 0f, 40f) }
            };
            data.Segments.Add(underRoad);
            Assert.AreEqual(5f, BridgeElevationResolver.ResolveRoadElevation(riverBridge, data.Segments), 0.001f);
        }
    }
}
