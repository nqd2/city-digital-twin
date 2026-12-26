using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    public struct TriangulationResult2D
    {
        public Vector2[] Vertices;
        public int[] Triangles;
        public bool Success => Vertices != null && Triangles != null && Triangles.Length >= 3;
    }

    /// <summary>
    /// Pure 2D polygon triangulation contract (with optional inner holes) in XZ coordinates.
    /// Keeps Project.Geometry.Core decoupled from Editor-only Poly2Tri / OSM2Unity packages.
    /// </summary>
    public interface IPolygonTriangulator2D
    {
        TriangulationResult2D Triangulate(IReadOnlyList<Vector2> outerRing, IReadOnlyList<IReadOnlyList<Vector2>> holes = null);
    }

    /// <summary>
    /// Pure C# ear-clipping triangulator with rightmost-vertex bridge stitching for inner holes.
    /// Works identically in Runtime Player builds, background threads, and EditMode tests.
    /// </summary>
    internal sealed class EarClippingTriangulator2D : IPolygonTriangulator2D
    {
        public static readonly EarClippingTriangulator2D Instance = new EarClippingTriangulator2D();

        public TriangulationResult2D Triangulate(IReadOnlyList<Vector2> outerRing, IReadOnlyList<IReadOnlyList<Vector2>> holes = null)
        {
            var outer = CleanRing(outerRing, minDist: 0.05f);
            if (outer.Count < 3) return default;

            // Ensure outer ring is CCW (positive signed area)
            if (SignedArea(outer) < 0f) outer.Reverse();

            // Collect valid CW holes strictly inside outer ring
            var validHoles = new List<List<Vector2>>();
            if (holes != null)
            {
                for (int h = 0; h < holes.Count; h++)
                {
                    var cleanHole = CleanRing(holes[h], minDist: 0.05f);
                    if (cleanHole.Count < 3) continue;
                    if (!IsRingCentroidInside(cleanHole, outer)) continue;
                    if (SignedArea(cleanHole) > 0f) cleanHole.Reverse(); // holes must be CW
                    validHoles.Add(cleanHole);
                }
            }

            // Sort holes by descending max X so each bridge connects cleanly to the outer boundary
            if (validHoles.Count > 1)
            {
                validHoles.Sort((a, b) => MaxX(b).CompareTo(MaxX(a)));
            }

            var merged = new List<Vector2>(outer);
            for (int h = 0; h < validHoles.Count; h++)
            {
                merged = BridgeHoleIntoOuter(merged, validHoles[h]);
            }

            int n = merged.Count;
            if (n < 3) return default;

            var indices = new List<int>(n);
            for (int i = 0; i < n; i++) indices.Add(i);

            var triangles = new List<int>((n - 2) * 3);
            int guard = 0;
            int maxIterations = n * 6;

            while (indices.Count > 3 && guard++ < maxIterations)
            {
                bool earFound = false;
                int count = indices.Count;
                for (int i = 0; i < count; i++)
                {
                    int i0 = indices[(i - 1 + count) % count];
                    int i1 = indices[i];
                    int i2 = indices[(i + 1) % count];

                    Vector2 a = merged[i0];
                    Vector2 b = merged[i1];
                    Vector2 c = merged[i2];

                    float cross = Cross2D(b - a, c - a);
                    if (cross <= 1e-6f) continue; // reflex or collinear

                    bool containsPoint = false;
                    for (int k = 0; k < count; k++)
                    {
                        int ik = indices[k];
                        if (ik == i0 || ik == i1 || ik == i2) continue;
                        Vector2 p = merged[ik];
                        if ((p - a).sqrMagnitude < 1e-8f || (p - b).sqrMagnitude < 1e-8f || (p - c).sqrMagnitude < 1e-8f)
                            continue;
                        if (PointInTriangle(p, a, b, c))
                        {
                            containsPoint = true;
                            break;
                        }
                    }

                    if (containsPoint) continue;

                    triangles.Add(i0);
                    triangles.Add(i1);
                    triangles.Add(i2);
                    indices.RemoveAt(i);
                    earFound = true;
                    break;
                }

                if (!earFound)
                {
                    // Fallback: clip the sharpest convex-or-flat vertex to avoid getting stuck on near-degenerate OSM vertices
                    int bestIdx = -1;
                    float bestCross = -1e9f;
                    for (int i = 0; i < count; i++)
                    {
                        int i0 = indices[(i - 1 + count) % count];
                        int i1 = indices[i];
                        int i2 = indices[(i + 1) % count];
                        float cr = Cross2D(merged[i1] - merged[i0], merged[i2] - merged[i0]);
                        if (cr > bestCross)
                        {
                            bestCross = cr;
                            bestIdx = i;
                        }
                    }
                    if (bestIdx < 0) break;
                    int p0 = indices[(bestIdx - 1 + count) % count];
                    int p1 = indices[bestIdx];
                    int p2 = indices[(bestIdx + 1) % count];
                    if (Mathf.Abs(bestCross) > 1e-7f)
                    {
                        triangles.Add(p0);
                        triangles.Add(p1);
                        triangles.Add(p2);
                    }
                    indices.RemoveAt(bestIdx);
                }
            }

            if (indices.Count == 3)
            {
                triangles.Add(indices[0]);
                triangles.Add(indices[1]);
                triangles.Add(indices[2]);
            }

            return new TriangulationResult2D
            {
                Vertices = merged.ToArray(),
                Triangles = triangles.ToArray()
            };
        }

        private static List<Vector2> BridgeHoleIntoOuter(List<Vector2> outer, List<Vector2> hole)
        {
            // 1. Find rightmost vertex M on the hole
            int holeIdx = 0;
            for (int i = 1; i < hole.Count; i++)
            {
                if (hole[i].x > hole[holeIdx].x || (Mathf.Approximately(hole[i].x, hole[holeIdx].x) && hole[i].y > hole[holeIdx].y))
                {
                    holeIdx = i;
                }
            }
            Vector2 M = hole[holeIdx];

            // 2. Cast horizontal ray +X from M to find closest intersection I on outer edges
            float bestIx = float.MaxValue;
            int bestEdgeEnd = -1;
            int outerCount = outer.Count;

            for (int i = 0; i < outerCount; i++)
            {
                Vector2 a = outer[i];
                Vector2 b = outer[(i + 1) % outerCount];
                // Only consider edges crossing y = M.y with interior on the left (a.y <= M.y <= b.y or vice versa)
                if ((a.y <= M.y && b.y >= M.y) || (b.y <= M.y && a.y >= M.y))
                {
                    if (Mathf.Abs(b.y - a.y) < 1e-6f) continue;
                    float t = (M.y - a.y) / (b.y - a.y);
                    float ix = a.x + t * (b.x - a.x);
                    if (ix >= M.x - 1e-5f && ix < bestIx)
                    {
                        bestIx = ix;
                        bestEdgeEnd = a.x >= b.x ? i : (i + 1) % outerCount;
                    }
                }
            }

            int bridgeOuterIdx = bestEdgeEnd;
            if (bridgeOuterIdx < 0)
            {
                // Fallback: nearest visible vertex in outer
                float bestDistSq = float.MaxValue;
                for (int i = 0; i < outerCount; i++)
                {
                    float dSq = (outer[i] - M).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bridgeOuterIdx = i;
                    }
                }
            }
            else
            {
                // 3. Check if any reflex outer vertex lies inside triangle (M, I, P)
                Vector2 I = new Vector2(bestIx, M.y);
                Vector2 P = outer[bridgeOuterIdx];
                float bestDistSq = float.MaxValue;
                int reflexCandidate = -1;

                for (int i = 0; i < outerCount; i++)
                {
                    if (i == bridgeOuterIdx) continue;
                    Vector2 prev = outer[(i - 1 + outerCount) % outerCount];
                    Vector2 cur = outer[i];
                    Vector2 next = outer[(i + 1) % outerCount];
                    if (Cross2D(cur - prev, next - cur) >= 0f) continue; // not reflex
                    if (PointInTriangleUnordered(cur, M, I, P))
                    {
                        float dSq = (cur - M).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            reflexCandidate = i;
                        }
                    }
                }

                if (reflexCandidate >= 0)
                {
                    bridgeOuterIdx = reflexCandidate;
                }
            }

            // 4. Splice hole into outer via zero-width double bridge: outer[..bridge] -> hole[holeIdx..] -> hole[holeIdx] -> outer[bridge..]
            var result = new List<Vector2>(outer.Count + hole.Count + 2);
            for (int i = 0; i <= bridgeOuterIdx; i++) result.Add(outer[i]);
            for (int k = 0; k < hole.Count; k++) result.Add(hole[(holeIdx + k) % hole.Count]);
            result.Add(hole[holeIdx]);
            result.Add(outer[bridgeOuterIdx]);
            for (int i = bridgeOuterIdx + 1; i < outer.Count; i++) result.Add(outer[i]);
            return result;
        }

        private static List<Vector2> CleanRing(IReadOnlyList<Vector2> ring, float minDist)
        {
            var pts = new List<Vector2>();
            if (ring == null || ring.Count < 3) return pts;
            float minSq = minDist * minDist;

            for (int i = 0; i < ring.Count; i++)
            {
                Vector2 p = ring[i];
                if (pts.Count == 0 || (pts[pts.Count - 1] - p).sqrMagnitude >= minSq)
                {
                    pts.Add(p);
                }
            }
            if (pts.Count > 3 && (pts[0] - pts[pts.Count - 1]).sqrMagnitude < minSq)
            {
                pts.RemoveAt(pts.Count - 1);
            }
            if (pts.Count < 3) return pts;

            var filtered = new List<Vector2>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 prev = pts[(i - 1 + pts.Count) % pts.Count];
                Vector2 cur = pts[i];
                Vector2 next = pts[(i + 1) % pts.Count];
                Vector2 e1 = (cur - prev).normalized;
                Vector2 e2 = (next - cur).normalized;
                if (Vector2.Dot(e1, e2) > 0.9999f && pts.Count > 4) continue;
                filtered.Add(cur);
            }
            return filtered;
        }

        private static float SignedArea(IReadOnlyList<Vector2> poly)
        {
            double sum = 0.0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % n];
                sum += (double)a.x * b.y - (double)b.x * a.y;
            }
            return (float)(0.5 * sum);
        }

        private static float MaxX(IReadOnlyList<Vector2> poly)
        {
            float m = float.MinValue;
            for (int i = 0; i < poly.Count; i++)
                if (poly[i].x > m) m = poly[i].x;
            return m;
        }

        private static bool IsRingCentroidInside(IReadOnlyList<Vector2> inner, IReadOnlyList<Vector2> outer)
        {
            if (inner.Count == 0 || outer.Count < 3) return false;
            Vector2 c = Vector2.zero;
            for (int i = 0; i < inner.Count; i++) c += inner[i];
            c /= inner.Count;
            return PolylineMath2D.IsPointInPolygon2D(c, outer);
        }

        private static float Cross2D(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float c1 = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            float c2 = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            float c3 = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            return c1 >= -1e-6f && c2 >= -1e-6f && c3 >= -1e-6f;
        }

        private static bool PointInTriangleUnordered(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float c1 = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            float c2 = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            float c3 = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            bool hasNeg = (c1 < 0f) || (c2 < 0f) || (c3 < 0f);
            bool hasPos = (c1 > 0f) || (c2 > 0f) || (c3 > 0f);
            return !(hasNeg && hasPos);
        }
    }
}
