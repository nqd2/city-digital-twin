using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public class ElevatedViaductTests
    {
        private static CanonicalRoadSegment MakeSegment(
            long id,
            Vector3 a,
            Vector3 b,
            float width = 14f,
            sbyte layer = 0,
            bool isBridge = false,
            bool isTunnel = false,
            RoadClass roadClass = RoadClass.Primary,
            ulong[] nodeIds = null)
        {
            return new CanonicalRoadSegment
            {
                SegmentId = id,
                RoadClass = roadClass,
                Oneway = OnewayType.TwoWay,
                TotalWidth = width,
                ForwardWidth = width * 0.5f,
                BackwardWidth = width * 0.5f,
                ForwardLaneCount = 2,
                BackwardLaneCount = 2,
                TotalLaneCount = 4,
                Layer = layer,
                IsBridge = isBridge,
                IsTunnel = isTunnel,
                Polyline = new[] { a, b },
                OsmNodeIds = nodeIds,
                Length = Vector3.Distance(a, b)
            };
        }

        [Test]
        public void ElevatedOverpassCrossingGroundRoad_GeneratesBoxGirderParapetsAndGroundedPiers()
        {
            var overpass = MakeSegment(
                id: 100,
                a: new Vector3(-45f, 0f, 0f),
                b: new Vector3(45f, 0f, 0f),
                width: 14f,
                layer: 1,
                isBridge: true,
                roadClass: RoadClass.Trunk);
            var groundRoad = MakeSegment(
                id: 200,
                a: new Vector3(0f, 0f, -40f),
                b: new Vector3(0f, 0f, 40f),
                width: 12f,
                layer: 0,
                isBridge: false,
                roadClass: RoadClass.Primary);

            var owned = new RoadNetworkData { Segments = { overpass } };
            var context = new RoadNetworkData { Segments = { overpass, groundRoad } };

            Assert.AreEqual(1, BridgeElevationResolver.ResolveEffectiveLayer(overpass, context.Segments));
            float elev = ChunkMeshBlueprintGenerator.LayerElevationStep;

            ChunkBlueprintSet lod0 = ChunkMeshBlueprintGenerator.BuildLod0(owned, context, -60f, 60f, -60f, 60f);
            Assert.IsNotNull(lod0.ElevatedViaducts, "LOD0 must build ElevatedViaducts for elevated overpass.");
            Assert.IsFalse(lod0.ElevatedViaducts.IsEmpty);

            MeshBlueprint bp0 = lod0.ElevatedViaducts;
            Assert.AreEqual(bp0.Vertices.Count, bp0.Normals.Count);
            Assert.AreEqual(bp0.Vertices.Count, bp0.Uvs.Count);
            var tris0 = bp0.GetSubmeshTriangles(0);
            Assert.Greater(tris0.Count, 0);
            Assert.AreEqual(0, tris0.Count % 3);

            bool hasDownwardUnderside = false;
            bool hasParapetTop = false;
            bool hasGroundedPier = false;
            for (int i = 0; i < bp0.Vertices.Count; i++)
            {
                Vector3 v = bp0.Vertices[i];
                Vector3 n = bp0.Normals[i];
                if (v.y < elev - 1.0f && n.y < -0.9f)
                    hasDownwardUnderside = true;
                if (v.y > elev + 0.85f)
                    hasParapetTop = true;
                if (v.y <= -0.10f)
                    hasGroundedPier = true;
            }

            Assert.IsTrue(hasDownwardUnderside, "Expected downward-facing box-girder underside vertices below elev - 1.0 m.");
            Assert.IsTrue(hasParapetTop, "Expected concrete parapet vertices above elev + 0.85 m.");
            Assert.IsTrue(hasGroundedPier, "Expected T-pier column vertices anchored at y <= -0.10 m.");
            Assert.GreaterOrEqual(lod0.TotalVertexCount, bp0.Vertices.Count);

            ChunkBlueprintSet lod1 = ChunkMeshBlueprintGenerator.BuildLod1(
                owned, -60f, 60f, -60f, 60f, haloContext: context, includeStreets: false);
            Assert.IsNotNull(lod1.ElevatedViaducts, "LOD1 must build coarse ElevatedViaducts superstructure.");
            Assert.IsFalse(lod1.ElevatedViaducts.IsEmpty);
            Assert.IsTrue(lod1.ElevatedViaducts.Vertices.Any(v => v.y < elev - 1.0f));
            Assert.IsTrue(lod1.ElevatedViaducts.Vertices.Any(v => v.y > elev + 0.85f));
            Assert.IsTrue(lod1.ElevatedViaducts.Vertices.Any(v => v.y <= -0.10f),
                "LOD1 viaduct must include grounded piers so long multi-chunk elevated segments never float.");
            Assert.Less(lod1.ElevatedViaducts.Vertices.Count, bp0.Vertices.Count);

            MeshBlueprint noPierBp = ElevatedViaductBuilder.Build(
                owned.Segments, context, spacing: 14f, layerElevationStep: elev, includePiers: false);
            Assert.IsFalse(noPierBp.Vertices.Any(v => v.y <= -0.10f),
                "Explicit includePiers:false must omit support piers.");
        }

        [Test]
        public void GroundLevelWaterBridge_ProducesNoElevatedViaductOrPiers()
        {
            var waterBridge = MakeSegment(
                id: 101,
                a: new Vector3(-20f, 0f, 0f),
                b: new Vector3(20f, 0f, 0f),
                width: 12f,
                layer: 1,
                isBridge: true,
                nodeIds: new ulong[] { 10, 20 });
            var approach = MakeSegment(
                id: 201,
                a: new Vector3(20f, 0f, 0f),
                b: new Vector3(55f, 0f, 0f),
                width: 12f,
                layer: 0,
                isBridge: false,
                nodeIds: new ulong[] { 20, 30 });
            var river = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.River,
                IsArea = false,
                Width = 16f,
                CenterlineLocal = new[] { new Vector3(0f, 0f, -40f), new Vector3(0f, 0f, 40f) }
            };

            var owned = new RoadNetworkData { Segments = { waterBridge }, WaterBodies = { river } };
            var context = new RoadNetworkData { Segments = { waterBridge, approach }, WaterBodies = { river } };

            Assert.AreEqual(0, BridgeElevationResolver.ResolveEffectiveLayer(waterBridge, context.Segments));

            ChunkBlueprintSet lod0 = ChunkMeshBlueprintGenerator.BuildLod0(owned, context, -60f, 60f, -60f, 60f);
            Assert.IsTrue(lod0.ElevatedViaducts == null || lod0.ElevatedViaducts.IsEmpty,
                "Flat ground-level water bridge must not generate elevated viaduct or piers in LOD0.");

            ChunkBlueprintSet lod1 = ChunkMeshBlueprintGenerator.BuildLod1(
                owned, -60f, 60f, -60f, 60f, haloContext: context, includeStreets: false);
            Assert.IsTrue(lod1.ElevatedViaducts == null || lod1.ElevatedViaducts.IsEmpty,
                "Flat ground-level water bridge must not generate elevated viaduct in LOD1.");
        }

        [Test]
        public void PierCollisionAvoidance_NudgesAndSkipsPiersClearOfGroundRoadAndWater()
        {
            // Viaduct along X from -60 to +60: natural 26 m world lattice candidates are at -52, -26, 0, +26, +52.
            var viaduct = MakeSegment(
                id: 300,
                a: new Vector3(-60f, 0f, 0f),
                b: new Vector3(60f, 0f, 0f),
                width: 14f,
                layer: 1,
                isBridge: true,
                roadClass: RoadClass.Trunk);

            // Narrow ground carriageway at x = 0 (halfWidth = 3 m, clearance = 4.1 m): candidate at 0 should nudge to +8 m.
            var narrowRoad = MakeSegment(
                id: 301,
                a: new Vector3(0f, 0f, -40f),
                b: new Vector3(0f, 0f, 40f),
                width: 6f,
                layer: 0);

            // Wide ground carriageway at x = +26 (halfWidth = 10 m, clearance = 11.1 m): all nudges (+/-8 m) blocked -> skip pier.
            var wideRoad = MakeSegment(
                id: 302,
                a: new Vector3(26f, 0f, -40f),
                b: new Vector3(26f, 0f, 40f),
                width: 20f,
                layer: 0);

            // Wide linear river at x = -26 (halfWidth = 11 m, clearance = 12 m): all nudges blocked -> skip pier.
            var wideRiver = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.River,
                IsArea = false,
                Width = 22f,
                CenterlineLocal = new[] { new Vector3(-26f, 0f, -40f), new Vector3(-26f, 0f, 40f) }
            };

            // Area pond covering x in [-56, -48], z in [-10, +10]: candidate at -52 is inside pond -> should nudge to -44 m.
            var pond = new CanonicalWaterBody
            {
                Kind = WaterBodyKind.Pond,
                IsArea = true,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-56f, 0f, -10f),
                    new Vector3(-48f, 0f, -10f),
                    new Vector3(-48f, 0f, 10f),
                    new Vector3(-56f, 0f, 10f)
                }
            };

            var context = new RoadNetworkData
            {
                Segments = { viaduct, narrowRoad, wideRoad },
                WaterBodies = { wideRiver, pond }
            };

            MeshBlueprint bp = ElevatedViaductBuilder.Build(
                new[] { viaduct }, context, spacing: 5f, layerElevationStep: 5f, includePiers: true);
            Assert.IsNotNull(bp);
            Assert.IsFalse(bp.IsEmpty);

            List<Vector3> pierBaseVerts = bp.Vertices.Where(v => v.y <= -0.10f).ToList();
            Assert.IsNotEmpty(pierBaseVerts, "Expected clear and nudged piers to be placed.");

            foreach (Vector3 v in pierBaseVerts)
            {
                Assert.GreaterOrEqual(Mathf.Abs(v.x - 0f), 3.0f,
                    $"Pier base vertex ({v.x:F2}, {v.z:F2}) intrudes into narrow ground road at x=0.");
                Assert.GreaterOrEqual(Mathf.Abs(v.x - 26f), 10.0f,
                    $"Pier base vertex ({v.x:F2}, {v.z:F2}) intrudes into wide ground road at x=26.");
                Assert.GreaterOrEqual(Mathf.Abs(v.x + 26f), 11.0f,
                    $"Pier base vertex ({v.x:F2}, {v.z:F2}) intrudes into linear river at x=-26.");
                bool insidePond = v.x >= -56f && v.x <= -48f && v.z >= -10f && v.z <= 10f;
                Assert.IsFalse(insidePond,
                    $"Pier base vertex ({v.x:F2}, {v.z:F2}) lies inside area water pond.");
            }

            // Confirm nudged piers landed at ~ +8 m (around narrow road) and ~ -44 m (outside pond),
            // and the clear lattice pier at +52 m remained in place.
            Assert.IsTrue(pierBaseVerts.Any(v => v.x > 7.0f && v.x < 9.0f),
                "Expected candidate at x=0 to nudge clear of narrow road to x=+8 m.");
            Assert.IsTrue(pierBaseVerts.Any(v => v.x > -45.0f && v.x < -43.0f),
                "Expected candidate at x=-52 to nudge clear of area pond to x=-44 m.");
            Assert.IsTrue(pierBaseVerts.Any(v => v.x > 51.0f && v.x < 53.0f),
                "Expected unobstructed pier at x=+52 m to be placed.");
        }

        [Test]
        public void TunnelAndNonVehicularSegments_ProduceNoElevatedViaduct()
        {
            var tunnel = MakeSegment(
                id: 400,
                a: new Vector3(-30f, 0f, 0f),
                b: new Vector3(30f, 0f, 0f),
                width: 10f,
                layer: 1,
                isBridge: false,
                isTunnel: true);
            var footbridge = MakeSegment(
                id: 401,
                a: new Vector3(-30f, 0f, 20f),
                b: new Vector3(30f, 0f, 20f),
                width: 3f,
                layer: 1,
                isBridge: true,
                roadClass: RoadClass.Footway);

            var context = new RoadNetworkData { Segments = { tunnel, footbridge } };
            MeshBlueprint bp = ElevatedViaductBuilder.Build(context.Segments, context);
            Assert.IsTrue(bp == null || bp.IsEmpty);
        }

        [Test]
        public void ParallelGroundRoadUnderViaduct_PlacesLateralOrPortalPiersOutsideCarriageway()
        {
            // Case A: Viaduct running directly above a parallel 7 m ground carriageway -> Tier 2 eccentric pier on median/verge.
            var viaductA = MakeSegment(
                id: 500,
                a: new Vector3(-45f, 0f, 0f),
                b: new Vector3(45f, 0f, 0f),
                width: 10f,
                layer: 1,
                isBridge: true,
                roadClass: RoadClass.Trunk);
            var parallelRoadA = MakeSegment(
                id: 501,
                a: new Vector3(-55f, 0f, 0f),
                b: new Vector3(55f, 0f, 0f),
                width: 7f,
                layer: 0,
                roadClass: RoadClass.Primary);

            var contextA = new RoadNetworkData { Segments = { viaductA, parallelRoadA } };
            MeshBlueprint bpA = ElevatedViaductBuilder.Build(new[] { viaductA }, contextA, spacing: 5f, includePiers: true);
            List<Vector3> piersA = bpA.Vertices.Where(v => v.y <= -0.10f).ToList();
            Assert.IsNotEmpty(piersA, "Elevated viaduct over parallel 7 m road must place eccentric piers on clear verge/median.");
            foreach (Vector3 v in piersA)
            {
                Assert.GreaterOrEqual(Mathf.Abs(v.z), 3.5f,
                    $"Eccentric pier base vertex ({v.x:F2}, {v.z:F2}) intrudes into parallel 7 m ground road.");
            }

            // Case B: Viaduct running directly above a wide 18 m parallel ground carriageway -> Tier 3 two-column straddle portal bent.
            var viaductB = MakeSegment(
                id: 510,
                a: new Vector3(-45f, 0f, 0f),
                b: new Vector3(45f, 0f, 0f),
                width: 10f,
                layer: 1,
                isBridge: true,
                roadClass: RoadClass.Trunk);
            var wideParallelRoad = MakeSegment(
                id: 511,
                a: new Vector3(-55f, 0f, 0f),
                b: new Vector3(55f, 0f, 0f),
                width: 18f,
                layer: 0,
                roadClass: RoadClass.Primary);

            var contextB = new RoadNetworkData { Segments = { viaductB, wideParallelRoad } };
            MeshBlueprint bpB = ElevatedViaductBuilder.Build(new[] { viaductB }, contextB, spacing: 5f, includePiers: true);
            List<Vector3> piersB = bpB.Vertices.Where(v => v.y <= -0.10f).ToList();
            Assert.IsNotEmpty(piersB, "Elevated viaduct over wide 18 m parallel ground road must fall back to straddle portal piers.");
            Assert.IsTrue(piersB.Any(v => v.z < -9.0f) && piersB.Any(v => v.z > 9.0f),
                "Portal bent must straddle both sides outside the 18 m ground road.");
            foreach (Vector3 v in piersB)
            {
                Assert.GreaterOrEqual(Mathf.Abs(v.z), 9.0f,
                    $"Portal pier base vertex ({v.x:F2}, {v.z:F2}) intrudes into parallel 18 m ground road.");
            }
        }
    }
}
