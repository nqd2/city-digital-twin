using System;
using System.Collections.Generic;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using UnityEngine;

namespace Project.WorldStreaming.Simulation
{
    /// <summary>
    /// Tracks the desired vs committed set of chunks participating in the live Burst traffic
    /// simulation window, decoupled from visual LOD rings and background mesh worker completion.
    /// Retains pending changes across debounce intervals and cancels transient excursions that
    /// return to the committed window before the debounce interval expires.
    /// </summary>
    public sealed class SimulationResidencyWindow
    {
        private readonly HashSet<ChunkCoord> _desiredChunks = new HashSet<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _dependencyScratch = new HashSet<ChunkCoord>();
        private readonly List<ChunkCoord> _sortedDesiredChunks = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _sortedCommittedChunks = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _candidateScratch = new List<ChunkCoord>();
        private readonly List<ChunkCoord> _removeScratch = new List<ChunkCoord>();

        private int _lastCommittedTopologyRevision = -1;
        private int _ticksSinceLastCommit;
        private bool _hasCommittedWindow;

        public int MinTicksBetweenRebuilds { get; set; }

        /// <summary>
        /// Desired simulation chunk set computed by hysteresis (sorted deterministically).
        /// </summary>
        public IReadOnlyList<ChunkCoord> ActiveChunks => _sortedDesiredChunks;

        /// <summary>
        /// Last successfully committed simulation chunk set (sorted deterministically).
        /// </summary>
        public IReadOnlyList<ChunkCoord> CommittedChunks => _sortedCommittedChunks;

        public int ActiveChunkCount => _sortedDesiredChunks.Count;
        public int CommittedChunkCount => _sortedCommittedChunks.Count;
        public bool HasPendingDifference => !AreSortedListsEqual(_sortedDesiredChunks, _sortedCommittedChunks);

        public SimulationResidencyWindow(int minTicksBetweenRebuilds = 0)
        {
            MinTicksBetweenRebuilds = Math.Max(0, minTicksBetweenRebuilds);
            _ticksSinceLastCommit = MinTicksBetweenRebuilds;
        }

        /// <summary>
        /// Evaluates which loaded topology chunks belong to the desired simulation window using
        /// <c>SimEnterRadiusMeters</c> and <c>SimExitRadiusMeters</c> hysteresis, and compares
        /// the desired set against the last committed set.
        /// Returns true iff a swap is needed and the step-based debounce interval has elapsed.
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

            bool desiredMutated = false;

            // 1. Add loaded chunks entering SimEnterRadiusMeters
            for (int i = 0; i < _candidateScratch.Count; i++)
            {
                ChunkCoord coord = _candidateScratch[i];
                if (!topology.ContainsChunk(coord)) continue;
                if (_desiredChunks.Contains(coord)) continue;

                float dist = Mathf.Sqrt(grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist <= enterRadius)
                {
                    _desiredChunks.Add(coord);
                    desiredMutated = true;
                }
            }

            // 2. Remove chunks that unloaded from topology OR exited SimExitRadiusMeters
            _removeScratch.Clear();
            foreach (ChunkCoord coord in _desiredChunks)
            {
                if (!topology.ContainsChunk(coord))
                {
                    _removeScratch.Add(coord);
                    continue;
                }

                float dist = Mathf.Sqrt(grid.GetChunkBounds(coord).DistanceSqToPointXZ(anchor.Position.x, anchor.Position.z));
                if (dist > exitRadius)
                {
                    _removeScratch.Add(coord);
                }
            }

            for (int i = 0; i < _removeScratch.Count; i++)
            {
                _desiredChunks.Remove(_removeScratch[i]);
                desiredMutated = true;
            }

            // 3. Include loaded OwnerDependencies of active window chunks so multi-chunk road segments stay present
            _dependencyScratch.Clear();
            foreach (ChunkCoord coord in _desiredChunks)
            {
                if (topology.TryGetPayload(coord, out Data.ChunkPayload p) && p.OwnerDependencies != null)
                {
                    for (int d = 0; d < p.OwnerDependencies.Count; d++)
                    {
                        ChunkCoord dep = p.OwnerDependencies[d];
                        if (topology.ContainsChunk(dep) && !_desiredChunks.Contains(dep))
                        {
                            _dependencyScratch.Add(dep);
                        }
                    }
                }
            }

            foreach (ChunkCoord dep in _dependencyScratch)
            {
                _desiredChunks.Add(dep);
                desiredMutated = true;
            }

            if (desiredMutated)
            {
                _sortedDesiredChunks.Clear();
                _sortedDesiredChunks.AddRange(_desiredChunks);
                _sortedDesiredChunks.Sort();
            }

            if (_sortedDesiredChunks.Count == 0) return false;

            bool differsFromCommitted = !_hasCommittedWindow || !AreSortedListsEqual(_sortedDesiredChunks, _sortedCommittedChunks);
            bool topologyContentChanged = !_hasCommittedWindow || topology.TopologyRevision != _lastCommittedTopologyRevision;

            if (!differsFromCommitted && !topologyContentChanged)
            {
                return false;
            }

            if (_hasCommittedWindow && _ticksSinceLastCommit < MinTicksBetweenRebuilds)
            {
                return false;
            }

            return true;
        }

        public void MarkEpochCommitted(int topologyRevision)
        {
            MarkEpochCommitted(topologyRevision, _sortedDesiredChunks);
        }

        public void MarkEpochCommitted(int topologyRevision, IReadOnlyList<ChunkCoord> committedEffectiveChunks)
        {
            _lastCommittedTopologyRevision = topologyRevision;
            _ticksSinceLastCommit = 0;
            _hasCommittedWindow = true;

            _sortedCommittedChunks.Clear();
            if (committedEffectiveChunks != null)
            {
                for (int i = 0; i < committedEffectiveChunks.Count; i++)
                {
                    _sortedCommittedChunks.Add(committedEffectiveChunks[i]);
                }
                _sortedCommittedChunks.Sort();
            }
        }

        public void DeferAfterRejection()
        {
            _ticksSinceLastCommit = 0;
        }

        public void Clear()
        {
            _desiredChunks.Clear();
            _sortedDesiredChunks.Clear();
            _sortedCommittedChunks.Clear();
            _lastCommittedTopologyRevision = -1;
            _hasCommittedWindow = false;
            _ticksSinceLastCommit = MinTicksBetweenRebuilds;
        }

        private static bool AreSortedListsEqual(List<ChunkCoord> a, List<ChunkCoord> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
