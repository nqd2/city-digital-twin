using System;
using Unity.Mathematics;

namespace Project.Traffic.Framework.Meso
{
    /// <summary>
    /// Precomputed metadata for one Voronoi region whose center is a merged intersection cluster.
    /// </summary>
    public readonly struct VoronoiRegionCluster
    {
        public readonly int RegionId;
        public readonly int RepresentativeJunctionIndex;
        public readonly sbyte Layer;
        public readonly float3 CenterPosition;
        public readonly bool HasTrafficSignal;
        public readonly int JunctionStart;
        public readonly int JunctionCount;
        public readonly int NeighborStart;
        public readonly int NeighborCount;
        public readonly int BoundaryLaneStart;
        public readonly int BoundaryLaneCount;

        public VoronoiRegionCluster(
            int regionId,
            int representativeJunctionIndex,
            sbyte layer,
            float3 centerPosition,
            bool hasTrafficSignal,
            int junctionStart,
            int junctionCount,
            int neighborStart,
            int neighborCount,
            int boundaryLaneStart,
            int boundaryLaneCount)
        {
            RegionId = regionId;
            RepresentativeJunctionIndex = representativeJunctionIndex;
            Layer = layer;
            CenterPosition = centerPosition;
            HasTrafficSignal = hasTrafficSignal;
            JunctionStart = junctionStart;
            JunctionCount = junctionCount;
            NeighborStart = neighborStart;
            NeighborCount = neighborCount;
            BoundaryLaneStart = boundaryLaneStart;
            BoundaryLaneCount = boundaryLaneCount;
        }
    }

    /// <summary>
    /// Precomputed Voronoi partition along one directed lane measured by undirected road-length distance.
    /// On a direct 200 m one-way lane A -> B, SplitDistance is 100 m:
    /// [0 .. 100) belongs to UpstreamRegionId (A), [100 .. 200] belongs to DownstreamRegionId (B).
    /// </summary>
    public readonly struct LaneVoronoiPartition
    {
        public readonly int LaneIndex;
        public readonly int UpstreamRegionId;
        public readonly int DownstreamRegionId;
        public readonly float SplitDistance;
        public readonly float LaneLength;
        public readonly float UpstreamEndDistanceToRegion;
        public readonly float DownstreamEndDistanceToRegion;
        public readonly bool IsSplit;

        public LaneVoronoiPartition(
            int laneIndex,
            int upstreamRegionId,
            int downstreamRegionId,
            float splitDistance,
            float laneLength,
            float upstreamEndDistanceToRegion,
            float downstreamEndDistanceToRegion,
            bool isSplit)
        {
            LaneIndex = laneIndex;
            UpstreamRegionId = upstreamRegionId;
            DownstreamRegionId = downstreamRegionId;
            SplitDistance = splitDistance;
            LaneLength = laneLength;
            UpstreamEndDistanceToRegion = upstreamEndDistanceToRegion;
            DownstreamEndDistanceToRegion = downstreamEndDistanceToRegion;
            IsSplit = isSplit;
        }

        /// <summary>
        /// O(1) ownership lookup for a position along this lane.
        /// Returns -1 if this lane is disconnected from every Voronoi region center.
        /// </summary>
        public int GetOwnerRegion(float distanceAlongLane)
        {
            if (!IsSplit)
            {
                return UpstreamRegionId >= 0 ? UpstreamRegionId : DownstreamRegionId;
            }

            return distanceAlongLane < SplitDistance ? UpstreamRegionId : DownstreamRegionId;
        }

        /// <summary>
        /// Returns the undirected road-length distance from distanceAlongLane to its owning region center,
        /// or float.PositiveInfinity if unowned.
        /// </summary>
        public float GetDistanceToOwnerRegion(float distanceAlongLane)
        {
            float d = math.clamp(distanceAlongLane, 0f, LaneLength);
            if (!IsSplit)
            {
                if (UpstreamRegionId < 0 && DownstreamRegionId < 0)
                    return float.PositiveInfinity;

                float fromUp = float.IsInfinity(UpstreamEndDistanceToRegion) ? float.PositiveInfinity : UpstreamEndDistanceToRegion + d;
                float fromDown = float.IsInfinity(DownstreamEndDistanceToRegion) ? float.PositiveInfinity : DownstreamEndDistanceToRegion + (LaneLength - d);
                return math.min(fromUp, fromDown);
            }

            if (d < SplitDistance)
                return UpstreamEndDistanceToRegion + d;

            return DownstreamEndDistanceToRegion + (LaneLength - d);
        }
    }

