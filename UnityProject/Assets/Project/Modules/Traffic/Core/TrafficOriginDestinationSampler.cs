using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Cached reachable destination pools from an (originLane, vehicleTypeMask) pair.
    /// Partitioned by cross-map distance (>= 80m) > different parent segment > any reachable.
    /// </summary>
    internal struct ReachableTargets
    {
        public int[] BoundaryExits;
        public int[] DrivableLanes;
    }

    /// <summary>
    /// Origin-destination reachability sampler and sub-lane chooser used by TrafficFleetSpawner.
    /// Preserves exact RNG draw order across boundary-to-boundary and drivable sampling modes.
    /// </summary>
    internal sealed class TrafficOriginDestinationSampler
    {
        private TrafficGraphData _cachedGraph;
        private readonly Dictionary<(int originLane, byte typeMask), ReachableTargets> _reachabilityCache =
            new Dictionary<(int originLane, byte typeMask), ReachableTargets>();

        public int PickOriginLaneWithClearance(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            ref Unity.Mathematics.Random rng,
            out VehicleType vType,
            out byte subLane)
        {
            return PickOriginLaneWithClearance(
                graph, state, in config, SpawnProtectionVolume.Disabled, 2.0f,
                ref rng, out vType, out subLane, out _);
        }

        public int PickOriginLaneWithClearance(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            in SpawnProtectionVolume spawnProtection,
            float spawnDistAlongLane,
            ref Unity.Mathematics.Random rng,
            out VehicleType vType,
            out byte subLane,
            out bool deferredByProtection)
        {
            deferredByProtection = false;
            vType = config.SampleVehicleType(ref rng);
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            subLane = 0;

            var corePool = graph.CoreDrivableLanes.Length > 0 ? graph.CoreDrivableLanes : graph.DrivableLanes;
            bool strictBoundary = config.StrictBoundaryToBoundaryFlow && graph.BoundaryEntryLanes.Length > 0;
            bool useBoundary = strictBoundary || (graph.BoundaryEntryLanes.Length > 0 && rng.NextFloat() < 0.45f);
            var pool = useBoundary ? graph.BoundaryEntryLanes : corePool;
            int poolLen = pool.Length;
            if (poolLen == 0) return -1;

            int maxAttempts = strictBoundary ? math.max(12, poolLen) : 12;

            // Fast unaltered path when no camera spawn protection is active (preserves exact historical RNG & replay!)
            if (!spawnProtection.IsEnabled)
            {
                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    int laneIdx = pool[PickOriginPosition(graph, pool, in config, ref rng)];

                    LaneData lane = graph.Lanes[laneIdx];
                    if (lane.Length < spec.Length + 3.0f) continue;

                    if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                    {
                        vType = VehicleType.Motorbike;
                        spec = VehicleSpec.Get(vType, config.Profile);
                    }

                    if (state.LaneStats[laneIdx].TailClearance >= spec.Length + 3.0f)
                    {
                        subLane = SampleSubLane(in lane, in spec, in config, ref rng);
                        return laneIdx;
                    }
                }
                return -1;
            }

            // Protected path: preserve exact bounded RNG sampling first, then check true 3D spawn OBB without extra RNG draws.
            int firstSampledPoolPos = -1;
            bool rejectedByView = false;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                int poolPos = PickOriginPosition(graph, pool, in config, ref rng);
                int laneIdx = pool[poolPos];

                LaneData lane = graph.Lanes[laneIdx];
                if (lane.Length < spec.Length + 3.0f) continue;

                if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                {
                    vType = VehicleType.Motorbike;
                    spec = VehicleSpec.Get(vType, config.Profile);
                }

                if (state.LaneStats[laneIdx].TailClearance >= spec.Length + 3.0f)
                {
                    subLane = SampleSubLane(in lane, in spec, in config, ref rng);
                    if (IsOriginCandidateSafeAndRoutable(
                        graph, laneIdx, spawnDistAlongLane, vType, in spec, subLane, config.Profile, in spawnProtection))
                    {
                        return laneIdx;
                    }

                    rejectedByView = true;
                    firstSampledPoolPos = poolPos;
                    break;
                }
            }

            if (!rejectedByView) return -1;

            // Deterministic zero-RNG fallback scan over remaining candidates matching vType, clearance, reachability, and view safety.
            byte reqMask = (byte)VehicleSpec.ToMask(vType);
            for (int offset = 1; offset < poolLen; offset++)
            {
                int candPoolPos = (firstSampledPoolPos + offset) % poolLen;
                int candLaneIdx = pool[candPoolPos];
                LaneData candLane = graph.Lanes[candLaneIdx];

                if ((candLane.AllowedVehicleMask & reqMask) == 0) continue;
                if (candLane.Length < spec.Length + 3.0f) continue;
                if (state.LaneStats[candLaneIdx].TailClearance < spec.Length + 3.0f) continue;

                byte candSubLane = (spec.CanUseSubLane != 0 && candLane.AllowsSubLane)
                    ? (byte)math.min((int)subLane, math.max(0, candLane.SubLaneCount - 1))
                    : (byte)0;

                if (IsOriginCandidateSafeAndRoutable(
                    graph, candLaneIdx, spawnDistAlongLane, vType, in spec, candSubLane, config.Profile, in spawnProtection))
                {
                    subLane = candSubLane;
                    return candLaneIdx;
                }
            }

            deferredByProtection = true;
            return -1;
        }

        // Sample with a single RNG draw. Return a position in the original pool so
        // camera protection can still scan every remaining lane exactly once.
        internal static int PickOriginPosition(TrafficGraphData graph, NativeArray<int> pool,
            in TrafficConfig config, ref Unity.Mathematics.Random rng)
        {
            if (!config.WeightDemandByRoadCapacity) return rng.NextInt(0, pool.Length);
            int total = 0;
            for (int i = 0; i < pool.Length; i++) total += graph.Lanes[pool[i]].DemandWeight;
            int ticket = rng.NextInt(0, total);
            for (int i = 0; i < pool.Length; i++)
            {
                ticket -= graph.Lanes[pool[i]].DemandWeight;
                if (ticket < 0) return i;
            }
            return pool.Length - 1;
        }

        private static int PickReachable(TrafficGraphData graph, int[] targets,
            in TrafficConfig config, ref Unity.Mathematics.Random rng)
        {
            if (!config.WeightDemandByRoadCapacity) return targets[rng.NextInt(0, targets.Length)];
            int total = 0;
            foreach (int lane in targets) total += graph.Lanes[lane].DemandWeight;
            int ticket = rng.NextInt(0, total);
            foreach (int lane in targets)
            {
                ticket -= graph.Lanes[lane].DemandWeight;
                if (ticket < 0) return lane;
            }
            return targets[targets.Length - 1];
        }

        private bool IsOriginCandidateSafeAndRoutable(
            TrafficGraphData graph,
            int laneIdx,
            float distAlongLane,
            VehicleType vType,
            in VehicleSpec spec,
            byte subLane,
            TrafficProfile profile,
            in SpawnProtectionVolume spawnProtection)
        {
            LaneData lane = graph.Lanes[laneIdx];
            float latOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, subLane, profile);
            TrafficGraphQueries.EvaluatePolyline(
                graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                lane.CenterlineStart, lane.CenterlineCount,
                math.clamp(distAlongLane, 0f, lane.Length), lane.EntryPosition, lane.EntryForward,
                out float3 pos, out float3 fwd);

            float3 right = new float3(fwd.z, 0f, -fwd.x);
            pos += right * latOffset;

            if (spawnProtection.IntersectsVehicleSpawnBox(pos, fwd, spec.Length, spec.Width, spec.Height))
            {
                return false;
            }

            ReachableTargets targets = GetReachableTargets(graph, laneIdx, vType);
            return targets.DrivableLanes.Length > 0 || targets.BoundaryExits.Length > 0;
        }

        public int PickDestinationLane(
            TrafficGraphData graph,
            in TrafficConfig config,
            ref Unity.Mathematics.Random rng,
            int originLane,
            VehicleType vehicleType = VehicleType.Motorbike)
        {
            ReachableTargets targets = GetReachableTargets(graph, originLane, vehicleType);

            if (config.StrictBoundaryToBoundaryFlow && graph.BoundaryExitLanes.Length > 0)
            {
                if (targets.BoundaryExits.Length > 0)
                {
                    return PickReachable(graph, targets.BoundaryExits, in config, ref rng);
                }

                // Fallback to unfiltered boundary reachability (in case vehicle mask blocks outer lanes)
                if (vehicleType != VehicleType.Motorbike)
                {
                    ReachableTargets anyTargets = GetReachableTargets(graph, originLane, VehicleType.Motorbike);
                    if (anyTargets.BoundaryExits.Length > 0)
                    {
                        return PickReachable(graph, anyTargets.BoundaryExits, in config, ref rng);
                    }
                }

                int exitCount = graph.BoundaryExitLanes.Length;
                int fallback = graph.BoundaryExitLanes[rng.NextInt(0, exitCount)];
                for (int attempt = 0; attempt < math.max(12, exitCount); attempt++)
                {
                    int cand = graph.BoundaryExitLanes[rng.NextInt(0, exitCount)];
                    if (cand != originLane) return cand;
                }
                return fallback;
            }

            bool preferBoundaryExit = graph.BoundaryExitLanes.Length > 0 && rng.NextFloat() < 0.4f;
            if (preferBoundaryExit && targets.BoundaryExits.Length > 0)
            {
                return PickReachable(graph, targets.BoundaryExits, in config, ref rng);
            }

            if (targets.DrivableLanes.Length > 0)
            {
                return PickReachable(graph, targets.DrivableLanes, in config, ref rng);
            }

            if (targets.BoundaryExits.Length > 0)
            {
                return PickReachable(graph, targets.BoundaryExits, in config, ref rng);
            }

            return originLane;
        }

        public static byte SampleSubLane(in LaneData lane, in VehicleSpec spec, in TrafficConfig config, ref Unity.Mathematics.Random rng)
        {
            if (spec.CanUseSubLane == 0 || !lane.AllowsSubLane)
                return 0;

            int count = config.Profile == TrafficProfile.VietnamUrban
                ? lane.SubLaneCount
                : math.min(2, lane.SubLaneCount);

            if (count >= 3)
            {
                // In Vietnam Urban, weight motorbikes naturally toward the curb/right sub-lane (20% left / 35% mid / 45% right)
                float r = rng.NextFloat();
                if (r < 0.20f) return 0;
                if (r < 0.55f) return 1;
                return 2;
            }
            if (count == 2)
            {
                return (byte)rng.NextInt(0, 2);
            }
            return 0;
        }

        public ReachableTargets GetReachableTargets(TrafficGraphData graph, int originLane, VehicleType vehicleType)
        {
            if (originLane < 0 || originLane >= graph.Lanes.Length)
            {
                return new ReachableTargets { BoundaryExits = Array.Empty<int>(), DrivableLanes = Array.Empty<int>() };
            }

            // Indices are graph-local. Even a candidate migration that later rolls back
            // can ask this sampler for routes against a different stitched graph.
            if (!ReferenceEquals(_cachedGraph, graph))
            {
                _reachabilityCache.Clear();
                _cachedGraph = graph;
            }

            byte typeMask = (byte)VehicleSpec.ToMask(vehicleType);
            var key = (originLane, typeMask);
            if (_reachabilityCache.TryGetValue(key, out ReachableTargets cached))
                return cached;

            var exitSet = new HashSet<int>();
            for (int i = 0; i < graph.BoundaryExitLanes.Length; i++)
            {
                exitSet.Add(graph.BoundaryExitLanes[i]);
            }

            long originSeg = graph.Lanes[originLane].ParentSegmentId;
            float3 originEntryPos = graph.Lanes[originLane].EntryPosition;
            const float minCrossMapDistSq = 80f * 80f;
            var visited = new HashSet<int> { originLane };
            var queue = new Queue<int>();
            queue.Enqueue(originLane);

            var distantExits = new List<int>();
            var preferredExits = new List<int>();
            var anyExits = new List<int>();
            var distantDrivable = new List<int>();
            var preferredDrivable = new List<int>();
            var anyDrivable = new List<int>();

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                LaneData curLane = graph.Lanes[cur];

                if (cur != originLane)
                {
                    bool isExit = exitSet.Contains(cur);
                    bool isDrivable = (curLane.Flags & (byte)LaneFlags.DeadEndTrap) == 0 && curLane.Length >= 3.0f;
                    bool diffSeg = curLane.ParentSegmentId != originSeg;
                    float dx = curLane.ExitPosition.x - originEntryPos.x;
                    float dz = curLane.ExitPosition.z - originEntryPos.z;
                    bool isDistant = diffSeg && (dx * dx + dz * dz >= minCrossMapDistSq);

                    if (isExit)
                    {
                        anyExits.Add(cur);
                        if (diffSeg) preferredExits.Add(cur);
                        if (isDistant) distantExits.Add(cur);
                    }
                    if (isDrivable)
                    {
                        anyDrivable.Add(cur);
                        if (diffSeg) preferredDrivable.Add(cur);
                        if (isDistant) distantDrivable.Add(cur);
                    }
                }

                // Traverse outgoing directed transitions respecting vehicle mask (matches TrafficPathfinder graph!)
                int trEnd = curLane.TransitionStart + curLane.TransitionCount;
                for (int t = curLane.TransitionStart; t < trEnd; t++)
                {
                    int next = graph.Transitions[t].ToLaneIndex;
                    if (next < 0 || next >= graph.Lanes.Length) continue;
                    if ((graph.Lanes[next].AllowedVehicleMask & typeMask) == 0) continue;
                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            var result = new ReachableTargets
            {
                BoundaryExits = distantExits.Count > 0
                    ? distantExits.ToArray()
                    : (preferredExits.Count > 0 ? preferredExits.ToArray() : anyExits.ToArray()),
                DrivableLanes = distantDrivable.Count > 0
                    ? distantDrivable.ToArray()
                    : (preferredDrivable.Count > 0 ? preferredDrivable.ToArray() : anyDrivable.ToArray())
            };
            _reachabilityCache[key] = result;
            return result;
        }
    }
}
