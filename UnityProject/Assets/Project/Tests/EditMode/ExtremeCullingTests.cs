using System.Collections.Generic;
using NUnit.Framework;
using Project.Foundation.Rendering;
using Project.Geometry.Unity.Rendering;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Tests.EditMode
{
    public sealed class ExtremeCullingTests
    {
        private GameObject _camGo;
        private Camera _cam;

        [SetUp]
        public void SetUp()
        {
            CameraCullingContext.Current.Reset();
            SubChunkBuildingHiZCuller.Current.ClearAll();

            _camGo = new GameObject("TestCullingCamera");
            _camGo.transform.position = new Vector3(0f, 10f, 0f);
            _camGo.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            _cam = _camGo.AddComponent<Camera>();
            _cam.fieldOfView = 60f;
            _cam.aspect = 16f / 9f;
            _cam.nearClipPlane = 0.3f;
            _cam.farClipPlane = 800f;
        }

        [TearDown]
        public void TearDown()
        {
            CameraCullingContext.Current.Reset();
            SubChunkBuildingHiZCuller.Current.ClearAll();
            if (_camGo != null) Object.DestroyImmediate(_camGo);
        }

        [Test]
        public void CameraCullingContext_ClassifiesVisibleShadowOnlyAndCulledAabbsCorrectly()
        {
            var ctx = CameraCullingContext.Current;
            // Sun behind the camera shining forward (+Z) and downward (-Y)
            Vector3 sunFwd = new Vector3(0f, -0.6f, 0.8f).normalized;
            ctx.UpdateFromCamera(_cam, sunFwd, shadowDistance: 150f);

            // 1. Directly in front -> Visible
            Assert.AreEqual(
                ChunkVisibilityState.Visible,
                ctx.ClassifyAabb(new Vector3(0f, 10f, 50f), new Vector3(5f, 5f, 5f)));

            // 2. Tall building behind camera (-Z, top y=36m) whose sun ray hits (0, 12, +17) right in front of the camera -> ShadowOnly
            Assert.AreEqual(
                ChunkVisibilityState.ShadowOnly,
                ctx.ClassifyAabb(new Vector3(0f, 22f, -20f), new Vector3(5f, 14f, 5f)));

            // 3. Far behind camera beyond shadow distance -> Culled
            Assert.AreEqual(
                ChunkVisibilityState.Culled,
                ctx.ClassifyAabb(new Vector3(0f, 10f, -350f), new Vector3(5f, 5f, 5f)));

            // 4. Far off to the side (+X) where sun (+Z, -Y) cannot cast shadows into the FOV -> Culled
            Assert.AreEqual(
                ChunkVisibilityState.Culled,
                ctx.ClassifyAabb(new Vector3(120f, 10f, 20f), new Vector3(5f, 5f, 5f)));
        }

        [Test]
        public void CameraCullingContext_FreezeLocksFrustumPlanesWhileCameraMoves()
        {
            var ctx = CameraCullingContext.Current;
            ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
            Assert.IsTrue(ctx.TestSphereInCameraFrustum(new Vector3(0f, 10f, 40f), 2f));

            ctx.SetFrozen(true);
            // Turn camera 180 degrees away while frozen
            _camGo.transform.rotation = Quaternion.LookRotation(Vector3.back, Vector3.up);
            ctx.UpdateFromCamera(_cam, Vector3.down, 150f);

            // Original +Z target must STILL be visible under the frozen frustum
            Assert.IsTrue(ctx.TestSphereInCameraFrustum(new Vector3(0f, 10f, 40f), 2f));
            Assert.IsFalse(ctx.TestSphereInCameraFrustum(new Vector3(0f, 10f, -40f), 2f));

            // Unfreeze -> now -Z is visible and +Z is culled
            ctx.SetFrozen(false);
            ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
            Assert.IsFalse(ctx.TestSphereInCameraFrustum(new Vector3(0f, 10f, 40f), 2f));
            Assert.IsTrue(ctx.TestSphereInCameraFrustum(new Vector3(0f, 10f, -40f), 2f));
        }

        [Test]
        public void SubChunkBuildingHiZCuller_Partitions64mCellsAndDisablesOutOfFovRenderers()
        {
            var root = new GameObject("TestBuildingsRoot");
            try
            {
                var frontGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                frontGo.transform.SetParent(root.transform, false);
                frontGo.transform.position = new Vector3(0f, 10f, 80f);
                frontGo.transform.localScale = new Vector3(10f, 20f, 10f);

                var behindShadowGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                behindShadowGo.transform.SetParent(root.transform, false);
                behindShadowGo.transform.position = new Vector3(0f, 10f, -20f);
                behindShadowGo.transform.localScale = new Vector3(10f, 20f, 10f);

                var farBehindGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                farBehindGo.transform.SetParent(root.transform, false);
                farBehindGo.transform.position = new Vector3(0f, 10f, -400f);
                farBehindGo.transform.localScale = new Vector3(10f, 20f, 10f);

                var frontRen = frontGo.GetComponent<Renderer>();
                var shadowRen = behindShadowGo.GetComponent<Renderer>();
                var culledRen = farBehindGo.GetComponent<Renderer>();

                using var group = SubChunkBuildingHiZCuller.Current.RegisterChunkBuildings(new List<Transform> { root.transform });
                Assert.IsNotNull(group);
                Assert.AreEqual(RenderCullingLayers.BuildingsLayer, frontGo.layer);

                var ctx = CameraCullingContext.Current;
                ctx.UpdateFromCamera(_cam, new Vector3(0f, -0.6f, 0.8f).normalized, shadowDistance: 150f);
                SubChunkBuildingHiZCuller.Current.UpdateVisibility(ctx);

                Assert.IsTrue(frontRen.enabled, "In-FOV building cell must stay enabled.");
                Assert.AreEqual(ShadowCastingMode.On, frontRen.shadowCastingMode);

                Assert.IsTrue(shadowRen.enabled, "Behind-camera shadow-caster building cell must stay enabled in ShadowsOnly mode.");
                Assert.AreEqual(ShadowCastingMode.ShadowsOnly, shadowRen.shadowCastingMode);

                Assert.IsFalse(culledRen.enabled, "Far behind-camera building cell must be completely disabled.");
                Assert.AreEqual(1, ctx.Telemetry.BuildingCellsVisible);
                Assert.AreEqual(3, ctx.Telemetry.BuildingCellsTotal);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChunkPriorityScheduler_PrioritizesInFovChunksOverBehindCameraChunks()
        {
            var grid = new WorldChunkGrid(256f);
            var policy = ChunkResidencyPolicy.Default;
            var anchor = new StreamingAnchorState(new Vector3(128f, 10f, 128f), Vector3.zero, Vector3.forward);

            _camGo.transform.position = anchor.Position;
            _camGo.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            CameraCullingContext.Current.UpdateFromCamera(_cam, Vector3.down, 150f);

            float frontScore = ChunkPriorityScheduler.ComputePriorityScore(new ChunkCoord(0, 1), ChunkLodLevel.Lod0, anchor, grid, in policy);
            float behindScore = ChunkPriorityScheduler.ComputePriorityScore(new ChunkCoord(0, -1), ChunkLodLevel.Lod0, anchor, grid, in policy);

            Assert.Less(frontScore, behindScore - 100f,
                "In-FOV chunk must receive strictly higher streaming priority (lower score) than equidistant behind-camera chunk.");
        }

        [Test]
        public void RenderCullingLayers_BuildsOrderedSphericalCullDistances()
        {
            float[] balanced = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: false, farClip: 1200f);
            float[] ultra = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: true, farClip: 1200f);

            Assert.Less(balanced[RenderCullingLayers.ClutterLayer], balanced[RenderCullingLayers.PedestrianLayer]);
            Assert.Less(balanced[RenderCullingLayers.PedestrianLayer], balanced[RenderCullingLayers.StreetPropsLayer]);
            Assert.Less(balanced[RenderCullingLayers.StreetPropsLayer], balanced[RenderCullingLayers.BuildingsLayer]);
            Assert.Less(balanced[RenderCullingLayers.StreetPropsLayer], ultra[RenderCullingLayers.StreetPropsLayer]);
            Assert.GreaterOrEqual(balanced[RenderCullingLayers.BuildingsLayer], 1200f);
            Assert.GreaterOrEqual(ultra[RenderCullingLayers.BuildingsLayer], 1200f);
        }

        [Test]
        public void RenderCullingLayers_HonorsMinBuildingCullDistanceParityWithLod0Exit()
        {
            float[] defaultBalanced = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: false, farClip: 380f, minBuildingCullDistance: 0f);
            Assert.GreaterOrEqual(defaultBalanced[RenderCullingLayers.BuildingsLayer], 380f,
                "BuildingsLayer must never cull active LOD0 chunks inside camera farClip.");

            float[] belowBase = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: false, farClip: 1200f, minBuildingCullDistance: 200f);
            Assert.GreaterOrEqual(belowBase[RenderCullingLayers.BuildingsLayer], 1200f);

            const float lod0ExitWithMargin = 420f;
            float[] expandedBalanced = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: false, farClip: 380f, minBuildingCullDistance: lod0ExitWithMargin);
            Assert.GreaterOrEqual(expandedBalanced[RenderCullingLayers.BuildingsLayer], lod0ExitWithMargin);

            const float largeLod0Exit = 520f;
            float[] expandedUltra = RenderCullingLayers.BuildLayerCullDistances(ultraPreset: true, farClip: 380f, minBuildingCullDistance: largeLod0Exit);
            Assert.GreaterOrEqual(expandedUltra[RenderCullingLayers.BuildingsLayer], largeLod0Exit);
        }

        [Test]
        public void HiZProjectionMath_D3D11ReversedZAndYFlip_AndOpenGLDepth01Remap_AreConsistent()
        {
            Matrix4x4 projGl = _cam.projectionMatrix;
            Matrix4x4 view = _cam.worldToCameraMatrix;

            // Construct exact D3D11 renderIntoTexture=true projection (reversed-Z + Y-inverted)
            // matching GL.GetGPUProjectionMatrix(proj, true) on DX11.
            Matrix4x4 projD3d = projGl;
            for (int col = 0; col < 4; col++)
            {
                projD3d[1, col] = -projGl[1, col];
                projD3d[2, col] = -0.5f * projGl[2, col] + 0.5f * projGl[3, col];
            }
            Matrix4x4 vpD3d = projD3d * view;
            Matrix4x4 vpGl = projGl * view;

            Vector3 upperNear = new Vector3(0f, 18f, 25f);
            Vector3 lowerNear = new Vector3(0f, 2f, 25f);
            Vector3 upperFar = new Vector3(0f, 28f, 120f);

            // D3D11: UNITY_UV_STARTS_AT_TOP flips uv.y = 1 - (ndc.y * 0.5 + 0.5), cancelling
            // the renderIntoTexture Y-inversion so upper-screen objects map to uv.y > 0.5 (top).
            ProjectPointD3D11(vpD3d, upperNear, out Vector2 uvUpperD3d, out float depthUpperNearD3d);
            ProjectPointD3D11(vpD3d, lowerNear, out Vector2 uvLowerD3d, out float depthLowerNearD3d);
            ProjectPointD3D11(vpD3d, upperFar, out Vector2 uvUpperFarD3d, out float depthUpperFarD3d);

            Assert.Greater(uvUpperD3d.y, 0.5f, "Upper-frustum point must sample upper half of D3D11 Hi-Z (v > 0.5).");
            Assert.Less(uvLowerD3d.y, 0.5f, "Lower-frustum point must sample lower half of D3D11 Hi-Z (v < 0.5).");
            Assert.Greater(uvUpperFarD3d.y, 0.5f);
            Assert.Greater(depthUpperNearD3d, depthUpperFarD3d, "Reversed-Z near depth must be strictly greater than far depth.");
            Assert.That(depthUpperNearD3d, Is.InRange(0f, 1f));
            Assert.That(depthLowerNearD3d, Is.InRange(0f, 1f));
            Assert.That(depthUpperFarD3d, Is.InRange(0f, 1f));

            // D3D11 occlusion comparison: nearestDepth < (hizFarthest - 0.00025f)
            Assert.IsTrue(depthUpperFarD3d < depthUpperNearD3d - 0.00025f, "Far point behind near occluder must be occluded in reversed-Z.");
            Assert.IsFalse(depthUpperNearD3d < depthUpperFarD3d - 0.00025f, "Near point in front of far surface must not be occluded.");

            // OpenGL (!UNITY_REVERSED_Z, !UNITY_UV_STARTS_AT_TOP): ndc.z in [-1, 1] remapped via ndc.z * 0.5 + 0.5 -> [0, 1].
            ProjectPointOpenGL(vpGl, upperNear, out Vector2 uvUpperGl, out float depthUpperNearGl);
            ProjectPointOpenGL(vpGl, lowerNear, out Vector2 uvLowerGl, out float depthLowerNearGl);
            ProjectPointOpenGL(vpGl, upperFar, out Vector2 uvUpperFarGl, out float depthUpperFarGl);

            Assert.AreEqual(uvUpperD3d.x, uvUpperGl.x, 1e-4f);
            Assert.AreEqual(uvUpperD3d.y, uvUpperGl.y, 1e-4f, "D3D11 Y-inverted + UV flip must match OpenGL UV orientation.");
            Assert.AreEqual(uvLowerD3d.y, uvLowerGl.y, 1e-4f);
            Assert.That(depthUpperNearGl, Is.InRange(0f, 1f));
            Assert.That(depthLowerNearGl, Is.InRange(0f, 1f));
            Assert.That(depthUpperFarGl, Is.InRange(0f, 1f));
            Assert.Less(depthUpperNearGl, depthUpperFarGl, "OpenGL remapped [0,1] near depth must be strictly less than far depth.");

            // OpenGL occlusion comparison: nearestDepth > (hizFarthest + 0.00025f)
            Assert.IsTrue(depthUpperFarGl > depthUpperNearGl + 0.00025f, "Far point behind near occluder must be occluded in OpenGL [0,1] depth.");
            Assert.IsFalse(depthUpperNearGl > depthUpperFarGl + 0.00025f, "Near point in front of far surface must not be occluded.");

            // Guarded live Unity GL.GetGPUProjectionMatrix check (only valid when graphics device flips UV Y, not Null GPU).
            if (SystemInfo.graphicsUVStartsAtTop)
            {
                Matrix4x4 gpuProjRt = GL.GetGPUProjectionMatrix(projGl, renderIntoTexture: true);
                Assert.AreEqual(-projGl.m11, gpuProjRt.m11, 1e-4f,
                    "GL.GetGPUProjectionMatrix(proj, true) must invert Y on UV-starts-at-top backends.");

                if (SystemInfo.usesReversedZBuffer)
                {
                    ProjectPointD3D11(gpuProjRt * view, upperNear, out Vector2 liveUvUpper, out float liveNearZ);
                    ProjectPointD3D11(gpuProjRt * view, upperFar, out _, out float liveFarZ);
                    Assert.Greater(liveUvUpper.y, 0.5f);
                    Assert.Greater(liveNearZ, liveFarZ);
                }
            }
        }

        [Test]
        public void CameraCullingContext_PublishHiZClearHiZ_DisocclusionGuard_AndIdempotentUpdate()
        {
            var ctx = CameraCullingContext.Current;
            var dummyTex = new Texture2D(2, 2, TextureFormat.RFloat, false, true);
            try
            {
                // Setting legacy texture fields alone without PublishHiZ leaves HasHiZMatrix false -> HiZValid false.
                ctx.HiZTexture = dummyTex;
                ctx.HiZWidth = 512;
                ctx.HiZHeight = 256;
                ctx.HiZMipCount = 8;
                Assert.IsFalse(ctx.HasHiZMatrix);
                Assert.IsFalse(ctx.HiZValid, "HiZValid must require HasHiZMatrix published via PublishHiZ.");

                Matrix4x4 expectedHiZVp = Matrix4x4.TRS(new Vector3(1f, 2f, 3f), Quaternion.identity, Vector3.one * 0.5f);
                Vector3 basePos = _camGo.transform.position;
                Vector3 baseFwd = _camGo.transform.forward;

                ctx.PublishHiZ(dummyTex, 512, 256, 8, expectedHiZVp, basePos, baseFwd);
                Assert.IsTrue(ctx.HasHiZMatrix);
                Assert.IsTrue(ctx.HiZValid);
                Assert.AreEqual(expectedHiZVp, ctx.HiZViewProj);

                // First UpdateFromCamera at matching pose -> DisocclusionGuardActive false, CulledCamera populated, HiZViewProj preserved.
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.AreSame(_cam, ctx.CulledCamera);
                Assert.IsFalse(ctx.DisocclusionGuardActive);
                Assert.AreEqual(expectedHiZVp, ctx.HiZViewProj);

                // Idempotent repeated UpdateFromCamera must preserve HiZViewProj without mutating it.
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.AreEqual(expectedHiZVp, ctx.HiZViewProj);
                Assert.IsFalse(ctx.DisocclusionGuardActive);

                // Small delta within threshold (1.5m -> sqrDist 2.25 <= 4.0, 2 deg -> cos ~0.9994 >= 0.996): guard stays false.
                _camGo.transform.position = basePos + new Vector3(1.5f, 0f, 0f);
                _camGo.transform.rotation = Quaternion.Euler(0f, 2f, 0f);
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.IsFalse(ctx.DisocclusionGuardActive, "Small pose delta inside threshold must not trigger disocclusion guard.");

                // Translation exceeding 2.0m (sqrDist > 4.0f): triggers DisocclusionGuardActive.
                _camGo.transform.position = basePos + new Vector3(2.2f, 0f, 0f);
                _camGo.transform.rotation = Quaternion.LookRotation(baseFwd, Vector3.up);
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.IsTrue(ctx.DisocclusionGuardActive, "Translation sqrDist > 4.0 must activate disocclusion guard.");

                // Rotation exceeding dot < 0.996 (~5.12 deg): 6 deg triggers DisocclusionGuardActive.
                _camGo.transform.position = basePos;
                _camGo.transform.rotation = Quaternion.Euler(0f, 6f, 0f);
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.IsTrue(ctx.DisocclusionGuardActive, "Rotation dot < 0.996 must activate disocclusion guard.");

                // ClearHiZ invalidates Hi-Z and causes DisocclusionGuardActive to become true on next update.
                _camGo.transform.position = basePos;
                _camGo.transform.rotation = Quaternion.LookRotation(baseFwd, Vector3.up);
                ctx.ClearHiZ();
                Assert.IsNull(ctx.HiZTexture);
                Assert.IsFalse(ctx.HasHiZMatrix);
                Assert.IsFalse(ctx.HiZValid);
                ctx.UpdateFromCamera(_cam, Vector3.down, 150f);
                Assert.IsTrue(ctx.DisocclusionGuardActive);
            }
            finally
            {
                Object.DestroyImmediate(dummyTex);
            }
        }

        [Test]
        public void GpuIndirectPropRegistry_Over64BucketsStaging_SnapshotSafety_AndEmptyReset()
        {
            const int bucketCountTarget = 72;
            var mesh = new Mesh { name = "SyntheticPropMesh" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.RecalculateBounds();

            Shader shader = Shader.Find("Hanoi/VertexColorLit")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Sprites/Default");
            Assert.IsNotNull(shader, "Expected a valid shader for synthetic prop materials.");

            var materials = new List<Material>(bucketCountTarget);
            using var registry = new GpuIndirectPropRegistry();
            try
            {
                for (int i = 0; i < bucketCountTarget; i++)
                {
                    materials.Add(new Material(shader) { name = $"SyntheticPropMat_{i}" });
                }

                int stagedGroup = registry.BeginChunkGroup();
                int expectedTotal = 0;
                for (int b = 0; b < bucketCountTarget; b++)
                {
                    int perBucket = (b % 3) + 1;
                    for (int k = 0; k < perBucket; k++)
                    {
                        Matrix4x4 trs = Matrix4x4.TRS(new Vector3(b * 2f, 0f, k * 2f), Quaternion.identity, Vector3.one);
                        bool added = registry.TryAddSyntheticInstanceForTests(
                            stagedGroup,
                            mesh,
                            submeshIndex: 0,
                            materials[b],
                            trs,
                            maxDistance: 200f,
                            layer: RenderCullingLayers.StreetPropsLayer,
                            castShadows: (b & 1) == 0);
                        Assert.IsTrue(added);
                        expectedTotal++;
                    }
                }

                // Staging must never mutate live buckets or mark dirty before CommitChunkGroup.
                Assert.AreEqual(0, registry.LiveBucketCount, "Staging must not mutate live buckets.");
                Assert.AreEqual(1, registry.PendingGroupCount);
                Assert.AreEqual(0, registry.CommittedGroupCount);
                Assert.IsFalse(registry.IsDirty);

                using var registration = registry.CommitChunkGroup(stagedGroup);
                Assert.IsNotNull(registration);
                Assert.AreEqual(0, registry.PendingGroupCount);
                Assert.AreEqual(1, registry.CommittedGroupCount);
                Assert.IsTrue(registry.IsDirty);
                Assert.AreEqual(0, registry.LiveBucketCount, "Live bucket creation must be deferred until rebuild.");

                // Uncommitted pending group staged concurrently must not contaminate committed snapshot.
                int uncommittedGroup = registry.BeginChunkGroup();
                Assert.IsTrue(registry.TryAddSyntheticInstanceForTests(
                    uncommittedGroup, mesh, 0, materials[0], Matrix4x4.identity, 200f, RenderCullingLayers.StreetPropsLayer, true));

                int builtTotal = registry.RebuildStagingPlanForTests(out int builtBuckets, out int totalInstances);
                Assert.AreEqual(expectedTotal, builtTotal);
                Assert.AreEqual(expectedTotal, totalInstances);
                Assert.AreEqual(bucketCountTarget, builtBuckets, "Registry must scale cleanly past 64 buckets.");
                Assert.AreEqual(bucketCountTarget, registry.LiveBucketCount);
                Assert.IsFalse(registry.IsDirty);

                int runningOffset = 0;
                for (int b = 0; b < builtBuckets; b++)
                {
                    registry.GetBucketLayoutForTests(b, out int offset, out int capacity);
                    Assert.AreEqual(runningOffset, offset, $"Bucket {b} offset must be contiguous.");
                    Assert.Greater(capacity, 0, $"Bucket {b} capacity must be positive.");
                    runningOffset += capacity;
                }
                Assert.AreEqual(expectedTotal, runningOffset);

                // Disposing the committed registration and rebuilding resets counts cleanly to 0.
                registration.Dispose();
                Assert.IsTrue(registry.IsDirty);
                int emptyTotal = registry.RebuildStagingPlanForTests(out _, out int afterEmptyInstances);
                Assert.AreEqual(0, emptyTotal);
                Assert.AreEqual(0, afterEmptyInstances);
                Assert.AreEqual(0, registry.TotalInstanceCount);
                Assert.AreEqual(0, registry.UploadedBucketCount, "UploadedBucketCount must be 0 when empty.");
                Assert.AreEqual(0, registry.UploadedInstanceCount, "UploadedInstanceCount must be 0 when empty.");
            }
            finally
            {
                registry.ClearAll();
                for (int i = 0; i < materials.Count; i++)
                {
                    if (materials[i] != null) Object.DestroyImmediate(materials[i]);
                }
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void DeferredComputeBufferReleaser_FencesRetirementAndDrainsCleanly()
        {
            var releaser = new DeferredComputeBufferReleaser();
            Assert.AreEqual(0, releaser.PendingCount);

            // Null-safe & empty drain/dispose checks work on every graphics backend (including Null GPU).
            releaser.Retire(null, hasPendingReadback: true, default);
            Assert.AreEqual(0, releaser.PendingCount);
            releaser.DrainCompleted();
            releaser.DisposeAll();
            Assert.AreEqual(0, releaser.PendingCount);

            if (!SystemInfo.supportsComputeShaders) return;

            // 1. No pending readback -> immediate release, never queued.
            var immediateBuf = new ComputeBuffer(16, sizeof(uint));
            releaser.Retire(immediateBuf, hasPendingReadback: false, default);
            Assert.AreEqual(0, releaser.PendingCount);
            Assert.IsFalse(immediateBuf.IsValid(), "Buffer with no pending readback must release immediately.");

            // 2. Active AsyncGPUReadbackRequest -> fenced until completion, then drained cleanly.
            var fencedBuf = new ComputeBuffer(16, sizeof(uint));
            fencedBuf.SetData(new uint[16]);
            AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(fencedBuf);
            bool wasInFlight = !req.done && !req.hasError;
            releaser.Retire(fencedBuf, hasPendingReadback: true, req);
            if (wasInFlight)
            {
                Assert.AreEqual(1, releaser.PendingCount, "Buffer with in-flight readback must remain fenced.");
                Assert.IsTrue(fencedBuf.IsValid(), "Fenced buffer must stay valid while readback is in flight.");
                req.WaitForCompletion();
            }
            releaser.DrainCompleted();
            Assert.AreEqual(0, releaser.PendingCount);
            Assert.IsFalse(fencedBuf.IsValid(), "Completed fenced buffer must be released by DrainCompleted.");

            // 3. DisposeAll waits and releases any remaining fenced buffers.
            var shutdownBuf = new ComputeBuffer(16, sizeof(uint));
            shutdownBuf.SetData(new uint[16]);
            AsyncGPUReadbackRequest shutdownReq = AsyncGPUReadback.Request(shutdownBuf);
            releaser.Retire(shutdownBuf, hasPendingReadback: true, shutdownReq);
            releaser.DisposeAll();
            Assert.AreEqual(0, releaser.PendingCount);
            Assert.IsFalse(shutdownBuf.IsValid(), "DisposeAll must flush and release all retired buffers.");
        }

        [Test]
        public void SubChunkBuildingHiZCuller_AsymmetricHysteresisK2_AndImmediateRecovery()
        {
            Assert.AreEqual(2, SubChunkBuildingHiZCuller.OcclusionHysteresisFrames);

            var root = new GameObject("TestHysteresisBuildingsRoot");
            var dummyHiZ = new Texture2D(2, 2, TextureFormat.RFloat, false, true);
            try
            {
                // Near in-FOV building (z=80m): within ShadowDistance + ShadowCasterExtrudeMeters (~247.5m).
                var nearGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                nearGo.transform.SetParent(root.transform, false);
                nearGo.transform.position = new Vector3(0f, 10f, 80f);
                nearGo.transform.localScale = new Vector3(10f, 20f, 10f);

                // Far in-FOV building (z=380m): outside ShadowDistance + ShadowCasterExtrudeMeters, inside farClip (800m).
                var farGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                farGo.transform.SetParent(root.transform, false);
                farGo.transform.position = new Vector3(0f, 10f, 380f);
                farGo.transform.localScale = new Vector3(10f, 20f, 10f);

                var nearRen = nearGo.GetComponent<Renderer>();
                var farRen = farGo.GetComponent<Renderer>();

                using var group = SubChunkBuildingHiZCuller.Current.RegisterChunkBuildings(new List<Transform> { root.transform });
                Assert.IsNotNull(group);

                var ctx = CameraCullingContext.Current;
                Vector3 sunFwd = new Vector3(0f, -0.6f, 0.8f).normalized;
                ctx.PublishHiZ(dummyHiZ, 512, 256, 8, Matrix4x4.identity, _camGo.transform.position, _camGo.transform.forward);
                ctx.UpdateFromCamera(_cam, sunFwd, shadowDistance: 150f);
                Assert.IsTrue(ctx.HiZValid);
                Assert.IsFalse(ctx.DisocclusionGuardActive);

                SubChunkBuildingHiZCuller.Current.UpdateVisibility(ctx);
                Assert.AreEqual(2, SubChunkBuildingHiZCuller.Current.FlatCellCount);
                Assert.IsTrue(nearRen.enabled && nearRen.shadowCastingMode == ShadowCastingMode.On);
                Assert.IsTrue(farRen.enabled && farRen.shadowCastingMode == ShadowCastingMode.On);

                // K=1 occluded readback: BOTH cells must remain Visible.
                SubChunkBuildingHiZCuller.Current.ApplyHiZOcclusionReadbackForTests(new uint[] { 1u, 1u }, ctx);
                Assert.IsTrue(nearRen.enabled && nearRen.shadowCastingMode == ShadowCastingMode.On,
                    "Single occluded readback (K=1) must keep near cell Visible.");
                Assert.IsTrue(farRen.enabled && farRen.shadowCastingMode == ShadowCastingMode.On,
                    "Single occluded readback (K=1) must keep far cell Visible.");

                // K=2 consecutive occluded readback: near cell -> ShadowOnly, far cell -> Culled.
                SubChunkBuildingHiZCuller.Current.ApplyHiZOcclusionReadbackForTests(new uint[] { 1u, 1u }, ctx);
                Assert.IsTrue(nearRen.enabled && nearRen.shadowCastingMode == ShadowCastingMode.ShadowsOnly,
                    "K=2 occluded cell within shadow distance must transition to ShadowOnly.");
                Assert.IsFalse(farRen.enabled,
                    "K=2 occluded cell outside shadow distance must transition to Culled.");

                // Immediate recovery on DisocclusionGuardActive (camera moves > 2m while keeping cells in FOV).
                _camGo.transform.position = new Vector3(0f, 10f, 3f);
                ctx.UpdateFromCamera(_cam, sunFwd, shadowDistance: 150f);
                Assert.IsTrue(ctx.DisocclusionGuardActive);
                SubChunkBuildingHiZCuller.Current.UpdateVisibility(ctx);
                Assert.IsTrue(nearRen.enabled && nearRen.shadowCastingMode == ShadowCastingMode.On,
                    "DisocclusionGuardActive must immediately restore near cell to Visible.");
                Assert.IsTrue(farRen.enabled && farRen.shadowCastingMode == ShadowCastingMode.On,
                    "DisocclusionGuardActive must immediately restore far cell to Visible.");

                // Re-occlude via K=2, then verify immediate recovery on SetParentChunkVisibility(Culled -> Visible).
                ctx.PublishHiZ(dummyHiZ, 512, 256, 8, Matrix4x4.identity, _camGo.transform.position, _camGo.transform.forward);
                ctx.UpdateFromCamera(_cam, sunFwd, shadowDistance: 150f);
                Assert.IsFalse(ctx.DisocclusionGuardActive);
                SubChunkBuildingHiZCuller.Current.ApplyHiZOcclusionReadbackForTests(new uint[] { 1u, 1u }, ctx);
                SubChunkBuildingHiZCuller.Current.ApplyHiZOcclusionReadbackForTests(new uint[] { 1u, 1u }, ctx);
                Assert.AreEqual(ShadowCastingMode.ShadowsOnly, nearRen.shadowCastingMode);
                Assert.IsFalse(farRen.enabled);

                group.SetParentChunkVisibility(ChunkVisibilityState.Culled);
                Assert.IsFalse(nearRen.enabled);
                Assert.IsFalse(farRen.enabled);

                group.SetParentChunkVisibility(ChunkVisibilityState.Visible);
                Assert.IsTrue(nearRen.enabled && nearRen.shadowCastingMode == ShadowCastingMode.On,
                    "SetParentChunkVisibility(Visible) must immediately restore near cell without waiting for readback.");
                Assert.IsTrue(farRen.enabled && farRen.shadowCastingMode == ShadowCastingMode.On,
                    "SetParentChunkVisibility(Visible) must immediately restore far cell without waiting for readback.");
            }
            finally
            {
                Object.DestroyImmediate(dummyHiZ);
                Object.DestroyImmediate(root);
            }
        }

        private static void ProjectPointD3D11(Matrix4x4 vpD3d, Vector3 worldPos, out Vector2 uv, out float depth01)
        {
            Vector4 clip = vpD3d * new Vector4(worldPos.x, worldPos.y, worldPos.z, 1f);
            Assert.Greater(clip.w, 0.15f);
            Vector3 ndc = new Vector3(clip.x / clip.w, clip.y / clip.w, clip.z / clip.w);
            uv = new Vector2(ndc.x * 0.5f + 0.5f, 1f - (ndc.y * 0.5f + 0.5f));
            depth01 = ndc.z;
        }

        private static void ProjectPointOpenGL(Matrix4x4 vpGl, Vector3 worldPos, out Vector2 uv, out float depth01)
        {
            Vector4 clip = vpGl * new Vector4(worldPos.x, worldPos.y, worldPos.z, 1f);
            Assert.Greater(clip.w, 0.15f);
            Vector3 ndc = new Vector3(clip.x / clip.w, clip.y / clip.w, clip.z / clip.w);
            uv = new Vector2(ndc.x * 0.5f + 0.5f, ndc.y * 0.5f + 0.5f);
            depth01 = ndc.z * 0.5f + 0.5f;
        }

        [Test]
        public void ComputeShaders_LoadFromResourcesAndExposeExpectedKernels()
        {
            var hiz = Resources.Load<ComputeShader>("HiZDepthPyramid");
            Assert.IsNotNull(hiz, "HiZDepthPyramid.compute must load from Resources.");
            Assert.GreaterOrEqual(hiz.FindKernel("CopyDepthToMip0"), 0);
            Assert.GreaterOrEqual(hiz.FindKernel("DownsampleMip"), 0);

            var cull = Resources.Load<ComputeShader>("GpuInstanceCulling");
            Assert.IsNotNull(cull, "GpuInstanceCulling.compute must load from Resources.");
            Assert.GreaterOrEqual(cull.FindKernel("CullIndirectInstances"), 0);
            Assert.GreaterOrEqual(cull.FindKernel("CullBuildingCells"), 0);
        }
    }
}
