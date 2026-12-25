using System.Collections.Generic;
using Project.Map.Extraction;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Converts raw OSM turn restriction features into canonical <see cref="TurnRestriction"/>s
    /// and evaluates whether a turn between two ways through a junction node is forbidden.
    /// </summary>
    public static class TurnRestrictionResolver
    {
        public static List<TurnRestriction> ResolveRestrictions(IReadOnlyList<OsmRestrictionFeature> features)
        {
            var restrictions = new List<TurnRestriction>();
            if (features == null) return restrictions;

            for (int i = 0; i < features.Count; i++)
            {
                var f = features[i];
                if (RestrictionHelper.TryParse(f.RestrictionTag, out RestrictionType type, out bool isBanned))
                {
                    restrictions.Add(new TurnRestriction
                    {
                        RelationId = f.RelationId,
                        RestrictionType = type,
                        FromWayId = f.FromWayId,
                        ViaNodeId = f.ViaNodeId,
                        ToWayId = f.ToWayId,
                        IsBanned = isBanned
                    });
                }
            }

            return restrictions;
        }

        public static bool IsTurnRestricted(
            IReadOnlyList<TurnRestriction> restrictions,
            ulong viaNodeId,
            ulong fromWayId,
            ulong toWayId)
        {
            if (restrictions == null) return false;

            for (int i = 0; i < restrictions.Count; i++)
            {
                var restr = restrictions[i];
                if (restr.ViaNodeId == viaNodeId && restr.FromWayId == fromWayId)
                {
                    if (restr.IsBanned && restr.ToWayId == toWayId)
                    {
                        return true;
                    }
                    if (!restr.IsBanned && restr.ToWayId != toWayId)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
