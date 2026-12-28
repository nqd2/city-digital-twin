using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor.Recording;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Traffic.Meso;
using Project.Visualization.Rendering;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Unity.Mathematics;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Diagnostic recorder that boots from the citywide Hanoi <see cref="OfflineChunkStore"/>
    /// (57,907 chunks, 256 m each), settles the initial residency window, and glides ~1,450 m
    /// straight past the initial 520 m world edge along Nguyen Trai -> Nga Tu So to verify
    /// live chunk streaming, LOD promotion, eviction, and cross-epoch traffic continuity.
    /// </summary>
    public static class OfflineEdgeStreamingRecorder
    {
        private const int Width = 1280;
        private const int Height = 720;
        private const int Fps = 30;
        private const int WarmupSteps = 90;

        // Real WGS84 corridor along Duong Nguyen Trai -> Nga Tu So (~1,450 m, crossing ~6 chunks of 256 m)
        private const double StartLat = 20.9927;
        private const double StartLon = 105.8067;
        private const double EndLat = 21.0018;
        private const double EndLon = 105.8185;

        private sealed class CorridorCaptureOptions
        {
            public string OutputFolderName;
            public string SummaryFileName;
            public string CameraName;
            public string EnvFramesVar;
            public string HudTitle;
            public bool WriteAuditJsonl;
            public int DefaultFrames;
            public float Lod0Radius;
            public float Lod1Radius;
            public float PrefetchLookaheadSeconds;
            public float PrefetchPriorityBonus;
            public float FrameUploadBudgetMs;
            public int MaxResidentChunks;
            public long MaxResidentMeshBytes;
            public int MaxDisposalsPerFrame;
            public int MinTicksBetweenRebuilds;
            public int TargetVehicleCount;
            public float GlobalMaxSpeedMps;
            public int MaxPathfindsPerStep;
            public float NearClipPlane;
            public float FarClipPlane;
            public float FieldOfView;
            public float BackdropHalfExtent;
            public float TotalPathMeters;
            public Vector3 CorridorMidpoint;
            public Func<float, (Vector3 Anchor, Vector3 Cam, Vector3 Look, float Dist)> EvaluateRig;
            public Func<float, float, int, ChunkCoord, ChunkLodLevel, string> BuildHudLine2;
        }

        public static void RecordEdgeCrossingBatchMode()
        {
            RecordOfflineCorridor(store =>
            {
                WorldChunkGrid grid = store.Grid;
                Vector3 startPos = grid.WorldOrigin.Forward(StartLat, StartLon, 0.0);
                Vector3 endPos = grid.WorldOrigin.Forward(EndLat, EndLon, 0.0);
                float totalPathMeters = Vector3.Distance(startPos, endPos);

                return new CorridorCaptureOptions
                {
                    OutputFolderName = "WorldStreamingEdgeCrossing",
                    SummaryFileName = "edge_streaming_summary.json",
                    CameraName = "OfflineEdgeCamera",
                    EnvFramesVar = "EDGE_STREAM_FRAMES",
                    HudTitle = "HANOI EDGE STREAM",
                    WriteAuditJsonl = true,
                    DefaultFrames = 900,
                    Lod0Radius = 280f,
                    Lod1Radius = 520f,
                    PrefetchLookaheadSeconds = 2.5f,
                    PrefetchPriorityBonus = 180f,
                    FrameUploadBudgetMs = 6.0f,
                    MaxResidentChunks = 64,
                    MaxResidentMeshBytes = 512L * 1024L * 1024L,
                    MaxDisposalsPerFrame = 4,
                    MinTicksBetweenRebuilds = 60,
                    TargetVehicleCount = 600,
                    GlobalMaxSpeedMps = 10.0f,
                    MaxPathfindsPerStep = 128,
                    NearClipPlane = 0.5f,
                    FarClipPlane = 1200f,
                    FieldOfView = 52f,
                    BackdropHalfExtent = 2500f,
                    TotalPathMeters = totalPathMeters,
                    CorridorMidpoint = (startPos + endPos) * 0.5f,
                    EvaluateRig = t =>
                    {
                        EvaluateCorridorRig(startPos, endPos, t, out Vector3 anchor, out Vector3 cam, out Vector3 look);
                        return (anchor, cam, look, Vector3.Distance(startPos, anchor));
                    },
                    BuildHudLine2 = (dist, edgeRadius, fresh, chunk, lod) => string.Format(
                        CultureInfo.InvariantCulture,
                        "HANOI EDGE STREAM  |  DIST {0:F0}M / EDGE {1:F0}M  |  FRESH {2}  CHUNK ({3},{4}) {5}",
                        dist, edgeRadius, fresh, chunk.X, chunk.Z, lod)
                };
            });
        }

        public static void RecordNguyenTraiSidewalk5kmBatchMode()
        {
            RecordOfflineCorridor(store =>
            {
                OfflineSidewalkCorridorPath path = OfflineSidewalkCorridorPath.BuildNguyenTrai5km(store, targetLengthMeters: 5000f);
                Debug.Log($"[OfflineEdgeStreamingRecorder] Built 5km sidewalk path: length={path.TotalLengthMeters:F1}m, " +
                          $"segments={path.TracedSegmentCount}, gapBridges={path.GapBridgeCount}, " +
                          $"widthRange=[{path.MinWidthMeters:F1}m..{path.MaxWidthMeters:F1}m], start={path.StartCenter}, end={path.EndCenter}.");

                return new CorridorCaptureOptions
                {
                    OutputFolderName = "WorldStreamingSidewalk5km",
                    SummaryFileName = "sidewalk5km_summary.json",
                    CameraName = "OfflineSidewalk5kmCamera",
                    EnvFramesVar = "SIDEWALK_5KM_FRAMES",
                    HudTitle = "NGUYEN TRAI SIDEWALK 5KM",
                    WriteAuditJsonl = false,
                    DefaultFrames = 1800, // 60 s @ 30 fps (~83.3 m/s hyperlapse glide down 5,000 m)
                    Lod0Radius = 320f,
                    Lod1Radius = 600f,
                    PrefetchLookaheadSeconds = 3.5f,
                    PrefetchPriorityBonus = 220f,
                    FrameUploadBudgetMs = 10.0f,
                    MaxResidentChunks = 72,
                    MaxResidentMeshBytes = 640L * 1024L * 1024L,
                    MaxDisposalsPerFrame = 6,
                    MinTicksBetweenRebuilds = 45,
                    TargetVehicleCount = 900,
                    GlobalMaxSpeedMps = 9.0f,
                    MaxPathfindsPerStep = 160,
                    NearClipPlane = 0.25f,
                    FarClipPlane = 1000f,
                    FieldOfView = 58f,
                    BackdropHalfExtent = 5000f,
                    TotalPathMeters = path.TotalLengthMeters,
                    CorridorMidpoint = (path.StartCenter + path.EndCenter) * 0.5f,
                    EvaluateRig = t =>
                    {
                        path.EvaluateSidewalkRig(t, out Vector3 anchor, out Vector3 cam, out Vector3 look, out float dist, out _);
                        return (anchor, cam, look, dist);
                    },
                    BuildHudLine2 = (dist, totalLen, fresh, chunk, lod) => string.Format(
                        CultureInfo.InvariantCulture,
                        "NGUYEN TRAI SIDEWALK 5KM  |  DIST {0:F0}M / {1:F0}M  |  FRESH {2}  CHUNK ({3},{4}) {5}",
                        dist, totalLen, fresh, chunk.X, chunk.Z, lod)
                };
            });
        }

        private static void RecordOfflineCorridor(Func<OfflineChunkStore, CorridorCaptureOptions> buildOptions)
        {
            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string storeDir = Path.Combine(Application.streamingAssetsPath, "HanoiMap");
            if (!Directory.Exists(storeDir))
                throw new DirectoryNotFoundException($"Offline Hanoi store not found at {storeDir}");

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            using var store = new OfflineChunkStore(storeDir, maxConcurrentReads: 4);
            WorldChunkGrid grid = store.Grid;
            CorridorCaptureOptions opt = buildOptions(store);

            var layout = new RecordingOutputLayout(opt.OutputFolderName, "frames");
            layout.ResetFrames();
            string outDir = layout.OutputDirectory;
            string rawPath = Path.Combine(outDir, "frames.rgb24");
            string auditPath = opt.WriteAuditJsonl ? Path.Combine(outDir, "streaming_audit.jsonl") : null;
            string summaryPath = Path.Combine(outDir, opt.SummaryFileName);

            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = opt.Lod0Radius,
                Lod1RadiusMeters = opt.Lod1Radius,
                HysteresisMarginMeters = 32f,
                PrefetchLookaheadSeconds = opt.PrefetchLookaheadSeconds,
                PrefetchMinSpeedMps = 4.0f,
                PrefetchPriorityBonus = opt.PrefetchPriorityBonus,
                SimEnterRadiusMeters = 260f,
                SimExitRadiusMeters = 340f
            };

            var budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = opt.FrameUploadBudgetMs,
                MaxConcurrentWorkerBuilds = 4,
                MaxResidentChunks = opt.MaxResidentChunks,
                MaxResidentMeshBytes = opt.MaxResidentMeshBytes,
                MaxDisposalsPerFrame = opt.MaxDisposalsPerFrame
            };

            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer vehicleRenderer = null;

            using var owner = new GeometryResourceOwner(UnityEditor.EditorUtility.IsPersistent);
            var worldRoot = new GameObject("OfflineEdgeStreamingRoot");
            owner.SetRoot(worldRoot);
            bool previousManualStepping = Ps2PedestrianActor.UseManualStepping;
            var catalog = ScriptableObject.CreateInstance<HanoiMaterialCatalog>();

            try
            {
                DemoRecorderStaging.LoadMaterials(catalog);
                DemoRecorderStaging.SetupLighting(worldRoot.transform);

                // Large horizon ground backdrop centered on the corridor so distant chunks sit cleanly on ground
                Vector3 mid = opt.CorridorMidpoint;
                float halfExt = opt.BackdropHalfExtent;
                var backdropBp = EnvironmentSceneBuilder.BuildGridPlaneBlueprint(
                    "CorridorBackdrop", mid.x - halfExt, mid.x + halfExt, mid.z - halfExt, mid.z + halfExt, -0.58f, grid: 1, worldSpaceUvs: true);
                UnityMeshFactory.CreateMeshObject(
                    "StreamingHorizonBackdrop", worldRoot.transform, backdropBp, catalog.GroundPlaneMaterial,
                    castShadows: false, owner: owner);

                var providers = DemoRecorderStaging.CreateProviders(catalog);

                var simResidency = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: opt.MinTicksBetweenRebuilds,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                int runFrames = opt.DefaultFrames;
                if (!string.IsNullOrEmpty(opt.EnvFramesVar) &&
                    int.TryParse(Environment.GetEnvironmentVariable(opt.EnvFramesVar), out int envFrames) &&
                    envFrames > 0)
                {
                    runFrames = Math.Min(opt.DefaultFrames, envFrames);
                }

                var simMs = new List<double>(runFrames);
                var swapMs = new List<double>(64);
                var uploadMs = new List<double>(runFrames);
                var epochSwapFrames = new List<int>(64);
                var initialChunks = new HashSet<ChunkCoord>();
                var allSeenChunks = new HashSet<ChunkCoord>();
                var freshChunksBeyondF0 = new HashSet<ChunkCoord>();
                var currentResidentScratch = new List<ChunkCoord>(96);
                var readySimChunks = new List<ChunkCoord>(32);

                int anchorNotLoadedFrames = 0;
                int anchorNotLod0Frames = 0;
                int maxPendingUploads = 0;
                int maxInFlightWorkers = 0;
                int simNotReadyFrames = 0;
                int swapRejectCount = 0;
                int retentionDeferCount = 0;
                var sampleRejectReasons = new List<string>(10);

                var swPhase = new Stopwatch();

                using (var audit = new StreamingCaptureAudit(auditPath))
                using (var controller = new WorldStreamingController(store, worldRoot.transform, policy, budget, providers, generateColliders: false))
                using (var capture = new OffscreenFrameCaptureSession(null, opt.CameraName, Width, Height, samples: 4))
                using (var rawStream = new FileStream(rawPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    Camera cam = capture.Camera;
                    HanoiLighting.Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHourWet, targetCamera: cam);
                    cam.clearFlags = CameraClearFlags.Skybox;
                    cam.nearClipPlane = opt.NearClipPlane;
                    cam.farClipPlane = opt.FarClipPlane;
                    cam.fieldOfView = opt.FieldOfView;

                    float dt = 1f / Fps;
                    var initPose = opt.EvaluateRig(0f);
                    Vector3 prevAnchor = initPose.Anchor;
                    cam.transform.position = initPose.Cam;
                    cam.transform.LookAt(initPose.Look, Vector3.up);

                    var initialAnchor = new StreamingAnchorState(prevAnchor, Vector3.zero, (initPose.Look - initPose.Cam).normalized);

                    // 1. Settle initial world window completely before F000
                    var settleSw = Stopwatch.StartNew();
                    bool simReady = false;
                    do
                    {
                        controller.Tick(initialAnchor);
                        simReady = controller.AreSimulationChunksReady(initialAnchor, in policy);
                        if (settleSw.Elapsed.TotalSeconds > 60)
                            throw new TimeoutException("Initial offline world streaming did not settle within 60s.");
                        if (controller.Telemetry.InFlightWorkerCount > 0 || !simReady) Thread.Sleep(2);
                    } while (controller.Telemetry.InFlightWorkerCount > 0 || controller.Telemetry.PendingUploadCount > 0 || !simReady);

                    controller.CopyResidentChunks(currentResidentScratch);
                    foreach (var c in currentResidentScratch)
                    {
                        initialChunks.Add(c);
                        allSeenChunks.Add(c);
                    }

                    // 2. Bootstrap initial traffic directly from the settled initial simulation window
                    controller.CollectReadySimulationWindowChunks(initialAnchor, in policy, readySimChunks);
                    RoadNetworkData initialStitched = controller.Topology.BuildStitchedNetwork(readySimChunks);
                    TrafficMapDescriptor initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(initialStitched, applyWidthTaper: true);

                    var trafficCfg = TrafficConfig.Default;
                    trafficCfg.RandomSeed = 12345u;
                    trafficCfg.RandomizeInitialFleet = true;
                    trafficCfg.MotorbikeRatio = 0.72f;
                    trafficCfg.CarRatio = 0.20f;
                    trafficCfg.TruckRatio = 0.04f;
                    trafficCfg.BusRatio = 0.04f;
                    trafficCfg.MaxPathfindsPerStep = opt.MaxPathfindsPerStep;

                    engine = new TrafficSimulationEngine(
                        initialDesc,
                        targetVehicleCount: opt.TargetVehicleCount,
                        globalMaxSpeedMps: opt.GlobalMaxSpeedMps,
                        config: trafficCfg,
                        initialCapacity: Math.Max(2048, opt.TargetVehicleCount + 256),
                        spawnInitialFleet: true);

                    simResidency.Window.Evaluate(initialAnchor, grid, in policy, controller.Topology);
                    simResidency.Window.MarkEpochCommitted(controller.Topology.TopologyRevision, readySimChunks);
                    engine.SetMesoCoordinator(new VoronoiMesoCoordinator(engine.Graph));

                    vehicleRenderer = new TrafficVisualRenderer();
                    vehicleRenderer.SetVehicleMeshes(catalog.MotorbikeMesh, catalog.SedanMesh, catalog.TruckMesh, catalog.BusMesh);

                    engine.CurrentSpawnProtection = SpawnProtectionVolume.Disabled;
                    for (int s = 0; s < WarmupSteps; s++) engine.Step(dt);

                    int simStepCounter = WarmupSteps;
                    Ps2PedestrianActor.UseManualStepping = true;

                    Debug.Log($"[OfflineEdgeStreamingRecorder] Settled F000 ({opt.HudTitle}): {initialChunks.Count} resident chunks around {grid.WorldToChunk(prevAnchor)}; " +
                              $"corridor length={opt.TotalPathMeters:F1}m; frames={runFrames}; initialVehicles={engine.ActiveVehicleCount}.");

                    for (int f = 0; f < runFrames; f++)
                    {
                        float t = opt.DefaultFrames > 1 ? f / (float)(opt.DefaultFrames - 1) : 0f;
                        var pose = opt.EvaluateRig(t);
                        Vector3 anchorPos = pose.Anchor;
                        Vector3 camPos = pose.Cam;
                        Vector3 lookTarget = pose.Look;
                        Vector3 vel = f > 0 ? (anchorPos - prevAnchor) / dt : Vector3.zero;
                        prevAnchor = anchorPos;

                        cam.transform.position = camPos;
                        cam.transform.LookAt(lookTarget, Vector3.up);
                        var anchorState = new StreamingAnchorState(anchorPos, vel, (lookTarget - camPos).normalized);

                        // Pin currently committed simulation chunks so Topology never evicts an active boundary
                        // chunk before TickAtStepBoundary swaps it out cleanly.
                        controller.SetExternalPinnedTopologyChunks(simResidency.Window.CommittedChunks);
                        controller.Tick(anchorState);
                        bool frameSimReady = controller.AreSimulationChunksReady(anchorState, in policy);
                        if (!frameSimReady) simNotReadyFrames++;

                        var tel = controller.Telemetry;
                        uploadMs.Add(tel.LastFrameUploadMs);
                        if (tel.PendingUploadCount > maxPendingUploads) maxPendingUploads = tel.PendingUploadCount;
                        if (tel.InFlightWorkerCount > maxInFlightWorkers) maxInFlightWorkers = tel.InFlightWorkerCount;

                        // Check anchor chunk visual residency & track brand-new chunks streamed beyond F000
                        ChunkCoord anchorChunk = grid.WorldToChunk(anchorPos);
                        if (!controller.TryGetResidentLod(anchorChunk, out ChunkLodLevel anchorLod))
                        {
                            anchorNotLoadedFrames++;
                            anchorNotLod0Frames++;
                        }
                        else if (anchorLod != ChunkLodLevel.Lod0)
                        {
                            anchorNotLod0Frames++;
                        }

                        controller.CopyResidentChunks(currentResidentScratch);
                        for (int ci = 0; ci < currentResidentScratch.Count; ci++)
                        {
                            ChunkCoord c = currentResidentScratch[ci];
                            allSeenChunks.Add(c);
                            if (!initialChunks.Contains(c)) freshChunksBeyondF0.Add(c);
                        }

                        // Step-boundary spawn protection & traffic epoch swap
                        SpawnProtectionVolume protection = WorldStreamingManager.BuildSpawnProtectionFromCamera(
                            cam, in anchorState, frustumMarginMeters: 8f, nearExclusionRadiusMeters: 24f, lookaheadSeconds: 1.2f);
                        engine.CurrentSpawnProtection = protection;

                        swPhase.Restart();
                        bool swapped = simResidency.TickAtStepBoundary(anchorState, grid, in policy, controller.Topology, engine);
                        swPhase.Stop();
                        if (swapped)
                        {
                            swapMs.Add(swPhase.Elapsed.TotalMilliseconds);
                            epochSwapFrames.Add(f);
                        }
                        else
                        {
                            var mig = simResidency.LastMigrationResult;
                            var ret = simResidency.LastRetentionDecision;
                            if (mig.WasRejected)
                            {
                                swapRejectCount++;
                                string entry = $"F{f:D4}: {mig.RejectReason}";
                                if (sampleRejectReasons.Count < 10 && (sampleRejectReasons.Count == 0 || !sampleRejectReasons[sampleRejectReasons.Count - 1].EndsWith(mig.RejectReason, StringComparison.Ordinal)))
                                {
                                    sampleRejectReasons.Add(entry);
                                }
                            }
                            else if (!ret.AllowCommit && !string.IsNullOrEmpty(ret.DeferReason))
                            {
                                retentionDeferCount++;
                                string entry = $"F{f:D4} [Defer]: {ret.DeferReason}";
                                if (sampleRejectReasons.Count < 10 && (sampleRejectReasons.Count == 0 || !sampleRejectReasons[sampleRejectReasons.Count - 1].EndsWith(ret.DeferReason, StringComparison.Ordinal)))
                                {
                                    sampleRejectReasons.Add(entry);
                                }
                            }
                        }

                        swPhase.Restart();
                        engine.Step(dt);
                        swPhase.Stop();
                        simMs.Add(swPhase.Elapsed.TotalMilliseconds);
                        Ps2PedestrianActor.StepAllDeterministic(dt);

                        var stepCounters = new StepChunkTelemetryCounters
                        {
                            NewChunkLoads = tel.TotalNewChunkLoads,
                            LodSwitches = tel.TotalLodSwitches,
                            Evictions = tel.TotalEvictionsCompleted,
                            RetainedTraversalChunks = simResidency.Retention.CurrentRetainedChunkCount,
                            DeferredProtectedSpawns = engine.LastStepDeferredProtectedSpawns
                        };

                        audit.RecordCompletedStep(
                            frameIndex: f,
                            simulationStep: simStepCounter++,
                            epochNumber: simResidency.CurrentEpochNumber,
                            engine: engine,
                            in stepCounters,
                            isInsideSpawnProtection: (pos, spec) =>
                                protection.IntersectsVehicleSpawnBox(pos, new float3(0f, 0f, 1f), spec.Length, spec.Width, spec.Height),
                            isPostWarmup: true);

                        string frameTag = runFrames >= 1000 ? $"F{f:D4}" : $"F{f:D3}";
                        string hud1 = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}  EPOCH {1}  VEH {2}  |  LOD0 {3}  LOD1 {4}  |  NEW {5}  EVICT {6}  Q {7}",
                            frameTag, simResidency.CurrentEpochNumber, engine.ActiveVehicleCount,
                            tel.ResidentLod0Count, tel.ResidentLod1Count,
                            tel.TotalNewChunkLoads, tel.TotalEvictionsCompleted, tel.PendingUploadCount);

                        float hudRefMeters = opt.WriteAuditJsonl ? opt.Lod1Radius : opt.TotalPathMeters;
                        string hud2 = opt.BuildHudLine2(pose.Dist, hudRefMeters, freshChunksBeyondF0.Count, anchorChunk, anchorLod);

                        vehicleRenderer.Render(engine, showSignals: true, targetCamera: cam);
                        capture.Capture(
                            pngPath: null,
                            rawRgb24: rawStream,
                            rawRgb24Overlay: (buf, w, h) => Rgb24BitmapHud.DrawBanner(buf, w, h, hud1, hud2));
                    }

                    // Count how many initial F000 chunks were evicted by the end of the run
                    controller.CopyResidentChunks(currentResidentScratch);
                    var finalResident = new HashSet<ChunkCoord>(currentResidentScratch);
                    int initialEvicted = 0;
                    foreach (var ic in initialChunks)
                    {
                        if (!finalResident.Contains(ic)) initialEvicted++;
                    }

                    WriteSummary(
                        summaryPath,
                        runFrames,
                        opt.Lod1Radius,
                        opt.TotalPathMeters,
                        initialChunks.Count,
                        allSeenChunks.Count,
                        freshChunksBeyondF0.Count,
                        initialEvicted,
                        anchorNotLoadedFrames,
                        anchorNotLod0Frames,
                        simNotReadyFrames,
                        maxPendingUploads,
                        maxInFlightWorkers,
                        epochSwapFrames,
                        simMs,
                        swapMs,
                        uploadMs,
                        audit);
                }

                Debug.Log($"[OfflineEdgeStreamingRecorder] Done ({opt.HudTitle}): path={opt.TotalPathMeters:F0}m, initialChunks={initialChunks.Count}, " +
                          $"freshChunksBeyondF0={freshChunksBeyondF0.Count}, swaps={epochSwapFrames.Count}, swapRejects={swapRejectCount}, retDefers={retentionDeferCount}, " +
                          $"sampleRejects=[{string.Join(" | ", sampleRejectReasons)}].");
            }
            finally
            {
                Ps2PedestrianActor.UseManualStepping = previousManualStepping;
                vehicleRenderer?.Dispose();
                engine?.Dispose();
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

        private static void EvaluateCorridorRig(
            Vector3 startPos,
            Vector3 endPos,
            float t,
            out Vector3 anchorPos,
            out Vector3 camPos,
            out Vector3 lookTarget)
        {
            Vector3 center = Vector3.Lerp(startPos, endPos, t);
            Vector3 fwd = (endPos - startPos).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

            anchorPos = center + fwd * 30f;
            camPos = center - fwd * 25f + right * 14f + Vector3.up * 32f;
            lookTarget = center + fwd * 135f + Vector3.up * 4f;
        }

        private static double Percentile(List<double> values, double p)
        {
            if (values == null || values.Count == 0) return 0.0;
            var copy = new List<double>(values);
            copy.Sort();
            if (p >= 1.0) return copy[copy.Count - 1];
            int idx = Mathf.Clamp(Mathf.FloorToInt((float)(p * (copy.Count - 1))), 0, copy.Count - 1);
            return copy[idx];
        }

        private static void WriteSummary(
            string path,
            int frames,
            float initialEdgeRadiusMeters,
            float totalPathMeters,
            int initialChunks,
            int totalUniqueChunks,
            int freshChunksBeyondF0,
            int initialEvicted,
            int anchorNotLoadedFrames,
            int anchorNotLod0Frames,
            int simNotReadyFrames,
            int maxPendingUploads,
            int maxInFlightWorkers,
            List<int> epochSwapFrames,
            List<double> simMs,
            List<double> swapMs,
            List<double> uploadMs,
            StreamingCaptureAudit audit)
        {
            int minVeh = int.MaxValue, maxVeh = 0;
            long sumVeh = 0;
            var counts = audit.PostWarmupVehicleCounts;
            for (int i = 0; i < counts.Count; i++)
            {
                int c = counts[i];
                if (c < minVeh) minVeh = c;
                if (c > maxVeh) maxVeh = c;
                sumVeh += c;
            }
            if (counts.Count == 0) minVeh = 0;
            double avgVeh = counts.Count > 0 ? (double)sumVeh / counts.Count : 0.0;

            var sb = new StringBuilder(2048);
            sb.AppendLine("{");
            sb.AppendLine($"  \"frames\": {frames},");
            sb.AppendLine($"  \"fps\": {Fps},");
            sb.AppendLine($"  \"path_length_m\": {totalPathMeters.ToString("F1", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"initial_edge_radius_m\": {initialEdgeRadiusMeters.ToString("F1", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"initial_chunks_f0\": {initialChunks},");
            sb.AppendLine($"  \"total_unique_chunks_loaded\": {totalUniqueChunks},");
            sb.AppendLine($"  \"fresh_chunks_beyond_f0\": {freshChunksBeyondF0},");
            sb.AppendLine($"  \"initial_chunks_evicted_by_end\": {initialEvicted},");
            sb.AppendLine($"  \"anchor_not_loaded_frames\": {anchorNotLoadedFrames},");
            sb.AppendLine($"  \"anchor_not_lod0_frames\": {anchorNotLod0Frames},");
            sb.AppendLine($"  \"sim_not_ready_frames\": {simNotReadyFrames},");
            sb.AppendLine($"  \"max_pending_uploads\": {maxPendingUploads},");
            sb.AppendLine($"  \"max_inflight_workers\": {maxInFlightWorkers},");
            sb.AppendLine($"  \"epoch_swap_count\": {epochSwapFrames.Count},");
            sb.AppendLine($"  \"epoch_swap_frames\": [{string.Join(", ", epochSwapFrames)}],");
            sb.AppendLine($"  \"vehicles_min\": {minVeh},");
            sb.AppendLine($"  \"vehicles_avg\": {avgVeh.ToString("F1", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"vehicles_max\": {maxVeh},");
            sb.AppendLine($"  \"max_same_trip_step_displacement_m\": {audit.MaxSameTripStepDisplacementMeters.ToString("F4", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"worst_displacement_trip_id\": {audit.WorstDisplacementTripId},");
            sb.AppendLine($"  \"worst_displacement_frame\": {audit.WorstDisplacementFrame},");
            sb.AppendLine($"  \"visible_protected_birth_violations\": {audit.VisibleProtectedBirthViolations},");
            sb.AppendLine($"  \"slot_recolor_violations\": {audit.MaxSlotRecolorViolations},");
            sb.AppendLine($"  \"sim_p50_ms\": {Percentile(simMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"sim_p95_ms\": {Percentile(simMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"swap_max_ms\": {Percentile(swapMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"upload_p50_ms\": {Percentile(uploadMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"upload_p95_ms\": {Percentile(uploadMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"upload_max_ms\": {Percentile(uploadMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)}");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
