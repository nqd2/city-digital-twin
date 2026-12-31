using System;
using System.Collections.Generic;
using Project.Foundation.Rendering;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Zero-GC GPU-instanced renderer for grouped curb-side traffic signal poles and
    /// green/yellow/red signal beacons.
    /// </summary>
    internal sealed class TrafficSignalBeaconRenderer : IDisposable
    {
        private const int MaxBatchSize = 1023;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int LegacyColorId = Shader.PropertyToID("_Color");

        private struct GroupedSignalHead
        {
            public int SignalIndex;
            public byte ApproachGroup;
            public Matrix4x4 PoleMatrix;
            public Matrix4x4 BeaconMatrix;
        }

        private Material _poleMaterial;
        private Material _signalGreenMat;
        private Material _signalYellowMat;
        private Material _signalRedMat;

        private readonly Matrix4x4[] _poleBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _greenBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _yellowBatch = new Matrix4x4[MaxBatchSize];
        private readonly Matrix4x4[] _redBatch = new Matrix4x4[MaxBatchSize];

        private GroupedSignalHead[] _cachedSignalHeads;
        private TrafficGraphData _cachedGraphRef;
        private bool _isDisposed;

        public TrafficSignalBeaconRenderer()
        {
            _poleMaterial = CreateInstancedMaterial(new Color(0.14f, 0.17f, 0.22f, 1f), unlit: false, "TrafficMat_SignalPole");
            _signalGreenMat = CreateInstancedMaterial(new Color(0.12f, 0.96f, 0.32f, 1f), unlit: true, "TrafficMat_SignalGreen");
            _signalYellowMat = CreateInstancedMaterial(new Color(1.00f, 0.85f, 0.08f, 1f), unlit: true, "TrafficMat_SignalYellow");
            _signalRedMat = CreateInstancedMaterial(new Color(0.96f, 0.14f, 0.14f, 1f), unlit: true, "TrafficMat_SignalRed");
        }

        public void Render(TrafficGraphData graph, TrafficSimulationState state, Mesh unitBoxMesh, UnityEngine.Camera targetCamera)
        {
            if (_isDisposed || unitBoxMesh == null || graph == null || graph.SignaledJunctionCount <= 0)
                return;

            EnsureSignalHeadsCached(graph);
            if (_cachedSignalHeads == null || _cachedSignalHeads.Length == 0)
                return;

            int poleCount = 0;
            int greenCount = 0;
            int yellowCount = 0;
            int redCount = 0;

            CameraCullingContext cullCtx = CameraCullingContext.Current;
            bool cullSignals = targetCamera == null && cullCtx.IsValid;

            for (int i = 0; i < _cachedSignalHeads.Length; i++)
            {
                GroupedSignalHead head = _cachedSignalHeads[i];
                if (head.SignalIndex < 0 || head.SignalIndex >= state.JunctionLights.Length)
                    continue;

                if (cullSignals)
                {
                    Vector3 pos = new Vector3(head.PoleMatrix.m03, head.PoleMatrix.m13 + 2.2f, head.PoleMatrix.m23);
                    if (!cullCtx.TestSphereInCameraFrustum(pos, 4.5f)) continue;
                }

                _poleBatch[poleCount++] = head.PoleMatrix;
                if (poleCount == MaxBatchSize)
                {
                    DrawBatch(unitBoxMesh, _poleMaterial, _poleBatch, poleCount, targetCamera);
                    poleCount = 0;
                }

                SignalColor sig = TrafficGraphQueries.GetSignalColorForApproach(state.JunctionLights[head.SignalIndex], head.ApproachGroup);
                if (sig == SignalColor.Green)
                {
                    _greenBatch[greenCount++] = head.BeaconMatrix;
                    if (greenCount == MaxBatchSize)
                    {
                        DrawBatch(unitBoxMesh, _signalGreenMat, _greenBatch, greenCount, targetCamera);
                        greenCount = 0;
                    }
                }
                else if (sig == SignalColor.Yellow)
                {
                    _yellowBatch[yellowCount++] = head.BeaconMatrix;
                    if (yellowCount == MaxBatchSize)
                    {
                        DrawBatch(unitBoxMesh, _signalYellowMat, _yellowBatch, yellowCount, targetCamera);
                        yellowCount = 0;
                    }
                }
                else
                {
                    _redBatch[redCount++] = head.BeaconMatrix;
                    if (redCount == MaxBatchSize)
                    {
                        DrawBatch(unitBoxMesh, _signalRedMat, _redBatch, redCount, targetCamera);
                        redCount = 0;
                    }
                }
            }

            if (poleCount > 0) DrawBatch(unitBoxMesh, _poleMaterial, _poleBatch, poleCount, targetCamera);
            if (greenCount > 0) DrawBatch(unitBoxMesh, _signalGreenMat, _greenBatch, greenCount, targetCamera);
            if (yellowCount > 0) DrawBatch(unitBoxMesh, _signalYellowMat, _yellowBatch, yellowCount, targetCamera);
            if (redCount > 0) DrawBatch(unitBoxMesh, _signalRedMat, _redBatch, redCount, targetCamera);
        }

        /// <summary>
        /// Builds 1 pole + 1 beacon per unique (Junction, ParentSegmentId, ApproachGroup) so multi-lane roads
        /// display a single clean signal head at the rightmost curb instead of floating cubes on every lane.
        /// </summary>
        private void EnsureSignalHeadsCached(TrafficGraphData graph)
        {
            if (_cachedGraphRef == graph && _cachedSignalHeads != null) return;
            _cachedGraphRef = graph;

            var heads = new List<GroupedSignalHead>(graph.SignaledJunctionCount * 4);
            var bestLanePerApproach = new Dictionary<(int junc, long segId, byte group), int>();

            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0) continue;

                int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
                for (int k = jd.IncomingLaneStart; k < incEnd; k++)
                {
                    int laneIdx = graph.JunctionIncomingLanes[k];
                    LaneData lane = graph.Lanes[laneIdx];
                    var key = (j, lane.ParentSegmentId, lane.ApproachGroup);

                    // Pick the outermost (rightmost / highest RelativeLaneIndex) incoming lane for pole placement.
                    if (!bestLanePerApproach.TryGetValue(key, out int existingIdx) ||
                        lane.RelativeLaneIndex > graph.Lanes[existingIdx].RelativeLaneIndex)
                    {
                        bestLanePerApproach[key] = laneIdx;
                    }
                }
            }

            foreach (var kv in bestLanePerApproach)
            {
                int jIdx = kv.Key.junc;
                int laneIdx = kv.Value;
                JunctionData jd = graph.Junctions[jIdx];
                LaneData lane = graph.Lanes[laneIdx];

                float3 fwd = lane.ExitForward;
                if (math.lengthsq(fwd) < 1e-5f) fwd = new float3(0f, 0f, 1f);
                fwd = math.normalize(fwd);
                float3 right = new float3(fwd.z, 0f, -fwd.x);

                // Curb-side pole right behind stop line.
                float3 curbBase = lane.ExitPosition - fwd * 1.4f + right * (lane.Width * 0.55f + 0.35f);
                quaternion rot = quaternion.LookRotationSafe(fwd, new float3(0f, 1f, 0f));

                Matrix4x4 poleMat = TrafficVisualRenderer.ConvertMatrix(float4x4.TRS(curbBase, rot, new float3(0.20f, 4.1f, 0.20f)));
                Matrix4x4 beaconMat = TrafficVisualRenderer.ConvertMatrix(float4x4.TRS(curbBase + new float3(0f, 4.1f, 0f), rot, new float3(0.75f, 0.75f, 0.75f)));

                heads.Add(new GroupedSignalHead
                {
                    SignalIndex = jd.SignalIndex,
                    ApproachGroup = lane.ApproachGroup,
                    PoleMatrix = poleMat,
                    BeaconMatrix = beaconMat
                });
            }

            _cachedSignalHeads = heads.ToArray();
        }

        private static void DrawBatch(Mesh mesh, Material mat, Matrix4x4[] matrices, int count, UnityEngine.Camera targetCamera)
        {
            if (mesh == null || mat == null || count <= 0) return;

            Graphics.DrawMeshInstanced(
                mesh,
                0,
                mat,
                matrices,
                count,
                null,
                ShadowCastingMode.Off,
                receiveShadows: false,
                layer: 0,
                camera: targetCamera);
        }

        private static Material CreateInstancedMaterial(Color color, bool unlit, string matName)
        {
            Shader shader = unlit
                ? (Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard"))
                : (Shader.Find("Universal Render Pipeline/Simple Lit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));

            if (shader == null) return null;

            var mat = new Material(shader)
            {
                name = matName,
                enableInstancing = true
            };
            mat.SetColor(BaseColorId, color);
            mat.SetColor(LegacyColorId, color);
            return mat;
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            SafeDestroy(_poleMaterial); _poleMaterial = null;
            SafeDestroy(_signalGreenMat); _signalGreenMat = null;
            SafeDestroy(_signalYellowMat); _signalYellowMat = null;
            SafeDestroy(_signalRedMat); _signalRedMat = null;
            _cachedSignalHeads = null;
            _cachedGraphRef = null;
        }
    }
}
