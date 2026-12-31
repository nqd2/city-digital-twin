using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Project.Foundation.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// Owns grow-only GPU <see cref="ComputeBuffer"/> allocations, CPU staging upload arrays,
    /// indirect argument resets, and token-fenced deferred buffer retirement for
    /// <see cref="GpuIndirectPropRegistry"/>.
    /// </summary>
    internal sealed class GpuIndirectBufferSet : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct GpuTransformData
        {
            public Matrix4x4 LocalToWorld;
            public Matrix4x4 WorldToLocal;
        }

        private static readonly int PropTransformsId = Shader.PropertyToID("_GpuPropTransforms");

        private readonly DeferredComputeBufferReleaser _releaser = new DeferredComputeBufferReleaser();

        private ComputeBuffer _instancesBuffer;
        private ComputeBuffer _transformsBuffer;
        private ComputeBuffer _mainVisibleBuffer;
        private ComputeBuffer _shadowVisibleBuffer;
        private ComputeBuffer _mainArgsBuffer;
        private ComputeBuffer _shadowArgsBuffer;
        private ComputeBuffer _bucketOffsetsBuffer;
        private ComputeBuffer _bucketCapsBuffer;

        private GpuCullInstance[] _cullUploadCpu = Array.Empty<GpuCullInstance>();
        private GpuTransformData[] _transformUploadCpu = Array.Empty<GpuTransformData>();
        private uint[] _offsetsUploadCpu = Array.Empty<uint>();
        private uint[] _capsUploadCpu = Array.Empty<uint>();
        private uint[] _initialArgsCpu = Array.Empty<uint>();

        private int _allocatedInstanceCap;
        private int _allocatedBucketCap;
        private int _uploadedInstanceCount;
        private int _uploadedBucketCount;

        public ComputeBuffer InstancesBuffer => _instancesBuffer;
        public ComputeBuffer MainVisibleBuffer => _mainVisibleBuffer;
        public ComputeBuffer ShadowVisibleBuffer => _shadowVisibleBuffer;
        public ComputeBuffer MainArgsBuffer => _mainArgsBuffer;
        public ComputeBuffer ShadowArgsBuffer => _shadowArgsBuffer;

        public int AllocatedInstanceCap => _allocatedInstanceCap;
        public int AllocatedBucketCap => _allocatedBucketCap;
        public int UploadedInstanceCount => _uploadedInstanceCount;
        public int UploadedBucketCount => _uploadedBucketCount;
        public int PendingRetiredCount => _releaser.PendingCount;

        public void DrainRetiredBuffers()
        {
            _releaser.DrainCompleted();
        }

        public void ResetUploadedCounts()
        {
            _uploadedInstanceCount = 0;
            _uploadedBucketCount = 0;
        }

        /// <summary>
        /// Uploads the committed bucket layout and instance payloads to GPU buffers, growing capacities
        /// dynamically (including &gt;64 buckets) and retiring any replaced <see cref="MainArgsBuffer"/>
        /// safely behind <paramref name="activeReadbackRequest"/>.
        /// Returns <c>true</c> if <see cref="MainArgsBuffer"/> was reallocated and the previous buffer retired.
        /// </summary>
        public bool UploadSnapshot(
            IReadOnlyList<GpuIndirectPropRegistry.RenderBucket> buckets,
            IReadOnlyDictionary<int, List<GpuIndirectPropRegistry.RegisteredInstance>> groups,
            int totalInstances,
            bool hasPendingReadback,
            AsyncGPUReadbackRequest activeReadbackRequest)
        {
            _releaser.DrainCompleted();

            int bucketCount = buckets != null ? buckets.Count : 0;
            if (totalInstances <= 0 || bucketCount == 0)
            {
                ResetUploadedCounts();
                return false;
            }

            bool needInstanceRealloc = _instancesBuffer == null || totalInstances > _allocatedInstanceCap;
            bool needBucketRealloc = _mainArgsBuffer == null || bucketCount > _allocatedBucketCap;
            bool mainArgsReallocated = false;

            if (needInstanceRealloc)
            {
                _instancesBuffer?.Release();
                _transformsBuffer?.Release();
                _mainVisibleBuffer?.Release();
                _shadowVisibleBuffer?.Release();

                _allocatedInstanceCap = Mathf.Max(4096, Mathf.NextPowerOfTwo(totalInstances));
                _cullUploadCpu = new GpuCullInstance[_allocatedInstanceCap];
                _transformUploadCpu = new GpuTransformData[_allocatedInstanceCap];

                _instancesBuffer = new ComputeBuffer(_allocatedInstanceCap, GpuCullInstance.StrideBytes);
                _transformsBuffer = new ComputeBuffer(_allocatedInstanceCap, Marshal.SizeOf<GpuTransformData>());
                _mainVisibleBuffer = new ComputeBuffer(_allocatedInstanceCap, sizeof(uint));
                _shadowVisibleBuffer = new ComputeBuffer(_allocatedInstanceCap, sizeof(uint));
            }

            if (needBucketRealloc)
            {
                if (_mainArgsBuffer != null)
                {
                    _releaser.Retire(_mainArgsBuffer, hasPendingReadback, activeReadbackRequest);
                    _mainArgsBuffer = null;
                    mainArgsReallocated = true;
                }

                _shadowArgsBuffer?.Release();
                _bucketOffsetsBuffer?.Release();
                _bucketCapsBuffer?.Release();

                _allocatedBucketCap = Mathf.Max(64, Mathf.NextPowerOfTwo(bucketCount));
                _offsetsUploadCpu = new uint[_allocatedBucketCap];
                _capsUploadCpu = new uint[_allocatedBucketCap];
                _initialArgsCpu = new uint[_allocatedBucketCap * 5];

                _mainArgsBuffer = new ComputeBuffer(_allocatedBucketCap * 5, sizeof(uint), ComputeBufferType.IndirectArguments);
                _shadowArgsBuffer = new ComputeBuffer(_allocatedBucketCap * 5, sizeof(uint), ComputeBufferType.IndirectArguments);
                _bucketOffsetsBuffer = new ComputeBuffer(_allocatedBucketCap, sizeof(uint));
                _bucketCapsBuffer = new ComputeBuffer(_allocatedBucketCap, sizeof(uint));
            }

            for (int b = 0; b < bucketCount; b++)
            {
                var bucket = buckets[b];
                _offsetsUploadCpu[b] = (uint)bucket.Offset;
                _capsUploadCpu[b] = (uint)bucket.Capacity;

                int baseArg = b * 5;
                if (bucket.Mesh != null && bucket.Capacity > 0)
                {
                    _initialArgsCpu[baseArg + 0] = bucket.Mesh.GetIndexCount(bucket.SubmeshIndex);
                    _initialArgsCpu[baseArg + 1] = 0u;
                    _initialArgsCpu[baseArg + 2] = bucket.Mesh.GetIndexStart(bucket.SubmeshIndex);
                    _initialArgsCpu[baseArg + 3] = bucket.Mesh.GetBaseVertex(bucket.SubmeshIndex);
                    _initialArgsCpu[baseArg + 4] = 0u;
                }
                else
                {
                    _initialArgsCpu[baseArg + 0] = 0u;
                    _initialArgsCpu[baseArg + 1] = 0u;
                    _initialArgsCpu[baseArg + 2] = 0u;
                    _initialArgsCpu[baseArg + 3] = 0u;
                    _initialArgsCpu[baseArg + 4] = 0u;
                }
            }

            int writeIdx = 0;
            foreach (var kv in groups)
            {
                var list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (item.Mesh == null || item.Material == null) continue;
                    var cull = item.Cull;
                    cull.PayloadIndex = (uint)writeIdx;
                    _cullUploadCpu[writeIdx] = cull;
                    _transformUploadCpu[writeIdx] = item.Transform;
                    writeIdx++;
                }
            }

            int uploadCount = writeIdx;
            if (uploadCount <= 0)
            {
                ResetUploadedCounts();
                return mainArgsReallocated;
            }

            _instancesBuffer.SetData(_cullUploadCpu, 0, 0, uploadCount);
            _transformsBuffer.SetData(_transformUploadCpu, 0, 0, uploadCount);
            _bucketOffsetsBuffer.SetData(_offsetsUploadCpu, 0, 0, bucketCount);
            _bucketCapsBuffer.SetData(_capsUploadCpu, 0, 0, bucketCount);
            _mainArgsBuffer.SetData(_initialArgsCpu, 0, 0, bucketCount * 5);
            _shadowArgsBuffer.SetData(_initialArgsCpu, 0, 0, bucketCount * 5);

            for (int b = 0; b < bucketCount; b++)
            {
                var bucket = buckets[b];
                bucket.MainBlock.Clear();
                bucket.MainBlock.SetBuffer(PropTransformsId, _transformsBuffer);
                bucket.MainBlock.SetBuffer(GpuIndirectCullingUtility.ShaderVisibleIndicesId, _mainVisibleBuffer);
                bucket.MainBlock.SetInteger(GpuIndirectCullingUtility.ShaderVisibleOffsetId, bucket.Offset);

                bucket.ShadowBlock.Clear();
                bucket.ShadowBlock.SetBuffer(PropTransformsId, _transformsBuffer);
                bucket.ShadowBlock.SetBuffer(GpuIndirectCullingUtility.ShaderVisibleIndicesId, _shadowVisibleBuffer);
                bucket.ShadowBlock.SetInteger(GpuIndirectCullingUtility.ShaderVisibleOffsetId, bucket.Offset);
            }

            _uploadedInstanceCount = uploadCount;
            _uploadedBucketCount = bucketCount;
            return mainArgsReallocated;
        }

        public void ResetIndirectArgsForFrame()
        {
            if (_mainArgsBuffer == null || _shadowArgsBuffer == null || _uploadedBucketCount <= 0) return;

            int argUintCount = _uploadedBucketCount * 5;
            _mainArgsBuffer.SetData(_initialArgsCpu, 0, 0, argUintCount);
            _shadowArgsBuffer.SetData(_initialArgsCpu, 0, 0, argUintCount);
        }

        public void BindBuffersForCull(ComputeShader compute, int kernel)
        {
            compute.SetBuffer(kernel, GpuIndirectCullingUtility.InstancesId, _instancesBuffer);
            compute.SetBuffer(kernel, GpuIndirectCullingUtility.BucketOffsetsId, _bucketOffsetsBuffer);
            compute.SetBuffer(kernel, GpuIndirectCullingUtility.BucketCapacitiesId, _bucketCapsBuffer);
        }

        public void ReleaseAll(bool hasPendingReadback, AsyncGPUReadbackRequest activeReadbackRequest)
        {
            if (_mainArgsBuffer != null)
            {
                _releaser.Retire(_mainArgsBuffer, hasPendingReadback, activeReadbackRequest);
                _mainArgsBuffer = null;
            }

            _releaser.DisposeAll();

            _instancesBuffer?.Release();
            _instancesBuffer = null;
            _transformsBuffer?.Release();
            _transformsBuffer = null;
            _mainVisibleBuffer?.Release();
            _mainVisibleBuffer = null;
            _shadowVisibleBuffer?.Release();
            _shadowVisibleBuffer = null;
            _shadowArgsBuffer?.Release();
            _shadowArgsBuffer = null;
            _bucketOffsetsBuffer?.Release();
            _bucketOffsetsBuffer = null;
            _bucketCapsBuffer?.Release();
            _bucketCapsBuffer = null;

            _allocatedInstanceCap = 0;
            _allocatedBucketCap = 0;
            ResetUploadedCounts();
        }

        public void Dispose()
        {
            ReleaseAll(hasPendingReadback: false, default);
        }
    }
}
