using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# worker-safe builder that batches all buildings in a chunk into a single low-poly
    /// extruded <see cref="MeshBlueprint"/> with flat roofs and vertex colors for LOD1 mid-distance rendering.
    /// </summary>
    public static class Lod1BuildingProxyBuilder
    {
        private static readonly Color[] Palette =
        {
            new Color(0.76f, 0.74f, 0.68f, 1f),
            new Color(0.68f, 0.65f, 0.62f, 1f),
            new Color(0.80f, 0.77f, 0.70f, 1f),
            new Color(0.62f, 0.64f, 0.68f, 1f),
            new Color(0.74f, 0.68f, 0.62f, 1f)
        };

        public static MeshBlueprint BuildBatchedProxy(
            IReadOnlyList<CanonicalBuilding> buildings,
            string meshName = "LOD1_Buildings_Proxy",
            IPolygonTriangulator2D triangulator = null,
            IReadOnlyList<CanonicalRoadSegment> roadSegments = null)
        {
            var bp = new MeshBlueprint(meshName, initialVertexCapacity: 512, submeshCount: 1);
            if (buildings == null || buildings.Count == 0) return bp;

            triangulator ??= EarClippingTriangulator2D.Instance;
            var tris = bp.GetSubmeshTriangles(0);

            for (int b = 0; b < buildings.Count; b++)
            {
                var building = buildings[b];
                if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;

                // Strip closing duplicate vertex if present
                int n = building.FootprintLocal.Length;
                if (n > 3 && Vector3.SqrMagnitude(building.FootprintLocal[0] - building.FootprintLocal[n - 1]) < 1e-4f)
                {
                    n--;
                }
                if (n < 3) continue;

                Vector3[] pts = new Vector3[n];
                for (int i = 0; i < n; i++) pts[i] = building.FootprintLocal[i];
                FootprintObbSolver.EnsureCounterClockwiseXZ(pts);

                if (roadSegments != null && roadSegments.Count > 0)
                {
                    pts = BuildingRoadClearanceClipper.ClipAgainstRoads(building, pts, roadSegments, out _);
                    n = pts.Length;
                    if (n < 3) continue;
                }

                float height = Mathf.Max(3.5f, building.Height);
                float minHeight = Mathf.Clamp(building.MinHeight, 0f, Mathf.Max(0f, height - 0.5f));
                Color wallColor = Palette[(int)((building.OsmWayId + (ulong)b) % (ulong)Palette.Length)];
                Color roofColor = wallColor * 0.85f;
                roofColor.a = 1f;

                // Extruded outer walls (single-sided, 1 quad per footprint edge)
                for (int i = 0; i < n; i++)
                {
                    Vector3 p0 = pts[i];
                    Vector3 p1 = pts[(i + 1) % n];
                    Vector3 edge = p1 - p0;
                    if (edge.sqrMagnitude < 1e-5f) continue;

                    Vector3 normal = new Vector3(edge.z, 0f, -edge.x).normalized;
                    Vector3 b0 = new Vector3(p0.x, p0.y + minHeight, p0.z);
                    Vector3 b1 = new Vector3(p1.x, p1.y + minHeight, p1.z);
                    Vector3 t0 = new Vector3(p0.x, p0.y + height, p0.z);
                    Vector3 t1 = new Vector3(p1.x, p1.y + height, p1.z);

                    int baseIdx = bp.Vertices.Count;
                    bp.Vertices.Add(b0);
                    bp.Vertices.Add(b1);
                    bp.Vertices.Add(t1);
                    bp.Vertices.Add(t0);

                    bp.Normals.Add(normal);
                    bp.Normals.Add(normal);
                    bp.Normals.Add(normal);
                    bp.Normals.Add(normal);

                    bp.Uvs.Add(new Vector2(0f, 0f));
                    bp.Uvs.Add(new Vector2(1f, 0f));
                    bp.Uvs.Add(new Vector2(1f, 1f));
                    bp.Uvs.Add(new Vector2(0f, 1f));

                    bp.Colors.Add(wallColor);
                    bp.Colors.Add(wallColor);
                    bp.Colors.Add(wallColor);
                    bp.Colors.Add(wallColor);

                    tris.Add(baseIdx);
                    tris.Add(baseIdx + 2);
                    tris.Add(baseIdx + 1);

                    tris.Add(baseIdx);
                    tris.Add(baseIdx + 3);
                    tris.Add(baseIdx + 2);
                }

                // Flat roof cap
                var ring2D = new List<Vector2>(n);
                for (int i = 0; i < n; i++) ring2D.Add(new Vector2(pts[i].x, pts[i].z));
                var triRes = triangulator.Triangulate(ring2D);
                if (triRes.Success)
                {
                    int roofBase = bp.Vertices.Count;
                    float roofY = pts[0].y + height;
                    for (int i = 0; i < triRes.Vertices.Length; i++)
                    {
                        Vector2 v2 = triRes.Vertices[i];
                        bp.Vertices.Add(new Vector3(v2.x, roofY, v2.y));
                        bp.Normals.Add(Vector3.up);
                        bp.Uvs.Add(new Vector2(v2.x * 0.05f, v2.y * 0.05f));
                        bp.Colors.Add(roofColor);
                    }

                    for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
                    {
                        bp.AddUpwardTriangle(
                            roofBase + triRes.Triangles[t],
                            roofBase + triRes.Triangles[t + 1],
                            roofBase + triRes.Triangles[t + 2],
                            submesh: 0);
                    }
                }
            }

            return bp;
        }
    }
}
