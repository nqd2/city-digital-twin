using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor;
using Project.Geometry.Core.Common;
using Project.Import.Osm;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class FeatureCoverageTests
    {
        private static LosslessOsmFeatureRecord MakeNode(ulong id, params (string k, string v)[] tags)
        {
            return new LosslessOsmFeatureRecord
            {
                Kind = OsmElementKind.Node,
                OsmId = id,
                Version = 1,
                IsInScope = true,
                GeometryKind = LosslessGeometryKind.Point,
                Tags = tags.Select(t => new LosslessOsmTag(t.k, t.v)).ToArray(),
                Rings = new[] { new[] { new Vector3(10f, 0f, 12f) } }
            };
        }

        private static LosslessOsmFeatureRecord MakeWay(ulong id, Vector3[] pts, params (string k, string v)[] tags)
        {
            bool closed = pts.Length >= 4 && (pts[0] - pts[pts.Length - 1]).sqrMagnitude < 0.01f;
            return new LosslessOsmFeatureRecord
            {
                Kind = OsmElementKind.Way,
                OsmId = id,
                Version = 1,
                IsInScope = true,
                GeometryKind = closed ? LosslessGeometryKind.Polygon : LosslessGeometryKind.Line,
                Tags = tags.Select(t => new LosslessOsmTag(t.k, t.v)).ToArray(),
                Rings = new[] { pts }
            };
        }

        private static LosslessOsmFeatureRecord MakeRelation(ulong id, params (string k, string v)[] tags)
        {
            return new LosslessOsmFeatureRecord
            {
                Kind = OsmElementKind.Relation,
                OsmId = id,
                Version = 1,
                IsInScope = true,
                GeometryKind = LosslessGeometryKind.NonGeometric,
                Tags = tags.Select(t => new LosslessOsmTag(t.k, t.v)).ToArray()
            };
        }

        private static void AssertBlueprintValid(MeshBlueprint bp, string label)
        {
            Assert.IsNotNull(bp, label);
            Assert.IsFalse(bp.IsEmpty, label);
            Assert.AreEqual(bp.Vertices.Count, bp.Normals.Count, $"{label}: normals count mismatch");
            Assert.AreEqual(bp.Vertices.Count, bp.Uvs.Count, $"{label}: uv count mismatch");

            for (int i = 0; i < bp.Vertices.Count; i++)
            {
                Vector3 v = bp.Vertices[i];
                Assert.IsFalse(float.IsNaN(v.x) || float.IsInfinity(v.x) ||
                               float.IsNaN(v.y) || float.IsInfinity(v.y) ||
                               float.IsNaN(v.z) || float.IsInfinity(v.z),
                    $"{label}: non-finite vertex at {i}: {v}");
                Vector3 n = bp.Normals[i];
                Assert.IsFalse(float.IsNaN(n.x) || float.IsInfinity(n.x) ||
                               float.IsNaN(n.y) || float.IsInfinity(n.y) ||
                               float.IsNaN(n.z) || float.IsInfinity(n.z),
                    $"{label}: non-finite normal at {i}: {n}");
            }

            int totalTris = 0;
            for (int s = 0; s < bp.SubmeshTriangles.Count; s++)
            {
                var tris = bp.SubmeshTriangles[s];
                Assert.AreEqual(0, tris.Count % 3, $"{label}: triangle list not multiple of 3");
                for (int t = 0; t < tris.Count; t++)
                {
                    Assert.GreaterOrEqual(tris[t], 0, $"{label}: negative index");
                    Assert.Less(tris[t], bp.Vertices.Count, $"{label}: index out of bounds");
                }
                totalTris += tris.Count / 3;
            }
            Assert.Greater(totalTris, 0, $"{label}: expected triangles > 0");
        }

        [Test]
        public void FeatureModelKind_MatchesFeatureModelType_OneToOne()
        {
            foreach (FeatureModelKind kind in Enum.GetValues(typeof(FeatureModelKind)))
            {
                var type = (FeatureModelType)(ushort)kind;
                Assert.AreEqual(kind.ToString(), type.ToString(),
                    $"Enum mismatch between FeatureModelKind.{kind} and FeatureModelType.{type}");
            }
        }

        [Test]
        public void AllMajorClasses_H2aThroughH2d_ClassifyToDedicatedPhysicalKinds()
        {
            var line = new[] { new Vector3(0, 0, 0), new Vector3(20, 0, 0), new Vector3(40, 0, 5) };
            var poly = new[] { new Vector3(0, 0, 0), new Vector3(10, 0, 0), new Vector3(10, 0, 10), new Vector3(0, 0, 10), new Vector3(0, 0, 0) };

            var cases = new List<(LosslessOsmFeatureRecord rec, FeatureBatch batch, FeatureModelKind kind, FeatureRepresentationKind rep)>
            {
                // H2a — Transport & Civil
                (MakeWay(1, line, ("highway", "primary"), ("bridge", "yes")), FeatureBatch.H2aTransportCivil, FeatureModelKind.BridgeDeckRailing, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(2, line, ("highway", "primary"), ("tunnel", "yes")), FeatureBatch.H2aTransportCivil, FeatureModelKind.TunnelPortal, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(3, line, ("railway", "rail")), FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayTrack, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(4, line, ("railway", "subway")), FeatureBatch.H2aTransportCivil, FeatureModelKind.SubwayTrack, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(5, ("railway", "station")), FeatureBatch.H2aTransportCivil, FeatureModelKind.RailwayStation, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(6, poly, ("railway", "platform")), FeatureBatch.H2aTransportCivil, FeatureModelKind.PlatformEdgeOrSurface, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(7, ("railway", "level_crossing")), FeatureBatch.H2aTransportCivil, FeatureModelKind.LevelCrossing, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(8, ("highway", "bus_stop")), FeatureBatch.H2aTransportCivil, FeatureModelKind.BusStopPole, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(9, ("highway", "bus_stop"), ("shelter", "yes")), FeatureBatch.H2aTransportCivil, FeatureModelKind.BusShelter, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(10, line, ("aeroway", "runway")), FeatureBatch.H2aTransportCivil, FeatureModelKind.AirportRunwayTaxiway, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(11, poly, ("area:highway", "residential")), FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadMarkingArea, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(12, ("highway", "crossing")), FeatureBatch.H2aTransportCivil, FeatureModelKind.CrosswalkStripe, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(13, ("traffic_calming", "rumble_strip")), FeatureBatch.H2aTransportCivil, FeatureModelKind.RumbleStrip, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(14, ("traffic_calming", "bump")), FeatureBatch.H2aTransportCivil, FeatureModelKind.SpeedBump, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(15, ("barrier", "toll_booth")), FeatureBatch.H2aTransportCivil, FeatureModelKind.TollBoothOrGantry, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(16, ("highway", "turning_circle")), FeatureBatch.H2aTransportCivil, FeatureModelKind.HighwayTurningCircle, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(17, line, ("man_made", "pier")), FeatureBatch.H2aTransportCivil, FeatureModelKind.PierOrQuay, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(18, line, ("highway", "residential")), FeatureBatch.H2aTransportCivil, FeatureModelKind.RoadWayHandledByRoadMesh, FeatureRepresentationKind.ReusedExistingMesh),

                // H2b — Utilities & Street Furniture
                (MakeNode(101, ("power", "pole")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPole, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(102, ("power", "tower")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTower, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(103, line, ("power", "line")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerLine, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(104, line, ("power", "minor_line")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerCableOrMinor, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(105, ("power", "portal")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerPortal, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(106, poly, ("power", "substation")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerSubstation, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(107, ("power", "transformer")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.PowerTransformer, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(108, ("highway", "street_lamp")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetLamp, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(109, ("man_made", "street_cabinet")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StreetCabinet, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(110, ("highway", "traffic_signals")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSignal, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(111, ("traffic_sign", "maxspeed")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficSign, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(112, ("amenity", "bench")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Bench, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(113, ("amenity", "waste_basket")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.WasteBasket, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(114, ("emergency", "fire_hydrant")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.FireHydrant, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(115, ("man_made", "surveillance")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SurveillanceCamera, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(116, ("man_made", "mast")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.UtilityMastOrAntenna, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(117, ("man_made", "storage_tank")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.StorageTankOrChimney, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(118, line, ("barrier", "fence")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierFence, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(119, line, ("barrier", "wall")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierWall, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(120, ("barrier", "gate")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierGate, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(121, ("barrier", "lift_gate")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierLiftGate, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(122, ("barrier", "bollard")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierBollard, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(123, line, ("barrier", "kerb")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierKerb, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(124, line, ("barrier", "hedge")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierHedge, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(125, line, ("barrier", "guard_rail")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.BarrierJerseyOrGuardRail, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(126, line, ("barrier", "retaining_wall")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.RetainingWall, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(127, ("amenity", "charging_station")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.ChargingPoint, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(128, ("man_made", "flagpole")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.Flagpole, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(129, ("entrance", "main")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.EntranceMarker, FeatureRepresentationKind.AttachedToParent),
                (MakeNode(130, ("highway", "mirror")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.TrafficMirror, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(131, ("highway", "speed_camera")), FeatureBatch.H2bUtilitiesStreetFurniture, FeatureModelKind.SpeedCamera, FeatureRepresentationKind.DedicatedMesh),

                // H2c — Buildings, Services & Public Spaces
                (MakeWay(201, poly, ("building", "yes")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingHandledByBuildingMesh, FeatureRepresentationKind.ReusedExistingMesh),
                (MakeWay(202, poly, ("building:part", "yes")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.BuildingPartVolume, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(203, ("shop", "cafe")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AttachedPoiSign, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(204, ("amenity", "kiosk")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.StandaloneKioskOrShelter, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(205, poly, ("leisure", "pitch")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SportsPitchSurface, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(206, poly, ("leisure", "playground")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.PlaygroundZone, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(207, poly, ("leisure", "swimming_pool")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SwimmingPool, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(208, poly, ("leisure", "stadium")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.GrandstandOrStadium, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(209, ("historic", "arch")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.CeremonialGateOrArch, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(210, ("historic", "monument")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.HistoricMonument, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(211, ("advertising", "billboard")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.AdvertisingBoard, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(212, ("power", "solar")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.SolarOrWorksFacility, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(213, poly, ("amenity", "parking")), FeatureBatch.H2cBuildingsServicesPublic, FeatureModelKind.ParkingSurface, FeatureRepresentationKind.DedicatedMesh),

                // H2d — Nature & Remaining
                (MakeWay(301, poly, ("natural", "water")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterSurfaceHandledByWaterMesh, FeatureRepresentationKind.ReusedExistingMesh),
                (MakeWay(302, line, ("waterway", "drain")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayChannel, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(303, line, ("waterway", "dam")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterwayEmbankmentOrDam, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(304, ("natural", "tree")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeSingle, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(305, line, ("natural", "tree_row")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.TreeRow, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(306, ("natural", "scrub")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.ShrubCluster, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(307, poly, ("natural", "wood")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WoodlandCanopyArea, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(308, poly, ("landuse", "grass")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.GrassOrFarmlandArea, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(309, poly, ("natural", "wetland")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WetlandOrSandOrMudArea, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(310, ("natural", "rock")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.RockOrPeakOrSaddle, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(311, ("man_made", "water_well")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.WaterWellOrTap, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(312, poly, ("golf", "green")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.GolfFeature, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(313, poly, ("landuse", "cemetery")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.CemeteryGround, FeatureRepresentationKind.DedicatedMesh),
                (MakeWay(314, poly, ("landuse", "construction")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.ConstructionSite, FeatureRepresentationKind.DedicatedMesh),
                (MakeNode(315, ("aeroway", "helipad")), FeatureBatch.H2dNatureRemaining, FeatureModelKind.HelipadOrApron, FeatureRepresentationKind.DedicatedMesh),
            };

            foreach (var c in cases)
            {
                ClassifiedFeature classified = FeatureClassification.Classify(c.rec);
                Assert.AreEqual(c.batch, classified.Batch, $"Batch mismatch for OSM {c.rec.OsmId}");
                Assert.AreEqual(c.kind, classified.ModelKind, $"Kind mismatch for OSM {c.rec.OsmId}");
                Assert.AreEqual(c.rep, classified.RepresentationKind, $"Representation mismatch for OSM {c.rec.OsmId}");
                Assert.AreNotEqual(FeatureModelKind.UnknownTechnical, classified.ModelKind,
                    $"Physical class {c.rec.OsmId} must not fall back to UnknownTechnical");
            }
        }

        [Test]
        public void DistinctPairs_GenerateValidDistinctNonEmpty3DMeshes()
        {
            var line = new[] { new Vector3(0, 0, 0), new Vector3(24, 0, 0), new Vector3(48, 0, 0) };
            var pairs = new (LosslessOsmFeatureRecord a, LosslessOsmFeatureRecord b, string name)[]
            {
                (MakeNode(10, ("highway", "bus_stop")), MakeNode(11, ("highway", "bus_stop"), ("shelter", "yes")), "BusStopPole_vs_BusShelter"),
                (MakeNode(20, ("power", "pole")), MakeNode(21, ("power", "tower")), "PowerPole_vs_PowerTower"),
                (MakeWay(30, line, ("power", "line")), MakeNode(31, ("power", "tower")), "PowerLine_vs_PowerTower"),
                (MakeWay(40, line, ("highway", "primary"), ("bridge", "yes")), MakeWay(41, line, ("highway", "primary"), ("tunnel", "yes")), "Bridge_vs_Tunnel"),
                (MakeWay(50, line, ("railway", "rail")), MakeWay(51, line, ("railway", "platform")), "Railway_vs_Platform"),
                (MakeNode(60, ("shop", "bakery")), MakeNode(61, ("highway", "street_lamp")), "AttachedPoiSign_vs_StreetLamp"),
                (MakeNode(70, ("natural", "tree")), MakeWay(71, line, ("natural", "tree_row")), "TreeSingle_vs_TreeRow"),
            };

            foreach (var p in pairs)
            {
                var setA = new ChunkBlueprintSet { IsLod0 = true };
                var setB = new ChunkBlueprintSet { IsLod0 = true };

                FeatureMeshBuilder.BuildChunkFeatures(AsyncChunkBlueprintBuilder.ClassifyRawFeatures(new[] { p.a }), setA, isLod0: true);
                FeatureMeshBuilder.BuildChunkFeatures(AsyncChunkBlueprintBuilder.ClassifyRawFeatures(new[] { p.b }), setB, isLod0: true);
                setA.ComputeMetrics();
                setB.ComputeMetrics();

                Assert.Greater(setA.FeatureMeshes.Count, 0, $"{p.name}: A produced no meshes");
                Assert.Greater(setB.FeatureMeshes.Count, 0, $"{p.name}: B produced no meshes");
                foreach (var kv in setA.FeatureMeshes) AssertBlueprintValid(kv.Value, $"{p.name}:A:{kv.Key}");
                foreach (var kv in setB.FeatureMeshes) AssertBlueprintValid(kv.Value, $"{p.name}:B:{kv.Key}");

                Assert.AreNotEqual(
                    setA.TotalTriangleCount,
                    setB.TotalTriangleCount,
                    $"{p.name}: expected distinct triangle counts for distinct 3D models");
            }
        }

        [Test]
        public void ExplicitOsmDimensions_OverrideDefaultsAndSetFlags()
        {
            var records = new[]
            {
                MakeNode(501, ("power", "tower"), ("height", "12 m"), ("width", "6.5")),
                MakeWay(502,
                    new[] { new Vector3(0, 0, 0), new Vector3(8, 0, 0), new Vector3(8, 0, 8), new Vector3(0, 0, 8), new Vector3(0, 0, 0) },
                    ("building:part", "yes"), ("building:levels", "4"))
            };

            var reqs = AsyncChunkBlueprintBuilder.ClassifyRawFeatures(records);
            Assert.IsTrue(reqs[0].HeightIsExplicit);
            Assert.AreEqual(12.0f, reqs[0].ExplicitHeightMeters, 1e-4f);
            Assert.IsTrue(reqs[0].WidthIsExplicit);
            Assert.AreEqual(6.5f, reqs[0].ExplicitWidthMeters, 1e-4f);

            Assert.IsTrue(reqs[1].LevelsAreExplicit);
            Assert.AreEqual(4.0f, reqs[1].ExplicitLevels, 1e-4f);

            var r0 = reqs[0];
            var resolved0 = FeatureModelRules.ResolveDimensions(in r0);
            Assert.IsTrue(resolved0.UsedExplicitHeight);
            Assert.IsTrue(resolved0.UsedExplicitWidth);
            Assert.AreEqual(12.0f, resolved0.Height, 1e-4f);
            Assert.AreEqual(6.5f, resolved0.Width, 1e-4f);

            var r1 = reqs[1];
            var resolved1 = FeatureModelRules.ResolveDimensions(in r1);
            Assert.IsTrue(resolved1.UsedExplicitHeight);
            Assert.AreEqual(4.0f * FeatureModelRules.DefaultMetersPerLevel, resolved1.Height, 1e-4f);

            var set = new ChunkBlueprintSet { IsLod0 = true };
            FeatureMeshBuilder.BuildChunkFeatures(reqs, set, isLod0: true);
            Assert.AreEqual(2, set.FeatureTraces.Count);
            Assert.IsTrue(set.FeatureTraces[0].UsedExplicitHeight);
            Assert.IsTrue(set.FeatureTraces[0].UsedExplicitWidth);
            Assert.IsTrue(set.FeatureTraces[1].UsedExplicitHeight);
            Assert.IsFalse(set.FeatureTraces[1].UsedExplicitWidth);
        }

        [Test]
        public void TechnicalAndUnknownFeatures_LandInTechnicalLayer_ZeroSilentDrops()
        {
            var records = new[]
            {
                MakeRelation(901, ("type", "route"), ("route", "bus")),
                MakeRelation(902, ("boundary", "administrative"), ("admin_level", "6")),
                MakeRelation(903, ("type", "restriction"), ("restriction", "no_left_turn")),
                MakeNode(904, ("noexit", "yes")),
                MakeNode(905, ("weird_experimental", "foo")),
                MakeNode(906) // untagged vertex node -> SkippedNonFeature, still 100% traced
            };

            FeatureCoverageReport report = FeatureCoverageAudit.AuditRawFeatures(records);
            Assert.AreEqual(6, report.TotalFeatures);
            Assert.AreEqual(0, report.SilentlyDroppedCount);
            Assert.AreEqual(100.0, report.TraceabilityCoveragePercent, 1e-6);
            Assert.AreEqual(5, report.TechnicalLayerCount);
            Assert.AreEqual(1, report.UnrecognizedTechnicalCount);
            Assert.AreEqual(1, report.SkippedNonFeatureCount);
            Assert.AreEqual(1, report.UnknownSamples.Count);
            Assert.AreEqual(905UL, report.UnknownSamples[0].OsmId);
            StringAssert.Contains("weird_experimental", report.UnknownSamples[0].Reason);

            string tempPath = Path.Combine(Path.GetTempPath(), $"feature-coverage-test-{Guid.NewGuid():N}.json");
            try
            {
                FeatureCoverageAudit.WriteReportJson(report, tempPath);
                Assert.IsTrue(File.Exists(tempPath));
                string json = File.ReadAllText(tempPath);
                StringAssert.Contains("\"SilentlyDroppedCount\": 0", json);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        [Test]
        public void Uploader_UploadsFeaturesAndHiddenTechnicalLayer_DisposesWithoutDestroyingCatalogMaterials()
        {
            var catalog = ScriptableObject.CreateInstance<HanoiFeatureCatalog>();
            Material customRed = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard")) { name = "PersistentTestRed" };
            catalog.CategoryMaterials.Add(new HanoiFeatureCatalog.CategoryMaterialEntry
            {
                Category = FeatureVisualCategory.SignalRed,
                Material = customRed
            });
            catalog.RebuildLookup();

            var rawFeatures = new[]
            {
                MakeNode(701, ("highway", "bus_stop"), ("shelter", "yes")),
                MakeNode(702, ("emergency", "fire_hydrant")),
                MakeNode(703, ("weird_experimental", "bar"))
            };

            var payload = new ChunkPayload(
                new ChunkCoord(0, 0),
                new ChunkBounds2D(0, 128, 0, 128),
                new RoadNetworkData(),
                rawFeatures: rawFeatures);

            var reqs = AsyncChunkBlueprintBuilder.ClassifyRawFeatures(rawFeatures);
            var set = new ChunkBlueprintSet { IsLod0 = true };
            FeatureMeshBuilder.BuildChunkFeatures(reqs, set, isLod0: true);
            set.ComputeMetrics();

            var artifact = new ChunkBuildArtifact(payload, ChunkLodLevel.Lod0, set);
            var providers = new ChunkMaterialProviders
            {
                Features = catalog,
                ShowTechnicalOverlay = false
            };

            var job = new ChunkUploadJob(artifact, null, providers);
            ChunkGeometryInstance instance = job.CompleteAll();

            try
            {
                Assert.IsNotNull(instance.Root);
                Transform featuresFolder = instance.Root.transform.Find("Features");
                Transform techFolder = instance.Root.transform.Find("TechnicalLayer");
                Assert.IsNotNull(featuresFolder, "Expected Features child folder");
                Assert.IsNotNull(techFolder, "Expected TechnicalLayer child folder");
                Assert.IsFalse(techFolder.gameObject.activeSelf, "TechnicalLayer must default to inactive");
                Assert.Greater(instance.OwnedMeshCount, 0);
            }
            finally
            {
                instance.Dispose();
                job.Dispose();
            }

            Assert.IsTrue(customRed != null, "Shared catalog material must NOT be destroyed when chunk disposes");
            UnityEngine.Object.DestroyImmediate(customRed);
            UnityEngine.Object.DestroyImmediate(catalog);
        }

        [Test]
        public void DeterministicVariation_ProducesBitForBitIdenticalMeshesAcrossRuns()
        {
            var records = new[]
            {
                MakeNode(888001, ("natural", "tree")),
                MakeNode(888002, ("power", "pole")),
                MakeNode(888003, ("man_made", "storage_tank"))
            };

            var reqs1 = AsyncChunkBlueprintBuilder.ClassifyRawFeatures(records);
            var reqs2 = AsyncChunkBlueprintBuilder.ClassifyRawFeatures(records);

            var set1 = new ChunkBlueprintSet { IsLod0 = true };
            var set2 = new ChunkBlueprintSet { IsLod0 = true };

            FeatureMeshBuilder.BuildChunkFeatures(reqs1, set1, isLod0: true);
            FeatureMeshBuilder.BuildChunkFeatures(reqs2, set2, isLod0: true);

            CollectionAssert.AreEquivalent(set1.FeatureMeshes.Keys, set2.FeatureMeshes.Keys);
            foreach (var key in set1.FeatureMeshes.Keys)
            {
                var bp1 = set1.FeatureMeshes[key];
                var bp2 = set2.FeatureMeshes[key];
                CollectionAssert.AreEqual(bp1.Vertices, bp2.Vertices, $"Vertices diverged for {key}");
                CollectionAssert.AreEqual(bp1.Normals, bp2.Normals, $"Normals diverged for {key}");
                CollectionAssert.AreEqual(bp1.SubmeshTriangles[0], bp2.SubmeshTriangles[0], $"Triangles diverged for {key}");
            }
        }
    }
}
