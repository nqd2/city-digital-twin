using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Editor
{
    public enum HanoiLightingPreset
    {
        HanoiSoftDaylight = 0,
        GoldenHour = 1,
        SoftOvercast = 2
    }

    /// <summary>
    /// Soft & Realistic Hanoi HDRI Sky & Lighting setup for Unity 2022.3 / URP 14 (Linear PBR).
    /// Supports quick preset switching (Soft Daylight, Golden Hour, Soft Overcast) with:
    /// - URP Soft Shadows High (4096px, 320m, 4 cascades) + SSAO + wired PostProcessData
    /// - AmbientMode.Trilight + shadowless SkyBounceFillLight so shaded urban facades retain luminous detail
    /// - Calibrated ACES tonemapping, subtle Bloom, horizon-matched atmospheric fog & ground backdrop color
    /// </summary>
    public static class HanoiLighting
    {
        public const string LightingDir = HanoiMaterialManager.HanoiRoot + "/Lighting";
        public const string HdriFileName = "HDRI_HanoiDay.hdr";
        public const string SkyMatPath = LightingDir + "/M_SkyHanoiDay.mat";
        public const string ProfilePath = LightingDir + "/VP_HanoiDay.asset";
        public const string LightingSettingsPath = LightingDir + "/LS_Hanoi.lighting";
        public const string SkyBounceLightName = "SkyBounceFillLight";

        public const float SunKelvin = 5500f;
        public const float FogDensity = 0.00085f;
        public const float ShadowDistance = 320f;

        private struct PresetSpec
        {
            public float SunElevationDeg;
            public float SunAzimuthOffsetDeg;
            public float SunKelvin;
            public float SunIntensityLinear;
            public float SunIntensityGamma;
            public float ShadowStrength;
            public float FillIntensityLinear;
            public float FillIntensityGamma;
            public Color FillColor;
            public Color AmbientSky;
            public Color AmbientEquator;
            public Color AmbientGround;
            public Color FogTint;
            public float FogDensity;
            public float SkyExposureLinear;
            public Color SkyTint;
            public float PostExposureLinear;
            public float Contrast;
            public float Saturation;
            public float WhiteBalanceTemp;
            public float BloomIntensity;
            public float VignetteIntensity;
            public Color BackdropColor;
        }

        [System.Serializable]
        private class SkyInfo
        {
            public float sun_u = 0.595f;
            public float sun_elevation = 47.9f;
            public float[] horizon = { 0.4503f, 0.4893f, 0.6034f };
        }

        private static SkyInfo LoadSkyInfo()
        {
            string jsonPath = Path.Combine(Application.dataPath, "Project/Hanoi/Lighting/HDRI_HanoiDay.json");
            if (File.Exists(jsonPath))
            {
                return JsonUtility.FromJson<SkyInfo>(File.ReadAllText(jsonPath)) ?? new SkyInfo();
            }
            return new SkyInfo();
        }

        private static PresetSpec GetSpec(HanoiLightingPreset preset, SkyInfo sky)
        {
            Color baseHorizon = new Color(sky.horizon[0], sky.horizon[1], sky.horizon[2], 1f);
            switch (preset)
            {
                case HanoiLightingPreset.GoldenHour:
                    return new PresetSpec
                    {
                        SunElevationDeg = 24f,
                        SunAzimuthOffsetDeg = -18f,
                        SunKelvin = 3900f,
                        SunIntensityLinear = 2.65f,
                        SunIntensityGamma = 1.25f,
                        ShadowStrength = 0.76f,
                        FillIntensityLinear = 0.38f,
                        FillIntensityGamma = 0.28f,
                        FillColor = new Color(0.62f, 0.76f, 0.98f, 1f),
                        AmbientSky = new Color(0.46f, 0.54f, 0.72f, 1f),
                        AmbientEquator = new Color(0.66f, 0.58f, 0.50f, 1f),
                        AmbientGround = new Color(0.32f, 0.28f, 0.25f, 1f),
                        FogTint = new Color(0.76f, 0.68f, 0.60f, 1f),
                        FogDensity = 0.00095f,
                        SkyExposureLinear = 0.95f,
                        SkyTint = new Color(0.58f, 0.49f, 0.43f, 1f),
                        PostExposureLinear = 0.12f,
                        Contrast = 6f,
                        Saturation = 2f,
                        WhiteBalanceTemp = 12f,
                        BloomIntensity = 0.24f,
                        VignetteIntensity = 0.12f,
                        BackdropColor = new Color(0.58f, 0.54f, 0.49f, 1f)
                    };

                case HanoiLightingPreset.SoftOvercast:
                    return new PresetSpec
                    {
                        SunElevationDeg = 58f,
                        SunAzimuthOffsetDeg = 0f,
                        SunKelvin = 6400f,
                        SunIntensityLinear = 1.25f,
                        SunIntensityGamma = 0.72f,
                        ShadowStrength = 0.38f,
                        FillIntensityLinear = 0.48f,
                        FillIntensityGamma = 0.35f,
                        FillColor = new Color(0.84f, 0.89f, 0.96f, 1f),
                        AmbientSky = new Color(0.64f, 0.69f, 0.76f, 1f),
                        AmbientEquator = new Color(0.58f, 0.61f, 0.65f, 1f),
                        AmbientGround = new Color(0.36f, 0.36f, 0.35f, 1f),
                        FogTint = new Color(0.66f, 0.70f, 0.76f, 1f),
                        FogDensity = 0.00125f,
                        SkyExposureLinear = 1.08f,
                        SkyTint = new Color(0.50f, 0.52f, 0.55f, 1f),
                        PostExposureLinear = 0.18f,
                        Contrast = 1f,
                        Saturation = -6f,
                        WhiteBalanceTemp = -2f,
                        BloomIntensity = 0.12f,
                        VignetteIntensity = 0.08f,
                        BackdropColor = new Color(0.55f, 0.57f, 0.59f, 1f)
                    };

                default: // HanoiSoftDaylight
                    return new PresetSpec
                    {
                        SunElevationDeg = Mathf.Clamp(sky.sun_elevation, 38f, 48f),
                        SunAzimuthOffsetDeg = 0f,
                        SunKelvin = SunKelvin,
                        SunIntensityLinear = 2.35f,
                        SunIntensityGamma = 1.12f,
                        ShadowStrength = 0.70f,
                        FillIntensityLinear = 0.34f,
                        FillIntensityGamma = 0.25f,
                        FillColor = new Color(0.72f, 0.83f, 0.98f, 1f),
                        AmbientSky = new Color(0.54f, 0.65f, 0.84f, 1f),
                        AmbientEquator = new Color(0.62f, 0.64f, 0.68f, 1f),
                        AmbientGround = new Color(0.34f, 0.33f, 0.31f, 1f),
                        FogTint = Color.Lerp(baseHorizon, new Color(0.68f, 0.73f, 0.80f, 1f), 0.35f),
                        FogDensity = FogDensity,
                        SkyExposureLinear = 1.02f,
                        SkyTint = new Color(0.50f, 0.51f, 0.53f, 1f),
                        PostExposureLinear = 0.15f,
                        Contrast = 4f,
                        Saturation = -3f,
                        WhiteBalanceTemp = 4f,
                        BloomIntensity = 0.18f,
                        VignetteIntensity = 0.10f,
                        BackdropColor = new Color(0.48f, 0.52f, 0.55f, 1f)
                    };
            }
        }

        public static Color GetHorizonBackdropColor(HanoiLightingPreset preset = HanoiLightingPreset.HanoiSoftDaylight)
        {
            return GetSpec(preset, LoadSkyInfo()).BackdropColor;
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

        /// <summary>
        /// Applies Hanoi HDRI skybox, Trilight ambient, soft directional sun, shadowless SkyBounceFillLight,
        /// atmospheric fog, URP soft shadow & SSAO settings, and ACES post-processing.
        /// </summary>
        public static Light Apply(bool updateReflectionEnvironment = true, HanoiLightingPreset preset = HanoiLightingPreset.HanoiSoftDaylight)
        {
            HanoiMaterialManager.EnsureUrpPipelineActive();
            HanoiMaterialManager.RefreshMaterialsForColorSpace();
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;

            SkyInfo sky = LoadSkyInfo();
            PresetSpec spec = GetSpec(preset, sky);

            RenderSettings.skybox = GetOrCreateSkyMaterial(isLinear, spec);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = isLinear ? spec.AmbientSky : spec.AmbientSky.gamma;
            RenderSettings.ambientEquatorColor = isLinear ? spec.AmbientEquator : spec.AmbientEquator.gamma;
            RenderSettings.ambientGroundColor = isLinear ? spec.AmbientGround : spec.AmbientGround.gamma;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.defaultReflectionResolution = 256;
            RenderSettings.reflectionIntensity = isLinear ? 0.85f : 0.60f;

            Color fogCol = isLinear ? spec.FogTint : spec.FogTint.gamma;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = spec.FogDensity;
            RenderSettings.fogColor = fogCol;

            Vector3 sunDir = SunDirection(sky, spec.SunElevationDeg, spec.SunAzimuthOffsetDeg);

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

            // Opposite-azimuth shadowless sky bounce fill light keeps shaded urban facades luminous & soft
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
            ApplyPostProcessing(isLinear, spec);

            if (updateReflectionEnvironment)
            {
                BakeEnvironment();
            }

            return sun;
        }

        public static void ApplyPostProcessing(bool isLinear)
        {
            ApplyPostProcessing(isLinear, GetSpec(HanoiLightingPreset.HanoiSoftDaylight, LoadSkyInfo()));
        }

        private static void ApplyPostProcessing(bool isLinear, PresetSpec spec)
        {
            var vol = Object.FindObjectOfType<Volume>();
            if (vol == null)
            {
                vol = new GameObject("GlobalVolume").AddComponent<Volume>();
            }
            vol.isGlobal = true;
            vol.priority = 0;
            vol.sharedProfile = GetOrCreateDayProfile(isLinear, spec);

            var cam = Camera.main;
            if (cam != null)
            {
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
            var go = new GameObject(SkyBounceLightName);
            return go.AddComponent<Light>();
        }

        private static VolumeProfile GetOrCreateDayProfile(bool isLinear, PresetSpec spec)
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

        private static Vector3 SunDirection(SkyInfo sky, float elevationDeg, float azimuthOffsetDeg)
        {
            float phi = (0.5f - sky.sun_u) * 2f * Mathf.PI + azimuthOffsetDeg * Mathf.Deg2Rad;
            float el = Mathf.Clamp(elevationDeg, 12f, 80f) * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(phi) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(phi) * Mathf.Cos(el)).normalized;
        }

        private static Material GetOrCreateSkyMaterial(bool isLinear, PresetSpec spec)
        {
            EnsureDir();
            string hdrPath = $"{LightingDir}/{HdriFileName}";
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

            var mat = AssetDatabase.LoadAssetAtPath<Material>(SkyMatPath);
            if (mat == null)
            {
                var shader = Shader.Find("Skybox/Panoramic");
                mat = new Material(shader) { name = "M_SkyHanoiDay" };
                AssetDatabase.CreateAsset(mat, SkyMatPath);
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
            string urpPath = $"{HanoiMaterialManager.RenderingDir}/HanoiURPAsset.asset";
            string rendererPath = $"{HanoiMaterialManager.RenderingDir}/HanoiURPRenderer.asset";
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
