using System.Collections.Generic;
using NUnit.Framework;
using Project.Traffic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Focused EditMode unit tests for the decomposed TrafficFleetSpawner policies:
    /// - TrafficOriginDestinationSampler reachability partitioning (distant >=80m > diffSeg > any) & caching
    /// - TrafficFleetSpawner manual zero-RNG spawn determinism
    /// - InitialFleetPlacementStrategy seeded determinism across random, boundary, and core-drivable modes
    /// </summary>
    [TestFixture]
    public class TrafficFleetSpawnerPolicyTests
    {
        private static TrafficMapDescriptor BuildCorridorDescriptor()
        {
            // 3-segment corridor spanning 0..160m along +X so distant (>=80m) exit partitioning is exercised:
            //   Seg 1: L0 [0..40] (BoundaryEntry) -> J1
            //   Seg 2: L1 [45..95] (Mid, exit at 95m >= 80m from L0 entry) -> J2
            //   Seg 3: L2 [100..160] (BoundaryExit, exit at 160m >= 80m from L0 entry)
            // Plus a short nearby exit branch from J1:
            //   Seg 4: L3 [45..65] (BoundaryExit, exit at 65m < 80m from L0 entry)
            var desc = new TrafficMapDescriptor();
            desc.Segments.Add(new TrafficSegmentDescriptor { SegmentId = 1, RoadClass = TrafficRoadClass.Primary, SpeedLimitMps = 13.9f });
            desc.Segments.Add(new TrafficSegmentDescriptor { SegmentId = 2, RoadClass = TrafficRoadClass.Primary, SpeedLimitMps = 13.9f });
            desc.Segments.Add(new TrafficSegmentDescriptor { SegmentId = 3, RoadClass = TrafficRoadClass.Primary, SpeedLimitMps = 13.9f });
            desc.Segments.Add(new TrafficSegmentDescriptor { SegmentId = 4, RoadClass = TrafficRoadClass.Primary, SpeedLimitMps = 13.9f });

            TrafficLaneDescriptor Make(string id, long seg, Vector3 a, Vector3 b, bool entry = false, bool exit = false)
            {
                Vector3 fwd = (b - a).normalized;
                return new TrafficLaneDescriptor
                {
                    LaneId = id,
                    ParentSegmentId = seg,
                    RelativeLaneIndex = 0,
                    TravelDirection = 1,
                    Width = 3.6f,
                    SpeedLimitMps = 13.9f,
                    AllowedTurnMask = 0xFFu,
                    CenterlinePoints = new List<Vector3> { a, (a + b) * 0.5f, b },
                    EntryPosition = a,
                    ExitPosition = b,
                    EntryForward = fwd,
                    ExitForward = fwd,
                    IsBoundaryEntry = entry,
                    IsBoundaryExit = exit
                };
            }

            var l0 = Make("L0", 1, new Vector3(0, 0, 0), new Vector3(40, 0, 0), entry: true);
            var l1 = Make("L1", 2, new Vector3(45, 0, 0), new Vector3(95, 0, 0));
            var l2 = Make("L2", 3, new Vector3(100, 0, 0), new Vector3(160, 0, 0), exit: true);
            var l3 = Make("L3", 4, new Vector3(45, 0, 10), new Vector3(65, 0, 10), exit: true);

            l0.SuccessorLaneIds.Add("L1");
            l0.SuccessorLaneIds.Add("L3");
            l1.SuccessorLaneIds.Add("L2");

            desc.Lanes.AddRange(new[] { l0, l1, l2, l3 });
            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 1,
                Position = new Vector3(42.5f, 0, 0),
                IncomingLaneIds = new List<string> { "L0" },
                OutgoingLaneIds = new List<string> { "L1", "L3" }
            });
            desc.Junctions.Add(new TrafficJunctionDescriptor
            {
                JunctionId = 2,
                Position = new Vector3(97.5f, 0, 0),
                IncomingLaneIds = new List<string> { "L1" },
                OutgoingLaneIds = new List<string> { "L2" }
            });
            return desc;
        }

        [Test]
        public void OdSampler_ReachabilityPartitionsDistantExitsAndCachesResult()
        {
            using var graph = TrafficGraphBuilder.Build(BuildCorridorDescriptor(), Allocator.Persistent);
            var sampler = new TrafficOriginDestinationSampler();

            ReachableTargets fromL0 = sampler.GetReachableTargets(graph, originLane: 0, VehicleType.Car);
            // L2 exit is at 160m (>=80m from L0 entry at 0m), while L3 exit is at ~65.8m (<80m).
            // Distant pool must select strictly L2 (index 2).
            Assert.AreEqual(1, fromL0.BoundaryExits.Length);
            Assert.AreEqual(2, fromL0.BoundaryExits[0]);
            Assert.Contains(1, fromL0.DrivableLanes);
            Assert.Contains(2, fromL0.DrivableLanes);

            // Second lookup returns exact cached arrays
            ReachableTargets cached = sampler.GetReachableTargets(graph, originLane: 0, VehicleType.Car);
            Assert.AreSame(fromL0.BoundaryExits, cached.BoundaryExits);
            Assert.AreSame(fromL0.DrivableLanes, cached.DrivableLanes);

            // From L1 (entry at 45m), L2 exit is at 160m (115m >= 80m)
            ReachableTargets fromL1 = sampler.GetReachableTargets(graph, originLane: 1, VehicleType.Motorbike);
            Assert.AreEqual(1, fromL1.BoundaryExits.Length);
            Assert.AreEqual(2, fromL1.BoundaryExits[0]);
        }

        [Test]
        public void FleetSpawner_ManualSpawn_ConsumesZeroRngAndIsDeterministic()
        {
            var config = TrafficConfig.Default;
            using var graph = TrafficGraphBuilder.Build(BuildCorridorDescriptor(), Allocator.Persistent);
            using var state = new TrafficSimulationState(graph, config, capacity: 16, Allocator.Persistent);
            using var pathfinder = new TrafficPathfinder(graph.Lanes.Length, Allocator.Persistent);
            var pathBatch = new NativeArray<PathfindRequest>(16, Allocator.TempJob);
            try
            {
                var rngBefore = new Unity.Mathematics.Random(123456u);
                uint rngStateSnapshot = rngBefore.state;
                uint tripCounter = 0u;

                var spawner = new TrafficFleetSpawner();
                int slot = spawner.SpawnVehicleManual(
                    graph, state, pathfinder, pathBatch, in config,
                    ref tripCounter, _ => 0f,
                    VehicleType.Car, laneIndex: 0, distanceAlongLane: 10f, initialSpeed: 5f,
                    subLaneIndex: 0, destinationLaneIndex: 2, computeAStarRoute: true);

                Assert.AreEqual(0, slot);
                Assert.AreEqual(rngStateSnapshot, rngBefore.state, "Manual spawn must never touch RNG");
                Assert.AreEqual(2u, tripCounter, "TripId + A* seed increment tripCounter deterministically");
                Assert.AreEqual(1, state.Active[slot]);
                Assert.AreEqual(1.0f, state.Behavior[slot].SpeedPreference, 1e-5f);
                Assert.AreEqual(1.0f, state.Behavior[slot].ColorTint, 1e-5f);
                Assert.AreEqual(0, state.Behavior[slot].RecklessFlag);
                Assert.GreaterOrEqual(state.RouteHeaders[slot].RouteLength, 2);
                Assert.AreEqual(2, state.RouteHeaders[slot].DestinationLaneIndex);
            }
            finally
            {
                pathBatch.Dispose();
            }
        }

        [Test]
        public void InitialFleetPlacement_SeededDeterminism_MatchesAcrossRepeatedRuns()
        {
            using var graph = TrafficGraphBuilder.Build(BuildCorridorDescriptor(), Allocator.Persistent);

            void RunSeeded(bool randomizeInitialFleet, bool strictBoundary, out VehicleType[] types, out int[] lanes, out float[] dists, out uint finalRng, out uint finalTrip)
            {
                var config = TrafficConfig.Default;
                config.RandomizeInitialFleet = randomizeInitialFleet;
                config.StrictBoundaryToBoundaryFlow = strictBoundary;

                using var state = new TrafficSimulationState(graph, config, capacity: 16, Allocator.Persistent);
                using var pathfinder = new TrafficPathfinder(graph.Lanes.Length, Allocator.Persistent);
                var pathBatch = new NativeArray<PathfindRequest>(16, Allocator.TempJob);
                try
                {
                    var rng = new Unity.Mathematics.Random(98765u);
                    uint tripCounter = 0u;
                    var spawner = new TrafficFleetSpawner();

                    spawner.SpawnInitialVehicles(
                        graph, state, pathfinder, pathBatch, in config,
                        globalMaxSpeedMps: 15f, ref rng, ref tripCounter, _ => 0f, count: 6);

                    types = new VehicleType[state.Capacity];
                    lanes = new int[state.Capacity];
                    dists = new float[state.Capacity];
                    for (int i = 0; i < state.Capacity; i++)
                    {
                        types[i] = state.Types[i];
                        lanes[i] = state.Active[i] != 0 ? state.Kinematics[i].LaneIndex : -1;
                        dists[i] = state.Active[i] != 0 ? state.Kinematics[i].DistanceAlongLane : -1f;
                    }
                    finalRng = rng.state;
                    finalTrip = tripCounter;
                }
                finally
                {
                    pathBatch.Dispose();
                }
            }

            // 1. RandomizeInitialFleet mode (SAT OBB)
            RunSeeded(true, false, out var tA, out var lA, out var dA, out uint rA, out uint cA);
            RunSeeded(true, false, out var tB, out var lB, out var dB, out uint rB, out uint cB);
            Assert.AreEqual(rA, rB);
            Assert.AreEqual(cA, cB);
            CollectionAssert.AreEqual(tA, tB);
            CollectionAssert.AreEqual(lA, lB);
            CollectionAssert.AreEqual(dA, dB);

            // 2. StrictBoundaryToBoundaryFlow mode
            RunSeeded(false, true, out tA, out lA, out dA, out rA, out cA);
            RunSeeded(false, true, out tB, out lB, out dB, out rB, out cB);
            Assert.AreEqual(rA, rB);
            Assert.AreEqual(cA, cB);
            CollectionAssert.AreEqual(tA, tB);
            CollectionAssert.AreEqual(lA, lB);
            CollectionAssert.AreEqual(dA, dB);

            // 3. Default core-drivable cursor-packed mode
            RunSeeded(false, false, out tA, out lA, out dA, out rA, out cA);
            RunSeeded(false, false, out tB, out lB, out dB, out rB, out cB);
            Assert.AreEqual(rA, rB);
            Assert.AreEqual(cA, cB);
            CollectionAssert.AreEqual(tA, tB);
            CollectionAssert.AreEqual(lA, lB);
            CollectionAssert.AreEqual(dA, dB);
        }
    }
}
