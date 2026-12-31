using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>Splits lanes at road-distance bisectors and collects cross-region adjacency.</summary>
    internal static class VoronoiBoundarySplitter
    {
        public static (LaneVoronoiPartition[] partitions, List<RegionBoundaryEdge> edges,
            int[] edgeByLane, HashSet<int>[] neighbors, HashSet<int>[] boundaryLanes)
            Split(TrafficGraphData graph, int regionCount, int[] junctionOwner, float[] junctionDist)
        {
            int juncCount = graph.Junctions.Length;
            int laneCount = graph.Lanes.Length;
            int transCount = graph.Transitions.Length;

            var lanePartitions = new LaneVoronoiPartition[laneCount];
            var boundaryEdges = new List<RegionBoundaryEdge>();
            var laneToBoundaryEdgeIndex = new int[laneCount];
            var neighborSets = new HashSet<int>[regionCount];
            var boundaryLaneSets = new HashSet<int>[regionCount];

            for (int r = 0; r < regionCount; r++)
            {
                neighborSets[r] = new HashSet<int>();
                boundaryLaneSets[r] = new HashSet<int>();
            }

            for (int l = 0; l < laneCount; l++)
            {
                laneToBoundaryEdgeIndex[l] = -1;
                LaneData lane = graph.Lanes[l];
                float len = math.max(0f, lane.Length);

                if ((VehicleTypeMask)lane.AllowedVehicleMask == VehicleTypeMask.None)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, -1, -1, 0f, len, float.PositiveInfinity, float.PositiveInfinity, false);
                    continue;
                }

                int u = lane.UpstreamJunctionIndex;
                int d = lane.DownstreamJunctionIndex;
                bool hasU = u >= 0 && u < juncCount && junctionOwner[u] >= 0;
                bool hasD = d >= 0 && d < juncCount && junctionOwner[d] >= 0;

                // Enforce layer match with endpoint junctions (safety guard against bad descriptors).
                if (hasU && graph.Junctions[u].Layer != lane.Layer) hasU = false;
                if (hasD && graph.Junctions[d].Layer != lane.Layer) hasD = false;

                if (!hasU && !hasD)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, -1, -1, 0f, len, float.PositiveInfinity, float.PositiveInfinity, false);
                    continue;
                }

                VoronoiConnectorGraphBuilder.ComputeEndpointSetbacks(
                    graph, in lane, hasU ? u : -1, hasD ? d : -1, out float headOffset, out float tailOffset);

                if (hasU && !hasD)
                {
                    int rU = junctionOwner[u];
                    float dU = junctionDist[u] + headOffset;
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, rU, rU, len, len, dU, dU + len, false);
                    continue;
                }

                if (!hasU && hasD)
                {
                    int rD = junctionOwner[d];
                    float dD = junctionDist[d] + tailOffset;
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, rD, rD, 0f, len, dD + len, dD, false);
                    continue;
                }

                // Both upstream and downstream ends are connected to Voronoi regions.
                int upRegion = junctionOwner[u];
                int downRegion = junctionOwner[d];
                float upDist = junctionDist[u] + headOffset;
                float downDist = junctionDist[d] + tailOffset;

                if (upRegion == downRegion)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, upRegion, upRegion, len, len, upDist, downDist, false);
                    continue;
                }

                // Exact Voronoi bisector along undirected road length including junction setback offsets:
                //   (upDist + s) = (downDist + len - s)  =>  s = 0.5 * (len + downDist - upDist)
                float split = 0.5f * (len + downDist - upDist);

                // Register adjacency between distinct connected regions.
                neighborSets[upRegion].Add(downRegion);
                neighborSets[downRegion].Add(upRegion);

                if (split <= 0f)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, downRegion, downRegion, 0f, len, downDist + len, downDist, false);
                    boundaryLaneSets[upRegion].Add(l);
                    boundaryLaneSets[downRegion].Add(l);
                    laneToBoundaryEdgeIndex[l] = boundaryEdges.Count;
                    boundaryEdges.Add(new RegionBoundaryEdge(l, upRegion, downRegion, 0f, len));
                }
                else if (split >= len)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, upRegion, upRegion, len, len, upDist, upDist + len, false);
                    boundaryLaneSets[upRegion].Add(l);
                    boundaryLaneSets[downRegion].Add(l);
                    laneToBoundaryEdgeIndex[l] = boundaryEdges.Count;
                    boundaryEdges.Add(new RegionBoundaryEdge(l, upRegion, downRegion, len, len));
                }
                else
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, upRegion, downRegion, split, len, upDist, downDist, true);
                    boundaryLaneSets[upRegion].Add(l);
                    boundaryLaneSets[downRegion].Add(l);
                    laneToBoundaryEdgeIndex[l] = boundaryEdges.Count;
                    boundaryEdges.Add(new RegionBoundaryEdge(l, upRegion, downRegion, split, len));
                }
            }

            // Also ensure adjacency covers cross-region transitions (e.g., if endpoints differed only by transition).
            for (int t = 0; t < transCount; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.FromLaneIndex < 0 || tr.FromLaneIndex >= laneCount) continue;
                if (tr.ToLaneIndex < 0 || tr.ToLaneIndex >= laneCount) continue;

                int rFrom = lanePartitions[tr.FromLaneIndex].GetOwnerRegion(lanePartitions[tr.FromLaneIndex].LaneLength);
                int rTo = lanePartitions[tr.ToLaneIndex].GetOwnerRegion(0f);
                if (rFrom >= 0 && rTo >= 0 && rFrom != rTo)
                {
                    neighborSets[rFrom].Add(rTo);
                    neighborSets[rTo].Add(rFrom);
                }
            }

            return (lanePartitions, boundaryEdges, laneToBoundaryEdgeIndex, neighborSets, boundaryLaneSets);
        }
    }
}
