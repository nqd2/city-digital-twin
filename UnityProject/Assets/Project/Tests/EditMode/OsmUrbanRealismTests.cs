using System;
using System.Collections.Generic;
using NUnit.Framework;
using Project.Editor;
using Project.Runtime.MapData;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public class OsmUrbanRealismTests
    {
        [Test]
        public void RoadWidthProfile_VietnamRealistic_WidensUntaggedStreets_PreservesExplicitWidth()
        {
            const string osmXml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <node id='1' lat='20.9960' lon='105.8070'/>
  <node id='2' lat='20.9960' lon='105.8090'/>
  <node id='3' lat='20.9965' lon='105.8070'/>
  <node id='4' lat='20.9965' lon='105.8090'/>
  <node id='5' lat='20.9970' lon='105.8070'/>
  <node id='6' lat='20.9970' lon='105.8090'/>
  <node id='7' lat='20.9975' lon='105.8070'/>
  <node id='8' lat='20.9975' lon='105.8090'/>
  <node id='9' lat='20.9980' lon='105.8070'/>
  <node id='10' lat='20.9980' lon='105.8090'/>

  <way id='100'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/><tag k='name' v='Pho Le Van Thiem'/></way>
  <way id='101'><nd ref='3'/><nd ref='4'/><tag k='highway' v='tertiary'/><tag k='name' v='Pho Nguyen Huy Tuong'/></way>
  <way id='102'><nd ref='5'/><nd ref='6'/><tag k='highway' v='service'/><tag k='name' v='Ngo 336 Nguyen Trai'/></way>
  <way id='103'><nd ref='7'/><nd ref='8'/><tag k='highway' v='primary'/><tag k='oneway' v='yes'/><tag k='lanes' v='5'/></way>
  <way id='104'><nd ref='9'/><nd ref='10'/><tag k='highway' v='residential'/><tag k='width' v='6.5'/></way>
</osm>";

            var parser = new OsmToRoadNetworkParser();
            var vnReq = new GeoAreaRequest(20.9963, 105.8080, 400f, false, false, RoadWidthProfile.ProfileIdVietnamRealistic);
            var data = parser.Parse(osmXml, vnReq);

            var byWay = new Dictionary<ulong, CanonicalRoadSegment>();
            foreach (var s in data.Segments) byWay[s.OsmWayId] = s;

            Assert.AreEqual(8.0f, byWay[100].TotalWidth, 0.05f, "Untagged two-way residential street should widen to 8.0m.");
            Assert.AreEqual(9.5f, byWay[101].TotalWidth, 0.05f, "Untagged two-way tertiary street should widen to 9.5m.");
            Assert.AreEqual(4.6f, byWay[102].TotalWidth, 0.05f, "Untagged two-way service alley should be 4.6m.");
            Assert.AreEqual(17.5f, byWay[103].TotalWidth, 0.05f, "Explicit 5-lane primary carriageway should stay 17.5m.");
            Assert.AreEqual(6.5f, byWay[104].TotalWidth, 0.01f, "Explicit width=6.5 must be preserved verbatim.");
            Assert.AreEqual(SourceConfidence.Explicit, byWay[104].WidthConfidence);
        }

        [Test]
        public void SlippyTileMath_CoordinateAlignment_MatchesCoordinateTransform()
        {
            double originLat = 20.9963;
            double originLon = 105.8080;
            int zoom = SlippyTileMath.ChooseZoomForExtent(originLat, originLon, 450f, maxZoom: 18, minZoom: 14, maxTilesPerAxis: 8);
            Assert.That(zoom, Is.InRange(16, 18));

            SlippyTileMath.LatLonToTile(originLat, originLon, zoom, out int cx, out int cy);
            SlippyTileMath.ComputeTileGridLocalBounds(
                originLat, originLon, zoom,
                cx - 1, cx + 1, cy - 1, cy + 1,
                out Vector3 sw, out Vector3 ne);

            // Origin (0,0) must lie strictly inside the 3x3 tile grid centered on its tile
            Assert.Less(sw.x, 0f);
            Assert.Greater(ne.x, 0f);
            Assert.Less(sw.z, 0f);
            Assert.Greater(ne.z, 0f);

            // Width and height of a 3x3 Web Mercator tile block at lat ~21 deg must be nearly square
            float widthM = ne.x - sw.x;
            float heightM = ne.z - sw.z;
            Assert.Greater(widthM, 200f);
            Assert.AreEqual(widthM, heightM, widthM * 0.02f, "Scaled Web Mercator tile grid should preserve square aspect ratio.");
        }

        [Test]
        public void OsmParser_AndOverpass_HandleFullUrbanZoning_AndSkipBuildingTaggedAreas()
        {
            var req = new GeoAreaRequest(20.9963, 105.8080, 400f, includeBuildings: true, includeVegetation: true);
            string query = OverpassClient.BuildOverpassQuery(req);
            Assert.IsTrue(query.Contains("way[\"landuse\"]"), "Overpass query must fetch all landuse zoning polygons.");
            Assert.IsTrue(query.Contains("way[\"amenity\"]"), "Overpass query must fetch all amenity polygons.");
            Assert.IsTrue(query.Contains("way[\"leisure\"]"), "Overpass query must fetch all leisure polygons.");

            const string osmXml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <node id='1' lat='20.9960' lon='105.8075'/>
  <node id='2' lat='20.9960' lon='105.8085'/>
  <node id='3' lat='20.9968' lon='105.8085'/>
  <node id='4' lat='20.9968' lon='105.8075'/>

  <node id='11' lat='20.9970' lon='105.8075'/>
  <node id='12' lat='20.9970' lon='105.8085'/>
  <node id='13' lat='20.9975' lon='105.8085'/>
  <node id='14' lat='20.9975' lon='105.8075'/>

  <node id='21' lat='20.9961' lon='105.8076'/>
  <node id='22' lat='20.9961' lon='105.8078'/>
  <node id='23' lat='20.9963' lon='105.8078'/>
  <node id='24' lat='20.9963' lon='105.8076'/>

  <!-- University campus polygon -->
  <way id='500'>
    <nd ref='1'/><nd ref='2'/><nd ref='3'/><nd ref='4'/><nd ref='1'/>
    <tag k='amenity' v='university'/><tag k='name' v='DH KHTN'/>
  </way>
  <!-- Residential zone polygon -->
  <way id='501'>
    <nd ref='11'/><nd ref='12'/><nd ref='13'/><nd ref='14'/><nd ref='11'/>
    <tag k='landuse' v='residential'/>
  </way>
  <!-- Building with amenity tag must NOT also become an open LandArea -->
  <way id='502'>
    <nd ref='21'/><nd ref='22'/><nd ref='23'/><nd ref='24'/><nd ref='21'/>
    <tag k='building' v='university'/><tag k='amenity' v='university'/>
  </way>
</osm>";

            var parser = new OsmToRoadNetworkParser();
            var data = parser.Parse(osmXml, req);

            Assert.AreEqual(1, data.Buildings.Count);
            Assert.AreEqual(2, data.LandAreas.Count, "Building-tagged way must not be duplicated into LandAreas.");

            bool foundCampus = false, foundRes = false;
            foreach (var area in data.LandAreas)
            {
                if (area.Kind == LandAreaKind.Campus) foundCampus = true;
                if (area.Kind == LandAreaKind.ResidentialBlock) foundRes = true;
            }
            Assert.IsTrue(foundCampus, "amenity=university should map to LandAreaKind.Campus.");
            Assert.IsTrue(foundRes, "landuse=residential should map to LandAreaKind.ResidentialBlock.");
            Assert.IsTrue(StreetLotInfillGenerator.IsProtectedZoningKind(LandAreaKind.Campus));
            Assert.IsFalse(StreetLotInfillGenerator.IsProtectedZoningKind(LandAreaKind.ResidentialBlock));
        }

        [Test]
        public void StreetLotInfill_ResamplesShortCurvedNodes_FillsServiceAlleys_AndProtectsCampus()
        {
            var data = new RoadNetworkData();
            data.Metadata.RadiusMeters = 120f;

            // Curved residential street with short 3.5m node spacing (previously skipped by < 6m check!)
            var curvedPts = new List<Vector3>();
            for (int i = 0; i <= 14; i++)
            {
                float t = i / 14f;
                float x = -25f + t * 50f;
                float z = Mathf.Sin(t * Mathf.PI) * 6f;
                curvedPts.Add(new Vector3(x, 0f, z));
            }
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 1,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 8.0f,
                ForwardWidth = 4.0f,
                BackwardWidth = 4.0f,
                Polyline = curvedPts.ToArray()
            });

            // Service alley offset to the south
            data.Segments.Add(new CanonicalRoadSegment
            {
                SegmentId = 2,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                Polyline = new[] { new Vector3(-25f, 0f, -35f), new Vector3(25f, 0f, -35f) }
            });

            // Protected Campus zone on the north side of the curved street (z in [6..65])
            data.LandAreas.Add(new CanonicalLandArea
            {
                OsmId = 900,
                Name = "Test Campus",
                Kind = LandAreaKind.Campus,
                OuterPolygonLocal = new[]
                {
                    new Vector3(-40f, 0f, 6f),
                    new Vector3(40f, 0f, 6f),
                    new Vector3(40f, 0f, 65f),
                    new Vector3(-40f, 0f, 65f)
                }
            });

            var root = new GameObject("TestInfillRoot");
            try
            {
                var gen = new StreetLotInfillGenerator
                {
                    EnableServiceAlleyInfill = true,
                    EnableInteriorBlockInfill = true
                };
                var infill = gen.Generate(data, root.transform, baseElevationY: 0.22f, hasSidewalks: true);
                Assert.IsNotNull(infill);
                Assert.Greater(infill.transform.childCount, 8, "Curved street + service alley must generate tube-house rows.");

                // Verify zero generated houses encroach inside the protected Campus polygon (x in [-40,40], z in [6,65])
                foreach (Transform child in infill.GetComponentsInChildren<Transform>())
                {
                    if (!child.name.StartsWith("TubeHouse_")) continue;
                    bool insideCampus = Mathf.Abs(child.position.x) < 39.5f && child.position.z > 6.5f && child.position.z < 64.5f;
                    Assert.IsFalse(insideCampus, $"House {child.name} at ({child.position.x:F1}, {child.position.z:F1}) must not spawn inside protected Campus.");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
