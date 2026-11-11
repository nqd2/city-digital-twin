using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Atomic directed lane unit for microscopic vehicle simulation and path routing.
    /// Centerline vertices are strictly ordered in the legal direction of vehicular motion.
    /// </summary>
    [Serializable]
    public class CanonicalLane
    {
        /// <summary>
        /// Stable lane ID: e.g. "{SegmentId}_fwd_{laneIdx}" or "{SegmentId}_bwd_{laneIdx}".
        /// </summary>
        public string LaneId;

        /// <summary>
        /// Parent road segment identifier.
        /// </summary>
        public long ParentSegmentId;

        /// <summary>
        /// Original OSM Way identifier.
        /// </summary>
        public ulong OsmWayId;

        /// <summary>
        /// Zero-based lane index within its directional carriageway (0 = inner / centerline-adjacent).
        /// </summary>
        public int RelativeLaneIndex;

        /// <summary>
        /// Legal travel direction: +1 = Forward (along OSM way nodes), -1 = Backward.
        /// </summary>
        public int TravelDirection;

        /// <summary>
        /// Width of this specific lane in meters.
        /// </summary>
        public float Width;

        /// <summary>
        /// Speed limit for vehicles on this lane in meters per second (m/s).
        /// </summary>
        public float SpeedLimitMps;

        /// <summary>
        /// Permitted turning maneuvers parsed from "turn:lanes" (Straight, Left, Right, etc.).
        /// </summary>
        public TurnDirection TurnMask;

        /// <summary>
        /// Centerline 3D coordinates ordered strictly in direction of vehicular movement.
        /// </summary>
        public Vector3[] Centerline;

        /// <summary>
        /// Total arc length of this lane in meters.
        /// </summary>
        public float Length;

        /// <summary>
        /// Downstream legal successor lane IDs reachable from the exit of this lane.
        /// </summary>
        public List<string> SuccessorLaneIds = new List<string>();

        /// <summary>
        /// Upstream feeder lane IDs leading into the entrance of this lane.
        /// </summary>
        public List<string> PredecessorLaneIds = new List<string>();

        /// <summary>
        /// Provenance tracking for this lane.
        /// </summary>
        public SourceConfidence Confidence;

        public Vector3 EntryPosition => (Centerline != null && Centerline.Length > 0) ? Centerline[0] : Vector3.zero;
        public Vector3 ExitPosition => (Centerline != null && Centerline.Length > 0) ? Centerline[Centerline.Length - 1] : Vector3.zero;

        public Vector3 EntryForward
        {
            get
            {
                if (Centerline == null || Centerline.Length < 2) return Vector3.forward;
                return (Centerline[1] - Centerline[0]).normalized;
            }
        }

        public Vector3 ExitForward
        {
            get
            {
                if (Centerline == null || Centerline.Length < 2) return Vector3.forward;
                return (Centerline[Centerline.Length - 1] - Centerline[Centerline.Length - 2]).normalized;
            }
        }

        public static string GenerateLaneId(long segmentId, int direction, int laneIndex)
        {
            string dirStr = direction >= 0 ? "fwd" : "bwd";
            return $"{segmentId}_{dirStr}_{laneIndex}";
        }
    }
}
