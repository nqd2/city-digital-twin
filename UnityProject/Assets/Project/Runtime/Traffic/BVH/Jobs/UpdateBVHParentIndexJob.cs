// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: UpdateBVHParentIndexJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct UpdateBVHParentIndexJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<int> ParentIndex;

        public NativeArray<BVHNode> BVHArray;

        public void Execute(int i)
        {
            BVHNode node = BVHArray[i];
            node.ParentNodeIndex = i == 0 ? -1 : ParentIndex[i];
            BVHArray[i] = node;
        }
    }
}
