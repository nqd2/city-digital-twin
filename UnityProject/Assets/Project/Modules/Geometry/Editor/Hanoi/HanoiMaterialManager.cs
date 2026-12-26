using System.Collections.Generic;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Unity.Materials;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Project.Geometry.Editor.Hanoi
{
    /// <summary>
    /// Thin Editor facade over <see cref="HanoiUrpPipelineConfigurator"/>, <see cref="HanoiMaterialAssetBuilder"/>,
    /// <see cref="HanoiAssetImporter"/>, and <see cref="HanoiMaterialCatalog"/>.
    /// Also exposes an <see cref="IHanoiMaterialProvider"/> adapter for runtime Geometry.Unity scene builders.
    /// </summary>
    public static class HanoiMaterialManager
    {
        public const string HanoiRoot = HanoiAssetPaths.HanoiRoot;
        public const string TexturesDir = HanoiAssetPaths.TexturesDir;
        public const string MaterialsDir = HanoiAssetPaths.MaterialsDir;
        public const string LibraryDir = HanoiAssetPaths.LibraryDir;
        public const string ModelsDir = HanoiAssetPaths.ModelsDir;
        public const string PrefabsDir = HanoiAssetPaths.PrefabsDir;
        public const string RenderingDir = HanoiAssetPaths.RenderingDir;

        public static readonly float[] TubeLodHeights = HanoiAssetPaths.TubeLodHeights;
        public static readonly float[] TowerLodHeights = HanoiAssetPaths.TowerLodHeights;

        private static readonly Dictionary<string, Mesh> _cachedBuildingSubmeshes = new Dictionary<string, Mesh>();

        public static readonly IHanoiMaterialProvider EditorProvider = new EditorMaterialProviderAdapter();

        private sealed class EditorMaterialProviderAdapter :
            IHanoiMaterialProvider,
            IRoadMaterialProvider,
            IEnvironmentMaterialProvider,
            IBuildingMaterialProvider,
            IBuildingVariantCatalog,
            IBuildingPrefabProvider,
            IBuildingVariantMeshProvider
        {
            public Material GetKitMaterial() => HanoiMaterialManager.GetKitMaterial();
            public Material GetFacadeKitMaterial() => HanoiMaterialManager.GetKitMaterial();
            public ITrimAtlasProvider TrimAtlas => HanoiTrimAtlasAdapter.Instance;
            public Material GetGlassMaterial() => HanoiMaterialManager.GetGlassMaterial();
            public Material GetAsphaltMaterial() => HanoiMaterialManager.GetAsphaltMaterial();
            public Material GetSidewalkMaterial() => HanoiMaterialManager.GetSidewalkMaterial();
            public Material GetKerbMaterial() => HanoiMaterialManager.GetKerbMaterial();
            public Material GetWaterLakeMaterial() => HanoiMaterialManager.GetWaterLakeMaterial();
            public Material GetWaterRiverMaterial() => HanoiMaterialManager.GetWaterRiverMaterial();
            public Material GetGrassMaterial() => HanoiMaterialManager.GetGrassMaterial();
            public Material GetParkMaterial() => HanoiMaterialManager.GetParkMaterial();
            public Material GetFlowerbedMaterial() => HanoiMaterialManager.GetFlowerbedMaterial();
            public Material GetPlazaMaterial() => HanoiMaterialManager.GetPlazaMaterial();
            public Material GetParkingMaterial() => HanoiMaterialManager.GetParkingMaterial();
            public Material GetRoadAreaMaterial() => HanoiMaterialManager.GetAsphaltMaterial();
            public Material GetGroundPlaneMaterial() => HanoiMaterialManager.GetGroundPlaneMaterial();
            public Material GetShoreKerbMaterial() => HanoiMaterialManager.GetShoreKerbMaterial();
            public Material GetTreeBarkMaterial() => HanoiMaterialManager.GetTreeBarkMaterial();
            public Material GetTreeFoliageMaterial() => HanoiMaterialManager.GetTreeFoliageMaterial();
            public IReadOnlyList<BuildingVariant> LoadBuildingLibrary() => HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
            public Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ) => HanoiMaterialManager.BuildTwoSubmeshVariantMesh(variant, scaleX, scaleZ);

            public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants()
            {
                var library = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
                return HanoiTrimAtlasAdapter.ToVariantSpecs(library);
            }

            public GameObject GetBuildingVariantPrefab(int libraryIndex)
            {
                var library = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
                if (library == null || libraryIndex < 0 || libraryIndex >= library.Count)
                    return null;
                var variant = library[libraryIndex];
                return variant != null ? variant.gameObject : null;
            }

            public Mesh AcquireTwoSubmeshVariantMesh(int libraryIndex, float scaleX, float scaleZ, out bool callerOwnsMesh)
            {
                callerOwnsMesh = false;
                var library = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
                if (library == null || libraryIndex < 0 || libraryIndex >= library.Count)
                    return null;
                var variant = library[libraryIndex];
                Mesh mesh = HanoiMaterialManager.BuildTwoSubmeshVariantMesh(variant, scaleX, scaleZ);
                callerOwnsMesh = mesh != null;
                return mesh;
            }
        }

        public static void RefreshMaterialsForColorSpace() => HanoiMaterialAssetBuilder.RefreshMaterialsForColorSpace();
        public static void EnsureUrpPipelineActive() => HanoiUrpPipelineConfigurator.EnsureUrpPipelineActive();
        public static bool ConfigureUrpSoftRealisticPipeline(UniversalRenderPipelineAsset urpAsset, UniversalRendererData rendererData)
            => HanoiUrpPipelineConfigurator.ConfigureUrpSoftRealisticPipeline(urpAsset, rendererData);
        public static void ImportAndRebuildAll() => HanoiAssetImporter.ImportAndRebuildAll();

        public static void ClearRuntimeCaches()
        {
            HanoiMaterialAssetBuilder.ClearCaches();
            HanoiAssetImporter.ClearLibraryCache();
            foreach (var kv in _cachedBuildingSubmeshes)
            {
                if (kv.Value != null) Object.DestroyImmediate(kv.Value);
            }
            _cachedBuildingSubmeshes.Clear();
        }

        public static Material GetKitMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetKitMaterial(forceUpdate);
        public static Material GetGlassMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetGlassMaterial(forceUpdate);
        public static Material GetAsphaltMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetAsphaltMaterial(forceUpdate);
        public static Material GetSidewalkMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetSidewalkMaterial(forceUpdate);
        public static Material GetKerbMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetKerbMaterial(forceUpdate);
        public static Material GetWaterLakeMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetWaterLakeMaterial(forceUpdate);
        public static Material GetWaterRiverMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetWaterRiverMaterial(forceUpdate);
        public static Material GetGrassMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetGrassMaterial(forceUpdate);
        public static Material GetParkMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetParkMaterial(forceUpdate);
        public static Material GetFlowerbedMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetFlowerbedMaterial(forceUpdate);
        public static Material GetPlazaMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetPlazaMaterial(forceUpdate);
        public static Material GetParkingMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetParkingMaterial(forceUpdate);
        public static Material GetGroundPlaneMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetGroundPlaneMaterial(forceUpdate);
        public static Material GetShoreKerbMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetShoreKerbMaterial(forceUpdate);
        public static Material GetTreeBarkMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetTreeBarkMaterial(forceUpdate);
        public static Material GetTreeFoliageMaterial(bool forceUpdate = false) => HanoiMaterialAssetBuilder.GetTreeFoliageMaterial(forceUpdate);
        public static void SetNightLights(float fraction) => HanoiMaterialAssetBuilder.SetNightLights(fraction);
        public static List<BuildingVariant> LoadBuildingLibrary(bool ensureImported = true) => HanoiAssetImporter.LoadBuildingLibrary(ensureImported);

        public static Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ)
            => HanoiMaterialCatalog.BuildTwoSubmeshVariantMesh(variant, scaleX, scaleZ, _cachedBuildingSubmeshes);
    }
}
