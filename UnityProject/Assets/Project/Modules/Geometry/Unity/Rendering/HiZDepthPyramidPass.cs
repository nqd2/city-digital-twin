using System;
using Project.Foundation.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// URP ScriptableRenderPass building a conservative power-of-2 Hierarchical-Z (Hi-Z) depth pyramid
    /// from <c>_CameraDepthTexture</c> right after opaques render, publishing it to
    /// <see cref="CameraCullingContext.Current"/> for GPU occlusion culling.
    /// </summary>
    public sealed class HiZDepthPyramidPass : ScriptableRenderPass, IDisposable
    {
        private const int HiZWidth = 512;
        private const int HiZHeight = 256;
        private const int HiZMipCount = 9;

        private static readonly int CameraDepthTexId = Shader.PropertyToID("_CameraDepthTex");
        private static readonly int SrcMipId = Shader.PropertyToID("_SrcMip");
        private static readonly int DstMipId = Shader.PropertyToID("_DstMip");
        private static readonly int SrcSizeId = Shader.PropertyToID("_SrcSize");
        private static readonly int DstSizeId = Shader.PropertyToID("_DstSize");
        private static readonly int CameraDepthTextureGlobalId = Shader.PropertyToID("_CameraDepthTexture");

        private readonly ComputeShader _hizCompute;
        private readonly int _copyKernel;
        private readonly int _downsampleKernel;
        private RenderTexture _hizPyramid;
        private RenderTexture _mipSrcScratch;
        private bool _disposed;

        public bool IsReady => !_disposed && _hizCompute != null && _copyKernel >= 0 && _downsampleKernel >= 0 && SystemInfo.supportsComputeShaders;

        public HiZDepthPyramidPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            if (!SystemInfo.supportsComputeShaders) return;

            _hizCompute = UnityEngine.Resources.Load<ComputeShader>("HiZDepthPyramid");
            if (_hizCompute == null) return;

            _copyKernel = _hizCompute.FindKernel("CopyDepthToMip0");
            _downsampleKernel = _hizCompute.FindKernel("DownsampleMip");
        }

        private void EnsurePyramid()
        {
            if (_hizPyramid != null && _mipSrcScratch != null) return;
            var desc = new RenderTextureDescriptor(HiZWidth, HiZHeight, RenderTextureFormat.RFloat, 0)
            {
                useMipMap = true,
                autoGenerateMips = false,
                enableRandomWrite = true,
                msaaSamples = 1,
                sRGB = false
            };
            _hizPyramid = new RenderTexture(desc)
            {
                name = "Gpu_HiZ_Pyramid",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _hizPyramid.Create();

            var scratchDesc = new RenderTextureDescriptor(HiZWidth, HiZHeight, RenderTextureFormat.RFloat, 0)
            {
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = false,
                msaaSamples = 1,
                sRGB = false
            };
            _mipSrcScratch = new RenderTexture(scratchDesc)
            {
                name = "Gpu_HiZ_MipScratch",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _mipSrcScratch.Create();
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            if (!IsReady) return;
            if (renderingData.cameraData.cameraType != CameraType.Game) return;

            if (CameraCullingContext.Current.IsFrozen && CameraCullingContext.Current.HiZValid)
                return;

            Texture depthTex = Shader.GetGlobalTexture(CameraDepthTextureGlobalId);
            if (depthTex == null || depthTex.width <= 0 || depthTex.height <= 0) return;

            ComputeActiveDepthDimensions(ref renderingData.cameraData, depthTex, out int srcWidth, out int srcHeight);

            EnsurePyramid();

            CommandBuffer cmd = CommandBufferPool.Get("HiZDepthPyramid");
            try
            {
                cmd.SetComputeTextureParam(_hizCompute, _copyKernel, CameraDepthTexId, depthTex);
                cmd.SetComputeTextureParam(_hizCompute, _copyKernel, DstMipId, _hizPyramid, 0);
                cmd.SetComputeIntParams(_hizCompute, SrcSizeId, srcWidth, srcHeight);
                cmd.SetComputeIntParams(_hizCompute, DstSizeId, HiZWidth, HiZHeight);
                cmd.DispatchCompute(_hizCompute, _copyKernel, (HiZWidth + 7) / 8, (HiZHeight + 7) / 8, 1);

                int srcW = HiZWidth;
                int srcH = HiZHeight;
                for (int mip = 1; mip < HiZMipCount; mip++)
                {
                    int dstW = Mathf.Max(1, srcW >> 1);
                    int dstH = Mathf.Max(1, srcH >> 1);

                    cmd.CopyTexture(_hizPyramid, 0, mip - 1, 0, 0, srcW, srcH, _mipSrcScratch, 0, 0, 0, 0);
                    cmd.SetComputeTextureParam(_hizCompute, _downsampleKernel, SrcMipId, _mipSrcScratch);
                    cmd.SetComputeTextureParam(_hizCompute, _downsampleKernel, DstMipId, _hizPyramid, mip);
                    cmd.SetComputeIntParams(_hizCompute, SrcSizeId, srcW, srcH);
                    cmd.SetComputeIntParams(_hizCompute, DstSizeId, dstW, dstH);
                    cmd.DispatchCompute(_hizCompute, _downsampleKernel, (dstW + 7) / 8, (dstH + 7) / 8, 1);

                    srcW = dstW;
                    srcH = dstH;
                }

                context.ExecuteCommandBuffer(cmd);
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }

            Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(renderingData.cameraData.GetProjectionMatrix(), true);
            Matrix4x4 hizViewProj = gpuProj * renderingData.cameraData.GetViewMatrix();
            Transform camTransform = renderingData.cameraData.camera != null
                ? renderingData.cameraData.camera.transform
                : null;
            Vector3 camPos = camTransform != null ? camTransform.position : Vector3.zero;
            Vector3 camFwd = camTransform != null ? camTransform.forward : Vector3.forward;

            CameraCullingContext.Current.PublishHiZ(
                _hizPyramid,
                HiZWidth,
                HiZHeight,
                HiZMipCount,
                hizViewProj,
                camPos,
                camFwd);
        }

        private static void ComputeActiveDepthDimensions(
            ref CameraData cameraData,
            Texture depthTex,
            out int srcWidth,
            out int srcHeight)
        {
            RenderTextureDescriptor targetDesc = cameraData.cameraTargetDescriptor;
            int activeWidth = targetDesc.width > 0 ? targetDesc.width : depthTex.width;
            int activeHeight = targetDesc.height > 0 ? targetDesc.height : depthTex.height;

            RTHandle depthHandle = cameraData.renderer != null
                ? cameraData.renderer.cameraDepthTargetHandle
                : null;
            if (depthHandle != null && depthHandle.useScaling)
            {
                Vector4 rtScale = depthHandle.rtHandleProperties.rtHandleScale;
                if (rtScale.x > 0f && rtScale.x <= 1f)
                {
                    activeWidth = Mathf.Min(activeWidth, Mathf.RoundToInt(depthTex.width * rtScale.x));
                }
                if (rtScale.y > 0f && rtScale.y <= 1f)
                {
                    activeHeight = Mathf.Min(activeHeight, Mathf.RoundToInt(depthTex.height * rtScale.y));
                }
            }
            else if (depthTex is RenderTexture depthRt && depthRt.useDynamicScale)
            {
                float sx = ScalableBufferManager.widthScaleFactor;
                float sy = ScalableBufferManager.heightScaleFactor;
                if (sx > 0f && sx <= 1f)
                {
                    activeWidth = Mathf.RoundToInt(activeWidth * sx);
                }
                if (sy > 0f && sy <= 1f)
                {
                    activeHeight = Mathf.RoundToInt(activeHeight * sy);
                }
            }

            srcWidth = Mathf.Clamp(activeWidth, 1, depthTex.width);
            srcHeight = Mathf.Clamp(activeHeight, 1, depthTex.height);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ReferenceEquals(CameraCullingContext.Current.HiZTexture, _hizPyramid) ||
                CameraCullingContext.Current.HiZTexture == null)
            {
                CameraCullingContext.Current.ClearHiZ();
            }
            if (_hizPyramid != null)
            {
                _hizPyramid.Release();
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(_hizPyramid);
                else
                    UnityEngine.Object.DestroyImmediate(_hizPyramid);
                _hizPyramid = null;
            }
            if (_mipSrcScratch != null)
            {
                _mipSrcScratch.Release();
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(_mipSrcScratch);
                else
                    UnityEngine.Object.DestroyImmediate(_mipSrcScratch);
                _mipSrcScratch = null;
            }
        }
    }
}
