using System;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Measures per-lane local physical queues and propagates spillback upstream across
    /// connected same-layer predecessor lanes using cycle-safe memoization (zero GC alloc per step).
    /// </summary>
    internal sealed class LaneQueueEstimator
    {
        private const int MaxQueueVisitsPerRoot = 128;

        private readonly int _laneCount;
        private readonly float _stoppedSpeedThresholdMps;
        private readonly float _maxQueueTraceDistanceMeters;
        private readonly float _maxQueueGapMeters;
        private readonly int[][] _predecessorLanes;

        private readonly float[] _laneQueueLen;
        private readonly int[] _laneQueueCount;

        // Cycle-safe memoized upstream queue propagation buffers
        private readonly float[] _localQueueLen;
        private readonly int[] _localQueueCount;
        private readonly bool[] _localReachesEntry;
        private readonly int[] _visitStamp;
        private readonly int[] _memoStamp;
        private readonly float[] _memoQueueLen;
        private readonly int[] _memoQueueCount;
        private int _currentStamp;
        private int _currentStepStamp;
        private int _remainingVisitBudget;

        public LaneQueueEstimator(
            int laneCount,
            int[][] predecessorLanes,
            float stoppedSpeedThresholdMps,
            float maxQueueTraceDistanceMeters,
            float maxQueueGapMeters)
        {
            _laneCount = laneCount;
            _predecessorLanes = predecessorLanes ?? Array.Empty<int[]>();
            _stoppedSpeedThresholdMps = stoppedSpeedThresholdMps;
            _maxQueueTraceDistanceMeters = maxQueueTraceDistanceMeters;
            _maxQueueGapMeters = maxQueueGapMeters;

            _laneQueueLen = laneCount > 0 ? new float[laneCount] : Array.Empty<float>();
            _laneQueueCount = laneCount > 0 ? new int[laneCount] : Array.Empty<int>();
            _localQueueLen = laneCount > 0 ? new float[laneCount] : Array.Empty<float>();
            _localQueueCount = laneCount > 0 ? new int[laneCount] : Array.Empty<int>();
            _localReachesEntry = laneCount > 0 ? new bool[laneCount] : Array.Empty<bool>();
            _visitStamp = laneCount > 0 ? new int[laneCount] : Array.Empty<int>();
            _memoStamp = laneCount > 0 ? new int[laneCount] : Array.Empty<int>();
            _memoQueueLen = laneCount > 0 ? new float[laneCount] : Array.Empty<float>();
            _memoQueueCount = laneCount > 0 ? new int[laneCount] : Array.Empty<int>();
        }

        public void Reset()
        {
            Array.Clear(_laneQueueLen, 0, _laneQueueLen.Length);
            Array.Clear(_laneQueueCount, 0, _laneQueueCount.Length);
        }

        public void UpdateAllLanes(TrafficGraphData graph, TrafficSimulationState state)
        {
            _currentStepStamp++;
            if (_currentStepStamp == int.MaxValue)
            {
                Array.Clear(_memoStamp, 0, _memoStamp.Length);
                _currentStepStamp = 1;
            }

            for (int l = 0; l < _laneCount; l++)
            {
                ComputeLocalLaneQueue(graph, state, l);
            }

            for (int l = 0; l < _laneCount; l++)
            {
                ComputeLaneQueueUpstream(graph, l, out float qLen, out int qCount);
                _laneQueueLen[l] = qLen;
                _laneQueueCount[l] = qCount;
            }
        }

        public float GetLaneQueueLengthMeters(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueLen.Length)
                return 0f;
            return _laneQueueLen[laneIndex];
        }

        public int GetLaneQueueVehicleCount(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueCount.Length)
                return 0;
            return _laneQueueCount[laneIndex];
        }

        public static float GetDownstreamTailClearance(TrafficSimulationState state, int toLaneIndex)
        {
            if (state == null || !state.IsCreated || (uint)toLaneIndex >= (uint)state.LaneStats.Length)
                return 0f;
            return state.LaneStats[toLaneIndex].TailClearance;
        }

        /// <summary>
        /// Sums lane-level QueuedVehicleCount across unique incoming lanes referenced by movementIndices
        /// (avoids double-counting shared lanes that serve multiple movements).
        /// </summary>
        public int GetUniqueQueuedVehicleCount(int[] movementIndices, MovementFlowStats[] movements)
        {
            if (movementIndices == null || movementIndices.Length == 0 || _laneCount == 0)
                return 0;

            _currentStamp++;
            if (_currentStamp == int.MaxValue)
            {
                Array.Clear(_visitStamp, 0, _visitStamp.Length);
                _currentStamp = 1;
            }

            int total = 0;
            for (int i = 0; i < movementIndices.Length; i++)
            {
                int fromLane = movements[movementIndices[i]].Key.FromLaneIndex;
                if ((uint)fromLane >= (uint)_laneCount) continue;
                if (_visitStamp[fromLane] == _currentStamp) continue;

                _visitStamp[fromLane] = _currentStamp;
                total += _laneQueueCount[fromLane];
            }

            return total;
        }

        private void ComputeLocalLaneQueue(TrafficGraphData graph, TrafficSimulationState state, int laneIndex)
        {
            LaneData lane = graph.Lanes[laneIndex];
            float laneLen = math.max(0.01f, lane.Length);
            int start = state.LaneVehicleStart[laneIndex];
            int count = state.LaneVehicleCount[laneIndex];

            if (count == 0)
            {
                _localQueueLen[laneIndex] = 0f;
                _localQueueCount[laneIndex] = 0;
                _localReachesEntry[laneIndex] = false;
                return;
            }

            float prevRearDist = laneLen;
            int localQueued = 0;
            float localQueueLen = 0f;
            bool reachedStopLineQueue = false;

            // Walk backward from the stop line (highest DistanceAlongLane) toward lane entry (0).
            for (int i = count - 1; i >= 0; i--)
            {
                LaneVehicleEntry e = state.SortedLaneVehicles[start + i];
                if (e.Speed > _stoppedSpeedThresholdMps)
                {
                    if (localQueued > 0)
                    {
                        float movingFront = e.DistanceAlongLane + e.Length * 0.5f;
                        if (prevRearDist - movingFront > _maxQueueGapMeters)
                            break;
                    }
                    continue;
                }

                float frontDist = e.DistanceAlongLane + e.Length * 0.5f;
                float rearDist = math.max(0f, e.DistanceAlongLane - e.Length * 0.5f);
                float gap = prevRearDist - frontDist;

                if (gap <= _maxQueueGapMeters)
                {
                    reachedStopLineQueue = true;
                    localQueued++;
                    prevRearDist = math.min(prevRearDist, rearDist);
                    localQueueLen = math.max(localQueueLen, laneLen - prevRearDist);
                }
                else
                {
                    break;
                }
            }

            _localQueueLen[laneIndex] = reachedStopLineQueue ? localQueueLen : 0f;
            _localQueueCount[laneIndex] = reachedStopLineQueue ? localQueued : 0;
            _localReachesEntry[laneIndex] = reachedStopLineQueue && prevRearDist <= _maxQueueGapMeters;
        }

        private void ComputeLaneQueueUpstream(
            TrafficGraphData graph,
            int rootLane,
            out float totalQueueLengthMeters,
            out int totalQueuedVehicles)
        {
            _currentStamp++;
            if (_currentStamp == int.MaxValue)
            {
                Array.Clear(_visitStamp, 0, _visitStamp.Length);
                _currentStamp = 1;
            }

            _remainingVisitBudget = MaxQueueVisitsPerRoot;
            ComputeQueueRecursive(graph, rootLane, 0f, out totalQueueLengthMeters, out totalQueuedVehicles, out _);
            if (totalQueueLengthMeters > _maxQueueTraceDistanceMeters)
                totalQueueLengthMeters = _maxQueueTraceDistanceMeters;
        }

        private void ComputeQueueRecursive(
            TrafficGraphData graph,
            int laneIndex,
            float distanceAlreadyCovered,
            out float bestLengthMeters,
            out int bestVehicleCount,
            out bool hitActiveCycle)
        {
            bestLengthMeters = 0f;
            bestVehicleCount = 0;
            hitActiveCycle = false;

            if (distanceAlreadyCovered >= _maxQueueTraceDistanceMeters || _remainingVisitBudget <= 0)
            {
                hitActiveCycle = _remainingVisitBudget <= 0;
                return;
            }
            _remainingVisitBudget--;

            if (_memoStamp[laneIndex] == _currentStepStamp)
            {
                bestLengthMeters = math.min(_maxQueueTraceDistanceMeters - distanceAlreadyCovered, _memoQueueLen[laneIndex]);
                bestVehicleCount = _memoQueueCount[laneIndex];
                return;
            }

            if (_visitStamp[laneIndex] == _currentStamp)
            {
                hitActiveCycle = true;
                return;
            }

            int localQueued = _localQueueCount[laneIndex];
            if (localQueued == 0)
            {
                _memoStamp[laneIndex] = _currentStepStamp;
                _memoQueueLen[laneIndex] = 0f;
                _memoQueueCount[laneIndex] = 0;
                return;
            }

            float laneLen = math.max(0.01f, graph.Lanes[laneIndex].Length);
            float localQueueLen = _localQueueLen[laneIndex];
            float remainingBudget = _maxQueueTraceDistanceMeters - distanceAlreadyCovered;

            if (!_localReachesEntry[laneIndex])
            {
                _memoStamp[laneIndex] = _currentStepStamp;
                _memoQueueLen[laneIndex] = localQueueLen;
                _memoQueueCount[laneIndex] = localQueued;
                bestLengthMeters = math.min(remainingBudget, localQueueLen);
                bestVehicleCount = localQueued;
                return;
            }

            _visitStamp[laneIndex] = _currentStamp;

            float totalLen = localQueueLen;
            int totalCount = localQueued;
            bool anyCycle = false;

            int[] preds = _predecessorLanes[laneIndex];
            float maxUpLen = 0f;
            int maxUpCount = 0;

            for (int p = 0; p < preds.Length; p++)
            {
                ComputeQueueRecursive(
                    graph, preds[p],
                    distanceAlreadyCovered + laneLen,
                    out float upLen, out int upCount, out bool childCycle);

                if (childCycle) anyCycle = true;
                if (upLen > maxUpLen || (math.abs(upLen - maxUpLen) <= 1e-3f && upCount > maxUpCount))
                {
                    maxUpLen = upLen;
                    maxUpCount = upCount;
                }
            }

            if (maxUpCount > 0)
            {
                // Full lane length is queued once spillback enters predecessor lane.
                totalLen = laneLen + maxUpLen;
                totalCount = localQueued + maxUpCount;
            }

            _visitStamp[laneIndex] = 0;
            hitActiveCycle = anyCycle;

            // Memoize only when acyclic and not truncated by the remaining distance budget.
            if (!anyCycle && totalLen < remainingBudget)
            {
                _memoStamp[laneIndex] = _currentStepStamp;
                _memoQueueLen[laneIndex] = totalLen;
                _memoQueueCount[laneIndex] = totalCount;
            }

            bestLengthMeters = math.min(remainingBudget, totalLen);
            bestVehicleCount = totalCount;
        }
    }
}
