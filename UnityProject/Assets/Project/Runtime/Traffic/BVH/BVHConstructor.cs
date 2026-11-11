// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: BVHConstructor.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Project.Runtime.Traffic.BVH
{
    public unsafe class BVHConstructor : IDisposable
    {
        public NativeArray<BVHNode> BVHArray;
        public bool bDebug;

        private readonly int _capacity;
        private NativeArray<uint> mortonCodes;
        private NativeArray<int> indexConverter;
        private NativeArray<int> parentIndex;
        private NativeArray<BVHAABB> bounds;
        private bool _isDisposed;

        public BVHConstructor(int capacity)
        {
            _capacity = capacity;
            int mortonCodeLength = TrafficMathUtils.GetNextHighestPowerOf2(TrafficMathUtils.CeilPow2(_capacity));
            mortonCodes = new NativeArray<uint>(mortonCodeLength, Allocator.Persistent);
            indexConverter = new NativeArray<int>(mortonCodeLength, Allocator.Persistent);
            bounds = new NativeArray<BVHAABB>(8, Allocator.Persistent);

            int requiredBVHLength = (TrafficMathUtils.GetNextHighestPowerOf2(TrafficMathUtils.CeilPow2(_capacity) + 1)) - 1;
            BVHArray = new NativeArray<BVHNode>(requiredBVHLength, Allocator.Persistent);
            parentIndex = new NativeArray<int>(requiredBVHLength, Allocator.Persistent);
            bDebug = false;
            _isDisposed = false;
        }

        public JobHandle Calculate(JobHandle deps, NativeArray<BVHAABB> aabb)
        {
            if (_isDisposed || aabb.Length == 0) return deps;

            var computeBound = new CalculateBoundsJob
            {
                AABB = aabb,
                batchSize = (int)math.ceil(aabb.Length / 8.0f),
                results = bounds
            };
            deps = computeBound.Schedule(8, 1, deps);

            var boundMerge = new CalculateBoundsMergedJob { results = bounds };
            deps = boundMerge.Schedule(deps);

            var resetBVH = new ResetBVHJob
            {
                BVHArray = BVHArray
            };
            deps = resetBVH.Schedule(BVHArray.Length, 32, deps);

            var computeMortonJob = new ComputeMortonCodesJob
            {
                aabbs = aabb,
                indexConverter = indexConverter,
                mortonCodes = mortonCodes,
                Bounds = bounds
            };
            deps = computeMortonJob.Schedule(mortonCodes.Length, 64, deps);

            var bitonicMergeJob = new BitonicMergeJob
            {
                values = mortonCodes,
                indexConverter = indexConverter
            };
            var bitonicSortJob = new BitonicSortJob
            {
                indexConverter = indexConverter,
                values = mortonCodes
            };

            int pass = (int)math.log2(mortonCodes.Length);
            for (int i = 0; i < pass - 1; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    bitonicMergeJob.strideSwap = 1 << (i - j);
                    bitonicMergeJob.strideRisingGroup = 1 << j;
                    deps = bitonicMergeJob.Schedule(mortonCodes.Length / 2, 64, deps);
                }
            }

            for (int i = 0; i < pass; i++)
            {
                bitonicSortJob.strideSwap = 1 << (pass - i - 1);
                deps = bitonicSortJob.Schedule(mortonCodes.Length / 2, 64, deps);
            }

            var constructBVHChild = new ConstructBVHChildNodesJob
            {
                AABB = aabb,
                BVHArray = BVHArray,
                indexConverter = indexConverter
            };
            deps = constructBVHChild.Schedule(BVHArray.Length, 32, deps);

            var constructBVHInternal = new ConstructBVHInternalNodesJob
            {
                BVHArray = BVHArray,
                mortonCodes = mortonCodes,
                NumObjects = aabb.Length,
                ParentIndex = parentIndex
            };
            deps = constructBVHInternal.Schedule(aabb.Length - 1, 32, deps);

            var updateParentIndex = new UpdateBVHParentIndexJob
            {
                BVHArray = BVHArray,
                ParentIndex = parentIndex
            };
            deps = updateParentIndex.Schedule(BVHArray.Length, 32, deps);

            var updateAABB = new UpdateAABBJob
            {
                BVHArray = BVHArray
            };
            deps = updateAABB.Schedule(aabb.Length, 32, deps);

            return deps;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            if (mortonCodes.IsCreated) mortonCodes.Dispose();
            if (indexConverter.IsCreated) indexConverter.Dispose();
            if (BVHArray.IsCreated) BVHArray.Dispose();
            if (parentIndex.IsCreated) parentIndex.Dispose();
            if (bounds.IsCreated) bounds.Dispose();
        }
    }
}
