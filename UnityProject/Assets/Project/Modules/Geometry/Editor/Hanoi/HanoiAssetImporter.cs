using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Editor FBX importer and Prefab builder for the 83-variant Hanoi architectural library.
    /// </summary>
    public static class HanoiAssetImporter
    {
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

        private static List<BuildingVariant> _cachedLibrary;

        public static void ClearLibraryCache()
        {
            _cachedLibrary = null;
        }

        [MenuItem("OSM2Unity/Hanoi Building Library/Import & Rebuild Prefab Library", false, 50)]
        public static void ImportAndRebuildAll()
        {
            HanoiMaterialManager.ClearRuntimeCaches();
            HanoiMaterialAssetBuilder.EnsureDirectories();
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
            AssetDatabase.ImportAsset($"{HanoiAssetPaths.HanoiRoot}/Shaders/HanoiBuilding.shader", ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset($"{HanoiAssetPaths.HanoiRoot}/Shaders/HanoiWindow.shader", ImportAssetOptions.ForceUpdate);
            var kit = HanoiMaterialAssetBuilder.GetKitMaterial(forceUpdate: true);
            var glass = HanoiMaterialAssetBuilder.GetGlassMaterial(forceUpdate: true);
            HanoiMaterialAssetBuilder.GetAsphaltMaterial(forceUpdate: true);
            HanoiMaterialAssetBuilder.GetSidewalkMaterial(forceUpdate: true);
            HanoiMaterialAssetBuilder.GetKerbMaterial(forceUpdate: true);

            ImportLibraryModelsAndPrefabs(kit, glass, forceReimport: true);
            AssetDatabase.SaveAssets();
            Debug.Log("[HanoiAssetImporter] Completed importing Hanoi materials and building prefab library.");
        }

        public static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true)
        {
            if (_cachedLibrary != null && _cachedLibrary.Count > 0 && _cachedLibrary.All(v => v != null))
            {
                return _cachedLibrary;
            }

            HanoiMaterialAssetBuilder.EnsureDirectories();
            var list = LoadPrefabsFromDisk();

            if (list.Count == 0 && ensureImported)
            {
                var kit = HanoiMaterialAssetBuilder.GetKitMaterial();
                var glass = HanoiMaterialAssetBuilder.GetGlassMaterial();
                ImportLibraryModelsAndPrefabs(kit, glass, forceReimport: false);
                list = LoadPrefabsFromDisk();
            }

            _cachedLibrary = list;
            return _cachedLibrary;
        }

        private static List<BuildingVariant> LoadPrefabsFromDisk()
        {
            var result = new List<BuildingVariant>();
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.PrefabsDir)) return result;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { HanoiAssetPaths.PrefabsDir });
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

        public static void ImportLibraryModelsAndPrefabs(Material kit, Material glass, bool forceReimport)
        {
            string manifestPath = Path.Combine(Application.dataPath, "Project/Hanoi/Library/library.json");
            if (!File.Exists(manifestPath))
            {
                Debug.LogWarning($"[HanoiAssetImporter] Manifest not found at {manifestPath}");
                return;
            }

            var manifest = JsonUtility.FromJson<LibraryManifest>(File.ReadAllText(manifestPath));
            if (manifest?.variants == null || manifest.variants.Length == 0) return;

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var v in manifest.variants)
                {
                    string fbxPath = $"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx";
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
                string prefabPath = $"{HanoiAssetPaths.PrefabsDir}/{v.id}.prefab";
                if (!forceReimport && AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null)
                {
                    continue;
                }

                string fbxPath = $"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;

                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    SetupLods(go, v.type == "tower" ? HanoiAssetPaths.TowerLodHeights : HanoiAssetPaths.TubeLodHeights);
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
    }
}
