using System;
using System.Runtime.InteropServices;
using Project.Foundation.Rendering;
using Project.Traffic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// GPU compute frustum + conservative Hi-Z culling, indirect argument/visibility buffers,
    /// deferred token-fenced buffer retirement, async telemetry readback, and
    /// <see cref="Graphics.DrawMeshInstancedIndirect"/> dispatch for dynamic traffic vehicles.
    /// </summary>
    internal sealed class VehicleGpuIndirectPipeline : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct GpuVehicleData
        {
            public Matrix4x4 LocalToWorld;
            public Matrix4x4 WorldToLocal;
            public Vector4 BaseColor;
            public Vector4 RiderColor;
            public Vector4 HelmetColor;
        }

        private const float MaxVehicleShadowDistance = 130f;
        private const float HiZDynamicExtentPadXZ = 0.6f;

        private static readonly Bounds InfiniteWorldBounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
        private static readonly int VehicleDataBufId = Shader.PropertyToID("_GpuVehicleData");

        private readonly int _meshTypeCount;
        private readonly uint[] _initialArgs;
        private readonly uint[] _bucketOffsets;
        private readonly uint[] _bucketCaps;
        private readonly Vector4[] _frustumScratch = new Vector4[6];
        private readonly Vector4[] _shadowScratch = new Vector4[6];
        private readonly MaterialPropertyBlock[] _mainBlocks;
        private readonly MaterialPropertyBlock[] _shadowBlocks;
        private readonly DeferredComputeBufferReleaser _bufferReleaser = new DeferredComputeBufferReleaser();
        private readonly Action<AsyncGPUReadbackRequest> _onReadbackComplete;

        private ComputeShader _cullCompute;
        private int _cullKernel = -1;
        private bool _computeChecked;
        private int _capacity;
        private GpuCullInstance[] _cullCpu = Array.Empty<GpuCullInstance>();
        private GpuVehicleData[] _dataCpu = Array.Empty<GpuVehicleData>();

        private ComputeBuffer _cullBuffer;
        private ComputeBuffer _dataBuffer;
        private ComputeBuffer _mainVisBuffer;
        private ComputeBuffer _shadowVisBuffer;
        private ComputeBuffer _mainArgsBuffer;
        private ComputeBuffer _shadowArgsBuffer;
        private ComputeBuffer _offsetsBuffer;
        private ComputeBuffer _capsBuffer;

        private AsyncGPUReadbackRequest _activeReadbackRequest;
        private bool _readbackPending;
        private int _bufferGeneration;
        private int _pendingReadbackGeneration;
        private int _readbackFrame;
        private int _lastVisibleVehicles;
        private bool _isDisposed;

        public int LastVisibleVehicles => _lastVisibleVehicles;

        public VehicleGpuIndirectPipeline(int meshTypeCount)
        {
            _meshTypeCount = meshTypeCount;
            _initialArgs = new uint[meshTypeCount * 5];
            _bucketOffsets = new uint[meshTypeCount];
            _bucketCaps = new uint[meshTypeCount];
            _mainBlocks = new MaterialPropertyBlock[meshTypeCount];
            _shadowBlocks = new MaterialPropertyBlock[meshTypeCount];
            for (int m = 0; m < meshTypeCount; m++)
            {
                _mainBlocks[m] = new MaterialPropertyBlock();
                _shadowBlocks[m] = new MaterialPropertyBlock();
            }

            _onReadbackComplete = OnReadbackComplete;
        }

        public bool CanUse(CameraCullingContext ctx, Material vehicleMaterial)
        {
            if (_isDisposed || ctx == null || !ctx.IsValid || Application.isBatchMode || !Application.isPlaying || !SystemInfo.supportsComputeShaders)
                return false;
            if (vehicleMaterial == null || vehicleMaterial.shader == null ||
                !string.Equals(vehicleMaterial.shader.name, "Traffic/VehicleInstanced", StringComparison.Ordinal))
                return false;

            if (!_computeChecked)
            {
                _computeChecked = true;
                _cullCompute = Resources.Load<ComputeShader>("GpuInstanceCulling");
                if (_cullCompute != null) _cullKernel = _cullCompute.FindKernel("CullIndirectInstances");
            }

            return _cullCompute != null && _cullKernel >= 0;
        }

        public void EnsureCapacity(int capacity)
        {
            _bufferReleaser.DrainCompleted();

            int targetCap = Mathf.Max(512, capacity);
            if (_capacity >= targetCap && _cullBuffer != null) return;

            RetireBuffers();
            _capacity = targetCap;
            _cullCpu = new GpuCullInstance[_capacity];
            _dataCpu = new GpuVehicleData[_capacity];

            _cullBuffer = new ComputeBuffer(_capacity, GpuCullInstance.StrideBytes);
            _dataBuffer = new ComputeBuffer(_capacity, Marshal.SizeOf<GpuVehicleData>());
            _mainVisBuffer = new ComputeBuffer(_capacity * _meshTypeCount, sizeof(uint));
            _shadowVisBuffer = new ComputeBuffer(_capacity * _meshTypeCount, sizeof(uint));
            _mainArgsBuffer = new ComputeBuffer(_meshTypeCount * 5, sizeof(uint), ComputeBufferType.IndirectArguments);
            _shadowArgsBuffer = new ComputeBuffer(_meshTypeCount * 5, sizeof(uint), ComputeBufferType.IndirectArguments);
            _offsetsBuffer = new ComputeBuffer(_meshTypeCount, sizeof(uint));
            _capsBuffer = new ComputeBuffer(_meshTypeCount, sizeof(uint));

            for (int m = 0; m < _meshTypeCount; m++)
            {
                _bucketOffsets[m] = (uint)(m * _capacity);
                _bucketCaps[m] = (uint)_capacity;

                _mainBlocks[m].Clear();
                _mainBlocks[m].SetBuffer(VehicleDataBufId, _dataBuffer);
                _mainBlocks[m].SetBuffer(GpuIndirectCullingUtility.ShaderVisibleIndicesId, _mainVisBuffer);
                // The shader indexes a StructuredBuffer with a uint. SetInt stores a float.
                _mainBlocks[m].SetInteger(GpuIndirectCullingUtility.ShaderVisibleOffsetId, m * _capacity);

                _shadowBlocks[m].Clear();
                _shadowBlocks[m].SetBuffer(VehicleDataBufId, _dataBuffer);
                _shadowBlocks[m].SetBuffer(GpuIndirectCullingUtility.ShaderVisibleIndicesId, _shadowVisBuffer);
                _shadowBlocks[m].SetInteger(GpuIndirectCullingUtility.ShaderVisibleOffsetId, m * _capacity);
            }

            _offsetsBuffer.SetData(_bucketOffsets);
            _capsBuffer.SetData(_bucketCaps);
        }

        public void WriteInstance(
            int slot,
            VehicleType type,
            int meshIndex,
            Vector3 worldPos,
            in Matrix4x4 localToWorld,
            in Vector4 baseColor,
            in Vector4 riderColor,
            in Vector4 helmetColor,
            bool padForHiZ)
        {
            float maxDist = type == VehicleType.Motorbike ? 460f : 650f;
            Vector3 extents = ResolveVehicleHalfExtents(type);
            float centerY = worldPos.y + extents.y;
            if (padForHiZ)
            {
                extents.x += HiZDynamicExtentPadXZ;
                extents.z += HiZDynamicExtentPadXZ;
            }

            _cullCpu[slot] = new GpuCullInstance
            {
                CenterAndMaxDist = new Vector4(worldPos.x, centerY, worldPos.z, maxDist),
                ExtentsAndType = new Vector4(extents.x, extents.y, extents.z, meshIndex),
                PayloadIndex = (uint)slot,
                Flags = 1u
            };
            _dataCpu[slot] = new GpuVehicleData
            {
                LocalToWorld = localToWorld,
                WorldToLocal = localToWorld.inverse,
                BaseColor = baseColor,
                RiderColor = riderColor,
                HelmetColor = helmetColor
            };
        }

        public void DispatchAndDraw(
            int activeCount,
            CameraCullingContext ctx,
            Mesh[] vehicleMeshes,
            Mesh fallbackBoxMesh,
            Material vehicleMaterial,
            UnityEngine.Camera targetCamera)
        {
            _bufferReleaser.DrainCompleted();

            if (activeCount <= 0)
            {
                _lastVisibleVehicles = 0;
                return;
            }

            for (int m = 0; m < _meshTypeCount; m++)
            {
                Mesh mesh = vehicleMeshes[m] ?? fallbackBoxMesh;
                int b = m * 5;
                _initialArgs[b + 0] = mesh != null ? mesh.GetIndexCount(0) : 0u;
                _initialArgs[b + 1] = 0u;
                _initialArgs[b + 2] = mesh != null ? mesh.GetIndexStart(0) : 0u;
                _initialArgs[b + 3] = mesh != null ? mesh.GetBaseVertex(0) : 0u;
                _initialArgs[b + 4] = 0u;
            }

            _cullBuffer.SetData(_cullCpu, 0, 0, activeCount);
            _dataBuffer.SetData(_dataCpu, 0, 0, activeCount);
            _mainArgsBuffer.SetData(_initialArgs);
            _shadowArgsBuffer.SetData(_initialArgs);

            GpuIndirectCullingUtility.BindCommonParams(
                _cullCompute,
                _cullKernel,
                ctx,
                _frustumScratch,
                _shadowScratch,
                activeCount,
                cullPassMode: 0,
                enableHiZ: true,
                shadowDistanceOverride: Mathf.Min(ctx.ShadowDistance, MaxVehicleShadowDistance));

            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.InstancesId, _cullBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.BucketOffsetsId, _offsetsBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.BucketCapacitiesId, _capsBuffer);

            int groups = (activeCount + 63) / 64;

            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.VisibleIndicesId, _mainVisBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.IndirectArgsId, _mainArgsBuffer);
            _cullCompute.Dispatch(_cullKernel, groups, 1, 1);

            _cullCompute.SetInt(GpuIndirectCullingUtility.CullPassModeId, 1);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.VisibleIndicesId, _shadowVisBuffer);
            _cullCompute.SetBuffer(_cullKernel, GpuIndirectCullingUtility.IndirectArgsId, _shadowArgsBuffer);
            _cullCompute.Dispatch(_cullKernel, groups, 1, 1);

            UnityEngine.Camera drawCamera = targetCamera ?? ctx.CulledCamera;

            for (int m = 0; m < _meshTypeCount; m++)
            {
                Mesh mesh = vehicleMeshes[m] ?? fallbackBoxMesh;
                if (mesh == null) continue;
                int offsetBytes = m * 5 * sizeof(uint);

                Graphics.DrawMeshInstancedIndirect(
                    mesh, 0, vehicleMaterial, InfiniteWorldBounds,
                    _mainArgsBuffer, offsetBytes, _mainBlocks[m],
                    ShadowCastingMode.Off, receiveShadows: true, layer: 0, camera: drawCamera);

                Graphics.DrawMeshInstancedIndirect(
                    mesh, 0, vehicleMaterial, InfiniteWorldBounds,
                    _shadowArgsBuffer, offsetBytes, _shadowBlocks[m],
                    ShadowCastingMode.ShadowsOnly, receiveShadows: false, layer: 0, camera: drawCamera);
            }

            if (!_readbackPending && (++_readbackFrame % 4 == 0))
            {
                _readbackPending = true;
                _pendingReadbackGeneration = _bufferGeneration;
                _activeReadbackRequest = AsyncGPUReadback.Request(_mainArgsBuffer, _onReadbackComplete);
            }
        }

        private void OnReadbackComplete(AsyncGPUReadbackRequest req)
        {
            _readbackPending = false;
            if (req.hasError || _isDisposed || _pendingReadbackGeneration != _bufferGeneration) return;

            var data = req.GetData<uint>();
            int vis = 0;
            for (int m = 0; m < _meshTypeCount && m * 5 + 1 < data.Length; m++)
            {
                vis += (int)data[m * 5 + 1];
            }
            _lastVisibleVehicles = vis;
        }

        private static Vector3 ResolveVehicleHalfExtents(VehicleType type)
        {
            switch (type)
            {
                case VehicleType.Motorbike: return new Vector3(1.1f, 0.9f, 1.1f);
                case VehicleType.Car: return new Vector3(2.4f, 0.95f, 2.4f);
                case VehicleType.Truck: return new Vector3(3.4f, 1.45f, 3.4f);
                case VehicleType.Bus: return new Vector3(5.6f, 1.75f, 5.6f);
                default: return new Vector3(2.2f, 1.0f, 2.2f);
            }
        }

        private void RetireBuffers()
        {
            bool hasPendingReadback = _readbackPending && _pendingReadbackGeneration == _bufferGeneration;
            _bufferReleaser.Retire(
                _mainArgsBuffer,
                hasPendingReadback: hasPendingReadback,
                pendingReadback: _activeReadbackRequest);
            if (hasPendingReadback)
            {
                _activeReadbackRequest = default;
            }
            _mainArgsBuffer = null;
            _bufferGeneration++;

            _cullBuffer?.Release(); _cullBuffer = null;
            _dataBuffer?.Release(); _dataBuffer = null;
            _mainVisBuffer?.Release(); _mainVisBuffer = null;
            _shadowVisBuffer?.Release(); _shadowVisBuffer = null;
            _shadowArgsBuffer?.Release(); _shadowArgsBuffer = null;
            _offsetsBuffer?.Release(); _offsetsBuffer = null;
            _capsBuffer?.Release(); _capsBuffer = null;
            _capacity = 0;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            RetireBuffers();
            _bufferReleaser.DisposeAll();
            _readbackPending = false;
            _activeReadbackRequest = default;
            _lastVisibleVehicles = 0;
        }
    }
}
