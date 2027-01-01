using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C#, thread-safe resolver that deterministically trims or discards overlapping raw OSM building
    /// footprints (duplicate ways, overlapping building outlines and building:parts) while preserving
    /// vertically stacked parts and adjacent party-wall neighbors.
    /// </summary>
    internal static class BuildingOverlapResolver
    {
        private const float CellSize = 32f;
        private const float VerticalOverlapTolerance = 0.05f;
        private const float EqualHeightTolerance = 0.15f;
        private const float EqualAreaTolerance = 0.05f;
        private const float AabbTouchEpsilon = 1e-4f;
        private const float SeamClearanceMeters = 0.02f;
        private const float InteriorProbeEpsilon = 0.002f;

        internal sealed class SpatialIndex
        {
            private readonly Dictionary<(int, int), List<BuildingEntry>> _cells = new Dictionary<(int, int), List<BuildingEntry>>();
            private readonly List<BuildingEntry> _large = new List<BuildingEntry>();

            internal bool IsEmpty => _cells.Count == 0 && _large.Count == 0;

            internal void Add(BuildingEntry entry)
            {
                int x0 = Cell(entry.Min.x), x1 = Cell(entry.Max.x);
                int z0 = Cell(entry.Min.y), z1 = Cell(entry.Max.y);
                if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 256)
                {
                    _large.Add(entry);
                    return;
                }

                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    var key = (x, z);
                    if (!_cells.TryGetValue(key, out var list))
                    {
                        list = new List<BuildingEntry>();
                        _cells[key] = list;
                    }
                    list.Add(entry);
                }
            }

            internal void CollectCandidates(
                Vector2 min,
                Vector2 max,
                CanonicalBuilding subject,
                float subjectBottom,
                float subjectTop,
                float subjectPriorityArea,
                Vector2 rawSubjectMin,
                Vector2 rawSubjectMax,
                ref List<BuildingEntry> results)
            {
                int x0 = Cell(min.x), x1 = Cell(max.x);
                int z0 = Cell(min.y), z1 = Cell(max.y);

                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    if (!_cells.TryGetValue((x, z), out var list)) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        BuildingEntry other = list[i];
                        // Visit each entry once in the first cell shared with the query, without per-query HashSet.
                        if (x != Mathf.Max(x0, Cell(other.Min.x)) || z != Mathf.Max(z0, Cell(other.Min.y))) continue;
                        ConsiderCandidate(other, min, max, subject, subjectBottom, subjectTop,
                            subjectPriorityArea, rawSubjectMin, rawSubjectMax, ref results);
                    }
                }

                for (int i = 0; i < _large.Count; i++)
                {
                    ConsiderCandidate(_large[i], min, max, subject, subjectBottom, subjectTop,
                        subjectPriorityArea, rawSubjectMin, rawSubjectMax, ref results);
                }
            }

            internal bool OverlapsAnyOther(
                CanonicalBuilding subject,
                Vector2[] ccwPolygon,
                Vector2 min,
                Vector2 max,
                float subjectBottom,
                float subjectTop)
            {
                int x0 = Cell(min.x), x1 = Cell(max.x);
                int z0 = Cell(min.y), z1 = Cell(max.y);

                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    if (!_cells.TryGetValue((x, z), out var list)) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        BuildingEntry other = list[i];
                        if (x != Mathf.Max(x0, Cell(other.Min.x)) || z != Mathf.Max(z0, Cell(other.Min.y))) continue;
                        if (OverlapsEntry(other, subject, ccwPolygon, min, max, subjectBottom, subjectTop))
                            return true;
                    }
                }

                for (int i = 0; i < _large.Count; i++)
                {
                    if (OverlapsEntry(_large[i], subject, ccwPolygon, min, max, subjectBottom, subjectTop))
                        return true;
                }

                return false;
            }

            private static bool OverlapsEntry(
                BuildingEntry other,
                CanonicalBuilding subject,
                Vector2[] ccwPolygon,
                Vector2 min,
                Vector2 max,
                float subjectBottom,
                float subjectTop)
            {
                if (ReferenceEquals(other.Building, subject) ||
                    (subject.OsmWayId != 0UL && other.OsmWayId == subject.OsmWayId))
                {
                    return false;
                }

                if (subjectBottom >= other.Top - VerticalOverlapTolerance ||
                    other.Bottom >= subjectTop - VerticalOverlapTolerance)
                {
                    return false;
                }

                if (min.x >= other.Max.x - AabbTouchEpsilon || max.x <= other.Min.x + AabbTouchEpsilon ||
                    min.y >= other.Max.y - AabbTouchEpsilon || max.y <= other.Min.y + AabbTouchEpsilon)
                {
                    return false;
                }

                return HasInteriorOverlap(ccwPolygon, other.Outer);
            }

            private static void ConsiderCandidate(
                BuildingEntry other,
                Vector2 min,
                Vector2 max,
                CanonicalBuilding subject,
                float subjectBottom,
                float subjectTop,
                float subjectPriorityArea,
                Vector2 rawSubjectMin,
                Vector2 rawSubjectMax,
                ref List<BuildingEntry> results)
            {
                if (ReferenceEquals(other.Building, subject) ||
                    (subject.OsmWayId != 0UL && other.OsmWayId == subject.OsmWayId))
                {
                    return;
                }

                if (subjectBottom >= other.Top - VerticalOverlapTolerance ||
                    other.Bottom >= subjectTop - VerticalOverlapTolerance)
                {
                    return;
                }

                if (min.x >= other.Max.x - AabbTouchEpsilon || max.x <= other.Min.x + AabbTouchEpsilon ||
                    min.y >= other.Max.y - AabbTouchEpsilon || max.y <= other.Min.y + AabbTouchEpsilon)
                {
                    return;
                }

                if (!HasHigherPriority(other, subject.OsmWayId, subjectTop, subjectPriorityArea, rawSubjectMin, rawSubjectMax))
                {
                    return;
                }

                results ??= new List<BuildingEntry>(4);
                results.Add(other);
            }
        }

        internal sealed class BuildingEntry
        {
            public CanonicalBuilding Building;
            public ulong OsmWayId;
            public float Bottom;
            public float Top;
            public float Area;
            public Vector2[] Outer;
            public Vector2[] InflatedOuter;
            public Vector2 Min;
            public Vector2 Max;
        }

        public static SpatialIndex BuildIndex(IReadOnlyList<CanonicalBuilding> contextBuildings)
        {
            if (contextBuildings == null || contextBuildings.Count == 0) return null;

            var index = new SpatialIndex();
            HashSet<ulong> seenIds = null;

            for (int i = 0; i < contextBuildings.Count; i++)
            {
                CanonicalBuilding b = contextBuildings[i];
                if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;
                if (BuildingRoadClearanceClipper.IsUnsupportedElevatedStructure(b)) continue;

                if (b.OsmWayId != 0UL)
                {
                    seenIds ??= new HashSet<ulong>();
                    if (!seenIds.Add(b.OsmWayId)) continue;
                }

                Vector3[] clean = FootprintObbSolver.CleanFootprint(b.FootprintLocal);
                if (clean.Length < 3) continue;

                Vector2[] ring = PolylineMath2D.ToXZ(clean);
                float signedArea = SignedArea(ring);
                float area = Mathf.Abs(signedArea);
                if (area < 0.05f) continue;
                if (signedArea < 0f) Array.Reverse(ring);

                ComputeBounds(ring, out Vector2 min, out Vector2 max);
                ResolveVerticalInterval(b, out float bottom, out float top);

                index.Add(new BuildingEntry
                {
                    Building = b,
                    OsmWayId = b.OsmWayId,
                    Bottom = bottom,
                    Top = top,
                    Area = area,
                    Outer = ring,
                    InflatedOuter = TryOffsetOutward(ring, SeamClearanceMeters),
                    Min = min,
                    Max = max
                });
            }

            return index.IsEmpty ? null : index;
        }

        /// <summary>
        /// Resolves overlaps for <paramref name="subject"/> against all strictly higher-priority buildings in
        /// <paramref name="index"/>. Avoids allocating a 2D ring when no higher-priority candidate overlaps.
        /// </summary>
        public static Vector2[] Resolve(
            CanonicalBuilding subject,
            Vector3[] cleanPts,
            Vector2[] existingRing,
            Vector2 queryMin,
            Vector2 queryMax,
            SpatialIndex index,
            out bool wasClipped)
        {
            wasClipped = false;
            if (subject == null || index == null || index.IsEmpty) return existingRing;

            Vector2 min = queryMin;
            Vector2 max = queryMax;
            if (existingRing != null && existingRing.Length >= 3)
            {
                ComputeBounds(existingRing, out min, out max);
            }

            ResolveVerticalInterval(subject, out float subjectBottom, out float subjectTop);
            ComputeSubjectPriorityMetrics(subject, cleanPts, existingRing,
                out float subjectPriorityArea, out Vector2 rawMin, out Vector2 rawMax);

            List<BuildingEntry> blockers = null;
            index.CollectCandidates(min, max, subject, subjectBottom, subjectTop,
                subjectPriorityArea, rawMin, rawMax, ref blockers);
            if (blockers == null || blockers.Count == 0) return existingRing;

            if (blockers.Count > 1)
            {
                blockers.Sort(CompareBlockerOrder);
            }

            Vector2[] ring = existingRing ?? PolylineMath2D.ToXZ(cleanPts);
            if (ring == null || ring.Length < 3) return existingRing;

            // Ensure CCW winding for interior probe checks; FootprintDifference also accepts CCW.
            if (SignedArea(ring) < 0f)
            {
                ring = (Vector2[])ring.Clone();
                Array.Reverse(ring);
            }

            for (int i = 0; i < blockers.Count; i++)
            {
                BuildingEntry other = blockers[i];
                if (min.x >= other.Max.x - AabbTouchEpsilon || max.x <= other.Min.x + AabbTouchEpsilon ||
                    min.y >= other.Max.y - AabbTouchEpsilon || max.y <= other.Min.y + AabbTouchEpsilon)
                {
                    continue;
                }

                if (!HasInteriorOverlap(ring, other.Outer)) continue;

                Vector2[] next = other.InflatedOuter != null
                    ? FootprintDifference.Subtract(ring, other.InflatedOuter, null)
                    : FootprintDifference.Subtract(ring, other.Outer, null);

                if (ReferenceEquals(ring, next) && other.InflatedOuter != null)
                {
                    next = FootprintDifference.Subtract(ring, other.Outer, null);
                }

                if (ReferenceEquals(ring, next)) continue;

                wasClipped = true;
                if (next.Length < 3 || Mathf.Abs(SignedArea(next)) < BuildingRoadClearanceClipper.MinRetainedAreaSqMeters)
                {
                    return Array.Empty<Vector2>();
                }

                ring = next;
                if (SignedArea(ring) < 0f) Array.Reverse(ring);
                ComputeBounds(ring, out min, out max);
            }

            return wasClipped ? ring : existingRing;
        }

        /// <summary>
        /// Returns true if <paramref name="ccwPolygon"/> has strict interior overlap with any other
        /// indexed OSM building whose vertical interval overlaps <paramref name="subject"/>.
        /// Adjacent edge-touching party-wall neighbors return false.
        /// </summary>
        public static bool OverlapsAnyOtherBuilding(
            CanonicalBuilding subject,
            Vector2[] ccwPolygon,
            SpatialIndex index)
        {
            if (subject == null || ccwPolygon == null || ccwPolygon.Length < 3 || index == null || index.IsEmpty)
                return false;

            ComputeBounds(ccwPolygon, out Vector2 min, out Vector2 max);
            ResolveVerticalInterval(subject, out float subjectBottom, out float subjectTop);
            return index.OverlapsAnyOther(subject, ccwPolygon, min, max, subjectBottom, subjectTop);
        }

        private static int Cell(float v) => Mathf.FloorToInt(v / CellSize);

        private static void ResolveVerticalInterval(CanonicalBuilding building, out float bottom, out float top)
        {
            bottom = building.MinHeight;
            top = Mathf.Max(bottom + 0.5f, Mathf.Max(3.6f, building.Height));
        }

        private static void ComputeSubjectPriorityMetrics(
            CanonicalBuilding subject,
            Vector3[] cleanPts,
            Vector2[] existingRing,
            out float area,
            out Vector2 rawMin,
            out Vector2 rawMax)
        {
            // Derive priority from the raw footprint so A vs B priority is strictly anti-symmetric
            // even after one building has been partially trimmed by a road.
            if (subject.FootprintLocal != null && subject.FootprintLocal.Length >= 3)
            {
                Vector3[] rawClean = FootprintObbSolver.CleanFootprint(subject.FootprintLocal);
                if (rawClean.Length >= 3)
                {
                    area = Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(rawClean));
                    ComputeBoundsXZ(rawClean, out rawMin, out rawMax);
                    return;
                }
            }

            if (existingRing != null && existingRing.Length >= 3)
            {
                area = Mathf.Abs(SignedArea(existingRing));
                ComputeBounds(existingRing, out rawMin, out rawMax);
                return;
            }

            if (cleanPts != null && cleanPts.Length >= 3)
            {
                area = Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(cleanPts));
                ComputeBoundsXZ(cleanPts, out rawMin, out rawMax);
                return;
            }

            area = 0f;
            rawMin = rawMax = Vector2.zero;
        }

        private static bool HasHigherPriority(
            BuildingEntry other,
            ulong subjectOsmWayId,
            float subjectTop,
            float subjectArea,
            Vector2 subjectMin,
            Vector2 subjectMax)
        {
            float heightDiff = other.Top - subjectTop;
            if (Mathf.Abs(heightDiff) > EqualHeightTolerance)
            {
                return heightDiff > 0f;
            }

            float areaDiff = other.Area - subjectArea;
            if (Mathf.Abs(areaDiff) > EqualAreaTolerance)
            {
                return areaDiff > 0f;
            }

            if (other.OsmWayId != subjectOsmWayId)
            {
                return other.OsmWayId < subjectOsmWayId;
            }

            // Deterministic spatial tie-breaker if two synthetic buildings share OsmWayId (e.g. 0).
            if (Mathf.Abs(other.Min.x - subjectMin.x) > 1e-4f) return other.Min.x < subjectMin.x;
            if (Mathf.Abs(other.Min.y - subjectMin.y) > 1e-4f) return other.Min.y < subjectMin.y;
            if (Mathf.Abs(other.Max.x - subjectMax.x) > 1e-4f) return other.Max.x < subjectMax.x;
            if (Mathf.Abs(other.Max.y - subjectMax.y) > 1e-4f) return other.Max.y < subjectMax.y;
            return false;
        }

        private static int CompareBlockerOrder(BuildingEntry a, BuildingEntry b)
        {
            int c = a.OsmWayId.CompareTo(b.OsmWayId);
            if (c != 0) return c;
            c = a.Min.x.CompareTo(b.Min.x);
            if (c != 0) return c;
            c = a.Min.y.CompareTo(b.Min.y);
            if (c != 0) return c;
            c = a.Max.x.CompareTo(b.Max.x);
            if (c != 0) return c;
            return a.Max.y.CompareTo(b.Max.y);
        }

        /// <summary>
        /// Returns true iff two CCW simple polygons share strictly positive interior area
        /// (false for disjoint polygons or neighbors touching only along shared walls/vertices).
        /// </summary>
        internal static bool HasInteriorOverlap(Vector2[] polyA, Vector2[] polyB)
        {
            if (polyA == null || polyB == null || polyA.Length < 3 || polyB.Length < 3) return false;

            if (HasVertexStrictlyInside(polyA, polyB) || HasVertexStrictlyInside(polyB, polyA)) return true;
            if (HasInwardEdgeProbeInside(polyA, polyB) || HasInwardEdgeProbeInside(polyB, polyA)) return true;

            for (int i = 0; i < polyA.Length; i++)
            {
                Vector2 a0 = polyA[i];
                Vector2 a1 = polyA[(i + 1) % polyA.Length];
                for (int j = 0; j < polyB.Length; j++)
                {
                    Vector2 b0 = polyB[j];
                    Vector2 b1 = polyB[(j + 1) % polyB.Length];
                    if (SegmentsProperlyCross(a0, a1, b0, b1)) return true;
                }
            }

            return false;
        }

        private static bool HasVertexStrictlyInside(Vector2[] source, Vector2[] target)
        {
            const float boundaryEpsSq = 1e-6f;
            for (int i = 0; i < source.Length; i++)
            {
                Vector2 p = source[i];
                if (!PolylineMath2D.IsPointInPolygon2D(p, target)) continue;
                if (MinDistSqToEdges(p, target) > boundaryEpsSq) return true;
            }
            return false;
        }

        private static bool HasInwardEdgeProbeInside(Vector2[] ccwSource, Vector2[] target)
        {
            const float boundaryEpsSq = 1e-6f;
            for (int i = 0; i < ccwSource.Length; i++)
            {
                Vector2 a = ccwSource[i];
                Vector2 b = ccwSource[(i + 1) % ccwSource.Length];
                Vector2 edge = b - a;
                float lenSq = edge.sqrMagnitude;
                if (lenSq < 1e-6f) continue;

                // For a CCW polygon, left-hand normal points strictly inward.
                Vector2 inward = new Vector2(-edge.y, edge.x) / Mathf.Sqrt(lenSq);
                Vector2 probe = (a + b) * 0.5f + inward * InteriorProbeEpsilon;
                if (!PolylineMath2D.IsPointInPolygon2D(probe, ccwSource)) continue;
                if (PolylineMath2D.IsPointInPolygon2D(probe, target) && MinDistSqToEdges(probe, target) > boundaryEpsSq)
                {
                    return true;
                }
            }
            return false;
        }

        private static float MinDistSqToEdges(Vector2 p, Vector2[] ring)
        {
            float best = float.MaxValue;
            for (int i = 0; i < ring.Length; i++)
            {
                float dSq = PolylineMath2D.DistSqPointToSegment(p, ring[i], ring[(i + 1) % ring.Length]);
                if (dSq < best) best = dSq;
            }
            return best;
        }

        private static bool SegmentsProperlyCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            Vector2 ab = b - a;
            Vector2 cd = d - c;
            float denom = Cross(ab, cd);
            if (Mathf.Abs(denom) <= 1e-7f) return false;
            Vector2 ac = c - a;
            float t = Cross(ac, cd) / denom;
            float u = Cross(ac, ab) / denom;
            return t > 1e-4f && t < 1f - 1e-4f && u > 1e-4f && u < 1f - 1e-4f;
        }

        private static Vector2[] TryOffsetOutward(Vector2[] ccwRing, float offset)
        {
            int n = ccwRing.Length;
            if (n < 3 || offset <= 0f) return null;

            float minEdgeLenSq = (offset * 4f) * (offset * 4f);
            var edges = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 e = ccwRing[(i + 1) % n] - ccwRing[i];
                float lenSq = e.sqrMagnitude;
                if (lenSq < minEdgeLenSq) return null;
                edges[i] = e / Mathf.Sqrt(lenSq);
            }

            var inflated = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 ePrev = edges[(i + n - 1) % n];
                Vector2 eNext = edges[i];
                // Outward right-hand normals for CCW polygon.
                Vector2 n0 = new Vector2(ePrev.y, -ePrev.x);
                Vector2 n1 = new Vector2(eNext.y, -eNext.x);
                float denom = 1f + Vector2.Dot(n0, n1);
                if (denom < 0.25f) return null;
                inflated[i] = ccwRing[i] + (n0 + n1) * (offset / denom);
            }

            float origArea = SignedArea(ccwRing);
            float newArea = SignedArea(inflated);
            if (newArea <= origArea) return null;

            // Reject if any edge flipped direction (self-intersection at a tight concave notch).
            for (int i = 0; i < n; i++)
            {
                Vector2 newEdge = inflated[(i + 1) % n] - inflated[i];
                if (Vector2.Dot(newEdge, edges[i]) <= 1e-4f) return null;
            }

            return inflated;
        }

        private static void ComputeBounds(Vector2[] ring, out Vector2 min, out Vector2 max)
        {
            min = max = ring[0];
            for (int i = 1; i < ring.Length; i++)
            {
                min = Vector2.Min(min, ring[i]);
                max = Vector2.Max(max, ring[i]);
            }
        }

        private static void ComputeBoundsXZ(Vector3[] pts, out Vector2 min, out Vector2 max)
        {
            min = max = new Vector2(pts[0].x, pts[0].z);
            for (int i = 1; i < pts.Length; i++)
            {
                Vector2 p = new Vector2(pts[i].x, pts[i].z);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
        }

        private static float SignedArea(Vector2[] points)
        {
            float sum = 0f;
            for (int i = 2; i < points.Length; i++)
            {
                sum += Cross(points[i - 1] - points[0], points[i] - points[0]);
            }
            return sum * 0.5f;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
