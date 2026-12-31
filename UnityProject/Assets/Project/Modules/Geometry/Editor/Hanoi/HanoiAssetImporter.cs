using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Orchestrates importing the Hanoi building, street prop, vehicle, and character libraries.
    /// </summary>
    public static class HanoiAssetImporter
    {
        public static void ImportAndRebuildAll()
        {
            ImportAllV2(forceReimport: true);
            ClearLibraryCache();
        }

        public static void ClearLibraryCache() => HanoiBuildingLibraryImporter.ClearLibraryCache();

        public static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true)
            => HanoiBuildingLibraryImporter.LoadBuildingLibrary(ensureImported);

        [MenuItem("OSM2Unity/Hanoi V2/Import All V2 Assets & Rebuild Prefabs", false, 52)]
        public static void ImportAllV2Menu()
        {
            ImportAllV2(forceReimport: true);
        }

        /// <summary>
        /// Batchmode entry point: -executeMethod Project.Geometry.Editor.Hanoi.HanoiAssetImporter.ImportAllV2BatchMode
        /// </summary>
        public static void ImportAllV2BatchMode()
        {
            ImportAllV2(forceReimport: true);
        }

        /// <summary>
        /// Batchmode entry point: -executeMethod Project.Geometry.Editor.Hanoi.HanoiAssetImporter.ImportProtagonistBatchMode
        /// </summary>
        public static void ImportProtagonistBatchMode()
        {
            EnsureV2Directories();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            HanoiCharacterImporter.ImportProtagonistV2(forceReimport: true);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[HanoiAssetImporter] Completed importing Char_Protagonist_VN (HUST student) material and prefab.");
        }

        public static void ImportAllV2(bool forceReimport)
        {
            EnsureV2Directories();
            HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            ConfigureV2TextureImporters();
            var mats = HanoiMaterialAssetBuilder.BuildOrUpdateV2Materials();

            // Upgrade legacy M_HanoiKit with CC0 weathered plaster normal map so procedural/clipped buildings match V2 PBR
            HanoiSurfaceMaterialBuilder.UpgradeLegacyKitNormalMap();

            ClearLibraryCache();
            HanoiBuildingLibraryImporter.ImportLibraryV2Shophouses(mats, forceReimport);
            HanoiStreetPropsImporter.ImportStreetPropsV2(mats, forceReimport);
            HanoiStreetPropsImporter.ImportVehiclesV2(mats, forceReimport);
            HanoiCharacterImporter.ImportCharactersPS2(forceReimport);
            HanoiCharacterImporter.ImportProtagonistV2(forceReimport);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[HanoiAssetImporter] Completed importing V2 PBR materials, 30 shophouse prefabs, street props, vehicles, 9 PS2 characters, and HUST protagonist.");
        }

        public static void PopulateCatalog(HanoiMaterialCatalog catalog)
        {
            if (catalog == null) return;

            catalog.BuildingLibrary = LoadBuildingLibrary(ensureImported: false);
            HanoiStreetPropsImporter.PopulateStreetPropsAndVehicles(catalog);

            // Upgrade road & sidewalk materials if V2 wet asphalt / paver materials exist
            var wetAsphalt = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Asphalt.mat");
            if (wetAsphalt != null) catalog.AsphaltMaterial = wetAsphalt;
            var sidewalkV2 = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Sidewalk.mat");
            if (sidewalkV2 != null) catalog.SidewalkMaterial = sidewalkV2;

            HanoiCharacterImporter.PopulateCharacters(catalog);
        }

        private static void EnsureV2Directories()
        {
            HanoiMaterialAssetBuilder.EnsureDirectories();
            foreach (string dir in new[]
            {
                HanoiAssetPaths.LibraryDir,
                HanoiAssetPaths.ModelsDir,
                HanoiAssetPaths.PrefabsDir,
                HanoiAssetPaths.MaterialsDir,
                HanoiAssetPaths.TexturesDir,
                HanoiAssetPaths.StreetPropsDir,
                HanoiAssetPaths.StreetPropsModelsDir,
                HanoiAssetPaths.StreetPropsPrefabsDir,
                HanoiAssetPaths.VehiclesDir,
                HanoiAssetPaths.CharactersPS2Dir,
                HanoiAssetPaths.CharactersPS2ModelsDir,
                HanoiAssetPaths.CharactersPS2TexturesDir,
                HanoiAssetPaths.CharactersPS2PrefabsDir
            })
            {
                if (!AssetDatabase.IsValidFolder(dir))
                {
                    string parent = Path.GetDirectoryName(dir).Replace('\\', '/');
                    string leaf = Path.GetFileName(dir);
                    AssetDatabase.CreateFolder(parent, leaf);
                }
            }
        }

        private static void ConfigureV2TextureImporters()
        {
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.TexturesDir)) return;
            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { HanoiAssetPaths.TexturesDir });

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string guid in guids)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                    if (imp == null) continue;

                    string lower = Path.GetFileName(path).ToLowerInvariant();
                    bool dirty = false;

                    if (lower.Contains("_normal"))
                    {
                        if (imp.textureType != TextureImporterType.NormalMap)
                        {
                            imp.textureType = TextureImporterType.NormalMap;
                            dirty = true;
                        }
                    }
                    else if (lower.Contains("_metal_smooth"))
                    {
                        if (imp.sRGBTexture)
                        {
                            imp.sRGBTexture = false;
                            dirty = true;
                        }
                    }
                    else if (lower.Contains("foliage"))
                    {
                        if (!imp.alphaIsTransparency || imp.mipmapEnabled == false)
                        {
                            imp.alphaIsTransparency = true;
                            imp.mipmapEnabled = true;
                            imp.mipMapsPreserveCoverage = true;
                            dirty = true;
                        }
                    }

                    if (imp.anisoLevel < 4)
                    {
                        imp.anisoLevel = 8;
                        dirty = true;
                    }

                    if (dirty) imp.SaveAndReimport();
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        internal static void RemapFbxMaterials(string fbxPath, Dictionary<string, Material> mats, bool forceReimport)
        {
            var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (imp == null) return;

            imp.importNormals = ModelImporterNormals.Import;
            imp.importTangents = ModelImporterTangents.CalculateMikk;
            imp.isReadable = true;
            imp.importAnimation = false;
            imp.importCameras = false;
            imp.importLights = false;
            imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            foreach (var kv in mats)
            {
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            }
            if (forceReimport) imp.SaveAndReimport();
        }

        internal static void SetupLods(GameObject root, float[] heights)
        {
            var byLevel = new SortedDictionary<int, List<Renderer>>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                int lod = 0;
                string n = r.gameObject.name;
                int idx = n.LastIndexOf("_LOD", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && int.TryParse(n.Substring(idx + 4), out int parsed)) lod = parsed;
                if (!byLevel.TryGetValue(lod, out var list)) byLevel[lod] = list = new List<Renderer>();
                list.Add(r);
            }
            if (byLevel.Count < 2) return;

            var group = root.GetComponent<LODGroup>() ?? root.AddComponent<LODGroup>();
            var lods = new LOD[byLevel.Count];
            int k = 0;
            foreach (var kv in byLevel)
            {
                float h = k < heights.Length ? heights[k] : 0.005f;
                lods[k++] = new LOD(h, kv.Value.ToArray());
            }
            group.SetLODs(lods);
            group.fadeMode = LODFadeMode.None;
            group.RecalculateBounds();
        }
    }
}
