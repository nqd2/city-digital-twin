using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Clean-room compiler converting a map-agnostic TrafficMapDescriptor (or ITrafficMapSource)
    /// into an unmanaged, Burst-ready TrafficGraphData with precomputed lane routing, Bezier junction curves,
    /// 2D conflict masks, adjacent lane links, and heading-clustered signal approach groups.
    /// </summary>
    public static class TrafficGraphBuilder
    {
        public static bool IsNonVehicularRoadClass(TrafficRoadClass rc)
        {
            return rc == TrafficRoadClass.Footway ||
                   rc == TrafficRoadClass.Pedestrian ||
                   rc == TrafficRoadClass.Cycleway;
        }

        public static TrafficGraphData Build(ITrafficMapSource mapSource, Allocator allocator = Allocator.Persistent)
        {
            if (mapSource == null)
            {
                throw new ArgumentNullException(nameof(mapSource), "Cannot build TrafficGraphData from null ITrafficMapSource.");
            }
            return Build(mapSource.BuildMapDescriptor(), allocator);
        }

        public static TrafficGraphData Build(TrafficMapDescriptor mapDescriptor, Allocator allocator = Allocator.Persistent)
        {
            if (mapDescriptor == null)
            {
                throw new ArgumentNullException(nameof(mapDescriptor), "Cannot build TrafficGraphData from null TrafficMapDescriptor.");
            }

            mapDescriptor.BuildIndexes();

            int laneCount = mapDescriptor.Lanes != null ? mapDescriptor.Lanes.Count : 0;
            int segCount = mapDescriptor.Segments != null ? mapDescriptor.Segments.Count : 0;
            int juncCount = mapDescriptor.Junctions != null ? mapDescriptor.Junctions.Count : 0;

            // 1. Build fast ID -> contiguous index maps
            var laneIdToIndex = new Dictionary<string, int>(laneCount);
            for (int i = 0; i < laneCount; i++)
            {
                var lane = mapDescriptor.Lanes[i];
                if (lane != null && !string.IsNullOrEmpty(lane.LaneId))
                {
                    laneIdToIndex[lane.LaneId] = i;
                }
            }

            var segmentIdToIndex = new Dictionary<long, int>(segCount);
            for (int i = 0; i < segCount; i++)
            {
                var seg = mapDescriptor.Segments[i];
                if (seg != null)
                {
                    segmentIdToIndex[seg.SegmentId] = i;
                }
            }

            var laneToDownstreamJunc = new Dictionary<int, int>(laneCount);
            var laneToUpstreamJunc = new Dictionary<int, int>(laneCount);
            var juncTurnLookup = new Dictionary<(int fromLane, int toLane), TrafficTurnConnectionDescriptor>();
            var laneAllowedConnTargets = new List<int>[laneCount];

            for (int j = 0; j < juncCount; j++)
            {
                var junc = mapDescriptor.Junctions[j];
                if (junc == null) continue;

                if (junc.IncomingLaneIds != null)
                {
                    foreach (var lId in junc.IncomingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            laneToDownstreamJunc[lIdx] = j;
                        }
                    }
                }

                if (junc.OutgoingLaneIds != null)
                {
                    foreach (var lId in junc.OutgoingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx))
                        {
                            laneToUpstreamJunc[lIdx] = j;
                        }
                    }
                }

                if (junc.TurnConnections != null)
                {
                    foreach (var conn in junc.TurnConnections)
                    {
                        if (conn == null) continue;
                        if (laneIdToIndex.TryGetValue(conn.FromLaneId, out int fIdx) &&
                            laneIdToIndex.TryGetValue(conn.ToLaneId, out int tIdx))
                        {
                            juncTurnLookup[(fIdx, tIdx)] = conn;
                            if (conn.IsAllowed)
                            {
                                if (laneAllowedConnTargets[fIdx] == null)
                                {
                                    laneAllowedConnTargets[fIdx] = new List<int>(4);
                                }
                                laneAllowedConnTargets[fIdx].Add(tIdx);
                            }
                        }
                    }
                }
            }

            // 2. Group lanes by (ParentSegmentId, TravelDirection) to compute AdjacentLeft / AdjacentRight & lane rank
            var laneIsNonVehicular = new bool[laneCount];
            var adjLeft = new int[laneCount];
            var adjRight = new int[laneCount];
            var laneRankInGroup = new int[laneCount];
            var laneGroupCount = new int[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                adjLeft[i] = -1;
                adjRight[i] = -1;
                laneRankInGroup[i] = 0;
                laneGroupCount[i] = 1;

                var l = mapDescriptor.Lanes[i];
                if (l != null && mapDescriptor.TryGetSegment(l.ParentSegmentId, out var seg) && seg != null)
                {
                    laneIsNonVehicular[i] = IsNonVehicularRoadClass(seg.RoadClass);
                }
            }

            var segDirGroups = new Dictionary<(long segId, int dir), List<int>>();
            for (int i = 0; i < laneCount; i++)
            {
                var l = mapDescriptor.Lanes[i];
                if (l == null || laneIsNonVehicular[i]) continue;
                var key = (l.ParentSegmentId, l.TravelDirection >= 0 ? 1 : -1);
                if (!segDirGroups.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    segDirGroups[key] = list;
                }
                list.Add(i);
            }

            foreach (var kv in segDirGroups)
            {
                var group = kv.Value;
                if (group.Count <= 1)
                {
                    if (group.Count == 1)
                    {
                        laneRankInGroup[group[0]] = 0;
                        laneGroupCount[group[0]] = 1;
                    }
                    continue;
                }

                // Sort lanes geometrically from left to right relative to travel forward direction
                var refLane = mapDescriptor.Lanes[group[0]];
                float3 fwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(refLane));
                float3 rightAxis = new float3(fwd.z, 0f, -fwd.x); // Unity left-handed Y-up: cross(up, fwd) = (fwd.z, 0, -fwd.x)
                float3 origin = TrafficGeometryMath.ResolveEntryPosition(refLane);

                group.Sort((a, b) =>
                {
                    float projA = math.dot(TrafficGeometryMath.ResolveEntryPosition(mapDescriptor.Lanes[a]) - origin, rightAxis);
                    float projB = math.dot(TrafficGeometryMath.ResolveEntryPosition(mapDescriptor.Lanes[b]) - origin, rightAxis);
                    int cmp = projA.CompareTo(projB);
                    return cmp != 0 ? cmp : mapDescriptor.Lanes[a].RelativeLaneIndex.CompareTo(mapDescriptor.Lanes[b].RelativeLaneIndex);
                });

                for (int k = 0; k < group.Count; k++)
                {
                    int cur = group[k];
                    laneRankInGroup[cur] = k;
                    laneGroupCount[cur] = group.Count;
                    if (k > 0) adjLeft[cur] = group[k - 1];
                    if (k + 1 < group.Count) adjRight[cur] = group[k + 1];
                }
            }

            // 3. Cluster incoming lanes at each junction into opposing ApproachGroups (0..3)
            var laneApproachGroup = new byte[laneCount];
            var junctionPhaseCount = new int[juncCount];
            var junctionIncomingList = new List<int>[juncCount];
            var junctionOutgoingList = new List<int>[juncCount];

            for (int j = 0; j < juncCount; j++)
            {
                var junc = mapDescriptor.Junctions[j];
                var inc = new List<int>();
                var outg = new List<int>();
                junctionIncomingList[j] = inc;
                junctionOutgoingList[j] = outg;

                if (junc?.IncomingLaneIds != null)
                {
                    foreach (var lId in junc.IncomingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx) && !laneIsNonVehicular[lIdx])
                        {
                            inc.Add(lIdx);
                        }
                    }
                }

                if (junc?.OutgoingLaneIds != null)
                {
                    foreach (var lId in junc.OutgoingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) && laneIdToIndex.TryGetValue(lId, out int lIdx) && !laneIsNonVehicular[lIdx])
                        {
                            outg.Add(lIdx);
                        }
                    }
                }

                if (inc.Count == 0)
                {
                    junctionPhaseCount[j] = 1;
                    continue;
                }

                // Group opposing approaches (heading mod PI within ~38 degrees) into the same phase group
                var axisAngles = new List<float>(4);
                for (int k = 0; k < inc.Count; k++)
                {
                    int lIdx = inc[k];
                    float3 dir = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveExitForward(mapDescriptor.Lanes[lIdx]));
                    float angle = math.atan2(dir.z, dir.x); // [-PI, PI]
                    // Fold opposite directions onto the same axis [0, PI)
                    float axisAngle = angle < 0f ? angle + math.PI : angle;
                    if (axisAngle >= math.PI) axisAngle -= math.PI;

                    int matchedGroup = -1;
                    float bestDiff = math.radians(38f);
                    for (int g = 0; g < axisAngles.Count; g++)
                    {
                        float diff = TrafficGeometryMath.AngularDiffModPi(axisAngle, axisAngles[g]);
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            matchedGroup = g;
                        }
                    }

                    if (matchedGroup < 0)
                    {
                        if (axisAngles.Count < 4)
                        {
                            matchedGroup = axisAngles.Count;
                            axisAngles.Add(axisAngle);
                        }
                        else
                        {
                            // Assign to closest existing group
                            float minD = float.MaxValue;
                            for (int g = 0; g < axisAngles.Count; g++)
                            {
                                float diff = TrafficGeometryMath.AngularDiffModPi(axisAngle, axisAngles[g]);
                                if (diff < minD)
                                {
                                    minD = diff;
                                    matchedGroup = g;
                                }
                            }
                        }
                    }

                    laneApproachGroup[lIdx] = (byte)math.clamp(matchedGroup, 0, 3);
                }

                junctionPhaseCount[j] = math.max(1, axisAngles.Count);
            }

            // 4. Build flattened Lane Centerlines (with perpendicular multi-lane kerb trimming) & Legal Transitions + Bezier Curves
            var allCenterlinePts = new List<float3>(laneCount * 6);
            var allCenterlineCum = new List<float>(laneCount * 6);
            var allTransitions = new List<LaneTransition>(laneCount * 2);
            var allCurvePts = new List<float3>(laneCount * 14);
            var allCurveCum = new List<float>(laneCount * 14);

            var laneTransStart = new int[laneCount];
            var laneTransCount = new int[laneCount];
            var laneCenterStart = new int[laneCount];
            var laneCenterCount = new int[laneCount];
            var laneActualLength = new float[laneCount];
            var effectiveEntryPos = new float3[laneCount];
            var effectiveExitPos = new float3[laneCount];
            var effectiveEntryFwd = new float3[laneCount];
            var effectiveExitFwd = new float3[laneCount];

            var juncTransLists = new List<int>[juncCount];
            for (int j = 0; j < juncCount; j++)
            {
                juncTransLists[j] = new List<int>();
            }

            // Pass 4a: Build and trim all lane centerlines first so transition curves connect exact trimmed endpoints
            var rawLaneLengths = new float[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                var l = mapDescriptor.Lanes[i];
                if (l == null) continue;
                if (l.CenterlinePoints != null && l.CenterlinePoints.Count >= 2)
                {
                    float len = 0f;
                    float3 prev = (float3)l.CenterlinePoints[0];
                    for (int p = 1; p < l.CenterlinePoints.Count; p++)
                    {
                        float3 cur = (float3)l.CenterlinePoints[p];
                        len += math.distance(prev, cur);
                        prev = cur;
                    }
                    rawLaneLengths[i] = math.max(0.1f, len);
                }
                else
                {
                    rawLaneLengths[i] = math.max(0.1f, math.distance(
                        TrafficGeometryMath.ResolveEntryPosition(l),
                        TrafficGeometryMath.ResolveExitPosition(l)));
                }
            }

            var tempPts = new List<float3>(16);
            var tempCum = new List<float>(16);
            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = mapDescriptor.Lanes[i];
                laneCenterStart[i] = allCenterlinePts.Count;

                tempPts.Clear();
                tempCum.Clear();
                float rawLen;
                if (srcLane.CenterlinePoints != null && srcLane.CenterlinePoints.Count >= 2)
                {
                    float cum = 0f;
                    float3 prev = (float3)srcLane.CenterlinePoints[0];
                    tempPts.Add(prev);
                    tempCum.Add(0f);
                    for (int p = 1; p < srcLane.CenterlinePoints.Count; p++)
                    {
                        float3 cur = (float3)srcLane.CenterlinePoints[p];
                        cum += math.distance(prev, cur);
                        tempPts.Add(cur);
                        tempCum.Add(cum);
                        prev = cur;
                    }
                    rawLen = math.max(0.1f, cum);
                }
                else
                {
                    float3 p0 = TrafficGeometryMath.ResolveEntryPosition(srcLane);
                    float3 p1 = TrafficGeometryMath.ResolveExitPosition(srcLane);
                    float d = math.max(0.1f, math.distance(p0, p1));
                    tempPts.Add(p0);
                    tempCum.Add(0f);
                    tempPts.Add(p1);
                    tempCum.Add(d);
                    rawLen = d;
                }

                float tailTrim = 0f;
                float headTrim = 0f;
                if (!laneIsNonVehicular[i] && rawLen > 2.5f)
                {
                    float3 rawExitPos = tempPts[tempPts.Count - 1];
                    float3 rawExitFwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveExitForward(srcLane));
                    if (laneToDownstreamJunc.TryGetValue(i, out int djTrim) && djTrim >= 0 && djTrim < juncCount)
                    {
                        tailTrim = TrafficJunctionAnalyzer.ComputeJunctionSetback(
                            i, rawExitPos, rawExitFwd, isTailTrim: true, djTrim,
                            mapDescriptor, laneIsNonVehicular, junctionIncomingList, junctionOutgoingList);
                    }

                    float3 rawEntryPos = tempPts[0];
                    float3 rawEntryFwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(srcLane));
                    if (laneToUpstreamJunc.TryGetValue(i, out int ujTrim) && ujTrim >= 0 && ujTrim < juncCount)
                    {
                        headTrim = TrafficJunctionAnalyzer.ComputeJunctionSetback(
                            i, rawEntryPos, rawEntryFwd, isTailTrim: false, ujTrim,
                            mapDescriptor, laneIsNonVehicular, junctionIncomingList, junctionOutgoingList);
                    }

                    // Proportionally cap combined trim so short segments always preserve usable length
                    float minKeepLen = math.min(rawLen * 0.35f, 3.0f);
                    float maxTotalTrim = math.max(0f, rawLen - minKeepLen);
                    float totalTrim = tailTrim + headTrim;
                    if (totalTrim > maxTotalTrim && totalTrim > 1e-4f)
                    {
                        float scale = maxTotalTrim / totalTrim;
                        tailTrim *= scale;
                        headTrim *= scale;
                    }
                }

                if (tailTrim > 0.25f || headTrim > 0.25f)
                {
                    TrafficGeometryMath.AppendTrimmedPolyline(
                        tempPts, tempCum, headTrim, rawLen - tailTrim,
                        allCenterlinePts, allCenterlineCum,
                        out laneCenterCount[i], out laneActualLength[i],
                        out effectiveEntryPos[i], out effectiveExitPos[i],
                        out effectiveEntryFwd[i], out effectiveExitFwd[i]);
                }
                else
                {
                    for (int p = 0; p < tempPts.Count; p++)
                    {
                        allCenterlinePts.Add(tempPts[p]);
                        allCenterlineCum.Add(tempCum[p]);
                    }
                    laneCenterCount[i] = tempPts.Count;
                    laneActualLength[i] = rawLen;
                    effectiveEntryPos[i] = tempPts[0];
                    effectiveExitPos[i] = tempPts[tempPts.Count - 1];
                    effectiveEntryFwd[i] = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(srcLane));
                    effectiveExitFwd[i] = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveExitForward(srcLane));
                }

                // Smooth lateral taper for wide-to-narrow same-axis lane merges (e.g. 6 lanes -> 3 lanes at J#64):
                // shift outer lane centerlines smoothly over the last 25-35m toward the continuing downstream lane
                // so vehicles track inside the tapered kerb line instead of clipping the narrow carriageway edge.
                if (!laneIsNonVehicular[i] && laneGroupCount[i] >= 2 && laneActualLength[i] >= 12.0f &&
                    laneToDownstreamJunc.TryGetValue(i, out int djTaper) && djTaper >= 0 && djTaper < juncCount)
                {
                    ApplySameAxisWidthTaperToLane(
                        i, djTaper, mapDescriptor, laneIdToIndex, laneIsNonVehicular,
                        laneGroupCount, junctionOutgoingList,
                        laneCenterStart[i], ref laneCenterCount[i], ref laneActualLength[i],
                        allCenterlinePts, allCenterlineCum,
                        ref effectiveExitPos[i], ref effectiveExitFwd[i]);
                }
            }

            // Pass 4b: Build legal transitions & Bezier curves using trimmed endpoints
            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = mapDescriptor.Lanes[i];

                // Legal transitions out of lane i (emit 0 transitions for non-vehicular paths)
                laneTransStart[i] = allTransitions.Count;
                if (laneIsNonVehicular[i])
                {
                    laneTransCount[i] = 0;
                    continue;
                }

                int downstreamJunc = laneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1;
                ulong viaJunctionId = (downstreamJunc >= 0 && downstreamJunc < juncCount)
                    ? mapDescriptor.Junctions[downstreamJunc].JunctionId
                    : 0UL;
                ulong viaNodeId = (downstreamJunc >= 0 && downstreamJunc < juncCount)
                    ? mapDescriptor.Junctions[downstreamJunc].OsmNodeId
                    : 0UL;

                mapDescriptor.TryGetSegment(srcLane.ParentSegmentId, out var srcSeg);
                sbyte srcLayer = srcSeg != null ? srcSeg.Layer : srcLane.Layer;

                // Gather candidate target indices from both SuccessorLaneIds and allowed junction TurnConnections
                var candidateTargets = new List<int>(4);
                var seenTargets = new HashSet<int>();
                if (srcLane.SuccessorLaneIds != null)
                {
                    for (int s = 0; s < srcLane.SuccessorLaneIds.Count; s++)
                    {
                        var succId = srcLane.SuccessorLaneIds[s];
                        if (!string.IsNullOrEmpty(succId) && laneIdToIndex.TryGetValue(succId, out int tIdx))
                        {
                            if (tIdx != i && !laneIsNonVehicular[tIdx] && seenTargets.Add(tIdx))
                            {
                                candidateTargets.Add(tIdx);
                            }
                        }
                    }
                }
                if (laneAllowedConnTargets[i] != null)
                {
                    var connTargets = laneAllowedConnTargets[i];
                    for (int c = 0; c < connTargets.Count; c++)
                    {
                        int tIdx = connTargets[c];
                        if (tIdx != i && !laneIsNonVehicular[tIdx] && seenTargets.Add(tIdx))
                        {
                            candidateTargets.Add(tIdx);
                        }
                    }
                }

                if (candidateTargets.Count > 0)
                {
                    // Collect all legal successor candidates first, splitting non-U-turn vs U-turn candidates
                    var rawLegalNonUturn = new List<(int targetIdx, TrafficLaneDescriptor dstLane, TrafficSegmentDescriptor dstSeg, TrafficTurnConnectionDescriptor conn, TurnKind turnKind, float headingDot, float chord)>();
                    var rawUturns = new List<(int targetIdx, TrafficLaneDescriptor dstLane, TrafficSegmentDescriptor dstSeg, TrafficTurnConnectionDescriptor conn, TurnKind turnKind, float headingDot, float chord)>();

                    float3 srcExitPos = effectiveExitPos[i];
                    float3 srcExitFwd = effectiveExitFwd[i];

                    for (int c = 0; c < candidateTargets.Count; c++)
                    {
                        int targetIdx = candidateTargets[c];
                        if (laneIsNonVehicular[targetIdx])
                            continue;

                        var dstLane = mapDescriptor.Lanes[targetIdx];
                        mapDescriptor.TryGetSegment(dstLane.ParentSegmentId, out var dstSeg);
                        sbyte dstLayer = dstSeg != null ? dstSeg.Layer : dstLane.Layer;

                        // Enforce grade separation
                        if (srcLayer != dstLayer)
                            continue;

                        // Respect explicit disallow on junction turn connection
                        if (juncTurnLookup.TryGetValue((i, targetIdx), out var conn) && conn != null && !conn.IsAllowed)
                            continue;

                        // Enforce turn restrictions (segment/junction IDs and OSM way/node IDs)
                        if (TrafficJunctionAnalyzer.IsTransitionBanned(
                                srcLane.ParentSegmentId, viaJunctionId, dstLane.ParentSegmentId,
                                srcLane.OsmWayId, viaNodeId, dstLane.OsmWayId,
                                mapDescriptor.Restrictions))
                            continue;

                        TurnKind turnKind = TrafficJunctionAnalyzer.ClassifyTurn(srcLane, dstLane, conn);
                        float3 dstEntryPos = effectiveEntryPos[targetIdx];
                        float3 dstEntryFwd = effectiveEntryFwd[targetIdx];
                        float headingDot = math.dot(srcExitFwd, dstEntryFwd);
                        float chord = math.distance(srcExitPos, dstEntryPos);

                        bool isSameSegUturn = (srcLane.ParentSegmentId == dstLane.ParentSegmentId) ||
                                              (turnKind == TurnKind.UTurn) ||
                                              (headingDot < -0.70f);

                        if (isSameSegUturn)
                        {
                            rawUturns.Add((targetIdx, dstLane, dstSeg, conn, turnKind, headingDot, chord));
                        }
                        else
                        {
                            rawLegalNonUturn.Add((targetIdx, dstLane, dstSeg, conn, turnKind, headingDot, chord));
                        }
                    }

                    // Build final accepted transition list with lane-to-lane discipline pruning
                    var accepted = new List<(int targetIdx, TrafficLaneDescriptor dstLane, TrafficSegmentDescriptor dstSeg, TrafficTurnConnectionDescriptor conn, TurnKind turnKind)>();
                    int srcRank = laneRankInGroup[i];
                    int srcCount = laneGroupCount[i];
                    bool hasExplicitTurnRestriction = srcLane.AllowedTurnMask != 0u && srcLane.AllowedTurnMask != 0xFFu;
                    bool hasExplicitLeftTag = hasExplicitTurnRestriction && (srcLane.AllowedTurnMask & ((1u << 1) | (1u << 3) | (1u << 5))) != 0u;
                    bool hasExplicitRightTag = hasExplicitTurnRestriction && (srcLane.AllowedTurnMask & ((1u << 2) | (1u << 4) | (1u << 6))) != 0u;

                    if (rawLegalNonUturn.Count > 0)
                    {
                        for (int c = 0; c < rawLegalNonUturn.Count; c++)
                        {
                            var cand = rawLegalNonUturn[c];
                            int dstRank = laneRankInGroup[cand.targetIdx];
                            int dstCount = laneGroupCount[cand.targetIdx];

                            if (cand.turnKind == TurnKind.Straight)
                            {
                                if (srcCount >= 2 && dstCount >= 2)
                                {
                                    float ratio = srcRank / (float)(srcCount - 1);
                                    float expectedRank = ratio * (dstCount - 1);
                                    float maxDev = srcCount == dstCount ? 0.01f : 0.65f;
                                    if (math.abs(dstRank - expectedRank) > maxDev)
                                        continue;
                                }
                            }
                            else if (cand.turnKind == TurnKind.Left)
                            {
                                if (srcCount >= 2 && !hasExplicitLeftTag)
                                {
                                    bool allowedFromLeft = (srcRank == 0) || (srcCount >= 4 && srcRank <= 1);
                                    if (!allowedFromLeft)
                                        continue;
                                }

                                if (dstCount >= 2)
                                {
                                    // Nearest-lane merge discipline: turning from a 1-lane link or leftmost lane
                                    // merges strictly into leftmost target lane (0); a second left-turn lane may use rank <= 1.
                                    int maxTargetRank = (srcCount >= 2 && srcRank > 0) ? 1 : 0;
                                    if (dstRank > maxTargetRank)
                                        continue;
                                }
                            }
                            else if (cand.turnKind == TurnKind.Right)
                            {
                                if (srcCount >= 2 && !hasExplicitRightTag)
                                {
                                    bool allowedFromRight = (srcRank == srcCount - 1) || (srcCount >= 4 && srcRank >= srcCount - 2);
                                    if (!allowedFromRight)
                                        continue;
                                }

                                if (dstCount >= 2)
                                {
                                    // Nearest-lane merge discipline: turning from a 1-lane link or rightmost lane
                                    // merges strictly into rightmost target lane (dstCount - 1).
                                    int minTargetRank = (srcCount >= 2 && srcRank < srcCount - 1) ? (dstCount - 2) : (dstCount - 1);
                                    if (dstRank < minTargetRank)
                                        continue;
                                }
                            }

                            accepted.Add((cand.targetIdx, cand.dstLane, cand.dstSeg, cand.conn, cand.turnKind));
                        }

                        // Dead-end safety fallback: if lane-discipline pruning removed all candidates,
                        // restore the single best-aligned candidate from rawLegalNonUturn.
                        if (accepted.Count == 0)
                        {
                            int bestIdx = 0;
                            float bestScore = float.NegativeInfinity;
                            for (int c = 0; c < rawLegalNonUturn.Count; c++)
                            {
                                var cand = rawLegalNonUturn[c];
                                int dstRank = laneRankInGroup[cand.targetIdx];
                                int dstCount = laneGroupCount[cand.targetIdx];
                                float srcRatio = srcCount > 1 ? srcRank / (float)(srcCount - 1) : 0.5f;
                                float dstRatio = dstCount > 1 ? dstRank / (float)(dstCount - 1) : 0.5f;
                                float rankPenalty = math.abs(srcRatio - dstRatio);
                                float score = cand.headingDot - rankPenalty * 0.5f;
                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    bestIdx = c;
                                }
                            }
                            var fb = rawLegalNonUturn[bestIdx];
                            accepted.Add((fb.targetIdx, fb.dstLane, fb.dstSeg, fb.conn, fb.turnKind));
                        }
                    }
                    else
                    {
                        // Only allow U-turns at true dead-ends with wide chord (>= 8m) across distinct segments
                        for (int c = 0; c < rawUturns.Count; c++)
                        {
                            var cand = rawUturns[c];
                            if (cand.chord >= 8.0f && srcLane.ParentSegmentId != cand.dstLane.ParentSegmentId)
                            {
                                accepted.Add((cand.targetIdx, cand.dstLane, cand.dstSeg, cand.conn, cand.turnKind));
                            }
                        }
                    }

                    for (int c = 0; c < accepted.Count; c++)
                    {
                        var cand = accepted[c];

                        int curveStart = allCurvePts.Count;
                        float curveLen = TrafficGeometryMath.AppendTransitionCurve(
                            effectiveExitPos[i], effectiveExitFwd[i],
                            effectiveEntryPos[cand.targetIdx], effectiveEntryFwd[cand.targetIdx],
                            cand.conn, allCurvePts, allCurveCum);
                        int curveCount = allCurvePts.Count - curveStart;

                        bool isRoundabout = srcLane.IsRoundabout || (srcSeg != null && srcSeg.IsRoundabout);
                        byte priorityRank = TrafficJunctionAnalyzer.ComputePriorityRank(
                            srcSeg, isRoundabout,
                            downstreamJunc >= 0 ? mapDescriptor.Junctions[downstreamJunc] : null,
                            cand.turnKind);

                        int transIdx = allTransitions.Count;
                        int localIdx = -1;
                        if (downstreamJunc >= 0 && downstreamJunc < juncCount)
                        {
                            localIdx = juncTransLists[downstreamJunc].Count;
                            juncTransLists[downstreamJunc].Add(transIdx);
                        }

                        allTransitions.Add(new LaneTransition
                        {
                            TransitionIndex = transIdx,
                            FromLaneIndex = i,
                            ToLaneIndex = cand.targetIdx,
                            JunctionIndex = downstreamJunc,
                            LocalJunctionTransitionIndex = localIdx,
                            TurnType = (byte)cand.turnKind,
                            ApproachGroup = laneApproachGroup[i],
                            PriorityRank = priorityRank,
                            CurvePointStart = curveStart,
                            CurvePointCount = curveCount,
                            CurveLength = curveLen,
                            ConflictMask = 0UL
                        });
                    }
                }

                laneTransCount[i] = allTransitions.Count - laneTransStart[i];
            }

            // 5. Precompute 2D ConflictMask between transitions within each junction
            TrafficJunctionAnalyzer.PopulateConflictMasks(juncCount, juncTransLists, allTransitions, allCurvePts);

            // 6. Populate unmanaged TrafficGraphData arrays
            var graph = new TrafficGraphData
            {
                OriginLatitude = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginLatitude : 0.0,
                OriginLongitude = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginLongitude : 0.0,
                OriginElevation = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.OriginElevation : 0.0,
                ScaleCorrection = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.ScaleCorrection : 1.0f,
                BoundsMin = mapDescriptor.Metadata != null ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.min : float3.zero,
                BoundsMax = mapDescriptor.Metadata != null ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.max : float3.zero,
                SegmentCount = segCount,
                Lanes = new NativeArray<LaneData>(laneCount, allocator),
                LaneCenterlinePoints = new NativeArray<float3>(allCenterlinePts.Count, allocator),
                LaneCenterlineCumDist = new NativeArray<float>(allCenterlineCum.Count, allocator),
                Transitions = new NativeArray<LaneTransition>(allTransitions.Count, allocator),
                TransitionCurvePoints = new NativeArray<float3>(allCurvePts.Count, allocator),
                TransitionCurveCumDist = new NativeArray<float>(allCurveCum.Count, allocator),
                Junctions = new NativeArray<JunctionData>(juncCount, allocator)
            };

            for (int i = 0; i < allCenterlinePts.Count; i++)
            {
                graph.LaneCenterlinePoints[i] = allCenterlinePts[i];
                graph.LaneCenterlineCumDist[i] = allCenterlineCum[i];
            }

            for (int i = 0; i < allTransitions.Count; i++)
            {
                graph.Transitions[i] = allTransitions[i];
            }

            for (int i = 0; i < allCurvePts.Count; i++)
            {
                graph.TransitionCurvePoints[i] = allCurvePts[i];
                graph.TransitionCurveCumDist[i] = allCurveCum[i];
            }

            // Flatten junction incoming lanes and transition lists
            var flatJuncInc = new List<int>();
            var flatJuncTrans = new List<int>();
            int signaledCount = 0;

            for (int j = 0; j < juncCount; j++)
            {
                var srcJunc = mapDescriptor.Junctions[j];
                int incStart = flatJuncInc.Count;
                flatJuncInc.AddRange(junctionIncomingList[j]);

                int trStart = flatJuncTrans.Count;
                flatJuncTrans.AddRange(juncTransLists[j]);

                int signalIndex = -1;
                if (srcJunc.ControlKind == TrafficControlKind.TrafficSignal && junctionIncomingList[j].Count > 0)
                {
                    signalIndex = signaledCount++;
                }

                // Find closest same-layer nearby junction within 16m (for complex multi-node intersections)
                int nearbyJunc = -1;
                float bestNearbySq = 16f * 16f;
                float3 jPos = (float3)srcJunc.Position;
                for (int o = 0; o < juncCount; o++)
                {
                    if (o == j) continue;
                    var otherJ = mapDescriptor.Junctions[o];
                    if (otherJ == null || otherJ.Layer != srcJunc.Layer) continue;
                    float dSq = math.distancesq(jPos.xz, ((float3)otherJ.Position).xz);
                    if (dSq < bestNearbySq)
                    {
                        bestNearbySq = dSq;
                        nearbyJunc = o;
                    }
                }

                graph.Junctions[j] = new JunctionData
                {
                    JunctionIndex = j,
                    JunctionId = srcJunc.JunctionId,
                    OsmNodeId = srcJunc.OsmNodeId,
                    Position = jPos,
                    Layer = srcJunc.Layer,
                    ControlType = (byte)srcJunc.ControlKind,
                    SignalCycleTime = srcJunc.SignalCycleTime > 0f ? srcJunc.SignalCycleTime : 60f,
                    SignalIndex = signalIndex,
                    PhaseCount = junctionPhaseCount[j],
                    TransitionStart = trStart,
                    TransitionCount = juncTransLists[j].Count,
                    IncomingLaneStart = incStart,
                    IncomingLaneCount = junctionIncomingList[j].Count,
                    NearbyJunctionIndex = nearbyJunc
                };
            }

            graph.SignaledJunctionCount = signaledCount;
            graph.JunctionIncomingLanes = new NativeArray<int>(flatJuncInc.Count, allocator);
            for (int i = 0; i < flatJuncInc.Count; i++) graph.JunctionIncomingLanes[i] = flatJuncInc[i];

            graph.JunctionTransitionIndices = new NativeArray<int>(flatJuncTrans.Count, allocator);
            for (int i = 0; i < flatJuncTrans.Count; i++) graph.JunctionTransitionIndices[i] = flatJuncTrans[i];

            // Build LaneData + Boundary / Drivable / CoreDrivable sets
            var boundaryEntries = new List<int>();
            var boundaryExits = new List<int>();
            var outerBoundaryEntries = new List<int>();
            var outerBoundaryExits = new List<int>();
            var drivable = new List<int>(laneCount);
            var coreDrivable = new List<int>(laneCount);
            float maxNetSpeed = 10f;
            float reqRadius = mapDescriptor.Metadata != null ? mapDescriptor.Metadata.RadiusMeters : 0f;
            float coreLimitSq = reqRadius > 1f ? (reqRadius * 1.15f) * (reqRadius * 1.15f) : float.MaxValue;
            float outerRimMinDistSq = reqRadius > 1f ? (reqRadius * 0.80f) * (reqRadius * 0.80f) : 0f;
            float3 coreCenter = (mapDescriptor.Metadata != null && mapDescriptor.Metadata.BoundingBoxLocal.size.sqrMagnitude > 1f)
                ? (float3)mapDescriptor.Metadata.BoundingBoxLocal.center
                : float3.zero;
            bool isGeoCentered = mapDescriptor.Metadata != null &&
                (math.abs(mapDescriptor.Metadata.OriginLatitude) > 1e-6 || math.abs(mapDescriptor.Metadata.OriginLongitude) > 1e-6);
            float3 rimCenter = isGeoCentered ? float3.zero : coreCenter;

            // Count incoming transitions & detect tight short turning/median crossovers
            var incomingTransitionCount = new int[laneCount];
            var hasNonStraightTurn = new bool[laneCount];
            var hasStraightOut = new bool[laneCount];
            var connectsToWiderRoad = new bool[laneCount];
            for (int i = 0; i < allTransitions.Count; i++)
            {
                var tr = allTransitions[i];
                int src = tr.FromLaneIndex;
                int dst = tr.ToLaneIndex;
                if (dst >= 0 && dst < laneCount) incomingTransitionCount[dst]++;
                if (tr.TurnType == (byte)TurnKind.Straight)
                {
                    if (src >= 0 && src < laneCount) hasStraightOut[src] = true;
                }
                else
                {
                    if (src >= 0 && src < laneCount) hasNonStraightTurn[src] = true;
                    if (dst >= 0 && dst < laneCount) hasNonStraightTurn[dst] = true;
                }

                if (src >= 0 && src < laneCount && dst >= 0 && dst < laneCount)
                {
                    if (laneGroupCount[src] == 1 && laneGroupCount[dst] >= 3) connectsToWiderRoad[src] = true;
                    if (laneGroupCount[dst] == 1 && laneGroupCount[src] >= 3) connectsToWiderRoad[dst] = true;
                }
            }

            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = mapDescriptor.Lanes[i];
                mapDescriptor.TryGetSegment(srcLane.ParentSegmentId, out var srcSeg);
                int segIdx = segmentIdToIndex.TryGetValue(srcLane.ParentSegmentId, out int si) ? si : -1;

                bool isNonVehicular = laneIsNonVehicular[i];
                bool isBoundaryEntry = !isNonVehicular && (srcLane.IsBoundaryEntry || (incomingTransitionCount[i] == 0 && laneTransCount[i] > 0));
                bool isBoundaryExit = !isNonVehicular && (srcLane.IsBoundaryExit || (laneTransCount[i] == 0 && incomingTransitionCount[i] > 0));

                float3 entryPos = effectiveEntryPos[i];
                float3 exitPos = effectiveExitPos[i];
                float3 midPt = (entryPos + exitPos) * 0.5f;
                float dxCore = midPt.x - coreCenter.x;
                float dzCore = midPt.z - coreCenter.z;
                bool inCoreArea = (dxCore * dxCore + dzCore * dzCore) <= coreLimitSq;
                bool isMinorService = srcLane.IsMinorService ||
                    (srcSeg != null && (srcSeg.RoadClass == TrafficRoadClass.LivingStreet || srcSeg.RoadClass == TrafficRoadClass.Service));

                LaneFlags flags = LaneFlags.None;
                if (isBoundaryEntry) flags |= LaneFlags.BoundaryEntry;
                if (isBoundaryExit) flags |= LaneFlags.BoundaryExit;
                if (inCoreArea) flags |= LaneFlags.CoreArea;
                if (isMinorService) flags |= LaneFlags.MinorService;
                if (srcLane.IsRoundabout || (srcSeg != null && srcSeg.IsRoundabout)) flags |= LaneFlags.Roundabout;
                if (srcSeg != null)
                {
                    if (srcSeg.IsBridge) flags |= LaneFlags.Bridge;
                    if (srcSeg.IsTunnel) flags |= LaneFlags.Tunnel;
                }

                float speedLimit = srcLane.SpeedLimitMps > 1.0f ? srcLane.SpeedLimitMps : 11.1f;
                if (!isNonVehicular && speedLimit > maxNetSpeed) maxNetSpeed = speedLimit;

                // Clamp lane widths to realistic urban range [2.2m .. 4.5m]
                VehicleTypeMask allowed = VehicleTypeMask.All;
                float width = srcLane.Width > 0.5f ? math.clamp(srcLane.Width, 2.2f, 4.5f) : 3.2f;
                bool isTightShortCrossover = !isBoundaryEntry && !isBoundaryExit && (
                    (laneGroupCount[i] == 1 && laneActualLength[i] < 75.0f && (hasNonStraightTurn[i] || connectsToWiderRoad[i])) ||
                    (laneActualLength[i] < 48.0f && hasNonStraightTurn[i] && (laneGroupCount[i] <= 2 || !hasStraightOut[i]))
                );
                if (isNonVehicular)
                {
                    allowed = VehicleTypeMask.None;
                }
                else if (width < 2.4f || isMinorService || isTightShortCrossover)
                {
                    allowed = VehicleTypeMask.Motorbike | VehicleTypeMask.Car;
                }

                graph.Lanes[i] = new LaneData
                {
                    LaneIndex = i,
                    SegmentIndex = segIdx,
                    ParentSegmentId = srcLane.ParentSegmentId,
                    OsmWayId = srcLane.OsmWayId,
                    RelativeLaneIndex = srcLane.RelativeLaneIndex,
                    TravelDirection = srcLane.TravelDirection >= 0 ? 1 : -1,
                    Width = width,
                    Length = laneActualLength[i],
                    SpeedLimitMps = speedLimit,
                    TurnMask = srcLane.AllowedTurnMask,
                    EntryPosition = entryPos,
                    ExitPosition = exitPos,
                    EntryForward = effectiveEntryFwd[i],
                    ExitForward = effectiveExitFwd[i],
                    DownstreamJunctionIndex = laneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1,
                    UpstreamJunctionIndex = laneToUpstreamJunc.TryGetValue(i, out int uj) ? uj : -1,
                    AdjacentLeftLaneIndex = adjLeft[i],
                    AdjacentRightLaneIndex = adjRight[i],
                    CenterlineStart = laneCenterStart[i],
                    CenterlineCount = laneCenterCount[i],
                    TransitionStart = laneTransStart[i],
                    TransitionCount = laneTransCount[i],
                    ApproachGroup = laneApproachGroup[i],
                    AllowedVehicleMask = (byte)allowed,
                    Flags = (byte)flags,
                    Layer = srcSeg != null ? srcSeg.Layer : srcLane.Layer
                };

                if (!isNonVehicular && laneActualLength[i] >= 3.0f)
                {
                    drivable.Add(i);
                    if (inCoreArea && laneTransCount[i] > 0 && !isMinorService)
                    {
                        coreDrivable.Add(i);
                    }
                    if (isBoundaryEntry)
                    {
                        boundaryEntries.Add(i);
                        if (reqRadius > 1f && !isMinorService)
                        {
                            float edx = entryPos.x - rimCenter.x;
                            float edz = entryPos.z - rimCenter.z;
                            if (edx * edx + edz * edz >= outerRimMinDistSq)
                            {
                                outerBoundaryEntries.Add(i);
                            }
                        }
                    }
                    if (isBoundaryExit)
                    {
                        boundaryExits.Add(i);
                        if (reqRadius > 1f && !isMinorService)
                        {
                            float xdx = exitPos.x - rimCenter.x;
                            float xdz = exitPos.z - rimCenter.z;
                            if (xdx * xdx + xdz * xdz >= outerRimMinDistSq)
                            {
                                outerBoundaryExits.Add(i);
                            }
                        }
                    }
                }
            }

            // On circular OSM maps (reqRadius > 1m), restrict boundary entries/exits strictly to outer-rim lanes
            // so vehicles never spawn or despawn at interior dead-end alleys.
            if (reqRadius > 1f && outerBoundaryEntries.Count > 0 && outerBoundaryExits.Count > 0)
            {
                var outerEntrySet = new HashSet<int>(outerBoundaryEntries);
                var outerExitSet = new HashSet<int>(outerBoundaryExits);
                for (int i = 0; i < laneCount; i++)
                {
                    LaneData ld = graph.Lanes[i];
                    byte f = ld.Flags;
                    if (!outerEntrySet.Contains(i)) f &= unchecked((byte)~LaneFlags.BoundaryEntry);
                    if (!outerExitSet.Contains(i)) f &= unchecked((byte)~LaneFlags.BoundaryExit);
                    ld.Flags = f;
                    graph.Lanes[i] = ld;
                }
                boundaryEntries = outerBoundaryEntries;
                boundaryExits = outerBoundaryExits;
            }

            // Reverse BFS from boundary exits: mark interior dead-end traps that cannot reach any boundary exit
            // and filter boundaryEntries to only those that can reach at least one boundary exit.
            if (boundaryExits.Count > 0)
            {
                var reverseAdj = new List<int>[laneCount];
                for (int i = 0; i < allTransitions.Count; i++)
                {
                    var tr = allTransitions[i];
                    if (tr.FromLaneIndex >= 0 && tr.FromLaneIndex < laneCount &&
                        tr.ToLaneIndex >= 0 && tr.ToLaneIndex < laneCount)
                    {
                        var list = reverseAdj[tr.ToLaneIndex];
                        if (list == null)
                        {
                            list = new List<int>(4);
                            reverseAdj[tr.ToLaneIndex] = list;
                        }
                        list.Add(tr.FromLaneIndex);
                    }
                }

                var canReachExit = new bool[laneCount];
                var bfsQueue = new Queue<int>(boundaryExits.Count * 2);
                for (int i = 0; i < boundaryExits.Count; i++)
                {
                    int ex = boundaryExits[i];
                    if (!canReachExit[ex])
                    {
                        canReachExit[ex] = true;
                        bfsQueue.Enqueue(ex);
                    }
                }

                while (bfsQueue.Count > 0)
                {
                    int cur = bfsQueue.Dequeue();
                    var preds = reverseAdj[cur];
                    if (preds == null) continue;
                    for (int p = 0; p < preds.Count; p++)
                    {
                        int prev = preds[p];
                        if (!canReachExit[prev])
                        {
                            canReachExit[prev] = true;
                            bfsQueue.Enqueue(prev);
                        }
                    }
                }

                for (int i = 0; i < laneCount; i++)
                {
                    if (!canReachExit[i])
                    {
                        LaneData ld = graph.Lanes[i];
                        ld.Flags |= (byte)LaneFlags.DeadEndTrap;
                        ld.Flags &= unchecked((byte)~LaneFlags.BoundaryEntry);
                        graph.Lanes[i] = ld;
                    }
                }

                var reachableEntries = new List<int>(boundaryEntries.Count);
                for (int i = 0; i < boundaryEntries.Count; i++)
                {
                    int en = boundaryEntries[i];
                    if (canReachExit[en])
                    {
                        reachableEntries.Add(en);
                    }
                }
                if (reachableEntries.Count > 0)
                {
                    boundaryEntries = reachableEntries;
                }
            }

            // Fallback if network has only minor/stub lanes
            if (coreDrivable.Count == 0)
            {
                for (int i = 0; i < drivable.Count; i++)
                {
                    int lIdx = drivable[i];
                    if ((graph.Lanes[lIdx].Flags & (byte)LaneFlags.CoreArea) != 0)
                        coreDrivable.Add(lIdx);
                }
                if (coreDrivable.Count == 0) coreDrivable.AddRange(drivable);
            }

            graph.MaxNetworkSpeedMps = maxNetSpeed;
            graph.BoundaryEntryLanes = new NativeArray<int>(boundaryEntries.Count, allocator);
            for (int i = 0; i < boundaryEntries.Count; i++) graph.BoundaryEntryLanes[i] = boundaryEntries[i];

            graph.BoundaryExitLanes = new NativeArray<int>(boundaryExits.Count, allocator);
            for (int i = 0; i < boundaryExits.Count; i++) graph.BoundaryExitLanes[i] = boundaryExits[i];

            graph.DrivableLanes = new NativeArray<int>(drivable.Count, allocator);
            for (int i = 0; i < drivable.Count; i++) graph.DrivableLanes[i] = drivable[i];

            graph.CoreDrivableLanes = new NativeArray<int>(coreDrivable.Count, allocator);
            for (int i = 0; i < coreDrivable.Count; i++) graph.CoreDrivableLanes[i] = coreDrivable[i];

            return graph;
        }

        /// <summary>
        /// Smoothly tapers outer lane centerlines over the final 18-35m when a wide multi-lane segment
        /// narrows into a same-axis segment with fewer lanes (e.g. 6-lane 21m Primary -> 3-lane 10.5m Primary),
        /// matching the tapered road asphalt and kerb so vehicles never clip the narrowing edge.
        /// </summary>
        private static void ApplySameAxisWidthTaperToLane(
            int laneIdx,
            int downstreamJunc,
            TrafficMapDescriptor mapDescriptor,
            Dictionary<string, int> laneIdToIndex,
            bool[] laneIsNonVehicular,
            int[] laneGroupCount,
            List<int>[] junctionOutgoingList,
            int centerStart,
            ref int centerCount,
            ref float actualLength,
            List<float3> allCenterlinePts,
            List<float> allCenterlineCum,
            ref float3 effExitPos,
            ref float3 effExitFwd)
        {
            if (centerCount < 2 || actualLength < 12.0f) return;

            var srcLane = mapDescriptor.Lanes[laneIdx];
            float3 exitFwd = TrafficGeometryMath.NormalizeXZ(effExitFwd);
            float3 rightAxis = new float3(exitFwd.z, 0f, -exitFwd.x);
            var outList = junctionOutgoingList[downstreamJunc];
            if (outList == null || outList.Count == 0) return;

            // Find same-axis continuing outgoing lanes from a strictly narrower downstream segment
            int bestTargetLane = -1;
            float bestTargetLatDist = float.MaxValue;
            int continuingSegCount = 0;
            long continuingSegId = 0L;

            for (int k = 0; k < outList.Count; k++)
            {
                int oIdx = outList[k];
                if (oIdx == laneIdx || laneIsNonVehicular[oIdx]) continue;
                var oLane = mapDescriptor.Lanes[oIdx];
                if (oLane.ParentSegmentId == srcLane.ParentSegmentId) continue;

                float3 oFwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(oLane));
                if (math.dot(exitFwd, oFwd) < 0.85f) continue;

                // Only trigger taper on true same-axis lane reductions
                if (laneGroupCount[oIdx] >= laneGroupCount[laneIdx]) continue;

                if (continuingSegId == 0L) continuingSegId = oLane.ParentSegmentId;
                if (oLane.ParentSegmentId != continuingSegId) continue;
                continuingSegCount++;

                float3 oEntry = TrafficGeometryMath.ResolveEntryPosition(oLane);
                float latDist = math.abs(math.dot(oEntry - effExitPos, rightAxis));
                if (latDist < bestTargetLatDist)
                {
                    bestTargetLatDist = latDist;
                    bestTargetLane = oIdx;
                }
            }

            // Prefer explicit successor lane on the narrower continuing segment when declared
            if (continuingSegId != 0L && srcLane.SuccessorLaneIds != null)
            {
                for (int s = 0; s < srcLane.SuccessorLaneIds.Count; s++)
                {
                    string succId = srcLane.SuccessorLaneIds[s];
                    if (!string.IsNullOrEmpty(succId) && laneIdToIndex.TryGetValue(succId, out int sIdx) &&
                        !laneIsNonVehicular[sIdx] && mapDescriptor.Lanes[sIdx].ParentSegmentId == continuingSegId)
                    {
                        bestTargetLane = sIdx;
                        break;
                    }
                }
            }

            if (bestTargetLane < 0 || continuingSegCount == 0) return;

            float3 targetEntry = TrafficGeometryMath.ResolveEntryPosition(mapDescriptor.Lanes[bestTargetLane]);
            float latShift = math.dot(targetEntry - effExitPos, rightAxis);
            if (math.abs(latShift) < 0.75f || math.abs(latShift) > 12.0f) return;

            // Resample the lane polyline inside the final taper zone [taperStartDist, actualLength]
            float taperLen = math.clamp(actualLength * 0.45f, math.min(18.0f, actualLength * 0.45f), 35.0f);
            float taperStartDist = math.max(0f, actualLength - taperLen);

            var origPts = new List<float3>(centerCount);
            var origCum = new List<float>(centerCount);
            for (int p = 0; p < centerCount; p++)
            {
                origPts.Add(allCenterlinePts[centerStart + p]);
                origCum.Add(allCenterlineCum[centerStart + p]);
            }

            var rebuiltPts = new List<float3>(centerCount + 8);
            for (int p = 0; p < origPts.Count; p++)
            {
                if (origCum[p] < taperStartDist - 0.1f)
                {
                    rebuiltPts.Add(origPts[p]);
                }
            }

            const int taperSteps = 8;
            for (int s = 0; s <= taperSteps; s++)
            {
                float u = s / (float)taperSteps;
                float d = math.lerp(taperStartDist, actualLength, u);
                float3 basePt = TrafficGeometryMath.SampleTempPolyline(origPts, origCum, d);
                float smooth = u * u * (3f - 2f * u);
                float3 shifted = basePt + rightAxis * (latShift * smooth);
                if (rebuiltPts.Count == 0 || math.distancesq(rebuiltPts[rebuiltPts.Count - 1], shifted) > 1e-4f)
                {
                    rebuiltPts.Add(shifted);
                }
            }

            if (rebuiltPts.Count < 2) return;

            allCenterlinePts.RemoveRange(centerStart, centerCount);
            allCenterlineCum.RemoveRange(centerStart, centerCount);

            float cum = 0f;
            float3 prev = rebuiltPts[0];
            allCenterlinePts.Add(prev);
            allCenterlineCum.Add(0f);
            for (int p = 1; p < rebuiltPts.Count; p++)
            {
                float3 cur = rebuiltPts[p];
                cum += math.distance(prev, cur);
                allCenterlinePts.Add(cur);
                allCenterlineCum.Add(cum);
                prev = cur;
            }

            centerCount = rebuiltPts.Count;
            actualLength = math.max(0.1f, cum);
            effExitPos = rebuiltPts[rebuiltPts.Count - 1];
            effExitFwd = TrafficGeometryMath.NormalizeXZ(rebuiltPts[rebuiltPts.Count - 1] - rebuiltPts[rebuiltPts.Count - 2]);
        }
    }
}
