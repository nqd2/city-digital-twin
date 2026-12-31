using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Visualization.Player
{
    public struct VehicleHitboxResult
    {
        public bool Collided;
        public Vector3 SeparationDelta;
        public Vector3 KnockbackVelocity;
        public bool TriggerStumble;
        public uint VehicleTripId;
        public VehicleType VehicleType;
        public float VehicleSpeedMps;
    }

    /// <summary>
    /// Zero-GC analytic OBB-vs-capsule collision solver between a walking character and active
    /// GPU-instanced vehicles in <see cref="TrafficSimulationEngine"/>.
    /// Reads unmanaged vehicle buffers on the main thread after simulation step completion
    /// without touching traffic Burst jobs or creating per-vehicle GameObject colliders.
    /// </summary>
    public static class ThirdPersonVehicleHitbox
    {
        private const float BroadphaseRadiusSq = 12f * 12f;

        public static VehicleHitboxResult ResolveCollision(
            TrafficSimulationEngine engine,
            Vector3 playerFootPos,
            float playerRadius,
            float playerHeight,
            float stumbleMinVehicleSpeedMps = 1.6f)
        {
            var result = default(VehicleHitboxResult);
            if (engine == null || !engine.IsInitialized) return result;

            TrafficSimulationState state = engine.State;
            int cap = state.Capacity;
            float px = playerFootPos.x;
            float py = playerFootPos.y;
            float pz = playerFootPos.z;

            Vector3 totalPush = Vector3.zero;
            float bestImpactSpeed = 0f;

            for (int i = 0; i < cap; i++)
            {
                if (state.InstanceVisible[i] == 0) continue;

                VehicleKinematics kin = state.Kinematics[i];
                float dx = px - kin.Position.x;
                float dz = pz - kin.Position.z;
                float distSq = dx * dx + dz * dz;
                if (distSq > BroadphaseRadiusSq) continue;

                VehicleType vType = state.Types[i];
                VehicleSpec spec = VehicleSpec.Get(vType);

                // Vertical overlap check (e.g. elevated flyover vs ground sidewalk)
                float vMinY = kin.Position.y;
                float vMaxY = kin.Position.y + spec.Height;
                if (py + playerHeight < vMinY || py > vMaxY) continue;

                // Vehicle XZ orthonormal basis
                float fx = kin.Forward.x;
                float fz = kin.Forward.z;
                float fLen = math.sqrt(fx * fx + fz * fz);
                if (fLen < 1e-4f)
                {
                    fx = 0f;
                    fz = 1f;
                }
                else
                {
                    fx /= fLen;
                    fz /= fLen;
                }
                // Right vector in Unity LH XZ (+Y up): cross((0,1,0), (fx,0,fz)) = (fz, 0, -fx)
                float rx = fz;
                float rz = -fx;

                // Express player center in vehicle local XZ frame
                float localF = dx * fx + dz * fz;
                float localR = dx * rx + dz * rz;

                float halfL = spec.Length * 0.5f;
                float halfW = spec.Width * 0.5f;

                // Closest point on vehicle rectangle to player circle center
                float clampF = Mathf.Clamp(localF, -halfL, halfL);
                float clampR = Mathf.Clamp(localR, -halfW, halfW);
                float diffF = localF - clampF;
                float diffR = localR - clampR;
                float circleDistSq = diffF * diffF + diffR * diffR;

                if (circleDistSq >= playerRadius * playerRadius) continue;

                // Compute minimum separation vector in vehicle local XZ
                float pushLocalF;
                float pushLocalR;
                if (circleDistSq > 1e-6f)
                {
                    float d = Mathf.Sqrt(circleDistSq);
                    float pen = playerRadius - d;
                    pushLocalF = (diffF / d) * pen;
                    pushLocalR = (diffR / d) * pen;
                }
                else
                {
                    // Player center is inside the OBB: eject along shortest face axis
                    float penF = (halfL + playerRadius) - Mathf.Abs(localF);
                    float penR = (halfW + playerRadius) - Mathf.Abs(localR);
                    if (penR <= penF)
                    {
                        pushLocalF = 0f;
                        pushLocalR = (localR >= 0f ? 1f : -1f) * penR;
                    }
                    else
                    {
                        pushLocalF = (localF >= 0f ? 1f : -1f) * penF;
                        pushLocalR = 0f;
                    }
                }

                Vector3 worldPush = new Vector3(
                    fx * pushLocalF + rx * pushLocalR,
                    0f,
                    fz * pushLocalF + rz * pushLocalR);

                totalPush += worldPush;
                result.Collided = true;

                float vehSpeed = kin.Speed;
                if (vehSpeed >= bestImpactSpeed)
                {
                    bestImpactSpeed = vehSpeed;
                    result.VehicleTripId = state.Behavior[i].TripId;
                    result.VehicleType = vType;
                    result.VehicleSpeedMps = vehSpeed;

                    if (vehSpeed >= stumbleMinVehicleSpeedMps)
                    {
                        Vector3 pushDir = worldPush.sqrMagnitude > 1e-6f ? worldPush.normalized : new Vector3(rx, 0f, rz);
                        Vector3 vehVelDir = new Vector3(fx, 0f, fz);
                        Vector3 knockDir = (pushDir * 0.72f + vehVelDir * 0.28f).normalized;
                        float impulse = Mathf.Clamp(vehSpeed * 0.55f + 1.8f, 2.2f, 6.0f);
                        result.KnockbackVelocity = knockDir * impulse;
                        result.TriggerStumble = true;
                    }
                }
            }

            result.SeparationDelta = totalPush;
            return result;
        }
    }
}
