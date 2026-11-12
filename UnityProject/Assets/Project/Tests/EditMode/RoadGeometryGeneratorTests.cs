using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Project.Runtime.MapData;
using Project.Editor;

namespace Project.Tests.EditMode
{
    [TestFixture]
    [Category("RoadGeometry")]
    public class RoadGeometryGeneratorTests
    {
        private RoadGeometryGenerator _generator;
        private RoadNetworkData _sampleData;

        [SetUp]
        public void Setup()
        {
            _generator = new RoadGeometryGenerator
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true,
                MeshSpacing = 5.0f
            };

            // Build test canonical data with ground road, bridge, and junction
            _sampleData = new RoadNetworkData();
            _sampleData.Metadata.OriginLatitude = 50.7753;
            _sampleData.Metadata.OriginLongitude = 6.0839;

            // Segment 1: Ground primary road (Layer 0, Width 10.5m, 3 lanes)
            var seg1 = new CanonicalRoadSegment
            {
                SegmentId = 101,
                OsmWayId = 1001,
                SubSegmentIndex = 0,
                RoadName = "Ground Avenue",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10.5f,
                ForwardWidth = 7.0f,
                BackwardWidth = 3.5f,
                ForwardLaneCount = 2,
                BackwardLaneCount = 1,
                TotalLaneCount = 3,
                SpeedLimitMps = 13.88f,
                Layer = 0,
                IsBridge = false,
                Polyline = new[]
                {
                    new Vector3(0, 0, 0),
                    new Vector3(0, 0, 50),
                    new Vector3(0, 0, 100)
                },
                OsmNodeIds = new ulong[] { 1, 2, 3 }
            };

            // Segment 2: Elevated bridge road (Layer 1, Width 7.0m, 2 lanes)
            var seg2 = new CanonicalRoadSegment
            {
                SegmentId = 102,
                OsmWayId = 1002,
                SubSegmentIndex = 0,
                RoadName = "Sky Bridge",
                RoadClass = RoadClass.Secondary,
                Oneway = OnewayType.Forward,
                TotalWidth = 7.0f,
                ForwardWidth = 7.0f,
                BackwardWidth = 0.0f,
                ForwardLaneCount = 2,
                BackwardLaneCount = 0,
                TotalLaneCount = 2,
                SpeedLimitMps = 16.66f,
                Layer = 1,
                IsBridge = true,
                Polyline = new[]
                {
                    new Vector3(-50, 0, 50),
                    new Vector3(0, 0, 50),
                    new Vector3(50, 0, 50)
                },
                OsmNodeIds = new ulong[] { 4, 2, 5 }
            };

            _sampleData.Segments.Add(seg1);
            _sampleData.Segments.Add(seg2);

            // Add lanes for Segment 1
            var lane1 = new CanonicalLane
            {
                LaneId = "101_fwd_0",
                ParentSegmentId = 101,
                OsmWayId = 1001,
                TravelDirection = 1,
                Width = 3.5f,
                Centerline = new[] { new Vector3(1.75f, 0, 0), new Vector3(1.75f, 0, 100) }
            };
            var lane2 = new CanonicalLane
            {
                LaneId = "101_bwd_0",
                ParentSegmentId = 101,
                OsmWayId = 1001,
                TravelDirection = -1,
                Width = 3.5f,
                Centerline = new[] { new Vector3(-1.75f, 0, 100), new Vector3(-1.75f, 0, 0) }
            };

            _sampleData.Lanes.Add(lane1);
            _sampleData.Lanes.Add(lane2);

