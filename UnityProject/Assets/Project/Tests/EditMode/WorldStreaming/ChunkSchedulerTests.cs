using System.Collections.Generic;
using NUnit.Framework;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Tests.EditMode.WorldStreaming
{
    [TestFixture, Category("WorldStreaming")]
    public class ChunkSchedulerTests
    {
        [Test]
        public void HysteresisBand_PreventsThrashingWhenAnchorOscillatesAcrossRingBoundary()
        {
            var grid = new WorldChunkGrid(256f);
            var policy = ChunkResidencyPolicy.Default;
            policy.Lod0RadiusMeters = 200f;
            policy.Lod1RadiusMeters = 450f;
            policy.HysteresisMarginMeters = 50f;

            var targetChunk = new ChunkCoord(1, 0); // bounds X=[256, 512)
            // Anchor at X=60 -> distance to chunk(1,0) edge is 196m (<= 200m enter -> LOD0)
            ChunkLodLevel lod = ChunkPriorityScheduler.EvaluateDesiredLod(
                targetChunk, ChunkLodLevel.Unloaded, new StreamingAnchorState(new Vector3(60f, 0f, 128f)), grid, in policy);
            Assert.AreEqual(ChunkLodLevel.Lod0, lod);

            // Oscillate between X=40 (dist=216m) and X=65 (dist=191m): stays strictly inside hysteresis (<= 250m)
            for (int i = 0; i < 10; i++)
            {
                float x = (i % 2 == 0) ? 40f : 65f;
                ChunkLodLevel next = ChunkPriorityScheduler.EvaluateDesiredLod(
                    targetChunk, lod, new StreamingAnchorState(new Vector3(x, 0f, 128f)), grid, in policy);
                Assert.AreEqual(ChunkLodLevel.Lod0, next, $"Unexpected LOD thrash at step {i}, x={x}");
                lod = next;
            }

            // Moving beyond 250m exit (X=0 -> dist=256m) cleanly demotes to LOD1
            ChunkLodLevel demoted = ChunkPriorityScheduler.EvaluateDesiredLod(
                targetChunk, lod, new StreamingAnchorState(new Vector3(0f, 0f, 128f)), grid, in policy);
            Assert.AreEqual(ChunkLodLevel.Lod1, demoted);
        }

        [Test]
        public void VelocityPrefetch_PrioritizesChunksAheadOfCameraOverChunksBehind()
        {
            var grid = new WorldChunkGrid(256f);
            var policy = ChunkResidencyPolicy.Default;
            var anchor = new StreamingAnchorState(
                position: new Vector3(128f, 0f, 128f),
                velocity: new Vector3(30f, 0f, 0f), // flying fast along +X
                forward: Vector3.right);

            var chunkAhead = new ChunkCoord(2, 0);
            var chunkBehind = new ChunkCoord(-2, 0);

            float scoreAhead = ChunkPriorityScheduler.ComputePriorityScore(chunkAhead, ChunkLodLevel.Lod1, anchor, grid, in policy);
            float scoreBehind = ChunkPriorityScheduler.ComputePriorityScore(chunkBehind, ChunkLodLevel.Lod1, anchor, grid, in policy);

            Assert.Less(scoreAhead, scoreBehind, "Chunk ahead of camera velocity must have strictly higher priority (lower score).");
        }

        [Test]
        public void BuildPlan_SchedulesUnloadForOutOfRangeResidentChunks()
        {
            var grid = new WorldChunkGrid(256f);
            var policy = ChunkResidencyPolicy.Default;
            var scheduler = new ChunkPriorityScheduler();
            var plan = new ChunkSchedulePlan();

            var states = new Dictionary<ChunkCoord, ChunkLodLevel>
            {
                { new ChunkCoord(0, 0), ChunkLodLevel.Lod0 },
                { new ChunkCoord(20, 20), ChunkLodLevel.Lod1 } // far away
            };

            scheduler.BuildPlan(
                new StreamingAnchorState(new Vector3(128f, 0f, 128f)),
                grid,
                in policy,
                states,
                canProvideChunk: _ => true,
                plan);

            CollectionAssert.Contains(plan.ToUnload, new ChunkCoord(20, 20));
            CollectionAssert.DoesNotContain(plan.ToUnload, new ChunkCoord(0, 0));
        }

        [Test]
        public void HighAltitudeCamera_DemotesDirectlyBelowChunkToLod1WithoutUnloading()
        {
            var grid = new WorldChunkGrid(128f);
            var policy = ChunkResidencyPolicy.Default;
            var underCamera = new ChunkCoord(0, 0);

            // Low altitude (<= 25m grace) keeps LOD0 directly underneath
            ChunkLodLevel lowLod = ChunkPriorityScheduler.EvaluateDesiredLod(
                underCamera, ChunkLodLevel.Unloaded, new StreamingAnchorState(new Vector3(64f, 20f, 64f)), grid, in policy);
            Assert.AreEqual(ChunkLodLevel.Lod0, lowLod);

            // High overhead map view (Y = 294m): smoothly downgrades to LOD1 white blocks, never Unloaded
            ChunkLodLevel highLodFromLod0 = ChunkPriorityScheduler.EvaluateDesiredLod(
                underCamera, ChunkLodLevel.Lod0, new StreamingAnchorState(new Vector3(64f, 294f, 64f)), grid, in policy);
            ChunkLodLevel highLodFromUnloaded = ChunkPriorityScheduler.EvaluateDesiredLod(
                underCamera, ChunkLodLevel.Unloaded, new StreamingAnchorState(new Vector3(64f, 294f, 64f)), grid, in policy);
            Assert.AreEqual(ChunkLodLevel.Lod1, highLodFromLod0);
            Assert.AreEqual(ChunkLodLevel.Lod1, highLodFromUnloaded);
        }
    }
}
