using System.Collections.Generic;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>Projects the same-layer carriageways in a chunk's halo onto a road's paint stations.</summary>
    internal sealed class RoadMarkingClearance
    {
        private const float Setback = 0.35f;

        private readonly struct Span
        {
            public readonly long SegmentId;
            public readonly sbyte Layer;
            public readonly Vector2 Start, Forward, Right, Min, Max;
            public readonly float Length, LeftWidth, RightWidth;

            public Span(CanonicalRoadSegment segment, Vector2 a, Vector2 b, float left, float right)
            {
                SegmentId = segment.SegmentId;
                Layer = segment.Layer;
                Start = a;
                Length = (b - a).magnitude;
                Forward = (b - a) / Length;
                Right = new Vector2(Forward.y, -Forward.x);
                LeftWidth = left;
                RightWidth = right;
                Vector2 pad = Vector2.one * (Mathf.Max(left, right) + Setback);
                Min = Vector2.Min(a, b) - pad;
                Max = Vector2.Max(a, b) + pad;
            }
        }

        private readonly List<Span> _spans = new List<Span>();

        public RoadMarkingClearance(RoadNetworkData context)
        {
            if (context?.Segments == null) return;
            foreach (var road in context.Segments)
            {
                if (road?.Polyline == null || !RoadRibbonBuilder.IsVehicular(road.RoadClass)) continue;
                RoadWidthTaperSolver.GetBaseOffsets(road, out float left, out float right);
                for (int i = 1; i < road.Polyline.Length; i++)
                {
                    Vector2 a = Xz(road.Polyline[i - 1]), b = Xz(road.Polyline[i]);
                    if ((b - a).sqrMagnitude > 0.0001f) _spans.Add(new Span(road, a, b, left, right));
                }
            }
        }

        // Each interval is measured on the original centreline. Dashes therefore retain their
        // phase and tapers their original stations even if a connector crosses several roads.
        public List<Vector2> FindGaps(CanonicalRoadSegment segment, List<Vector3> points, float halfWidth)
        {
            Vector2 min = Xz(points[0]), max = min;
            for (int i = 1; i < points.Count; i++)
            {
                min = Vector2.Min(min, Xz(points[i]));
                max = Vector2.Max(max, Xz(points[i]));
            }
            min -= Vector2.one * halfWidth;
            max += Vector2.one * halfWidth;
            List<Vector2> gaps = null;
            foreach (var road in _spans)
            {
                if (road.SegmentId == segment.SegmentId || road.Layer != segment.Layer ||
                    road.Max.x < min.x || road.Max.y < min.y || road.Min.x > max.x || road.Min.y > max.y) continue;

                float station = 0f;
                for (int i = 1; i < points.Count; i++)
                {
                    Vector2 a = Xz(points[i - 1]);
                    Vector2 delta = Xz(points[i]) - a;
                    float length = Vector3.Distance(points[i - 1], points[i]);
                    float start = station;
                    station += length;
                    float alignment = Mathf.Abs(Vector2.Dot(delta.normalized, road.Forward));
                    if (alignment > 0.94f || length < 0.01f) continue; // parallel carriageways and through splits

                    // Clip against both axes of the finite crossing strip. Project the entire
                    // marked width, not just the centreline, so skewed edge stripes stop too.
                    float lateralPad = halfWidth * alignment + Setback;
                    float alongPad = halfWidth * Mathf.Sqrt(1f - alignment * alignment) + Setback;
                    Vector2 local = a - road.Start;
                    float lo = 0f, hi = 1f;
                    if (!ClipAxis(Vector2.Dot(local, road.Right), Vector2.Dot(delta, road.Right),
                            -road.LeftWidth - lateralPad, road.RightWidth + lateralPad, ref lo, ref hi) ||
                        !ClipAxis(Vector2.Dot(local, road.Forward), Vector2.Dot(delta, road.Forward),
                            -alongPad, road.Length + alongPad, ref lo, ref hi)) continue;

                    gaps ??= new List<Vector2>(4);
                    gaps.Add(new Vector2(start + lo * length, start + hi * length));
                }
            }
            gaps?.Sort((a, b) => a.x.CompareTo(b.x));
            return gaps;
        }

        private static bool ClipAxis(float start, float delta, float min, float max, ref float lo, ref float hi)
        {
            if (Mathf.Abs(delta) < 0.0001f) return start >= min && start <= max;
            float a = (min - start) / delta, b = (max - start) / delta;
            lo = Mathf.Max(lo, Mathf.Min(a, b));
            hi = Mathf.Min(hi, Mathf.Max(a, b));
            return hi > lo;
        }

        private static Vector2 Xz(Vector3 p) => new Vector2(p.x, p.z);
    }
}
