using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# spatial-chunked tree mesh blueprint builder (submesh 0 = bark, submesh 1 = foliage cards).
    /// </summary>
    internal static class TreeMeshBuilder
    {
        public const float DefaultChunkSize = 150.0f;

        public static Dictionary<(int cx, int cz), MeshBlueprint> BuildChunkedBlueprints(
            IReadOnlyList<TreeInstance> instances,
            string chunkPrefix,
            float chunkSize = DefaultChunkSize)
        {
            var chunks = new Dictionary<(int, int), MeshBlueprint>();
            if (instances == null || instances.Count == 0) return chunks;

            for (int i = 0; i < instances.Count; i++)
            {
                var inst = instances[i];
                var key = (Mathf.FloorToInt(inst.Position.x / chunkSize), Mathf.FloorToInt(inst.Position.z / chunkSize));
                if (!chunks.TryGetValue(key, out var chunk))
                {
                    chunk = new MeshBlueprint($"{chunkPrefix}_{key.Item1}_{key.Item2}_Mesh", 2048, submeshCount: 2);
                    chunks[key] = chunk;
                }
                AppendTreeGeometry(chunk, inst);
            }

            return chunks;
        }

        private static void AppendTreeGeometry(MeshBlueprint b, TreeInstance inst)
        {
            float h = inst.Height;
            float rCanopy = inst.Radius;
            float trunkH = h * 0.48f;
            float baseR = Mathf.Clamp(h * 0.032f, 0.12f, 0.36f);
            float topR = baseR * 0.55f;

            AddTaperedBranch(b, inst.Position, inst.Position + Vector3.up * trunkH, baseR, topR, 6);

            float limbBaseY = trunkH * 0.72f;
            for (int k = 0; k < 3; k++)
            {
                float a = inst.YawRad + k * (Mathf.PI * 2f / 3f);
                Vector3 p0 = inst.Position + new Vector3(0f, limbBaseY, 0f);
                Vector3 dir = new Vector3(Mathf.Cos(a) * 0.55f, 0.83f, Mathf.Sin(a) * 0.55f).normalized;
                Vector3 p1 = p0 + dir * (h * 0.32f);
                AddTaperedBranch(b, p0, p1, topR * 0.85f, topR * 0.35f, 4);
            }

            Vector3 crownCenter = inst.Position + Vector3.up * (h * 0.68f);
            int cards = inst.VariantIndex == 2 ? 18 : 14;
            for (int c = 0; c < cards; c++)
            {
                float frac = (c + 0.5f) / cards;
                float phi = Mathf.Acos(1f - 2f * Mathf.Min(0.88f, frac * 0.85f));
                float theta = inst.YawRad + c * 2.3999632f;

                Vector3 offset = new Vector3(
                    Mathf.Sin(phi) * Mathf.Cos(theta) * rCanopy * 0.52f,
                    Mathf.Cos(phi) * (h * 0.24f),
                    Mathf.Sin(phi) * Mathf.Sin(theta) * rCanopy * 0.52f);

                if (inst.VariantIndex == 2) offset.y -= 0.18f * h * 0.25f;

                Vector3 cardCenter = crownCenter + offset;
                float cardSize = rCanopy * (0.95f + 0.25f * Mathf.Sin(c * 1.7f));
                float shade = Mathf.Lerp(0.76f, 1.08f, Mathf.Clamp01((cardCenter.y - (inst.Position.y + trunkH * 0.6f)) / (h * 0.55f)));
                Color cardCol = inst.FoliageTint * shade;
                cardCol.a = 1f;

                Vector3 upTilt = (offset.normalized + Vector3.up * 0.6f).normalized;
                AddCrossedLeafCard(b, cardCenter, cardSize, theta + c * 0.7f, upTilt, cardCol);
            }
        }

        private static void AddTaperedBranch(MeshBlueprint b, Vector3 p0, Vector3 p1, float r0, float r1, int sides)
        {
            Vector3 axis = p1 - p0;
            float len = axis.magnitude;
            if (len < 0.05f) return;
            axis /= len;

            Vector3 refV = Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 u = Vector3.Cross(axis, refV).normalized;
            Vector3 v = Vector3.Cross(axis, u).normalized;

            int baseIdx = b.Vertices.Count;
            for (int i = 0; i <= sides; i++)
            {
                float ang = (i % sides) * (Mathf.PI * 2f / sides);
                Vector3 rad = Mathf.Cos(ang) * u + Mathf.Sin(ang) * v;
                float uTex = i / (float)sides;

                b.Vertices.Add(p0 + rad * r0);
                b.Normals.Add(rad);
                b.Uvs.Add(new Vector2(uTex, 0f));
                b.Colors.Add(Color.white);

                b.Vertices.Add(p1 + rad * r1);
                b.Normals.Add(rad);
                b.Uvs.Add(new Vector2(uTex, len * 0.4f));
                b.Colors.Add(Color.white);
            }

            var barkTris = b.GetSubmeshTriangles(0);
            for (int i = 0; i < sides; i++)
            {
                int a = baseIdx + i * 2;
                int c = a + 2;
                barkTris.Add(a); barkTris.Add(a + 1); barkTris.Add(c);
                barkTris.Add(a + 1); barkTris.Add(c + 1); barkTris.Add(c);
            }
        }

        private static void AddCrossedLeafCard(MeshBlueprint b, Vector3 center, float size, float yaw, Vector3 normalHint, Color col)
        {
            float hs = size * 0.5f;
            Vector3 right = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw)) * hs;
            Vector3 up = Vector3.Cross(right, normalHint).normalized * hs;
            if (up.sqrMagnitude < 0.01f) up = Vector3.up * hs;
            Vector3 n = normalHint;

            int idx = b.Vertices.Count;
            b.Vertices.Add(center - right - up);
            b.Vertices.Add(center + right - up);
            b.Vertices.Add(center + right + up);
            b.Vertices.Add(center - right + up);

            for (int k = 0; k < 4; k++)
            {
                b.Normals.Add(n);
                b.Colors.Add(col);
            }
            b.Uvs.Add(new Vector2(0f, 0f));
            b.Uvs.Add(new Vector2(1f, 0f));
            b.Uvs.Add(new Vector2(1f, 1f));
            b.Uvs.Add(new Vector2(0f, 1f));

            var foliageTris = b.GetSubmeshTriangles(1);
            foliageTris.Add(idx); foliageTris.Add(idx + 2); foliageTris.Add(idx + 1);
            foliageTris.Add(idx); foliageTris.Add(idx + 3); foliageTris.Add(idx + 2);
        }
    }
}
