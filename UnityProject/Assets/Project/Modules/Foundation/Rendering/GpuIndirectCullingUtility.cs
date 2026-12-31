using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Foundation.Rendering
{
    /// <summary>
    /// Shared 48-byte GPU culling instance descriptor matching <c>GpuInstanceCulling.compute</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuCullInstance
    {
        public const int StrideBytes = 48;

        public Vector4 CenterAndMaxDist;
        public Vector4 ExtentsAndType;
        public uint PayloadIndex;
        public uint Flags;
        public uint Pad0;
        public uint Pad1;
    }

    /// <summary>
    /// Shared shader property IDs, fallback Hi-Z depth texture lifecycle, and common compute-parameter
    /// binding for GPU indirect culling pipelines across Geometry.Unity and Visualization.
    /// </summary>
    public static class GpuIndirectCullingUtility
    {
        public static readonly int InstancesId = Shader.PropertyToID("_Instances");
        public static readonly int VisibleIndicesId = Shader.PropertyToID("_VisibleIndices");
        public static readonly int IndirectArgsId = Shader.PropertyToID("_IndirectArgs");
        public static readonly int BucketOffsetsId = Shader.PropertyToID("_BucketOffsets");
        public static readonly int BucketCapacitiesId = Shader.PropertyToID("_BucketCapacities");
        public static readonly int FrustumPlanesId = Shader.PropertyToID("_FrustumPlanes");
        public static readonly int ShadowPlanesId = Shader.PropertyToID("_ShadowPlanes");
        public static readonly int PrevViewProjId = Shader.PropertyToID("_PrevViewProj");
        public static readonly int CameraPosAndShadowDistId = Shader.PropertyToID("_CameraPosAndShadowDist");
        public static readonly int HiZParamsId = Shader.PropertyToID("_HiZParams");
        public static readonly int HiZTexId = Shader.PropertyToID("_HiZTex");
        public static readonly int ItemCountId = Shader.PropertyToID("_ItemCount");
        public static readonly int CullPassModeId = Shader.PropertyToID("_CullPassMode");
        public static readonly int ShaderVisibleIndicesId = Shader.PropertyToID("_GpuVisibleIndices");
        public static readonly int ShaderVisibleOffsetId = Shader.PropertyToID("_GpuVisibleOffset");

        private static Texture2D _fallbackDepthTex;

        public static Texture2D GetFallbackDepthTex()
        {
            if (_fallbackDepthTex != null) return _fallbackDepthTex;

            _fallbackDepthTex = new Texture2D(1, 1, TextureFormat.RFloat, mipChain: false, linear: true)
            {
                name = "GpuCull_FallbackDepth",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            float farDepth = SystemInfo.usesReversedZBuffer ? 0f : 1f;
            _fallbackDepthTex.SetPixel(0, 0, new Color(farDepth, 0f, 0f, 1f));
            _fallbackDepthTex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return _fallbackDepthTex;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void DisposeFallbackDepthTex()
        {
            if (_fallbackDepthTex == null) return;

            if (Application.isPlaying)
                Object.Destroy(_fallbackDepthTex);
            else
                Object.DestroyImmediate(_fallbackDepthTex);

            _fallbackDepthTex = null;
        }

        public static void BindCommonParams(
            ComputeShader shader,
            int kernel,
            CameraCullingContext ctx,
            Vector4[] frustumScratch,
            Vector4[] shadowScratch,
            int itemCount,
            int cullPassMode,
            bool enableHiZ,
            float shadowDistanceOverride = -1f)
        {
            if (shader == null || ctx == null) return;

            ctx.CopyPlanes(frustumScratch);
            ctx.CopyShadowRelaxedPlanes(shadowScratch);

            shader.SetVectorArray(FrustumPlanesId, frustumScratch);
            shader.SetVectorArray(ShadowPlanesId, shadowScratch);
            shader.SetMatrix(PrevViewProjId, ctx.HiZViewProj);

            float shadowDist = shadowDistanceOverride >= 0f ? shadowDistanceOverride : ctx.ShadowDistance;
            Vector3 camPos = ctx.CameraPosition;
            shader.SetVector(CameraPosAndShadowDistId, new Vector4(camPos.x, camPos.y, camPos.z, shadowDist));

            bool useHiZ = enableHiZ && ctx.HiZValid && !ctx.DisocclusionGuardActive;
            shader.SetVector(HiZParamsId, new Vector4(
                Mathf.Max(1, ctx.HiZWidth),
                Mathf.Max(1, ctx.HiZHeight),
                Mathf.Max(1, ctx.HiZMipCount),
                useHiZ ? 1f : 0f));

            Texture hizTex = ctx.HiZTexture != null ? ctx.HiZTexture : GetFallbackDepthTex();
            shader.SetTexture(kernel, HiZTexId, hizTex);

            shader.SetInt(ItemCountId, itemCount);
            shader.SetInt(CullPassModeId, cullPassMode);
        }
    }

    /// <summary>
    /// Token-fenced deferred releaser that holds retired <see cref="ComputeBuffer"/> instances until
    /// their associated <see cref="AsyncGPUReadbackRequest"/> completes, preventing GPU use-after-free.
    /// </summary>
    public sealed class DeferredComputeBufferReleaser
    {
        private struct PendingRelease
        {
            public ComputeBuffer Buffer;
            public AsyncGPUReadbackRequest Request;
        }

        private readonly List<PendingRelease> _pending = new List<PendingRelease>(8);

        public int PendingCount => _pending.Count;

        public void Retire(ComputeBuffer buffer, bool hasPendingReadback, AsyncGPUReadbackRequest pendingReadback)
        {
            if (buffer == null) return;

            if (!hasPendingReadback || pendingReadback.done || pendingReadback.hasError)
            {
                buffer.Release();
                return;
            }

            _pending.Add(new PendingRelease
            {
                Buffer = buffer,
                Request = pendingReadback
            });
        }

        public void DrainCompleted()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                PendingRelease entry = _pending[i];
                if (entry.Buffer == null || entry.Request.done || entry.Request.hasError)
                {
                    entry.Buffer?.Release();
                    int last = _pending.Count - 1;
                    _pending[i] = _pending[last];
                    _pending.RemoveAt(last);
                }
            }
        }

        public void DisposeAll()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                PendingRelease entry = _pending[i];
                if (!entry.Request.done && !entry.Request.hasError)
                {
                    try
                    {
                        entry.Request.WaitForCompletion();
                    }
                    catch
                    {
                        // Ignore invalid or cancelled requests during shutdown.
                    }
                }
                entry.Buffer?.Release();
            }
            _pending.Clear();
        }
    }
}
