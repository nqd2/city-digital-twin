using System;
using System.Collections.Generic;
using System.Linq;
using Project.Geometry.Core.Common;
using Project.Geometry.Editor;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using Project.WorldStreaming.Topology;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    /// <summary>Targeted editor diagnostics. Never snaps nodes, edits widths or changes topology.</summary>
    public static class MapGeometryAudit
    {
        public enum Conflict { Clean, InferredWidthOverhang, RawSourceFootprintConflict }
        public enum GapKind { ValidCulDeSacOrSourceUnconnectedWays, BarrierSeparated, ChunkStitchingRegression }

        public readonly struct Clearance
        {
            public readonly double AreaM2;
            // Positive = separation, negative = shortest translation that resolves all overlap.
            // Infinity means no comparable ribbon on this grade, not a measured clearance.
            public readonly double SignedDistanceM;
            public readonly double SourceCenterlineDistanceM;
            public readonly Conflict Cause;

            internal Clearance(double area, double distance, double centerline, Conflict cause)
            {
                AreaM2 = area;
                SignedDistanceM = distance;
                SourceCenterlineDistanceM = centerline;
                Cause = cause;
            }
        }

        public readonly struct Gap
        {
            public readonly ulong NodeA, NodeB;
            public readonly double DistanceM;
            public readonly GapKind Kind;

            internal Gap(ulong nodeA, ulong nodeB, double distance, GapKind kind)
            {
                NodeA = nodeA;
                NodeB = nodeB;
                DistanceM = distance;
                Kind = kind;
            }
        }

        // Emit exactly one owner: LOD1 batches away segment identity. LOD0 still needs the
        // full monolithic or halo context for its actual junction-dependent taper.
        public static MeshBlueprint Ribbon(RoadNetworkData context, long segmentId, ChunkLodLevel lod,
            ChunkBounds2D bounds = default)
        {
            var owned = new RoadNetworkData();
            owned.Segments.Add(context.SegmentMap[segmentId]);
            switch (lod)
            {
                case ChunkLodLevel.Lod0:
                    return ChunkMeshBlueprintGenerator.BuildLod0(owned, context, bounds.MinX, bounds.MaxX,
                        bounds.MinZ, bounds.MaxZ).RoadRibbons.SingleOrDefault();
                case ChunkLodLevel.Lod1:
                    return ChunkMeshBlueprintGenerator.BuildLod1(owned, bounds.MinX, bounds.MaxX,
                        bounds.MinZ, bounds.MaxZ).Lod1RoadProxy;
                default: throw new ArgumentOutOfRangeException(nameof(lod));
            }
        }

        public static bool HasRibbonParity(RoadNetworkData source, CrossChunkTopologyGraph graph,
            long segmentId, ChunkLodLevel lod)
        {
            if (!graph.TryGetSegmentOwner(segmentId, out var owner) ||
                !graph.TryGetPayload(owner, out var chunk) || !chunk.OwnedNetwork.SegmentMap.ContainsKey(segmentId))
                return false;
            var whole = Ribbon(source, segmentId, lod, chunk.Bounds);
            var part = Ribbon(chunk.BuildHaloContextNetwork(), segmentId, lod, chunk.Bounds);
            if (whole == null || part == null) return whole == part;
            if (!whole.Vertices.SequenceEqual(part.Vertices) || whole.SubmeshTriangles.Count != part.SubmeshTriangles.Count)
                return false;
            for (int i = 0; i < whole.SubmeshTriangles.Count; i++)
                if (!whole.SubmeshTriangles[i].SequenceEqual(part.SubmeshTriangles[i])) return false;
            return true;
        }

        /// <summary>
        /// Compare all four endpoint combinations of a candidate pair. Shared nodes and incident
        /// junctions are not gaps. A barrier must be supplied by source evidence; proximity alone
        /// never implies permission to drive, nor does it prove a missing road.
        /// </summary>
        public static IEnumerable<Gap> EndpointGaps(RoadNetworkData source, RoadNetworkData stitched,
            long segmentA, long segmentB, ISet<ulong> barrierNodes = null)
        {
            var a = source.SegmentMap[segmentA];
            var b = source.SegmentMap[segmentB];
            if (segmentA == segmentB || a.Layer != b.Layer) yield break;
            foreach (bool endA in new[] { false, true })
            foreach (bool endB in new[] { false, true })
            {
                var pa = endA ? a.EndPosition : a.StartPosition;
                var pb = endB ? b.EndPosition : b.StartPosition;
                double gap = math.distance(Xz(pa), Xz(pb));
                if (gap >= 10) continue;
                ulong na = endA ? a.EndNodeId : a.StartNodeId;
                ulong nb = endB ? b.EndNodeId : b.StartNodeId;
                if (!SameEndpoint(source, stitched, a, endA, na, pa) ||
                    !SameEndpoint(source, stitched, b, endB, nb, pb))
                {
                    yield return new Gap(na, nb, gap, GapKind.ChunkStitchingRegression);
                    continue;
                }
                if ((na != 0 && na == nb) || Joins(source, na, a, b) || Joins(source, nb, a, b)) continue;
                bool barrier = barrierNodes != null && (barrierNodes.Contains(na) || barrierNodes.Contains(nb));
                yield return new Gap(na, nb, gap, barrier ? GapKind.BarrierSeparated :
                    GapKind.ValidCulDeSacOrSourceUnconnectedWays);
            }
        }

        private static bool Joins(RoadNetworkData network, ulong node, CanonicalRoadSegment a, CanonicalRoadSegment b) =>
            network.TryGetJunction(node, out var j) && j.Layer == a.Layer &&
            j.ConnectedSegmentIds.Contains(a.SegmentId) && j.ConnectedSegmentIds.Contains(b.SegmentId);

        private static bool SameEndpoint(RoadNetworkData source, RoadNetworkData stitched,
            CanonicalRoadSegment segment, bool end, ulong node, Vector3 position)
        {
            if (!stitched.TryGetSegment(segment.SegmentId, out var copy) || copy.Layer != segment.Layer ||
                copy.Oneway != segment.Oneway || (end ? copy.EndNodeId : copy.StartNodeId) != node ||
                !(end ? copy.EndPosition : copy.StartPosition).Equals(position)) return false;
            bool before = source.TryGetJunction(node, out var a);
            bool after = stitched.TryGetJunction(node, out var b);
            return before == after && (!before || (a.Layer == b.Layer && a.OsmNodeId == b.OsmNodeId &&
                new HashSet<long>(a.ConnectedSegmentIds).SetEquals(b.ConnectedSegmentIds)));
        }

        private const double Epsilon = 1e-9;
        private static double2 Xz(Vector3 p) => new double2(p.x, p.z);
        private static double Cross(double2 a, double2 b) => a.x * b.y - a.y * b.x;

        /// <summary>
        /// Compare real triangle coverage to a simple, possibly concave OSM footprint. The optional
        /// reference width is a documented narrow alternative, not a universal minimum road width.
        /// A residual overlap at that width is attributed to source proximity only if the original
        /// (unresampled) centerline also falls within its half-width.
        /// </summary>
        public static Clearance Measure(CanonicalRoadSegment road, MeshBlueprint ribbon,
            CanonicalBuilding building, double referenceWidthM = 0)
        {
            if (road.Layer != building.Layer || ribbon == null || ribbon.IsEmpty)
                return new Clearance(0, double.PositiveInfinity, double.PositiveInfinity, Conflict.Clean);

            var ring = Array.ConvertAll(building.FootprintLocal, p => new Vector2(p.x, p.z));
            var triangulation = Poly2TriTriangulatorAdapter.Instance.Triangulate(ring);
            if (!triangulation.Success) throw new ArgumentException("Invalid building footprint.", nameof(building));
            var footprint = Array.ConvertAll(triangulation.Vertices, p => new double2(p.x, p.y));
            var vertices = ribbon.Vertices.ConvertAll(Xz);
            var clipped = new List<double2[]>();
            var translations = new List<double2[]>();
            double centerline = double.PositiveInfinity;
            foreach (var wall in Triangles(footprint, triangulation.Triangles))
            {
                for (int k = 1; k < road.Polyline.Length; k++)
                {
                    var edge = new[] { Xz(road.Polyline[k - 1]), Xz(road.Polyline[k]) };
                    var hull = DifferenceHull(edge, wall);
                    centerline = Math.Min(centerline, DistanceToConvex(hull));
                }
                foreach (var indices in ribbon.SubmeshTriangles)
                foreach (var triangle in Triangles(vertices, indices))
                {
                    var piece = Clip(triangle, wall);
                    if (piece.Length >= 3) clipped.Add(piece);
                    // The union of triangle-pair Minkowski differences is exactly the set
                    // of translations producing contact. Its boundary excludes mesh seams.
                    translations.Add(DifferenceHull(triangle, wall));
                }
            }
            double area = UnionBoundary(clipped).area;
            double distance = UnionBoundary(translations).distance;
            if (area <= Epsilon) return new Clearance(0, distance, centerline, Conflict.Clean);
            bool inferred = road.WidthConfidence == SourceConfidence.Inferred && centerline > Epsilon &&
                (road.TotalWidth > referenceWidthM + Epsilon || centerline > referenceWidthM / 2);
            return new Clearance(area, -distance, centerline,
                inferred ? Conflict.InferredWidthOverhang : Conflict.RawSourceFootprintConflict);
        }

        private static IEnumerable<double2[]> Triangles(IReadOnlyList<double2> v, IReadOnlyList<int> index)
        {
            for (int i = 0; i < index.Count; i += 3)
            {
                double2 a = v[index[i]], b = v[index[i + 1]], c = v[index[i + 2]];
                double turn = Cross(b - a, c - a);
                if (Math.Abs(turn) > Epsilon) yield return turn > 0 ? new[] { a, b, c } : new[] { a, c, b };
            }
        }

        // Sutherland-Hodgman in XZ. Both triangles are counterclockwise.
        private static double2[] Clip(double2[] subject, double2[] wall)
        {
            var polygon = new List<double2>(subject);
            for (int i = 0; i < wall.Length && polygon.Count > 0; i++)
            {
                double2 start = wall[i], direction = wall[(i + 1) % wall.Length] - start;
                var output = new List<double2>();
                double2 a = polygon[polygon.Count - 1];
                foreach (double2 b in polygon)
                {
                    double da = Cross(direction, a - start), db = Cross(direction, b - start);
                    if (da * db < 0) output.Add(a + (b - a) * (da / (da - db)));
                    if (db >= 0) output.Add(b);
                    a = b;
                }
                polygon = output;
            }
            return polygon.ToArray();
        }

        // Monotone chain on the six or nine vertex differences of two convex primitives.
        private static double2[] DifferenceHull(double2[] a, double2[] b)
        {
            var points = (from p in a from q in b orderby p.x - q.x, p.y - q.y select p - q).ToArray();
            var hull = new List<double2>();
            void Push(double2 p, int first)
            {
                while (hull.Count >= first + 2)
                {
                    int i = hull.Count - 1;
                    if (Cross(hull[i] - hull[i - 1], p - hull[i]) > Epsilon) break;
                    hull.RemoveAt(i);
                }
                hull.Add(p);
            }
            foreach (var p in points) Push(p, 0);
            int last = hull.Count - 1;
            for (int i = points.Length - 2; i >= 0; i--) Push(points[i], last);
            hull.RemoveAt(hull.Count - 1);
            return hull.ToArray();
        }

        private static double DistanceToConvex(double2[] hull)
        {
            double nearest = double.PositiveInfinity;
            bool inside = true;
            for (int i = 0; i < hull.Length; i++)
            {
                double2 a = hull[i], b = hull[(i + 1) % hull.Length];
                if (Cross(b - a, -a) < 0) inside = false;
                nearest = Math.Min(nearest, EdgeDistance(a, b));
            }
            return inside ? 0 : nearest;
        }

        private static double EdgeDistance(double2 a, double2 b)
        {
            double2 d = b - a;
            double t = math.lengthsq(d) == 0 ? 0 : math.saturate(-math.dot(a, d) / math.lengthsq(d));
            return math.length(a + t * d);
        }

        // Integrate only exposed oriented edges (Green's theorem). The same boundary gives
        // distance to the origin in translation space, including re-entrant corners and holes.
        private static (double area, double distance) UnionBoundary(List<double2[]> polygons)
        {
            double twiceArea = 0, distance = double.PositiveInfinity;
            var covered = new List<(double lo, double hi)>();
            for (int i = 0; i < polygons.Count; i++)
            {
                var polygon = polygons[i];
                for (int e = 0; e < polygon.Length; e++)
                {
                    double2 start = polygon[e], delta = polygon[(e + 1) % polygon.Length] - start;
                    if (math.lengthsq(delta) <= Epsilon * Epsilon) continue;
                    covered.Clear();
                    for (int j = 0; j < polygons.Count; j++)
                    {
                        if (i != j && CoveredInterval(start, delta, polygons[j], j < i, out var interval))
                            covered.Add(interval);
                    }
                    covered.Sort();
                    double cursor = 0;
                    foreach (var span in covered)
                    {
                        if (span.lo > cursor + Epsilon) Accumulate(cursor, span.lo);
                        cursor = Math.Max(cursor, span.hi);
                    }
                    if (cursor < 1 - Epsilon) Accumulate(cursor, 1);

                    void Accumulate(double from, double to)
                    {
                        double2 a = start + from * delta, b = start + to * delta;
                        twiceArea += Cross(a, b);
                        distance = Math.Min(distance, EdgeDistance(a, b));
                    }
                }
            }
            return (twiceArea / 2, distance);
        }

        // Clip an edge parameter to the interior half-planes of a convex polygon. Opposite
        // coincident edges are internal; keep exactly one copy of equal-facing boundaries.
        private static bool CoveredInterval(double2 start, double2 delta, double2[] polygon,
            bool earlier, out (double lo, double hi) interval)
        {
            interval = (0, 1);
            for (int k = 0; k < polygon.Length; k++)
            {
                double2 a = polygon[k], edge = polygon[(k + 1) % polygon.Length] - a;
                double offset = Cross(edge, start - a), slope = Cross(edge, delta);
                if (Math.Abs(slope) < Epsilon)
                {
                    if (offset < -Epsilon) return false;
                    if (Math.Abs(offset) <= Epsilon && !earlier && math.dot(edge, delta) > 0) return false;
                    continue;
                }
                if (slope > 0) interval.lo = Math.Max(interval.lo, -offset / slope);
                else interval.hi = Math.Min(interval.hi, -offset / slope);
                if (interval.lo >= interval.hi) return false;
            }
            return true;
        }
    }
}
