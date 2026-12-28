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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Captures a 720p 30Hz flythrough of the frozen Nguyen Trai 400 m dataset (V5) with:
    /// - Step-boundary simulation epoch scheduling &amp; junction traversal retention
    /// - Off-screen camera spawn protection &amp; TripId-stable vehicle colors
    /// - Frame-exact RGB24 HUD burn-in (zero ASS centisecond rounding lag)
    /// - Per-step/per-TripId JSONL audit log and separate 6ms-capture vs 2ms-default runtime timing report
    /// </summary>
    public static class WorldStreamingDemoRecorder
    {
        private const int Width = 1280;
        private const int Height = 720;
        private const int Fps = 30;
        private const int WarmupSteps = 90;
        private const int TotalFrames = 480; // 16 seconds @ 30fps

        [MenuItem("CityDigitalTwin/Diagnostics/Record World Streaming Demo Video")]
        public static void RecordFromMenu()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) RecordBatchMode();
        }

        public static void RecordBatchMode() =>
            RecordInternal("WorldStreamingDemoV5", "NGUYEN TRAI V5", "v5_summary.json", TotalFrames, DemoCameraPathMode.Flythrough, 155f, 380f, 28f);

        public static void RecordV6BatchMode() =>
            RecordInternal("WorldStreamingDemoV6", "NGUYEN TRAI V6", "v6_summary.json", TotalFrames, DemoCameraPathMode.Flythrough, 155f, 380f, 28f);

        public static void RecordSlow200mBatchMode() =>
            RecordInternal("WorldStreamingSlow200m", "NGUYEN TRAI CORRIDOR SLOW", "slow200m_summary.json", 900, DemoCameraPathMode.SlowOrbit200m, 165f, 390f, 24f);

        public static void RecordStreetLevelBatchMode() =>
            RecordInternal("WorldStreamingStreetLevel", "NGUYEN TRAI EYE-LEVEL", "streetlevel_summary.json", 900, DemoCameraPathMode.StreetLevelNguyenTrai, 165f, 390f, 24f);

        public static void RecordRushHourBatchMode()
        {
            var rushConfig = TrafficConfig.Default;
            rushConfig.RandomSeed = 12345u;
            rushConfig.RandomizeInitialFleet = true;
            rushConfig.MotorbikeRatio = 0.72f;
            rushConfig.CarRatio = 0.20f;
            rushConfig.TruckRatio = 0.04f;
            rushConfig.BusRatio = 0.04f;
            rushConfig.MaxPathfindsPerStep = 256;

            RecordInternal(
                outputFolderName: "WorldStreamingRushHour",
                hudLabel: "NGUYEN TRAI RUSH HOUR",
                summaryFileName: "rushhour_summary.json",
                frameCount: 900,
                pathMode: DemoCameraPathMode.RushHourNguyenTrai,
                lod0Radius: 165f,
                lod1Radius: 390f,
                hysteresisMargin: 24f,
                targetVehicleCount: 2400,
                globalMaxSpeedMps: 6.5f,
                warmupSteps: 150,
                simEnterRadius: 210f,
                simExitRadius: 265f,
                trafficConfigOverride: rushConfig,
                spawnAfterInitialEpoch: true);
        }

        private static void RecordInternal(
            string outputFolderName,
            string hudLabel,
            string summaryFileName,
            int frameCount,
            DemoCameraPathMode pathMode,
            float lod0Radius,
            float lod1Radius,
            float hysteresisMargin,
            int targetVehicleCount = 160,
            float globalMaxSpeedMps = 13.9f,
            int warmupSteps = WarmupSteps,
            float simEnterRadius = 210f,
            float simExitRadius = 265f,
            TrafficConfig? trafficConfigOverride = null,
            bool spawnAfterInitialEpoch = false)
        {
            var layout = new RecordingOutputLayout(outputFolderName, "frames");
            layout.ResetFrames();
            string outDir = layout.OutputDirectory;
            string rawPath = Path.Combine(outDir, "frames.rgb24");
            string auditPath = Path.Combine(outDir, "streaming_audit.jsonl");
            string summaryPath = Path.Combine(outDir, summaryFileName);

            const string path = "Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset";
            var network = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(path)?.Data;
            if (network == null || network.Segments.Count == 0 || network.Buildings.Count == 0)
                throw new InvalidOperationException($"Missing roads or buildings in {path}");

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var grid = new WorldChunkGrid(128f);
            var dataSource = new RoadNetworkPartitionSource(network, grid);

            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = lod0Radius,
                Lod1RadiusMeters = lod1Radius,
                HysteresisMarginMeters = hysteresisMargin,
                PrefetchLookaheadSeconds = 1.8f,
                PrefetchMinSpeedMps = 4.0f,
                PrefetchPriorityBonus = 140f,
                SimEnterRadiusMeters = simEnterRadius,
                SimExitRadiusMeters = simExitRadius
            };
            var captureBudget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 6.0f,
                MaxConcurrentWorkerBuilds = 2,
                MaxResidentChunks = 64,
                MaxResidentMeshBytes = 256L * 1024L * 1024L,
                MaxDisposalsPerFrame = 4
            };

            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer vehicleRenderer = null;

            var simStepSamplesMs = new List<double>(TotalFrames);
            var swapSamplesMs = new List<double>(32);
            var renderCaptureSamplesMs = new List<double>(TotalFrames);
            var uploadSamplesMs = new List<double>(TotalFrames);
            var epochSwapFrames = new List<int>(16);
            int uploadExceeded6Ms = 0;
            long peakResidentMeshBytes = 0L;

            using var owner = new GeometryResourceOwner(EditorUtility.IsPersistent);
            var worldRoot = new GameObject("WorldStreamingDemoRoot");
            owner.SetRoot(worldRoot);
            bool previousManualStepping = Ps2PedestrianActor.UseManualStepping;
            var catalog = ScriptableObject.CreateInstance<HanoiMaterialCatalog>();

            try
            {
                DemoRecorderStaging.LoadMaterials(catalog);
                DemoRecorderStaging.SetupLighting(worldRoot.transform);
                DemoRecorderStaging.CreateHorizonBackdrop(worldRoot.transform, catalog.GroundPlaneMaterial, owner);
                var providers = DemoRecorderStaging.CreateProviders(catalog);
                providers.LotPlanningContext = network;

                Debug.Log($"[WorldStreamingDemoRecorder] Capture: {network.Segments.Count} segments, " +
                          $"{network.Buildings.Count} buildings, {catalog.LoadBuildingLibrary().Count} active variants.");

                var initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(network, applyWidthTaper: true);
                StreetLotSceneBuilder.PrewarmPlan(
                    network, hasSidewalks: true, enableServiceAlleyInfill: true, enableInteriorBlockInfill: true);
                var trafficConfig = trafficConfigOverride ?? TrafficConfig.Default;
                if (!trafficConfigOverride.HasValue) trafficConfig.RandomSeed = 12345u;
                engine = new TrafficSimulationEngine(
                    initialDesc,
                    targetVehicleCount: targetVehicleCount,
                    globalMaxSpeedMps: globalMaxSpeedMps,
                    config: trafficConfig,
                    initialCapacity: Math.Max(2048, targetVehicleCount + 128),
                    spawnInitialFleet: !spawnAfterInitialEpoch);
                vehicleRenderer = new TrafficVisualRenderer();
                vehicleRenderer.SetVehicleMeshes(catalog.MotorbikeMesh, catalog.SedanMesh, catalog.TruckMesh, catalog.BusMesh);

                var simResidency = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: 75,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                var swPhase = new Stopwatch();

                using (var audit = new StreamingCaptureAudit(auditPath))
                using (var controller = new WorldStreamingController(dataSource, worldRoot.transform, policy, captureBudget, providers, generateColliders: false))
                using (var capture = new OffscreenFrameCaptureSession(null, "WorldStreamingDemoCamera", Width, Height, samples: 4))
                using (var rawStream = new FileStream(rawPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    Camera cam = capture.Camera;
                    bool isStreetStyle = pathMode == DemoCameraPathMode.StreetLevelNguyenTrai ||
                                         pathMode == DemoCameraPathMode.RushHourNguyenTrai;
                    if (isStreetStyle)
                    {
                        var preset = string.Equals(Environment.GetEnvironmentVariable("HANOI_LIGHTING_PRESET"), "SoftDaylight", StringComparison.OrdinalIgnoreCase)
                            ? HanoiLightingPreset.HanoiSoftDaylight
                            : HanoiLightingPreset.GoldenHourWet;
                        HanoiLighting.Apply(updateReflectionEnvironment: true, preset: preset, targetCamera: cam);
                        cam.clearFlags = CameraClearFlags.Skybox;
                    }
                    else
                    {
                        cam.clearFlags = CameraClearFlags.SolidColor;
                        cam.backgroundColor = new Color(0.55f, 0.66f, 0.78f, 1f);
                    }
                    cam.nearClipPlane = isStreetStyle ? 0.25f : 2f;
                    cam.farClipPlane = 850f;
                    cam.fieldOfView = isStreetStyle ? 58f : 48f;

                    float dt = 1f / Fps;
                    DemoRecorderStaging.EvaluateRig(pathMode, 0f, out Vector3 prevAnchor, out Vector3 initCamPos, out Vector3 initLookTarget);
                    cam.transform.position = initCamPos;
                    cam.transform.LookAt(initLookTarget, Vector3.up);

                    var initialAnchor = new StreamingAnchorState(prevAnchor, Vector3.zero, (initLookTarget - initCamPos).normalized);
                    var warmup = Stopwatch.StartNew();
                    do
                    {
                        controller.Tick(initialAnchor);
                        if (warmup.Elapsed.TotalSeconds > 30)
                            throw new TimeoutException("Streaming did not settle before frame zero.");
                        if (controller.Telemetry.InFlightWorkerCount > 0) Thread.Sleep(1);
                    } while (controller.Telemetry.InFlightWorkerCount > 0 || controller.Telemetry.PendingUploadCount > 0);

                    // Warm up exclusively before F000 on the local simulation window
                    if (!simResidency.TickAtStepBoundary(initialAnchor, grid, in policy, controller.Topology, engine))
                        throw new InvalidOperationException("No initial traffic graph.");

                    if (spawnAfterInitialEpoch)
                    {
                        engine.AutoManageDemand = true;
                        engine.RespawnAll();
                    }

                    engine.CurrentSpawnProtection = SpawnProtectionVolume.Disabled;
                    for (int s = 0; s < warmupSteps; s++)
                    {
                        engine.Step(dt);
                    }

                    int simStepCounter = warmupSteps;
                    Ps2PedestrianActor.UseManualStepping = true;

                    for (int f = 0; f < frameCount; f++)
                    {
                        float t = frameCount > 1 ? f / (float)(frameCount - 1) : 0f;
                        DemoRecorderStaging.EvaluateRig(pathMode, t, out Vector3 anchorPos, out Vector3 camPos, out Vector3 lookTarget);

                        Vector3 vel = f > 0 ? (anchorPos - prevAnchor) / dt : Vector3.zero;
                        prevAnchor = anchorPos;

                        cam.transform.position = camPos;
                        cam.transform.LookAt(lookTarget, Vector3.up);

                        var anchorState = new StreamingAnchorState(anchorPos, vel, (lookTarget - camPos).normalized);

                        // 1. Visual streaming tick
                        controller.Tick(anchorState);
                        var tel = controller.Telemetry;
                        uploadSamplesMs.Add(tel.LastFrameUploadMs);
                        if (tel.LastFrameUploadMs > captureBudget.FrameUploadBudgetMs) uploadExceeded6Ms++;
                        if (tel.EstimatedResidentBytes > peakResidentMeshBytes) peakResidentMeshBytes = tel.EstimatedResidentBytes;

                        // 2. Step-boundary spawn protection & epoch evaluation
                        SpawnProtectionVolume protection = WorldStreamingManager.BuildSpawnProtectionFromCamera(
                            cam,
                            in anchorState,
                            frustumMarginMeters: 6f,
                            nearExclusionRadiusMeters: 18f,
                            lookaheadSeconds: 1.0f);
                        engine.CurrentSpawnProtection = protection;

                        swPhase.Restart();
                        bool swapped = simResidency.TickAtStepBoundary(anchorState, grid, in policy, controller.Topology, engine);
                        swPhase.Stop();
                        if (swapped)
                        {
                            swapSamplesMs.Add(swPhase.Elapsed.TotalMilliseconds);
                            epochSwapFrames.Add(f);
                        }

                        // 3. Simulation step + deterministic PS2 pedestrian animation step
                        swPhase.Restart();
                        engine.Step(dt);
                        swPhase.Stop();
                        simStepSamplesMs.Add(swPhase.Elapsed.TotalMilliseconds);
                        Ps2PedestrianActor.StepAllDeterministic(dt);

                        int currentEpoch = simResidency.CurrentEpochNumber;
                        int activeVehicles = engine.ActiveVehicleCount;
                        int retainedChunks = simResidency.Retention.CurrentRetainedChunkCount;
                        int deferredSpawns = engine.LastStepDeferredProtectedSpawns;

                        var stepCounters = new StepChunkTelemetryCounters
                        {
                            NewChunkLoads = tel.TotalNewChunkLoads,
                            LodSwitches = tel.TotalLodSwitches,
                            Evictions = tel.TotalEvictionsCompleted,
                            RetainedTraversalChunks = retainedChunks,
                            DeferredProtectedSpawns = deferredSpawns
                        };

                        audit.RecordCompletedStep(
                            frameIndex: f,
                            simulationStep: simStepCounter,
                            epochNumber: currentEpoch,
                            engine: engine,
                            in stepCounters,
                            isInsideSpawnProtection: (pos, spec) =>
                                protection.IntersectsVehicleSpawnBox(pos, new float3(0f, 0f, 1f), spec.Length, spec.Width, spec.Height),
                            isPostWarmup: true);

                        simStepCounter++;

                        // 4. Frame-exact HUD burned directly into RGB24 pixels of frame f
                        string hudLine1 = string.Format(
                            CultureInfo.InvariantCulture,
                            "F{0:D3}  EPOCH {1}  VEH {2}  |  LOD0 {3}  LOD1 {4}  |  NEW {5}  LODSW {6}  EVICT {7}  RET {8}",
                            f, currentEpoch, activeVehicles,
                            tel.ResidentLod0Count, tel.ResidentLod1Count,
                            tel.TotalNewChunkLoads, tel.TotalLodSwitches, tel.TotalEvictionsCompleted, retainedChunks);

                        string hudLine2 = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}  |  ANCHOR ({1:F0}, {2:F0}) M  |  DEFER {3}  |  (C) OPENSTREETMAP CONTRIBUTORS",
                            hudLabel, anchorPos.x, anchorPos.z, engine.TotalDeferredProtectedSpawns);

                        swPhase.Restart();
                        vehicleRenderer.Render(engine, showSignals: true, targetCamera: cam);
                        capture.Capture(
                            pngPath: null,
                            rawRgb24: rawStream,
                            rawRgb24Overlay: (buf, w, h) => Rgb24BitmapHud.DrawBanner(buf, w, h, hudLine1, hudLine2));
                        swPhase.Stop();
                        renderCaptureSamplesMs.Add(swPhase.Elapsed.TotalMilliseconds);
                    }

                    int popBelow = targetVehicleCount == 160 ? 144 : (int)(targetVehicleCount * 0.85f);
                    int popRecover = targetVehicleCount == 160 ? 152 : (int)(targetVehicleCount * 0.90f);
                    PopulationRecoveryVerdict popVerdict =
                        StreamingCaptureAudit.EvaluatePopulationRecoveryGate(audit.PostWarmupVehicleCounts, popBelow, 30, popRecover, 60);

                    // Run separate Default-Budget (2.0 ms upload, no frame disk capture) timing benchmark
                    DefaultBudgetRuntimeReport defaultBudgetReport = MeasureDefaultBudgetRuntime(
                        dataSource, grid, in policy, providers, network, frameCount, pathMode,
                        targetVehicleCount, globalMaxSpeedMps, warmupSteps, trafficConfig, spawnAfterInitialEpoch);

                    WriteSummaryJson(
                        summaryPath,
                        frameCount,
                        simStepSamplesMs,
                        swapSamplesMs,
                        renderCaptureSamplesMs,
                        uploadSamplesMs,
                        uploadExceeded6Ms,
                        peakResidentMeshBytes,
                        epochSwapFrames,
                        audit,
                        popVerdict,
                        defaultBudgetReport);
                }

                Debug.Log($"[WorldStreamingDemoRecorder] Captured {frameCount} {hudLabel} frames ({Width}x{Height}@{Fps}fps) to {rawPath}; summary={summaryPath}");
            }
            finally
            {
                Ps2PedestrianActor.UseManualStepping = previousManualStepping;
                vehicleRenderer?.Dispose();
                engine?.Dispose();
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

        private struct DefaultBudgetRuntimeReport
        {
            public double SimP50Ms;
            public double SimP95Ms;
            public double SimMaxMs;
            public double SwapMaxMs;
            public double UploadP50Ms;
            public double UploadP95Ms;
            public double UploadMaxMs;
            public int UploadExceeded2MsFrames;
            public long PeakResidentMeshBytes;
            public int FinalEpoch;
        }

        private static DefaultBudgetRuntimeReport MeasureDefaultBudgetRuntime(
            RoadNetworkPartitionSource dataSource,
            WorldChunkGrid grid,
            in ChunkResidencyPolicy policy,
            ChunkMaterialProviders providers,
            RoadNetworkData network,
            int frameCount,
            DemoCameraPathMode pathMode,
            int targetVehicleCount,
            float globalMaxSpeedMps,
            int warmupSteps,
            TrafficConfig cfg,
            bool spawnAfterInitialEpoch)
        {
            ChunkResourceBudget defaultBudget = ChunkResourceBudget.Default; // 2.0 ms, 2 workers, 64 chunks, 256 MiB
            var benchRoot = new GameObject("DefaultBudgetRuntimeBenchRoot");
            var simSamples = new List<double>(frameCount);
            var uploadSamples = new List<double>(frameCount);
            double swapMax = 0.0;
            int exceeded2Ms = 0;
            long peakBytes = 0L;
            int finalEpoch = 0;

            var desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(network, applyWidthTaper: true);
            var sw = new Stopwatch();

            try
            {
                using (var benchEngine = new TrafficSimulationEngine(
                    desc, targetVehicleCount, globalMaxSpeedMps, cfg,
                    Math.Max(2048, targetVehicleCount + 128),
                    spawnInitialFleet: !spawnAfterInitialEpoch))
                using (var benchController = new WorldStreamingController(dataSource, benchRoot.transform, policy, defaultBudget, providers, generateColliders: false))
                {
                    var simCoord = new SimulationResidencyCoordinator(75, g => new VoronoiMesoCoordinator(g));
                    float dt = 1f / Fps;
                    DemoRecorderStaging.EvaluateRig(pathMode, 0f, out Vector3 prevAnchor, out _, out _);
                    var init = new StreamingAnchorState(prevAnchor, Vector3.zero, Vector3.forward);

                    var settle = Stopwatch.StartNew();
                    do
                    {
                        benchController.Tick(init);
                        if (settle.Elapsed.TotalSeconds > 30) break;
                        if (benchController.Telemetry.InFlightWorkerCount > 0) Thread.Sleep(1);
                    } while (benchController.Telemetry.InFlightWorkerCount > 0 || benchController.Telemetry.PendingUploadCount > 0);

                    simCoord.TickAtStepBoundary(init, grid, in policy, benchController.Topology, benchEngine);
                    if (spawnAfterInitialEpoch)
                    {
                        benchEngine.AutoManageDemand = true;
                        benchEngine.RespawnAll();
                    }
                    for (int w = 0; w < warmupSteps; w++) benchEngine.Step(dt);

                    for (int f = 0; f < frameCount; f++)
                    {
                        float t = frameCount > 1 ? f / (float)(frameCount - 1) : 0f;
                        DemoRecorderStaging.EvaluateRig(pathMode, t, out Vector3 anchorPos, out Vector3 camPos, out Vector3 lookTarget);
                        Vector3 vel = f > 0 ? (anchorPos - prevAnchor) / dt : Vector3.zero;
                        prevAnchor = anchorPos;
                        var anchor = new StreamingAnchorState(anchorPos, vel, (lookTarget - camPos).normalized);

                        benchController.Tick(anchor);
                        var tel = benchController.Telemetry;
                        uploadSamples.Add(tel.LastFrameUploadMs);
                        if (tel.LastFrameUploadMs > defaultBudget.FrameUploadBudgetMs) exceeded2Ms++;
                        if (tel.EstimatedResidentBytes > peakBytes) peakBytes = tel.EstimatedResidentBytes;

                        sw.Restart();
                        if (simCoord.TickAtStepBoundary(anchor, grid, in policy, benchController.Topology, benchEngine))
                        {
                            sw.Stop();
                            if (sw.Elapsed.TotalMilliseconds > swapMax) swapMax = sw.Elapsed.TotalMilliseconds;
                        }

                        sw.Restart();
                        benchEngine.Step(dt);
                        sw.Stop();
                        simSamples.Add(sw.Elapsed.TotalMilliseconds);
                    }

                    finalEpoch = simCoord.CurrentEpochNumber;
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(benchRoot);
            }

            return new DefaultBudgetRuntimeReport
            {
                SimP50Ms = Percentile(simSamples, 0.50),
                SimP95Ms = Percentile(simSamples, 0.95),
                SimMaxMs = Percentile(simSamples, 1.00),
                SwapMaxMs = swapMax,
                UploadP50Ms = Percentile(uploadSamples, 0.50),
                UploadP95Ms = Percentile(uploadSamples, 0.95),
                UploadMaxMs = Percentile(uploadSamples, 1.00),
                UploadExceeded2MsFrames = exceeded2Ms,
                PeakResidentMeshBytes = peakBytes,
                FinalEpoch = finalEpoch
            };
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

        private static void WriteSummaryJson(
            string summaryPath,
            int frameCount,
            List<double> simMs,
            List<double> swapMs,
            List<double> renderMs,
            List<double> uploadMs,
            int uploadExceeded6Ms,
            long peakResidentMeshBytes,
            List<int> epochSwapFrames,
            StreamingCaptureAudit audit,
            PopulationRecoveryVerdict popVerdict,
            DefaultBudgetRuntimeReport defaultReport)
        {
            var sb = new StringBuilder(4096);
            sb.AppendLine("{");
            sb.AppendLine($"  \"frames\": {frameCount},");
            sb.AppendLine($"  \"fps\": {Fps},");
            sb.AppendLine($"  \"warmup_steps\": {WarmupSteps},");
            sb.AppendLine($"  \"epoch_swap_frames\": [{string.Join(", ", epochSwapFrames)}],");
            sb.AppendLine($"  \"max_same_trip_step_displacement_m\": {audit.MaxSameTripStepDisplacementMeters.ToString("F4", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"worst_displacement_trip_id\": {audit.WorstDisplacementTripId},");
            sb.AppendLine($"  \"worst_displacement_frame\": {audit.WorstDisplacementFrame},");
            sb.AppendLine($"  \"visible_protected_birth_violations\": {audit.VisibleProtectedBirthViolations},");
            sb.AppendLine($"  \"slot_recolor_violations\": {audit.MaxSlotRecolorViolations},");
            sb.AppendLine("  \"population_recovery_gate\": {");
            sb.AppendLine($"    \"passed\": {(popVerdict.Passed ? "true" : "false")},");
            sb.AppendLine($"    \"min_vehicles\": {popVerdict.MinVehicleCount},");
            sb.AppendLine($"    \"max_consecutive_below_144\": {popVerdict.MaxConsecutiveBelowThreshold},");
            sb.AppendLine($"    \"worst_recovery_to_152_steps\": {popVerdict.WorstRecoverySteps},");
            sb.AppendLine($"    \"dip_episodes\": {popVerdict.DipEpisodeCount},");
            sb.AppendLine($"    \"failure_reason\": \"{popVerdict.FailureReason.Replace("\"", "'")}\"");
            sb.AppendLine("  },");
            sb.AppendLine("  \"capture_6ms_budget_timings\": {");
            sb.AppendLine($"    \"sim_p50_ms\": {Percentile(simMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"sim_p95_ms\": {Percentile(simMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"sim_max_ms\": {Percentile(simMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"swap_count\": {swapMs.Count},");
            sb.AppendLine($"    \"swap_p50_ms\": {Percentile(swapMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"swap_max_ms\": {Percentile(swapMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"render_capture_p50_ms\": {Percentile(renderMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"render_capture_p95_ms\": {Percentile(renderMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"render_capture_max_ms\": {Percentile(renderMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_p50_ms\": {Percentile(uploadMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_p95_ms\": {Percentile(uploadMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_max_ms\": {Percentile(uploadMs, 1.00).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_exceeded_6ms_frames\": {uploadExceeded6Ms},");
            sb.AppendLine($"    \"peak_estimated_resident_mesh_bytes\": {peakResidentMeshBytes},");
            sb.AppendLine($"    \"managed_gc_heap_bytes\": {GC.GetTotalMemory(false)},");
            sb.AppendLine($"    \"graphics_device_memory_mb\": {SystemInfo.graphicsMemorySize}");
            sb.AppendLine("  },");
            sb.AppendLine("  \"runtime_default_2ms_budget_timings\": {");
            sb.AppendLine($"    \"sim_p50_ms\": {defaultReport.SimP50Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"sim_p95_ms\": {defaultReport.SimP95Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"sim_max_ms\": {defaultReport.SimMaxMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"swap_max_ms\": {defaultReport.SwapMaxMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_p50_ms\": {defaultReport.UploadP50Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_p95_ms\": {defaultReport.UploadP95Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_max_ms\": {defaultReport.UploadMaxMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"upload_exceeded_2ms_frames\": {defaultReport.UploadExceeded2MsFrames},");
            sb.AppendLine($"    \"peak_estimated_resident_mesh_bytes\": {defaultReport.PeakResidentMeshBytes},");
            sb.AppendLine($"    \"final_epoch\": {defaultReport.FinalEpoch}");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            File.WriteAllText(summaryPath, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
