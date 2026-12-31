using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Project.Foundation.Rendering;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// 64m x 64m sub-chunk building-cluster CPU frustum + GPU Hi-Z occlusion culler.
    /// Groups each LOD0 chunk's building MeshRenderers into spatial cells, runs synchronous CPU
    /// 6-plane frustum &amp; shadow-frustum classification every frame (0 B GC), and applies
    /// pure <c>IsHiZOccluded</c> (<c>1u</c>/<c>0u</c>) results from
    /// <c>GpuInstanceCulling.compute (CullBuildingCells)</c> with asymmetric hysteresis
    /// (<c>K = 2</c> consecutive occluded reads to hide; immediate recovery on re-entry/disocclusion).
    /// </summary>
    public sealed class SubChunkBuildingHiZCuller : IDisposable
    {
        public const float CellSizeMeters = 64f;
        internal const int OcclusionHysteresisFrames = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct GpuBuildingCell
        {
            public Vector4 CenterAndPad;
            public Vector4 ExtentsAndChunkIdx;
        }

        internal struct TrackedRenderer
        {
            public Renderer Renderer;
            public ShadowCastingMode OriginalShadowMode;
        }

        internal sealed class BuildingCell
        {
            public Bounds Bounds;
            public readonly List<TrackedRenderer> Renderers = new List<TrackedRenderer>(16);
            public ChunkVisibilityState AppliedState = (ChunkVisibilityState)255;
            public bool ParentChunkActive = true;
            public ChunkVisibilityState ParentChunkState = ChunkVisibilityState.Visible;
            public int ConsecutiveOccludedReads;
            public bool HiZOccluded;
        }

        public sealed class ChunkCellGroup : IDisposable
        {
            private readonly SubChunkBuildingHiZCuller _culler;
            internal readonly List<BuildingCell> Cells;
            private bool _disposed;

            internal ChunkCellGroup(SubChunkBuildingHiZCuller culler, List<BuildingCell> cells)
            {
                _culler = culler;
                Cells = cells;
            }

            public void SetParentChunkVisibility(ChunkVisibilityState chunkState)
            {
                if (_disposed) return;
                bool active = chunkState != ChunkVisibilityState.Culled;
                CameraCullingContext ctx = CameraCullingContext.Current;
                bool hasValidCtx = ctx != null && ctx.IsValid;

                for (int i = 0; i < Cells.Count; i++)
                {
                    var cell = Cells[i];
                    cell.ParentChunkActive = active;
                    cell.ParentChunkState = chunkState;
                    cell.ConsecutiveOccludedReads = 0;
                    cell.HiZOccluded = false;

                    if (!active)
                    {
                        ApplyCellState(cell, ChunkVisibilityState.Culled);
                    }
                    else if (chunkState == ChunkVisibilityState.ShadowOnly)
                    {
                        ApplyCellState(cell, ChunkVisibilityState.ShadowOnly);
                    }
                    else
                    {
                        // Immediate Hidden -> Visible recovery on parent chunk visibility restoration.
                        ChunkVisibilityState restored = hasValidCtx
                            ? ctx.ClassifyAabb(cell.Bounds.center, cell.Bounds.extents, pad: 1.5f)
                            : ChunkVisibilityState.Visible;
                        ApplyCellState(cell, restored);
                    }
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _culler?.UnregisterGroup(this);
            }
        }

        public static SubChunkBuildingHiZCuller Current { get; } = new SubChunkBuildingHiZCuller();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            Current.ClearAll();
        }

        private static readonly int BuildingCellsId = Shader.PropertyToID("_BuildingCells");
        private static readonly int CellVisibilityOutId = Shader.PropertyToID("_CellVisibilityOut");

        private readonly List<ChunkCellGroup> _groups = new List<ChunkCellGroup>();
        private readonly List<BuildingCell> _flatCells = new List<BuildingCell>();
        private readonly Vector4[] _frustumScratch = new Vector4[6];
        private readonly Vector4[] _shadowScratch = new Vector4[6];
        private readonly DeferredComputeBufferReleaser _releaser = new DeferredComputeBufferReleaser();

        private ComputeShader _cullCompute;
        private int _cellKernel = -1;
        private bool _computeAttempted;
        private bool _dirty;
        private int _generation;
        private bool _readbackPending;
        private AsyncGPUReadbackRequest _activeReadbackRequest;
        private int _readbackRequestId;

        private ComputeBuffer _cellsBuffer;
        private ComputeBuffer _visibilityOutBuffer;
        private GpuBuildingCell[] _cellsUploadCpu = Array.Empty<GpuBuildingCell>();
        private int _allocatedCellCap;

        internal int FlatCellCount => _flatCells.Count;
        internal int PendingRetiredBufferCount => _releaser.PendingCount;

        private bool CanUseGpuHiZ =>
            !Application.isBatchMode &&
            Application.isPlaying &&
            SystemInfo.supportsComputeShaders &&
            EnsureComputeLoaded();

        private bool EnsureComputeLoaded()
        {
            if (_computeAttempted) return _cullCompute != null && _cellKernel >= 0;
            _computeAttempted = true;
            _cullCompute = UnityEngine.Resources.Load<ComputeShader>("GpuInstanceCulling");
            if (_cullCompute != null)
            {
                _cellKernel = _cullCompute.FindKernel("CullBuildingCells");
            }
            return _cullCompute != null && _cellKernel >= 0;
        }

        /// <summary>
        /// Partitions all building renderers under <paramref name="buildingRoots"/> into 64m x 64m
        /// spatial cells and assigns them to <see cref="RenderCullingLayers.BuildingsLayer"/>.
        /// Computes world bounds from <see cref="MeshFilter.sharedMesh"/> transformed by
        /// <see cref="Transform.localToWorldMatrix"/> so inactive/disabled renderers never collapse to zero bounds.
        /// </summary>
        public ChunkCellGroup RegisterChunkBuildings(IReadOnlyList<Transform> buildingRoots)
        {
            if (buildingRoots == null || buildingRoots.Count == 0) return null;

            var cellMap = new Dictionary<(int, int), BuildingCell>(16);
            for (int r = 0; r < buildingRoots.Count; r++)
            {
                Transform root = buildingRoots[r];
                if (root == null) continue;

                var renderers = root.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer ren = renderers[i];
                    if (ren == null) continue;
                    ren.gameObject.layer = RenderCullingLayers.BuildingsLayer;

                    Bounds b = ComputeWorldBounds(ren);
                    int cx = Mathf.FloorToInt(b.center.x / CellSizeMeters);
                    int cz = Mathf.FloorToInt(b.center.z / CellSizeMeters);
                    var key = (cx, cz);

                    if (!cellMap.TryGetValue(key, out var cell))
                    {
                        cell = new BuildingCell { Bounds = b };
                        cellMap[key] = cell;
                    }
                    else
                    {
                        cell.Bounds.Encapsulate(b);
                    }

                    cell.Renderers.Add(new TrackedRenderer
                    {
                        Renderer = ren,
                        OriginalShadowMode = ren.shadowCastingMode
                    });
                }
            }

            if (cellMap.Count == 0) return null;

            var cells = new List<BuildingCell>(cellMap.Values);
            var group = new ChunkCellGroup(this, cells);
            _groups.Add(group);
            _dirty = true;
            return group;
        }

        private void UnregisterGroup(ChunkCellGroup group)
        {
            if (_groups.Remove(group))
            {
                _dirty = true;
            }
        }

        /// <summary>
        /// Evaluates 64m building-cluster visibility each frame: synchronous CPU 6-plane frustum +
        /// shadow classification (0 B GC) combined with non-blocking GPU Hi-Z occlusion readback
        /// using asymmetric hysteresis (<c>K = 2</c> consecutive occluded reads to hide; immediate
        /// recovery on frustum re-entry, parent chunk activation, or disocclusion guard).
        /// </summary>
        public void UpdateVisibility(CameraCullingContext ctx)
        {
            if (ctx == null || !ctx.IsValid) return;

            _releaser.DrainCompleted();

            if (_dirty)
            {
                RebuildFlatCells();
            }

            int total = _flatCells.Count;
            ctx.Telemetry.BuildingCellsTotal = total;
            if (total == 0)
            {
                ctx.Telemetry.BuildingCellsVisible = 0;
                return;
            }

            bool disoccluded = ctx.DisocclusionGuardActive || !ctx.HiZValid;
            float maxShadowRange = ctx.ShadowDistance + ctx.ShadowCasterExtrudeMeters;
            float maxShadowRangeSq = maxShadowRange * maxShadowRange;
            Vector3 camPos = ctx.CameraPosition;

            int vis = 0;
            for (int i = 0; i < total; i++)
            {
                var cell = _flatCells[i];
                if (!cell.ParentChunkActive)
                {
                    cell.ConsecutiveOccludedReads = 0;
                    cell.HiZOccluded = false;
                    ApplyCellState(cell, ChunkVisibilityState.Culled);
                    continue;
                }

                if (cell.ParentChunkState == ChunkVisibilityState.ShadowOnly)
                {
                    cell.ConsecutiveOccludedReads = 0;
                    cell.HiZOccluded = false;
                    ApplyCellState(cell, ChunkVisibilityState.ShadowOnly);
                    continue;
                }

                ChunkVisibilityState cpuState = ctx.ClassifyAabb(cell.Bounds.center, cell.Bounds.extents, pad: 1.5f);
                if (cpuState != ChunkVisibilityState.Visible)
                {
                    // Reset occlusion streak outside frustum so frustum re-entry is immediate.
                    cell.ConsecutiveOccludedReads = 0;
                    cell.HiZOccluded = false;
                    ApplyCellState(cell, cpuState);
                    continue;
                }

                if (disoccluded)
                {
                    // Immediate Hidden -> Visible recovery when disocclusion guard is active or Hi-Z is invalid.
                    cell.ConsecutiveOccludedReads = 0;
                    cell.HiZOccluded = false;
                    ApplyCellState(cell, ChunkVisibilityState.Visible);
                    vis++;
                    continue;
                }

                if (cell.HiZOccluded)
                {
                    ChunkVisibilityState occludedState = IsWithinShadowDistance(cell.Bounds, camPos, maxShadowRangeSq)
                        ? ChunkVisibilityState.ShadowOnly
                        : ChunkVisibilityState.Culled;
                    ApplyCellState(cell, occludedState);
                }
                else
                {
                    ApplyCellState(cell, ChunkVisibilityState.Visible);
                    vis++;
                }
            }

            ctx.Telemetry.BuildingCellsVisible = vis;

            bool useGpu = CanUseGpuHiZ && ctx.HiZValid && !ctx.DisocclusionGuardActive;
            if (!useGpu || _cellsBuffer == null || _visibilityOutBuffer == null || _readbackPending) return;

            GpuIndirectCullingUtility.BindCommonParams(
                _cullCompute,
                _cellKernel,
                ctx,
                _frustumScratch,
                _shadowScratch,
                total,
                cullPassMode: 0,
                enableHiZ: true,
                shadowDistanceOverride: maxShadowRange);

            _cullCompute.SetBuffer(_cellKernel, BuildingCellsId, _cellsBuffer);
            _cullCompute.SetBuffer(_cellKernel, CellVisibilityOutId, _visibilityOutBuffer);

            int threadGroups = (total + 63) / 64;
            _cullCompute.Dispatch(_cellKernel, threadGroups, 1, 1);

            _readbackPending = true;
            int reqId = ++_readbackRequestId;
            int expectedGen = _generation;
            _activeReadbackRequest = AsyncGPUReadback.Request(_visibilityOutBuffer, req =>
            {
                if (reqId == _readbackRequestId)
                {
                    _readbackPending = false;
                }
                if (req.hasError || _generation != expectedGen) return;

                var currentCtx = CameraCullingContext.Current;
                if (currentCtx == null || !currentCtx.IsValid || !currentCtx.HiZValid || currentCtx.DisocclusionGuardActive)
                    return;

                NativeArray<uint> flags = req.GetData<uint>();
                ApplyHiZOcclusionNative(flags, currentCtx);
            });
        }

        /// <summary>
        /// Batchmode-safe EditMode test seam for driving pure <c>IsHiZOccluded</c> (<c>1u</c>/<c>0u</c>)
        /// readbacks through the exact same asymmetric hysteresis state machine used at runtime.
        /// </summary>
        internal void ApplyHiZOcclusionReadbackForTests(uint[] occludedFlags, CameraCullingContext ctx)
        {
            if (ctx == null || !ctx.IsValid) return;

            if (_dirty)
            {
                RebuildFlatCells();
            }

            if (ctx.DisocclusionGuardActive || occludedFlags == null)
            {
                UpdateVisibility(ctx);
                return;
            }

            float maxShadowRange = ctx.ShadowDistance + ctx.ShadowCasterExtrudeMeters;
            float maxShadowRangeSq = maxShadowRange * maxShadowRange;
            int count = Mathf.Min(occludedFlags.Length, _flatCells.Count);
            int visCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (ProcessCellHiZFlag(_flatCells[i], occludedFlags[i] != 0u, ctx, maxShadowRangeSq))
                {
                    visCount++;
                }
            }

            ctx.Telemetry.BuildingCellsVisible = visCount;
        }

        private void ApplyHiZOcclusionNative(NativeArray<uint> occludedFlags, CameraCullingContext ctx)
        {
            float maxShadowRange = ctx.ShadowDistance + ctx.ShadowCasterExtrudeMeters;
            float maxShadowRangeSq = maxShadowRange * maxShadowRange;
            int count = Mathf.Min(occludedFlags.Length, _flatCells.Count);
            int visCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (ProcessCellHiZFlag(_flatCells[i], occludedFlags[i] != 0u, ctx, maxShadowRangeSq))
                {
                    visCount++;
                }
            }

            ctx.Telemetry.BuildingCellsVisible = visCount;
        }

        private static bool ProcessCellHiZFlag(
            BuildingCell cell,
            bool isOccluded,
            CameraCullingContext ctx,
            float maxShadowRangeSq)
        {
            if (!cell.ParentChunkActive)
            {
                cell.ConsecutiveOccludedReads = 0;
                cell.HiZOccluded = false;
                ApplyCellState(cell, ChunkVisibilityState.Culled);
                return false;
            }

            if (cell.ParentChunkState == ChunkVisibilityState.ShadowOnly)
            {
                cell.ConsecutiveOccludedReads = 0;
                cell.HiZOccluded = false;
                ApplyCellState(cell, ChunkVisibilityState.ShadowOnly);
                return false;
            }

            ChunkVisibilityState cpuState = ctx.ClassifyAabb(cell.Bounds.center, cell.Bounds.extents, pad: 1.5f);
            if (cpuState != ChunkVisibilityState.Visible)
            {
                cell.ConsecutiveOccludedReads = 0;
                cell.HiZOccluded = false;
                ApplyCellState(cell, cpuState);
                return false;
            }

            if (isOccluded)
            {
                cell.ConsecutiveOccludedReads++;
                if (cell.ConsecutiveOccludedReads >= OcclusionHysteresisFrames)
                {
                    cell.HiZOccluded = true;
                    ChunkVisibilityState occludedState = IsWithinShadowDistance(cell.Bounds, ctx.CameraPosition, maxShadowRangeSq)
                        ? ChunkVisibilityState.ShadowOnly
                        : ChunkVisibilityState.Culled;
                    ApplyCellState(cell, occludedState);
                    return false;
                }

                ApplyCellState(cell, ChunkVisibilityState.Visible);
                return true;
            }

            // Immediate Hidden -> Visible recovery when Hi-Z reports not occluded.
            cell.ConsecutiveOccludedReads = 0;
            cell.HiZOccluded = false;
            ApplyCellState(cell, ChunkVisibilityState.Visible);
            return true;
        }

        private void RebuildFlatCells()
        {
            _dirty = false;
            _generation++;
            _flatCells.Clear();

            for (int g = 0; g < _groups.Count; g++)
            {
                _flatCells.AddRange(_groups[g].Cells);
            }

            if (_flatCells.Count == 0 || !CanUseGpuHiZ) return;

            if (_cellsBuffer == null || _flatCells.Count > _allocatedCellCap)
            {
                if (_visibilityOutBuffer != null)
                {
                    _releaser.Retire(_visibilityOutBuffer, _readbackPending, _activeReadbackRequest);
                    _visibilityOutBuffer = null;
                    _readbackRequestId++;
                    _readbackPending = false;
                    _activeReadbackRequest = default;
                }

                _cellsBuffer?.Release();
                _cellsBuffer = null;

                _allocatedCellCap = Mathf.Max(512, Mathf.NextPowerOfTwo(_flatCells.Count));
                _cellsUploadCpu = new GpuBuildingCell[_allocatedCellCap];
                _cellsBuffer = new ComputeBuffer(_allocatedCellCap, Marshal.SizeOf<GpuBuildingCell>());
                _visibilityOutBuffer = new ComputeBuffer(_allocatedCellCap, sizeof(uint));
            }

            for (int i = 0; i < _flatCells.Count; i++)
            {
                Bounds b = _flatCells[i].Bounds;
                // Slightly pad cell AABB so conservative Hi-Z never clips edge roofs
                Vector3 ext = b.extents + new Vector3(1.0f, 1.0f, 1.0f);
                _cellsUploadCpu[i] = new GpuBuildingCell
                {
                    CenterAndPad = new Vector4(b.center.x, b.center.y, b.center.z, 0f),
                    ExtentsAndChunkIdx = new Vector4(ext.x, ext.y, ext.z, i)
                };
            }

            _cellsBuffer.SetData(_cellsUploadCpu, 0, 0, _flatCells.Count);
        }

        internal static Bounds ComputeWorldBounds(Renderer ren)
        {
            if (ren == null) return default;
            var mf = ren.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                return TransformBounds(mf.sharedMesh.bounds, ren.transform.localToWorldMatrix);
            }
            return ren.bounds;
        }

        private static Bounds TransformBounds(Bounds local, Matrix4x4 m)
        {
            Vector3 c = m.MultiplyPoint3x4(local.center);
            Vector3 e = local.extents;
            Vector3 ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
            Vector3 ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
            Vector3 az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
            return new Bounds(c, (ax + ay + az) * 2f);
        }

        private static bool IsWithinShadowDistance(Bounds bounds, Vector3 camPos, float maxShadowRangeSq)
        {
            float dx = Mathf.Max(0f, Mathf.Abs(bounds.center.x - camPos.x) - bounds.extents.x);
            float dy = Mathf.Max(0f, Mathf.Abs(bounds.center.y - camPos.y) - bounds.extents.y);
            float dz = Mathf.Max(0f, Mathf.Abs(bounds.center.z - camPos.z) - bounds.extents.z);
            return (dx * dx + dy * dy + dz * dz) <= maxShadowRangeSq;
        }

        private static void ApplyCellState(BuildingCell cell, ChunkVisibilityState state)
        {
            if (cell.AppliedState == state) return;
            cell.AppliedState = state;

            var list = cell.Renderers;
            for (int i = 0; i < list.Count; i++)
            {
                var tr = list[i];
                if (tr.Renderer == null) continue;

                switch (state)
                {
                    case ChunkVisibilityState.Culled:
                        tr.Renderer.enabled = false;
                        break;

                    case ChunkVisibilityState.ShadowOnly:
                        if (tr.OriginalShadowMode == ShadowCastingMode.Off)
                        {
                            tr.Renderer.enabled = false;
                        }
                        else
                        {
                            tr.Renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                            tr.Renderer.enabled = true;
                        }
                        break;

                    default: // Visible
                        tr.Renderer.shadowCastingMode = tr.OriginalShadowMode;
                        tr.Renderer.enabled = true;
                        break;
                }
            }
        }

        private void ReleaseGpuBuffers()
        {
            if (_visibilityOutBuffer != null)
            {
                _releaser.Retire(_visibilityOutBuffer, _readbackPending, _activeReadbackRequest);
                _visibilityOutBuffer = null;
            }
            _releaser.DisposeAll();

            _cellsBuffer?.Release();
            _cellsBuffer = null;
            _allocatedCellCap = 0;
        }

        public void ClearAll()
        {
            _groups.Clear();
            _flatCells.Clear();
            _dirty = false;
            _generation++;
            ReleaseGpuBuffers();
            _readbackPending = false;
            _activeReadbackRequest = default;
            _readbackRequestId++;
        }

        public void Dispose()
        {
            ClearAll();
        }
    }
}
