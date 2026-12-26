using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Burst-compatible, zero-GC longitudinal car-following (IDM), external override acceleration,
    /// and curvature-aware cornering speed limit calculations.
    /// </summary>
    internal static class VehicleLongitudinalModel
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeLongitudinalAcceleration(
            in VehicleControlOverride ov,
            bool hasLongOverride,
            float currentSpeed,
            float defaultDesiredSpeed,
            float speedCap,
            float gapToLeader,
            float leaderSpeed,
            in VehicleSpec spec,
            float deltaTime)
        {
            if (!hasLongOverride || ov.LongitudinalMode == (byte)LongitudinalControlMode.UseDefault)
            {
                return ComputeIdmAcceleration(currentSpeed, defaultDesiredSpeed, gapToLeader, leaderSpeed, in spec);
            }

            LongitudinalControlMode mode = (LongitudinalControlMode)ov.LongitudinalMode;
            if (mode == LongitudinalControlMode.TargetSpeed)
            {
                float targetV = math.clamp(ov.TargetSpeedMps, 0f, speedCap);
                if (targetV <= 0.05f)
                {
                    return currentSpeed > 0.05f
                        ? -math.min(spec.MaxBraking, math.max(spec.ComfortDeceleration, currentSpeed / math.max(0.2f, deltaTime)))
                        : 0f;
                }

                float idmAccel = ComputeIdmAcceleration(currentSpeed, math.max(0.5f, targetV), gapToLeader, leaderSpeed, in spec);
                if (currentSpeed > targetV + 0.1f)
                {
                    float brakeToTarget = (targetV - currentSpeed) / math.max(0.25f, deltaTime * 4f);
                    idmAccel = math.min(idmAccel, math.max(-spec.ComfortDeceleration, brakeToTarget));
                }
                return math.clamp(idmAccel, -spec.MaxBraking, spec.MaxAcceleration);
            }

            if (mode == LongitudinalControlMode.Acceleration)
            {
                float a = math.clamp(ov.AccelerationMps2, -spec.MaxBraking, spec.MaxAcceleration);
                if (currentSpeed >= speedCap && a > 0f)
                {
                    a = 0f;
                }
                return a;
            }

            // LongitudinalControlMode.Stop
            if (currentSpeed <= 0.05f) return 0f;
            float stopDecel = math.min(spec.MaxBraking, math.max(spec.ComfortDeceleration, currentSpeed / math.max(0.2f, deltaTime)));
            return -stopDecel;
        }

        /// <summary>
        /// Intelligent Driver Model (IDM) longitudinal acceleration.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeIdmAcceleration(
            float v,
            float v0,
            float gap,
            float vLeader,
            in VehicleSpec spec)
        {
            float freeTerm = math.pow(math.max(0f, v) / math.max(0.5f, v0), 4.0f);
            if (gap >= 55.0f)
            {
                return spec.MaxAcceleration * (1.0f - freeTerm);
            }

            float deltaV = v - vLeader;
            float sStar = spec.MinGap + math.max(0f, v * spec.TimeHeadway + (v * deltaV) / (2.0f * math.sqrt(spec.MaxAcceleration * spec.ComfortDeceleration)));
            float interaction = sStar / math.max(0.15f, gap);
            return spec.MaxAcceleration * (1.0f - freeTerm - interaction * interaction);
        }

        /// <summary>
        /// Curvature-aware cornering speed limit so tight turns on narrow alleys slow trucks/cars naturally
        /// instead of pivoting sharply at 27 km/h across centerlines.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeCornerSpeedLimit(
            in LaneTransition tr,
            in NativeArray<float3> transitionCurvePoints,
            float vehicleLength,
            float laneSpeedLimit)
        {
            if (tr.TurnType == (byte)TurnKind.Straight)
                return laneSpeedLimit;
            if (tr.TurnType == (byte)TurnKind.UTurn)
                return 3.8f;

            float estAngleRad = 1.45f; // fallback ~83 deg
            if (tr.CurvePointCount >= 3)
            {
                float3 fStart = transitionCurvePoints[tr.CurvePointStart + 1] - transitionCurvePoints[tr.CurvePointStart];
                float3 fEnd = transitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1] - transitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 2];
                fStart.y = 0f;
                fEnd.y = 0f;
                if (math.lengthsq(fStart) > 1e-5f && math.lengthsq(fEnd) > 1e-5f)
                {
                    float dot = math.clamp(math.dot(math.normalize(fStart), math.normalize(fEnd)), -1f, 1f);
                    estAngleRad = math.max(0.25f, math.acos(dot));
                }
            }

            float estRadius = math.max(1.5f, tr.CurveLength / estAngleRad);
            // Realistic urban lateral comfort accel (~2.6 m/s^2 for cars, lower for longer trucks/buses)
            float lengthFactor = math.clamp(4.2f / math.max(3.5f, vehicleLength), 0.55f, 1.05f);
            float lateralAccel = 2.6f * lengthFactor;
            return math.clamp(math.sqrt(lateralAccel * estRadius), 2.5f, math.min(laneSpeedLimit, 7.2f));
        }
    }
}
