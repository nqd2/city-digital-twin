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
        public const float MaxLotDepth = 15.0f;
        public const float MinLotDepth = 4.0f;
        public const float MaxExpandedLotDepth = 28.0f;
        public const float AlleyMinLotDepth = 3.8f;
        public const float AlleyMaxLotDepth = 9.5f;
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

            // Expand all roadside tube houses inward simultaneously in lockstep waves so opposing streets
            // meet cleanly back-to-back along their medial axis and hug OSM buildings without empty voids.
            ExpandRoadsideLotsInward(result.RoadsideRows, occ, envBounds);

            if (enableInteriorBlockInfill && data.Segments.Count >= 4)
            {
                PlanInteriorBlockInfill(data, occ, envBounds, majorOneways, result.InteriorRows);
                ExpandRoadsideLotsInward(result.InteriorRows, occ, envBounds, maxDepthCap: 18.0f);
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

            float[] probeDists = { 6f, 14f, 24f, 34f, 44f };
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

            const float searchRadius = 36.0f;
            var hits = new List<(Vector2 dir, Vector2 side)>(6);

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
                    Vector2 side = offset.sqrMagnitude > 1e-6f ? offset.normalized : new Vector2(dir.y, -dir.x);

                    for (int h = 0; h < hits.Count; h++)
                    {
                        if (Mathf.Abs(Vector2.Dot(hits[h].dir, dir)) > 0.65f &&
                            Vector2.Dot(hits[h].side, side) < -0.25f)
                        {
                            return true;
                        }
                    }

                    hits.Add((dir, side));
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

                float walkW = hasSidewalks ? SidewalkMetrics.GetSidewalkWidth(seg) : 0f;
                float halfW = seg.TotalWidth > 0f ? seg.TotalWidth * 0.5f : 3.5f;
                float rightOff = (seg.Oneway == OnewayType.TwoWay && seg.ForwardWidth > 0f) ? seg.ForwardWidth : halfW;
                float leftOff = (seg.Oneway == OnewayType.TwoWay && seg.BackwardWidth > 0f) ? seg.BackwardWidth : halfW;
                float kerbOffset = (hasSidewalks && walkW > 0.05f) ? SidewalkMetrics.KerbWidth : 0f;
                float edgePad = isAlley ? 0.25f : 0.12f;

                float minDepth = isAlley ? AlleyMinLotDepth : MinLotDepth;
                float cornerMargin = isAlley ? 0.45f : 0.65f;
                bool checkMedian = seg.Oneway != OnewayType.TwoWay &&
                    (seg.RoadClass == RoadClass.Primary || seg.RoadClass == RoadClass.Trunk || seg.RoadClass == RoadClass.Motorway || seg.RoadClass == RoadClass.Secondary);

                PlanAlongPolylineContinuous(
                    seg.Polyline, leftOff + kerbOffset + walkW + edgePad, +1f,
                    minDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, seg.SegmentId, outRows, pocketGreenSpots);

                PlanAlongPolylineContinuous(
                    seg.Polyline, rightOff + kerbOffset + walkW + edgePad, -1f,
                    minDepth, cornerMargin, checkMedian, seg.SegmentId, occ, envBounds, majorOneways, seg.SegmentId + 99991L, outRows, pocketGreenSpots);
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

                if ((checkDualCarriagewayMedian && IsInsideDualCarriagewayMedian(f2, out2D, tangent2D, selfSegmentId, majorOneways)) ||
                    IsPointBetweenDualCarriageways(f2, majorOneways))
                {
                    FlushCurrentRow();
                    continue;
                }

                int lotHash = HashPos(facadePt.x, facadePt.z);
                // Claim frontage at base depth first; ExpandRoadsideLotsInward grows all lots back-to-back fairly.
                float chosenDepth = minDepth;
                bool placed = !occ.IsLotOccupied(f2, tangent2D, facade2D, DefaultLotWidth, chosenDepth) &&
                              !LotSpatialOccupancy.IsLotInsideEnvironment(envGuards, f2, tangent2D, facade2D, DefaultLotWidth, chosenDepth);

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

        private static void ExpandRoadsideLotsInward(
            List<PlannedLotRow> roadsideRows,
            LotSpatialOccupancy occ,
            List<EnvPolygonGuard> envGuards,
            float maxDepthCap = MaxExpandedLotDepth)
        {
            if (roadsideRows == null || roadsideRows.Count == 0) return;

            const float step = 1.5f;
            const int maxWaves = 20;

            for (int wave = 0; wave < maxWaves; wave++)
            {
                bool anyExpanded = false;
                for (int r = 0; r < roadsideRows.Count; r++)
                {
                    var lots = roadsideRows[r].Lots;
                    if (lots == null) continue;

                    for (int i = 0; i < lots.Count; i++)
                    {
                        PlannedLot lot = lots[i];
                        float maxCap = maxDepthCap - ((lot.Seed & 3) * 0.75f);
                        if (lot.Depth + step > maxCap) continue;

                        Vector2 f2 = new Vector2(lot.FacadePos.x, lot.FacadePos.z);
                        Vector2 facade2D = new Vector2(lot.FacadeDir.x, lot.FacadeDir.z).normalized;
                        Vector2 back2D = -facade2D;
                        Vector2 tangent2D = new Vector2(-back2D.y, back2D.x);

                        // Probe only the newly added rear strip [lot.Depth, lot.Depth + step]
                        Vector2 stripStart = f2 + back2D * (lot.Depth + 0.05f);
                        float probeWidth = Mathf.Max(1.0f, lot.Width - 0.24f);
                        if (occ.IsLotOccupied(stripStart, tangent2D, facade2D, probeWidth, step))
                            continue;
                        if (LotSpatialOccupancy.IsLotInsideEnvironment(envGuards, stripStart, tangent2D, facade2D, probeWidth, step))
                            continue;

                        occ.AddRect(
                            stripStart + back2D * (step * 0.5f),
                            tangent2D, lot.Width * 0.5f + 0.04f,
                            back2D, step * 0.5f + 0.06f);

                        lot.Depth += step;
                        lots[i] = lot;
                        anyExpanded = true;
                    }
                }

                if (!anyExpanded) break;
            }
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

            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int a = 0; a < anchors.Count; a++)
            {
                Vector2 p = anchors[a].Pos;
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.y < minZ) minZ = p.y;
                if (p.y > maxZ) maxZ = p.y;
            }

            float maxDistToRoadSq = 72.0f * 72.0f;
            const float cellStep = 6.2f;
            const float interiorWidth = 4.6f;
            const float interiorDepth = 7.2f;

            // Snap scan grid to world cellStep so adjacent streamed chunks share identical deterministic sites
            float startX = Mathf.Floor((minX - 24f) / cellStep) * cellStep;
            float endX = Mathf.Ceil((maxX + 24f) / cellStep) * cellStep;
            float startZ = Mathf.Floor((minZ - 24f) / cellStep) * cellStep;
            float endZ = Mathf.Ceil((maxZ + 24f) / cellStep) * cellStep;

            int placedCount = 0;
            const int maxInteriorHouses = 1600;

            for (float z = startZ; z <= endZ && placedCount < maxInteriorHouses; z += cellStep)
            {
                for (float x = startX; x <= endX && placedCount < maxInteriorHouses; x += cellStep)
                {
                    int hash = HashPos(x, z);
                    if ((Mathf.Abs(hash) % 100) < 4) continue;

                    float jx = x + (((hash >> 4) & 31) / 31f - 0.5f) * 1.4f;
                    float jz = z + (((hash >> 9) & 31) / 31f - 0.5f) * 1.4f;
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

                    occ.AddRect(pt, tangent, interiorWidth * 0.5f + 0.12f, facadeDir, interiorDepth * 0.5f + 0.12f);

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
