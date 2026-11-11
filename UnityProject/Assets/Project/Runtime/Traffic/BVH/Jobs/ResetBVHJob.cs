// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: ResetBVHJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct ResetBVHJob : IJobParallelFor
    {
        [WriteOnly]
        public NativeArray<BVHNode> BVHArray;

        public void Execute(int index)
        {
            var node = new BVHNode
            {
                IsValid = 0,
                LeftNodeIndex = -1,
                RightNodeIndex = -1,
                ParentNodeIndex = -1,
                EntityId = -1
            };
            BVHArray[index] = node;
        }
    }
}
