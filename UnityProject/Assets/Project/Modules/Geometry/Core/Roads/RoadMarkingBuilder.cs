using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Pure C# builder for QCVN 41:2019 batched road boundary markings (yellow centerlines,
    /// white dashed lane dividers, white arterial edge lines) writing into <see cref="MeshBlueprint"/>.
    /// </summary>
    internal static class RoadMarkingBuilder
    {
        public static void EmitSegmentBoundaryMarkings(
            CanonicalRoadSegment segment,
            List<Vector3> sampledPoints,
            float layerElevation,
            MeshBlueprint yellowBuilder,
            MeshBlueprint whiteBuilder,
            MeshBlueprint edgeBuilder,
            RoadWidthTaperSolver taperSolver = null,
            bool trimStart = true,
            bool trimEnd = true,
            float dashPhaseOffset = 0f,
            bool highVisibilityWidths = false,
            float extraStartTrim = 0f,
            float extraEndTrim = 0f,
            RoadMarkingClearance crossings = null)
        {
            if (sampledPoints == null || sampledPoints.Count < 2) return;
            if (segment.IsNarrowAlley || !RoadRibbonBuilder.IsVehicular(segment.RoadClass)) return;

            float y = layerElevation + (highVisibilityWidths ? 0.035f : 0.025f);
            float doubleYellowOff = highVisibilityWidths ? 0.12f : 0.11f;
            float doubleYellowW = highVisibilityWidths ? 0.12f : 0.10f;
            float singleYellowW = highVisibilityWidths ? 0.20f : 0.14f;
            float whiteDashW = highVisibilityWidths ? 0.14f : 0.12f;
            float edgeLineW = highVisibilityWidths ? 0.15f : 0.12f;
            float totalWidth = segment.TotalWidth > 0f ? segment.TotalWidth : 7.0f;
            float halfWidth = totalWidth * 0.5f;
            RoadWidthTaperSolver.GetBaseOffsets(segment, out float baseLeftOff, out float baseRightOff);
            bool useTaper = taperSolver != null && taperSolver.HasTaper(segment.SegmentId);

            float totalLen = 0f;
            for (int i = 1; i < sampledPoints.Count; i++)
                totalLen += Vector3.Distance(sampledPoints[i - 1], sampledPoints[i]);

            float endTrim = totalLen > 6.0f ? 1.2f : 0f;
            float from = Mathf.Max(trimStart ? endTrim : 0f, extraStartTrim);
            float to = totalLen - Mathf.Max(trimEnd ? endTrim : 0f, extraEndTrim);
            if (to <= from + 0.5f) return;

            var gaps = crossings?.FindGaps(segment, sampledPoints, Mathf.Max(baseLeftOff, baseRightOff));
            if (gaps != null)
            {
                // Sorted gaps may overlap at a junction with several arms. Move one cursor
                // past their union rather than repeatedly splitting and rephasing the line.
                foreach (var gap in gaps)
                {
                    if (gap.x >= to) break;
                    if (gap.x > from + 0.5f) PaintRange(from, gap.x);
                    from = Mathf.Max(from, gap.y);
                    if (from >= to) return;
                }
            }
            if (to > from + 0.5f) PaintRange(from, to);

            void PaintRange(float minDist, float maxDist)
            {
                if (segment.Oneway == OnewayType.TwoWay)
                {
                    if (segment.ForwardLaneCount > 0 && segment.BackwardLaneCount > 0)
                    {
                        if (segment.TotalLaneCount >= 4)
                        {
                            EmitRibbonLine(yellowBuilder, sampledPoints, y, -doubleYellowOff, doubleYellowW, minDist, maxDist, dashed: false, phaseOffset: dashPhaseOffset);
                            EmitRibbonLine(yellowBuilder, sampledPoints, y, +doubleYellowOff, doubleYellowW, minDist, maxDist, dashed: false, phaseOffset: dashPhaseOffset);
                        }
                        else
                        {
                            EmitRibbonLine(yellowBuilder, sampledPoints, y, 0.0f, singleYellowW, minDist, maxDist, dashed: false, phaseOffset: dashPhaseOffset);
                        }

                        float fwdWidth = segment.ForwardWidth > 0f ? segment.ForwardWidth : halfWidth;
                        float fwdLaneW = fwdWidth / segment.ForwardLaneCount;
                        for (int k = 1; k < segment.ForwardLaneCount; k++)
                        {
                            float frac = k / (float)segment.ForwardLaneCount;
                            EmitRibbonLine(whiteBuilder, sampledPoints, y, +k * fwdLaneW, whiteDashW, minDist, maxDist, dashed: true,
                                useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, +frac, edgeInset: 0f,
                                phaseOffset: dashPhaseOffset, anchorAtMinDist: dashPhaseOffset == 0f && !highVisibilityWidths);
                        }

                        float bwdWidth = segment.BackwardWidth > 0f ? segment.BackwardWidth : halfWidth;
                        float bwdLaneW = bwdWidth / segment.BackwardLaneCount;
                        for (int k = 1; k < segment.BackwardLaneCount; k++)
                        {
                            float frac = k / (float)segment.BackwardLaneCount;
                            EmitRibbonLine(whiteBuilder, sampledPoints, y, -k * bwdLaneW, whiteDashW, minDist, maxDist, dashed: true,
                                useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, -frac, edgeInset: 0f,
                                phaseOffset: dashPhaseOffset, anchorAtMinDist: dashPhaseOffset == 0f && !highVisibilityWidths);
                        }
                    }
                }
                else
                {
                    int laneCount = segment.TotalLaneCount > 0
                        ? segment.TotalLaneCount
                        : Mathf.Max(segment.ForwardLaneCount, segment.BackwardLaneCount);
                    if (laneCount >= 2)
                    {
                        float laneW = totalWidth / laneCount;
                        for (int k = 1; k < laneCount; k++)
                        {
                            float offset = -halfWidth + k * laneW;
                            float normFrac = -1f + 2f * (k / (float)laneCount);
                            EmitRibbonLine(whiteBuilder, sampledPoints, y, offset, whiteDashW, minDist, maxDist, dashed: true,
                                useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, normFrac, edgeInset: 0f,
                                phaseOffset: dashPhaseOffset, anchorAtMinDist: dashPhaseOffset == 0f && !highVisibilityWidths);
                        }
                    }
                }

                if (IsMajorArterial(segment.RoadClass) && totalWidth >= 5.0f)
                {
                    float posEdge = (segment.Oneway == OnewayType.TwoWay && segment.ForwardWidth > 0f) ? segment.ForwardWidth : halfWidth;
                    float negEdge = (segment.Oneway == OnewayType.TwoWay && segment.BackwardWidth > 0f) ? segment.BackwardWidth : halfWidth;
                    EmitRibbonLine(edgeBuilder, sampledPoints, y, +posEdge - 0.15f, edgeLineW, minDist, maxDist, dashed: false,
                        useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, +1f, edgeInset: 0.15f, phaseOffset: dashPhaseOffset);
                    EmitRibbonLine(edgeBuilder, sampledPoints, y, -negEdge + 0.15f, edgeLineW, minDist, maxDist, dashed: false,
                        useTaper ? taperSolver : null, segment.SegmentId, baseLeftOff, baseRightOff, totalLen, -1f, edgeInset: 0.15f, phaseOffset: dashPhaseOffset);
                }
            }
        }

        public static bool IsMajorArterial(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Motorway:
                case RoadClass.MotorwayLink:
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return true;
                default:
                    return false;
            }
        }

        private static void EmitRibbonLine(
            MeshBlueprint builder,
            List<Vector3> sampledPoints,
            float y,
            float lateralOffset,
            float lineWidth,
            float minDist,
            float maxDist,
            bool dashed,
            RoadWidthTaperSolver taperSolver = null,
            long segmentId = 0L,
            float baseLeftOff = 0f,
            float baseRightOff = 0f,
            float totalLen = 0f,
            float normalizedSideFrac = 0f,
            float edgeInset = 0f,
            float phaseOffset = 0f,
            bool anchorAtMinDist = false)
        {
            const float dashLen = 3.0f;
            const float gapLen = 4.0f;
            const float cycleLen = dashLen + gapLen;

            float halfW = lineWidth * 0.5f;
            int count = sampledPoints.Count;

            var centers = new Vector3[count];
            var rights = new Vector3[count];
            var cumDist = new float[count];

            float accum = 0f;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) accum += Vector3.Distance(sampledPoints[i - 1], sampledPoints[i]);
                cumDist[i] = accum;

                Vector3 right = RoadRibbonBuilder.RightAt(sampledPoints, i);
                rights[i] = right;

                float curLat = lateralOffset;
                if (taperSolver != null && totalLen > 1e-3f)
                {
                    taperSolver.EvaluateOffsets(segmentId, accum, totalLen, baseLeftOff, baseRightOff, out float curL, out float curR);
                    if (normalizedSideFrac > 0f)
                        curLat = Mathf.Max(0f, curR * normalizedSideFrac - edgeInset);
                    else if (normalizedSideFrac < 0f)
                        curLat = Mathf.Min(0f, curL * normalizedSideFrac + edgeInset);
                }

                Vector3 pt = sampledPoints[i];
                pt.y = y;
                centers[i] = pt + right * curLat;
            }

            float cycleAnchor = anchorAtMinDist
                ? minDist
                : -Mathf.Repeat(phaseOffset, cycleLen);
            for (int i = 0; i < count - 1; i++)
            {
                float d0 = cumDist[i];
                float d1 = cumDist[i + 1];
                float segLen = d1 - d0;
                if (segLen < 0.01f) continue;

                float clipStart = Mathf.Max(d0, minDist);
                float clipEnd = Mathf.Min(d1, maxDist);
                if (clipEnd <= clipStart + 0.01f) continue;

                if (!dashed)
                {
                    EmitRibbonSubSegment(builder, centers[i], centers[i + 1], rights[i], rights[i + 1],
                        (clipStart - d0) / segLen, (clipEnd - d0) / segLen, halfW);
                }
                else
                {
                    int firstCycle = Mathf.FloorToInt((clipStart - cycleAnchor) / cycleLen);
                    int lastCycle = Mathf.FloorToInt((clipEnd - cycleAnchor) / cycleLen);
                    for (int c = firstCycle; c <= lastCycle; c++)
                    {
                        float cycleStart = cycleAnchor + c * cycleLen;
                        float dashS = Mathf.Max(clipStart, cycleStart);
                        float dashE = Mathf.Min(clipEnd, cycleStart + dashLen);
                        if (dashE > dashS + 0.05f)
                        {
                            EmitRibbonSubSegment(builder, centers[i], centers[i + 1], rights[i], rights[i + 1],
                                (dashS - d0) / segLen, (dashE - d0) / segLen, halfW);
                        }
                    }
                }
            }
        }

        private static void EmitRibbonSubSegment(
            MeshBlueprint builder,
            Vector3 c0,
            Vector3 c1,
            Vector3 r0,
            Vector3 r1,
            float t0,
            float t1,
            float halfW)
        {
            Vector3 p0 = Vector3.Lerp(c0, c1, t0);
            Vector3 p1 = Vector3.Lerp(c0, c1, t1);
            Vector3 n0 = Vector3.Lerp(r0, r1, t0);
            if (n0.sqrMagnitude > 1e-6f) n0.Normalize(); else n0 = r0;
            Vector3 n1 = Vector3.Lerp(r0, r1, t1);
            if (n1.sqrMagnitude > 1e-6f) n1.Normalize(); else n1 = r1;

            builder.AddUpwardQuad(
                p0 - n0 * halfW,
                p0 + n0 * halfW,
                p1 - n1 * halfW,
                p1 + n1 * halfW);
        }
    }
}
