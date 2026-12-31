using System.Collections.Generic;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>Constructs same-layer adjacency and verified intersection clusters in junction order.</summary>
    internal static class VoronoiConnectorGraphBuilder
    {
        internal readonly struct UndirectedEdge
        {
            public readonly int ToJunction;
            public readonly float Weight;

            public UndirectedEdge(int toJunction, float weight)
            {
                ToJunction = toJunction;
                Weight = weight;
            }
        }

        public static (List<UndirectedEdge>[] adjacency, HashSet<long>[] incidents, List<List<int>> clusters)
            Build(TrafficGraphData graph, VoronoiBuilderOptions options)
        {
            int juncCount = graph.Junctions.Length;
            int laneCount = graph.Lanes.Length;
            int transCount = graph.Transitions.Length;

            float mergeRadius = math.max(0f, options.MergeRadiusMeters);
            float mergeRadiusSq = mergeRadius * mergeRadius;
            float maxConnectorLen = options.MaxConnectorLengthMeters > 0f
                ? options.MaxConnectorLengthMeters
                : math.max(mergeRadius * 1.5f, 24.0f);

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
                        ComputeEndpointSetbacks(graph, in lane, u, d, out float headOffset, out float tailOffset);
                        float weight = math.max(0.01f, headOffset + lane.Length + tailOffset);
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

            // Group junctions by union-find root (deterministic order by first junction encountered)
            var rootToMembers = new Dictionary<int, List<int>>();
            var clusters = new List<List<int>>();
            for (int j = 0; j < juncCount; j++)
            {
                int root = uf.Find(j);
                if (!rootToMembers.TryGetValue(root, out var members))
                {
                    members = new List<int>(2);
                    rootToMembers[root] = members;
                    clusters.Add(members);
                }
                members.Add(j);
            }

            return (adj, juncIncidentSegments, clusters);
        }

        /// <summary>
        /// Projects longitudinal setback distances along the lane entry/exit axes between junction centers
        /// and trimmed lane endpoints, excluding lateral lane rank offsets.
        /// </summary>
        internal static void ComputeEndpointSetbacks(
            TrafficGraphData graph,
            in LaneData lane,
            int u,
            int d,
            out float headOffset,
            out float tailOffset)
        {
            headOffset = 0f;
            tailOffset = 0f;
            int juncCount = graph.Junctions.Length;

            if (u >= 0 && u < juncCount)
            {
                float2 delta = lane.EntryPosition.xz - graph.Junctions[u].Position.xz;
                float2 fwd = math.normalizesafe(lane.EntryForward.xz, float2.zero);
                headOffset = math.clamp(math.dot(delta, fwd), 0f, 20f);
            }

            if (d >= 0 && d < juncCount)
            {
                float2 delta = graph.Junctions[d].Position.xz - lane.ExitPosition.xz;
                float2 fwd = math.normalizesafe(lane.ExitForward.xz, float2.zero);
                tailOffset = math.clamp(math.dot(delta, fwd), 0f, 20f);
            }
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
    }
}
