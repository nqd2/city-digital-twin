using System.Collections.Generic;
using NUnit.Framework;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Materials;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using Unity.Collections;
using UnityEngine;

namespace Project.Tests.EditMode
{
    [TestFixture]
    public class V6GeometryFixesTests
    {
        [Test]
        public void DisjointOsmWays_DoNotBridgeSidewalkAcrossEmptyGap()
        {
            // Mirrors BUG-03: 4.87 m bare-ground gap between two disjoint OSM ways with no shared junction.
            var segA = new CanonicalRoadSegment
            {
                SegmentId = 1001,
                OsmWayId = 1001,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(-30f, 0f, 0f), new Vector3(-2.45f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 1, 2 },
                Length = 27.55f
            };
            var segB = new CanonicalRoadSegment
            {
                SegmentId = 1002,
                OsmWayId = 1002,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(2.45f, 0f, 0f), new Vector3(30f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 3, 4 },
                Length = 27.55f
            };

            var data = new RoadNetworkData
            {
                Segments = new List<CanonicalRoadSegment> { segA, segB },
                Junctions = new List<CanonicalJunction>()
            };

            SidewalkMeshSet sw = SidewalkMeshBuilder.Build(data);
            Assert.IsFalse(sw.Sidewalk.IsEmpty, "Each road segment should still keep its own sidewalks.");

            // No sidewalk vertex should bridge across the bare-ground gap (x in [-2.0, +2.0]).
            foreach (var v in sw.Sidewalk.Vertices)
            {
                Assert.IsFalse(v.x > -2.0f && v.x < 2.0f,
                    $"Sidewalk unexpectedly bridged across disjoint OSM gap at x={v.x:F2}");
            }
        }

        [Test]
        public void TwoArmElbowJunction_FillsOuterCornerMiterApex()
        {
            // Mirrors BUG-04: 2-arm 90 deg elbow at origin.
            var segA = new CanonicalRoadSegment
            {
                SegmentId = 2001,
                OsmWayId = 2001,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(-20f, 0f, 0f), new Vector3(0f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 10, 11 },
                Length = 20f
            };
            var segB = new CanonicalRoadSegment
            {
                SegmentId = 2002,
                OsmWayId = 2002,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.0f,
                ForwardWidth = 2.0f,
                BackwardWidth = 2.0f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 20f) },
                OsmNodeIds = new ulong[] { 11, 12 },
                Length = 20f
            };
            var junc = new CanonicalJunction
            {
                JunctionId = 11,
                Position = Vector3.zero,
                ConnectedSegmentIds = new List<long> { 2001, 2002 }
            };
            var data = new RoadNetworkData
            {
                Segments = new List<CanonicalRoadSegment> { segA, segB },
                Junctions = new List<CanonicalJunction> { junc }
            };

            var surfaces = JunctionSurfaceBuilder.BuildJunctionSurfaces(junc, data, 5.0f);
            Assert.AreEqual(1, surfaces.Count);
            var bp = surfaces[0].Blueprint;
            Assert.IsFalse(bp.IsEmpty);

