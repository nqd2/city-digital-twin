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
    /// Incrementally rebuilds tapered road ribbons, affected junction surfaces, and boundary markings
    /// using explicit <see cref="RoadSceneReferences"/>, <see cref="GeometryResourceOwner.ReplaceMesh"/>,
    /// and <see cref="GeometryResourceOwner.DestroyTrackedBranch"/> with zero string-based hierarchy lookups.
    /// </summary>
    internal static class RoadTaperRebuilder
    {
        public static int Rebuild(
            RoadNetworkData data,
            RoadSceneReferences references,
            RoadMaterialSet materials,
            IPolygonTriangulator2D triangulator,
            bool generateColliders,
            bool generateMarkings,
            float meshSpacing,
            float layerElevationStep,
            GeometryResourceOwner owner = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data?.Segments == null || references == null)
                return 0;

            var taperSolver = RoadWidthTaperSolver.Build(data);
            var segMap = new Dictionary<long, CanonicalRoadSegment>(data.Segments.Count);
            foreach (var seg in data.Segments)
            {
                if (seg != null) segMap[seg.SegmentId] = seg;
            }

            int updatedRoads = 0;
            var metas = references.Segments;
            for (int i = 0; i < metas.Count; i++)
            {
                var meta = metas[i];
                if (meta == null || !taperSolver.HasTaper(meta.SegmentId)) continue;
                if (!segMap.TryGetValue(meta.SegmentId, out var seg) || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                var sampled = PolylineMath2D.SamplePolyline(seg.Polyline, 2.0f);
                if (sampled.Count < 2) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float layerElevation = seg.Layer * layerElevationStep;
                var bp = RoadRibbonBuilder.BuildMultiRunRibbonBlueprint(
                    $"{meta.gameObject.name}_Mesh",
                    new List<List<Vector3>> { sampled },
                    leftOff, rightOff, layerElevation, taperSolver, seg.SegmentId);
                Mesh mesh = UnityMeshFactory.BuildMesh(bp);

                var mf = meta.GetComponent<MeshFilter>();
                var mc = meta.GetComponent<MeshCollider>();
                FootwayRebuilder.ReplaceMeshSafe(owner, mf, mc, mesh, ownsNewMesh: true, isPersistentAsset);
                updatedRoads++;
            }

            Transform junctionsRoot = references.IntersectionsRoot;
            if (junctionsRoot != null && data.Junctions != null)
            {
                foreach (var junc in data.Junctions)
                {
                    if (junc == null || junc.ConnectedSegmentIds == null) continue;
                    bool touchesTaper = false;
                    foreach (long sid in junc.ConnectedSegmentIds)
                    {
                        if (taperSolver.HasTaper(sid)) { touchesTaper = true; break; }
                    }
                    if (!touchesTaper) continue;

                    string jName = $"Junction_{junc.JunctionId}_Layer{junc.Layer}";
                    if (references.TryGetJunction(jName, out GameObject existingJ) && existingJ != null)
                    {
                        references.RemoveJunction(jName);
                        if (owner != null)
                        {
                            owner.DestroyTrackedBranch(existingJ);
                        }
                        else
                        {
                            GeometryResourceOwner.ClearHierarchy(existingJ, isPersistentAsset);
                        }
                    }

                    var surfaces = JunctionSurfaceBuilder.BuildJunctionSurfaces(junc, data, layerElevationStep, taperSolver, triangulator);
                    for (int sIdx = 0; sIdx < surfaces.Count; sIdx++)
                    {
                        var s = surfaces[sIdx];
                        if (references.TryGetJunction(s.ObjectName, out GameObject existingSurface) && existingSurface != null)
                        {
                            references.RemoveJunction(s.ObjectName);
                            if (owner != null)
                            {
                                owner.DestroyTrackedBranch(existingSurface);
                            }
                            else
                            {
                                GeometryResourceOwner.ClearHierarchy(existingSurface, isPersistentAsset);
                            }
                        }

                        GameObject jObj = UnityMeshFactory.CreateMeshObject(
                            s.ObjectName,
                            junctionsRoot,
                            s.Blueprint,
                            materials?.Asphalt,
                            addCollider: generateColliders,
                            owner: owner);
                        references.RegisterJunction(s.ObjectName, jObj);
                    }
                }
            }

            if (generateMarkings)
            {
                RoadMarkingBatchBuilder.RebuildMarkingsBranch(
                    data,
                    taperSolver,
                    meshSpacing,
                    layerElevationStep,
                    references,
                    materials,
                    owner,
                    isPersistentAsset);
            }

            return updatedRoads;
        }
    }
}
