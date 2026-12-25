using System.Collections.Generic;
using NUnit.Framework;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Project.Traffic.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Deterministic EditMode unit test suite verifying every TM:PE-inspired subsystem
    /// of the clean-room Jobs + Burst + NativeArray traffic simulation engine:
    /// - A* pathfinding + congestion rerouting
    /// - IDM car-following & zero rear-end collision
    /// - Motorbike sub-lanes vs 4-wheel full-lane occupancy
    /// - Smooth Bezier junction traversal (no teleport)
    /// - Traffic signals (stop on red, adaptive Flow/Wait early switch)
    /// - Blocked-junction protection
    /// - Priority & conflict yielding
    /// - Dynamic Lane Selection (DLS)
    /// - Repeated lifecycle init/step/dispose zero-leak check
    /// </summary>
    [TestFixture]
    public class TrafficSimulationCoreTests
    {
        private static CanonicalLane MakeLane(
            string id,
            long segId,
            ulong wayId,
            int relIdx,
            Vector3 start,
            Vector3 end,
            float width = 3.5f,
            float speedLimit = 13.9f,
            int dir = 1)
        {
            return new CanonicalLane
            {
                LaneId = id,
                ParentSegmentId = segId,
                OsmWayId = wayId,
                RelativeLaneIndex = relIdx,
                TravelDirection = dir,
                Width = width,
                SpeedLimitMps = speedLimit,
                TurnMask = TurnDirection.All,
                Centerline = new[] { start, (start + end) * 0.5f, end },
                Length = Vector3.Distance(start, end),
                SuccessorLaneIds = new List<string>(),
                PredecessorLaneIds = new List<string>()
            };
        }

        private static CanonicalRoadSegment MakeSegment(long segId, ulong wayId, Vector3 a, Vector3 b, int fwdLanes = 1, float speedLimit = 13.9f)
        {
            return new CanonicalRoadSegment
            {
                SegmentId = segId,
                OsmWayId = wayId,
                RoadClass = RoadClass.Primary,
                Oneway = OnewayType.Forward,
                ForwardLaneCount = fwdLanes,
                BackwardLaneCount = 0,
                TotalWidth = fwdLanes * 3.5f,
                SpeedLimitMps = speedLimit,
                Layer = 0,
                PolylineLocal = new[] { a, b }
            };
        }

        private static void ConnectLanes(CanonicalLane from, CanonicalLane to, CanonicalJunction junction, TurnDirection turnType = TurnDirection.Straight)
        {
            from.SuccessorLaneIds.Add(to.LaneId);
            to.PredecessorLaneIds.Add(from.LaneId);
            if (junction != null)
            {
                if (!junction.IncomingLaneIds.Contains(from.LaneId)) junction.IncomingLaneIds.Add(from.LaneId);
                if (!junction.OutgoingLaneIds.Contains(to.LaneId)) junction.OutgoingLaneIds.Add(to.LaneId);

                Vector3 p0 = from.ExitPosition;
                Vector3 p3 = to.EntryPosition;
                Vector3 p1 = p0 + from.ExitForward * 4f;
                Vector3 p2 = p3 - to.EntryForward * 4f;
                var pts = new Vector3[7];
                float len = 0f;
                for (int i = 0; i < pts.Length; i++)
                {
                    float t = i / (float)(pts.Length - 1);
                    float u = 1f - t;
                    pts[i] = u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
                    if (i > 0) len += Vector3.Distance(pts[i - 1], pts[i]);
                }

                junction.TurnConnections.Add(new LaneTurnConnection
                {
                    ConnectionId = LaneTurnConnection.GenerateId(from.LaneId, to.LaneId),
                    FromLaneId = from.LaneId,
                    ToLaneId = to.LaneId,
                    TurnType = turnType,
                    CurveGeometry = pts,
                    Length = len
                });
            }
        }

        [Test]
        public void AStar_ShortestPath_AndCongestionRerouting()
        {
            // Diamond network: Start (0) -> FastShort (1, 60m) -> Goal (3)
            //                        or -> AltLong   (2, 95m) -> Goal (3)
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(40, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(45, 0, 0), new Vector3(105, 0, 0)));
            net.Segments.Add(MakeSegment(3, 103, new Vector3(45, 0, 20), new Vector3(140, 0, 20)));
            net.Segments.Add(MakeSegment(4, 104, new Vector3(145, 0, 0), new Vector3(195, 0, 0)));

            var lStart = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(40, 0, 0));
            var lShort = MakeLane("L1", 2, 102, 0, new Vector3(45, 0, 0), new Vector3(105, 0, 0));
            var lLong = MakeLane("L2", 3, 103, 0, new Vector3(45, 0, 20), new Vector3(140, 0, 20));
            var lGoal = MakeLane("L3", 4, 104, 0, new Vector3(145, 0, 0), new Vector3(195, 0, 0));
            net.Lanes.AddRange(new[] { lStart, lShort, lLong, lGoal });

            var jSplit = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(42, 0, 0) };
            var jMerge = new CanonicalJunction { JunctionId = 2, OsmNodeId = 2, Position = new Vector3(142, 0, 0) };
            net.Junctions.Add(jSplit);
            net.Junctions.Add(jMerge);

            ConnectLanes(lStart, lShort, jSplit, TurnDirection.Straight);
            ConnectLanes(lStart, lLong, jSplit, TurnDirection.Straight);
            ConnectLanes(lShort, lGoal, jMerge, TurnDirection.Straight);
            ConnectLanes(lLong, lGoal, jMerge, TurnDirection.Straight);

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 15f, TrafficConfig.Default, initialCapacity: 32, spawnInitialFleet: false))
            using (var outPath = new NativeArray<int>(16, Allocator.Temp))
            {
                // Uncongested: should pick L0 -> L1 -> L3
                int len1 = engine.Pathfinder.FindPath(0, 3, VehicleType.Car, engine.Graph, engine.State.LaneStats, outPath, enableCongestionRouting: true, seed: 7u);
                Assert.AreEqual(3, len1);
                Assert.AreEqual(1, outPath[1], "Uncongested A* must pick shorter branch L1.");

                // Make L1 heavily congested (RelativeMeanSpeed = 0.05) -> A* must reroute via L2
                var s = engine.State.LaneStats[1];
                s.RelativeMeanSpeed = 0.05f;
                engine.State.LaneStats[1] = s;

                int len2 = engine.Pathfinder.FindPath(0, 3, VehicleType.Car, engine.Graph, engine.State.LaneStats, outPath, enableCongestionRouting: true, seed: 7u);
                Assert.AreEqual(3, len2);
                Assert.AreEqual(2, outPath[1], "Congestion-aware A* must reroute onto faster branch L2 when L1 is jammed.");
            }
        }

        [Test]
        public void IDM_CarFollowing_StopsSafelyWithoutRearEndCollision()
        {
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(150, 0, 0)));
            var l0 = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(150, 0, 0));
            net.Lanes.Add(l0);

            var cfg = TrafficConfig.Default;
            cfg.ApplyProfileDefaults(TrafficProfile.InternationalHighway);
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Leader car stopped at dist = 70m, follower car approaching at 13 m/s from dist = 25m
                int leader = engine.SpawnVehicleManual(VehicleType.Car, 0, 70f, 0f, destinationLaneIndex: 0, computeAStarRoute: false);
                int follower = engine.SpawnVehicleManual(VehicleType.Car, 0, 25f, 13f, destinationLaneIndex: 0, computeAStarRoute: false);

                // Keep leader stationary by pinning its speed to 0 each step
                for (int step = 0; step < 200; step++)
                {
                    var lk = engine.State.Kinematics[leader];
                    lk.Speed = 0f;
                    lk.DistanceAlongLane = 70f;
                    engine.State.Kinematics[leader] = lk;

                    engine.Step(1f / 30f);

                    var fk = engine.State.Kinematics[follower];
                    float bumperGap = (70f - 2.2f) - (fk.DistanceAlongLane + 2.2f);
                    Assert.Greater(bumperGap, 0.25f, $"Follower rear-ended leader at step {step}! gap={bumperGap:F2}m");
                }

                var finalFollower = engine.State.Kinematics[follower];
                Assert.Less(finalFollower.Speed, 0.5f, "Follower should come to a smooth stop behind stationary leader.");
                Assert.Greater(finalFollower.DistanceAlongLane, 50f, "Follower should advance close to the stopped leader before stopping.");
            }
        }

        [Test]
        public void MotorbikeSubLanes_TwoMotorbikesPassSideBySide_CarBlocksBoth()
        {
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(150, 0, 0)));
            var l0 = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(150, 0, 0), width: 3.5f);
            net.Lanes.Add(l0);

            var cfg = TrafficConfig.Default;
            cfg.ApplyProfileDefaults(TrafficProfile.InternationalHighway);
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Stopped motorbike on sublane 0 at dist=40m; moving motorbike on sublane 1 at dist=20m
                int stoppedMoto = engine.SpawnVehicleManual(VehicleType.Motorbike, 0, 40f, 0f, subLaneIndex: 0, destinationLaneIndex: 0, computeAStarRoute: false);
                int passingMoto = engine.SpawnVehicleManual(VehicleType.Motorbike, 0, 20f, 10f, subLaneIndex: 1, destinationLaneIndex: 0, computeAStarRoute: false);

                // Stopped full-width car ahead at dist=90m blocks BOTH sublanes
                int stoppedCar = engine.SpawnVehicleManual(VehicleType.Car, 0, 90f, 0f, subLaneIndex: 0, destinationLaneIndex: 0, computeAStarRoute: false);

                for (int step = 0; step < 300; step++)
                {
                    var sm = engine.State.Kinematics[stoppedMoto];
                    sm.Speed = 0f;
                    sm.DistanceAlongLane = 40f;
                    engine.State.Kinematics[stoppedMoto] = sm;

                    var sc = engine.State.Kinematics[stoppedCar];
                    sc.Speed = 0f;
                    sc.DistanceAlongLane = 90f;
                    engine.State.Kinematics[stoppedCar] = sc;

                    engine.Step(1f / 30f);
                }

                var pm = engine.State.Kinematics[passingMoto];
                Assert.Greater(pm.DistanceAlongLane, 50f, "Motorbike in sublane 1 must smoothly pass stopped motorbike in sublane 0.");
                Assert.Less(pm.DistanceAlongLane, 88f, "Motorbike must stop behind full-width car occupying the lane at 90m.");
                Assert.Less(pm.Speed, 0.5f, "Motorbike should be stopped behind the full-width car.");
            }
        }

        [Test]
        public void VietnamProfile_ThreeMotorbikesSubLanes_AndRightFilteringPastCar()
        {
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(160, 0, 0)));
            var l0 = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(160, 0, 0), width: 3.5f);
            net.Lanes.Add(l0);

            var cfg = TrafficConfig.Default;
            cfg.ApplyProfileDefaults(TrafficProfile.VietnamUrban);
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreEqual(3, engine.Graph.Lanes[0].SubLaneCount, "3.5m lane must support 3 motorbike sub-lanes.");
                Assert.IsTrue(engine.Graph.Lanes[0].AllowsRightFiltering, "3.5m lane must allow Vietnam motorbike right-filtering past cars.");

                // 2 stopped motorbikes in sub-lanes 0 & 1 at 35m; moving motorbike in sub-lane 2 at 15m
                int stoppedMoto0 = engine.SpawnVehicleManual(VehicleType.Motorbike, 0, 35f, 0f, subLaneIndex: 0, destinationLaneIndex: 0, computeAStarRoute: false);
                int stoppedMoto1 = engine.SpawnVehicleManual(VehicleType.Motorbike, 0, 35f, 0f, subLaneIndex: 1, destinationLaneIndex: 0, computeAStarRoute: false);
                int filterMoto = engine.SpawnVehicleManual(VehicleType.Motorbike, 0, 15f, 10f, subLaneIndex: 2, destinationLaneIndex: 0, computeAStarRoute: false);

                // Stopped Car at 75m (occupies 0b011 in VietnamUrban, leaving right sub-lane 2 open)
                int stoppedCar = engine.SpawnVehicleManual(VehicleType.Car, 0, 75f, 0f, subLaneIndex: 0, destinationLaneIndex: 0, computeAStarRoute: false);

                // Stopped Bus at 125m (occupies 0b111, blocking all 3 sub-lanes)
                int stoppedBus = engine.SpawnVehicleManual(VehicleType.Bus, 0, 125f, 0f, subLaneIndex: 0, destinationLaneIndex: 0, computeAStarRoute: false);

                for (int step = 0; step < 360; step++)
                {
                    var m0 = engine.State.Kinematics[stoppedMoto0]; m0.Speed = 0f; m0.DistanceAlongLane = 35f; engine.State.Kinematics[stoppedMoto0] = m0;
                    var m1 = engine.State.Kinematics[stoppedMoto1]; m1.Speed = 0f; m1.DistanceAlongLane = 35f; engine.State.Kinematics[stoppedMoto1] = m1;
                    var sc = engine.State.Kinematics[stoppedCar]; sc.Speed = 0f; sc.DistanceAlongLane = 75f; engine.State.Kinematics[stoppedCar] = sc;
                    var sb = engine.State.Kinematics[stoppedBus]; sb.Speed = 0f; sb.DistanceAlongLane = 125f; engine.State.Kinematics[stoppedBus] = sb;

                    engine.Step(1f / 30f);
                }

                var fm = engine.State.Kinematics[filterMoto];
                Assert.Greater(fm.DistanceAlongLane, 90f, "Motorbike in sub-lane 2 must filter cleanly past 2 motorbikes AND the stopped Car at 75m.");
                Assert.Less(fm.DistanceAlongLane, 122f, "Motorbike must stop safely behind full-width Bus at 125m.");
                Assert.Less(fm.Speed, 0.5f, "Motorbike must come to a stop behind the Bus.");
            }
        }

        [Test]
        public void VietnamProfile_SoftLaneBias_MotorbikePrefersRightCarPrefersLeft()
        {
            // Entry L0 splits into 2 parallel lanes on Segment 2 (L1 = left, L2 = right), both merging to Exit L3
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(40, 0, 0), fwdLanes: 1));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(46, 0, 0), new Vector3(146, 0, 0), fwdLanes: 2));
            net.Segments.Add(MakeSegment(3, 103, new Vector3(152, 0, 0), new Vector3(192, 0, 0), fwdLanes: 1));

            var lIn = MakeLane("L_in", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(40, 0, 0));
            var lLeft = MakeLane("L_left", 2, 102, 0, new Vector3(46, 0, 1.75f), new Vector3(146, 0, 1.75f));
            var lRight = MakeLane("L_right", 2, 102, 1, new Vector3(46, 0, -1.75f), new Vector3(146, 0, -1.75f));
            var lOut = MakeLane("L_out", 3, 103, 0, new Vector3(152, 0, 0), new Vector3(192, 0, 0));
            net.Lanes.AddRange(new[] { lIn, lLeft, lRight, lOut });

            var j1 = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(43, 0, 0) };
            var j2 = new CanonicalJunction { JunctionId = 2, OsmNodeId = 2, Position = new Vector3(149, 0, 0) };
            net.Junctions.AddRange(new[] { j1, j2 });

            ConnectLanes(lIn, lLeft, j1, TurnDirection.Straight);
            ConnectLanes(lIn, lRight, j1, TurnDirection.Straight);
            ConnectLanes(lLeft, lOut, j2, TurnDirection.Straight);
            ConnectLanes(lRight, lOut, j2, TurnDirection.Straight);

            var cfg = TrafficConfig.Default;
            cfg.ApplyProfileDefaults(TrafficProfile.VietnamUrban);

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                var pathBuf = new NativeArray<int>(16, Allocator.Temp);
                try
                {
                    int motoLen = engine.Pathfinder.FindPath(0, 3, VehicleType.Motorbike, engine.Graph, engine.State.LaneStats, pathBuf,
                        enableCongestionRouting: false, seed: 1u, profile: TrafficProfile.VietnamUrban);
                    Assert.AreEqual(3, motoLen);
                    Assert.AreEqual(2, pathBuf[1], "Motorbike in VietnamUrban profile must prefer right-hand lane (L_right).");

                    int carLen = engine.Pathfinder.FindPath(0, 3, VehicleType.Car, engine.Graph, engine.State.LaneStats, pathBuf,
                        enableCongestionRouting: false, seed: 1u, profile: TrafficProfile.VietnamUrban);
                    Assert.AreEqual(3, carLen);
                    Assert.AreEqual(1, pathBuf[1], "Car in VietnamUrban profile must prefer left-hand lane (L_left).");
                }
                finally
                {
                    pathBuf.Dispose();
                }
            }
        }

        [Test]
        public void BezierJunctionTraversal_SmoothContinuousMotionWithoutTeleport()
        {
            // Right-turn 90-degree intersection: West->Center (0..40,0,0), Center->South (50,0,-10 .. 50,0,-60)
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(40, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(50, 0, -10), new Vector3(50, 0, -60)));

            var lIn = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(40, 0, 0));
            var lOut = MakeLane("L1", 2, 102, 0, new Vector3(50, 0, -10), new Vector3(50, 0, -60));
            net.Lanes.AddRange(new[] { lIn, lOut });

            var junc = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(48, 0, -2), ControlType = TrafficControlType.Uncontrolled };
            net.Junctions.Add(junc);
            ConnectLanes(lIn, lOut, junc, TurnDirection.Right);

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 14f, TrafficConfig.Default, initialCapacity: 16, spawnInitialFleet: false))
            {
                int car = engine.SpawnVehicleManual(VehicleType.Car, 0, 28f, 8f, destinationLaneIndex: 1, computeAStarRoute: true);
                float3 prevPos = engine.State.Kinematics[car].Position;
                bool sawTraversingState = false;
                bool reachedTargetLane = false;

                for (int step = 0; step < 180; step++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Active[car] == 0) break;

                    var kin = engine.State.Kinematics[car];
                    float frameMove = math.distance(prevPos, kin.Position);
                    // Max physical displacement in 1/30s at 15m/s is 0.5m; teleport across 14m junction would fail immediately!
                    Assert.Less(frameMove, 1.2f, $"Detected discontinuous teleport across junction at step {step}: moved {frameMove:F2}m in 1/30s!");
                    prevPos = kin.Position;

                    if (kin.TransitionIndex >= 0) sawTraversingState = true;
                    if (kin.LaneIndex == 1 && kin.TransitionIndex < 0)
                    {
                        reachedTargetLane = true;
                        break;
                    }
                }

                Assert.IsTrue(sawTraversingState, "Vehicle must traverse the junction Bezier curve state before entering outgoing lane.");
                Assert.IsTrue(reachedTargetLane, "Vehicle must cleanly complete the turn onto target lane L1.");
            }
        }

        [Test]
        public void TrafficSignals_StopOnRed_AndAdaptiveFlowWaitSwitchesEarly()
        {
            // 4-way signaled crossroad: Eastbound (Group 0) vs Northbound (Group 1)
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(-50, 0, 0), new Vector3(-8, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(8, 0, 0), new Vector3(50, 0, 0)));
            net.Segments.Add(MakeSegment(3, 103, new Vector3(0, 0, -50), new Vector3(0, 0, -8)));
            net.Segments.Add(MakeSegment(4, 104, new Vector3(0, 0, 8), new Vector3(0, 0, 50)));

            var lEastIn = MakeLane("LE_in", 1, 101, 0, new Vector3(-50, 0, 0), new Vector3(-8, 0, 0));
            var lEastOut = MakeLane("LE_out", 2, 102, 0, new Vector3(8, 0, 0), new Vector3(50, 0, 0));
            var lNorthIn = MakeLane("LN_in", 3, 103, 0, new Vector3(0, 0, -50), new Vector3(0, 0, -8));
            var lNorthOut = MakeLane("LN_out", 4, 104, 0, new Vector3(0, 0, 8), new Vector3(0, 0, 50));
            net.Lanes.AddRange(new[] { lEastIn, lEastOut, lNorthIn, lNorthOut });

            var junc = new CanonicalJunction
            {
                JunctionId = 1,
                OsmNodeId = 1,
                Position = Vector3.zero,
                ControlType = TrafficControlType.TrafficSignal,
                SignalCycleTime = 60f
            };
            net.Junctions.Add(junc);
            ConnectLanes(lEastIn, lEastOut, junc, TurnDirection.Straight);
            ConnectLanes(lNorthIn, lNorthOut, junc, TurnDirection.Straight);

            var cfg = TrafficConfig.Default;
            cfg.EnableAdaptiveSignals = true;
            cfg.MinGreenTime = 4.0f;
            cfg.MaxGreenTime = 30.0f;
            cfg.YellowTime = 1.5f;
            cfg.AllRedTime = 0.5f;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreEqual(1, engine.Graph.SignaledJunctionCount);
                Assert.AreEqual(2, engine.Graph.Junctions[0].PhaseCount, "Orthogonal East/North approaches must cluster into 2 signal phases.");

                // Force Phase 0 (Eastbound) Green, Phase 1 (Northbound) Red, elapsed = 0
                var light = engine.State.JunctionLights[0];
                light.ActivePhase = engine.Graph.Lanes[0].ApproachGroup;
                light.CurrentColor = (byte)SignalColor.Green;
                light.PhaseElapsed = 0f;
                engine.State.JunctionLights[0] = light;

                // Spawn car on Northbound (Red phase) approaching stop line; Eastbound (Green) is EMPTY!
                int redCar = engine.SpawnVehicleManual(VehicleType.Car, 2, 26f, 8f, destinationLaneIndex: 3, computeAStarRoute: true);

                // Step for 3.0s (< MinGreenTime = 4.0s): car must stop at red stop line and NOT enter junction
                for (int s = 0; s < 90; s++)
                {
                    engine.Step(1f / 30f);
                }

                var kinDuringRed = engine.State.Kinematics[redCar];
                Assert.AreEqual(2, kinDuringRed.LaneIndex, "Vehicle must NOT cross intersection while signal is Red.");
                Assert.AreEqual(-1, kinDuringRed.TransitionIndex, "Vehicle must remain behind stop line during Red.");
                Assert.Less(kinDuringRed.Speed, 0.5f, "Vehicle must be stopped at Red signal.");

                // Step another 4.5s (total 7.5s << MaxGreenTime 30s): Adaptive signal must switch early to Green for Northbound!
                for (int s = 0; s < 135; s++)
                {
                    engine.Step(1f / 30f);
                }

                var lightAfter = engine.State.JunctionLights[0];
                Assert.AreEqual(engine.Graph.Lanes[2].ApproachGroup, lightAfter.ActivePhase,
                    "Adaptive signal must switch early from empty Green approach to waiting Red approach before MaxGreenTime!");
            }
        }

        [Test]
        public void BlockedJunction_PreventsEnteringFullTargetLane()
        {
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(50, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(58, 0, 0), new Vector3(110, 0, 0)));
            var lIn = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(50, 0, 0));
            var lOut = MakeLane("L1", 2, 102, 0, new Vector3(58, 0, 0), new Vector3(110, 0, 0));
            net.Lanes.AddRange(new[] { lIn, lOut });

            var junc = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(54, 0, 0), ControlType = TrafficControlType.Uncontrolled };
            net.Junctions.Add(junc);
            ConnectLanes(lIn, lOut, junc, TurnDirection.Straight);

            var cfg = TrafficConfig.Default;
            cfg.EnableBlockedJunctionCheck = true;
            cfg.DeadlockTimeoutSec = 20f;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Place a stopped car right at the entry of target lane L1 (dist = 3m => TailClearance = 0.8m < 5.8m needed)
                int blocker = engine.SpawnVehicleManual(VehicleType.Car, 1, 3.0f, 0f, destinationLaneIndex: 1, computeAStarRoute: false);
                int approacher = engine.SpawnVehicleManual(VehicleType.Car, 0, 32.0f, 8f, destinationLaneIndex: 1, computeAStarRoute: true);

                for (int s = 0; s < 120; s++)
                {
                    var bk = engine.State.Kinematics[blocker];
                    bk.Speed = 0f;
                    bk.DistanceAlongLane = 3.0f;
                    engine.State.Kinematics[blocker] = bk;

                    engine.Step(1f / 30f);
                }

                var ak = engine.State.Kinematics[approacher];
                Assert.AreEqual(0, ak.LaneIndex, "Approaching car must remain before junction when target lane entry is blocked.");
                Assert.AreEqual(-1, ak.TransitionIndex, "Approaching car must NOT enter intersection box while target lane is blocked.");
                Assert.Less(ak.Speed, 0.5f, "Approaching car must stop before blocked junction.");
            }
        }

        [Test]
        public void PriorityRules_LowerPriorityYieldsToConflictingHigherPriorityVehicle()
        {
            // Uncontrolled 4-way crossroad: Eastbound (Main / Primary straight) vs Northbound (Secondary straight)
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(-50, 0, 0), new Vector3(-6, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(6, 0, 0), new Vector3(50, 0, 0)));
            var minorIn = MakeSegment(3, 103, new Vector3(0, 0, -50), new Vector3(0, 0, -6));
            minorIn.RoadClass = RoadClass.Residential;
            var minorOut = MakeSegment(4, 104, new Vector3(0, 0, 6), new Vector3(0, 0, 50));
            minorOut.RoadClass = RoadClass.Residential;
            net.Segments.Add(minorIn);
            net.Segments.Add(minorOut);

            var lEastIn = MakeLane("LE_in", 1, 101, 0, new Vector3(-50, 0, 0), new Vector3(-6, 0, 0));
            var lEastOut = MakeLane("LE_out", 2, 102, 0, new Vector3(6, 0, 0), new Vector3(50, 0, 0));
            var lNorthIn = MakeLane("LN_in", 3, 103, 0, new Vector3(0, 0, -50), new Vector3(0, 0, -6));
            var lNorthOut = MakeLane("LN_out", 4, 104, 0, new Vector3(0, 0, 6), new Vector3(0, 0, 50));
            net.Lanes.AddRange(new[] { lEastIn, lEastOut, lNorthIn, lNorthOut });

            var junc = new CanonicalJunction
            {
                JunctionId = 1,
                OsmNodeId = 1,
                Position = Vector3.zero,
                ControlType = TrafficControlType.Uncontrolled
            };
            net.Junctions.Add(junc);
            ConnectLanes(lEastIn, lEastOut, junc, TurnDirection.Straight);
            ConnectLanes(lNorthIn, lNorthOut, junc, TurnDirection.Straight);

            var cfg = TrafficConfig.Default;
            cfg.EnablePriorityRules = true;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreNotEqual(0UL, engine.Graph.Transitions[0].ConflictMask, "Crossing orthogonal curves must set ConflictMask.");
                Assert.Greater(engine.Graph.Transitions[0].PriorityRank, engine.Graph.Transitions[1].PriorityRank,
                    "Primary road must have higher PriorityRank than Residential road.");

                // Primary car approaching fast from Eastbound, Residential car approaching from Northbound
                int mainCar = engine.SpawnVehicleManual(VehicleType.Car, 0, 30f, 10f, destinationLaneIndex: 1, computeAStarRoute: true);
                int minorCar = engine.SpawnVehicleManual(VehicleType.Car, 2, 31f, 8f, destinationLaneIndex: 3, computeAStarRoute: true);

                bool minorYielded = false;
                for (int s = 0; s < 60; s++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Behavior[minorCar].TransitState == (byte)VehicleTransitState.WaitingPriority)
                    {
                        minorYielded = true;
                        break;
                    }
                }

                Assert.IsTrue(minorYielded, "Lower-priority vehicle must yield (WaitingPriority) to conflicting higher-priority vehicle.");
                Assert.AreNotEqual((byte)VehicleTransitState.WaitingPriority, engine.State.Behavior[mainCar].TransitState,
                    "Higher-priority primary road vehicle must not yield to minor road vehicle.");
            }
        }

        [Test]
        public void DynamicLaneSelection_SwitchesToFasterAdjacentLane()
        {
            // 2-lane one-way road (L0 = left, L1 = right) leading into 2-lane exit (L2, L3)
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(120, 0, 0), fwdLanes: 2));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(126, 0, 0), new Vector3(200, 0, 0), fwdLanes: 2));

            var l0 = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 1.75f), new Vector3(120, 0, 1.75f));
            var l1 = MakeLane("L1", 1, 101, 1, new Vector3(0, 0, -1.75f), new Vector3(120, 0, -1.75f));
            var l2 = MakeLane("L2", 2, 102, 0, new Vector3(126, 0, 1.75f), new Vector3(200, 0, 1.75f));
            var l3 = MakeLane("L3", 2, 102, 1, new Vector3(126, 0, -1.75f), new Vector3(200, 0, -1.75f));
            net.Lanes.AddRange(new[] { l0, l1, l2, l3 });

            var junc = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(123, 0, 0) };
            net.Junctions.Add(junc);
            ConnectLanes(l0, l2, junc, TurnDirection.Straight);
            ConnectLanes(l1, l3, junc, TurnDirection.Straight);
            ConnectLanes(l1, l2, junc, TurnDirection.Straight);

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = true;

            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreEqual(1, engine.Graph.Lanes[0].AdjacentRightLaneIndex, "L0 must detect L1 as adjacent right lane.");
                Assert.AreEqual(0, engine.Graph.Lanes[1].AdjacentLeftLaneIndex, "L1 must detect L0 as adjacent left lane.");

                // Blocker stopped on L0 at dist=55m; test car starts on L0 at dist=20m with route L0 -> L2
                int blocker = engine.SpawnVehicleManual(VehicleType.Car, 0, 55f, 0f, destinationLaneIndex: 2, computeAStarRoute: false);
                int car = engine.SpawnVehicleManual(VehicleType.Car, 0, 20f, 10f, destinationLaneIndex: 2, computeAStarRoute: false);
                engine.AssignRouteManual(car, 0, 2);

                bool switchedToAdjacent = false;
                for (int s = 0; s < 150; s++)
                {
                    var bk = engine.State.Kinematics[blocker];
                    bk.Speed = 0f;
                    bk.DistanceAlongLane = 55f;
                    engine.State.Kinematics[blocker] = bk;

                    engine.Step(1f / 30f);

                    if (engine.State.Kinematics[car].LaneIndex == 1)
                    {
                        switchedToAdjacent = true;
                        break;
                    }
                }

                Assert.IsTrue(switchedToAdjacent, "Dynamic Lane Selection must switch car from blocked L0 to open adjacent lane L1.");
            }
        }

        [Test]
        public void Lifecycle_RepeatedInitStepDispose_ZeroLeaks()
        {
            var net = new RoadNetworkData();
            net.Segments.Add(MakeSegment(1, 101, new Vector3(0, 0, 0), new Vector3(80, 0, 0)));
            net.Segments.Add(MakeSegment(2, 102, new Vector3(86, 0, 0), new Vector3(160, 0, 0)));
            var l0 = MakeLane("L0", 1, 101, 0, new Vector3(0, 0, 0), new Vector3(80, 0, 0));
            var l1 = MakeLane("L1", 2, 102, 0, new Vector3(86, 0, 0), new Vector3(160, 0, 0));
            net.Lanes.AddRange(new[] { l0, l1 });
            var junc = new CanonicalJunction { JunctionId = 1, OsmNodeId = 1, Position = new Vector3(83, 0, 0) };
            net.Junctions.Add(junc);
            ConnectLanes(l0, l1, junc, TurnDirection.Straight);

            for (int cycle = 0; cycle < 10; cycle++)
            {
                using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(net), 12, 14f, TrafficConfig.Default, initialCapacity: 64))
                {
                    Assert.IsTrue(engine.IsInitialized);
                    for (int s = 0; s < 20; s++)
                    {
                        engine.Step(1f / 30f);
                    }
                    Assert.GreaterOrEqual(engine.Metrics.AverageSpeedMps, 0f);
                }
            }
        }
    }
}
