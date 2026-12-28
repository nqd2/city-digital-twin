using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Coordinate origin and spatial metadata for a traffic map.
    /// </summary>
    [Serializable]
    public class TrafficMapMetadata
    {
        public double OriginLatitude;
        public double OriginLongitude;
        public double OriginElevation;
        public float RadiusMeters;
        public float ScaleCorrection = 1.0f;
        public Bounds BoundingBoxLocal;
    }

    /// <summary>
    /// Map-agnostic road segment descriptor grouping parallel directed lanes.
    /// </summary>
    [Serializable]
    public class TrafficSegmentDescriptor
    {
        public long SegmentId;
        public ulong OsmWayId;
        public TrafficRoadClass RoadClass = TrafficRoadClass.Residential;
        public bool IsNarrowAlley;
        // A source restriction may narrow, never expand, the graph's physical eligibility rules.
        public VehicleTypeMask AllowedVehicleMask = VehicleTypeMask.All;
        public bool IsOneway;
        public bool IsRoundabout;
        public bool IsBridge;
        public bool IsTunnel;
        public sbyte Layer;
        public float SpeedLimitMps = 11.1f;
        public int ForwardLaneCount = 1;
        public int BackwardLaneCount;
    }

    /// <summary>
    /// Map-agnostic directed lane descriptor.
    /// CenterlinePoints are ordered in the legal direction of vehicular motion.
    /// </summary>
    [Serializable]
    public class TrafficLaneDescriptor
    {
        public string LaneId;
        public long ParentSegmentId;
        public ulong OsmWayId;
        public int RelativeLaneIndex;
        public int TravelDirection = 1; // +1 forward, -1 backward
        public float Width = 3.2f;
        public float SpeedLimitMps = 11.1f;
        public uint AllowedTurnMask = 0xFFu;
        public List<Vector3> CenterlinePoints = new List<Vector3>();
        public Vector3 EntryPosition;
        public Vector3 ExitPosition;
        public Vector3 EntryForward;
        public Vector3 ExitForward;
        public bool IsBoundaryEntry;
        public bool IsBoundaryExit;
        public bool IsRoundabout;
        public sbyte Layer;
        public bool IsMinorService;
        // A short approach was absorbed into this lane inside a wider crossing.
        internal bool RequiresCurbEntry;

        /// <summary>
        /// Optional explicit downstream successor lane IDs.
        /// TrafficGraphBuilder merges both SuccessorLaneIds and allowed junction TurnConnections.
        /// </summary>
        public List<string> SuccessorLaneIds = new List<string>();

        /// <summary>
        /// Optional upstream feeder lane IDs.
        /// </summary>
        public List<string> PredecessorLaneIds = new List<string>();
    }

    /// <summary>
    /// Explicit lane-to-lane turn connection across a junction.
    /// </summary>
    [Serializable]
    public class TrafficTurnConnectionDescriptor
    {
        public string FromLaneId;
        public string ToLaneId;
        public TrafficTurnDirection TurnDirection = TrafficTurnDirection.Straight;
        public bool IsAllowed = true;

        /// <summary>
        /// Optional precomputed curve polyline across the junction.
        /// When empty or non-monotonic, TrafficGraphBuilder synthesizes a smooth cubic Bezier curve.
        /// </summary>
        public List<Vector3> CurvePoints = new List<Vector3>();
    }

    /// <summary>
    /// Map-agnostic junction/intersection descriptor.
    /// </summary>
    [Serializable]
    public class TrafficJunctionDescriptor
    {
        public ulong JunctionId;
        public ulong OsmNodeId;
        public Vector3 Position;
        public sbyte Layer;
        public TrafficControlKind ControlKind = TrafficControlKind.None;
        public float SignalCycleTime = 60.0f;
        public List<string> IncomingLaneIds = new List<string>();
        public List<string> OutgoingLaneIds = new List<string>();
        public List<TrafficTurnConnectionDescriptor> TurnConnections = new List<TrafficTurnConnectionDescriptor>();
    }

    /// <summary>
    /// Map-agnostic turn restriction (prohibitory "no_*" or mandatory "only_*").
    /// Supports both segment/junction IDs (standalone maps) and OSM way/node IDs (OSM adapters).
    /// </summary>
    [Serializable]
    public class TrafficTurnRestrictionDescriptor
    {
        public ulong RestrictionId;
        public long FromSegmentId;
        public long ToSegmentId;
        public ulong ViaJunctionId;
        public bool IsProhibitory;
        public bool IsMandatory;

        // Optional OSM way/node identifiers preserved for OSM adapter compatibility
        public ulong FromOsmWayId;
        public ulong ToOsmWayId;
        public ulong ViaOsmNodeId;
    }

    /// <summary>
    /// Complete map-agnostic road network descriptor consumed by TrafficGraphBuilder.
    /// Has zero dependency on OSM, Project.Runtime.MapData, or any specific map authoring tool.
    /// </summary>
    [Serializable]
    public class TrafficMapDescriptor
    {
        public TrafficMapMetadata Metadata = new TrafficMapMetadata();
        public List<TrafficSegmentDescriptor> Segments = new List<TrafficSegmentDescriptor>();
        public List<TrafficLaneDescriptor> Lanes = new List<TrafficLaneDescriptor>();
        public List<TrafficJunctionDescriptor> Junctions = new List<TrafficJunctionDescriptor>();
        public List<TrafficTurnRestrictionDescriptor> Restrictions = new List<TrafficTurnRestrictionDescriptor>();

        [NonSerialized] private Dictionary<long, TrafficSegmentDescriptor> _segmentMap;
        [NonSerialized] private Dictionary<string, TrafficLaneDescriptor> _laneMap;
        [NonSerialized] private Dictionary<ulong, TrafficJunctionDescriptor> _junctionMap;

        public void BuildIndexes()
        {
            _segmentMap = new Dictionary<long, TrafficSegmentDescriptor>(Segments != null ? Segments.Count : 0);
            if (Segments != null)
            {
                for (int i = 0; i < Segments.Count; i++)
                {
                    var seg = Segments[i];
                    if (seg != null)
                    {
                        _segmentMap[seg.SegmentId] = seg;
                    }
                }
            }

            _laneMap = new Dictionary<string, TrafficLaneDescriptor>(Lanes != null ? Lanes.Count : 0);
            if (Lanes != null)
            {
                for (int i = 0; i < Lanes.Count; i++)
                {
                    var lane = Lanes[i];
                    if (lane != null && !string.IsNullOrEmpty(lane.LaneId))
                    {
                        _laneMap[lane.LaneId] = lane;
                    }
                }
            }

            _junctionMap = new Dictionary<ulong, TrafficJunctionDescriptor>(Junctions != null ? Junctions.Count : 0);
            if (Junctions != null)
            {
                for (int i = 0; i < Junctions.Count; i++)
                {
                    var junc = Junctions[i];
                    if (junc != null)
                    {
                        _junctionMap[junc.JunctionId] = junc;
                    }
                }
            }
        }

        public bool TryGetSegment(long segmentId, out TrafficSegmentDescriptor segment)
        {
            if (_segmentMap == null) BuildIndexes();
            return _segmentMap.TryGetValue(segmentId, out segment);
        }

        public bool TryGetLane(string laneId, out TrafficLaneDescriptor lane)
        {
            if (string.IsNullOrEmpty(laneId))
            {
                lane = null;
                return false;
            }

            if (_laneMap == null) BuildIndexes();
            return _laneMap.TryGetValue(laneId, out lane);
        }

        public bool TryGetJunction(ulong junctionId, out TrafficJunctionDescriptor junction)
        {
            if (_junctionMap == null) BuildIndexes();
            return _junctionMap.TryGetValue(junctionId, out junction);
        }
    }
}
