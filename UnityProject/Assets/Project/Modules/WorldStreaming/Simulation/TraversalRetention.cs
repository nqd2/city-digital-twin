using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.Traffic;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;

namespace Project.WorldStreaming.Simulation
{
    public readonly struct TraversalRetentionDecision
    {
        public readonly bool AllowCommit;
        public readonly int RetainedChunkCount;
        public readonly int DependentVehicleCount;
        public readonly long EstimatedRetainedBytes;
        public readonly int MaxRetainedStepAge;
        public readonly int ConsecutiveNoProgressSteps;
        public readonly bool HasStuckWarning;
        public readonly bool HasFailedStuckLimit;
        public readonly string DeferReason;

        public TraversalRetentionDecision(
            bool allowCommit,
            int retainedChunkCount,
            int dependentVehicleCount,
            long estimatedRetainedBytes,
            int maxRetainedStepAge,
            int consecutiveNoProgressSteps,
            bool hasStuckWarning,
            bool hasFailedStuckLimit,
            string deferReason)
        {
            AllowCommit = allowCommit;
            RetainedChunkCount = retainedChunkCount;
            DependentVehicleCount = dependentVehicleCount;
            EstimatedRetainedBytes = estimatedRetainedBytes;
            MaxRetainedStepAge = maxRetainedStepAge;
            ConsecutiveNoProgressSteps = consecutiveNoProgressSteps;
            HasStuckWarning = hasStuckWarning;
            HasFailedStuckLimit = hasFailedStuckLimit;
            DeferReason = deferReason ?? string.Empty;
        }
    }

    /// <summary>
    /// Protects active junction traversals across simulation window shrinks by temporarily retaining
    /// the unique owning chunks of incoming/outgoing lanes and junctions until turning vehicles clear
    /// the curve, bounded strictly by simulation step counts and chunk budgets (never wall-clock time).
    /// </summary>
    public sealed class TraversalRetention
    {
        public const int DefaultMaxRetainedChunks = 8;
        public const int DefaultWarnAgeSteps = 150;
        public const int DefaultFailNoProgressSteps = 300;
        private const float StopLineCommitDistanceMeters = 2.5f;

        private readonly Dictionary<ChunkCoord, int> _retainedStepAge = new Dictionary<ChunkCoord, int>();
        private readonly HashSet<ChunkCoord> _desiredLookup = new HashSet<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _neededExtraChunks = new HashSet<ChunkCoord>();
        private readonly HashSet<uint> _dependentTrips = new HashSet<uint>();
        private readonly List<ChunkCoord> _staleScratch = new List<ChunkCoord>();

        private int _lastDependentCount;
        private int _consecutiveNoProgressSteps;

        public int MaxRetainedChunks { get; set; } = DefaultMaxRetainedChunks;
        public int WarnAgeSteps { get; set; } = DefaultWarnAgeSteps;
        public int FailNoProgressSteps { get; set; } = DefaultFailNoProgressSteps;

        public int CurrentRetainedChunkCount => _retainedStepAge.Count;
        public int ConsecutiveNoProgressSteps => _consecutiveNoProgressSteps;

