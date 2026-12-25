using System;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Project.Foundation.Spatial;
using Project.Geometry.Editor;
using Project.Map.Cache;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.RoadNetwork.Validation;
using Project.Traffic;
using Project.Traffic.Adapters;
using Unity.Collections;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Real-world OSM data and acquisition tests (F-01, F-09, M6-02, M6-05).
    /// Offline tests use the committed snapshot TestData/OSM/hanoi_hoankiem_r200.osm
    /// (OSM API v0.6 /map, bbox 105.852519,21.026714,105.856369,21.030308, © OpenStreetMap contributors, ODbL).
    /// </summary>
    public class RealWorldOsmTests
    {
        private const double HoanKiemLat = 21.028511;
        private const double HoanKiemLon = 105.854444;

        private static string FindTestData(string relative)
        {
            string current = Application.dataPath;
            for (int i = 0; i < 4 && current != null; i++)
            {
                string candidate = Path.Combine(current, "TestData", relative);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                current = Path.GetDirectoryName(current);
            }
            Assert.Fail($"Test data not found: TestData/{relative}");
            return null;
        }

        [Test]
        public void RealSnapshot_HanoiHoanKiem_ParsesBakesAndGeneratesGeometry()
        {
            string path = FindTestData(Path.Combine("OSM", "hanoi_hoankiem_r200.osm"));
            var request = new GeoAreaRequest(HoanKiemLat, HoanKiemLon, 200f);

            var data = new OsmToRoadNetworkParser().ParseFile(path, request);

            Assert.Greater(data.Segments.Count, 20, "Real snapshot should yield many drivable segments.");
            Assert.Greater(data.Lanes.Count, data.Segments.Count - 1, "Every segment should have at least one lane.");
            Assert.Greater(data.Junctions.Count, 5, "Old Quarter snapshot should contain junctions.");
            Assert.Greater(data.Buildings.Count, 10, "Old Quarter snapshot should contain building polygons (F-02).");
            Assert.GreaterOrEqual(data.WaterBodies.Count, 1, "Hoan Kiem snapshot must parse IRL water body (Hoan Kiem Lake).");
            Assert.GreaterOrEqual(data.LandAreas.Count, 5, "Hoan Kiem snapshot must parse IRL parks, grass, and plazas.");
            Assert.GreaterOrEqual(data.Trees.Count, 100, "Hoan Kiem snapshot must parse IRL natural=tree nodes.");
            Assert.AreEqual(200f, data.Metadata.RadiusMeters, 0.01f);

            var firstBuilding = data.Buildings[0];
            Assert.Greater(firstBuilding.Height, 0f, "Building must have non-zero height.");
            Assert.GreaterOrEqual(firstBuilding.FootprintLocal.Length, 3, "Building footprint must have at least 3 vertices.");

            foreach (var lane in data.Lanes)
            {
                Assert.IsNotNull(lane.Centerline, $"Lane {lane.LaneId} has no centerline.");
                Assert.GreaterOrEqual(lane.Centerline.Length, 2, $"Lane {lane.LaneId} has a degenerate centerline.");
                foreach (var p in lane.Centerline)
                {
                    Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.z), $"Lane {lane.LaneId} has NaN vertices.");
                }
            }

            var report = RoadNetworkValidator.Validate(data);
            Debug.Log("[RealWorldOsmTests] " + report.GenerateSummaryText());
            Assert.AreEqual(0, report.ErrorCount, "Validator errors on real data:\n" +
                string.Join("\n", report.Issues.Where(i => i.Severity == ValidationIssue.SeverityLevel.Error).Take(10)));

            using (var graph = TrafficGraphBuilder.Build(OsmRoadNetworkMapAdapter.ToMapDescriptor(data), Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated);
                Assert.AreEqual(data.Lanes.Count, graph.Lanes.Length);
                Assert.Greater(graph.Transitions.Length, 0, "Real snapshot should yield legal lane transitions.");
                Assert.Greater(graph.TransitionCurvePoints.Length, 0, "Transitions should include Bezier curve points.");
            }

            var generator = new RoadGeometryGenerator();
            GameObject root = null;
            try
            {
                root = generator.Generate(data);
                Assert.IsNotNull(root);
                var meshes = root.GetComponentsInChildren<MeshFilter>();
                Assert.Greater(meshes.Length, 0);
                Assert.IsTrue(meshes.All(m => m.sharedMesh != null && m.sharedMesh.vertexCount > 0), "Generated an empty mesh.");

                // Verify 3D buildings generation under root
                Transform buildingsParent = root.transform.Find("Buildings");
                Assert.IsNotNull(buildingsParent, "Hierarchy must contain 'Buildings' parent under root.");
                Assert.AreEqual(data.Buildings.Count, buildingsParent.childCount, "Every valid building should have a corresponding GameObject.");

                var firstBuildingObj = buildingsParent.GetChild(0).gameObject;
                var bldMesh = firstBuildingObj.GetComponent<MeshFilter>()?.sharedMesh;
                Assert.IsNotNull(bldMesh, "Building must have a MeshFilter with mesh.");
                Assert.AreEqual(2, bldMesh.subMeshCount, "Building mesh must have 2 submeshes: walls and roof.");
                Assert.IsNotNull(firstBuildingObj.GetComponent<MeshCollider>(), "Building must have MeshCollider.");
                var bldRenderer = firstBuildingObj.GetComponent<MeshRenderer>();
                Assert.IsNotNull(bldRenderer, "Building must have MeshRenderer.");
                Assert.AreEqual(2, bldRenderer.sharedMaterials.Length, "Building renderer must have 2 materials (wall, roof).");

                // Verify IRL Environment (BaseGroundPlane, Water, LandAreas, Trees)
                Transform envParent = root.transform.Find("Environment");
                Assert.IsNotNull(envParent, "Hierarchy must contain 'Environment' parent under root.");
                Assert.IsNotNull(envParent.Find("BaseGroundPlane"), "Environment must include BaseGroundPlane.");
                Assert.IsNotNull(envParent.Find("Water"), "Hoan Kiem snapshot must generate Environment/Water.");
                Assert.IsNotNull(envParent.Find("LandAreas"), "Hoan Kiem snapshot must generate Environment/LandAreas.");
                Assert.IsNotNull(envParent.Find("Trees"), "Hoan Kiem snapshot must generate Environment/Trees.");
            }
            finally
            {
                RoadGeometryGenerator.Clear(root);
            }
        }

        [Test]
        public void ComputeBoundingBox_CircumscribesRadius()
        {
            var request = new GeoAreaRequest(HoanKiemLat, HoanKiemLon, 500f);
            OverpassClient.ComputeBoundingBox(request, out double minLon, out double minLat, out double maxLon, out double maxLat);

            var transform = new CoordinateTransform(HoanKiemLat, HoanKiemLon);
            Vector3 sw = transform.Forward(minLat, minLon);
            Vector3 ne = transform.Forward(maxLat, maxLon);

            Assert.AreEqual(-500f, sw.x, 5f);
            Assert.AreEqual(-500f, sw.z, 5f);
            Assert.AreEqual(500f, ne.x, 5f);
            Assert.AreEqual(500f, ne.z, 5f);
        }

        [Test]
        public void MergeOsmDocuments_DeduplicatesSharedElements()
        {
            const string tileA = "<osm version=\"0.6\">" +
                "<node id=\"1\" lat=\"21.0\" lon=\"105.0\"/><node id=\"2\" lat=\"21.001\" lon=\"105.0\"/>" +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><tag k=\"highway\" v=\"residential\"/></way></osm>";
            const string tileB = "<osm version=\"0.6\">" +
                "<node id=\"2\" lat=\"21.001\" lon=\"105.0\"/><node id=\"3\" lat=\"21.002\" lon=\"105.0\"/>" +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><tag k=\"highway\" v=\"residential\"/></way>" +
                "<way id=\"11\"><nd ref=\"2\"/><nd ref=\"3\"/><tag k=\"highway\" v=\"residential\"/></way></osm>";

            string merged = OverpassClient.MergeOsmDocuments(new[] { tileA, tileB }, 104.9, 20.9, 105.1, 21.1);

            var doc = new System.Xml.XmlDocument();
            doc.LoadXml(merged);
            Assert.AreEqual(3, doc.SelectNodes("/osm/node").Count);
            Assert.AreEqual(2, doc.SelectNodes("/osm/way").Count);
            Assert.IsNotNull(doc.SelectSingleNode("/osm/bounds"));

            var data = new OsmToRoadNetworkParser().Parse(merged);
            Assert.AreEqual(2, data.Segments.Count);
        }

        /// <summary>
        /// Live network test against the official OSM API v0.6 through Unity's HttpClient stack.
        /// Explicit: excluded from CI; run with -testFilter Project.Tests.EditMode.RealWorldOsmTests.Live_OsmApi_FetchesAndParses
        /// </summary>
        [Test, Explicit("Requires Internet access"), Category("Network")]
        public void Live_OsmApi_FetchesAndParses()
        {
            string tempCache = Path.Combine(Path.GetTempPath(), "osm2unity-live-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var client = new OverpassClient(new LocalOsmCache(tempCache)) { Source = OsmDataSource.OsmApi };
                client.StatusCallback = msg => Debug.Log("[Live_OsmApi] " + msg);

                var request = new GeoAreaRequest(HoanKiemLat, HoanKiemLon, 150f, forceRefresh: true);
                string xml = client.FetchOsmDataAsync(request, null, CancellationToken.None).GetAwaiter().GetResult();

                Assert.IsTrue(xml.Contains("<osm"));
                StringAssert.Contains("api.openstreetmap.org", client.LastUsedEndpoint);

                var data = new OsmToRoadNetworkParser().Parse(xml, request);
                Debug.Log($"[Live_OsmApi] {xml.Length / 1024} KB -> {data.Segments.Count} segments, {data.Lanes.Count} lanes, {data.Junctions.Count} junctions");
                Assert.Greater(data.Segments.Count, 0);
            }
            finally
            {
                try { Directory.Delete(tempCache, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Live test of the Auto policy: must return data even when every Overpass mirror is down or rate-limited.
        /// </summary>
        [Test, Explicit("Requires Internet access"), Category("Network")]
        public void Live_Auto_FallsBackWhenOverpassUnavailable()
        {
            string tempCache = Path.Combine(Path.GetTempPath(), "osm2unity-live-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var client = new OverpassClient(new LocalOsmCache(tempCache))
                {
                    Source = OsmDataSource.Auto,
                    OverpassTimeout = TimeSpan.FromSeconds(10)
                };
                client.StatusCallback = msg => Debug.Log("[Live_Auto] " + msg);

                var request = new GeoAreaRequest(HoanKiemLat, HoanKiemLon, 150f, forceRefresh: true);
                string xml = client.FetchOsmDataAsync(request, null, CancellationToken.None).GetAwaiter().GetResult();

                Debug.Log($"[Live_Auto] Served by: {client.LastUsedEndpoint} ({xml.Length / 1024} KB)");
                var data = new OsmToRoadNetworkParser().Parse(xml, request);
                Assert.Greater(data.Segments.Count, 0);
            }
            finally
            {
                try { Directory.Delete(tempCache, true); } catch (Exception) { }
            }
        }
    }
}
