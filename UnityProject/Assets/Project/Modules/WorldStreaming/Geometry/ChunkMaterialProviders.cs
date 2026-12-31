using System;
using Project.Geometry.Unity.Materials;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Regional-agnostic bundle of consumer-owned material and variant contracts injected by Bootstrap.
    /// </summary>
    public sealed class ChunkMaterialProviders
    {
        public UnityEngine.Shader VertexColorShader;
        public IRoadMaterialProvider Roads;
        public IBuildingMaterialProvider Buildings;
        public IBuildingVariantCatalog BuildingVariants;
        public IBuildingVariantMeshProvider BuildingVariantMeshes;
        public IBuildingPrefabProvider BuildingPrefabs;
        public RoadNetwork.RoadNetworkData LotPlanningContext;
        public IEnvironmentMaterialProvider Environment;
        public IStreetDressingProvider StreetDressing;
        public IFeatureMaterialProvider Features;
        public bool ShowTechnicalOverlay;
        public Func<UnityEngine.Object, bool> IsPersistentAsset;
    }
}