            _sampleData.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 5001,
                Name = "Test Town Hall",
                BuildingType = "civic",
                Height = 12.0f,
                BuildingLevels = 4,
                RoofShape = "flat",
                FootprintLocal = new Vector3[]
                {
                    new Vector3(10, 0, 10),
                    new Vector3(30, 0, 10),
                    new Vector3(30, 0, 30),
                    new Vector3(10, 0, 30)
                },
                OsmNodeIds = new ulong[] { 501, 502, 503, 504 }
            });

            _sampleData.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 5002,
                Name = "Test Cottage",
                BuildingType = "house",
                Height = 6.0f,
                BuildingLevels = 2,
                RoofShape = "gabled",
                FootprintLocal = new Vector3[]
                {
                    new Vector3(40, 0, 10),
                    new Vector3(50, 0, 10),
                    new Vector3(50, 0, 25),
                    new Vector3(40, 0, 25)
                },
                OsmNodeIds = new ulong[] { 505, 506, 507, 508 }
            });

            _sampleData.BuildIndexes();
        }

        [TearDown]
        public void TearDown()
        {
            RoadGeometryGenerator.Clear();
        }

        [Test]
        public void Generate_CreatesValidHierarchyAndMeshes()
        {
            var root = _generator.Generate(_sampleData);

            Assert.IsNotNull(root, "Root GameObject [GeneratedRoadNetwork] must be created.");
            Assert.AreEqual(RoadGeometryGenerator.DefaultRootName, root.name);

            var roadsTransform = root.transform.Find("Roads");
            Assert.IsNotNull(roadsTransform, "Roads parent transform must exist.");
            Assert.AreEqual(2, roadsTransform.childCount, "Must generate exactly 2 road segment GameObjects.");

            // Verify Segment 1
            var seg1Obj = roadsTransform.GetChild(0).gameObject;
            var mf1 = seg1Obj.GetComponent<MeshFilter>();
            Assert.IsNotNull(mf1, "MeshFilter must be attached.");
            Assert.IsNotNull(mf1.sharedMesh, "Generated Mesh must not be null.");
            Assert.Greater(mf1.sharedMesh.vertexCount, 0, "Mesh must contain vertices.");
            Assert.Greater(mf1.sharedMesh.triangles.Length, 0, "Mesh must contain triangles.");

            // Verify MeshCollider
            var col1 = seg1Obj.GetComponent<MeshCollider>();
            Assert.IsNotNull(col1, "MeshCollider must be attached.");
            Assert.AreEqual(mf1.sharedMesh, col1.sharedMesh, "Collider must share the generated mesh.");

            // Verify Metadata component
            var meta1 = seg1Obj.GetComponent<RoadSegmentMetadata>();
            Assert.IsNotNull(meta1, "RoadSegmentMetadata must be attached.");
            Assert.AreEqual(101, meta1.SegmentId);
            Assert.AreEqual(10.5f, meta1.TotalWidth);

            // Verify Buildings hierarchy
            var buildingsTransform = root.transform.Find("Buildings");
            Assert.IsNotNull(buildingsTransform, "Buildings parent transform must exist.");
            Assert.AreEqual(2, buildingsTransform.childCount, "Must generate 2 building GameObjects.");

            var bld1 = buildingsTransform.GetChild(0).gameObject;
            var bld1Mf = bld1.GetComponent<MeshFilter>();
            Assert.IsNotNull(bld1Mf, "Building must have MeshFilter.");
            Assert.IsNotNull(bld1Mf.sharedMesh, "Building mesh must not be null.");
            Assert.AreEqual(2, bld1Mf.sharedMesh.subMeshCount, "Building mesh must have 2 submeshes.");
            Assert.IsNotNull(bld1.GetComponent<MeshCollider>(), "Building must have MeshCollider.");

            var bld2 = buildingsTransform.GetChild(1).gameObject;
            var bld2Mf = bld2.GetComponent<MeshFilter>();
            Assert.IsNotNull(bld2Mf);
            Assert.IsNotNull(bld2.GetComponent<MeshCollider>());
        }

        [Test]
        public void Generate_WhenGenerateBuildingsDisabled_DoesNotSpawnBuildings()
        {
            _generator.GenerateBuildings = false;
            var root = _generator.Generate(_sampleData);
            Assert.IsNotNull(root);

            var buildingsTransform = root.transform.Find("Buildings");
            Assert.IsNotNull(buildingsTransform);
            Assert.AreEqual(0, buildingsTransform.childCount, "Should not generate buildings when disabled.");
        }

        [Test]
        public void GradeSeparation_ElevatesBridgeByLayerStep()
        {
            var root = _generator.Generate(_sampleData);
            var roadsTransform = root.transform.Find("Roads");

            var groundObj = roadsTransform.GetChild(0).gameObject; // Layer 0
            var bridgeObj = roadsTransform.GetChild(1).gameObject; // Layer 1

            var groundMesh = groundObj.GetComponent<MeshFilter>().sharedMesh;
            var bridgeMesh = bridgeObj.GetComponent<MeshFilter>().sharedMesh;

            // Ground road should have average Y around 0
            float groundAvgY = (groundMesh.bounds.min.y + groundMesh.bounds.max.y) * 0.5f;
            Assert.AreEqual(0.0f, groundAvgY, 0.05f, "Ground road (Layer 0) Y position should be near 0.");

            // Bridge road should be elevated by LayerElevationStep (5.0m)
            float bridgeAvgY = (bridgeMesh.bounds.min.y + bridgeMesh.bounds.max.y) * 0.5f;
            Assert.AreEqual(5.0f, bridgeAvgY, 0.05f, "Bridge road (Layer 1) must be elevated by 5.0m (T-12).");
        }

        [Test]
        public void RegenLifecycle_TenConsecutiveCycles_LeavesNoOrphans()
        {
            // M3-04 Acceptance: 10 consecutive regenerations without leaking GameObjects or meshes
            for (int i = 0; i < 10; i++)
            {
                var root = _generator.Generate(_sampleData);
                Assert.IsNotNull(root);
            }

            // Exactly 1 root should exist at end
            var allRoots = GameObject.FindObjectsOfType<Transform>();
            int rootCount = 0;
            foreach (var t in allRoots)
            {
                if (t.name == RoadGeometryGenerator.DefaultRootName && t.parent == null)
                {
                    rootCount++;
                }
            }
            Assert.AreEqual(1, rootCount, "Only exactly 1 [GeneratedRoadNetwork] root may exist after repeated regenerations.");

            // Clearing should leave 0
            RoadGeometryGenerator.Clear();
            var leftover = GameObject.Find(RoadGeometryGenerator.DefaultRootName);
            Assert.IsNull(leftover, "Clear() must remove the generated road network completely.");
        }

        [Test]
        public void MapReaderAdapter_ExportsValidOsmXmlAndPopulatesMapReader()
        {
            // M3-01: Verify canonical RoadNetworkData -> OSM XML -> MapReader round-trip
            string osmXml = RoadNetworkDataToMapReaderAdapter.ExportToOsmXml(_sampleData);
            Assert.IsNotEmpty(osmXml);
            Assert.IsTrue(osmXml.Contains("<osm"));
            Assert.IsTrue(osmXml.Contains("<bounds"));
            Assert.IsTrue(osmXml.Contains("<node id=\"1\""));
            Assert.IsTrue(osmXml.Contains("<way id=\"1001\""));
            Assert.IsTrue(osmXml.Contains("k=\"highway\" v=\"primary\""));
            Assert.IsTrue(osmXml.Contains("<way id=\"5001\""));
            Assert.IsTrue(osmXml.Contains("k=\"building\""));

            var mapReader = RoadNetworkDataToMapReaderAdapter.CreateMapReader(_sampleData);
            Assert.IsNotNull(mapReader);
            Assert.IsNotNull(mapReader.bounds);
            Assert.AreEqual(4, mapReader.ways.Count);
            Assert.GreaterOrEqual(mapReader.nodes.Count, 3);
        }

        [Test]
        public void NavMeshRoadBaker_BakesValidNavMeshExclusivelyFromRoadMeshes()
        {
            // M5-01 / F-07: Verify programmatic NavMeshData bake
            var roadRoot = _generator.Generate(_sampleData);
            Assert.IsNotNull(roadRoot);

            var navData = NavMeshRoadBaker.BakeRoadNavMesh(roadRoot);
            Assert.IsNotNull(navData, "NavMeshData must be successfully built.");
            Assert.Greater(navData.sourceBounds.size.sqrMagnitude, 0, "NavMesh source bounds must be non-zero.");

            var surface = NavMeshRoadBaker.AddNavMeshSurfaceComponent(roadRoot);
            Assert.IsNotNull(surface, "NavMeshSurface component must be added.");
            Assert.IsNotNull(surface.navMeshData, "NavMeshSurface must have baked NavMeshData.");
        }
    }
}
