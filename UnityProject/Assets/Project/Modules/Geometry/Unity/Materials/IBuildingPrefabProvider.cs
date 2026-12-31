using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned building prefab lookup contract for <see cref="StreetLotSceneBuilder"/>.
    /// </summary>
    public interface IBuildingPrefabProvider
    {
        GameObject GetBuildingVariantPrefab(int libraryIndex);
    }
}
