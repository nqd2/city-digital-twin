using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Environment;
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
            IReadOnlyList<CanonicalRoadSegment> roadSegments = null,
            BuildingClearanceMap clearance = null)
        {
            var bp = new MeshBlueprint(meshName, initialVertexCapacity: 512, submeshCount: 1);
            if (buildings == null || buildings.Count == 0) return bp;

            triangulator ??= EarClippingTriangulator2D.Instance;
            if (clearance == null && roadSegments?.Count > 0)
                clearance = new BuildingClearanceMap(roadSegments, -1f);
            var tris = bp.GetSubmeshTriangles(0);

            for (int b = 0; b < buildings.Count; b++)
            {
                var building = buildings[b];
                if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;
                if (BuildingRoadClearanceClipper.IsUnsupportedElevatedStructure(building)) continue;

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

                if (clearance != null)
                {
                    pts = clearance.Clip(building, pts, out _);
                    n = pts.Length;
                    if (n < 3) continue;
                }

                float height = Mathf.Max(3.5f, building.Height);
                float minHeight = Mathf.Clamp(building.MinHeight, 0f, Mathf.Max(0f, height - 0.5f));
                Color wallColor = Palette[building.OsmWayId % (ulong)Palette.Length];
                Color roofColor = height > 22f ? new Color(.68f, .66f, .64f) : Roofs[building.OsmWayId % (ulong)Roofs.Length];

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

        private static readonly Color[] Roofs =
        {
            new Color(.52f, .26f, .19f), new Color(.31f, .31f, .32f), new Color(.40f, .47f, .49f),
            new Color(.55f, .46f, .37f), new Color(.37f, .24f, .20f), new Color(.69f, .65f, .59f)
        };

        // Extrude the same road-facing lots as near-field prefabs. The facade (not the
        // centre of the expanded footprint) owns the lot on both sides of an LOD seam.
        internal static void AppendStreets(MeshBlueprint mesh, StreetLotPlanResult plan, StreetDressingPlan dressing,
            float minX, float maxX, float minZ, float maxZ)
        {
            foreach (var row in plan.RoadsideRows)
            foreach (var lot in row.Lots)
            {
                Vector3 front = lot.FacadePos;
                if (front.x < minX || front.x >= maxX || front.z < minZ || front.z >= maxZ) continue;
                uint seed = unchecked((uint)lot.Seed);
                Vector3 right = Vector3.Cross(Vector3.up, lot.FacadeDir) * (lot.Width * .49f);
                Vector3 back = front - lot.FacadeDir * lot.Depth;
                Vector3 top = Vector3.up * (3.3f * (2 + (seed >> 8) % 4u));
                Color wall = Palette[seed % Palette.Length];
                Color roof = Roofs[(seed >> 12) % Roofs.Length];
                Vector3 a = front - right, b = front + right, c = back + right, d = back - right;
                Quad(mesh, a, b, b + top, a + top, wall);
                Quad(mesh, b, c, c + top, b + top, wall);
                Quad(mesh, c, d, d + top, c + top, wall);
                Quad(mesh, d, a, a + top, d + top, wall);
                Quad(mesh, a + top, b + top, c + top, d + top, roof);
            }
            foreach (var item in dressing.Items)
            {
                if (item.Kind != StreetDressingKind.Tree) continue;
                var center = item.Position + Vector3.up * (5.1f * item.Scale);
                var tip = center + Vector3.up * (2.9f * item.Scale);
                var bottom = center - Vector3.up * (2.2f * item.Scale);
                Color leaf = new Color(.22f + item.VariantIndex * .035f, .44f, .15f);
                Vector3 axis = Vector3.right * (2.35f * item.Scale);
                for (int side = 0; side < 6; side++)
                {
                    Vector3 next = new Vector3(.5f * axis.x + .8660254f * axis.z, 0, .5f * axis.z - .8660254f * axis.x);
                    Triangle(mesh, center + axis, center + next, tip, leaf);
                    Triangle(mesh, center + next, center + axis, bottom, leaf * .78f);
                    axis = next;
                }
                Vector3 r = Vector3.right * .14f, f = Vector3.forward * .14f;
                var bark = new Color(.30f, .23f, .17f);
                Quad(mesh, item.Position - r, item.Position + r, center + r, center - r, bark);
                Quad(mesh, item.Position - f, item.Position + f, center + f, center - f, bark);
            }
        }

        private static void Vertex(MeshBlueprint mesh, Vector3 point, Vector3 normal, Color color)
        {
            mesh.Vertices.Add(point);
            mesh.Normals.Add(normal);
            mesh.Uvs.Add(Vector2.zero);
            mesh.Colors.Add(color);
        }

        private static Vector3 Triangle(MeshBlueprint mesh, Vector3 a, Vector3 b, Vector3 c, Color color)
        {
            int start = mesh.Vertices.Count;
            Vector3 n = Vector3.Cross(b - a, c - a).normalized;
            Vertex(mesh, a, n, color); Vertex(mesh, b, n, color); Vertex(mesh, c, n, color);
            var tris = mesh.GetSubmeshTriangles(0);
            tris.Add(start); tris.Add(start + 1); tris.Add(start + 2);
            return n;
        }

        private static void Quad(MeshBlueprint mesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
        {
            int start = mesh.Vertices.Count;
            Vector3 normal = Triangle(mesh, a, b, c, color);
            Vertex(mesh, d, normal, color);
            var tris = mesh.GetSubmeshTriangles(0);
            tris.Add(start); tris.Add(start + 2); tris.Add(start + 3);
        }
    }
}
