using System;
using System.Collections.Generic;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Builds and caches Hanoi tree, bark, foliage, street prop, vehicle, and character material assets.
    /// </summary>
    internal static class HanoiPropMaterialBuilder
    {
        internal readonly struct ProtagonistMaterials
        {
            public readonly Material Body;
            public readonly Material Hood;
            public readonly Material Accessories;

            public ProtagonistMaterials(Material body, Material hood, Material accessories)
            {
                Body = body;
                Hood = hood;
                Accessories = accessories;
            }
        }

        private static Material _cachedTreeBarkMat;
        private static Material _cachedTreeFoliageMat;

        internal static void ClearCaches()
        {
            _cachedTreeBarkMat = null;
            _cachedTreeFoliageMat = null;
        }

        internal static Material GetTreeBarkMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedTreeBarkMat != null) return _cachedTreeBarkMat;
            bool isLinear = PlayerSettings.colorSpace == ColorSpace.Linear;
            _cachedTreeBarkMat = HanoiMaterialAssetBuilder.EnsureEnvSurfaceMaterial(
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

        internal static Material GetTreeFoliageMaterial(bool forceUpdate = false)
        {
            if (!forceUpdate && _cachedTreeFoliageMat != null) return _cachedTreeFoliageMat;
            HanoiMaterialAssetBuilder.EnsureDirectories();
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

        internal static void AddV2PropMaterials(Dictionary<string, Material> dict)
        {
            Shader vcl = Shader.Find("Hanoi/VertexColorLit") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader vehShader = Shader.Find("Traffic/VehicleInstanced") ?? Shader.Find("Universal Render Pipeline/Lit");
            string tDir = HanoiAssetPaths.TexturesDir;

            dict["M_V2_TreeBark"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_TreeBark", vcl,
                albedo: $"{tDir}/bark_tropical_albedo.png",
                normal: $"{tDir}/bark_tropical_normal.png",
                metalSmooth: $"{tDir}/bark_tropical_metal_smooth.png",
                baseColor: new Color(0.88f, 0.84f, 0.80f, 1f), bumpScale: 1.15f, metallic: 0.0f, smoothness: 0.22f,
                dirtStrength: 0.15f, vcStrength: 0.0f);

            dict["M_V2_TreeFoliage"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_TreeFoliage", vcl,
                albedo: $"{tDir}/T_TreeFoliage_Albedo.png",
                normal: $"{tDir}/T_TreeFoliage_Normal.png",
                metalSmooth: null,
                baseColor: Color.white, bumpScale: 0.55f, metallic: 0.0f, smoothness: 0.24f,
                dirtStrength: 0.0f, vcStrength: 1.0f, cutoff: 0.42f, cullMode: 0f);

            dict["M_V2_Powerline"] = HanoiMaterialAssetBuilder.CreateOrUpdateVclMat("M_Powerline", vcl,
                albedo: null, normal: null, metalSmooth: null,
                baseColor: new Color(0.08f, 0.08f, 0.09f, 1f), bumpScale: 0.0f, metallic: 0.15f, smoothness: 0.35f,
                dirtStrength: 0.0f, vcStrength: 0.0f, cullMode: 0f);

            dict["M_V2_Vehicle"] = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat("M_Vehicle", vehShader, Color.white);
        }

        internal static Dictionary<string, Material> BuildPs2CharacterMaterials(IReadOnlyList<string> characterNames)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Shader pedLit = Shader.Find("Hanoi/PedestrianLit") ?? urpLit;
            var charMats = new Dictionary<string, Material>(StringComparer.Ordinal);

            // Shared matte PS2 material for Vietnamese accessories (nón lá, mũ bảo hiểm, khẩu trang, balo)
            var accMat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat("M_PS2_VN_Accessories", urpLit, Color.white);
            var accTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.CharactersPS2TexturesDir}/acc_vn_props.png");
            if (accTex != null) accMat.SetTexture("_BaseMap", accTex);
            accMat.SetFloat("_Smoothness", 0.16f);
            accMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(accMat);
            charMats["M_PS2_VN_Accessories"] = accMat;

            for (int i = 0; i < characterNames.Count; i++)
            {
                string cn = characterNames[i];
                string matName = $"M_PS2_{cn}";
                Shader targetShader = cn == "Char_VN_CSGT" ? urpLit : pedLit;
                var mat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat(matName, targetShader, Color.white);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.CharactersPS2TexturesDir}/{cn}.png");
                if (tex != null) mat.SetTexture("_BaseMap", tex);
                mat.SetFloat("_Smoothness", 0.16f);
                mat.SetFloat("_Metallic", 0.0f);
                EditorUtility.SetDirty(mat);
                charMats[matName] = mat;
            }

            return charMats;
        }

        internal static ProtagonistMaterials BuildProtagonistMaterials(
            string matName, string hoodMatName, string accMatName, string texPath, string normPath)
        {
            var normImp = AssetImporter.GetAtPath(normPath) as TextureImporter;
            if (normImp != null && normImp.textureType != TextureImporterType.NormalMap)
            {
                normImp.textureType = TextureImporterType.NormalMap;
                normImp.SaveAndReimport();
            }

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat(matName, urpLit, Color.white);
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex != null) mat.SetTexture("_BaseMap", tex);
            var normTex = AssetDatabase.LoadAssetAtPath<Texture2D>(normPath);
            mat.SetTexture("_BumpMap", normTex);
            if (normTex == null) mat.DisableKeyword("_NORMALMAP");
            else
            {
                mat.SetFloat("_BumpScale", 0.85f);
                mat.EnableKeyword("_NORMALMAP");
            }
            mat.SetFloat("_Smoothness", 0.24f);
            mat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(mat);

            var hoodMat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat(hoodMatName, urpLit, new Color(0.56f, 0.055f, 0.085f, 1f));
            hoodMat.SetFloat("_Smoothness", 0.20f);
            hoodMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(hoodMat);

            var accMat = HanoiMaterialAssetBuilder.CreateOrUpdateSimpleMat(accMatName, urpLit, new Color(0.14f, 0.155f, 0.19f, 1f));
            accMat.SetFloat("_Smoothness", 0.22f);
            accMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(accMat);

            return new ProtagonistMaterials(mat, hoodMat, accMat);
        }
    }
}
