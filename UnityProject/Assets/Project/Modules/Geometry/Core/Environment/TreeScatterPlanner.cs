using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    internal struct TreeInstance
    {
        public Vector3 Position;
        public float Height;
        public float Radius;
        public float YawRad;
        public int VariantIndex;
        public Color FoliageTint;
    }

    /// <summary>
    /// Pure C# urban tree placement planner (OSM trees, park/campus canopy infill, boulevard trees, pocket trees).
    /// </summary>
    internal static class TreeScatterPlanner
    {
        private struct SpatialGrid
        {
            private readonly float _cell;
            private readonly Dictionary<(int, int), List<Vector2>> _map;

            public SpatialGrid(float cell)
            {
                _cell = cell;
                _map = new Dictionary<(int, int), List<Vector2>>();
            }

            public void Add(Vector2 p)
            {
                var key = (Mathf.FloorToInt(p.x / _cell), Mathf.FloorToInt(p.y / _cell));
                if (!_map.TryGetValue(key, out var list))
                {
                    list = new List<Vector2>();
                    _map[key] = list;
                }
                list.Add(p);
            }

            public bool HasNearby(Vector2 p, float minDist)
            {
                int rad = Mathf.CeilToInt(minDist / _cell);
                int cx = Mathf.FloorToInt(p.x / _cell);
                int cy = Mathf.FloorToInt(p.y / _cell);
                float minSq = minDist * minDist;

                for (int dx = -rad; dx <= rad; dx++)
                {
                    for (int dy = -rad; dy <= rad; dy++)
                    {
                        if (!_map.TryGetValue((cx + dx, cy + dy), out var list)) continue;
                        for (int i = 0; i < list.Count; i++)
                        {
                            if ((list[i] - p).sqrMagnitude < minSq) return true;
                        }
                    }
                }
                return false;
            }
        }

        public static List<TreeInstance> CollectTreePlacements(RoadNetworkData data)
        {
            var result = new List<TreeInstance>(512);
            if (data == null) return result;

            var treeGrid = new SpatialGrid(10.0f);

            if (data.Trees != null)
            {
                foreach (var t in data.Trees)
                {
                    if (t == null) continue;
                    Vector2 p2 = new Vector2(t.Position.x, t.Position.z);
                    if (IsOnRoadOrBuildingOrWater(p2, data, clearanceMargin: 0.35f)) continue;
                    if (treeGrid.HasNearby(p2, 2.4f)) continue;

                    treeGrid.Add(p2);
                    int vIdx = t.LeafType == TreeLeafType.Palm ? 3 : (t.Seed & 3) % 3;
                    result.Add(MakeTreeInstance(t.Position, t.HeightMeters, t.CanopyRadius, t.Seed, vIdx));
                }
            }

            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                        continue;

                    if (area.Kind != LandAreaKind.Park &&
                        area.Kind != LandAreaKind.Forest &&
                        area.Kind != LandAreaKind.Garden &&
                        area.Kind != LandAreaKind.Campus)
                        continue;

                    ComputeBoundsXZ(area.OuterPolygonLocal, out float minX, out float maxX, out float minZ, out float maxZ);
                    float step = area.Kind == LandAreaKind.Forest ? 12.0f
                        : area.Kind == LandAreaKind.Campus ? 22.0f
                        : 16.0f;
                    float clearance = area.Kind == LandAreaKind.Campus ? 2.8f : 1.5f;
                    int idx = 0;

                    for (float z = minZ + step * 0.5f; z < maxZ - 2.0f; z += step)
                    {
                        for (float x = minX + step * 0.5f; x < maxX - 2.0f; x += step)
                        {
                            int seed = unchecked((int)(area.OsmId * 73856093UL ^ (ulong)(idx * 19349663)));
                            var rng = new System.Random(seed);
                            float jx = x + ((float)rng.NextDouble() - 0.5f) * step * 0.65f;
                            float jz = z + ((float)rng.NextDouble() - 0.5f) * step * 0.65f;
                            idx++;

                            Vector2 cand = new Vector2(jx, jz);
                            if (!IsPointInsideLandAreaXZ(cand, area)) continue;
                            if (IsOnRoadOrBuildingOrWater(cand, data, clearanceMargin: clearance)) continue;
                            if (treeGrid.HasNearby(cand, area.Kind == LandAreaKind.Campus ? 13.5f : 10.5f)) continue;

                            treeGrid.Add(cand);
                            float h = 6.5f + (float)rng.NextDouble() * 4.5f;
                            float r = h * 0.42f;
                            result.Add(MakeTreeInstance(new Vector3(jx, 0.02f, jz), h, r, seed, seed % 3));
                        }
                    }
                }
            }

            if (data.Segments != null)
            {
                var junctionCircles = BuildJunctionExclusionList(data);
                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                        continue;
                    if (seg.RoadClass != RoadClass.Primary &&
                        seg.RoadClass != RoadClass.Secondary &&
                        seg.RoadClass != RoadClass.Tertiary &&
                        seg.RoadClass != RoadClass.Trunk)
                        continue;

                    float walkOffset = seg.RoadClass == RoadClass.Tertiary ? 1.05f : 1.35f;
                    float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                    float rightOff = ((seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW) + walkOffset;
                    float leftOff = ((seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW) + walkOffset;

                    ScatterSidewalkTreesAlongSide(seg, +1f, rightOff, 18.0f, data, junctionCircles, treeGrid, result);
                    ScatterSidewalkTreesAlongSide(seg, -1f, leftOff, 18.0f, data, junctionCircles, treeGrid, result);
                }
            }

            return result;
        }

        public static List<TreeInstance> CollectPocketTreePlacements(IReadOnlyList<Vector3> spots, float minSpacing = 3.5f)
        {
            var instances = new List<TreeInstance>();
            if (spots == null || spots.Count == 0) return instances;

            var grid = new SpatialGrid(minSpacing);
            for (int i = 0; i < spots.Count; i++)
            {
                Vector3 spot = spots[i];
                Vector2 p2 = new Vector2(spot.x, spot.z);
                if (grid.HasNearby(p2, minSpacing)) continue;

                grid.Add(p2);
                int seed = unchecked(Mathf.RoundToInt(spot.x * 10f) * 73856093 ^ Mathf.RoundToInt(spot.z * 10f) * 19349663);
                var rng = new System.Random(seed);
                float height = 3.6f + (float)rng.NextDouble() * 1.8f;
                float radius = height * 0.38f;
                int variant = (Mathf.Abs(seed) % 2 == 0) ? 0 : 3;
                instances.Add(MakeTreeInstance(new Vector3(spot.x, spot.y, spot.z), height, radius, seed, variant));
            }
            return instances;
        }

        private static void ScatterSidewalkTreesAlongSide(
            CanonicalRoadSegment seg,
            float sideSign,
            float lateralDist,
            float spacing,
            RoadNetworkData data,
            List<(Vector2 c, float rSq)> junctions,
            SpatialGrid treeGrid,
            List<TreeInstance> result)
        {
            float accum = spacing * 0.5f;
            int idx = 0;

            for (int i = 0; i < seg.Polyline.Length - 1; i++)
            {
                Vector3 a = seg.Polyline[i];
                Vector3 b = seg.Polyline[i + 1];
                Vector3 delta = b - a;
                delta.y = 0f;
                float len = delta.magnitude;
                if (len < 1f) continue;

                Vector3 fwd = delta / len;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                float d = spacing - accum;
                while (d <= len)
                {
                    Vector3 pos = Vector3.Lerp(a, b, d / len) + right * (sideSign * lateralDist);
                    pos.y = SidewalkMetrics.KerbHeight;
                    Vector2 p2 = new Vector2(pos.x, pos.z);

                    bool nearJunc = false;
                    foreach (var jc in junctions)
                    {
                        if ((p2 - jc.c).sqrMagnitude < jc.rSq) { nearJunc = true; break; }
                    }

                    if (!nearJunc &&
                        !IsOnRoadOrBuildingOrWater(p2, data, clearanceMargin: 0.8f) &&
                        !treeGrid.HasNearby(p2, 11.0f))
                    {
                        treeGrid.Add(p2);
                        int seed = unchecked((int)(seg.SegmentId * 919L + idx * 313L + (sideSign > 0f ? 17 : 53)));
                        var rng = new System.Random(seed);
                        float h = 6.0f + (float)rng.NextDouble() * 3.0f;
                        result.Add(MakeTreeInstance(pos, h, h * 0.40f, seed, 0));
                    }

                    idx++;
                    d += spacing;
                }
                accum = len - (d - spacing);
            }
        }

        private static TreeInstance MakeTreeInstance(Vector3 pos, float height, float radius, int seed, int variant)
        {
            var rng = new System.Random(seed);
            Color cA = new Color(0.76f, 0.92f, 0.72f, 1f);
            Color cB = new Color(0.95f, 1.00f, 0.80f, 1f);
            return new TreeInstance
            {
                Position = pos,
                Height = Mathf.Clamp(height, 2.5f, 20f),
                Radius = Mathf.Clamp(radius, 1.2f, 6.0f),
                YawRad = (float)(rng.NextDouble() * Mathf.PI * 2.0),
                VariantIndex = variant,
                FoliageTint = Color.Lerp(cA, cB, (float)rng.NextDouble())
            };
        }

        private static bool IsOnRoadOrBuildingOrWater(Vector2 p, RoadNetworkData data, float clearanceMargin)
        {
            if (data.Segments != null)
            {
                foreach (var seg in data.Segments)
                {
                    if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                    float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                    float rightExt = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                    float leftExt = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                    float margin = seg.RoadClass.IsDriveable() ? Mathf.Max(0.75f, clearanceMargin) : clearanceMargin;

                    for (int i = 0; i < seg.Polyline.Length - 1; i++)
                    {
                        Vector2 a = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                        Vector2 b = new Vector2(seg.Polyline[i + 1].x, seg.Polyline[i + 1].z);
                        Vector2 ab = b - a;
                        float lSq = ab.sqrMagnitude;
                        if (lSq < 1e-6f) continue;

                        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lSq);
                        Vector2 proj = a + ab * t;
                        Vector2 diff = p - proj;
                        float len = Mathf.Sqrt(lSq);
                        Vector2 fwd = ab / len;
                        Vector2 trueRight = new Vector2(fwd.y, -fwd.x);
                        float lat = Vector2.Dot(diff, trueRight);
                        float alongErr = (p - proj - trueRight * lat).magnitude;

                        if (alongErr <= margin && lat >= -(leftExt + margin) && lat <= (rightExt + margin))
                            return true;
                    }
                }
            }

            if (data.Junctions != null)
            {
                foreach (var j in data.Junctions)
                {
                    if (j == null || j.Layer != 0 || j.ConnectedSegmentIds == null || j.ConnectedSegmentIds.Count < 2)
                        continue;
                    float maxHalf = 4.5f;
                    foreach (var sid in j.ConnectedSegmentIds)
                    {
                        if (data.TryGetSegment(sid, out var s))
                        {
                            maxHalf = Mathf.Max(maxHalf, (s.TotalWidth > 0f ? s.TotalWidth : 7.0f) * 0.65f);
                        }
                    }
                    float r = maxHalf + 3.5f + clearanceMargin;
                    Vector2 jc = new Vector2(j.Position.x, j.Position.z);
                    if ((p - jc).sqrMagnitude <= r * r) return true;
                }
            }

            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || (area.Kind != LandAreaKind.RoadArea && area.Kind != LandAreaKind.Parking))
                        continue;
                    if (area.OuterPolygonLocal != null && PolylineMath2D.IsPointInPolygonXZ(p, area.OuterPolygonLocal))
                        return true;
                }
            }

            if (data.WaterBodies != null)
            {
                foreach (var wb in data.WaterBodies)
                {
                    if (wb == null) continue;
                    if (wb.IsArea && wb.OuterPolygonLocal != null && PolylineMath2D.IsPointInPolygonXZ(p, wb.OuterPolygonLocal))
                    {
                        bool onIsland = false;
                        if (wb.InnerHoles != null)
                        {
                            foreach (var hole in wb.InnerHoles)
                            {
                                if (hole?.Points != null && PolylineMath2D.IsPointInPolygonXZ(p, hole.Points))
                                {
                                    onIsland = true;
                                    break;
                                }
                            }
                        }
                        if (!onIsland) return true;
                    }
                    else if (!wb.IsArea && wb.CenterlineLocal != null)
                    {
                        float hwSq = (wb.Width * 0.5f + clearanceMargin) * (wb.Width * 0.5f + clearanceMargin);
                        for (int i = 0; i < wb.CenterlineLocal.Length - 1; i++)
                        {
                            Vector2 a = new Vector2(wb.CenterlineLocal[i].x, wb.CenterlineLocal[i].z);
                            Vector2 b = new Vector2(wb.CenterlineLocal[i + 1].x, wb.CenterlineLocal[i + 1].z);
                            if (PolylineMath2D.DistSqPointToSegment(p, a, b) <= hwSq) return true;
                        }
                    }
                }
            }

            if (data.Buildings != null)
            {
                foreach (var bld in data.Buildings)
                {
                    if (bld?.FootprintLocal == null || bld.FootprintLocal.Length < 3) continue;
                    if (PolylineMath2D.IsPointInPolygonXZ(p, bld.FootprintLocal)) return true;
                }
            }

            return false;
        }

        private static bool IsPointInsideLandAreaXZ(Vector2 p, CanonicalLandArea area)
        {
            if (!PolylineMath2D.IsPointInPolygonXZ(p, area.OuterPolygonLocal)) return false;
            if (area.InnerHoles != null)
            {
                foreach (var hole in area.InnerHoles)
                {
                    if (hole?.Points != null && PolylineMath2D.IsPointInPolygonXZ(p, hole.Points)) return false;
                }
            }
            return true;
        }

        private static List<(Vector2 c, float rSq)> BuildJunctionExclusionList(RoadNetworkData data)
        {
            var list = new List<(Vector2, float)>();
            if (data.Junctions == null) return list;
            foreach (var j in data.Junctions)
            {
                if (j == null || j.Layer != 0) continue;
                list.Add((new Vector2(j.Position.x, j.Position.z), 10f * 10f));
            }
            return list;
        }

        private static void ComputeBoundsXZ(Vector3[] ring, out float minX, out float maxX, out float minZ, out float maxZ)
        {
            minX = float.MaxValue; maxX = float.MinValue;
            minZ = float.MaxValue; maxZ = float.MinValue;
            foreach (var p in ring)
            {
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
        }
    }
}
