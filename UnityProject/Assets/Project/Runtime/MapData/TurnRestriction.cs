using System;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Represents an OSM turn restriction relation (Relation:restriction).
    /// Enforces legal routing constraints at junctions (e.g. no_left_turn, only_straight_on).
    /// </summary>
    [Serializable]
    public class TurnRestriction
    {
        /// <summary>
        /// Original OSM Relation identifier.
        /// </summary>
        public ulong RelationId;

        /// <summary>
        /// Specific restriction type.
        /// </summary>
        public RestrictionType RestrictionType;

        /// <summary>
        /// Entry OSM Way ID (member role="from").
        /// </summary>
        public ulong FromWayId;

        /// <summary>
        /// Intersection OSM Node ID (member role="via").
        /// </summary>
        public ulong ViaNodeId;

        /// <summary>
        /// Exit OSM Way ID (member role="to").
        /// </summary>
        public ulong ToWayId;

        /// <summary>
        /// True for prohibitive restrictions ("no_*"), false for mandatory restrictions ("only_*").
        /// </summary>
        public bool IsBanned;
    }
}
