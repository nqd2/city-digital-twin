using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Roads;
using Project.Geometry.Editor;
using Project.Geometry.Editor.Hanoi;
using Project.RoadNetwork;
using Project.RoadNetwork.Unity;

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
        public void Recording_OnlySuppressesFootwaysCoveredBySurfaceRoads()
        {
            var path = new CanonicalRoadSegment
            {
                SegmentId = 999,
                RoadClass = RoadClass.Footway,
                Polyline = new[] { new Vector3(2, 0, 5), new Vector3(2, 0, 45) }
            };
            Assert.IsTrue(SidewalkAndKerbGenerator.IsCoveredFootway(path, _sampleData));
            path.Layer = 1;
            Assert.IsFalse(SidewalkAndKerbGenerator.IsCoveredFootway(path, _sampleData));
            path.Layer = 0;
            path.Polyline = new[] { new Vector3(2, 0, 5), new Vector3(12, 0, 25), new Vector3(2, 0, 45) };
            Assert.IsFalse(SidewalkAndKerbGenerator.IsCoveredFootway(path, _sampleData));
            path.Polyline = new[] { new Vector3(-10, 0, 25), new Vector3(10, 0, 25) };
            Assert.IsFalse(SidewalkAndKerbGenerator.IsCoveredFootway(path, _sampleData));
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

        [Test]
        public void HanoiShaders_And_Materials_CompileAndLoadTextures()
        {
            foreach (var shaderName in new[] { "Hanoi/Building", "Hanoi/Window", "Hanoi/Water", "Hanoi/Foliage" })
            {
                var shader = Shader.Find(shaderName);
                Assert.IsNotNull(shader, $"Shader '{shaderName}' must be found.");
                Assert.IsTrue(shader.isSupported, $"Shader '{shaderName}' must be supported.");

                var shaderData = UnityEditor.ShaderUtil.GetShaderData(shader);
                var subshader = shaderData.GetSubshader(0);
                for (int p = 0; p < subshader.PassCount; p++)
                {
                    var pass = subshader.GetPass(p);
                    var vRes = pass.CompileVariant(UnityEditor.Rendering.ShaderType.Vertex, new[] { "" }, UnityEditor.Rendering.ShaderCompilerPlatform.D3D, UnityEditor.BuildTarget.StandaloneWindows64);
                    var fRes = pass.CompileVariant(UnityEditor.Rendering.ShaderType.Fragment, new[] { "" }, UnityEditor.Rendering.ShaderCompilerPlatform.D3D, UnityEditor.BuildTarget.StandaloneWindows64);
                    Assert.IsTrue(vRes.Success, $"{shaderName} pass '{pass.Name}' vertex compile failed.");
                    Assert.IsTrue(fRes.Success, $"{shaderName} pass '{pass.Name}' fragment compile failed.");
                }
            }

            var kitMat = HanoiMaterialManager.GetKitMaterial();
            Assert.IsNotNull(kitMat, "M_HanoiKit material must be created.");
            Assert.IsNotNull(kitMat.GetTexture("_BaseMap"), "M_HanoiKit must bind T_HanoiTrim texture.");

            var asphaltMat = HanoiMaterialManager.GetAsphaltMaterial();
            Assert.IsNotNull(asphaltMat, "M_Asphalt material must be created.");
            Assert.IsNotNull(asphaltMat.GetTexture("_BaseMap"), "M_Asphalt must bind road texture.");

            var lib = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
            Assert.GreaterOrEqual(lib.Count, 72, "Hanoi building library must load at least 72 tube-house variants.");

            Assert.IsNotNull(HanoiMaterialManager.GetWaterLakeMaterial(), "M_WaterLake must initialize.");
            Assert.IsNotNull(HanoiMaterialManager.GetGrassMaterial(), "M_Grass must initialize.");
            Assert.IsNotNull(HanoiMaterialManager.GetTreeBarkMaterial(), "M_TreeBark must initialize.");
            Assert.IsNotNull(HanoiMaterialManager.GetTreeFoliageMaterial(), "M_TreeFoliage must initialize.");
        }

        [Test]
        public void HanoiHybridBuildingGenerator_MatchesTubePrefabAndTowerFacade()
        {
            var data = new RoadNetworkData();
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 901,
                RoadClass = RoadClass.Primary,
                TotalWidth = 8.0f,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 80) }
            });

            // Rectangular 4m x 12m footprint -> matches tube house 3D prefab
            data.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 8001,
                BuildingType = "house",
                Height = 12.0f,
                BuildingLevels = 4,
                RoofShape = "flat",
                FootprintLocal = new[]
                {
                    new Vector3(6, 0, 10),
                    new Vector3(18, 0, 10),
                    new Vector3(18, 0, 14),
                    new Vector3(6, 0, 14)
                }
            });

            // Large 24m x 20m multi-story footprint -> generates procedural tower with FacadeUV
            data.Buildings.Add(new CanonicalBuilding
            {
                OsmWayId = 8002,
                BuildingType = "apartments",
                Height = 28.0f,
                BuildingLevels = 8,
                RoofShape = "flat",
                FootprintLocal = new[]
                {
                    new Vector3(-30, 0, 20),
                    new Vector3(-6, 0, 20),
                    new Vector3(-6, 0, 40),
                    new Vector3(-30, 0, 40)
                }
            });

            var root = _generator.Generate(data);
            Assert.IsNotNull(root);

            var buildings = root.transform.Find("Buildings");
            Assert.IsNotNull(buildings);
            Assert.AreEqual(2, buildings.childCount);

            // Check tube house
            var tubeGo = buildings.GetChild(0).gameObject;
            var tubeMesh = tubeGo.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(2, tubeMesh.subMeshCount);
            Assert.Greater(tubeMesh.vertexCount, 24, "Tube house prefab mesh should carry rich 3D detail.");

            // Check tower procedural mesh carries non-zero UV1 FacadeUV
            var towerGo = buildings.GetChild(1).gameObject;
            var towerMesh = towerGo.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(2, towerMesh.subMeshCount);
            var uv1 = new List<Vector2>();
            towerMesh.GetUVs(1, uv1);
            Assert.IsTrue(uv1.Exists(u => Mathf.Abs(u.x) > 1.0f && Mathf.Abs(u.y) > 1.0f),
                "Tower procedural mesh must encode metric FacadeUV in TEXCOORD1.");
        }

        [Test]
        public void HanoiStreetInfill_And_Sidewalks_GenerateCleanly()
        {
            var root = _generator.Generate(_sampleData);
            Assert.IsNotNull(root);

            var sidewalks = root.transform.Find("Sidewalks");
            Assert.IsNotNull(sidewalks, "Sidewalks hierarchy must be generated when GenerateSidewalks is true.");
            Assert.Greater(sidewalks.childCount, 0, "Sidewalks and kerbs must contain generated mesh objects.");

            var kerbs = sidewalks.Find("Street_Kerbs");
            Assert.IsNotNull(kerbs, "Street_Kerbs object must exist.");
            var kerbMesh = kerbs.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(SidewalkAndKerbGenerator.KerbHeight, kerbMesh.bounds.max.y, 0.02f);

            var streetBuildings = root.transform.Find("StreetBuildings");
            Assert.IsNotNull(streetBuildings, "StreetBuildings hierarchy must be generated for empty roadside lots.");
            Assert.Greater(streetBuildings.childCount, 0, "At least one tube house row should be placed along Ground Avenue.");
        }

        [Test]
        public void BoundaryMarkings_GeneratesBatchedRibbonMeshes_NotLineRenderers()
        {
            var root = _generator.Generate(_sampleData);
            Assert.IsNotNull(root);

            var markings = root.transform.Find("Markings");
            Assert.IsNotNull(markings, "Markings parent transform must exist.");

            // Must NOT use legacy per-lane LineRenderers
            var lineRenderers = markings.GetComponentsInChildren<LineRenderer>(true);
            Assert.AreEqual(0, lineRenderers.Length, "QCVN 41:2019 boundary markings must use flat quad ribbon meshes, not LineRenderers.");

            // Must generate yellow centerline (two-way Ground Avenue), white dashed dividers (both segments have >=2 lanes), and white edge lines (Primary/Secondary)
            var yellow = markings.Find("YellowCenterlines");
            var white = markings.Find("WhiteLaneDividers");
            var edge = markings.Find("WhiteEdgeLines");

            Assert.IsNotNull(yellow, "Two-way road must generate YellowCenterlines ribbon mesh.");
            Assert.IsNotNull(white, "Multi-lane roads must generate WhiteLaneDividers dashed ribbon mesh.");
            Assert.IsNotNull(edge, "Primary/Secondary roads must generate WhiteEdgeLines ribbon mesh.");

            Assert.Greater(yellow.GetComponent<MeshFilter>().sharedMesh.vertexCount, 0);
            Assert.Greater(white.GetComponent<MeshFilter>().sharedMesh.vertexCount, 0);
            Assert.Greater(edge.GetComponent<MeshFilter>().sharedMesh.vertexCount, 0);

            // Verify elevation sits cleanly above road surface (0.025m on Layer 0)
            Assert.Greater(yellow.GetComponent<MeshFilter>().sharedMesh.bounds.min.y, 0.01f);
        }

        [Test]
        public void Environment_LakeWithIsland_And_Parks_ExcludeInfillBuildings()
        {
            // Lakeside Primary road running along East edge (x=0, z=0..100).
            // Large lake polygon sits on the East side (x=8..90, z=5..95) with a center island (x=40..55, z=40..55).
            // Park sits on the West side (x=-60..-8, z=5..95).
            // Neither side along the road may receive StreetBuildings tube-house infill!
            var data = new RoadNetworkData();
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 701,
                OsmWayId = 7001,
                SubSegmentIndex = 0,
                RoadName = "Dinh Tien Hoang",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 7.0f,
                ForwardWidth = 3.5f,
                BackwardWidth = 3.5f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                SpeedLimitMps = 11.1f,
                Layer = 0,
                Polyline = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 100) }
            });

            var lake = new CanonicalWaterBody
            {
                OsmId = 8001,
                Name = "Test Lake",
                Kind = WaterBodyKind.Lake,
                IsArea = true,
                OuterPolygonLocal = new[]
                {
                    new Vector3(8, 0, 5),
                    new Vector3(90, 0, 5),
                    new Vector3(90, 0, 95),
                    new Vector3(8, 0, 95)
                }
            };
            lake.InnerHoles.Add(new PolygonRing(new[]
            {
                new Vector3(40, 0, 40),
                new Vector3(55, 0, 40),
                new Vector3(55, 0, 55),
                new Vector3(40, 0, 55)
            }));
            data.WaterBodies.Add(lake);

            data.LandAreas.Add(new CanonicalLandArea
            {
                OsmId = 8002,
                Name = "Lakeside Park",
                Kind = LandAreaKind.Park,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-60, 0, 5),
                    new Vector3(-8, 0, 5),
                    new Vector3(-8, 0, 95),
                    new Vector3(-60, 0, 95)
                }
            });

            data.Trees.Add(new CanonicalTree
            {
                OsmNodeId = 9001,
                Position = new Vector3(-18, 0, 45),
                HeightMeters = 8.0f,
                CanopyRadius = 3.4f,
                LeafType = TreeLeafType.Broadleaved,
                Seed = 42
            });

            data.BuildIndexes();

            var root = _generator.Generate(data);
            Assert.IsNotNull(root);

            var env = root.transform.Find("Environment");
            Assert.IsNotNull(env);

            var waterObj = env.Find("Water/Water_Lakes");
            Assert.IsNotNull(waterObj, "Lake water mesh must be generated.");
            var waterMesh = waterObj.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(EnvironmentGeometryGenerator.WaterElevationY, waterMesh.bounds.center.y, 0.05f);

            // Verify island hole is NOT covered by water triangles
            bool anyWaterInsideIsland = false;
            var tris = waterMesh.triangles;
            var verts = waterMesh.vertices;
            Vector2 islandCenter = new Vector2(47.5f, 47.5f);
            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector3 c = (verts[tris[t]] + verts[tris[t + 1]] + verts[tris[t + 2]]) / 3f;
                if (c.x > 42f && c.x < 53f && c.z > 42f && c.z < 53f)
                {
                    anyWaterInsideIsland = true;
                    break;
                }
            }
            Assert.IsFalse(anyWaterInsideIsland, "Poly2Tri lake mesh must keep the InnerHole island clear of water triangles.");

            Assert.IsNotNull(env.Find("Water/Water_ShorelineEmbankments"), "Shoreline kerb must be generated.");
            Assert.IsNotNull(env.Find("LandAreas/Land_Park"), "Park mesh must be generated.");
            Assert.IsNotNull(env.Find("Trees"), "Trees hierarchy must be generated.");

            // Verify StreetLotInfillGenerator placed 0 buildings inside the lake or park
            var streetBlds = root.transform.Find("StreetBuildings");
            if (streetBlds != null)
            {
                Assert.AreEqual(0, streetBlds.childCount,
                    "StreetLotInfillGenerator must NOT place tube houses over lakes or parks.");
            }
        }

        [Test]
        public void RoadWidthTaperSolver_SmoothlyTapers21mTo10_5mSameAxisPair()
        {
            var data = new RoadNetworkData();
            const long wideId = 60915408764929L;
            const long narrowId = 53384647016448L;

            var wideSeg = new CanonicalRoadSegment
            {
                SegmentId = wideId,
                OsmWayId = 6001,
                RoadName = "Nguyen Trai Wide",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                TotalWidth = 21.0f,
                ForwardWidth = 21.0f,
                BackwardWidth = 0f,
                ForwardLaneCount = 6,
                TotalLaneCount = 6,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 100f) }
            };
            var narrowSeg = new CanonicalRoadSegment
            {
                SegmentId = narrowId,
                OsmWayId = 6002,
                RoadName = "Nguyen Trai Narrow",
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                TotalWidth = 10.5f,
                ForwardWidth = 10.5f,
                BackwardWidth = 0f,
                ForwardLaneCount = 3,
                TotalLaneCount = 3,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 100f), new Vector3(0f, 0f, 200f) }
            };
            data.Segments.Add(wideSeg);
            data.Segments.Add(narrowSeg);
            data.Junctions.Add(new CanonicalJunction
            {
                JunctionId = 64,
                Layer = 0,
                Position = new Vector3(0f, 0f, 100f),
                ConnectedSegmentIds = new List<long> { wideId, narrowId }
            });
            data.BuildIndexes();

            var solver = RoadWidthTaperSolver.Build(data);
            Assert.IsTrue(solver.HasTaper(wideId), "21m segment entering a 10.5m same-axis segment must taper.");
            Assert.IsFalse(solver.HasTaper(narrowId), "10.5m narrower segment must not taper.");
            Assert.IsTrue(solver.TryGetTaper(wideId, out var taper));
            Assert.IsTrue(taper.HasEndTaper);
            Assert.GreaterOrEqual(taper.EndTaperLen, RoadWidthTaperSolver.MinTaperLength);
            Assert.LessOrEqual(taper.EndTaperLen, RoadWidthTaperSolver.MaxTaperLength);

            // Sample every 1m along the 100m wide segment: verify smooth, monotonic reduction with zero sudden step
            float prevLeft = 10.5f;
            float prevRight = 10.5f;
            for (int d = 0; d <= 100; d++)
            {
                solver.EvaluateOffsets(wideId, d, 100f, 10.5f, 10.5f, out float leftOff, out float rightOff);
                Assert.LessOrEqual(leftOff, prevLeft + 1e-4f, $"Left offset must be monotonically non-increasing at d={d}m.");
                Assert.LessOrEqual(rightOff, prevRight + 1e-4f, $"Right offset must be monotonically non-increasing at d={d}m.");
                Assert.LessOrEqual(prevLeft - leftOff, 0.35f, $"Unexpected sudden width step at d={d}m.");
                Assert.LessOrEqual(prevRight - rightOff, 0.35f, $"Unexpected sudden width step at d={d}m.");
                prevLeft = leftOff;
                prevRight = rightOff;
            }

            // Endpoints match exact wide and narrow half-widths
            solver.EvaluateOffsets(wideId, 0f, 100f, 10.5f, 10.5f, out float startL, out float startR);
            Assert.AreEqual(10.5f, startL, 1e-3f);
            Assert.AreEqual(10.5f, startR, 1e-3f);

            solver.EvaluateOffsets(wideId, 100f - taper.EndTaperLen * 0.5f, 100f, 10.5f, 10.5f, out float midL, out float midR);
            Assert.AreEqual(7.875f, midL, 0.05f, "Taper midpoint should sit halfway between 10.5m and 5.25m.");
            Assert.AreEqual(7.875f, midR, 0.05f);

            solver.EvaluateOffsets(wideId, 100f, 100f, 10.5f, 10.5f, out float endL, out float endR);
            Assert.AreEqual(5.25f, endL, 1e-3f, "End of wide segment must meet narrow segment half-width (5.25m) flush.");
            Assert.AreEqual(5.25f, endR, 1e-3f);
        }

        [Test]
        public void SidewalkAndKerbGenerator_EmitsCornerApronsAtMinus002m_OnTIntersection()
        {
            var data = new RoadNetworkData();
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 301,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10.0f,
                ForwardWidth = 5.0f,
                BackwardWidth = 5.0f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, -40f), new Vector3(0f, 0f, 0f) }
            });
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 302,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 10.0f,
                ForwardWidth = 5.0f,
                BackwardWidth = 5.0f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 40f) }
            });
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 303,
                RoadClass = RoadClass.Secondary,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 8.0f,
                ForwardWidth = 4.0f,
                BackwardWidth = 4.0f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(40f, 0f, 0f) }
            });
            data.Junctions.Add(new CanonicalJunction
            {
                JunctionId = 300,
                Layer = 0,
                Position = Vector3.zero,
                ConnectedSegmentIds = new List<long> { 301, 302, 303 }
            });
            data.BuildIndexes();

            var tempRoot = new GameObject("TempCornerApronTestRoot");
            try
            {
                var swGen = new SidewalkAndKerbGenerator { GenerateColliders = false };
                var swRoot = swGen.Generate(data, tempRoot.transform);
                Assert.IsNotNull(swRoot, "Sidewalks root must be generated.");

                var apronsObj = swRoot.transform.Find("Street_CornerAprons");
                Assert.IsNotNull(apronsObj, "Street_CornerAprons must be generated for rounded T-intersection corners.");

                var apronMesh = apronsObj.GetComponent<MeshFilter>()?.sharedMesh;
                Assert.IsNotNull(apronMesh, "Street_CornerAprons must carry a valid Mesh.");
                Assert.Greater(apronMesh.vertexCount, 0, "Street_CornerAprons mesh must be non-empty.");
                Assert.Greater(apronMesh.triangles.Length, 0, "Street_CornerAprons mesh must contain triangles.");
                Assert.AreEqual(-0.002f, apronMesh.bounds.min.y, 1e-4f, "Corner aprons must sit at y = -0.002m.");
                Assert.AreEqual(-0.002f, apronMesh.bounds.max.y, 1e-4f, "Corner aprons must be flat at y = -0.002m.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempRoot);
            }
        }

        [Test]
        public void StreetLotInfillGenerator_PlacesAdaptiveShallowLotsOnNarrowStrip_WithoutRoadOrSidewalkPenetration()
        {
            // Two parallel Residential roads (width 7m -> halfW 3.5m + kerb 0.27m + sidewalk 1.8m = 5.57m each).
            // Placed 18.0m apart (x = 0 and x = 18.0), leaving a narrow 6.86m roadside strip in x in [5.57, 12.43].
            // Standard 8-12m lots cannot fit, so only adaptive shallow lots (5.0-7.5m) may be placed inside the strip.
            var data = new RoadNetworkData();
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 401,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 7.0f,
                ForwardWidth = 3.5f,
                BackwardWidth = 3.5f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 60f) }
            });
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 402,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 7.0f,
                ForwardWidth = 3.5f,
                BackwardWidth = 3.5f,
                Layer = 0,
                Polyline = new[] { new Vector3(18.0f, 0f, 0f), new Vector3(18.0f, 0f, 60f) }
            });
            data.BuildIndexes();

            float sidewalkEdgeOffset = 3.5f + SidewalkAndKerbGenerator.KerbWidth + SidewalkAndKerbGenerator.GetSidewalkWidth(RoadClass.Residential);
            float stripMinX = sidewalkEdgeOffset;          // 5.57m
            float stripMaxX = 18.0f - sidewalkEdgeOffset;  // 12.43m

            var tempRoot = new GameObject("TempShallowInfillTestRoot");
            try
            {
                var infillGen = new StreetLotInfillGenerator
                {
                    EnableServiceAlleyInfill = false,
                    EnableInteriorBlockInfill = false
                };
                var streetBuildings = infillGen.Generate(data, tempRoot.transform, SidewalkAndKerbGenerator.KerbHeight, hasSidewalks: true);
                Assert.IsNotNull(streetBuildings, "StreetBuildings root must be created.");

                int housesInStrip = 0;
                foreach (var variant in streetBuildings.GetComponentsInChildren<BuildingVariant>(true))
                {
                    Transform tr = variant.transform;
                    float effectiveDepth = variant.depth * tr.localScale.z;
                    float frontX = tr.position.x;
                    float backX = (tr.position - tr.forward * effectiveDepth).x;
                    float lotMinX = Mathf.Min(frontX, backX);
                    float lotMaxX = Mathf.Max(frontX, backX);

                    // No building lot footprint may penetrate Road 1 + sidewalk (x in [-stripMinX, +stripMinX])
                    // or Road 2 + sidewalk (x in [stripMaxX, 18 + stripMinX])
                    Assert.IsFalse(lotMinX < stripMinX - 0.02f && lotMaxX > -stripMinX + 0.02f,
                        $"Infill building '{tr.name}' penetrated Road 1/sidewalk (x=[{lotMinX:F2}, {lotMaxX:F2}], stripMinX={stripMinX:F2}).");
                    Assert.IsFalse(lotMinX < 18.0f + stripMinX - 0.02f && lotMaxX > stripMaxX + 0.02f,
                        $"Infill building '{tr.name}' penetrated Road 2/sidewalk (x=[{lotMinX:F2}, {lotMaxX:F2}], stripMaxX={stripMaxX:F2}).");

                    if (lotMinX >= stripMinX - 0.02f && lotMaxX <= stripMaxX + 0.02f)
                    {
                        Assert.GreaterOrEqual(effectiveDepth, StreetLotInfillGenerator.MinLotDepth - 0.05f,
                            $"Shallow lot depth {effectiveDepth:F2}m unexpectedly below MinLotDepth.");
                        Assert.LessOrEqual(effectiveDepth, 7.5f + 0.05f,
                            $"Shallow lot depth {effectiveDepth:F2}m exceeded 7.5m adaptive cap.");
                        housesInStrip++;
                    }
                }

                Assert.Greater(housesInStrip, 0,
                    "StreetLotInfillGenerator must place adaptive shallow (5.0-7.5m) roadside lots inside the narrow 6.86m strip.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempRoot);
            }
        }
    }
}
