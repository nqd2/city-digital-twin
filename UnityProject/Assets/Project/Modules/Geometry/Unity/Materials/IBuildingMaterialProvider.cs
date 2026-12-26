using Project.Geometry.Core.Buildings;
using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned building facade material and UV trim-atlas contract for <see cref="BuildingSceneBuilder"/>.
    /// </summary>
    public interface IBuildingMaterialProvider
    {
        Material GetFacadeKitMaterial();
        ITrimAtlasProvider TrimAtlas { get; }
    }
}
