using System.Collections.Generic;
using BrainFrameWork;
using Project.Traffic.Framework;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Canonical BrainScope identifiers for the 3 orthogonal traffic decision axes.
    /// </summary>
    public static class TrafficScopeIds
    {
        public const string Longitudinal = "traffic.longitudinal";
        public const string Lateral = "traffic.lateral";
        public const string Routing = "traffic.routing";
    }

    /// <summary>
    /// Static reference-matched WorldQuery tokens exposing the 6 semantic traffic observation groups.
    /// </summary>
    public static class TrafficQueries
    {
        public static readonly WorldQuery<EgoObservation> Ego =
            new WorldQuery<EgoObservation>("traffic.ego");

        public static readonly WorldQuery<LaneObservation> Lane =
            new WorldQuery<LaneObservation>("traffic.lane");

        public static readonly WorldQuery<LeaderObservation> Leader =
            new WorldQuery<LeaderObservation>("traffic.leader");

        public static readonly WorldQuery<JunctionObservation> Junction =
            new WorldQuery<JunctionObservation>("traffic.junction");

        public static readonly WorldQuery<RouteObservation> Route =
            new WorldQuery<RouteObservation>("traffic.route");

        public static readonly WorldQuery<IReadOnlyList<NeighborObservation>> Neighbors =
            new WorldQuery<IReadOnlyList<NeighborObservation>>("traffic.neighbors");
    }
}
