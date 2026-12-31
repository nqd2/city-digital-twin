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
        internal static List<VehicularRoadRef> CollectVehicularRoads(RoadNetworkData data, RoadWidthTaperSolver taperSolver, bool followRibbon)
            => SidewalkRoadClearanceIndex.CollectVehicularRoads(data, taperSolver, followRibbon);

        internal static bool IsPointOnVehicularRef(Vector2 p, long selfSegId, List<VehicularRoadRef> roads, float margin, long excludeSegB = -1L)
            => SidewalkRoadClearanceIndex.IsPointOnVehicularRef(p, selfSegId, roads, margin, excludeSegB);

        internal static List<ObstacleFootprint> BuildBuildingObstacles(RoadNetworkData data, IList<ObstacleFootprint> extraObstacles)
        {
            var list = new List<ObstacleFootprint>();
            if (data?.Buildings != null && data.Buildings.Count > 0)
            {
                var clearance = new BuildingClearanceMap(data);
                foreach (var b in data.Buildings)
                {
                    if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3) continue;
                    // Elevated structures (e.g. metro stations with min_height >= 2.5m) clear pedestrian headroom.
                    if (b.MinHeight >= 2.5f) continue;

                    Vector3[] footprint = clearance.Clip(b, b.FootprintLocal, out _);
                    if (footprint == null || footprint.Length < 3) continue;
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
            List<RunEndpoint> endpoints,
            bool followRibbon,
            float kerbHeight = SidewalkMetrics.KerbHeight)
        {
            int n = pts.Count;
            var fwds = new Vector3[n];
            var edgePts = new Vector3[n];
            var outDirs = new Vector3[n];
            var cumDist = new float[n];
            cumDist[0] = 0f;
            for (int i = 1; i < n; i++)
                cumDist[i] = cumDist[i - 1] + Vector3.Distance(pts[i - 1], pts[i]);
            float totalLen = cumDist[n - 1];
            bool hasTaper = taperSolver != null && taperSolver.HasTaper(selfSeg.SegmentId);

            for (int i = 0; i < n; i++)
            {
                if (followRibbon)
                {
                    Vector3 right = RoadRibbonBuilder.RightAt(pts, i);
                    outDirs[i] = -right * sideSign;
                    fwds[i] = Vector3.Cross(right, Vector3.up);
                    continue;
                }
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

            for (int i = 0; i < n; i++)
            {
                if (!followRibbon)
                {
                    Vector3 sum = outDirs[i] * 2f;
                    if (i > 0) sum += outDirs[i - 1];
                    if (i < n - 1) sum += outDirs[i + 1];
                    Vector3 d = PolylineMath2D.FlattenNormalize(sum);
                    if (d.sqrMagnitude > 0.5f) outDirs[i] = d;
                }

                float curLeft = baseLeftOff;
                float curRight = baseRightOff;
                if (hasTaper)
                {
                    taperSolver.EvaluateOffsets(selfSeg.SegmentId, cumDist[i], totalLen, baseLeftOff, baseRightOff, out curLeft, out curRight);
                }
                float roadEdgeOffset = sideSign > 0f ? curLeft : curRight;

                Vector3 kerbBase = pts[i] + outDirs[i] * roadEdgeOffset;
                // Continue the outer walk to the same cross-section as the asphalt infill.
                // Do this before subdivision so obstacle and clearance checks still apply.
                if (followRibbon && selfSeg.IsBridge && selfSeg.Layer == 1 && (i == 0 || i == n - 1) &&
                    RoadRibbonBuilder.TryGetBridgeCorner(selfSeg, i == 0, -sideSign * outDirs[i], data.Segments,
                        ChunkMeshBlueprintGenerator.DefaultMeshSpacing, out var corner) &&
                    Vector3.Dot(corner - pts[i], outDirs[i]) > 0f && (corner - kerbBase).sqrMagnitude <= 1f)
                {
                    kerbBase = corner;
                    outDirs[i] = (corner - pts[i]).normalized;
                }
                kerbBase.y = 0f;
                edgePts[i] = kerbBase;
            }

            if (followRibbon)
            {
                // Interpolate the actual straight mesh edges, not a separately sampled
                // centreline. Keep metre-scale obstacle checks even on the outside of bends.
                SubdivideKerb(ref edgePts, ref outDirs, ref fwds);
                n = edgePts.Length;
            }
            var widths = new float[n];
            var valid = new bool[n];
            bool shareMedian = followRibbon && SidewalkRoadClearanceIndex.CanShareMedian(selfSeg);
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

                bool blocked = SidewalkRoadClearanceIndex.IsPointOnVehicularRef(probeEdge, selfSeg.SegmentId, vehicularRoads, 0.08f)
                            || (!selfSeg.IsBridge && SidewalkRoadClearanceIndex.IsPointInsideWater(probeEdge, data));
                if (blocked)
                {
                    valid[i] = false;
                    continue;
                }

                Vector2 rayOrigin = kerb2 + out2 * SidewalkMetrics.KerbWidth;
                float available = shareMedian
                    ? SidewalkRoadClearanceIndex.LimitMedianWidth(kerb2, out2, targetWalkWidth, selfSeg.SegmentId, vehicularRoads)
                    : targetWalkWidth;

                float roadAvail = SidewalkRoadClearanceIndex.ComputeMaxClearanceToVehicularRoads(rayOrigin, out2, available, selfSeg.SegmentId, vehicularRoads, 0.12f);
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
                            KerbHeight = kerbHeight,
                            AlleyHalfWidth = 0f,
                            IsVirtualAnchor = false,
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
                            KerbHeight = kerbHeight,
                            AlleyHalfWidth = 0f,
                            IsVirtualAnchor = false,
                            OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, endTanOut), endOut) > 0f,
                            Used = false
                        });
                    }
                }
            }
        }

        internal static void EmitAlleyVirtualAnchors(
            RoadNetworkData data,
            IReadOnlyList<CanonicalRoadSegment> ownedSegments,
            RoadWidthTaperSolver taperSolver,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles,
            List<RunEndpoint> endpoints,
            bool followRibbon)
        {
            if (data?.Segments == null || data.Segments.Count == 0) return;

            var mainSegments = new List<CanonicalRoadSegment>();
            var mainBounds = new List<(Vector2 min, Vector2 max, float maxHalfW)>();
            var ownedSource = ownedSegments ?? data.Segments;
            for (int i = 0; i < ownedSource.Count; i++)
            {
                var seg = ownedSource[i];
                if (seg?.Polyline == null || seg.Polyline.Length < 2) continue;
                if ((followRibbon ? BridgeElevationResolver.ResolveEffectiveLayer(seg, data) : seg.Layer) != 0) continue;
                if (SidewalkMetrics.GetSidewalkWidth(seg) <= 0.1f) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float maxHalfW = Mathf.Max(leftOff, rightOff);
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                for (int k = 0; k < seg.Polyline.Length; k++)
                {
                    Vector2 p = new Vector2(seg.Polyline[k].x, seg.Polyline[k].z);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }
                float pad = maxHalfW + 2.0f;
                mainSegments.Add(seg);
                mainBounds.Add((min - new Vector2(pad, pad), max + new Vector2(pad, pad), maxHalfW));
            }
            if (mainSegments.Count == 0) return;

            for (int a = 0; a < data.Segments.Count; a++)
            {
                var alley = data.Segments[a];
                if (alley?.Polyline == null || alley.Polyline.Length < 2 || alley.IsTunnel) continue;
                if (alley.RoadClass != RoadClass.Service && alley.RoadClass != RoadClass.LivingStreet) continue;
                if (SidewalkMetrics.GetSidewalkWidth(alley) > 0.1f) continue;
                if ((followRibbon ? BridgeElevationResolver.ResolveEffectiveLayer(alley, data) : alley.Layer) != 0) continue;

                float alleyLen = PolylineMath2D.ComputePolylineLengthXZ(alley.Polyline);
                if (alleyLen < 0.5f) continue;

                RoadWidthTaperSolver.GetBaseOffsets(alley, out float aLeftBase, out float aRightBase);
                if (!followRibbon)
                    aLeftBase = aRightBase = alley.TotalWidth > 0f ? alley.TotalWidth * 0.5f : 1.4f;

                TryEmitAlleyEndAnchors(
                    alley, atStart: true, alleyLen, aLeftBase, aRightBase,
                    mainSegments, mainBounds, data, taperSolver, vehicularRoads, obstacles, endpoints);
                TryEmitAlleyEndAnchors(
                    alley, atStart: false, alleyLen, aLeftBase, aRightBase,
                    mainSegments, mainBounds, data, taperSolver, vehicularRoads, obstacles, endpoints);
            }
        }

        private static void TryEmitAlleyEndAnchors(
            CanonicalRoadSegment alley,
            bool atStart,
            float alleyLen,
            float aLeftBase,
            float aRightBase,
            List<CanonicalRoadSegment> mainSegments,
            List<(Vector2 min, Vector2 max, float maxHalfW)> mainBounds,
            RoadNetworkData data,
            RoadWidthTaperSolver taperSolver,
            List<VehicularRoadRef> vehicularRoads,
            List<ObstacleFootprint> obstacles,
            List<RunEndpoint> endpoints)
        {
            Vector3 endPos = atStart ? alley.StartPosition : alley.EndPosition;
            ulong endNodeId = atStart ? alley.StartNodeId : alley.EndNodeId;
            Vector3 awayDir = ComputeAlleyDirectionFromEnd(alley.Polyline, atStart);
            if (awayDir.sqrMagnitude < 0.5f) return;

            Vector2 end2 = new Vector2(endPos.x, endPos.z);
            CanonicalRoadSegment bestMain = null;
            Vector3 bestProj = Vector3.zero;
            Vector3 bestMainRight = Vector3.zero;
            float bestDistAlongMain = 0f;
            float bestMainTotalLen = 0f;
            float bestDistSq = float.MaxValue;
            bool bestNodeMatch = false;

            for (int m = 0; m < mainSegments.Count; m++)
            {
                var main = mainSegments[m];
                if (main.SegmentId == alley.SegmentId) continue;
                var bounds = mainBounds[m];
                if (end2.x < bounds.min.x || end2.x > bounds.max.x || end2.y < bounds.min.y || end2.y > bounds.max.y)
                    continue;

                bool nodeMatch = endNodeId != 0 && SegmentContainsNodeId(main, endNodeId);
                FindClosestPointOnPolylineXZ(main.Polyline, end2, out Vector3 proj, out Vector3 mainFwd, out float distAlong, out float totalLen, out float distSq);
                float maxMeetDist = bounds.maxHalfW + 1.5f;
                if (!nodeMatch && distSq > maxMeetDist * maxMeetDist) continue;
                if (mainFwd.sqrMagnitude < 0.5f) continue;

                Vector3 mainRightDir = PolylineMath2D.FlattenNormalize(Vector3.Cross(Vector3.up, mainFwd));
                if (Mathf.Abs(Vector3.Dot(awayDir, mainRightDir)) < 0.25f) continue;

                bool isBetter = bestMain == null
                    || (nodeMatch && !bestNodeMatch)
                    || (nodeMatch == bestNodeMatch && distSq < bestDistSq - 1e-4f)
                    || (nodeMatch == bestNodeMatch && Mathf.Abs(distSq - bestDistSq) <= 1e-4f && main.SegmentId < bestMain.SegmentId);
                if (isBetter)
                {
                    bestMain = main;
                    bestProj = proj;
                    bestMainRight = mainRightDir;
                    bestDistAlongMain = distAlong;
                    bestMainTotalLen = totalLen;
                    bestDistSq = distSq;
                    bestNodeMatch = nodeMatch;
                }
            }

            if (bestMain == null) return;

            bool onMainRight = Vector3.Dot(awayDir, bestMainRight) > 0f;
            Vector3 mainSideDir = onMainRight ? bestMainRight : -bestMainRight;
            float sinAngle = Vector3.Dot(awayDir, mainSideDir);
            if (sinAngle < 0.25f) return;

            RoadWidthTaperSolver.GetBaseOffsets(bestMain, out float mainLeftOff, out float mainRightOff);
            if (taperSolver != null && taperSolver.HasTaper(bestMain.SegmentId) && bestMainTotalLen > 0.01f)
            {
                taperSolver.EvaluateOffsets(bestMain.SegmentId, bestDistAlongMain, bestMainTotalLen,
                    mainLeftOff, mainRightOff, out mainLeftOff, out mainRightOff);
            }
            float mainEdgeOff = onMainRight ? mainRightOff : mainLeftOff;

            Vector3 alleyRight = PolylineMath2D.FlattenNormalize(Vector3.Cross(Vector3.up, awayDir));
            float leftEdgeW = atStart ? aLeftBase : aRightBase;
            float rightEdgeW = atStart ? aRightBase : aLeftBase;

            for (int sideIdx = 0; sideIdx < 2; sideIdx++)
            {
                Vector3 sideOutDir = sideIdx == 0 ? -alleyRight : alleyRight;
                float edgeW = sideIdx == 0 ? leftEdgeW : rightEdgeW;
                if (edgeW <= 0.1f) continue;

                Vector3 edgeOffset = sideOutDir * edgeW;
                float baseProj = Vector3.Dot((endPos - bestProj) + edgeOffset, mainSideDir);
                float sExit = (mainEdgeOff - baseProj) / sinAngle;
                if (sExit < 0f) sExit = 0f;

                float maxAlongAlley = alleyLen - sExit - 0.1f;
                if (maxAlongAlley < 0.25f) continue;

                float desiredR = Mathf.Clamp(edgeW * 0.6f, 1.0f, 1.4f);
                if (edgeW > 0.25f) desiredR = Mathf.Min(desiredR, edgeW);
                float r = Mathf.Min(desiredR, maxAlongAlley);

                if (obstacles != null && obstacles.Count > 0)
                {
                    Vector3 exitPt = endPos + edgeOffset + awayDir * sExit;
                    Vector2 probeOrig = new Vector2(
                        exitPt.x + sideOutDir.x * SidewalkMetrics.KerbWidth,
                        exitPt.z + sideOutDir.z * SidewalkMetrics.KerbWidth);
                    Vector2 away2 = new Vector2(awayDir.x, awayDir.z);
                    float bldAlong = ComputeMaxClearanceToObstacles(probeOrig, away2, r, obstacles, 0.05f);
                    if (bldAlong > 0.35f) r = Mathf.Min(r, bldAlong);
                    else if (bldAlong <= 0.05f) r = Mathf.Min(r, 0.5f);
                }

                float sAnchor = sExit + r;
                SamplePolylineFromEnd(alley.Polyline, atStart, sAnchor, out Vector3 centerAtAnchor, out Vector3 localAwayDir);
                if (localAwayDir.sqrMagnitude < 0.5f) localAwayDir = awayDir;

                Vector3 localRight = PolylineMath2D.FlattenNormalize(Vector3.Cross(Vector3.up, localAwayDir));
                Vector3 localOutDir = sideIdx == 0 ? -localRight : localRight;
                Vector3 anchorPos = centerAtAnchor + localOutDir * edgeW;
                anchorPos.y = 0f;

                Vector2 probe2 = new Vector2(
                    anchorPos.x + localOutDir.x * (SidewalkMetrics.KerbWidth * 0.5f),
                    anchorPos.z + localOutDir.z * (SidewalkMetrics.KerbWidth * 0.5f));
                if (SidewalkRoadClearanceIndex.IsPointInsideWater(probe2, data) ||
                    SidewalkRoadClearanceIndex.IsPointOnVehicularRef(probe2, alley.SegmentId, vehicularRoads, 0.05f))
                {
                    continue;
                }

                Vector3 tanOut = -localAwayDir;
                endpoints.Add(new RunEndpoint
                {
                    RunId = -1,
                    IsStart = atStart,
                    SegmentId = alley.SegmentId,
                    EdgePos = anchorPos,
                    TangentOut = tanOut,
                    OutDir = localOutDir,
                    WalkWidth = 0f,
                    KerbHeight = SidewalkMetrics.AlleyRampKerbHeight,
                    AlleyHalfWidth = edgeW,
                    IsVirtualAnchor = true,
                    OutIsRightOfTangent = Vector3.Dot(Vector3.Cross(Vector3.up, tanOut), localOutDir) > 0f,
                    Used = false
                });
            }
        }

        private static bool SegmentContainsNodeId(CanonicalRoadSegment seg, ulong nodeId)
        {
            if (seg.OsmNodeIds == null || nodeId == 0) return false;
            for (int i = 0; i < seg.OsmNodeIds.Length; i++)
            {
                if (seg.OsmNodeIds[i] == nodeId) return true;
            }
            return false;
        }

        private static Vector3 ComputeAlleyDirectionFromEnd(Vector3[] poly, bool atStart)
        {
            Vector3 origin = atStart ? poly[0] : poly[poly.Length - 1];
            if (atStart)
            {
                for (int i = 1; i < poly.Length; i++)
                {
                    Vector3 d = poly[i] - origin;
                    d.y = 0f;
                    if (d.sqrMagnitude >= 0.01f) return d.normalized;
                }
            }
            else
            {
                for (int i = poly.Length - 2; i >= 0; i--)
                {
                    Vector3 d = poly[i] - origin;
                    d.y = 0f;
                    if (d.sqrMagnitude >= 0.01f) return d.normalized;
                }
            }
            return Vector3.zero;
        }

        private static void FindClosestPointOnPolylineXZ(
            Vector3[] poly,
            Vector2 p,
            out Vector3 closestPt,
            out Vector3 forwardDir,
            out float distAlong,
            out float totalLen,
            out float bestDistSq)
        {
            closestPt = poly[0];
            forwardDir = Vector3.zero;
            distAlong = 0f;
            totalLen = 0f;
            bestDistSq = float.MaxValue;

            for (int i = 0; i < poly.Length - 1; i++)
            {
                Vector2 a = new Vector2(poly[i].x, poly[i].z);
                Vector2 b = new Vector2(poly[i + 1].x, poly[i + 1].z);
                Vector2 ab = b - a;
                float lenSq = ab.sqrMagnitude;
                float len = lenSq > 1e-8f ? Mathf.Sqrt(lenSq) : 0f;
                float t = lenSq > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq) : 0f;
                Vector2 proj = a + ab * t;
                float dSq = (p - proj).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    closestPt = new Vector3(proj.x, 0f, proj.y);
                    forwardDir = len > 1e-4f ? new Vector3(ab.x / len, 0f, ab.y / len) : Vector3.zero;
                    distAlong = totalLen + t * len;
                }
                totalLen += len;
            }
        }

        private static void SamplePolylineFromEnd(
            Vector3[] poly,
            bool atStart,
            float targetDist,
            out Vector3 position,
            out Vector3 awayDir)
        {
            float remaining = Mathf.Max(0f, targetDist);
            if (atStart)
            {
                position = poly[0];
                awayDir = Vector3.zero;
                for (int i = 1; i < poly.Length; i++)
                {
                    Vector3 a = poly[i - 1];
                    Vector3 b = poly[i];
                    Vector3 seg = b - a;
                    seg.y = 0f;
                    float len = seg.magnitude;
                    if (len < 1e-4f) continue;
                    awayDir = seg / len;
                    if (remaining <= len)
                    {
                        position = a + awayDir * remaining;
                        position.y = 0f;
                        return;
                    }
                    remaining -= len;
                    position = b;
                }
                position.y = 0f;
            }
            else
            {
                position = poly[poly.Length - 1];
                awayDir = Vector3.zero;
                for (int i = poly.Length - 2; i >= 0; i--)
                {
                    Vector3 a = poly[i + 1];
                    Vector3 b = poly[i];
                    Vector3 seg = b - a;
                    seg.y = 0f;
                    float len = seg.magnitude;
                    if (len < 1e-4f) continue;
                    awayDir = seg / len;
                    if (remaining <= len)
                    {
                        position = a + awayDir * remaining;
                        position.y = 0f;
                        return;
                    }
                    remaining -= len;
                    position = b;
                }
                position.y = 0f;
            }
        }

        private static void SubdivideKerb(ref Vector3[] edge, ref Vector3[] outward, ref Vector3[] forward)
        {
            int Steps(int i, Vector3[] points) => Mathf.Max(1, Mathf.CeilToInt(
                Vector3.Distance(points[i - 1], points[i]) / SidewalkMetrics.SampleSpacing - 0.001f));
            int count = 1;
            for (int i = 1; i < edge.Length; i++) count += Steps(i, edge);
            if (count == edge.Length) return;

            var points = new Vector3[count];
            var dirs = new Vector3[count];
            var tangents = new Vector3[count];
            points[0] = edge[0];
            dirs[0] = outward[0];
            tangents[0] = forward[0];
            int index = 1;
            for (int i = 1; i < edge.Length; i++)
            {
                int steps = Steps(i, edge);
                for (int j = 1; j <= steps; j++, index++)
                {
                    float t = j / (float)steps;
                    points[index] = Vector3.Lerp(edge[i - 1], edge[i], t);
                    dirs[index] = Vector3.Lerp(outward[i - 1], outward[i], t).normalized;
                    tangents[index] = Vector3.Lerp(forward[i - 1], forward[i], t).normalized;
                }
            }
            edge = points;
            outward = dirs;
            forward = tangents;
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
                if (!SidewalkRoadClearanceIndex.IsPointOnOtherRoad(new Vector2(point.x, point.z), path.SegmentId, data, wideRoadsOnly: true))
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
                    SidewalkRoadClearanceIndex.IsPointOnVehicularRoad(pCenter, path.SegmentId, data, margin) ||
                    SidewalkRoadClearanceIndex.IsPointOnVehicularRoad(pLeft, path.SegmentId, data, margin) ||
                    SidewalkRoadClearanceIndex.IsPointOnVehicularRoad(pRight, path.SegmentId, data, margin);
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
    }
}
