using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Explicit scene hierarchy references for a built environment or tree-scatter instance.
    /// </summary>
    public sealed class EnvironmentSceneReferences
    {
        public GameObject Root { get; internal set; }
        public GameObject GroundPlane { get; internal set; }
        public Transform WaterRoot { get; internal set; }
        public Transform LandAreasRoot { get; internal set; }
        public Transform TreesRoot { get; internal set; }
        public Transform PocketTreesRoot { get; internal set; }
        public bool UsingSatelliteGround { get; internal set; }
    }

    /// <summary>
    /// Domain-specific geometry instance exposing explicit <see cref="EnvironmentSceneReferences"/>.
    /// </summary>
    public interface IEnvironmentGeometryInstance : IGeometryInstance
    {
        EnvironmentSceneReferences References { get; }
    }

    public sealed class EnvironmentGeometryInstance : GeometryInstance, IEnvironmentGeometryInstance
    {
        public EnvironmentSceneReferences References { get; }

        public EnvironmentGeometryInstance(GameObject root, EnvironmentSceneReferences references, GeometryResourceOwner owner)
            : base(root, owner)
        {
            References = references ?? new EnvironmentSceneReferences { Root = root };
        }
    }
}
