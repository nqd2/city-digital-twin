using NUnit.Framework;
using Project.Traffic;
using UnityEngine;
using Random = Unity.Mathematics.Random;

namespace Project.Tests.EditMode
{
    public class StreamedTrafficDemandTests
    {
        private static TrafficMapDescriptor ParallelCorridors()
        {
            var map = new TrafficMapBuilder();
            for (int i = 0; i < 2; i++)
            {
                var road = i == 0 ? TrafficRoadClass.Primary : TrafficRoadClass.Residential;
                var middle = new Vector3(0f, 0f, i * 30f);
                map.AddRoadSegment(middle - Vector3.right * 600f, middle, 1, 0,
                    out var incoming, out _, roadClass: road);
                map.AddRoadSegment(middle, middle + Vector3.right * 600f, 1, 0,
                    out var outgoing, out _, roadClass: road);
                map.ConnectLanes(map.AddJunction(0, middle), incoming[0], outgoing[0]);
            }
            return map.Build();
        }

        [Test]
        public void RandomFleet_WeightsRealPositionsWithoutIncreasingTargetOrStarvingLocalStreets()
        {
            var config = TrafficConfig.Default;
            Assert.IsFalse(config.WeightDemandByRoadCapacity);
            config.RandomizeInitialFleet = true;
            config.WeightDemandByRoadCapacity = true;
            using var engine = new TrafficSimulationEngine(ParallelCorridors(), 500, 8.5f, config);
            Assert.AreEqual(500, engine.ActiveVehicleCount);
            int arterial = 0;
            int routed = 0;
            for (int i = 0; i < engine.State.Capacity; i++)
            {
                if (engine.State.Active[i] == 0) continue;
                Assert.AreEqual(1, engine.State.InstanceVisible[i]);
                int lane = engine.State.Kinematics[i].LaneIndex;
                if (lane < 2) arterial++;
                if (lane % 2 == 0)
                {
                    Assert.AreEqual(lane + 1, engine.State.RouteHeaders[i].DestinationLaneIndex);
                    Assert.AreEqual(2, engine.State.RouteHeaders[i].RouteLength);
                    routed++;
                }
            }
            Assert.That(arterial, Is.InRange(350, 499));
            Assert.Greater(routed, 0);
        }

        [Test]
        public void OngoingDemand_WeightsClearOriginsAndPreservesDrawCount()
        {
            using var graph = TrafficGraphBuilder.Build(ParallelCorridors());
            var config = TrafficConfig.Default;
            using var state = new TrafficSimulationState(graph, config, 16);
            for (int i = 0; i < graph.Lanes.Length; i++)
                state.LaneStats[i] = new LaneTrafficStats { TailClearance = graph.Lanes[i].Length };
            var sampler = new TrafficOriginDestinationSampler();
            var uniform = new Random(12345u);
            var weighted = uniform;
            int arterial = 0;
            for (int i = 0; i < 512; i++)
            {
                config.WeightDemandByRoadCapacity = false;
                sampler.PickOriginLaneWithClearance(graph, state, in config, ref uniform, out _, out _);
                config.WeightDemandByRoadCapacity = true;
                int lane = sampler.PickOriginLaneWithClearance(graph, state, in config, ref weighted, out _, out _);
                Assert.That(lane, Is.EqualTo(0).Or.EqualTo(2));
                if (lane == 0) arterial++;
            }
            Assert.AreEqual(uniform.state, weighted.state);
            Assert.That(arterial, Is.InRange(380, 511));
            state.LaneStats[0] = default;
            int clear = -1;
            for (int attempt = 0; attempt < 16 && clear < 0; attempt++)
                clear = sampler.PickOriginLaneWithClearance(graph, state, in config, ref weighted, out _, out _);
            Assert.AreEqual(2, clear);
        }

        [Test]
        public void Destinations_WeightOnlyReachableLanesAndDiscardOldIndicesAcrossGraphSwaps()
        {
            var map = new TrafficMapBuilder();
            map.AddRoadSegment(Vector3.left * 200f, Vector3.zero, 1, 0, out var incoming, out _);
            map.AddRoadSegment(Vector3.zero, Vector3.right * 200f, 1, 0, out var local, out _,
                roadClass: TrafficRoadClass.Residential);
            map.AddRoadSegment(Vector3.zero, Vector3.back * 200f, 1, 0, out var main, out _);
            var junction = map.AddJunction(0, Vector3.zero);
            map.ConnectLanes(junction, incoming[0], local[0]);
            map.ConnectLanes(junction, incoming[0], main[0], TrafficTurnDirection.Right);
            var descriptor = map.Build();
            descriptor.Metadata.RadiusMeters = 0f; // Both exit branches are outer endpoints of this non-circular fixture.
            using var fork = TrafficGraphBuilder.Build(descriptor);
            using var parallel = TrafficGraphBuilder.Build(ParallelCorridors());
            var config = TrafficConfig.Default;
            config.WeightDemandByRoadCapacity = true;
            var sampler = new TrafficOriginDestinationSampler();
            var rng = new Random(12345u);
            int arterial = 0;
            for (int i = 0; i < 512; i++)
            {
                int destination = sampler.PickDestinationLane(fork, in config, ref rng, 0);
                Assert.That(destination, Is.EqualTo(1).Or.EqualTo(2));
                if (destination == 2) arterial++;
            }
            Assert.That(arterial, Is.InRange(380, 511));
            CollectionAssert.AreEqual(new[] { 1 }, sampler.GetReachableTargets(parallel, 0, VehicleType.Motorbike).DrivableLanes);
            CollectionAssert.AreEquivalent(new[] { 1, 2 }, sampler.GetReachableTargets(fork, 0, VehicleType.Motorbike).DrivableLanes);
        }
    }
}
