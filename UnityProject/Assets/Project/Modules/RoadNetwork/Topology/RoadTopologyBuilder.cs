using System;
using System.Collections.Generic;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Public facade orchestrating canonical road topology construction inside <c>Project.RoadNetwork</c>:
    /// turn restriction resolution, grade-separated segment splitting, directed lane generation,
    /// and junction turn-curve assembly.
    /// </summary>
    public sealed class RoadTopologyBuilder
    {
        /// <summary>
        /// Builds a canonical <see cref="RoadNetworkData"/> topology graph from source-agnostic inputs.
        /// </summary>
        public RoadNetworkData Build(
            IReadOnlyList<RoadWayInput> ways,
            IReadOnlyDictionary<ulong, JunctionNodeInput> junctionNodes,
            IReadOnlyList<TurnRestrictionInput> restrictions,
            RoadTopologyBuildOptions options,
            MapMetadata metadata = null)
        {
            var network = new RoadNetworkData
            {
                Metadata = metadata ?? new MapMetadata()
            };

            Populate(network, ways, junctionNodes, restrictions, options);
            return network;
        }

        /// <summary>
        /// Populates segments, directed lanes, junctions, and turn restrictions on an existing
        /// <see cref="RoadNetworkData"/> instance in deterministic pipeline order.
        /// </summary>
        public void Populate(
            RoadNetworkData network,
            IReadOnlyList<RoadWayInput> ways,
            IReadOnlyDictionary<ulong, JunctionNodeInput> junctionNodes,
            IReadOnlyList<TurnRestrictionInput> restrictions,
            RoadTopologyBuildOptions options)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));

            network.Restrictions = TurnRestrictionResolver.ResolveRestrictions(restrictions);

            List<SplitSegmentEntry> splitSegments = SegmentSplitter.SplitRoadSegments(
                ways,
                options,
                network,
                out var nodeJunctionRegistry);

            LaneTopologyBuilder.BuildLanes(splitSegments, network);

            network.BuildIndexes();
            JunctionBuilder.BuildJunctions(network, nodeJunctionRegistry, junctionNodes);
            network.BuildIndexes();
        }
    }
}
