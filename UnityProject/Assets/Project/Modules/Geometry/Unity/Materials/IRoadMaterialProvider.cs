using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned road surface material contract for <see cref="RoadSceneBuilder"/> and <see cref="SidewalkSceneBuilder"/>.
    /// </summary>
    public interface IRoadMaterialProvider
    {
        Material GetAsphaltMaterial();
        Material GetSidewalkMaterial();
        Material GetKerbMaterial();
    }
}
