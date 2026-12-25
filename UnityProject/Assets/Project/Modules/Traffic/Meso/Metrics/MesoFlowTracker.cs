using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Tracks directed incoming-approach -> outgoing-exit movement metrics across the road graph:
    /// - Exact stop-line exit crossing events (never reuses LaneTrafficStats.FlowCount)
    /// - Multi-lane upstream queue length propagation beyond 45 m (via LaneQueueEstimator)
    /// - Rolling OLS queue trend slope (via QueueTrendWindow)
    /// - Downstream tail clearance, read-only signal state, incoming arrival counts
    /// - Dedicated vs shared lane classification
    /// </summary>
    public sealed class MesoFlowTracker
    {
        private readonly TrafficGraphData _graph;
        private readonly VoronoiRegionMap _regionMap;
        private readonly int _laneCount;
        private readonly int _junctionCount;
        private readonly int _movementCount;

        private readonly float _dischargeWindowSec;
        private readonly float _trendWindowSec;
        private readonly float _stoppedSpeedThresholdMps;

        private readonly MovementFlowStats[] _movements;
        private readonly Dictionary<MovementKey, int> _keyToTransition;
        private readonly bool[] _laneIsDedicated;
        private readonly bool[] _laneIsSingleExit;
        private readonly int[][] _regionMovements;
        private readonly int[][] _junctionMovements;

        private readonly LaneQueueEstimator _queueEstimator;
        private readonly QueueTrendWindow _trendWindow;

        // Per-vehicle tracking for exact stop-line exit crossing detection (trip-ID safe!)
        private byte[] _prevActive;
        private uint[] _prevTripId;
        private int[] _prevLane;
        private int[] _prevTransition;
        private bool _hasPrevSnapshot;
        private double _firstUpdateTimeSec;
        private bool _hasFirstUpdateTime;

        public int MovementCount => _movementCount;
        public float DischargeWindowSec => _dischargeWindowSec;
        public float TrendWindowSec => _trendWindowSec;

        public MesoFlowTracker(TrafficGraphData graph, VoronoiRegionMap regionMap = null, MesoFlowTrackerOptions options = default)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _regionMap = regionMap;

            MesoFlowTrackerOptions cfg = options.DischargeWindowSec > 0f ? options : MesoFlowTrackerOptions.Default;
            _dischargeWindowSec = math.max(1.0f, cfg.DischargeWindowSec);
            _trendWindowSec = math.max(0.5f, cfg.TrendWindowSec);
            float trendSampleIntervalSec = math.max(0.05f, cfg.TrendSampleIntervalSec);
            _stoppedSpeedThresholdMps = math.max(0.1f, cfg.StoppedSpeedThresholdMps);
            float maxQueueTraceDistanceMeters = math.max(45.0f, cfg.MaxQueueTraceDistanceMeters);
            float maxQueueGapMeters = math.max(2.0f, cfg.MaxQueueGapMeters);
            int crossingRingCap = math.max(16, cfg.CrossingRingCapacity);
            int trendRingCap = math.max(8, cfg.TrendRingCapacity);

            if (!graph.IsCreated)
            {
                _laneCount = 0;
                _junctionCount = 0;
                _movementCount = 0;
                _movements = Array.Empty<MovementFlowStats>();
                _keyToTransition = new Dictionary<MovementKey, int>();
                _laneIsDedicated = Array.Empty<bool>();
                _laneIsSingleExit = Array.Empty<bool>();
                _regionMovements = Array.Empty<int[]>();
                _junctionMovements = Array.Empty<int[]>();
                _queueEstimator = new LaneQueueEstimator(
                    0, Array.Empty<int[]>(), _stoppedSpeedThresholdMps, maxQueueTraceDistanceMeters, maxQueueGapMeters);
                _trendWindow = new QueueTrendWindow(
                    0, 0, _trendWindowSec, trendSampleIntervalSec, crossingRingCap, trendRingCap);
                return;
            }

            _laneCount = graph.Lanes.Length;
            _junctionCount = graph.Junctions.Length;
            _movementCount = graph.Transitions.Length;

            _movements = new MovementFlowStats[_movementCount];
            _keyToTransition = new Dictionary<MovementKey, int>(_movementCount);
            _laneIsDedicated = new bool[_laneCount];
            _laneIsSingleExit = new bool[_laneCount];

            // Precompute lane dedicated vs shared classification
            for (int l = 0; l < _laneCount; l++)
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
            var predLists = new List<int>[_laneCount];
            for (int l = 0; l < _laneCount; l++)
                predLists[l] = new List<int>(2);

            int regionCount = _regionMap != null ? _regionMap.RegionCount : 0;
            var regionMovLists = new List<int>[regionCount];
            for (int r = 0; r < regionCount; r++)
                regionMovLists[r] = new List<int>(8);

            var juncMovLists = new List<int>[_junctionCount];
            for (int j = 0; j < _junctionCount; j++)
                juncMovLists[j] = new List<int>(8);

            for (int t = 0; t < _movementCount; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                int from = tr.FromLaneIndex;
                int to = tr.ToLaneIndex;
                int jIdx = tr.JunctionIndex;

                if (from >= 0 && from < _laneCount && to >= 0 && to < _laneCount)
                {
                    if (graph.Lanes[from].Layer == graph.Lanes[to].Layer && !predLists[to].Contains(from))
                    {
                        predLists[to].Add(from);
                    }
                }

                int regionId = _regionMap != null ? _regionMap.GetOwnerRegionForJunction(jIdx) : -1;
                var key = new MovementKey(jIdx, from, to, tr.TurnType);
                _keyToTransition[key] = t;

                bool dedicated = from >= 0 && from < _laneCount && _laneIsDedicated[from];
                bool singleExit = from >= 0 && from < _laneCount && _laneIsSingleExit[from];

                _movements[t] = new MovementFlowStats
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
                if (jIdx >= 0 && jIdx < _junctionCount)
                    juncMovLists[jIdx].Add(t);
            }

            var predecessorLanes = new int[_laneCount][];
            for (int l = 0; l < _laneCount; l++)
                predecessorLanes[l] = predLists[l].ToArray();

            _regionMovements = new int[regionCount][];
            for (int r = 0; r < regionCount; r++)
                _regionMovements[r] = regionMovLists[r].ToArray();

            _junctionMovements = new int[_junctionCount][];
            for (int j = 0; j < _junctionCount; j++)
                _junctionMovements[j] = juncMovLists[j].ToArray();

            _queueEstimator = new LaneQueueEstimator(
                _laneCount, predecessorLanes, _stoppedSpeedThresholdMps, maxQueueTraceDistanceMeters, maxQueueGapMeters);
            _trendWindow = new QueueTrendWindow(
                _laneCount, _movementCount, _trendWindowSec, trendSampleIntervalSec, crossingRingCap, trendRingCap);
        }

        public void Reset()
        {
            _queueEstimator.Reset();
            _trendWindow.Reset();

            for (int t = 0; t < _movementCount; t++)
            {
                MovementFlowStats s = _movements[t];
                s.ExitCrossingsInWindow = 0;
                s.DischargeRateVehPerSec = 0f;
                s.TotalExitCrossings = 0;
                s.IncomingArrivalCount = 0;
                s.QueueLengthMeters = 0f;
                s.QueuedVehicleCount = 0;
                s.MovementQueuedVehicleCount = 0;
                s.QueueLengthTrendMps = 0f;
                s.QueueCountTrendVehPerSec = 0f;
                s.DownstreamTailClearanceMeters = 0f;
                s.DownstreamMeanRelativeSpeed = 1f;
                s.SignalState = SignalColor.Green;
                s.SignalElapsedSec = 0f;
                _movements[t] = s;
            }

            if (_prevActive != null)
                Array.Clear(_prevActive, 0, _prevActive.Length);

            _hasPrevSnapshot = false;
            _hasFirstUpdateTime = false;
            _firstUpdateTimeSec = 0.0;
        }

        /// <summary>
        /// Explicitly records a stop-line exit crossing event for transitionIndex at simTimeSec.
        /// Can be invoked directly by simulation hooks or tests.
        /// </summary>
        public void RecordStopLineCrossing(int transitionIndex, double simTimeSec)
        {
            if ((uint)transitionIndex >= (uint)_movementCount)
                return;

            _trendWindow.RecordCrossing(transitionIndex, simTimeSec);
            _movements[transitionIndex].TotalExitCrossings++;
        }

        /// <summary>
        /// Explicitly records a stop-line exit crossing event from fromLaneIndex to toLaneIndex.
        /// </summary>
        public bool RecordStopLineCrossing(int fromLaneIndex, int toLaneIndex, double simTimeSec)
        {
            int tIdx = TrafficGraphQueries.FindTransitionIndex(_graph.Lanes, _graph.Transitions, fromLaneIndex, toLaneIndex);
            if (tIdx < 0)
                return false;

            RecordStopLineCrossing(tIdx, simTimeSec);
            return true;
        }

        /// <summary>
        /// Updates all movement metrics from the latest Stage 1 (occupancy) & Stage 2 (lights) snapshot.
        /// Should be called ONCE per simulation step before per-vehicle decision queries.
        /// Pass detectCrossingsFromState: false when feeding exact stop-line events explicitly via RecordStopLineCrossing.
        /// </summary>
        public void Update(TrafficGraphData graph, TrafficSimulationState state, double simTimeSec, float deltaTime, bool detectCrossingsFromState = true)
        {
            if (graph == null || state == null || !graph.IsCreated || !state.IsCreated)
                return;

            if (!_hasFirstUpdateTime)
            {
                _firstUpdateTimeSec = simTimeSec;
                _hasFirstUpdateTime = true;
            }

            EnsureVehicleBuffers(state.Capacity);

            // Reset per-step arrival and route-attributed queued counters
            for (int t = 0; t < _movementCount; t++)
            {
                _movements[t].IncomingArrivalCount = 0;
                _movements[t].MovementQueuedVehicleCount = 0;
            }

            // 1. Detect exact stop-line exit crossings (trip-ID safe!) & count incoming arrivals
            int cap = state.Capacity;
            for (int v = 0; v < cap; v++)
            {
                byte active = state.Active[v];
                if (active == 0)
                {
                    _prevActive[v] = 0;
                    _prevTripId[v] = 0;
                    _prevLane[v] = -1;
                    _prevTransition[v] = -1;
                    continue;
                }

                VehicleKinematics kin = state.Kinematics[v];
                VehicleBehaviorState beh = state.Behavior[v];
                uint tripId = beh.TripId;

                if (detectCrossingsFromState && _hasPrevSnapshot && _prevActive[v] != 0 && _prevTripId[v] == tripId)
                {
                    int prevTr = _prevTransition[v];
                    int prevLane = _prevLane[v];
                    int curTr = kin.TransitionIndex;
                    int curLane = kin.LaneIndex;

                    if (prevTr < 0 && curTr >= 0 && curTr < _movementCount)
                    {
                        RecordStopLineCrossing(curTr, simTimeSec);
                    }
                    else if (prevTr < 0 && curTr < 0 && prevLane >= 0 && curLane >= 0 && prevLane != curLane)
                    {
                        int jumpedTr = TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, prevLane, curLane);
                        if (jumpedTr >= 0 && jumpedTr < _movementCount)
                        {
                            RecordStopLineCrossing(jumpedTr, simTimeSec);
                        }
                    }
                }

                if (kin.TransitionIndex < 0)
                {
                    int plannedTr = beh.PlannedTransitionIndex;
                    if (plannedTr >= 0 && plannedTr < _movementCount)
                    {
                        _movements[plannedTr].IncomingArrivalCount++;
                        if (kin.Speed <= _stoppedSpeedThresholdMps &&
                            _movements[plannedTr].Key.FromLaneIndex == kin.LaneIndex)
                        {
                            _movements[plannedTr].MovementQueuedVehicleCount++;
                        }
                    }
                }

                _prevActive[v] = 1;
                _prevTripId[v] = tripId;
                _prevLane[v] = kin.LaneIndex;
                _prevTransition[v] = kin.TransitionIndex;
            }
            _hasPrevSnapshot = true;

            // 2. Measure upstream-propagating queue length & OLS trend slope per lane (NO 45 m cap!)
            _queueEstimator.UpdateAllLanes(graph, state);
            for (int l = 0; l < _laneCount; l++)
            {
                _trendWindow.UpdateLaneTrend(
                    l,
                    simTimeSec,
                    _queueEstimator.GetLaneQueueLengthMeters(l),
                    _queueEstimator.GetLaneQueueVehicleCount(l));
            }

            // 3. Populate per-movement rolling discharge rate, queue stats, downstream clearance, & read-only signal
            double windowStart = simTimeSec - _dischargeWindowSec;
            float elapsedSinceStart = (float)math.max(0.0, simTimeSec - _firstUpdateTimeSec);
            float effectiveWindow = math.clamp(elapsedSinceStart, math.min(1.0f, _dischargeWindowSec), _dischargeWindowSec);

            for (int t = 0; t < _movementCount; t++)
            {
                MovementFlowStats stats = _movements[t];
                int fromLane = stats.Key.FromLaneIndex;
                int toLane = stats.Key.ToLaneIndex;
                int jIdx = stats.Key.JunctionIndex;

                int crossingsInWindow = _trendWindow.CountCrossingsInWindow(t, windowStart, simTimeSec);
                stats.ExitCrossingsInWindow = crossingsInWindow;
                stats.DischargeRateVehPerSec = effectiveWindow > 0.001f ? crossingsInWindow / effectiveWindow : 0f;

                if (fromLane >= 0 && fromLane < _laneCount)
                {
                    stats.QueueLengthMeters = _queueEstimator.GetLaneQueueLengthMeters(fromLane);
                    stats.QueuedVehicleCount = _queueEstimator.GetLaneQueueVehicleCount(fromLane);
                    stats.QueueLengthTrendMps = _trendWindow.GetLaneQueueLengthTrendMps(fromLane);
                    stats.QueueCountTrendVehPerSec = _trendWindow.GetLaneQueueCountTrendVehPerSec(fromLane);
                }

                if (toLane >= 0 && toLane < _laneCount)
                {
                    LaneTrafficStats dstStats = state.LaneStats[toLane];
                    stats.DownstreamTailClearanceMeters = dstStats.TailClearance;
                    stats.DownstreamMeanRelativeSpeed = dstStats.RelativeMeanSpeed;
                }
                else
                {
                    stats.DownstreamTailClearanceMeters = 0f;
                    stats.DownstreamMeanRelativeSpeed = 1f;
                }

                if (jIdx >= 0 && jIdx < _junctionCount)
                {
                    int sigIdx = graph.Junctions[jIdx].SignalIndex;
                    if (sigIdx >= 0 && sigIdx < state.JunctionLights.Length)
                    {
                        JunctionLightState light = state.JunctionLights[sigIdx];
                        stats.SignalState = TrafficGraphQueries.GetSignalColorForApproach(light, stats.ApproachGroup);
                        stats.SignalElapsedSec = light.PhaseElapsed;
                    }
                    else
                    {
                        stats.SignalState = SignalColor.Green;
                        stats.SignalElapsedSec = 0f;
                    }
                }

                _movements[t] = stats;
            }
        }

        public MovementFlowStats GetMovementStats(int transitionIndex)
        {
            if ((uint)transitionIndex >= (uint)_movementCount)
                throw new ArgumentOutOfRangeException(nameof(transitionIndex));

            return _movements[transitionIndex];
        }

        public bool TryGetMovementStats(MovementKey key, out MovementFlowStats stats)
        {
            if (_keyToTransition.TryGetValue(key, out int idx))
            {
                stats = _movements[idx];
                return true;
            }
            stats = default;
            return false;
        }

        public bool TryGetMovementStats(int fromLaneIndex, int toLaneIndex, out MovementFlowStats stats)
        {
            if (!_graph.IsCreated)
            {
                stats = default;
                return false;
            }

            int idx = TrafficGraphQueries.FindTransitionIndex(_graph.Lanes, _graph.Transitions, fromLaneIndex, toLaneIndex);
            if (idx >= 0 && idx < _movementCount)
            {
                stats = _movements[idx];
                return true;
            }
            stats = default;
            return false;
        }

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

        public float GetLaneQueueLengthMeters(int laneIndex) => _queueEstimator.GetLaneQueueLengthMeters(laneIndex);
        public int GetLaneQueueVehicleCount(int laneIndex) => _queueEstimator.GetLaneQueueVehicleCount(laneIndex);
        public float GetLaneQueueLengthTrendMps(int laneIndex) => _trendWindow.GetLaneQueueLengthTrendMps(laneIndex);
        public float GetLaneQueueCountTrendVehPerSec(int laneIndex) => _trendWindow.GetLaneQueueCountTrendVehPerSec(laneIndex);

        public int GetRegionMovements(int regionId, List<MovementFlowStats> results)
        {
            if (results == null)
                throw new ArgumentNullException(nameof(results));

            results.Clear();
            if ((uint)regionId >= (uint)_regionMovements.Length)
                return 0;

            int[] indices = _regionMovements[regionId];
            for (int i = 0; i < indices.Length; i++)
                results.Add(_movements[indices[i]]);
            return indices.Length;
        }

        public int GetIncomingMovementsForLane(int laneIndex, List<MovementFlowStats> results)
        {
            if (results == null)
                throw new ArgumentNullException(nameof(results));

            results.Clear();
            if (!_graph.IsCreated || (uint)laneIndex >= (uint)_laneCount)
                return 0;

            LaneData lane = _graph.Lanes[laneIndex];
            int end = lane.TransitionStart + lane.TransitionCount;
            for (int t = lane.TransitionStart; t < end; t++)
                results.Add(_movements[t]);
            return lane.TransitionCount;
        }

        public int GetIncomingMovementsForJunction(int junctionIndex, List<MovementFlowStats> results)
        {
            if (results == null)
                throw new ArgumentNullException(nameof(results));

            results.Clear();
            if ((uint)junctionIndex >= (uint)_junctionMovements.Length)
                return 0;

            int[] indices = _junctionMovements[junctionIndex];
            for (int i = 0; i < indices.Length; i++)
                results.Add(_movements[indices[i]]);
            return indices.Length;
        }

        public float GetDownstreamTailClearance(TrafficSimulationState state, int toLaneIndex)
        {
            return LaneQueueEstimator.GetDownstreamTailClearance(state, toLaneIndex);
        }

        /// <summary>
        /// Sums lane-level QueuedVehicleCount across unique incoming lanes in a region
        /// (avoids double-counting shared lanes that serve multiple movements).
        /// </summary>
        public int GetUniqueQueuedVehicleCountForRegion(int regionId)
        {
            if ((uint)regionId >= (uint)_regionMovements.Length)
                return 0;

            return _queueEstimator.GetUniqueQueuedVehicleCount(_regionMovements[regionId], _movements);
        }

        private void EnsureVehicleBuffers(int capacity)
        {
            if (_prevActive != null && _prevActive.Length >= capacity)
                return;

            _prevActive = new byte[capacity];
            _prevTripId = new uint[capacity];
            _prevLane = new int[capacity];
            _prevTransition = new int[capacity];
            for (int i = 0; i < capacity; i++)
            {
                _prevLane[i] = -1;
                _prevTransition[i] = -1;
            }
            _hasPrevSnapshot = false;
        }
    }
}
