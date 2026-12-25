using System;
using System.Collections.Generic;
using UnityEngine;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Generates 3D raised sidewalks (y = 0.22m) and bevelled granite kerbs along ground-level
    /// road segments (Layer == 0), trimmed clear of intersections and crossing roadways.
    /// </summary>
    public class SidewalkAndKerbGenerator
    {
        public const float KerbHeight = 0.22f;
        public const float KerbWidth = 0.27f;
        public const float KerbSlopeRun = 0.08f; // bevelled ~70 deg curb face
        public const float SampleSpacing = 1.0f;
        public const float MinSidewalkWidth = 0.25f;

        public bool GenerateColliders = true;

        // Profile cross-section points (offset from road edge outward, y height)
        private static readonly Vector2[] KerbProfile =
        {
            new Vector2(0.00f, 0.00f),
            new Vector2(KerbSlopeRun, KerbHeight),
            new Vector2(KerbWidth, KerbHeight),
        };

        public struct ObstacleFootprint
        {
            public Vector2 Min;
            public Vector2 Max;
            public Vector2[] PolyXZ; // Optional exact polygon; falls back to AABB when null
        }

        public GameObject Generate(RoadNetworkData data, Transform parent, List<ObstacleFootprint> extraObstacles = null)
        {
            if (data == null || data.Segments == null || data.Segments.Count == 0 || parent == null)
                return null;

            var swParent = new GameObject("Sidewalks");
            swParent.transform.SetParent(parent, false);

            var kerbVerts = new List<Vector3>();
            var kerbNorms = new List<Vector3>();
            var kerbUvs = new List<Vector2>();
            var kerbTris = new List<int>();

            var walkVerts = new List<Vector3>();
            var walkNorms = new List<Vector3>();
            var walkUvs = new List<Vector2>();
            var walkTris = new List<int>();

            // Build building obstacle list (OSM footprints + optional existing scene infill buildings)
            var obstacles = BuildBuildingObstacles(data, extraObstacles);

            // Collect ground-level vehicular road segments once for exact intersection & width clamping
            var vehicularRoads = CollectVehicularRoads(data);

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                float walkWidth = GetSidewalkWidth(seg.RoadClass);
                if (walkWidth <= 0.1f) continue;

                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;

                var pts = ResamplePolyline(seg.Polyline, SampleSpacing);
                if (pts.Count < 2) continue;

                // Left side (+rightNormal where rightNormal = Cross(fwd, up) = -X)
                EmitSidewalkRuns(
                    pts, seg, leftOff, walkWidth, +1f, data, vehicularRoads, obstacles,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    walkVerts, walkNorms, walkUvs, walkTris);

                // Right side (-rightNormal = +X true right)
                EmitSidewalkRuns(
                    pts, seg, rightOff, walkWidth, -1f, data, vehicularRoads, obstacles,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    walkVerts, walkNorms, walkUvs, walkTris);
            }

            if (kerbTris.Count > 0)
            {
                CreateMeshObject(
                    "Street_Kerbs",
                    swParent.transform,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris,
                    HanoiMaterialManager.GetKerbMaterial(),
                    GenerateColliders);
            }

            if (walkTris.Count > 0)
            {
                CreateMeshObject(
                    "Street_Sidewalks",
                    swParent.transform,
                    walkVerts, walkNorms, walkUvs, walkTris,
                    HanoiMaterialManager.GetSidewalkMaterial(),
                    GenerateColliders);
            }

            return swParent;
        }

        public static float GetSidewalkWidth(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return 2.5f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 1.8f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return 1.5f;
                default:
                    return 0f; // Motorway, Pedestrian, Track, Footway, Cycleway have no raised road kerb
            }
        }

        private struct VehicularRoadRef
        {
            public long SegmentId;
            public float HalfWidth;
            public Vector2 Min;
            public Vector2 Max;
            public Vector3[] Polyline;
        }

        private static List<VehicularRoadRef> CollectVehicularRoads(RoadNetworkData data)
        {
            var list = new List<VehicularRoadRef>();
            if (data.Segments == null) return list;

            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (seg.RoadClass == RoadClass.Footway ||
                    seg.RoadClass == RoadClass.Cycleway ||
                    seg.RoadClass == RoadClass.Pedestrian ||
                    seg.RoadClass == RoadClass.Track ||
                    seg.RoadClass == RoadClass.Other)
                    continue;

                float hw = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                for (int i = 0; i < seg.Polyline.Length; i++)
                {
                    Vector2 p = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }
                float pad = hw + 3.5f;
                list.Add(new VehicularRoadRef
                {
                    SegmentId = seg.SegmentId,
                    HalfWidth = hw,
                    Min = min - new Vector2(pad, pad),
                    Max = max + new Vector2(pad, pad),
                    Polyline = seg.Polyline
                });
            }
            return list;
        }

        private static List<ObstacleFootprint> BuildBuildingObstacles(RoadNetworkData data, List<ObstacleFootprint> extraObstacles)
        {
            var list = new List<ObstacleFootprint>();
            if (data.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;
                    var poly = new Vector2[b.FootprintLocal.Length];
                    Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 max = new Vector2(float.MinValue, float.MinValue);
                    for (int i = 0; i < b.FootprintLocal.Length; i++)
                    {
                        Vector2 p = new Vector2(b.FootprintLocal[i].x, b.FootprintLocal[i].z);
                        poly[i] = p;
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                    list.Add(new ObstacleFootprint { Min = min, Max = max, PolyXZ = poly });
                }
            }
            if (extraObstacles != null && extraObstacles.Count > 0)
            {
                list.AddRange(extraObstacles);
            }
            return list;
        }

        private static void EmitSidewalkRuns(
            List<Vector3> pts,
            CanonicalRoadSegment selfSeg,
            float roadEdgeOffset,
            float targetWalkWidth,
            float sideSign,
            RoadNetworkData data,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris)
        {
            int n = pts.Count;
            var edgePts = new Vector3[n];
            var outDirs = new Vector3[n];
            var widths = new float[n];
            var valid = new bool[n];

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = (pts[1] - pts[0]).normalized;
                else if (i == n - 1) fwd = (pts[i] - pts[i - 1]).normalized;
                else fwd = ((pts[i] - pts[i - 1]).normalized + (pts[i + 1] - pts[i]).normalized).normalized;

                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;

                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized;
                Vector3 outDir = right * sideSign;
                Vector3 kerbBase = pts[i] + outDir * roadEdgeOffset;
                kerbBase.y = 0f;

                edgePts[i] = kerbBase;
                outDirs[i] = outDir;

                Vector2 out2 = new Vector2(outDir.x, outDir.z).normalized;
                Vector2 kerb2 = new Vector2(kerbBase.x, kerbBase.z);
                Vector2 probeEdge = kerb2 + out2 * (KerbWidth + 0.12f);

                // Cut cleanly where any other ground-level vehicular carriageway crosses the kerb edge or inside water
                bool blocked = IsPointOnVehicularRef(probeEdge, selfSeg.SegmentId, vehicularRoads, 0.12f)
                            || IsPointInsideWater(probeEdge, data);
                if (blocked)
                {
                    valid[i] = false;
                    continue;
                }

                // Auto-scale sidewalk width back cleanly when approaching buildings or another vehicular road
                Vector2 rayOrigin = kerb2 + out2 * KerbWidth;
                float available = targetWalkWidth;

                float roadAvail = ComputeMaxClearanceToVehicularRoads(rayOrigin, out2, available, selfSeg.SegmentId, vehicularRoads, 0.15f);
                if (roadAvail < available) available = roadAvail;

                float bldAvail = ComputeMaxClearanceToObstacles(rayOrigin, out2, available, obstacles, 0.05f);
                if (bldAvail < available) available = bldAvail;

                if (available < MinSidewalkWidth)
                {
                    valid[i] = false;
                }
                else
                {
                    widths[i] = available;
                    valid[i] = true;
                }
            }

            // Split valid contiguous runs
            int idx = 0;
            while (idx < n)
            {
                while (idx < n && !valid[idx]) idx++;
                if (idx >= n) break;
                int start = idx;
                while (idx < n && valid[idx]) idx++;
                int end = idx - 1;

                if (end - start >= 2)
                {
                    SweepRun(
                        edgePts, outDirs, widths, start, end, sideSign,
                        kerbVerts, kerbNorms, kerbUvs, kerbTris,
                        walkVerts, walkNorms, walkUvs, walkTris);
                }
            }
        }

        private static bool IsPointOnVehicularRef(Vector2 p, long selfSegId, List<VehicularRoadRef> roads, float margin)
        {
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.SegmentId == selfSegId) continue;
                if (p.x < road.Min.x || p.x > road.Max.x || p.y < road.Min.y || p.y > road.Max.y) continue;

                float clearance = road.HalfWidth + margin;
                float clearanceSq = clearance * clearance;
                var poly = road.Polyline;
                for (int k = 0; k < poly.Length - 1; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    if (DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        private static float ComputeMaxClearanceToVehicularRoads(
            Vector2 origin, Vector2 dir, float maxDist, long selfSegId, List<VehicularRoadRef> roads, float margin)
        {
            // Fast coarse-to-fine march (4 steps) to clamp sidewalk outer edge before neighboring road asphalt
            Vector2 tip = origin + dir * maxDist;
            if (!IsPointOnVehicularRef(tip, selfSegId, roads, margin) &&
                !IsPointOnVehicularRef(origin + dir * (maxDist * 0.5f), selfSegId, roads, margin))
            {
                return maxDist;
            }

            float lo = 0f;
            float hi = maxDist;
            for (int it = 0; it < 6; it++)
            {
                float mid = (lo + hi) * 0.5f;
                if (IsPointOnVehicularRef(origin + dir * mid, selfSegId, roads, margin))
                    hi = mid;
                else
                    lo = mid;
            }
            return lo;
        }

        private static float ComputeMaxClearanceToObstacles(
            Vector2 origin, Vector2 dir, float maxDist, List<ObstacleFootprint> obstacles, float wallPad)
        {
            float best = maxDist;
            float rayMinX = Mathf.Min(origin.x, origin.x + dir.x * maxDist) - 0.5f;
            float rayMaxX = Mathf.Max(origin.x, origin.x + dir.x * maxDist) + 0.5f;
            float rayMinY = Mathf.Min(origin.y, origin.y + dir.y * maxDist) - 0.5f;
            float rayMaxY = Mathf.Max(origin.y, origin.y + dir.y * maxDist) + 0.5f;

            for (int o = 0; o < obstacles.Count; o++)
            {
                var ob = obstacles[o];
                if (ob.Max.x < rayMinX || ob.Min.x > rayMaxX || ob.Max.y < rayMinY || ob.Min.y > rayMaxY)
                    continue;

                if (ob.PolyXZ != null && ob.PolyXZ.Length >= 3)
                {
                    if (IsPointInPolygon2D(origin, ob.PolyXZ))
                        return 0f;

                    int m = ob.PolyXZ.Length;
                    for (int i = 0, j = m - 1; i < m; j = i++)
                    {
                        if (RaySegmentIntersect2D(origin, dir, ob.PolyXZ[j], ob.PolyXZ[i], out float t))
                        {
                            float clamped = t - wallPad;
                            if (clamped < best) best = clamped;
                        }
                    }
                }
                else
                {
                    if (origin.x >= ob.Min.x && origin.x <= ob.Max.x && origin.y >= ob.Min.y && origin.y <= ob.Max.y)
                        return 0f;

                    Vector2 c0 = ob.Min;
                    Vector2 c1 = new Vector2(ob.Max.x, ob.Min.y);
                    Vector2 c2 = ob.Max;
                    Vector2 c3 = new Vector2(ob.Min.x, ob.Max.y);
                    if (RaySegmentIntersect2D(origin, dir, c0, c1, out float t0)) best = Mathf.Min(best, t0 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c1, c2, out float t1)) best = Mathf.Min(best, t1 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c2, c3, out float t2)) best = Mathf.Min(best, t2 - wallPad);
                    if (RaySegmentIntersect2D(origin, dir, c3, c0, out float t3)) best = Mathf.Min(best, t3 - wallPad);
                }

                if (best <= 0f) return 0f;
            }

            return Mathf.Max(0f, best);
        }

        private static bool RaySegmentIntersect2D(Vector2 origin, Vector2 dir, Vector2 a, Vector2 b, out float t)
        {
            t = float.MaxValue;
            Vector2 s = b - a;
            float denom = dir.x * s.y - dir.y * s.x;
            if (Mathf.Abs(denom) < 1e-6f) return false;
            Vector2 diff = a - origin;
            float rayT = (diff.x * s.y - diff.y * s.x) / denom;
            float segU = (diff.x * dir.y - diff.y * dir.x) / denom;
            if (rayT >= 0f && segU >= 0f && segU <= 1f)
            {
                t = rayT;
                return true;
            }
            return false;
        }

        private static bool IsPointInPolygon2D(Vector2 p, Vector2[] poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].y > p.y) != (poly[j].y > p.y)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / ((poly[j].y - poly[i].y) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        // Raw OSM footways may sit entirely within a widened, generated carriageway.
        // Leave crossings and partly exposed paths alone; only reject fully covered runs.
        internal static bool IsCoveredFootway(CanonicalRoadSegment path, RoadNetworkData data)
        {
            if (path.RoadClass != RoadClass.Footway || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2)
                return false;

            foreach (Vector3 point in ResamplePolyline(path.Polyline, 2f))
            {
                if (!IsPointOnOtherRoad(new Vector2(point.x, point.z), path.SegmentId, data, wideRoadsOnly: true))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Splits a ground-level non-vehicular path (Footway / Cycleway) into contiguous runs
        /// that stay strictly clear of every vehicular road carriageway (including narrow Service
        /// alleys and Residential streets) so pavement ribbons never bridge across T-junction mouths.
        /// </summary>
        public static List<List<Vector3>> ClipNonVehicularRuns(
            CanonicalRoadSegment path,
            RoadNetworkData data,
            float spacing = 1.0f,
            float margin = 0.2f)
        {
            var runs = new List<List<Vector3>>();
            if (path == null || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2 || data?.Segments == null)
                return runs;

            var pts = ResamplePolyline(path.Polyline, Mathf.Max(0.5f, spacing));
            int n = pts.Count;
            if (n < 2) return runs;

            float halfW = (path.TotalWidth > 0f ? path.TotalWidth : 2.0f) * 0.5f;
            var insideVehicular = new bool[n];

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = (pts[1] - pts[0]).normalized;
                else if (i == n - 1) fwd = (pts[i] - pts[i - 1]).normalized;
                else fwd = ((pts[i] - pts[i - 1]).normalized + (pts[i + 1] - pts[i]).normalized).normalized;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;

                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                Vector2 pCenter = new Vector2(pts[i].x, pts[i].z);
                Vector2 pLeft = new Vector2(pts[i].x - right.x * halfW, pts[i].z - right.z * halfW);
                Vector2 pRight = new Vector2(pts[i].x + right.x * halfW, pts[i].z + right.z * halfW);

                insideVehicular[i] =
                    IsPointOnVehicularRoad(pCenter, path.SegmentId, data, margin) ||
                    IsPointOnVehicularRoad(pLeft, path.SegmentId, data, margin) ||
                    IsPointOnVehicularRoad(pRight, path.SegmentId, data, margin);
            }

            int idx = 0;
            while (idx < n)
            {
                while (idx < n && insideVehicular[idx]) idx++;
                if (idx >= n) break;
                int start = idx;
                while (idx < n && !insideVehicular[idx]) idx++;
                int end = idx - 1;

                if (end - start >= 1)
                {
                    var run = new List<Vector3>(end - start + 1);
                    for (int k = start; k <= end; k++) run.Add(pts[k]);
                    runs.Add(run);
                }
            }

            return runs;
        }

        private static bool IsPointOnVehicularRoad(Vector2 p, long selfSegId, RoadNetworkData data, float margin)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.SegmentId == selfSegId || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                if (seg.RoadClass == RoadClass.Footway ||
                    seg.RoadClass == RoadClass.Cycleway ||
                    seg.RoadClass == RoadClass.Pedestrian ||
                    seg.RoadClass == RoadClass.Track ||
                    seg.RoadClass == RoadClass.Other)
                    continue;

                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + margin;
                float clearanceSq = clearance * clearance;

                for (int k = 0; k < seg.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                    if (DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        private static bool IsPointOnOtherRoad(Vector2 p, long selfSegId, RoadNetworkData data, bool wideRoadsOnly = false)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.SegmentId == selfSegId || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                if (wideRoadsOnly && (seg.TotalWidth < 10f || seg.RoadClass > RoadClass.Tertiary)) continue;
                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + (wideRoadsOnly ? 0f : 0.3f);
                float clearanceSq = clearance * clearance;

                for (int k = 0; k < seg.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                    if (DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        private static float DistSqPointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + t * ab;
            return (p - proj).sqrMagnitude;
        }

        private static bool IsPointInsideWater(Vector2 p, RoadNetworkData data)
        {
            if (data.WaterBodies == null || data.WaterBodies.Count == 0) return false;
            foreach (var wb in data.WaterBodies)
            {
                if (wb == null) continue;
                if (wb.IsArea && wb.OuterPolygonLocal != null && IsPointInPolygonXZ(p, wb.OuterPolygonLocal))
                {
                    bool onIsland = false;
                    if (wb.InnerHoles != null)
                    {
                        foreach (var hole in wb.InnerHoles)
                        {
                            if (hole?.Points != null && IsPointInPolygonXZ(p, hole.Points))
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
                    float hwSq = (wb.Width * 0.5f + 0.5f) * (wb.Width * 0.5f + 0.5f);
                    for (int i = 0; i < wb.CenterlineLocal.Length - 1; i++)
                    {
                        Vector2 a = new Vector2(wb.CenterlineLocal[i].x, wb.CenterlineLocal[i].z);
                        Vector2 b = new Vector2(wb.CenterlineLocal[i + 1].x, wb.CenterlineLocal[i + 1].z);
                        if (DistSqPointToSegment(p, a, b) < hwSq) return true;
                    }
                }
            }
            return false;
        }

        private static bool IsPointInPolygonXZ(Vector2 p, Vector3[] poly)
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

        private static void SweepRun(
            Vector3[] edgePts,
            Vector3[] outDirs,
            float[] walkWidths,
            int start,
            int end,
            float sideSign,
            List<Vector3> kerbVerts, List<Vector3> kerbNorms, List<Vector2> kerbUvs, List<int> kerbTris,
            List<Vector3> walkVerts, List<Vector3> walkNorms, List<Vector2> walkUvs, List<int> walkTris)
        {
            // Flip winding if running along the left side (sideSign > 0) so outward normals always face up/outward
            bool flip = sideSign > 0f;

            // 1. Sweep Kerb (2 segments of KerbProfile)
            float kerbArc01 = Vector2.Distance(KerbProfile[0], KerbProfile[1]) / 0.5f;
            float kerbArc12 = Vector2.Distance(KerbProfile[1], KerbProfile[2]) / 0.5f;
            float dist = 0f;

            for (int i = start; i < end; i++)
            {
                Vector3 p0 = edgePts[i];
                Vector3 p1 = edgePts[i + 1];
                Vector3 d0 = outDirs[i];
                Vector3 d1 = outDirs[i + 1];
                float w0 = walkWidths[i];
                float w1 = walkWidths[i + 1];
                float segLen = Vector3.Distance(p0, p1);
                if (segLen < 0.05f) continue;

                float u0 = dist / 2.0f;
                float u1 = (dist + segLen) / 2.0f;
                dist += segLen;

                // Slope face (0 -> 1)
                AddProfileQuad(
                    p0 + d0 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[0].x + Vector3.up * KerbProfile[0].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    u0, u1, 0f, kerbArc01, flip,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // Top face (1 -> 2)
                AddProfileQuad(
                    p0 + d0 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p0 + d0 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    p1 + d1 * KerbProfile[1].x + Vector3.up * KerbProfile[1].y,
                    p1 + d1 * KerbProfile[2].x + Vector3.up * KerbProfile[2].y,
                    u0, u1, kerbArc01, kerbArc01 + kerbArc12, flip,
                    kerbVerts, kerbNorms, kerbUvs, kerbTris);

                // 2. Sidewalk Top (KerbWidth .. KerbWidth + effective per-sample width at KerbHeight)
                Vector3 w0In = p0 + d0 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w0Out = p0 + d0 * (KerbWidth + w0) + Vector3.up * KerbHeight;
                Vector3 w1In = p1 + d1 * KerbWidth + Vector3.up * KerbHeight;
                Vector3 w1Out = p1 + d1 * (KerbWidth + w1) + Vector3.up * KerbHeight;

                AddWorldUvQuad(w0In, w0Out, w1In, w1Out, flip, walkVerts, walkNorms, walkUvs, walkTris);

                // 3. Outer Skirt (down from KerbHeight to y = 0)
                Vector3 s0Bot = p0 + d0 * (KerbWidth + w0);
                Vector3 s1Bot = p1 + d1 * (KerbWidth + w1);
                AddWorldUvQuad(w0Out, s0Bot, w1Out, s1Bot, flip, walkVerts, walkNorms, walkUvs, walkTris);
            }
        }

        private static void AddProfileQuad(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1,
            float u0, float u1, float v0, float v1, bool flip,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = verts.Count;
            verts.Add(a0); verts.Add(a1); verts.Add(b0); verts.Add(b1);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            uvs.Add(new Vector2(u0, v0));
            uvs.Add(new Vector2(u0, v1));
            uvs.Add(new Vector2(u1, v0));
            uvs.Add(new Vector2(u1, v1));

            if (flip)
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
            }
            else
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        private static void AddWorldUvQuad(
            Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, bool flip,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Vector3 n = flip
                ? Vector3.Cross(a1 - a0, b0 - a0).normalized
                : Vector3.Cross(b0 - a0, a1 - a0).normalized;

            int baseIdx = verts.Count;
            verts.Add(a0); verts.Add(a1); verts.Add(b0); verts.Add(b1);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);

            // Use world-space planar meters for clean non-distorted sidewalk tile UV
            uvs.Add(new Vector2(a0.x + a0.y, a0.z));
            uvs.Add(new Vector2(a1.x + a1.y, a1.z));
            uvs.Add(new Vector2(b0.x + b0.y, b0.z));
            uvs.Add(new Vector2(b1.x + b1.y, b1.z));

            if (flip)
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
            }
            else
            {
                tris.Add(baseIdx + 0); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 1); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        private static void CreateMeshObject(
            string name,
            Transform parent,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
            Material mat,
            bool addCollider)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var mesh = new Mesh
            {
                name = $"{name}_Mesh",
                indexFormat = verts.Count > 65000
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;

            if (addCollider)
            {
                var col = go.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }
        }

        private static List<Vector3> ResamplePolyline(Vector3[] polyline, float spacing)
        {
            var result = new List<Vector3>();
            if (polyline == null || polyline.Length == 0) return result;

            result.Add(polyline[0]);
            float acc = 0f;
            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 p0 = polyline[i - 1];
                Vector3 p1 = polyline[i];
                float len = Vector3.Distance(p0, p1);
                if (len < 0.01f) continue;

                while (acc + len >= spacing)
                {
                    float remain = spacing - acc;
                    Vector3 pt = Vector3.Lerp(p0, p1, remain / len);
                    result.Add(pt);
                    p0 = pt;
                    len = Vector3.Distance(p0, p1);
                    acc = 0f;
                }
                acc += len;
            }
            if (Vector3.Distance(result[result.Count - 1], polyline[polyline.Length - 1]) > 0.25f)
            {
                result.Add(polyline[polyline.Length - 1]);
            }
            return result;
        }
    }
}
