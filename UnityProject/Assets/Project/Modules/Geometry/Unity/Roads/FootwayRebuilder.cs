using System;
using System.Collections.Generic;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity.Roads
{
    /// <summary>
    /// Incrementally rebuilds clipped ground-level footway/cycleway ribbons using explicit
    /// <see cref="RoadSceneReferences"/> and leak-free <see cref="GeometryResourceOwner.ReplaceMesh"/>.
    /// </summary>
    internal static class FootwayRebuilder
    {
        public static int Rebuild(
            RoadNetworkData data,
            RoadSceneReferences references,
            GeometryResourceOwner owner = null,
            float layerElevationStep = RoadSceneBuilder.LayerElevationStep,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data?.Segments == null || references == null || references.Segments.Count == 0)
                return 0;

            var segMap = new Dictionary<long, CanonicalRoadSegment>(data.Segments.Count);
            foreach (var seg in data.Segments)
            {
                if (seg != null) segMap[seg.SegmentId] = seg;
            }

            int updated = 0;
            var metas = references.Segments;
            for (int i = 0; i < metas.Count; i++)
            {
                var meta = metas[i];
                if (meta == null) continue;
                if (meta.RoadClass != RoadClass.Footway && meta.RoadClass != RoadClass.Cycleway) continue;
                if (!segMap.TryGetValue(meta.SegmentId, out var seg) || seg.Layer != 0) continue;

                var runs = SidewalkLayoutSolver.ClipNonVehicularRuns(seg, data, spacing: 1.0f, margin: 0.85f);
                float halfWidth = seg.TotalWidth > 0 ? seg.TotalWidth * 0.5f : 1.0f;
                float layerElevation = seg.Layer * layerElevationStep + 0.045f;

                var mf = meta.GetComponent<MeshFilter>();
                var mc = meta.GetComponent<MeshCollider>();
                var mr = meta.GetComponent<MeshRenderer>();

                if (runs.Count == 0)
                {
                    ReplaceMeshSafe(owner, mf, mc, null, ownsNewMesh: false, isPersistentAsset);
                    if (mr != null) mr.enabled = false;
                }
                else
                {
                    var bp = RoadRibbonBuilder.BuildMultiRunRibbonBlueprint($"{meta.gameObject.name}_Mesh", runs, halfWidth, halfWidth, layerElevation);
                    Mesh mesh = UnityMeshFactory.BuildMesh(bp);
                    ReplaceMeshSafe(owner, mf, mc, mesh, ownsNewMesh: true, isPersistentAsset);
                    if (mr != null) mr.enabled = true;
                }

                updated++;
            }

            return updated;
        }

        internal static void ReplaceMeshSafe(
            GeometryResourceOwner owner,
            MeshFilter mf,
            MeshCollider mc,
            Mesh newMesh,
            bool ownsNewMesh,
            Func<UnityEngine.Object, bool> isPersistentAsset)
        {
            if (owner != null)
            {
                owner.ReplaceMesh(mf, mc, newMesh, ownsNewMesh);
                return;
            }

            Mesh oldFilterMesh = mf != null ? mf.sharedMesh : null;
            Mesh oldColliderMesh = mc != null ? mc.sharedMesh : null;

            if (mf != null) mf.sharedMesh = newMesh;
            if (mc != null) mc.sharedMesh = newMesh;

            if (oldFilterMesh != null && !ReferenceEquals(oldFilterMesh, newMesh) &&
                (isPersistentAsset == null || !isPersistentAsset(oldFilterMesh)))
            {
                GeometryResourceOwner.DestroySafe(oldFilterMesh);
            }

            if (oldColliderMesh != null &&
                !ReferenceEquals(oldColliderMesh, newMesh) &&
                !ReferenceEquals(oldColliderMesh, oldFilterMesh) &&
                (isPersistentAsset == null || !isPersistentAsset(oldColliderMesh)))
            {
                GeometryResourceOwner.DestroySafe(oldColliderMesh);
            }
        }
    }
}
