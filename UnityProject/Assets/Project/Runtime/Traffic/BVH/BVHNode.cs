// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: BVHNode.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Mathematics;

namespace Project.Runtime.Traffic.BVH
{
    public struct BVHNode
    {
        public BVHAABB aabb;
        public int EntityId;
        public int LeftNodeIndex;
        public int RightNodeIndex;
        public int ParentNodeIndex;
        public byte IsValid;
    }
}
