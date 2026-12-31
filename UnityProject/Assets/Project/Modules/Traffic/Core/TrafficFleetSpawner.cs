using System;
using Project.Traffic.Meso;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Orchestrates vehicle slot initialization, deterministic manual spawning,
    /// batched A* path retries, and delegates O-D sampling and initial fleet placement
    /// to TrafficOriginDestinationSampler and InitialFleetPlacementStrategy.
    /// </summary>
    internal sealed class TrafficFleetSpawner
    {
        private readonly TrafficOriginDestinationSampler _odSampler = new TrafficOriginDestinationSampler();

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
            InitialFleetPlacementStrategy.SpawnInitialVehicles(
                this,
                _odSampler,
                graph,
                state,
                pathfinder,
                pathRequestBatch,
                in config,
                globalMaxSpeedMps,
                ref rng,
                ref tripCounter,
                computeInitialCooldown,
                count);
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
                        int newGoal = _odSampler.PickDestinationLane(graph, in config, ref rng, startLane, vType);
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
            return _odSampler.PickOriginLaneWithClearance(graph, state, in config, ref rng, out vType, out subLane);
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
            return _odSampler.PickOriginLaneWithClearance(
                graph, state, in config, in spawnProtection, spawnDistAlongLane,
                ref rng, out vType, out subLane, out deferredByProtection);
        }

        public int PickDestinationLane(
            TrafficGraphData graph,
            in TrafficConfig config,
            ref Unity.Mathematics.Random rng,
            int originLane,
            VehicleType vehicleType = VehicleType.Motorbike)
        {
            return _odSampler.PickDestinationLane(graph, in config, ref rng, originLane, vehicleType);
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
