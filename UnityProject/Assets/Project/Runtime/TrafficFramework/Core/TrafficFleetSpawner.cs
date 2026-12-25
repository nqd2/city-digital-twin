using System;
using System.Collections.Generic;
using Project.Traffic.Framework.Meso;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Handles vehicle slot initialization, deterministic/random fleet spawning,
    /// O-D destination sampling with reachability caching, and batched A* path retries.
    /// </summary>
    internal sealed class TrafficFleetSpawner
    {
        private struct ReachableTargets
        {
            public int[] BoundaryExits;
            public int[] DrivableLanes;
        }

        private readonly Dictionary<(int originLane, byte typeMask), ReachableTargets> _reachabilityCache =
            new Dictionary<(int originLane, byte typeMask), ReachableTargets>();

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

        public int SpawnVehicleManual(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            VehicleType type,
            int laneIndex,
            float distanceAlongLane,
            float initialSpeed,
            byte subLaneIndex,
            int destinationLaneIndex,
            bool computeAStarRoute)
        {
            if (laneIndex < 0 || laneIndex >= graph.Lanes.Length)
                return -1;

            int slot = FindFreeSlot(state);
            if (slot < 0) return -1;

            LaneData lane = graph.Lanes[laneIndex];
            VehicleSpec spec = VehicleSpec.Get(type, config.Profile);
            float dist = math.clamp(distanceAlongLane, 0f, math.max(0.1f, lane.Length - 0.1f));
            float latOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, type, spec, subLaneIndex, config.Profile);

            TrafficGraphQueries.EvaluatePolyline(
                graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                lane.CenterlineStart, lane.CenterlineCount,
                dist, lane.EntryPosition, lane.EntryForward,
                out float3 pos, out float3 fwd);

            float3 right = new float3(fwd.z, 0f, -fwd.x);
            pos += right * latOffset;

            state.Active[slot] = 1;
            state.Types[slot] = type;
            state.ControlOverrides[slot] = VehicleControlOverride.None;
            state.DecisionCooldowns[slot] = computeInitialCooldown(slot);
            state.Kinematics[slot] = new VehicleKinematics
            {
                Speed = math.max(0f, initialSpeed),
                Acceleration = 0f,
                LaneIndex = laneIndex,
                DistanceAlongLane = dist,
                TransitionIndex = -1,
                DistanceAlongCurve = 0f,
                SubLaneIndex = subLaneIndex,
                LateralOffset = latOffset,
                TargetLateralOffset = latOffset,
                Position = pos,
                Forward = fwd
            };

            uint tripId = ++tripCounter;
            state.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = tripId,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = 0,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = 1.0f,
                CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(config.RandomSeed, tripId),
                WaitTimer = 0f,
                BlockTimer = 0f,
                LaneChangeCooldown = 0f,
                ColorTint = 1.0f,
                PlannedTransitionIndex = -1
            };

            int goalLane = destinationLaneIndex >= 0 ? destinationLaneIndex : laneIndex;
            state.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = 1,
                DestinationLaneIndex = goalLane
            };
            state.RouteLaneBuffer[slot * TrafficSimulationState.MaxRouteLength] = laneIndex;

            if (computeAStarRoute && goalLane != laneIndex)
            {
                pathRequestBatch[0] = new PathfindRequest
                {
                    VehicleId = slot,
                    StartLaneIndex = laneIndex,
                    GoalLaneIndex = goalLane,
                    VehicleType = type,
                    Seed = ++tripCounter
                };
                pathfinder.ExecuteBatch(
                    pathRequestBatch, 1, graph, state.LaneStats,
                    state.RouteHeaders, state.RouteLaneBuffer, state.Behavior,
                    config.EnableCongestionRouting, config.Profile);
            }

            // Populate initial render transform immediately
            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            state.InstanceMatrices[slot] = float4x4.TRS(pos + new float3(0f, 0.04f, 0f), rot, new float3(spec.Width, spec.Height, spec.Length));
            state.InstanceColors[slot] = spec.BaseColor;
            state.InstanceVisible[slot] = 1;

            return slot;
        }

        public static void AssignRouteManual(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int vehicleId,
            int[] laneSequence)
        {
            if (vehicleId < 0 || vehicleId >= state.Capacity || laneSequence == null || laneSequence.Length == 0)
                return;

            int len = math.min(laneSequence.Length, TrafficSimulationState.MaxRouteLength);
            int routeBase = vehicleId * TrafficSimulationState.MaxRouteLength;
            for (int i = 0; i < len; i++)
            {
                state.RouteLaneBuffer[routeBase + i] = laneSequence[i];
            }

            state.RouteHeaders[vehicleId] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = len,
                DestinationLaneIndex = laneSequence[len - 1]
            };

            var beh = state.Behavior[vehicleId];
            beh.NeedsReroute = 0;
            beh.PlannedTransitionIndex = len > 1
                ? TrafficGraphQueries.FindTransitionIndex(graph.Lanes, graph.Transitions, laneSequence[0], laneSequence[1])
                : -1;
            state.Behavior[vehicleId] = beh;
        }

        public void SpawnInitialVehicles(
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
                    graph, state, pathfinder, pathRequestBatch,
                    in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                    computeInitialCooldown, math.min(count, state.Capacity));
                return;
            }
            if (config.StrictBoundaryToBoundaryFlow && graph.BoundaryEntryLanes.Length > 0)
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
                    byte subLane = SampleSubLane(in lane, in spec, in config, ref rng);
                    int goalLane = PickDestinationLane(graph, in config, ref rng, laneIdx, vType);
                    InitializeVehicleSlot(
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
                    ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, initBatch, maxRetries: 3);
                }
                return;
            }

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
                    int laneIdx = pool[rng.NextInt(0, drivableCount)];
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
                    byte subLane = SampleSubLane(in lane, in spec, in config, ref rng);
                    float dist = cursor;
                    laneCursor[laneIdx] = cursor + spec.Length + spec.MinGap + rng.NextFloat(3.0f, 10.0f);

                    int goalLane = PickDestinationLane(graph, in config, ref rng, laneIdx, vType);
                    InitializeVehicleSlot(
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
                    ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, batchCount, maxRetries: 2);
                }
            }
            finally
            {
                laneCursor.Dispose();
            }
        }

        public void ExecutePathBatchWithRetry(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            in TrafficConfig config,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            int batchCount,
            int maxRetries)
        {
            pathfinder.ExecuteBatch(
                pathRequestBatch, batchCount, graph, state.LaneStats,
                state.RouteHeaders, state.RouteLaneBuffer, state.Behavior,
                config.EnableCongestionRouting, config.Profile);

            for (int retry = 0; retry < maxRetries; retry++)
            {
                int retryCount = 0;
                for (int r = 0; r < batchCount; r++)
                {
                    int v = pathRequestBatch[r].VehicleId;
                    if (state.Active[v] != 0 && state.RouteHeaders[v].RouteLength <= 1)
                    {
                        int startLane = state.Kinematics[v].LaneIndex;
                        VehicleType vType = state.Types[v];
                        int newGoal = PickDestinationLane(graph, in config, ref rng, startLane, vType);
                        if (newGoal != startLane)
                        {
                            pathRequestBatch[retryCount++] = new PathfindRequest
                            {
                                VehicleId = v,
                                StartLaneIndex = startLane,
                                GoalLaneIndex = newGoal,
                                VehicleType = vType,
                                Seed = ++tripCounter
                            };
                        }
                    }
                }

                if (retryCount == 0) break;
                batchCount = retryCount;
                pathfinder.ExecuteBatch(
                    pathRequestBatch, batchCount, graph, state.LaneStats,
                    state.RouteHeaders, state.RouteLaneBuffer, state.Behavior,
                    config.EnableCongestionRouting, config.Profile);
            }
        }

        public void InitializeVehicleSlot(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            Func<int, float> computeInitialCooldown,
            int slot,
            VehicleType vType,
            int laneIdx,
            float distAlongLane,
            byte subLane,
            int goalLaneIdx,
            bool startWithCruiseSpeed)
        {
            LaneData lane = graph.Lanes[laneIdx];
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            float latOffset = TrafficGraphQueries.ComputeSubLaneOffset(lane, vType, spec, subLane, config.Profile);

            TrafficGraphQueries.EvaluatePolyline(
                graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                lane.CenterlineStart, lane.CenterlineCount,
                distAlongLane, lane.EntryPosition, lane.EntryForward,
                out float3 pos, out float3 fwd);

            float3 right = new float3(fwd.z, 0f, -fwd.x);
            pos += right * latOffset;

            float speedPref = rng.NextFloat(0.86f, 1.14f);
            float initSpeed = startWithCruiseSpeed
                ? math.min(lane.SpeedLimitMps, math.min(spec.MaxSpeedMps, globalMaxSpeedMps)) * rng.NextFloat(0.45f, 0.85f)
                : math.min(lane.SpeedLimitMps * 0.5f, 6.0f);

            byte reckless = (byte)(rng.NextFloat() < config.RecklessDriverRatio ? 1 : 0);
            float tint = rng.NextFloat(0.82f, 1.12f);

            state.Active[slot] = 1;
            state.Types[slot] = vType;
            state.ControlOverrides[slot] = VehicleControlOverride.None;
            state.DecisionCooldowns[slot] = computeInitialCooldown(slot);
            state.Kinematics[slot] = new VehicleKinematics
            {
                Speed = initSpeed,
                Acceleration = 0f,
                LaneIndex = laneIdx,
                DistanceAlongLane = distAlongLane,
                TransitionIndex = -1,
                DistanceAlongCurve = 0f,
                SubLaneIndex = subLane,
                LateralOffset = latOffset,
                TargetLateralOffset = latOffset,
                Position = pos,
                Forward = fwd
            };

            uint tripId = ++tripCounter;
            state.Behavior[slot] = new VehicleBehaviorState
            {
                TripId = tripId,
                TransitState = (byte)VehicleTransitState.Cruising,
                RecklessFlag = reckless,
                ReachedDestination = 0,
                NeedsReroute = 0,
                SpeedPreference = speedPref,
                CooperationWillingness = MesoDriverTraits.ComputeCooperationWillingness(config.RandomSeed, tripId),
                WaitTimer = 0f,
                BlockTimer = 0f,
                LaneChangeCooldown = rng.NextFloat(0.5f, 2.0f),
                ColorTint = tint,
                PlannedTransitionIndex = -1
            };

            state.RouteHeaders[slot] = new VehicleRouteHeader
            {
                CurrentStep = 0,
                RouteLength = 1,
                DestinationLaneIndex = goalLaneIdx
            };
            state.RouteLaneBuffer[slot * TrafficSimulationState.MaxRouteLength] = laneIdx;

            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            state.InstanceMatrices[slot] = float4x4.TRS(pos + new float3(0f, 0.04f, 0f), rot, new float3(spec.Width, spec.Height, spec.Length));
            float4 col = spec.BaseColor * tint;
            col.w = 1f;
            state.InstanceColors[slot] = col;
            state.InstanceVisible[slot] = 1;
        }

        public int PickOriginLaneWithClearance(
            TrafficGraphData graph,
            TrafficSimulationState state,
            in TrafficConfig config,
            ref Unity.Mathematics.Random rng,
            out VehicleType vType,
            out byte subLane)
        {
            vType = config.SampleVehicleType(ref rng);
            VehicleSpec spec = VehicleSpec.Get(vType, config.Profile);
            subLane = 0;

            var corePool = graph.CoreDrivableLanes.Length > 0 ? graph.CoreDrivableLanes : graph.DrivableLanes;
            bool strictBoundary = config.StrictBoundaryToBoundaryFlow && graph.BoundaryEntryLanes.Length > 0;
            bool useBoundary = strictBoundary || (graph.BoundaryEntryLanes.Length > 0 && rng.NextFloat() < 0.45f);
            int poolLen = useBoundary ? graph.BoundaryEntryLanes.Length : corePool.Length;
            if (poolLen == 0) return -1;

            int maxAttempts = strictBoundary ? math.max(12, poolLen) : 12;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                int laneIdx = useBoundary
                    ? graph.BoundaryEntryLanes[rng.NextInt(0, poolLen)]
                    : corePool[rng.NextInt(0, poolLen)];

                LaneData lane = graph.Lanes[laneIdx];
                if (lane.Length < spec.Length + 3.0f) continue;

                if ((lane.AllowedVehicleMask & (byte)VehicleSpec.ToMask(vType)) == 0)
                {
                    vType = VehicleType.Motorbike;
                    spec = VehicleSpec.Get(vType, config.Profile);
                }

                // Require enough entry clearance so newly spawned vehicle never overlaps an existing queue
                if (state.LaneStats[laneIdx].TailClearance >= spec.Length + 3.0f)
                {
                    subLane = SampleSubLane(in lane, in spec, in config, ref rng);
                    return laneIdx;
                }
            }

            return -1;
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
                    return targets.BoundaryExits[rng.NextInt(0, targets.BoundaryExits.Length)];
                }

                // Fallback to unfiltered boundary reachability (in case vehicle mask blocks outer lanes)
                if (vehicleType != VehicleType.Motorbike)
                {
                    ReachableTargets anyTargets = GetReachableTargets(graph, originLane, VehicleType.Motorbike);
                    if (anyTargets.BoundaryExits.Length > 0)
                    {
                        return anyTargets.BoundaryExits[rng.NextInt(0, anyTargets.BoundaryExits.Length)];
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
                return targets.BoundaryExits[rng.NextInt(0, targets.BoundaryExits.Length)];
            }

            if (targets.DrivableLanes.Length > 0)
            {
                return targets.DrivableLanes[rng.NextInt(0, targets.DrivableLanes.Length)];
            }

            if (targets.BoundaryExits.Length > 0)
            {
                return targets.BoundaryExits[rng.NextInt(0, targets.BoundaryExits.Length)];
            }

            return originLane;
        }

        private void SpawnRandomFleet(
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
            var candidates = new List<InitialPlace>();
            var places = new List<InitialPlace>(target);
            for (int pass = 0; pass < 3 && places.Count < target; pass++)
            {
                candidates.Clear();
                places.Clear();
                foreach (int index in graph.DrivableLanes)
                {
                    LaneData lane = graph.Lanes[index];
                    if ((lane.Flags & (byte)LaneFlags.DeadEndTrap) != 0 || lane.Layer != 0) continue;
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
                            candidates.Add(new InitialPlace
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
                for (int n = candidates.Count; n > 0 && places.Count < target; n--)
                {
                    int pick = rng.NextInt(n);
                    InitialPlace place = candidates[pick];
                    candidates[pick] = candidates[n - 1];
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
                int goal = atExit ? p.Lane : PickDestinationLane(graph, in config, ref rng, p.Lane, p.Type);
                InitializeVehicleSlot(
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
            if (batch > 0) ExecutePathBatchWithRetry(graph, state, pathfinder, pathRequestBatch, in config, ref rng, ref tripCounter, batch, maxRetries: 3);
        }

        private static byte SampleSubLane(in LaneData lane, in VehicleSpec spec, in TrafficConfig config, ref Unity.Mathematics.Random rng)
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

        private ReachableTargets GetReachableTargets(TrafficGraphData graph, int originLane, VehicleType vehicleType)
        {
            if (originLane < 0 || originLane >= graph.Lanes.Length)
            {
                return new ReachableTargets { BoundaryExits = Array.Empty<int>(), DrivableLanes = Array.Empty<int>() };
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

        private static int FindFreeSlot(TrafficSimulationState state)
        {
            for (int i = 0; i < state.Capacity; i++)
            {
                if (state.Active[i] == 0) return i;
            }
            return -1;
        }
    }
}
