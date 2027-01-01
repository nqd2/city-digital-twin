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
        public int LotId;
    }

    internal sealed class PlannedLotRow
    {
        public List<PlannedLot> Lots;
        public int Seed;
        public int RowId;
    }

    public sealed class StreetLotPlanResult
    {
        internal readonly List<PlannedLotRow> RoadsideRows = new List<PlannedLotRow>();
        internal readonly List<Vector3> PocketGreenSpots = new List<Vector3>();
    }

    /// <summary>
    /// Pure C# street and alley frontage planner with adaptive shallow lot fallback,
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
        private const float EavesSideClearance = 0.5f;

        public static StreetLotPlanResult Plan(
            RoadNetworkData data,
            bool hasSidewalks,
            bool enableServiceAlleyInfill = true,
            bool enableInteriorBlockInfill = false, // Legacy callers cannot opt back into courtyard lots.
            Rect? bounds = null,
            BuildingClearanceMap clearance = null)
        {
            var result = new StreetLotPlanResult();
            if (data?.Segments == null || data.Segments.Count == 0) return result;

            clearance ??= new BuildingClearanceMap(data, hasSidewalks);
            var occ = LotSpatialOccupancy.BuildInitialOccupancy(data, clearance);
            var majorOneways = CollectMajorOnewaySegments(data);
            int nextRowId = 0;
            int nextLotId = 0;

            PlanRoadsideInfillPass(data, hasSidewalks, alleysPass: false, occ, clearance, majorOneways, result.RoadsideRows, result.PocketGreenSpots, bounds, ref nextRowId, ref nextLotId);
            if (enableServiceAlleyInfill)
            {
                PlanRoadsideInfillPass(data, hasSidewalks, alleysPass: true, occ, clearance, majorOneways, result.RoadsideRows, result.PocketGreenSpots, bounds, ref nextRowId, ref nextLotId);
            }

            // Expand all roadside tube houses inward simultaneously in lockstep waves so opposing streets
            // meet cleanly back-to-back along their medial axis and hug OSM buildings without empty voids.
            ExpandRoadsideLotsInward(result.RoadsideRows, occ, clearance);

            return result;
        }

        private static List<CanonicalRoadSegment> CollectMajorOnewaySegments(RoadNetworkData data)
        {
            var list = new List<CanonicalRoadSegment>();
            if (data?.Segments == null) return list;
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.IsBridge || seg.IsTunnel || seg.Polyline == null || seg.Polyline.Length < 2) continue;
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
            BuildingClearanceMap clearance,
            List<CanonicalRoadSegment> majorOneways,
            List<PlannedLotRow> outRows,
            List<Vector3> pocketGreenSpots,
            Rect? bounds,
            ref int nextRowId,
            ref int nextLotId)
        {
            foreach (var seg in data.Segments)
            {
                if (seg == null || seg.Layer != 0 || seg.IsBridge || seg.IsTunnel || seg.Polyline == null || seg.Polyline.Length < 2)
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
                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float kerbOffset = (hasSidewalks && walkW > 0.05f) ? SidewalkMetrics.KerbWidth : 0f;
                float setback = kerbOffset + walkW + (isAlley ? 0.25f : 0.12f);

                float minDepth = isAlley ? AlleyMinLotDepth : MinLotDepth;
                float cornerMargin = isAlley ? 0.45f : 0.65f;
                bool checkMedian = seg.Oneway != OnewayType.TwoWay &&
                    (seg.RoadClass == RoadClass.Primary || seg.RoadClass == RoadClass.Trunk || seg.RoadClass == RoadClass.Motorway || seg.RoadClass == RoadClass.Secondary);

                PlanAlongPolylineContinuous(
                    seg.Polyline, leftOff, setback, +1f,
                    minDepth, cornerMargin, checkMedian, seg.SegmentId, occ, clearance, majorOneways, seg.SegmentId, outRows, pocketGreenSpots, bounds, ref nextRowId, ref nextLotId);

                PlanAlongPolylineContinuous(
                    seg.Polyline, rightOff, setback, -1f,
                    minDepth, cornerMargin, checkMedian, seg.SegmentId, occ, clearance, majorOneways, seg.SegmentId + 99991L, outRows, pocketGreenSpots, bounds, ref nextRowId, ref nextLotId);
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
            float roadEdgeOffset,
            float setback,
            float sideSign,
            float minDepth,
            float cornerMargin,
            bool checkDualCarriagewayMedian,
            long selfSegmentId,
            LotSpatialOccupancy occ,
            BuildingClearanceMap clearance,
            List<CanonicalRoadSegment> majorOneways,
            long seedBase,
            List<PlannedLotRow> outRows,
            List<Vector3> pocketGreenSpots,
            Rect? bounds,
            ref int nextRowId,
            ref int nextLotId)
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
            int currentRowId = ++nextRowId;
            Vector3 prevFwd = Vector3.zero;
            int segHint = 0;

            void FlushCurrentRow(ref int rowIdCounter)
            {
                if (currentRow.Count == 0) return;
                outRows.Add(new PlannedLotRow
                {
                    Lots = new List<PlannedLot>(currentRow),
                    Seed = unchecked((int)seedBase) + rowIndex++,
                    RowId = currentRowId
                });
                currentRow.Clear();
                currentRowId = ++rowIdCounter;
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
                    FlushCurrentRow(ref nextRowId);
                }
                prevFwd = fwd;

                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized;
                Vector3 outDir = right * sideSign;
                Vector3 facadeDir = -outDir;

                Vector2 tangent2D = new Vector2(fwd.x, fwd.z);
                Vector2 facade2D = new Vector2(facadeDir.x, facadeDir.z);
                Vector2 out2D = new Vector2(outDir.x, outDir.z);
                Vector3 facadePt = roadPt + outDir * (roadEdgeOffset + setback);
                Vector2 f2 = new Vector2(facadePt.x, facadePt.z);

                if (bounds.HasValue && !bounds.Value.Contains(f2)) continue;
                if ((checkDualCarriagewayMedian && IsInsideDualCarriagewayMedian(f2, out2D, tangent2D, selfSegmentId, majorOneways)) ||
                    IsPointBetweenDualCarriageways(f2, majorOneways))
                {
                    FlushCurrentRow(ref nextRowId);
                    continue;
                }

                int lotHash = HashPos(facadePt.x, facadePt.z);
                // Claim frontage at base depth first; ExpandRoadsideLotsInward grows all lots back-to-back fairly.
                float chosenDepth = minDepth;
                // The strip between the facade and its own carriageway may be pavement, but
                // never another lot, water or protected land. Check the entire frontage, not a ray.
                Vector2 roadEdge = f2 + facade2D * setback;
                bool placed = !occ.IsLotOccupied(roadEdge, tangent2D, facade2D, DefaultLotWidth, setback + chosenDepth, currentRowId) &&
                              clearance.LimitDepth(f2, tangent2D, out2D, DefaultLotWidth, setback, ignorePavement: true) >= setback &&
                              clearance.LimitDepth(f2, tangent2D, facade2D, DefaultLotWidth + EavesSideClearance * 2f, chosenDepth) >= chosenDepth;

                if (placed)
                {
                    int lotId = ++nextLotId;
                    Vector2 back2D = -facade2D;
                    // Store facade2D (pointing toward street) as V so -V consistently encodes rear direction.
                    occ.AddRect(
                        f2 + back2D * (chosenDepth * 0.5f),
                        tangent2D, DefaultLotWidth * 0.5f,
                        facade2D, chosenDepth * 0.5f,
                        OccupancyZoneKind.Lot, currentRowId, lotId);

                    currentRow.Add(new PlannedLot
                    {
                        FacadePos = facadePt,
                        FacadeDir = facadeDir,
                        Depth = chosenDepth,
                        Width = DefaultLotWidth,
                        Seed = lotHash,
                        LotId = lotId
                    });
                }
                else
                {
                    if (pocketGreenSpots != null &&
                        !occ.IsLotOccupied(f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth, enforceClearance: false) &&
                        clearance.LimitDepth(f2, tangent2D, facade2D, 2.4f, PocketGreenMinDepth) >= PocketGreenMinDepth)
                    {
                        Vector2 back2D = -facade2D;
                        Vector2 spot = f2 + back2D * (PocketGreenMinDepth * 0.65f);
                        occ.AddRect(spot, tangent2D, 1.5f, facade2D, 1.3f, OccupancyZoneKind.PocketGreen);
                        pocketGreenSpots.Add(new Vector3(spot.x, 0f, spot.y));
                    }
                    FlushCurrentRow(ref nextRowId);
                }
            }

            FlushCurrentRow(ref nextRowId);
        }

        private static void ExpandRoadsideLotsInward(
            List<PlannedLotRow> roadsideRows,
            LotSpatialOccupancy occ,
            BuildingClearanceMap clearance)
        {
            if (roadsideRows == null || roadsideRows.Count == 0) return;

            const float step = 1.5f;
            const int maxWaves = 20;

            for (int wave = 0; wave < maxWaves; wave++)
            {
                bool anyExpanded = false;
                for (int r = 0; r < roadsideRows.Count; r++)
                {
                    var row = roadsideRows[r];
                    var lots = row.Lots;
                    if (lots == null) continue;

                    for (int i = 0; i < lots.Count; i++)
                    {
                        PlannedLot lot = lots[i];
                        float maxCap = MaxExpandedLotDepth - ((lot.Seed & 3) * 0.75f);
                        if (lot.Depth + step > maxCap) continue;

                        Vector2 f2 = new Vector2(lot.FacadePos.x, lot.FacadePos.z);
                        Vector2 facade2D = new Vector2(lot.FacadeDir.x, lot.FacadeDir.z).normalized;
                        Vector2 back2D = -facade2D;
                        Vector2 tangent2D = new Vector2(-back2D.y, back2D.x);

                        // Grow flush from the existing rear wall, including the entire width and the last
                        // fractional strip before a river, corner or pavement. No gaps between probes.
                        Vector2 stripStart = f2 + back2D * lot.Depth;
                        // Measure from the original facade: a boundary that touched just one rear corner
                        // in the last wave must still stop us, even if the new strip starts on that boundary.
                        float extra = clearance.LimitDepth(f2, tangent2D, facade2D, lot.Width + EavesSideClearance * 2f, lot.Depth + step) - lot.Depth;
                        if (extra < 0.01f || occ.IsLotOccupied(stripStart, tangent2D, facade2D, lot.Width, extra, row.RowId, lot.LotId))
                            continue;

                        occ.AddRect(
                            stripStart + back2D * (extra * 0.5f),
                            tangent2D, lot.Width * 0.5f,
                            facade2D, extra * 0.5f,
                            OccupancyZoneKind.Lot, row.RowId, lot.LotId);
                        lot.Depth += extra;
                        lots[i] = lot;
                        anyExpanded = true;
                    }
                }

                if (!anyExpanded) break;
            }
        }

        private static int HashPos(float x, float z)
        {
            return unchecked((int)Mathf.Round(x * 10f) * 73856093 ^ (int)Mathf.Round(z * 10f) * 19349663);
        }
    }
}
