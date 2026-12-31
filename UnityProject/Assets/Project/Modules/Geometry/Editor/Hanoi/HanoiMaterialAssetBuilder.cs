using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Editor material asset facade and shared material/texture baker for Hanoi surfaces, buildings, trees, props, and characters.
    /// </summary>
    public static class HanoiMaterialAssetBuilder
    {
        public static void ClearCaches()
        {
            HanoiSurfaceMaterialBuilder.ClearCaches();
            HanoiPropMaterialBuilder.ClearCaches();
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

        public static void RefreshMaterialsForColorSpace() => HanoiSurfaceMaterialBuilder.RefreshMaterialsForColorSpace();
        public static Material GetKitMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetKitMaterial(forceUpdate);
        public static Material GetGlassMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetGlassMaterial(forceUpdate);
        public static Material GetAsphaltMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetAsphaltMaterial(forceUpdate);
        public static Material GetSidewalkMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetSidewalkMaterial(forceUpdate);
        public static Material GetKerbMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetKerbMaterial(forceUpdate);
        public static Material GetWaterLakeMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetWaterLakeMaterial(forceUpdate);
        public static Material GetWaterRiverMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetWaterRiverMaterial(forceUpdate);
        public static Material GetGrassMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetGrassMaterial(forceUpdate);
        public static Material GetParkMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetParkMaterial(forceUpdate);
        public static Material GetFlowerbedMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetFlowerbedMaterial(forceUpdate);
        public static Material GetPlazaMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetPlazaMaterial(forceUpdate);
        public static Material GetParkingMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetParkingMaterial(forceUpdate);
        public static Material GetGroundPlaneMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetGroundPlaneMaterial(forceUpdate);
        public static Material GetShoreKerbMaterial(bool forceUpdate = false) => HanoiSurfaceMaterialBuilder.GetShoreKerbMaterial(forceUpdate);
        public static Material GetTreeBarkMaterial(bool forceUpdate = false) => HanoiPropMaterialBuilder.GetTreeBarkMaterial(forceUpdate);
        public static Material GetTreeFoliageMaterial(bool forceUpdate = false) => HanoiPropMaterialBuilder.GetTreeFoliageMaterial(forceUpdate);
        public static void SetNightLights(float fraction) => HanoiSurfaceMaterialBuilder.SetNightLights(fraction);

        internal static Dictionary<string, Material> BuildOrUpdateV2Materials()
        {
            var dict = new Dictionary<string, Material>(StringComparer.Ordinal);
            HanoiSurfaceMaterialBuilder.AddV2SurfaceMaterials(dict);
            HanoiPropMaterialBuilder.AddV2PropMaterials(dict);
            return dict;
        }

        internal static Material EnsureEnvSurfaceMaterial(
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

        internal static Material CreateOrUpdateSimpleMat(string name, Shader shader, Color baseColor)
        {
            string path = $"{HanoiAssetPaths.MaterialsDir}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        internal static Material CreateOrUpdateVclMat(
            string name, Shader shader,
            string albedo, string normal, string metalSmooth,
            Color baseColor, float bumpScale, float metallic, float smoothness,
            float dirtStrength, float vcStrength,
            string emission = null, Color? emissionColor = null,
            float cutoff = 0.0f, float cullMode = 2.0f)
        {
            var mat = CreateOrUpdateSimpleMat(name, shader, baseColor);
            if (!string.IsNullOrEmpty(albedo)) mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(albedo));
            if (!string.IsNullOrEmpty(normal)) mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normal));
            if (!string.IsNullOrEmpty(metalSmooth)) mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(metalSmooth));
            if (!string.IsNullOrEmpty(emission)) mat.SetTexture("_EmissionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(emission));
            if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bumpScale);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_DirtStrength")) mat.SetFloat("_DirtStrength", dirtStrength);
            if (mat.HasProperty("_VertexColorStrength")) mat.SetFloat("_VertexColorStrength", vcStrength);
            if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", cutoff);
            if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", cullMode);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", emissionColor ?? Color.black);
            mat.renderQueue = cutoff > 0.01f ? 2450 : -1;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        internal static Texture2D LoadAndConfigureTexture(string filename, bool alphaCoverage, bool normalMap)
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
