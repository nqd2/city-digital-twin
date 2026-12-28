using System.IO;
using NUnit.Framework;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class SimulationResidencyWindowTests
    {
        [Test]
        public void SimulationResidencyWindow_AppliesHysteresis_AndBuildsValidTrafficEpoch()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            var topology = new CrossChunkTopologyGraph();
            foreach (ChunkCoord c in source.AvailableChunks)
            {
                topology.RegisterChunk(source.LoadChunkAsync(c).GetAwaiter().GetResult());
            }

            var policy = ChunkResidencyPolicy.Default;
            policy.SimEnterRadiusMeters = 200f;
            policy.SimExitRadiusMeters = 260f;
            policy.HysteresisMarginMeters = 40f;

            var window = new SimulationResidencyWindow(minTicksBetweenRebuilds: 0);
            var epochBuilder = new TrafficGraphEpochBuilder();

            var anchor0 = new StreamingAnchorState(Vector3.zero);
            Assert.IsTrue(window.Evaluate(anchor0, grid, in policy, topology));
            Assert.Greater(window.ActiveChunkCount, 0);

            using (TrafficGraphEpoch epoch1 = epochBuilder.BuildEpoch(topology, window.ActiveChunks))
            {
                Assert.IsNotNull(epoch1);
                Assert.AreEqual(1, epoch1.EpochNumber);
                Assert.Greater(epoch1.Graph.Lanes.Length, 0);
                window.MarkEpochCommitted(topology.TopologyRevision);
            }

            // Small jitter within hysteresis band must NOT trigger a redundant rebuild
            var jitterAnchor = new StreamingAnchorState(new Vector3(8f, 0f, 5f));
            Assert.IsFalse(window.Evaluate(jitterAnchor, grid, in policy, topology),
                "Small anchor jitter within hysteresis must not trigger epoch rebuild.");
        }

        [Test]
        public void SimulationResidencyWindow_RetainsPendingWindowChangeAcrossDebounce_WhenAnchorStopsMoving()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            var topology = new CrossChunkTopologyGraph();
            foreach (ChunkCoord c in source.AvailableChunks)
            {
                topology.RegisterChunk(source.LoadChunkAsync(c).GetAwaiter().GetResult());
            }

            var policy = ChunkResidencyPolicy.Default;
            policy.SimEnterRadiusMeters = 140f;
            policy.SimExitRadiusMeters = 190f;
            policy.HysteresisMarginMeters = 24f;

            var window = new SimulationResidencyWindow(minTicksBetweenRebuilds: 5);

            // Initial commit at (-140, 0, -140)
            var startAnchor = new StreamingAnchorState(new Vector3(-140f, 0f, -140f));
            Assert.IsTrue(window.Evaluate(startAnchor, grid, in policy, topology));
            window.MarkEpochCommitted(topology.TopologyRevision);

            // Tick 1 (inside debounce window 1 < 5): anchor jumps to (+140, 0, +140) where desired chunk set differs!
            var movedAnchor = new StreamingAnchorState(new Vector3(140f, 0f, 140f));
            Assert.IsFalse(window.Evaluate(movedAnchor, grid, in policy, topology),
                "Tick 1 inside debounce interval must defer epoch rebuild.");

            // Ticks 2..4: anchor stays stationary at (+140, 0, +140), still debouncing
            for (int tick = 2; tick <= 4; tick++)
            {
                Assert.IsFalse(window.Evaluate(movedAnchor, grid, in policy, topology),
                    $"Tick {tick} inside debounce interval must continue deferring.");
            }

            // Tick 5: debounce interval has elapsed; the pending window change MUST fire even though anchor stopped moving!
            Assert.IsTrue(window.Evaluate(movedAnchor, grid, in policy, topology),
                "Pending desired window change during debounce was permanently forgotten once anchor stopped moving!");
        }

        [Test]
        public void SimulationScheduling_IgnoresPureLodReRegistration_CancelsTransientExcursion_HonorsSessionPause_AndReplays480StepsDeterministically()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            var topology = new CrossChunkTopologyGraph();
            foreach (ChunkCoord c in source.AvailableChunks)
            {
                source.TryGetImmediatePayload(c, out ChunkPayload p);
                topology.RegisterChunk(p);
            }

            // 1. Re-registering the exact same ChunkPayload (as happens on LOD0 <-> LOD1 build completion) must NOT bump TopologyRevision!
            int revBefore = topology.TopologyRevision;
            source.TryGetImmediatePayload(source.AvailableChunks[0], out ChunkPayload firstPayload);
            topology.RegisterChunk(firstPayload);
            Assert.AreEqual(revBefore, topology.TopologyRevision,
                "Pure visual LOD re-registration of identical payload must produce 0 topology revision increments.");

            // 2. Transient excursion inside debounce window returning to committed anchor must cancel pending swap (0 swaps)
            var policy = ChunkResidencyPolicy.Default;
            policy.SimEnterRadiusMeters = 145f;
            policy.SimExitRadiusMeters = 190f;
            policy.HysteresisMarginMeters = 24f;

            var window = new SimulationResidencyWindow(minTicksBetweenRebuilds: 5);
            var home = new StreamingAnchorState(new Vector3(-220f, 0f, -220f));
            Assert.IsTrue(window.Evaluate(home, grid, in policy, topology));
            window.MarkEpochCommitted(topology.TopologyRevision);

            // Step out to (+220, 0, +220) (disjoint from home's 190m hysteresis exit band) at tick 1,
            // then return home at tick 2 before debounce expires -> desired set matches committed set again -> 0 swaps!
            Assert.IsFalse(window.Evaluate(new StreamingAnchorState(new Vector3(220f, 0f, 220f)), grid, in policy, topology));
            for (int t = 2; t <= 6; t++)
            {
                Assert.IsFalse(window.Evaluate(home, grid, in policy, topology),
                    "Returning to committed chunk set during debounce must cancel redundant swap.");
            }

            // 3. Session pause & multi-substep pre-step gate contract
            using (var session = new Project.Traffic.TrafficSimulationSession())
            {
                var cfg = Project.Traffic.TrafficConfig.Default;
                cfg.RandomSeed = 12345u;
                Assert.IsTrue(session.Initialize(network, 12, 13.9f, cfg));

                int preStepCalls = 0;
                session.SetPreStepGate((_, __) => { preStepCalls++; return true; });

                session.SetPaused(true);
                Assert.AreEqual(0, session.Advance(0.05f, 1.0f, 1f / 30f));
                Assert.AreEqual(0, preStepCalls, "Paused session must invoke pre-step gate 0 times.");

                session.SetPaused(false);
                // Small delta < 1/30s -> 0 steps -> 0 gate calls
                Assert.AreEqual(0, session.Advance(0.005f, 1.0f, 1f / 30f));
                Assert.AreEqual(0, preStepCalls, "Render frame with 0 simulation substeps must invoke pre-step gate 0 times.");

                // 3 substeps in one frame -> 3 gate calls
                int ran = session.Advance(0.10f, 1.0f, 1f / 30f, maxSubSteps: 4);
                Assert.AreEqual(3, ran);
                Assert.AreEqual(3, preStepCalls, "Multi-substep frame must invoke pre-step gate before every actual simulation step.");
            }

            // 4. Two-run 480-step deterministic replay across reversed chunk registration order
            RunDeterministicSchedule(network, reverseChunkRegistration: false, out var epochsA, out var posHashA);
            RunDeterministicSchedule(network, reverseChunkRegistration: true, out var epochsB, out var posHashB);
            CollectionAssert.AreEqual(epochsA, epochsB, "Epoch sequence across 480 steps must not depend on worker registration order.");
            CollectionAssert.AreEqual(posHashA, posHashB, "Per-step vehicle poses and TripIds across 480 steps must replay identically.");

            // 5. Verify PopulationRecoveryGate non-resetting 60-step recovery clock
            var partialClimb = new System.Collections.Generic.List<int>();
            for (int i = 0; i < 65; i++)
            {
                // Step 0 drops to 140 (<144), steps 1..64 hover at 148 (>=144 so consecutive <144 is 1, but <152 for >60 steps -> MUST FAIL!)
                partialClimb.Add(i == 0 ? 140 : 148);
            }
            var failVerdict = Project.Diagnostics.Editor.Video.StreamingCaptureAudit.EvaluatePopulationRecoveryGate(partialClimb);
            Assert.IsFalse(failVerdict.Passed, "Climbing only to 144..151 without reaching 152 within 60 steps must fail.");

            var cleanRecover = new System.Collections.Generic.List<int> { 160, 138, 142, 149, 154, 160 };
            var passVerdict = Project.Diagnostics.Editor.Video.StreamingCaptureAudit.EvaluatePopulationRecoveryGate(cleanRecover);
            Assert.IsTrue(passVerdict.Passed);
            Assert.AreEqual(138, passVerdict.MinVehicleCount);
            Assert.AreEqual(2, passVerdict.MaxConsecutiveBelowThreshold);
        }

        private static void RunDeterministicSchedule(
            RoadNetworkData network,
            bool reverseChunkRegistration,
            out int[] stepEpochs,
            out ulong[] stepStateFingerprints)
        {
            const int steps = 480;
            const float dt = 1f / 30f;
            stepEpochs = new int[steps];
            stepStateFingerprints = new ulong[steps];

            var grid = new WorldChunkGrid(128f);
            var source = new RoadNetworkPartitionSource(network, grid);
            var topology = new CrossChunkTopologyGraph();
            var coords = source.AvailableChunks;

            if (!reverseChunkRegistration)
            {
                for (int i = 0; i < coords.Count; i++)
                {
                    source.TryGetImmediatePayload(coords[i], out ChunkPayload p);
                    topology.RegisterChunk(p);
                }
            }
            else
            {
                for (int i = coords.Count - 1; i >= 0; i--)
                {
                    source.TryGetImmediatePayload(coords[i], out ChunkPayload p);
                    topology.RegisterChunk(p);
                }
            }

            var policy = ChunkResidencyPolicy.Default;
            policy.SimEnterRadiusMeters = 150f;
            policy.SimExitRadiusMeters = 195f;
            policy.HysteresisMarginMeters = 22f;

            var cfg = Project.Traffic.TrafficConfig.Default;
            cfg.RandomSeed = 12345u;
            var desc = Project.Traffic.Adapters.OsmRoadNetworkMapAdapter.ToMapDescriptor(network);

            using (var engine = new Project.Traffic.TrafficSimulationEngine(desc, 35, 13.9f, cfg))
            {
                var coordinator = new SimulationResidencyCoordinator(minTicksBetweenRebuilds: 20);
                for (int s = 0; s < steps; s++)
                {
                    float t = s / (float)(steps - 1);
                    Vector3 pos = Vector3.Lerp(new Vector3(-140f, 0f, -140f), new Vector3(140f, 0f, 140f), t);
                    var anchor = new StreamingAnchorState(pos);

                    // Simulate spurious visual LOD payload re-registrations on every 7th step in Run B only
                    if (reverseChunkRegistration && (s % 7) == 0 && coords.Count > 0)
                    {
                        source.TryGetImmediatePayload(coords[s % coords.Count], out ChunkPayload p);
                        topology.RegisterChunk(p);
                    }

                    coordinator.TickAtStepBoundary(anchor, grid, in policy, topology, engine);
                    engine.Step(dt);

                    stepEpochs[s] = coordinator.CurrentEpochNumber;
                    ulong h = 14695981039346656037UL;
                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        uint tid = engine.State.Behavior[v].TripId;
                        var k = engine.State.Kinematics[v];
                        uint px = (uint)Mathf.RoundToInt(k.Position.x * 1000f);
                        uint pz = (uint)Mathf.RoundToInt(k.Position.z * 1000f);
                        h = (h ^ tid) * 1099511628211UL;
                        h = (h ^ (uint)k.LaneIndex) * 1099511628211UL;
                        h = (h ^ px) * 1099511628211UL;
                        h = (h ^ pz) * 1099511628211UL;
                    }
                    stepStateFingerprints[s] = h;
                }
            }
        }
    }
}
