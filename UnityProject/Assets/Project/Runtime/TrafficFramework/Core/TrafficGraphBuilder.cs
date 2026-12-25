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
        private const int DefaultCurveSamples = 7;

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
                float3 fwd = NormalizeXZ(ResolveEntryForward(refLane));
                float3 rightAxis = new float3(fwd.z, 0f, -fwd.x); // Unity left-handed Y-up: cross(up, fwd) = (fwd.z, 0, -fwd.x)
                float3 origin = ResolveEntryPosition(refLane);

                group.Sort((a, b) =>
                {
                    float projA = math.dot(ResolveEntryPosition(mapDescriptor.Lanes[a]) - origin, rightAxis);
                    float projB = math.dot(ResolveEntryPosition(mapDescriptor.Lanes[b]) - origin, rightAxis);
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
                    float3 dir = NormalizeXZ(ResolveExitForward(mapDescriptor.Lanes[lIdx]));
                    float angle = math.atan2(dir.z, dir.x); // [-PI, PI]
                    // Fold opposite directions onto the same axis [0, PI)
                    float axisAngle = angle < 0f ? angle + math.PI : angle;
                    if (axisAngle >= math.PI) axisAngle -= math.PI;

                    int matchedGroup = -1;
                    float bestDiff = math.radians(38f);
                    for (int g = 0; g < axisAngles.Count; g++)
                    {
                        float diff = AngularDiffModPi(axisAngle, axisAngles[g]);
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
                                float diff = AngularDiffModPi(axisAngle, axisAngles[g]);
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
                    rawLaneLengths[i] = math.max(0.1f, math.distance(ResolveEntryPosition(l), ResolveExitPosition(l)));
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
                    float3 p0 = ResolveEntryPosition(srcLane);
                    float3 p1 = ResolveExitPosition(srcLane);
                    float d = math.max(0.1f, math.distance(p0, p1));
                    tempPts.Add(p0);
                    tempCum.Add(0f);
                    tempPts.Add(p1);
                    tempCum.Add(d);
                    rawLen = d;
                }

                float tailTrim = 0f;
                float headTrim = 0f;
                if (!laneIsNonVehicular[i] && rawLen > 6.0f)
                {
                    float3 rawExitFwd = NormalizeXZ(ResolveExitForward(srcLane));
                    if (laneToDownstreamJunc.TryGetValue(i, out int djTrim) && djTrim >= 0 && djTrim < juncCount)
                    {
                        bool continuesStraight = HasAlignedLaneAtJunction(
                            i, rawExitFwd, djTrim, checkOutgoing: true,
                            mapDescriptor, laneIsNonVehicular, junctionIncomingList, junctionOutgoingList);
                        float crossHalf = ComputePerpendicularCrossHalfWidth(
                            i, rawExitFwd, rawLen, continuesStraight, djTrim,
                            mapDescriptor, laneIsNonVehicular, laneGroupCount, rawLaneLengths,
                            junctionIncomingList, junctionOutgoingList);
                        if (crossHalf > 0f)
                        {
                            tailTrim = math.min(rawLen - 4.0f, crossHalf + 0.5f);
                        }
                    }

                    float remainingAfterTail = rawLen - tailTrim;
                    if (remainingAfterTail > 10.0f && laneToUpstreamJunc.TryGetValue(i, out int ujTrim) && ujTrim >= 0 && ujTrim < juncCount)
                    {
                        float3 rawEntryFwd = NormalizeXZ(ResolveEntryForward(srcLane));
                        bool continuesStraight = HasAlignedLaneAtJunction(
                            i, rawEntryFwd, ujTrim, checkOutgoing: false,
                            mapDescriptor, laneIsNonVehicular, junctionIncomingList, junctionOutgoingList);
                        float upCrossHalf = ComputePerpendicularCrossHalfWidth(
                            i, rawEntryFwd, rawLen, continuesStraight, ujTrim,
                            mapDescriptor, laneIsNonVehicular, laneGroupCount, rawLaneLengths,
                            junctionIncomingList, junctionOutgoingList);
                        if (upCrossHalf > 0f)
                        {
                            headTrim = math.min(remainingAfterTail - 6.0f, upCrossHalf + 0.5f);
                        }
                    }
                }

                if (tailTrim > 0.25f || headTrim > 0.25f)
                {
                    AppendTrimmedPolyline(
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
                    effectiveEntryFwd[i] = NormalizeXZ(ResolveEntryForward(srcLane));
                    effectiveExitFwd[i] = NormalizeXZ(ResolveExitForward(srcLane));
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
                        if (IsTransitionBanned(
                                srcLane.ParentSegmentId, viaJunctionId, dstLane.ParentSegmentId,
                                srcLane.OsmWayId, viaNodeId, dstLane.OsmWayId,
                                mapDescriptor.Restrictions))
                            continue;

                        TurnKind turnKind = ClassifyTurn(srcLane, dstLane, conn);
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
                        float curveLen = AppendTransitionCurve(
                            effectiveExitPos[i], effectiveExitFwd[i],
                            effectiveEntryPos[cand.targetIdx], effectiveEntryFwd[cand.targetIdx],
                            cand.conn, allCurvePts, allCurveCum);
                        int curveCount = allCurvePts.Count - curveStart;

                        bool isRoundabout = srcLane.IsRoundabout || (srcSeg != null && srcSeg.IsRoundabout);
                        byte priorityRank = ComputePriorityRank(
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
            for (int j = 0; j < juncCount; j++)
            {
                var transIndices = juncTransLists[j];
                int n = math.min(transIndices.Count, 64);
                for (int a = 0; a < n; a++)
                {
                    int idxA = transIndices[a];
                    var tA = allTransitions[idxA];

                    for (int b = a + 1; b < n; b++)
                    {
                        int idxB = transIndices[b];
                        var tB = allTransitions[idxB];

                        // Same incoming lane never conflicts with itself (vehicles are already ordered sequentially)
                        if (tA.FromLaneIndex == tB.FromLaneIndex)
                            continue;

                        bool conflicts = (tA.ToLaneIndex == tB.ToLaneIndex) ||
                                         CurvesIntersectXZ(
                                             allCurvePts, tA.CurvePointStart, tA.CurvePointCount,
                                             allCurvePts, tB.CurvePointStart, tB.CurvePointCount);

                        if (conflicts)
                        {
                            tA.ConflictMask |= (1UL << b);
                            tB.ConflictMask |= (1UL << a);
                            allTransitions[idxB] = tB;
                        }
                    }

                    allTransitions[idxA] = tA;
                }
            }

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

        private static bool IsTransitionBanned(
            long fromSegmentId,
            ulong viaJunctionId,
            long toSegmentId,
            ulong fromWayId,
            ulong viaNodeId,
            ulong toWayId,
            List<TrafficTurnRestrictionDescriptor> restrictions)
        {
            if (restrictions == null || restrictions.Count == 0) return false;

            for (int i = 0; i < restrictions.Count; i++)
            {
                var r = restrictions[i];
                if (r == null) continue;

                if (!r.IsProhibitory && !r.IsMandatory) continue;
                bool isBanned = r.IsProhibitory;

                // Segment/Junction-based restriction matching (standalone maps)
                if (r.FromSegmentId != 0L && r.FromSegmentId == fromSegmentId)
                {
                    if (viaJunctionId != 0UL && r.ViaJunctionId != 0UL && r.ViaJunctionId != viaJunctionId)
                        continue;

                    if (isBanned)
                    {
                        if (r.ToSegmentId == toSegmentId) return true;
                    }
                    else
                    {
                        if (r.ToSegmentId != toSegmentId) return true;
                    }
                    continue;
                }

                // OSM way/node-based restriction matching (OSM map adapters)
                if (r.FromOsmWayId != 0UL && r.FromOsmWayId == fromWayId)
                {
                    if (viaNodeId != 0UL && r.ViaOsmNodeId != 0UL && r.ViaOsmNodeId != viaNodeId)
                        continue;

                    if (isBanned)
                    {
                        if (r.ToOsmWayId == toWayId) return true;
                    }
                    else
                    {
                        if (r.ToOsmWayId != toWayId) return true;
                    }
                }
            }

            return false;
        }

        private static TurnKind ClassifyTurn(TrafficLaneDescriptor src, TrafficLaneDescriptor dst, TrafficTurnConnectionDescriptor conn)
        {
            if (conn != null)
            {
                switch (conn.TurnDirection)
                {
                    case TrafficTurnDirection.UTurn:
                        return TurnKind.UTurn;
                    case TrafficTurnDirection.Left:
                    case TrafficTurnDirection.SlightLeft:
                        return TurnKind.Left;
                    case TrafficTurnDirection.Right:
                    case TrafficTurnDirection.SlightRight:
                        return TurnKind.Right;
                    case TrafficTurnDirection.Straight:
                        return TurnKind.Straight;
                }
            }

            float3 f0 = NormalizeXZ(ResolveExitForward(src));
            float3 f1 = NormalizeXZ(ResolveEntryForward(dst));
            float dot = math.clamp(math.dot(f0, f1), -1f, 1f);
            float crossY = f0.x * f1.z - f0.z * f1.x; // > 0 => turning left in Unity (X east, Z north)

            if (dot < -0.75f) return TurnKind.UTurn;
            if (dot > 0.78f) return TurnKind.Straight;
            return crossY > 0f ? TurnKind.Left : TurnKind.Right;
        }

        private static byte ComputePriorityRank(
            TrafficSegmentDescriptor srcSeg,
            bool isRoundabout,
            TrafficJunctionDescriptor junc,
            TurnKind turnKind)
        {
            if (isRoundabout)
                return 3; // Circulating roundabout traffic has highest priority

            if (junc != null && (junc.ControlKind == TrafficControlKind.Yield || junc.ControlKind == TrafficControlKind.Stop))
                return 0;

            int classBonus = 0;
            if (srcSeg != null)
            {
                if (srcSeg.RoadClass == TrafficRoadClass.Motorway ||
                    srcSeg.RoadClass == TrafficRoadClass.Trunk ||
                    srcSeg.RoadClass == TrafficRoadClass.Primary)
                {
                    classBonus = 1;
                }
            }

            if (turnKind == TurnKind.Straight || turnKind == TurnKind.Right)
                return (byte)(2 + classBonus);

            return (byte)(1 + classBonus); // Left turn / U-turn yields to oncoming straight
        }

        private static bool HasAlignedLaneAtJunction(
            int laneIdx,
            float3 laneFwd,
            int junctionIdx,
            bool checkOutgoing,
            TrafficMapDescriptor mapDescriptor,
            bool[] laneIsNonVehicular,
            List<int>[] junctionIncomingList,
            List<int>[] junctionOutgoingList)
        {
            var list = checkOutgoing ? junctionOutgoingList[junctionIdx] : junctionIncomingList[junctionIdx];
            for (int k = 0; k < list.Count; k++)
            {
                int otherIdx = list[k];
                if (otherIdx == laneIdx || laneIsNonVehicular[otherIdx]) continue;
                var otherLane = mapDescriptor.Lanes[otherIdx];
                float3 otherFwd = NormalizeXZ(checkOutgoing ? ResolveEntryForward(otherLane) : ResolveExitForward(otherLane));
                if (math.dot(laneFwd, otherFwd) > 0.78f)
                {
                    return true;
                }
            }
            return false;
        }

        private static float ComputePerpendicularCrossHalfWidth(
            int laneIdx,
            float3 laneFwd,
            float myRawLen,
            bool continuesStraightThrough,
            int junctionIdx,
            TrafficMapDescriptor mapDescriptor,
            bool[] laneIsNonVehicular,
            int[] laneGroupCount,
            float[] rawLaneLengths,
            List<int>[] junctionIncomingList,
            List<int>[] junctionOutgoingList)
        {
            float maxHalfWidth = 0f;
            int myGroupCount = laneGroupCount[laneIdx];

            var inc = junctionIncomingList[junctionIdx];
            for (int k = 0; k < inc.Count; k++)
            {
                int otherIdx = inc[k];
                if (otherIdx == laneIdx || laneIsNonVehicular[otherIdx]) continue;
                int otherGroup = laneGroupCount[otherIdx];
                if (otherGroup < 2) continue;

                bool canTrimAgainst = (myGroupCount < otherGroup) ||
                                      (!continuesStraightThrough && myRawLen < 60.0f) ||
                                      (!continuesStraightThrough && myRawLen < 48.0f && rawLaneLengths[otherIdx] > myRawLen * 1.15f);
                if (!canTrimAgainst) continue;

                var otherLane = mapDescriptor.Lanes[otherIdx];
                float3 otherFwd = NormalizeXZ(ResolveExitForward(otherLane));
                float maxAbsDot = (myGroupCount == 1 && otherGroup >= 3) ? 0.85f : 0.5f;
                if (math.abs(math.dot(laneFwd, otherFwd)) >= maxAbsDot) continue;

                float laneW = otherLane.Width > 0.5f ? math.clamp(otherLane.Width, 2.2f, 4.5f) : 3.2f;
                float halfW = otherGroup * laneW * 0.5f;
                if (halfW > maxHalfWidth) maxHalfWidth = halfW;
            }

            var outg = junctionOutgoingList[junctionIdx];
            for (int k = 0; k < outg.Count; k++)
            {
                int otherIdx = outg[k];
                if (otherIdx == laneIdx || laneIsNonVehicular[otherIdx]) continue;
                int otherGroup = laneGroupCount[otherIdx];
                if (otherGroup < 2) continue;

                bool canTrimAgainst = (myGroupCount < otherGroup) ||
                                      (!continuesStraightThrough && myRawLen < 60.0f) ||
                                      (!continuesStraightThrough && myRawLen < 48.0f && rawLaneLengths[otherIdx] > myRawLen * 1.15f);
                if (!canTrimAgainst) continue;

                var otherLane = mapDescriptor.Lanes[otherIdx];
                float3 otherFwd = NormalizeXZ(ResolveEntryForward(otherLane));
                float maxAbsDot = (myGroupCount == 1 && otherGroup >= 3) ? 0.85f : 0.5f;
                if (math.abs(math.dot(laneFwd, otherFwd)) >= maxAbsDot) continue;

                float laneW = otherLane.Width > 0.5f ? math.clamp(otherLane.Width, 2.2f, 4.5f) : 3.2f;
                float halfW = otherGroup * laneW * 0.5f;
                if (halfW > maxHalfWidth) maxHalfWidth = halfW;
            }

            return maxHalfWidth;
        }

        private static float3 SampleTempPolyline(List<float3> pts, List<float> cum, float dist)
        {
            int n = pts.Count;
            if (n <= 1) return n == 1 ? pts[0] : float3.zero;
            if (dist <= 0f) return pts[0];
            float total = cum[n - 1];
            if (dist >= total) return pts[n - 1];

            for (int i = 0; i < n - 1; i++)
            {
                float d0 = cum[i];
                float d1 = cum[i + 1];
                if (dist <= d1)
                {
                    float seg = d1 - d0;
                    float t = seg > 1e-4f ? math.clamp((dist - d0) / seg, 0f, 1f) : 0f;
                    return math.lerp(pts[i], pts[i + 1], t);
                }
            }
            return pts[n - 1];
        }

        private static void AppendTrimmedPolyline(
            List<float3> rawPts,
            List<float> rawCum,
            float startDist,
            float endDist,
            List<float3> outPts,
            List<float> outCum,
            out int outCount,
            out float outLen,
            out float3 effEntryPos,
            out float3 effExitPos,
            out float3 effEntryFwd,
            out float3 effExitFwd)
        {
            int startIdx = outPts.Count;
            float3 startPt = SampleTempPolyline(rawPts, rawCum, startDist);
            float3 endPt = SampleTempPolyline(rawPts, rawCum, endDist);

            outPts.Add(startPt);
            outCum.Add(0f);

            float cum = 0f;
            float3 prev = startPt;
            for (int p = 1; p < rawPts.Count - 1; p++)
            {
                float d = rawCum[p];
                if (d > startDist + 0.05f && d < endDist - 0.05f)
                {
                    float3 cur = rawPts[p];
                    cum += math.distance(prev, cur);
                    outPts.Add(cur);
                    outCum.Add(cum);
                    prev = cur;
                }
            }

            cum += math.distance(prev, endPt);
            outPts.Add(endPt);
            outCum.Add(cum);

            outCount = outPts.Count - startIdx;
            outLen = math.max(0.1f, cum);
            effEntryPos = outPts[startIdx];
            effExitPos = outPts[outPts.Count - 1];
            effEntryFwd = NormalizeXZ(outPts[startIdx + 1] - outPts[startIdx]);
            effExitFwd = NormalizeXZ(outPts[outPts.Count - 1] - outPts[outPts.Count - 2]);
        }

        private static float AppendTransitionCurve(
            float3 p0,
            float3 f0,
            float3 p3,
            float3 f1,
            TrafficTurnConnectionDescriptor conn,
            List<float3> outPts,
            List<float> outCum)
        {
            float chord = math.distance(p0, p3);
            f0 = NormalizeXZ(f0);
            f1 = NormalizeXZ(f1);
            float turnDot = math.dot(f0, f1);

            if (conn != null && conn.CurvePoints != null && conn.CurvePoints.Count >= 2 && IsCurveMonotonicAndSmooth(conn.CurvePoints))
            {
                float3 cStart = (float3)conn.CurvePoints[0];
                float3 cEnd = (float3)conn.CurvePoints[conn.CurvePoints.Count - 1];
                bool endpointsMatch = math.distancesq(p0, cStart) < 0.25f && math.distancesq(p3, cEnd) < 0.25f;
                if (endpointsMatch)
                {
                    int startIdx = outPts.Count;
                    float cum = 0f;
                    float3 prev = cStart;
                    outPts.Add(prev);
                    outCum.Add(0f);
                    for (int k = 1; k < conn.CurvePoints.Count; k++)
                    {
                        float3 cur = (float3)conn.CurvePoints[k];
                        cum += math.distance(prev, cur);
                        outPts.Add(cur);
                        outCum.Add(cum);
                        prev = cur;
                    }
                    int count = outPts.Count - startIdx;
                    if (IsCurveMonotonicAndNoLoop(outPts, startIdx, count, p0, p3, cum, chord, turnDot))
                    {
                        return math.max(0.05f, cum);
                    }
                    // Roll back looping precomputed curve and synthesize clean geometry below
                    outPts.RemoveRange(startIdx, count);
                    outCum.RemoveRange(startIdx, count);
                }
            }

            // Synthesize guaranteed monotonic, non-looping curve from src.ExitPosition to dst.EntryPosition
            if (chord < 0.35f)
            {
                return EmitStraightChord(p0, p3, chord, outPts, outCum);
            }

            float3 delta = p3 - p0;
            float forwardProj = math.dot(delta, f0);
            float targetProj = math.dot(delta, f1);

            float handleScale = turnDot < 0f ? 0.22f : 0.34f;
            float handleLen = math.clamp(chord * handleScale, 0.25f, 7.0f);

            if (turnDot > 0.78f)
            {
                // Straight continuation: never overshoot Bezier handles backwards
                if (forwardProj <= 0.6f)
                {
                    return EmitStraightChord(p0, p3, chord, outPts, outCum);
                }
                float minProj = math.min(forwardProj, targetProj);
                handleLen = math.min(handleLen, math.max(0.15f, minProj * 0.35f));
            }

            float3 p1 = p0 + f0 * handleLen;
            float3 p2 = p3 - f1 * handleLen;

            int bezStart = outPts.Count;
            float totalLen = 0f;
            float3 prevPt = p0;
            outPts.Add(p0);
            outCum.Add(0f);

            for (int s = 1; s < DefaultCurveSamples; s++)
            {
                float t = s / (float)(DefaultCurveSamples - 1);
                float u = 1f - t;
                float3 pt = (u * u * u) * p0
                          + (3f * u * u * t) * p1
                          + (3f * u * t * t) * p2
                          + (t * t * t) * p3;
                totalLen += math.distance(prevPt, pt);
                outPts.Add(pt);
                outCum.Add(totalLen);
                prevPt = pt;
            }

            int bezCount = outPts.Count - bezStart;
            if (!IsCurveMonotonicAndNoLoop(outPts, bezStart, bezCount, p0, p3, totalLen, chord, turnDot))
            {
                outPts.RemoveRange(bezStart, bezCount);
                outCum.RemoveRange(bezStart, bezCount);
                return EmitStraightChord(p0, p3, chord, outPts, outCum);
            }

            return math.max(0.05f, totalLen);
        }

        private static float EmitStraightChord(float3 p0, float3 p3, float chord, List<float3> outPts, List<float> outCum)
        {
            float len = math.max(0.05f, chord);
            outPts.Add(p0);
            outCum.Add(0f);
            outPts.Add(p3);
            outCum.Add(len);
            return len;
        }

        private static bool IsCurveMonotonicAndNoLoop(
            List<float3> pts,
            int startIdx,
            int count,
            float3 p0,
            float3 p3,
            float totalLen,
            float chord,
            float turnDot)
        {
            if (count < 2) return false;
            if (turnDot > -0.2f && chord > 0.25f && totalLen > chord * 2.2f)
            {
                return false;
            }

            float3 prevDir = float3.zero;
            bool hasPrev = false;
            for (int i = 1; i < count; i++)
            {
                float3 d = pts[startIdx + i] - pts[startIdx + i - 1];
                d.y = 0f;
                float lenSq = math.lengthsq(d);
                if (lenSq < 1e-4f) continue;
                float3 dir = d * math.rsqrt(lenSq);
                if (hasPrev && math.dot(prevDir, dir) < -0.05f)
                {
                    return false;
                }
                prevDir = dir;
                hasPrev = true;
            }
            return hasPrev;
        }

        private static bool IsCurveMonotonicAndSmooth(List<Vector3> pts)
        {
            if (pts == null || pts.Count < 2) return false;
            float3 prevDir = float3.zero;
            bool hasPrev = false;
            for (int i = 1; i < pts.Count; i++)
            {
                float3 d = (float3)pts[i] - (float3)pts[i - 1];
                d.y = 0f;
                float lenSq = math.lengthsq(d);
                if (lenSq < 1e-4f) continue;
                float3 dir = d * math.rsqrt(lenSq);
                if (hasPrev && math.dot(prevDir, dir) < 0.15f)
                {
                    return false; // Sharp reversal or self-loop cusp -> regenerate smooth curve
                }
                prevDir = dir;
                hasPrev = true;
            }
            return hasPrev;
        }

        private static bool CurvesIntersectXZ(
            List<float3> pts, int startA, int countA,
            List<float3> ptsB, int startB, int countB)
        {
            if (countA < 2 || countB < 2) return false;

            int segCountA = countA - 1;
            int segCountB = countB - 1;
            for (int i = 0; i < segCountA; i++)
            {
                float2 a1 = pts[startA + i].xz;
                float2 a2 = pts[startA + i + 1].xz;
                for (int j = 0; j < segCountB; j++)
                {
                    float2 b1 = ptsB[startB + j].xz;
                    float2 b2 = ptsB[startB + j + 1].xz;
                    if (SegmentsIntersect2D(a1, a2, b1, b2, out float t, out float u))
                    {
                        bool atCurveEndpointA = (i == 0 && t < 0.05f) || (i == segCountA - 1 && t > 0.95f);
                        bool atCurveEndpointB = (j == 0 && u < 0.05f) || (j == segCountB - 1 && u > 0.95f);
                        if (!(atCurveEndpointA && atCurveEndpointB))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool SegmentsIntersect2D(float2 a1, float2 a2, float2 b1, float2 b2, out float t, out float u)
        {
            t = 0f;
            u = 0f;
            float2 r = a2 - a1;
            float2 s = b2 - b1;
            float rxs = r.x * s.y - r.y * s.x;
            float2 diff = b1 - a1;
            float qpxr = diff.x * r.y - diff.y * r.x;

            if (math.abs(rxs) < 1e-5f)
            {
                return false;
            }

            t = (diff.x * s.y - diff.y * s.x) / rxs;
            u = qpxr / rxs;
            return t >= -1e-4f && t <= 1.0001f && u >= -1e-4f && u <= 1.0001f;
        }

        private static float3 ResolveEntryPosition(TrafficLaneDescriptor lane)
        {
            if (lane.CenterlinePoints != null && lane.CenterlinePoints.Count > 0 && math.lengthsq((float3)lane.EntryPosition) < 1e-6f)
            {
                return (float3)lane.CenterlinePoints[0];
            }
            return (float3)lane.EntryPosition;
        }

        private static float3 ResolveExitPosition(TrafficLaneDescriptor lane)
        {
            if (lane.CenterlinePoints != null && lane.CenterlinePoints.Count > 0 && math.lengthsq((float3)lane.ExitPosition) < 1e-6f)
            {
                return (float3)lane.CenterlinePoints[lane.CenterlinePoints.Count - 1];
            }
            return (float3)lane.ExitPosition;
        }

        private static float3 ResolveEntryForward(TrafficLaneDescriptor lane)
        {
            float3 fwd = (float3)lane.EntryForward;
            if (math.lengthsq(fwd) < 1e-6f && lane.CenterlinePoints != null && lane.CenterlinePoints.Count >= 2)
            {
                fwd = (float3)lane.CenterlinePoints[1] - (float3)lane.CenterlinePoints[0];
            }
            return fwd;
        }

        private static float3 ResolveExitForward(TrafficLaneDescriptor lane)
        {
            float3 fwd = (float3)lane.ExitForward;
            if (math.lengthsq(fwd) < 1e-6f && lane.CenterlinePoints != null && lane.CenterlinePoints.Count >= 2)
            {
                int n = lane.CenterlinePoints.Count;
                fwd = (float3)lane.CenterlinePoints[n - 1] - (float3)lane.CenterlinePoints[n - 2];
            }
            return fwd;
        }

        private static float AngularDiffModPi(float a, float b)
        {
            float diff = math.abs(a - b);
            return math.min(diff, math.PI - diff);
        }

        private static float3 NormalizeXZ(float3 v)
        {
            v.y = 0f;
            float lenSq = math.lengthsq(v);
            return lenSq > 1e-6f ? v * math.rsqrt(lenSq) : new float3(0f, 0f, 1f);
        }
    }
}
