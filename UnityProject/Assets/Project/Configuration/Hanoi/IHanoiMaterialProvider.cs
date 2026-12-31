using System.Collections.Generic;
using Project.Geometry.Unity.Materials;
using UnityEngine;

namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// Composite Hanoi configuration contract combining the consumer-owned <c>Project.Geometry.Unity.Materials</c>
    /// contracts with Hanoi-specific Editor/runtime helpers.
    /// Implemented by <see cref="HanoiMaterialCatalog"/> at runtime and adapted by Editor tools.
    /// </summary>
    public interface IHanoiMaterialProvider :
        IRoadMaterialProvider,
        IEnvironmentMaterialProvider,
        IBuildingMaterialProvider,
        IBuildingVariantCatalog,
        IBuildingPrefabProvider,
        IBuildingVariantMeshProvider
    {
        Material GetKitMaterial();
        Material GetGlassMaterial();
        IReadOnlyList<BuildingVariant> LoadBuildingLibrary();
        Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ);
    }
}
