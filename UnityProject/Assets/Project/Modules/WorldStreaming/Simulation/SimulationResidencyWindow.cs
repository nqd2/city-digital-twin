using System;
using System.Collections.Generic;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.WorldStreaming.Simulation
{
    /// <summary>
    /// Tracks the active set of chunks participating in the live Burst traffic simulation window,
    /// decoupled from Visual LOD rings and Voronoi Meso regions, with hysteresis and debounce
    /// to prevent graph-rebuild thrashing at chunk borders.
    /// </summary>
    public sealed class SimulationResidencyWindow
    {
        private readonly HashSet<ChunkCoord> _activeChunks = new HashSet<ChunkCoord>();
        private readonly List<ChunkCoord> _sortedActiveChunks = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _candidateScratch = new List<ChunkCoord>();

        private int _lastBuiltTopologyRevision = -1;
        private int _ticksSinceLastCommit;

        public int MinTicksBetweenRebuilds { get; set; }
        public IReadOnlyList<ChunkCoord> ActiveChunks => _sortedActiveChunks;
        public int ActiveChunkCount => _sortedActiveChunks.Count;

        public SimulationResidencyWindow(int minTicksBetweenRebuilds = 0)
        {
            MinTicksBetweenRebuilds = Math.Max(0, minTicksBetweenRebuilds);
            _ticksSinceLastCommit = MinTicksBetweenRebuilds;
        }

        /// <summary>
        /// Evaluates which loaded topology chunks belong to the simulation window using
        /// <c>SimEnterRadiusMeters</c> and <c>SimExitRadiusMeters</c> hysteresis.
        /// Returns true if the active simulation window changed (or its topology updated)
        /// and is eligible for an epoch rebuild.
        /// </summary>
        public bool Evaluate(
            StreamingAnchorState anchor,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy,
            CrossChunkTopologyGraph topology)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (topology == null) throw new ArgumentNullException(nameof(topology));

            _ticksSinceLastCommit++;

            float enterRadius = policy.SimEnterRadiusMeters;
            float exitRadius = Mathf.Max(enterRadius + policy.HysteresisMarginMeters, policy.SimExitRadiusMeters);

            ChunkCoord anchorChunk = grid.WorldToChunk(anchor.Position);
            int scanRadius = Mathf.Max(1, Mathf.CeilToInt((exitRadius + grid.ChunkSizeMeters) / grid.ChunkSizeMeters));
            grid.CollectChunksInRadius(anchorChunk, scanRadius, _candidateScratch);

            bool membershipChanged = false;

            // 1. Add loaded chunks entering SimEnterRadiusMeters
            for (int i = 0; i < _candidateScratch.Count; i++)
            {
                ChunkCoord coord = _candidateScratch[i];
                if (!topology.ContainsChunk(coord)) continue;
                if (_activeChunks.Contains(coord)) continue;

                float dist = Mathf.Sqrt(grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist <= enterRadius)
                {
                    _activeChunks.Add(coord);
                    membershipChanged = true;
                }
            }

            // 2. Remove chunks that unloaded from topology OR exited SimExitRadiusMeters
            var toRemove = new List<ChunkCoord>();
            foreach (ChunkCoord coord in _activeChunks)
            {
                if (!topology.ContainsChunk(coord))
                {
                    toRemove.Add(coord);
                    continue;
                }

                float dist = Mathf.Sqrt(grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist > exitRadius)
                {
                    toRemove.Add(coord);
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                _activeChunks.Remove(toRemove[i]);
                membershipChanged = true;
            }

            if (membershipChanged)
            {
                _sortedActiveChunks.Clear();
                _sortedActiveChunks.AddRange(_activeChunks);
                _sortedActiveChunks.Sort();
            }

            bool topologyChanged = topology.TopologyRevision != _lastBuiltTopologyRevision;
            if (!membershipChanged && !topologyChanged) return false;
            if (_sortedActiveChunks.Count == 0) return false;
            if (_ticksSinceLastCommit < MinTicksBetweenRebuilds) return false;

            return true;
        }

        public void MarkEpochCommitted(int topologyRevision)
        {
            _lastBuiltTopologyRevision = topologyRevision;
            _ticksSinceLastCommit = 0;
        }

        public void Clear()
        {
            _activeChunks.Clear();
            _sortedActiveChunks.Clear();
            _lastBuiltTopologyRevision = -1;
            _ticksSinceLastCommit = MinTicksBetweenRebuilds;
        }
    }
}
