using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.Geometry.Unity.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for procedural road ribbons, grade-separated junctions,
    /// and QCVN 41:2019 batched boundary markings (zero UnityEditor dependencies and zero scene-wide string lookups).
    /// </summary>
    public sealed class RoadSceneBuilder : IDisposable
    {
        public const string DefaultRootName = "[GeneratedRoadNetwork]";
        public const float DefaultMeshSpacing = 5.0f;
        public const float LayerElevationStep = 5.0f;

        private readonly IRoadMaterialProvider _materialProvider;
        private readonly IPolygonTriangulator2D _triangulator;

        private GeometryResourceOwner _legacyMaterialOwner;
        private RoadMaterialSet _legacyMaterials;

        public bool GenerateColliders = true;
        public bool GenerateMarkings = true;
        public bool GenerateJunctions = true;
        public float MeshSpacing = DefaultMeshSpacing;

        public RoadSceneBuilder(IRoadMaterialProvider materials = null, IPolygonTriangulator2D triangulator = null)
        {
            _materialProvider = materials;
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
        }

        public void Dispose()
        {
            _legacyMaterialOwner?.Dispose();
            _legacyMaterialOwner = null;
            _legacyMaterials = null;
        }

        public static void Clear(GameObject root, Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (root == null) return;
            GeometryResourceOwner.ClearHierarchy(root, isPersistentAsset);
        }

        /// <summary>
        /// Builds a self-contained <see cref="IRoadGeometryInstance"/> with explicit <see cref="RoadSceneReferences"/>
        /// and 4-category <see cref="GeometryResourceOwner"/> resource tracking (partial-build exception safe).
        /// </summary>
        public IRoadGeometryInstance Build(RoadNetworkData data, Transform parent = null)
        {
            return Build(data, parent, isPersistentAsset: null);
        }

        public IRoadGeometryInstance Build(
            RoadNetworkData data,
            Transform parent,
            Func<UnityEngine.Object, bool> isPersistentAsset)
        {
            if (data == null) return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var rootObj = new GameObject(DefaultRootName);
                if (parent != null) rootObj.transform.SetParent(parent, false);
                owner.SetRoot(rootObj);

                var roadsParent = new GameObject("Roads");
                roadsParent.transform.SetParent(rootObj.transform, false);

                var junctionsParent = new GameObject("Intersections");
                junctionsParent.transform.SetParent(rootObj.transform, false);

                var markingsParent = new GameObject("Markings");
                markingsParent.transform.SetParent(rootObj.transform, false);

                var references = new RoadSceneReferences
                {
                    Root = rootObj,
                    RoadsRoot = roadsParent.transform,
                    IntersectionsRoot = junctionsParent.transform,
                    MarkingsRoot = markingsParent.transform
                };

                RoadMaterialSet materials = RoadMaterialResolver.Resolve(_materialProvider, owner);
                BuildRoadNetworkHierarchyInternal(data, references, materials, owner);

                return new RoadGeometryInstance(rootObj, references, owner, materials);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        public void BuildRoadNetworkHierarchy(
            RoadNetworkData data,
            Transform roadsParent,
            Transform junctionsParent,
            Transform markingsParent,
            RoadSceneReferences references = null,
            GeometryResourceOwner owner = null)
        {
            if (data == null) return;

            var refs = references ?? new RoadSceneReferences
            {
                Root = roadsParent != null && roadsParent.parent != null ? roadsParent.parent.gameObject : null,
                RoadsRoot = roadsParent,
                IntersectionsRoot = junctionsParent,
                MarkingsRoot = markingsParent
            };

            RoadMaterialSet materials = owner != null
                ? RoadMaterialResolver.Resolve(_materialProvider, owner)
                : GetOrCreateLegacyMaterials();

            BuildRoadNetworkHierarchyInternal(data, refs, materials, owner);
        }

        public int RebuildClippedFootways(RoadNetworkData data, IRoadGeometryInstance instance)
        {
            if (instance == null || instance.IsDisposed) return 0;
            GeometryResourceOwner owner = (instance as RoadGeometryInstance)?.ResourceOwner;
            return FootwayRebuilder.Rebuild(data, instance.References, owner, LayerElevationStep);
        }

        public int RebuildClippedFootways(
            RoadNetworkData data,
            RoadSceneReferences references,
            GeometryResourceOwner owner = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            return FootwayRebuilder.Rebuild(data, references, owner, LayerElevationStep, isPersistentAsset);
        }

        public int RebuildTaperedRoadsAndMarkings(RoadNetworkData data, IRoadGeometryInstance instance)
        {
            if (instance == null || instance.IsDisposed) return 0;
            var concrete = instance as RoadGeometryInstance;
            GeometryResourceOwner owner = concrete?.ResourceOwner;
            RoadMaterialSet materials = concrete?.Materials
                ?? (owner != null ? RoadMaterialResolver.Resolve(_materialProvider, owner) : GetOrCreateLegacyMaterials());

            return RoadTaperRebuilder.Rebuild(
                data,
                instance.References,
                materials,
                _triangulator,
                GenerateColliders,
                GenerateMarkings,
                MeshSpacing,
                LayerElevationStep,
                owner);
        }

        public int RebuildTaperedRoadsAndMarkings(
            RoadNetworkData data,
            RoadSceneReferences references,
            GeometryResourceOwner owner = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            RoadMaterialSet materials = owner != null
                ? RoadMaterialResolver.Resolve(_materialProvider, owner)
                : GetOrCreateLegacyMaterials();

            return RoadTaperRebuilder.Rebuild(
                data,
                references,
                materials,
                _triangulator,
                GenerateColliders,
                GenerateMarkings,
                MeshSpacing,
                LayerElevationStep,
                owner,
                isPersistentAsset);
        }

        private RoadMaterialSet GetOrCreateLegacyMaterials()
        {
            if (_legacyMaterials == null)
            {
                _legacyMaterialOwner = new GeometryResourceOwner();
                _legacyMaterials = RoadMaterialResolver.Resolve(_materialProvider, _legacyMaterialOwner);
            }
            return _legacyMaterials;
        }

        private void BuildRoadNetworkHierarchyInternal(
            RoadNetworkData data,
            RoadSceneReferences references,
            RoadMaterialSet materials,
            GeometryResourceOwner owner)
        {
            var lanesBySegment = new Dictionary<long, List<CanonicalLane>>();
            if (data.Lanes != null)
            {
                foreach (var lane in data.Lanes)
                {
                    if (!lanesBySegment.TryGetValue(lane.ParentSegmentId, out var list))
                    {
                        list = new List<CanonicalLane>();
                        lanesBySegment[lane.ParentSegmentId] = list;
                    }
                    list.Add(lane);
                }
            }

            var taperSolver = RoadWidthTaperSolver.Build(data);
            var markingBatch = new RoadMarkingBatchBuilder();

            foreach (var segment in data.Segments)
            {
                lanesBySegment.TryGetValue(segment.SegmentId, out var segmentLanes);
                GenerateRoadSegment(segment, segmentLanes, data, taperSolver, references, materials, markingBatch, owner);
            }

            if (GenerateMarkings && references.MarkingsRoot != null)
            {
                markingBatch.CreateMarkingObjects(references.MarkingsRoot, materials, owner);
            }

            if (GenerateJunctions && references.IntersectionsRoot != null && data.Junctions != null)
            {
                foreach (var junction in data.Junctions)
                {
                    GenerateJunctionSurface(junction, data, references, materials, taperSolver, owner);
                }
            }
        }

        private void GenerateRoadSegment(
            CanonicalRoadSegment segment,
            List<CanonicalLane> lanes,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            RoadSceneReferences references,
            RoadMaterialSet materials,
            RoadMarkingBatchBuilder markingBatch,
            GeometryResourceOwner owner)
        {
            if (segment.Polyline == null || segment.Polyline.Length < 2) return;

            string objName = $"Road_{segment.OsmWayId}_{segment.SubSegmentIndex}";
            if (!string.IsNullOrEmpty(segment.RoadName))
            {
                objName = $"{segment.RoadName} ({segment.OsmWayId}_{segment.SubSegmentIndex})";
            }

            bool isFootpath = (segment.RoadClass == RoadClass.Footway || segment.RoadClass == RoadClass.Cycleway) && segment.Layer == 0;
            List<List<Vector3>> clippedRuns = null;
            List<Vector3> sampledPoints;

            if (isFootpath)
            {
                clippedRuns = SidewalkLayoutSolver.ClipNonVehicularRuns(segment, data, spacing: 1.0f, margin: 0.85f);
                if (clippedRuns.Count == 0) return;
                sampledPoints = clippedRuns[0];
            }
            else
            {
                float spacing = (taperSolver != null && taperSolver.HasTaper(segment.SegmentId)) ? 2.0f : MeshSpacing;
                sampledPoints = PolylineMath2D.SamplePolyline(segment.Polyline, spacing);
                if (sampledPoints.Count < 2) return;
            }

            RoadWidthTaperSolver.GetBaseOffsets(segment, out float leftOffset, out float rightOffset);
            float footpathLift = (segment.RoadClass == RoadClass.Footway || segment.RoadClass == RoadClass.Cycleway) ? 0.045f : 0f;
            float layerElevation = segment.Layer * LayerElevationStep + footpathLift;

            var bp = isFootpath
                ? RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{objName}_Mesh", clippedRuns, leftOffset, rightOffset, layerElevation)
                : RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{objName}_Mesh", new List<List<Vector3>> { sampledPoints }, leftOffset, rightOffset, layerElevation, taperSolver, segment.SegmentId);

            var roadObj = UnityMeshFactory.CreateMeshObject(
                objName,
                references.RoadsRoot,
                bp,
                materials.GetForRoadClass(segment.RoadClass),
                addCollider: GenerateColliders,
                owner: owner);
            if (roadObj == null) return;

            RoadMetadataBinder.Bind(roadObj, segment, lanes, layerElevation, references);

            if (GenerateMarkings)
            {
                markingBatch.EmitSegment(segment, sampledPoints, layerElevation, taperSolver);
            }
        }

        private void GenerateJunctionSurface(
            CanonicalJunction junction,
            RoadNetworkData data,
            RoadSceneReferences references,
            RoadMaterialSet materials,
            RoadWidthTaperSolver taperSolver,
            GeometryResourceOwner owner)
        {
            var surfaces = JunctionSurfaceBuilder.BuildJunctionSurfaces(junction, data, LayerElevationStep, taperSolver, _triangulator);
            for (int i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                GameObject jObj = UnityMeshFactory.CreateMeshObject(
                    s.ObjectName,
                    references.IntersectionsRoot,
                    s.Blueprint,
                    materials.Asphalt,
                    addCollider: GenerateColliders,
                    owner: owner);
                references.RegisterJunction(s.ObjectName, jObj);
            }
        }
    }
}
