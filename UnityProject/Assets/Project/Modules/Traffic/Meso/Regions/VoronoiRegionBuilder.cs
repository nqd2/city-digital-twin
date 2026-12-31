using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Builds a VoronoiRegionMap from an immutable TrafficGraphData:
    /// 1. Uses NearbyJunctionIndex (16m same-layer) and same-layer proximity ONLY as merge candidates,
    ///    verifying actual same-layer lane/transition connectivity before merging multi-node intersections.
    /// 2. Partitions the connected road graph by undirected road-length distance (multi-source Dijkstra),
    ///    so a direct 200 m one-way road A -> B splits cleanly at the 100 m midpoint.
    /// </summary>
    public static class VoronoiRegionBuilder
    {
        private readonly struct DijkstraNode
        {
            public readonly int JunctionIndex;
            public readonly int RegionId;
            public readonly float Distance;

            public DijkstraNode(int junctionIndex, int regionId, float distance)
            {
                JunctionIndex = junctionIndex;
                RegionId = regionId;
                Distance = distance;
            }
        }

        /// <summary>
        /// Builds a Voronoi region partition using VoronoiBuilderOptions.Default.
        /// </summary>
        public static VoronoiRegionMap Build(TrafficGraphData graph)
        {
            return Build(graph, VoronoiBuilderOptions.Default);
        }

        /// <summary>
        /// Builds a Voronoi region partition with explicit clustering and selection options.
        /// </summary>
        public static VoronoiRegionMap Build(TrafficGraphData graph, VoronoiBuilderOptions options)
        {
            if (graph == null)
                throw new ArgumentNullException(nameof(graph));

            if (!graph.IsCreated)
                return new VoronoiRegionMap(
                    Array.Empty<VoronoiRegionCluster>(),
                    Array.Empty<LaneVoronoiPartition>(),
                    Array.Empty<int>(),
                    Array.Empty<int>(),
                    Array.Empty<float>(),
                    Array.Empty<int>(),
                    Array.Empty<int>(),
                    Array.Empty<int>(),
                    Array.Empty<RegionBoundaryEdge>(),
                    Array.Empty<int>());

            int juncCount = graph.Junctions.Length;
            int minIncidentSegs = math.max(1, options.MinIncidentSegmentsForUnsignaled);

            var (adj, juncIncidentSegments, clusters) = VoronoiConnectorGraphBuilder.Build(graph, options);

            // -----------------------------------------------------------------
            // 3. Select clusters that qualify as Voronoi region centers
            // -----------------------------------------------------------------
            var junctionToClusterRegion = new int[juncCount];
            for (int j = 0; j < juncCount; j++)
                junctionToClusterRegion[j] = -1;

            var selectedMembers = new List<List<int>>();
            var selectedRepJunc = new List<int>();
            var selectedLayer = new List<sbyte>();
            var selectedCenter = new List<float3>();
            var selectedHasSignal = new List<bool>();

            for (int i = 0; i < clusters.Count; i++)
            {
                List<int> members = clusters[i];
                if (!IsEligibleRegionCluster(members, graph, juncIncidentSegments, options.SelectionMode, minIncidentSegs,
                        out bool hasSignal, out int repJunc, out float3 centerPos, out sbyte layer))
                {
                    continue;
                }

                int regionId = selectedMembers.Count;
                selectedMembers.Add(members);
                selectedRepJunc.Add(repJunc);
                selectedLayer.Add(layer);
                selectedCenter.Add(centerPos);
                selectedHasSignal.Add(hasSignal);

                for (int m = 0; m < members.Count; m++)
                {
                    junctionToClusterRegion[members[m]] = regionId;
                }
            }

            int regionCount = selectedMembers.Count;

            // -----------------------------------------------------------------
            // 4. Multi-source Dijkstra over UNDIRECTED road-length graph
            // -----------------------------------------------------------------
            var junctionDist = new float[juncCount];
            var junctionOwner = new int[juncCount];
            for (int j = 0; j < juncCount; j++)
            {
                junctionDist[j] = float.PositiveInfinity;
                junctionOwner[j] = -1;
            }

            var heap = new MinHeap();
            for (int j = 0; j < juncCount; j++)
            {
                int clusterRegion = junctionToClusterRegion[j];
                if (clusterRegion >= 0)
                {
                    junctionDist[j] = 0f;
                    junctionOwner[j] = clusterRegion;
                    heap.Push(new DijkstraNode(j, clusterRegion, 0f));
                }
            }

            while (heap.Count > 0)
            {
                DijkstraNode cur = heap.Pop();
                int u = cur.JunctionIndex;
                float bestDist = junctionDist[u];
                int bestOwner = junctionOwner[u];

                if (cur.Distance > bestDist + 1e-5f)
                    continue;
                if (math.abs(cur.Distance - bestDist) <= 1e-5f && cur.RegionId != bestOwner)
                    continue;

                var edges = adj[u];
                for (int e = 0; e < edges.Count; e++)
                {
                    var edge = edges[e];
                    int v = edge.ToJunction;
                    float candDist = bestDist + edge.Weight;
                    float prevDist = junctionDist[v];

                    bool isBetter = candDist < prevDist - 1e-5f ||
                                    (math.abs(candDist - prevDist) <= 1e-5f && bestOwner < junctionOwner[v]);
                    if (isBetter)
                    {
                        junctionDist[v] = candDist;
                        junctionOwner[v] = bestOwner;
                        heap.Push(new DijkstraNode(v, bestOwner, candDist));
                    }
                }
            }

            // -----------------------------------------------------------------
            // 5. Partition every lane by undirected road-length distance midpoint
            // -----------------------------------------------------------------
            var (lanePartitions, boundaryEdges, laneToBoundaryEdgeIndex, neighborSets, boundaryLaneSets) =
                VoronoiBoundarySplitter.Split(graph, regionCount, junctionOwner, junctionDist);

            // -----------------------------------------------------------------
            // 6. Flatten region metadata arrays for cache-friendly O(1) queries
            // -----------------------------------------------------------------
            var flatClusterJuncs = new List<int>();
            var flatNeighbors = new List<int>();
            var flatBoundaryLanes = new List<int>();
            var regions = new VoronoiRegionCluster[regionCount];
            var scratch = new List<int>();

            for (int r = 0; r < regionCount; r++)
            {
                int jStart = flatClusterJuncs.Count;
                List<int> members = selectedMembers[r];
                members.Sort();
                flatClusterJuncs.AddRange(members);

                int nStart = flatNeighbors.Count;
                scratch.Clear();
                scratch.AddRange(neighborSets[r]);
                scratch.Sort();
                flatNeighbors.AddRange(scratch);

                int bStart = flatBoundaryLanes.Count;
                scratch.Clear();
                scratch.AddRange(boundaryLaneSets[r]);
                scratch.Sort();
                flatBoundaryLanes.AddRange(scratch);

                regions[r] = new VoronoiRegionCluster(
                    regionId: r,
                    representativeJunctionIndex: selectedRepJunc[r],
                    layer: selectedLayer[r],
                    centerPosition: selectedCenter[r],
                    hasTrafficSignal: selectedHasSignal[r],
                    junctionStart: jStart,
                    junctionCount: members.Count,
                    neighborStart: nStart,
                    neighborCount: neighborSets[r].Count,
                    boundaryLaneStart: bStart,
                    boundaryLaneCount: boundaryLaneSets[r].Count);
            }

            return new VoronoiRegionMap(
                regions,
                lanePartitions,
                junctionToClusterRegion,
                junctionOwner,
                junctionDist,
                flatClusterJuncs.ToArray(),
                flatNeighbors.ToArray(),
                flatBoundaryLanes.ToArray(),
                boundaryEdges.ToArray(),
                laneToBoundaryEdgeIndex);
        }

        private static bool IsEligibleRegionCluster(
            List<int> members,
            TrafficGraphData graph,
            HashSet<long>[] juncIncidentSegments,
            VoronoiClusterSelectionMode mode,
            int minIncidentSegments,
            out bool hasSignal,
            out int repJunc,
            out float3 centerPos,
            out sbyte layer)
        {
            hasSignal = false;
            bool hasControl = false;
            bool hasAnyLane = false;
            var distinctSegments = new HashSet<long>();
            float3 posSum = float3.zero;
            repJunc = members[0];
            int repScore = -1;
            layer = graph.Junctions[members[0]].Layer;

            for (int i = 0; i < members.Count; i++)
            {
                int j = members[i];
                JunctionData jd = graph.Junctions[j];
                posSum += jd.Position;

                bool isSig = jd.ControlKind == TrafficControlKind.TrafficSignal;
                if (isSig) hasSignal = true;
                if (jd.ControlKind != TrafficControlKind.None) hasControl = true;
                if (jd.IncomingLaneCount > 0 || jd.TransitionCount > 0) hasAnyLane = true;

                HashSet<long> segs = juncIncidentSegments[j];
                if (segs.Count > 0)
                {
                    hasAnyLane = true;
                    foreach (long s in segs)
                        distinctSegments.Add(s);
                }

                // Prefer signaled junction as representative, then higher incoming count, then lowest index.
                int score = (isSig ? 100000 : 0) + (jd.ControlKind != TrafficControlKind.None ? 10000 : 0) + jd.IncomingLaneCount * 10 + segs.Count;
                if (score > repScore || (score == repScore && j < repJunc))
                {
                    repScore = score;
                    repJunc = j;
                }
            }

            centerPos = posSum / math.max(1, members.Count);

            if (!hasAnyLane)
                return false;

            if (mode == VoronoiClusterSelectionMode.AllConnectedClusters)
                return true;

            return hasSignal || hasControl || distinctSegments.Count >= minIncidentSegments;
        }

        private sealed class MinHeap
        {
            private readonly List<DijkstraNode> _items = new List<DijkstraNode>(64);

            public int Count => _items.Count;

            public void Push(DijkstraNode item)
            {
                _items.Add(item);
                int i = _items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (Compare(_items[i], _items[parent]) >= 0)
                        break;

                    DijkstraNode tmp = _items[i];
                    _items[i] = _items[parent];
                    _items[parent] = tmp;
                    i = parent;
                }
            }

            public DijkstraNode Pop()
            {
                int last = _items.Count - 1;
                DijkstraNode top = _items[0];
                _items[0] = _items[last];
                _items.RemoveAt(last);

                int i = 0;
                int count = _items.Count;
                while (true)
                {
                    int left = (i << 1) + 1;
                    int right = left + 1;
                    int smallest = i;

                    if (left < count && Compare(_items[left], _items[smallest]) < 0)
                        smallest = left;
                    if (right < count && Compare(_items[right], _items[smallest]) < 0)
                        smallest = right;

                    if (smallest == i)
                        break;

                    DijkstraNode tmp = _items[i];
                    _items[i] = _items[smallest];
                    _items[smallest] = tmp;
                    i = smallest;
                }
                return top;
            }

            private static int Compare(DijkstraNode a, DijkstraNode b)
            {
                int dCmp = a.Distance.CompareTo(b.Distance);
                if (dCmp != 0) return dCmp;
                int rCmp = a.RegionId.CompareTo(b.RegionId);
                if (rCmp != 0) return rCmp;
                return a.JunctionIndex.CompareTo(b.JunctionIndex);
            }
        }
    }
}
