using System.Collections.Generic;
using Project.Geometry.Core.Buildings;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned building variant metadata catalog for <see cref="BuildingSceneBuilder"/> and <see cref="StreetLotSceneBuilder"/>.
    /// </summary>
    public interface IBuildingVariantCatalog
    {
        IReadOnlyList<BuildingVariantSpec> GetBuildingVariants();
    }
}
