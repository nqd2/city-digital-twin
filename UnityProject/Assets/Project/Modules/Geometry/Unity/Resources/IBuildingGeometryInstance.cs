using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Explicit scene hierarchy references for a built building or street-lot infill instance.
    /// </summary>
    public sealed class BuildingSceneReferences
    {
        private readonly List<GameObject> _buildingObjects = new List<GameObject>();
        private readonly List<Vector3> _pocketGreenSpots = new List<Vector3>();

        public GameObject Root { get; internal set; }
        public Transform InteriorBlockGroup { get; internal set; }
        public IReadOnlyList<GameObject> BuildingObjects => _buildingObjects;
        public IReadOnlyList<Vector3> PocketGreenSpots => _pocketGreenSpots;

        internal void AddBuildingObject(GameObject buildingObj)
        {
            if (buildingObj != null)
            {
                _buildingObjects.Add(buildingObj);
            }
        }

        internal void SetPocketGreenSpots(IEnumerable<Vector3> spots)
        {
            _pocketGreenSpots.Clear();
            if (spots != null)
            {
                _pocketGreenSpots.AddRange(spots);
            }
        }
    }

    /// <summary>
    /// Domain-specific geometry instance exposing explicit <see cref="BuildingSceneReferences"/>.
    /// </summary>
    public interface IBuildingGeometryInstance : IGeometryInstance
    {
        BuildingSceneReferences References { get; }
    }

    public sealed class BuildingGeometryInstance : GeometryInstance, IBuildingGeometryInstance
    {
        public BuildingSceneReferences References { get; }

        public BuildingGeometryInstance(GameObject root, BuildingSceneReferences references, GeometryResourceOwner owner)
            : base(root, owner)
        {
            References = references ?? new BuildingSceneReferences { Root = root };
        }
    }
}
