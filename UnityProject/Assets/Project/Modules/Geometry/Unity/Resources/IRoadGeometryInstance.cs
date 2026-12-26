using System.Collections.Generic;
using Project.RoadNetwork.Unity;
using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Explicit scene hierarchy references for a built road network instance,
    /// eliminating string-based <c>GameObject.Find</c> and <c>transform.Find</c> lookups.
    /// </summary>
    public sealed class RoadSceneReferences
    {
        private readonly Dictionary<long, RoadSegmentMetadata> _segmentsById = new Dictionary<long, RoadSegmentMetadata>();
        private readonly List<RoadSegmentMetadata> _segments = new List<RoadSegmentMetadata>();
        private readonly Dictionary<string, GameObject> _junctionsByName = new Dictionary<string, GameObject>();

        public GameObject Root { get; internal set; }
        public Transform RoadsRoot { get; internal set; }
        public Transform IntersectionsRoot { get; internal set; }
        public Transform MarkingsRoot { get; internal set; }

        public IReadOnlyList<RoadSegmentMetadata> Segments => _segments;
        public IReadOnlyDictionary<long, RoadSegmentMetadata> SegmentsById => _segmentsById;
        public IReadOnlyDictionary<string, GameObject> JunctionsByName => _junctionsByName;

        public void RegisterSegment(RoadSegmentMetadata metadata)
        {
            if (metadata == null) return;
            _segmentsById[metadata.SegmentId] = metadata;
            _segments.Add(metadata);
        }

        public void RegisterJunction(string objectName, GameObject junctionObj)
        {
            if (string.IsNullOrEmpty(objectName) || junctionObj == null) return;
            _junctionsByName[objectName] = junctionObj;
        }

        public bool TryGetJunction(string objectName, out GameObject junctionObj)
        {
            if (string.IsNullOrEmpty(objectName))
            {
                junctionObj = null;
                return false;
            }
            return _junctionsByName.TryGetValue(objectName, out junctionObj);
        }

        public void RemoveJunction(string objectName)
        {
            if (!string.IsNullOrEmpty(objectName))
            {
                _junctionsByName.Remove(objectName);
            }
        }
    }

    /// <summary>
    /// Domain-specific geometry instance exposing explicit <see cref="RoadSceneReferences"/>.
    /// </summary>
    public interface IRoadGeometryInstance : IGeometryInstance
    {
        RoadSceneReferences References { get; }
    }

    public sealed class RoadGeometryInstance : GeometryInstance, IRoadGeometryInstance
    {
        public RoadSceneReferences References { get; }
        internal Roads.RoadMaterialSet Materials { get; }

        public RoadGeometryInstance(GameObject root, RoadSceneReferences references, GeometryResourceOwner owner)
            : this(root, references, owner, null)
        {
        }

        internal RoadGeometryInstance(
            GameObject root,
            RoadSceneReferences references,
            GeometryResourceOwner owner,
            Roads.RoadMaterialSet materials)
            : base(root, owner)
        {
            References = references ?? new RoadSceneReferences { Root = root };
            Materials = materials;
        }
    }
}
