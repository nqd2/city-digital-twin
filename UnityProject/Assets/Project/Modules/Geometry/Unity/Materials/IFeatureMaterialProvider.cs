using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned material contract for dedicated 3D feature meshes produced by <see cref="FeatureMeshBuilder"/>
    /// and the optional toggleable technical overlay layer.
    /// </summary>
    public interface IFeatureMaterialProvider
    {
        Material GetFeatureMaterial(FeatureVisualCategory category);
        Material GetTechnicalOverlayMaterial();
    }
}
