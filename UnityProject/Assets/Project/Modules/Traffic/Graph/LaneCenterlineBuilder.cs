using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 4a output: flattened trimmed & tapered lane centerlines with exact effective entry/exit poses.
    /// </summary>
    internal readonly struct LaneCenterlineTable
    {
        public readonly List<float3> AllCenterlinePts;
        public readonly List<float> AllCenterlineCum;
        public readonly int[] LaneCenterStart;
        public readonly int[] LaneCenterCount;
        public readonly float[] LaneActualLength;
        public readonly float3[] EffectiveEntryPos;
        public readonly float3[] EffectiveExitPos;
        public readonly float3[] EffectiveEntryFwd;
        public readonly float3[] EffectiveExitFwd;

        public LaneCenterlineTable(
            List<float3> allCenterlinePts,
            List<float> allCenterlineCum,
            int[] laneCenterStart,
            int[] laneCenterCount,
            float[] laneActualLength,
            float3[] effectiveEntryPos,
            float3[] effectiveExitPos,
            float3[] effectiveEntryFwd,
            float3[] effectiveExitFwd)
        {
            AllCenterlinePts = allCenterlinePts;
            AllCenterlineCum = allCenterlineCum;
            LaneCenterStart = laneCenterStart;
            LaneCenterCount = laneCenterCount;
            LaneActualLength = laneActualLength;
            EffectiveEntryPos = effectiveEntryPos;
            EffectiveExitPos = effectiveExitPos;
            EffectiveEntryFwd = effectiveEntryFwd;
            EffectiveExitFwd = effectiveExitFwd;
        }
    }

    /// <summary>
    /// Stage 4a of TrafficGraphBuilder: builds flattened lane centerlines with perpendicular
    /// junction setback trimming and smooth same-axis width-reduction tapering.
    /// </summary>
    internal static class LaneCenterlineBuilder
    {
        public static LaneCenterlineTable Build(
            TrafficMapDescriptor mapDescriptor,
            in GraphIndexTable index,
            in LaneAdjacencyTable adjacency,
            in JunctionApproachTable approaches)
        {
            int laneCount = index.LaneCount;
            int juncCount = index.JunctionCount;

            var allCenterlinePts = new List<float3>(laneCount * 6);
            var allCenterlineCum = new List<float>(laneCount * 6);
            var laneCenterStart = new int[laneCount];
            var laneCenterCount = new int[laneCount];
            var laneActualLength = new float[laneCount];
            var effectiveEntryPos = new float3[laneCount];
            var effectiveExitPos = new float3[laneCount];
            var effectiveEntryFwd = new float3[laneCount];
            var effectiveExitFwd = new float3[laneCount];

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
                if (!index.LaneIsNonVehicular[i] && rawLen > 2.5f)
                {
                    float3 rawExitPos = tempPts[tempPts.Count - 1];
                    float3 rawExitFwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveExitForward(srcLane));
                    if (index.LaneToDownstreamJunc.TryGetValue(i, out int djTrim) && djTrim >= 0 && djTrim < juncCount)
                    {
                        tailTrim = TrafficJunctionAnalyzer.ComputeJunctionSetback(
                            i, rawExitPos, rawExitFwd, isTailTrim: true, djTrim,
                            mapDescriptor, index.LaneIsNonVehicular,
                            approaches.JunctionIncomingList, approaches.JunctionOutgoingList);
                    }

                    float3 rawEntryPos = tempPts[0];
                    float3 rawEntryFwd = TrafficGeometryMath.NormalizeXZ(TrafficGeometryMath.ResolveEntryForward(srcLane));
                    if (index.LaneToUpstreamJunc.TryGetValue(i, out int ujTrim) && ujTrim >= 0 && ujTrim < juncCount)
                    {
                        headTrim = TrafficJunctionAnalyzer.ComputeJunctionSetback(
                            i, rawEntryPos, rawEntryFwd, isTailTrim: false, ujTrim,
                            mapDescriptor, index.LaneIsNonVehicular,
                            approaches.JunctionIncomingList, approaches.JunctionOutgoingList);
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
                if (!index.LaneIsNonVehicular[i] && adjacency.LaneGroupCount[i] >= 2 && laneActualLength[i] >= 12.0f &&
                    index.LaneToDownstreamJunc.TryGetValue(i, out int djTaper) && djTaper >= 0 && djTaper < juncCount)
                {
                    ApplySameAxisWidthTaperToLane(
                        i, djTaper, mapDescriptor, index.LaneIdToIndex, index.LaneIsNonVehicular,
                        adjacency.LaneGroupCount, approaches.JunctionOutgoingList,
                        laneCenterStart[i], ref laneCenterCount[i], ref laneActualLength[i],
                        allCenterlinePts, allCenterlineCum,
                        ref effectiveExitPos[i], ref effectiveExitFwd[i]);
                }
            }

            return new LaneCenterlineTable(
                allCenterlinePts,
                allCenterlineCum,
                laneCenterStart,
                laneCenterCount,
                laneActualLength,
                effectiveEntryPos,
                effectiveExitPos,
                effectiveEntryFwd,
                effectiveExitFwd);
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
            // Never taper a dedicated turn-only lane (e.g., left-turn bay) into a straight-continuing segment.
            if (srcLane.AllowedTurnMask != 0u &&
                (srcLane.AllowedTurnMask & (1u << (int)TrafficTurnDirection.Straight)) == 0u)
            {
                return;
            }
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

            int continuingIncomingCount = 0;
            bool hasStationaryTurnBaySibling = false;
            for (int l = 0; l < mapDescriptor.Lanes.Count; l++)
            {
                if (laneIsNonVehicular[l]) continue;
                var sib = mapDescriptor.Lanes[l];
                if (sib.ParentSegmentId != srcLane.ParentSegmentId || sib.TravelDirection != srcLane.TravelDirection)
                    continue;

                bool sibAllowsStraight = sib.AllowedTurnMask == 0u ||
                                         (sib.AllowedTurnMask & (1u << (int)TrafficTurnDirection.Straight)) != 0u;
                bool sibContinues = sibAllowsStraight;
                if (sibContinues && sib.SuccessorLaneIds != null && sib.SuccessorLaneIds.Count > 0)
                {
                    sibContinues = false;
                    for (int s = 0; s < sib.SuccessorLaneIds.Count; s++)
                    {
                        string succId = sib.SuccessorLaneIds[s];
                        if (!string.IsNullOrEmpty(succId) && laneIdToIndex.TryGetValue(succId, out int sIdx) &&
                            !laneIsNonVehicular[sIdx] && mapDescriptor.Lanes[sIdx].ParentSegmentId == continuingSegId)
                        {
                            sibContinues = true;
                            break;
                        }
                    }
                }

                if (sibContinues) continuingIncomingCount++;
                else hasStationaryTurnBaySibling = true;
            }

            if (continuingIncomingCount <= continuingSegCount || hasStationaryTurnBaySibling)
                return;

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
