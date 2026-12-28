using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using Unity.Collections;

namespace Project.WorldStreaming.Simulation
{
    public sealed class TrafficGraphEpoch : IDisposable
    {
        public int EpochNumber { get; }
        public int TopologyRevision { get; }
        public IReadOnlyList<ChunkCoord> ActiveChunks { get; }
        public TrafficGraphData Graph { get; private set; }
        public bool IsTransferred { get; private set; }

        internal TrafficGraphEpoch(
            int epochNumber,
            int topologyRevision,
            IReadOnlyList<ChunkCoord> activeChunks,
            TrafficGraphData graph)
        {
            EpochNumber = epochNumber;
            TopologyRevision = topologyRevision;
            ActiveChunks = activeChunks;
            Graph = graph;
        }

        /// <summary>
        /// Transfers ownership of <see cref="Graph"/> to <see cref="TrafficSimulationEngine"/> so
        /// disposing this wrapper will not double-dispose the live engine graph.
        /// </summary>
        public TrafficGraphData TakeGraphOwnership()
        {
            if (IsTransferred) throw new InvalidOperationException("TrafficGraphEpoch ownership was already transferred.");
            IsTransferred = true;
            TrafficGraphData g = Graph;
            Graph = null;
            return g;
        }

        public void Dispose()
        {
            if (!IsTransferred && Graph != null)
            {
                Graph.Dispose();
                Graph = null;
            }
        }
    }

    /// <summary>
    /// Compiles a stitched <see cref="CrossChunkTopologyGraph"/> window into an immutable, Burst-ready
    /// <see cref="TrafficGraphEpoch"/> ready for step-boundary swap into <see cref="TrafficSimulationEngine"/>.
    /// </summary>
    public sealed class TrafficGraphEpochBuilder
    {
        private int _nextEpochNumber = 1;

        public TrafficGraphEpoch BuildEpoch(
            CrossChunkTopologyGraph topology,
            IReadOnlyList<ChunkCoord> activeWindow,
            Allocator allocator = Allocator.Persistent)
        {
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (activeWindow == null || activeWindow.Count == 0) return null;

            RoadNetworkData stitched = topology.BuildStitchedNetwork(activeWindow);
            if (stitched.Lanes == null || stitched.Lanes.Count == 0) return null;

            TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(stitched, applyWidthTaper: true);
            if (descriptor == null || descriptor.Lanes == null || descriptor.Lanes.Count == 0) return null;

            TrafficGraphData graph = TrafficGraphBuilder.Build(descriptor, allocator);
            var snapshotChunks = new List<ChunkCoord>(activeWindow);
            return new TrafficGraphEpoch(_nextEpochNumber++, topology.TopologyRevision, snapshotChunks, graph);
        }
    }
}
