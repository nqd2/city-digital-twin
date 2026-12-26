using System.Collections.Generic;

namespace Project.Traffic
{
    /// <summary>
    /// Stage 1 output: fast ID-to-index lookup tables, junction lane links, allowed connection lists,
    /// and vehicular classification derived from a TrafficMapDescriptor.
    /// </summary>
    internal readonly struct GraphIndexTable
    {
        public readonly int LaneCount;
        public readonly int SegmentCount;
        public readonly int JunctionCount;
        public readonly Dictionary<string, int> LaneIdToIndex;
        public readonly Dictionary<long, int> SegmentIdToIndex;
        public readonly Dictionary<int, int> LaneToDownstreamJunc;
        public readonly Dictionary<int, int> LaneToUpstreamJunc;
        public readonly Dictionary<(int fromLane, int toLane), TrafficTurnConnectionDescriptor> JuncTurnLookup;
        public readonly List<int>[] LaneAllowedConnTargets;
        public readonly bool[] LaneIsNonVehicular;

        public GraphIndexTable(
            int laneCount,
            int segmentCount,
            int junctionCount,
            Dictionary<string, int> laneIdToIndex,
            Dictionary<long, int> segmentIdToIndex,
            Dictionary<int, int> laneToDownstreamJunc,
            Dictionary<int, int> laneToUpstreamJunc,
            Dictionary<(int fromLane, int toLane), TrafficTurnConnectionDescriptor> juncTurnLookup,
            List<int>[] laneAllowedConnTargets,
            bool[] laneIsNonVehicular)
        {
            LaneCount = laneCount;
            SegmentCount = segmentCount;
            JunctionCount = junctionCount;
            LaneIdToIndex = laneIdToIndex;
            SegmentIdToIndex = segmentIdToIndex;
            LaneToDownstreamJunc = laneToDownstreamJunc;
            LaneToUpstreamJunc = laneToUpstreamJunc;
            JuncTurnLookup = juncTurnLookup;
            LaneAllowedConnTargets = laneAllowedConnTargets;
            LaneIsNonVehicular = laneIsNonVehicular;
        }
    }

    /// <summary>
    /// Stage 1 of TrafficGraphBuilder: builds contiguous ID-to-index maps, junction connectivity lookup tables,
    /// and per-lane vehicular eligibility flags.
    /// </summary>
    internal static class TrafficGraphIndexBuilder
    {
        public static GraphIndexTable Build(TrafficMapDescriptor mapDescriptor)
        {
            mapDescriptor.BuildIndexes();

            int laneCount = mapDescriptor.Lanes != null ? mapDescriptor.Lanes.Count : 0;
            int segCount = mapDescriptor.Segments != null ? mapDescriptor.Segments.Count : 0;
            int juncCount = mapDescriptor.Junctions != null ? mapDescriptor.Junctions.Count : 0;

            var laneIdToIndex = new Dictionary<string, int>(laneCount);
            var laneIsNonVehicular = new bool[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                var lane = mapDescriptor.Lanes[i];
                if (lane != null)
                {
                    if (!string.IsNullOrEmpty(lane.LaneId))
                    {
                        laneIdToIndex[lane.LaneId] = i;
                    }

                    if (mapDescriptor.TryGetSegment(lane.ParentSegmentId, out var seg) && seg != null)
                    {
                        laneIsNonVehicular[i] = TrafficGraphBuilder.IsNonVehicularRoadClass(seg.RoadClass);
                    }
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

            return new GraphIndexTable(
                laneCount,
                segCount,
                juncCount,
                laneIdToIndex,
                segmentIdToIndex,
                laneToDownstreamJunc,
                laneToUpstreamJunc,
                juncTurnLookup,
                laneAllowedConnTargets,
                laneIsNonVehicular);
        }
    }
}
