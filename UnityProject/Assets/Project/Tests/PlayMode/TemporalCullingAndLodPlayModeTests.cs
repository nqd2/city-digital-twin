using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Project.Bootstrap;
using Project.Foundation.Rendering;
using Project.Geometry.Unity.Rendering;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    [TestFixture, Category("WorldStreaming")]
    public sealed class TemporalCullingAndLodPlayModeTests
    {
        [UnityTest]
        public IEnumerator ContinuousPanAndApproachRetreat_HasZeroDuplicateLodRootsZeroLodGapsAndZeroStuckCulledChunks()
        {
            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            Assert.IsTrue(File.Exists(osmPath), $"Missing OSM fixture: {osmPath}");
            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);

            CameraCullingContext.Current.Reset();
            SubChunkBuildingHiZCuller.Current.ClearAll();
            GpuIndirectPropRegistry.Current.ClearAll();

            var hostGo = new GameObject("PlayMode_TemporalCullingHost");
            var worldRoot = new GameObject("PlayMode_TemporalWorldRoot");
            var camGo = new GameObject("PlayMode_TemporalCamera");

            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.fieldOfView = 60f;
                cam.aspect = 16f / 9f;
                cam.nearClipPlane = 0.3f;
                cam.farClipPlane = 1200f;

                Vector3 farPos = new Vector3(0f, 35f, -280f);
                Vector3 nearPos = new Vector3(0f, 35f, -10f);
                camGo.transform.SetPositionAndRotation(farPos, Quaternion.LookRotation(Vector3.forward, Vector3.up));

                var streamingMgr = hostGo.AddComponent<WorldStreamingManager>();
                streamingMgr.AutoStart = false;
                streamingMgr.WorldRoot = worldRoot.transform;
                streamingMgr.AnchorTransform = camGo.transform;
                streamingMgr.PrimaryCamera = cam;
                streamingMgr.ChunkSizeMeters = 128f;
                streamingMgr.EnableSimulationResidency = false;

                streamingMgr.Policy = new ChunkResidencyPolicy
                {
                    Lod0RadiusMeters = 90f,
                    Lod1RadiusMeters = 450f,
                    HysteresisMarginMeters = 20f,
                    PrefetchLookaheadSeconds = 0f,
                    PrefetchMinSpeedMps = 6.0f,
                    PrefetchPriorityBonus = 80f,
                    SimEnterRadiusMeters = 140f,
                    SimExitRadiusMeters = 180f
                };
                streamingMgr.Budget.FrameUploadBudgetMs = 16.0f;
                streamingMgr.Budget.MaxConcurrentWorkerBuilds = 4;
                streamingMgr.Budget.MaxResidentChunks = 32;

                streamingMgr.InitializeWithNetwork(network);
                Assert.IsNotNull(streamingMgr.Controller);

                Vector3 sunFwd = new Vector3(0.45f, -0.78f, 0.43f).normalized;
                var grid = streamingMgr.Controller.Grid;

                // Settle initial LOD1 residency at farPos before starting the temporal sequence.
                int settleFrames = 0;
                float settleDeadline = Time.realtimeSinceStartup + 6.0f;
                while (Time.realtimeSinceStartup < settleDeadline)
                {
                    yield return null;
                    settleFrames++;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    var t = streamingMgr.Telemetry;
                    if (t.TotalResidentCount >= 2 && t.PendingUploadCount == 0 && t.InFlightWorkerCount == 0 && settleFrames >= 12)
                        break;
                }

                Assert.GreaterOrEqual(streamingMgr.Telemetry.TotalResidentCount, 2,
                    "Expected initial chunks to become resident before starting the 120-frame temporal test.");

                var residentCoords = new List<ChunkCoord>(16);
                streamingMgr.Controller.CopyResidentChunks(residentCoords);

                // Track chunks that are already resident at LOD1 and stay well within Lod1RadiusMeters for the entire run.
                var continuousBandCoords = new HashSet<ChunkCoord>();
                for (int i = 0; i < residentCoords.Count; i++)
                {
                    ChunkCoord c = residentCoords[i];
                    ChunkBounds2D cb = grid.GetChunkBounds(c);
                    float dFar = Mathf.Sqrt(cb.DistanceSqToPointXZ(farPos.x, farPos.z));
                    float dNear = Mathf.Sqrt(cb.DistanceSqToPointXZ(nearPos.x, nearPos.z));
                    if (dFar < streamingMgr.Policy.Lod1RadiusMeters - 30f &&
                        dNear < streamingMgr.Policy.Lod1RadiusMeters - 30f)
                    {
                        continuousBandCoords.Add(c);
                    }
                }
                Assert.Greater(continuousBandCoords.Count, 0,
                    "Expected at least one resident chunk inside the continuous LOD0/LOD1 transition band.");

                var activeCoordsThisFrame = new Dictionary<ChunkCoord, string>(16);
                var everObservedCulled = new HashSet<ChunkCoord>();
                var reenteredAndRecovered = new HashSet<ChunkCoord>();
                int lodSwitchesObserved = 0;
                var prevLodByCoord = new Dictionary<ChunkCoord, ChunkLodLevel>(16);

                void ValidateFrameInvariants(int frameIdx)
                {
                    // 1. Assert ZERO duplicate active LOD0+LOD1 chunk roots per ChunkCoord on this frame.
                    activeCoordsThisFrame.Clear();
                    int childCount = worldRoot.transform.childCount;
                    for (int c = 0; c < childCount; c++)
                    {
                        GameObject rootObj = worldRoot.transform.GetChild(c).gameObject;
                        if (!rootObj.activeSelf) continue;
                        if (!TryParseChunkCoord(rootObj.name, out ChunkCoord coord)) continue;

                        if (activeCoordsThisFrame.TryGetValue(coord, out string existingName))
                        {
                            Assert.Fail(
                                $"Frame {frameIdx}: duplicate active chunk roots for {coord}: '{existingName}' and '{rootObj.name}'.");
                        }
                        activeCoordsThisFrame[coord] = rootObj.name;
                    }

                    // 2. Assert ZERO empty-frame LOD disappearance gaps for chunks staying inside the LOD1 keep radius.
                    foreach (ChunkCoord coord in continuousBandCoords)
                    {
                        Assert.IsTrue(activeCoordsThisFrame.ContainsKey(coord),
                            $"Frame {frameIdx}: empty-frame LOD gap detected for {coord} while inside LOD0/LOD1 boundary.");

                        if (streamingMgr.Controller.TryGetResidentLod(coord, out ChunkLodLevel lod))
                        {
                            if (prevLodByCoord.TryGetValue(coord, out ChunkLodLevel prevLod) && prevLod != lod)
                            {
                                lodSwitchesObserved++;
                            }
                            prevLodByCoord[coord] = lod;
                        }
                    }

                    // 3. Assert ZERO stuck-Culled chunks when exiting and re-entering the camera frustum.
                    var ctx = CameraCullingContext.Current;
                    for (int c = 0; c < childCount; c++)
                    {
                        GameObject rootObj = worldRoot.transform.GetChild(c).gameObject;
                        if (!rootObj.activeSelf) continue;
                        if (!TryParseChunkCoord(rootObj.name, out ChunkCoord coord)) continue;

                        var renderers = rootObj.GetComponentsInChildren<Renderer>(true);
                        bool anyEnabled = false;
                        bool anyRendererStrictlyInFov = false;

                        for (int r = 0; r < renderers.Length; r++)
                        {
                            Renderer ren = renderers[r];
                            if (ren == null) continue;
                            if (ren.gameObject.layer == RenderCullingLayers.PedestrianLayer) continue;
                            if (ren.enabled) anyEnabled = true;

                            Bounds b = ComputeWorldBounds(ren);
                            if (b.size.sqrMagnitude < 1e-4f) continue;

                            // Negative pad ensures we only assert on renderers unambiguously inside the frustum.
                            if (ctx.TestAabbInCameraFrustum(b.center, b.extents, pad: -0.25f))
                            {
                                anyRendererStrictlyInFov = true;
                                Assert.IsTrue(ren.enabled,
                                    $"Frame {frameIdx}: renderer '{ren.name}' in {rootObj.name} stuck disabled while strictly inside frustum.");
                                Assert.AreNotEqual(ShadowCastingMode.ShadowsOnly, ren.shadowCastingMode,
                                    $"Frame {frameIdx}: renderer '{ren.name}' in {rootObj.name} stuck ShadowOnly while strictly inside frustum.");
                            }
                        }

                        if (!anyEnabled && renderers.Length > 0)
                        {
                            everObservedCulled.Add(coord);
                        }
                        else if (anyRendererStrictlyInFov && everObservedCulled.Contains(coord))
                        {
                            reenteredAndRecovered.Add(coord);
                        }
                    }
                }

                // 120-frame deterministic sequence:
                //   Frames   0..39: Approach from farPos -> nearPos (triggers LOD1 -> LOD0 upgrades)
                //   Frames  40..79: Continuous 360-degree yaw pan at nearPos (chunks exit & re-enter frustum)
                //   Frames  80..119: Retreat from nearPos -> farPos (triggers LOD0 -> LOD1 downgrades)
                int frameCounter = 0;
                for (int i = 0; i < 40; i++)
                {
                    float t = (i + 1f) / 40f;
                    camGo.transform.SetPositionAndRotation(
                        Vector3.Lerp(farPos, nearPos, t),
                        Quaternion.LookRotation(Vector3.forward, Vector3.up));
                    yield return null;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    ValidateFrameInvariants(frameCounter++);
                }

                // Wait for at least one async worker LOD1->LOD0 upgrade to complete at nearPos while asserting invariants every frame.
                float upgradeDeadline = Time.realtimeSinceStartup + 4.0f;
                while (lodSwitchesObserved == 0 && Time.realtimeSinceStartup < upgradeDeadline)
                {
                    yield return null;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    ValidateFrameInvariants(frameCounter++);
                }
                int upgradesObserved = lodSwitchesObserved;

                for (int i = 0; i < 40; i++)
                {
                    float t = (i + 1f) / 40f;
                    float yaw = t * 360f;
                    camGo.transform.SetPositionAndRotation(
                        nearPos,
                        Quaternion.Euler(10f, yaw, 0f));
                    yield return null;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    ValidateFrameInvariants(frameCounter++);
                }

                for (int i = 0; i < 40; i++)
                {
                    float t = (i + 1f) / 40f;
                    camGo.transform.SetPositionAndRotation(
                        Vector3.Lerp(nearPos, farPos, t),
                        Quaternion.LookRotation(Vector3.forward, Vector3.up));
                    yield return null;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    ValidateFrameInvariants(frameCounter++);
                }

                // Wait for at least one LOD0->LOD1 downgrade at farPos while continuing to assert invariants every frame.
                float downgradeDeadline = Time.realtimeSinceStartup + 4.0f;
                while (lodSwitchesObserved <= upgradesObserved && Time.realtimeSinceStartup < downgradeDeadline)
                {
                    yield return null;
                    DriveCullingFrame(cam, sunFwd, streamingMgr);
                    ValidateFrameInvariants(frameCounter++);
                }

                Assert.GreaterOrEqual(frameCounter, 120, "Expected at least 120 validated frames.");
                Assert.Greater(upgradesObserved, 0,
                    "Expected at least one LOD1->LOD0 upgrade during approach so continuity was genuinely exercised.");
                Assert.Greater(lodSwitchesObserved, upgradesObserved,
                    "Expected at least one LOD0->LOD1 downgrade during retreat so round-trip continuity was exercised.");
                Assert.Greater(everObservedCulled.Count, 0,
                    "Expected at least one chunk to exit frustum and become Culled during the 360-degree pan.");
                Assert.Greater(reenteredAndRecovered.Count, 0,
                    "Expected at least one previously Culled chunk to re-enter frustum and recover visibility.");

                streamingMgr.Shutdown();
                yield return null;
                yield return null;

                Assert.AreEqual(0, worldRoot.transform.childCount,
                    "Shutdown must leave 0 leaked chunk GameObjects under WorldRoot.");
            }
            finally
            {
                CameraCullingContext.Current.Reset();
                SubChunkBuildingHiZCuller.Current.ClearAll();
                GpuIndirectPropRegistry.Current.ClearAll();
                UnityEngine.Object.Destroy(hostGo);
                UnityEngine.Object.Destroy(worldRoot);
                UnityEngine.Object.Destroy(camGo);
            }
        }

        private static void DriveCullingFrame(Camera cam, Vector3 sunFwd, WorldStreamingManager streamingMgr)
        {
            var ctx = CameraCullingContext.Current;
            ctx.UpdateFromCamera(cam, sunFwd, shadowDistance: 150f);
            streamingMgr.Controller?.ApplyCameraCulling(ctx);
            SubChunkBuildingHiZCuller.Current.UpdateVisibility(ctx);
        }

        private static Bounds ComputeWorldBounds(Renderer ren)
        {
            if (ren == null) return default;
            var mf = ren.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                Bounds local = mf.sharedMesh.bounds;
                Matrix4x4 m = ren.transform.localToWorldMatrix;
                Vector3 c = m.MultiplyPoint3x4(local.center);
                Vector3 e = local.extents;
                Vector3 ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
                Vector3 ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
                Vector3 az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
                return new Bounds(c, (ax + ay + az) * 2f);
            }
            return ren.bounds;
        }

        private static bool TryParseChunkCoord(string rootName, out ChunkCoord coord)
        {
            coord = default;
            if (string.IsNullOrEmpty(rootName) || !rootName.StartsWith("Chunk_", StringComparison.Ordinal))
                return false;

            // Expected naming: "Chunk_{X}_{Z}_LOD0" or "Chunk_{X}_{Z}_LOD1"
            string[] parts = rootName.Split('_');
            if (parts.Length < 4) return false;
            if (!int.TryParse(parts[1], out int x) || !int.TryParse(parts[2], out int z))
                return false;

            coord = new ChunkCoord(x, z);
            return true;
        }
    }
}
