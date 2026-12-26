using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    internal struct JunctionLayerSurface
    {
        public sbyte Layer;
        public string ObjectName;
        public MeshBlueprint Blueprint;
    }

    /// <summary>
    /// Pure C# junction polygon construction and triangulation via <see cref="IPolygonTriangulator2D"/>.
    /// </summary>
    internal static class JunctionSurfaceBuilder
    {
        public static List<JunctionLayerSurface> BuildJunctionSurfaces(
            CanonicalJunction junction,
            RoadNetworkData data,
            float layerElevationStep,
            RoadWidthTaperSolver taperSolver = null,
            IPolygonTriangulator2D triangulator = null)
        {
            var results = new List<JunctionLayerSurface>();
            if (junction == null || junction.ConnectedSegmentIds == null || junction.ConnectedSegmentIds.Count < 2)
                return results;

            triangulator ??= EarClippingTriangulator2D.Instance;

            var layerGroups = new Dictionary<sbyte, List<Vector3>>();
            foreach (var segId in junction.ConnectedSegmentIds)
            {
                if (!data.TryGetSegment(segId, out var segment) || segment.Polyline == null || segment.Polyline.Length < 2)
                    continue;

                if (!layerGroups.TryGetValue(segment.Layer, out var group))
                {
                    group = new List<Vector3>();
                    layerGroups[segment.Layer] = group;
                }

                float distStart = Vector3.Distance(segment.StartPosition, junction.Position);
                float distEnd = Vector3.Distance(segment.EndPosition, junction.Position);

                bool atStart = distStart < distEnd;
                Vector3 endPt = atStart ? segment.StartPosition : segment.EndPosition;
                Vector3 dir = (atStart
                    ? (segment.Polyline[1] - segment.Polyline[0])
                    : (segment.Polyline[segment.Polyline.Length - 1] - segment.Polyline[segment.Polyline.Length - 2])).normalized;
                Vector3 normal = Vector3.Cross(dir, Vector3.up).normalized;

                RoadWidthTaperSolver.GetBaseOffsets(segment, out float leftOff, out float rightOff);
                if (taperSolver != null && taperSolver.TryGetTaper(segment.SegmentId, out var tp))
                {
                    if (atStart && tp.HasStartTaper) { leftOff = tp.StartLeftOff; rightOff = tp.StartRightOff; }
                    else if (!atStart && tp.HasEndTaper) { leftOff = tp.EndLeftOff; rightOff = tp.EndRightOff; }
                }

                group.Add(endPt + normal * leftOff);
                group.Add(endPt - normal * rightOff);
            }

            foreach (var kvp in layerGroups)
            {
                sbyte layer = kvp.Key;
                var perimeterPoints = kvp.Value;
                if (perimeterPoints.Count < 3) continue;

                Vector3 center = junction.Position;
                perimeterPoints.Sort((a, b) =>
                {
                    float angleA = Mathf.Atan2(a.z - center.z, a.x - center.x);
                    float angleB = Mathf.Atan2(b.z - center.z, b.x - center.x);
                    return angleA.CompareTo(angleB);
                });

                var ring2D = new List<Vector2>(perimeterPoints.Count);
                for (int i = 0; i < perimeterPoints.Count; i++)
                {
                    ring2D.Add(new Vector2(perimeterPoints[i].x, perimeterPoints[i].z));
                }

                var triRes = triangulator.Triangulate(ring2D, null);
                if (!triRes.Success) continue;

                float layerElevation = layer * layerElevationStep;
                var bp = new MeshBlueprint($"Junction_{junction.JunctionId}_Mesh", triRes.Vertices.Length);
                for (int i = 0; i < triRes.Vertices.Length; i++)
                {
                    Vector2 v = triRes.Vertices[i];
                    bp.Vertices.Add(new Vector3(v.x, layerElevation, v.y));
                    bp.Normals.Add(Vector3.up);
                    bp.Uvs.Add(new Vector2(v.x * 0.1f, v.y * 0.1f));
                }

                for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
                {
                    bp.AddUpwardTriangle(triRes.Triangles[t], triRes.Triangles[t + 1], triRes.Triangles[t + 2]);
                }

                if (!bp.IsEmpty)
                {
                    results.Add(new JunctionLayerSurface
                    {
                        Layer = layer,
                        ObjectName = $"Junction_{junction.JunctionId}_Layer{layer}",
                        Blueprint = bp
                    });
                }
            }

            return results;
        }
    }
}
