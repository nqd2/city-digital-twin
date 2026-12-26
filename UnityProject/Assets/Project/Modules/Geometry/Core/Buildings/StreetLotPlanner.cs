using System.Collections.Generic;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    internal struct PlannedLot
    {
        public Vector3 FacadePos;
        public Vector3 FacadeDir;
        public float Depth;
        public float Width;
        public int Seed;
    }

    internal sealed class PlannedLotRow
    {
        public List<PlannedLot> Lots;
        public int Seed;
        public bool IsInteriorBlock;
    }

    internal sealed class StreetLotPlanResult
    {
        public readonly List<PlannedLotRow> RoadsideRows = new List<PlannedLotRow>();
        public readonly List<PlannedLotRow> InteriorRows = new List<PlannedLotRow>();
        public readonly List<Vector3> PocketGreenSpots = new List<Vector3>();
    }

    /// <summary>
    /// Pure C# urban street-lot and interior-block planner with adaptive shallow lot fallback,
    /// dual-carriageway median rejection, and pocket green spot collection (zero Unity prefab calls).
    /// </summary>
    internal static class StreetLotPlanner
    {
        public const float DefaultLotWidth = 4.0f;
        public const float MaxLotDepth = 12.0f;
        public const float MinLotDepth = 5.0f;
        public const float AlleyMinLotDepth = 4.5f;
        public const float AlleyMaxLotDepth = 8.0f;
        public const float PocketGreenMinDepth = 2.2f;

        private struct RoadAnchorSample
        {
            public Vector2 Pos;
            public Vector2 Dir;
        }

        public static StreetLotPlanResult Plan(
            RoadNetworkData data,
            bool hasSidewalks,
            bool enableServiceAlleyInfill = true,
            bool enableInteriorBlockInfill = true)
        {
            var result = new StreetLotPlanResult();
            if (data?.Segments == null || data.Segments.Count == 0) return result;

            var occ = LotSpatialOccupancy.BuildInitialOccupancy(data, hasSidewalks);
            var envBounds = LotSpatialOccupancy.BuildEnvironmentPolygons(data);
            var majorOneways = CollectMajorOnewaySegments(data);

            PlanRoadsideInfillPass(data, hasSidewalks, alleysPass: false, occ, envBounds, majorOneways, result.RoadsideRows, result.PocketGreenSpots);
            if (enableServiceAlleyInfill)
            {
                PlanRoadsideInfillPass(data, hasSidewalks, alleysPass: true, occ, envBounds, majorOneways, result.RoadsideRows, result.PocketGreenSpots);
            }

            if (enableInteriorBlockInfill && data.Segments.Count >= 4)
            {
                PlanInteriorBlockInfill(data, occ, envBounds, majorOneways, result.InteriorRows);
            }

            return result;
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
                                return true;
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
                        return true;
                    }
                    break;
                }
            }

            return false;
        }

        private static void PlanRoadsideInfillPass(
            RoadNetworkData data,
            bool hasSidewalks,
            bool alleysPass,
            LotSpatialOccupancy occ,
            List<EnvPolygonGuard> envBounds,
            List<CanonicalRoadSegment> majorOneways,
            List<PlannedLotRow> outRows,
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

                float walkW = hasSidewalks ? SidewalkMetrics.GetSidewalkWidth(seg.RoadClass) : 0f;
                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                float kerbOffset = (hasSidewalks && walkW > 0.05f) ? SidewalkMetrics.KerbWidth : 0f;
                float edgePad = isAlley ? 0.25f : 0.12f;

                float minDepth = isAlley ? AlleyMinLotDepth : MinLotDepth;
                float maxDepth = isAlley ? AlleyMaxLotDepth : MaxLotDepth;
                float cornerMargin = isAlley ? 0.7f : 1.1f;
                bool checkMedian = seg.Oneway != OnewayType.TwoWay &&
                    (seg.RoadClass == RoadClass.Primary || seg.RoadClass == RoadClass.Trunk || seg.RoadClass == RoadClass.Motorway || seg.RoadClass == RoadClass.Secondary);

                PlanAlongPolylineContinuous(
                    seg.Polyline, leftOff + kerbOffset + walkW + edgePad, +1f,
                    minDepth, maxDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, seg.SegmentId, outRows, pocketGreenSpots);

                PlanAlongPolylineContinuous(
                    seg.Polyline, rightOff + kerbOffset + walkW + edgePad, -1f,
                    minDepth, maxDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, seg.SegmentId + 99991L, outRows, pocketGreenSpots);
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

        private static void PlanAlongPolylineContinuous(
            Vector3[] polyline,
            float facadeOffset,
            float sideSign,
            float minDepth,
            float maxDepth,
            float cornerMargin,
            bool checkDualCarriagewayMedian,
            long selfSegmentId,
            LotSpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            List<CanonicalRoadSegment> majorOneways,
            long seedBase,
            List<PlannedLotRow> outRows,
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

            void FlushCurrentRow()
            {
                if (currentRow.Count == 0) return;
                outRows.Add(new PlannedLotRow
                {
                    Lots = new List<PlannedLot>(currentRow),
                    Seed = unchecked((int)seedBase) + rowIndex++,
                    IsInteriorBlock = false
                });
                currentRow.Clear();
            }

            for (float cursor = startCursor; cursor <= endLimit; cursor += DefaultLotWidth)
            {
                while (segHint < n - 2 && cumDist[segHint + 1] < cursor) segHint++;

                float segStart = cumDist[segHint];
                float segEnd = cumDist[segHint + 1];
                float segLen = Mathf.Max(1e-4f, segEnd - segStart);
                float t = Mathf.Clamp01((cursor - segStart) / segLen);

                Vector3 a = polyline[segHint];
                Vector3 b = polyline[segHint + 1];
                a.y = 0f; b.y = 0f;

                Vector3 roadPt = Vector3.Lerp(a, b, t);
                Vector3 fwd = b - a;
                if (fwd.sqrMagnitude < 1e-6f) continue;
                fwd.Normalize();

                if (prevFwd.sqrMagnitude > 0.5f && Vector3.Dot(prevFwd, fwd) < 0.90f)
                {
                    FlushCurrentRow();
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
                    FlushCurrentRow();
                    continue;
                }

                int lotHash = HashPos(facadePt.x, facadePt.z);
                float chosenDepth = minDepth + (maxDepth - minDepth) * ((lotHash & 255) / 255f);

                float[] candidateDepths = { chosenDepth, 7.5f, 6.2f, minDepth };
                bool placed = false;
                for (int dIdx = 0; dIdx < candidateDepths.Length; dIdx++)
                {
                    float tryDepth = candidateDepths[dIdx];
                    if (tryDepth < minDepth - 0.01f || tryDepth > maxDepth + 0.01f) continue;
                    if (!occ.IsLotOccupied(f2, tangent2D, facade2D, DefaultLotWidth, tryDepth) &&
                        !LotSpatialOccupancy.IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, DefaultLotWidth, tryDepth))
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
                    if (pocketGreenSpots != null &&
                        !occ.IsLotOccupied(f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth) &&
                        !LotSpatialOccupancy.IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth))
                    {
                        Vector2 back2D = -facade2D;
                        Vector2 spot = f2 + back2D * (PocketGreenMinDepth * 0.65f);
                        occ.AddRect(spot, tangent2D, 1.5f, back2D, 1.3f);
                        pocketGreenSpots.Add(new Vector3(spot.x, 0f, spot.y));
                    }
                    FlushCurrentRow();
                }
            }

            FlushCurrentRow();
        }

        private static void PlanInteriorBlockInfill(
            RoadNetworkData data,
            LotSpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            List<CanonicalRoadSegment> majorOneways,
            List<PlannedLotRow> outInteriorRows)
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

            int placedCount = 0;
            const int maxInteriorHouses = 700;

            for (float z = -bound; z <= bound && placedCount < maxInteriorHouses; z += cellStep)
            {
                for (float x = -bound; x <= bound && placedCount < maxInteriorHouses; x += cellStep)
                {
                    if (x * x + z * z > bound * bound) continue;

                    int hash = HashPos(x, z);
                    if ((Mathf.Abs(hash) % 100) < 10) continue;

                    float jx = x + (((hash >> 4) & 31) / 31f - 0.5f) * 2.4f;
                    float jz = z + (((hash >> 9) & 31) / 31f - 0.5f) * 2.4f;
                    Vector2 pt = new Vector2(jx, jz);

                    if (occ.IsPointOccupied(pt)) continue;
                    if (IsPointBetweenDualCarriageways(pt, majorOneways)) continue;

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
                    if (LotSpatialOccupancy.IsLotInsideEnvironment(envGuards, facadeCenter, tangent, facadeDir, interiorWidth, interiorDepth)) continue;

                    occ.AddRect(pt, tangent, interiorWidth * 0.5f + 0.4f, facadeDir, interiorDepth * 0.5f + 0.4f);

                    outInteriorRows.Add(new PlannedLotRow
                    {
                        Lots = new List<PlannedLot>(1)
                        {
                            new PlannedLot
                            {
                                FacadePos = new Vector3(facadeCenter.x, 0f, facadeCenter.y),
                                FacadeDir = new Vector3(facadeDir.x, 0f, facadeDir.y),
                                Depth = interiorDepth,
                                Width = interiorWidth,
                                Seed = hash
                            }
                        },
                        Seed = hash,
                        IsInteriorBlock = true
                    });
                    placedCount++;
                }
            }
        }

        private static int HashPos(float x, float z)
        {
            return unchecked((int)Mathf.Round(x * 10f) * 73856093 ^ (int)Mathf.Round(z * 10f) * 19349663);
        }
    }
}
