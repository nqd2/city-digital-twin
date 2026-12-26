using System.Collections.Generic;
using NUnit.Framework;
using Project.Traffic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Focused per-stage unit tests for the decomposed TrafficGraphBuilder 6-stage pipeline:
    /// 1. TrafficGraphIndexBuilder
    /// 2. LaneAdjacencyBuilder
    /// 3. JunctionApproachClassifier
    /// 4a. LaneCenterlineBuilder (setback trimming & same-axis width tapering)
    /// 4b + 5. LaneTransitionBuilder & TransitionConflictBuilder
    /// 6. TrafficGraphAllocator & LaneReachabilityClassifier (DeadEndTrap reverse-BFS)
    /// </summary>
    [TestFixture]
    public class TrafficGraphStagesTests
    {
        private static TrafficSegmentDescriptor MakeSegment(
            long id,
            TrafficRoadClass roadClass = TrafficRoadClass.Primary,
            sbyte layer = 0)
        {
            return new TrafficSegmentDescriptor
            {
                SegmentId = id,
                RoadClass = roadClass,
                Layer = layer,
                SpeedLimitMps = 13.9f,
                ForwardLaneCount = 1
            };
        }

        private static TrafficLaneDescriptor MakeLane(
            string id,
            long segId,
            int relIdx,
            Vector3 start,
            Vector3 end,
            float width = 3.5f,
            int travelDir = 1)
        {
            Vector3 fwd = (end - start).normalized;
            return new TrafficLaneDescriptor
            {
                LaneId = id,
                ParentSegmentId = segId,
                RelativeLaneIndex = relIdx,
                TravelDirection = travelDir,
                Width = width,
                SpeedLimitMps = 13.9f,
                AllowedTurnMask = 0xFFu,
                CenterlinePoints = new List<Vector3> { start, (start + end) * 0.5f, end },
                EntryPosition = start,
                ExitPosition = end,
                EntryForward = fwd,
                ExitForward = fwd
            };
        }

        [Test]
        public void Stage1_IndexBuilder_MapsIdsJunctionLinksAndNonVehicularFlag()
        {
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(MakeSegment(10, TrafficRoadClass.Primary));
            desc.Segments.Add(MakeSegment(20, TrafficRoadClass.Footway));
            desc.Segments.Add(MakeSegment(30, TrafficRoadClass.Secondary));

            var l0 = MakeLane("L0", 10, 0, new Vector3(0, 0, 0), new Vector3(30, 0, 0));
            var lFoot = MakeLane("LFoot", 20, 0, new Vector3(0, 0, 5), new Vector3(30, 0, 5), 2.0f);
            var l1 = MakeLane("L1", 30, 0, new Vector3(35, 0, 0), new Vector3(65, 0, 0));
            desc.Lanes.AddRange(new[] { l0, lFoot, l1 });

            var junc = new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = new Vector3(32.5f, 0, 0),
                ControlKind = TrafficControlKind.TrafficSignal,
                IncomingLaneIds = new List<string> { "L0" },
                OutgoingLaneIds = new List<string> { "L1" },
                TurnConnections = new List<TrafficTurnConnectionDescriptor>
                {
                    new TrafficTurnConnectionDescriptor { FromLaneId = "L0", ToLaneId = "L1", IsAllowed = true }
                }
            };
            desc.Junctions.Add(junc);

            GraphIndexTable index = TrafficGraphIndexBuilder.Build(desc);

            Assert.AreEqual(3, index.LaneCount);
            Assert.AreEqual(3, index.SegmentCount);
            Assert.AreEqual(1, index.JunctionCount);
            Assert.AreEqual(0, index.LaneIdToIndex["L0"]);
            Assert.AreEqual(1, index.LaneIdToIndex["LFoot"]);
            Assert.AreEqual(2, index.LaneIdToIndex["L1"]);
            Assert.AreEqual(0, index.SegmentIdToIndex[10]);
            Assert.AreEqual(0, index.LaneToDownstreamJunc[0]);
            Assert.AreEqual(0, index.LaneToUpstreamJunc[2]);
            Assert.IsFalse(index.LaneIsNonVehicular[0]);
            Assert.IsTrue(index.LaneIsNonVehicular[1]);
            Assert.IsFalse(index.LaneIsNonVehicular[2]);
            Assert.IsNotNull(index.LaneAllowedConnTargets[0]);
            CollectionAssert.Contains(index.LaneAllowedConnTargets[0], 2);
            Assert.IsTrue(index.JuncTurnLookup.ContainsKey((0, 2)));
        }

        [Test]
        public void Stage2_AdjacencyBuilder_SortsLeftToRightAndSetsRanks()
        {
            // Travel +X (East): Unity left-handed rightAxis = (fwd.z, 0, -fwd.x) = (0, 0, -1).
            // So higher Z is left, lower Z is right.
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(MakeSegment(1, TrafficRoadClass.Primary));

            // Add intentionally out-of-order: rightmost (Z=-3.5), leftmost (Z=+3.5), middle (Z=0)
            var laneRight = MakeLane("R", 1, 2, new Vector3(0, 0, -3.5f), new Vector3(40, 0, -3.5f));
            var laneLeft = MakeLane("L", 1, 0, new Vector3(0, 0, 3.5f), new Vector3(40, 0, 3.5f));
            var laneMid = MakeLane("M", 1, 1, new Vector3(0, 0, 0f), new Vector3(40, 0, 0f));
            desc.Lanes.AddRange(new[] { laneRight, laneLeft, laneMid });

            GraphIndexTable index = TrafficGraphIndexBuilder.Build(desc);
            LaneAdjacencyTable adj = LaneAdjacencyBuilder.Build(desc, in index);

            // laneLeft is idx 1, laneMid is idx 2, laneRight is idx 0
            Assert.AreEqual(0, adj.LaneRankInGroup[1]);
            Assert.AreEqual(1, adj.LaneRankInGroup[2]);
            Assert.AreEqual(2, adj.LaneRankInGroup[0]);
            Assert.AreEqual(3, adj.LaneGroupCount[0]);
            Assert.AreEqual(3, adj.LaneGroupCount[1]);
            Assert.AreEqual(3, adj.LaneGroupCount[2]);

            Assert.AreEqual(-1, adj.AdjLeft[1]);
            Assert.AreEqual(2, adj.AdjRight[1]);
            Assert.AreEqual(1, adj.AdjLeft[2]);
            Assert.AreEqual(0, adj.AdjRight[2]);
            Assert.AreEqual(2, adj.AdjLeft[0]);
            Assert.AreEqual(-1, adj.AdjRight[0]);
        }

        [Test]
        public void Stage3_ApproachClassifier_GroupsOpposingHeadingsAndSeparatesPerpendicular()
        {
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(MakeSegment(1));
            desc.Segments.Add(MakeSegment(2));
            desc.Segments.Add(MakeSegment(3));
            desc.Segments.Add(MakeSegment(4));

            // Four approaches into junction at origin: Eastbound (+X), Westbound (-X), Northbound (+Z), Southbound (-Z)
            var east = MakeLane("E", 1, 0, new Vector3(-40, 0, -2), new Vector3(-4, 0, -2));
            var west = MakeLane("W", 2, 0, new Vector3(40, 0, 2), new Vector3(4, 0, 2));
            var north = MakeLane("N", 3, 0, new Vector3(2, 0, -40), new Vector3(2, 0, -4));
            var south = MakeLane("S", 4, 0, new Vector3(-2, 0, 40), new Vector3(-2, 0, 4));
            desc.Lanes.AddRange(new[] { east, west, north, south });

            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = Vector3.zero,
                ControlKind = TrafficControlKind.TrafficSignal,
                IncomingLaneIds = new List<string> { "E", "W", "N", "S" }
            });

            GraphIndexTable index = TrafficGraphIndexBuilder.Build(desc);
            JunctionApproachTable approaches = JunctionApproachClassifier.Build(desc, in index);

            Assert.AreEqual(2, approaches.JunctionPhaseCount[0], "E/W opposing axis + N/S opposing axis = 2 phases");
            Assert.AreEqual(approaches.LaneApproachGroup[0], approaches.LaneApproachGroup[1], "Eastbound & Westbound share phase");
            Assert.AreEqual(approaches.LaneApproachGroup[2], approaches.LaneApproachGroup[3], "Northbound & Southbound share phase");
            Assert.AreNotEqual(approaches.LaneApproachGroup[0], approaches.LaneApproachGroup[2], "Perpendicular axes must have distinct phases");
        }

        [Test]
        public void Stage4a_CenterlineBuilder_AppliesJunctionSetbackTrimAndSameAxisWidthTaper()
        {
            // Part A: Junction setback trimming when a perpendicular lane crosses near the exit
            var trimDesc = new TrafficMapDescriptor();
            trimDesc.Segments.Add(MakeSegment(1));
            trimDesc.Segments.Add(MakeSegment(2));
            var mainIn = MakeLane("MainIn", 1, 0, new Vector3(-40, 0, 0), new Vector3(0, 0, 0), 3.5f);
            var crossIn = MakeLane("CrossIn", 2, 0, new Vector3(0, 0, -40), new Vector3(0, 0, 0), 3.5f);
            trimDesc.Lanes.AddRange(new[] { mainIn, crossIn });
            trimDesc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = Vector3.zero,
                IncomingLaneIds = new List<string> { "MainIn", "CrossIn" }
            });

            GraphIndexTable trimIndex = TrafficGraphIndexBuilder.Build(trimDesc);
            LaneAdjacencyTable trimAdj = LaneAdjacencyBuilder.Build(trimDesc, in trimIndex);
            JunctionApproachTable trimApp = JunctionApproachClassifier.Build(trimDesc, in trimIndex);
            LaneCenterlineTable trimCenter = LaneCenterlineBuilder.Build(trimDesc, in trimIndex, in trimAdj, in trimApp);

            Assert.Less(trimCenter.LaneActualLength[0], 39.0f, "Perpendicular crossing lane must trigger tail setback trim");
            Assert.Less(trimCenter.EffectiveExitPos[0].x, -1.0f, "Effective exit must be pulled back behind crossing lane");

            // Part B: Same-axis width reduction taper (3-lane approach -> 1-lane continuing road)
            var taperDesc = new TrafficMapDescriptor();
            taperDesc.Segments.Add(MakeSegment(10));
            taperDesc.Segments.Add(MakeSegment(20));

            var wLeft = MakeLane("WL", 10, 0, new Vector3(0, 0, 3.5f), new Vector3(60, 0, 3.5f), 3.5f);
            var wMid = MakeLane("WM", 10, 1, new Vector3(0, 0, 0f), new Vector3(60, 0, 0f), 3.5f);
            var wRight = MakeLane("WR", 10, 2, new Vector3(0, 0, -3.5f), new Vector3(60, 0, -3.5f), 3.5f);
            var narrow = MakeLane("N0", 20, 0, new Vector3(62, 0, 0f), new Vector3(120, 0, 0f), 3.5f);
            wLeft.SuccessorLaneIds.Add("N0");
            wMid.SuccessorLaneIds.Add("N0");
            wRight.SuccessorLaneIds.Add("N0");
            taperDesc.Lanes.AddRange(new[] { wLeft, wMid, wRight, narrow });
            taperDesc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 2,
                Position = new Vector3(61, 0, 0),
                IncomingLaneIds = new List<string> { "WL", "WM", "WR" },
                OutgoingLaneIds = new List<string> { "N0" }
            });

            GraphIndexTable taperIndex = TrafficGraphIndexBuilder.Build(taperDesc);
            LaneAdjacencyTable taperAdj = LaneAdjacencyBuilder.Build(taperDesc, in taperIndex);
            JunctionApproachTable taperApp = JunctionApproachClassifier.Build(taperDesc, in taperIndex);
            LaneCenterlineTable taperCenter = LaneCenterlineBuilder.Build(taperDesc, in taperIndex, in taperAdj, in taperApp);

            Assert.Less(math.abs(taperCenter.EffectiveExitPos[0].z), 0.25f, "Outer left lane must taper smoothly toward z=0");
            Assert.Less(math.abs(taperCenter.EffectiveExitPos[2].z), 0.25f, "Outer right lane must taper smoothly toward z=0");
            Assert.Greater(taperCenter.LaneCenterCount[0], 3, "Tapered lane must resample points inside the taper zone");
        }

        [Test]
        public void Stage4bAnd5_TransitionBuilderAndConflictBuilder_BuildsCurvesAnd2DConflictMasks()
        {
            // Crossing intersection: Eastbound straight (L_W_In -> L_E_Out) crosses Northbound straight (L_S_In -> L_N_Out)
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(MakeSegment(1));
            desc.Segments.Add(MakeSegment(2));
            desc.Segments.Add(MakeSegment(3));
            desc.Segments.Add(MakeSegment(4));

            var wIn = MakeLane("W_In", 1, 0, new Vector3(-40, 0, 0), new Vector3(-5, 0, 0));
            var eOut = MakeLane("E_Out", 2, 0, new Vector3(5, 0, 0), new Vector3(40, 0, 0));
            var sIn = MakeLane("S_In", 3, 0, new Vector3(0, 0, -40), new Vector3(0, 0, -5));
            var nOut = MakeLane("N_Out", 4, 0, new Vector3(0, 0, 5), new Vector3(0, 0, 40));
            wIn.SuccessorLaneIds.Add("E_Out");
            sIn.SuccessorLaneIds.Add("N_Out");
            desc.Lanes.AddRange(new[] { wIn, eOut, sIn, nOut });

            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = Vector3.zero,
                ControlKind = TrafficControlKind.None,
                IncomingLaneIds = new List<string> { "W_In", "S_In" },
                OutgoingLaneIds = new List<string> { "E_Out", "N_Out" }
            });

            GraphIndexTable index = TrafficGraphIndexBuilder.Build(desc);
            LaneAdjacencyTable adj = LaneAdjacencyBuilder.Build(desc, in index);
            JunctionApproachTable app = JunctionApproachClassifier.Build(desc, in index);
            LaneCenterlineTable center = LaneCenterlineBuilder.Build(desc, in index, in adj, in app);
            LaneTransitionTable trans = LaneTransitionBuilder.Build(desc, in index, in adj, in app, in center);

            Assert.AreEqual(2, trans.AllTransitions.Count);
            Assert.Greater(trans.AllTransitions[0].CurvePointCount, 2);
            Assert.Greater(trans.AllTransitions[0].CurveLength, 5f);
            Assert.AreEqual(0UL, trans.AllTransitions[0].ConflictMask, "ConflictMask starts 0 before Stage 5");

            TransitionConflictBuilder.Populate(index.JunctionCount, in trans);

            Assert.AreEqual(1UL << 1, trans.AllTransitions[0].ConflictMask, "Eastbound transition must conflict with Northbound transition (bit 1)");
            Assert.AreEqual(1UL << 0, trans.AllTransitions[1].ConflictMask, "Northbound transition must conflict with Eastbound transition (bit 0)");
        }

        [Test]
        public void Stage6_ReachabilityClassifier_MarksDeadEndTrapsAndFiltersBoundaryEntries()
        {
            // Graph topology:
            //   EntryGood (0) -> ExitGood (1)  [reachable boundary exit]
            //   TrapEntry (2) -> TrapLoop (3) -> TrapEntry (2)  [closed loop with no exit; marked IsBoundaryEntry=true on TrapEntry]
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(MakeSegment(1));
            desc.Segments.Add(MakeSegment(2));
            desc.Segments.Add(MakeSegment(3));
            desc.Segments.Add(MakeSegment(4));

            var entryGood = MakeLane("EntryGood", 1, 0, new Vector3(0, 0, 0), new Vector3(30, 0, 0));
            entryGood.IsBoundaryEntry = true;
            entryGood.SuccessorLaneIds.Add("ExitGood");

            var exitGood = MakeLane("ExitGood", 2, 0, new Vector3(35, 0, 0), new Vector3(65, 0, 0));
            exitGood.IsBoundaryExit = true;

            var trapEntry = MakeLane("TrapEntry", 3, 0, new Vector3(0, 0, 50), new Vector3(30, 0, 50));
            trapEntry.IsBoundaryEntry = true;
            trapEntry.SuccessorLaneIds.Add("TrapLoop");

            var trapLoop = MakeLane("TrapLoop", 4, 0, new Vector3(35, 0, 50), new Vector3(65, 0, 50));
            trapLoop.SuccessorLaneIds.Add("TrapEntry");

            desc.Lanes.AddRange(new[] { entryGood, exitGood, trapEntry, trapLoop });
            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = new Vector3(32.5f, 0, 0),
                IncomingLaneIds = new List<string> { "EntryGood" },
                OutgoingLaneIds = new List<string> { "ExitGood" }
            });
            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 2,
                Position = new Vector3(32.5f, 0, 50),
                IncomingLaneIds = new List<string> { "TrapEntry" },
                OutgoingLaneIds = new List<string> { "TrapLoop" }
            });

            using var graph = TrafficGraphBuilder.Build(desc, Allocator.Temp);

            Assert.AreEqual(0, graph.Lanes[0].Flags & (byte)LaneFlags.DeadEndTrap, "EntryGood reaches ExitGood");
            Assert.AreEqual(0, graph.Lanes[1].Flags & (byte)LaneFlags.DeadEndTrap, "ExitGood is an exit");
            Assert.AreNotEqual(0, graph.Lanes[2].Flags & (byte)LaneFlags.DeadEndTrap, "TrapEntry cannot reach any exit");
            Assert.AreNotEqual(0, graph.Lanes[3].Flags & (byte)LaneFlags.DeadEndTrap, "TrapLoop cannot reach any exit");
            Assert.AreEqual(0, graph.Lanes[2].Flags & (byte)LaneFlags.BoundaryEntry, "Dead-end trap must clear BoundaryEntry flag");

            Assert.AreEqual(1, graph.BoundaryEntryLanes.Length);
            Assert.AreEqual(0, graph.BoundaryEntryLanes[0]);
            Assert.AreEqual(1, graph.BoundaryExitLanes.Length);
            Assert.AreEqual(1, graph.BoundaryExitLanes[0]);
        }
    }
}
