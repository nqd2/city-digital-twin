// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: ConstructBVHChildNodesJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct ConstructBVHChildNodesJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<BVHAABB> AABB;

        [ReadOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<int> indexConverter;

        [WriteOnly]
        public NativeArray<BVHNode> BVHArray;

        public void Execute(int i)
        {
            int halfLength = BVHArray.Length / 2;
            if (i < halfLength) return;
            int localId = i - halfLength;
            if (localId >= AABB.Length) return;
            int entityIndex = indexConverter[localId];
            var bvhNode = new BVHNode
            {
                aabb = AABB[entityIndex],
                EntityId = entityIndex,
                RightNodeIndex = i,
                LeftNodeIndex = -1,
                IsValid = 2
            };
            BVHArray[i] = bvhNode;
        }
    }
}
