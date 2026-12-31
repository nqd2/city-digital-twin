using System;
using System.Collections.Generic;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;

namespace Project.WorldStreaming.Simulation
{
    /// <summary>
    /// Coordinates step-boundary epoch swaps between <see cref="CrossChunkTopologyGraph"/>,
    /// <see cref="SimulationResidencyWindow"/>, <see cref="TraversalRetention"/>,
    /// <see cref="TrafficGraphEpochBuilder"/>, and <see cref="TrafficSimulationEngine"/>.
    /// Commits epoch numbers and window state only after candidate graph preparation and
    /// vehicle migration succeed completely.
    /// </summary>
    public sealed class SimulationResidencyCoordinator
    {
        private readonly SimulationResidencyWindow _window;
        private readonly TraversalRetention _retention = new TraversalRetention();
        private readonly TrafficGraphEpochBuilder _epochBuilder = new TrafficGraphEpochBuilder();
        private readonly List<ChunkCoord> _effectiveChunks = new List<ChunkCoord>();
        private readonly Func<TrafficGraphData, IMesoCoordinator> _mesoFactory;

        public int CurrentEpochNumber { get; private set; }
        public TrafficGraphMigrationResult LastMigrationResult { get; private set; }
        public TraversalRetentionDecision LastRetentionDecision { get; private set; }
        public TraversalRetention Retention => _retention;
        public SimulationResidencyWindow Window => _window;
        public int ActiveSimulationChunkCount =>
            _window.CommittedChunkCount > 0 ? _window.CommittedChunkCount : _window.ActiveChunkCount;

        public SimulationResidencyCoordinator(
            int minTicksBetweenRebuilds = 10,
            Func<TrafficGraphData, IMesoCoordinator> mesoFactory = null)
        {
            _window = new SimulationResidencyWindow(minTicksBetweenRebuilds);
            _mesoFactory = mesoFactory;
        }

        /// <summary>
        /// Evaluates simulation residency at a clean step boundary. If the desired simulation chunk set
        /// differs from the committed set (or retained chunks finished draining) and debounce permits,
        /// protects active junction traversals, compiles candidate epoch, and commits atomically.
        /// Returns true iff an epoch swap committed.
        /// </summary>
        public bool TickAtStepBoundary(
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy,
            CrossChunkTopologyGraph topology,
            TrafficSimulationEngine engine)
        {
            if (engine == null || !engine.IsInitialized) return false;
            if (!_window.Evaluate(anchor, grid, in policy, topology)) return false;

            LastRetentionDecision = _retention.PlanEffectiveWindow(_window.ActiveChunks, topology, engine, _effectiveChunks);
            if (!LastRetentionDecision.AllowCommit || _effectiveChunks.Count == 0)
            {
                return false;
            }

            // If adding retained traversal chunks produced the exact same effective set already committed
            // at the current topology revision, avoid a redundant no-op graph swap!
            if (CurrentEpochNumber > 0 && AreSortedEqual(_effectiveChunks, _window.CommittedChunks))
            {
                return false;
            }

            using (TrafficGraphEpoch epoch = _epochBuilder.BuildEpoch(topology, _effectiveChunks))
            {
                if (epoch == null || epoch.Graph == null || epoch.Graph.Lanes.Length == 0)
                {
                    return false;
                }

                TrafficGraphData candidateGraph = epoch.TakeGraphOwnership();
                TrafficGraphMigrationResult result;
                try
                {
                    result = engine.SwapGraphAndMigrate(candidateGraph, _mesoFactory);
                }
                catch
                {
                    // Ensure zero native leak if SwapGraphAndMigrate threw before taking ownership
                    if (!ReferenceEquals(engine.Graph, candidateGraph))
                    {
                        candidateGraph.Dispose();
                    }
                    throw;
                }

                LastMigrationResult = result;
                if (result.WasRejected)
                {
                    // Wait MinTicksBetweenRebuilds for active junction traversals to finish before rebuilding again.
                    _window.DeferAfterRejection();
                    return false;
                }

                CurrentEpochNumber++;
                _window.MarkEpochCommitted(topology.TopologyRevision, _effectiveChunks);
                return true;
            }
        }

        public void Reset()
        {
            _window.Clear();
            _retention.Reset();
            _effectiveChunks.Clear();
            CurrentEpochNumber = 0;
            LastMigrationResult = default;
            LastRetentionDecision = default;
        }

        private static bool AreSortedEqual(List<ChunkCoord> a, IReadOnlyList<ChunkCoord> b)
        {
            if (b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
