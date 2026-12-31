using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Pure C# worker-safe builder that batches all road segments in a chunk into a single
    /// coarse-sampled asphalt ribbon <see cref="MeshBlueprint"/> for LOD1 mid-distance rendering.
    /// </summary>
    public static class Lod1RoadRibbonBuilder
    {
        public static MeshBlueprint BuildBatchedRibbon(
            IReadOnlyList<CanonicalRoadSegment> segments,
            string meshName = "LOD1_Roads_Proxy",
            float coarseSpacing = 14.0f,
            float layerElevationStep = 5.0f,
            IReadOnlyList<CanonicalRoadSegment> contextSegments = null)
        {
            var bp = new MeshBlueprint(meshName, initialVertexCapacity: 512, submeshCount: 1);
            if (segments == null || segments.Count == 0) return bp;

            var tris = bp.GetSubmeshTriangles(0);

            for (int s = 0; s < segments.Count; s++)
            {
                var seg = segments[s];
                if (seg?.Polyline == null || seg.Polyline.Length < 2) continue;

                // Skip tiny footways at LOD1 to save vertices
                if (seg.RoadClass == RoadClass.Footway || seg.RoadClass == RoadClass.Pedestrian)
                    continue;

                var pts = PolylineMath2D.ResamplePolyline(seg.Polyline, coarseSpacing);
                if (pts.Count < 2) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float elev = BridgeElevationResolver.ResolveRoadElevation(seg, contextSegments ?? segments, layerElevationStep);

                int firstVertex = bp.Vertices.Count;
                Vector3 prevLeft = Vector3.zero;
                Vector3 prevRight = Vector3.zero;
                float dist = 0f;

                for (int i = 0; i < pts.Count; i++)
                {
                    Vector3 cur = pts[i];
                    cur.y += elev;
                    if (i > 0) dist += Vector3.Distance(pts[i - 1], pts[i]);

                    Vector3 fwd = i == 0
                        ? (pts[1] - pts[0]).normalized
                        : (i == pts.Count - 1
                            ? (pts[i] - pts[i - 1]).normalized
                            : ((pts[i] - pts[i - 1]).normalized + (pts[i + 1] - pts[i]).normalized).normalized);
                    if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;

                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                    Vector3 leftPt = cur - right * leftOff;
                    Vector3 rightPt = cur + right * rightOff;

                    if (i > 0)
                    {
                        int baseIdx = bp.Vertices.Count;
                        bp.Vertices.Add(prevLeft);
                        bp.Vertices.Add(prevRight);
                        bp.Vertices.Add(leftPt);
                        bp.Vertices.Add(rightPt);

                        bp.Normals.Add(Vector3.up);
                        bp.Normals.Add(Vector3.up);
                        bp.Normals.Add(Vector3.up);
                        bp.Normals.Add(Vector3.up);

                        bp.Uvs.Add(new Vector2(0f, 0f));
                        bp.Uvs.Add(new Vector2(1f, 0f));
                        bp.Uvs.Add(new Vector2(0f, dist * 0.1f));
                        bp.Uvs.Add(new Vector2(1f, dist * 0.1f));

                        tris.Add(baseIdx);
                        tris.Add(baseIdx + 2);
                        tris.Add(baseIdx + 1);

                        tris.Add(baseIdx + 2);
                        tris.Add(baseIdx + 3);
                        tris.Add(baseIdx + 1);
                    }

                    prevLeft = leftPt;
                    prevRight = rightPt;
                }

                if (elev == 0f && seg.IsBridge)
                    RoadRibbonBuilder.JoinBridgeApproaches(bp, firstVertex, seg, contextSegments ?? segments, coarseSpacing);
            }

            return bp;
        }
    }
}
