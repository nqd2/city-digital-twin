using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity.Roads
{
    /// <summary>
    /// Accumulates batched QCVN 41:2019 yellow centerline, white lane-divider, and white edge markings
    /// and materializes/rebuilds their Unity GameObjects with explicit <see cref="GeometryResourceOwner"/> tracking.
    /// </summary>
    internal sealed class RoadMarkingBatchBuilder
    {
        private readonly MeshBlueprint _yellowMarkings = new MeshBlueprint("YellowCenterlines_Mesh", 1024);
        private readonly MeshBlueprint _whiteMarkings = new MeshBlueprint("WhiteLaneDividers_Mesh", 1024);
        private readonly MeshBlueprint _edgeMarkings = new MeshBlueprint("WhiteEdgeLines_Mesh", 1024);

        public void EmitSegment(
            CanonicalRoadSegment segment,
            List<Vector3> sampledPoints,
            float layerElevation,
            RoadWidthTaperSolver taperSolver)
        {
            RoadMarkingBuilder.EmitSegmentBoundaryMarkings(
                segment,
                sampledPoints,
                layerElevation,
                _yellowMarkings,
                _whiteMarkings,
                _edgeMarkings,
                taperSolver);
        }

        public void CreateMarkingObjects(Transform markingsParent, RoadMaterialSet materials, GeometryResourceOwner owner = null)
        {
            if (markingsParent == null || materials == null) return;

            UnityMeshFactory.CreateMeshObject(
                "YellowCenterlines",
                markingsParent,
                _yellowMarkings,
                materials.YellowMarking,
                addCollider: false,
                castShadows: false,
                receiveShadows: true,
                owner: owner);

            UnityMeshFactory.CreateMeshObject(
                "WhiteLaneDividers",
                markingsParent,
                _whiteMarkings,
                materials.WhiteMarking,
                addCollider: false,
                castShadows: false,
                receiveShadows: true,
                owner: owner);

            UnityMeshFactory.CreateMeshObject(
                "WhiteEdgeLines",
                markingsParent,
                _edgeMarkings,
                materials.EdgeMarking,
                addCollider: false,
                castShadows: false,
                receiveShadows: true,
                owner: owner);
        }

        public static void RebuildMarkingsBranch(
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            float defaultMeshSpacing,
            float layerElevationStep,
            RoadSceneReferences references,
            RoadMaterialSet materials,
            GeometryResourceOwner owner = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data?.Segments == null || references?.Root == null || materials == null) return;

            if (references.MarkingsRoot != null)
            {
                GameObject oldBranch = references.MarkingsRoot.gameObject;
                references.MarkingsRoot = null;
                if (owner != null)
                {
                    owner.DestroyTrackedBranch(oldBranch);
                }
                else
                {
                    GeometryResourceOwner.ClearHierarchy(oldBranch, isPersistentAsset);
                }
            }

            var markingsParent = new GameObject("Markings");
            markingsParent.transform.SetParent(references.Root.transform, false);
            references.MarkingsRoot = markingsParent.transform;

            var batch = new RoadMarkingBatchBuilder();
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                float spacing = taperSolver != null && taperSolver.HasTaper(seg.SegmentId) ? 2.0f : defaultMeshSpacing;
                var sampled = PolylineMath2D.SamplePolyline(seg.Polyline, spacing);
                if (sampled.Count < 2) continue;
                float elev = seg.Layer * layerElevationStep;
                batch.EmitSegment(seg, sampled, elev, taperSolver);
            }

            batch.CreateMarkingObjects(markingsParent.transform, materials, owner);
        }
    }
}
