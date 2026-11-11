// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: HitResultComponent.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using System;
using Unity.Entities;

namespace Project.Runtime.Traffic
{
    [Serializable]
    public struct HitResult : IComponentData
    {
        public float FrontHitDistance;
        public int HitResultPacked; // 0x1 front, 0x2 left, 0x4 right
        public int FrontEntityId;
    }
}
