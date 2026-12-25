using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Automatically subdivides empty roadside blocks along ground streets (including curved streets
    /// via continuous arc-length resampling and Service/LivingStreet alleys) into Hanoi tube-house lots,
    /// and optionally fills hollow interior residential blocks with rear courtyard houses.
    /// Strictly protects OSM buildings, roadways, intersections, water, parks, sports fields, and Campus zones.
    /// </summary>
    public class StreetLotInfillGenerator
    {
        public const float DefaultLotWidth = 4.0f;
        public const float MaxLotDepth = 12.0f;
        public const float MinLotDepth = 5.0f;
        public const float AlleyMinLotDepth = 4.5f;
        public const float AlleyMaxLotDepth = 8.0f;
        public const float PocketGreenMinDepth = 2.2f;
        private const float MaxProtectedAreaSqMeters = 250000.0f; // Ignore giant ward-scale polygons

        public bool EnableServiceAlleyInfill = true;
        public bool EnableInteriorBlockInfill = true;
        public List<Vector3> PocketGreenSpots { get; private set; } = new List<Vector3>();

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
        }

        private struct PlannedLot
        {
            public Vector3 FacadePos;
            public Vector3 FacadeDir;
            public float Depth;
            public float Width;
            public int Seed;
        }

        private struct EnvPolygonGuard
        {
            public float MinX, MaxX, MinZ, MaxZ;
            public Vector3[] Outer;
            public List<PolygonRing> Holes;
            public Vector3[] Centerline;
            public float HalfWidth;
        }

        private struct RoadAnchorSample
        {
            public Vector2 Pos;
            public Vector2 Dir;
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
            var majorOneways = CollectMajorOnewaySegments(data);
            PocketGreenSpots = new List<Vector3>();

            // Phase 1: Continuous arc-length resampled street frontage infill (major streets first, then service alleys)
            PlaceRoadsideInfillPass(data, hasSidewalks, alleysPass: false, occ, envBounds, majorOneways, tubes, infillRoot.transform, baseElevationY, PocketGreenSpots);
            if (EnableServiceAlleyInfill)
            {
                PlaceRoadsideInfillPass(data, hasSidewalks, alleysPass: true, occ, envBounds, majorOneways, tubes, infillRoot.transform, baseElevationY, PocketGreenSpots);
            }

            // Phase 2: Interior urban residential block infill (only for multi-street urban grids)
            if (EnableInteriorBlockInfill && data.Segments.Count >= 4)
            {
                GenerateInteriorBlockInfill(data, occ, envBounds, majorOneways, tubes, infillRoot.transform, baseElevationY);
            }

            return infillRoot;
        }

        private static List<CanonicalRoadSegment> CollectMajorOnewaySegments(RoadNetworkData data)
        {
            var list = new List<CanonicalRoadSegment>();
            if (data?.Segments == null) return list;
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                if (seg.Oneway == OnewayType.TwoWay) continue;
                if (seg.RoadClass == RoadClass.Motorway ||
                    seg.RoadClass == RoadClass.Trunk ||
                    seg.RoadClass == RoadClass.Primary ||
                    seg.RoadClass == RoadClass.Secondary)
                {
                    list.Add(seg);
                }
            }
            return list;
        }

        private static bool IsInsideDualCarriagewayMedian(
            Vector2 facadePt,
            Vector2 outDir2D,
            Vector2 tangent2D,
            long selfSegmentId,
            List<CanonicalRoadSegment> majorOneways)
        {
            if (majorOneways == null || majorOneways.Count < 2) return false;

            // Probe behind the lot along outDir (into the potential median between twin carriageways)
            float[] probeDists = { 6f, 14f, 24f };
            for (int p = 0; p < probeDists.Length; p++)
            {
                Vector2 probe = facadePt + outDir2D * probeDists[p];
                for (int s = 0; s < majorOneways.Count; s++)
                {
                    var other = majorOneways[s];
                    if (other.SegmentId == selfSegmentId) continue;

                    float otherHalfW = (other.TotalWidth > 0f ? other.TotalWidth * 0.5f : 5.0f) + 6.5f;
                    float threshSq = otherHalfW * otherHalfW;
                    var poly = other.Polyline;
                    for (int k = 0; k < poly.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(poly[k].x, poly[k].z);
                        Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                        Vector2 ab = b - a;
                        float lSq = ab.sqrMagnitude;
                        if (lSq < 0.25f) continue;

                        float t = Mathf.Clamp01(Vector2.Dot(probe - a, ab) / lSq);
                        if ((probe - (a + ab * t)).sqrMagnitude <= threshSq)
                        {
                            Vector2 otherDir = ab / Mathf.Sqrt(lSq);
                            if (Mathf.Abs(Vector2.Dot(tangent2D, otherDir)) > 0.65f)
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsPointBetweenDualCarriageways(Vector2 pt, List<CanonicalRoadSegment> majorOneways)
        {
            if (majorOneways == null || majorOneways.Count < 2) return false;

            int nearbyCount = 0;
            Vector2 firstDir = Vector2.zero;
            Vector2 firstSide = Vector2.zero;
            const float searchRadius = 26.0f;

            for (int s = 0; s < majorOneways.Count; s++)
            {
                var seg = majorOneways[s];
                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 5.0f) + searchRadius;
                float threshSq = halfW * halfW;
                var poly = seg.Polyline;

                for (int k = 0; k < poly.Length - 1; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    Vector2 ab = b - a;
                    float lSq = ab.sqrMagnitude;
                    if (lSq < 0.25f) continue;

                    float t = Mathf.Clamp01(Vector2.Dot(pt - a, ab) / lSq);
                    Vector2 closest = a + ab * t;
                    Vector2 offset = pt - closest;
                    if (offset.sqrMagnitude > threshSq) continue;

                    Vector2 dir = ab / Mathf.Sqrt(lSq);
                    if (nearbyCount == 0)
                    {
                        firstDir = dir;
                        firstSide = offset.normalized;
                        nearbyCount = 1;
                    }
                    else if (Mathf.Abs(Vector2.Dot(firstDir, dir)) > 0.65f && Vector2.Dot(firstSide, offset.normalized) < -0.25f)
                    {
                        // Point lies between two parallel major carriageways (opposite sides) -> highway median!
                        return true;
                    }
                    break;
                }
            }

            return false;
        }

        private static void PlaceRoadsideInfillPass(
            RoadNetworkData data,
            bool hasSidewalks,
            bool alleysPass,
            SpatialOccupancy occ,
            List<EnvPolygonGuard> envBounds,
            List<CanonicalRoadSegment> majorOneways,
            List<BuildingVariant> tubes,
            Transform parent,
            float baseElevationY,
            List<Vector3> pocketGreenSpots)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                bool isAlley = seg.RoadClass == RoadClass.Service || seg.RoadClass == RoadClass.LivingStreet;
                if (alleysPass)
                {
                    if (!isAlley) continue;
                }
                else
                {
                    if (!IsMainInfillRoadClass(seg.RoadClass)) continue;
                }

                float walkW = hasSidewalks ? SidewalkAndKerbGenerator.GetSidewalkWidth(seg.RoadClass) : 0f;
                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                float kerbOffset = (hasSidewalks && walkW > 0.05f) ? SidewalkAndKerbGenerator.KerbWidth : 0f;
                float edgePad = isAlley ? 0.25f : 0.12f;

                float minDepth = isAlley ? AlleyMinLotDepth : MinLotDepth;
                float maxDepth = isAlley ? AlleyMaxLotDepth : MaxLotDepth;
                float cornerMargin = isAlley ? 0.7f : 1.1f;
                bool checkMedian = seg.Oneway != OnewayType.TwoWay &&
                    (seg.RoadClass == RoadClass.Primary || seg.RoadClass == RoadClass.Trunk || seg.RoadClass == RoadClass.Motorway || seg.RoadClass == RoadClass.Secondary);

                // +1f uses Cross(fwd, up) = -X (left side); -1f uses -Cross(fwd, up) = +X (right side)
                PlaceAlongPolylineContinuous(
                    seg.Polyline, leftOff + kerbOffset + walkW + edgePad, +1f,
                    minDepth, maxDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, tubes, parent, baseElevationY, seg.SegmentId, pocketGreenSpots);

                PlaceAlongPolylineContinuous(
                    seg.Polyline, rightOff + kerbOffset + walkW + edgePad, -1f,
                    minDepth, maxDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, tubes, parent, baseElevationY, seg.SegmentId + 99991L, pocketGreenSpots);
            }
        }

        private static bool IsMainInfillRoadClass(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Trunk:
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

        private static SpatialOccupancy BuildInitialOccupancy(RoadNetworkData data, bool hasSidewalks)
        {
            var occ = new SpatialOccupancy();

            // 1. Reserve roadways + sidewalks
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkW = hasSidewalks ? SidewalkAndKerbGenerator.GetSidewalkWidth(seg.RoadClass) : 0f;
                float kerbW = walkW > 0.05f ? SidewalkAndKerbGenerator.KerbWidth : 0f;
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

            // 2. Reserve junctions with road-width-aware dynamic radius (prevents over-clearing narrow alley intersections)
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
                    float hx = (maxX - minX) * 0.5f + 0.6f;
                    float hz = (maxZ - minZ) * 0.5f + 0.6f;
                    occ.AddRect(c, Vector2.right, hx, Vector2.up, hz);
                }
            }

            return occ;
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

                    // Ignore overly huge administrative/district-level polygons so they never wipe out entire city blocks
                    if (ComputePolygonAreaXZ(area.OuterPolygonLocal) > MaxProtectedAreaSqMeters)
                        continue;

                    ComputePolyBounds(area.OuterPolygonLocal, 0.8f, out float x0, out float x1, out float z0, out float z1);
                    guards.Add(new EnvPolygonGuard { MinX = x0, MaxX = x1, MinZ = z0, MaxZ = z1, Outer = area.OuterPolygonLocal, Holes = area.InnerHoles });
                }
            }

            return guards;
        }

        private static float ComputePolygonAreaXZ(Vector3[] poly)
        {
            if (poly == null || poly.Length < 3) return 0f;
            double sum = 0.0;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                sum += (double)poly[j].x * poly[i].z - (double)poly[i].x * poly[j].z;
            }
            return (float)(Math.Abs(sum) * 0.5);
        }

        private static bool IsLotInsideEnvironment(List<EnvPolygonGuard> guards, Vector2 facadeCenter, Vector2 tangent, Vector2 facadeDir, float width, float depth)
        {
            if (guards == null || guards.Count == 0) return false;

            float hw = width * 0.5f + 0.25f;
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

        /// <summary>
        /// Walks continuously along the entire polyline arc-length so curved roads with closely spaced
        /// OSM nodes (&lt; 6m apart) still receive unbroken roadside building rows.
        /// </summary>
        private static void PlaceAlongPolylineContinuous(
            Vector3[] polyline,
            float facadeOffset,
            float sideSign,
            float minDepth,
            float maxDepth,
            float cornerMargin,
            bool checkDualCarriagewayMedian,
            long selfSegmentId,
            SpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            List<CanonicalRoadSegment> majorOneways,
            List<BuildingVariant> tubes,
            Transform parent,
            float baseElevationY,
            long seedBase,
            List<Vector3> pocketGreenSpots)
        {
            int n = polyline.Length;
            if (n < 2) return;

            float[] cumDist = new float[n];
            cumDist[0] = 0f;
            for (int i = 1; i < n; i++)
            {
                Vector2 a = new Vector2(polyline[i - 1].x, polyline[i - 1].z);
                Vector2 b = new Vector2(polyline[i].x, polyline[i].z);
                cumDist[i] = cumDist[i - 1] + Vector2.Distance(a, b);
            }

            float totalLen = cumDist[n - 1];
            float startCursor = cornerMargin + DefaultLotWidth * 0.5f;
            float endLimit = totalLen - cornerMargin - DefaultLotWidth * 0.5f;
            if (endLimit < startCursor) return;

            var currentRow = new List<PlannedLot>();
            int rowIndex = 0;
            Vector3 prevFwd = Vector3.zero;
            int segHint = 0;

            for (float cursor = startCursor; cursor <= endLimit; cursor += DefaultLotWidth)
            {
                while (segHint < n - 2 && cumDist[segHint + 1] < cursor)
                {
                    segHint++;
                }

                float segStart = cumDist[segHint];
                float segEnd = cumDist[segHint + 1];
                float segLen = Mathf.Max(1e-4f, segEnd - segStart);
                float t = Mathf.Clamp01((cursor - segStart) / segLen);

                Vector3 a = polyline[segHint];
                Vector3 b = polyline[segHint + 1];
                a.y = 0f; b.y = 0f;

                Vector3 roadPt = Vector3.Lerp(a, b, t);
                Vector3 fwd = (b - a);
                if (fwd.sqrMagnitude < 1e-6f) continue;
                fwd.Normalize();

                if (prevFwd.sqrMagnitude > 0.5f && Vector3.Dot(prevFwd, fwd) < 0.90f)
                {
                    FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                }
                prevFwd = fwd;

                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized;
                Vector3 outDir = right * sideSign;
                Vector3 facadeDir = -outDir;

                Vector2 tangent2D = new Vector2(fwd.x, fwd.z);
                Vector2 facade2D = new Vector2(facadeDir.x, facadeDir.z);
                Vector2 out2D = new Vector2(outDir.x, outDir.z);
                Vector3 facadePt = roadPt + outDir * facadeOffset;
                Vector2 f2 = new Vector2(facadePt.x, facadePt.z);

                if (checkDualCarriagewayMedian && IsInsideDualCarriagewayMedian(f2, out2D, tangent2D, selfSegmentId, majorOneways))
                {
                    FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                    continue;
                }

                int lotHash = HashPos(facadePt.x, facadePt.z);
                float chosenDepth = minDepth + (maxDepth - minDepth) * ((lotHash & 255) / 255f);

                // Adaptive depth fallback so shallow urban roadside strips (5.0-7.5m) fill cleanly with narrow Hanoi shophouses
                float[] candidateDepths = { chosenDepth, 7.5f, 6.2f, minDepth };
                bool placed = false;
                for (int dIdx = 0; dIdx < candidateDepths.Length; dIdx++)
                {
                    float tryDepth = candidateDepths[dIdx];
                    if (tryDepth < minDepth - 0.01f || tryDepth > maxDepth + 0.01f) continue;
                    if (!occ.IsLotOccupied(f2, tangent2D, facade2D, DefaultLotWidth, tryDepth) &&
                        !IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, DefaultLotWidth, tryDepth))
                    {
                        chosenDepth = tryDepth;
                        placed = true;
                        break;
                    }
                }

                if (placed)
                {
                    Vector2 back2D = -facade2D;
                    occ.AddRect(
                        f2 + back2D * (chosenDepth * 0.5f),
                        tangent2D, DefaultLotWidth * 0.5f + 0.08f,
                        back2D, chosenDepth * 0.5f + 0.15f);

                    currentRow.Add(new PlannedLot
                    {
                        FacadePos = facadePt,
                        FacadeDir = facadeDir,
                        Depth = chosenDepth,
                        Width = DefaultLotWidth,
                        Seed = lotHash
                    });
                }
                else
                {
                    // Record ultra-shallow empty roadside pockets (2.2-4.5m) for urban pocket trees/greenery instead of distorting a house
                    if (pocketGreenSpots != null &&
                        !occ.IsLotOccupied(f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth) &&
                        !IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth))
                    {
                        Vector2 back2D = -facade2D;
                        Vector2 spot = f2 + back2D * (PocketGreenMinDepth * 0.65f);
                        occ.AddRect(spot, tangent2D, 1.5f, back2D, 1.3f);
                        pocketGreenSpots.Add(new Vector3(spot.x, 0f, spot.y));
                    }
                    FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex++);
                }
            }

            FlushRow(currentRow, tubes, parent, baseElevationY, unchecked((int)seedBase) + rowIndex);
        }

        /// <summary>
        /// Phase 2: Fills hollow interior urban residential blocks behind street-front houses with compact
        /// rear-courtyard tube houses oriented toward the nearest urban street.
        /// </summary>
        private static void GenerateInteriorBlockInfill(
            RoadNetworkData data,
            SpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            List<CanonicalRoadSegment> majorOneways,
            List<BuildingVariant> tubes,
            Transform parent,
            float baseElevationY)
        {
            var anchors = new List<RoadAnchorSample>(512);
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                if (!IsMainInfillRoadClass(seg.RoadClass) && seg.RoadClass != RoadClass.Service && seg.RoadClass != RoadClass.LivingStreet)
                    continue;

                for (int i = 0; i < seg.Polyline.Length - 1; i++)
                {
                    Vector2 a = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    Vector2 b = new Vector2(seg.Polyline[i + 1].x, seg.Polyline[i + 1].z);
                    Vector2 d = b - a;
                    if (d.sqrMagnitude < 1.0f) continue;
                    anchors.Add(new RoadAnchorSample { Pos = (a + b) * 0.5f, Dir = d.normalized });
                }
            }

            if (anchors.Count == 0) return;

            float radius = (data.Metadata != null && data.Metadata.RadiusMeters > 50f) ? data.Metadata.RadiusMeters : 350f;
            float bound = radius * 0.98f;
            float maxDistToRoadSq = 55.0f * 55.0f;
            const float cellStep = 9.0f;
            const float interiorWidth = 4.4f;
            const float interiorDepth = 6.8f;

            // Prefer 2-4 floor mid-rise tube houses for interior courtyard infill
            var midTubes = tubes.Where(t => t.floors <= 4).ToList();
            if (midTubes.Count == 0) midTubes = tubes;

            GameObject interiorGroup = null;

            int placedCount = 0;
            const int maxInteriorHouses = 700;

            for (float z = -bound; z <= bound && placedCount < maxInteriorHouses; z += cellStep)
            {
                for (float x = -bound; x <= bound && placedCount < maxInteriorHouses; x += cellStep)
                {
                    if (x * x + z * z > bound * bound) continue;

                    int hash = HashPos(x, z);
                    // Leave ~10% organic small courtyard gaps for breathing room / trees
                    if ((Mathf.Abs(hash) % 100) < 10) continue;

                    float jx = x + (((hash >> 4) & 31) / 31f - 0.5f) * 2.4f;
                    float jz = z + (((hash >> 9) & 31) / 31f - 0.5f) * 2.4f;
                    Vector2 pt = new Vector2(jx, jz);

                    if (occ.IsPointOccupied(pt)) continue;
                    if (IsPointBetweenDualCarriageways(pt, majorOneways)) continue;

                    // Find nearest street anchor to align orientation and verify urban proximity
                    float bestDistSq = float.MaxValue;
                    Vector2 bestDir = Vector2.right;
                    Vector2 bestToRoad = Vector2.up;
                    for (int a = 0; a < anchors.Count; a++)
                    {
                        Vector2 diff = anchors[a].Pos - pt;
                        float dSq = diff.sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestDir = anchors[a].Dir;
                            bestToRoad = diff;
                        }
                    }

                    if (bestDistSq > maxDistToRoadSq || bestDistSq < 49f) continue;

                    Vector2 right = new Vector2(bestDir.y, -bestDir.x);
                    Vector2 facadeDir = Vector2.Dot(right, bestToRoad) >= 0f ? right : -right;
                    Vector2 tangent = new Vector2(-facadeDir.y, facadeDir.x);
                    Vector2 facadeCenter = pt + facadeDir * (interiorDepth * 0.5f);

                    if (occ.IsLotOccupied(facadeCenter, tangent, facadeDir, interiorWidth, interiorDepth)) continue;
                    if (IsLotInsideEnvironment(envGuards, facadeCenter, tangent, facadeDir, interiorWidth, interiorDepth)) continue;

                    occ.AddRect(pt, tangent, interiorWidth * 0.5f + 0.4f, facadeDir, interiorDepth * 0.5f + 0.4f);

                    if (interiorGroup == null)
                    {
                        interiorGroup = new GameObject("InteriorBlockBuildings");
                        interiorGroup.transform.SetParent(parent, false);
                    }

                    var singleRow = new List<PlannedLot>(1)
                    {
                        new PlannedLot
                        {
                            FacadePos = new Vector3(facadeCenter.x, 0f, facadeCenter.y),
                            FacadeDir = new Vector3(facadeDir.x, 0f, facadeDir.y),
                            Depth = interiorDepth,
                            Width = interiorWidth,
                            Seed = hash
                        }
                    };

                    FlushRow(singleRow, midTubes, interiorGroup.transform, baseElevationY, hash);
                    placedCount++;
                }
            }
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
                float targetW = lot.Width > 0.1f ? lot.Width : DefaultLotWidth;
                float desiredDepthScale = lot.Depth / Mathf.Max(pick.variant.depth, 0.1f);
                float depthScale = Mathf.Clamp(Mathf.Min(pick.depthScale, desiredDepthScale), 0.52f, 1.15f);
                go.transform.localScale = new Vector3(
                    targetW / Mathf.Max(pick.variant.frontage, 0.1f),
                    1.0f,
                    depthScale);
            }

            row.Clear();
        }

        private static int HashPos(float x, float z)
        {
            return unchecked((int)Mathf.Round(x * 10f) * 73856093 ^ (int)Mathf.Round(z * 10f) * 19349663);
        }
    }
}
