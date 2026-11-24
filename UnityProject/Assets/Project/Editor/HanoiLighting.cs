using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Project.Editor
{
    /// <summary>
    /// Ported Hanoi HDRI Sky & Lighting setup from BuildingGenerate (adapted for Unity 2022.3 / URP 14).
    /// Applies hazy noon HDRI skybox (HDRI_HanoiDay.hdr), sky-aligned Directional Sun, exponential fog
    /// in the HDRI horizon color, Global Volume post-processing (ACES, ColorAdjustments, Bloom, Vignette),
    /// and SMAA High on Camera.main.
    /// </summary>
    public static class HanoiLighting
    {
        public const string LightingDir = HanoiMaterialManager.HanoiRoot + "/Lighting";
        public const string HdriFileName = "HDRI_HanoiDay.hdr";
        public const string SkyMatPath = LightingDir + "/M_SkyHanoiDay.mat";
        public const string ProfilePath = LightingDir + "/VP_HanoiDay.asset";
        public const string LightingSettingsPath = LightingDir + "/LS_Hanoi.lighting";

        public const float SunKelvin = 5600f;
        public const float FogDensity = 0.0015f;
        public const float ShadowDistance = 150f;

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

        [MenuItem("OSM2Unity/Hanoi Sky & Lighting/Apply Hanoi Sky & Lighting to Open Scene", false, 60)]
        public static void ApplyMenu()
        {
            Apply(updateReflectionEnvironment: true);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }

        /// <summary>
        /// Applies Hanoi HDRI skybox, ambient, directional sun, fog, URP shadow settings, and post-processing.
        /// </summary>
        public static Light Apply(bool updateReflectionEnvironment = true)
        {
            HanoiMaterialManager.EnsureUrpPipelineActive();
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;

            SkyInfo sky = LoadSkyInfo();
            RenderSettings.skybox = GetOrCreateSkyMaterial(isLinear);
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = isLinear ? 1.0f : 0.72f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.defaultReflectionResolution = 256;
            RenderSettings.reflectionIntensity = isLinear ? 1.0f : 0.65f;

            Color horizonCol = new Color(sky.horizon[0], sky.horizon[1], sky.horizon[2], 1f);
            if (!isLinear)
            {
                horizonCol = horizonCol.gamma;
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = FogDensity;
            RenderSettings.fogColor = horizonCol;

            var sun = FindDirectionalLight();
            if (sun == null)
            {
                sun = new GameObject("Directional Light").AddComponent<Light>();
            }
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.LookRotation(-SunDirection(sky));
            sun.useColorTemperature = true;
            sun.colorTemperature = SunKelvin;
            sun.color = Color.white;
            sun.intensity = isLinear ? 2.6f : 1.05f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 1.0f;
            RenderSettings.sun = sun;

            ConfigurePipeline();
            ApplyPostProcessing(isLinear);

            if (updateReflectionEnvironment)
            {
                BakeEnvironment();
            }

            return sun;
        }

        public static void ApplyPostProcessing(bool isLinear)
        {
            var vol = Object.FindObjectOfType<Volume>();
            if (vol == null)
            {
                vol = new GameObject("GlobalVolume").AddComponent<Volume>();
            }
            vol.isGlobal = true;
            vol.priority = 0;
            vol.sharedProfile = GetOrCreateDayProfile(isLinear);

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

        private static Light FindDirectionalLight()
        {
            var lights = Object.FindObjectsOfType<Light>();
            foreach (var l in lights)
            {
                if (l != null && l.type == LightType.Directional) return l;
            }
            return lights.Length > 0 ? lights[0] : null;
        }

        private static VolumeProfile GetOrCreateDayProfile(bool isLinear)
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
            ca.postExposure.Override(isLinear ? 0.35f : -0.15f);
            ca.contrast.Override(isLinear ? 12f : 6f);
            ca.saturation.Override(-8f);

            var wb = GetOrAddComponent<WhiteBalance>(p);
            wb.temperature.Override(6f);
            wb.tint.Override(0f);

            var smh = GetOrAddComponent<ShadowsMidtonesHighlights>(p);
            smh.shadows.Override(new Vector4(0.96f, 0.99f, 1.06f, 0f));
            smh.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.highlights.Override(new Vector4(1.04f, 1.01f, 0.96f, 0f));

            var bloom = GetOrAddComponent<Bloom>(p);
            bloom.threshold.Override(isLinear ? 1.1f : 1.45f);
            bloom.intensity.Override(isLinear ? 0.25f : 0.12f);
            bloom.scatter.Override(0.6f);

            var vig = GetOrAddComponent<Vignette>(p);
            vig.intensity.Override(0.15f);
            vig.smoothness.Override(0.4f);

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

        private static Vector3 SunDirection(SkyInfo sky)
        {
            float phi = (0.5f - sky.sun_u) * 2f * Mathf.PI;
            float el = sky.sun_elevation * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(phi) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(phi) * Mathf.Cos(el)).normalized;
        }

        private static Material GetOrCreateSkyMaterial(bool isLinear)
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
                    imp.mipmapEnabled = false; // prevent longitudinal wrap seam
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
            mat.SetFloat("_Mapping", 1f);   // Latitude-Longitude
            mat.SetFloat("_ImageType", 0f); // 360 Degrees
            mat.SetFloat("_Rotation", 0f);
            mat.SetFloat("_Exposure", isLinear ? 1.0f : 0.72f);
            mat.SetColor("_Tint", new Color(0.5f, 0.5f, 0.5f, 1f));
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            return mat;
        }

        private static void ConfigurePipeline()
        {
            string urpPath = $"{HanoiMaterialManager.RenderingDir}/HanoiURPAsset.asset";
            var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(urpPath);
            if (asset == null)
            {
                asset = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            }
            if (asset == null) return;

            asset.shadowDistance = ShadowDistance;
            asset.shadowCascadeCount = 4;
            asset.colorGradingMode = ColorGradingMode.HighDynamicRange;
            var so = new SerializedObject(asset);
            var c4Prop = so.FindProperty("m_Cascade4Split");
            if (c4Prop != null)
            {
                c4Prop.vector3Value = new Vector3(6f, 20f, 50f) / ShadowDistance;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(asset);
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
