using System;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# building extrusion entrypoints emitting 2-submesh <see cref="MeshBlueprint"/>s
    /// (submesh 0 = walls/parapets, submesh 1 = roof) for Hanoi procedural and legacy solid buildings.
    /// </summary>
    internal static class BuildingExtrusionBuilder
    {
        public static MeshBlueprint BuildHanoiProceduralBlueprint(
            CanonicalBuilding building,
            string meshName,
            Vector3[] cleanPts,
            Vector3 center,
            float polyArea,
            Vector2 nearestRoadDir,
            ITrimAtlasProvider atlas,
            IPolygonTriangulator2D triangulator = null)
        {
            if (building == null || cleanPts == null || cleanPts.Length < 3 || atlas == null) return null;

            int n = cleanPts.Length;
            Vector3[] localBase = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                localBase[i] = new Vector3(cleanPts[i].x - center.x, 0f, cleanPts[i].z - center.z);
            }
            FootprintObbSolver.EnsureCounterClockwiseXZ(localBase);

            float totalHeight = Mathf.Max(3.6f, building.Height);
            float minHeight = Mathf.Clamp(building.MinHeight, 0f, Mathf.Max(0f, totalHeight - 1.0f));
            float height = totalHeight - minHeight;
            int levels = Mathf.Max(1, Mathf.RoundToInt(building.BuildingLevels));
            if (levels == 1 && height >= 6.0f) levels = Mathf.Max(2, Mathf.RoundToInt(height / 3.3f));

            bool isTower = levels > 4 || polyArea > 180.0f
                           || string.Equals(building.BuildingType, "apartments", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "commercial", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "office", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(building.BuildingType, "hospital", StringComparison.OrdinalIgnoreCase);

            var bp = new MeshBlueprint(meshName, initialVertexCapacity: 128, submeshCount: 2);
            Vector4 seedPos = new Vector4(center.x, center.y, center.z, 2.0f);
            uint hash = (uint)(building.OsmWayId ^ (building.OsmWayId >> 17));

            if (isTower)
            {
                ProceduralFacadeBuilder.BuildTowerWalls(localBase, height, building.BuildingType, hash, seedPos, atlas, bp);
            }
            else
            {
                ProceduralFacadeBuilder.BuildTubeStyleProceduralWalls(localBase, height, levels, nearestRoadDir, hash, seedPos, atlas, bp);
            }

            bool isGabled = string.Equals(building.RoofShape, "gabled", StringComparison.OrdinalIgnoreCase) && n == 4;
            if (isGabled)
            {
                Color roofTint = (hash & 1) == 0
                    ? new Color(0.62f, 0.17f, 0.11f, 0f)
                    : new Color(0.18f, 0.34f, 0.54f, 0f);
                BuildingRoofBuilder.BuildHanoiGabledRoof(localBase, height, roofTint, seedPos, atlas, bp);
            }
            else
            {
                BuildingRoofBuilder.BuildHanoiFlatRoof(localBase, height, isTower, seedPos, atlas, triangulator, bp);
            }

            if (minHeight > 0.05f)
            {
                for (int i = 0; i < bp.Vertices.Count; i++)
                {
                    Vector3 v = bp.Vertices[i];
                    v.y += minHeight;
                    bp.Vertices[i] = v;
                }
            }

            return bp;
        }

        public static MeshBlueprint BuildLegacySolidBlueprint(
            CanonicalBuilding building,
            string meshName,
            bool twoSidedWalls,
            IPolygonTriangulator2D triangulator = null,
            Vector3[] clippedFootprint = null)
        {
            if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) return null;

            var pts = clippedFootprint ?? building.FootprintLocal;
            int n = pts.Length;
            Vector3 center = building.Center;
            Vector3[] localBase = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                localBase[i] = pts[i] - center;
                localBase[i].y = 0f;
            }

            float totalHeight = Mathf.Max(2.5f, building.Height);
            float minHeight = Mathf.Clamp(building.MinHeight, 0f, Mathf.Max(0f, totalHeight - 1.0f));
            float height = totalHeight - minHeight;
            float levels = Mathf.Max(1.0f, building.BuildingLevels);

            var bp = new MeshBlueprint(meshName, initialVertexCapacity: n * 6, submeshCount: 2);
            var wallIndices = bp.GetSubmeshTriangles(0);

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[next];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.05f) continue;

                Vector3 v1 = p1, v2 = p2, v3 = p1 + new Vector3(0, height, 0), v4 = p2 + new Vector3(0, height, 0);
                Vector3 edge = (v2 - v1).normalized;
                Vector3 wallNormal = Vector3.Cross(edge, Vector3.up).normalized;

                int baseIdx = bp.Vertices.Count;
                bp.Vertices.Add(v1); bp.Vertices.Add(v2); bp.Vertices.Add(v3); bp.Vertices.Add(v4);
                bp.Normals.Add(wallNormal); bp.Normals.Add(wallNormal); bp.Normals.Add(wallNormal); bp.Normals.Add(wallNormal);

                float uScale = wallLen / 4.0f;
                float vScale = levels;
                bp.Uvs.Add(new Vector2(0f, 0f)); bp.Uvs.Add(new Vector2(uScale, 0f));
                bp.Uvs.Add(new Vector2(0f, vScale)); bp.Uvs.Add(new Vector2(uScale, vScale));

                wallIndices.Add(baseIdx + 0); wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 1);
                wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 3); wallIndices.Add(baseIdx + 1);

                if (twoSidedWalls)
                {
                    wallIndices.Add(baseIdx + 1); wallIndices.Add(baseIdx + 2); wallIndices.Add(baseIdx + 0);
                    wallIndices.Add(baseIdx + 1); wallIndices.Add(baseIdx + 3); wallIndices.Add(baseIdx + 2);
                }
            }

            if (string.Equals(building.RoofShape, "gabled", StringComparison.OrdinalIgnoreCase) && n == 4)
            {
                BuildingRoofBuilder.BuildLegacyGabledRoof(localBase, height, bp);
            }
            else
            {
                BuildingRoofBuilder.BuildLegacyFlatRoof(localBase, height, triangulator, bp);
            }

            if (minHeight > 0.05f)
            {
                for (int i = 0; i < bp.Vertices.Count; i++)
                {
                    Vector3 v = bp.Vertices[i];
                    v.y += minHeight;
                    bp.Vertices[i] = v;
                }
            }

            return bp;
        }
    }
}
