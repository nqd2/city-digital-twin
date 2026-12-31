using System;
using UnityEngine;

namespace Project.Foundation.Rendering
{
    public enum ChunkVisibilityState : byte
    {
        Culled = 0,
        ShadowOnly = 1,
        Visible = 2
    }

    public struct CullingTelemetrySnapshot
    {
        public int ChunksVisible;
        public int ChunksShadowOnly;
        public int ChunksTotal;
        public int BuildingCellsVisible;
        public int BuildingCellsTotal;
        public int VehiclesVisible;
        public int VehiclesTotal;
        public int PropsVisible;
        public int PropsTotal;
        public int PedestriansActive;
        public int PedestriansTotal;
        public bool IsFrozen;
        public bool HiZActive;
        public bool GpuIndirectActive;

        public string FormatCompactLine()
        {
            string freezeTag = IsFrozen ? " <color=#F97316><b>[F7 CULL FROZEN]</b></color>" : string.Empty;
            string hizTag = HiZActive ? "HiZ" : "FOV";
            return $"<b>Cull({hizTag})</b> Chunks {ChunksVisible}/{ChunksTotal} (Shd {ChunksShadowOnly})" +
                   $" · Cells {BuildingCellsVisible}/{BuildingCellsTotal}" +
                   $" · Veh {VehiclesVisible}/{VehiclesTotal}" +
                   $" · Props {PropsVisible}/{PropsTotal}" +
                   $" · Peds {PedestriansActive}/{PedestriansTotal}{freezeTag}";
        }
    }

    /// <summary>
    /// Zero-GC 6-plane camera frustum and sun-extruded directional shadow-caster volume
    /// shared across WorldStreaming, Geometry.Unity, Visualization, and Bootstrap.
    /// </summary>
    public sealed class CameraCullingContext
    {
        public static CameraCullingContext Current { get; } = new CameraCullingContext();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            Current.Reset();
        }

        private readonly Plane[] _unityPlanes = new Plane[6];
        private readonly Vector4[] _planes = new Vector4[6];
        private readonly float[] _shadowRelax = new float[6];

        public bool IsValid { get; private set; }
        public bool IsFrozen { get; private set; }
        public int UpdateFrame { get; private set; } = -1;

        public Camera CulledCamera { get; private set; }
        public Vector3 CameraPosition { get; private set; }
        public Vector3 CameraForward { get; private set; } = Vector3.forward;
        public Vector3 SunForward { get; private set; } = new Vector3(0.4f, -0.8f, 0.4f).normalized;
        public float ShadowDistance { get; private set; } = 150f;
        public float ShadowCasterExtrudeMeters { get; private set; } = 90f;
        public float FarClipPlane { get; private set; } = 1200f;

        public Matrix4x4 ViewProj { get; private set; } = Matrix4x4.identity;
        public Matrix4x4 PrevViewProj { get; private set; } = Matrix4x4.identity;
        public bool HasPrevViewProj { get; private set; }
        public Matrix4x4 HiZViewProj { get; private set; } = Matrix4x4.identity;
        public Vector3 HiZCameraPos { get; private set; }
        public Vector3 HiZCameraForward { get; private set; } = Vector3.forward;
        public bool HasHiZMatrix { get; private set; }
        public bool DisocclusionGuardActive { get; private set; } = true;

        // Published by HiZDepthPyramidPass (URP) each frame after building the Hi-Z depth pyramid.
        public Texture HiZTexture { get; set; }
        public int HiZWidth { get; set; }
        public int HiZHeight { get; set; }
        public int HiZMipCount { get; set; }
        public bool HiZValid => HiZTexture != null && HiZWidth > 0 && HiZHeight > 0 && HiZMipCount > 0 && HasHiZMatrix;

        public CullingTelemetrySnapshot Telemetry;

        public void PublishHiZ(
            Texture tex,
            int width,
            int height,
            int mipCount,
            Matrix4x4 viewProj,
            Vector3 camPos,
            Vector3 camFwd)
        {
            HiZTexture = tex;
            HiZWidth = width;
            HiZHeight = height;
            HiZMipCount = mipCount;
            HiZViewProj = viewProj;
            HiZCameraPos = camPos;
            HiZCameraForward = camFwd.sqrMagnitude > 1e-6f ? camFwd.normalized : Vector3.forward;
            HasHiZMatrix = tex != null && width > 0 && height > 0 && mipCount > 0;
        }