    /// <summary>
    /// Directed boundary edge where travel along a lane crosses from FromRegionId into ToRegionId.
    /// </summary>
    public readonly struct RegionBoundaryEdge
    {
        public readonly int LaneIndex;
        public readonly int FromRegionId;
        public readonly int ToRegionId;
        public readonly float SplitDistance;
        public readonly float LaneLength;

        public RegionBoundaryEdge(int laneIndex, int fromRegionId, int toRegionId, float splitDistance, float laneLength)
        {
            LaneIndex = laneIndex;
            FromRegionId = fromRegionId;
            ToRegionId = toRegionId;
            SplitDistance = splitDistance;
            LaneLength = laneLength;
        }
    }

    /// <summary>
    /// Controls how multi-node intersection clusters are merged and selected as Voronoi region centers.
    /// </summary>
    public enum VoronoiClusterSelectionMode : byte
    {
        /// <summary>
        /// Default: select real intersections (TrafficSignal, Yield, Stop, Roundabout, or >= MinIncidentSegments distinct segments).
        /// Skips degree-2 pass-through split nodes on real OSM maps.
        /// </summary>
        IntersectionsOnly = 0,

        /// <summary>
        /// Select every merged connected cluster with at least one incident lane (useful for minimal synthetic A -> B graphs).
        /// </summary>
        AllConnectedClusters = 1
    }

    /// <summary>
    /// Configuration options for VoronoiRegionBuilder.Build.
    /// </summary>
    [Serializable]
    public struct VoronoiBuilderOptions
    {
        /// <summary>
        /// Maximum planar XZ distance (meters) between same-layer candidate nodes to merge.
        /// Matches TrafficGraphBuilder.NearbyJunctionIndex (16m).
        /// </summary>
        public float MergeRadiusMeters;

        /// <summary>
        /// Maximum direct lane length (meters) allowed to count as an internal intersection connector when merging two nearby nodes.
        /// </summary>
        public float MaxConnectorLengthMeters;

        /// <summary>
        /// Minimum number of distinct connected road segments for an unsignaled cluster to qualify as a real intersection.
        /// </summary>
        public int MinIncidentSegmentsForUnsignaled;

        /// <summary>
        /// How clusters are selected as Voronoi region centers.
        /// </summary>
        public VoronoiClusterSelectionMode SelectionMode;

        public static VoronoiBuilderOptions Default => new VoronoiBuilderOptions
        {
            MergeRadiusMeters = 16.0f,
            MaxConnectorLengthMeters = 24.0f,
            MinIncidentSegmentsForUnsignaled = 3,
            SelectionMode = VoronoiClusterSelectionMode.IntersectionsOnly
        };

        public static VoronoiBuilderOptions AllJunctions => new VoronoiBuilderOptions
        {
            MergeRadiusMeters = 16.0f,
            MaxConnectorLengthMeters = 24.0f,
            MinIncidentSegmentsForUnsignaled = 1,
            SelectionMode = VoronoiClusterSelectionMode.AllConnectedClusters
        };
    }

    /// <summary>
    /// Immutable precomputed Voronoi partition map over a TrafficGraphData instance.
    /// Supports O(1) owner-region lookup for lanes, junctions, transitions, and boundary edges.
    /// Zero coupling to MapData or BrainFramework.
    /// </summary>
    public sealed class VoronoiRegionMap
    {
        private readonly VoronoiRegionCluster[] _regions;
        private readonly LaneVoronoiPartition[] _lanePartitions;
        private readonly int[] _junctionToClusterRegion;
        private readonly int[] _junctionToNearestRegion;
        private readonly float[] _junctionDistanceToRegion;
        private readonly int[] _clusterJunctionIndices;
        private readonly int[] _neighborRegionIds;
        private readonly int[] _boundaryLaneIndices;
        private readonly RegionBoundaryEdge[] _boundaryEdges;
        private readonly int[] _laneToBoundaryEdgeIndex;

