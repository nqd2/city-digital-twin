using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BrainFrameWork;
using Project.Bootstrap;
using Project.Diagnostics.Editor.Recording;
using Project.Geometry.Editor;
using Project.RoadNetwork;
using Project.RoadNetwork.Unity;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.TrafficAI.BrainAdapter;
using Project.Visualization.Rendering;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    internal static class BrainDemoRecording
    {
        private static readonly float4 ColorAggressiveCyan = new float4(0.12f, 0.82f, 1.00f, 1.0f);
        private static readonly float4 ColorNormalGreen = new float4(0.20f, 0.88f, 0.36f, 1.0f);
        private static readonly float4 ColorCautiousOrange = new float4(1.00f, 0.36f, 0.12f, 1.0f);
        private static readonly float4 ColorOvertakeGold = new float4(1.00f, 0.88f, 0.20f, 1.0f);

        // Use the busiest run as the camera reference. Smaller fleets replay exactly the same poses.
        internal static void RecordDensitySweep(bool fullHd60)
        {
            var cameraTrack = fullHd60 ? new List<Pose>(18 * 60) : new List<Pose>();
            int[] counts = fullHd60 ? new[] { 2000, 1000, 500, 200 } : new[] { 3000, 2000, 1000 };
            foreach (int count in counts)
                Record(BrainVideoPresetConfig.NguyenTraiSlide(count, sweep: true, fullHd60: fullHd60),
                    isBatchmode: true, cameraTrack: cameraTrack);
        }

        internal static void Record(BrainVideoPresetConfig preset, bool isBatchmode, List<Pose> cameraTrack = null)
        {
            var output = new RecordingOutputLayout(preset.OutputFolder);
            output.ResetFrames();
            string outDir = output.OutputDirectory;
            string framesDir = output.FramesDirectory;

            // 1. Open target scene read-only (NEVER save or overwrite any scene)
            string activeScenePath = preset.ScenePath;
            string fullScenePath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", activeScenePath));
            if (!File.Exists(fullScenePath))
            {
                throw new FileNotFoundException(
                    $"[TrafficBrainVideoRecorder] Required scene not found: {activeScenePath}",
                    activeScenePath);
            }

            EditorSceneManager.OpenScene(activeScenePath, OpenSceneMode.Single);

            // 2. Resolve RoadNetworkData from scene TrafficSimulationManager or DemoRoadNetwork.asset
            RoadNetworkData data = null;
            var sceneSimManager = UnityEngine.Object.FindObjectOfType<TrafficSimulationManager>();
            if (sceneSimManager != null &&
                sceneSimManager.NetworkAsset != null &&
                sceneSimManager.NetworkAsset.Data != null &&
                sceneSimManager.NetworkAsset.Data.Lanes != null &&
                sceneSimManager.NetworkAsset.Data.Lanes.Count > 0)
            {
                data = sceneSimManager.NetworkAsset.Data;
            }
            else
            {
                var sharedAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(TrafficBrainVideoRecorder.SharedDemoNetworkAssetPath);
                if (sharedAsset != null && sharedAsset.Data != null && sharedAsset.Data.Lanes != null && sharedAsset.Data.Lanes.Count > 0)
                {
                    data = sharedAsset.Data;
                }
            }

            if (data == null || data.Lanes == null || data.Lanes.Count == 0)
            {
                throw new InvalidOperationException(
                    "[TrafficBrainVideoRecorder] Could not load valid RoadNetworkData from TrafficBrainDemo.unity or DemoRoadNetwork.asset.");
            }

            Debug.Log($"[TrafficBrainVideoRecorder] Opened {activeScenePath} (read-only). Loaded map: " +
                      $"{data.Segments.Count} segments, {data.Lanes.Count} lanes, {data.Junctions.Count} junctions.");

            if (preset.UseMedianShot && (sceneSimManager == null || sceneSimManager.NetworkAsset == null ||
                (cameraTrack == null && sceneSimManager.VehicleCount != preset.TargetVehicles) || !sceneSimManager.Config.StrictBoundaryToBoundaryFlow ||
                !sceneSimManager.Config.RandomizeInitialFleet ||
                data.Metadata == null || !Mathf.Approximately(data.Metadata.RadiusMeters, preset.FocusRadiusMeters)))
                throw new InvalidOperationException("Rebuild the Nguyen Trai boulevard scene before recording this preset.");

            int width = preset.Width;
            int height = preset.Height;
            const float globalMaxSpeedMps = 13.9f;
            int fps = preset.Fps;
            float fixedDt = preset.FixedDt;
            int recordTicks = preset.RecordTicks;
            int hudInterval = preset.HudInterval;
            int initialCapacity = math.max(1024, preset.TargetVehicles + 256);

            // Reuse a scene camera or create one owned by the capture session.
            using var capture = new OffscreenFrameCaptureSession(
                Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>(), "RecordCamera", width, height, 2);
            Camera cam = capture.Camera;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 2500f;
            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer renderer = null;
            var coveredFootways = new List<MeshRenderer>();

            try
            {
                // The baked map includes raw OSM footway strips as well as generated kerbs.
                // Suppress only duplicate strips on the asphalt; never edit the saved scene.
                if (preset.UseMedianShot)
                {
                    var covered = new HashSet<long>();
                    foreach (var segment in data.Segments)
                        if (segment != null && SidewalkAndKerbGenerator.IsCoveredFootway(segment, data))
                            covered.Add(segment.SegmentId);
                    foreach (var road in UnityEngine.Object.FindObjectsOfType<RoadSegmentMetadata>())
                    {
                        if (!covered.Contains(road.SegmentId) || !road.TryGetComponent(out MeshRenderer mesh) || !mesh.enabled) continue;
                        coveredFootways.Add(mesh);
                        mesh.enabled = false;
                    }
                    Debug.Log($"[TrafficBrainVideoRecorder] Covered footway strips: {coveredFootways.Count}");
                }

                // 4. Create TrafficSimulationEngine + BrainFramework 3-scope provider + Brain-color TrafficVisualRenderer
                TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(data);
                if (preset.BoulevardFocus)
                {
                    descriptor = OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(descriptor, preset.FocusRadiusMeters, Vector3.zero);
                    Debug.Log($"[TrafficBrainVideoRecorder] Boulevard focus filter (R={preset.FocusRadiusMeters:F0}m): " +
                              $"{descriptor.Segments.Count} segments, {descriptor.Lanes.Count} lanes, {descriptor.Junctions.Count} junctions.");
                }

                TrafficConfig simConfig = preset.UseMedianShot ? sceneSimManager.Config : TrafficConfig.Default;
                simConfig.StrictBoundaryToBoundaryFlow = preset.StrictBoundaryFlow;
                if (preset.RandomSeedOverride.HasValue && preset.RandomSeedOverride.Value != 0u)
                {
                    simConfig.RandomSeed = preset.RandomSeedOverride.Value;
                }

                engine = new TrafficSimulationEngine(
                    descriptor,
                    preset.TargetVehicles,
                    globalMaxSpeedMps,
                    simConfig,
                    initialCapacity: initialCapacity,
                    spawnInitialFleet: true);

                Debug.Log($"[TrafficBrainVideoRecorder] Graph built: Lanes={engine.Graph.Lanes.Length}, " +
                          $"BoundaryEntries={engine.Graph.BoundaryEntryLanes.Length}, BoundaryExits={engine.Graph.BoundaryExitLanes.Length}, " +
                          $"StrictBoundaryFlow={simConfig.StrictBoundaryToBoundaryFlow}");

                var longScope = SampleTrafficBrainPresets.CreateDefaultLongitudinalScope();
                var latScope = SampleTrafficBrainPresets.CreateDefaultLateralScope();
                var routeScope = SampleTrafficBrainPresets.CreateDefaultRoutingScope();

                var provider = new BrainFrameworkDecisionProvider(
                    longScope,
                    latScope,
                    routeScope,
                    VehicleTypeMask.All,
                    neighborScanRangeMeters: 25f);

                engine.SetDecisionProvider(provider, new TrafficDecisionOptions
                {
                    DecisionIntervalSec = preset.DecisionIntervalSec,
                    EnableStaggeredUpdates = true,
                    MaxControlledVehicles = -1
                });

                renderer = new TrafficVisualRenderer
                {
                    UseInstanceColors = true
                };

                var initial = engine.Metrics;
                if (simConfig.RandomizeInitialFleet && (initial.ActiveVehicles != preset.TargetVehicles || initial.AverageSpeedKmh != 0f))
                    throw new InvalidOperationException($"Expected {preset.TargetVehicles} vehicles at rest; got {initial.ActiveVehicles}, {initial.AverageSpeedKmh} km/h");
                Debug.Log($"[TrafficBrainVideoRecorder] Initial fleet: {initial.ActiveVehicles} at {initial.AverageSpeedKmh} km/h");
                // 5. Only the continuous-entry presets require a warmup.
                for (int w = 0; w < preset.WarmupTicks; w++)
                {
                    engine.Step(fixedDt);
                }

                TrafficGraphData graph = engine.Graph;
                float reqRadius = preset.BoulevardFocus
                    ? preset.FocusRadiusMeters
                    : (data.Metadata != null && data.Metadata.RadiusMeters > 1f ? data.Metadata.RadiusMeters : 250f);

                var cameraDirector = new BrainShotCameraDirector(data, graph, engine.State, preset, reqRadius, cameraTrack);
                int shotLength = cameraDirector.ShotLength;
                bool medianShot = cameraDirector.MedianShot;
                var samples = cameraTrack == null ? null : new StringBuilder(64000);
                samples?.AppendLine("frame,seconds,initial,active,stopped,mean_kmh,completed,step_ms,seed,camera_x,camera_y,camera_z,rot_x,rot_y,rot_z,rot_w");

                // 6. Prepare ASS subtitle script
                var assBuilder = new StringBuilder(32768);
                BrainHudAssWriter.AppendAssHeader(assBuilder, width, height);

                int tripsAtStart = engine.Metrics.TotalCompletedTrips;
                var reportBuilder = new BrainDemoReportBuilder(initial, tripsAtStart);

                // Optional lossless RGB24 stream for large batches. Unity textures are bottom-up (FFmpeg: -vf vflip).
                string rawDir = preset.FullHd60 ? Environment.GetEnvironmentVariable("TRAFFIC_RAW_DIR") : null;
                using var raw = string.IsNullOrWhiteSpace(rawDir) ? null :
                    new FileStream(Path.Combine(rawDir, $"{preset.TargetVehicles}.rgb"), FileMode.CreateNew, FileAccess.Write);
                // 7. Three six-second shots, one simulation sample per output frame.
                for (int tick = 0; tick < recordTicks; tick++)
                {
                    // Capture the complete stationary fleet before the first decision/physics update.
                    if (tick > 0 || !simConfig.RandomizeInitialFleet) engine.Step(fixedDt);

                    TrafficSimulationState state = engine.State;

                    int activeCount = 0;
                    double tickSpeedSumKmh = 0.0;
                    int cap = state.Capacity;

                    for (int v = 0; v < cap; v++)
                    {
                        if (state.Active[v] == 0) continue;

                        activeCount++;
                        float kmh = state.Kinematics[v].Speed * 3.6f;
                        tickSpeedSumKmh += kmh;
                        reportBuilder.ObserveVehicleSpeed(kmh);

                        state.InstanceColors[v] = ResolveBrainTintColor(provider, v);
                    }

                    reportBuilder.ObserveFrame(activeCount, engine.Metrics.LastStepDurationMs);
                    cameraDirector.PositionFrame(cam.transform, tick, state);

                    if (cameraTrack != null)
                    {
                        var pos = cam.transform.position;
                        var rot = cam.transform.rotation;
                        var metrics = engine.Metrics;
                        samples.AppendLine(FormattableString.Invariant($"{tick},{tick / (double)fps:F6},{initial.ActiveVehicles},{activeCount},{metrics.StoppedVehicles},{metrics.AverageSpeedKmh:F6},{metrics.TotalCompletedTrips - tripsAtStart},{metrics.LastStepDurationMs:F6},{simConfig.RandomSeed},{pos.x:R},{pos.y:R},{pos.z:R},{rot.x:R},{rot.y:R},{rot.z:R},{rot.w:R}"));
                    }

                    // Render frame with Brain colors & traffic light beacons
                    renderer.Render(engine, showSignals: true, targetCamera: cam);
                    string pngPath = raw == null || tick % shotLength == shotLength / 2
                        ? output.FramePath(tick)
                        : null;
                    capture.Capture(pngPath, raw);

                    // Emit an ASS HUD event every 0.2 seconds.
                    if (tick % hudInterval == 0)
                    {
                        double startSec = tick * (double)fixedDt;
                        double endSec = Math.Min(recordTicks, tick + hudInterval) * (double)fixedDt;
                        float tickMeanKmh = activeCount > 0 ? (float)(tickSpeedSumKmh / activeCount) : 0f;
                        BrainHudAssWriter.AppendAssHudDialogue(
                            assBuilder,
                            startSec,
                            endSec,
                            tick,
                            recordTicks,
                            activeCount,
                            preset.TargetVehicles,
                            tickMeanKmh,
                            provider.Telemetry,
                            preset.BoulevardFocus,
                            medianShot);
                    }
                }

                if (samples != null)
                    File.WriteAllText(Path.Combine(outDir, "samples.csv"), samples.ToString(), new UTF8Encoding(false));

                // 8. Write ASS subtitle file
                string assPath = Path.Combine(outDir, "brain_hud.ass");
                File.WriteAllText(assPath, assBuilder.ToString(), new UTF8Encoding(false));

                // 9. Copy the midpoint of each shot, independent of frame rate.
                for (int shot = 0; shot < 3; shot++)
                    output.CopyMidShotPreview(shot, shotLength);

                // 10. Save brain_demo_report.json
                BrainDecisionTelemetry telemetry = provider.Telemetry;
                var report = reportBuilder.Build(preset, graph, reqRadius, engine.Metrics, telemetry, simConfig.RandomizeInitialFleet);
                string reportPath = BrainDemoReportBuilder.Write(outDir, report);

                Debug.Log($"[TrafficBrainVideoRecorder] Recorded {recordTicks} frames to {framesDir}, HUD to {assPath}, report to {reportPath}");
                Debug.Log($"[TrafficBrainVideoRecorder] TELEMETRY: {telemetry.BuildSummaryString()} | MeanStep={report.MeanStepMs:F2}ms | MeanSpd={report.MeanSpeedKmh:F1}km/h | Trips={report.TotalCompletedTrips}");

                if (!isBatchmode)
                {
                    EditorUtility.DisplayDialog(
                        "Record Brain Demo Video",
                        $"Successfully recorded {recordTicks} frames!\n\n" +
                        $"- Output: {outDir}\n" +
                        $"- Brain Steps: {report.TotalSteps}\n" +
                        $"- Errors: {report.TotalErrors}\n" +
                        $"- Mean Speed: {report.MeanSpeedKmh:F1} km/h",
                        "OK");
                }
            }
            finally
            {
                foreach (var mesh in coveredFootways)
                    if (mesh != null) mesh.enabled = true;
                renderer?.Dispose();
                engine?.Dispose();
            }
        }

        private static float4 ResolveBrainTintColor(BrainFrameworkDecisionProvider provider, int vehicleId)
        {
            if (!provider.TryGetLastTrace(vehicleId, out VehicleDecisionTrace trace) || trace == null)
            {
                return ColorNormalGreen;
            }

            string latBrain = trace.LateralOutcome != null ? trace.LateralOutcome.BrainId : null;
            if (string.Equals(latBrain, CongestionOvertakeBrain.DefaultBrainId, StringComparison.Ordinal))
            {
                return ColorOvertakeGold;
            }

            string longBrain = trace.LongitudinalOutcome != null ? trace.LongitudinalOutcome.BrainId : null;
            if (string.Equals(longBrain, AggressiveCruiseBrain.DefaultBrainId, StringComparison.Ordinal))
            {
                return ColorAggressiveCyan;
            }
            if (string.Equals(longBrain, CautiousCruiseBrain.DefaultBrainId, StringComparison.Ordinal))
            {
                return ColorCautiousOrange;
            }

            return ColorNormalGreen;
        }
    }
}