        /// <summary>
        /// Advances step-based retention ages and computes the effective simulation window
        /// (<paramref name="desiredChunks"/> unioned with required unique traversal chunks).
        /// If required extra chunks exceed <see cref="MaxRetainedChunks"/>, returns <c>AllowCommit = false</c>
        /// so the caller keeps the last committed graph without dropping protected vehicles.
        /// </summary>
        public TraversalRetentionDecision PlanEffectiveWindow(
            IReadOnlyList<ChunkCoord> desiredChunks,
            CrossChunkTopologyGraph topology,
            TrafficSimulationEngine engine,
            List<ChunkCoord> effectiveOutput)
        {
            if (desiredChunks == null) throw new ArgumentNullException(nameof(desiredChunks));
            if (topology == null) throw new ArgumentNullException(nameof(topology));
            if (effectiveOutput == null) throw new ArgumentNullException(nameof(effectiveOutput));

            effectiveOutput.Clear();
            _desiredLookup.Clear();
            for (int i = 0; i < desiredChunks.Count; i++)
            {
                _desiredLookup.Add(desiredChunks[i]);
                effectiveOutput.Add(desiredChunks[i]);
            }

            _neededExtraChunks.Clear();
            _dependentTrips.Clear();

            if (engine != null && engine.IsInitialized && engine.Graph != null && engine.Graph.IsCreated)
            {
                CollectProtectedTraversalChunks(engine, topology);
            }

            // Drop any previously retained chunks that are no longer needed or are back inside desiredChunks
            _staleScratch.Clear();
            foreach (var kv in _retainedStepAge)
            {
                if (!_neededExtraChunks.Contains(kv.Key))
                {
                    _staleScratch.Add(kv.Key);
                }
            }
            for (int i = 0; i < _staleScratch.Count; i++)
            {
                _retainedStepAge.Remove(_staleScratch[i]);
            }

            int maxAge = 0;
            long estimatedBytes = 0L;
            foreach (ChunkCoord c in _neededExtraChunks)
            {
                int age = _retainedStepAge.TryGetValue(c, out int prevAge) ? prevAge + 1 : 1;
                _retainedStepAge[c] = age;
                if (age > maxAge) maxAge = age;

                if (topology.TryGetPayload(c, out ChunkPayload payload) && payload?.OwnedNetwork != null)
                {
                    estimatedBytes += EstimateTopologyBytes(payload.OwnedNetwork);
                }
            }

            int depCount = _dependentTrips.Count;
            if (_neededExtraChunks.Count == 0)
            {
                _consecutiveNoProgressSteps = 0;
                _lastDependentCount = 0;
            }
            else if (_lastDependentCount > 0 && depCount >= _lastDependentCount)
            {
                _consecutiveNoProgressSteps++;
            }
            else
            {
                _consecutiveNoProgressSteps = 0;
                _lastDependentCount = depCount;
            }
            if (_lastDependentCount == 0 && depCount > 0)
            {
                _lastDependentCount = depCount;
            }

            bool warn = maxAge > WarnAgeSteps || _consecutiveNoProgressSteps > WarnAgeSteps;
            bool failedStuck = _consecutiveNoProgressSteps >= FailNoProgressSteps;

            if (_neededExtraChunks.Count > MaxRetainedChunks)
            {
                effectiveOutput.Clear();
                return new TraversalRetentionDecision(
                    allowCommit: false,
                    retainedChunkCount: _neededExtraChunks.Count,
                    dependentVehicleCount: depCount,
                    estimatedRetainedBytes: estimatedBytes,
                    maxRetainedStepAge: maxAge,
                    consecutiveNoProgressSteps: _consecutiveNoProgressSteps,
                    hasStuckWarning: warn,
                    hasFailedStuckLimit: failedStuck,
                    deferReason: $"Retained chunk demand ({_neededExtraChunks.Count}) exceeds MaxRetainedChunks ({MaxRetainedChunks}); holding committed epoch until vehicles clear junctions.");
            }

            foreach (ChunkCoord extra in _neededExtraChunks)
            {
                effectiveOutput.Add(extra);
            }
            effectiveOutput.Sort();

            return new TraversalRetentionDecision(
                allowCommit: true,
                retainedChunkCount: _neededExtraChunks.Count,
                dependentVehicleCount: depCount,
                estimatedRetainedBytes: estimatedBytes,
                maxRetainedStepAge: maxAge,
                consecutiveNoProgressSteps: _consecutiveNoProgressSteps,
                hasStuckWarning: warn,
                hasFailedStuckLimit: failedStuck,
                deferReason: string.Empty);
        }

        public void Reset()
        {
            _retainedStepAge.Clear();
            _desiredLookup.Clear();
            _neededExtraChunks.Clear();
            _dependentTrips.Clear();
            _lastDependentCount = 0;
            _consecutiveNoProgressSteps = 0;
        }

