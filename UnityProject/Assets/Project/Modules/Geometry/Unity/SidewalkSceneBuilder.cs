using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity.Materials;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for 3D raised sidewalks, bevelled kerbs, and asphalt corner aprons.
    /// </summary>
    public sealed class SidewalkSceneBuilder
    {
        private readonly IRoadMaterialProvider _materials;
        public bool GenerateColliders = true;

        public SidewalkSceneBuilder(IRoadMaterialProvider materials)
        {
            _materials = materials;
        }

        public GameObject Build(RoadNetworkData data, Transform parent, IList<ObstacleFootprint> extraObstacles = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || parent == null)
                return null;

            var swParent = new GameObject("Sidewalks");
            swParent.transform.SetParent(parent, false);

            SidewalkMeshSet meshSet = SidewalkMeshBuilder.Build(data, extraObstacles);

            if (!meshSet.CornerApron.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject(
                    "Street_CornerAprons",
                    swParent.transform,
                    meshSet.CornerApron,
                    _materials?.GetAsphaltMaterial(),
                    addCollider: false,
                    castShadows: false,
                    receiveShadows: true);
            }

            if (!meshSet.Kerb.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject(
                    "Street_Kerbs",
                    swParent.transform,
                    meshSet.Kerb,
                    _materials?.GetKerbMaterial(),
                    addCollider: GenerateColliders);
            }

            if (!meshSet.Sidewalk.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject(
                    "Street_Sidewalks",
                    swParent.transform,
                    meshSet.Sidewalk,
                    _materials?.GetSidewalkMaterial(),
                    addCollider: GenerateColliders);
            }

            return swParent;
        }
    }
}
