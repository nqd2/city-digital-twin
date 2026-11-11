// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: ComputeMortonCodesJob.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Runtime.Traffic.BVH
{
    [BurstCompile]
    public struct ComputeMortonCodesJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<BVHAABB> aabbs;

        [WriteOnly]
        public NativeArray<uint> mortonCodes;

        [WriteOnly]
        public NativeArray<int> indexConverter;

        [ReadOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<BVHAABB> Bounds;

        public void Execute(int i)
        {
            indexConverter[i] = i;
            if (i > aabbs.Length - 1)
            {
                mortonCodes[i] = uint.MaxValue;
                return;
            }

            float3 center = TrafficMathUtils.GetAABBCenter(aabbs[i]);
            float3 diff = Bounds[0].Max - Bounds[0].Min;
            diff.x = math.max(diff.x, 0.0001f);
            diff.y = math.max(diff.y, 0.0001f);
            diff.z = math.max(diff.z, 0.0001f);
            float3 normalized = (center - Bounds[0].Min) / diff;
            mortonCodes[i] = TrafficMathUtils.CalculateMortonCode2D(normalized);
        }
    }
}
