using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Project.Configuration.Hanoi;
using Project.Geometry.Unity;
using Project.Visualization.Player;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Imports the Hanoi building, street prop, vehicle and character libraries.
    /// </summary>
    public static class HanoiAssetImporter
    {
        private static List<BuildingVariant> _cachedLibrary;

        public static void ImportAndRebuildAll()
        {
            ImportAllV2(forceReimport: true);
            ClearLibraryCache();
        }

        public static void ClearLibraryCache()
        {
            _cachedLibrary = null;
        }

        public static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true)
        {
            if (_cachedLibrary != null && _cachedLibrary.Count > 0)
            {
                bool valid = true;
                for (int i = 0; i < _cachedLibrary.Count; i++)
                {
                    if (_cachedLibrary[i] == null) { valid = false; break; }
                }
                if (valid) return _cachedLibrary;
            }

            _cachedLibrary = LoadPrefabsInFolder<BuildingVariant>(HanoiAssetPaths.PrefabsDir);
            if ((_cachedLibrary == null || _cachedLibrary.Count == 0) && ensureImported)
            {
                ImportAllV2(forceReimport: false);
                _cachedLibrary = LoadPrefabsInFolder<BuildingVariant>(HanoiAssetPaths.PrefabsDir);
            }
            return _cachedLibrary ?? new List<BuildingVariant>();
        }
        [Serializable]
        private class LibraryV2Manifest
        {
            public int version;
            public VariantV2Entry[] variants;
        }

        [Serializable]
        private class VariantV2Entry
        {
            public string id, type, archetype, file;
            public int floors, lods;
            public float frontage, depth, height;
            public string exposed, top, ground;
            public float[] depth_scale;
        }

        private static readonly string[] TreeModelNames =
        {
            "Tree_XaCu_01", "Tree_BangLang_02", "Tree_Phuong_03", "Tree_SaoDen_04"
        };

        private static readonly string[] SinglePropModelNames =
        {
            "Pole_StreetLamp_Arterial",
            "Pole_Utility_Alley",
            "Prop_Scooter_Parked_A",
            "Prop_Scooter_Parked_B",
            "Prop_Umbrella_Stall",
            "Prop_PlasticStools_Cluster",
            "Prop_TrashBin_VN",
            "Prop_TrafficSign_VN",
            "Prop_PlanterBox"
        };

        private static readonly string[] VehicleModelNames =
        {
            "Veh_Motorbike", "Veh_Sedan", "Veh_Truck", "Veh_Bus"
        };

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
            ImportProtagonistV2(forceReimport: true);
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
            var mats = BuildOrUpdateV2Materials();

            // Upgrade legacy M_HanoiKit with CC0 weathered plaster normal map so procedural/clipped buildings match V2 PBR
            UpgradeLegacyKitNormalMap();

            ClearLibraryCache();
            ImportLibraryV2Shophouses(mats, forceReimport);
            ImportStreetPropsV2(mats, forceReimport);
            ImportVehiclesV2(mats, forceReimport);
            ImportCharactersPS2(forceReimport);
            ImportProtagonistV2(forceReimport);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[HanoiAssetImporter] Completed importing V2 PBR materials, 30 shophouse prefabs, street props, vehicles, 9 PS2 characters, and HUST protagonist.");
        }

        public static void PopulateCatalog(HanoiMaterialCatalog catalog)
        {
            if (catalog == null) return;

            catalog.BuildingLibrary = LoadBuildingLibrary(ensureImported: false);

            catalog.TreePrefabs = new List<GameObject>();
            foreach (string name in TreeModelNames)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab");
                if (go != null) catalog.TreePrefabs.Add(go);
            }

            catalog.StreetLampArterialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Pole_StreetLamp_Arterial.prefab");
            catalog.UtilityPoleAlleyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Pole_Utility_Alley.prefab");
            catalog.PlanterBoxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/Prop_PlanterBox.prefab");

            catalog.ScooterPrefabs = new List<GameObject>();
            foreach (string sc in new[] { "Prop_Scooter_Parked_A", "Prop_Scooter_Parked_B" })
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{sc}.prefab");
                if (go != null) catalog.ScooterPrefabs.Add(go);
            }

            catalog.SidewalkClutterPrefabs = new List<GameObject>();
            foreach (string pr in new[] { "Prop_Umbrella_Stall", "Prop_PlasticStools_Cluster", "Prop_TrashBin_VN", "Prop_TrafficSign_VN" })
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{HanoiAssetPaths.StreetPropsPrefabsDir}/{pr}.prefab");
                if (go != null) catalog.SidewalkClutterPrefabs.Add(go);
            }

            catalog.PowerlineMaterial = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Powerline.mat");

            // Load normalized 3D traffic vehicle meshes
            catalog.MotorbikeMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Motorbike.fbx");
            catalog.SedanMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Sedan.fbx");
            catalog.TruckMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Truck.fbx");
            catalog.BusMesh = LoadFirstMesh($"{HanoiAssetPaths.VehiclesDir}/Veh_Bus.fbx");

            // Upgrade road & sidewalk materials if V2 wet asphalt / paver materials exist
            var wetAsphalt = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Asphalt.mat");
            if (wetAsphalt != null) catalog.AsphaltMaterial = wetAsphalt;
            var sidewalkV2 = AssetDatabase.LoadAssetAtPath<Material>($"{HanoiAssetPaths.MaterialsDir}/M_Sidewalk.mat");
            if (sidewalkV2 != null) catalog.SidewalkMaterial = sidewalkV2;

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

        private static Mesh LoadFirstMesh(string fbxPath)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
            if (assets == null) return null;
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is Mesh m) return m;
            }
            return null;
        }

        private static List<T> LoadPrefabsInFolder<T>(string folder) where T : Component
        {
            var list = new List<T>();
            if (!AssetDatabase.IsValidFolder(folder)) return list;
            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { folder });
            Array.Sort(guids, StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null && go.TryGetComponent<T>(out var comp))
                {
                    list.Add(comp);
                }
            }
            list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return list;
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

        private static Dictionary<string, Material> BuildOrUpdateV2Materials()
        {
            var dict = new Dictionary<string, Material>(StringComparer.Ordinal);
            Shader vcl = Shader.Find("Hanoi/VertexColorLit") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader wetRoad = Shader.Find("Hanoi/RoadWetPBR") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader vehShader = Shader.Find("Traffic/VehicleInstanced") ?? Shader.Find("Universal Render Pipeline/Lit");
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");

            string tDir = HanoiAssetPaths.TexturesDir;

            // Keep source material IDs embedded in the FBX, but update the canonical Unity assets.
            dict["M_V2_Plaster"] = CreateOrUpdateVclMat("M_Plaster", vcl,
                albedo: $"{tDir}/plaster_weathered_albedo.png",
                normal: $"{tDir}/plaster_weathered_normal.png",
                metalSmooth: $"{tDir}/plaster_weathered_metal_smooth.png",
                baseColor: new Color(1.25f, 1.23f, 1.18f, 1f), bumpScale: 0.75f, metallic: 0.0f, smoothness: 0.30f,
                dirtStrength: 0.32f, vcStrength: 1.0f);

            dict["M_V2_Signage"] = CreateOrUpdateVclMat("M_Signage", vcl,
                albedo: $"{tDir}/T_SignageVN_Albedo.png",
                normal: $"{tDir}/T_SignageVN_Normal.png",
                metalSmooth: null,
                emission: $"{tDir}/T_SignageVN_Emission.png",
                emissionColor: new Color(1.05f, 1.05f, 1.0f, 1f),
                baseColor: Color.white, bumpScale: 0.65f, metallic: 0.15f, smoothness: 0.58f,
                dirtStrength: 0.12f, vcStrength: 0.0f);

            dict["M_V2_Awning"] = CreateOrUpdateVclMat("M_Awning", vcl,
                albedo: $"{tDir}/T_AwningVN_Albedo.png",
                normal: $"{tDir}/T_AwningVN_Normal.png",
                metalSmooth: null,
                baseColor: Color.white, bumpScale: 0.70f, metallic: 0.0f, smoothness: 0.25f,
                dirtStrength: 0.22f, vcStrength: 0.0f, cullMode: 0f);

            dict["M_V2_MetalTrim"] = CreateOrUpdateVclMat("M_MetalTrim", vcl,
                albedo: $"{tDir}/concrete_raw_albedo.png",
                normal: $"{tDir}/concrete_raw_normal.png",
                metalSmooth: $"{tDir}/concrete_raw_metal_smooth.png",
                baseColor: new Color(1.22f, 1.22f, 1.22f, 1f), bumpScale: 0.30f, metallic: 0.25f, smoothness: 0.48f,
                dirtStrength: 0.14f, vcStrength: 1.0f);

            dict["M_V2_Glass"] = CreateOrUpdateVclMat("M_Glass", vcl,
                albedo: null, normal: null, metalSmooth: null,
                baseColor: new Color(0.55f, 0.64f, 0.72f, 1f), bumpScale: 0.0f, metallic: 0.15f, smoothness: 0.92f,
                dirtStrength: 0.05f, vcStrength: 1.0f);

            dict["M_V2_Roof"] = CreateOrUpdateVclMat("M_Roof", vcl,
                albedo: $"{tDir}/terracotta_roof_albedo.png",
                normal: $"{tDir}/terracotta_roof_normal.png",
                metalSmooth: $"{tDir}/terracotta_roof_metal_smooth.png",
                baseColor: Color.white, bumpScale: 1.0f, metallic: 0.12f, smoothness: 0.38f,
                dirtStrength: 0.30f, vcStrength: 0.85f);

            dict["M_V2_Interior"] = CreateOrUpdateVclMat("M_Interior", vcl,
                albedo: $"{tDir}/T_InteriorShop_Albedo.png",
                normal: null, metalSmooth: null,
                emission: $"{tDir}/T_InteriorShop_Emission.png",
                emissionColor: new Color(1.15f, 1.02f, 0.84f, 1f),
                baseColor: Color.white, bumpScale: 0.0f, metallic: 0.0f, smoothness: 0.30f,
                dirtStrength: 0.0f, vcStrength: 0.0f);

            dict["M_V2_TreeBark"] = CreateOrUpdateVclMat("M_TreeBark", vcl,
                albedo: $"{tDir}/bark_tropical_albedo.png",
                normal: $"{tDir}/bark_tropical_normal.png",
                metalSmooth: $"{tDir}/bark_tropical_metal_smooth.png",
                baseColor: new Color(0.88f, 0.84f, 0.80f, 1f), bumpScale: 1.15f, metallic: 0.0f, smoothness: 0.22f,
                dirtStrength: 0.15f, vcStrength: 0.0f);

            dict["M_V2_TreeFoliage"] = CreateOrUpdateVclMat("M_TreeFoliage", vcl,
                albedo: $"{tDir}/T_TreeFoliage_Albedo.png",
                normal: $"{tDir}/T_TreeFoliage_Normal.png",
                metalSmooth: null,
                baseColor: Color.white, bumpScale: 0.55f, metallic: 0.0f, smoothness: 0.24f,
                dirtStrength: 0.0f, vcStrength: 1.0f, cutoff: 0.42f, cullMode: 0f);

            dict["M_V2_Powerline"] = CreateOrUpdateVclMat("M_Powerline", vcl,
                albedo: null, normal: null, metalSmooth: null,
                baseColor: new Color(0.08f, 0.08f, 0.09f, 1f), bumpScale: 0.0f, metallic: 0.15f, smoothness: 0.35f,
                dirtStrength: 0.0f, vcStrength: 0.0f, cullMode: 0f);

            dict["M_V2_Vehicle"] = CreateOrUpdateSimpleMat("M_Vehicle", vehShader, Color.white);

            // Wet-reflective PBR Asphalt & CC0 Concrete Paver Sidewalk
            var asphaltMat = CreateOrUpdateSimpleMat("M_Asphalt", wetRoad, new Color(1.12f, 1.14f, 1.18f, 1f));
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

            var swMat = CreateOrUpdateSimpleMat("M_Sidewalk", urpLit, new Color(0.84f, 0.84f, 0.82f, 1f));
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

            return dict;
        }

        private static void UpgradeLegacyKitNormalMap()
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

        private static Material CreateOrUpdateSimpleMat(string name, Shader shader, Color baseColor)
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

        private static Material CreateOrUpdateVclMat(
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

        private static void ImportLibraryV2Shophouses(Dictionary<string, Material> mats, bool forceReimport)
        {
            string manifestPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", HanoiAssetPaths.LibraryDir, "library.json"));
            if (!File.Exists(manifestPath))
            {
                Debug.LogWarning($"[HanoiAssetImporter] Missing manifest: {manifestPath}");
                return;
            }
            var manifest = JsonUtility.FromJson<LibraryV2Manifest>(File.ReadAllText(manifestPath));
            if (manifest?.variants == null || manifest.variants.Length == 0) return;

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var v in manifest.variants)
                {
                    RemapFbxMaterials($"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx", mats, forceReimport);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (var v in manifest.variants)
            {
                string fbxPath = $"{HanoiAssetPaths.ModelsDir}/{v.id}.fbx";
                string prefabPath = $"{HanoiAssetPaths.PrefabsDir}/{v.id}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;

                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    SetupLods(go, HanoiAssetPaths.TubeLodHeights);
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
                    info.ground = v.ground ?? "";
                    if (v.depth_scale != null && v.depth_scale.Length == 2)
                        info.depthScale = new Vector2(v.depth_scale[0], v.depth_scale[1]);

                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        private static void ImportStreetPropsV2(Dictionary<string, Material> mats, bool forceReimport)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string name in TreeModelNames)
                    RemapFbxMaterials($"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx", mats, forceReimport);
                foreach (string name in SinglePropModelNames)
                    RemapFbxMaterials($"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx", mats, forceReimport);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (string name in TreeModelNames)
            {
                string fbxPath = $"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx";
                string prefabPath = $"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    SetupLods(go, HanoiAssetPaths.TreeLodHeights);
                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }

            foreach (string name in SinglePropModelNames)
            {
                string fbxPath = $"{HanoiAssetPaths.StreetPropsModelsDir}/{name}.fbx";
                string prefabPath = $"{HanoiAssetPaths.StreetPropsPrefabsDir}/{name}.prefab";
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (model == null) continue;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                try
                {
                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }

        private static void ImportVehiclesV2(Dictionary<string, Material> mats, bool forceReimport)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string name in VehicleModelNames)
                    RemapFbxMaterials($"{HanoiAssetPaths.VehiclesDir}/{name}.fbx", mats, forceReimport);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        private static void ImportCharactersPS2(bool forceReimport)
        {
            if (!AssetDatabase.IsValidFolder(HanoiAssetPaths.CharactersPS2ModelsDir)) return;

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Shader pedLit = Shader.Find("Hanoi/PedestrianLit") ?? urpLit;
            var charMats = new Dictionary<string, Material>(StringComparer.Ordinal);

            // Shared matte PS2 material for Vietnamese accessories (nón lá, mũ bảo hiểm, khẩu trang, balo)
            var accMat = CreateOrUpdateSimpleMat("M_PS2_VN_Accessories", urpLit, Color.white);
            var accTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.CharactersPS2TexturesDir}/acc_vn_props.png");
            if (accTex != null) accMat.SetTexture("_BaseMap", accTex);
            accMat.SetFloat("_Smoothness", 0.16f);
            accMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(accMat);
            charMats["M_PS2_VN_Accessories"] = accMat;

            foreach (string cn in Ps2CharacterNames)
            {
                string matName = $"M_PS2_{cn}";
                Shader targetShader = cn == "Char_VN_CSGT" ? urpLit : pedLit;
                var mat = CreateOrUpdateSimpleMat(matName, targetShader, Color.white);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{HanoiAssetPaths.CharactersPS2TexturesDir}/{cn}.png");
                if (tex != null) mat.SetTexture("_BaseMap", tex);
                mat.SetFloat("_Smoothness", 0.16f);
                mat.SetFloat("_Metallic", 0.0f);
                EditorUtility.SetDirty(mat);
                charMats[matName] = mat;
            }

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

        private static void ImportProtagonistV2(bool forceReimport)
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

            var normImp = AssetImporter.GetAtPath(normPath) as TextureImporter;
            if (normImp != null && normImp.textureType != TextureImporterType.NormalMap)
            {
                normImp.textureType = TextureImporterType.NormalMap;
                normImp.SaveAndReimport();
            }

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = CreateOrUpdateSimpleMat(matName, urpLit, Color.white);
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

            var hoodMat = CreateOrUpdateSimpleMat(hoodMatName, urpLit, new Color(0.56f, 0.055f, 0.085f, 1f));
            hoodMat.SetFloat("_Smoothness", 0.20f);
            hoodMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(hoodMat);

            var accMat = CreateOrUpdateSimpleMat(accMatName, urpLit, new Color(0.14f, 0.155f, 0.19f, 1f));
            accMat.SetFloat("_Smoothness", 0.22f);
            accMat.SetFloat("_Metallic", 0.0f);
            EditorUtility.SetDirty(accMat);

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
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), matName), mat);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), hoodMatName), hoodMat);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), accMatName), accMat);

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

        private static void RemapFbxMaterials(string fbxPath, Dictionary<string, Material> mats, bool forceReimport)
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

        private static void SetupLods(GameObject root, float[] heights)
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
