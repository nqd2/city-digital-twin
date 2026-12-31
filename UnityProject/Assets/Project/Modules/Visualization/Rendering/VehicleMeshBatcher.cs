using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Zero-GC CPU fallback <see cref="Graphics.DrawMeshInstanced"/> batcher and per-slot
    /// motorbike cornering lean/yaw tracker.
    /// </summary>
    internal sealed class VehicleMeshBatcher
    {
        private const int MaxBatchSize = 1023;
        internal const float MotorbikeStopSpeedThreshold = 0.65f;
        private const float MotorbikeMaxLeanDeg = 15.0f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int RiderColorId = Shader.PropertyToID("_RiderColor");
        private static readonly int HelmetColorId = Shader.PropertyToID("_HelmetColor");

        private readonly int _meshTypeCount;
        private readonly Matrix4x4[][] _matrixBatches;
        private readonly Vector4[][] _baseColorBatches;
        private readonly Vector4[][] _riderColorBatches;
        private readonly Vector4[][] _helmetColorBatches;
        private readonly int[] _batchCounts;
        private readonly MaterialPropertyBlock _propBlock = new MaterialPropertyBlock();

        // Preallocated per-slot lean tracking for smooth zero-GC motorbike cornering roll.
        private float[] _prevYaw = Array.Empty<float>();
        private float[] _smoothLeanDeg = Array.Empty<float>();
        private uint[] _prevTripIds = Array.Empty<uint>();
        private float _lastRenderTime = -1f;
        private float _frameDt = 0.016f;
        private float _leanBlend = 0.15f;

        public VehicleMeshBatcher(int meshTypeCount)
        {
            _meshTypeCount = meshTypeCount;
            _matrixBatches = new Matrix4x4[meshTypeCount][];
            _baseColorBatches = new Vector4[meshTypeCount][];
            _riderColorBatches = new Vector4[meshTypeCount][];
            _helmetColorBatches = new Vector4[meshTypeCount][];
            _batchCounts = new int[meshTypeCount];

            for (int m = 0; m < meshTypeCount; m++)
            {
                _matrixBatches[m] = new Matrix4x4[MaxBatchSize];
                _baseColorBatches[m] = new Vector4[MaxBatchSize];
                _riderColorBatches[m] = new Vector4[MaxBatchSize];
                _helmetColorBatches[m] = new Vector4[MaxBatchSize];
            }
        }

        public void BeginFrame(int capacity, float unscaledTime)
        {
            Array.Clear(_batchCounts, 0, _meshTypeCount);

            if (_prevYaw.Length < capacity)
            {
                _prevYaw = new float[capacity];
                _smoothLeanDeg = new float[capacity];
                _prevTripIds = new uint[capacity];
            }

            _frameDt = _lastRenderTime >= 0f ? Mathf.Clamp(unscaledTime - _lastRenderTime, 0.001f, 0.1f) : 0.016f;
            _lastRenderTime = unscaledTime;
            _leanBlend = 1f - Mathf.Exp(-10f * _frameDt);
        }

        public void ApplyMotorbikeLean(int slot, uint tripId, float speed, ref Matrix4x4 mat)
        {
            float yaw = Mathf.Atan2(mat.m02, mat.m22);
            if (_prevTripIds[slot] != tripId)
            {
                _prevTripIds[slot] = tripId;
                _prevYaw[slot] = yaw;
                _smoothLeanDeg[slot] = 0f;
            }
            else
            {
                float dYaw = Mathf.DeltaAngle(_prevYaw[slot] * Mathf.Rad2Deg, yaw * Mathf.Rad2Deg);
                _prevYaw[slot] = yaw;
                float yawRateDeg = dYaw / _frameDt;
                float speedFactor = Mathf.Clamp01((speed - MotorbikeStopSpeedThreshold) / 4.5f);
                float targetLean = Mathf.Clamp(-yawRateDeg * 0.28f * speedFactor, -MotorbikeMaxLeanDeg, MotorbikeMaxLeanDeg);
                _smoothLeanDeg[slot] = Mathf.Lerp(_smoothLeanDeg[slot], targetLean, _leanBlend);
            }

            if (Mathf.Abs(_smoothLeanDeg[slot]) > 0.15f)
            {
                mat = mat * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, _smoothLeanDeg[slot]));
            }
        }

        public void AddInstance(
            int meshIndex,
            in Matrix4x4 mat,
            in Vector4 baseColor,
            in Vector4 riderColor,
            in Vector4 helmetColor,
            Mesh[] vehicleMeshes,
            Mesh fallbackBoxMesh,
            Material vehicleMaterial,
            UnityEngine.Camera targetCamera)
        {
            int count = _batchCounts[meshIndex];
            _matrixBatches[meshIndex][count] = mat;
            _baseColorBatches[meshIndex][count] = baseColor;
            _riderColorBatches[meshIndex][count] = riderColor;
            _helmetColorBatches[meshIndex][count] = helmetColor;

            if (++_batchCounts[meshIndex] == MaxBatchSize)
            {
                FlushBatch(meshIndex, vehicleMeshes, fallbackBoxMesh, vehicleMaterial, targetCamera);
            }
        }

        public void FlushAll(
            Mesh[] vehicleMeshes,
            Mesh fallbackBoxMesh,
            Material vehicleMaterial,
            UnityEngine.Camera targetCamera)
        {
            for (int m = 0; m < _meshTypeCount; m++)
            {
                if (_batchCounts[m] > 0)
                {
                    FlushBatch(m, vehicleMeshes, fallbackBoxMesh, vehicleMaterial, targetCamera);
                }
            }
        }

        private void FlushBatch(
            int meshIndex,
            Mesh[] vehicleMeshes,
            Mesh fallbackBoxMesh,
            Material vehicleMaterial,
            UnityEngine.Camera targetCamera)
        {
            int count = _batchCounts[meshIndex];
            Mesh mesh = vehicleMeshes[meshIndex] ?? fallbackBoxMesh;
            if (mesh != null && vehicleMaterial != null && count > 0)
            {
                _propBlock.Clear();
                _propBlock.SetVectorArray(BaseColorId, _baseColorBatches[meshIndex]);
                _propBlock.SetVectorArray(RiderColorId, _riderColorBatches[meshIndex]);
                _propBlock.SetVectorArray(HelmetColorId, _helmetColorBatches[meshIndex]);

                Graphics.DrawMeshInstanced(
                    mesh,
                    0,
                    vehicleMaterial,
                    _matrixBatches[meshIndex],
                    count,
                    _propBlock,
                    ShadowCastingMode.On,
                    true,
                    layer: 0,
                    camera: targetCamera);
            }

            _batchCounts[meshIndex] = 0;
        }
    }
}
