using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    /// <summary>
    /// Spatial clearance queries against vehicular roads, shared medians, and water bodies for sidewalk layout.
    /// </summary>
    internal static class SidewalkRoadClearanceIndex
    {
        internal static List<VehicularRoadRef> CollectVehicularRoads(
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            bool followRibbon)
        {
            var list = new List<VehicularRoadRef>();
            if (data?.Segments == null) return list;

            foreach (var seg in data.Segments)
            {
                if (seg?.Polyline == null || seg.Polyline.Length < 2 ||
                    (followRibbon ? BridgeElevationResolver.ResolveEffectiveLayer(seg, data) : seg.Layer) != 0)
                    continue;
                if (!RoadRibbonBuilder.IsVehicular(seg.RoadClass)) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float left, out float right);
                if (!followRibbon) left = right = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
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
                float pad = Mathf.Max(left, right) + 3.5f;
                list.Add(new VehicularRoadRef
                {
                    SegmentId = seg.SegmentId,
                    DirectionalClearance = followRibbon,
                    CanShareMedian = CanShareMedian(seg),
                    LeftWidth = left,
                    RightWidth = right,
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

        internal static bool CanShareMedian(CanonicalRoadSegment seg) =>
            seg.Oneway != OnewayType.TwoWay && RoadMarkingBuilder.IsMajorArterial(seg.RoadClass) &&
            SidewalkMetrics.GetSidewalkWidth(seg) > 0f;

        // Two owners may emit the opposite sides of a narrow median. Each may pave up
        // to the midpoint of the free strip, not all the way to the opposite asphalt.
        internal static float LimitMedianWidth(
            Vector2 edge,
            Vector2 outward,
            float width,
            long selfId,
            List<VehicularRoadRef> roads)
        {
            Vector2 tip = edge + outward * (SidewalkMetrics.KerbWidth + width);
            foreach (var road in roads)
            {
                if (!road.CanShareMedian || road.SegmentId == selfId || tip.x < road.Min.x ||
                    tip.x > road.Max.x || tip.y < road.Min.y || tip.y > road.Max.y) continue;
                for (int i = 1; i < road.Polyline.Length; i++)
                {
                    Vector3 p = road.Polyline[i - 1], q = road.Polyline[i];
                    Vector2 a = new Vector2(p.x, p.z), ab = new Vector2(q.x - p.x, q.z - p.z);
                    float len = ab.magnitude;
                    if (len < 0.01f) continue;
                    // Intersect only roughly parallel carriageways, not crossing streets.
                    Vector2 line = a - edge;
                    float denom = outward.x * ab.y - outward.y * ab.x;
                    float across = denom / len;
                    if (Mathf.Abs(across) < 0.94f) continue;
                    float ray = (line.x * ab.y - line.y * ab.x) / denom;
                    float along = (line.x * outward.y - line.y * outward.x) / denom;
                    if (ray <= 0f || along < 0f || along > 1f) continue;
                    float leftWidth = road.LeftWidth, rightWidth = road.RightWidth;
                    road.TaperSolver?.EvaluateOffsets(road.SegmentId, road.CumDist[i - 1] + along * len,
                        road.TotalLength, road.LeftWidth, road.RightWidth, out leftWidth, out rightWidth);
                    float gap = ray - (across > 0f ? leftWidth : rightWidth) / Mathf.Abs(across);
                    width = Mathf.Min(width, gap * 0.5f - SidewalkMetrics.KerbWidth);
                }
            }
            return Mathf.Max(0f, width);
        }

        internal static bool IsPointOnVehicularRef(
            Vector2 p,
            long selfSegId,
            List<VehicularRoadRef> roads,
            float margin,
            long excludeSegB = -1L)
        {
            const float endCapPad = 0.55f;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.SegmentId == selfSegId || road.SegmentId == excludeSegB) continue;
                if (p.x < road.Min.x || p.x > road.Max.x || p.y < road.Min.y || p.y > road.Max.y) continue;

                float clearance = Mathf.Max(road.LeftWidth, road.RightWidth) + margin;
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
                    float left = road.LeftWidth, right = road.RightWidth;
                    if (road.TaperSolver != null)
                    {
                        float distAlong = road.CumDist[k] + t * len;
                        if (road.DirectionalClearance)
                            road.TaperSolver.EvaluateOffsets(road.SegmentId, distAlong, road.TotalLength,
                                road.LeftWidth, road.RightWidth, out left, out right);
                        else
                            left = right = road.TaperSolver.EvaluateMaxHalfWidth(road.SegmentId, distAlong, road.TotalLength, left);
                    }
                    Vector2 lateral = p - proj;
                    bool rightOfRoad = ab.y * lateral.x - ab.x * lateral.y > 0f;
                    float localClear = (rightOfRoad ? right : left) + margin;
                    if (localClear > 0.05f && (p - proj).sqrMagnitude < localClear * localClear)
                        return true;
                }
            }
            return false;
        }

        internal static float ComputeMaxClearanceToVehicularRoads(
            Vector2 origin,
            Vector2 dir,
            float maxDist,
            long selfSegId,
            List<VehicularRoadRef> roads,
            float margin)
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

        internal static bool IsPointOnVehicularRoad(Vector2 p, long selfSegId, RoadNetworkData data, float margin)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.SegmentId == selfSegId || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;

                if (!RoadRibbonBuilder.IsVehicular(seg.RoadClass)) continue;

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
