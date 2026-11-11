// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: VehicleComponent.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// Adapted for directed lane graph routing (F-05/F-06).
// ==============================================================================

using System;
using Unity.Entities;
using Unity.Mathematics;

namespace Project.Runtime.Traffic
{
    [Serializable]
    public struct VehicleData : IComponentData
    {
        public uint Id;
        public int LaneIndex;          // Index into TrafficGraphBlob.Lanes
        public int SegmentIndex;       // Index into TrafficGraphBlob.Segments
        public float Speed;            // Current speed in m/s
        public float3 Forward;         // Forward motion direction vector
        public float Direction;        // +1.0f forward, -1.0f backward
        public float CurrentLanePos;   // Normalized 0.0 to 1.0 along current lane centerline
        public float3 Position;        // World position
        public int RelativeLane;       // Lane index in carriageway
        public float HitDistAhead;     // Sensed distance to vehicle in front (m)
        public int TargetLaneIndex;    // Planned successor lane, or -1

        public VehicleData(
            uint id,
            int laneIndex,
            int segmentIndex,
            float speed,
            float3 forward,
            float lanePos,
            float dir,
            float3 position,
            int relativeLane,
            float hitDistAhead)
        {
            Id = id;
            LaneIndex = laneIndex;
            SegmentIndex = segmentIndex;
            Speed = speed;
            Forward = forward;
            CurrentLanePos = lanePos;
            Direction = dir;
            Position = position;
            RelativeLane = relativeLane;
            HitDistAhead = hitDistAhead;
            TargetLaneIndex = -1;
        }
    }
}
