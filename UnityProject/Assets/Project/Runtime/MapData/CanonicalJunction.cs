using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Explicit connection path connecting an incoming lane to an outgoing lane through an intersection.
    /// </summary>
    [Serializable]
    public class LaneTurnConnection
    {
        public string ConnectionId;
        public string FromLaneId;
        public string ToLaneId;
        public TurnDirection TurnType;
        public Vector3[] CurveGeometry;
        public float Length;
        public byte ConflictGroup;

        public static string GenerateId(string fromLaneId, string toLaneId)
        {
            return $"{fromLaneId}->{toLaneId}";
        }
    }

    /// <summary>
    /// Represents an intersection or junction where multiple road segments meet at grade.
    /// </summary>
    [Serializable]
    public class CanonicalJunction
    {
        /// <summary>
        /// Unique junction ID (typically the OSM Node ID).
        /// </summary>
        public ulong JunctionId;

        /// <summary>
        /// OSM Node ID of the junction center.
        /// </summary>
        public ulong OsmNodeId;

        /// <summary>
        /// Local Unity position of the junction center.
        /// </summary>
        public Vector3 Position;

        /// <summary>
        /// Grade layer (-5 to +5). Intersecting ways with different layers do not connect.
        /// </summary>
        public sbyte Layer;

        /// <summary>
        /// Traffic control applied at this junction (signal, stop, yield, roundabout).
        /// </summary>
        public TrafficControlType ControlType;

        /// <summary>
        /// Traffic signal cycle duration in seconds (if signaled).
        /// </summary>
        public float SignalCycleTime = 60.0f;

        /// <summary>
        /// Road segment IDs terminating or originating at this junction.
        /// </summary>
        public List<long> ConnectedSegmentIds = new List<long>();

        /// <summary>
        /// Lanes entering the junction.
        /// </summary>
        public List<string> IncomingLaneIds = new List<string>();

        /// <summary>
        /// Lanes departing the junction.
        /// </summary>
        public List<string> OutgoingLaneIds = new List<string>();

        /// <summary>
        /// Legal turn connections through this intersection.
        /// </summary>
        public List<LaneTurnConnection> TurnConnections = new List<LaneTurnConnection>();

        /// <summary>
        /// Provenance tracking for junction control type.
        /// </summary>
        public SourceConfidence Confidence;
    }
}
