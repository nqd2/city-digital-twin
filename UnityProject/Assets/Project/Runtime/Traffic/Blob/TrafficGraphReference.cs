// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficGraphReference.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: Authored for OSMTrafficSim ECS integration.
// ==============================================================================

using Unity.Entities;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// ECS Singleton component holding the unmanaged BlobAssetReference to the active traffic graph.
    /// </summary>
    public struct TrafficGraphReference : IComponentData
    {
        public BlobAssetReference<TrafficGraphBlob> Value;
        public bool IsValid;
    }
}
