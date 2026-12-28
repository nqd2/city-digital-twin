using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    internal struct RectZone
    {
        public Vector2 Center;
        public Vector2 U;
        public Vector2 V;
        public float HalfU;
        public float HalfV;
    }

    internal struct EnvPolygonGuard
    {
        public float MinX, MaxX, MinZ, MaxZ;
        public Vector3[] Outer;
        public List<PolygonRing> Holes;
        public Vector3[] Centerline;
        public float HalfWidth;
    }

    /// <summary>
    /// Pure C# spatial occupancy grid and protected environment zoning guards for street lot infill.
    /// </summary>
    internal sealed class LotSpatialOccupancy
    {
        private const float CellSize = 12.0f;
        private const float MaxProtectedAreaSqMeters = 250000.0f;

        private readonly Dictionary<(int, int), List<RectZone>> _grid = new Dictionary<(int, int), List<RectZone>>();

        public void AddRect(Vector2 center, Vector2 axisU, float halfU, Vector2 axisV, float halfV)
        {
            var r = new RectZone
            {
                Center = center,
                U = axisU.normalized,
                V = axisV.normalized,
                HalfU = halfU,
                HalfV = halfV
            };
            float extX = Mathf.Abs(r.U.x) * halfU + Mathf.Abs(r.V.x) * halfV;
            float extY = Mathf.Abs(r.U.y) * halfU + Mathf.Abs(r.V.y) * halfV;

            int x0 = Mathf.FloorToInt((center.x - extX) / CellSize);
            int x1 = Mathf.FloorToInt((center.x + extX) / CellSize);
            int y0 = Mathf.FloorToInt((center.y - extY) / CellSize);
            int y1 = Mathf.FloorToInt((center.y + extY) / CellSize);

            for (int gx = x0; gx <= x1; gx++)
            {
                for (int gy = y0; gy <= y1; gy++)
                {
                    var key = (gx, gy);
                    if (!_grid.TryGetValue(key, out var list))
                    {
                        list = new List<RectZone>();
                        _grid[key] = list;
                    }
                    list.Add(r);
                }
            }
        }

        public bool IsPointOccupied(Vector2 p)
        {
            var key = (Mathf.FloorToInt(p.x / CellSize), Mathf.FloorToInt(p.y / CellSize));
            if (!_grid.TryGetValue(key, out var list)) return false;

            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                Vector2 d = p - r.Center;
                if (Mathf.Abs(Vector2.Dot(d, r.U)) <= r.HalfU && Mathf.Abs(Vector2.Dot(d, r.V)) <= r.HalfV)
                {
                    return true;
                }
            }
            return false;
        }

        public bool IsLotOccupied(Vector2 facadeCenter, Vector2 tangent, Vector2 facadeDir, float width, float depth)
        {
            float hw = width * 0.44f;
            Vector2 back = -facadeDir;
            Vector2 mid = facadeCenter + back * (depth * 0.5f);
            Vector2 end = facadeCenter + back * depth;
            Vector2 front = facadeCenter + back * 0.6f;

            if (IsPointOccupied(front) || IsPointOccupied(mid) || IsPointOccupied(end)) return true;
            if (IsPointOccupied(front + tangent * hw) || IsPointOccupied(front - tangent * hw)) return true;
            if (IsPointOccupied(mid + tangent * hw) || IsPointOccupied(mid - tangent * hw)) return true;
            if (IsPointOccupied(end + tangent * hw) || IsPointOccupied(end - tangent * hw)) return true;

            return false;
        }

        public static bool IsProtectedZoningKind(LandAreaKind kind)
        {
            switch (kind)
            {
                case LandAreaKind.Park:
                case LandAreaKind.Garden:
                case LandAreaKind.Grass:
                case LandAreaKind.Forest:
                case LandAreaKind.Flowerbed:
                case LandAreaKind.Playground:
                case LandAreaKind.Square:
                case LandAreaKind.Parking:
                case LandAreaKind.Campus:
                case LandAreaKind.Sports:
                    return true;
                case LandAreaKind.RoadArea:
                case LandAreaKind.ResidentialBlock:
                case LandAreaKind.Commercial:
                case LandAreaKind.Industrial:
                default:
                    return false;
            }
        }

        public static LotSpatialOccupancy BuildInitialOccupancy(RoadNetworkData data, bool hasSidewalks)
        {
            var occ = new LotSpatialOccupancy();

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkW = hasSidewalks ? SidewalkMetrics.GetSidewalkWidth(seg) : 0f;
                float kerbW = walkW > 0.05f ? SidewalkMetrics.KerbWidth : 0f;
                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + walkW + kerbW + 0.15f;

                for (int i = 0; i < seg.Polyline.Length - 1; i++)
                {
                    Vector2 a = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    Vector2 b = new Vector2(seg.Polyline[i + 1].x, seg.Polyline[i + 1].z);
                    Vector2 ab = b - a;
                    float len = ab.magnitude;
                    if (len < 0.1f) continue;

                    Vector2 dir = ab / len;
                    Vector2 right = new Vector2(dir.y, -dir.x);
                    Vector2 mid = (a + b) * 0.5f;
                    occ.AddRect(mid, dir, len * 0.5f + 0.35f, right, halfW);
                }
            }

            if (data.Junctions != null)
            {
                var segHalfWidthMap = new Dictionary<long, float>(data.Segments.Count);
                foreach (var seg in data.Segments)
                {
                    if (seg != null) segHalfWidthMap[seg.SegmentId] = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                }

                foreach (var j in data.Junctions)
                {
                    if (j == null || j.Layer != 0) continue;
                    float maxHalfW = 2.5f;
                    if (j.ConnectedSegmentIds != null)
                    {
                        foreach (long sid in j.ConnectedSegmentIds)
                        {
                            if (segHalfWidthMap.TryGetValue(sid, out float hw) && hw > maxHalfW) maxHalfW = hw;
                        }
                    }
                    float r = Mathf.Clamp(maxHalfW + 0.85f, 2.8f, 7.0f);
                    occ.AddRect(new Vector2(j.Position.x, j.Position.z), Vector2.right, r, Vector2.up, r);
                }
            }

            if (data.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b == null || b.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;

                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    for (int i = 0; i < b.FootprintLocal.Length; i++)
                    {
                        float x = b.FootprintLocal[i].x;
                        float z = b.FootprintLocal[i].z;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (z < minZ) minZ = z;
                        if (z > maxZ) maxZ = z;
                    }
                    Vector2 c = new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
                    float hx = (maxX - minX) * 0.5f + 0.6f;
                    float hz = (maxZ - minZ) * 0.5f + 0.6f;
                    occ.AddRect(c, Vector2.right, hx, Vector2.up, hz);
                }
            }

            return occ;
        }

        internal static List<EnvPolygonGuard> BuildEnvironmentPolygons(RoadNetworkData data)
        {
            var guards = new List<EnvPolygonGuard>();

            if (data.WaterBodies != null)
            {
                foreach (var wb in data.WaterBodies)
                {
                    if (wb == null) continue;
                    if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                    {
                        ComputePolyBounds(wb.OuterPolygonLocal, 2.5f, out float x0, out float x1, out float z0, out float z1);
                        guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Outer = wb.OuterPolygonLocal, Holes = wb.InnerHoles });
                    }
                    else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                    {
                        ComputePolyBounds(wb.CenterlineLocal, wb.Width * 0.5f + 2.5f, out float x0, out float x1, out float z0, out float z1);
                        guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Centerline = wb.CenterlineLocal, HalfWidth = wb.Width * 0.5f + 2.0f });
                    }
                }
            }

            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || !IsProtectedZoningKind(area.Kind) || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                        continue;

                    if (Mathf.Abs(PolylineMath2D.SignedAreaXZ(area.OuterPolygonLocal)) > MaxProtectedAreaSqMeters)
                        continue;

                    ComputePolyBounds(area.OuterPolygonLocal, 0.8f, out float x0, out float x1, out float z0, out float z1);
                    guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Outer = area.OuterPolygonLocal, Holes = area.InnerHoles });
                }
            }

            return guards;
        }

        internal static bool IsLotInsideEnvironment(List<EnvPolygonGuard> guards, Vector2 facadeCenter, Vector2 tangent, Vector2 facadeDir, float width, float depth)
        {
            if (guards == null || guards.Count == 0) return false;

            // Keep projecting balconies and eaves clear of protected edges, including lots
            // at the ends of a row where the street corner setback can be less than a metre.
            const float sideClearance = 0.5f;
            float hw = width * 0.5f + sideClearance;
            Vector2 back = -facadeDir;
            Vector2 front = facadeCenter;
            Vector2 mid = facadeCenter + back * (depth * 0.5f);
            Vector2 end = facadeCenter + back * depth;

            Vector2[] probes =
            {
                front, mid, end,
                front + tangent * hw, front - tangent * hw,
                mid + tangent * hw, mid - tangent * hw,
                end + tangent * hw, end - tangent * hw
            };

            for (int g = 0; g < guards.Count; g++)
            {
                var guard = guards[g];
                for (int p = 0; p < probes.Length; p++)
                {
                    Vector2 pt = probes[p];
                    if (pt.x < guard.MinX || pt.x > guard.MaxX || pt.y < guard.MinZ || pt.y > guard.MaxZ)
                        continue;

                    if (guard.Outer != null)
                    {
                        if (PolylineMath2D.IsPointInPolygonXZ(pt, guard.Outer))
                        {
                            bool inHole = false;
                            if (guard.Holes != null)
                            {
                                foreach (var h in guard.Holes)
                                {
                                    if (h?.Points != null && PolylineMath2D.IsPointInPolygonXZ(pt, h.Points)) { inHole = true; break; }
                                }
                            }
                            if (!inHole) return true;
                        }
                    }
                    else if (guard.Centerline != null)
                    {
                        float hwSq = guard.HalfWidth * guard.HalfWidth;
                        for (int k = 0; k < guard.Centerline.Length - 1; k++)
                        {
                            Vector2 a = new Vector2(guard.Centerline[k].x, guard.Centerline[k].z);
                            Vector2 b = new Vector2(guard.Centerline[k + 1].x, guard.Centerline[k + 1].z);
                            if (PolylineMath2D.DistSqPointToSegment(pt, a, b) <= hwSq) return true;
                        }
                    }
                }
            }

            return false;
        }

        private static void ComputePolyBounds(Vector3[] pts, float pad, out float minX, out float maxX, out float minZ, out float maxZ)
        {
            minX = float.MaxValue; maxX = float.MinValue;
            minZ = float.MaxValue; maxZ = float.MinValue;
            foreach (var p in pts)
            {
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
            minX -= pad; maxX += pad;
            minZ -= pad; maxZ += pad;
        }
    }
}
