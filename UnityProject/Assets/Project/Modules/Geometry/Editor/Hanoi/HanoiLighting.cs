using System.IO;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Editor applier for Hanoi HDRI skybox, Trilight ambient, soft directional sun, shadowless SkyBounceFillLight,
    /// atmospheric fog, URP soft shadow &amp; SSAO settings, and ACES post-processing.
    /// Runtime preset specifications live in <see cref="HanoiLightingConfig"/>.
    /// </summary>
    public static class HanoiLighting
    {
        public const string LightingDir = HanoiAssetPaths.LightingDir;
        public const string HdriFileName = HanoiAssetPaths.HdriFileName;
        public const string SkyMatPath = HanoiAssetPaths.SkyMatPath;
        public const string ProfilePath = HanoiAssetPaths.ProfilePath;
        public const string LightingSettingsPath = HanoiAssetPaths.LightingSettingsPath;
        public const string SkyBounceLightName = HanoiLightingConfig.SkyBounceLightName;

        public const float SunKelvin = HanoiLightingConfig.SunKelvin;
        public const float FogDensity = HanoiLightingConfig.FogDensity;
        public const float ShadowDistance = HanoiLightingConfig.ShadowDistance;

        public static Color GetHorizonBackdropColor(HanoiLightingPreset preset = HanoiLightingPreset.HanoiSoftDaylight)
        {
            return HanoiLightingConfig.GetHorizonBackdropColor(preset);
        }

        [MenuItem("OSM2Unity/Hanoi Sky & Lighting/Apply Golden Hour Wet (Default)", false, 59)]
        public static void ApplyGoldenHourWetMenu()
        {
            Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHourWet);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }

        [MenuItem("OSM2Unity/Hanoi Sky & Lighting/Apply Soft Daylight (Default)", false, 60)]
        public static void ApplyMenu()
        {
            Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.HanoiSoftDaylight);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }

        [MenuItem("OSM2Unity/Hanoi Sky & Lighting/Apply Golden Hour", false, 61)]
        public static void ApplyGoldenHourMenu()
        {
            Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHour);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }

        [MenuItem("OSM2Unity/Hanoi Sky & Lighting/Apply Soft Overcast (ArchViz)", false, 62)]
        public static void ApplySoftOvercastMenu()
        {
            Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.SoftOvercast);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }

        public static Light Apply(
            bool updateReflectionEnvironment = true,
            HanoiLightingPreset preset = HanoiLightingPreset.HanoiSoftDaylight,
            Camera targetCamera = null)
        {
            HanoiMaterialManager.EnsureUrpPipelineActive();
            HanoiMaterialManager.RefreshMaterialsForColorSpace();
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;

            HanoiSkyInfo sky = HanoiLightingConfig.LoadSkyInfo();
            LightingPresetSpec spec = HanoiLightingConfig.GetSpec(preset, sky);

            RenderSettings.skybox = GetOrCreateSkyMaterial(isLinear, spec);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = isLinear ? spec.AmbientSky : spec.AmbientSky.gamma;
            RenderSettings.ambientEquatorColor = isLinear ? spec.AmbientEquator : spec.AmbientEquator.gamma;
            RenderSettings.ambientGroundColor = isLinear ? spec.AmbientGround : spec.AmbientGround.gamma;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.defaultReflectionResolution = 256;
            RenderSettings.reflectionIntensity = isLinear ? (preset == HanoiLightingPreset.GoldenHourWet ? 1.15f : 0.90f) : 0.65f;

            // Synchronize wet-asphalt material wetness with the active lighting preset
            var wetAsphalt = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Asphalt.mat");
            if (wetAsphalt != null && wetAsphalt.HasProperty("_Wetness"))
            {
                wetAsphalt.SetFloat("_Wetness", spec.AsphaltWetness);
                EditorUtility.SetDirty(wetAsphalt);
            }

            Color fogCol = isLinear ? spec.FogTint : spec.FogTint.gamma;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = spec.FogDensity;
            RenderSettings.fogColor = fogCol;

            Vector3 sunDir = HanoiLightingConfig.ComputeSunDirection(sky, spec.SunElevationDeg, spec.SunAzimuthOffsetDeg);

            var sun = FindMainSunLight();
            if (sun == null)
            {
                sun = new GameObject("Directional Light").AddComponent<Light>();
            }
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.LookRotation(-sunDir);
            sun.useColorTemperature = true;
            sun.colorTemperature = spec.SunKelvin;
            sun.color = Color.white;
            sun.intensity = isLinear ? spec.SunIntensityLinear : spec.SunIntensityGamma;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = spec.ShadowStrength;
            sun.shadowBias = 0.03f;
            sun.shadowNormalBias = 0.45f;
            sun.shadowNearPlane = 0.2f;
            RenderSettings.sun = sun;

            var fill = FindOrCreateSkyBounceLight();
            Vector3 fillFromDir = new Vector3(-sunDir.x, 0.55f, -sunDir.z).normalized;
            fill.type = LightType.Directional;
            fill.transform.rotation = Quaternion.LookRotation(-fillFromDir);
            fill.useColorTemperature = false;
            fill.color = spec.FillColor;
            fill.intensity = isLinear ? spec.FillIntensityLinear : spec.FillIntensityGamma;
            fill.shadows = LightShadows.None;
            fill.shadowStrength = 0f;

            ConfigurePipeline();
            ApplyPostProcessing(isLinear, spec, targetCamera);

            if (updateReflectionEnvironment)
            {
                BakeEnvironment();
            }

            return sun;
        }

        public static void ApplyPostProcessing(bool isLinear)
        {
            ApplyPostProcessing(isLinear, HanoiLightingConfig.GetSpec(HanoiLightingPreset.HanoiSoftDaylight), null);
        }

        private static void ApplyPostProcessing(bool isLinear, LightingPresetSpec spec, Camera explicitCamera)
        {
            var vol = Object.FindObjectOfType<Volume>();
            if (vol == null)
            {
                vol = new GameObject("GlobalVolume").AddComponent<Volume>();
            }
            vol.isGlobal = true;
            vol.priority = 0;
            vol.sharedProfile = GetOrCreateDayProfile(isLinear, spec);

            var cam = explicitCamera != null ? explicitCamera : Camera.main;
            if (cam != null)
            {
                cam.clearFlags = CameraClearFlags.Skybox;
                var data = cam.GetUniversalAdditionalCameraData();
                if (data != null)
                {
                    data.renderPostProcessing = true;
                    data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                    data.antialiasingQuality = AntialiasingQuality.High;
                    EditorUtility.SetDirty(data);
                }
            }
        }

        private static Light FindMainSunLight()
        {
            var lights = Object.FindObjectsOfType<Light>();
            foreach (var l in lights)
            {
                if (l != null && l.type == LightType.Directional && l.gameObject.name != SkyBounceLightName)
                    return l;
            }
            return null;
        }

        private static Light FindOrCreateSkyBounceLight()
        {
            var lights = Object.FindObjectsOfType<Light>();
            foreach (var l in lights)
            {
                if (l != null && l.gameObject.name == SkyBounceLightName)
                    return l;
            }
            return new GameObject(SkyBounceLightName).AddComponent<Light>();
        }

        private static VolumeProfile GetOrCreateDayProfile(bool isLinear, LightingPresetSpec spec)
        {
            EnsureDir();
            var p = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
            if (p == null)
            {
                p = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(p, ProfilePath);
            }

            var tm = GetOrAddComponent<Tonemapping>(p);
            tm.mode.Override(TonemappingMode.ACES);

            var ca = GetOrAddComponent<ColorAdjustments>(p);
            ca.postExposure.Override(isLinear ? spec.PostExposureLinear : -0.10f);
            ca.contrast.Override(isLinear ? spec.Contrast : Mathf.Max(2f, spec.Contrast * 0.5f));
            ca.saturation.Override(spec.Saturation);

            var wb = GetOrAddComponent<WhiteBalance>(p);
            wb.temperature.Override(spec.WhiteBalanceTemp);
            wb.tint.Override(0f);

            var smh = GetOrAddComponent<ShadowsMidtonesHighlights>(p);
            smh.shadows.Override(new Vector4(0.98f, 1.00f, 1.04f, 0.03f));
            smh.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.highlights.Override(new Vector4(1.02f, 1.00f, 0.97f, -0.02f));

            var bloom = GetOrAddComponent<Bloom>(p);
            bloom.threshold.Override(isLinear ? 1.15f : 1.45f);
            bloom.intensity.Override(isLinear ? spec.BloomIntensity : spec.BloomIntensity * 0.55f);
            bloom.scatter.Override(0.68f);

            var vig = GetOrAddComponent<Vignette>(p);
            vig.intensity.Override(spec.VignetteIntensity);
            vig.smoothness.Override(0.55f);

            EditorUtility.SetDirty(p);
            AssetDatabase.SaveAssets();
            return p;
        }

        private static T GetOrAddComponent<T>(VolumeProfile p) where T : VolumeComponent
        {
            if (p.TryGet(out T c)) return c;
            c = p.Add<T>(true);
            c.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(c, p);
            return c;
        }

        public static void BakeEnvironment()
        {
            EnsureDir();
            if (!Lightmapping.TryGetLightingSettings(out var settings))
            {
                settings = AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingSettingsPath);
                if (settings == null)
                {
                    settings = new LightingSettings { name = "LS_Hanoi" };
                    AssetDatabase.CreateAsset(settings, LightingSettingsPath);
                }
                Lightmapping.lightingSettings = settings;
            }
            settings.bakedGI = false;
            settings.realtimeGI = false;
            DynamicGI.UpdateEnvironment();
        }

        private static Material GetOrCreateSkyMaterial(bool isLinear, LightingPresetSpec spec)
        {
            EnsureDir();
            string requestedFile = !string.IsNullOrEmpty(spec.HdriFileName) ? spec.HdriFileName : HdriFileName;
            string hdrPath = $"{LightingDir}/{requestedFile}";
            if (!File.Exists(Path.Combine(Application.dataPath, hdrPath.Substring("Assets/".Length))))
            {
                hdrPath = $"{LightingDir}/{HdriFileName}";
            }
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(hdrPath);
            if (tex == null)
            {
                AssetDatabase.ImportAsset(hdrPath, ImportAssetOptions.ForceSynchronousImport);
            }

            var imp = AssetImporter.GetAtPath(hdrPath) as TextureImporter;
            if (imp != null)
            {
                bool dirty = imp.mipmapEnabled
                             || imp.wrapModeU != TextureWrapMode.Repeat
                             || imp.wrapModeV != TextureWrapMode.Clamp
                             || imp.textureCompression != TextureImporterCompression.Uncompressed
                             || imp.maxTextureSize != 2048;
                if (dirty)
                {
                    imp.textureShape = TextureImporterShape.Texture2D;
                    imp.mipmapEnabled = false;
                    imp.wrapModeU = TextureWrapMode.Repeat;
                    imp.wrapModeV = TextureWrapMode.Clamp;
                    imp.textureCompression = TextureImporterCompression.Uncompressed;
                    imp.maxTextureSize = 2048;
                    imp.SaveAndReimport();
                }
            }

            tex = AssetDatabase.LoadAssetAtPath<Texture2D>(hdrPath);

            bool isGolden = requestedFile.IndexOf("Golden", System.StringComparison.OrdinalIgnoreCase) >= 0;
            string matPath = isGolden ? HanoiAssetPaths.SkyGoldenMatPath : SkyMatPath;
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                var shader = Shader.Find("Skybox/Panoramic");
                mat = new Material(shader) { name = isGolden ? "M_SkyHanoiGolden" : "M_SkyHanoiDay" };
                AssetDatabase.CreateAsset(mat, matPath);
            }

            mat.SetTexture("_MainTex", tex);
            mat.SetFloat("_Mapping", 1f);
            mat.SetFloat("_ImageType", 0f);
            mat.SetFloat("_Rotation", 0f);
            mat.SetFloat("_Exposure", isLinear ? spec.SkyExposureLinear : spec.SkyExposureLinear * 0.72f);
            mat.SetColor("_Tint", spec.SkyTint);
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            return mat;
        }

        private static void ConfigurePipeline()
        {
            string urpPath = $"{HanoiAssetPaths.RenderingDir}/HanoiURPAsset.asset";
            string rendererPath = $"{HanoiAssetPaths.RenderingDir}/HanoiURPRenderer.asset";
            var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(urpPath)
                ?? (GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset);
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(rendererPath);
            if (HanoiMaterialManager.ConfigureUrpSoftRealisticPipeline(asset, renderer))
            {
                AssetDatabase.SaveAssets();
            }
        }

        private static void EnsureDir()
        {
            if (!AssetDatabase.IsValidFolder(LightingDir))
            {
                string parent = Path.GetDirectoryName(LightingDir).Replace('\\', '/');
                AssetDatabase.CreateFolder(parent, Path.GetFileName(LightingDir));
            }
        }
    }
}
