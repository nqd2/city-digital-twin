using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Automatically subdivides empty roadside blocks along ground streets into 4m-wide Hanoi tube-house
    /// lots (9-12m deep) and places non-overlapping rows of 3D library prefabs via TubeHousePicker.
    /// Existing OSM buildings, roadways, and intersections are strictly avoided.
    /// </summary>
    public class StreetLotInfillGenerator
    {
        public const float DefaultLotWidth = 4.0f;
        public const float MaxLotDepth = 12.0f;
        public const float MinLotDepth = 9.0f;

        private struct RectZone
        {
            public Vector2 Center;
            public Vector2 U;      // unit axis along width
            public Vector2 V;      // unit axis along depth
            public float HalfU;
            public float HalfV;
        }

        private class SpatialOccupancy
        {
            private const float CellSize = 12.0f;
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
                // Lot extends from facadeCenter backward (-facadeDir) by depth
                float hw = width * 0.44f;
                Vector2 back = -facadeDir;
                Vector2 mid = facadeCenter + back * (depth * 0.5f);
                Vector2 end = facadeCenter + back * (depth - 0.5f);
                Vector2 front = facadeCenter + back * 0.8f;

                if (IsPointOccupied(front) || IsPointOccupied(mid) || IsPointOccupied(end)) return true;
                if (IsPointOccupied(front + tangent * hw) || IsPointOccupied(front - tangent * hw)) return true;
                if (IsPointOccupied(mid + tangent * hw) || IsPointOccupied(mid - tangent * hw)) return true;
                if (IsPointOccupied(end + tangent * hw) || IsPointOccupied(end - tangent * hw)) return true;

                return false;
            }
        }

        private struct PlannedLot
        {
            public Vector3 FacadePos;
            public Vector3 FacadeDir;
            public float Depth;
            public Vector2 Center2D;
            public Vector2 Tangent2D;
            public Vector2 Facade2D;
            public int Seed;
        }

        public GameObject Generate(RoadNetworkData data, Transform parent, float baseElevationY, bool hasSidewalks)
        {
            if (data == null || data.Segments == null || data.Segments.Count == 0 || parent == null)
                return null;

            var library = HanoiMaterialManager.LoadBuildingLibrary(ensureImported: true);
            var tubes = library.Where(v => v != null && v.type == "tube").ToList();
            if (tubes.Count == 0) return null;

            var infillRoot = new GameObject("StreetBuildings");
            infillRoot.transform.SetParent(parent, false);

            var occ = BuildInitialOccupancy(data, hasSidewalks);
            var envBounds = BuildEnvironmentPolygons(data);

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkW = hasSidewalks ? GetSidewalkWidth(seg.RoadClass) : 0f;
                if (!IsInfillRoadClass(seg.RoadClass)) continue;

                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                float kerbOffset = hasSidewalks ? SidewalkAndKerbGenerator.KerbWidth : 0f;

                // +1f uses Cross(fwd, up) = -X (left side); -1f uses -Cross(fwd, up) = +X (right side)
                PlaceAlongSide(seg.Polyline, leftOff + kerbOffset + walkW + 0.1f, +1f, occ, envBounds, tubes, infillRoot.transform, baseElevationY, seg.SegmentId);
                PlaceAlongSide(seg.Polyline, rightOff + kerbOffset + walkW + 0.1f, -1f, occ, envBounds, tubes, infillRoot.transform, baseElevationY, seg.SegmentId + 99991L);
            }

            return infillRoot;
        }

        private static bool IsInfillRoadClass(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Primary:
                case RoadClass.Secondary:
                case RoadClass.Tertiary:
                case RoadClass.Residential:
                case RoadClass.Unclassified:
                    return true;
                default:
                    return false;
            }
        }

        private static float GetSidewalkWidth(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Trunk:
                case RoadClass.Primary:
                case RoadClass.Secondary:
                    return 3.2f;
                case RoadClass.Tertiary:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 2.5f;
                default:
                    return 0f;
            }
        }

        private static SpatialOccupancy BuildInitialOccupancy(RoadNetworkData data, bool hasSidewalks)
        {
            var occ = new SpatialOccupancy();

            // 1. Reserve roadways + sidewalks
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkW = hasSidewalks ? GetSidewalkWidth(seg.RoadClass) + SidewalkAndKerbGenerator.KerbWidth : 0f;
                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + walkW + 0.25f;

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
                    occ.AddRect(mid, dir, len * 0.5f + 0.5f, right, halfW);
                }
            }

            // 2. Reserve junctions
            if (data.Junctions != null)
            {
                foreach (var j in data.Junctions)
                {
                    if (j == null || j.Layer != 0) continue;
                    float r = 9.0f;
                    occ.AddRect(new Vector2(j.Position.x, j.Position.z), Vector2.right, r, Vector2.up, r);
                }
            }

            // 3. Reserve existing OSM buildings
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
                    float hx = (maxX - minX) * 0.5f + 0.8f;
                    float hz = (maxZ - minZ) * 0.5f + 0.8f;
                    occ.AddRect(c, Vector2.right, hx, Vector2.up, hz);
                }
            }

            return occ;
        }

        private struct EnvPolygonGuard
        {
            public float MinX, MaxX, MinZ, MaxZ;
            public Vector3[] Outer;
            public List<PolygonRing> Holes;
            public Vector3[] Centerline;
            public float HalfWidth;
        }

        private static List<EnvPolygonGuard> BuildEnvironmentPolygons(RoadNetworkData data)
        {
            var guards = new List<EnvPolygonGuard>();

            if (data.WaterBodies != null)
            {
                foreach (var wb in data.WaterBodies)
                {
                    if (wb == null) continue;
                    if (wb.IsArea && wb.OuterPolygonLocal != null && wb.OuterPolygonLocal.Length >= 3)
                    {
                        ComputePolyBounds(wb.OuterPolygonLocal, 3.0f, out float x0, out float x1, out float z0, out float z1);
                        guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Outer = wb.OuterPolygonLocal, Holes = wb.InnerHoles });
                    }
                    else if (!wb.IsArea && wb.CenterlineLocal != null && wb.CenterlineLocal.Length >= 2)
                    {
                        ComputePolyBounds(wb.CenterlineLocal, wb.Width * 0.5f + 3.0f, out float x0, out float x1, out float z0, out float z1);
                        guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Centerline = wb.CenterlineLocal, HalfWidth = wb.Width * 0.5f + 2.5f });
                    }
                }
            }

            if (data.LandAreas != null)
            {
                foreach (var area in data.LandAreas)
                {
                    if (area == null || area.Kind == LandAreaKind.RoadArea || area.OuterPolygonLocal == null || area.OuterPolygonLocal.Length < 3)
                        continue;
                    ComputePolyBounds(area.OuterPolygonLocal, 1.0f, out float x0, out float x1, out float z0, out float z1);
                    guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Outer = area.OuterPolygonLocal, Holes = area.InnerHoles });
                }
            }

            return guards;
        }

        private static bool IsLotInsideEnvironment(List<EnvPolygonGuard> guards, Vector2 facadeCenter, Vector2 tangent, Vector2 facadeDir, float width, float depth)
        {
            if (guards == null || guards.Count == 0) return false;

            float hw = width * 0.45f;
            Vector2 back = -facadeDir;
            Vector2 front = facadeCenter + back * 0.5f;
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
                        if (PointInPoly(pt, guard.Outer))
                        {
                            bool inHole = false;
                            if (guard.Holes != null)
                            {
                                foreach (var h in guard.Holes)
                                {
                                    if (h?.Points != null && PointInPoly(pt, h.Points)) { inHole = true; break; }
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
                            Vector2 ab = b - a;
                            float lSq = ab.sqrMagnitude;
                            float t = lSq > 1e-6f ? Mathf.Clamp01(Vector2.Dot(pt - a, ab) / lSq) : 0f;
                            if ((pt - (a + ab * t)).sqrMagnitude <= hwSq) return true;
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

        private static bool PointInPoly(Vector2 p, Vector3[] poly)
        {
            if (poly == null || poly.Length < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].z > p.y) != (poly[j].z > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].z) / ((poly[j].z - poly[i].z) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static void PlaceAlongSide(
            Vector3[] polyline,
            float facadeOffset,
            float sideSign,
            SpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            List<BuildingVariant> tubes,
            Transform parent,
            float baseElevationY,
            long seedBase)
        {
            var currentRow = new List<PlannedLot>();
            int rowIndex = 0;

            for (int s = 0; s < polyline.Length - 1; s++)
            {
                Vector3 a = polyline[s];
                Vector3 b = polyline[s + 1];
                a.y = 0f; b.y = 0f;
                float segLen = Vector3.Distance(a, b);
                if (segLen < DefaultLotWidth + 2.0f)
                {
                    FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                    continue;
                }

                Vector3 fwd = (b - a).normalized;
                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized;
                Vector3 outDir = right * sideSign;
                Vector3 facadeDir = -outDir;

                Vector2 tangent2D = new Vector2(fwd.x, fwd.z);
                Vector2 facade2D = new Vector2(facadeDir.x, facadeDir.z);

                // Skip 2.0m at each end of segment to keep corners clean
                float cursor = 2.0f + DefaultLotWidth * 0.5f;
                float endLimit = segLen - 2.0f - DefaultLotWidth * 0.5f;

                while (cursor <= endLimit)
                {
                    Vector3 roadPt = Vector3.Lerp(a, b, cursor / segLen);
                    Vector3 facadePt = roadPt + outDir * facadeOffset;
                    Vector2 f2 = new Vector2(facadePt.x, facadePt.z);

                    int lotHash = HashPos(facadePt.x, facadePt.z);
                    float chosenDepth = 9.0f + 3.0f * ((lotHash & 255) / 255f);

                    bool placed = false;
                    if (!occ.IsLotOccupied(f2, tangent2D, facade2D, DefaultLotWidth, chosenDepth) &&
                        !IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, DefaultLotWidth, chosenDepth))
                    {
                        placed = true;
                    }
                    else if (!occ.IsLotOccupied(f2, tangent2D, facade2D, DefaultLotWidth, MinLotDepth) &&
                             !IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, DefaultLotWidth, MinLotDepth))
                    {
                        chosenDepth = MinLotDepth;
                        placed = true;
                    }

                    if (placed)
                    {
                        Vector2 back2D = -facade2D;
                        occ.AddRect(
                            f2 + back2D * (chosenDepth * 0.5f),
                            tangent2D, DefaultLotWidth * 0.5f + 0.1f,
                            back2D, chosenDepth * 0.5f + 0.2f);

                        currentRow.Add(new PlannedLot
                        {
                            FacadePos = facadePt,
                            FacadeDir = facadeDir,
                            Depth = chosenDepth,
                            Center2D = f2,
                            Tangent2D = tangent2D,
                            Facade2D = facade2D,
                            Seed = lotHash
                        });
                    }
                    else
                    {
                        FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                    }

                    cursor += DefaultLotWidth;
                }

                // Flush between significantly angled segments
                if (s + 1 < polyline.Length - 1)
                {
                    Vector3 nextDir = (polyline[s + 2] - polyline[s + 1]).normalized;
                    if (Vector3.Dot(fwd, nextDir) < 0.94f)
                    {
                        FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                    }
                }
            }

            FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex);
        }

        private static void FlushRow(
            List<PlannedLot> row,
            List<BuildingVariant> tubes,
            Transform parent,
            float baseElevationY,
            int seed)
        {
            if (row.Count == 0) return;

            var pickerLots = new List<TubeHousePicker.Lot>(row.Count);
            for (int i = 0; i < row.Count; i++)
            {
                pickerLots.Add(new TubeHousePicker.Lot
                {
                    depth = row[i].Depth,
                    openLeft = (i == 0),
                    openRight = (i == row.Count - 1)
                });
            }

            var picks = TubeHousePicker.PickRow(tubes, pickerLots, true, true, seed);

            for (int i = 0; i < row.Count; i++)
            {
                var pick = picks[i];
                if (pick.variant == null) continue;

                var lot = row[i];
                var go = (GameObject)PrefabUtility.InstantiatePrefab(pick.variant.gameObject, parent);
                if (go == null) continue;

                go.name = $"TubeHouse_{pick.variant.variantId}_{i:D2}";
                Vector3 pos = new Vector3(lot.FacadePos.x, baseElevationY, lot.FacadePos.z);
                Quaternion rot = Quaternion.LookRotation(lot.FacadeDir, Vector3.up);
                go.transform.SetPositionAndRotation(pos, rot);
                go.transform.localScale = new Vector3(
                    DefaultLotWidth / Mathf.Max(pick.variant.frontage, 0.1f),
                    1.0f,
                    pick.depthScale);
            }

            row.Clear();
        }

        private static int HashPos(float x, float z)
        {
            return unchecked((int)Mathf.Round(x * 10f) * 73856093 ^ (int)Mathf.Round(z * 10f) * 19349663);
        }
    }
}
