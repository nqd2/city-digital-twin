using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Burst-compatible, zero-GC kinematics pose integration, heading-rate smoothing,
    /// lateral offset yaw tilt, and GPU-instancing TRS matrix & braking-tint computation.
    /// </summary>
    internal static class VehicleKinematicsIntegrator
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeMaxTurnDegPerSec(float vehicleLength)
        {
            return math.clamp(165f * (4.2f / math.max(3.5f, vehicleLength)), 72f, 165f);
        }

        /// <summary>
        /// Smoothly rotates current XZ forward toward targetFwd capped at maxDegPerSec (eliminates abrupt heading snaps).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 RotateForwardSmooth(float3 currentFwd, float3 targetFwd, float dt, float maxDegPerSec)
        {
            float3 cur = new float3(currentFwd.x, 0f, currentFwd.z);
            float3 tgt = new float3(targetFwd.x, 0f, targetFwd.z);
            float curLenSq = math.lengthsq(cur);
            float tgtLenSq = math.lengthsq(tgt);
            if (tgtLenSq < 1e-6f) return curLenSq > 1e-6f ? cur * math.rsqrt(curLenSq) : new float3(0f, 0f, 1f);
            tgt *= math.rsqrt(tgtLenSq);
            if (curLenSq < 1e-6f) return tgt;
            cur *= math.rsqrt(curLenSq);

            float dot = math.clamp(math.dot(cur, tgt), -1f, 1f);
            float angle = math.acos(dot);
            float maxStep = math.radians(maxDegPerSec) * math.max(0.001f, dt);
            if (angle <= maxStep || angle < 1e-4f)
                return tgt;

            float crossY = cur.x * tgt.z - cur.z * tgt.x;
            float sign = crossY >= 0f ? 1f : -1f;
            float sinA = math.sin(maxStep * sign);
            float cosA = math.cos(maxStep * sign);
            // Rotate cur around Y in XZ plane: x' = x*cos - z*sin, z' = x*sin + z*cos (matches crossY = cur.x*tgt.z - cur.z*tgt.x > 0)
            float3 rotated = new float3(cur.x * cosA - cur.z * sinA, 0f, cur.x * sinA + cur.z * cosA);
            return math.normalizesafe(rotated, tgt);
        }

        /// <summary>
        /// Evaluates a polyline at distance, applies lateral-change yaw tilt and angular-rate heading smoothing,
        /// and updates Position and Forward on kin.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ApplyPolylinePose(
            in NativeArray<float3> points,
            in NativeArray<float> cumDist,
            int start,
            int count,
            float distance,
            float3 fallbackPos,
            float3 fallbackFwd,
            float latDiff,
            float vehicleLength,
            float dt,
            ref VehicleKinematics kin)
        {
            TrafficGraphQueries.EvaluatePolyline(
                in points, in cumDist,
                start, count,
                distance, fallbackPos, fallbackFwd,
                out float3 basePos, out float3 baseFwd);

            if (math.abs(latDiff) > 0.08f && kin.Speed > 1.0f)
            {
                float yawRatio = math.clamp(latDiff * 0.14f, -0.22f, 0.22f);
                float3 baseRight = new float3(baseFwd.z, 0f, -baseFwd.x);
                baseFwd = math.normalizesafe(baseFwd + baseRight * yawRatio, baseFwd);
            }

            float maxTurnDegPerSec = ComputeMaxTurnDegPerSec(vehicleLength);
            float3 smoothFwd = RotateForwardSmooth(kin.Forward, baseFwd, dt, maxTurnDegPerSec);
            float3 right = new float3(smoothFwd.z, 0f, -smoothFwd.x);
            kin.Position = basePos + right * kin.LateralOffset;
            kin.Forward = smoothFwd;
        }

        /// <summary>
        /// Computes unit-box GPU-instancing TRS matrix (with 0.04m vertical lift) and braking-feedback color tint.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ComputeRenderInstance(
            in VehicleKinematics kin,
            in VehicleBehaviorState beh,
            in VehicleSpec spec,
            out float4x4 instanceMatrix,
            out float4 instanceColor)
        {
            float3 fwd = kin.Forward;
            if (math.lengthsq(fwd) < 1e-6f) fwd = new float3(0f, 0f, 1f);
            fwd = math.normalize(fwd);
            quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));
            float3 scale = new float3(spec.Width, spec.Height, spec.Length);

            // Slight vertical lift (0.04m) so vehicles sit cleanly above road markings without z-fighting
            float3 renderPos = kin.Position + new float3(0f, 0.04f, 0f);
            instanceMatrix = float4x4.TRS(renderPos, rot, scale);

            float4 col = spec.BaseColor * beh.ColorTint;
            col.w = 1.0f;
            // Subtle braking feedback: slightly warmer/redder tint when sharply decelerating or stopped at signal
            if (kin.Acceleration < -2.0f || beh.TransitState == (byte)VehicleTransitState.WaitingSignal)
            {
                col.x = math.min(1f, col.x * 1.08f);
                col.y *= 0.88f;
                col.z *= 0.88f;
            }
            instanceColor = col;
        }
    }
}
