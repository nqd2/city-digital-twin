using System.Collections.Generic;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    /// <summary>
    /// Pure C# sidewalk run collection, obstacle/road clearance clamping, and non-vehicular path clipping.
    /// </summary>
    internal static class SidewalkLayoutSolver
    {
        internal static List<VehicularRoadRef> CollectVehicularRoads(RoadNetworkData data, RoadWidthTaperSolver taperSolver)
        {
            var list = new List<VehicularRoadRef>();
            if (data?.Segments == null) return list;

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
                var cum = new float[seg.Polyline.Length];
                cum[0] = 0f;
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                for (int i = 0; i < seg.Polyline.Length; i++)
                {
                    Vector2 p = new Vector2(seg.Polyline[i].x, seg.Polyline[i].z);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                    if (i > 0)
                    {
                        Vector2 prev = new Vector2(seg.Polyline[i - 1].x, seg.Polyline[i - 1].z);
                        cum[i] = cum[i - 1] + Vector2.Distance(prev, p);
                    }
                }
                float pad = hw + 3.5f;
                list.Add(new VehicularRoadRef
                {
                    SegmentId = seg.SegmentId,
                    HalfWidth = hw,
                    TotalLength = cum[cum.Length - 1],
                    CumDist = cum,
                    TaperSolver = (taperSolver != null && taperSolver.HasTaper(seg.SegmentId)) ? taperSolver : null,
                    Min = min - new Vector2(pad, pad),
                    Max = max + new Vector2(pad, pad),
                    Polyline = seg.Polyline
                });
            }
            return list;
        }

        internal static List<ObstacleFootprint> BuildBuildingObstacles(RoadNetworkData data, IList<ObstacleFootprint> extraObstacles)
        {
            var list = new List<ObstacleFootprint>();
            if (data?.Buildings != null)
            {
                foreach (var b in data.Buildings)
                {
                    if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;
                    // Elevated structures (e.g. metro stations with min_height >= 2.5m) clear pedestrian headroom.
                    if (b.MinHeight >= 2.5f) continue;

                    Vector3[] footprint = BuildingRoadClearanceClipper.ClipAgainstRoads(b, b.FootprintLocal, data.Segments, out _);
                    var poly = new Vector2[footprint.Length];
                    Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 max = new Vector2(float.MinValue, float.MinValue);
                    for (int i = 0; i < footprint.Length; i++)
                    {
                        Vector2 p = new Vector2(footprint[i].x, footprint[i].z);
                        poly[i] = p;
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                    list.Add(new ObstacleFootprint { Min = min, Max = max, PolyXZ = poly });
                }
            }
            if (extraObstacles != null && extraObstacles.Count > 0)
            {
                for (int i = 0; i < extraObstacles.Count; i++) list.Add(extraObstacles[i]);
            }
            return list;
        }

        internal static void CollectSidewalkRuns(
            List<Vector3> pts,
            CanonicalRoadSegment selfSeg,
            float baseLeftOff,
            float baseRightOff,
            float targetWalkWidth,
            float sideSign,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles,
            List<SidewalkRun> runs,
            List<RunEndpoint> endpoints)
        {
            int n = pts.Count;
            var fwds = new Vector3[n];
            var edgePts = new Vector3[n];
            var outDirs = new Vector3[n];
            var widths = new float[n];
            var valid = new bool[n];
            var cumDist = new float[n];
            cumDist[0] = 0f;
            for (int i = 1; i < n; i++)
                cumDist[i] = cumDist[i - 1] + Vector3.Distance(pts[i - 1], pts[i]);
            float totalLen = cumDist[n - 1];
            bool hasTaper = taperSolver != null && taperSolver.HasTaper(selfSeg.SegmentId);

            for (int i = 0; i < n; i++)
            {
                Vector3 fwd;
                if (i == 0) fwd = PolylineMath2D.FlattenNormalize(pts[1] - pts[0]);
                else if (i == n - 1) fwd = PolylineMath2D.FlattenNormalize(pts[i] - pts[i - 1]);
                else fwd = PolylineMath2D.FlattenNormalize(
                    PolylineMath2D.FlattenNormalize(pts[i] - pts[i - 1]) +
                    PolylineMath2D.FlattenNormalize(pts[i + 1] - pts[i]));
                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                fwds[i] = fwd;
                outDirs[i] = PolylineMath2D.FlattenNormalize(Vector3.Cross(fwd, Vector3.up)) * sideSign;
            }

            var smoothOut = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 sum = outDirs[i] * 2f;
                if (i > 0) sum += outDirs[i - 1];
                if (i < n - 1) sum += outDirs[i + 1];
                Vector3 d = PolylineMath2D.FlattenNormalize(sum);
                smoothOut[i] = d.sqrMagnitude > 0.5f ? d : outDirs[i];
                outDirs[i] = smoothOut[i];

                float curLeft = baseLeftOff;
                float curRight = baseRightOff;
                if (hasTaper)
                {
                    taperSolver.EvaluateOffsets(selfSeg.SegmentId, cumDist[i], totalLen, baseLeftOff, baseRightOff, out curLeft, out curRight);
                }
                float roadEdgeOffset = sideSign > 0f ? curLeft : curRight;

                Vector3 kerbBase = pts[i] + outDirs[i] * roadEdgeOffset;
                kerbBase.y = 0f;
                edgePts[i] = kerbBase;
            }

            for (int i = 0; i < n; i++)
            {
                Vector2 out2 = new Vector2(outDirs[i].x, outDirs[i].z).normalized;
                Vector2 kerb2 = new Vector2(edgePts[i].x, edgePts[i].z);
                Vector2 probeEdge = kerb2 + out2 * (SidewalkMetrics.KerbWidth + 0.10f);

                if (i > 0 && Vector3.Dot(edgePts[i] - edgePts[i - 1], fwds[i]) <= 0.05f)
                {
                    valid[i] = false;
                    continue;
                }

                bool blocked = IsPointOnVehicularRef(probeEdge, selfSeg.SegmentId, vehicularRoads, 0.08f)
                            || IsPointInsideWater(probeEdge, data);
                if (blocked)
                {
                    valid[i] = false;
                    continue;
                }

                Vector2 rayOrigin = kerb2 + out2 * SidewalkMetrics.KerbWidth;
                float available = targetWalkWidth;

                float roadAvail = ComputeMaxClearanceToVehicularRoads(rayOrigin, out2, available, selfSeg.SegmentId, vehicularRoads, 0.12f);
                if (roadAvail < available) available = roadAvail;

                float bldAvail = ComputeMaxClearanceToObstacles(rayOrigin, out2, available, obstacles, 0.05f);
                if (bldAvail < available) available = bldAvail;

                if (available < SidewalkMetrics.MinSidewalkWidth)
                {
                    valid[i] = false;
                }
                else
                {
                    widths[i] = available;
                    valid[i] = true;
                }
            }

            var smoothedWidths = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (!valid[i]) continue;
                float sum = widths[i] * 2f;
                float w = 2f;
                if (i > 0 && valid[i - 1]) { sum += widths[i - 1]; w += 1f; }
                if (i < n - 1 && valid[i + 1]) { sum += widths[i + 1]; w += 1f; }
                smoothedWidths[i] = Mathf.Min(widths[i], sum / w);
            }
            for (int i = 0; i < n; i++)
            {
                if (!valid[i]) continue;
                float sum = smoothedWidths[i] * 2f;
                float w = 2f;
                if (i > 0 && valid[i - 1]) { sum += smoothedWidths[i - 1]; w += 1f; }
                if (i < n - 1 && valid[i + 1]) { sum += smoothedWidths[i + 1]; w += 1f; }
                widths[i] = Mathf.Min(widths[i], sum / w);
            }

            int idx = 0;
            while (idx < n)
            {
                while (idx < n && !valid[idx]) idx++;
                if (idx >= n) break;
                int start = idx;
                while (idx < n && valid[idx]) idx++;
                int end = idx - 1;

                if (end - start >= 1)
                {
                    int runId = runs.Count;
                    runs.Add(new SidewalkRun
                    {
                        RunId = runId,
                        SegmentId = selfSeg.SegmentId,
                        SideSign = sideSign,
                        EdgePts = edgePts,
                        OutDirs = outDirs,
                        Widths = widths,
                        Start = start,
                        End = end
                    });

                    Vector3 startTanOut = PolylineMath2D.FlattenNormalize(edgePts[start] - edgePts[start + 1]);
                    Vector3 endTanOut = PolylineMath2D.FlattenNormalize(edgePts[end] - edgePts[end - 1]);
                    Vector3 startOut = PolylineMath2D.FlattenNormalize(outDirs[start]);
                    Vector3 endOut = PolylineMath2D.FlattenNormalize(outDirs[end]);

                    if (startTanOut.sqrMagnitude > 0.5f)
                    {
                        endpoints.Add(new RunEndpoint
                        {
                            RunId = runId,
                            IsStart = true,
                            SegmentId = selfSeg.SegmentId,
                            EdgePos = edgePts[start],
                            TangentOut = startTanOut,
                            OutDir = startOut,
                            WalkWidth = widths[start],
                            OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, startTanOut), startOut) > 0f,
                            Used = false
                        });
                    }

                    if (endTanOut.sqrMagnitude > 0.5f)
                    {
                        endpoints.Add(new RunEndpoint
                        {
                            RunId = runId,
                            IsStart = false,
                            SegmentId = selfSeg.SegmentId,
                            EdgePos = edgePts[end],
                            TangentOut = endTanOut,
                            OutDir = endOut,
                            WalkWidth = widths[end],
                            OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, endTanOut), endOut) > 0f,
                            Used = false
                        });
                    }
                }
            }
        }

        internal static bool IsPointOnVehicularRef(Vector2 p, long selfSegId, List<VehicularRoadRef> roads, float margin, long excludeSegB = -1L)
        {
            const float endCapPad = 0.55f;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.SegmentId == selfSegId || road.SegmentId == excludeSegB) continue;
                if (p.x < road.Min.x || p.x > road.Max.x || p.y < road.Min.y || p.y > road.Max.y) continue;

                float clearance = road.HalfWidth + margin;
                if (clearance <= 0.05f) continue;
                var poly = road.Polyline;
                int lastSeg = poly.Length - 2;
                for (int k = 0; k <= lastSeg; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    Vector2 ab = b - a;
                    float lenSq = ab.sqrMagnitude;
                    if (lenSq < 1e-6f) continue;

                    float len = Mathf.Sqrt(lenSq);
                    float along = Vector2.Dot(p - a, ab) / len;
                    if (k == 0 && along < -endCapPad) continue;
                    if (k == lastSeg && along > len + endCapPad) continue;

                    float t = Mathf.Clamp01(along / len);
                    Vector2 proj = a + ab * t;
                    float localHalfW = road.HalfWidth;
                    if (road.TaperSolver != null && road.CumDist != null && k < road.CumDist.Length)
                    {
                        float distAlong = road.CumDist[k] + t * len;
                        localHalfW = road.TaperSolver.EvaluateMaxHalfWidth(road.SegmentId, distAlong, road.TotalLength, road.HalfWidth);
                    }
                    float localClear = localHalfW + margin;
                    if (localClear > 0.05f && (p - proj).sqrMagnitude < localClear * localClear)
                        return true;
                }
            }
            return false;
        }

        internal static float ComputeMaxClearanceToVehicularRoads(
            Vector2 origin, Vector2 dir, float maxDist, long selfSegId, List<VehicularRoadRef> roads, float margin)
        {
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

        internal static float ComputeMaxClearanceToObstacles(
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
                    if (PolylineMath2D.IsPointInPolygon2D(origin, ob.PolyXZ))
                        return 0f;

                    int m = ob.PolyXZ.Length;
                    for (int i = 0, j = m - 1; i < m; j = i++)
                    {
                        if (PolylineMath2D.RaySegmentIntersect2D(origin, dir, ob.PolyXZ[j], ob.PolyXZ[i], out float t))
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
                    if (PolylineMath2D.RaySegmentIntersect2D(origin, dir, c0, c1, out float t0)) best = Mathf.Min(best, t0 - wallPad);
                    if (PolylineMath2D.RaySegmentIntersect2D(origin, dir, c1, c2, out float t1)) best = Mathf.Min(best, t1 - wallPad);
                    if (PolylineMath2D.RaySegmentIntersect2D(origin, dir, c2, c3, out float t2)) best = Mathf.Min(best, t2 - wallPad);
                    if (PolylineMath2D.RaySegmentIntersect2D(origin, dir, c3, c0, out float t3)) best = Mathf.Min(best, t3 - wallPad);
                }

                if (best <= 0f) return 0f;
            }

            return Mathf.Max(0f, best);
        }

        internal static bool IsCoveredFootway(CanonicalRoadSegment path, RoadNetworkData data)
        {
            if (path.RoadClass != RoadClass.Footway || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2)
                return false;

            foreach (Vector3 point in PolylineMath2D.ResamplePolyline(path.Polyline, 2f))
            {
                if (!IsPointOnOtherRoad(new Vector2(point.x, point.z), path.SegmentId, data, wideRoadsOnly: true))
                    return false;
            }
            return true;
        }

        public static List<List<Vector3>> ClipNonVehicularRuns(
            CanonicalRoadSegment path,
            RoadNetworkData data,
            float spacing = 1.0f,
            float margin = 0.2f)
        {
            var runs = new List<List<Vector3>>();
            if (path == null || path.Layer != 0 || path.Polyline == null || path.Polyline.Length < 2 || data?.Segments == null)
                return runs;

            var pts = PolylineMath2D.ResamplePolyline(path.Polyline, Mathf.Max(0.5f, spacing));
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

        internal static bool IsPointOnVehicularRoad(Vector2 p, long selfSegId, RoadNetworkData data, float margin)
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

                float sideBand = SidewalkMetrics.GetSidewalkWidth(seg);
                float extraBand = sideBand > 0.1f ? (SidewalkMetrics.KerbWidth + sideBand) : 0f;
                float clearance = (seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f) + extraBand + margin;
                float clearanceSq = clearance * clearance;

                for (int k = 0; k < seg.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    Vector2 b = new Vector2(seg.Polyline[k + 1].x, seg.Polyline[k + 1].z);
                    if (PolylineMath2D.DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        internal static bool IsPointOnOtherRoad(Vector2 p, long selfSegId, RoadNetworkData data, bool wideRoadsOnly = false)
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
                    if (PolylineMath2D.DistSqPointToSegment(p, a, b) < clearanceSq)
                        return true;
                }
            }
            return false;
        }

        internal static bool IsPointInsideWater(Vector2 p, RoadNetworkData data)
        {
            if (data?.WaterBodies == null || data.WaterBodies.Count == 0) return false;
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
                    float hwSq = (wb.Width * 0.5f + 0.5f) * (wb.Width * 0.5f + 0.5f);
                    for (int i = 0; i < wb.CenterlineLocal.Length - 1; i++)
                    {
                        Vector2 a = new Vector2(wb.CenterlineLocal[i].x, wb.CenterlineLocal[i].z);
                        Vector2 b = new Vector2(wb.CenterlineLocal[i + 1].x, wb.CenterlineLocal[i + 1].z);
                        if (PolylineMath2D.DistSqPointToSegment(p, a, b) < hwSq) return true;
                    }
                }
            }
            return false;
        }
    }
}
