using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>Read-only spatial index of finite, grade-aware exclusions, shared by OSM and infill geometry.</summary>
    public sealed class BuildingClearanceMap
    {
        private const float CellSize = 32f;
        private const float LayerStep = 5f;
        private readonly Dictionary<(int, int), List<Zone>> _cells = new Dictionary<(int, int), List<Zone>>();
        private readonly List<Zone> _large = new List<Zone>();
        private readonly BuildingOverlapResolver.SpatialIndex _buildingOverlaps;

        private sealed class Zone
        {
            public Vector2[] Outer;
            public List<Vector2[]> Holes;
            public Vector2 Min, Max;
            public float Elevation;
            public bool InfillOnly;
            public bool IsPavement;

            public bool Contains(Vector2 p)
            {
                if (!PolylineMath2D.IsPointInPolygon2D(p, Outer)) return false;
                if (Holes != null)
                    foreach (var hole in Holes)
                        if (PolylineMath2D.IsPointInPolygon2D(p, hole)) return false;
                return true;
            }
        }

        public BuildingClearanceMap(RoadNetworkData data, bool hasSidewalks = true)
        {
            if (data == null) return;
            AddRoads(data.Segments, data.Junctions, hasSidewalks ? -1f : 0f);
            if (data.Buildings != null && data.Buildings.Count > 0)
            {
                _buildingOverlaps = BuildingOverlapResolver.BuildIndex(data.Buildings);
            }
            if (data.WaterBodies != null)
            {
                foreach (var water in data.WaterBodies)
                {
                    if (water == null) continue;
                    if (water.IsArea) AddArea(water.OuterPolygonLocal, water.InnerHoles, false);
                    else
                    {
                        float half = Mathf.Max(0.75f, water.Width * 0.5f);
                        AddRibbon(water.CenterlineLocal, half, half, 0f);
                    }
                }
            }
            if (data.LandAreas == null) return;
            foreach (var area in data.LandAreas)
            {
                if (area == null || !LotSpatialOccupancy.IsProtectedZoningKind(area.Kind)) continue;
                // Campuses, car parks etc. can legitimately contain mapped structures, but never synthetic lots.
                bool infillOnly = area.Kind == LandAreaKind.Campus || area.Kind == LandAreaKind.Parking ||
                                  area.Kind == LandAreaKind.Square || area.Kind == LandAreaKind.Sports;
                AddArea(area.OuterPolygonLocal, area.InnerHoles, infillOnly);
            }
        }

        internal BuildingClearanceMap(IReadOnlyList<CanonicalRoadSegment> segments, float margin)
        {
            AddRoads(segments, null, margin);
        }

        private void AddRoads(IReadOnlyList<CanonicalRoadSegment> segments, List<CanonicalJunction> junctions, float margin)
        {
            var widths = new Dictionary<long, float>();
            if (segments != null)
            {
                foreach (var seg in segments)
                {
                    if (seg == null || seg.IsTunnel || seg.Layer < 0 || seg.Polyline == null || seg.Polyline.Length < 2 ||
                        seg.RoadClass == RoadClass.Footway || seg.RoadClass == RoadClass.Cycleway ||
                        seg.RoadClass == RoadClass.Pedestrian || seg.RoadClass == RoadClass.Track ||
                        seg.RoadClass == RoadClass.Other) continue;
                    RoadWidthTaperSolver.GetBaseOffsets(seg, out float left, out float right);
                    sbyte effLayer = BridgeElevationResolver.ResolveEffectiveLayer(seg, segments);
                    float elevation = (seg.IsBridge && effLayer == 0 && seg.Layer == 0 ? 1 : effLayer) * LayerStep;
                    float pad = margin >= 0f ? margin : elevation > 0f ? 0f : BuildingRoadClearanceClipper.GetPreferredSidewalkMargin(seg);
                    AddRibbon(seg.Polyline, left + pad, right + pad, elevation, isPavement: true);
                    widths[seg.SegmentId] = Mathf.Max(left, right) + pad;
                }
            }
            if (junctions == null) return;
            foreach (var junction in junctions)
            {
                if (junction == null || junction.Layer < 0) continue;
                float radius = 0f;
                if (junction.ConnectedSegmentIds != null)
                    foreach (long id in junction.ConnectedSegmentIds)
                        if (widths.TryGetValue(id, out float width)) radius = Mathf.Max(radius, width);
                if (radius == 0f && junction.ConnectedSegmentIds?.Count > 0) continue;
                radius = Mathf.Max(2.8f, radius);
                Vector2 p = new Vector2(junction.Position.x, junction.Position.z);
                // Circumscribed octagon closes gaps between arm ends without clipping a whole square at corners.
                float d = radius * (Mathf.Sqrt(2f) - 1f);
                Add(new Zone { IsPavement = true, Elevation = junction.Layer * LayerStep, Outer = new[] {
                    p + new Vector2(radius, d), p + new Vector2(d, radius), p + new Vector2(-d, radius), p + new Vector2(-radius, d),
                    p + new Vector2(-radius, -d), p + new Vector2(-d, -radius), p + new Vector2(d, -radius), p + new Vector2(radius, -d) } });
            }
        }

        private void AddRibbon(Vector3[] points, float left, float right, float elevation, bool isPavement = false)
        {
            if (points == null) return;
            for (int i = 1; i < points.Length; i++)
            {
                Vector2 a = new Vector2(points[i - 1].x, points[i - 1].z);
                Vector2 b = new Vector2(points[i].x, points[i].z);
                if ((b - a).sqrMagnitude < 1e-6f) continue;
                Vector2 normal = new Vector2(a.y - b.y, b.x - a.x).normalized;
                Add(new Zone { IsPavement = isPavement, Elevation = elevation, Outer = new[] {
                    a + normal * left, b + normal * left, b - normal * right, a - normal * right } });
            }
        }

        private void AddArea(Vector3[] outer, List<PolygonRing> holes, bool infillOnly)
        {
            if (outer == null || outer.Length < 3) return;
            var zone = new Zone { Outer = PolylineMath2D.ToXZ(outer), InfillOnly = infillOnly };
            if (holes != null)
            {
                foreach (var hole in holes)
                {
                    if (hole?.Points == null || hole.Points.Length < 3) continue;
                    zone.Holes ??= new List<Vector2[]>();
                    zone.Holes.Add(PolylineMath2D.ToXZ(hole.Points));
                }
            }
            Add(zone);
        }

        private static int Cell(float v) => Mathf.FloorToInt(v / CellSize);

        private void Add(Zone zone)
        {
            zone.Min = zone.Max = zone.Outer[0];
            foreach (var p in zone.Outer)
            {
                zone.Min = Vector2.Min(zone.Min, p);
                zone.Max = Vector2.Max(zone.Max, p);
            }
            int x0 = Cell(zone.Min.x), x1 = Cell(zone.Max.x), z0 = Cell(zone.Min.y), z1 = Cell(zone.Max.y);
            // Regional parks are still exclusions. Index once rather than replicating across the entire city.
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 256)
            {
                _large.Add(zone);
                return;
            }
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                if (!_cells.TryGetValue((x, z), out var list)) _cells[(x, z)] = list = new List<Zone>();
                list.Add(zone);
            }
        }

        private IEnumerable<Zone> Query(Vector2 min, Vector2 max)
        {
            int x0 = Cell(min.x), z0 = Cell(min.y);
            for (int x = x0; x <= Cell(max.x); x++)
            for (int z = z0; z <= Cell(max.y); z++)
            {
                if (!_cells.TryGetValue((x, z), out var list)) continue;
                foreach (var zone in list)
                {
                    // Visit each zone in the first cell shared with the query, without a per-request hash set.
                    if (x != Mathf.Max(x0, Cell(zone.Min.x)) || z != Mathf.Max(z0, Cell(zone.Min.y))) continue;
                    if (min.x < zone.Max.x && max.x > zone.Min.x && min.y < zone.Max.y && max.y > zone.Min.y) yield return zone;
                }
            }
            foreach (var zone in _large)
                if (min.x < zone.Max.x && max.x > zone.Min.x && min.y < zone.Max.y && max.y > zone.Min.y) yield return zone;
        }

        /// <summary>Returns the source array if clear, or an empty array when no usable footprint remains.</summary>
        public Vector3[] Clip(CanonicalBuilding building, Vector3[] cleanPts, out bool wasClipped)
        {
            wasClipped = false;
            if (building == null || cleanPts == null || cleanPts.Length < 3) return cleanPts;
            if (BuildingRoadClearanceClipper.IsUnsupportedElevatedStructure(building))
            {
                wasClipped = true;
                return Array.Empty<Vector3>();
            }
            Vector2 min = new Vector2(cleanPts[0].x, cleanPts[0].z), max = min;
            foreach (var v in cleanPts)
            {
                Vector2 p = new Vector2(v.x, v.z);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            // Only exempt a building from ground clearance when its actual extruded base (MinHeight)
            // clears the road; OSM layer>0 without MinHeight still extrudes from y=0.
            float bottom = building.MinHeight;
            float top = Mathf.Max(3.6f, building.Height);
            Vector2[] ring = null;
            foreach (var zone in Query(min, max))
            {
                if (zone.InfillOnly || bottom >= zone.Elevation + BuildingRoadClearanceClipper.ElevatedClearanceMinHeight ||
                    top < zone.Elevation) continue;
                ring ??= PolylineMath2D.ToXZ(cleanPts);
                Vector2[] next = FootprintDifference.Subtract(ring, zone.Outer, zone.Holes);
                if (ReferenceEquals(ring, next)) continue;
                wasClipped = true;
                if (next.Length < 3) return Array.Empty<Vector3>();
                ring = next;
            }
            if (_buildingOverlaps != null)
            {
                Vector2[] resolved = BuildingOverlapResolver.Resolve(
                    building, cleanPts, ring, min, max, _buildingOverlaps, out bool overlapClipped);
                if (overlapClipped)
                {
                    wasClipped = true;
                    if (resolved.Length < 3) return Array.Empty<Vector3>();
                    ring = resolved;
                }
            }
            if (!wasClipped) return cleanPts;
            var result = new Vector3[ring.Length];
            for (int i = 0; i < ring.Length; i++) result[i] = new Vector3(ring[i].x, cleanPts[0].y, ring[i].y);
            return result;
        }

        /// <summary>
        /// Returns true if <paramref name="ccwPolygon"/> has strict interior overlap with any other
        /// OSM building in this clearance map whose vertical range overlaps <paramref name="subject"/>.
        /// </summary>
        internal bool OverlapsOtherBuilding(CanonicalBuilding subject, Vector2[] ccwPolygon)
        {
            if (_buildingOverlaps == null || subject == null || ccwPolygon == null || ccwPolygon.Length < 3)
                return false;
            return BuildingOverlapResolver.OverlapsAnyOtherBuilding(subject, ccwPolygon, _buildingOverlaps);
        }

        /// <summary>First obstruction across the entire frontage, measured back from a fixed facade.</summary>
        internal float LimitDepth(Vector2 front, Vector2 tangent, Vector2 facadeDir, float width, float depth,
            float height = float.PositiveInfinity, bool ignorePavement = false)
        {
            Vector2 back = -facadeDir;
            Vector2 end = front + back * depth;
            Vector2 extent = new Vector2(Mathf.Abs(tangent.x), Mathf.Abs(tangent.y)) * (width * 0.5f);
            foreach (var zone in Query(Vector2.Min(front, end) - extent, Vector2.Max(front, end) + extent))
            {
                if ((ignorePavement && zone.IsPavement) || height < zone.Elevation) continue;
                if (zone.Contains(front + back * 0.001f)) return 0f;
                LimitByRing(zone.Outer);
                if (zone.Holes != null) foreach (var hole in zone.Holes) LimitByRing(hole);
                if (depth <= 0f) return 0f;
            }
            return depth;

            // Clip each boundary segment to the open full-width strip; unlike point sampling this also
            // catches a thin river crossing between samples and a complete island inside the lot.
            void LimitByRing(Vector2[] ring)
            {
                float half = width * 0.5f - 0.001f;
                Vector2 a = ring[ring.Length - 1] - front;
                foreach (var p in ring)
                {
                    Vector2 b = p - front;
                    float x = Vector2.Dot(a, tangent), y = Vector2.Dot(b, tangent);
                    if (Mathf.Min(x, y) < half && Mathf.Max(x, y) > -half)
                    {
                        float u = 0f, v = 1f;
                        if (Mathf.Abs(y - x) > 1e-6f)
                        {
                            u = Mathf.Clamp01((-half - x) / (y - x));
                            v = Mathf.Clamp01((half - x) / (y - x));
                        }
                        float d0 = Vector2.Dot(Vector2.Lerp(a, b, u), back);
                        float d1 = Vector2.Dot(Vector2.Lerp(a, b, v), back);
                        if (Mathf.Max(d0, d1) > 0.001f) depth = Mathf.Min(depth, Mathf.Min(d0, d1));
                    }
                    a = b;
                }
            }
        }
    }
}
