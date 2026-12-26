using System;
using System.Collections.Generic;
using Project.Diagnostics.Editor.Recording;
using Project.RoadNetwork;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    internal sealed class BrainShotCameraDirector
    {
        private readonly TrafficGraphData graph;
        private readonly int recordTicks;
        private readonly float reqRadius;
        private readonly bool boulevardFocus;
        private readonly List<Pose> cameraTrack;
        private readonly bool replayCamera;
        private readonly Vector3 overviewCenter;
        private readonly float overviewRadius;
        private readonly Vector3 focusJuncPos;
        private readonly int focusStreetLane;
        private Vector3 boulevardCenter;
        private Vector3 boulevardForward;

        internal int ShotLength { get; }
        internal bool MedianShot { get; }

        internal BrainShotCameraDirector(RoadNetworkData data, TrafficGraphData graph, TrafficSimulationState state,
            BrainVideoPresetConfig preset, float reqRadius, List<Pose> cameraTrack)
        {
            this.graph = graph;
            this.reqRadius = reqRadius;
            this.cameraTrack = cameraTrack;
            recordTicks = preset.RecordTicks;
            boulevardFocus = preset.BoulevardFocus;
            bool useMedianShot = preset.UseMedianShot;
            ComputeOverviewCenter(data, out overviewCenter, out overviewRadius);
            int focusJuncIdx = TrafficCameraTargetPicker.PickBusiestSignaledJunction(graph, state, reqRadius);
            focusJuncPos = focusJuncIdx >= 0 && focusJuncIdx < graph.Junctions.Length
                ? (Vector3)graph.Junctions[focusJuncIdx].Position
                : overviewCenter;
            focusStreetLane = TrafficCameraTargetPicker.PickBusyMultiLaneInCore(graph, state, reqRadius);

            boulevardCenter = overviewCenter;
            boulevardForward = Vector3.forward;
            if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
            {
                LaneData blvdLane = graph.Lanes[focusStreetLane];
                TrafficGraphQueries.EvaluatePolyline(
                    graph.LaneCenterlinePoints,
                    graph.LaneCenterlineCumDist,
                    blvdLane.CenterlineStart,
                    blvdLane.CenterlineCount,
                    blvdLane.Length * 0.5f,
                    blvdLane.EntryPosition,
                    blvdLane.EntryForward,
                    out float3 bCenter,
                    out float3 bFwd);

                boulevardCenter = (Vector3)bCenter;
                Vector3 flatFwd = new Vector3(bFwd.x, 0f, bFwd.z);
                if (flatFwd.sqrMagnitude >= 0.01f)
                {
                    boulevardForward = flatFwd.normalized;
                }
            }

            // Use a stable lane-aligned view instead of the incomplete junction at the map edge.
            MedianShot = useMedianShot && !boulevardFocus && focusStreetLane >= 0;
            ShotLength = recordTicks / 3;
            replayCamera = cameraTrack != null && cameraTrack.Count == recordTicks;
        }

        internal void PositionFrame(Transform camera, int tick, TrafficSimulationState state)
        {
            // Position camera smoothly for Shot 1 / Shot 2 / Shot 3
            if (!replayCamera && MedianShot && tick == ShotLength)
            {
                // Choose once at the cut. Prefer a busy stretch over a long but empty lane.
                int bestCount = 0;
                for (int i = 0; i < graph.Lanes.Length; i++)
                {
                    LaneData lane = graph.Lanes[i];
                    if (lane.Layer != 0 || lane.Length < 45f || lane.AdjacentLeftLaneIndex < 0 || lane.AdjacentRightLaneIndex < 0) continue;
                    float3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    if (math.length(mid.xz) > reqRadius * 0.85f) continue;
                    int count = 0;
                    for (int v = 0; v < state.Capacity; v++)
                    {
                        if (state.Active[v] == 0) continue;
                        var vehicle = state.Kinematics[v];
                        if (math.distancesq(vehicle.Position, mid) < 30f * 30f && vehicle.LaneIndex >= 0 &&
                            graph.Lanes[vehicle.LaneIndex].SegmentIndex == lane.SegmentIndex) count++;
                    }
                    if (count <= bestCount) continue;
                    bestCount = count;
                    boulevardCenter = (Vector3)mid;
                    boulevardForward = ((Vector3)(lane.ExitPosition - lane.EntryPosition)).normalized;
                }
                Debug.Log($"[TrafficBrainVideoRecorder] Side view: {boulevardCenter}, {bestCount} vehicles nearby");
            }
            if (replayCamera)
            {
                Pose pose = cameraTrack[tick];
                camera.SetPositionAndRotation(pose.position, pose.rotation);
            }
            else if (MedianShot && tick >= ShotLength && tick < 2 * ShotLength)
            {
                float t = (tick - ShotLength) / (float)(ShotLength - 1);
                Vector3 right = Vector3.Cross(Vector3.up, boulevardForward);
                // Keep the camera clear of the high-rise at the upstream end of the block.
                Vector3 target = boulevardCenter + boulevardForward * Mathf.Lerp(3f, 15f, t);
                Vector3 offset = Vector3.up * 24f - right * 15f - boulevardForward * 6f;
                camera.SetPositionAndRotation(target + offset, Quaternion.LookRotation(-offset, Vector3.up));
            }
            else if (boulevardFocus)
            {
                PositionBoulevardShotCamera(
                    camera,
                    tick,
                    recordTicks,
                    boulevardCenter,
                    boulevardForward,
                    focusJuncPos,
                    focusStreetLane,
                    graph);
            }
            else
            {
                PositionShotCamera(
                    camera,
                    tick,
                    recordTicks,
                    overviewCenter,
                    overviewRadius,
                    focusJuncPos,
                    focusStreetLane,
                    graph);
            }

            if (cameraTrack != null && !replayCamera)
                cameraTrack.Add(new Pose(camera.position, camera.rotation));
        }

        private static void PositionBoulevardShotCamera(
            Transform camTransform,
            int tick,
            int totalTicks,
            Vector3 boulevardCenter,
            Vector3 boulevardForward,
            Vector3 focusJuncPos,
            int focusStreetLane,
            TrafficGraphData graph)
        {
            int shotLen = totalTicks / 3; // 180 ticks = 6s per shot
            Vector3 blvdFwd = new Vector3(boulevardForward.x, 0f, boulevardForward.z);
            blvdFwd = blvdFwd.sqrMagnitude >= 0.01f ? blvdFwd.normalized : Vector3.forward;
            Vector3 blvdRight = new Vector3(blvdFwd.z, 0f, -blvdFwd.x);

            if (tick < shotLen)
            {
                // Shot 1 (0-179): Wide aerial view showing the entire R=100m scene edges (vehicles entering & exiting outer boundaries)
                float t = tick / (float)Math.Max(1, shotLen - 1);
                float sweepAngle = Mathf.Lerp(-22f, 22f, t) * Mathf.Deg2Rad;
                Vector3 backDir = (-blvdFwd * Mathf.Cos(sweepAngle) + blvdRight * Mathf.Sin(sweepAngle)).normalized;
                Vector3 anchor = boulevardCenter;
                Vector3 pos = anchor + backDir * 95f + new Vector3(0f, 82f, 0f);
                Vector3 lookTarget = anchor + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else if (tick < shotLen * 2)
            {
                // Shot 2 (180-359): Angled close-up (height=24m, dist=34m) on busiest arterial junction along boulevard axis
                float t = (tick - shotLen) / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(-26f, 26f, t) * Mathf.Deg2Rad;
                Vector3 approachDir = (-blvdFwd * Mathf.Cos(angle) + blvdRight * Mathf.Sin(angle)).normalized;
                Vector3 pos = focusJuncPos + approachDir * 34f + new Vector3(0f, 24f, 0f);
                Vector3 lookTarget = focusJuncPos + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else
            {
                // Shot 3 (360-539): Low street-level tracking glide (height=13.5m) centered over 4-5 lane boulevard looking 28m ahead
                float t = (tick - shotLen * 2) / (float)Math.Max(1, totalTicks - shotLen * 2 - 1);
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    LaneData lane = graph.Lanes[focusStreetLane];
                    float camDist = Mathf.Lerp(lane.Length * 0.12f, lane.Length * 0.65f, t);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints,
                        graph.LaneCenterlineCumDist,
                        lane.CenterlineStart,
                        lane.CenterlineCount,
                        camDist,
                        lane.EntryPosition,
                        lane.EntryForward,
                        out float3 camCenter,
                        out float3 camFwd);

                    Vector3 fwd = new Vector3(camFwd.x, 0f, camFwd.z);
                    fwd = fwd.sqrMagnitude >= 0.01f ? fwd.normalized : blvdFwd;

                    Vector3 pos = (Vector3)camCenter + new Vector3(0f, 13.5f, 0f);
                    Vector3 lookTarget = (Vector3)camCenter + fwd * 28f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
                else
                {
                    Vector3 pos = boulevardCenter - blvdFwd * 24f + new Vector3(0f, 13.5f, 0f);
                    Vector3 lookTarget = boulevardCenter + blvdFwd * 16f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
            }
        }

        private static void PositionShotCamera(
            Transform camTransform,
            int tick,
            int totalTicks,
            Vector3 overviewCenter,
            float overviewRadius,
            Vector3 focusJuncPos,
            int focusStreetLane,
            TrafficGraphData graph)
        {
            int shotLen = totalTicks / 3; // 180 ticks = 6s per shot

            if (tick < shotLen)
            {
                // Shot 1 (0-179): Elevated orbit overview around road network center
                float t = tick / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(-30f, 30f, t) * Mathf.Deg2Rad;
                float clampedR = Mathf.Clamp(overviewRadius, 80f, 220f);
                float orbitDist = clampedR * 0.72f;
                float height = Mathf.Clamp(clampedR * 0.48f, 65f, 115f);
                Vector3 pos = overviewCenter + new Vector3(
                    Mathf.Sin(angle) * orbitDist,
                    height,
                    -Mathf.Cos(angle) * orbitDist);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((overviewCenter - pos).normalized, Vector3.up);
            }
            else if (tick < shotLen * 2)
            {
                // Shot 2 (180-359): Angled close-up orbiting slightly around busiest signaled junction (~38m dist, ~22m height)
                float t = (tick - shotLen) / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(20f, 68f, t) * Mathf.Deg2Rad;
                Vector3 pos = focusJuncPos + new Vector3(
                    Mathf.Sin(angle) * 38f,
                    22f,
                    -Mathf.Cos(angle) * 38f);
                Vector3 lookTarget = focusJuncPos + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else
            {
                // Shot 3 (360-539): Elevated road-centered tracking glide along busiest wide boulevard (~14.5m height)
                float t = (tick - shotLen * 2) / (float)Math.Max(1, totalTicks - shotLen * 2 - 1);
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    LaneData lane = graph.Lanes[focusStreetLane];
                    float camDist = Mathf.Lerp(lane.Length * 0.12f, lane.Length * 0.65f, t);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints,
                        graph.LaneCenterlineCumDist,
                        lane.CenterlineStart,
                        lane.CenterlineCount,
                        camDist,
                        lane.EntryPosition,
                        lane.EntryForward,
                        out float3 camCenter,
                        out float3 camFwd);

                    Vector3 fwd = new Vector3(camFwd.x, 0f, camFwd.z);
                    if (fwd.sqrMagnitude < 0.01f)
                    {
                        fwd = Vector3.forward;
                    }
                    else
                    {
                        fwd.Normalize();
                    }

                    Vector3 pos = (Vector3)camCenter + new Vector3(0f, 14.5f, 0f);
                    Vector3 lookTarget = (Vector3)camCenter + fwd * 26f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
                else
                {
                    Vector3 pos = focusJuncPos + new Vector3(-22f, 14.5f, -22f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((focusJuncPos - pos).normalized, Vector3.up);
                }
            }
        }

        private static void ComputeOverviewCenter(RoadNetworkData data, out Vector3 center, out float radius)
        {
            float reqRadius = data.Metadata != null ? data.Metadata.RadiusMeters : 0f;
            if (reqRadius > 1f && data.Lanes != null && data.Lanes.Count > 0)
            {
                float maxR = reqRadius * 1.15f;
                float maxRSq = maxR * maxR;
                Vector3 sum = Vector3.zero;
                int count = 0;

                for (int i = 0; i < data.Lanes.Count; i++)
                {
                    var lane = data.Lanes[i];
                    if (lane == null) continue;
                    Vector3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    if (mid.x * mid.x + mid.z * mid.z <= maxRSq)
                    {
                        sum += mid;
                        count++;
                    }
                }

                center = count > 0 ? new Vector3(sum.x / count, 0f, sum.z / count) : Vector3.zero;
                radius = Mathf.Clamp(reqRadius, 60f, 250f);
                return;
            }

            center = Vector3.zero;
            radius = 120f;
        }
    }
}
