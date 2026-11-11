// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficGraphBlob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Adapted from maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// Redesigned to consume canonical RoadNetworkData (F-04/F-05) via unmanaged BlobAsset.
// ==============================================================================

using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// Unmanaged Blob representation of an intersection / junction node.
    /// </summary>
    public struct BlobTrafficNode
    {
        public ulong JunctionId;
        public ulong OsmNodeId;
        public float3 Position;
        public sbyte Layer;
        public int ControlType; // Matches MapData.TrafficControlType enum
        public float SignalCycleTime;
        public int ActivePhase;
        public float PhaseCountdown;

        public BlobArray<int> ConnectedSegmentIndices;
        public BlobArray<int> IncomingLaneIndices;
        public BlobArray<int> OutgoingLaneIndices;
    }

    /// <summary>
    /// Unmanaged Blob representation of an atomic directed lane.
    /// Centerline points are ordered strictly in legal travel direction.
    /// </summary>
    public struct BlobTrafficLane
    {
        public int LaneIndex;
        public long ParentSegmentId;
        public ulong OsmWayId;
        public int RelativeLaneIndex;
        public int TravelDirection; // +1 = Forward, -1 = Backward
        public float Width;
        public float SpeedLimitMps;
        public uint TurnMask; // Matches MapData.TurnDirection bitmask
        public float Length;
        public float3 EntryPosition;
        public float3 ExitPosition;
        public float3 EntryForward;
        public float3 ExitForward;
        public int DownstreamJunctionIndex; // Index into Nodes array (-1 if none)

        public BlobArray<float3> Centerline;
        public BlobArray<int> SuccessorLaneIndices;
        public BlobArray<int> PredecessorLaneIndices;
    }

    /// <summary>
    /// Unmanaged Blob representation of an undivided road segment.
    /// </summary>
    public struct BlobTrafficSegment
    {
        public long SegmentId;
        public ulong OsmWayId;
        public int SubSegmentIndex;
        public int RoadClass; // Matches MapData.RoadClass enum
        public int Oneway;    // Matches MapData.OnewayType enum
        public int ForwardLaneCount;
        public int BackwardLaneCount;
        public int TotalLaneCount;
        public float TotalWidth;
        public float SpeedLimitMps;
        public sbyte Layer;
        public bool IsBridge;
        public bool IsTunnel;
        public bool IsRoundabout;

        public BlobArray<int> LaneIndices;
        public BlobArray<float3> Polyline;
    }

    /// <summary>
    /// Unmanaged Blob representation of a turn restriction relation.
    /// </summary>
    public struct BlobTurnRestriction
    {
        public ulong RelationId;
        public ulong FromWayId;
        public ulong ViaNodeId;
        public ulong ToWayId;
        public int RestrictionType; // Matches MapData.RestrictionType enum
        public bool IsBanned;       // true for no_*, false for only_*
    }

    /// <summary>
    /// Root BlobAsset container for the complete directed traffic graph.
    /// Stored in contiguous unmanaged memory for zero-allocation Burst job access.
    /// </summary>
    public struct TrafficGraphBlob
    {
        public double OriginLatitude;
        public double OriginLongitude;
        public double OriginElevation;
        public float ScaleCorrection;
        public float3 BoundsMin;
        public float3 BoundsMax;

        public BlobArray<BlobTrafficSegment> Segments;
        public BlobArray<BlobTrafficLane> Lanes;
        public BlobArray<BlobTrafficNode> Nodes;
        public BlobArray<BlobTurnRestriction> Restrictions;
    }
}
