using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Runtime.Traffic
{
    public struct PathfindRequest
    {
        public int VehicleId;
        public int StartLaneIndex;
        public int GoalLaneIndex;
        public VehicleType VehicleType;
        public uint Seed;
    }

    /// <summary>
    /// Reusable Burst-compiled A* pathfinder over TrafficGraphData.
    /// Zero GC allocations per query; incorporates TM:PE-style real-time congestion penalties
    /// and small deterministic random dispersion to prevent all vehicles piling onto one route.
    /// </summary>
    public sealed class TrafficPathfinder : IDisposable
    {
        private readonly int _laneCount;
        private NativeArray<float> _gScore;
        private NativeArray<int> _cameFrom;
        private NativeArray<int> _visitedStamp;
        private NativeArray<int> _heapNodes;
        private NativeArray<float> _heapF;
        private NativeArray<int> _tempReversedPath;
        private int _stampCounter;

        public TrafficPathfinder(int laneCount, Allocator allocator = Allocator.Persistent)
        {
            _laneCount = math.max(1, laneCount);
            _gScore = new NativeArray<float>(_laneCount, allocator);
            _cameFrom = new NativeArray<int>(_laneCount, allocator);
            _visitedStamp = new NativeArray<int>(_laneCount, allocator);
            _heapNodes = new NativeArray<int>(_laneCount * 4 + 16, allocator);
            _heapF = new NativeArray<float>(_laneCount * 4 + 16, allocator);
            _tempReversedPath = new NativeArray<int>(math.max(TrafficSimulationState.MaxRouteLength, _laneCount), allocator);
            _stampCounter = 1;
        }

        /// <summary>
        /// Executes a batch of A* pathfind requests inside a single Burst-compiled Job,
        /// writing resulting lane sequences directly into RouteLaneBuffer and RouteHeaders.
        /// </summary>
        public void ExecuteBatch(
            NativeArray<PathfindRequest> requests,
            int requestCount,
            TrafficGraphData graph,
            NativeArray<LaneTrafficStats> laneStats,
            NativeArray<VehicleRouteHeader> routeHeaders,
            NativeArray<int> routeLaneBuffer,
            NativeArray<VehicleBehaviorState> behavior,
            bool enableCongestionRouting,
            TrafficProfile profile = TrafficProfile.VietnamUrban)
        {
            if (requestCount <= 0 || graph == null || !graph.IsCreated || graph.Lanes.Length == 0)
                return;

            // Wrap stamp counter safely if ever approaching int.MaxValue
            if (_stampCounter > int.MaxValue - requestCount - 1024)
            {
                for (int i = 0; i < _visitedStamp.Length; i++) _visitedStamp[i] = 0;
                _stampCounter = 1;
            }

            var job = new PathfindBatchJob
            {
                Requests = requests,
                RequestCount = requestCount,
                MaxNetworkSpeed = math.max(5.0f, graph.MaxNetworkSpeedMps),
                EnableCongestionRouting = (byte)(enableCongestionRouting ? 1 : 0),
                Profile = profile,
                BaseStamp = _stampCounter,
                Lanes = graph.Lanes,
                Transitions = graph.Transitions,
                LaneStats = laneStats,
                GScore = _gScore,
                CameFrom = _cameFrom,
                VisitedStamp = _visitedStamp,
                HeapNodes = _heapNodes,
                HeapF = _heapF,
                TempReversedPath = _tempReversedPath,
                RouteHeaders = routeHeaders,
                RouteLaneBuffer = routeLaneBuffer,
                Behavior = behavior
            };

            job.Run();
            _stampCounter += requestCount + 1;
        }

        /// <summary>
        /// Direct single-query helper useful for deterministic unit testing and route validation.
        /// </summary>
        public int FindPath(
            int startLane,
            int goalLane,
            VehicleType vehicleType,
            TrafficGraphData graph,
            NativeArray<LaneTrafficStats> laneStats,
            NativeArray<int> outPathBuffer,
            bool enableCongestionRouting = true,
            uint seed = 1u,
            TrafficProfile profile = TrafficProfile.VietnamUrban)
        {
            if (graph == null || !graph.IsCreated || startLane < 0 || goalLane < 0 ||
                startLane >= graph.Lanes.Length || goalLane >= graph.Lanes.Length)
                return 0;

            if (_stampCounter > int.MaxValue - 16)
            {
                for (int i = 0; i < _visitedStamp.Length; i++) _visitedStamp[i] = 0;
                _stampCounter = 1;
            }

            var outLen = new NativeArray<int>(1, Allocator.TempJob);
            var jobOutBuf = new NativeArray<int>(math.max(1, outPathBuffer.Length), Allocator.TempJob);
            try
            {
                var job = new SinglePathfindJob
                {
                    StartLane = startLane,
                    GoalLane = goalLane,
                    VehicleType = vehicleType,
                    Seed = seed,
                    MaxNetworkSpeed = math.max(5.0f, graph.MaxNetworkSpeedMps),
                    EnableCongestionRouting = (byte)(enableCongestionRouting ? 1 : 0),
                    Profile = profile,
                    Stamp = _stampCounter++,
                    Lanes = graph.Lanes,
                    Transitions = graph.Transitions,
                    LaneStats = laneStats,
                    GScore = _gScore,
                    CameFrom = _cameFrom,
                    VisitedStamp = _visitedStamp,
                    HeapNodes = _heapNodes,
                    HeapF = _heapF,
                    TempReversedPath = _tempReversedPath,
                    OutPath = jobOutBuf,
                    OutLength = outLen
                };
                job.Run();
                int len = outLen[0];
                for (int i = 0; i < len && i < outPathBuffer.Length; i++)
                {
                    outPathBuffer[i] = jobOutBuf[i];
                }
                return len;
            }
            finally
            {
                jobOutBuf.Dispose();
                outLen.Dispose();
            }
        }

        public void Dispose()
        {
            if (_gScore.IsCreated) _gScore.Dispose();
            if (_cameFrom.IsCreated) _cameFrom.Dispose();
            if (_visitedStamp.IsCreated) _visitedStamp.Dispose();
            if (_heapNodes.IsCreated) _heapNodes.Dispose();
            if (_heapF.IsCreated) _heapF.Dispose();
            if (_tempReversedPath.IsCreated) _tempReversedPath.Dispose();
        }

        [BurstCompile]
        private struct PathfindBatchJob : IJob
        {
            [ReadOnly] public NativeArray<PathfindRequest> Requests;
            public int RequestCount;
            public float MaxNetworkSpeed;
            public byte EnableCongestionRouting;
            public TrafficProfile Profile;
            public int BaseStamp;

            [ReadOnly] public NativeArray<LaneData> Lanes;
            [ReadOnly] public NativeArray<LaneTransition> Transitions;
            [ReadOnly] public NativeArray<LaneTrafficStats> LaneStats;

            public NativeArray<float> GScore;
            public NativeArray<int> CameFrom;
            public NativeArray<int> VisitedStamp;
            public NativeArray<int> HeapNodes;
            public NativeArray<float> HeapF;
            public NativeArray<int> TempReversedPath;

            public NativeArray<VehicleRouteHeader> RouteHeaders;
            public NativeArray<int> RouteLaneBuffer;
            public NativeArray<VehicleBehaviorState> Behavior;

            public void Execute()
            {
                for (int r = 0; r < RequestCount; r++)
                {
                    PathfindRequest req = Requests[r];
                    int stamp = BaseStamp + r;
                    int routeBase = req.VehicleId * TrafficSimulationState.MaxRouteLength;

                    int len = RunAStar(
                        req.StartLaneIndex,
                        req.GoalLaneIndex,
                        req.VehicleType,
                        req.Seed,
                        MaxNetworkSpeed,
                        EnableCongestionRouting,
                        Profile,
                        stamp,
                        Lanes,
                        Transitions,
                        LaneStats,
                        GScore,
                        CameFrom,
                        VisitedStamp,
                        HeapNodes,
                        HeapF,
                        TempReversedPath,
                        RouteLaneBuffer,
                        routeBase,
                        TrafficSimulationState.MaxRouteLength);

                    VehicleRouteHeader header = RouteHeaders[req.VehicleId];
                    VehicleBehaviorState beh = Behavior[req.VehicleId];
                    if (len > 0)
                    {
                        header.CurrentStep = 0;
                        header.RouteLength = len;
                        header.DestinationLaneIndex = RouteLaneBuffer[routeBase + len - 1];
                        beh.NeedsReroute = 0;
                    }
                    else
                    {
                        // Single-lane fallback if unreachable
                        RouteLaneBuffer[routeBase] = req.StartLaneIndex;
                        header.CurrentStep = 0;
                        header.RouteLength = 1;
                        header.DestinationLaneIndex = req.StartLaneIndex;
                        beh.NeedsReroute = 0;
                    }
                    RouteHeaders[req.VehicleId] = header;
                    Behavior[req.VehicleId] = beh;
                }
            }
        }

        [BurstCompile]
        private struct SinglePathfindJob : IJob
        {
            public int StartLane;
            public int GoalLane;
            public VehicleType VehicleType;
            public uint Seed;
            public float MaxNetworkSpeed;
            public byte EnableCongestionRouting;
            public TrafficProfile Profile;
            public int Stamp;

            [ReadOnly] public NativeArray<LaneData> Lanes;
            [ReadOnly] public NativeArray<LaneTransition> Transitions;
            [ReadOnly] public NativeArray<LaneTrafficStats> LaneStats;

            public NativeArray<float> GScore;
            public NativeArray<int> CameFrom;
            public NativeArray<int> VisitedStamp;
            public NativeArray<int> HeapNodes;
            public NativeArray<float> HeapF;
            public NativeArray<int> TempReversedPath;

            public NativeArray<int> OutPath;
            public NativeArray<int> OutLength;

            public void Execute()
            {
                OutLength[0] = RunAStar(
                    StartLane, GoalLane, VehicleType, Seed, MaxNetworkSpeed, EnableCongestionRouting, Profile, Stamp,
                    Lanes, Transitions, LaneStats,
                    GScore, CameFrom, VisitedStamp, HeapNodes, HeapF, TempReversedPath,
                    OutPath, 0, OutPath.Length);
            }
        }

        private static int RunAStar(
            int startLane,
            int goalLane,
            VehicleType vehicleType,
            uint seed,
            float maxNetworkSpeed,
            byte enableCongestion,
            TrafficProfile profile,
            int stamp,
            in NativeArray<LaneData> lanes,
            in NativeArray<LaneTransition> transitions,
            in NativeArray<LaneTrafficStats> laneStats,
            NativeArray<float> gScore,
            NativeArray<int> cameFrom,
            NativeArray<int> visitedStamp,
            NativeArray<int> heapNodes,
            NativeArray<float> heapF,
            NativeArray<int> tempReversed,
            NativeArray<int> outBuf,
            int outOffset,
            int maxOutLen)
        {
            if (startLane < 0 || startLane >= lanes.Length || goalLane < 0 || goalLane >= lanes.Length)
                return 0;

            if (startLane == goalLane)
            {
                if (maxOutLen > 0)
                {
                    outBuf[outOffset] = startLane;
                    return 1;
                }
                return 0;
            }

            byte typeMask = (byte)VehicleSpec.ToMask(vehicleType);
            float3 goalPos = lanes[goalLane].EntryPosition;

            int heapSize = 0;
            visitedStamp[startLane] = stamp;
            gScore[startLane] = 0f;
            cameFrom[startLane] = -1;
            float h0 = math.distance(lanes[startLane].ExitPosition, goalPos) / maxNetworkSpeed;
            HeapPush(heapNodes, heapF, ref heapSize, startLane, h0);

            int maxExpansions = math.min(lanes.Length * 3, 4096);
            int expansions = 0;
            bool found = false;

            while (heapSize > 0 && expansions++ < maxExpansions)
            {
                int current = HeapPop(heapNodes, heapF, ref heapSize, out float curF);
                if (current == goalLane)
                {
                    found = true;
                    break;
                }

                float curG = gScore[current];
                float curH = math.distance(lanes[current].ExitPosition, goalPos) / maxNetworkSpeed;
                if (curF > curG + curH + 0.01f)
                    continue; // Stale heap entry

                LaneData curLane = lanes[current];
                int trEnd = curLane.TransitionStart + curLane.TransitionCount;
                for (int t = curLane.TransitionStart; t < trEnd; t++)
                {
                    LaneTransition tr = transitions[t];
                    int next = tr.ToLaneIndex;
                    if (next < 0 || next >= lanes.Length) continue;

                    LaneData nextLane = lanes[next];
                    if ((nextLane.AllowedVehicleMask & typeMask) == 0 && next != goalLane)
                        continue;

                    // Compute TM:PE-inspired congestion-aware travel time cost
                    float relSpeed = enableCongestion != 0 && next < laneStats.Length
                        ? math.clamp(laneStats[next].RelativeMeanSpeed, 0.05f, 1.0f)
                        : 1.0f;
                    float effSpeed = math.max(1.2f, nextLane.SpeedLimitMps * (0.25f + 0.75f * relSpeed));

                    // Turn penalty (slight preference for straight / right over unprotected left/U-turn)
                    float turnPenalty = tr.TurnType == (byte)TurnKind.Straight ? 0.2f :
                                        tr.TurnType == (byte)TurnKind.Right ? 0.6f :
                                        tr.TurnType == (byte)TurnKind.Left ? 1.4f : 3.5f;

                    // Small deterministic dispersion factor (+/- 7%) so flows spread naturally across parallel roads
                    uint h = math.hash(new uint2((uint)next, seed));
                    float randFactor = enableCongestion != 0 ? (0.93f + 0.14f * ((h & 0xFFFFu) / 65535.0f)) : 1.0f;

                    float edgeCost = ((tr.CurveLength + nextLane.Length) / effSpeed + turnPenalty) * randFactor;

                    // Vietnam Urban soft lane preference: motorbikes prefer rightmost lane, 4-wheel prefer leftmost lane
                    if (profile == TrafficProfile.VietnamUrban &&
                        (nextLane.AdjacentLeftLaneIndex >= 0 || nextLane.AdjacentRightLaneIndex >= 0))
                    {
                        if (vehicleType == VehicleType.Motorbike && nextLane.AdjacentRightLaneIndex >= 0)
                        {
                            edgeCost *= 1.09f;
                        }
                        else if (vehicleType != VehicleType.Motorbike && nextLane.AdjacentLeftLaneIndex >= 0)
                        {
                            edgeCost *= 1.07f;
                        }
                    }

                    float tentativeG = curG + edgeCost;

                    if (visitedStamp[next] != stamp || tentativeG < gScore[next])
                    {
                        visitedStamp[next] = stamp;
                        gScore[next] = tentativeG;
                        cameFrom[next] = current;

                        float hNext = math.distance(nextLane.ExitPosition, goalPos) / maxNetworkSpeed;
                        if (heapSize < heapNodes.Length)
                        {
                            HeapPush(heapNodes, heapF, ref heapSize, next, tentativeG + hNext);
                        }
                    }
                }
            }

            if (!found) return 0;

            // Backtrack into tempReversed
            int revCount = 0;
            int node = goalLane;
            while (node >= 0 && revCount < tempReversed.Length)
            {
                tempReversed[revCount++] = node;
                if (node == startLane) break;
                node = cameFrom[node];
            }

            if (revCount == 0 || tempReversed[revCount - 1] != startLane)
                return 0;

            // Copy forward into outBuf (capped at maxOutLen; keeps start -> prefix if route is very long)
            int writeLen = math.min(revCount, maxOutLen);
            for (int i = 0; i < writeLen; i++)
            {
                outBuf[outOffset + i] = tempReversed[revCount - 1 - i];
            }
            return writeLen;
        }

        private static void HeapPush(NativeArray<int> nodes, NativeArray<float> fVals, ref int size, int node, float f)
        {
            int idx = size++;
            nodes[idx] = node;
            fVals[idx] = f;
            while (idx > 0)
            {
                int parent = (idx - 1) >> 1;
                if (fVals[parent] <= fVals[idx]) break;
                Swap(nodes, fVals, parent, idx);
                idx = parent;
            }
        }

        private static int HeapPop(NativeArray<int> nodes, NativeArray<float> fVals, ref int size, out float fOut)
        {
            int top = nodes[0];
            fOut = fVals[0];
            size--;
            if (size > 0)
            {
                nodes[0] = nodes[size];
                fVals[0] = fVals[size];
                int idx = 0;
                while (true)
                {
                    int left = (idx << 1) + 1;
                    int right = left + 1;
                    int smallest = idx;
                    if (left < size && fVals[left] < fVals[smallest]) smallest = left;
                    if (right < size && fVals[right] < fVals[smallest]) smallest = right;
                    if (smallest == idx) break;
                    Swap(nodes, fVals, idx, smallest);
                    idx = smallest;
                }
            }
            return top;
        }

        private static void Swap(NativeArray<int> nodes, NativeArray<float> fVals, int a, int b)
        {
            int tn = nodes[a];
            nodes[a] = nodes[b];
            nodes[b] = tn;
            float tf = fVals[a];
            fVals[a] = fVals[b];
            fVals[b] = tf;
        }
    }
}
