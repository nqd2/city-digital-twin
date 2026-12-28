using System.Collections.Generic;
using System.IO;
using System.Linq;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Editor material asset baker &amp; cache for Hanoi shaders, trim sheet, road, water, land, and tree materials.
    /// </summary>
    public static class HanoiMaterialAssetBuilder
    {
        private static readonly Vector4 NoRect = new Vector4(-2f, -2f, -1f, -1f);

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

        public static void ClearCaches()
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
        }

        public static void EnsureDirectories()
        {
            foreach (var d in new[]
            {
                HanoiAssetPaths.HanoiRoot,
                HanoiAssetPaths.TexturesDir,
                HanoiAssetPaths.MaterialsDir,
                HanoiAssetPaths.LibraryDir,
                HanoiAssetPaths.ModelsDir,
                HanoiAssetPaths.PrefabsDir,
                HanoiAssetPaths.RenderingDir
            })
            {
                if (!AssetDatabase.IsValidFolder(d))
                {
                    string parent = Path.GetDirectoryName(d).Replace('\\', '/');
                    string name = Path.GetFileName(d);
                    AssetDatabase.CreateFolder(parent, name);
                }
            }
        }

        public static void RefreshMaterialsForColorSpace()
        {
            var asphalt = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Asphalt.mat");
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

        public static Material GetKitMaterial(bool forceUpdate = false)
        {
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
            if (!forceUpdate && _cachedKitMat != null) return _cachedKitMat;

            EnsureDirectories();
            string path = $"{HanoiAssetPaths.MaterialsDir}/M_HanoiKit.mat";
            var shader = Shader.Find("Hanoi/Building");
            if (shader == null)
            {
                Debug.LogWarning("[HanoiMaterialAssetBuilder] Shader 'Hanoi/Building' not found; falling back to URP Lit.");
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
            string path = $"{HanoiAssetPaths.MaterialsDir}/M_HanoiGlass.mat";
            var shader = Shader.Find("Hanoi/Window") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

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
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();

            string path = $"{HanoiAssetPaths.MaterialsDir}/M_TreeFoliage.mat";
            var shader = Shader.Find("Hanoi/VertexColorLit") ?? Shader.Find("Hanoi/Foliage") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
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
                var leafTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.TexturesDir}/T_TreeFoliage_Albedo.png")
                              ?? HanoiEnvironmentTextures.LoadEnvTexture("foliage_leaf_atlas", normalMap: false, alphaCoverage: true);
                var leafNorm = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.TexturesDir}/T_TreeFoliage_Normal.png");
                if (leafTex != null) mat.SetTexture("_BaseMap", leafTex);
                if (leafNorm != null && mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", leafNorm);
                mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.42f);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.24f);
                mat.enableInstancing = true;
                EditorUtility.SetDirty(mat);
            }

            _cachedTreeFoliageMat = mat;
            return _cachedTreeFoliageMat;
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

        private static Material EnsureWaterMaterial(string matName, Color shallow, Color deep, bool forceUpdate)
        {
            EnsureDirectories();
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();

            string path = $"{HanoiAssetPaths.MaterialsDir}/{matName}.mat";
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
                if (waveNorm != null && mat.HasProperty("_NormalMap")) mat.SetTexture("_NormalMap", waveNorm);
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
            string matName, Color fallbackColor, Color texturedTint, float smoothness,
            string baseTexName, Vector2 tiling, string normalTexName, float normalScale, bool forceUpdate)
        {
            EnsureDirectories();
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
            string path = $"{HanoiAssetPaths.MaterialsDir}/{matName}.mat";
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

        private static void ConfigureKitMaterial(Material kit)
        {
            var tex = LoadAndConfigureTexture("T_HanoiTrim.png", alphaCoverage: true, normalMap: false);
            if (tex != null) kit.SetTexture("_BaseMap", tex);
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            kit.SetColor("_BaseColor", isLinear ? Color.white : new Color(0.84f, 0.84f, 0.84f, 1f));

            var regions = LoadTexturedRegions();
            if (kit.HasProperty("_ShutterRect"))
                kit.SetVector("_ShutterRect", regions.Contains("SHUTTER") ? NoRect : new Vector4(0.50146f, 0.62646f, 0.74854f, 0.87354f));
            if (kit.HasProperty("_GlassRect"))
                kit.SetVector("_GlassRect", regions.Contains("GLASSWIN") ? NoRect : new Vector4(0.75146f, 0.62646f, 0.99854f, 0.87354f));
            if (kit.HasProperty("_RollerRect"))
                kit.SetVector("_RollerRect", regions.Contains("ROLLER") ? NoRect : new Vector4(0.00146f, 0.25146f, 0.24854f, 0.49854f));
            if (kit.HasProperty("_DirtMin")) kit.SetFloat("_DirtMin", 0.03f);
            if (kit.HasProperty("_DirtMax")) kit.SetFloat("_DirtMax", 0.85f);
            if (kit.HasProperty("_DirtyShare")) kit.SetFloat("_DirtyShare", 0.15f);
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
            string matName, Color fallbackColor, Color texturedTint, float smoothness,
            string baseTexName, Vector2 tiling, string normalTexName, float normalScale,
            string macroTexName, Vector2? macroTiling, bool forceUpdate)
        {
            EnsureDirectories();
            string path = $"{HanoiAssetPaths.MaterialsDir}/{matName}.mat";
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

                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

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
            string assetPath = $"{HanoiAssetPaths.TexturesDir}/{filename}";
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
    }
}
