using System;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Configures URP 14 soft realistic rendering pipeline (4096px 4-cascade soft shadows,
    /// PostProcessData wiring, SSAO renderer feature, HDR ACES) in the Unity Editor.
    /// </summary>
    public static class HanoiUrpPipelineConfigurator
    {
        [InitializeOnLoadMethod]
        private static void OnEditorLoad()
        {
            EditorApplication.delayCall += () =>
            {
                if (!Application.isBatchMode)
                {
                    EnsureUrpPipelineActive();
                    HanoiMaterialAssetBuilder.RefreshMaterialsForColorSpace();
                }
            };
        }

        [MenuItem("OSM2Unity/Hanoi Building Library/Enable URP Pipeline", false, 49)]
        public static void EnsureUrpPipelineActive()
        {
            HanoiMaterialAssetBuilder.EnsureDirectories();
            string rendererPath = $"{HanoiAssetPaths.RenderingDir}/HanoiURPRenderer.asset";
            string urpPath = $"{HanoiAssetPaths.RenderingDir}/HanoiURPAsset.asset";

            var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(rendererPath);
            if (rendererData == null)
            {
                rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                rendererData.name = "HanoiURPRenderer";
                AssetDatabase.CreateAsset(rendererData, rendererPath);
            }

            var urpAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(urpPath);
            if (urpAsset == null)
            {
                urpAsset = UniversalRenderPipelineAsset.Create(rendererData);
                urpAsset.name = "HanoiURPAsset";
                AssetDatabase.CreateAsset(urpAsset, urpPath);
            }

            bool dirty = ConfigureUrpSoftRealisticPipeline(urpAsset, rendererData);

            if (GraphicsSettings.defaultRenderPipeline != urpAsset)
            {
                GraphicsSettings.defaultRenderPipeline = urpAsset;
                dirty = true;
            }

            int origQuality = QualitySettings.GetQualityLevel();
            int qCount = QualitySettings.names.Length;
            for (int q = 0; q < qCount; q++)
            {
                QualitySettings.SetQualityLevel(q, false);
                if (QualitySettings.renderPipeline != urpAsset)
                {
                    QualitySettings.renderPipeline = urpAsset;
                    dirty = true;
                }
            }
            QualitySettings.SetQualityLevel(origQuality, false);

            if (dirty)
            {
                AssetDatabase.SaveAssets();
            }
        }

        public static bool ConfigureUrpSoftRealisticPipeline(UniversalRenderPipelineAsset urpAsset, UniversalRendererData rendererData)
        {
            bool changed = false;

            if (urpAsset != null)
            {
                var so = new SerializedObject(urpAsset);
                changed |= SetBoolProp(so, "m_SupportsHDR", true);
                changed |= SetBoolProp(so, "m_MainLightShadowsSupported", true);
                changed |= SetBoolProp(so, "m_SoftShadowsSupported", true);
                changed |= SetIntProp(so, "m_SoftShadowQuality", 2);
                changed |= SetIntProp(so, "m_MainLightShadowmapResolution", 4096);
                changed |= SetIntProp(so, "m_ShadowCascadeCount", 4);
                changed |= SetFloatProp(so, "m_ShadowDistance", HanoiLightingConfig.ShadowDistance);
                changed |= SetFloatProp(so, "m_CascadeBorder", 0.25f);
                changed |= SetFloatProp(so, "m_ShadowDepthBias", 1.0f);
                changed |= SetFloatProp(so, "m_ShadowNormalBias", 1.2f);
                changed |= SetIntProp(so, "m_MSAA", 4);
                changed |= SetIntProp(so, "m_ColorGradingMode", (int)ColorGradingMode.HighDynamicRange);
                changed |= SetIntProp(so, "m_ColorGradingLutSize", 32);

                var c4Prop = so.FindProperty("m_Cascade4Split");
                Vector3 targetSplits = new Vector3(14f, 45f, 120f) / HanoiLightingConfig.ShadowDistance;
                if (c4Prop != null && (c4Prop.vector3Value - targetSplits).sqrMagnitude > 1e-5f)
                {
                    c4Prop.vector3Value = targetSplits;
                    changed = true;
                }

                if (changed)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(urpAsset);
                }
            }

            if (rendererData != null)
            {
                bool rendererDirty = false;
                if (rendererData.postProcessData == null)
                {
                    var ppData = AssetDatabase.LoadAssetAtPath<PostProcessData>(
                        "Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
                    if (ppData != null)
                    {
                        rendererData.postProcessData = ppData;
                        rendererDirty = true;
                    }
                }

                rendererDirty |= EnsureSsaoRendererFeature(rendererData);

                if (rendererDirty)
                {
                    rendererData.SetDirty();
                    EditorUtility.SetDirty(rendererData);
                    changed = true;
                }
            }

            return changed;
        }

        private static bool EnsureSsaoRendererFeature(UniversalRendererData rendererData)
        {
            Type ssaoType = typeof(UniversalRendererData).Assembly.GetType(
                "UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion");
            if (ssaoType == null) return false;

            ScriptableRendererFeature existing = null;
            if (rendererData.rendererFeatures != null)
            {
                foreach (var f in rendererData.rendererFeatures)
                {
                    if (f != null && f.GetType() == ssaoType)
                    {
                        existing = f;
                        break;
                    }
                }
            }

            bool modified = false;
            if (existing == null)
            {
                existing = ScriptableObject.CreateInstance(ssaoType) as ScriptableRendererFeature;
                if (existing == null) return false;
                existing.name = "ScreenSpaceAmbientOcclusion";
                AssetDatabase.AddObjectToAsset(existing, rendererData);

                var rso = new SerializedObject(rendererData);
                var listProp = rso.FindProperty("m_RendererFeatures");
                var mapProp = rso.FindProperty("m_RendererFeatureMap");
                if (listProp != null)
                {
                    int idx = listProp.arraySize;
                    listProp.InsertArrayElementAtIndex(idx);
                    listProp.GetArrayElementAtIndex(idx).objectReferenceValue = existing;
                }
                if (mapProp != null)
                {
                    int idx = mapProp.arraySize;
                    mapProp.InsertArrayElementAtIndex(idx);
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(existing, out _, out long localId))
                    {
                        mapProp.GetArrayElementAtIndex(idx).longValue = localId;
                    }
                }
                rso.ApplyModifiedPropertiesWithoutUndo();
                modified = true;
            }

            var fso = new SerializedObject(existing);
            var settings = fso.FindProperty("m_Settings");
            if (settings != null)
            {
                bool sDirty = false;
                sDirty |= SetBoolProp(settings, "Downsample", false);
                sDirty |= SetBoolProp(settings, "AfterOpaque", false);
                sDirty |= SetIntProp(settings, "Source", 1);
                sDirty |= SetIntProp(settings, "NormalSamples", 1);
                sDirty |= SetIntProp(settings, "AOMethod", 0);
                sDirty |= SetIntProp(settings, "Samples", 1);
                sDirty |= SetIntProp(settings, "BlurQuality", 0);
                sDirty |= SetFloatProp(settings, "Intensity", 0.45f);
                sDirty |= SetFloatProp(settings, "DirectLightingStrength", 0.20f);
                sDirty |= SetFloatProp(settings, "Radius", 0.55f);
                sDirty |= SetFloatProp(settings, "Falloff", 120f);
                if (sDirty)
                {
                    fso.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(existing);
                    modified = true;
                }
            }

            existing.Create();
            return modified;
        }

        private static bool SetBoolProp(SerializedObject so, string propName, bool val)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.boolValue != val) { p.boolValue = val; return true; }
            return false;
        }

        private static bool SetBoolProp(SerializedProperty parent, string propName, bool val)
        {
            var p = parent.FindPropertyRelative(propName);
            if (p != null && p.boolValue != val) { p.boolValue = val; return true; }
            return false;
        }

        private static bool SetIntProp(SerializedObject so, string propName, int val)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.intValue != val) { p.intValue = val; return true; }
            return false;
        }

        private static bool SetIntProp(SerializedProperty parent, string propName, int val)
        {
            var p = parent.FindPropertyRelative(propName);
            if (p != null && p.intValue != val) { p.intValue = val; return true; }
            return false;
        }

        private static bool SetFloatProp(SerializedObject so, string propName, float val)
        {
            var p = so.FindProperty(propName);
            if (p != null && Mathf.Abs(p.floatValue - val) > 1e-4f) { p.floatValue = val; return true; }
            return false;
        }

        private static bool SetFloatProp(SerializedProperty parent, string propName, float val)
        {
            var p = parent.FindPropertyRelative(propName);
            if (p != null && Mathf.Abs(p.floatValue - val) > 1e-4f) { p.floatValue = val; return true; }
            return false;
        }
    }
}
