using System;
using Project.Map.Osm;
using Project.Traffic;
using Project.Visualization.Camera;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Bootstrap
{
    internal readonly struct ViewerJumpResult
    {
        public readonly bool IsFarJump;
        public readonly bool RequiresTrafficReinitialize;
        public readonly bool WaitingForSimulationData;

        public ViewerJumpResult(bool isFarJump, bool requiresTrafficReinitialize, bool waitingForSimulationData)
        {
            IsFarJump = isFarJump;
            RequiresTrafficReinitialize = requiresTrafficReinitialize;
            WaitingForSimulationData = waitingForSimulationData;
        }
    }

    /// <summary>
    /// Tracks the streaming anchor pose/velocity, executes coordinate and OSM-feature viewer teleports,
    /// and computes camera-based off-screen spawn protection volumes for <see cref="WorldStreamingManager"/>.
    /// </summary>
    internal sealed class StreamingViewerJumpController
    {
        private StreamingAnchorState _latestAnchor;
        private Vector3 _lastAnchorPos;
        private bool _hasLastAnchorPos;
        private bool _hasLatestAnchor;

        public int LastViewerJumpGeneration { get; private set; }
        public int TotalViewerJumps { get; private set; }
        public bool HasLatestAnchor => _hasLatestAnchor;
        public StreamingAnchorState LatestAnchor => _latestAnchor;

        public void ResetAnchorTracking()
        {
            _hasLastAnchorPos = false;
            _hasLatestAnchor = false;
        }

        public void RecordAnchor(StreamingAnchorState anchor)
        {
            _latestAnchor = anchor;
            _hasLatestAnchor = true;
        }

        public StreamingAnchorState CaptureAnchorState(
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            float dt)
        {
            if (viewerController != null)
            {
                Transform t = viewerController.transform;
                return new StreamingAnchorState(t.position, viewerController.CurrentVelocity, t.forward);
            }

            Transform anchor = anchorTransform != null
                ? anchorTransform
                : (primaryCamera != null ? primaryCamera.transform : fallbackTransform);

            Vector3 pos = anchor.position;
            Vector3 vel = Vector3.zero;
            if (_hasLastAnchorPos && dt > 1e-4f)
            {
                Vector3 delta = pos - _lastAnchorPos;
                if (delta.sqrMagnitude <= 250f * 250f)
                {
                    vel = Vector3.ClampMagnitude(delta / dt, 250f);
                }
            }
            _lastAnchorPos = pos;
            _hasLastAnchorPos = true;
            return new StreamingAnchorState(pos, vel, anchor.forward);
        }

        public StreamingAnchorState GetLatestOrCapturedAnchor(
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            float dt)
        {
            return _hasLatestAnchor
                ? _latestAnchor
                : CaptureAnchorState(viewerController, anchorTransform, primaryCamera, fallbackTransform, dt);
        }

        public ViewerJumpResult JumpToCoordinate(
            WorldStreamingController controller,
            in ChunkResidencyPolicy policy,
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            SimulationResidencyCoordinator simResidency,
            TrafficSimulationManager trafficManager,
            double latitude,
            double longitude,
            float elevation)
        {
            if (controller == null)
            {
                throw new InvalidOperationException("Cannot JumpToCoordinate before WorldStreamingManager is initialized.");
            }

            if (controller.Grid.WorldOrigin == null)
            {
                throw new InvalidOperationException("Active WorldChunkGrid has no geodetic WorldOrigin configured.");
            }

            Vector3 localPos = controller.Grid.WorldOrigin.Forward(latitude, longitude, elevation);
            return ExecuteViewerJump(
                controller,
                in policy,
                viewerController,
                anchorTransform,
                primaryCamera,
                fallbackTransform,
                simResidency,
                trafficManager,
                localPos);
        }

        public bool TryJumpToOsmFeature(
            WorldStreamingController controller,
            OfflineChunkStore offlineStore,
            in ChunkResidencyPolicy policy,
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            SimulationResidencyCoordinator simResidency,
            TrafficSimulationManager trafficManager,
            OsmElementKind kind,
            ulong osmId,
            out ViewerJumpResult result)
        {
            if (controller == null || offlineStore == null)
            {
                result = default;
                return false;
            }

            if (!offlineStore.TryLocateElement(kind, osmId, out _, out Vector3 worldPos))
            {
                result = default;
                return false;
            }

            result = ExecuteViewerJump(
                controller,
                in policy,
                viewerController,
                anchorTransform,
                primaryCamera,
                fallbackTransform,
                simResidency,
                trafficManager,
                worldPos);
            return true;
        }

        public static SpawnProtectionVolume BuildSpawnProtectionFromCamera(
            Camera cam,
            in StreamingAnchorState anchor,
            float frustumMarginMeters = 10f,
            float nearExclusionRadiusMeters = 28f,
            float lookaheadSeconds = 1.35f)
        {
            if (cam == null) return SpawnProtectionVolume.Disabled;

            Matrix4x4 vpMat = cam.projectionMatrix * cam.worldToCameraMatrix;
            float4x4 vp = new float4x4(
                new float4(vpMat.m00, vpMat.m10, vpMat.m20, vpMat.m30),
                new float4(vpMat.m01, vpMat.m11, vpMat.m21, vpMat.m31),
                new float4(vpMat.m02, vpMat.m12, vpMat.m22, vpMat.m32),
                new float4(vpMat.m03, vpMat.m13, vpMat.m23, vpMat.m33));

            Vector3 camPos = cam.transform.position;
            return SpawnProtectionVolume.FromViewProjectionMatrix(
                in vp,
                new float3(camPos.x, camPos.y, camPos.z),
                new float3(anchor.Position.x, anchor.Position.y, anchor.Position.z),
                new float3(anchor.Velocity.x, anchor.Velocity.y, anchor.Velocity.z),
                frustumMarginMeters,
                nearExclusionRadiusMeters,
                lookaheadSeconds);
        }

        private ViewerJumpResult ExecuteViewerJump(
            WorldStreamingController controller,
            in ChunkResidencyPolicy policy,
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            SimulationResidencyCoordinator simResidency,
            TrafficSimulationManager trafficManager,
            Vector3 targetWorldPos)
        {
            ChunkCoord prevChunk = _hasLatestAnchor
                ? controller.Grid.WorldToChunk(_latestAnchor.Position)
                : controller.Grid.WorldToChunk(
                    CaptureAnchorState(viewerController, anchorTransform, primaryCamera, fallbackTransform, 0f).Position);
            ChunkCoord destChunk = controller.Grid.WorldToChunk(targetWorldPos);

            int chebyshevJump = Math.Max(Math.Abs(destChunk.X - prevChunk.X), Math.Abs(destChunk.Z - prevChunk.Z));
            int clearThreshold = Math.Max(2, Mathf.CeilToInt((policy.Lod1RadiusMeters + policy.HysteresisMarginMeters) / controller.Grid.ChunkSizeMeters) + 1);
            bool isFarJump = chebyshevJump >= clearThreshold;

            controller.CancelAllPendingAndAdvanceGeneration(evictDistantImmediately: isFarJump);
            LastViewerJumpGeneration = controller.RequestGeneration;
            TotalViewerJumps++;

            MoveViewerTransforms(viewerController, anchorTransform, primaryCamera, fallbackTransform, targetWorldPos);

            _lastAnchorPos = targetWorldPos;
            _hasLastAnchorPos = true;
            _latestAnchor = new StreamingAnchorState(
                targetWorldPos,
                Vector3.zero,
                ResolveViewerForward(viewerController, anchorTransform, primaryCamera, fallbackTransform));
            _hasLatestAnchor = true;

            bool requiresTrafficReinitialize = false;
            if (isFarJump)
            {
                simResidency?.Reset();
                if (trafficManager != null)
                {
                    if (trafficManager.IsInitialized)
                    {
                        trafficManager.ClearSimulation();
                    }
                    requiresTrafficReinitialize = true;
                }
            }

            bool ready = controller.AreSimulationChunksReady(_latestAnchor, in policy);
            return new ViewerJumpResult(isFarJump, requiresTrafficReinitialize, waitingForSimulationData: !ready);
        }

        private static void MoveViewerTransforms(
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform,
            Vector3 targetWorldPos)
        {
            if (viewerController != null)
            {
                float alt = Mathf.Max(viewerController.MinAltitude, viewerController.transform.position.y);
                viewerController.transform.position = new Vector3(targetWorldPos.x, targetWorldPos.y > 0.01f ? targetWorldPos.y : alt, targetWorldPos.z);
            }

            if (anchorTransform != null)
            {
                anchorTransform.position = targetWorldPos;
            }
            else if (primaryCamera != null && (viewerController == null || primaryCamera.transform != viewerController.transform))
            {
                float camY = Mathf.Max(1.8f, primaryCamera.transform.position.y);
                primaryCamera.transform.position = new Vector3(targetWorldPos.x, targetWorldPos.y > 0.01f ? targetWorldPos.y : camY, targetWorldPos.z);
            }
            else if (viewerController == null)
            {
                fallbackTransform.position = targetWorldPos;
            }
        }

        private static Vector3 ResolveViewerForward(
            MinecraftViewerController viewerController,
            Transform anchorTransform,
            Camera primaryCamera,
            Transform fallbackTransform)
        {
            if (viewerController != null) return viewerController.transform.forward;
            if (anchorTransform != null) return anchorTransform.forward;
            if (primaryCamera != null) return primaryCamera.transform.forward;
            return fallbackTransform.forward;
        }
    }
}
