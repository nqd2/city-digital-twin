using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public sealed class HouseClippingAndOverlapTests
    {
        private static Vector3[] Box(float x0, float z0, float x1, float z1) => new[]
        {
            new Vector3(x0, 0f, z0),
            new Vector3(x1, 0f, z0),
            new Vector3(x1, 0f, z1),
            new Vector3(x0, 0f, z1)
        };

        private static CanonicalRoadSegment ResidentialStreet(long id, Vector3 a, Vector3 b, float width = 6f) =>
            new CanonicalRoadSegment
            {
                SegmentId = id,
                OsmWayId = (ulong)id,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.TwoWay,
                TotalWidth = width,
                ForwardWidth = width * 0.5f,
                BackwardWidth = width * 0.5f,
                Layer = 0,
                Polyline = new[] { a, b }
            };

        private static Vector2[] ToCcw2D(Vector3[] pts)
        {
            var ring = PolylineMath2D.ToXZ(pts);
            if (FootprintObbSolver.ComputeSignedAreaXZ(pts) < 0f)
            {
                System.Array.Reverse(ring);
            }
            return ring;
        }

        [Test]
        public void OverlappingOsmBuildings_DuplicateAndPartialOverlap_ResolvedDeterministicallyWithZeroInteriorOverlap()
        {
            // 1. Duplicate footprint: identical height & area -> smaller OsmWayId wins regardless of input order.
            var dupLowId = new CanonicalBuilding
            {
                OsmWayId = 100UL,
                Height = 12f,
                FootprintLocal = Box(0f, 0f, 10f, 10f)
            };
            var dupHighId = new CanonicalBuilding
            {
                OsmWayId = 200UL,
                Height = 12f,
                FootprintLocal = Box(0f, 0f, 10f, 10f)
            };

            var mapForward = new BuildingClearanceMap(new RoadNetworkData { Buildings = { dupLowId, dupHighId } });
            var mapReverse = new BuildingClearanceMap(new RoadNetworkData { Buildings = { dupHighId, dupLowId } });

            Vector3[] fwdLow = mapForward.Clip(dupLowId, dupLowId.FootprintLocal, out bool fwdLowClipped);
            Vector3[] fwdHigh = mapForward.Clip(dupHighId, dupHighId.FootprintLocal, out bool fwdHighClipped);
            Vector3[] revLow = mapReverse.Clip(dupLowId, dupLowId.FootprintLocal, out bool revLowClipped);
            Vector3[] revHigh = mapReverse.Clip(dupHighId, dupHighId.FootprintLocal, out bool revHighClipped);

            Assert.IsFalse(fwdLowClipped, "Smaller OsmWayId duplicate winner must remain unclipped.");
            Assert.AreSame(dupLowId.FootprintLocal, fwdLow);
            Assert.IsTrue(fwdHighClipped, "Duplicate higher OsmWayId must be discarded.");
            Assert.IsEmpty(fwdHigh);
            Assert.AreEqual(fwdLowClipped, revLowClipped, "Duplicate resolution must not depend on input order.");
            Assert.AreEqual(fwdHighClipped, revHighClipped, "Duplicate resolution must not depend on input order.");
            Assert.IsEmpty(revHigh);

            // 2. Partial overlap: taller building wins untouched; shorter building is trimmed with zero interior overlap.
            var tall = new CanonicalBuilding
            {
                OsmWayId = 301UL,
                Height = 24f,
                FootprintLocal = Box(0f, 0f, 10f, 10f)
            };
            var shortOverlap = new CanonicalBuilding
            {
                OsmWayId = 302UL,
                Height = 12f,
                FootprintLocal = Box(5f, 0f, 15f, 10f)
            };

            var partialFwd = new BuildingClearanceMap(new RoadNetworkData { Buildings = { tall, shortOverlap } });
            var partialRev = new BuildingClearanceMap(new RoadNetworkData { Buildings = { shortOverlap, tall } });

            Vector3[] tallFwd = partialFwd.Clip(tall, tall.FootprintLocal, out bool tallClipped);
            Vector3[] shortFwd = partialFwd.Clip(shortOverlap, shortOverlap.FootprintLocal, out bool shortClipped);
            Vector3[] tallRev = partialRev.Clip(tall, tall.FootprintLocal, out bool tallRevClipped);
            Vector3[] shortRev = partialRev.Clip(shortOverlap, shortOverlap.FootprintLocal, out bool shortRevClipped);

            Assert.IsFalse(tallClipped);
            Assert.IsFalse(tallRevClipped);
            Assert.AreSame(tall.FootprintLocal, tallFwd);
            Assert.AreSame(tall.FootprintLocal, tallRev);

            Assert.IsTrue(shortClipped);
            Assert.IsTrue(shortRevClipped);
            Assert.GreaterOrEqual(shortFwd.Length, 3);
            Assert.GreaterOrEqual(Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(shortFwd)),
                BuildingRoadClearanceClipper.MinRetainedAreaSqMeters);
            Assert.AreEqual(
                Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(shortFwd)),
                Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(shortRev)),
                0.001f,
                "Clipped retained area must be deterministic regardless of building input order.");

            Assert.IsFalse(
                BuildingOverlapResolver.HasInteriorOverlap(ToCcw2D(tallFwd), ToCcw2D(shortFwd)),
                "Resolved footprints must have zero overlapping interior area.");
            Assert.GreaterOrEqual(shortFwd.Min(v => v.x), 10f - 0.001f,
                "Trimmed shorter building must stay completely outside taller building footprint.");

            // 3. Adjacent party-wall OSM buildings sharing an edge must NOT clip each other.
            var leftWall = new CanonicalBuilding
            {
                OsmWayId = 401UL,
                Height = 18f,
                FootprintLocal = Box(0f, 0f, 8f, 10f)
            };
            var rightWall = new CanonicalBuilding
            {
                OsmWayId = 402UL,
                Height = 10f,
                FootprintLocal = Box(8f, 0f, 16f, 10f)
            };
            var partyMap = new BuildingClearanceMap(new RoadNetworkData { Buildings = { leftWall, rightWall } });
            Assert.AreSame(leftWall.FootprintLocal, partyMap.Clip(leftWall, leftWall.FootprintLocal, out bool leftClipped));
            Assert.AreSame(rightWall.FootprintLocal, partyMap.Clip(rightWall, rightWall.FootprintLocal, out bool rightClipped));
            Assert.IsFalse(leftClipped);
            Assert.IsFalse(rightClipped);
        }

        [Test]
        public void StackedBuildingParts_DisjointVerticalIntervals_AreBothPreserved()
        {
            var podium = new CanonicalBuilding
            {
                OsmWayId = 501UL,
                MinHeight = 0f,
                Height = 10f,
                FootprintLocal = Box(0f, 0f, 20f, 20f)
            };
            var upperTower = new CanonicalBuilding
            {
                OsmWayId = 502UL,
                MinHeight = 10f,
                Height = 25f,
                FootprintLocal = Box(0f, 0f, 20f, 20f)
            };

            var map = new BuildingClearanceMap(new RoadNetworkData { Buildings = { podium, upperTower } });

            Vector3[] podiumPts = map.Clip(podium, podium.FootprintLocal, out bool podiumClipped);
            Vector3[] towerPts = map.Clip(upperTower, upperTower.FootprintLocal, out bool towerClipped);

            Assert.IsFalse(podiumClipped, "Lower stacked building:part [0, 10] must be preserved.");
            Assert.IsFalse(towerClipped, "Upper stacked building:part [10, 25] must be preserved.");
            Assert.AreSame(podium.FootprintLocal, podiumPts);
            Assert.AreSame(upperTower.FootprintLocal, towerPts);
        }

        [Test]
        public void OpposingRoadsideLots_AcrossNarrowBlock_StopWithRearClearanceAndZeroOverlap()
        {
            // Two parallel residential streets at z = 0 and z = 30m (facades at z = +5.19m and z = 24.81m,
            // ~19.62m block depth so opposing rows expand inward and meet back-to-back).
            var data = new RoadNetworkData
            {
                Segments =
                {
                    ResidentialStreet(1, new Vector3(-30f, 0f, 0f), new Vector3(30f, 0f, 0f)),
                    ResidentialStreet(2, new Vector3(-30f, 0f, 30f), new Vector3(30f, 0f, 30f))
                }
            };

            var plan = StreetLotPlanner.Plan(data, hasSidewalks: true, enableServiceAlleyInfill: false);
            var southFacingBlock = plan.RoadsideRows
                .SelectMany(r => r.Lots)
                .Where(l => l.FacadePos.z > 2f && l.FacadePos.z < 10f)
                .ToArray();
            var northFacingBlock = plan.RoadsideRows
                .SelectMany(r => r.Lots)
                .Where(l => l.FacadePos.z > 20f && l.FacadePos.z < 28f)
                .ToArray();

            Assert.IsNotEmpty(southFacingBlock, "Expected south-side block lots along z=0 street.");
            Assert.IsNotEmpty(northFacingBlock, "Expected north-side block lots along z=30 street.");
            Assert.IsTrue(southFacingBlock.Any(l => l.Depth > StreetLotPlanner.MinLotDepth + 0.5f),
                "Opposing lots should expand inward across the block.");
            Assert.IsTrue(northFacingBlock.Any(l => l.Depth > StreetLotPlanner.MinLotDepth + 0.5f),
                "Opposing lots should expand inward across the block.");

            foreach (var a in southFacingBlock)
            {
                float aRearZ = (a.FacadePos - a.FacadeDir * a.Depth).z;
                foreach (var b in northFacingBlock)
                {
                    if (Mathf.Abs(a.FacadePos.x - b.FacadePos.x) >= (a.Width + b.Width) * 0.5f) continue;
                    float bRearZ = (b.FacadePos - b.FacadeDir * b.Depth).z;
                    float gap = bRearZ - aRearZ;
                    Assert.GreaterOrEqual(gap, 0.30f,
                        $"Opposing lots at x={a.FacadePos.x:F2}/{b.FacadePos.x:F2} overlapped or lacked >=0.30m rear clearance (gap={gap:F3}m).");
                }
            }
        }

        [Test]
        public void RoadsideLots_NearOsmBuilding_LeaveConcreteWallAndEavesClearance()
        {
            // Street along z = 0; OSM building #1 sits directly behind the north row at z in [13.5, 22.0]
            // (x in [-16, -2]), and OSM building #2 sits right at the street frontage at x in [6, 16], z in [5.2, 16.0].
            var rearOsm = new CanonicalBuilding
            {
                OsmWayId = 601UL,
                Height = 14f,
                FootprintLocal = Box(-16f, 13.5f, -2f, 22f)
            };
            var roadsideOsm = new CanonicalBuilding
            {
                OsmWayId = 602UL,
                Height = 14f,
                FootprintLocal = Box(6f, 5.2f, 16f, 16f)
            };
            var data = new RoadNetworkData
            {
                Segments = { ResidentialStreet(10, new Vector3(-30f, 0f, 0f), new Vector3(30f, 0f, 0f)) },
                Buildings = { rearOsm, roadsideOsm }
            };

            var plan = StreetLotPlanner.Plan(data, hasSidewalks: true, enableServiceAlleyInfill: false);
            var northLots = plan.RoadsideRows
                .SelectMany(r => r.Lots)
                .Where(l => l.FacadePos.z > 0f)
                .ToArray();

            Assert.IsNotEmpty(northLots);

            bool checkedRearBuilding = false;
            foreach (var lot in northLots)
            {
                float lotMinX = lot.FacadePos.x - lot.Width * 0.5f;
                float lotMaxX = lot.FacadePos.x + lot.Width * 0.5f;
                float lotFrontZ = lot.FacadePos.z;
                float lotRearZ = (lot.FacadePos - lot.FacadeDir * lot.Depth).z;

                // 1. Check clearance against rearOsm (x in [-16, -2], z in [13.5, 22.0]).
                if (lotMaxX > -16f && lotMinX < -2f)
                {
                    checkedRearBuilding = true;
                    float rearGap = 13.5f - lotRearZ;
                    Assert.GreaterOrEqual(rearGap, 0.35f,
                        $"Lot at x={lot.FacadePos.x:F2} clipped rear OSM building clearance (gap={rearGap:F3}m).");
                }

                // 2. Check lateral/overlap clearance against roadsideOsm (x in [6, 16], z in [5.2, 16.0]).
                if (lotRearZ > 5.2f && lotFrontZ < 16f)
                {
                    float dx = Mathf.Max(6f - lotMaxX, lotMinX - 16f);
                    Assert.GreaterOrEqual(dx, 0.35f,
                        $"Lot at x={lot.FacadePos.x:F2} encroached within 0.35m of adjacent roadside OSM building (dx={dx:F3}m).");
                }
            }

            Assert.IsTrue(checkedRearBuilding, "Expected at least one roadside lot in front of the rear OSM building.");
        }

        [Test]
        public void ChunkVisualContext_HaloMargin_CoversTwoExpandedLotDepths()
        {
            Assert.GreaterOrEqual(
                ChunkVisualContext.MarginMeters,
                2f * StreetLotPlanner.MaxExpandedLotDepth,
                "ChunkVisualContext halo margin must cover at least 2 * StreetLotPlanner.MaxExpandedLotDepth.");

            // Verify a neighbor OSM building 50m beyond a chunk border (outside the old 35m margin)
            // is now included in the visual halo context.
            var grid = new WorldChunkGrid(128f);
            var coord0 = new ChunkCoord(0, 0);
            var bounds0 = grid.GetChunkBounds(coord0);
            var source = new ChunkPayload(coord0, bounds0, new RoadNetworkData());
            var context = new ChunkVisualContext(source, grid, new MapMetadata());

            var farNeighborBuilding = new CanonicalBuilding
            {
                OsmWayId = 701UL,
                Height = 12f,
                FootprintLocal = Box(bounds0.MaxX + 50f, 10f, bounds0.MaxX + 58f, 20f)
            };
            var neighborNetwork = new RoadNetworkData { Buildings = { farNeighborBuilding } };
            context.Include(neighborNetwork);

            ChunkPayload finished = context.Finish(source);
            RoadNetworkData halo = finished.BuildHaloContextNetwork();
            Assert.IsTrue(
                halo.Buildings.Any(b => b.OsmWayId == 701UL),
                "Building 50m outside chunk boundary must be captured by the 64m visual halo context.");
        }

        private sealed class StubTubeProvider : IBuildingVariantCatalog, IBuildingPrefabProvider
        {
            private readonly IReadOnlyList<BuildingVariantSpec> _specs;
            private readonly GameObject _prefab;

            public StubTubeProvider(GameObject prefab)
            {
                _prefab = prefab;
                _specs = new[]
                {
                    new BuildingVariantSpec(0, "V2_D09_C_00_Colonial", "tube", "Colonial", 3, 4.0f, 9.0f, 12.2f, "", "gable_tile", "red", "shop", new Vector2(0.75f, 1.18f))
                };
            }

            public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants() => _specs;
            public GameObject GetBuildingVariantPrefab(int libraryIndex) => _prefab;
        }

        [Test]
        public void BuildingSceneBuilder_TubeHouseInLNotch_FitsStrictlyInsideOwnFootprintWithoutClippingNeighbor()
        {
            // Mirrors exact Chunk_-61_-21 geometry: L-shaped Way 1275194190 wrapping around rectangular Way 1275194191.
            var lShaped = new CanonicalBuilding
            {
                OsmWayId = 1275194190UL,
                Height = 10.5f,
                BuildingLevels = 3f,
                FootprintLocal = new[]
                {
                    new Vector3(-7773.25f, 0f, -2664.39f),
                    new Vector3(-7774.74f, 0f, -2661.11f),
                    new Vector3(-7778.08f, 0f, -2653.84f),
                    new Vector3(-7775.21f, 0f, -2652.52f),
                    new Vector3(-7771.88f, 0f, -2659.79f),
                    new Vector3(-7767.33f, 0f, -2657.71f),
                    new Vector3(-7765.83f, 0f, -2660.98f)
                }
            };
            var notchBox = new CanonicalBuilding
            {
                OsmWayId = 1275194191UL,
                Height = 10.5f,
                BuildingLevels = 3f,
                FootprintLocal = new[]
                {
                    new Vector3(-7770.67f, 0f, -2650.44f),
                    new Vector3(-7767.33f, 0f, -2657.71f),
                    new Vector3(-7771.88f, 0f, -2659.79f),
                    new Vector3(-7775.21f, 0f, -2652.52f)
                }
            };
            var nearbyAlley = ResidentialStreet(78173048668160L, new Vector3(-7802.2f, 0f, -2603.0f), new Vector3(-7783.0f, 0f, -2648.7f), 2.8f);
            var data = new RoadNetworkData
            {
                Segments = { nearbyAlley },
                Buildings = { lShaped, notchBox }
            };

            // Build a test prefab carrying realistic LibraryV2 overhangs: X=[-2.10, +2.10], Z=[-9.25, +0.72].
            var prefab = new GameObject("StubColonialPrefab");
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-2.10f, 0f, -9.25f),
                    new Vector3( 2.10f, 0f, -9.25f),
                    new Vector3( 2.10f, 12.2f, 0.72f),
                    new Vector3(-2.10f, 12.2f, 0.72f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            mesh.RecalculateBounds();
            prefab.AddComponent<MeshFilter>().sharedMesh = mesh;
            prefab.AddComponent<MeshRenderer>();

            var provider = new StubTubeProvider(prefab);
            using var builder = new BuildingSceneBuilder(null, provider, prefabProvider: provider)
            {
                GenerateColliders = false,
                StyleMode = BuildingStyleMode.HanoiHybrid,
                RoadSegments = data.Segments,
                Clearance = new BuildingClearanceMap(data)
            };

            IBuildingGeometryInstance inst = null;
            try
            {
                inst = builder.BuildInstance(
                    new[] { notchBox },
                    isPersistentAsset: obj => ReferenceEquals(obj, prefab) || ReferenceEquals(obj, mesh));

                Assert.IsNotNull(inst?.Root);
                Assert.AreEqual(1, inst.Root.transform.childCount);
                Transform houseTf = inst.Root.transform.GetChild(0);

                // Every extreme corner of the instantiated overhanging mesh must remain strictly inside notchBox
                // and strictly outside the adjacent L-shaped building 1275194190.
                Vector2[] lPoly = ToCcw2D(lShaped.FootprintLocal);
                Vector2[] notchPoly = ToCcw2D(notchBox.FootprintLocal);
                Bounds lb = mesh.bounds;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 localCorner = new Vector3(
                        lb.center.x + sx * lb.extents.x,
                        0f,
                        lb.center.z + sz * lb.extents.z);
                    Vector3 worldCorner = houseTf.TransformPoint(localCorner);
                    Vector2 p2 = new Vector2(worldCorner.x, worldCorner.z);
                    Assert.IsTrue(PolylineMath2D.IsPointInPolygon2D(p2, notchPoly),
                        $"TubeHouse corner ({p2.x:F2}, {p2.y:F2}) protruded outside its own OSM footprint 1275194191.");
                    Assert.IsFalse(PolylineMath2D.IsPointInPolygon2D(p2, lPoly),
                        $"TubeHouse corner ({p2.x:F2}, {p2.y:F2}) clipped into adjacent L-shaped building 1275194190.");
                }
            }
            finally
            {
                inst?.Dispose();
                Object.DestroyImmediate(prefab);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void BuildingClearanceMap_OverlapsOtherBuilding_RejectsIntrusiveObbButAllowsPartyWallNeighbor()
        {
            var neighbor = new CanonicalBuilding
            {
                OsmWayId = 801UL,
                Height = 12f,
                FootprintLocal = Box(0f, 0f, 10f, 10f)
            };
            var subject = new CanonicalBuilding
            {
                OsmWayId = 802UL,
                Height = 12f,
                FootprintLocal = Box(10f, 0f, 18f, 10f)
            };
            var map = new BuildingClearanceMap(new RoadNetworkData { Buildings = { neighbor, subject } });

            Vector2[] partyWallObb = ToCcw2D(Box(10f, 0f, 18f, 10f));
            Vector2[] intrusiveObb = ToCcw2D(Box(9.5f, 0f, 18f, 10f));

            Assert.IsFalse(map.OverlapsOtherBuilding(subject, partyWallObb),
                "Exact party-wall touching OBB must not be flagged as overlapping.");
            Assert.IsTrue(map.OverlapsOtherBuilding(subject, intrusiveObb),
                "OBB encroaching 0.5m into adjacent OSM building must be rejected.");
        }
    }
}
