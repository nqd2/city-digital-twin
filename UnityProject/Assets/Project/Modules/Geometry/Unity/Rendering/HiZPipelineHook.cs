using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// Isolates URP <see cref="RenderPipelineManager"/> and <see cref="UniversalRendererData"/>
    /// interactions inside <c>Project.Geometry.Unity</c> so <c>Project.Bootstrap</c> remains free
    /// of direct URP assembly dependencies.
    /// </summary>
    public sealed class HiZPipelineHook : IDisposable
    {
        private readonly Camera _targetCamera;
        private readonly HiZDepthPyramidPass _hizPass;
        private bool _attached;
        private bool _disposed;

        public bool IsHiZReady => _hizPass != null && _hizPass.IsReady;

        public HiZPipelineHook(Camera targetCamera)
        {
            _targetCamera = targetCamera;
            _hizPass = new HiZDepthPyramidPass();
            if (_hizPass.IsReady)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                _attached = true;
            }
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (_disposed || camera == null || camera.cameraType != CameraType.Game) return;
            if (_targetCamera != null && camera != _targetCamera) return;
            if (!_hizPass.IsReady) return;

            var urpData = camera.GetUniversalAdditionalCameraData();
            if (urpData == null || urpData.scriptableRenderer == null) return;
            urpData.scriptableRenderer.EnqueuePass(_hizPass);
        }

        /// <summary>
        /// Toggles URP ScreenSpaceAmbientOcclusion half-res downsampling at runtime
        /// (half-res in Balanced default for 1440p throughput; full-res in Ultra F6).
        /// </summary>
        public static void SetSsaoDownsample(bool downsample)
        {
            var urpAsset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urpAsset == null) return;

            var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var listField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", flags);
            if (!(listField?.GetValue(urpAsset) is ScriptableRendererData[] dataList)) return;

            for (int i = 0; i < dataList.Length; i++)
            {
                var rd = dataList[i];
                if (rd == null || rd.rendererFeatures == null) continue;
                for (int f = 0; f < rd.rendererFeatures.Count; f++)
                {
                    var feat = rd.rendererFeatures[f];
                    if (feat == null || feat.GetType().Name != "ScreenSpaceAmbientOcclusion") continue;

                    var settingsField = feat.GetType().GetField("m_Settings", flags);
                    object settings = settingsField?.GetValue(feat);
                    if (settings == null) continue;

                    var dsField = settings.GetType().GetField("Downsample", flags);
                    if (dsField != null && dsField.FieldType == typeof(bool))
                    {
                        dsField.SetValue(settings, downsample);
                        settingsField.SetValue(feat, settings);
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_attached)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                _attached = false;
            }
            _hizPass?.Dispose();
        }
    }
}
