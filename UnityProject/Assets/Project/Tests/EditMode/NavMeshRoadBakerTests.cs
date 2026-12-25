using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using Unity.AI.Navigation;
using Project.Geometry.Editor;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Verification tests for NavMesh road surface baking (F-07, T-15).
    /// </summary>
    [TestFixture]
    [Category("NavMesh")]
    public class NavMeshRoadBakerTests
    {
        private OsmToRoadNetworkParser _parser;
        private RoadGeometryGenerator _generator;

        [SetUp]
        public void Setup()
        {
            _parser = new OsmToRoadNetworkParser();
            _generator = new RoadGeometryGenerator
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true,
                MeshSpacing = 5.0f
            };
        }

        [TearDown]
        public void TearDown()
        {
            RoadGeometryGenerator.Clear();
        }

        private static string GetFixturePath(string fileName)
        {
            string[] candidateRoots = new[]
            {
                Path.Combine(Application.dataPath, "../../TestData/Synthetic"),
                Path.Combine(Application.dataPath, "../TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "TestData/Synthetic"),
                Path.Combine(Directory.GetCurrentDirectory(), "../TestData/Synthetic")
            };

            foreach (var dir in candidateRoots)
            {
                string fullPath = Path.Combine(dir, fileName);
                if (File.Exists(fullPath)) return Path.GetFullPath(fullPath);
            }

            string current = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(current))
            {
                string testPath = Path.Combine(current, "TestData", "Synthetic", fileName);
                if (File.Exists(testPath)) return Path.GetFullPath(testPath);
                var parent = Directory.GetParent(current);
                if (parent == null) break;
                current = parent.FullName;
            }

            throw new FileNotFoundException($"Cannot locate synthetic fixture: {fileName}");
        }

        [Test]
        [Description("T-15: NavMeshRoadBaker bakes valid NavMeshData from generated road and junction meshes")]
        public void T15_NavMeshBake_ProducesValidDrivableNavMeshData()
        {
            string fixturePath = GetFixturePath("simple_crossroad.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);
            Assert.IsNotNull(network);

            // 1. Generate road meshes
            GameObject roadRoot = _generator.Generate(network);
            Assert.IsNotNull(roadRoot, "Road root GameObject must be generated.");

            // 2. Bake NavMeshData
            NavMeshData bakedData = NavMeshRoadBaker.BakeRoadNavMesh(roadRoot);
            Assert.IsNotNull(bakedData, "NavMeshData must be successfully baked.");
            Assert.Greater(bakedData.sourceBounds.size.sqrMagnitude, 0f, "NavMeshData bounds must be non-zero.");

            // 3. Attach NavMeshSurface component
            NavMeshSurface surface = NavMeshRoadBaker.AddNavMeshSurfaceComponent(roadRoot);
            Assert.IsNotNull(surface, "NavMeshSurface component should be attached.");
            Assert.AreEqual(0, surface.defaultArea, "Default area should be Walkable (0).");
            Assert.AreEqual(NavMeshCollectGeometry.RenderMeshes, surface.useGeometry);

            // Clean up
            RoadGeometryGenerator.Clear();
        }
    }
}
