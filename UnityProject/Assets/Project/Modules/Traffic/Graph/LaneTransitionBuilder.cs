using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 4b output: legal lane-to-lane transitions, synthesized Bezier curve geometry,
    /// per-lane transition ranges, and per-junction transition index lists.
    /// </summary>
    internal readonly struct LaneTransitionTable
    {
        public readonly List<LaneTransition> AllTransitions;
        public readonly List<float3> AllCurvePts;
        public readonly List<float> AllCurveCum;
        public readonly int[] LaneTransStart;
        public readonly int[] LaneTransCount;
        public readonly List<int>[] JuncTransLists;

        public LaneTransitionTable(
            List<LaneTransition> allTransitions,
            List<float3> allCurvePts,
            List<float> allCurveCum,
            int[] laneTransStart,
            int[] laneTransCount,
            List<int>[] juncTransLists)
        {
            AllTransitions = allTransitions;
            AllCurvePts = allCurvePts;
            AllCurveCum = allCurveCum;
            LaneTransStart = laneTransStart;
            LaneTransCount = laneTransCount;
            JuncTransLists = juncTransLists;
        }
    }

    /// <summary>
    /// Stage 4b of TrafficGraphBuilder: gathers candidate successors, enforces grade separation and
    /// turn restrictions, applies lane-to-lane discipline pruning and dead-end/U-turn fallbacks,
    /// and synthesizes Bezier junction transition curves.
    /// </summary>
    internal static class LaneTransitionBuilder
    {
        public static LaneTransitionTable Build(
            TrafficMapDescriptor mapDescriptor,
            in GraphIndexTable index,
            in LaneAdjacencyTable adjacency,
            in JunctionApproachTable approaches,
            in LaneCenterlineTable centerlines)
        {
            int laneCount = index.LaneCount;
            int juncCount = index.JunctionCount;

            var allTransitions = new List<LaneTransition>(laneCount * 2);
            var allCurvePts = new List<float3>(laneCount * 14);
            var allCurveCum = new List<float>(laneCount * 14);
            var laneTransStart = new int[laneCount];
            var laneTransCount = new int[laneCount];

            var juncTransLists = new List<int>[juncCount];
            for (int j = 0; j < juncCount; j++)
            {
                juncTransLists[j] = new List<int>();
            }

            for (int i = 0; i < laneCount; i++)
            {
                var srcLane = mapDescriptor.Lanes[i];

                // Legal transitions out of lane i (emit 0 transitions for non-vehicular paths)
                laneTransStart[i] = allTransitions.Count;
                if (index.LaneIsNonVehicular[i])
                {
                    laneTransCount[i] = 0;
                    continue;
                }

                int downstreamJunc = index.LaneToDownstreamJunc.TryGetValue(i, out int dj) ? dj : -1;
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
                        if (!string.IsNullOrEmpty(succId) && index.LaneIdToIndex.TryGetValue(succId, out int tIdx))
                        {
                            if (tIdx != i && !index.LaneIsNonVehicular[tIdx] && seenTargets.Add(tIdx))
                            {
                                candidateTargets.Add(tIdx);
                            }
                        }
                    }
                }
                if (index.LaneAllowedConnTargets[i] != null)
                {
                    var connTargets = index.LaneAllowedConnTargets[i];
                    for (int c = 0; c < connTargets.Count; c++)
                    {
                        int tIdx = connTargets[c];
                        if (tIdx != i && !index.LaneIsNonVehicular[tIdx] && seenTargets.Add(tIdx))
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

                    float3 srcExitPos = centerlines.EffectiveExitPos[i];
                    float3 srcExitFwd = centerlines.EffectiveExitFwd[i];

                    for (int c = 0; c < candidateTargets.Count; c++)
                    {
                        int targetIdx = candidateTargets[c];
                        if (index.LaneIsNonVehicular[targetIdx])
                            continue;

                        var dstLane = mapDescriptor.Lanes[targetIdx];
                        mapDescriptor.TryGetSegment(dstLane.ParentSegmentId, out var dstSeg);
                        sbyte dstLayer = dstSeg != null ? dstSeg.Layer : dstLane.Layer;

                        // Enforce grade separation
                        if (srcLayer != dstLayer)
                            continue;

                        // Respect explicit disallow on junction turn connection
                        if (index.JuncTurnLookup.TryGetValue((i, targetIdx), out var conn) && conn != null && !conn.IsAllowed)
                            continue;

                        // Enforce turn restrictions (segment/junction IDs and OSM way/node IDs)
                        if (TrafficJunctionAnalyzer.IsTransitionBanned(
                                srcLane.ParentSegmentId, viaJunctionId, dstLane.ParentSegmentId,
                                srcLane.OsmWayId, viaNodeId, dstLane.OsmWayId,
                                mapDescriptor.Restrictions))
                            continue;

                        TurnKind turnKind = TrafficJunctionAnalyzer.ClassifyTurn(srcLane, dstLane, conn);
                        // Reject the inner-lane shortcut before the dead-end fallback can reinstate it.
                        // Use geometric lane order; explicit turn tags still take precedence.
                        if (dstLane.RequiresCurbEntry && adjacency.LaneGroupCount[targetIdx] == 1 &&
                            (srcLane.AllowedTurnMask == 0u || srcLane.AllowedTurnMask == 0xFFu) &&
                            ((turnKind == TurnKind.Right && adjacency.AdjRight[i] >= 0) ||
                             (turnKind == TurnKind.Left && adjacency.AdjLeft[i] >= 0)))
                            continue;
                        float3 dstEntryPos = centerlines.EffectiveEntryPos[targetIdx];
                        float3 dstEntryFwd = centerlines.EffectiveEntryFwd[targetIdx];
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
                    int srcRank = adjacency.LaneRankInGroup[i];
                    int srcCount = adjacency.LaneGroupCount[i];
                    bool hasExplicitTurnRestriction = srcLane.AllowedTurnMask != 0u && srcLane.AllowedTurnMask != 0xFFu;
                    bool hasExplicitLeftTag = hasExplicitTurnRestriction && (srcLane.AllowedTurnMask & ((1u << 1) | (1u << 3) | (1u << 5))) != 0u;
                    bool hasExplicitRightTag = hasExplicitTurnRestriction && (srcLane.AllowedTurnMask & ((1u << 2) | (1u << 4) | (1u << 6))) != 0u;

                    if (rawLegalNonUturn.Count > 0)
                    {
                        for (int c = 0; c < rawLegalNonUturn.Count; c++)
                        {
                            var cand = rawLegalNonUturn[c];
                            int dstRank = adjacency.LaneRankInGroup[cand.targetIdx];
                            int dstCount = adjacency.LaneGroupCount[cand.targetIdx];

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
                                int dstRank = adjacency.LaneRankInGroup[cand.targetIdx];
                                int dstCount = adjacency.LaneGroupCount[cand.targetIdx];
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
                            centerlines.EffectiveExitPos[i], centerlines.EffectiveExitFwd[i],
                            centerlines.EffectiveEntryPos[cand.targetIdx], centerlines.EffectiveEntryFwd[cand.targetIdx],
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
                            ApproachGroup = approaches.LaneApproachGroup[i],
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

            return new LaneTransitionTable(
                allTransitions,
                allCurvePts,
                allCurveCum,
                laneTransStart,
                laneTransCount,
                juncTransLists);
        }
    }
}