        private void CollectProtectedTraversalChunks(TrafficSimulationEngine engine, CrossChunkTopologyGraph topology)
        {
            TrafficGraphData graph = engine.Graph;
            TrafficSimulationState state = engine.State;
            int cap = state.Capacity;
            int laneCount = graph.Lanes.Length;
            int trCount = graph.Transitions.Length;
            int juncCount = graph.Junctions.Length;

            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;

                VehicleKinematics kin = state.Kinematics[v];
                VehicleBehaviorState beh = state.Behavior[v];
                if (kin.LaneIndex < 0 || kin.LaneIndex >= laneCount) continue;

                int activeTr = -1;
                if (kin.TransitionIndex >= 0 && kin.TransitionIndex < trCount)
                {
                    activeTr = kin.TransitionIndex;
                }
                else if (beh.PlannedTransitionIndex >= 0 && beh.PlannedTransitionIndex < trCount)
                {
                    LaneData curLane = graph.Lanes[kin.LaneIndex];
                    if ((curLane.Length - kin.DistanceAlongLane) <= StopLineCommitDistanceMeters && kin.Speed > 0.25f)
                    {
                        activeTr = beh.PlannedTransitionIndex;
                    }
                }

                if (activeTr < 0) continue;

                LaneTransition tr = graph.Transitions[activeTr];
                if (tr.FromLaneIndex < 0 || tr.FromLaneIndex >= laneCount ||
                    tr.ToLaneIndex < 0 || tr.ToLaneIndex >= laneCount)
                {
                    continue;
                }

                long inSegId = graph.Lanes[tr.FromLaneIndex].ParentSegmentId;
                long outSegId = graph.Lanes[tr.ToLaneIndex].ParentSegmentId;

                bool hasIn = topology.TryGetSegmentOwner(inSegId, out ChunkCoord inChunk);
                bool hasOut = topology.TryGetSegmentOwner(outSegId, out ChunkCoord outChunk);
                bool hasJunc = false;
                ChunkCoord juncChunk = default;
                if (tr.JunctionIndex >= 0 && tr.JunctionIndex < juncCount)
                {
                    ulong juncId = graph.Junctions[tr.JunctionIndex].JunctionId;
                    hasJunc = topology.TryGetJunctionOwner(juncId, out juncChunk);
                }

                bool inDesired = hasIn && _desiredLookup.Contains(inChunk);
                bool outDesired = hasOut && _desiredLookup.Contains(outChunk);
                bool juncDesired = hasJunc && _desiredLookup.Contains(juncChunk);

                // Only retain extra chunks for junctions straddling the active window boundary.
                // When the entire junction (incoming, outgoing, and node) has already exited
                // desiredChunks, VehicleMigrationMap retires the off-screen vehicle cleanly
                // without dragging distant chunks behind the camera into a retention deadlock.
                if (!inDesired && !outDesired && !juncDesired)
                {
                    continue;
                }

                bool needsAnyOutside = false;
                if (hasIn && !inDesired)
                {
                    _neededExtraChunks.Add(inChunk);
                    needsAnyOutside = true;
                }

                if (hasOut && !outDesired)
                {
                    _neededExtraChunks.Add(outChunk);
                    needsAnyOutside = true;
                }

                if (hasJunc && !juncDesired)
                {
                    _neededExtraChunks.Add(juncChunk);
                    needsAnyOutside = true;
                }

                if (needsAnyOutside)
                {
                    _dependentTrips.Add(beh.TripId);
                }
            }
        }

        private static long EstimateTopologyBytes(RoadNetworkData net)
        {
            long segs = net.Segments != null ? net.Segments.Count * 256L : 0L;
            long lanes = net.Lanes != null ? net.Lanes.Count * 192L : 0L;
            long juncs = net.Junctions != null ? net.Junctions.Count * 256L : 0L;
            return segs + lanes + juncs;
        }
    }
}
