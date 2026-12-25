using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Framework.Meso
{
    /// <summary>
    /// Directed incoming approach -> outgoing exit movement identifier across a junction.
    /// </summary>
    public readonly struct MovementKey : IEquatable<MovementKey>
    {
        public readonly int JunctionIndex;
        public readonly int FromLaneIndex;
        public readonly int ToLaneIndex;
        public readonly byte TurnType;

        public MovementKey(int junctionIndex, int fromLaneIndex, int toLaneIndex, byte turnType)
        {
            JunctionIndex = junctionIndex;
            FromLaneIndex = fromLaneIndex;
            ToLaneIndex = toLaneIndex;
            TurnType = turnType;
        }

        public TurnKind TurnKind => (TurnKind)TurnType;

        public bool Equals(MovementKey other)
        {
            return JunctionIndex == other.JunctionIndex &&
                   FromLaneIndex == other.FromLaneIndex &&
                   ToLaneIndex == other.ToLaneIndex &&
                   TurnType == other.TurnType;
        }

        public override bool Equals(object obj)
        {
            return obj is MovementKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + JunctionIndex;
                hash = hash * 31 + FromLaneIndex;
                hash = hash * 31 + ToLaneIndex;
                hash = hash * 31 + TurnType;
                return hash;
            }
        }

        public static bool operator ==(MovementKey left, MovementKey right) => left.Equals(right);
        public static bool operator !=(MovementKey left, MovementKey right) => !left.Equals(right);

        public override string ToString()
        {
            return $"J{JunctionIndex}:{FromLaneIndex}->{ToLaneIndex}({TurnKind})";
        }
    }

    /// <summary>
    /// Per-movement real-time flow, queue extent, queue trend, downstream clearance, and read-only signal snapshot.
    /// DischargeRateVehPerSec is measured strictly from stop-line exit crossing events (never LaneTrafficStats.FlowCount).
    /// QueueLengthMeters propagates upstream across connected predecessor lanes (no 45 m cap).
    /// </summary>
    public struct MovementFlowStats
    {
        public MovementKey Key;
        public int TransitionIndex;
        public int RegionId;
        public byte ApproachGroup;

        /// <summary>
        /// True when all outgoing transitions from FromLaneIndex share a single turn type
        /// (e.g., dedicated left-turn bay or straight-only lane).
        /// False when multiple turn movements share the lane (e.g., shared through/left lane).
        /// </summary>
        public bool IsDedicatedLane;

        /// <summary>
        /// True when FromLaneIndex has exactly one outgoing legal transition.
        /// </summary>
        public bool IsSingleExitLane;

        /// <summary>
        /// Exact stop-line exit crossing events observed for this movement inside the rolling discharge window.
        /// </summary>
        public int ExitCrossingsInWindow;

        /// <summary>
        /// Measured stop-line discharge rate (vehicles/second) over the rolling window.
        /// </summary>
        public float DischargeRateVehPerSec;

        /// <summary>
        /// Cumulative stop-line exit crossings since tracker creation or Reset().
        /// </summary>
        public int TotalExitCrossings;

        /// <summary>
        /// Number of active vehicles currently approaching this movement (from lane or upstream feeders routed to it).
        /// </summary>
        public int IncomingArrivalCount;

        /// <summary>
        /// Lane-level physical queue tail length extending upstream from the stop line across connected predecessor lanes.
        /// Not capped at 45 m. For shared lanes, this describes the combined physical queue blocking the approach;
        /// do NOT sum across sibling movements sharing the same FromLaneIndex.
        /// </summary>
        public float QueueLengthMeters;

        /// <summary>
        /// Lane-level total queued vehicles across FromLaneIndex and connected upstream predecessor lanes.
        /// For shared lanes, do NOT sum across sibling movements; use MovementQueuedVehicleCount for per-movement demand.
        /// </summary>
        public int QueuedVehicleCount;

        /// <summary>
        /// Route-attributed stopped/queued vehicles on FromLaneIndex whose PlannedTransitionIndex matches this exact movement.
        /// Disjoint across sibling movements sharing the same lane (safe to sum).
        /// </summary>
        public int MovementQueuedVehicleCount;

        /// <summary>
        /// True when FromLaneIndex serves multiple turn movements (QueueLengthMeters/QueuedVehicleCount are shared lane context).
        /// </summary>
        public bool IsSharedLaneQueue;

        /// <summary>
        /// OLS trend slope of QueueLengthMeters (m/s). Positive = growing, negative = draining.
        /// </summary>
        public float QueueLengthTrendMps;

        /// <summary>
        /// OLS trend slope of QueuedVehicleCount (veh/s). Positive = growing, negative = draining.
        /// </summary>
        public float QueueCountTrendVehPerSec;

        /// <summary>
        /// Free space at the entry of the downstream exit lane ToLaneIndex (meters).
        /// </summary>
        public float DownstreamTailClearanceMeters;

        /// <summary>
        /// Smoothed relative mean speed (0..1) on the downstream exit lane ToLaneIndex.
        /// </summary>
        public float DownstreamMeanRelativeSpeed;

        /// <summary>
        /// Read-only live signal state for this movement's approach group.
        /// </summary>
        public SignalColor SignalState;

        /// <summary>
        /// Read-only elapsed time (seconds) in the current signal phase.
        /// </summary>
        public float SignalElapsedSec;

        public bool IsQueueGrowing => QueueLengthTrendMps > 0.15f || QueueCountTrendVehPerSec > 0.05f;
        public bool IsQueueDraining => QueueLengthTrendMps < -0.15f || QueueCountTrendVehPerSec < -0.05f;
        public bool IsDownstreamSaturated => DownstreamTailClearanceMeters < 15.0f;
    }

    /// <summary>
    /// Tuning options for MesoFlowTracker rolling windows and upstream queue propagation.
    /// </summary>
    [Serializable]
    public struct MesoFlowTrackerOptions
    {
        public float DischargeWindowSec;
        public float TrendWindowSec;
        public float TrendSampleIntervalSec;
        public float StoppedSpeedThresholdMps;
        public float MaxQueueTraceDistanceMeters;
        public float MaxQueueGapMeters;
        public int CrossingRingCapacity;
        public int TrendRingCapacity;

        public static MesoFlowTrackerOptions Default => new MesoFlowTrackerOptions
        {
            DischargeWindowSec = 10.0f,
            TrendWindowSec = 5.0f,
            TrendSampleIntervalSec = 0.25f,
            StoppedSpeedThresholdMps = 1.5f,
            MaxQueueTraceDistanceMeters = 350.0f,
            MaxQueueGapMeters = 12.0f,
            CrossingRingCapacity = 128,
            TrendRingCapacity = 32
        };
    }

    /// <summary>
    /// Tracks directed incoming-approach -> outgoing-exit movement metrics across the road graph:
    /// - Exact stop-line exit crossing events (never reuses LaneTrafficStats.FlowCount)
    /// - Multi-lane upstream queue length propagation beyond 45 m
    /// - Rolling OLS queue trend slope (distinguishing growing vs draining queues)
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
        private readonly float _trendSampleIntervalSec;
        private readonly float _stoppedSpeedThresholdMps;
        private readonly float _maxQueueTraceDistanceMeters;
        private readonly float _maxQueueGapMeters;
        private readonly int _crossingRingCap;
        private readonly int _trendRingCap;

        private readonly MovementFlowStats[] _movements;
        private readonly Dictionary<MovementKey, int> _keyToTransition;
        private readonly bool[] _laneIsDedicated;
        private readonly bool[] _laneIsSingleExit;
        private readonly int[][] _predecessorLanes;
        private readonly int[][] _regionMovements;
        private readonly int[][] _junctionMovements;

        // Per-movement crossing event timestamp ring buffer
        private readonly double[] _crossingTimestamps;
        private readonly int[] _crossingHead;
        private readonly int[] _crossingCount;

        // Per-lane queue metrics & trend sample ring buffer
        private readonly float[] _laneQueueLen;
        private readonly int[] _laneQueueCount;
        private readonly float[] _laneQueueLenTrend;
        private readonly float[] _laneQueueCountTrend;
        private readonly double[] _laneLastSampleTime;
        private readonly double[] _trendTimes;
        private readonly float[] _trendQueueLens;
        private readonly int[] _trendQueueCounts;
        private readonly int[] _trendHead;
        private readonly int[] _trendCount;

        // Per-vehicle tracking for exact stop-line exit crossing detection (trip-ID safe!)
        private byte[] _prevActive;
        private uint[] _prevTripId;
        private int[] _prevLane;
        private int[] _prevTransition;
        private bool _hasPrevSnapshot;
        private double _firstUpdateTimeSec;
        private bool _hasFirstUpdateTime;

        // Cycle-safe memoized upstream queue propagation buffers (zero GC alloc)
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
        private const int MaxQueueVisitsPerRoot = 128;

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
            _trendSampleIntervalSec = math.max(0.05f, cfg.TrendSampleIntervalSec);
            _stoppedSpeedThresholdMps = math.max(0.1f, cfg.StoppedSpeedThresholdMps);
            _maxQueueTraceDistanceMeters = math.max(45.0f, cfg.MaxQueueTraceDistanceMeters);
            _maxQueueGapMeters = math.max(2.0f, cfg.MaxQueueGapMeters);
            _crossingRingCap = math.max(16, cfg.CrossingRingCapacity);
            _trendRingCap = math.max(8, cfg.TrendRingCapacity);

            if (!graph.IsCreated)
            {
                _laneCount = 0;
                _junctionCount = 0;
                _movementCount = 0;
                _movements = Array.Empty<MovementFlowStats>();
                _keyToTransition = new Dictionary<MovementKey, int>();
                _laneIsDedicated = Array.Empty<bool>();
                _laneIsSingleExit = Array.Empty<bool>();
                _predecessorLanes = Array.Empty<int[]>();
                _regionMovements = Array.Empty<int[]>();
                _junctionMovements = Array.Empty<int[]>();
                _crossingTimestamps = Array.Empty<double>();
                _crossingHead = Array.Empty<int>();
                _crossingCount = Array.Empty<int>();
                _laneQueueLen = Array.Empty<float>();
                _laneQueueCount = Array.Empty<int>();
                _laneQueueLenTrend = Array.Empty<float>();
                _laneQueueCountTrend = Array.Empty<float>();
                _laneLastSampleTime = Array.Empty<double>();
                _trendTimes = Array.Empty<double>();
                _trendQueueLens = Array.Empty<float>();
                _trendQueueCounts = Array.Empty<int>();
                _trendHead = Array.Empty<int>();
                _trendCount = Array.Empty<int>();
                _visitStamp = Array.Empty<int>();
                _localQueueLen = Array.Empty<float>();
                _localQueueCount = Array.Empty<int>();
                _localReachesEntry = Array.Empty<bool>();
                _memoStamp = Array.Empty<int>();
                _memoQueueLen = Array.Empty<float>();
                _memoQueueCount = Array.Empty<int>();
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

            // Build reverse predecessor adjacency lists (same-layer)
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

            _predecessorLanes = new int[_laneCount][];
            for (int l = 0; l < _laneCount; l++)
                _predecessorLanes[l] = predLists[l].ToArray();

            _regionMovements = new int[regionCount][];
            for (int r = 0; r < regionCount; r++)
                _regionMovements[r] = regionMovLists[r].ToArray();

            _junctionMovements = new int[_junctionCount][];
            for (int j = 0; j < _junctionCount; j++)
                _junctionMovements[j] = juncMovLists[j].ToArray();

            _crossingTimestamps = new double[math.max(1, _movementCount) * _crossingRingCap];
            _crossingHead = new int[_movementCount];
            _crossingCount = new int[_movementCount];

            _laneQueueLen = new float[_laneCount];
            _laneQueueCount = new int[_laneCount];
            _laneQueueLenTrend = new float[_laneCount];
            _laneQueueCountTrend = new float[_laneCount];
            _laneLastSampleTime = new double[_laneCount];
            for (int l = 0; l < _laneCount; l++)
                _laneLastSampleTime[l] = double.NegativeInfinity;

            _trendTimes = new double[math.max(1, _laneCount) * _trendRingCap];
            _trendQueueLens = new float[math.max(1, _laneCount) * _trendRingCap];
            _trendQueueCounts = new int[math.max(1, _laneCount) * _trendRingCap];
            _trendHead = new int[_laneCount];
            _trendCount = new int[_laneCount];

            _visitStamp = new int[_laneCount];
            _localQueueLen = new float[_laneCount];
            _localQueueCount = new int[_laneCount];
            _localReachesEntry = new bool[_laneCount];
            _memoStamp = new int[_laneCount];
            _memoQueueLen = new float[_laneCount];
            _memoQueueCount = new int[_laneCount];
        }

        public void Reset()
        {
            Array.Clear(_crossingHead, 0, _crossingHead.Length);
            Array.Clear(_crossingCount, 0, _crossingCount.Length);
            Array.Clear(_laneQueueLen, 0, _laneQueueLen.Length);
            Array.Clear(_laneQueueCount, 0, _laneQueueCount.Length);
            Array.Clear(_laneQueueLenTrend, 0, _laneQueueLenTrend.Length);
            Array.Clear(_laneQueueCountTrend, 0, _laneQueueCountTrend.Length);
            Array.Clear(_trendHead, 0, _trendHead.Length);
            Array.Clear(_trendCount, 0, _trendCount.Length);

            for (int l = 0; l < _laneCount; l++)
                _laneLastSampleTime[l] = double.NegativeInfinity;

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

            int baseOffset = transitionIndex * _crossingRingCap;
            int head = _crossingHead[transitionIndex];
            _crossingTimestamps[baseOffset + head] = simTimeSec;
            _crossingHead[transitionIndex] = (head + 1) % _crossingRingCap;
            if (_crossingCount[transitionIndex] < _crossingRingCap)
                _crossingCount[transitionIndex]++;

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
                        // Vehicle just crossed the stop line onto junction transition curve curTr.
                        RecordStopLineCrossing(curTr, simTimeSec);
                    }
                    else if (prevTr < 0 && curTr < 0 && prevLane >= 0 && curLane >= 0 && prevLane != curLane)
                    {
                        // Handle large dt where a vehicle jumped directly from fromLane to toLane in one step.
                        int jumpedTr = TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, prevLane, curLane);
                        if (jumpedTr >= 0 && jumpedTr < _movementCount)
                        {
                            RecordStopLineCrossing(jumpedTr, simTimeSec);
                        }
                    }
                }

                // Count incoming arrival & route-attributed queued vehicle toward vehicle's exact planned movement.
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
            // First compute per-lane local queue once (strictly linear O(V + L)), then propagate DAG with cycle-safe memoization.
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

                if (simTimeSec - _laneLastSampleTime[l] >= _trendSampleIntervalSec - 1e-6)
                {
                    RecordLaneTrendSample(l, simTimeSec, qLen, qCount);
                    _laneLastSampleTime[l] = simTimeSec;
                }

                ComputeLaneQueueTrends(l, simTimeSec, out float lenSlope, out float cntSlope);
                _laneQueueLenTrend[l] = lenSlope;
                _laneQueueCountTrend[l] = cntSlope;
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

                // Count exact exit crossings within rolling window
                int crossingsInWindow = CountCrossingsInWindow(t, windowStart, simTimeSec);
                stats.ExitCrossingsInWindow = crossingsInWindow;
                stats.DischargeRateVehPerSec = effectiveWindow > 0.001f ? crossingsInWindow / effectiveWindow : 0f;

                if (fromLane >= 0 && fromLane < _laneCount)
                {
                    stats.QueueLengthMeters = _laneQueueLen[fromLane];
                    stats.QueuedVehicleCount = _laneQueueCount[fromLane];
                    stats.QueueLengthTrendMps = _laneQueueLenTrend[fromLane];
                    stats.QueueCountTrendVehPerSec = _laneQueueCountTrend[fromLane];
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

                // Read-only signal state lookup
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

        public float GetLaneQueueLengthTrendMps(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueLenTrend.Length)
                return 0f;
            return _laneQueueLenTrend[laneIndex];
        }

        public float GetLaneQueueCountTrendVehPerSec(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueCountTrend.Length)
                return 0f;
            return _laneQueueCountTrend[laneIndex];
        }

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
            if (state == null || !state.IsCreated || (uint)toLaneIndex >= (uint)state.LaneStats.Length)
                return 0f;
            return state.LaneStats[toLaneIndex].TailClearance;
        }

        /// <summary>
        /// Sums lane-level QueuedVehicleCount across unique incoming lanes in a region
        /// (avoids double-counting shared lanes that serve multiple movements).
        /// </summary>
        public int GetUniqueQueuedVehicleCountForRegion(int regionId)
        {
            if ((uint)regionId >= (uint)_regionMovements.Length)
                return 0;

            _currentStamp++;
            if (_currentStamp == int.MaxValue)
            {
                Array.Clear(_visitStamp, 0, _visitStamp.Length);
                _currentStamp = 1;
            }

            int total = 0;
            int[] indices = _regionMovements[regionId];
            for (int i = 0; i < indices.Length; i++)
            {
                int fromLane = _movements[indices[i]].Key.FromLaneIndex;
                if ((uint)fromLane >= (uint)_laneCount) continue;
                if (_visitStamp[fromLane] == _currentStamp) continue;

                _visitStamp[fromLane] = _currentStamp;
                total += _laneQueueCount[fromLane];
            }
            return total;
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

        private int CountCrossingsInWindow(int transitionIndex, double windowStart, double now)
        {
            int count = _crossingCount[transitionIndex];
            if (count == 0)
                return 0;

            int baseOffset = transitionIndex * _crossingRingCap;
            int head = _crossingHead[transitionIndex];
            int result = 0;

            for (int i = 0; i < count; i++)
            {
                int slot = (head - 1 - i + _crossingRingCap) % _crossingRingCap;
                double ts = _crossingTimestamps[baseOffset + slot];
                if (ts < windowStart)
                    break; // Ring is chronologically ordered when timestamps are monotonic
                if (ts <= now + 1e-6)
                    result++;
            }

            return result;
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

        private void RecordLaneTrendSample(int laneIndex, double simTimeSec, float queueLen, int queueCount)
        {
            int baseOffset = laneIndex * _trendRingCap;
            int head = _trendHead[laneIndex];
            _trendTimes[baseOffset + head] = simTimeSec;
            _trendQueueLens[baseOffset + head] = queueLen;
            _trendQueueCounts[baseOffset + head] = queueCount;
            _trendHead[laneIndex] = (head + 1) % _trendRingCap;
            if (_trendCount[laneIndex] < _trendRingCap)
                _trendCount[laneIndex]++;
        }

        private void ComputeLaneQueueTrends(int laneIndex, double now, out float lenSlopeMps, out float countSlopeVehPerSec)
        {
            int count = _trendCount[laneIndex];
            if (count < 2)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            double windowStart = now - _trendWindowSec;
            int baseOffset = laneIndex * _trendRingCap;
            int head = _trendHead[laneIndex];

            int n = 0;
            double sumT = 0.0;
            double sumL = 0.0;
            double sumC = 0.0;
            double sumTT = 0.0;
            double sumTL = 0.0;
            double sumTC = 0.0;

            for (int i = 0; i < count; i++)
            {
                int slot = (head - 1 - i + _trendRingCap) % _trendRingCap;
                double t = _trendTimes[baseOffset + slot];
                if (t < windowStart)
                    break;

                double dt = t - now; // Negative offsets near 0 for numerical stability
                double lVal = _trendQueueLens[baseOffset + slot];
                double cVal = _trendQueueCounts[baseOffset + slot];

                n++;
                sumT += dt;
                sumL += lVal;
                sumC += cVal;
                sumTT += dt * dt;
                sumTL += dt * lVal;
                sumTC += dt * cVal;
            }

            if (n < 2)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            double denom = n * sumTT - sumT * sumT;
            if (denom <= 1e-8)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            lenSlopeMps = (float)((n * sumTL - sumT * sumL) / denom);
            countSlopeVehPerSec = (float)((n * sumTC - sumT * sumC) / denom);
        }
    }
}
