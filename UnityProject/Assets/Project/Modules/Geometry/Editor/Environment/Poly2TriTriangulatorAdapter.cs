using System.Collections.Generic;
using Poly2Tri;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor-only <see cref="IPolygonTriangulator2D"/> adapter wrapping Poly2Tri (from OSM2Unity.Editor)
    /// with automatic fallback to pure C# <see cref="EarClippingTriangulator2D"/> on degenerate OSM rings.
    /// </summary>
    public sealed class Poly2TriTriangulatorAdapter : IPolygonTriangulator2D
    {
        public static readonly Poly2TriTriangulatorAdapter Instance = new Poly2TriTriangulatorAdapter();

        public TriangulationResult2D Triangulate(IReadOnlyList<Vector2> outerRing, IReadOnlyList<IReadOnlyList<Vector2>> holes = null)
        {
            var cleanOuter = CleanRingForPoly2Tri(outerRing);
            if (cleanOuter.Count < 3)
            {
                return EarClippingTriangulator2D.Instance.Triangulate(outerRing, holes);
            }

            try
            {
                var polygon = new Polygon(cleanOuter);
                if (holes != null)
                {
                    for (int h = 0; h < holes.Count; h++)
                    {
                        var cleanHole = CleanRingForPoly2Tri(holes[h]);
                        if (cleanHole.Count >= 3 && IsRingMostlyInside(cleanHole, cleanOuter))
                        {
                            polygon.AddHole(new Polygon(cleanHole));
                        }
                    }
                }

                var tcx = new DTSweepContext();
                tcx.PrepareTriangulation(polygon);
                DTSweep.Triangulate(tcx);

                if (polygon.Triangles != null && polygon.Triangles.Count > 0)
                {
                    var verts = new List<Vector2>(cleanOuter.Count + 8);
                    var tris = new List<int>(polygon.Triangles.Count * 3);
                    var vMap = new Dictionary<uint, int>();

                    foreach (var tri in polygon.Triangles)
                    {
                        int i0 = GetOrAddVertex(tri.Points[0], verts, vMap);
                        int i1 = GetOrAddVertex(tri.Points[1], verts, vMap);
                        int i2 = GetOrAddVertex(tri.Points[2], verts, vMap);
                        tris.Add(i0);
                        tris.Add(i1);
                        tris.Add(i2);
                    }

                    return new TriangulationResult2D
                    {
                        Vertices = verts.ToArray(),
                        Triangles = tris.ToArray()
                    };
                }
            }
            catch
            {
                // Fall back to pure C# ear-clipper with hole bridging
            }

            return EarClippingTriangulator2D.Instance.Triangulate(outerRing, holes);
        }

        private static int GetOrAddVertex(TriangulationPoint p, List<Vector2> verts, Dictionary<uint, int> map)
        {
            if (map.TryGetValue(p.VertexCode, out int idx)) return idx;
            idx = verts.Count;
            map[p.VertexCode] = idx;
            verts.Add(new Vector2(p.Xf, p.Yf));
            return idx;
        }

        private static List<PolygonPoint> CleanRingForPoly2Tri(IReadOnlyList<Vector2> ring)
        {
            var result = new List<PolygonPoint>();
            if (ring == null || ring.Count < 3) return result;

            var pts2D = new List<Vector2>(ring.Count);
            for (int i = 0; i < ring.Count; i++)
            {
                Vector2 v = ring[i];
                if (pts2D.Count == 0 || Vector2.Distance(pts2D[pts2D.Count - 1], v) >= 0.25f)
                {
                    pts2D.Add(v);
                }
            }

            if (pts2D.Count > 3 && Vector2.Distance(pts2D[0], pts2D[pts2D.Count - 1]) < 0.25f)
            {
                pts2D.RemoveAt(pts2D.Count - 1);
            }
            if (pts2D.Count < 3) return result;

            for (int i = 0; i < pts2D.Count; i++)
            {
                Vector2 prev = pts2D[(i - 1 + pts2D.Count) % pts2D.Count];
                Vector2 cur = pts2D[i];
                Vector2 next = pts2D[(i + 1) % pts2D.Count];
                Vector2 e1 = (cur - prev).normalized;
                Vector2 e2 = (next - cur).normalized;
                if (Vector2.Dot(e1, e2) > 0.9999f && pts2D.Count > 4) continue;
                result.Add(new PolygonPoint(cur.x, cur.y));
            }
            return result;
        }

        private static bool IsRingMostlyInside(List<PolygonPoint> inner, List<PolygonPoint> outer)
        {
            if (inner.Count == 0 || outer.Count < 3) return false;
            float cx = 0f, cz = 0f;
            foreach (var p in inner) { cx += p.Xf; cz += p.Yf; }
            cx /= inner.Count;
            cz /= inner.Count;

            bool inside = false;
            for (int i = 0, j = outer.Count - 1; i < outer.Count; j = i++)
            {
                float xi = outer[i].Xf, zi = outer[i].Yf;
                float xj = outer[j].Xf, zj = outer[j].Yf;
                if (((zi > cz) != (zj > cz)) &&
                    (cx < (xj - xi) * (cz - zi) / ((zj - zi) + 1e-6f) + xi))
                {
                    inside = !inside;
                }
            }
            return inside;
        }
    }
}
