using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Framework.Meso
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
        private readonly struct UndirectedEdge
        {
            public readonly int ToJunction;
            public readonly float Weight;

            public UndirectedEdge(int toJunction, float weight)
            {
                ToJunction = toJunction;
                Weight = weight;
            }
        }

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
            int laneCount = graph.Lanes.Length;
            int transCount = graph.Transitions.Length;

            float mergeRadius = math.max(0f, options.MergeRadiusMeters);
            float mergeRadiusSq = mergeRadius * mergeRadius;
            float maxConnectorLen = options.MaxConnectorLengthMeters > 0f
                ? options.MaxConnectorLengthMeters
                : math.max(mergeRadius * 1.5f, 24.0f);
            int minIncidentSegs = math.max(1, options.MinIncidentSegmentsForUnsignaled);

            // -----------------------------------------------------------------
            // 1. Build undirected road-length adjacency + direct connectivity lookup
            // -----------------------------------------------------------------
            var adj = new List<UndirectedEdge>[juncCount];
            var shortConnectedPairs = new HashSet<long>();
            var directTransitionPairs = new HashSet<long>();
            var juncIncidentSegments = new HashSet<long>[juncCount];

            for (int j = 0; j < juncCount; j++)
            {
                adj[j] = new List<UndirectedEdge>(4);
                juncIncidentSegments[j] = new HashSet<long>();
            }

            for (int l = 0; l < laneCount; l++)
            {
                LaneData lane = graph.Lanes[l];
                if ((VehicleTypeMask)lane.AllowedVehicleMask == VehicleTypeMask.None)
                    continue;

                int u = lane.UpstreamJunctionIndex;
                int d = lane.DownstreamJunctionIndex;
                bool validU = u >= 0 && u < juncCount;
                bool validD = d >= 0 && d < juncCount;

                if (validU) juncIncidentSegments[u].Add(lane.ParentSegmentId);
                if (validD) juncIncidentSegments[d].Add(lane.ParentSegmentId);

                if (validU && validD && u != d)
                {
                    JunctionData ju = graph.Junctions[u];
                    JunctionData jd = graph.Junctions[d];

                    // Enforce grade separation: never link junctions across different layers.
                    if (ju.Layer == jd.Layer && lane.Layer == ju.Layer)
                    {
                        float weight = math.max(0.01f, lane.Length);
                        adj[u].Add(new UndirectedEdge(d, weight));
                        adj[d].Add(new UndirectedEdge(u, weight));

                        if (lane.Length <= maxConnectorLen)
                        {
                            shortConnectedPairs.Add(MakeUndirectedPairKey(u, d));
                        }
                    }
                }
            }

            // Record direct transition connectivity between junctions (only same-layer).
            for (int t = 0; t < transCount; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.FromLaneIndex < 0 || tr.FromLaneIndex >= laneCount) continue;
                if (tr.ToLaneIndex < 0 || tr.ToLaneIndex >= laneCount) continue;

                LaneData fromLane = graph.Lanes[tr.FromLaneIndex];
                LaneData toLane = graph.Lanes[tr.ToLaneIndex];
                if (fromLane.Layer != toLane.Layer) continue;

                int a = fromLane.DownstreamJunctionIndex;
                int b = toLane.UpstreamJunctionIndex;
                if (a >= 0 && a < juncCount && b >= 0 && b < juncCount && a != b)
                {
                    JunctionData ja = graph.Junctions[a];
                    JunctionData jb = graph.Junctions[b];
                    if (ja.Layer == jb.Layer && ja.Layer == fromLane.Layer)
                    {
                        directTransitionPairs.Add(MakeUndirectedPairKey(a, b));
                        float w = math.max(0.01f, tr.CurveLength);
                        adj[a].Add(new UndirectedEdge(b, w));
                        adj[b].Add(new UndirectedEdge(a, w));
                    }
                }
            }

            // -----------------------------------------------------------------
            // 2. Merge multi-node intersections (same-layer + proximity + VERIFIED connectivity)
            // -----------------------------------------------------------------
            var uf = new UnionFind(juncCount);

            // First check explicit NearbyJunctionIndex candidates from TrafficGraphBuilder
            for (int j = 0; j < juncCount; j++)
            {
                JunctionData jData = graph.Junctions[j];
                int nearby = jData.NearbyJunctionIndex;
                if (nearby < 0 || nearby >= juncCount || nearby == j)
                    continue;

                TryMergeCandidate(j, nearby, graph, mergeRadiusSq, shortConnectedPairs, directTransitionPairs, uf);
            }

            // Also check all connected short pairs so 3+ node OSM intersections merge completely
            // (since NearbyJunctionIndex only stores the single closest neighbor per node).
            foreach (long pairKey in shortConnectedPairs)
            {
                UnpackPairKey(pairKey, out int a, out int b);
                TryMergeCandidate(a, b, graph, mergeRadiusSq, shortConnectedPairs, directTransitionPairs, uf);
            }
            foreach (long pairKey in directTransitionPairs)
            {
                UnpackPairKey(pairKey, out int a, out int b);
                TryMergeCandidate(a, b, graph, mergeRadiusSq, shortConnectedPairs, directTransitionPairs, uf);
            }

            // Group junctions by union-find root (deterministic order by ascending root index)
            var rootToMembers = new Dictionary<int, List<int>>();
            var orderedRoots = new List<int>();
            for (int j = 0; j < juncCount; j++)
            {
                int root = uf.Find(j);
                if (!rootToMembers.TryGetValue(root, out var members))
                {
                    members = new List<int>(2);
                    rootToMembers[root] = members;
                    orderedRoots.Add(root);
                }
                members.Add(j);
            }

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

            for (int i = 0; i < orderedRoots.Count; i++)
            {
                List<int> members = rootToMembers[orderedRoots[i]];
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

                List<UndirectedEdge> edges = adj[u];
                for (int e = 0; e < edges.Count; e++)
                {
                    UndirectedEdge edge = edges[e];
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

                if (hasU && !hasD)
                {
                    int rU = junctionOwner[u];
                    float dU = junctionDist[u];
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, rU, rU, len, len, dU, dU + len, false);
                    continue;
                }

                if (!hasU && hasD)
                {
                    int rD = junctionOwner[d];
                    float dD = junctionDist[d];
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, rD, rD, 0f, len, dD + len, dD, false);
                    continue;
                }

                // Both upstream and downstream ends are connected to Voronoi regions.
                int upRegion = junctionOwner[u];
                int downRegion = junctionOwner[d];
                float upDist = junctionDist[u];
                float downDist = junctionDist[d];

                if (upRegion == downRegion)
                {
                    lanePartitions[l] = new LaneVoronoiPartition(
                        l, upRegion, upRegion, len, len, upDist, downDist, false);
                    continue;
                }

                // Exact Voronoi bisector along undirected road length:
                //   upDist + s = downDist + (len - s)  =>  s = 0.5 * (len + downDist - upDist)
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

        private static void TryMergeCandidate(
            int a,
            int b,
            TrafficGraphData graph,
            float mergeRadiusSq,
            HashSet<long> shortConnectedPairs,
            HashSet<long> directTransitionPairs,
            UnionFind uf)
        {
            if (a == b) return;
            if (uf.Find(a) == uf.Find(b)) return;

            JunctionData ja = graph.Junctions[a];
            JunctionData jb = graph.Junctions[b];

            // Must be on the same layer (never merge overpass with road beneath).
            if (ja.Layer != jb.Layer) return;

            // Must be within merge radius on XZ plane.
            float distSq = math.distancesq(ja.Position.xz, jb.Position.xz);
            if (distSq > mergeRadiusSq) return;

            // NearbyJunctionIndex is only a candidate: REQUIRE verified lane or transition connectivity!
            long key = MakeUndirectedPairKey(a, b);
            if (!shortConnectedPairs.Contains(key) && !directTransitionPairs.Contains(key))
                return;

            uf.Union(a, b);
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

        private static long MakeUndirectedPairKey(int a, int b)
        {
            if (a > b)
            {
                int tmp = a;
                a = b;
                b = tmp;
            }
            return ((long)a << 32) | (uint)b;
        }

        private static void UnpackPairKey(long key, out int a, out int b)
        {
            a = (int)(key >> 32);
            b = (int)(uint)(key & 0xFFFFFFFFL);
        }

        private sealed class UnionFind
        {
            private readonly int[] _parent;
            private readonly byte[] _rank;

            public UnionFind(int count)
            {
                _parent = new int[count];
                _rank = new byte[count];
                for (int i = 0; i < count; i++)
                    _parent[i] = i;
            }

            public int Find(int x)
            {
                while (_parent[x] != x)
                {
                    _parent[x] = _parent[_parent[x]];
                    x = _parent[x];
                }
                return x;
            }

            public void Union(int a, int b)
            {
                int ra = Find(a);
                int rb = Find(b);
                if (ra == rb) return;

                if (_rank[ra] < _rank[rb])
                {
                    _parent[ra] = rb;
                }
                else if (_rank[ra] > _rank[rb])
                {
                    _parent[rb] = ra;
                }
                else
                {
                    _parent[rb] = ra;
                    _rank[ra]++;
                }
            }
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
