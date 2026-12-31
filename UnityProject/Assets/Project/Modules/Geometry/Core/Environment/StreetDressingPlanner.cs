using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# worker-safe deterministic orchestrator for urban street dressing:
    /// boulevard &amp; sidewalk trees, streetlamp/utility poles, sagging overhead catenary powerlines,
    /// curb/frontage sidewalk clutter, and sidewalk pedestrians.
    /// Enforces strict carriageway &amp; building clearance so nothing ever encroaches onto asphalt.
    /// </summary>
    public static class StreetDressingPlanner
    {
        public const float PowerlineBaseHeight = PowerlineCatenaryPlanner.PowerlineBaseHeight;
        public const float MinPowerlineClearanceHeight = PowerlineCatenaryPlanner.MinPowerlineClearanceHeight;

        public static StreetDressingPlan PlanForChunk(
            RoadNetworkData owned,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            bool hasSidewalks)
        {
            var plan = new StreetDressingPlan();
            RoadNetworkData src = context ?? owned;
            if (src?.Segments == null || src.Segments.Count == 0)
                return plan;

            var majorOneways = CollectMajorOneways(src);
            var powerBp = new MeshBlueprint("Chunk_Powerlines", 256);
            var seenSegIds = new HashSet<long>();

            for (int s = 0; s < src.Segments.Count; s++)
            {
                var seg = src.Segments[s];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (IsNonVehicular(seg.RoadClass))
                    continue;
                if (!seenSegIds.Add(seg.SegmentId))
                    continue;

                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth : 4.6f) * 0.5f;
                float walkW = hasSidewalks ? SidewalkMetrics.GetSidewalkWidth(seg) : 0f;
                float kerbW = (hasSidewalks && walkW > 0.05f) ? SidewalkMetrics.KerbWidth : 0f;
                bool isArterial = IsArterial(seg.RoadClass);
                bool isAlley = seg.RoadClass == RoadClass.Service || seg.RoadClass == RoadClass.LivingStreet;

                if (walkW < 0.8f && !isAlley) continue;

                float segPad = halfW + kerbW + Mathf.Max(walkW, 3.0f) + 2.0f;
                if (!PolylineAabbOverlapsBounds(seg.Polyline, minX - segPad, maxX + segPad, minZ - segPad, maxZ + segPad))
                    continue;

                float totalLen = ComputePolylineLength(seg.Polyline);
                if (totalLen < 12f) continue;

                // Evaluate both sides (+1 = right of forward, -1 = left of forward)
                for (int sideIdx = 0; sideIdx < 2; sideIdx++)
                {
                    float sideSign = sideIdx == 0 ? 1f : -1f;
                    int segSeed = unchecked((int)(seg.SegmentId * 397L) ^ (sideIdx * 7919));

                    // Detect if this side faces the dual-carriageway central median (test midpoint + local chunk point for long multi-chunk arterials)
                    SampleAlongPolyline(seg.Polyline, totalLen * 0.5f, out Vector3 midPt, out Vector3 midFwd);
                    Vector3 midRight = Vector3.Cross(Vector3.up, midFwd).normalized * sideSign;
                    bool isMedianSide = isArterial && seg.Oneway != OnewayType.TwoWay &&
                        (IsTowardOtherMajorOneway(new Vector2(midPt.x, midPt.z), new Vector2(midRight.x, midRight.z), new Vector2(midFwd.x, midFwd.z), seg.SegmentId, majorOneways) ||
                         IsLocalSampleTowardOtherMajorOneway(seg, minX, maxX, minZ, maxZ, sideSign, majorOneways));

                    float sidewalkY = isAlley ? 0f : SidewalkMetrics.StreamedKerbHeight;

                    // 1. Utility / Streetlamp Poles + Sagging Catenary Powerlines
                    PowerlineCatenaryPlanner.PlanPolesAndPowerlines(
                        seg, totalLen, halfW, kerbW, sidewalkY,
                        isArterial, isMedianSide, sideIdx, sideSign, segSeed,
                        src, minX, maxX, minZ, maxZ, plan, powerBp);

                    // 2. Urban Trees (boulevard median row + outer sidewalk row staggered between poles)
                    if (!isAlley)
                    {
                        PlanTreesForSide(
                            seg, totalLen, halfW, kerbW, sidewalkY,
                            isArterial, isMedianSide, sideSign, segSeed,
                            src, minX, maxX, minZ, maxZ, plan);
                    }

                    // 3 & 4. Sidewalk Clutter + Pedestrians & Junction Traffic Police
                    SidewalkClutterAndPedestrianPlanner.PlanForSidewalkSide(
                        seg, totalLen, halfW, walkW, kerbW, sidewalkY,
                        isArterial, isAlley, isMedianSide, sideSign, segSeed,
                        src, minX, maxX, minZ, maxZ, plan);
                }
            }

            if (!powerBp.IsEmpty)
            {
                plan.Powerlines = powerBp;
            }
            return plan;
        }

        private static void PlanTreesForSide(
            CanonicalRoadSegment seg,
            float totalLen,
            float halfW,
            float kerbW,
            float sidewalkY,
            bool isArterial,
            bool isMedianSide,
            float sideSign,
            int segSeed,
            RoadNetworkData src,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            StreetDressingPlan plan)
        {
            float treeStep = isMedianSide ? 16.5f : (isArterial ? 21.0f : 22.0f);
            float treeOffset = isMedianSide
                ? (halfW + kerbW + 2.45f)
                : (halfW + kerbW + 0.24f);

            for (float d = 14.5f; d <= totalLen - 9.0f; d += treeStep)
            {
                SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                Vector3 pos = pt + outDir * treeOffset;
                pos.y = sidewalkY;

                if (!IsInBounds(pos, minX, maxX, minZ, maxZ)) continue;
                if (!IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: isMedianSide ? 1.8f : 0.45f, src)) continue;
                if (IsInsideAnyBuilding(pos, pad: 1.2f, src)) continue;

                int h = HashInt(segSeed ^ Mathf.RoundToInt(d * 10f));
                float yaw = (h & 255) * (Mathf.PI * 2f / 256f);
                Vector3 treeFwd = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
                float scale = isMedianSide
                    ? (0.95f + ((h >> 8) & 31) / 31f * 0.28f)
                    : (0.78f + ((h >> 8) & 31) / 31f * 0.24f);

                plan.Items.Add(new StreetDressingPlacement
                {
                    Position = pos,
                    Forward = treeFwd,
                    Scale = scale,
                    Kind = StreetDressingKind.Tree,
                    VariantIndex = (h & 3)
                });

                if (!isMedianSide)
                {
                    plan.Items.Add(new StreetDressingPlacement
                    {
                        Position = pos,
                        Forward = outDir,
                        Scale = 0.82f,
                        Kind = StreetDressingKind.PlanterBox,
                        VariantIndex = 0
                    });
                }
            }
        }

        internal static bool IsClearOfOtherRoads(Vector3 pos, long selfSegId, float minMargin, RoadNetworkData context)
        {
            if (context?.Segments == null) return true;
            Vector2 p2 = new Vector2(pos.x, pos.z);
            for (int i = 0; i < context.Segments.Count; i++)
            {
                var seg = context.Segments[i];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                if (IsNonVehicular(seg.RoadClass)) continue;

                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth : 4.6f) * 0.5f;
                float thresh = seg.SegmentId == selfSegId ? (halfW + 0.25f) : (halfW + minMargin);
                float threshSq = thresh * thresh;
                var poly = seg.Polyline;
                for (int k = 0; k < poly.Length - 1; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    if (PolylineMath2D.DistSqPointToSegment(p2, a, b) < threshSq)
                        return false;
                }
            }
            return true;
        }

        internal static bool IsInsideAnyBuilding(Vector3 pos, float pad, RoadNetworkData context)
        {
            if (context?.Buildings == null) return false;
            Vector2 p = new Vector2(pos.x, pos.z);
            for (int i = 0; i < context.Buildings.Count; i++)
            {
                var b = context.Buildings[i];
                if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3 || b.MinHeight >= 2.5f) continue;

                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                var fp = b.FootprintLocal;
                for (int k = 0; k < fp.Length; k++)
                {
                    if (fp[k].x < minX) minX = fp[k].x;
                    if (fp[k].x > maxX) maxX = fp[k].x;
                    if (fp[k].z < minZ) minZ = fp[k].z;
                    if (fp[k].z > maxZ) maxZ = fp[k].z;
                }
                if (p.x >= minX - pad && p.x <= maxX + pad && p.y >= minZ - pad && p.y <= maxZ + pad)
                    return true;
            }
            return false;
        }

        private static List<CanonicalRoadSegment> CollectMajorOneways(RoadNetworkData data)
        {
            var list = new List<CanonicalRoadSegment>(8);
            if (data?.Segments == null) return list;
            for (int i = 0; i < data.Segments.Count; i++)
            {
                var s = data.Segments[i];
                if (s == null || s.Layer != 0 || s.Oneway == OnewayType.TwoWay || s.Polyline == null || s.Polyline.Length < 2)
                    continue;
                if (IsArterial(s.RoadClass)) list.Add(s);
            }
            return list;
        }

        private static bool IsTowardOtherMajorOneway(
            Vector2 origin, Vector2 outDir, Vector2 tangent, long selfId, List<CanonicalRoadSegment> majors)
        {
            if (majors == null || majors.Count < 2) return false;
            float[] probes = { 10f, 18f, 28f, 38f };
            for (int p = 0; p < probes.Length; p++)
            {
                Vector2 probe = origin + outDir * probes[p];
                for (int i = 0; i < majors.Count; i++)
                {
                    var other = majors[i];
                    if (other.SegmentId == selfId) continue;
                    float rad = (other.TotalWidth > 0f ? other.TotalWidth * 0.5f : 5f) + 6f;
                    float radSq = rad * rad;
                    var poly = other.Polyline;
                    for (int k = 0; k < poly.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(poly[k].x, poly[k].z);
                        Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                        if (PolylineMath2D.DistSqPointToSegment(probe, a, b) <= radSq)
                        {
                            Vector2 od = (b - a).normalized;
                            if (Mathf.Abs(Vector2.Dot(tangent, od)) > 0.65f)
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        internal static bool IsInBounds(Vector3 p, float minX, float maxX, float minZ, float maxZ)
        {
            return p.x >= minX && p.x < maxX && p.z >= minZ && p.z < maxZ;
        }

        private static bool PolylineAabbOverlapsBounds(
            Vector3[] poly, float minX, float maxX, float minZ, float maxZ)
        {
            float pMinX = float.MaxValue, pMaxX = float.MinValue;
            float pMinZ = float.MaxValue, pMaxZ = float.MinValue;
            for (int i = 0; i < poly.Length; i++)
            {
                Vector3 p = poly[i];
                if (p.x < pMinX) pMinX = p.x;
                if (p.x > pMaxX) pMaxX = p.x;
                if (p.z < pMinZ) pMinZ = p.z;
                if (p.z > pMaxZ) pMaxZ = p.z;
            }
            return pMaxX >= minX && pMinX <= maxX && pMaxZ >= minZ && pMinZ <= maxZ;
        }

        private static bool IsLocalSampleTowardOtherMajorOneway(
            CanonicalRoadSegment seg,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            float sideSign,
            List<CanonicalRoadSegment> majors)
        {
            if (majors == null || majors.Count < 2 || seg.Polyline == null || seg.Polyline.Length < 2)
                return false;

            float cx = (minX + maxX) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;
            float bestDistSq = float.MaxValue;
            Vector3 bestPt = Vector3.zero;
            Vector3 bestFwd = Vector3.forward;

            for (int i = 1; i < seg.Polyline.Length; i++)
            {
                Vector3 a = seg.Polyline[i - 1]; a.y = 0f;
                Vector3 b = seg.Polyline[i]; b.y = 0f;
                Vector3 ab = b - a;
                float lenSq = ab.sqrMagnitude;
                if (lenSq < 1e-6f) continue;

                float t = Mathf.Clamp01(((cx - a.x) * ab.x + (cz - a.z) * ab.z) / lenSq);
                Vector3 pt = a + ab * t;
                float dSq = (pt.x - cx) * (pt.x - cx) + (pt.z - cz) * (pt.z - cz);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestPt = pt;
                    bestFwd = ab / Mathf.Sqrt(lenSq);
                }
            }

            if (bestDistSq == float.MaxValue) return false;
            Vector3 outDir = Vector3.Cross(Vector3.up, bestFwd).normalized * sideSign;
            return IsTowardOtherMajorOneway(
                new Vector2(bestPt.x, bestPt.z),
                new Vector2(outDir.x, outDir.z),
                new Vector2(bestFwd.x, bestFwd.z),
                seg.SegmentId,
                majors);
        }

        private static bool IsArterial(RoadClass rc)
        {
            return rc == RoadClass.Motorway || rc == RoadClass.Trunk || rc == RoadClass.Primary || rc == RoadClass.Secondary;
        }

        private static bool IsNonVehicular(RoadClass rc)
        {
            return rc == RoadClass.Footway || rc == RoadClass.Cycleway || rc == RoadClass.Pedestrian ||
                   rc == RoadClass.Track || rc == RoadClass.Other;
        }

        private static float ComputePolylineLength(Vector3[] poly)
        {
            float sum = 0f;
            for (int i = 1; i < poly.Length; i++)
                sum += Vector2.Distance(new Vector2(poly[i - 1].x, poly[i - 1].z), new Vector2(poly[i].x, poly[i].z));
            return sum;
        }

        internal static void SampleAlongPolyline(Vector3[] poly, float dist, out Vector3 pos, out Vector3 fwd)
        {
            float acc = 0f;
            for (int i = 1; i < poly.Length; i++)
            {
                Vector3 a = poly[i - 1]; a.y = 0f;
                Vector3 b = poly[i]; b.y = 0f;
                float seg = Vector3.Distance(a, b);
                if (seg < 1e-4f) continue;
                if (acc + seg >= dist || i == poly.Length - 1)
                {
                    float t = Mathf.Clamp01((dist - acc) / seg);
                    pos = Vector3.Lerp(a, b, t);
                    fwd = (b - a) / seg;
                    return;
                }
                acc += seg;
            }
            pos = poly[0];
            pos.y = 0f;
            fwd = Vector3.forward;
        }

        internal static int HashInt(int x)
        {
            unchecked
            {
                uint u = (uint)x;
                u = ((u >> 16) ^ u) * 0x45d9f3bu;
                u = ((u >> 16) ^ u) * 0x45d9f3bu;
                u = (u >> 16) ^ u;
                return (int)(u & 0x7FFFFFFFu);
            }
        }
    }
}
