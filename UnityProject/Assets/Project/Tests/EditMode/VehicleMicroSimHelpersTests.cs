using NUnit.Framework;
using Project.Traffic;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Focused EditMode unit tests for the 4 Burst-safe static helpers extracted from VehicleMicroSimJob:
    /// - VehicleLongitudinalModel
    /// - VehicleLeaderScanner
    /// - JunctionEntryRules
    /// - VehicleKinematicsIntegrator
    /// </summary>
    [TestFixture]
    public class VehicleMicroSimHelpersTests
    {
        [Test]
        public void LongitudinalModel_IdmFreeFlowAndCarFollowingAndOverrides()
        {
            VehicleSpec car = VehicleSpec.Get(VehicleType.Car, TrafficProfile.VietnamUrban);
            VehicleControlOverride none = VehicleControlOverride.None;

            // Free flow from standstill -> accelerates at MaxAcceleration
            float freeAccel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in none, hasLongOverride: false, currentSpeed: 0f, defaultDesiredSpeed: 12f,
                speedCap: 14f, gapToLeader: 60f, leaderSpeed: 12f, in car, deltaTime: 0.05f);
            Assert.AreEqual(car.MaxAcceleration, freeAccel, 1e-3f);

            // Tight gap behind stopped leader -> strong negative deceleration
            float brakeAccel = VehicleLongitudinalModel.ComputeIdmAcceleration(
                v: 10f, v0: 12f, gap: 2.0f, vLeader: 0f, in car);
            Assert.Less(brakeAccel, -car.ComfortDeceleration);

            // TargetSpeed override clamps and brakes when above target
            var targetSpeedOv = VehicleControlOverride.None;
            targetSpeedOv.OverrideFlags = VehicleControlOverride.FlagLongitudinal;
            targetSpeedOv.LongitudinalMode = (byte)LongitudinalControlMode.TargetSpeed;
            targetSpeedOv.TargetSpeedMps = 4f;
            float slowedAccel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in targetSpeedOv, hasLongOverride: true, currentSpeed: 10f, defaultDesiredSpeed: 12f,
                speedCap: 14f, gapToLeader: 60f, leaderSpeed: 12f, in car, deltaTime: 0.05f);
            Assert.Less(slowedAccel, -0.5f);

            // Acceleration override respects speedCap ceiling
            var accelOv = VehicleControlOverride.None;
            accelOv.OverrideFlags = VehicleControlOverride.FlagLongitudinal;
            accelOv.LongitudinalMode = (byte)LongitudinalControlMode.Acceleration;
            accelOv.AccelerationMps2 = 2.0f;
            float cappedAccel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in accelOv, hasLongOverride: true, currentSpeed: 14f, defaultDesiredSpeed: 12f,
                speedCap: 14f, gapToLeader: 60f, leaderSpeed: 12f, in car, deltaTime: 0.05f);
            Assert.AreEqual(0f, cappedAccel, 1e-5f);

            // Stop override decelerates moving vehicle
            var stopOv = VehicleControlOverride.None;
            stopOv.OverrideFlags = VehicleControlOverride.FlagLongitudinal;
            stopOv.LongitudinalMode = (byte)LongitudinalControlMode.Stop;
            float stopAccel = VehicleLongitudinalModel.ComputeLongitudinalAcceleration(
                in stopOv, hasLongOverride: true, currentSpeed: 6f, defaultDesiredSpeed: 12f,
                speedCap: 14f, gapToLeader: 60f, leaderSpeed: 12f, in car, deltaTime: 0.05f);
            Assert.Less(stopAccel, -car.ComfortDeceleration + 1e-3f);
        }

        [Test]
        public void LongitudinalModel_CornerSpeedLimit_StraightVsTurnVsUTurnAndTruckVsCar()
        {
            var curvePts = new NativeArray<float3>(4, Allocator.Temp);
            try
            {
                // 90-degree curve from +X to +Z
                curvePts[0] = new float3(0f, 0f, 0f);
                curvePts[1] = new float3(4f, 0f, 0f);
                curvePts[2] = new float3(8f, 0f, 4f);
                curvePts[3] = new float3(8f, 0f, 8f);

                var straightTr = new LaneTransition
                {
                    TurnType = (byte)TurnKind.Straight,
                    CurvePointStart = 0,
                    CurvePointCount = 4,
                    CurveLength = 12f
                };
                Assert.AreEqual(13.9f,
                    VehicleLongitudinalModel.ComputeCornerSpeedLimit(in straightTr, in curvePts, 4.2f, 13.9f),
                    1e-4f);

                var uturnTr = straightTr;
                uturnTr.TurnType = (byte)TurnKind.UTurn;
                Assert.AreEqual(3.8f,
                    VehicleLongitudinalModel.ComputeCornerSpeedLimit(in uturnTr, in curvePts, 4.2f, 13.9f),
                    1e-4f);

                var leftTr = straightTr;
                leftTr.TurnType = (byte)TurnKind.Left;
                float carLimit = VehicleLongitudinalModel.ComputeCornerSpeedLimit(in leftTr, in curvePts, 4.2f, 13.9f);
                float truckLimit = VehicleLongitudinalModel.ComputeCornerSpeedLimit(in leftTr, in curvePts, 8.0f, 13.9f);
                Assert.GreaterOrEqual(carLimit, 2.5f);
                Assert.LessOrEqual(carLimit, 7.2f);
                Assert.Less(truckLimit, carLimit, "Longer truck must get a lower corner speed limit than a car");
            }
            finally
            {
                curvePts.Dispose();
            }
        }

        [Test]
        public void LeaderScanner_SameLaneNextLaneAndRightCurbFiltering()
        {
            var lanes = new NativeArray<LaneData>(2, Allocator.Temp);
            var transitions = new NativeArray<LaneTransition>(1, Allocator.Temp);
            var laneVehicleStart = new NativeArray<int>(2, Allocator.Temp);
            var laneVehicleCount = new NativeArray<int>(2, Allocator.Temp);
            var sortedVehicles = new NativeArray<LaneVehicleEntry>(3, Allocator.Temp);
            try
            {
                lanes[0] = new LaneData { LaneIndex = 0, Length = 50f, Width = 3.6f, AdjacentRightLaneIndex = -1 };
                lanes[1] = new LaneData { LaneIndex = 1, Length = 50f, Width = 3.6f, AdjacentRightLaneIndex = -1 };
                transitions[0] = new LaneTransition { FromLaneIndex = 0, ToLaneIndex = 1, CurveLength = 10f };

                // Lane 0: vehicle 0 (moto in sublane 0, dist 20), vehicle 1 (car in left+center 0b011, dist 28, slow 2 m/s)
                laneVehicleStart[0] = 0;
                laneVehicleCount[0] = 2;
                sortedVehicles[0] = new LaneVehicleEntry { VehicleId = 0, DistanceAlongLane = 20f, Speed = 8f, Length = 2.0f, SubLaneMask = 0b001 };
                sortedVehicles[1] = new LaneVehicleEntry { VehicleId = 1, DistanceAlongLane = 28f, Speed = 2f, Length = 4.2f, SubLaneMask = 0b011 };

                // Lane 1: vehicle 2 at dist 12m, occupies all sublanes 0b111
                laneVehicleStart[1] = 2;
                laneVehicleCount[1] = 1;
                sortedVehicles[2] = new LaneVehicleEntry { VehicleId = 2, DistanceAlongLane = 12f, Speed = 5f, Length = 4.0f, SubLaneMask = 0b111 };

                VehicleSpec moto = VehicleSpec.Get(VehicleType.Motorbike, TrafficProfile.VietnamUrban);
                LaneData lane0 = lanes[0];

                // 1. Same-lane leader scan finds slow car ahead in sublane 0b001
                VehicleLeaderScanner.FindLeaderOnLaneAndAhead(
                    0, 0, 20f, moto.Length, 0b001, 0, 1,
                    in lanes, in transitions, in laneVehicleStart, in laneVehicleCount, in sortedVehicles,
                    out float gap, out float leaderSpeed);
                Assert.AreEqual(2f, leaderSpeed, 1e-4f);
                Assert.Less(gap, 6.5f);

                // 2. Right curb sublane 0b100 is clear, so VietnamUrban motorbike filters right and peeks into lane 1
                var kin = new VehicleKinematics { LaneIndex = 0, DistanceAlongLane = 20f, SubLaneIndex = 0, Speed = 8f };
                byte mySubMask = 0b001;
                bool filtered = VehicleLeaderScanner.TryApplyRightCurbFiltering(
                    0, 0, in lane0, VehicleType.Motorbike, in moto, TrafficProfile.VietnamUrban,
                    desiredSpeed: 10f, plannedTr: 0, nextLaneIdx: 1,
                    in lanes, in transitions, in laneVehicleStart, in laneVehicleCount, in sortedVehicles,
                    ref kin, ref mySubMask, ref gap, ref leaderSpeed);

                Assert.IsTrue(filtered);
                Assert.AreEqual(2, kin.SubLaneIndex);
                Assert.AreEqual(0b100, mySubMask);
                Assert.AreEqual(5f, leaderSpeed, 1e-4f, "After filtering past car, moto peeks ahead to vehicle 2 on lane 1");
                Assert.Greater(gap, 40f);

                // 3. On-curve target-lane leader scan finds vehicle 2 on lane 1
                VehicleLeaderScanner.FindLeaderOnTargetLaneFromCurve(
                    toLaneIdx: 1, distRemainingOnCurve: 4f, myLength: 2f, targetSubMask: 0b100, defaultLeaderSpeed: 10f,
                    in laneVehicleStart, in laneVehicleCount, in sortedVehicles,
                    out float curveGap, out float curveLeaderSpeed);
                Assert.AreEqual(5f, curveLeaderSpeed, 1e-4f);
                Assert.AreEqual(4f + (12f - 2f) - 1f, curveGap, 1e-3f);
            }
            finally
            {
                lanes.Dispose();
                transitions.Dispose();
                laneVehicleStart.Dispose();
                laneVehicleCount.Dispose();
                sortedVehicles.Dispose();
            }
        }

        [Test]
        public void JunctionEntryRules_SignalRedBlockedJunctionPriorityAndAntiDeadlock()
        {
            VehicleSpec car = VehicleSpec.Get(VehicleType.Car, TrafficProfile.VietnamUrban);
            VehicleControlOverride none = VehicleControlOverride.None;

            var lanes = new NativeArray<LaneData>(2, Allocator.Temp);
            var curvePts = new NativeArray<float3>(3, Allocator.Temp);
            var junctions = new NativeArray<JunctionData>(1, Allocator.Temp);
            var lights = new NativeArray<JunctionLightState>(1, Allocator.Temp);
            var laneStats = new NativeArray<LaneTrafficStats>(2, Allocator.Temp);
            var juncVehCount = new NativeArray<int>(1, Allocator.Temp);
            var juncVehs = new NativeArray<JunctionVehicleEntry>(TrafficSimulationState.MaxJunctionTrackedVehicles, Allocator.Temp);
            try
            {
                lanes[0] = new LaneData { LaneIndex = 0, Length = 40f, SpeedLimitMps = 13.9f };
                lanes[1] = new LaneData { LaneIndex = 1, Length = 40f, SpeedLimitMps = 13.9f };

                curvePts[0] = new float3(0f, 0f, 0f);
                curvePts[1] = new float3(5f, 0f, 0f);
                curvePts[2] = new float3(10f, 0f, 0f);

                junctions[0] = new JunctionData
                {
                    JunctionIndex = 0,
                    ControlType = (byte)TrafficControlKind.TrafficSignal,
                    SignalIndex = 0,
                    PhaseCount = 2,
                    NearbyJunctionIndex = -1
                };

                lights[0] = new JunctionLightState
                {
                    JunctionIndex = 0,
                    ActivePhase = 1, // ApproachGroup 0 sees Red
                    PhaseCount = 2,
                    CurrentColor = (byte)SignalColor.Green
                };

                laneStats[1] = new LaneTrafficStats { TailClearance = 1.0f }; // blocked exit lane

                var tr = new LaneTransition
                {
                    FromLaneIndex = 0,
                    ToLaneIndex = 1,
                    JunctionIndex = 0,
                    LocalJunctionTransitionIndex = 0,
                    TurnType = (byte)TurnKind.Straight,
                    ApproachGroup = 0,
                    PriorityRank = 1,
                    CurvePointStart = 0,
                    CurvePointCount = 3,
                    CurveLength = 10f,
                    ConflictMask = 1UL << 1
                };

                var kin = new VehicleKinematics { LaneIndex = 0, DistanceAlongLane = 30f, Speed = 8f };
                var beh = new VehicleBehaviorState { BlockTimer = 0f };
                LaneData lane0 = lanes[0];

                // 1. Red signal -> WaitingSignal + MustStop
                JunctionRuleResult redRes = JunctionEntryRules.EvaluateApproachingJunction(
                    0, in lane0, in tr, 1, in car, in none, hasLongOverride: false, in kin, in beh,
                    desiredSpeed: 12f, distToStopLine: 7.5f, currentAccel: 1.5f,
                    enableBlockedJunctionCheck: 1, enablePriorityRules: 1, deadlockTimeoutSec: 5f,
                    in lanes, in curvePts, in junctions, in lights, in laneStats, in juncVehCount, in juncVehs);
                Assert.IsTrue(redRes.MustStop);
                Assert.AreEqual((byte)VehicleTransitState.WaitingSignal, redRes.TransitState);
                Assert.Less(redRes.MaxAccel, 0f);

                // 2. Green signal + blocked exit lane -> BlockedJunction
                lights[0] = new JunctionLightState { JunctionIndex = 0, ActivePhase = 0, PhaseCount = 2, CurrentColor = (byte)SignalColor.Green };
                JunctionRuleResult blockedRes = JunctionEntryRules.EvaluateApproachingJunction(
                    0, in lane0, in tr, 1, in car, in none, hasLongOverride: false, in kin, in beh,
                    desiredSpeed: 12f, distToStopLine: 7.5f, currentAccel: 1.5f,
                    enableBlockedJunctionCheck: 1, enablePriorityRules: 1, deadlockTimeoutSec: 5f,
                    in lanes, in curvePts, in junctions, in lights, in laneStats, in juncVehCount, in juncVehs);
                Assert.IsTrue(blockedRes.MustStop);
                Assert.AreEqual((byte)VehicleTransitState.BlockedJunction, blockedRes.TransitState);

                // 3. Anti-deadlock timeout bypasses blocked-junction stop
                beh.BlockTimer = 6.0f;
                JunctionRuleResult deadlockRes = JunctionEntryRules.EvaluateApproachingJunction(
                    0, in lane0, in tr, 1, in car, in none, hasLongOverride: false, in kin, in beh,
                    desiredSpeed: 12f, distToStopLine: 7.5f, currentAccel: 1.5f,
                    enableBlockedJunctionCheck: 1, enablePriorityRules: 1, deadlockTimeoutSec: 5f,
                    in lanes, in curvePts, in junctions, in lights, in laneStats, in juncVehCount, in juncVehs);
                Assert.IsFalse(deadlockRes.MustStop);

                // 4. Priority conflict: vehicle inside junction on conflicting transition bit 1 triggers WaitingPriority
                beh.BlockTimer = 0f;
                laneStats[1] = new LaneTrafficStats { TailClearance = 30f };
                junctions[0] = new JunctionData { JunctionIndex = 0, ControlType = (byte)TrafficControlKind.None, SignalIndex = -1, NearbyJunctionIndex = -1 };
                juncVehCount[0] = 1;
                juncVehs[0] = new JunctionVehicleEntry
                {
                    VehicleId = 99,
                    LocalTransitionIndex = 1,
                    PriorityRank = 2,
                    IsInsideJunction = 1,
                    EtaSeconds = 0.5f
                };
                JunctionRuleResult prioRes = JunctionEntryRules.EvaluateApproachingJunction(
                    0, in lane0, in tr, 1, in car, in none, hasLongOverride: false, in kin, in beh,
                    desiredSpeed: 12f, distToStopLine: 7.5f, currentAccel: 1.5f,
                    enableBlockedJunctionCheck: 1, enablePriorityRules: 1, deadlockTimeoutSec: 5f,
                    in lanes, in curvePts, in junctions, in lights, in laneStats, in juncVehCount, in juncVehs);
                Assert.IsTrue(prioRes.MustStop);
                Assert.AreEqual((byte)VehicleTransitState.WaitingPriority, prioRes.TransitState);
            }
            finally
            {
                lanes.Dispose();
                curvePts.Dispose();
                junctions.Dispose();
                lights.Dispose();
                laneStats.Dispose();
                juncVehCount.Dispose();
                juncVehs.Dispose();
            }
        }

        [Test]
        public void KinematicsIntegrator_HeadingSmoothingPolylinePoseAndRenderTint()
        {
            // 1. RotateForwardSmooth caps angular turn rate per step
            float maxDegPerSec = VehicleKinematicsIntegrator.ComputeMaxTurnDegPerSec(8.0f);
            Assert.GreaterOrEqual(maxDegPerSec, 72f);
            Assert.Less(maxDegPerSec, 165f);

            float3 curFwd = new float3(1f, 0f, 0f);
            float3 tgtFwd = new float3(0f, 0f, 1f);
            float3 rotated = VehicleKinematicsIntegrator.RotateForwardSmooth(curFwd, tgtFwd, dt: 0.1f, maxDegPerSec: 90f);
            float angleDeg = math.degrees(math.acos(math.clamp(math.dot(curFwd, rotated), -1f, 1f)));
            Assert.AreEqual(9.0f, angleDeg, 0.25f, "90 deg/s * 0.1s should rotate ~9 degrees");

            // 2. ApplyPolylinePose places vehicle with lateral offset along smooth right axis
            var pts = new NativeArray<float3>(2, Allocator.Temp);
            var cum = new NativeArray<float>(2, Allocator.Temp);
            try
            {
                pts[0] = new float3(0f, 0f, 0f);
                pts[1] = new float3(20f, 0f, 0f);
                cum[0] = 0f;
                cum[1] = 20f;

                var kin = new VehicleKinematics
                {
                    Speed = 8f,
                    Forward = new float3(1f, 0f, 0f),
                    LateralOffset = 1.0f // right of +X is -Z in Unity left-handed coords
                };
                VehicleKinematicsIntegrator.ApplyPolylinePose(
                    in pts, in cum, 0, 2, distance: 10f,
                    fallbackPos: float3.zero, fallbackFwd: new float3(1f, 0f, 0f),
                    latDiff: 0f, vehicleLength: 4.2f, dt: 0.05f, ref kin);
                Assert.AreEqual(10f, kin.Position.x, 1e-3f);
                Assert.AreEqual(-1.0f, kin.Position.z, 1e-3f);

                // 3. ComputeRenderInstance lifts Y by 0.04m and shifts tint warmer/redder under braking
                VehicleSpec car = VehicleSpec.Get(VehicleType.Car, TrafficProfile.VietnamUrban);
                var cruiseBeh = new VehicleBehaviorState { ColorTint = 1f, TransitState = (byte)VehicleTransitState.Cruising };
                kin.Acceleration = 0f;
                VehicleKinematicsIntegrator.ComputeRenderInstance(in kin, in cruiseBeh, in car, out float4x4 cruiseMat, out float4 cruiseCol);
                Assert.AreEqual(0.04f, cruiseMat.c3.y, 1e-4f);

                kin.Acceleration = -3.0f;
                VehicleKinematicsIntegrator.ComputeRenderInstance(in kin, in cruiseBeh, in car, out _, out float4 brakeCol);
                Assert.Less(brakeCol.y, cruiseCol.y, "Braking must reduce green/blue channels for warmer brake feedback");
                Assert.Less(brakeCol.z, cruiseCol.z);
            }
            finally
            {
                pts.Dispose();
                cum.Dispose();
            }
        }
    }
}
