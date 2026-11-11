// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficLightComponent.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// Adapted for canonical junction signal phases (F-06).
// ==============================================================================

using System;
using Unity.Entities;

namespace Project.Runtime.Traffic
{
    [Serializable]
    public struct TrafficLightData : IComponentData
    {
        public int JunctionIndex;      // Index into TrafficGraphBlob.Nodes
        public float CycleTime;        // Total cycle time in seconds
        public float Countdown;        // Remaining time in current phase
        public int ActivePhase;        // Currently active phase index
        public int PhaseCount;         // Total phase count for this junction
        public bool IsRunning;
    }
}
