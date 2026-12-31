using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 3 output: per-lane signal approach groups, per-junction phase counts,
    /// and filtered vehicular incoming/outgoing lane lists per junction.
    /// </summary>
    internal readonly struct JunctionApproachTable
    {
        public readonly byte[] LaneApproachGroup;
        public readonly int[] JunctionPhaseCount;
        public readonly List<int>[] JunctionIncomingList;
        public readonly List<int>[] JunctionOutgoingList;

        public JunctionApproachTable(
            byte[] laneApproachGroup,
            int[] junctionPhaseCount,
            List<int>[] junctionIncomingList,
            List<int>[] junctionOutgoingList)
        {
            LaneApproachGroup = laneApproachGroup;
            JunctionPhaseCount = junctionPhaseCount;
            JunctionIncomingList = junctionIncomingList;
            JunctionOutgoingList = junctionOutgoingList;
        }
    }

    /// <summary>
    /// Stage 3 of TrafficGraphBuilder: clusters incoming vehicular lanes at each junction
    /// into opposing approach groups (0..3) by folding exit heading modulo PI within 38 degrees.
    /// </summary>
    internal static class JunctionApproachClassifier
    {
        public static JunctionApproachTable Build(TrafficMapDescriptor mapDescriptor, in GraphIndexTable index)
        {
            int laneCount = index.LaneCount;
            int juncCount = index.JunctionCount;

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
                        if (!string.IsNullOrEmpty(lId) &&
                            index.LaneIdToIndex.TryGetValue(lId, out int lIdx) &&
                            !index.LaneIsNonVehicular[lIdx])
                        {
                            inc.Add(lIdx);
                        }
                    }
                }

                if (junc?.OutgoingLaneIds != null)
                {
                    foreach (var lId in junc.OutgoingLaneIds)
                    {
                        if (!string.IsNullOrEmpty(lId) &&
                            index.LaneIdToIndex.TryGetValue(lId, out int lIdx) &&
                            !index.LaneIsNonVehicular[lIdx])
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

            return new JunctionApproachTable(
                laneApproachGroup,
                junctionPhaseCount,
                junctionIncomingList,
                junctionOutgoingList);
        }
    }
}
