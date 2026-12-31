using System.Collections.Generic;

namespace Project.RoadNetwork.Topology
{
    /// <summary>
    /// Converts source-agnostic <see cref="TurnRestrictionInput"/> entries into canonical
    /// <see cref="TurnRestriction"/> records and evaluates whether a turn through a junction node is forbidden.
    /// </summary>
    internal static class TurnRestrictionResolver
    {
        public static List<TurnRestriction> ResolveRestrictions(IReadOnlyList<TurnRestrictionInput> inputs)
        {
            var restrictions = new List<TurnRestriction>();
            if (inputs == null) return restrictions;

            for (int i = 0; i < inputs.Count; i++)
            {
                TurnRestrictionInput input = inputs[i];
                if (input == null) continue;

                restrictions.Add(new TurnRestriction
                {
                    RelationId = input.RelationId,
                    RestrictionType = input.RestrictionType,
                    FromWayId = input.FromWayId,
                    ViaNodeId = input.ViaNodeId,
                    ToWayId = input.ToWayId,
                    IsBanned = input.IsBanned
                });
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
