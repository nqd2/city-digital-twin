using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using Project.Geometry.Unity;
using Project.Visualization.Player;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Imports rigged Hanoi PS2 pedestrian characters and the HUST protagonist prefab.
    /// </summary>
    internal static class HanoiCharacterImporter
    {
        private static readonly string[] Ps2CharacterNames =
        {
            "Char_VN_XeOm",
            "Char_VN_NonLa",
            "Char_VN_CSGT",
            "Char_PS2_YoungWoman_VN",
            "Char_PS2_OfficeGuy_VN",
            "Char_PS2_Mom_VN",
            "Char_PS2_Businesswoman_VN",
            "Char_PS2_Skater_VN",
            "Char_PS2_Grandma_VN"
        };

        internal static void ImportCharactersPS2(bool forceReimport)
        {
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.CharactersPS2ModelsDir)) return;

            var charMats = HanoiPropMaterialBuilder.BuildPs2CharacterMaterials(Ps2CharacterNames);

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string cn in Ps2CharacterNames)
                {
                    string fbxPath = $"{HanoiAssetPaths.CharactersPS2ModelsDir}/{cn}.fbx";
                    var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
                    if (imp == null) continue;

                    imp.animationType = ModelImporterAnimationType.Generic;
                    imp.importAnimation = true;
                    imp.importCameras = false;
                    imp.importLights = false;
                    imp.importNormals = ModelImporterNormals.Import;
                    imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                    foreach (var kv in charMats)
                    {
                        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
                    }

                    // Ensure all Mixamo clips loop cleanly
                    var defClips = imp.defaultClipAnimations;
                    if (defClips != null && defClips.Length > 0)
                    {
                        for (int c = 0; c < defClips.Length; c++)
                        {
                            defClips[c].loopTime = true;
                        }
                        imp.clipAnimations = defClips;
                    }

                    if (forceReimport) imp.SaveAndReimport();
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (string cn in Ps2CharacterNames)
            {
                string fbxPath = $"{HanoiAssetPaths.CharactersPS2ModelsDir}/{cn}.fbx";
                string prefabPath = $"{HanoiAssetPaths.CharactersPS2PrefabsDir}/{cn}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;

                // Collect imported Mixamo clips by name
                var allAssets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
                AnimationClip idle = null, walk = null, sit = null, talk = null;
                foreach (var a in allAssets)
                {
                    if (a is AnimationClip clip && !clip.name.StartsWith("__preview__", StringComparison.Ordinal))
                    {
                        string lower = clip.name.ToLowerInvariant();
                        if (lower.Contains("walk")) walk = clip;
                        else if (lower.Contains("sit")) sit = clip;
                        else if (lower.Contains("talk")) talk = clip;
                        else if (lower.Contains("idle")) idle = clip;
                    }
                }

                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    var actor = go.GetComponent<Ps2PedestrianActor>() ?? go.AddComponent<Ps2PedestrianActor>();
                    actor.IdleClip = idle;
                    actor.WalkClip = walk ?? idle;
                    actor.SitIdleClip = sit ?? idle;
                    actor.TalkClip = talk ?? idle;

                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        internal static void ImportProtagonistV2(bool forceReimport)
        {
            const string charId = "Char_Protagonist_VN";
            const string matName = "M_Protagonist_HUST";
            const string hoodMatName = "M_Protagonist_HUST_Hood";
            const string accMatName = "M_Protagonist_HUST_Acc";
            string fbxPath = $"{HanoiAssetPaths.ProtagonistModelsDir}/{charId}.fbx";
            string texPath = $"{HanoiAssetPaths.ProtagonistTexturesDir}/Char_Protagonist_HUST.png";
            string normPath = $"{HanoiAssetPaths.ProtagonistTexturesDir}/Char_Protagonist_HUST_Normal.png";
            string prefabPath = $"{HanoiAssetPaths.ProtagonistPrefabsDir}/{charId}.prefab";

            if (!File.Exists(Path.Combine(Path.GetFullPath(Path.Combine(Application.dataPath, "..")), fbxPath)))
                return;

            var mats = HanoiPropMaterialBuilder.BuildProtagonistMaterials(
                matName, hoodMatName, accMatName, texPath, normPath);

            var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (imp != null)
            {
                imp.animationType = ModelImporterAnimationType.Generic;
                imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                imp.importAnimation = true;
                imp.importCameras = false;
                imp.importLights = false;
                imp.importNormals = ModelImporterNormals.Import;
                imp.importTangents = ModelImporterTangents.CalculateMikk;
                imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), matName), mats.Body);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), hoodMatName), mats.Hood);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), accMatName), mats.Accessories);

                var defClips = imp.defaultClipAnimations;
                if (defClips != null && defClips.Length > 0)
                {
                    for (int c = 0; c < defClips.Length; c++)
                    {
                        string lower = defClips[c].name.ToLowerInvariant();
                        defClips[c].loopTime = !(lower.Contains("jump") || lower.Contains("stumble"));
                    }
                    imp.clipAnimations = defClips;
                }
                if (forceReimport) imp.SaveAndReimport();
            }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (model == null) return;

            var allAssets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
            AnimationClip idle = null, walk = null, run = null, jump = null, stumble = null;
            foreach (var a in allAssets)
            {
                if (a is AnimationClip clip && !clip.name.StartsWith("__preview__", StringComparison.Ordinal))
                {
                    string lower = clip.name.ToLowerInvariant();
                    if (lower.Contains("stumble") || lower.Contains("hit")) stumble = clip;
                    else if (lower.Contains("jump")) jump = clip;
                    else if (lower.Contains("run")) run = clip;
                    else if (lower.Contains("walk")) walk = clip;
                    else if (lower.Contains("idle")) idle = clip;
                }
            }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            try
            {
                var anim = go.GetComponent<ThirdPersonLocomotionAnimator>() ?? go.AddComponent<ThirdPersonLocomotionAnimator>();
                anim.IdleClip = idle;
                anim.WalkClip = walk ?? idle;
                anim.RunClip = run ?? walk ?? idle;
                anim.JumpClip = jump ?? idle;
                anim.HitStumbleClip = stumble ?? idle;

                PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                Debug.Log($"[HanoiAssetImporter] Saved {prefabPath} (Idle={idle != null}, Walk={walk != null}, Run={run != null}, Jump={jump != null}, Stumble={stumble != null}).");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        internal static void PopulateCharacters(HanoiMaterialCatalog catalog)
        {
            // Load rigged PS2 pedestrians & traffic police prefabs
            catalog.CharacterPrefabsPS2 = new List<GameObject>();
            catalog.TrafficPolicePrefabPS2 = null;
            foreach (string cn in Ps2CharacterNames)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.CharactersPS2PrefabsDir}/{cn}.prefab");
                if (go == null) continue;
                if (cn == "Char_VN_CSGT")
                {
                    catalog.TrafficPolicePrefabPS2 = go;
                }
                else
                {
                    catalog.CharacterPrefabsPS2.Add(go);
                }
            }

            catalog.ProtagonistPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"{HanoiAssetPaths.ProtagonistPrefabsDir}/Char_Protagonist_VN.prefab");
        }
    }
}
