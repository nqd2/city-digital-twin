using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 2 output: lateral neighbor links and left-to-right rank metadata for same-direction lanes.
    /// </summary>
    internal readonly struct LaneAdjacencyTable
    {
        public readonly int[] AdjLeft;
        public readonly int[] AdjRight;
        public readonly int[] LaneRankInGroup;
        public readonly int[] LaneGroupCount;

        public LaneAdjacencyTable(
            int[] adjLeft,
            int[] adjRight,
            int[] laneRankInGroup,
            int[] laneGroupCount)
        {
            AdjLeft = adjLeft;
            AdjRight = adjRight;
            LaneRankInGroup = laneRankInGroup;
            LaneGroupCount = laneGroupCount;
        }
    }

    /// <summary>
    /// Stage 2 of TrafficGraphBuilder: groups lanes by (ParentSegmentId, TravelDirection),
    /// sorts them geometrically left-to-right, and assigns adjacent left/right links and group ranks.
    /// </summary>
    internal static class LaneAdjacencyBuilder
    {
        public static LaneAdjacencyTable Build(TrafficMapDescriptor mapDescriptor, in GraphIndexTable index)
        {
            int laneCount = index.LaneCount;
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
            }

            var segDirGroups = new Dictionary<(long segId, int dir), List<int>>();
            for (int i = 0; i < laneCount; i++)
            {
                var l = mapDescriptor.Lanes[i];
                if (l == null || index.LaneIsNonVehicular[i]) continue;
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

            return new LaneAdjacencyTable(adjLeft, adjRight, laneRankInGroup, laneGroupCount);
        }
    }
}
