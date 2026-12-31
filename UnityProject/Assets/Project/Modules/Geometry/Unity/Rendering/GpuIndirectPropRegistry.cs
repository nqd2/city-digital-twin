using System;
using System.Collections.Generic;
using Project.Foundation.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// GPU-driven indirect renderer for static chunk-owned street dressing props (trees, poles,
    /// umbrella stalls, tea-stall clutter, trash bins, planters, signs, parked scooters).
    /// Replaces thousands of individual GameObjects/MeshRenderers with unified GPU buffers culled
    /// every frame by <c>GpuInstanceCulling.compute</c> (6-plane frustum + conservative Hi-Z occlusion +
    /// distance &amp; shadow-frustum cutoff) and drawn via <see cref="Graphics.DrawMeshInstancedIndirect"/>.
    /// </summary>
    public sealed class GpuIndirectPropRegistry : IDisposable
    {
        internal sealed class RenderBucket
        {
            public int BucketIndex;
            public Mesh Mesh;
            public int SubmeshIndex;
            public Material Material;
            public int Layer;
            public bool CastShadows;
            public int Capacity;
            public int Offset;
            public MaterialPropertyBlock MainBlock;
            public MaterialPropertyBlock ShadowBlock;
        }

        internal struct RegisteredInstance
        {
            public Mesh Mesh;
            public int SubmeshIndex;
            public Material Material;
            public int Layer;
            public bool CastShadows;
            public int ResolvedBucketIndex;
            public GpuCullInstance Cull;
            public GpuIndirectBufferSet.GpuTransformData Transform;
        }

        public sealed class ChunkPropRegistration : IDisposable
        {
            private readonly GpuIndirectPropRegistry _registry;
            private readonly int _groupId;
            private bool _disposed;

            internal ChunkPropRegistration(GpuIndirectPropRegistry registry, int groupId)
            {
                _registry = registry;
                _groupId = groupId;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _registry?.UnregisterGroup(_groupId);
            }
        }

        public static GpuIndirectPropRegistry Current { get; } = new GpuIndirectPropRegistry();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            Current.ClearAll();
        }

        private readonly GpuIndirectPrefabInspector _prefabInspector = new GpuIndirectPrefabInspector();
        private readonly GpuIndirectBufferSet _bufferSet = new GpuIndirectBufferSet();
        private readonly Dictionary<(int meshId, int submesh, int matId, int layer, bool shadow), RenderBucket> _bucketLookup =
            new Dictionary<(int, int, int, int, bool), RenderBucket>();
        private readonly List<RenderBucket> _buckets = new List<RenderBucket>();
        private readonly Dictionary<int, List<RegisteredInstance>> _groups = new Dictionary<int, List<RegisteredInstance>>();
        private readonly Dictionary<int, List<RegisteredInstance>> _pendingGroups = new Dictionary<int, List<RegisteredInstance>>();
        private readonly Vector4[] _frustumScratch = new Vector4[6];
        private readonly Vector4[] _shadowScratch = new Vector4[6];

        private ComputeShader _cullCompute;
        private int _cullKernel = -1;
        private bool _computeAttempted;
        private int _nextGroupId = 1;
        private bool _dirty;
        private int _totalInstances;
        private int _lastVisibleCount;
        private bool _readbackPending;
        private AsyncGPUReadbackRequest _activeReadbackRequest;
        private int _readbackRequestId;
        private int _readbackGeneration;
        private int _readbackFrameCounter;

        public bool IsRuntimeEnabled =>
            !Application.isBatchMode &&
            Application.isPlaying &&
            SystemInfo.supportsComputeShaders &&
            EnsureComputeLoaded();

        public int TotalInstanceCount => _totalInstances;
        public int LastVisibleCount => _lastVisibleCount;

        internal int LiveBucketCount => _buckets.Count;
        internal int UploadedBucketCount => _bufferSet.UploadedBucketCount;
        internal int UploadedInstanceCount => _bufferSet.UploadedInstanceCount;
        internal int PendingGroupCount => _pendingGroups.Count;
        internal int CommittedGroupCount => _groups.Count;
        internal int PendingRetiredBufferCount => _bufferSet.PendingRetiredCount;
        internal bool IsDirty => _dirty;

        private bool EnsureComputeLoaded()
        {
            if (_computeAttempted) return _cullCompute != null && _cullKernel >= 0;
            _computeAttempted = true;
            _cullCompute = UnityEngine.Resources.Load<ComputeShader>("GpuInstanceCulling");
            if (_cullCompute != null)
            {
                _cullKernel = _cullCompute.FindKernel("CullIndirectInstances");
            }
            return _cullCompute != null && _cullKernel >= 0;
        }

        public bool CanRenderPrefabIndirect(GameObject prefab)
        {
            if (prefab == null || !IsRuntimeEnabled) return false;
            return _prefabInspector.GetOrInspect(prefab).Supported;
        }

        public int BeginChunkGroup()
        {
            int id = _nextGroupId++;
            _pendingGroups[id] = new List<RegisteredInstance>(32);
            return id;
        }

        public bool TryAddPrefabInstance(
            int groupId,
            GameObject prefab,
            Matrix4x4 worldMatrix,
            float maxDistance,
            int layer,
            bool castShadows)
        {
            if (!_pendingGroups.TryGetValue(groupId, out var list) || prefab == null) return false;
            var tpl = _prefabInspector.GetOrInspect(prefab);
            if (!tpl.Supported || tpl.Parts.Count == 0) return false;

            // Defer live bucket creation to RebuildGpuBuffers() so staging never mutates _buckets.
            for (int i = 0; i < tpl.Parts.Count; i++)
            {
                var part = tpl.Parts[i];
                Matrix4x4 l2w = worldMatrix * part.LocalMatrix;
                Matrix4x4 w2l = l2w.inverse;
                Bounds wb = GpuIndirectPrefabInspector.TransformBounds(part.LocalBounds, l2w);

                list.Add(new RegisteredInstance
                {
                    Mesh = part.Mesh,
                    SubmeshIndex = part.SubmeshIndex,
                    Material = part.Material,
                    Layer = layer,
                    CastShadows = castShadows,
                    ResolvedBucketIndex = -1,
                    Cull = new GpuCullInstance
                    {
                        CenterAndMaxDist = new Vector4(wb.center.x, wb.center.y, wb.center.z, maxDistance),
                        ExtentsAndType = new Vector4(wb.extents.x, wb.extents.y, wb.extents.z, 0f),
                        PayloadIndex = 0u,
                        Flags = castShadows ? 1u : 0u
                    },
                    Transform = new GpuIndirectBufferSet.GpuTransformData
                    {
                        LocalToWorld = l2w,
                        WorldToLocal = w2l
                    }
                });
            }

            // Do NOT mark _dirty per-slice; wait until CommitChunkGroup() so buffers upload once per chunk.
            return true;
        }

        /// <summary>
        /// Batchmode-safe staging test seam that stages a synthetic mesh/material instance without
        /// requiring runtime GPU compute availability or shader tags.
        /// </summary>
        internal bool TryAddSyntheticInstanceForTests(
            int groupId,
            Mesh mesh,
            int submeshIndex,
            Material material,
            Matrix4x4 worldMatrix,
            float maxDistance,
            int layer,
            bool castShadows)
        {
            if (!_pendingGroups.TryGetValue(groupId, out var list) || mesh == null || material == null)
                return false;

            Bounds wb = GpuIndirectPrefabInspector.TransformBounds(mesh.bounds, worldMatrix);
            list.Add(new RegisteredInstance
            {
                Mesh = mesh,
                SubmeshIndex = submeshIndex,
                Material = material,
                Layer = layer,
                CastShadows = castShadows,
                ResolvedBucketIndex = -1,
                Cull = new GpuCullInstance
                {
                    CenterAndMaxDist = new Vector4(wb.center.x, wb.center.y, wb.center.z, maxDistance),
                    ExtentsAndType = new Vector4(wb.extents.x, wb.extents.y, wb.extents.z, 0f),
                    PayloadIndex = 0u,
                    Flags = castShadows ? 1u : 0u
                },
                Transform = new GpuIndirectBufferSet.GpuTransformData
                {
                    LocalToWorld = worldMatrix,
                    WorldToLocal = worldMatrix.inverse
                }
            });
            return true;
        }

        public ChunkPropRegistration CommitChunkGroup(int groupId)
        {
            if (!_pendingGroups.TryGetValue(groupId, out var list))
                return null;
            _pendingGroups.Remove(groupId);
            if (list.Count == 0) return null;

            _groups[groupId] = list;
            _dirty = true;
            return new ChunkPropRegistration(this, groupId);
        }

        internal void UnregisterGroup(int groupId)
        {
            _pendingGroups.Remove(groupId);
            if (_groups.Remove(groupId))
            {
                _dirty = true;
            }
        }

        /// <summary>
        /// Batchmode-safe CPU staging &amp; bucket-planning test seam matching the exact bucket resolution
        /// and offset/capacity plan performed by <see cref="RebuildGpuBuffers"/> without allocating GPU buffers.
        /// </summary>
        internal int RebuildStagingPlanForTests(out int bucketCount, out int totalInstances)
        {
            _dirty = false;
            _readbackGeneration++;
            RebuildBucketPlan(out bucketCount, out totalInstances);
            _totalInstances = totalInstances;
            if (totalInstances == 0)
            {
                _bufferSet.ResetUploadedCounts();
            }
            return totalInstances;
        }

        internal void GetBucketLayoutForTests(int bucketIndex, out int offset, out int capacity)
        {
            var bucket = _buckets[bucketIndex];
            offset = bucket.Offset;
            capacity = bucket.Capacity;
        }

        public void RenderAll(CameraCullingContext ctx, bool ultraPreset, Camera targetCamera = null)
        {
            if (!IsRuntimeEnabled || ctx == null || !ctx.IsValid) return;

            _bufferSet.DrainRetiredBuffers();

            // Decouple buffer rebuilds from async HUD telemetry readbacks; retired buffers stay alive until readback completes.
            if (_dirty)
            {
                RebuildGpuBuffers();
            }

            int uploadedInstances = _bufferSet.UploadedInstanceCount;
            int uploadedBuckets = _bufferSet.UploadedBucketCount;

            ctx.Telemetry.PropsTotal = uploadedInstances;
            ctx.Telemetry.GpuIndirectActive = true;

            if (uploadedInstances == 0 || uploadedBuckets == 0 || _bufferSet.InstancesBuffer == null)
            {
                _lastVisibleCount = 0;
                ctx.Telemetry.PropsVisible = 0;
                return;
            }

            // Reset indirect instance counts to 0 (keeps indexCount/startIndex/baseVertex intact)
            _bufferSet.ResetIndirectArgsForFrame();

            float shadowCap = ultraPreset
                ? Mathf.Min(ctx.ShadowDistance, 150f)
                : Mathf.Min(ctx.ShadowDistance, 100f);

            GpuIndirectCullingUtility.BindCommonParams(
                _cullCompute,
                _cullKernel,
                ctx,
                _frustumScratch,
                _shadowScratch,
                uploadedInstances,
                cullPassMode: 0,
                enableHiZ: true,
                shadowDistanceOverride: shadowCap);

            _bufferSet.BindBuffersForCull(_cullCompute, _cullKernel);

            int groups = (uploadedInstances + 63) / 64;

            // Pass 0: Camera Main Pass (6-plane Frustum + Conservative Hi-Z + Distance)
            _cullCompute.SetInt(GpuIndirectCullingUtility.CullPassModeId, 0);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.VisibleIndicesId, _bufferSet.MainVisibleBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.IndirectArgsId, _bufferSet.MainArgsBuffer);
            _cullCompute.Dispatch(_cullKernel, groups, 1, 1);

            // Pass 1: Directional Shadow Pass (Sun-extruded Shadow Frustum + ShadowDistance)
            _cullCompute.SetInt(GpuIndirectCullingUtility.CullPassModeId, 1);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.VisibleIndicesId, _bufferSet.ShadowVisibleBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.IndirectArgsId, _bufferSet.ShadowArgsBuffer);
            _cullCompute.Dispatch(_cullKernel, groups, 1, 1);

            Camera drawCamera = targetCamera ?? ctx.CulledCamera;
            // Center indirect draw bounds on the active camera and draw on DefaultLayer:
            // GPU compute already enforces per-prop maxDistance/frustum/Hi-Z culling, whereas passing
            // bucket.Layer with a world-origin Bounds gets CPU-culled by Camera.layerCullDistances when far from (0,0,0).
            var drawBounds = new Bounds(ctx.CameraPosition, new Vector3(1200f, 400f, 1200f));

            // Issue Indirect Draw Calls (1 per unique mesh/submesh/material bucket — 0 CPU instance loop)
            for (int b = 0; b < uploadedBuckets; b++)
            {
                var bucket = _buckets[b];
                if (bucket.Capacity <= 0 || bucket.Mesh == null || bucket.Material == null) continue;

                int argsOffsetBytes = b * 5 * sizeof(uint);
                Graphics.DrawMeshInstancedIndirect(
                    bucket.Mesh,
                    bucket.SubmeshIndex,
                    bucket.Material,
                    drawBounds,
                    _bufferSet.MainArgsBuffer,
                    argsOffsetBytes,
                    bucket.MainBlock,
                    ShadowCastingMode.Off,
                    receiveShadows: true,
                    layer: RenderCullingLayers.DefaultLayer,
                    camera: drawCamera);

                if (bucket.CastShadows)
                {
                    Graphics.DrawMeshInstancedIndirect(
                        bucket.Mesh,
                        bucket.SubmeshIndex,
                        bucket.Material,
                        drawBounds,
                        _bufferSet.ShadowArgsBuffer,
                        argsOffsetBytes,
                        bucket.ShadowBlock,
                        ShadowCastingMode.ShadowsOnly,
                        receiveShadows: false,
                        layer: RenderCullingLayers.DefaultLayer,
                        camera: drawCamera);
                }
            }

            // Periodic zero-stall AsyncGPUReadback of visible prop count for HUD telemetry
            if (!_readbackPending && (++_readbackFrameCounter % 6 == 0))
            {
                _readbackPending = true;
                int reqId = ++_readbackRequestId;
                int expectedGen = _readbackGeneration;
                int expectedBucketCount = uploadedBuckets;
                _activeReadbackRequest = AsyncGPUReadback.Request(_bufferSet.MainArgsBuffer, req =>
                {
                    if (reqId == _readbackRequestId)
                    {
                        _readbackPending = false;
                    }
                    if (req.hasError || _readbackGeneration != expectedGen) return;

                    var data = req.GetData<uint>();
                    int vis = 0;
                    for (int i = 0; i < expectedBucketCount && i * 5 + 1 < data.Length; i++)
                    {
                        vis += (int)data[i * 5 + 1];
                    }
                    _lastVisibleCount = vis;
                });
            }

            ctx.Telemetry.PropsVisible = _lastVisibleCount;
        }

        private void RebuildGpuBuffers()
        {
            _dirty = false;
            _readbackGeneration++;

            RebuildBucketPlan(out int bucketCount, out int total);
            _totalInstances = total;

            if (total == 0 || bucketCount == 0)
            {
                _bufferSet.ResetUploadedCounts();
                _lastVisibleCount = 0;
                return;
            }

            bool retiredOldMainArgs = _bufferSet.UploadSnapshot(
                _buckets,
                _groups,
                total,
                _readbackPending,
                _activeReadbackRequest);

            if (retiredOldMainArgs)
            {
                // The previous main args buffer is now fenced inside DeferredComputeBufferReleaser.
                _readbackRequestId++;
                _readbackPending = false;
                _activeReadbackRequest = default;
            }
        }

        private void RebuildBucketPlan(out int bucketCount, out int totalInstances)
        {
            for (int b = 0; b < _buckets.Count; b++)
            {
                _buckets[b].Capacity = 0;
                _buckets[b].Offset = 0;
            }

            int total = 0;
            foreach (var kv in _groups)
            {
                var list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (item.Mesh == null || item.Material == null) continue;

                    RenderBucket bucket = GetOrCreateLiveBucket(
                        item.Mesh,
                        item.SubmeshIndex,
                        item.Material,
                        item.Layer,
                        item.CastShadows);

                    item.ResolvedBucketIndex = bucket.BucketIndex;
                    item.Cull.ExtentsAndType.w = bucket.BucketIndex;
                    list[i] = item;

                    bucket.Capacity++;
                    total++;
                }
            }

            bucketCount = _buckets.Count;
            totalInstances = total;
            if (total == 0 || bucketCount == 0) return;

            int runningOffset = 0;
            for (int b = 0; b < bucketCount; b++)
            {
                var bucket = _buckets[b];
                bucket.Offset = runningOffset;
                runningOffset += bucket.Capacity;
            }
        }

        private RenderBucket GetOrCreateLiveBucket(Mesh mesh, int submeshIndex, Material mat, int layer, bool castShadows)
        {
            var key = (mesh.GetInstanceID(), submeshIndex, mat.GetInstanceID(), layer, castShadows);
            if (_bucketLookup.TryGetValue(key, out var existing)) return existing;

            var bucket = new RenderBucket
            {
                BucketIndex = _buckets.Count,
                Mesh = mesh,
                SubmeshIndex = submeshIndex,
                Material = mat,
                Layer = layer,
                CastShadows = castShadows,
                MainBlock = new MaterialPropertyBlock(),
                ShadowBlock = new MaterialPropertyBlock()
            };
            _buckets.Add(bucket);
            _bucketLookup[key] = bucket;
            return bucket;
        }

        public void ClearAll()
        {
            _groups.Clear();
            _pendingGroups.Clear();
            _buckets.Clear();
            _bucketLookup.Clear();
            _prefabInspector.Clear();

            _bufferSet.ReleaseAll(_readbackPending, _activeReadbackRequest);

            _totalInstances = 0;
            _lastVisibleCount = 0;
            _dirty = false;
            _readbackPending = false;
            _activeReadbackRequest = default;
            _readbackRequestId++;
            _readbackGeneration++;
        }

        public void Dispose()
        {
            ClearAll();
        }
    }
}