        public void ClearHiZ()
        {
            HiZTexture = null;
            HiZWidth = 0;
            HiZHeight = 0;
            HiZMipCount = 0;
            HiZViewProj = Matrix4x4.identity;
            HiZCameraPos = Vector3.zero;
            HiZCameraForward = Vector3.forward;
            HasHiZMatrix = false;
        }

        public void Reset()
        {
            IsValid = false;
            IsFrozen = false;
            UpdateFrame = -1;
            CulledCamera = null;
            ViewProj = Matrix4x4.identity;
            PrevViewProj = Matrix4x4.identity;
            HasPrevViewProj = false;
            DisocclusionGuardActive = true;
            ClearHiZ();
            Telemetry = default;
        }

        public void SetFrozen(bool frozen)
        {
            IsFrozen = frozen;
            Telemetry.IsFrozen = frozen;
        }

        public bool ToggleFrozen()
        {
            SetFrozen(!IsFrozen);
            return IsFrozen;
        }

        /// <summary>
        /// Updates frustum planes, shadow-caster extrusion tolerances, and previous-frame Hi-Z reprojection state.
        /// When <see cref="IsFrozen"/> is true (F7 debug mode), the culling volume stays locked while the
        /// player flies outside to inspect culled regions visually.
        /// </summary>
        public void UpdateFromCamera(Camera cam, Vector3 sunForward, float shadowDistance)
        {
            if (cam == null) return;
            CulledCamera = cam;
            Telemetry.IsFrozen = IsFrozen;
            Telemetry.HiZActive = HiZValid;

            if (IsFrozen && IsValid) return;

            Vector3 newPos = cam.transform.position;
            Vector3 rawFwd = cam.transform.forward;
            Vector3 newFwd = rawFwd.sqrMagnitude > 1e-6f ? rawFwd.normalized : Vector3.forward;
            Matrix4x4 proj = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false);
            Matrix4x4 vp = proj * cam.worldToCameraMatrix;

            bool newFrame = UpdateFrame != Time.frameCount;
            if (newFrame)
            {
                if (IsValid)
                {
                    PrevViewProj = ViewProj;
                    HasPrevViewProj = true;
                }
                else
                {
                    PrevViewProj = vp;
                    HasPrevViewProj = false;
                }
            }

            DisocclusionGuardActive = !HasHiZMatrix
                || Vector3.Dot(newFwd, HiZCameraForward) < 0.996f
                || (newPos - HiZCameraPos).sqrMagnitude > 4.0f;

            CameraPosition = newPos;
            CameraForward = newFwd;
            SunForward = sunForward.sqrMagnitude > 1e-6f ? sunForward.normalized : new Vector3(0.4f, -0.8f, 0.4f).normalized;
            ShadowDistance = Mathf.Max(10f, shadowDistance);
            ShadowCasterExtrudeMeters = Mathf.Clamp(ShadowDistance * 0.65f, 35f, 140f);
            FarClipPlane = Mathf.Max(50f, cam.farClipPlane);
            ViewProj = vp;

            GeometryUtility.CalculateFrustumPlanes(cam, _unityPlanes);
            for (int i = 0; i < 6; i++)
            {
                Vector3 n = _unityPlanes[i].normal;
                float d = _unityPlanes[i].distance;
                _planes[i] = new Vector4(n.x, n.y, n.z, d);

                // Minkowski half-space relaxation along -SunForward:
                // If SunForward enters this half-space (dot(n, SunForward) > 0), an object outside
                // this plane by up to Extrude * dot(n, SunForward) can cast a shadow INTO the frustum.
                float enterDot = Vector3.Dot(n, SunForward);
                _shadowRelax[i] = enterDot > 0f ? ShadowCasterExtrudeMeters * enterDot : 0f;
            }