        public int RegionCount => _regions.Length;
        public int LaneCount => _lanePartitions.Length;
        public int JunctionCount => _junctionToClusterRegion.Length;
        public int BoundaryEdgeCount => _boundaryEdges.Length;

        public VoronoiRegionCluster[] Regions => _regions;
        public LaneVoronoiPartition[] LanePartitions => _lanePartitions;
        public int[] JunctionToClusterRegion => _junctionToClusterRegion;
        public int[] JunctionToNearestRegion => _junctionToNearestRegion;
        public float[] JunctionDistanceToRegion => _junctionDistanceToRegion;
        public int[] ClusterJunctionIndices => _clusterJunctionIndices;
        public int[] NeighborRegionIds => _neighborRegionIds;
        public int[] BoundaryLaneIndices => _boundaryLaneIndices;
        public RegionBoundaryEdge[] BoundaryEdges => _boundaryEdges;

        internal VoronoiRegionMap(
            VoronoiRegionCluster[] regions,
            LaneVoronoiPartition[] lanePartitions,
            int[] junctionToClusterRegion,
            int[] junctionToNearestRegion,
            float[] junctionDistanceToRegion,
            int[] clusterJunctionIndices,
            int[] neighborRegionIds,
            int[] boundaryLaneIndices,
            RegionBoundaryEdge[] boundaryEdges,
            int[] laneToBoundaryEdgeIndex)
        {
            _regions = regions ?? Array.Empty<VoronoiRegionCluster>();
            _lanePartitions = lanePartitions ?? Array.Empty<LaneVoronoiPartition>();
            _junctionToClusterRegion = junctionToClusterRegion ?? Array.Empty<int>();
            _junctionToNearestRegion = junctionToNearestRegion ?? Array.Empty<int>();
            _junctionDistanceToRegion = junctionDistanceToRegion ?? Array.Empty<float>();
            _clusterJunctionIndices = clusterJunctionIndices ?? Array.Empty<int>();
            _neighborRegionIds = neighborRegionIds ?? Array.Empty<int>();
            _boundaryLaneIndices = boundaryLaneIndices ?? Array.Empty<int>();
            _boundaryEdges = boundaryEdges ?? Array.Empty<RegionBoundaryEdge>();
            _laneToBoundaryEdgeIndex = laneToBoundaryEdgeIndex ?? Array.Empty<int>();
        }

        /// <summary>
        /// O(1) lookup of the owning Voronoi region ID at distanceAlongLane on laneIndex.
        /// Returns -1 if laneIndex is invalid or disconnected from every region center.
        /// </summary>
        public int GetOwnerRegion(int laneIndex, float distanceAlongLane)
        {
            if ((uint)laneIndex >= (uint)_lanePartitions.Length)
                return -1;

            return _lanePartitions[laneIndex].GetOwnerRegion(distanceAlongLane);
        }

        /// <summary>
        /// O(1) lookup of the nearest Voronoi region ID for a junction by undirected road-length distance.
        /// Returns -1 if junctionIndex is invalid or disconnected.
        /// </summary>
        public int GetOwnerRegionForJunction(int junctionIndex)
        {
            if ((uint)junctionIndex >= (uint)_junctionToNearestRegion.Length)
                return -1;

            return _junctionToNearestRegion[junctionIndex];
        }

        /// <summary>
        /// O(1) lookup of the region ID whose center cluster contains junctionIndex.
        /// Returns -1 if the junction is not part of a region center cluster.
        /// </summary>
        public int GetClusterRegionForJunction(int junctionIndex)
        {
            if ((uint)junctionIndex >= (uint)_junctionToClusterRegion.Length)
                return -1;

            return _junctionToClusterRegion[junctionIndex];
        }

        /// <summary>
        /// O(1) lookup of the owning Voronoi region ID for a transition curve across a junction.
        /// </summary>
        public int GetOwnerRegionForTransition(TrafficGraphData graph, int transitionIndex)
        {
            if (graph == null || !graph.IsCreated || (uint)transitionIndex >= (uint)graph.Transitions.Length)
                return -1;

            LaneTransition tr = graph.Transitions[transitionIndex];
            int jRegion = GetOwnerRegionForJunction(tr.JunctionIndex);
            if (jRegion >= 0)
                return jRegion;

            if ((uint)tr.FromLaneIndex < (uint)_lanePartitions.Length)
            {
                LaneVoronoiPartition fromPart = _lanePartitions[tr.FromLaneIndex];
                return fromPart.GetOwnerRegion(fromPart.LaneLength);
            }

            return -1;
        }

