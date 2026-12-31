using System.Collections.Generic;
using System.IO;
using System.Linq;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Builds and caches Hanoi surface, road, water, land, and building/glass material assets.
    /// </summary>
    internal static class HanoiSurfaceMaterialBuilder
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

        internal static void ClearCaches()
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
        }

        internal static void RefreshMaterialsForColorSpace()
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

        internal static Material GetKitMaterial(bool forceUpdate = false)
        {
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
            if (!forceUpdate && _cachedKitMat != null) return _cachedKitMat;

            HanoiMaterialAssetBuilder.EnsureDirectories();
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

        internal static Material GetGlassMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGlassMat != null) return _cachedGlassMat;

            HanoiMaterialAssetBuilder.EnsureDirectories();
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

        internal static Material GetAsphaltMaterial(bool forceUpdate = false)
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

        internal static Material GetSidewalkMaterial(bool forceUpdate = false)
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

        internal static Material GetKerbMaterial(bool forceUpdate = false)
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

        internal static Material GetWaterLakeMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedWaterLakeMat != null) return _cachedWaterLakeMat;
            _cachedWaterLakeMat = EnsureWaterMaterial(
                "M_WaterLake",
                new Color(0.14f, 0.36f, 0.30f, 1f),
                new Color(0.06f, 0.22f, 0.19f, 1f),
                forceUpdate);
            return _cachedWaterLakeMat;
        }

        internal static Material GetWaterRiverMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedWaterRiverMat != null) return _cachedWaterRiverMat;
            _cachedWaterRiverMat = EnsureWaterMaterial(
                "M_WaterRiver",
                new Color(0.24f, 0.33f, 0.27f, 1f),
                new Color(0.14f, 0.22f, 0.19f, 1f),
                forceUpdate);
            return _cachedWaterRiverMat;
        }

        internal static Material GetGrassMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGrassMat != null) return _cachedGrassMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedGrassMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetParkMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedParkMat != null) return _cachedParkMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedParkMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetFlowerbedMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedFlowerbedMat != null) return _cachedFlowerbedMat;
            _cachedFlowerbedMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetPlazaMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedPlazaMat != null) return _cachedPlazaMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedPlazaMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetParkingMaterial(bool forceUpdate = false)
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

        internal static Material GetGroundPlaneMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedGroundPlaneMat != null) return _cachedGroundPlaneMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedGroundPlaneMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetShoreKerbMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedShoreKerbMat != null) return _cachedShoreKerbMat;
            _cachedShoreKerbMat = GetKerbMaterial(forceUpdate);
            return _cachedShoreKerbMat;
        }

        internal static void SetNightLights(float fraction)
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

        internal static void AddV2SurfaceMaterials(Dictionary<string, Material> dict)
        {
            Shader vcl = Shader.Find("Hanoi/VertexColorLit") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader wetRoad = Shader.Find("Hanoi/RoadWetPBR") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            string tDir = HanoiAssetPaths.TexturesDir;

            // Keep source material IDs embedded in the FBX, but update the canonical Unity assets.
            dict["M_V2_Plaster"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Plaster", vcl,
                albedo: $"{tDir}/plaster_weathered_albedo.png",
                normal: $"{tDir}/plaster_weathered_normal.png",
                metalSmooth: $"{tDir}/plaster_weathered_metal_smooth.png",
                baseColor: new Color(1.25f, 1.23f, 1.18f, 1f), bumpScale: 0.75f, metallic: 0.0f, smoothness: 0.30f,
                dirtStrength: 0.32f, vcStrength: 1.0f);

            dict["M_V2_Signage"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Signage", vcl,
                albedo: $"{tDir}/T_SignageVN_Albedo.png",
                normal: $"{tDir}/T_SignageVN_Normal.png",
                metalSmooth: null,
                emission: $"{tDir}/T_SignageVN_Emission.png",
                emissionColor: new Color(1.05f, 1.05f, 1.0f, 1f),
                baseColor: Color.white, bumpScale: 0.65f, metallic: 0.15f, smoothness: 0.58f,
                dirtStrength: 0.12f, vcStrength: 0.0f);

            dict["M_V2_Awning"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Awning", vcl,
                albedo: $"{tDir}/T_AwningVN_Albedo.png",
                normal: $"{tDir}/T_AwningVN_Normal.png",
                metalSmooth: null,
                baseColor: Color.white, bumpScale: 0.70f, metallic: 0.0f, smoothness: 0.25f,
                dirtStrength: 0.22f, vcStrength: 0.0f, cullMode: 0f);

            dict["M_V2_MetalTrim"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_MetalTrim", vcl,
                albedo: $"{tDir}/concrete_raw_albedo.png",
                normal: $"{tDir}/concrete_raw_normal.png",
                metalSmooth: $"{tDir}/concrete_raw_metal_smooth.png",
                baseColor: new Color(1.22f, 1.22f, 1.22f, 1f), bumpScale: 0.30f, metallic: 0.25f, smoothness: 0.48f,
                dirtStrength: 0.14f, vcStrength: 1.0f);

            dict["M_V2_Glass"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Glass", vcl,
                albedo: null, normal: null, metalSmooth: null,
                baseColor: new Color(0.55f, 0.64f, 0.72f, 1f), bumpScale: 0.0f, metallic: 0.15f, smoothness: 0.92f,
                dirtStrength: 0.05f, vcStrength: 1.0f);

            dict["M_V2_Roof"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Roof", vcl,
                albedo: $"{tDir}/terracotta_roof_albedo.png",
                normal: $"{tDir}/terracotta_roof_normal.png",
                metalSmooth: $"{tDir}/terracotta_roof_metal_smooth.png",
                baseColor: Color.white, bumpScale: 1.0f, metallic: 0.12f, smoothness: 0.38f,
                dirtStrength: 0.30f, vcStrength: 0.85f);

            dict["M_V2_Interior"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Interior", vcl,
                albedo: $"{tDir}/T_InteriorShop_Albedo.png",
                normal: null, metalSmooth: null,
                emission: $"{tDir}/T_InteriorShop_Emission.png",
                emissionColor: new Color(1.15f, 1.02f, 0.84f, 1f),
                baseColor: Color.white, bumpScale: 0.0f, metallic: 0.0f, smoothness: 0.30f,
                dirtStrength: 0.0f, vcStrength: 0.0f);

            // Wet-reflective PBR Asphalt & CC0 Concrete Paver Sidewalk
            var asphaltMat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat("M_Asphalt", wetRoad, new Color(1.12f, 1.14f, 1.18f, 1f));
            var asphaltAlb = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/asphalt_worn_albedo.png");
            var asphaltNorm = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/asphalt_worn_normal.png");
            var asphaltMs = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/asphalt_worn_metal_smooth.png");
            if (asphaltAlb != null) { asphaltMat.SetTexture("_BaseMap", asphaltAlb); asphaltMat.SetTextureScale("_BaseMap", new Vector2(0.28f, 0.28f)); }
            if (asphaltNorm != null) asphaltMat.SetTexture("_BumpMap", asphaltNorm);
            if (asphaltMs != null) asphaltMat.SetTexture("_MetallicGlossMap", asphaltMs);
            if (asphaltMat.HasProperty("_BumpScale")) asphaltMat.SetFloat("_BumpScale", 0.55f);
            if (asphaltMat.HasProperty("_Smoothness")) asphaltMat.SetFloat("_Smoothness", 0.34f);
            if (asphaltMat.HasProperty("_Wetness")) asphaltMat.SetFloat("_Wetness", 0.58f);
            if (asphaltMat.HasProperty("_PuddleScale")) asphaltMat.SetFloat("_PuddleScale", 0.075f);
            EditorUtility.SetDirty(asphaltMat);
            dict["M_V2_AsphaltWet"] = asphaltMat;

            var swMat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat("M_Sidewalk", urpLit, new Color(0.84f, 0.84f, 0.82f, 1f));
            var swAlb = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/sidewalk_paver_albedo.png");
            var swNorm = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/sidewalk_paver_normal.png");
            var swMs = AssetDatabase.LoadAssetAtPath<Texture2D>($"{tDir}/sidewalk_paver_metal_smooth.png");
            if (swAlb != null) { swMat.SetTexture("_BaseMap", swAlb); swMat.SetTextureScale("_BaseMap", new Vector2(0.45f, 0.45f)); }
            if (swNorm != null) { swMat.SetTexture("_BumpMap", swNorm); swMat.EnableKeyword("_NORMALMAP"); swMat.SetFloat("_BumpScale", 0.65f); }
            if (swMs != null) { swMat.SetTexture("_MetallicGlossMap", swMs); swMat.EnableKeyword("_METALLICSPECGLOSSMAP"); }
            swMat.SetFloat("_Smoothness", 0.34f);
            swMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(swMat);
            dict["M_V2_Sidewalk"] = swMat;
        }

        internal static void UpgradeLegacyKitNormalMap()
        {
            var kit = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_HanoiKit.mat");
            var plasterNorm = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.TexturesDir}/plaster_weathered_normal.png");
            if (kit != null && plasterNorm != null && kit.HasProperty("_BumpMap"))
            {
                kit.SetTexture("_BumpMap", plasterNorm);
                kit.SetFloat("_BumpScale", 0.55f);
                kit.SetFloat("_BumpTiling", 0.35f);
                EditorUtility.SetDirty(kit);
            }
        }

        private static Material EnsureWaterMaterial(string matName, Color shallow, Color deep, bool forceUpdate)
        {
            HanoiMaterialAssetBuilder.EnsureDirectories();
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

        private static void ConfigureKitMaterial(Material kit)
        {
            var tex = HanoiMaterialAssetBuilder.LoadAndConfigureTexture("T_HanoiTrim.png", alphaCoverage: true, normalMap: false);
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
            HanoiMaterialAssetBuilder.EnsureDirectories();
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
                var baseTex = HanoiMaterialAssetBuilder.LoadAndConfigureTexture(baseTexName, alphaCoverage: false, normalMap: false);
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
                    var normTex = HanoiMaterialAssetBuilder.LoadAndConfigureTexture(normalTexName, alphaCoverage: false, normalMap: true);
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
                    var macroTex = HanoiMaterialAssetBuilder.LoadAndConfigureTexture(macroTexName, alphaCoverage: false, normalMap: false);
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
    }
}
