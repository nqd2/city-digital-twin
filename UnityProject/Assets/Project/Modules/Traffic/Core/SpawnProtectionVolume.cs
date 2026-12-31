using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Pure numerical camera view &amp; motion-lookahead volume passed into <see cref="TrafficSimulationEngine"/>
    /// to prevent visible automatic O-D vehicle births on screen or immediately ahead of the moving camera.
    /// Contains zero UnityEngine.Camera or scene API dependencies.
    /// </summary>
    public struct SpawnProtectionVolume
    {
        public bool IsEnabled;
        public float4 Plane0;
        public float4 Plane1;
        public float4 Plane2;
        public float4 Plane3;
        public float4 Plane4;
        public float4 Plane5;
        public float3 CameraPosition;
        public float3 AnchorPosition;
        public float3 LookaheadAnchorPosition;
        public float FrustumMarginMeters;
        public float NearExclusionRadiusMeters;

        public static SpawnProtectionVolume Disabled => default;

        /// <summary>
        /// Extracts 6 normalized inward frustum planes (Gribb-Hartmann) from a <c>proj * view</c> matrix
        /// plus a near-camera and motion-lookahead exclusion envelope.
        /// </summary>
        public static SpawnProtectionVolume FromViewProjectionMatrix(
            in float4x4 viewProjection,
            float3 cameraPosition,
            float3 anchorPosition,
            float3 anchorVelocity = default,
            float frustumMarginMeters = 10f,
            float nearExclusionRadiusMeters = 28f,
            float lookaheadSeconds = 1.35f)
        {
            // Gribb-Hartmann frustum extraction for column-major float4x4 (v_clip = M * [x,y,z,1]^T):
            // Row i is (c0[i], c1[i], c2[i], c3[i]).
            float4 r0 = new float4(viewProjection.c0.x, viewProjection.c1.x, viewProjection.c2.x, viewProjection.c3.x);
            float4 r1 = new float4(viewProjection.c0.y, viewProjection.c1.y, viewProjection.c2.y, viewProjection.c3.y);
            float4 r2 = new float4(viewProjection.c0.z, viewProjection.c1.z, viewProjection.c2.z, viewProjection.c3.z);
            float4 r3 = new float4(viewProjection.c0.w, viewProjection.c1.w, viewProjection.c2.w, viewProjection.c3.w);

            return new SpawnProtectionVolume
            {
                IsEnabled = true,
                Plane0 = NormalizePlane(r3 + r0), // Left
                Plane1 = NormalizePlane(r3 - r0), // Right
                Plane2 = NormalizePlane(r3 + r1), // Bottom
                Plane3 = NormalizePlane(r3 - r1), // Top
                Plane4 = NormalizePlane(r3 + r2), // Near (OpenGL / generic symmetric conservative bound)
                Plane5 = NormalizePlane(r3 - r2), // Far
                CameraPosition = cameraPosition,
                AnchorPosition = anchorPosition,
                LookaheadAnchorPosition = anchorPosition + anchorVelocity * math.max(0f, lookaheadSeconds),
                FrustumMarginMeters = math.max(0f, frustumMarginMeters),
                NearExclusionRadiusMeters = math.max(0f, nearExclusionRadiusMeters)
            };
        }

        /// <summary>
        /// Evaluates whether a newly spawned vehicle's full 3D Oriented Bounding Box (including length,
        /// width, height, and sub-lane offset) enters the protected camera frustum or lookahead envelope.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IntersectsVehicleSpawnBox(
            float3 centerBasePos,
            float3 forward,
            float length,
            float width,
            float height)
        {
            if (!IsEnabled) return false;

            float3 fwd = math.normalizesafe(new float3(forward.x, 0f, forward.z), new float3(0f, 0f, 1f));
            float3 right = new float3(fwd.z, 0f, -fwd.x);
            float halfLen = math.max(0.5f, length * 0.5f);
            float halfWid = math.max(0.25f, width * 0.5f);
            float halfHgt = math.max(0.25f, height * 0.5f);
            float3 boxCenter = centerBasePos + new float3(0f, halfHgt, 0f);
            float obbBoundingRadius = math.sqrt(halfLen * halfLen + halfWid * halfWid + halfHgt * halfHgt);

            // 1. Check near-camera, anchor, and velocity-projected lookahead exclusion cylinders/spheres
            float excl = NearExclusionRadiusMeters + halfLen;
            float exclSq = excl * excl;
            if (math.distancesq(boxCenter, CameraPosition) <= exclSq ||
                math.distancesq(boxCenter.xz, AnchorPosition.xz) <= exclSq ||
                math.distancesq(boxCenter.xz, LookaheadAnchorPosition.xz) <= exclSq)
            {
                return true;
            }

            // 2. Conservative frustum OBB test: project OBB half-extents onto each plane normal
            //    and include FrustumMarginMeters so vehicles cannot pop in right on the frame border.
            if (IsObbOutsidePlane(in Plane0, boxCenter, fwd, right, halfLen, halfWid, halfHgt, FrustumMarginMeters)) return false;
            if (IsObbOutsidePlane(in Plane1, boxCenter, fwd, right, halfLen, halfWid, halfHgt, FrustumMarginMeters)) return false;
            if (IsObbOutsidePlane(in Plane2, boxCenter, fwd, right, halfLen, halfWid, halfHgt, FrustumMarginMeters)) return false;
            if (IsObbOutsidePlane(in Plane3, boxCenter, fwd, right, halfLen, halfWid, halfHgt, FrustumMarginMeters)) return false;
            if (IsObbOutsidePlane(in Plane4, boxCenter, fwd, right, halfLen, halfWid, halfHgt, obbBoundingRadius)) return false;
            if (IsObbOutsidePlane(in Plane5, boxCenter, fwd, right, halfLen, halfWid, halfHgt, FrustumMarginMeters)) return false;

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsObbOutsidePlane(
            in float4 plane,
            float3 center,
            float3 fwd,
            float3 right,
            float halfLen,
            float halfWid,
            float halfHgt,
            float extraMargin)
        {
            float3 n = plane.xyz;
            float signedCenterDist = math.dot(n, center) + plane.w;
            float projectedRadius =
                halfLen * math.abs(math.dot(n, fwd)) +
                halfWid * math.abs(math.dot(n, right)) +
                halfHgt * math.abs(n.y) +
                extraMargin;
            return signedCenterDist < -projectedRadius;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4 NormalizePlane(float4 p)
        {
            float len = math.length(p.xyz);
            return len > 1e-6f ? p / len : p;
        }
    }
}
