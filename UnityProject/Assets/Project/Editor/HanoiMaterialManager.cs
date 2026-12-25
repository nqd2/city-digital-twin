using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Manages Hanoi shaders, trim/ground textures, shared materials, and the 83-variant
    /// Blender-generated FBX/Prefab library (tube houses + towers) under Assets/Project/Hanoi/.
    /// </summary>
    public static class HanoiMaterialManager
    {
        public const string HanoiRoot = "Assets/Project/Hanoi";
        public const string TexturesDir = HanoiRoot + "/Textures";
        public const string MaterialsDir = HanoiRoot + "/Materials";
        public const string LibraryDir = HanoiRoot + "/Library";
        public const string ModelsDir = LibraryDir + "/Models";
        public const string PrefabsDir = LibraryDir + "/Prefabs";
        public const string RenderingDir = HanoiRoot + "/Rendering";

        private static readonly Vector4 NoRect = new Vector4(-2f, -2f, -1f, -1f);
        public static readonly float[] TubeLodHeights = { 0.28f, 0.08f, 0.008f };
        public static readonly float[] TowerLodHeights = { 0.05f, 0.002f };

        [Serializable]
        private class LibraryManifest
        {
            public int version;
            public VariantEntry[] variants;
        }

        [Serializable]
        private class VariantEntry
        {
            public string id, type, archetype, file;
            public int floors, lods;
            public float frontage, depth, height;
            public string exposed, top, roof_color, ground;
            public float[] depth_scale;
        }

        private static Material _cachedKitMat;
        private static Material _cachedGlassMat;
        private static Material _cachedAsphaltMat;
        private static Material _cachedSidewalkMat;
        private static Material _cachedKerbMat;
        private static Material _cachedWaterLakeMat;
        private static Material _cachedWaterRiverMat;
        private static Material _cachedGrassMat;
        private static Material _cachedParkMat;
        private static Material _cachedFlowerbedMat;
        private static Material _cachedPlazaMat;
        private static Material _cachedParkingMat;
        private static Material _cachedGroundPlaneMat;
        private static Material _cachedShoreKerbMat;
        private static Material _cachedTreeBarkMat;
        private static Material _cachedTreeFoliageMat;
        private static List<BuildingVariant> _cachedLibrary;
        private static readonly Dictionary<string, Mesh> _cachedBuildingSubmeshes = new Dictionary<string, Mesh>();

        [InitializeOnLoadMethod]
        private static void OnEditorLoad()
        {
            EditorApplication.delayCall += () =>
            {
                if (!Application.isBatchMode)
                {
                    EnsureUrpPipelineActive();
                    RefreshMaterialsForColorSpace();
                }
            };
        }

        public static void RefreshMaterialsForColorSpace()
        {
            var asphalt = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialsDir}/M_Asphalt.mat");
            if (asphalt == null) return;

            bool needsRefresh = asphalt.IsKeywordEnabled("_DETAIL_MULX2")
                || asphalt.GetColor("_BaseColor").r > 0.50f
                || asphalt.GetColor("_BaseColor").r < 0.32f;

            if (needsRefresh)
            {
                GetAsphaltMaterial(forceUpdate: true);
                GetSidewalkMaterial(forceUpdate: true);
                GetKerbMaterial(forceUpdate: true);
                GetKitMaterial(forceUpdate: true);
                AssetDatabase.SaveAssets();
            }
        }

        [MenuItem("OSM2Unity/Hanoi Building Library/Enable URP Pipeline", false, 49)]
        public static void EnsureUrpPipelineActive()
        {
            EnsureDirectories();
            string rendererPath = $"{RenderingDir}/HanoiURPRenderer.asset";
            string urpPath = $"{RenderingDir}/HanoiURPAsset.asset";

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
                changed |= SetIntProp(so, "m_SoftShadowQuality", 2); // High PCF soft shadows
                changed |= SetIntProp(so, "m_MainLightShadowmapResolution", 4096);
                changed |= SetIntProp(so, "m_ShadowCascadeCount", 4);
                changed |= SetFloatProp(so, "m_ShadowDistance", HanoiLighting.ShadowDistance);
                changed |= SetFloatProp(so, "m_CascadeBorder", 0.25f);
                changed |= SetFloatProp(so, "m_ShadowDepthBias", 1.0f);
                changed |= SetFloatProp(so, "m_ShadowNormalBias", 1.2f);
                changed |= SetIntProp(so, "m_MSAA", 4);
                changed |= SetIntProp(so, "m_ColorGradingMode", (int)ColorGradingMode.HighDynamicRange);
                changed |= SetIntProp(so, "m_ColorGradingLutSize", 32);

                var c4Prop = so.FindProperty("m_Cascade4Split");
                Vector3 targetSplits = new Vector3(14f, 45f, 120f) / HanoiLighting.ShadowDistance;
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
                sDirty |= SetIntProp(settings, "Source", 1); // DepthNormals
                sDirty |= SetIntProp(settings, "NormalSamples", 1); // Medium
                sDirty |= SetIntProp(settings, "AOMethod", 0); // BlueNoise
                sDirty |= SetIntProp(settings, "Samples", 1); // Medium (8 samples)
                sDirty |= SetIntProp(settings, "BlurQuality", 0); // High (Bilateral)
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

        [MenuItem("OSM2Unity/Hanoi Building Library/Import & Rebuild Prefab Library", false, 50)]
        public static void ImportAndRebuildAll()
        {
            ClearRuntimeCaches();
            EnsureDirectories();
            EnsureUrpPipelineActive();
            AssetDatabase.ImportAsset($"{HanoiRoot}/Shaders/HanoiBuilding.shader", ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset($"{HanoiRoot}/Shaders/HanoiWindow.shader", ImportAssetOptions.ForceUpdate);
            var kit = GetKitMaterial(forceUpdate: true);
            var glass = GetGlassMaterial(forceUpdate: true);
            GetAsphaltMaterial(forceUpdate: true);
            GetSidewalkMaterial(forceUpdate: true);
            GetKerbMaterial(forceUpdate: true);

            ImportLibraryModelsAndPrefabs(kit, glass, forceReimport: true);
            AssetDatabase.SaveAssets();
            Debug.Log("[HanoiMaterialManager] Completed importing Hanoi materials and building prefab library.");
        }

        public static void ClearRuntimeCaches()
        {
            _cachedKitMat = null;
            _cachedGlassMat = null;
            _cachedAsphaltMat = null;
            _cachedSidewalkMat = null;
            _cachedKerbMat = null;
            _cachedWaterLakeMat = null;
            _cachedWaterRiverMat = null;
            _cachedGrassMat = null;
            _cachedParkMat = null;
            _cachedFlowerbedMat = null;
            _cachedPlazaMat = null;
            _cachedParkingMat = null;
            _cachedGroundPlaneMat = null;
            _cachedShoreKerbMat = null;
            _cachedTreeBarkMat = null;
            _cachedTreeFoliageMat = null;
            _cachedLibrary = null;
            foreach (var kv in _cachedBuildingSubmeshes)
            {
                if (kv.Value != null)
                {
                    UnityEngine.Object.DestroyImmediate(kv.Value);
                }
            }
            _cachedBuildingSubmeshes.Clear();
        }

        private static void EnsureDirectories()
        {
            foreach (var d in new[] { HanoiRoot, TexturesDir, MaterialsDir, LibraryDir, ModelsDir, PrefabsDir, RenderingDir })
            {
                if (!AssetDatabase.IsValidFolder(d))
                {
                    string parent = Path.GetDirectoryName(d).Replace('\\', '/');
                    string name = Path.GetFileName(d);
                    AssetDatabase.CreateFolder(parent, name);
                }
            }
        }

        public static Material GetKitMaterial(bool forceUpdate = false)
        {
            EnsureUrpPipelineActive();
            if (!forceUpdate && _cachedKitMat != null) return _cachedKitMat;

            EnsureDirectories();
            string path = $"{MaterialsDir}/M_HanoiKit.mat";
            var shader = Shader.Find("Hanoi/Building");
            if (shader == null)
            {
                Debug.LogWarning("[HanoiMaterialManager] Shader 'Hanoi/Building' not found; falling back to URP Lit.");
                shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = false;
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_HanoiKit" };
                AssetDatabase.CreateAsset(mat, path);
                created = true;
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                forceUpdate = true;
            }

            if (created || forceUpdate || mat.GetTexture("_BaseMap") == null)
            {
                ConfigureKitMaterial(mat);
            }

            _cachedKitMat = mat;
            return mat;
        }

        public static Material GetGlassMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGlassMat != null) return _cachedGlassMat;

            EnsureDirectories();
            string path = $"{MaterialsDir}/M_HanoiGlass.mat";
            var shader = Shader.Find("Hanoi/Window");
            if (shader == null)
            {
                shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_HanoiGlass" };
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (forceUpdate && mat.shader != shader)
            {
                mat.shader = shader;
                EditorUtility.SetDirty(mat);
            }

            _cachedGlassMat = mat;
            return mat;
        }

        public static Material GetAsphaltMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedAsphaltMat != null) return _cachedAsphaltMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedAsphaltMat = EnsureGroundMaterial(
                "M_Asphalt",
                new Color(0.24f, 0.24f, 0.25f),
                isLinear ? new Color(0.40f, 0.41f, 0.42f, 1f) : new Color(0.42f, 0.43f, 0.45f, 1f),
                isLinear ? 0.10f : 0.08f,
                "road.png",
                new Vector2(3.5f, 3.5f),
                "road_n.png",
                0.45f,
                null,
                Vector2.one,
                forceUpdate);
            return _cachedAsphaltMat;
        }

        public static Material GetSidewalkMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedSidewalkMat != null) return _cachedSidewalkMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedSidewalkMat = EnsureGroundMaterial(
                "M_Sidewalk",
                new Color(0.62f, 0.60f, 0.56f),
                isLinear ? Color.white : new Color(0.72f, 0.71f, 0.68f, 1f),
                isLinear ? 0.15f : 0.08f,
                "sidewalk.png",
                new Vector2(0.625f, 0.625f),
                null,
                1.0f,
                null,
                null,
                forceUpdate);
            return _cachedSidewalkMat;
        }

        public static Material GetKerbMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedKerbMat != null) return _cachedKerbMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedKerbMat = EnsureGroundMaterial(
                "M_Kerb",
                new Color(0.60f, 0.59f, 0.57f),
                isLinear ? Color.white : new Color(0.70f, 0.69f, 0.67f, 1f),
                isLinear ? 0.20f : 0.10f,
                "kerb.png",
                Vector2.one,
                "kerb_n.png",
                isLinear ? 0.9f : 0.5f,
                null,
                null,
                forceUpdate);
            return _cachedKerbMat;
        }

        public static Material GetWaterLakeMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedWaterLakeMat != null) return _cachedWaterLakeMat;
            _cachedWaterLakeMat = EnsureWaterMaterial(
                "M_WaterLake",
                new Color(0.14f, 0.36f, 0.30f, 1f),
                new Color(0.06f, 0.22f, 0.19f, 1f),
                forceUpdate);
            return _cachedWaterLakeMat;
        }

        public static Material GetWaterRiverMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedWaterRiverMat != null) return _cachedWaterRiverMat;
            _cachedWaterRiverMat = EnsureWaterMaterial(
                "M_WaterRiver",
                new Color(0.24f, 0.33f, 0.27f, 1f),
                new Color(0.14f, 0.22f, 0.19f, 1f),
                forceUpdate);
            return _cachedWaterRiverMat;
        }

        public static Material GetGrassMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGrassMat != null) return _cachedGrassMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedGrassMat = EnsureEnvSurfaceMaterial(
                "M_Grass",
                new Color(0.29f, 0.46f, 0.20f, 1f),
                isLinear ? new Color(0.90f, 0.96f, 0.86f, 1f) : new Color(0.70f, 0.78f, 0.66f, 1f),
                0.08f,
                "grass_albedo",
                new Vector2(0.16f, 0.16f),
                "grass_normal",
                0.55f,
                forceUpdate);
            return _cachedGrassMat;
        }

        public static Material GetParkMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedParkMat != null) return _cachedParkMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedParkMat = EnsureEnvSurfaceMaterial(
                "M_Park",
                new Color(0.32f, 0.45f, 0.23f, 1f),
                isLinear ? new Color(0.84f, 0.92f, 0.80f, 1f) : new Color(0.65f, 0.74f, 0.62f, 1f),
                0.10f,
                "grass_albedo",
                new Vector2(0.12f, 0.12f),
                "grass_normal",
                0.45f,
                forceUpdate);
            return _cachedParkMat;
        }

        public static Material GetFlowerbedMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedFlowerbedMat != null) return _cachedFlowerbedMat;
            _cachedFlowerbedMat = EnsureEnvSurfaceMaterial(
                "M_Flowerbed",
                new Color(0.38f, 0.49f, 0.22f, 1f),
                new Color(0.95f, 0.90f, 0.74f, 1f),
                0.12f,
                "grass_albedo",
                new Vector2(0.35f, 0.35f),
                null,
                0.4f,
                forceUpdate);
            return _cachedFlowerbedMat;
        }

        public static Material GetPlazaMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedPlazaMat != null) return _cachedPlazaMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedPlazaMat = EnsureEnvSurfaceMaterial(
                "M_Plaza",
                new Color(0.66f, 0.64f, 0.60f, 1f),
                isLinear ? Color.white : new Color(0.76f, 0.74f, 0.71f, 1f),
                0.16f,
                "plaza_albedo",
                new Vector2(0.25f, 0.25f),
                "plaza_normal",
                0.6f,
                forceUpdate);
            return _cachedPlazaMat;
        }

        public static Material GetParkingMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedParkingMat != null) return _cachedParkingMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedParkingMat = EnsureGroundMaterial(
                "M_Parking",
                new Color(0.27f, 0.28f, 0.30f, 1f),
                isLinear ? new Color(0.78f, 0.80f, 0.84f, 1f) : new Color(0.36f, 0.38f, 0.41f, 1f),
                0.15f,
                "road.png",
                new Vector2(0.18f, 0.18f),
                "road_n.png",
                0.45f,
                null,
                null,
                forceUpdate);
            return _cachedParkingMat;
        }

        public static Material GetGroundPlaneMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGroundPlaneMat != null) return _cachedGroundPlaneMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedGroundPlaneMat = EnsureEnvSurfaceMaterial(
                "M_GroundPlane",
                new Color(0.34f, 0.33f, 0.29f, 1f),
                isLinear ? new Color(0.74f, 0.72f, 0.66f, 1f) : new Color(0.46f, 0.45f, 0.41f, 1f),
                0.06f,
                "ground_albedo",
                new Vector2(0.08f, 0.08f),
                "ground_normal",
                0.45f,
                forceUpdate);
            return _cachedGroundPlaneMat;
        }

        public static Material GetShoreKerbMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedShoreKerbMat != null) return _cachedShoreKerbMat;
            _cachedShoreKerbMat = GetKerbMaterial(forceUpdate);
            return _cachedShoreKerbMat;
        }

        public static Material GetTreeBarkMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedTreeBarkMat != null) return _cachedTreeBarkMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedTreeBarkMat = EnsureEnvSurfaceMaterial(
                "M_TreeBark",
                new Color(0.30f, 0.24f, 0.18f, 1f),
                isLinear ? new Color(0.85f, 0.80f, 0.75f, 1f) : new Color(0.65f, 0.60f, 0.56f, 1f),
                0.08f,
                "bark_albedo",
                new Vector2(1.0f, 2.0f),
                "bark_normal",
                0.7f,
                forceUpdate);
            return _cachedTreeBarkMat;
        }

        public static Material GetTreeFoliageMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedTreeFoliageMat != null) return _cachedTreeFoliageMat;
            EnsureDirectories();
            EnsureUrpPipelineActive();

            string path = $"{MaterialsDir}/M_TreeFoliage.mat";
            var shader = Shader.Find("Hanoi/Foliage") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = false;
            if (mat == null)
            {
                mat = new Material(shader) { name = "M_TreeFoliage" };
                AssetDatabase.CreateAsset(mat, path);
                created = true;
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                forceUpdate = true;
            }

            if (created || forceUpdate || mat.GetTexture("_BaseMap") == null)
            {
                var leafTex = HanoiEnvironmentTextures.LoadEnvTexture("foliage_leaf_atlas", normalMap: false, alphaCoverage: true);
                if (leafTex != null) mat.SetTexture("_BaseMap", leafTex);
                bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
                mat.SetColor("_BaseColor", isLinear ? new Color(0.68f, 0.86f, 0.48f, 1f) : new Color(0.45f, 0.62f, 0.30f, 1f));
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.42f);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.12f);
                mat.enableInstancing = true;
                EditorUtility.SetDirty(mat);
            }

            _cachedTreeFoliageMat = mat;
            return _cachedTreeFoliageMat;
        }

        private static Material EnsureWaterMaterial(string matName, Color shallow, Color deep, bool forceUpdate)
        {
            EnsureDirectories();
            EnsureUrpPipelineActive();

            string path = $"{MaterialsDir}/{matName}.mat";
            var shader = Shader.Find("Hanoi/Water") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = false;
            if (mat == null)
            {
                mat = new Material(shader) { name = matName };
                AssetDatabase.CreateAsset(mat, path);
                created = true;
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                forceUpdate = true;
            }

            if (created || forceUpdate || (mat.HasProperty("_NormalMap") && mat.GetTexture("_NormalMap") == null))
            {
                var waveNorm = HanoiEnvironmentTextures.LoadEnvTexture("water_normal", normalMap: true);
                if (waveNorm != null && mat.HasProperty("_NormalMap"))
                {
                    mat.SetTexture("_NormalMap", waveNorm);
                }
                if (mat.HasProperty("_ShallowColor")) mat.SetColor("_ShallowColor", shallow);
                if (mat.HasProperty("_DeepColor")) mat.SetColor("_DeepColor", deep);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", shallow);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.90f);
                mat.enableInstancing = true;
                EditorUtility.SetDirty(mat);
            }

            return mat;
        }

        private static Material EnsureEnvSurfaceMaterial(
            string matName,
            Color fallbackColor,
            Color texturedTint,
            float smoothness,
            string baseTexName,
            Vector2 tiling,
            string normalTexName,
            float normalScale,
            bool forceUpdate)
        {
            EnsureDirectories();
            EnsureUrpPipelineActive();
            string path = $"{MaterialsDir}/{matName}.mat";
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = false;
            if (mat == null)
            {
                mat = new Material(shader) { name = matName };
                AssetDatabase.CreateAsset(mat, path);
                created = true;
            }

            if (created || forceUpdate || mat.GetTexture("_BaseMap") == null)
            {
                var baseTex = HanoiEnvironmentTextures.LoadEnvTexture(baseTexName, normalMap: false);
                if (baseTex != null)
                {
                    mat.SetTexture("_BaseMap", baseTex);
                    mat.SetColor("_BaseColor", texturedTint);
                    mat.mainTextureScale = tiling;
                }
                else
                {
                    mat.SetColor("_BaseColor", fallbackColor);
                }

                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

                if (!string.IsNullOrEmpty(normalTexName))
                {
                    var normTex = HanoiEnvironmentTextures.LoadEnvTexture(normalTexName, normalMap: true);
                    if (normTex != null)
                    {
                        mat.SetTexture("_BumpMap", normTex);
                        mat.SetTextureScale("_BumpMap", tiling);
                        mat.SetFloat("_BumpScale", normalScale);
                        mat.EnableKeyword("_NORMALMAP");
                    }
                }
                mat.enableInstancing = true;
                EditorUtility.SetDirty(mat);
            }

            return mat;
        }

        public static void SetNightLights(float fraction)
        {
            fraction = Mathf.Clamp01(fraction);
            var kit = GetKitMaterial();
            if (kit != null && kit.HasProperty("_NightLights"))
            {
                kit.SetFloat("_NightLights", fraction);
                EditorUtility.SetDirty(kit);
            }
            var glass = GetGlassMaterial();
            if (glass != null && glass.HasProperty("_NightLights"))
            {
                glass.SetFloat("_NightLights", fraction);
                EditorUtility.SetDirty(glass);
            }
        }

        private static void ConfigureKitMaterial(Material kit)
        {
            var tex = LoadAndConfigureTexture("T_HanoiTrim.png", alphaCoverage: true, normalMap: false);
            if (tex != null)
            {
                kit.SetTexture("_BaseMap", tex);
            }
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            kit.SetColor("_BaseColor", isLinear ? Color.white : new Color(0.84f, 0.84f, 0.84f, 1f));

            var regions = LoadTexturedRegions();
            if (kit.HasProperty("_ShutterRect"))
                kit.SetVector("_ShutterRect", regions.Contains("SHUTTER") ? NoRect : new Vector4(0.50146f, 0.62646f, 0.74854f, 0.87354f));
            if (kit.HasProperty("_GlassRect"))
                kit.SetVector("_GlassRect", regions.Contains("GLASSWIN") ? NoRect : new Vector4(0.75146f, 0.62646f, 0.99854f, 0.87354f));
            if (kit.HasProperty("_RollerRect"))
                kit.SetVector("_RollerRect", regions.Contains("ROLLER") ? NoRect : new Vector4(0.00146f, 0.25146f, 0.24854f, 0.49854f));
            if (kit.HasProperty("_DirtMin"))
                kit.SetFloat("_DirtMin", 0.03f);
            if (kit.HasProperty("_DirtMax"))
                kit.SetFloat("_DirtMax", 0.85f);
            if (kit.HasProperty("_DirtyShare"))
                kit.SetFloat("_DirtyShare", 0.15f);
            if (kit.HasProperty("_RailTexMode"))
                kit.SetFloat("_RailTexMode", (regions.Contains("RAIL_BAL") ? 1f : 0f) + (regions.Contains("RAIL_CAGE") ? 2f : 0f));

            EditorUtility.SetDirty(kit);
        }

        private static HashSet<string> LoadTexturedRegions()
        {
            string jsonPath = Path.Combine(Application.dataPath, "Project/Hanoi/Textures/textured_regions.json");
            if (!File.Exists(jsonPath))
            {
                return new HashSet<string>
                {
                    "CONCRETE", "CORRUGATED", "FOLDGATE", "GLASSWIN", "INTERIOR", "PLASTER",
                    "RAIL_BAL", "RAIL_CAGE", "ROOF", "ROOFTOP", "SHUTTER", "SIGN_A", "SIGN_B", "WOODDOOR"
                };
            }
            string raw = File.ReadAllText(jsonPath);
            return raw.Trim('[', ']', ' ', '\n', '\r')
                .Split(',')
                .Select(s => s.Trim().Trim('"'))
                .Where(s => s.Length > 0)
                .ToHashSet();
        }

        private static Material EnsureGroundMaterial(
            string matName,
            Color fallbackColor,
            Color texturedTint,
            float smoothness,
            string baseTexName,
            Vector2 tiling,
            string normalTexName,
            float normalScale,
            string macroTexName,
            Vector2? macroTiling,
            bool forceUpdate)
        {
            EnsureDirectories();
            string path = $"{MaterialsDir}/{matName}.mat";
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = false;
            if (mat == null)
            {
                mat = new Material(shader) { name = matName };
                AssetDatabase.CreateAsset(mat, path);
                created = true;
            }

            if (created || forceUpdate || mat.GetTexture("_BaseMap") == null)
            {
                var baseTex = LoadAndConfigureTexture(baseTexName, alphaCoverage: false, normalMap: false);
                if (baseTex != null)
                {
                    mat.SetTexture("_BaseMap", baseTex);
                    mat.SetColor("_BaseColor", texturedTint);
                    mat.mainTextureScale = tiling;
                }
                else
                {
                    mat.SetColor("_BaseColor", fallbackColor);
                }

                if (mat.HasProperty("_Smoothness"))
                {
                    mat.SetFloat("_Smoothness", smoothness);
                }

                if (!string.IsNullOrEmpty(normalTexName))
                {
                    var normTex = LoadAndConfigureTexture(normalTexName, alphaCoverage: false, normalMap: true);
                    if (normTex != null)
                    {
                        mat.SetTexture("_BumpMap", normTex);
                        mat.SetTextureScale("_BumpMap", tiling);
                        mat.SetFloat("_BumpScale", normalScale);
                        mat.EnableKeyword("_NORMALMAP");
                    }
                }
                else
                {
                    mat.DisableKeyword("_NORMALMAP");
                }

                if (!string.IsNullOrEmpty(macroTexName))
                {
                    var macroTex = LoadAndConfigureTexture(macroTexName, alphaCoverage: false, normalMap: false);
                    if (macroTex != null)
                    {
                        mat.SetTexture("_DetailAlbedoMap", macroTex);
                        mat.SetTextureScale("_DetailAlbedoMap", macroTiling ?? Vector2.one);
                        mat.SetFloat("_DetailAlbedoMapScale", 1f);
                        mat.EnableKeyword("_DETAIL_MULX2");
                    }
                }
                else
                {
                    mat.SetTexture("_DetailAlbedoMap", null);
                    mat.DisableKeyword("_DETAIL_MULX2");
                }

                EditorUtility.SetDirty(mat);
            }

            return mat;
        }

        private static Texture2D LoadAndConfigureTexture(string filename, bool alphaCoverage, bool normalMap)
        {
            if (string.IsNullOrEmpty(filename)) return null;
            string assetPath = $"{TexturesDir}/{filename}";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (tex == null)
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            }
            if (tex == null) return null;

            var imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp != null)
            {
                var wantType = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
                bool dirty = imp.textureType != wantType
                             || (!normalMap && !imp.sRGBTexture)
                             || imp.maxTextureSize != 2048
                             || imp.anisoLevel != 8
                             || !imp.mipmapEnabled
                             || imp.alphaIsTransparency != alphaCoverage
                             || imp.mipMapsPreserveCoverage != alphaCoverage;

                if (dirty)
                {
                    imp.textureType = wantType;
                    if (!normalMap) imp.sRGBTexture = true;
                    imp.maxTextureSize = 2048;
                    imp.anisoLevel = 8;
                    imp.mipmapEnabled = true;
                    imp.wrapMode = TextureWrapMode.Repeat;
                    imp.filterMode = FilterMode.Trilinear;
                    imp.alphaIsTransparency = alphaCoverage;
                    imp.mipMapsPreserveCoverage = alphaCoverage;
                    imp.alphaTestReferenceValue = 0.5f;
                    var ps = imp.GetDefaultPlatformTextureSettings();
                    ps.textureCompression = TextureImporterCompression.CompressedHQ;
                    imp.SetPlatformTextureSettings(ps);
                    imp.SaveAndReimport();
                    tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                }
            }

            return tex;
        }

        public static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true)
        {
            if (_cachedLibrary != null && _cachedLibrary.Count > 0 && _cachedLibrary.All(v => v != null))
            {
                return _cachedLibrary;
            }

            EnsureDirectories();
            var list = LoadPrefabsFromDisk();

            if (list.Count == 0 && ensureImported)
            {
                var kit = GetKitMaterial();
                var glass = GetGlassMaterial();
                ImportLibraryModelsAndPrefabs(kit, glass, forceReimport: false);
                list = LoadPrefabsFromDisk();
            }

            _cachedLibrary = list;
            return _cachedLibrary;
        }

        private static List<BuildingVariant> LoadPrefabsFromDisk()
        {
            var result = new List<BuildingVariant>();
            if (!AssetDatabase.IsValidFolder(PrefabsDir)) return result;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { PrefabsDir });
            foreach (string guid in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (go == null) continue;
                var variant = go.GetComponent<BuildingVariant>();
                if (variant != null) result.Add(variant);
            }
            return result;
        }

        private static void ImportLibraryModelsAndPrefabs(Material kit, Material glass, bool forceReimport)
        {
            string manifestPath = Path.Combine(Application.dataPath, "Project/Hanoi/Library/library.json");
            if (!File.Exists(manifestPath))
            {
                Debug.LogWarning($"[HanoiMaterialManager] Manifest not found at {manifestPath}");
                return;
            }

            var manifest = JsonUtility.FromJson<LibraryManifest>(File.ReadAllText(manifestPath));
            if (manifest?.variants == null || manifest.variants.Length == 0) return;

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var v in manifest.variants)
                {
                    string fbxPath = $"{ModelsDir}/{v.id}.fbx";
                    var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
                    if (imp == null) continue;

                    var remaps = imp.GetExternalObjectMap();
                    bool needsRemap = forceReimport
                                      || imp.importNormals != ModelImporterNormals.Import
                                      || imp.importTangents != ModelImporterTangents.CalculateMikk
                                      || !remaps.Any(kv => kv.Key.name == "M_HanoiKit" && kv.Value == kit);

                    if (needsRemap)
                    {
                        imp.importNormals = ModelImporterNormals.Import;
                        imp.importTangents = ModelImporterTangents.CalculateMikk;
                        imp.importAnimation = false;
                        imp.importCameras = false;
                        imp.importLights = false;
                        imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_HanoiKit"), kit);
                        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_HanoiGlass"), glass);
                        imp.SaveAndReimport();
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (var v in manifest.variants)
            {
                string prefabPath = $"{PrefabsDir}/{v.id}.prefab";
                if (!forceReimport && AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null)
                {
                    continue;
                }

                string fbxPath = $"{ModelsDir}/{v.id}.fbx";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;

                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    SetupLods(go, v.type == "tower" ? TowerLodHeights : TubeLodHeights);
                    var info = go.GetComponent<BuildingVariant>() ?? go.AddComponent<BuildingVariant>();
                    info.variantId = v.id;
                    info.type = v.type;
                    info.archetype = v.archetype;
                    info.floors = v.floors;
                    info.frontage = v.frontage;
                    info.depth = v.depth;
                    info.height = v.height;
                    info.exposed = v.exposed ?? "";
                    info.top = v.top ?? "";
                    info.roofColor = v.roof_color ?? "";
                    info.ground = v.ground ?? "";
                    info.depthScale = v.depth_scale != null && v.depth_scale.Length == 2
                        ? new Vector2(v.depth_scale[0], v.depth_scale[1])
                        : Vector2.one;

                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        private static LODGroup SetupLods(GameObject go, float[] heights)
        {
            var lg = go.GetComponentInChildren<LODGroup>() ?? go.AddComponent<LODGroup>();
            var renderers = go.GetComponentsInChildren<Renderer>();
            int count = Enumerable.Range(0, 8).Count(i => renderers.Any(r => r.name.EndsWith($"_LOD{i}")));
            if (count == 0) return lg;

            var lods = new LOD[count];
            for (int i = 0; i < count; i++)
            {
                float h = i < heights.Length ? heights[i] : heights[heights.Length - 1] * 0.5f;
                lods[i] = new LOD(h, renderers.Where(r => r.name.EndsWith($"_LOD{i}")).ToArray());
            }
            lg.SetLODs(lods);
            lg.fadeMode = LODFadeMode.CrossFade;
            lg.animateCrossFading = true;
            lg.RecalculateBounds();
            return lg;
        }

        /// <summary>
        /// Builds a cached 2-submesh Mesh (submesh 0 = walls/details, submesh 1 = roof faces) from a
        /// library variant's LOD0 mesh, scaled to match a specific lot width (x) and depthScale (z).
        /// Returns a fresh Mesh instance if the lot dimensions are unique, or a cloned mesh safe for
        /// lifecycle Clear().
        /// </summary>
        public static Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ)
        {
            if (variant == null) return null;

            // Find LOD0 MeshFilter inside the prefab
            Mesh sourceMesh = null;
            var mfs = variant.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in mfs)
            {
                if (mf != null && mf.sharedMesh != null && mf.name.EndsWith("_LOD0"))
                {
                    sourceMesh = mf.sharedMesh;
                    break;
                }
            }
            if (sourceMesh == null && mfs.Length > 0)
            {
                sourceMesh = mfs[0].sharedMesh;
            }
            if (sourceMesh == null) return null;

            string key = $"{variant.variantId}_{scaleX:F2}_{scaleZ:F2}";
            if (!_cachedBuildingSubmeshes.TryGetValue(key, out Mesh template) || template == null)
            {
                template = CreateScaledTwoSubmeshMesh(sourceMesh, scaleX, scaleZ);
                template.name = $"{variant.variantId}_Mesh";
                _cachedBuildingSubmeshes[key] = template;
            }

            // Return an independent instance so RoadGeometryGenerator.Clear() can safely DestroyImmediate() it
            return UnityEngine.Object.Instantiate(template);
        }

        private static Mesh CreateScaledTwoSubmeshMesh(Mesh src, float scaleX, float scaleZ)
        {
            Vector3[] srcVerts = src.vertices;
            Vector3[] srcNorms = src.normals;
            Vector4[] srcTangents = src.tangents;
            Vector2[] srcUv0 = src.uv;
            Vector2[] srcUv1 = src.uv2;
            Color32[] srcColors = src.colors32;

            int vCount = srcVerts.Length;
            Vector3[] verts = new Vector3[vCount];
            Vector3[] norms = srcNorms != null && srcNorms.Length == vCount ? new Vector3[vCount] : null;

            Vector3 invScale = new Vector3(1f / Mathf.Max(scaleX, 0.05f), 1f, 1f / Mathf.Max(scaleZ, 0.05f));
            for (int i = 0; i < vCount; i++)
            {
                verts[i] = new Vector3(srcVerts[i].x * scaleX, srcVerts[i].y, srcVerts[i].z * scaleZ);
                if (norms != null)
                {
                    norms[i] = Vector3.Scale(srcNorms[i], invScale).normalized;
                }
            }

            // Collect all triangles and split upward-facing roof surfaces (normal.y > 0.5 and high Y, or UV in ROOF/ROOFTOP) into submesh 1
            Rect roofRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Roof);
            Rect rooftopRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Rooftop);

            var wallTris = new List<int>();
            var roofTris = new List<int>();

            float maxY = 0f;
            for (int i = 0; i < vCount; i++)
            {
                if (verts[i].y > maxY) maxY = verts[i].y;
            }
            float roofThresholdY = Mathf.Max(2.5f, maxY - 3.6f);

            for (int sm = 0; sm < src.subMeshCount; sm++)
            {
                int[] tris = src.GetTriangles(sm);
                for (int t = 0; t < tris.Length; t += 3)
                {
                    int i0 = tris[t];
                    int i1 = tris[t + 1];
                    int i2 = tris[t + 2];

                    bool isRoof = false;
                    if (srcUv0 != null && srcUv0.Length == vCount)
                    {
                        Vector2 uvMid = (srcUv0[i0] + srcUv0[i1] + srcUv0[i2]) / 3f;
                        if (roofRect.Contains(uvMid) || rooftopRect.Contains(uvMid))
                        {
                            isRoof = true;
                        }
                    }
                    if (!isRoof && norms != null)
                    {
                        float ny = (norms[i0].y + norms[i1].y + norms[i2].y) / 3f;
                        float ym = (verts[i0].y + verts[i1].y + verts[i2].y) / 3f;
                        if (ny > 0.65f && ym >= roofThresholdY)
                        {
                            isRoof = true;
                        }
                    }

                    var target = isRoof ? roofTris : wallTris;
                    target.Add(i0);
                    target.Add(i1);
                    target.Add(i2);
                }
            }

            // Guarantee both submeshes are non-empty so subMeshCount == 2 is always valid
            if (roofTris.Count == 0 && wallTris.Count >= 3)
            {
                int last = wallTris.Count - 3;
                roofTris.Add(wallTris[last]);
                roofTris.Add(wallTris[last + 1]);
                roofTris.Add(wallTris[last + 2]);
                wallTris.RemoveRange(last, 3);
            }
            else if (wallTris.Count == 0 && roofTris.Count >= 3)
            {
                int last = roofTris.Count - 3;
                wallTris.Add(roofTris[last]);
                wallTris.Add(roofTris[last + 1]);
                wallTris.Add(roofTris[last + 2]);
                roofTris.RemoveRange(last, 3);
            }

            Mesh dst = new Mesh();
            dst.vertices = verts;
            if (norms != null) dst.normals = norms;
            if (srcTangents != null && srcTangents.Length == vCount) dst.tangents = srcTangents;
            if (srcUv0 != null && srcUv0.Length == vCount) dst.uv = srcUv0;
            if (srcUv1 != null && srcUv1.Length == vCount) dst.uv2 = srcUv1;
            if (srcColors != null && srcColors.Length == vCount) dst.colors32 = srcColors;

            dst.subMeshCount = 2;
            dst.SetTriangles(wallTris, 0);
            dst.SetTriangles(roofTris, 1);
            if (norms == null) dst.RecalculateNormals();
            dst.RecalculateBounds();
            return dst;
        }
    }
}
