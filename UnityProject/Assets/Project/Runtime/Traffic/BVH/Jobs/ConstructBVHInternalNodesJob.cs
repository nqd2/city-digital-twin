// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: ConstructBVHInternalNodesJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct ConstructBVHInternalNodesJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<uint> mortonCodes;

        [WriteOnly]
        public NativeArray<BVHNode> BVHArray;

        [NativeDisableParallelForRestriction]
        public NativeArray<int> ParentIndex;

        public int NumObjects;

        private int2 DetermineRange(int i)
        {
            int d = (ClzSafe(i, i + 1) - ClzSafe(i, i - 1)) > 0 ? 1 : -1;
            int commonPrefixMin = ClzSafe(i, i - d);
            int lMax = 2;
            while (ClzSafe(i, i + d * lMax) > commonPrefixMin)
            {
                lMax *= 2;
            }

            int l = 0;
            int t = lMax;
            do
            {
                t = (t + 1) >> 1;
                if (ClzSafe(i, i + d * (l + t)) > commonPrefixMin)
                {
                    l += t;
                }
            } while (t > 1);

            int j = i + l * d;
            return d > 0 ? new int2(i, j) : new int2(j, i);
        }

        private int FindSplit(int first, int last)
        {
            int commonPrefix = ClzIndex(first, last);
            int split = first;
            int step = last - first;

            do
            {
                step = (step + 1) >> 1;
                int newSplit = split + step;

                if (newSplit < last)
                {
                    int splitPrefix = ClzIndex(first, newSplit);
                    if (splitPrefix > commonPrefix)
                    {
                        split = newSplit;
                    }
                }
            } while (step > 1);

            return split;
        }

        private int ClzSafe(int idx, int idy)
        {
            if (idy < 0 || idy > NumObjects - 1) return -1;
            return ClzIndex(idx, idy);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ClzIndex(int idx, int idy)
        {
            return mortonCodes[idx] == mortonCodes[idy]
                ? (NumObjects - math.max(idx, idy)) + 32
                : ClzValue(mortonCodes[idx], mortonCodes[idy]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ClzValue(uint value1, uint value2)
        {
            uint value = value1 ^ value2;
            value |= value >> 1;
            value |= value >> 2;
            value |= value >> 4;
            value |= value >> 8;
            value |= value >> 16;
            value -= ((value >> 1) & 0x55555555);
            value = (((value >> 2) & 0x33333333) + (value & 0x33333333));
            value = (((value >> 4) + value) & 0x0f0f0f0f);
            value += (value >> 8);
            value += (value >> 16);
            return (int)(32 - (value & 0x0000003f));
        }

        public void Execute(int index)
        {
            int halfBVHSize = BVHArray.Length / 2;
            int2 range = DetermineRange(index);
            int first = range.x;
            int last = range.y;

            int split = FindSplit(first, last);

            int childAIndex = split == first ? split + halfBVHSize : split;
            int childBIndex = (split + 1) == last ? split + halfBVHSize + 1 : split + 1;

            var thisNode = new BVHNode
            {
                RightNodeIndex = childBIndex,
                LeftNodeIndex = childAIndex,
                EntityId = -1,
                IsValid = 0
            };
            BVHArray[index] = thisNode;

            ParentIndex[childAIndex] = index;
            ParentIndex[childBIndex] = index;
        }
    }
}
