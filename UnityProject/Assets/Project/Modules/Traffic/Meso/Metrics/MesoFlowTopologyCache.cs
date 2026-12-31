using System;
using System.Collections.Generic;

namespace Project.Traffic.Meso
{
    /// <summary>Precomputed movement lookups and lane connectivity, independent of per-step counters.</summary>
    internal sealed class MesoFlowTopologyCache
    {
        private readonly Dictionary<MovementKey, int> _keyToTransition;
        private readonly bool[] _laneIsDedicated;
        private readonly bool[] _laneIsSingleExit;
        private readonly int[][] _regionMovements;
        private readonly int[][] _junctionMovements;

        public MesoFlowTopologyCache(TrafficGraphData graph, VoronoiRegionMap regionMap,
            MovementFlowStats[] movements, out int[][] predecessorLanes)
        {
            if (!graph.IsCreated)
            {
                _keyToTransition = new Dictionary<MovementKey, int>();
                _laneIsDedicated = Array.Empty<bool>();
                _laneIsSingleExit = Array.Empty<bool>();
                _regionMovements = Array.Empty<int[]>();
                _junctionMovements = Array.Empty<int[]>();
                predecessorLanes = Array.Empty<int[]>();
                return;
            }

            int laneCount = graph.Lanes.Length;
            int junctionCount = graph.Junctions.Length;
            int movementCount = movements.Length;
            _keyToTransition = new Dictionary<MovementKey, int>(movementCount);
            _laneIsDedicated = new bool[laneCount];
            _laneIsSingleExit = new bool[laneCount];

            // Precompute lane dedicated vs shared classification
            for (int l = 0; l < laneCount; l++)
            {
                LaneData lane = graph.Lanes[l];
                int tCount = lane.TransitionCount;
                if (tCount <= 0)
                {
                    _laneIsDedicated[l] = false;
                    _laneIsSingleExit[l] = false;
                    continue;
                }

                _laneIsSingleExit[l] = tCount == 1;
                byte firstTurn = graph.Transitions[lane.TransitionStart].TurnType;
                bool sameTurnType = true;
                int end = lane.TransitionStart + tCount;
                for (int t = lane.TransitionStart + 1; t < end; t++)
                {
                    if (graph.Transitions[t].TurnType != firstTurn)
                    {
                        sameTurnType = false;
                        break;
                    }
                }
                _laneIsDedicated[l] = sameTurnType;
            }

            // Build reverse predecessor adjacency lists (same-layer) and movement groupings
            var predLists = new List<int>[laneCount];
            for (int l = 0; l < laneCount; l++)
                predLists[l] = new List<int>(2);

            int regionCount = regionMap != null ? regionMap.RegionCount : 0;
            var regionMovLists = new List<int>[regionCount];
            for (int r = 0; r < regionCount; r++)
                regionMovLists[r] = new List<int>(8);

            var juncMovLists = new List<int>[junctionCount];
            for (int j = 0; j < junctionCount; j++)
                juncMovLists[j] = new List<int>(8);

            for (int t = 0; t < movementCount; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                int from = tr.FromLaneIndex;
                int to = tr.ToLaneIndex;
                int jIdx = tr.JunctionIndex;

                if (from >= 0 && from < laneCount && to >= 0 && to < laneCount)
                {
                    if (graph.Lanes[from].Layer == graph.Lanes[to].Layer && !predLists[to].Contains(from))
                    {
                        predLists[to].Add(from);
                    }
                }

                int regionId = regionMap != null ? regionMap.GetOwnerRegionForJunction(jIdx) : -1;
                var key = new MovementKey(jIdx, from, to, tr.TurnType);
                _keyToTransition[key] = t;

                bool dedicated = from >= 0 && from < laneCount && _laneIsDedicated[from];
                bool singleExit = from >= 0 && from < laneCount && _laneIsSingleExit[from];

                movements[t] = new MovementFlowStats
                {
                    Key = key,
                    TransitionIndex = t,
                    RegionId = regionId,
                    ApproachGroup = tr.ApproachGroup,
                    IsDedicatedLane = dedicated,
                    IsSingleExitLane = singleExit,
                    IsSharedLaneQueue = !dedicated,
                    SignalState = SignalColor.Green
                };

                if (regionId >= 0 && regionId < regionCount)
                    regionMovLists[regionId].Add(t);
                if (jIdx >= 0 && jIdx < junctionCount)
                    juncMovLists[jIdx].Add(t);
            }

            predecessorLanes = new int[laneCount][];
            for (int l = 0; l < laneCount; l++)
                predecessorLanes[l] = predLists[l].ToArray();

            _regionMovements = new int[regionCount][];
            for (int r = 0; r < regionCount; r++)
                _regionMovements[r] = regionMovLists[r].ToArray();

            _junctionMovements = new int[junctionCount][];
            for (int j = 0; j < junctionCount; j++)
                _junctionMovements[j] = juncMovLists[j].ToArray();
        }

        public bool TryGetTransition(MovementKey key, out int index) => _keyToTransition.TryGetValue(key, out index);

        public int[] ForRegion(int regionId) =>
            (uint)regionId < (uint)_regionMovements.Length ? _regionMovements[regionId] : Array.Empty<int>();

        public int[] ForJunction(int junctionIndex) =>
            (uint)junctionIndex < (uint)_junctionMovements.Length ? _junctionMovements[junctionIndex] : Array.Empty<int>();

        public bool IsLaneDedicated(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneIsDedicated.Length)
                return false;
            return _laneIsDedicated[laneIndex];
        }

        public bool IsLaneSingleExit(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneIsSingleExit.Length)
                return false;
            return _laneIsSingleExit[laneIndex];
        }
    }
}
