// ==============================================================================
// OSMTrafficSim & OSM2Unity Integration — Traffic Runtime
// File: TrafficMathUtils.cs
// License: GNU General Public License v3.0 (GPL-3.0)
// Upstream Provenance: maajor/OSMTrafficSim (commit 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8)
// ==============================================================================

using System;
using System.Runtime.CompilerServices;
using Project.Runtime.Traffic.BVH;
using Unity.Collections;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace Project.Runtime.Traffic
{
    public static class TrafficMathUtils
    {
        public static uint[] GetRandomSeed(int length)
        {
            var randgen = new Random((uint)DateTime.Now.Millisecond);
            uint[] result = new uint[length];

            for (var j = 0; j < length; j++)
            {
                result[j] = randgen.NextUInt(uint.MaxValue);
            }

            return result;
        }

        public static int CeilPow2(int i)
        {
            i -= 1;
            i |= i >> 1;
            i |= i >> 2;
            i |= i >> 4;
            i |= i >> 8;
            i |= i >> 16;
            return i + 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint ExpandBits(uint v)
        {
            v = (v * 0x00010001u) & 0xFF0000FFu;
            v = (v * 0x00000101u) & 0x0F00F00Fu;
            v = (v * 0x00000011u) & 0xC30C30C3u;
            v = (v * 0x00000005u) & 0x49249249u;
            return v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint ExpandBits2D(uint v)
        {
            v &= 0x0000ffff;
            v |= (v << 8);
            v &= 0x00ff00ff;
            v |= (v << 4);
            v &= 0x0f0f0f0f;
            v |= (v << 2);
            v &= 0x33333333;
            v |= (v << 1);
            v &= 0x55555555;
            return v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint CalculateMortonCode(float3 vector)
        {
            vector.x = math.min(math.max(vector.x * 1024.0f, 0.0f), 1023.0f);
            vector.y = math.min(math.max(vector.y * 1024.0f, 0.0f), 1023.0f);
            vector.z = math.min(math.max(vector.z * 1024.0f, 0.0f), 1023.0f);
            uint xx = ExpandBits((uint)vector.x);
            uint yy = ExpandBits((uint)vector.y);
            uint zz = ExpandBits((uint)vector.z);
            return (xx * 4 + yy * 2 + zz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint CalculateMortonCode2D(float3 vector)
        {
            vector.x = math.min(math.max(vector.x * 65536.0f, 0.0f), 65536.0f);
            vector.z = math.min(math.max(vector.z * 65536.0f, 0.0f), 65535.0f);
            uint xx = ExpandBits2D((uint)vector.x);
            uint zz = ExpandBits2D((uint)vector.z);
            return (xx * 2 + zz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool AABBToAABBOverlap(BVHAABB a, BVHAABB b)
        {
            return (a.Min.x <= b.Max.x && a.Max.x >= b.Min.x) &&
                   (a.Min.z <= b.Max.z && a.Max.z >= b.Min.z) &&
                   (a.Min.y <= b.Max.y && a.Max.y >= b.Min.y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static BVHAABB GetEncompassingAABB(BVHAABB a, BVHAABB b)
        {
            return new BVHAABB
            {
                Min = math.min(a.Min, b.Min),
                Max = math.max(a.Max, b.Max)
            };
        }

        public static void GrowAABB(ref BVHAABB sourceAABB, float3 includePoint)
        {
            sourceAABB.Min.x = math.min(sourceAABB.Min.x, includePoint.x);
            sourceAABB.Min.y = math.min(sourceAABB.Min.y, includePoint.y);
            sourceAABB.Min.z = math.min(sourceAABB.Min.z, includePoint.z);
            sourceAABB.Max.x = math.max(sourceAABB.Max.x, includePoint.x);
            sourceAABB.Max.y = math.max(sourceAABB.Max.y, includePoint.y);
            sourceAABB.Max.z = math.max(sourceAABB.Max.z, includePoint.z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 GetAABBCenter(BVHAABB aabb)
        {
            return (aabb.Min + aabb.Max) * 0.5f;
        }

        public static int GetNextHighestPowerOf2(int v)
        {
            v--;
            v |= v >> 1;
            v |= v >> 2;
            v |= v >> 4;
            v |= v >> 8;
            v |= v >> 16;
            v++;
            return v;
        }

        public static int GetNextLowestPowerOf2(int v)
        {
            v |= (v >> 1);
            v |= (v >> 2);
            v |= (v >> 4);
            v |= (v >> 8);
            v |= (v >> 16);
            return v - (v >> 1);
        }

        public static NativeArray<Random> GetRandomizerPerThread()
        {
            int threadCount = JobsUtility.MaxJobThreadCount;
            var randomizers = new NativeArray<Random>(threadCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var seedGen = new Random((uint)DateTime.Now.Ticks);
            for (int i = 0; i < threadCount; i++)
            {
                randomizers[i] = new Random(seedGen.NextUInt(1, uint.MaxValue));
            }

            return randomizers;
        }
    }
}
