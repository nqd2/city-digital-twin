// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: UpdateAABBJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct UpdateAABBJob : IJobParallelFor
    {
        [NativeDisableParallelForRestriction]
        public NativeArray<BVHNode> BVHArray;

        public void Execute(int i)
        {
            int halfLength = BVHArray.Length / 2;
            int leafNodeId = halfLength + i;
            BVHAABB leafNodeAABB = BVHArray[leafNodeId].aabb;
            int parentIndex = BVHArray[leafNodeId].ParentNodeIndex;

            while (parentIndex != -1)
            {
                BVHNode parent = BVHArray[parentIndex];
                if (parent.IsValid < 1)
                {
                    parent.aabb = leafNodeAABB;
                    parent.IsValid = 1;
                    BVHArray[parentIndex] = parent;
                    break;
                }
                else
                {
                    parent.aabb = TrafficMathUtils.GetEncompassingAABB(parent.aabb, leafNodeAABB);
                    parent.IsValid = 2;
                    BVHArray[parentIndex] = parent;
                }
                leafNodeAABB = parent.aabb;
                parentIndex = parent.ParentNodeIndex;
            }
        }
    }
}
