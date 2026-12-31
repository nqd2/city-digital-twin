using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Subtract a finite polygon, not its infinite supporting line. The extrusion contract takes a single
    /// simple ring, so retain the largest connected shell, never a bridge across a severed building.
    /// </summary>
    internal static class FootprintDifference
    {
        private const float Epsilon = 0.001f;

        public static Vector2[] Subtract(Vector2[] footprint, Vector2[] outer, List<Vector2[]> holes)
        {
            var edges = new List<(Vector2 start, Vector2 end)>();
            var cuts = new List<float>();
            bool removed = false;
            AddEdges(footprint, true, false);
            AddEdges(outer, false, false);
            if (holes != null) foreach (var hole in holes) AddEdges(hole, false, true);
            if (!removed && edges.Count == footprint.Length) return footprint;

            Vector2[] best = Array.Empty<Vector2>();
            float bestArea = 0f;
            bool hasEnclosedExclusion = false;
            while (edges.Count > 0)
            {
                var loop = new List<Vector2>();
                int index = edges.Count - 1;
                do
                {
                    var edge = edges[index];
                    edges.RemoveAt(index);
                    loop.Add(edge.start);
                    if (Near(edge.end, loop[0])) break;
                    index = edges.FindIndex(e => Near(e.start, edge.end));
                } while (index >= 0);
                if (index < 0 || loop.Count < 3) continue;
                float area = SignedArea(loop);
                if (area < -Epsilon) hasEnclosedExclusion = true;
                if (area <= bestArea) continue;
                bestArea = area;
                best = loop.ToArray();
            }

            // A fully enclosed obstacle would require a courtyard. Keep the largest usable side instead
            // of filling the hole with a roof or discarding the whole building.
            if (hasEnclosedExclusion) return TrimEnclosed(footprint, outer);
            if (!removed && bestArea > 0f) return footprint;
            if (bestArea < BuildingRoadClearanceClipper.MinRetainedAreaSqMeters) return Array.Empty<Vector2>();
            return best;

            // Keep subject edges outside the exclusion, and reversed exclusion edges inside the subject.
            // Every retained fragment is oriented with the remaining building on its left.
            void AddEdges(Vector2[] ring, bool subject, bool isHole)
            {
                bool reverse = (SignedArea(ring) > 0f) != (subject || isHole);
                for (int i = 0; i < ring.Length; i++)
                {
                    Vector2 a = ring[i], b = ring[(i + 1) % ring.Length];
                    if (Near(a, b)) continue;
                    if (reverse) (a, b) = (b, a);
                    cuts.Clear();
                    cuts.Add(0f);
                    cuts.Add(1f);
                    AddCuts(a, b, subject ? outer : footprint, cuts);
                    if (subject && holes != null) foreach (var hole in holes) AddCuts(a, b, hole, cuts);
                    cuts.Sort();
                    Vector2 normal = new Vector2(a.y - b.y, b.x - a.x).normalized * Epsilon;
                    for (int k = 1; k < cuts.Count; k++)
                    {
                        Vector2 start = Vector2.Lerp(a, b, cuts[k - 1]);
                        Vector2 end = Vector2.Lerp(a, b, cuts[k]);
                        if (Near(start, end)) continue;
                        Vector2 mid = (start + end) * 0.5f;
                        if (subject)
                        {
                            if (InZone(mid + normal)) { removed = true; continue; }
                        }
                        else if (!PolylineMath2D.IsPointInPolygon2D(mid + normal, footprint) ||
                                 !PolylineMath2D.IsPointInPolygon2D(mid - normal, footprint)) continue;
                        edges.Add((start, end));
                    }
                }
            }

            bool InZone(Vector2 p)
            {
                if (!PolylineMath2D.IsPointInPolygon2D(p, outer)) return false;
                if (holes != null)
                    foreach (var hole in holes)
                        if (PolylineMath2D.IsPointInPolygon2D(p, hole)) return false;
                return true;
            }
        }

        private static void AddCuts(Vector2 a, Vector2 b, Vector2[] ring, List<float> cuts)
        {
            Vector2 direction = b - a;
            Vector2 p = ring[ring.Length - 1];
            foreach (Vector2 q in ring)
            {
                Vector2 edge = q - p;
                float denom = Cross(direction, edge);
                if (Mathf.Abs(denom) > 1e-7f)
                {
                    float t = Cross(p - a, edge) / denom;
                    float u = Cross(p - a, direction) / denom;
                    if (t > 0f && t < 1f && u >= -1e-6f && u <= 1.000001f) cuts.Add(t);
                }
                else if (Mathf.Abs(Cross(p - a, direction)) <= 1e-6f)
                {
                    cuts.Add(Mathf.Clamp01(Vector2.Dot(p - a, direction) / direction.sqrMagnitude));
                    cuts.Add(Mathf.Clamp01(Vector2.Dot(q - a, direction) / direction.sqrMagnitude));
                }
                p = q;
            }
        }

        private static Vector2[] TrimEnclosed(Vector2[] footprint, Vector2[] outer)
        {
            Vector2 min = outer[0], max = min;
            foreach (var p in outer) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            Vector2 lo = footprint[0], hi = lo;
            foreach (var p in footprint) { lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p); }
            lo -= Vector2.one;
            hi += Vector2.one;
            Vector2[] best = Array.Empty<Vector2>();
            float area = 0f;
            TryCut(min.x, lo.y, hi.x, hi.y);
            TryCut(lo.x, lo.y, max.x, hi.y);
            TryCut(lo.x, min.y, hi.x, hi.y);
            TryCut(lo.x, lo.y, hi.x, max.y);
            return best;

            void TryCut(float x0, float y0, float x1, float y1)
            {
                var strip = new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
                var clipped = Subtract(footprint, strip, null);
                float candidate = SignedArea(clipped);
                if (candidate > area) { area = candidate; best = clipped; }
            }
        }

        private static float SignedArea(IReadOnlyList<Vector2> points)
        {
            float sum = 0f;
            for (int i = 2; i < points.Count; i++) sum += Cross(points[i - 1] - points[0], points[i] - points[0]);
            return sum * 0.5f;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        private static bool Near(Vector2 a, Vector2 b) => (a - b).sqrMagnitude <= Epsilon * Epsilon;
    }
}
