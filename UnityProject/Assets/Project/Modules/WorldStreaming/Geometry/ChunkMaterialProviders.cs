using System;
using Project.Geometry.Unity.Materials;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Regional-agnostic bundle of consumer-owned material and variant contracts injected by Bootstrap.
    /// </summary>
    public sealed class ChunkMaterialProviders
    {
        public IRoadMaterialProvider Roads;
        public IBuildingMaterialProvider Buildings;
        public IBuildingVariantCatalog BuildingVariants;
        public IBuildingVariantMeshProvider BuildingVariantMeshes;
        public IEnvironmentMaterialProvider Environment;
        public Func<UnityEngine.Object, bool> IsPersistentAsset;
    }
}
