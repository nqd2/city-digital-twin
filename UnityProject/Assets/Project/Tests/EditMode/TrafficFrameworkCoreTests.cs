using System;
using System.Collections.Generic;
using NUnit.Framework;
using Project.Traffic.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Standalone unit tests for Project.Traffic.Framework using TrafficMapBuilder only
    /// (zero OSM/MapData dependency and zero BrainFramework dependency).
    /// </summary>
    [TestFixture]
    public class TrafficFrameworkCoreTests
    {
        private sealed class DelegateDecisionProvider : ITrafficDecisionProvider
        {
            private readonly Func<int, VehicleType, bool> _shouldControl;
            private readonly Func<int, ITrafficObservationProvider, VehicleDecisionSet> _evaluate;

            public int EvaluationCount { get; private set; }
            public int StepCompletedCount { get; private set; }

            public DelegateDecisionProvider(
                Func<int, ITrafficObservationProvider, VehicleDecisionSet> evaluate,
                Func<int, VehicleType, bool> shouldControl = null)
            {
                _evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
                _shouldControl = shouldControl;
            }

            public bool ShouldControlVehicle(int vehicleId, VehicleType type)
            {
                return _shouldControl == null || _shouldControl(vehicleId, type);
            }

            public VehicleDecisionSet EvaluateVehicle(int vehicleId, ITrafficObservationProvider observations)
            {
                EvaluationCount++;
                return _evaluate(vehicleId, observations);
            }

            public void OnStepCompleted(int stepIndex, double simTimeSec)
            {
                StepCompletedCount++;
            }
        }

        [Test]
        public void StandaloneMapBuilder_CreatesValidGraphAndSimulatesVehicles()
        {
            // 1. Two-way road preset
            TrafficMapDescriptor twoWay = TrafficMapBuilder.CreateTwoWayRoad(
                length: 140f,
                lanesPerDirection: 2,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f);

            Assert.AreEqual(1, twoWay.Segments.Count);
            Assert.AreEqual(4, twoWay.Lanes.Count);

            using (var engine = new TrafficSimulationEngine(
                twoWay,
                targetVehicleCount: 16,
                globalMaxSpeedMps: 13.9f,
                config: TrafficConfig.Default,
                initialCapacity: 64,
                spawnInitialFleet: true))
            {
                Assert.IsTrue(engine.IsInitialized);
                Assert.AreEqual(4, engine.Graph.Lanes.Length);
                Assert.Greater(engine.ActiveVehicleCount, 0);

                for (int step = 0; step < 60; step++)
                {
                    engine.Step(1f / 30f);
                }

                int moving = 0;
                for (int i = 0; i < engine.State.Capacity; i++)
                {
                    if (engine.State.Active[i] == 0) continue;
                    VehicleKinematics kin = engine.State.Kinematics[i];
                    Assert.IsFalse(float.IsNaN(kin.Speed));
                    Assert.GreaterOrEqual(kin.Speed, 0f);
                    if (kin.Speed > 0.2f) moving++;
                }

                Assert.Greater(moving, 0, "Vehicles on standalone two-way road must move cleanly.");
            }

            // 2. Signaled 4-way crossroad preset + ITrafficMapSource constructor
            TrafficMapDescriptor crossroad = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 80f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.TrafficSignal,
                signalCycleTime: 36f);

            Assert.AreEqual(4, crossroad.Segments.Count);
            Assert.AreEqual(8, crossroad.Lanes.Count);
            Assert.AreEqual(1, crossroad.Junctions.Count);

            using (var engine = new TrafficSimulationEngine(
                crossroad,
                targetVehicleCount: 20,
                globalMaxSpeedMps: 13.9f,
                config: TrafficConfig.Default,
                initialCapacity: 64,
                spawnInitialFleet: true))
            {
                Assert.IsTrue(engine.IsInitialized);
                Assert.AreEqual(1, engine.Graph.SignaledJunctionCount);
                Assert.AreEqual(TrafficControlKind.TrafficSignal, engine.Graph.Junctions[0].ControlKind);
                Assert.Greater(engine.Graph.Transitions.Length, 0);

                float initialPhaseElapsed = engine.State.JunctionLights[0].PhaseElapsed;
                for (int step = 0; step < 90; step++)
                {
                    engine.Step(1f / 30f);
                }

                Assert.Greater(engine.StepIndex, 0);
                Assert.Greater(engine.SimulationTimeSec, 2.5);
                Assert.AreNotEqual(initialPhaseElapsed, engine.State.JunctionLights[0].PhaseElapsed,
                    "Signaled crossroad light timer must advance during simulation.");
            }

            // 3. Verify fluent TrafficMapBuilder also works directly as ITrafficMapSource
            var fluentBuilder = new TrafficMapBuilder();
            fluentBuilder.AddRoadSegment(
                new Vector3(0f, 0f, 0f),
                new Vector3(120f, 0f, 0f),
                forwardLanes: 1,
                backwardLanes: 1,
                out _,
                out _);

            using (var sourceEngine = new TrafficSimulationEngine(
                (ITrafficMapSource)fluentBuilder,
                targetVehicleCount: 6,
                globalMaxSpeedMps: 12f,
                config: TrafficConfig.Default,
                initialCapacity: 32,
                spawnInitialFleet: true))
            {
                Assert.IsTrue(sourceEngine.IsInitialized);
                Assert.AreEqual(2, sourceEngine.Graph.Lanes.Length);
                sourceEngine.Step(1f / 30f);
                Assert.AreEqual(1, sourceEngine.StepIndex);
            }
        }

        [Test]
        public void DecisionProvider_LongitudinalStopAndTargetSpeed_OverridesIdm()
        {
            TrafficMapDescriptor corridor = TrafficMapBuilder.CreateMultiLaneCorridor(
                segmentCount: 1,
                segmentLength: 260f,
                forwardLanes: 1,
                backwardLanes: 0,
                laneWidth: 3.5f,
                speedLimitMps: 15f);

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = false;

            // A. Stop command must halt moving vehicle cleanly
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 20f, initialSpeed: 10f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                var stopProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(LongitudinalCommand.Stop(), LateralCommand.Default, RoutingCommand.Default));

                engine.SetDecisionProvider(stopProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 90; step++)
                {
                    engine.Step(1f / 30f);
                }

                VehicleKinematics kin = engine.State.Kinematics[car];
                Assert.Greater(stopProvider.EvaluationCount, 0);
                Assert.Less(kin.Speed, 0.2f, "LongitudinalCommand.Stop must bring vehicle to a complete halt.");
                Assert.Less(kin.DistanceAlongLane, 80f, "Stopped vehicle must not continue cruising down the lane.");
            }

            // B. Cruise(5.0f) must hold target speed well below 15 m/s default IDM speed
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 15f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 10f, initialSpeed: 11f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                var cruiseProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(LongitudinalCommand.Cruise(5.0f), LateralCommand.Default, RoutingCommand.Default));

                engine.SetDecisionProvider(cruiseProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 150; step++)
                {
                    engine.Step(1f / 30f);
                }

                VehicleKinematics kin = engine.State.Kinematics[car];
                Assert.AreEqual(5.0f, kin.Speed, 0.7f,
                    "LongitudinalCommand.Cruise(5.0f) must override default IDM free-flow speed and hold ~5 m/s.");
            }

            // C. Negative and huge speeds must be safely clamped to [0, speedCap]
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int negCar = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 20f, initialSpeed: 8f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                var negProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(LongitudinalCommand.Cruise(-100f), LateralCommand.Default, RoutingCommand.Default));

                engine.SetDecisionProvider(negProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 90; step++)
                {
                    engine.Step(1f / 30f);
                    float spd = engine.State.Kinematics[negCar].Speed;
                    Assert.IsFalse(float.IsNaN(spd), "Negative target speed must never produce NaN.");
                    Assert.GreaterOrEqual(spd, 0f, "Vehicle speed must never become negative.");
                }

                Assert.Less(engine.State.Kinematics[negCar].Speed, 0.25f,
                    "Negative target speed must clamp to 0 and halt vehicle safely.");
            }

            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int hugeCar = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 10f, initialSpeed: 10f,
                    destinationLaneIndex: 0, computeAStarRoute: false);

                var hugeProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(LongitudinalCommand.Cruise(9999f), LateralCommand.Default, RoutingCommand.Default));

                engine.SetDecisionProvider(hugeProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 120; step++)
                {
                    engine.Step(1f / 30f);
                    float spd = engine.State.Kinematics[hugeCar].Speed;
                    Assert.IsFalse(float.IsNaN(spd), "Huge target speed must never produce NaN.");
                    Assert.LessOrEqual(spd, 14.05f,
                        "Huge target speed must be clamped to speedCap (<= GlobalMaxSpeedMps 14 m/s).");
                }
            }
        }

        [Test]
        public void DecisionProvider_LateralOverride_ChangesLaneOrSubLaneSafely()
        {
            TrafficMapDescriptor corridor = TrafficMapBuilder.CreateMultiLaneCorridor(
                segmentCount: 2,
                segmentLength: 140f,
                forwardLanes: 2,
                backwardLanes: 0,
                laneWidth: 3.5f,
                speedLimitMps: 14f);

            var cfg = TrafficConfig.Default;
            cfg.ApplyProfileDefaults(TrafficProfile.VietnamUrban);
            cfg.EnableDynamicLaneSelection = false; // Default DLS disabled so only lateral override acts

            // A. Lateral ChangeRight switches cleanly to clear adjacent lane 1
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreEqual(1, engine.Graph.Lanes[0].AdjacentRightLaneIndex);

                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 25f, initialSpeed: 8f,
                    destinationLaneIndex: 2, computeAStarRoute: false);
                engine.AssignRouteManual(car, 0, 2);

                var changeRightProvider = new DelegateDecisionProvider((id, obs) =>
                {
                    LaneObservation lane = obs.GetLaneObservation(id);
                    LateralCommand lat = lane.LaneIndex == 0
                        ? LateralCommand.ChangeRight(respectSafetyGap: true)
                        : LateralCommand.KeepLane();
                    return new VehicleDecisionSet(LongitudinalCommand.Default, lat, RoutingCommand.Default);
                });

                engine.SetDecisionProvider(changeRightProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 30; step++)
                {
                    engine.Step(1f / 30f);
                }

                Assert.AreEqual(1, engine.State.Kinematics[car].LaneIndex,
                    "LateralCommand.ChangeRight must move vehicle onto clear adjacent right lane 1.");
            }

            // B. Lateral ChangeRight with respectSafetyGap=true refuses unsafe merge into side-by-side car
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, 0, distanceAlongLane: 30f, initialSpeed: 8f,
                    destinationLaneIndex: 2, computeAStarRoute: false);
                int blocker = engine.SpawnVehicleManual(
                    VehicleType.Car, 1, distanceAlongLane: 30f, initialSpeed: 8f,
                    destinationLaneIndex: 3, computeAStarRoute: false);
                engine.AssignRouteManual(car, 0, 2);
                engine.AssignRouteManual(blocker, 1, 3);

                var unsafeRightProvider = new DelegateDecisionProvider(
                    (id, obs) => new VehicleDecisionSet(
                        LongitudinalCommand.Default,
                        LateralCommand.ChangeRight(respectSafetyGap: true),
                        RoutingCommand.Default),
                    (id, t) => id == car);

                engine.SetDecisionProvider(unsafeRightProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 15; step++)
                {
                    // Keep blocker directly beside test car
                    VehicleKinematics bk = engine.State.Kinematics[blocker];
                    bk.DistanceAlongLane = engine.State.Kinematics[car].DistanceAlongLane;
                    bk.Speed = engine.State.Kinematics[car].Speed;
                    engine.State.Kinematics[blocker] = bk;

                    engine.Step(1f / 30f);
                }

                Assert.AreEqual(0, engine.State.Kinematics[car].LaneIndex,
                    "LateralCommand.ChangeRight(respectSafetyGap: true) must NOT merge into an occupied adjacent lane.");
            }

            // C. SetSubLane shifts motorbike safely to requested sub-lane
            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.GreaterOrEqual(engine.Graph.Lanes[0].SubLaneCount, 3);

                int moto = engine.SpawnVehicleManual(
                    VehicleType.Motorbike, 0, distanceAlongLane: 20f, initialSpeed: 8f,
                    subLaneIndex: 0, destinationLaneIndex: 2, computeAStarRoute: false);

                var subLaneProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(
                        LongitudinalCommand.Default,
                        LateralCommand.SetSubLane(2, respectSafetyGap: true),
                        RoutingCommand.Default));

                engine.SetDecisionProvider(subLaneProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                for (int step = 0; step < 15; step++)
                {
                    engine.Step(1f / 30f);
                }

                Assert.AreEqual(2, engine.State.Kinematics[moto].SubLaneIndex,
                    "LateralCommand.SetSubLane(2) must move motorbike to sub-lane 2 safely.");
            }
        }

        [Test]
        public void DecisionProvider_RoutingOverride_SelectsValidTransitionAndRejectsInvalid()
        {
            TrafficMapDescriptor crossroad = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 70f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 12f,
                controlKind: TrafficControlKind.None);

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = false;
            cfg.EnablePriorityRules = false;
            cfg.EnableBlockedJunctionCheck = false;

            using (var engine = new TrafficSimulationEngine(
                crossroad, 0, 12f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Locate an incoming lane with at least 2 distinct outgoing transitions
                int inLane = -1;
                for (int i = 0; i < engine.Graph.Lanes.Length; i++)
                {
                    if (engine.Graph.Lanes[i].TransitionCount >= 2)
                    {
                        inLane = i;
                        break;
                    }
                }

                Assert.GreaterOrEqual(inLane, 0, "Crossroad must have incoming lanes with >= 2 outgoing transitions.");

                LaneData laneData = engine.Graph.Lanes[inLane];
                int defaultTr = laneData.TransitionStart;
                int overrideTr = laneData.TransitionStart + 1;
                int defaultTargetLane = engine.Graph.Transitions[defaultTr].ToLaneIndex;
                int overrideTargetLane = engine.Graph.Transitions[overrideTr].ToLaneIndex;
                Assert.AreNotEqual(defaultTargetLane, overrideTargetLane);

                // A. Valid routing override redirects vehicle from defaultTargetLane onto overrideTargetLane
                int carA = engine.SpawnVehicleManual(
                    VehicleType.Car,
                    inLane,
                    distanceAlongLane: math.max(5f, laneData.Length - 18f),
                    initialSpeed: 8f,
                    destinationLaneIndex: defaultTargetLane,
                    computeAStarRoute: false);
                engine.AssignRouteManual(carA, inLane, defaultTargetLane);

                var validRouteProvider = new DelegateDecisionProvider((id, obs) =>
                {
                    LaneObservation lo = obs.GetLaneObservation(id);
                    RoutingCommand rc = lo.LaneIndex == inLane
                        ? RoutingCommand.UseTransition(overrideTr)
                        : RoutingCommand.Default;
                    return new VehicleDecisionSet(LongitudinalCommand.Default, LateralCommand.Default, rc);
                });

                engine.SetDecisionProvider(validRouteProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                int reachedLaneA = -1;
                for (int step = 0; step < 240; step++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Active[carA] == 0) break;
                    VehicleKinematics k = engine.State.Kinematics[carA];
                    if (k.LaneIndex != inLane && k.TransitionIndex < 0)
                    {
                        reachedLaneA = k.LaneIndex;
                        break;
                    }
                }

                Assert.AreEqual(overrideTargetLane, reachedLaneA,
                    "Valid RoutingCommand.UseTransition must steer vehicle onto the requested outgoing lane.");
            }

            // B. Invalid transition index (out-of-range or belonging to another lane) is rejected safely
            using (var engine = new TrafficSimulationEngine(
                crossroad, 0, 12f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                int inLane = -1;
                int foreignTransition = -1;
                for (int i = 0; i < engine.Graph.Lanes.Length; i++)
                {
                    if (engine.Graph.Lanes[i].TransitionCount >= 2)
                    {
                        if (inLane < 0)
                        {
                            inLane = i;
                        }
                        else if (foreignTransition < 0)
                        {
                            foreignTransition = engine.Graph.Lanes[i].TransitionStart;
                        }
                    }
                }

                Assert.GreaterOrEqual(inLane, 0);
                Assert.GreaterOrEqual(foreignTransition, 0);

                LaneData laneData = engine.Graph.Lanes[inLane];
                int defaultTr = laneData.TransitionStart;
                int defaultTargetLane = engine.Graph.Transitions[defaultTr].ToLaneIndex;

                int carB = engine.SpawnVehicleManual(
                    VehicleType.Car,
                    inLane,
                    distanceAlongLane: math.max(5f, laneData.Length - 18f),
                    initialSpeed: 8f,
                    destinationLaneIndex: defaultTargetLane,
                    computeAStarRoute: false);
                engine.AssignRouteManual(carB, inLane, defaultTargetLane);

                // First supply a foreign transition belonging to a different lane; engine must ignore it and use planned route
                var invalidRouteProvider = new DelegateDecisionProvider((id, obs) =>
                    new VehicleDecisionSet(
                        LongitudinalCommand.Default,
                        LateralCommand.Default,
                        RoutingCommand.UseTransition(foreignTransition)));

                engine.SetDecisionProvider(invalidRouteProvider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                int reachedLaneB = -1;
                for (int step = 0; step < 240; step++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Active[carB] == 0) break;
                    VehicleKinematics k = engine.State.Kinematics[carB];
                    if (k.LaneIndex != inLane && k.TransitionIndex < 0)
                    {
                        reachedLaneB = k.LaneIndex;
                        break;
                    }
                }

                Assert.AreEqual(defaultTargetLane, reachedLaneB,
                    "Invalid foreign transition index must be rejected safely and fall back to the planned route.");
            }
        }

        [Test]
        public void NoDecisionProvider_ZeroBehaviorRegression_AndCleanDispose()
        {
            TrafficMapDescriptor map = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 75f,
                lanesPerDirection: 2,
                laneWidth: 3.5f,
                speedLimitMps: 13.9f,
                controlKind: TrafficControlKind.TrafficSignal,
                signalCycleTime: 40f);

            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 1337u;

            float3[] baselinePositions;
            float[] baselineSpeeds;
            int baselineActive;

            // Run 1: pure Burst engine with no decision provider ever attached
            using (var engineA = new TrafficSimulationEngine(map, 18, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: true))
            {
                Assert.IsNull(engineA.DecisionProvider);
                for (int step = 0; step < 60; step++)
                {
                    engineA.Step(1f / 30f);
                }

                baselineActive = engineA.ActiveVehicleCount;
                baselinePositions = new float3[engineA.State.Capacity];
                baselineSpeeds = new float[engineA.State.Capacity];
                for (int i = 0; i < engineA.State.Capacity; i++)
                {
                    baselinePositions[i] = engineA.State.Kinematics[i].Position;
                    baselineSpeeds[i] = engineA.State.Kinematics[i].Speed;
                }
            }

            // Run 2: attach then ClearDecisionProvider before stepping -> must match pure Burst run identically
            TrafficSimulationEngine engineB = new TrafficSimulationEngine(map, 18, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: true);
            TrafficGraphData graphRefB = engineB.Graph;
            TrafficSimulationState stateRefB = engineB.State;
            try
            {
                var dummy = new DelegateDecisionProvider((id, obs) => VehicleDecisionSet.Default);
                engineB.SetDecisionProvider(dummy, TrafficDecisionOptions.Default);
                Assert.IsNotNull(engineB.DecisionProvider);

                engineB.ClearDecisionProvider();
                Assert.IsNull(engineB.DecisionProvider);

                for (int step = 0; step < 60; step++)
                {
                    engineB.Step(1f / 30f);
                }

                Assert.AreEqual(0, dummy.EvaluationCount, "Cleared provider must never be invoked.");
                Assert.AreEqual(baselineActive, engineB.ActiveVehicleCount);
                for (int i = 0; i < engineB.State.Capacity; i++)
                {
                    Assert.AreEqual(baselineSpeeds[i], engineB.State.Kinematics[i].Speed, 1e-4f,
                        $"Slot {i} speed diverged after ClearDecisionProvider.");
                    Assert.Less(math.distance(baselinePositions[i], engineB.State.Kinematics[i].Position), 1e-3f,
                        $"Slot {i} position diverged after ClearDecisionProvider.");
                }
            }
            finally
            {
                engineB.Dispose();
            }

            Assert.IsFalse(engineB.IsInitialized, "Disposed engine must report IsInitialized == false.");
            Assert.IsNull(engineB.Graph, "Disposed engine must clear Graph reference.");
            Assert.IsFalse(graphRefB.IsCreated, "Disposed engine must dispose Graph NativeArrays.");
            Assert.IsNull(engineB.State, "Disposed engine must clear State reference.");
            Assert.IsFalse(stateRefB.IsCreated, "Disposed engine must dispose State NativeArrays.");

            // Repeated create/step/dispose zero-leak verification
            for (int cycle = 0; cycle < 5; cycle++)
            {
                using (var temp = new TrafficSimulationEngine(map, 10, 13.9f, cfg, initialCapacity: 64, spawnInitialFleet: true))
                {
                    for (int s = 0; s < 10; s++)
                    {
                        temp.Step(1f / 30f);
                    }
                    Assert.IsTrue(temp.IsInitialized);
                }
            }
        }

        [Test]
        public void FootwayPedestrianCycleway_ExcludedFromDrivableLanesAndTransitions()
        {
            var builder = new TrafficMapBuilder();
            TrafficJunctionDescriptor junc = builder.AddJunction(1UL, Vector3.zero, TrafficControlKind.None);

            // Vehicular Primary road (west -> east across junction)
            builder.AddRoadSegment(
                new Vector3(-60f, 0f, 0f), new Vector3(-6f, 0f, 0f),
                forwardLanes: 1, backwardLanes: 0,
                out List<string> primaryIn, out _,
                laneWidth: 3.5f, speedLimitMps: 13.9f, roadClass: TrafficRoadClass.Primary, idPrefix: "prim_in");
            builder.AddRoadSegment(
                new Vector3(6f, 0f, 0f), new Vector3(60f, 0f, 0f),
                forwardLanes: 1, backwardLanes: 0,
                out List<string> primaryOut, out _,
                laneWidth: 3.5f, speedLimitMps: 13.9f, roadClass: TrafficRoadClass.Primary, idPrefix: "prim_out");

            // Parallel/intersecting Footway, Pedestrian, and Cycleway segments
            builder.AddRoadSegment(
                new Vector3(-60f, 0f, 6f), new Vector3(-6f, 0f, 6f),
                forwardLanes: 1, backwardLanes: 0,
                out List<string> footIn, out _,
                laneWidth: 2.0f, speedLimitMps: 4.0f, roadClass: TrafficRoadClass.Footway, idPrefix: "foot_in");
            builder.AddRoadSegment(
                new Vector3(0f, 0f, -60f), new Vector3(0f, 0f, -6f),
                forwardLanes: 1, backwardLanes: 0,
                out List<string> pedIn, out _,
                laneWidth: 2.5f, speedLimitMps: 4.0f, roadClass: TrafficRoadClass.Pedestrian, idPrefix: "ped_in");
            builder.AddRoadSegment(
                new Vector3(0f, 0f, 6f), new Vector3(0f, 0f, 60f),
                forwardLanes: 1, backwardLanes: 0,
                out List<string> cycleOut, out _,
                laneWidth: 2.0f, speedLimitMps: 6.0f, roadClass: TrafficRoadClass.Cycleway, idPrefix: "cycle_out");

            // Connect both valid vehicular and forbidden non-vehicular pairs at the junction
            builder.ConnectLanes(junc, primaryIn[0], primaryOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(junc, primaryIn[0], cycleOut[0], TrafficTurnDirection.Left);
            builder.ConnectLanes(junc, footIn[0], primaryOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(junc, pedIn[0], cycleOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(junc, pedIn[0], primaryOut[0], TrafficTurnDirection.Right);

            TrafficMapDescriptor desc = builder.Build();

            using (TrafficGraphData graph = TrafficGraphBuilder.Build(desc, Allocator.Temp))
            {
                Assert.IsTrue(graph.IsCreated);
                Assert.AreEqual(desc.Lanes.Count, graph.Lanes.Length);

                var nonVehicularIndices = new HashSet<int>();
                var vehicularIndices = new HashSet<int>();

                for (int i = 0; i < desc.Lanes.Count; i++)
                {
                    Assert.IsTrue(desc.TryGetSegment(desc.Lanes[i].ParentSegmentId, out TrafficSegmentDescriptor seg));
                    if (TrafficGraphBuilder.IsNonVehicularRoadClass(seg.RoadClass))
                    {
                        nonVehicularIndices.Add(i);
                    }
                    else
                    {
                        vehicularIndices.Add(i);
                    }
                }

                Assert.AreEqual(3, nonVehicularIndices.Count, "Expected Footway, Pedestrian, and Cycleway lanes.");
                Assert.AreEqual(2, vehicularIndices.Count, "Expected 2 vehicular Primary lanes.");

                foreach (int idx in nonVehicularIndices)
                {
                    LaneData lane = graph.Lanes[idx];
                    Assert.AreEqual((byte)VehicleTypeMask.None, lane.AllowedVehicleMask,
                        $"Non-vehicular lane {desc.Lanes[idx].LaneId} must have AllowedVehicleMask == 0.");
                    Assert.AreEqual(0, lane.TransitionCount,
                        $"Non-vehicular lane {desc.Lanes[idx].LaneId} must emit 0 outgoing transitions.");
                }

                void AssertNoneIn(NativeArray<int> array, string arrayName)
                {
                    for (int i = 0; i < array.Length; i++)
                    {
                        Assert.IsFalse(nonVehicularIndices.Contains(array[i]),
                            $"Non-vehicular lane index {array[i]} must NOT appear in {arrayName}.");
                    }
                }

                AssertNoneIn(graph.DrivableLanes, nameof(graph.DrivableLanes));
                AssertNoneIn(graph.CoreDrivableLanes, nameof(graph.CoreDrivableLanes));
                AssertNoneIn(graph.BoundaryEntryLanes, nameof(graph.BoundaryEntryLanes));
                AssertNoneIn(graph.BoundaryExitLanes, nameof(graph.BoundaryExitLanes));

                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    Assert.IsFalse(nonVehicularIndices.Contains(tr.FromLaneIndex),
                        "No transition may originate from a non-vehicular lane.");
                    Assert.IsFalse(nonVehicularIndices.Contains(tr.ToLaneIndex),
                        "No transition may enter a non-vehicular lane.");
                }

                // Primary vehicular road remains valid and connected
                Assert.GreaterOrEqual(graph.DrivableLanes.Length, 2);
                Assert.AreEqual(1, graph.Transitions.Length, "Only the Primary -> Primary transition should remain.");
            }
        }

        [Test]
        public void LateralOverride_WhileStopped_DoesNotSlideSideways()
        {
            TrafficMapDescriptor corridor = TrafficMapBuilder.CreateMultiLaneCorridor(
                segmentCount: 2,
                segmentLength: 140f,
                forwardLanes: 2,
                backwardLanes: 0,
                laneWidth: 3.5f,
                speedLimitMps: 14f);

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(
                corridor, 0, 14f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                Assert.AreEqual(0, engine.Graph.Lanes[1].AdjacentLeftLaneIndex,
                    "Lane 1 must have lane 0 as its adjacent left lane.");

                int car = engine.SpawnVehicleManual(
                    VehicleType.Car, laneIndex: 1, distanceAlongLane: 30f, initialSpeed: 0f,
                    destinationLaneIndex: 3, computeAStarRoute: false);
                engine.AssignRouteManual(car, 1, 3);

                bool keepStopped = true;
                var provider = new DelegateDecisionProvider((id, obs) => new VehicleDecisionSet(
                    keepStopped ? LongitudinalCommand.Stop() : LongitudinalCommand.Cruise(8f),
                    LateralCommand.ChangeLeft(respectSafetyGap: false),
                    RoutingCommand.Default));

                engine.SetDecisionProvider(provider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = 0f,
                    EnableStaggeredUpdates = false,
                    MaxControlledVehicles = 16
                });

                // While stopped (Speed == 0 < 2.0 m/s), ChangeLeft(respectSafetyGap: false) must NOT slide sideways
                for (int step = 0; step < 30; step++)
                {
                    engine.Step(1f / 30f);
                    VehicleKinematics kin = engine.State.Kinematics[car];
                    Assert.Less(kin.Speed, 2.0f);
                    Assert.AreEqual(1, kin.LaneIndex,
                        $"Stopped vehicle must NOT change lanes sideways at step {step}.");
                }

                // Sanity check: once moving >= 2.0 m/s, the exact same ChangeLeft override succeeds cleanly
                keepStopped = false;
                bool switchedOnceMoving = false;
                for (int step = 0; step < 90; step++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Kinematics[car].LaneIndex == 0)
                    {
                        switchedOnceMoving = true;
                        break;
                    }
                }

                Assert.IsTrue(switchedOnceMoving,
                    "Once vehicle accelerates to >= 2.0 m/s, LateralCommand.ChangeLeft must execute normally.");
            }
        }

        [Test]
        public void StrictBoundaryToBoundaryFlow_SpawnsOnlyAtEntryAndDespawnsOnlyAtExit()
        {
            TrafficMapDescriptor corridor = TrafficMapBuilder.CreateMultiLaneCorridor(
                segmentCount: 3,
                segmentLength: 50f,
                forwardLanes: 2,
                backwardLanes: 2,
                laneWidth: 3.5f,
                speedLimitMps: 14f);

            var cfg = TrafficConfig.Default;
            cfg.StrictBoundaryToBoundaryFlow = true;

            using (var engine = new TrafficSimulationEngine(
                corridor, targetVehicleCount: 16, globalMaxSpeedMps: 14f, cfg, initialCapacity: 64, spawnInitialFleet: true))
            {
                var entrySet = new HashSet<int>();
                for (int i = 0; i < engine.Graph.BoundaryEntryLanes.Length; i++)
                    entrySet.Add(engine.Graph.BoundaryEntryLanes[i]);

                var exitSet = new HashSet<int>();
                for (int i = 0; i < engine.Graph.BoundaryExitLanes.Length; i++)
                    exitSet.Add(engine.Graph.BoundaryExitLanes[i]);

                Assert.Greater(entrySet.Count, 0, "Corridor must have boundary entry lanes.");
                Assert.Greater(exitSet.Count, 0, "Corridor must have boundary exit lanes.");

                var seenTrips = new HashSet<uint>();
                var lastLaneByTrip = new Dictionary<uint, int>();

                for (int v = 0; v < engine.State.Capacity; v++)
                {
                    if (engine.State.Active[v] == 0) continue;
                    uint tripId = engine.State.Behavior[v].TripId;
                    int laneIdx = engine.State.Kinematics[v].LaneIndex;
                    int destIdx = engine.State.RouteHeaders[v].DestinationLaneIndex;
                    Assert.IsTrue(entrySet.Contains(laneIdx), $"Initial vehicle {v} spawned on non-boundary lane {laneIdx}.");
                    Assert.IsTrue(exitSet.Contains(destIdx),
                        $"Initial vehicle {v} (type={engine.State.Types[v]}, lane={laneIdx}, trCount={engine.Graph.Lanes[laneIdx].TransitionCount}, " +
                        $"routeLen={engine.State.RouteHeaders[v].RouteLength}, entries=[{string.Join(",", entrySet)}], exits=[{string.Join(",", exitSet)}]) " +
                        $"targeted non-boundary exit lane {destIdx}.");
                    seenTrips.Add(tripId);
                    lastLaneByTrip[tripId] = laneIdx;
                }

                for (int step = 0; step < 540; step++)
                {
                    engine.Step(1f / 30f);

                    var currentlyActiveTrips = new HashSet<uint>();
                    for (int v = 0; v < engine.State.Capacity; v++)
                    {
                        if (engine.State.Active[v] == 0) continue;
                        uint tripId = engine.State.Behavior[v].TripId;
                        int laneIdx = engine.State.Kinematics[v].LaneIndex;
                        int destIdx = engine.State.RouteHeaders[v].DestinationLaneIndex;
                        currentlyActiveTrips.Add(tripId);

                        if (seenTrips.Add(tripId))
                        {
                            Assert.IsTrue(entrySet.Contains(laneIdx),
                                $"Newly spawned trip {tripId} at step {step} started on non-boundary lane {laneIdx}.");
                            Assert.IsTrue(exitSet.Contains(destIdx),
                                $"Newly spawned trip {tripId} at step {step} targeted non-boundary exit lane {destIdx}.");
                        }

                        lastLaneByTrip[tripId] = laneIdx;
                    }

                    var finishedTrips = new List<uint>();
                    foreach (var kv in lastLaneByTrip)
                    {
                        if (!currentlyActiveTrips.Contains(kv.Key))
                        {
                            Assert.IsTrue(exitSet.Contains(kv.Value),
                                $"Trip {kv.Key} despawned mid-map on non-boundary lane {kv.Value} at step {step}.");
                            finishedTrips.Add(kv.Key);
                        }
                    }
                    for (int i = 0; i < finishedTrips.Count; i++)
                    {
                        lastLaneByTrip.Remove(finishedTrips[i]);
                    }
                }

                Assert.Greater(engine.Metrics.TotalCompletedTrips, 0,
                    "Vehicles must traverse from outer entry boundary to outer exit boundary and complete trips.");
            }
        }

        [Test]
        public void ZeroMarginFourWayCrossroad_RightTurnsNeverSpin270Degrees()
        {
            // Mimics real OSM geometry where all 4 arms meet directly at the junction node (0,0,0) with zero pre-setback.
            var builder = new TrafficMapBuilder();
            var center = builder.AddJunction(1UL, Vector3.zero, TrafficControlKind.None, 0f);

            builder.AddRoadSegment(new Vector3(-60f, 0f, 0f), Vector3.zero, 1, 1, out var westIn, out var westOut, 3.2f, 12f, TrafficRoadClass.Residential, idPrefix: "w");
            builder.AddRoadSegment(Vector3.zero, new Vector3(60f, 0f, 0f), 1, 1, out var eastOut, out var eastIn, 3.2f, 12f, TrafficRoadClass.Residential, idPrefix: "e");
            builder.AddRoadSegment(new Vector3(0f, 0f, -60f), Vector3.zero, 1, 1, out var southIn, out var southOut, 3.2f, 12f, TrafficRoadClass.Residential, idPrefix: "s");
            builder.AddRoadSegment(Vector3.zero, new Vector3(0f, 0f, 60f), 1, 1, out var northOut, out var northIn, 3.2f, 12f, TrafficRoadClass.Residential, idPrefix: "n");

            builder.ConnectLanes(center, westIn[0], eastOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(center, westIn[0], northOut[0], TrafficTurnDirection.Left);
            builder.ConnectLanes(center, westIn[0], southOut[0], TrafficTurnDirection.Right);

            builder.ConnectLanes(center, eastIn[0], westOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(center, eastIn[0], southOut[0], TrafficTurnDirection.Left);
            builder.ConnectLanes(center, eastIn[0], northOut[0], TrafficTurnDirection.Right);

            builder.ConnectLanes(center, southIn[0], northOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(center, southIn[0], westOut[0], TrafficTurnDirection.Left);
            builder.ConnectLanes(center, southIn[0], eastOut[0], TrafficTurnDirection.Right);

            builder.ConnectLanes(center, northIn[0], southOut[0], TrafficTurnDirection.Straight);
            builder.ConnectLanes(center, northIn[0], eastOut[0], TrafficTurnDirection.Left);
            builder.ConnectLanes(center, northIn[0], westOut[0], TrafficTurnDirection.Right);

            TrafficMapDescriptor desc = builder.Build();
            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = false;

            using (var engine = new TrafficSimulationEngine(desc, 0, 12f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                TrafficGraphData graph = engine.Graph;
                int rightTurnCount = 0;
                int southToEastFrom = -1;
                int southToEastTo = -1;

                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    LaneTransition tr = graph.Transitions[t];
                    if (tr.TurnType != (byte)TurnKind.Right) continue;
                    rightTurnCount++;

                    LaneData src = graph.Lanes[tr.FromLaneIndex];
                    LaneData dst = graph.Lanes[tr.ToLaneIndex];
                    float3 f0 = math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z));
                    float3 f1 = math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z));

                    float cumAbsDeg = 0f;
                    float signedDeg = 0f;
                    float3 prev = f0;
                    for (int p = 0; p < tr.CurvePointCount - 1; p++)
                    {
                        float3 seg = graph.TransitionCurvePoints[tr.CurvePointStart + p + 1] - graph.TransitionCurvePoints[tr.CurvePointStart + p];
                        seg.y = 0f;
                        if (math.lengthsq(seg) < 1e-4f) continue;
                        float3 dir = math.normalize(seg);
                        float d = math.degrees(math.atan2(prev.x * dir.z - prev.z * dir.x, math.clamp(math.dot(prev, dir), -1f, 1f)));
                        cumAbsDeg += math.abs(d);
                        signedDeg += d;
                        prev = dir;
                    }
                    float endD = math.degrees(math.atan2(prev.x * f1.z - prev.z * f1.x, math.clamp(math.dot(prev, f1), -1f, 1f)));
                    cumAbsDeg += math.abs(endD);
                    signedDeg += endD;

                    Assert.Less(cumAbsDeg, 125f, $"Right turn transition {t} looped (cumAbsDeg={cumAbsDeg:F1}).");
                    Assert.Less(signedDeg, -60f, $"Right turn transition {t} rotated wrong direction (signedDeg={signedDeg:F1}).");
                    Assert.Greater(signedDeg, -120f, $"Right turn transition {t} over-rotated (signedDeg={signedDeg:F1}).");

                    if (f0.z > 0.9f && f1.x > 0.9f)
                    {
                        southToEastFrom = tr.FromLaneIndex;
                        southToEastTo = tr.ToLaneIndex;
                    }
                }

                Assert.AreEqual(4, rightTurnCount, "4-way crossroad must have 4 right-turn transitions.");
                Assert.GreaterOrEqual(southToEastFrom, 0);

                // Drive a real vehicle through the South->East right turn and verify live heading never spins CCW
                int veh = engine.SpawnVehicleManual(VehicleType.Car, southToEastFrom, 45f, 6f, 0, southToEastTo, computeAStarRoute: false);
                engine.AssignRouteManual(veh, southToEastFrom, southToEastTo);

                float3 prevFwd = math.normalizesafe(new float3(engine.State.Kinematics[veh].Forward.x, 0f, engine.State.Kinematics[veh].Forward.z));
                float liveCumAbs = 0f;
                float liveSigned = 0f;
                bool enteredTarget = false;

                for (int step = 0; step < 180; step++)
                {
                    engine.Step(1f / 30f);
                    if (engine.State.Active[veh] == 0) break;
                    var kin = engine.State.Kinematics[veh];
                    float3 curFwd = math.normalizesafe(new float3(kin.Forward.x, 0f, kin.Forward.z));
                    float d = math.degrees(math.atan2(prevFwd.x * curFwd.z - prevFwd.z * curFwd.x, math.clamp(math.dot(prevFwd, curFwd), -1f, 1f)));
                    liveCumAbs += math.abs(d);
                    liveSigned += d;
                    prevFwd = curFwd;
                    if (kin.LaneIndex == southToEastTo && kin.TransitionIndex < 0 && kin.DistanceAlongLane > 3f)
                    {
                        enteredTarget = true;
                        break;
                    }
                }

                Assert.IsTrue(enteredTarget, "Vehicle must complete the South->East right turn.");
                Assert.Less(liveCumAbs, 120f, $"Vehicle spun excessively on right turn (liveCumAbs={liveCumAbs:F1}deg).");
                Assert.Less(liveSigned, -70f, $"Vehicle rotated wrong way on right turn (liveSigned={liveSigned:F1}deg).");
            }
        }

        [Test]
        public void CrossingVehiclesInsideJunction_ObbHitboxPreventsClipping()
        {
            TrafficMapDescriptor cross = TrafficMapBuilder.CreateSignaledCrossroad(
                armLength: 60f,
                lanesPerDirection: 1,
                laneWidth: 3.5f,
                speedLimitMps: 12f,
                controlKind: TrafficControlKind.None);

            var cfg = TrafficConfig.Default;
            cfg.EnableDynamicLaneSelection = false;
            cfg.EnablePriorityRules = false; // Force simultaneous entry to test pure 2D OBB hitbox layer!
            cfg.EnableBlockedJunctionCheck = false;

            using (var engine = new TrafficSimulationEngine(cross, 0, 12f, cfg, initialCapacity: 16, spawnInitialFleet: false))
            {
                // Find West->East straight and South->North straight lanes
                int westIn = -1, eastOut = -1, southIn = -1, northOut = -1;
                for (int l = 0; l < engine.Graph.Lanes.Length; l++)
                {
                    LaneData ld = engine.Graph.Lanes[l];
                    float3 f = math.normalizesafe(new float3(ld.ExitForward.x, 0f, ld.ExitForward.z));
                    if (f.x > 0.9f && ld.EntryPosition.x < -10f) westIn = l;
                    if (f.x > 0.9f && ld.EntryPosition.x > 0f) eastOut = l;
                    if (f.z > 0.9f && ld.EntryPosition.z < -10f) southIn = l;
                    if (f.z > 0.9f && ld.EntryPosition.z > 0f) northOut = l;
                }

                Assert.GreaterOrEqual(westIn, 0);
                Assert.GreaterOrEqual(eastOut, 0);
                Assert.GreaterOrEqual(southIn, 0);
                Assert.GreaterOrEqual(northOut, 0);

                float distW = engine.Graph.Lanes[westIn].Length - 18f;
                float distS = engine.Graph.Lanes[southIn].Length - 18f;
                int v1 = engine.SpawnVehicleManual(VehicleType.Car, westIn, distW, 8f, 0, eastOut, computeAStarRoute: false);
                int v2 = engine.SpawnVehicleManual(VehicleType.Car, southIn, distS, 8f, 0, northOut, computeAStarRoute: false);
                engine.AssignRouteManual(v1, westIn, eastOut);
                engine.AssignRouteManual(v2, southIn, northOut);

                int maxOverlaps = 0;
                for (int step = 0; step < 240; step++)
                {
                    engine.Step(1f / 30f);
                    int ov = SpatialHitboxGrid.CountOverlappingVehiclePairs(engine.State, cfg.Profile);
                    if (ov > maxOverlaps) maxOverlaps = ov;
                }

                Assert.AreEqual(0, maxOverlaps,
                    $"Crossing vehicles must NEVER overlap/clip with 2D OBB hitboxes enabled (maxOverlaps={maxOverlaps}).");
            }
        }
    }
}
