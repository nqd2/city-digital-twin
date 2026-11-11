using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Automated EditMode verification suite executing synthetic golden OSM fixtures
    /// against the canonical RoadNetworkData model and OsmToRoadNetworkParser (M2-05 / Goal.md Section 7).
    /// </summary>
    [TestFixture]
    [Category("OsmTopology")]
    public class SyntheticFixtureTests
    {
        private OsmToRoadNetworkParser _parser;

        [SetUp]
        public void Setup()
        {
            _parser = new OsmToRoadNetworkParser();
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
                if (File.Exists(fullPath))
                {
                    return Path.GetFullPath(fullPath);
                }
            }

            // Search upwards if started from arbitrary working directory
            string current = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(current))
            {
                string testPath = Path.Combine(current, "TestData", "Synthetic", fileName);
                if (File.Exists(testPath)) return Path.GetFullPath(testPath);
                var parent = Directory.GetParent(current);
                if (parent == null) break;
                current = parent.FullName;
            }

            throw new FileNotFoundException($"Cannot locate synthetic golden fixture: {fileName}");
        }

        [Test]
        [Description("T-04: OSM oneway=yes strictly permits forward vehicular traffic")]
        public void T04_OnewayYes_OnlyForwardFlow()
        {
            string fixturePath = GetFixturePath("oneway_reverse.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            Assert.IsNotNull(network, "Parsed RoadNetworkData must not be null.");

            // Way 201: oneway=yes (Forward Boulevard: nodes 21 -> 22)
            CanonicalRoadSegment seg201 = network.Segments.FirstOrDefault(s => s.OsmWayId == 201);
            Assert.IsNotNull(seg201, "Segment for Way 201 (oneway=yes) must exist.");
            Assert.AreEqual(OnewayType.Forward, seg201.Oneway, "Oneway type must be Forward.");
            Assert.AreEqual(1, seg201.ForwardLaneCount, "ForwardLaneCount must be 1.");
            Assert.AreEqual(0, seg201.BackwardLaneCount, "BackwardLaneCount must be 0.");
            Assert.AreEqual(1, seg201.ForwardLaneIds.Count, "Exactly 1 forward lane must be registered.");
            Assert.AreEqual(0, seg201.BackwardLaneIds.Count, "No backward lanes must be registered.");

            // Verify lane properties
            string laneId = seg201.ForwardLaneIds[0];
            Assert.IsTrue(network.TryGetLane(laneId, out CanonicalLane lane));
            Assert.AreEqual(+1, lane.TravelDirection, "Travel direction must be +1 (Forward).");
            Assert.Greater(lane.Length, 100.0f, "Lane length must reflect geographic span (~140m).");

            // Verify centerline start and end orientation
            Vector3 firstPt = lane.Centerline[0];
            Vector3 lastPt = lane.Centerline[lane.Centerline.Length - 1];
            Assert.Less(firstPt.x, lastPt.x, "Lane must progress West to East (along node 21 -> node 22).");
        }

        [Test]
        [Description("T-05: OSM oneway=-1 strictly reverses flow against way node sequence")]
        public void T05_OnewayMinusOne_OnlyReverseFlow()
        {
            string fixturePath = GetFixturePath("oneway_reverse.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            // Way 202: oneway=-1 (Reverse Street: nodes 23 -> 24)
            CanonicalRoadSegment seg202 = network.Segments.FirstOrDefault(s => s.OsmWayId == 202);
            Assert.IsNotNull(seg202, "Segment for Way 202 (oneway=-1) must exist.");
            Assert.AreEqual(OnewayType.Backward, seg202.Oneway, "Oneway type must be Backward.");
            Assert.AreEqual(0, seg202.ForwardLaneCount, "ForwardLaneCount must be 0.");
            Assert.AreEqual(1, seg202.BackwardLaneCount, "BackwardLaneCount must be 1.");
            Assert.AreEqual(0, seg202.ForwardLaneIds.Count, "No forward lanes must be registered.");
            Assert.AreEqual(1, seg202.BackwardLaneIds.Count, "Exactly 1 backward lane must be registered.");

            // Verify backward lane
            string laneId = seg202.BackwardLaneIds[0];
            Assert.IsTrue(network.TryGetLane(laneId, out CanonicalLane lane));
            Assert.AreEqual(-1, lane.TravelDirection, "Travel direction must be -1 (Backward).");

            // CRITICAL (T-05): Centerline must be inverted so index 0 is entrance (East/Node 24)
            // and last index is exit (West/Node 23), matching vehicle travel direction!
            Vector3 entrancePt = lane.Centerline[0];
            Vector3 exitPt = lane.Centerline[lane.Centerline.Length - 1];
            Assert.Greater(entrancePt.x, exitPt.x, "Inverted centerline must travel East to West (Node 24 -> Node 23).");
        }

        [Test]
        [Description("T-06: Asymmetric two-way road with lanes:forward and lanes:backward")]
        public void T06_Multilane_ForwardBackwardSplit()
        {
            string fixturePath = GetFixturePath("multilane_split.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            // Way 401: lanes=3, lanes:forward=2, lanes:backward=1, turn:lanes:forward=left|through;right
            CanonicalRoadSegment seg401 = network.Segments.FirstOrDefault(s => s.OsmWayId == 401);
            Assert.IsNotNull(seg401, "Segment 401 must exist.");
            Assert.AreEqual(OnewayType.TwoWay, seg401.Oneway, "Must be two-way.");
            Assert.AreEqual(2, seg401.ForwardLaneCount, "Forward lanes must be 2.");
            Assert.AreEqual(1, seg401.BackwardLaneCount, "Backward lanes must be 1.");
            Assert.AreEqual(3, seg401.TotalLaneCount, "Total lanes must be 3.");
            Assert.AreEqual(SourceConfidence.Explicit, seg401.LaneConfidence, "Confidence must be Explicit.");

            // Verify turn masks on individual forward lanes
            Assert.AreEqual(2, seg401.ForwardLaneIds.Count);
            Assert.IsTrue(network.TryGetLane(seg401.ForwardLaneIds[0], out CanonicalLane lane0));
            Assert.IsTrue(network.TryGetLane(seg401.ForwardLaneIds[1], out CanonicalLane lane1));

            // Lane 0: left
            Assert.AreEqual(TurnDirection.Left, lane0.TurnMask, "Lane 0 must be designated Left turn only.");
            // Lane 1: through;right
            Assert.AreEqual(TurnDirection.Through | TurnDirection.Right, lane1.TurnMask, "Lane 1 must allow Through and Right turns.");
        }

        [Test]
        [Description("T-07: Explicit road width tag parsing and lane carriageway dimensioning")]
        public void T07_ExplicitWidth_MatchesSpecification()
        {
            string fixturePath = GetFixturePath("multilane_split.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            CanonicalRoadSegment seg401 = network.Segments.FirstOrDefault(s => s.OsmWayId == 401);
            Assert.IsNotNull(seg401);

            // Width in OSM: width=10.5
            Assert.AreEqual(10.5f, seg401.TotalWidth, 0.05f, "TotalWidth must match explicit OSM tag (10.5m).");
            Assert.AreEqual(SourceConfidence.Explicit, seg401.WidthConfidence, "Width confidence must be Explicit.");

            // 2 forward lanes (7.0m total) and 1 backward lane (3.5m total)
            Assert.AreEqual(7.0f, seg401.ForwardWidth, 0.05f, "Forward width must be 7.0m.");
            Assert.AreEqual(3.5f, seg401.BackwardWidth, 0.05f, "Backward width must be 3.5m.");

            foreach (var fwdLaneId in seg401.ForwardLaneIds)
            {
                Assert.IsTrue(network.TryGetLane(fwdLaneId, out CanonicalLane fwdLane));
                Assert.AreEqual(3.5f, fwdLane.Width, 0.05f, "Each forward lane must be 3.5m wide.");
            }
        }

        [Test]
        [Description("T-08: Inferred profile fallbacks for missing width and lane tags with confidence tracking")]
        public void T08_MissingLaneAndWidth_InferredDefaults()
        {
            string fixturePath = GetFixturePath("oneway_reverse.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            // Way 203: highway=residential without explicit width or speed tags
            CanonicalRoadSegment seg203 = network.Segments.FirstOrDefault(s => s.OsmWayId == 203);
            Assert.IsNotNull(seg203, "Segment 203 must exist.");

            Assert.AreEqual(SourceConfidence.Inferred, seg203.WidthConfidence, "WidthConfidence must be Inferred.");
            Assert.AreEqual(RoadClass.Residential, seg203.RoadClass, "Road class must be Residential.");
            Assert.Greater(seg203.TotalWidth, 0.0f, "Inferred width must be greater than 0.");
            float expectedWidth = seg203.TotalLaneCount * seg203.RoadClass.GetDefaultLaneWidth();
            Assert.AreEqual(expectedWidth, seg203.TotalWidth, 0.05f, "TotalWidth must match inferred lane count * default lane width (2 * 2.75m = 5.5m).");
        }

        [Test]
        [Description("T-09: Turn restriction relation (no_left_turn) bans illegal successor transition")]
        public void T09_BannedTurn_LeftTurnRestricted()
        {
            string fixturePath = GetFixturePath("banned_turn.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            Assert.AreEqual(1, network.Restrictions.Count, "Exactly 1 turn restriction must be parsed.");
            TurnRestriction restr = network.Restrictions[0];
            Assert.AreEqual(3001UL, restr.RelationId);
            Assert.AreEqual(RestrictionType.NoLeftTurn, restr.RestrictionType);
            Assert.AreEqual(301UL, restr.FromWayId);
            Assert.AreEqual(32UL, restr.ViaNodeId);
            Assert.AreEqual(303UL, restr.ToWayId);
            Assert.IsTrue(restr.IsBanned);

            // Check junction at via node 32
            CanonicalJunction junction = network.Junctions.FirstOrDefault(j => j.OsmNodeId == 32);
            Assert.IsNotNull(junction, "Junction at Node 32 must exist.");

            // Incoming lane from Way 301
            CanonicalRoadSegment seg301 = network.Segments.FirstOrDefault(s => s.OsmWayId == 301);
            Assert.IsNotNull(seg301);
            string inLaneId = seg301.ForwardLaneIds[0];
            Assert.IsTrue(network.TryGetLane(inLaneId, out CanonicalLane inLane));

            // Permitted: Way 302 (straight) and Way 304 (right)
            CanonicalRoadSegment seg302 = network.Segments.FirstOrDefault(s => s.OsmWayId == 302);
            CanonicalRoadSegment seg303 = network.Segments.FirstOrDefault(s => s.OsmWayId == 303);
            CanonicalRoadSegment seg304 = network.Segments.FirstOrDefault(s => s.OsmWayId == 304);

            bool connectsToStraight = inLane.SuccessorLaneIds.Any(id => seg302.ForwardLaneIds.Contains(id));
            bool connectsToRight = inLane.SuccessorLaneIds.Any(id => seg304.ForwardLaneIds.Contains(id));
            bool connectsToBannedLeft = inLane.SuccessorLaneIds.Any(id => seg303.ForwardLaneIds.Contains(id));

            Assert.IsTrue(connectsToStraight, "Straight connection (301 -> 302) must be PERMITTED.");
            Assert.IsTrue(connectsToRight, "Right turn connection (301 -> 304) must be PERMITTED.");
            Assert.IsFalse(connectsToBannedLeft, "Left turn connection (301 -> 303) must be BANNED / RESTRICTED.");
        }

        [Test]
        [Description("T-12: Grade separation enforces bridge layer=1 and ground road layer=0 do not connect")]
        public void T12_GradeSeparation_NoJunctionAcrossLayers()
        {
            string fixturePath = GetFixturePath("grade_separation.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            CanonicalRoadSegment groundSeg = network.Segments.FirstOrDefault(s => s.OsmWayId == 501);
            CanonicalRoadSegment bridgeSeg = network.Segments.FirstOrDefault(s => s.OsmWayId == 502);

            Assert.IsNotNull(groundSeg, "Ground road (Way 501) must exist.");
            Assert.IsNotNull(bridgeSeg, "Bridge road (Way 502) must exist.");

            Assert.AreEqual((sbyte)0, groundSeg.Layer, "Ground road must be at layer 0.");
            Assert.AreEqual((sbyte)1, bridgeSeg.Layer, "Bridge road must be at layer 1.");
            Assert.IsTrue(bridgeSeg.IsBridge, "Bridge segment must have IsBridge=true.");

            // Assert that NO junction connects both ground and bridge segments
            foreach (var junction in network.Junctions)
            {
                bool hasGround = junction.ConnectedSegmentIds.Contains(groundSeg.SegmentId);
                bool hasBridge = junction.ConnectedSegmentIds.Contains(bridgeSeg.SegmentId);

                Assert.IsFalse(hasGround && hasBridge,
                    $"Junction at node {junction.OsmNodeId} illegally links layer 0 (Ground) and layer 1 (Bridge)!");
            }

            // Assert no lane connections exist between ground and bridge
            foreach (var groundLaneId in groundSeg.ForwardLaneIds.Concat(groundSeg.BackwardLaneIds))
            {
                if (network.TryGetLane(groundLaneId, out CanonicalLane gLane))
                {
                    foreach (var bridgeLaneId in bridgeSeg.ForwardLaneIds.Concat(bridgeSeg.BackwardLaneIds))
                    {
                        Assert.IsFalse(gLane.SuccessorLaneIds.Contains(bridgeLaneId),
                            "Ground lane must not connect to bridge lane.");
                        Assert.IsFalse(gLane.PredecessorLaneIds.Contains(bridgeLaneId),
                            "Ground lane must not precede bridge lane.");
                    }
                }
            }
        }

        [Test]
        [Description("T-10: 4-way orthogonal intersection links all legal incoming and outgoing lane pairs")]
        public void T10_SimpleCrossroad_FourWayJunctionLinks()
        {
            string fixturePath = GetFixturePath("simple_crossroad.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            CanonicalJunction junction = network.Junctions.FirstOrDefault(j => j.OsmNodeId == 2);
            Assert.IsNotNull(junction, "Junction at Node 2 must exist.");

            Assert.AreEqual(4, junction.ConnectedSegmentIds.Count, "All 4 incoming/outgoing subsegments must connect to junction.");
            Assert.GreaterOrEqual(junction.TurnConnections.Count, 4, "Turn connections must be generated through intersection.");

            foreach (var conn in junction.TurnConnections)
            {
                Assert.IsNotNull(conn.CurveGeometry, "Connection curve geometry must exist.");
                Assert.Greater(conn.CurveGeometry.Length, 1, "Connection curve must have multiple vertices.");
                Assert.Greater(conn.Length, 0.0f, "Connection length must be positive.");
            }
        }

        [Test]
        [Description("M4-03 / T-04 / T-05: TrafficGraphBaker compiles unmanaged Blob with strict one-way flow")]
        public void TrafficGraphBaker_Oneway_OnlyLegalFlowInBlob()
        {
            string fixturePath = GetFixturePath("oneway_reverse.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            BlobAssetReference<TrafficGraphBlob> blobRef = TrafficGraphBaker.Bake(network, Allocator.Temp);
            try
            {
                Assert.IsTrue(blobRef.IsCreated, "BlobAssetReference must be successfully created.");
                ref TrafficGraphBlob blob = ref blobRef.Value;

                Assert.Greater(blob.Lanes.Length, 0, "Blob must contain baked lanes.");
                Assert.Greater(blob.Segments.Length, 0, "Blob must contain baked segments.");

                // Locate lane for Way 201 (oneway=yes)
                bool foundFwd = false;
                bool foundBwd = false;
                for (int i = 0; i < blob.Lanes.Length; i++)
                {
                    ref BlobTrafficLane lane = ref blob.Lanes[i];
                    if (lane.OsmWayId == 201)
                    {
                        Assert.AreEqual(+1, lane.TravelDirection);
                        Assert.Less(lane.EntryPosition.x, lane.ExitPosition.x, "Forward lane flows West to East.");
                        foundFwd = true;
                    }
                    if (lane.OsmWayId == 202)
                    {
                        Assert.AreEqual(-1, lane.TravelDirection);
                        Assert.Greater(lane.EntryPosition.x, lane.ExitPosition.x, "Reverse lane flows East to West (Node 24 -> 23).");
                        foundBwd = true;
                    }
                }
                Assert.IsTrue(foundFwd, "Forward lane must exist in Blob.");
                Assert.IsTrue(foundBwd, "Reverse lane must exist in Blob.");
            }
            finally
            {
                if (blobRef.IsCreated) blobRef.Dispose();
            }
        }

        [Test]
        [Description("M4-03 / T-09: TrafficGraphBaker prunes banned turn connections in unmanaged Blob")]
        public void TrafficGraphBaker_BannedTurn_RestrictedInBlob()
        {
            string fixturePath = GetFixturePath("banned_turn.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            BlobAssetReference<TrafficGraphBlob> blobRef = TrafficGraphBaker.Bake(network, Allocator.Temp);
            try
            {
                Assert.IsTrue(blobRef.IsCreated);
                ref TrafficGraphBlob blob = ref blobRef.Value;

                // Find incoming lane from Way 301
                int fromLaneIdx = -1;
                int bannedToLaneIdx = -1;
                for (int i = 0; i < blob.Lanes.Length; i++)
                {
                    if (blob.Lanes[i].OsmWayId == 301) fromLaneIdx = i;
                    if (blob.Lanes[i].OsmWayId == 303) bannedToLaneIdx = i;
                }

                Assert.AreNotEqual(-1, fromLaneIdx);
                Assert.AreNotEqual(-1, bannedToLaneIdx);

                ref BlobTrafficLane inLane = ref blob.Lanes[fromLaneIdx];
                for (int s = 0; s < inLane.SuccessorLaneIndices.Length; s++)
                {
                    Assert.AreNotEqual(bannedToLaneIdx, inLane.SuccessorLaneIndices[s],
                        "Banned left turn lane must NOT be a successor in baked TrafficGraphBlob!");
                }
            }
            finally
            {
                if (blobRef.IsCreated) blobRef.Dispose();
            }
        }

        [Test]
        [Description("M4-03 / T-12: TrafficGraphBaker preserves grade separation between bridge and ground in Blob")]
        public void TrafficGraphBaker_GradeSeparation_NoCrossLayerSuccessorsInBlob()
        {
            string fixturePath = GetFixturePath("grade_separation.osm");
            RoadNetworkData network = _parser.ParseFile(fixturePath);

            BlobAssetReference<TrafficGraphBlob> blobRef = TrafficGraphBaker.Bake(network, Allocator.Temp);
            try
            {
                Assert.IsTrue(blobRef.IsCreated);
                ref TrafficGraphBlob blob = ref blobRef.Value;

                for (int i = 0; i < blob.Lanes.Length; i++)
                {
                    ref BlobTrafficLane lane = ref blob.Lanes[i];
                    if (lane.OsmWayId == 501) // Ground layer 0
                    {
                        for (int s = 0; s < lane.SuccessorLaneIndices.Length; s++)
                        {
                            int succIdx = lane.SuccessorLaneIndices[s];
                            Assert.AreNotEqual(502UL, blob.Lanes[succIdx].OsmWayId,
                                "Ground lane must never connect to bridge lane in TrafficGraphBlob.");
                        }
                    }
                }
            }
            finally
            {
                if (blobRef.IsCreated) blobRef.Dispose();
            }
        }
    }
}
