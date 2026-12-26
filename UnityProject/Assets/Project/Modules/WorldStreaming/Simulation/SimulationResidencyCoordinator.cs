using System;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;

namespace Project.WorldStreaming.Simulation
{
    /// <summary>
    /// Coordinates step-boundary epoch swaps between <see cref="CrossChunkTopologyGraph"/>,
    /// <see cref="SimulationResidencyWindow"/>, <see cref="TrafficGraphEpochBuilder"/>, and
    /// <see cref="TrafficSimulationEngine"/> while keeping Voronoi Meso independent of 256m chunks.
    /// </summary>
    public sealed class SimulationResidencyCoordinator
    {
        private readonly SimulationResidencyWindow _window;
        private readonly TrafficGraphEpochBuilder _epochBuilder = new TrafficGraphEpochBuilder();
        private readonly Func<TrafficGraphData, IMesoCoordinator> _mesoFactory;

        public int CurrentEpochNumber { get; private set; }
        public TrafficGraphMigrationResult LastMigrationResult { get; private set; }
        public int ActiveSimulationChunkCount => _window.ActiveChunkCount;

        public SimulationResidencyCoordinator(
            int minTicksBetweenRebuilds = 10,
            Func<TrafficGraphData, IMesoCoordinator> mesoFactory = null)
        {
            _window = new SimulationResidencyWindow(minTicksBetweenRebuilds);
            _mesoFactory = mesoFactory;
        }

        /// <summary>
        /// Evaluates simulation residency at a clean step boundary. If the active simulation chunk set
        /// changed and an engine is running, compiles epoch N+1 and migrates live vehicles atomically.
        /// Returns true if an epoch swap occurred.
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

            using (TrafficGraphEpoch epoch = _epochBuilder.BuildEpoch(topology, _window.ActiveChunks))
            {
                if (epoch == null || epoch.Graph == null || epoch.Graph.Lanes.Length == 0)
                {
                    return false;
                }

                TrafficGraphData newGraph = epoch.TakeGraphOwnership();
                LastMigrationResult = engine.SwapGraphAndMigrate(newGraph, _mesoFactory);
                CurrentEpochNumber = epoch.EpochNumber;
                _window.MarkEpochCommitted(topology.TopologyRevision);
                return true;
            }
        }

        public void Reset()
        {
            _window.Clear();
            CurrentEpochNumber = 0;
            LastMigrationResult = default;
        }
    }
}