        /// <summary>
        /// O(1) lookup of the full lane partition metadata.
        /// </summary>
        public LaneVoronoiPartition GetLanePartition(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_lanePartitions.Length)
                return new LaneVoronoiPartition(-1, -1, -1, 0f, 0f, float.PositiveInfinity, float.PositiveInfinity, false);

            return _lanePartitions[laneIndex];
        }

        /// <summary>
        /// O(1) lookup of a region cluster descriptor.
        /// </summary>
        public VoronoiRegionCluster GetRegion(int regionId)
        {
            if ((uint)regionId >= (uint)_regions.Length)
                throw new ArgumentOutOfRangeException(nameof(regionId));

            return _regions[regionId];
        }

        /// <summary>
        /// O(1) lookup of the road-length distance from a lane point to its owning region center.
        /// </summary>
        public float GetDistanceToOwnerRegion(int laneIndex, float distanceAlongLane)
        {
            if ((uint)laneIndex >= (uint)_lanePartitions.Length)
                return float.PositiveInfinity;

            return _lanePartitions[laneIndex].GetDistanceToOwnerRegion(distanceAlongLane);
        }

        /// <summary>
        /// O(1) lookup of whether laneIndex crosses a Voronoi region boundary.
        /// </summary>
        public bool TryGetBoundaryEdge(int laneIndex, out RegionBoundaryEdge edge)
        {
            if ((uint)laneIndex < (uint)_laneToBoundaryEdgeIndex.Length)
            {
                int idx = _laneToBoundaryEdgeIndex[laneIndex];
                if ((uint)idx < (uint)_boundaryEdges.Length)
                {
                    edge = _boundaryEdges[idx];
                    return true;
                }
            }

            edge = default;
            return false;
        }

        public int GetClusterJunctionCount(int regionId)
        {
            if ((uint)regionId >= (uint)_regions.Length) return 0;
            return _regions[regionId].JunctionCount;
        }

        public int GetClusterJunctionAt(int regionId, int offset)
        {
            VoronoiRegionCluster r = _regions[regionId];
            if ((uint)offset >= (uint)r.JunctionCount)
                throw new ArgumentOutOfRangeException(nameof(offset));

            return _clusterJunctionIndices[r.JunctionStart + offset];
        }

        public int GetNeighborCount(int regionId)
        {
            if ((uint)regionId >= (uint)_regions.Length) return 0;
            return _regions[regionId].NeighborCount;
        }

        public int GetNeighborAt(int regionId, int offset)
        {
            VoronoiRegionCluster r = _regions[regionId];
            if ((uint)offset >= (uint)r.NeighborCount)
                throw new ArgumentOutOfRangeException(nameof(offset));

            return _neighborRegionIds[r.NeighborStart + offset];
        }

        public bool AreNeighbors(int regionA, int regionB)
        {
            if (regionA == regionB || (uint)regionA >= (uint)_regions.Length || (uint)regionB >= (uint)_regions.Length)
                return false;

            VoronoiRegionCluster r = _regions[regionA];
            int end = r.NeighborStart + r.NeighborCount;
            for (int i = r.NeighborStart; i < end; i++)
            {
                if (_neighborRegionIds[i] == regionB)
                    return true;
            }
            return false;
        }

        public int GetBoundaryLaneCount(int regionId)
        {
            if ((uint)regionId >= (uint)_regions.Length) return 0;
            return _regions[regionId].BoundaryLaneCount;
        }

        public int GetBoundaryLaneAt(int regionId, int offset)
        {
            VoronoiRegionCluster r = _regions[regionId];
            if ((uint)offset >= (uint)r.BoundaryLaneCount)
                throw new ArgumentOutOfRangeException(nameof(offset));

            return _boundaryLaneIndices[r.BoundaryLaneStart + offset];
        }
    }
}
