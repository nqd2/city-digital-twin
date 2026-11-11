// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: AABBComponent.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using System;
using Unity.Entities;
using Unity.Mathematics;

namespace Project.Runtime.Traffic.BVH
{
    [Serializable]
    public struct BVHAABB : IComponentData
    {
        public float3 Min;
        public float3 Max;
    }
}
