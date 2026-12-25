using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# roof builders (Hanoi flat/gabled & legacy flat/gabled) using <see cref="IPolygonTriangulator2D"/>.
    /// </summary>
    internal static class BuildingRoofBuilder
    {
        public static void BuildHanoiFlatRoof(
            Vector3[] localBase,
            float height,
            bool isTower,
            Vector4 seedPos,
            ITrimAtlasProvider atlas,
            IPolygonTriangulator2D triangulator,
            MeshBlueprint bp)
        {
            int n = localBase.Length;
            if (n < 3) return;

            var roofReg = isTower ? TrimRegion.Concrete : TrimRegion.Rooftop;
            Rect roofRect = atlas.GetUvRect(roofReg);
            Color roofCol = atlas.GetVertexColor(roofReg);

            Rect parapetRect = atlas.GetUvRect(TrimRegion.Plaster);
            Color parapetCol = atlas.GetVertexColor(TrimRegion.Plaster);
            var wallIndices = bp.GetSubmeshTriangles(0);
            var roofIndices = bp.GetSubmeshTriangles(1);
            float parapetH = 0.42f;

            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float len = Vector3.Distance(p1, p2);
                if (len < 0.1f) continue;
                Vector3 edge = (p2 - p1) / len;
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;

                ProceduralFacadeBuilder.AddOutwardQuad(
                    p1 + Vector3.up * height, p2 + Vector3.up * height,
                    p1 + Vector3.up * (height + parapetH), p2 + Vector3.up * (height + parapetH),
                    outNorm, parapetRect, Vector2.zero, Vector2.zero, seedPos, parapetCol,
                    bp, wallIndices);
            }

            var ring2D = new List<Vector2>(n);
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                Vector3 p = localBase[i];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;

                Vector2 v2 = new Vector2(p.x, p.z);
                if (ring2D.Count > 0 && Vector2.Distance(v2, ring2D[ring2D.Count - 1]) < 0.1f) continue;
                ring2D.Add(v2);
            }

            float spanX = Mathf.Max(maxX - minX, 0.1f);
            float spanZ = Mathf.Max(maxZ - minZ, 0.1f);
            float roofY = height + parapetH * 0.25f;

            var triRes = (triangulator ?? EarClippingTriangulator2D.Instance).Triangulate(ring2D, null);
            if (triRes.Success)
            {
                int baseV = bp.Vertices.Count;
                for (int i = 0; i < triRes.Vertices.Length; i++)
                {
                    Vector2 v = triRes.Vertices[i];
                    bp.Vertices.Add(new Vector3(v.x, roofY, v.y));
                    bp.Normals.Add(Vector3.up);
                    float u = Mathf.Lerp(roofRect.xMin, roofRect.xMax, Mathf.Clamp01((v.x - minX) / spanX));
                    float vv = Mathf.Lerp(roofRect.yMin, roofRect.yMax, Mathf.Clamp01((v.y - minZ) / spanZ));
                    bp.Uvs.Add(new Vector2(u, vv));
                    bp.Uv1.Add(Vector2.zero);
                    bp.Uv2.Add(seedPos);
                    bp.Colors.Add(roofCol);
                }

                for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
                {
                    bp.AddUpwardTriangle(baseV + triRes.Triangles[t], baseV + triRes.Triangles[t + 1], baseV + triRes.Triangles[t + 2], submesh: 1);
                }
                return;
            }

            // Fallback fan
            int centerIdx = bp.Vertices.Count;
            bp.Vertices.Add(new Vector3(0f, roofY, 0f));
            bp.Normals.Add(Vector3.up);
            bp.Uvs.Add(roofRect.center);
            bp.Uv1.Add(Vector2.zero);
            bp.Uv2.Add(seedPos);
            bp.Colors.Add(roofCol);

            int[] topIdx = new int[n];
            for (int i = 0; i < n; i++)
            {
                topIdx[i] = bp.Vertices.Count;
                bp.Vertices.Add(new Vector3(localBase[i].x, roofY, localBase[i].z));
                bp.Normals.Add(Vector3.up);
                float u = Mathf.Lerp(roofRect.xMin, roofRect.xMax, (localBase[i].x - minX) / spanX);
                float v = Mathf.Lerp(roofRect.yMin, roofRect.yMax, (localBase[i].z - minZ) / spanZ);
                bp.Uvs.Add(new Vector2(u, v));
                bp.Uv1.Add(Vector2.zero);
                bp.Uv2.Add(seedPos);
                bp.Colors.Add(roofCol);
            }

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                roofIndices.Add(centerIdx);
                roofIndices.Add(topIdx[next]);
                roofIndices.Add(topIdx[i]);
            }
        }

        public static void BuildHanoiGabledRoof(
            Vector3[] localBase,
            float height,
            Color roofTint,
            Vector4 seedPos,
            ITrimAtlasProvider atlas,
            MeshBlueprint bp)
        {
            Rect roofRect = atlas.GetUvRect(TrimRegion.Roof);
            Rect gableWallRect = atlas.GetUvRect(TrimRegion.Plaster);
            Color gableWallCol = atlas.GetVertexColor(TrimRegion.Plaster);
            var roofIndices = bp.GetSubmeshTriangles(1);

            Vector3 p0 = localBase[0], p1 = localBase[1], p2 = localBase[2], p3 = localBase[3];
            float d01 = Vector3.Distance(p0, p1);
            float d12 = Vector3.Distance(p1, p2);

            Vector3 b0, b1, b2, b3, midA, midB;
            float ridgeH = Mathf.Clamp(Mathf.Min(d01, d12) * 0.25f, 1.4f, 3.2f);
            float ridgeY = height + ridgeH;

            if (d01 < d12)
            {
                midA = (p0 + p1) * 0.5f; midA.y = ridgeY;
                midB = (p2 + p3) * 0.5f; midB.y = ridgeY;
                b0 = p0; b1 = p1; b2 = p2; b3 = p3;
            }
            else
            {
                midA = (p1 + p2) * 0.5f; midA.y = ridgeY;
                midB = (p3 + p0) * 0.5f; midB.y = ridgeY;
                b0 = p1; b1 = p2; b2 = p3; b3 = p0;
            }
            b0.y = b1.y = b2.y = b3.y = height;

            ProceduralFacadeBuilder.AddOutwardTriangle(b0, b1, midA, gableWallRect, gableWallCol, seedPos, bp, roofIndices);
            ProceduralFacadeBuilder.AddOutwardTriangle(b2, b3, midB, gableWallRect, gableWallCol, seedPos, bp, roofIndices);

            Vector3 nSlope1 = Vector3.Cross(midA - b1, b2 - b1).normalized;
            if (nSlope1.y < 0) nSlope1 = -nSlope1;
            ProceduralFacadeBuilder.AddOutwardQuad(b1, b2, midA, midB, nSlope1, roofRect, Vector2.zero, Vector2.zero, seedPos, roofTint, bp, roofIndices);

            Vector3 nSlope2 = Vector3.Cross(midB - b3, b0 - b3).normalized;
            if (nSlope2.y < 0) nSlope2 = -nSlope2;
            ProceduralFacadeBuilder.AddOutwardQuad(b3, b0, midB, midA, nSlope2, roofRect, Vector2.zero, Vector2.zero, seedPos, roofTint, bp, roofIndices);
        }

        public static void BuildLegacyFlatRoof(
            Vector3[] localBase,
            float height,
            IPolygonTriangulator2D triangulator,
            MeshBlueprint bp)
        {
            int n = localBase.Length;
            var ring2D = new List<Vector2>(n);
            for (int i = 0; i < n; i++)
            {
                Vector2 v2 = new Vector2(localBase[i].x, localBase[i].z);
                if (ring2D.Count > 0 && Vector2.Distance(v2, ring2D[ring2D.Count - 1]) < 0.1f) continue;
                ring2D.Add(v2);
            }

            var roofIndices = bp.GetSubmeshTriangles(1);
            var triRes = (triangulator ?? EarClippingTriangulator2D.Instance).Triangulate(ring2D, null);
            if (triRes.Success)
            {
                int baseV = bp.Vertices.Count;
                for (int i = 0; i < triRes.Vertices.Length; i++)
                {
                    Vector2 v = triRes.Vertices[i];
                    bp.Vertices.Add(new Vector3(v.x, height, v.y));
                    bp.Normals.Add(Vector3.up);
                    bp.Uvs.Add(new Vector2(v.x * 0.1f, v.y * 0.1f));
                }
                for (int t = 0; t + 2 < triRes.Triangles.Length; t += 3)
                {
                    int i0 = baseV + triRes.Triangles[t];
                    int i1 = baseV + triRes.Triangles[t + 1];
                    int i2 = baseV + triRes.Triangles[t + 2];
                    roofIndices.Add(i0); roofIndices.Add(i2); roofIndices.Add(i1);
                    roofIndices.Add(i0); roofIndices.Add(i1); roofIndices.Add(i2);
                }
                return;
            }

            int centerIdx = bp.Vertices.Count;
            bp.Vertices.Add(new Vector3(0, height, 0)); bp.Normals.Add(Vector3.up); bp.Uvs.Add(new Vector2(0.5f, 0.5f));
            int[] topIdx = new int[n];
            for (int i = 0; i < n; i++)
            {
                topIdx[i] = bp.Vertices.Count;
                bp.Vertices.Add(new Vector3(localBase[i].x, height, localBase[i].z));
                bp.Normals.Add(Vector3.up);
                bp.Uvs.Add(new Vector2(localBase[i].x * 0.1f, localBase[i].z * 0.1f));
            }
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                roofIndices.Add(centerIdx); roofIndices.Add(topIdx[i]); roofIndices.Add(topIdx[next]);
                roofIndices.Add(centerIdx); roofIndices.Add(topIdx[next]); roofIndices.Add(topIdx[i]);
            }
        }

        public static void BuildLegacyGabledRoof(Vector3[] localBase, float height, MeshBlueprint bp)
        {
            Vector3 p0 = localBase[0], p1 = localBase[1], p2 = localBase[2], p3 = localBase[3];
            float d01 = Vector3.Distance(p0, p1), d12 = Vector3.Distance(p1, p2);
            Vector3 midA, midB, b0, b1, b2, b3;
            float totalRidgeY = height + Mathf.Clamp(height * 0.25f, 2.0f, 6.0f);

            if (d01 < d12) { midA = (p0 + p1) * 0.5f; midB = (p2 + p3) * 0.5f; b0 = p0; b1 = p1; b2 = p2; b3 = p3; }
            else { midA = (p1 + p2) * 0.5f; midB = (p3 + p0) * 0.5f; b0 = p1; b1 = p2; b2 = p3; b3 = p0; }
            midA.y = midB.y = totalRidgeY;
            b0.y = b1.y = b2.y = b3.y = height;

            var roofIndices = bp.GetSubmeshTriangles(1);
            AddLegacyTriTwoSided(b0, midA, b1, bp, roofIndices);
            AddLegacyTriTwoSided(b2, midB, b3, bp, roofIndices);
            AddLegacyQuadTwoSided(b1, b2, midB, midA, bp, roofIndices);
            AddLegacyQuadTwoSided(b3, b0, midA, midB, bp, roofIndices);
        }

        private static void AddLegacyTriTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, MeshBlueprint bp, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(v0); bp.Vertices.Add(v1); bp.Vertices.Add(v2);
            bp.Normals.Add(norm); bp.Normals.Add(norm); bp.Normals.Add(norm);
            bp.Uvs.Add(new Vector2(0f, 0f)); bp.Uvs.Add(new Vector2(0.5f, 1f)); bp.Uvs.Add(new Vector2(1f, 0f));
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
        }

        private static void AddLegacyQuadTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, MeshBlueprint bp, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(v0); bp.Vertices.Add(v1); bp.Vertices.Add(v2); bp.Vertices.Add(v3);
            bp.Normals.Add(norm); bp.Normals.Add(norm); bp.Normals.Add(norm); bp.Normals.Add(norm);
            bp.Uvs.Add(new Vector2(0f, 0f)); bp.Uvs.Add(new Vector2(1f, 0f)); bp.Uvs.Add(new Vector2(1f, 1f)); bp.Uvs.Add(new Vector2(0f, 1f));
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 3); indices.Add(baseIdx + 2);
        }
    }
}
