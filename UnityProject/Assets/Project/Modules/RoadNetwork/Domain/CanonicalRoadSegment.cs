using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork
{
    public enum ServiceAlleyKind : byte
    {
        None = 0,
        Shared = 1,
        MotorbikeOnly = 2
    }

    /// <summary>
    /// Represents an undivided linear road section between two junctions or attribute transitions.
    /// Acts as the parent container for parallel directed lanes.
    /// </summary>
    [Serializable]
    public class CanonicalRoadSegment
    {
        /// <summary>
        /// Deterministic stable unique segment ID: (OsmWayId << 16) | (uint)SubIndex.
        /// </summary>
        public long SegmentId;

        /// <summary>
        /// Original OSM Way identifier.
        /// </summary>
        public ulong OsmWayId;

        /// <summary>
        /// Sub-segment index within the original OSM way if split across junctions.
        /// </summary>
        public int SubSegmentIndex;

        /// <summary>
        /// Road name or "Unnamed".
        /// </summary>
        public string RoadName = "";

        /// <summary>
        /// Highway functional class (motorway, primary, residential, etc.).
        /// </summary>
        public RoadClass RoadClass;

        // Keep access independent of width: a measured wide alley may still exclude cars.
        public ServiceAlleyKind AlleyKind;
        public bool IsNarrowAlley => AlleyKind != ServiceAlleyKind.None &&
                                     TotalWidth > 0f && TotalWidth <= RoadWidthProfile.SharedAlleyWidthMeters;

        /// <summary>
        /// Directional traffic permissions (Forward, Backward, TwoWay).
        /// </summary>
        public OnewayType Oneway;

        /// <summary>
        /// Number of lanes traveling in the forward direction.
        /// </summary>
        public int ForwardLaneCount;

        /// <summary>
        /// Number of lanes traveling in the backward direction.
        /// </summary>
        public int BackwardLaneCount;

        /// <summary>
        /// Total lane count across all directions (ForwardLaneCount + BackwardLaneCount).
        /// </summary>
        public int TotalLaneCount;

        /// <summary>
        /// Total physical road surface width in meters.
        /// </summary>
        public float TotalWidth;

        /// <summary>
        /// Total carriageway width for forward lanes in meters.
        /// </summary>
        public float ForwardWidth;

        /// <summary>
        /// Total carriageway width for backward lanes in meters.
        /// </summary>
        public float BackwardWidth;

        /// <summary>
        /// Speed limit in meters per second (m/s).
        /// </summary>
        public float SpeedLimitMps;

        /// <summary>
        /// Vertical grade layer (-5 to +5, default 0).
        /// </summary>
        public sbyte Layer;

        /// <summary>
        /// True if bridge=yes.
        /// </summary>
        public bool IsBridge;

        /// <summary>
        /// True if tunnel=yes.
        /// </summary>
        public bool IsTunnel;

        /// <summary>
        /// True if junction=roundabout.
        /// </summary>
        public bool IsRoundabout;

        /// <summary>
        /// Reference polyline points in local Unity coordinates (X=East, Y=Elevation, Z=North).
        /// Ordered according to the original OSM Way node sequence.
        /// </summary>
        public Vector3[] Polyline;
        public Vector3[] PolylineLocal { get => Polyline; set => Polyline = value; }

        /// <summary>
        /// Corresponding OSM Node IDs for each polyline point.
        /// </summary>
        public ulong[] OsmNodeIds;

        /// <summary>
        /// Arc length of the segment centerline in meters.
        /// </summary>
        public float Length;

        /// <summary>
        /// Stable lane IDs for forward lanes (ordered inner-to-outer or left-to-right).
        /// </summary>
        public List<string> ForwardLaneIds = new List<string>();

        /// <summary>
        /// Stable lane IDs for backward lanes.
        /// </summary>
        public List<string> BackwardLaneIds = new List<string>();

        /// <summary>
        /// Provenance tracking for key attributes.
        /// </summary>
        public SourceConfidence LaneConfidence;
        public SourceConfidence WidthConfidence;
        public SourceConfidence SpeedConfidence;

        public ulong StartNodeId => (OsmNodeIds != null && OsmNodeIds.Length > 0) ? OsmNodeIds[0] : 0;
        public ulong EndNodeId => (OsmNodeIds != null && OsmNodeIds.Length > 0) ? OsmNodeIds[OsmNodeIds.Length - 1] : 0;

        public Vector3 StartPosition => (Polyline != null && Polyline.Length > 0) ? Polyline[0] : Vector3.zero;
        public Vector3 EndPosition => (Polyline != null && Polyline.Length > 0) ? Polyline[Polyline.Length - 1] : Vector3.zero;

        public static long CreateStableId(ulong osmWayId, int subIndex)
        {
            return ((long)osmWayId << 16) | (long)(subIndex & 0xFFFF);
        }
    }
}
