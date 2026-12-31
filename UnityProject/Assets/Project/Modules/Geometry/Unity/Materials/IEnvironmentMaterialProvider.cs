using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned environment and nature material contract for <see cref="EnvironmentSceneBuilder"/> and <see cref="TreeSceneBuilder"/>.
    /// </summary>
    public interface IEnvironmentMaterialProvider
    {
        Material GetGroundPlaneMaterial();
        Material GetWaterLakeMaterial();
        Material GetWaterRiverMaterial();
        Material GetShoreKerbMaterial();
        Material GetParkMaterial();
        Material GetGrassMaterial();
        Material GetFlowerbedMaterial();
        Material GetPlazaMaterial();
        Material GetParkingMaterial();
        Material GetRoadAreaMaterial();
        Material GetTreeBarkMaterial();
        Material GetTreeFoliageMaterial();
    }
}