            IsValid = true;
            UpdateFrame = Time.frameCount;
        }

        /// <summary>
        /// Explicit mathematical update for unit tests (without requiring a live Unity Camera render pass).
        /// </summary>
        public void SetManualPlanes(
            Vector3 cameraPos,
            Vector3 cameraForward,
            Plane[] frustumPlanes,
            Vector3 sunForward,
            float shadowDistance)
        {
            if (frustumPlanes == null || frustumPlanes.Length < 6)
                throw new ArgumentException("Requires 6 frustum planes.", nameof(frustumPlanes));

            CameraPosition = cameraPos;
            CameraForward = cameraForward.sqrMagnitude > 1e-6f ? cameraForward.normalized : Vector3.forward;
            SunForward = sunForward.sqrMagnitude > 1e-6f ? sunForward.normalized : Vector3.down;
            ShadowDistance = Mathf.Max(10f, shadowDistance);
            ShadowCasterExtrudeMeters = Mathf.Clamp(ShadowDistance * 0.65f, 35f, 140f);

            for (int i = 0; i < 6; i++)
            {
                Vector3 n = frustumPlanes[i].normal;
                float d = frustumPlanes[i].distance;
                _planes[i] = new Vector4(n.x, n.y, n.z, d);
                float enterDot = Vector3.Dot(n, SunForward);
                _shadowRelax[i] = enterDot > 0f ? ShadowCasterExtrudeMeters * enterDot : 0f;
            }

            IsValid = true;
        }

        public void CopyPlanes(Vector4[] destination)
        {
            if (destination == null || destination.Length < 6) return;
            for (int i = 0; i < 6; i++) destination[i] = _planes[i];
        }

        public void CopyShadowRelaxedPlanes(Vector4[] destination)
        {
            if (destination == null || destination.Length < 6) return;
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _planes[i];
                destination[i] = new Vector4(p.x, p.y, p.z, p.w + _shadowRelax[i]);
            }
        }

        /// <summary>Fast 6-plane AABB intersection test against the camera FOV frustum.</summary>
        public bool TestAabbInCameraFrustum(Vector3 center, Vector3 extents, float pad = 0f)
        {
            if (!IsValid) return true;
            float ex = extents.x + pad;
            float ey = extents.y + pad;
            float ez = extents.z + pad;

            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _planes[i];
                float r = ex * Mathf.Abs(p.x) + ey * Mathf.Abs(p.y) + ez * Mathf.Abs(p.z);
                float s = p.x * center.x + p.y * center.y + p.z * center.z + p.w;
                if (s + r < 0f) return false;
            }
            return true;
        }

        /// <summary>Fast 6-plane sphere intersection test against the camera FOV frustum.</summary>
        public bool TestSphereInCameraFrustum(Vector3 center, float radius)
        {
            if (!IsValid) return true;
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _planes[i];
                if (p.x * center.x + p.y * center.y + p.z * center.z + p.w + radius < 0f)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Classifies an AABB as <see cref="ChunkVisibilityState.Visible"/> (inside camera FOV),
        /// <see cref="ChunkVisibilityState.ShadowOnly"/> (outside camera FOV, but can cast directional
        /// shadows onto visible geometry within <see cref="ShadowDistance"/>), or
        /// <see cref="ChunkVisibilityState.Culled"/> (neither visible nor shadow-relevant).
        /// </summary>
        public ChunkVisibilityState ClassifyAabb(Vector3 center, Vector3 extents, float pad = 0f)
        {
            if (!IsValid) return ChunkVisibilityState.Visible;
            if (TestAabbInCameraFrustum(center, extents, pad))
                return ChunkVisibilityState.Visible;

            // Reject shadow-only objects beyond ShadowDistance + ShadowCasterExtrudeMeters
            float dx = Mathf.Max(0f, Mathf.Abs(center.x - CameraPosition.x) - extents.x);
            float dy = Mathf.Max(0f, Mathf.Abs(center.y - CameraPosition.y) - extents.y);
            float dz = Mathf.Max(0f, Mathf.Abs(center.z - CameraPosition.z) - extents.z);
            float maxShadowRange = ShadowDistance + ShadowCasterExtrudeMeters + pad;
            if (dx * dx + dy * dy + dz * dz > maxShadowRange * maxShadowRange)
                return ChunkVisibilityState.Culled;

            float ex = extents.x + pad;
            float ey = extents.y + pad;
            float ez = extents.z + pad;
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _planes[i];
                float r = ex * Mathf.Abs(p.x) + ey * Mathf.Abs(p.y) + ez * Mathf.Abs(p.z);
                float s = p.x * center.x + p.y * center.y + p.z * center.z + p.w + _shadowRelax[i];
                if (s + r < 0f) return ChunkVisibilityState.Culled;
            }

            return ChunkVisibilityState.ShadowOnly;
        }
    }
}
