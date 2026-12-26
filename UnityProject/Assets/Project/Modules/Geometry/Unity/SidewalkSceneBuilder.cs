using System;
using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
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

        public GameObject Build(
            RoadNetworkData data,
            Transform parent,
            IList<ObstacleFootprint> extraObstacles = null,
            GeometryResourceOwner owner = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0 || parent == null)
                return null;

            return BuildCore(data, parent, extraObstacles, owner);
        }

        public IGeometryInstance BuildInstance(
            RoadNetworkData data,
            Transform parent = null,
            IList<ObstacleFootprint> extraObstacles = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data?.Segments == null || data.Segments.Count == 0)
                return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                GameObject swParent = BuildCore(data, parent, extraObstacles, owner);
                if (swParent == null)
                {
                    owner.Dispose();
                    return null;
                }
                owner.SetRoot(swParent);
                return new GeometryInstance(swParent, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        private GameObject BuildCore(
            RoadNetworkData data,
            Transform parent,
            IList<ObstacleFootprint> extraObstacles,
            GeometryResourceOwner owner)
        {
            var swParent = new GameObject("Sidewalks");
            if (parent != null) swParent.transform.SetParent(parent, false);
            owner?.TrackOwnedGameObject(swParent);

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
                    receiveShadows: true,
                    owner: owner);
            }

            if (!meshSet.Kerb.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject(
                    "Street_Kerbs",
                    swParent.transform,
                    meshSet.Kerb,
                    _materials?.GetKerbMaterial(),
                    addCollider: GenerateColliders,
                    owner: owner);
            }

            if (!meshSet.Sidewalk.IsEmpty)
            {
                UnityMeshFactory.CreateMeshObject(
                    "Street_Sidewalks",
                    swParent.transform,
                    meshSet.Sidewalk,
                    _materials?.GetSidewalkMaterial(),
                    addCollider: GenerateColliders,
                    owner: owner);
            }

            return swParent;
        }
    }
}
