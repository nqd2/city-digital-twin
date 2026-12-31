using System;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stateless zero-allocation Stage 5 processor for trip completion, gridlock clearing,
    /// demand management spawning/despawning, and budgeted Burst A* pathfinding.
    /// Operates via explicit ref RNG and tripCounter parameters to preserve bit-identical determinism.
    /// </summary>
    internal static class TrafficTripLifecycleProcessor
    {
        public static void Process(
            TrafficGraphData graph,
            TrafficSimulationState state,
            TrafficPathfinder pathfinder,
            NativeArray<PathfindRequest> pathRequestBatch,
            TrafficFleetSpawner fleetSpawner,
            Func<int, float> computeInitialCooldown,
            in TrafficConfig config,
            float globalMaxSpeedMps,
            int targetVehicleCount,
            bool autoManageDemand,
            in SpawnProtectionVolume currentSpawnProtection,
            ref Unity.Mathematics.Random rng,
            ref uint tripCounter,
            ref int totalCompletedTrips,
            ref int pendingPathRequests,
            ref int lastStepDeferredProtectedSpawns,
            ref int totalDeferredProtectedSpawns)
        {
            int cap = state.Capacity;
            int activeCount = 0;
            int batchCount = 0;
            int budget = math.clamp(config.MaxPathfindsPerStep, 4, pathRequestBatch.Length);
            int pendingReroutes = 0;

            int gridlockClears = 0;
            bool allowGridlockClear = autoManageDemand && !config.StrictBoundaryToBoundaryFlow;
            float junctionStuckSec = math.max(9.0f, config.DeadlockTimeoutSec * 1.5f);
            float laneStuckSec = math.max(18.0f, config.DeadlockTimeoutSec * 3.0f);

            // 1. Recycle finished vehicles (and clear permanent OBB gridlocks) and collect reroute requests
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0) continue;

                VehicleBehaviorState beh = state.Behavior[v];
                if (beh.ReachedDestination != 0)
                {
                    state.Active[v] = 0;
                    state.InstanceVisible[v] = 0;
                    state.ControlOverrides[v] = VehicleControlOverride.None;
                    state.DecisionCooldowns[v] = 0f;
                    totalCompletedTrips++;
                    continue;
                }

                if (allowGridlockClear && gridlockClears < 2)
                {
                    bool stuckInJunction = beh.TransitState == (byte)VehicleTransitState.TraversingJunction &&
                                           beh.WaitTimer >= junctionStuckSec;
                    bool stuckNonSignal = beh.TransitState != (byte)VehicleTransitState.WaitingSignal &&
                                          beh.WaitTimer >= laneStuckSec;
                    if (stuckInJunction || stuckNonSignal)
                    {
                        state.Active[v] = 0;
                        state.InstanceVisible[v] = 0;
                        state.ControlOverrides[v] = VehicleControlOverride.None;
                        state.DecisionCooldowns[v] = 0f;
                        gridlockClears++;
                        continue;
                    }
                }

                activeCount++;

                if (beh.NeedsReroute != 0)
                {
                    VehicleKinematics kin = state.Kinematics[v];
                    // Never run A* from the incoming lane while mid-junction; wait until the curve completes onto ToLaneIndex!
                    if (kin.TransitionIndex >= 0)
                    {
                        pendingReroutes++;
                    }
                    else if (batchCount < budget)
                    {
                        VehicleRouteHeader hdr = state.RouteHeaders[v];
                        int goal = hdr.DestinationLaneIndex >= 0 && hdr.DestinationLaneIndex != kin.LaneIndex
                            ? hdr.DestinationLaneIndex
                            : fleetSpawner.PickDestinationLane(graph, in config, ref rng, kin.LaneIndex, state.Types[v]);

                        pathRequestBatch[batchCount++] = new PathfindRequest
                        {
                            VehicleId = v,
                            StartLaneIndex = kin.LaneIndex,
                            GoalLaneIndex = goal,
                            VehicleType = state.Types[v],
                            Seed = ++tripCounter
                        };
                    }
                    else
                    {
                        pendingReroutes++;
                    }
                }
            }

            // 2. Despawn excess / spawn new O-D trips only when continuous demand management is enabled
            if (autoManageDemand)
            {
                int desired = math.clamp(targetVehicleCount, 0, cap);
                if (activeCount > desired)
                {
                    int toRemove = activeCount - desired;
                    for (int v = cap - 1; v >= 0 && toRemove > 0; v--)
                    {
                        if (state.Active[v] != 0)
                        {
                            state.Active[v] = 0;
                            state.InstanceVisible[v] = 0;
                            state.ControlOverrides[v] = VehicleControlOverride.None;
                            state.DecisionCooldowns[v] = 0f;
                            activeCount--;
                            toRemove--;
                        }
                    }
                }

                // 3. Spawn new O-D trips up to desired count (budgeted per step for smooth frame times)
                lastStepDeferredProtectedSpawns = 0;
                SpawnProtectionVolume spawnProtection = currentSpawnProtection;
                int spawnCap = config.StrictBoundaryToBoundaryFlow && graph.BoundaryEntryLanes.Length > 0
                    ? math.max(8, graph.BoundaryEntryLanes.Length)
                    : math.max(4, budget - batchCount);
                int maxSpawnsThisStep = math.min(desired - activeCount, spawnCap);
                if (maxSpawnsThisStep > 0 && graph.DrivableLanes.Length > 0)
                {
                    int spawned = 0;
                    for (int v = 0; v < cap && spawned < maxSpawnsThisStep; v++)
                    {
                        if (state.Active[v] != 0) continue;

                        int originLane = fleetSpawner.PickOriginLaneWithClearance(
                            graph, state, in config, in spawnProtection, 2.0f,
                            ref rng, out VehicleType vType, out byte subLane, out bool deferredByProtection);
                        if (originLane < 0)
                        {
                            if (deferredByProtection)
                            {
                                lastStepDeferredProtectedSpawns++;
                                totalDeferredProtectedSpawns++;
                            }
                            break;
                        }

                        int goalLane = fleetSpawner.PickDestinationLane(graph, in config, ref rng, originLane, vType);
                        fleetSpawner.InitializeVehicleSlot(
                            graph, state, in config, globalMaxSpeedMps, ref rng, ref tripCounter,
                            computeInitialCooldown,
                            v, vType, originLane, 2.0f, subLane, goalLane, startWithCruiseSpeed: false);

                        if (batchCount < budget)
                        {
                            pathRequestBatch[batchCount++] = new PathfindRequest
                            {
                                VehicleId = v,
                                StartLaneIndex = originLane,
                                GoalLaneIndex = goalLane,
                                VehicleType = vType,
                                Seed = ++tripCounter
                            };
                        }
                        else
                        {
                            var b = state.Behavior[v];
                            b.NeedsReroute = 1;
                            state.Behavior[v] = b;
                            pendingReroutes++;
                        }

                        spawned++;
                    }
                }
            }

            pendingPathRequests = pendingReroutes;

            // 4. Execute budgeted A* batch in Burst (with 1 fast retry for unreachable O-D pairs)
            if (batchCount > 0)
            {
                fleetSpawner.ExecutePathBatchWithRetry(
                    graph, state, pathfinder, pathRequestBatch,
                    in config, ref rng, ref tripCounter, batchCount, maxRetries: 1);
            }
        }
    }
}
