using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Initial fleet placement strategies used by TrafficFleetSpawner:
    /// 1. Randomized non-overlapping SAT OBB fleet placement (RandomizeInitialFleet)
    /// 2. Strict boundary-to-boundary initial wave (StrictBoundaryToBoundaryFlow)
    /// 3. Core drivable cursor-packed wave (default)
    /// Preserves exact RNG and tripCounter draw sequences in every mode.
    /// </summary>
    internal static class InitialFleetPlacementStrategy
    {
        private struct InitialPlace
        {
            public int Lane;
            public float Distance;
            public byte SubLane;
            public VehicleType Type;
            public float2 Center, Forward;
            public float HalfLength, HalfWidth;

            public bool Overlaps(InitialPlace other)
            {
                float2 delta = other.Center - Center;
                float reach = HalfLength + HalfWidth + other.HalfLength + other.HalfWidth;
                if (math.lengthsq(delta) > reach * reach) return false;
                return !Separated(delta, other) && !other.Separated(delta, this);
            }

            // Separating axes for oriented footprints, including where two ways overlap.
            private bool Separated(float2 delta, InitialPlace other)
            {
                float2 right = new float2(Forward.y, -Forward.x);
                float c = math.abs(math.dot(Forward, other.Forward));
                float s = math.abs(math.dot(right, other.Forward));
                return math.abs(math.dot(delta, Forward)) >= HalfLength + other.HalfLength * c + other.HalfWidth * s ||
                       math.abs(math.dot(delta, right)) >= HalfWidth + other.HalfWidth * c + other.HalfLength * s;
            }
        }

        public static void SpawnInitialVehicles(
            TrafficFleetSpawner spawner,
            TrafficOriginDestinationSampler odSampler,
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            int count)
        {
            if (config.RandomizeInitialFleet)
            {
                SpawnRandomFleet(
                    spawner, odSampler, graph, state, pathfinder, pathRequestBatch,
                    in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                    computeInitialCooldown, math.min(count, state.Capacity));
                return;
            }

            if (config.StrictBoundaryToBoundaryFlow && graph.BoundaryEntryLanes.Length > 0)
            {
                SpawnStrictBoundaryWave(
                    spawner, odSampler, graph, state, pathfinder, pathRequestBatch,
                    in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                    computeInitialCooldown, count);
                return;
            }

            SpawnCoreDrivableCursorWave(
                spawner, odSampler, graph, state, pathfinder, pathRequestBatch,
                in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                computeInitialCooldown, count);
        }

        private static void SpawnStrictBoundaryWave(
            TrafficFleetSpawner spawner,
            TrafficOriginDestinationSampler odSampler,
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            int count)
        {
            // Spawn only an initial wave right at the outer boundary entry lanes; continuous demand streams the rest in
            int entryCount = graph.BoundaryEntryLanes.Length;
            int initialWave = math.min(math.min(count, entryCount), state.Capacity);
            int initBatch = 0;
            int spawnedCount = 0;

            for (int i = 0; i < entryCount && spawnedCount < initialWave; i++)
            {
                int laneIdx = graph.BoundaryEntryLanes[i];
                LaneData lane = graph.Lanes[laneIdx];
                VehicleType vType = config.SampleVehicleType(ref rng);
                VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);

                if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                {
                    vType = VehicleType.Motorbike;
                    spec = VehicleSpec.Get(vType, config.Profile);
                }
                if (lane.Length < spec.Length + 3.0f) continue;

                int slot = spawnedCount;
                byte subLane = TrafficOriginDestinationSampler.SampleSubLane(in lane, in spec, in config, ref rng);
                int goalLane = odSampler.PickDestinationLane(graph, in config, ref rng, laneIdx, vType);
                spawner.InitializeVehicleSlot(
                    graph, state, in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                    computeInitialCooldown, slot, vType, laneIdx, 2.0f, subLane, goalLane, startWithCruiseSpeed: true);

                if (initBatch < pathRequestBatch.Length && goalLane != laneIdx)
                {
                    pathRequestBatch[initBatch++] = new PathfindRequest
                    {
                        VehicleId = slot,
                        StartLaneIndex = laneIdx,
                        GoalLaneIndex = goalLane,
                        VehicleType = vType,
                        Seed = ++tripCounter
                    };
                }
                spawnedCount++;
            }

            if (initBatch > 0)
            {
                spawner.ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, initBatch, maxRetries: 3);
            }
        }

        private static void SpawnCoreDrivableCursorWave(
            TrafficFleetSpawner spawner,
            TrafficOriginDestinationSampler odSampler,
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            int count)
        {
            var pool = graph.CoreDrivableLanes.Length > 0 ? graph.CoreDrivableLanes : graph.DrivableLanes;
            int drivableCount = pool.Length;
            if (drivableCount == 0) return;

            int target = math.min(count, state.Capacity);
            int batchCount = 0;

            // Track next free spawn distance per lane to avoid overlapping vehicles on spawn
            var laneCursor = new NativeArray<float>(graph.Lanes.Length, Allocator.Temp);
            for (int l = 0; l < laneCursor.Length; l++) laneCursor[l] = 3.0f;

            try
            {
                int spawned = 0;
                int attempts = 0;
                int maxAttempts = target * 8 + 64;

                while (spawned < target && attempts < maxAttempts)
                {
                    attempts++;
                    int laneIdx = pool[TrafficOriginDestinationSampler.PickOriginPosition(graph, pool, in config, ref rng)];
                    LaneData lane = graph.Lanes[laneIdx];
                    VehicleType vType = config.SampleVehicleType(ref rng);
                    VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);

                    if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                    {
                        vType = VehicleType.Motorbike;
                        spec = VehicleSpec.Get(vType, config.Profile);
                    }

                    float cursor = laneCursor[laneIdx];
                    if (cursor + spec.Length + 2.0f > lane.Length)
                        continue;

                    int slot = spawned;
                    byte subLane = TrafficOriginDestinationSampler.SampleSubLane(in lane, in spec, in config, ref rng);
                    float dist = cursor;
                    laneCursor[laneIdx] = cursor + spec.Length + spec.MinGap + rng.NextFloat(3.0f, 10.0f);

                    int goalLane = odSampler.PickDestinationLane(graph, in config, ref rng, laneIdx, vType);
                    spawner.InitializeVehicleSlot(
                        graph, state, in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                        computeInitialCooldown, slot, vType, laneIdx, dist, subLane, goalLane, startWithCruiseSpeed: true);

                    if (batchCount < pathRequestBatch.Length && goalLane != laneIdx)
                    {
                        pathRequestBatch[batchCount++] = new PathfindRequest
                        {
                            VehicleId = slot,
                            StartLaneIndex = laneIdx,
                            GoalLaneIndex = goalLane,
                            VehicleType = vType,
                            Seed = ++tripCounter
                        };
                    }

                    spawned++;
                }

                // Run initial A* routes immediately + retry up to 2 times for unreachable O-D pairs
                if (batchCount > 0)
                {
                    spawner.ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, batchCount, maxRetries: 2);
                }
            }
            finally
            {
                laneCursor.Dispose();
            }
        }

        private static void SpawnRandomFleet(
            TrafficFleetSpawner spawner,
            TrafficOriginDestinationSampler odSampler,
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            int target)
        {
            // Generate feasible rows first, then sample without replacement. Under heavy
            // demand prefer motorbike rows rather than shortening or stacking vehicles.
            // One bucket per weight, not one copy per ticket. Removing an attempted slot
            // removes all of its tickets. The uniform policy retains its original list order.
            var buckets = new List<InitialPlace>[config.WeightDemandByRoadCapacity ? 4 : 1];
            for (int i = 0; i < buckets.Length; i++) buckets[i] = new List<InitialPlace>();
            var places = new List<InitialPlace>(target);
            for (int pass = 0; pass < 3 && places.Count < target; pass++)
            {
                foreach (var bucket in buckets) bucket.Clear();
                int tickets = 0;
                places.Clear();
                foreach (int index in graph.DrivableLanes)
                {
                    LaneData lane = graph.Lanes[index];
                    if ((lane.Flags & (byte)LaneFlags.DeadEndTrap) != 0 || lane.Layer != 0) continue;
                    int tier = config.WeightDemandByRoadCapacity ? lane.DemandTier : 0;
                    float cursor = rng.NextFloat(0.5f, 1.7f);
                    while (cursor < lane.Length)
                    {
                        VehicleType type = config.SampleVehicleType(ref rng);
                        if (pass > 0 && (pass == 2 || rng.NextFloat() < 0.7f)) type = VehicleType.Motorbike;
                        if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(type)) == 0) type = VehicleType.Motorbike;
                        if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(type)) == 0) break;
                        VehicleSpec spec = VehicleSpec.Get(type, config.Profile);
                        if (cursor + spec.Length + 0.5f > lane.Length) break;
                        int columns = spec.CanUseSubLane != 0 ? lane.SubLaneCount : 1;
                        for (byte column = 0; column < columns; column++)
                        {
                            float distance = cursor + spec.Length * 0.5f + rng.NextFloat(0f, 0.24f);
                            TrafficGraphQueries.EvaluatePolyline(graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                                lane.CenterlineStart, lane.CenterlineCount, distance, lane.EntryPosition, lane.EntryForward,
                                out float3 pos, out float3 forward);
                            float offset = TrafficGraphQueries.ComputeSubLaneOffset(lane, type, spec, column, config.Profile);
                            tickets += 1 << tier;
                            buckets[tier].Add(new InitialPlace
                            {
                                Lane = index,
                                Distance = distance,
                                SubLane = column,
                                Type = type,
                                Center = pos.xz + new float2(forward.z, -forward.x) * offset,
                                Forward = math.normalizesafe(forward.xz),
                                HalfLength = spec.Length * 0.5f + 0.04f,
                                HalfWidth = spec.Width * 0.5f + 0.03f
                            });
                        }
                        cursor += spec.Length + spec.MinGap + rng.NextFloat(0f, 0.25f);
                    }
                }
                while (tickets > 0 && places.Count < target)
                {
                    int ticket = rng.NextInt(tickets);
                    int tier = 0;
                    while (ticket >= (buckets[tier].Count << tier))
                    {
                        ticket -= buckets[tier].Count << tier;
                        tier++;
                    }
                    var bucket = buckets[tier];
                    int pick = ticket >> tier;
                    InitialPlace place = bucket[pick];
                    bucket[pick] = bucket[bucket.Count - 1];
                    bucket.RemoveAt(bucket.Count - 1);
                    tickets -= 1 << tier;
                    bool blocked = false;
                    foreach (var used in places)
                        if (place.Overlaps(used)) { blocked = true; break; }
                    if (!blocked) places.Add(place);
                }
            }
            if (places.Count < target)
                throw new InvalidOperationException($"Found only {places.Count} non-overlapping starting positions for {target} vehicles.");

            int batch = 0;
            for (int slot = 0; slot < places.Count; slot++)
            {
                InitialPlace p = places[slot];
                bool atExit = (graph.Lanes[p.Lane].Flags & (byte)LaneFlags.BoundaryExit) != 0;
                int goal = atExit ? p.Lane : odSampler.PickDestinationLane(graph, in config, ref rng, p.Lane, p.Type);
                spawner.InitializeVehicleSlot(
                    graph, state, in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                    computeInitialCooldown, slot, p.Type, p.Lane, p.Distance, p.SubLane, goal, startWithCruiseSpeed: false);
                var k = state.Kinematics[slot];
                k.Speed = 0f;
                state.Kinematics[slot] = k;
                if (goal != p.Lane)
                    pathRequestBatch[batch++] = new PathfindRequest
                    {
                        VehicleId = slot,
                        StartLaneIndex = p.Lane,
                        GoalLaneIndex = goal,
                        VehicleType = p.Type,
                        Seed = ++tripCounter
                    };
            }
            if (batch > 0) spawner.ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, batch, maxRetries: 3);
        }
    }
}
