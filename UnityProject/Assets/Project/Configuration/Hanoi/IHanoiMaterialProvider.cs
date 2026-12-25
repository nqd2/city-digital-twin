using System.Collections.Generic;
using UnityEngine;

namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// Runtime-safe contract for resolving shared Hanoi city materials and building prefabs.
    /// Implemented by <see cref="HanoiMaterialCatalog"/> at runtime and adapted by Editor tools.
    /// </summary>
    public interface IHanoiMaterialProvider
    {
        Material GetKitMaterial();
        Material GetGlassMaterial();
        Material GetAsphaltMaterial();
        Material GetSidewalkMaterial();
        Material GetKerbMaterial();
        Material GetWaterLakeMaterial();
        Material GetWaterRiverMaterial();
        Material GetGrassMaterial();
        Material GetParkMaterial();
        Material GetFlowerbedMaterial();
        Material GetPlazaMaterial();
        Material GetParkingMaterial();
        Material GetGroundPlaneMaterial();
        Material GetShoreKerbMaterial();
        Material GetTreeBarkMaterial();
        Material GetTreeFoliageMaterial();
        IReadOnlyList<BuildingVariant> LoadBuildingLibrary();
        Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ);
    }
}