            // Outer corner miter apex should sit near (+2.0, 0, -2.3).
            bool foundOuterMiter = false;
            foreach (var v in bp.Vertices)
            {
                if (v.x > 1.9f && v.z < -2.2f)
                {
                    foundOuterMiter = true;
                    break;
                }
            }
            Assert.IsTrue(foundOuterMiter, "2-arm 90 deg elbow should include the outer corner miter vertex.");
        }

        [Test]
        public void ChunkGenerator_CapsTrueDeadEnd_ButNotChunkBorder()
        {
            var seg = new CanonicalRoadSegment
            {
                SegmentId = 3001,
                OsmWayId = 3001,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(20f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 100, 101 },
                Length = 20f
            };
            var neighbor = new CanonicalRoadSegment
            {
                SegmentId = 3002,
                OsmWayId = 3002,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(20f, 0f, 0f), new Vector3(40f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 101, 102 },
                Length = 20f
            };

            var owned = new RoadNetworkData { Segments = new List<CanonicalRoadSegment> { seg } };
            var halo = new RoadNetworkData { Segments = new List<CanonicalRoadSegment> { seg, neighbor } };

            ChunkBlueprintSet set = ChunkMeshBlueprintGenerator.BuildLod0(owned, halo, -50f, 50f, -50f, 50f);
            Assert.IsTrue(set.JunctionSurfaces.Count > 0, "True dead-end at x=0 should emit a cap surface.");

            var cap = set.JunctionSurfaces[0];
            bool hasStartCap = false;
            bool hasBorderCap = false;
            foreach (var v in cap.Vertices)
            {
                if (v.x < -0.1f) hasStartCap = true;
                if (v.x > 20.1f) hasBorderCap = true;
            }
            Assert.IsTrue(hasStartCap, "True dead-end at x=0 must receive an outward end cap.");
            Assert.IsFalse(hasBorderCap, "Shared chunk-border node at x=20 must NOT receive a dead-end cap.");
        }

        [Test]
        public void RoadMarkingBuilder_PreservesMidBlockContinuityAndSingleYellowWidth()
        {
            var seg = new CanonicalRoadSegment
            {
                SegmentId = 4001,
                OsmWayId = 4001,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(12f, 0f, 0f) },
                Length = 12f
            };

            var yellow = new MeshBlueprint("Yellow");
            var white = new MeshBlueprint("White");
            var edge = new MeshBlueprint("Edge");
            RoadMarkingBuilder.EmitSegmentBoundaryMarkings(
                seg, new List<Vector3>(seg.Polyline), 0f, yellow, white, edge,
                trimStart: false, trimEnd: false, highVisibilityWidths: true);

            Assert.IsFalse(yellow.IsEmpty);
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (var v in yellow.Vertices)
            {
                minX = Mathf.Min(minX, v.x);
                maxX = Mathf.Max(maxX, v.x);
                minZ = Mathf.Min(minZ, v.z);
                maxZ = Mathf.Max(maxZ, v.z);
            }
            Assert.AreEqual(0f, minX, 0.01f, "Untrimmed start should reach node x=0.");
            Assert.AreEqual(12f, maxX, 0.01f, "Untrimmed end should reach node x=12.");
            Assert.AreEqual(0.20f, maxZ - minZ, 0.01f, "Single yellow centerline should be widened to 0.20m.");
        }

        [Test]
        public void MotorcarDestinationServiceWay_InfersSharedNarrowAlleyWithoutCarBan()
        {
            const string xml = @"<osm version='0.6'>
                <node id='1' lat='21.0' lon='105.807'/>
                <node id='2' lat='21.0' lon='105.808'/>
                <way id='889148391'>
                    <nd ref='1'/><nd ref='2'/>
                    <tag k='highway' v='service'/>
                    <tag k='motorcar' v='destination'/>
                    <tag k='motorcycle' v='yes'/>
                </way>
            </osm>";
            var request = new GeoAreaRequest(21.0, 105.8075, 400f, false, false, RoadWidthProfile.ProfileIdVietnamRealistic);
            var data = new OsmToRoadNetworkParser().Parse(xml, request);
            var seg = data.Segments[0];

            Assert.AreEqual(ServiceAlleyKind.Shared, seg.AlleyKind);
            Assert.IsTrue(seg.IsNarrowAlley);
            Assert.AreEqual(2.8f, seg.TotalWidth, 0.001f);
            using (var graph = TrafficGraphBuilder.Build(new OsmRoadNetworkMapAdapter(data), Allocator.Temp))
            {
                foreach (LaneData lane in graph.Lanes)
                {
                    Assert.AreEqual(VehicleTypeMask.Motorbike | VehicleTypeMask.Car, (VehicleTypeMask)lane.AllowedVehicleMask);
                }
            }
        }

        [Test]
        public void ElevatedBuildingMinHeight_LiftsLod0Lod1AndSkipsGroundSidewalkObstacle()
        {
            const string xml = @"<osm version='0.6'>
                <node id='1' lat='21.0' lon='105.807'/>
                <node id='2' lat='21.0' lon='105.808'/>
                <node id='3' lat='21.0005' lon='105.808'/>
                <node id='4' lat='21.0005' lon='105.807'/>
                <way id='512285539'>
                    <nd ref='1'/><nd ref='2'/><nd ref='3'/><nd ref='4'/><nd ref='1'/>
                    <tag k='building' v='transportation'/>
                    <tag k='layer' v='2'/>
                    <tag k='min_height' v='8'/>
                    <tag k='height' v='22.5'/>
                    <tag k='name' v='Ga Thuong Dinh'/>
                </way>
            </osm>";
            var request = new GeoAreaRequest(21.00025, 105.8075, 400f, true, false, RoadWidthProfile.ProfileIdVietnamRealistic);
            var data = new OsmToRoadNetworkParser().Parse(xml, request);
            Assert.AreEqual(1, data.Buildings.Count);
            var b = data.Buildings[0];
            Assert.AreEqual(8.0f, b.MinHeight, 0.01f);
            Assert.AreEqual(22.5f, b.Height, 0.01f);

            var lod1 = Lod1BuildingProxyBuilder.BuildBatchedProxy(new[] { b });
            Assert.IsFalse(lod1.IsEmpty);
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var v in lod1.Vertices)
            {
                minY = Mathf.Min(minY, v.y);
                maxY = Mathf.Max(maxY, v.y);
            }
            Assert.AreEqual(8.0f, minY, 0.01f, "LOD1 elevated building base must start at min_height=8m.");
            Assert.AreEqual(22.5f, maxY, 0.01f, "LOD1 elevated building roof must stay at height=22.5m.");

            var lod0 = BuildingExtrusionBuilder.BuildLegacySolidBlueprint(b, "ElevTest", twoSidedWalls: false);
            Assert.IsFalse(lod0.IsEmpty);
            float lod0MinY = float.MaxValue;
            foreach (var v in lod0.Vertices) lod0MinY = Mathf.Min(lod0MinY, v.y);
            Assert.AreEqual(8.0f, lod0MinY, 0.01f, "LOD0 elevated building base must start at min_height=8m.");

            var obstacles = SidewalkLayoutSolver.BuildBuildingObstacles(data, null);
            Assert.AreEqual(0, obstacles.Count, "Elevated buildings with min_height >= 2.5m should not block ground sidewalks.");
        }

        [Test]
        public void BuildingRoadClearanceClipper_TrimsOverlappingLBuildingOffBothRoads()
        {
            // Mirrors Building 947549840 encroaching south onto a 4.6m service road and east onto a 12.0m road.
            var lBuilding = new CanonicalBuilding
            {
                OsmWayId = 947549840,
                Height = 10.5f,
                FootprintLocal = new[]
                {
                    new Vector3(-20f, 0f, 1.0f),   // encroaches 1.3m past south road north edge (z = 2.3)
                    new Vector3(0.6f, 0f, 1.0f),   // also encroaches 0.6m past east road west edge (x = 0.0)
                    new Vector3(0.6f, 0f, 18.0f),
                    new Vector3(-10f, 0f, 18.0f),
                    new Vector3(-10f, 0f, 10.0f),
                    new Vector3(-20f, 0f, 10.0f)
                }
            };
            var southRoad = new CanonicalRoadSegment
            {
                SegmentId = 709379649,
                RoadClass = RoadClass.Service,
                Layer = 0,
                TotalWidth = 4.6f,
                Polyline = new[] { new Vector3(-30f, 0f, 0f), new Vector3(10f, 0f, 0f) }
            };
            var eastRoad = new CanonicalRoadSegment
            {
                SegmentId = 599634399,
                RoadClass = RoadClass.Tertiary,
                Layer = 0,
                TotalWidth = 12.0f,
                Polyline = new[] { new Vector3(6.0f, 0f, -10f), new Vector3(6.0f, 0f, 30f) }
            };

            Vector3[] clipped = BuildingRoadClearanceClipper.ClipAgainstRoads(
                lBuilding, lBuilding.FootprintLocal, new[] { southRoad, eastRoad }, out bool wasClipped);

            Assert.IsTrue(wasClipped, "L-shaped building encroaching onto both roads must be clipped.");
            Assert.GreaterOrEqual(clipped.Length, 3);
            float southMargin = BuildingRoadClearanceClipper.GetPreferredSidewalkMargin(southRoad);
            float eastMargin = BuildingRoadClearanceClipper.GetPreferredSidewalkMargin(eastRoad);
            foreach (var v in clipped)
            {
                Assert.GreaterOrEqual(v.z, 2.3f + southMargin - 0.02f,
                    $"Building vertex z={v.z:F2} must clear south road sidewalk setback.");
                Assert.LessOrEqual(v.x, 0.0f - eastMargin + 0.02f,
                    $"Building vertex x={v.x:F2} must clear east road sidewalk setback.");
            }
        }

        [Test]
        public void BuildingRoadClearanceClipper_FallsBackToAsphaltClearanceForNarrowBuilding()
        {
            // Small narrow house: full 1.27m sidewalk setback would chop >45% of its area,
            // so the two-tier clipper must fall back to 0.25m asphalt-only clearance.
            var smallHouse = new CanonicalBuilding
            {
                OsmWayId = 999001,
                Height = 7f,
                FootprintLocal = new[]
                {
                    new Vector3(0f, 0f, 1.8f),
                    new Vector3(5f, 0f, 1.8f),
                    new Vector3(5f, 0f, 4.3f),
                    new Vector3(0f, 0f, 4.3f)
                }
            };
            var serviceRoad = new CanonicalRoadSegment
            {
                SegmentId = 999002,
                RoadClass = RoadClass.Service,
                Layer = 0,
                TotalWidth = 4.6f,
                Polyline = new[] { new Vector3(-10f, 0f, 0f), new Vector3(15f, 0f, 0f) }
            };

            Vector3[] clipped = BuildingRoadClearanceClipper.ClipAgainstRoads(
                smallHouse, smallHouse.FootprintLocal, new[] { serviceRoad }, out bool wasClipped);

            Assert.IsTrue(wasClipped, "Narrow building should fall back to asphalt clearance.");
            foreach (var v in clipped)
            {
                Assert.GreaterOrEqual(v.z, 2.3f + BuildingRoadClearanceClipper.DefaultClearanceMarginMeters - 0.02f,
                    $"Fallback vertex z={v.z:F2} must clear asphalt edge.");
            }
        }

        [Test]
        public void BuildingRoadClearanceClipper_SkipsElevatedBuilding()
        {
            var elevated = new CanonicalBuilding
            {
                OsmWayId = 512285539,
                Height = 22.5f,
                MinHeight = 8.0f,
                FootprintLocal = new[]
                {
                    new Vector3(-10f, 0f, -5f),
                    new Vector3(10f, 0f, -5f),
                    new Vector3(10f, 0f, 5f),
                    new Vector3(-10f, 0f, 5f)
                }
            };
            var roadUnder = new CanonicalRoadSegment
            {
                SegmentId = 106053500,
                RoadClass = RoadClass.Primary,
                Layer = 0,
                TotalWidth = 17.5f,
                Polyline = new[] { new Vector3(-30f, 0f, 0f), new Vector3(30f, 0f, 0f) }
            };

            Vector3[] result = BuildingRoadClearanceClipper.ClipAgainstRoads(
                elevated, elevated.FootprintLocal, new[] { roadUnder }, out bool wasClipped);

            Assert.IsFalse(wasClipped, "Elevated structures with min_height >= 2.5m must not be clipped.");
            Assert.AreSame(elevated.FootprintLocal, result);
        }

        [Test]
        public void TaperAlignedAdapter_WarpsLaneCenterlineAndTurnCurveSmoothly()
        {
            // Mirrors F137: 10.5m (3-lane oneway) widening into 17.5m (5-lane oneway) along +X at x=0.
            var narrowSeg = new CanonicalRoadSegment
            {
                SegmentId = 7001,
                OsmWayId = 7001,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = 3,
                TotalLaneCount = 3,
                TotalWidth = 10.5f,
                ForwardWidth = 10.5f,
                SpeedLimitMps = 13.9f,
                Layer = 0,
                Polyline = new[] { new Vector3(-40f, 0f, 0f), new Vector3(0f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 10, 11 },
                Length = 40f
            };
            var wideSeg = new CanonicalRoadSegment
            {
                SegmentId = 7002,
                OsmWayId = 7002,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = 5,
                TotalLaneCount = 5,
                TotalWidth = 17.5f,
                ForwardWidth = 17.5f,
                SpeedLimitMps = 13.9f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(45f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 11, 12 },
                Length = 45f
            };

            // Cross(Up, +X) = -Z (right). So leftmost lane 0 sits at +Z, rightmost lane sits at -Z.
            var narrowLane0 = new CanonicalLane
            {
                LaneId = "7001_fwd_0",
                ParentSegmentId = 7001,
                OsmWayId = 7001,
                RelativeLaneIndex = 0,
                TravelDirection = +1,
                Width = 3.5f,
                SpeedLimitMps = 13.9f,
                Centerline = new[] { new Vector3(-40f, 0f, 3.5f), new Vector3(0f, 0f, 3.5f) },
                Length = 40f,
                SuccessorLaneIds = new List<string> { "7002_fwd_0" }
            };
            var wideLane0 = new CanonicalLane
            {
                LaneId = "7002_fwd_0",
                ParentSegmentId = 7002,
                OsmWayId = 7002,
                RelativeLaneIndex = 0,
                TravelDirection = +1,
                Width = 3.5f,
                SpeedLimitMps = 13.9f,
                Centerline = new[] { new Vector3(0f, 0f, 7.0f), new Vector3(45f, 0f, 7.0f) },
                Length = 45f,
                PredecessorLaneIds = new List<string> { "7001_fwd_0" }
            };
            var junc = new CanonicalJunction
            {
                JunctionId = 11,
                OsmNodeId = 11,
                Position = Vector3.zero,
                Layer = 0,
                ConnectedSegmentIds = new List<long> { 7001, 7002 },
                IncomingLaneIds = new List<string> { "7001_fwd_0" },
                OutgoingLaneIds = new List<string> { "7002_fwd_0" },
                TurnConnections = new List<LaneTurnConnection>
                {
                    new LaneTurnConnection
                    {
                        ConnectionId = "7001_fwd_0->7002_fwd_0",
                        FromLaneId = "7001_fwd_0",
                        ToLaneId = "7002_fwd_0",
                        TurnType = TurnDirection.Straight,
                        CurveGeometry = new[] { new Vector3(0f, 0f, 3.5f), new Vector3(0f, 0f, 7.0f) }
                    }
                }
            };

            var data = new RoadNetworkData
            {
                Segments = new List<CanonicalRoadSegment> { narrowSeg, wideSeg },
                Lanes = new List<CanonicalLane> { narrowLane0, wideLane0 },
                Junctions = new List<CanonicalJunction> { junc }
            };

            // 1. Default applyWidthTaper=false preserves untapered legacy geometry verbatim
            var legacyDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(data);
            var legacyWide = legacyDesc.Lanes.Find(l => l.LaneId == "7002_fwd_0");
            Assert.AreEqual(7.0f, legacyWide.EntryPosition.z, 0.01f, "Legacy mode must keep untapered entry offset.");

            // 2. applyWidthTaper=true warps entry inside narrow 5.25m half-width (4.20m) and fans out smoothly to 7.0m
            var taperedDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(data, applyWidthTaper: true);
            var taperedWide = taperedDesc.Lanes.Find(l => l.LaneId == "7002_fwd_0");
            Assert.Greater(taperedWide.CenterlinePoints.Count, 5, "Tapered lane must be densified for smooth S-curve.");
            Assert.AreEqual(4.20f, taperedWide.EntryPosition.z, 0.05f, "Tapered entry must sit inside narrow 5.25m half-width.");
            Assert.AreEqual(7.00f, taperedWide.ExitPosition.z, 0.05f, "Tapered exit must reach full 7.0m offset.");
            Assert.Less(Mathf.Abs(taperedWide.EntryPosition.z - 3.5f), 0.75f, "Lateral jump at taper mouth must stay compact.");

            var conn = taperedDesc.Junctions[0].TurnConnections[0];
            Assert.GreaterOrEqual(conn.CurvePoints.Count, 7);
            Assert.AreEqual(taperedWide.EntryPosition.z, conn.CurvePoints[conn.CurvePoints.Count - 1].z, 0.05f);
        }

        [Test]
        public void RoadNetworkPartitionSource_SpatialHaloHidesMultiHopStubIntrusion()
        {
            // Mirrors F296: 17.5m arterial in chunk (0,0), 1.08m stub across z=0, alley running into chunk (0,-1).
            var arterial = new CanonicalRoadSegment
            {
                SegmentId = 8001,
                OsmWayId = 8001,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = 5,
                TotalLaneCount = 5,
                TotalWidth = 17.5f,
                ForwardWidth = 17.5f,
                Layer = 0,
                Polyline = new[] { new Vector3(-40f, 0f, 2.0f), new Vector3(40f, 0f, 2.0f) },
                OsmNodeIds = new ulong[] { 100, 101 },
                Length = 80f
            };
            var shortStub = new CanonicalRoadSegment
            {
                SegmentId = 8002,
                OsmWayId = 8002,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 2.0f), new Vector3(0f, 0f, 0.9f) },
                OsmNodeIds = new ulong[] { 102, 103 },
                Length = 1.1f
            };
            var alleyInSouthChunk = new CanonicalRoadSegment
            {
                SegmentId = 8003,
                OsmWayId = 8003,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0.9f), new Vector3(0f, 0f, -35f) },
                OsmNodeIds = new ulong[] { 103, 104 },
                Length = 35.9f
            };

            var data = new RoadNetworkData
            {
                Segments = new List<CanonicalRoadSegment> { arterial, shortStub, alleyInSouthChunk },
                Junctions = new List<CanonicalJunction>
                {
                    new CanonicalJunction { JunctionId = 102, OsmNodeId = 102, Position = new Vector3(0f, 0f, 2.0f), ConnectedSegmentIds = new List<long> { 8001, 8002 } },
                    new CanonicalJunction { JunctionId = 103, OsmNodeId = 103, Position = new Vector3(0f, 0f, 0.9f), ConnectedSegmentIds = new List<long> { 8002, 8003 } }
                }
            };

            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(data, grid);
            var southCoord = grid.WorldToChunk(new Vector3(0f, 0f, -17f));
            Assert.IsTrue(source.TryGetImmediatePayload(southCoord, out var southPayload));

            bool haloHasArterial = false;
            foreach (var h in southPayload.BoundaryHaloSegments)
            {
                if (h.SegmentId == 8001) { haloHasArterial = true; break; }
            }
            Assert.IsTrue(haloHasArterial, "24m spatial halo must supply the nearby 17.5m arterial across chunk border.");

            var haloContext = southPayload.BuildHaloContextNetwork();
            SidewalkMeshSet sw = SidewalkMeshBuilder.Build(haloContext, ownedSegments: southPayload.OwnedNetwork.Segments);
            Assert.IsFalse(sw.Sidewalk.IsEmpty);
            // Arterial spans z in [2.0 - 8.75, 2.0 + 8.75] = [-6.75, +10.75]; no alley sidewalk vertex may intrude past z = -6.5.
            foreach (var v in sw.Sidewalk.Vertices)
            {
                Assert.LessOrEqual(v.z, -6.5f, $"Alley sidewalk intruded into arterial carriageway at z={v.z:F2}.");
            }
        }

        [Test]
        public void ChunkGenerator_SuppressesMarkingsOnSubsumedShortStub()
        {
            var arterial = new CanonicalRoadSegment
            {
                SegmentId = 8101,
                OsmWayId = 8101,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = 5,
                TotalLaneCount = 5,
                TotalWidth = 17.5f,
                ForwardWidth = 17.5f,
                Layer = 0,
                Polyline = new[] { new Vector3(-30f, 0f, 0f), new Vector3(30f, 0f, 0f) },
                OsmNodeIds = new ulong[] { 200, 201 },
                Length = 60f
            };
            var stub = new CanonicalRoadSegment
            {
                SegmentId = 8102,
                OsmWayId = 8102,
                RoadClass = RoadClass.Service,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                TotalWidth = 4.6f,
                ForwardWidth = 2.3f,
                BackwardWidth = 2.3f,
                Layer = 0,
                Polyline = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, -1.2f) },
                OsmNodeIds = new ulong[] { 202, 203 },
                Length = 1.2f
            };

            var owned = new RoadNetworkData { Segments = new List<CanonicalRoadSegment> { stub } };
            var halo = new RoadNetworkData { Segments = new List<CanonicalRoadSegment> { stub, arterial } };

            ChunkBlueprintSet set = ChunkMeshBlueprintGenerator.BuildLod0(owned, halo, -50f, 50f, -50f, 50f);
            Assert.IsTrue(set.YellowMarkings == null || set.YellowMarkings.IsEmpty,
                "Short crossing stub subsumed inside a 17.5m arterial must not emit stray yellow markings.");
        }

        private sealed class FakeLotCatalog : IBuildingVariantCatalog, IBuildingPrefabProvider
        {
            private readonly IReadOnlyList<BuildingVariantSpec> _specs;
            private readonly GameObject _prefab;
            public FakeLotCatalog(GameObject prefab)
            {
                _prefab = prefab;
                _specs = new List<BuildingVariantSpec>
                {
                    new BuildingVariantSpec(0, "TH_TEST_01", "tube", "modern", 3, 4.0f, 8.0f, 10.5f, "LR", "flat", "red", "shop", new Vector2(0.55f, 1.15f))
                };
            }
            public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants() => _specs;
            public GameObject GetBuildingVariantPrefab(int libraryIndex) => _prefab;
        }

        [Test]
        public void StreetLotBuildCursor_SlicesPrefabInstantiationAndDisposesCleanly()
        {
            var seg = new CanonicalRoadSegment
            {
                SegmentId = 8201,
                OsmWayId = 8201,
                RoadClass = RoadClass.Residential,
                Oneway = OnewayType.TwoWay,
                ForwardLaneCount = 1,
                BackwardLaneCount = 1,
                TotalLaneCount = 2,
                TotalWidth = 8.0f,
                ForwardWidth = 4.0f,
                BackwardWidth = 4.0f,
                Layer = 0,
                Polyline = new[] { new Vector3(-40f, 0f, 0f), new Vector3(40f, 0f, 0f) },
                Length = 80f
            };
            var data = new RoadNetworkData { Segments = new List<CanonicalRoadSegment> { seg } };

            var prefab = new GameObject("FakeTubeHousePrefab");
            var host = new GameObject("LotCursorHost");
            try
            {
                var catalog = new FakeLotCatalog(prefab);
                StreetLotSceneBuilder.PrewarmPlan(data, hasSidewalks: true, enableServiceAlleyInfill: false, enableInteriorBlockInfill: false);
                var builder = new StreetLotSceneBuilder(catalog, catalog)
                {
                    EnableServiceAlleyInfill = false,
                    EnableInteriorBlockInfill = false
                };

                // 1. Incremental stepping completes in multiple bounded slices
                using (var cursor = builder.BeginIncrementalBuild(data, 0f, true, host.transform))
                {
                    Assert.NotNull(cursor);
                    Assert.Greater(cursor.TotalPendingCount, 6);

                    int steps = 0;
                    while (!cursor.Step(maxPrefabsPerStep: 4))
                    {
                        steps++;
                        Assert.LessOrEqual(cursor.InstantiatedCount, steps * 4);
                    }
                    Assert.GreaterOrEqual(steps, 1, "Build should span multiple steps when batch size is 4.");
                    Assert.AreEqual(cursor.TotalPendingCount, cursor.InstantiatedCount);

                    using var inst = cursor.Finish();
                    Assert.NotNull(inst);
                    Assert.IsTrue(inst.Root != null);
                    Assert.Greater(inst.Root.transform.childCount, 6);
                }

                // 2. Disposing mid-build cleans up partial hierarchy without leaking GameObjects
                using (var aborted = builder.BeginIncrementalBuild(data, 0f, true, host.transform))
                {
                    Assert.NotNull(aborted);
                    Assert.IsFalse(aborted.Step(maxPrefabsPerStep: 2));
                }
                Assert.AreEqual(0, host.transform.childCount, "Aborted cursor Dispose() must destroy all partial objects.");
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(prefab);
            }
        }
    }
}
