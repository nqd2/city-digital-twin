// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: CalculateBoundsJob.cs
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
    public struct CalculateBoundsJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<BVHAABB> AABB;

        public int batchSize;

        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<BVHAABB> results;

        public void Execute(int i)
        {
            int start = i * batchSize;
            int end = math.min((i + 1) * batchSize, AABB.Length);
            if (start >= AABB.Length)
            {
                results[i] = new BVHAABB
                {
                    Min = new float3(float.MaxValue),
                    Max = new float3(float.MinValue)
                };
                return;
            }

            BVHAABB result = AABB[start];
            for (int j = start + 1; j < end; j++)
            {
                result = TrafficMathUtils.GetEncompassingAABB(result, AABB[j]);
            }
            results[i] = result;
        }
    }

    [BurstCompile]
    public struct CalculateBoundsMergedJob : IJob
    {
        public NativeArray<BVHAABB> results;

        public void Execute()
        {
            BVHAABB result = results[0];
            for (int i = 1; i < results.Length; i++)
            {
                result = TrafficMathUtils.GetEncompassingAABB(result, results[i]);
            }
            results[0] = result;
        }
    }
}
