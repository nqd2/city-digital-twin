using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Tests.EditMode
{
    public sealed class BuildingClearanceMapTests
    {
        private static Vector3[] Box(float x0, float z0, float x1, float z1) => new[]
        {
            new Vector3(x0, 0f, z0), new Vector3(x1, 0f, z0),
            new Vector3(x1, 0f, z1), new Vector3(x0, 0f, z1)
        };

        private static CanonicalRoadSegment Street(float length = 100f) => new CanonicalRoadSegment
        {
            SegmentId = 1, RoadClass = RoadClass.Residential, TotalWidth = 6f,
            Polyline = new[] { Vector3.left * length, Vector3.right * length }
        };

        [Test]
        public void Bridge_ClipsTallWall_ButNotLowRoofOrTunnel()
        {
            var street = Street();
            street.Layer = 1;
            street.IsBridge = true;
            var data = new RoadNetworkData { Segments = { street } };
            var map = new BuildingClearanceMap(data);
            var building = new CanonicalBuilding { Height = 12f, FootprintLocal = Box(-4, 1, 4, 12) };
            var cut = map.Clip(building, building.FootprintLocal, out bool changed);
            Assert.IsTrue(changed);
            Assert.AreEqual(4, cut.Length);
            Assert.AreEqual(3f, cut.Min(v => v.z), 0.002f);
            Assert.AreEqual(12f, cut.Max(v => v.z), 0.002f);
            building.Height = 4f;
            Assert.AreSame(building.FootprintLocal, map.Clip(building, building.FootprintLocal, out _));
            building.Height = 12f;
            street.Layer = -1;
            street.IsBridge = false;
            street.IsTunnel = true;
            Assert.AreSame(building.FootprintLocal, new BuildingClearanceMap(data).Clip(building, building.FootprintLocal, out _));
        }

        [Test]
        public void GiantFootprint_BisectedThroughCenter_KeepsOneConnectedSideClearOfSidewalks()
        {
            var building = new CanonicalBuilding { FootprintLocal = Box(-300, -300, 300, 300) };
            var map = new BuildingClearanceMap(new RoadNetworkData { Segments = { Street(400f) } });
            var result = map.Clip(building, building.FootprintLocal, out bool changed);
            Assert.IsTrue(changed);
            Assert.AreEqual(4, result.Length);
            const float edge = 3f + 0.27f + 1.8f;
            Assert.IsTrue(result.All(p => p.z >= edge - 0.002f) || result.All(p => p.z <= -edge + 0.002f));
            Assert.AreEqual(600f * (300f - edge), FootprintObbSolver.ComputeSignedAreaXZ(result), 0.1f);
            CollectionAssert.AreEqual(Box(-300, -300, 300, 300), building.FootprintLocal);
        }

        [Test]
        public void RegionalPark_ClipsBoundary_RespectsIsland_RejectsFullyEnclosedBuilding()
        {
            var park = new CanonicalLandArea
            {
                Kind = LandAreaKind.Park, OuterPolygonLocal = Box(-1000, 0, 1000, 1000),
                InnerHoles = { new PolygonRing(Box(-10, 20, 10, 40)) }
            };
            var map = new BuildingClearanceMap(new RoadNetworkData { LandAreas = { park } });
            var building = new CanonicalBuilding { FootprintLocal = Box(-3, -7, 3, 4) };
            var clipped = map.Clip(building, building.FootprintLocal, out _);
            Assert.AreEqual(42f, FootprintObbSolver.ComputeSignedAreaXZ(clipped), 0.01f);
            var island = Box(-4, 23, 4, 36);
            Assert.AreSame(island, map.Clip(building, island, out _));
            Assert.IsEmpty(map.Clip(building, Box(30, 40, 38, 50), out _));
            Assert.AreEqual(10f, map.LimitDepth(new Vector2(0, 30), Vector2.right, Vector2.down, 4, 20), 0.002f);
        }

        [Test]
        public void ClosedBlock_OnlyStreetFacadesEvenWithLegacyInfillEnabled_AndPreservesMappedInterior()
        {
            var data = new RoadNetworkData();
            var corners = Box(-60f, -60f, 60f, 60f);
            for (int i = 0; i < corners.Length; i++)
            {
                var road = Street();
                road.SegmentId = i + 1;
                road.Polyline = new[] { corners[i], corners[(i + 1) % corners.Length] };
                data.Segments.Add(road);
            }

            var plan = StreetLotPlanner.Plan(data, true, enableInteriorBlockInfill: true);
            Assert.IsNotEmpty(plan.RoadsideRows);
            foreach (var lot in plan.RoadsideRows.SelectMany(row => row.Lots))
            {
                Vector3 anchor = lot.FacadePos + lot.FacadeDir * 5.19f;
                Assert.AreEqual(60f, Mathf.Max(Mathf.Abs(anchor.x), Mathf.Abs(anchor.z)), 0.002f);
            }

            // The central chunk has no frontage, even with its planning halo. Neither LOD should
            // generate courtyard buildings, but an actual OSM footprint must still be rendered.
            var chunk = new ChunkBlueprintSet();
            ChunkMeshBlueprintGenerator.PrepareStreetLots(chunk, data, -15, 15, -15, 15);
            Assert.IsEmpty(chunk.StreetLots.RoadsideRows);
            var empty = ChunkMeshBlueprintGenerator.BuildLod1(new RoadNetworkData(), -15, 15, -15, 15, haloContext: data);
            Assert.IsNull(empty.Lod1BuildingProxy);

            var mapped = new CanonicalBuilding { OsmWayId = 42, FootprintLocal = Box(-3, -3, 3, 3) };
            data.Buildings.Add(mapped);
            var owned = new RoadNetworkData { Buildings = { mapped } };
            var populated = ChunkMeshBlueprintGenerator.BuildLod1(owned, -15, 15, -15, 15, haloContext: data);
            Assert.IsNotNull(populated.Lod1BuildingProxy);
            CollectionAssert.AreEqual(Box(-3, -3, 3, 3), mapped.FootprintLocal);
        }

        [Test]
        public void Frontage_RejectsObstructionsBeforeTheFacade_ButKeepsAdjacentLots()
        {
            var data = new RoadNetworkData { Segments = { Street(30f) } };
            // None of these strips touches a house footprint (fronts are at z = ±5.19 m).
            data.LandAreas.Add(new CanonicalLandArea
            {
                Kind = LandAreaKind.Garden, OuterPolygonLocal = Box(-14, 4, 0, 4.1f)
            });
            data.WaterBodies.Add(new CanonicalWaterBody { IsArea = true, OuterPolygonLocal = Box(0, 3.6f, 14, 3.8f) });
            data.Buildings.Add(new CanonicalBuilding { FootprintLocal = Box(-14, -5.18f, 14, -5.08f) });
            var lots = StreetLotPlanner.Plan(data, true).RoadsideRows.SelectMany(row => row.Lots).ToArray();
            Assert.IsTrue(lots.Any(lot => lot.FacadePos.z > 0));
            Assert.IsTrue(lots.Any(lot => lot.FacadePos.z < 0));
            foreach (var lot in lots)
                Assert.GreaterOrEqual(Mathf.Abs(lot.FacadePos.x) - lot.Width * 0.5f, 14f - 0.001f);
        }

        [Test]
        public void NarrowAlley_OnlyGeneratesOnItsRealEdges_WhenEnabled()
        {
            var alley = Street(24f);
            alley.RoadClass = RoadClass.Service;
            alley.AlleyKind = ServiceAlleyKind.MotorbikeOnly;
            alley.TotalWidth = 2f;
            var data = new RoadNetworkData { Segments = { alley } };
            Assert.IsEmpty(StreetLotPlanner.Plan(data, true, enableServiceAlleyInfill: false).RoadsideRows);
            var lots = StreetLotPlanner.Plan(data, true).RoadsideRows.SelectMany(row => row.Lots).ToArray();
            Assert.IsTrue(lots.Any(lot => lot.FacadePos.z > 0));
            Assert.IsTrue(lots.Any(lot => lot.FacadePos.z < 0));
            foreach (var lot in lots)
                Assert.AreEqual(0f, (lot.FacadePos + lot.FacadeDir * 1.25f).z, 0.002f);
        }

        [Test]
        public void RiverBetweenProbes_ShortensLotsWithoutMovingStreetFrontage()
        {
            var data = new RoadNetworkData { Segments = { Street(30f) } };
            data.WaterBodies.Add(new CanonicalWaterBody
            {
                Kind = WaterBodyKind.River, IsArea = false, Width = 2f,
                CenterlineLocal = new[] { new Vector3(-50, 0, 12.35f), new Vector3(50, 0, 12.35f) }
            });
            var rows = StreetLotPlanner.Plan(data, true, false, false).RoadsideRows;
            var lots = rows.SelectMany(r => r.Lots).Where(l => l.FacadePos.z > 0f).ToArray();
            Assert.Greater(lots.Length, 6);
            foreach (var lot in lots)
            {
                Assert.AreEqual(5.19f, lot.FacadePos.z, 0.002f);
                Assert.AreEqual(11.35f, (lot.FacadePos - lot.FacadeDir * lot.Depth).z, 0.002f);
            }
            var building = new CanonicalBuilding { FootprintLocal = Box(-2, 5, 2, 14) };
            var clipped = new BuildingClearanceMap(data).Clip(building, building.FootprintLocal, out _);
            Assert.AreEqual(4, clipped.Length);
            Assert.AreEqual(11.35f, clipped.Max(p => p.z), 0.002f);
        }

        [Test]
        public void ThinProtectedSliver_StopsFullLotWidth_NotItsNeighbors()
        {
            var water = new CanonicalWaterBody { OuterPolygonLocal = Box(1.9f, 6.3f, 2.1f, 6.35f) };
            var map = new BuildingClearanceMap(new RoadNetworkData { WaterBodies = { water } });
            Assert.AreEqual(6.3f, map.LimitDepth(Vector2.zero, Vector2.right, Vector2.down, 4f, 14f), 0.001f);
            Assert.AreEqual(14f, map.LimitDepth(Vector2.left * 4f, Vector2.right, Vector2.down, 4f, 14f));
        }

        [Test]
        public void Junction_ClipsOnlyTheOverlappingCorner()
        {
            var data = new RoadNetworkData { Junctions = { new CanonicalJunction { Position = Vector3.zero } } };
            var map = new BuildingClearanceMap(data);
            var building = new CanonicalBuilding { FootprintLocal = Box(1, 1, 8, 9) };
            var result = map.Clip(building, building.FootprintLocal, out bool changed);
            Assert.IsTrue(changed);
            Assert.Greater(result.Length, 4);
            Assert.Greater(FootprintObbSolver.ComputeSignedAreaXZ(result), 50f);
            Assert.IsTrue(result.All(p => p.x * p.x + p.z * p.z >= 2.8f * 2.8f - 0.002f));
        }

        [Test]
        public void ElevatedTransitStation_WithoutViaduct_IsExcludedFromGroundExtrusion()
        {
            var station = new CanonicalBuilding
            {
                OsmWayId = 1196273478,
                Name = "Ga Văn Quán",
                Layer = 3,
                BuildingType = "transportation",
                Height = 22.5f,
                BuildingLevels = 3f,
                FootprintLocal = Box(-10, -50, 10, 50)
            };
            var map = new BuildingClearanceMap(new RoadNetworkData { Segments = { Street(120f) } });
            var clipped = map.Clip(station, station.FootprintLocal, out bool changed);
            Assert.IsTrue(changed);
            Assert.IsEmpty(clipped, "Elevated metro stations (layer>0, building=transportation) must not extrude as solid ground blocks.");

            var lod1 = Lod1BuildingProxyBuilder.BuildBatchedProxy(new[] { station }, clearance: map);
            Assert.IsTrue(lod1.IsEmpty, "LOD1 proxy must also exclude elevated transit station blocks.");
        }

        private sealed class StubVariantCatalog : IBuildingVariantCatalog
        {
            private readonly IReadOnlyList<BuildingVariantSpec> _specs;
            public StubVariantCatalog(IReadOnlyList<BuildingVariantSpec> specs) => _specs = specs;
            public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants() => _specs;
        }

        private sealed class StubPrefabProvider : IBuildingPrefabProvider
        {
            private readonly GameObject _prefab;
            public StubPrefabProvider(GameObject prefab) => _prefab = prefab;
            public GameObject GetBuildingVariantPrefab(int libraryIndex) => _prefab;
        }

        [Test]
        public void StreetLotSceneBuilder_DistinctCatalogsWithSameCountAndFirstVariantId_DoNotCollideInPickedCache()
        {
            var data = new RoadNetworkData { Segments = { Street(40f) } };
            var sharedPlan = StreetLotPlanner.Plan(data, hasSidewalks: true);
            Assert.IsNotEmpty(sharedPlan.RoadsideRows);

            var catalogA = new[]
            {
                new BuildingVariantSpec(0, "tube_shared", "tube", "modern", 3, 4f, 8f, 10f, "", "", "", "", new Vector2(0.5f, 2.0f)),
                new BuildingVariantSpec(1, "tube_alpha", "tube", "modern", 3, 4f, 8f, 10f, "", "", "", "", new Vector2(0.5f, 2.0f))
            };
            // Same Count (2) and identical [0].VariantId ("tube_shared"), but distinct [1].VariantId and distinct Height/Depth.
            var catalogB = new[]
            {
                new BuildingVariantSpec(0, "tube_shared", "tube", "modern", 3, 4f, 12f, 18f, "", "", "", "", new Vector2(0.5f, 2.0f)),
                new BuildingVariantSpec(1, "tube_beta", "tube", "modern", 3, 4f, 12f, 18f, "", "", "", "", new Vector2(0.5f, 2.0f))
            };
            // Same Count (2), same [0].VariantId and same [1].VariantId as catalogA, differing only in Height & Depth.
            var catalogC = new[]
            {
                new BuildingVariantSpec(0, "tube_shared", "tube", "modern", 3, 4f, 14f, 21f, "", "", "", "", new Vector2(0.5f, 2.0f)),
                new BuildingVariantSpec(1, "tube_alpha", "tube", "modern", 3, 4f, 14f, 21f, "", "", "", "", new Vector2(0.5f, 2.0f))
            };

            var prefab = new GameObject("TestTubePrefab");
            IBuildingGeometryInstance instA = null;
            IBuildingGeometryInstance instB = null;
            IBuildingGeometryInstance instC = null;
            try
            {
                var prefabProvider = new StubPrefabProvider(prefab);
                Func<UnityEngine.Object, bool> isPersistent = obj => ReferenceEquals(obj, prefab);

                var builderA = new StreetLotSceneBuilder(new StubVariantCatalog(catalogA), prefabProvider) { GenerateColliders = true };
                var builderB = new StreetLotSceneBuilder(new StubVariantCatalog(catalogB), prefabProvider) { GenerateColliders = true };
                var builderC = new StreetLotSceneBuilder(new StubVariantCatalog(catalogC), prefabProvider) { GenerateColliders = true };

                instA = builderA.BuildInstance(data, 0f, true, isPersistentAsset: isPersistent, plan: sharedPlan);
                instB = builderB.BuildInstance(data, 0f, true, isPersistentAsset: isPersistent, plan: sharedPlan);
                instC = builderC.BuildInstance(data, 0f, true, isPersistentAsset: isPersistent, plan: sharedPlan);

                Assert.IsNotNull(instA?.Root);
                Assert.IsNotNull(instB?.Root);
                Assert.IsNotNull(instC?.Root);
                Assert.Greater(instA.Root.transform.childCount, 0);
                Assert.AreEqual(instA.Root.transform.childCount, instB.Root.transform.childCount);
                Assert.AreEqual(instA.Root.transform.childCount, instC.Root.transform.childCount);

                var namesA = Enumerable.Range(0, instA.Root.transform.childCount)
                    .Select(i => instA.Root.transform.GetChild(i).name).ToArray();
                var namesB = Enumerable.Range(0, instB.Root.transform.childCount)
                    .Select(i => instB.Root.transform.GetChild(i).name).ToArray();

                Assert.IsTrue(namesA.Any(n => n.Contains("tube_alpha")), "Catalog A should instantiate tube_alpha.");
                Assert.IsFalse(namesA.Any(n => n.Contains("tube_beta")), "Catalog A must not contain tube_beta.");
                Assert.IsTrue(namesB.Any(n => n.Contains("tube_beta")), "Catalog B must not reuse Catalog A's cached picks.");
                Assert.IsFalse(namesB.Any(n => n.Contains("tube_alpha")), "Catalog B must not inherit stale tube_alpha from Catalog A.");

                var boxA = instA.Root.transform.GetChild(0).GetComponent<BoxCollider>();
                var boxB = instB.Root.transform.GetChild(0).GetComponent<BoxCollider>();
                var boxC = instC.Root.transform.GetChild(0).GetComponent<BoxCollider>();
                Assert.IsNotNull(boxA);
                Assert.IsNotNull(boxB);
                Assert.IsNotNull(boxC);
                Assert.AreEqual(10f, boxA.size.y, 0.01f);
                Assert.AreEqual(18f, boxB.size.y, 0.01f);
                Assert.AreEqual(21f, boxC.size.y, 0.01f);
                Assert.AreEqual(8f, boxA.size.z, 0.01f);
                Assert.AreEqual(12f, boxB.size.z, 0.01f);
                Assert.AreEqual(14f, boxC.size.z, 0.01f);
            }
            finally
            {
                instA?.Dispose();
                instB?.Dispose();
                instC?.Dispose();
                if (prefab != null) UnityEngine.Object.DestroyImmediate(prefab);
            }
        }
    }
}
