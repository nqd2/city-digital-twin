using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Pure C# mesh accumulator (zero UnityEngine.Mesh or GameObject allocations).
    /// Supports optional UV1, UV2 (Vector4), vertex colors, and multi-submesh triangle lists
    /// so Geometry.Core remains thread/worker-safe for runtime chunk streaming.
    /// </summary>
    public sealed class MeshBlueprint
    {
        public string Name;
        public readonly List<Vector3> Vertices;
        public readonly List<Vector3> Normals;
        public readonly List<Vector2> Uvs;
        public readonly List<Vector2> Uv1;
        public readonly List<Vector4> Uv2;
        public readonly List<Color> Colors;
        public readonly List<List<int>> SubmeshTriangles;

        public MeshBlueprint(string name = "ProceduralMesh", int initialVertexCapacity = 256, int submeshCount = 1)
        {
            Name = name;
            Vertices = new List<Vector3>(initialVertexCapacity);
            Normals = new List<Vector3>(initialVertexCapacity);
            Uvs = new List<Vector2>(initialVertexCapacity);
            Uv1 = new List<Vector2>();
            Uv2 = new List<Vector4>();
            Colors = new List<Color>();

            int count = Mathf.Max(1, submeshCount);
            SubmeshTriangles = new List<List<int>>(count);
            for (int i = 0; i < count; i++)
            {
                SubmeshTriangles.Add(new List<int>(initialVertexCapacity * 2));
            }
        }

        public bool IsEmpty
        {
            get
            {
                if (Vertices.Count == 0) return true;
                for (int i = 0; i < SubmeshTriangles.Count; i++)
                {
                    if (SubmeshTriangles[i].Count > 0) return false;
                }
                return true;
            }
        }

        public List<int> GetSubmeshTriangles(int submeshIndex)
        {
            while (SubmeshTriangles.Count <= submeshIndex)
            {
                SubmeshTriangles.Add(new List<int>());
            }
            return SubmeshTriangles[submeshIndex];
        }

        public void AddUpwardQuad(Vector3 bl, Vector3 br, Vector3 fl, Vector3 fr, int submesh = 0)
        {
            int baseIdx = Vertices.Count;
            Vertices.Add(bl);
            Vertices.Add(br);
            Vertices.Add(fl);
            Vertices.Add(fr);

            Normals.Add(Vector3.up);
            Normals.Add(Vector3.up);
            Normals.Add(Vector3.up);
            Normals.Add(Vector3.up);

            Uvs.Add(new Vector2(0f, 0f));
            Uvs.Add(new Vector2(1f, 0f));
            Uvs.Add(new Vector2(0f, 1f));
            Uvs.Add(new Vector2(1f, 1f));

            var tris = GetSubmeshTriangles(submesh);
            // Unity left-handed clockwise winding facing +Y: (bl, fl, br) and (fl, fr, br)
            tris.Add(baseIdx);
            tris.Add(baseIdx + 2);
            tris.Add(baseIdx + 1);

            tris.Add(baseIdx + 2);
            tris.Add(baseIdx + 3);
            tris.Add(baseIdx + 1);
        }

        public void AddUpwardTriangle(int i0, int i1, int i2, int submesh = 0)
        {
            Vector3 p0 = Vertices[i0];
            Vector3 p1 = Vertices[i1];
            Vector3 p2 = Vertices[i2];
            Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
            var tris = GetSubmeshTriangles(submesh);
            if (cross.y >= 0f)
            {
                tris.Add(i0);
                tris.Add(i1);
                tris.Add(i2);
            }
            else
            {
                tris.Add(i0);
                tris.Add(i2);
                tris.Add(i1);
            }
        }

        public void Clear()
        {
            Vertices.Clear();
            Normals.Clear();
            Uvs.Clear();
            Uv1.Clear();
            Uv2.Clear();
            Colors.Clear();
            for (int i = 0; i < SubmeshTriangles.Count; i++)
            {
                SubmeshTriangles[i].Clear();
            }
        }
    }
}
