using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BrainFrameWork;
using Project.Bootstrap;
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
    /// <summary>
    /// Batchmode / Editor video frame recorder for TrafficBrainDemo.unity showcasing
    /// live BrainFramework 3-scope decisions (Longitudinal, Lateral, Routing) with
    /// per-Brain vehicle color tinting, 3 cinematic camera shots, ASS HUD subtitles,
    /// and telemetry JSON export. Read-only on scenes (never saves/modifies .unity files).
    /// </summary>
    public static class TrafficBrainVideoRecorder
    {
        public const string BrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainDemo.unity";
        public const string SharedDemoNetworkAssetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";

        private static readonly float4 ColorAggressiveCyan = new float4(0.12f, 0.82f, 1.00f, 1.0f);
        private static readonly float4 ColorNormalGreen = new float4(0.20f, 0.88f, 0.36f, 1.0f);
        private static readonly float4 ColorCautiousOrange = new float4(1.00f, 0.36f, 0.12f, 1.0f);
        private static readonly float4 ColorOvertakeGold = new float4(1.00f, 0.88f, 0.20f, 1.0f);

        [Serializable]
        public class NamedCount
        {
            public string Name;
            public long Count;
        }

        [Serializable]
        public class BrainDemoReport
        {
            public string ScenePath;
            public int TargetVehicles;
            public int InitialVehicles;
            public int InitialMotorbikes;
            public int InitialCars;
            public int InitialTrucks;
            public int InitialBuses;
            public float InitialSpeedKmh;
            public int MinActiveVehicles;
            public int PeakActiveVehicles;
            public int FinalActiveVehicles;
            public int RecordedCompletedTrips;
            public float RadiusMeters;
            public int BoundaryEntries;
            public int BoundaryExits;
            public int WarmupTicks;
            public int RecordedTicks;
            public float FixedDt;
            public long TotalSteps;
            public long TotalErrors;
            public long TotalFallbacks;
            public List<NamedCount> BrainSelectionCounts = new List<NamedCount>();
            public List<NamedCount> QueryReadCounts = new List<NamedCount>();
            public float MeanStepMs;
            public float MeanSpeedKmh;
            public int TotalCompletedTrips;
        }

        [MenuItem("TrafficFramework/Record Brain Demo Video")]
        public static void RecordBrainDemoMenu()
        {
            RecordBrainDemoInternal(isBatchmode: false, targetVehicles: 160, outputFolderName: "BrainDemo", warmupTicks: 60, decisionIntervalSec: 0.05f);
        }

        public static void RecordBrainDemoBatchmode()
        {
            RecordBrainDemoInternal(isBatchmode: true, targetVehicles: 160, outputFolderName: "BrainDemo", warmupTicks: 60, decisionIntervalSec: 0.05f);
        }

        [MenuItem("TrafficFramework/Record Brain Demo Video (Dense 500 Vehicles)")]
        public static void RecordBrainDemoDenseMenu()
        {
            RecordBrainDemoInternal(isBatchmode: false, targetVehicles: 500, outputFolderName: "BrainDemoDense", warmupTicks: 90, decisionIntervalSec: 0.066f);
        }

        public static void RecordBrainDemoDenseBatchmode()
        {
            RecordBrainDemoInternal(isBatchmode: true, targetVehicles: 500, outputFolderName: "BrainDemoDense", warmupTicks: 90, decisionIntervalSec: 0.066f);
        }

        [MenuItem("TrafficFramework/Record Brain Demo Video (Nguyen Trai 100m Boundary Flow)")]
        public static void RecordBrainDemoBoulevardMenu()
        {
            RecordBrainDemoInternal(
                isBatchmode: false,
                targetVehicles: 260,
                outputFolderName: "BrainDemoBoulevard",
                warmupTicks: 150,
                decisionIntervalSec: 0.066f,
                boulevardFocus: true,
                focusRadiusMeters: 100f,
                strictBoundaryFlow: true,
                scenePathOverride: TrafficBrainDemoSetup.BoulevardBrainDemoScenePath);
        }

        public static void RecordBrainDemoBoulevardBatchmode()
        {
            RecordBrainDemoInternal(
                isBatchmode: true,
                targetVehicles: 260,
                outputFolderName: "BrainDemoBoulevard",
                warmupTicks: 150,
                decisionIntervalSec: 0.066f,
                boulevardFocus: true,
                focusRadiusMeters: 100f,
                strictBoundaryFlow: true,
                scenePathOverride: TrafficBrainDemoSetup.BoulevardBrainDemoScenePath);
        }

        [MenuItem("TrafficFramework/Record Slide Demo Video (Nguyen Trai Dense Random Spawn)")]
        public static void RecordBrainDemoSlideVideoMenu()
        {
            uint seed = (uint)(DateTime.UtcNow.Ticks & 0x7FFFFFFF) | 1u;
            RecordBrainDemoInternal(
                isBatchmode: false,
                targetVehicles: 520,
                outputFolderName: "BrainDemoSlide",
                warmupTicks: 90,
                decisionIntervalSec: 0.066f,
                boulevardFocus: true,
                focusRadiusMeters: 100f,
                strictBoundaryFlow: false,
                scenePathOverride: TrafficBrainDemoSetup.BoulevardBrainDemoScenePath,
                randomSeedOverride: seed);
        }

        public static void RecordBrainDemoSlideVideoBatchmode()
        {
            uint seed = (uint)(DateTime.UtcNow.Ticks & 0x7FFFFFFF) | 1u;
            RecordBrainDemoInternal(
                isBatchmode: true,
                targetVehicles: 520,
                outputFolderName: "BrainDemoSlide",
                warmupTicks: 90,
                decisionIntervalSec: 0.066f,
                boulevardFocus: true,
                focusRadiusMeters: 100f,
                strictBoundaryFlow: false,
                scenePathOverride: TrafficBrainDemoSetup.BoulevardBrainDemoScenePath,
                randomSeedOverride: seed);
        }

        [MenuItem("TrafficFramework/Record Slide Demo Video (Nguyen Trai 200m 3000v Random Start)")]
        public static void RecordNguyenTrai200mSlideMenu() => RecordNguyenTraiSlide(false);

        public static void RecordNguyenTrai200mSlideBatchmode() => RecordNguyenTraiSlide(true);

        // Use the busiest run as the camera reference. Smaller fleets replay exactly
        // the same poses, regardless of which lanes happen to be busiest on that run.
        public static void RecordNguyenTraiDensityBatchmode()
        {
            var cameraTrack = new List<Pose>();
            foreach (int count in new[] { 3000, 2000, 1000 })
                RecordNguyenTraiSlide(true, count, cameraTrack);
        }

        public static void RecordNguyenTraiFullHdBatchmode()
        {
            var cameraTrack = new List<Pose>(18 * 60);
            foreach (int count in new[] { 2000, 1000, 500, 200 })
                RecordNguyenTraiSlide(true, count, cameraTrack, fullHd60: true);
        }

        private static void RecordNguyenTraiSlide(bool batch,
            int count = TrafficBrainDemoSetup.NguyenTraiVehicleTarget, List<Pose> cameraTrack = null,
            bool fullHd60 = false)
        {
            RecordBrainDemoInternal(
                isBatchmode: batch,
                targetVehicles: count,
                cameraTrack: cameraTrack,
                fullHd60: fullHd60,
                outputFolderName: fullHd60 ? $"Density200m60/{count}" :
                    cameraTrack == null ? "BrainDemoRandom200m" : $"Density200m/{count}",
                warmupTicks: 0,
                decisionIntervalSec: 0.066f,
                boulevardFocus: false,
                focusRadiusMeters: TrafficBrainDemoSetup.NguyenTraiRadiusMeters,
                useMedianShot: true,
                strictBoundaryFlow: true,
                scenePathOverride: TrafficBrainDemoSetup.BoulevardBrainDemoScenePath);
        }

        private static void RecordBrainDemoInternal(
            bool isBatchmode,
            int targetVehicles = 160,
            string outputFolderName = "BrainDemo",
            int warmupTicks = 60,
            float decisionIntervalSec = 0.05f,
            bool boulevardFocus = false,
            float focusRadiusMeters = 220f,
            bool strictBoundaryFlow = false,
            string scenePathOverride = null,
            uint? randomSeedOverride = null,
            bool useMedianShot = false,
            List<Pose> cameraTrack = null,
            bool fullHd60 = false)
        {
            string folderName = string.IsNullOrWhiteSpace(outputFolderName) ? "BrainDemo" : outputFolderName;
            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string outDir = Path.Combine(repoRoot, "TestResults", folderName);
            string framesDir = Path.Combine(outDir, "frames");

            if (Directory.Exists(framesDir))
            {
                Directory.Delete(framesDir, true);
            }
            Directory.CreateDirectory(framesDir);

            // 1. Open target scene read-only (NEVER save or overwrite any scene)
            string activeScenePath = string.IsNullOrWhiteSpace(scenePathOverride) ? BrainDemoScenePath : scenePathOverride;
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
                var sharedAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(SharedDemoNetworkAssetPath);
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

            if (useMedianShot && (sceneSimManager == null || sceneSimManager.NetworkAsset == null ||
                (cameraTrack == null && sceneSimManager.VehicleCount != targetVehicles) || !sceneSimManager.Config.StrictBoundaryToBoundaryFlow ||
                !sceneSimManager.Config.RandomizeInitialFleet ||
                data.Metadata == null || !Mathf.Approximately(data.Metadata.RadiusMeters, focusRadiusMeters)))
                throw new InvalidOperationException("Rebuild the Nguyen Trai boulevard scene before recording this preset.");

            // 3. Configure recording camera (reuse Main Camera cleanly without saving scene, or create temporary RecordCamera)
            Camera cam = Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>();
            GameObject tempCamObj = null;
            bool reusedSceneCam = cam != null;

            Vector3 savedCamPos = Vector3.zero;
            Quaternion savedCamRot = Quaternion.identity;
            CameraClearFlags savedClearFlags = CameraClearFlags.Skybox;
            float savedFov = 55f;
            float savedNear = 0.5f;
            float savedFar = 2500f;

            if (reusedSceneCam)
            {
                savedCamPos = cam.transform.position;
                savedCamRot = cam.transform.rotation;
                savedClearFlags = cam.clearFlags;
                savedFov = cam.fieldOfView;
                savedNear = cam.nearClipPlane;
                savedFar = cam.farClipPlane;
            }
            else
            {
                tempCamObj = new GameObject("RecordCamera");
                cam = tempCamObj.AddComponent<Camera>();
            }

            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 2500f;

            int width = fullHd60 ? 1920 : 1280;
            int height = fullHd60 ? 1080 : 720;
            const float globalMaxSpeedMps = 13.9f;
            int fps = fullHd60 ? 60 : 30;
            float fixedDt = 1f / fps;
            int recordTicks = 18 * fps;
            int hudInterval = fps / 5;
            int initialCapacity = math.max(1024, targetVehicles + 256);

            RenderTexture rt = null;
            Texture2D readTex = null;
            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer renderer = null;
            var coveredFootways = new List<MeshRenderer>();

            try
            {
                // The baked map includes raw OSM footway strips as well as generated kerbs.
                // Suppress only duplicate strips on the asphalt; never edit the saved scene.
                if (useMedianShot)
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
                rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                rt.antiAliasing = 2;
                rt.Create();
                readTex = new Texture2D(width, height, TextureFormat.RGB24, false);
                cam.targetTexture = rt;

                // 4. Create TrafficSimulationEngine + BrainFramework 3-scope provider + Brain-color TrafficVisualRenderer
                TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(data);
                if (boulevardFocus)
                {
                    descriptor = OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(descriptor, focusRadiusMeters, Vector3.zero);
                    Debug.Log($"[TrafficBrainVideoRecorder] Boulevard focus filter (R={focusRadiusMeters:F0}m): " +
                              $"{descriptor.Segments.Count} segments, {descriptor.Lanes.Count} lanes, {descriptor.Junctions.Count} junctions.");
                }

                TrafficConfig simConfig = useMedianShot ? sceneSimManager.Config : TrafficConfig.Default;
                simConfig.StrictBoundaryToBoundaryFlow = strictBoundaryFlow;
                if (randomSeedOverride.HasValue && randomSeedOverride.Value != 0u)
                {
                    simConfig.RandomSeed = randomSeedOverride.Value;
                }

                engine = new TrafficSimulationEngine(
                    descriptor,
                    targetVehicles,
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
                    DecisionIntervalSec = decisionIntervalSec,
                    EnableStaggeredUpdates = true,
                    MaxControlledVehicles = -1
                });

                renderer = new TrafficVisualRenderer
                {
                    UseInstanceColors = true
                };

                var initial = engine.Metrics;
                if (simConfig.RandomizeInitialFleet && (initial.ActiveVehicles != targetVehicles || initial.AverageSpeedKmh != 0f))
                    throw new InvalidOperationException($"Expected {targetVehicles} vehicles at rest; got {initial.ActiveVehicles}, {initial.AverageSpeedKmh} km/h");
                Debug.Log($"[TrafficBrainVideoRecorder] Initial fleet: {initial.ActiveVehicles} at {initial.AverageSpeedKmh} km/h");
                // 5. Only the continuous-entry presets require a warmup.
                for (int w = 0; w < warmupTicks; w++)
                {
                    engine.Step(fixedDt);
                }

                TrafficGraphData graph = engine.Graph;
                float reqRadius = boulevardFocus
                    ? focusRadiusMeters
                    : (data.Metadata != null && data.Metadata.RadiusMeters > 1f ? data.Metadata.RadiusMeters : 250f);

                ComputeOverviewCenter(data, out Vector3 overviewCenter, out float overviewRadius);
                int focusJuncIdx = PickBusiestSignaledJunction(graph, engine.State, reqRadius);
                Vector3 focusJuncPos = focusJuncIdx >= 0 && focusJuncIdx < graph.Junctions.Length
                    ? (Vector3)graph.Junctions[focusJuncIdx].Position
                    : overviewCenter;
                int focusStreetLane = PickBusyMultiLaneInCore(graph, engine.State, reqRadius);

                Vector3 boulevardCenter = overviewCenter;
                Vector3 boulevardForward = Vector3.forward;
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    LaneData blvdLane = graph.Lanes[focusStreetLane];
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints,
                        graph.LaneCenterlineCumDist,
                        blvdLane.CenterlineStart,
                        blvdLane.CenterlineCount,
                        blvdLane.Length * 0.5f,
                        blvdLane.EntryPosition,
                        blvdLane.EntryForward,
                        out float3 bCenter,
                        out float3 bFwd);

                    boulevardCenter = (Vector3)bCenter;
                    Vector3 flatFwd = new Vector3(bFwd.x, 0f, bFwd.z);
                    if (flatFwd.sqrMagnitude >= 0.01f)
                    {
                        boulevardForward = flatFwd.normalized;
                    }
                }

                // Use a stable lane-aligned view instead of the incomplete junction at the map edge.
                bool medianShot = useMedianShot && !boulevardFocus && focusStreetLane >= 0;
                int shotLength = recordTicks / 3;
                bool replayCamera = cameraTrack != null && cameraTrack.Count == recordTicks;
                var samples = cameraTrack == null ? null : new StringBuilder(64000);
                samples?.AppendLine("frame,seconds,initial,active,stopped,mean_kmh,completed,step_ms,seed,camera_x,camera_y,camera_z,rot_x,rot_y,rot_z,rot_w");

                // 6. Prepare ASS subtitle script
                var assBuilder = new StringBuilder(32768);
                AppendAssHeader(assBuilder, width, height);

                double sumStepMs = 0.0;
                double sumSpeedKmh = 0.0;
                long speedSampleCount = 0;
                int minActive = int.MaxValue, peakActive = 0, finalActive = 0;
                int tripsAtStart = engine.Metrics.TotalCompletedTrips;

                // Optional lossless RGB24 stream for large batches. Unity textures are bottom-up (FFmpeg: -vf vflip).
                string rawDir = fullHd60 ? Environment.GetEnvironmentVariable("TRAFFIC_RAW_DIR") : null;
                using var raw = string.IsNullOrWhiteSpace(rawDir) ? null :
                    new FileStream(Path.Combine(rawDir, $"{targetVehicles}.rgb"), FileMode.CreateNew, FileAccess.Write);
                byte[] pixels = raw == null ? null : new byte[width * height * 3];
                // 7. Three six-second shots, one simulation sample per output frame.
                for (int tick = 0; tick < recordTicks; tick++)
                {
                    // Capture the complete stationary fleet before the first decision/physics update.
                    if (tick > 0 || !simConfig.RandomizeInitialFleet) engine.Step(fixedDt);

                    TrafficSimulationState state = engine.State;
                    sumStepMs += engine.Metrics.LastStepDurationMs;

                    int activeCount = 0;
                    double tickSpeedSumKmh = 0.0;
                    int cap = state.Capacity;

                    for (int v = 0; v < cap; v++)
                    {
                        if (state.Active[v] == 0) continue;

                        activeCount++;
                        float kmh = state.Kinematics[v].Speed * 3.6f;
                        tickSpeedSumKmh += kmh;
                        sumSpeedKmh += kmh;
                        speedSampleCount++;

                        state.InstanceColors[v] = ResolveBrainTintColor(provider, v);
                    }

                    minActive = Math.Min(minActive, activeCount);
                    peakActive = Math.Max(peakActive, activeCount);
                    finalActive = activeCount;

                    // Position camera smoothly for Shot 1 / Shot 2 / Shot 3
                    if (!replayCamera && medianShot && tick == shotLength)
                    {
                        // Choose once at the cut. Prefer a busy stretch over a long but empty lane.
                        int bestCount = 0;
                        for (int i = 0; i < graph.Lanes.Length; i++)
                        {
                            LaneData lane = graph.Lanes[i];
                            if (lane.Layer != 0 || lane.Length < 45f || lane.AdjacentLeftLaneIndex < 0 || lane.AdjacentRightLaneIndex < 0) continue;
                            float3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                            if (math.length(mid.xz) > reqRadius * 0.85f) continue;
                            int count = 0;
                            for (int v = 0; v < cap; v++)
                            {
                                if (state.Active[v] == 0) continue;
                                var vehicle = state.Kinematics[v];
                                if (math.distancesq(vehicle.Position, mid) < 30f * 30f && vehicle.LaneIndex >= 0 &&
                                    graph.Lanes[vehicle.LaneIndex].SegmentIndex == lane.SegmentIndex) count++;
                            }
                            if (count <= bestCount) continue;
                            bestCount = count;
                            boulevardCenter = (Vector3)mid;
                            boulevardForward = ((Vector3)(lane.ExitPosition - lane.EntryPosition)).normalized;
                        }
                        Debug.Log($"[TrafficBrainVideoRecorder] Side view: {boulevardCenter}, {bestCount} vehicles nearby");
                    }
                    if (replayCamera)
                    {
                        Pose pose = cameraTrack[tick];
                        cam.transform.SetPositionAndRotation(pose.position, pose.rotation);
                    }
                    else if (medianShot && tick >= shotLength && tick < 2 * shotLength)
                    {
                        float t = (tick - shotLength) / (float)(shotLength - 1);
                        Vector3 right = Vector3.Cross(Vector3.up, boulevardForward);
                        // Keep the camera clear of the high-rise at the upstream end of the block.
                        Vector3 target = boulevardCenter + boulevardForward * Mathf.Lerp(3f, 15f, t);
                        Vector3 offset = Vector3.up * 24f - right * 15f - boulevardForward * 6f;
                        cam.transform.SetPositionAndRotation(target + offset, Quaternion.LookRotation(-offset, Vector3.up));
                    }
                    else if (boulevardFocus)
                    {
                        PositionBoulevardShotCamera(
                            cam.transform,
                            tick,
                            recordTicks,
                            boulevardCenter,
                            boulevardForward,
                            focusJuncPos,
                            focusStreetLane,
                            graph);
                    }
                    else
                    {
                        PositionShotCamera(
                            cam.transform,
                            tick,
                            recordTicks,
                            overviewCenter,
                            overviewRadius,
                            focusJuncPos,
                            focusStreetLane,
                            graph);
                    }

                    if (cameraTrack != null)
                    {
                        var pos = cam.transform.position;
                        var rot = cam.transform.rotation;
                        if (!replayCamera) cameraTrack.Add(new Pose(pos, rot));
                        var metrics = engine.Metrics;
                        samples.AppendLine(FormattableString.Invariant($"{tick},{tick / (double)fps:F6},{initial.ActiveVehicles},{activeCount},{metrics.StoppedVehicles},{metrics.AverageSpeedKmh:F6},{metrics.TotalCompletedTrips - tripsAtStart},{metrics.LastStepDurationMs:F6},{simConfig.RandomSeed},{pos.x:R},{pos.y:R},{pos.z:R},{rot.x:R},{rot.y:R},{rot.z:R},{rot.w:R}"));
                    }

                    // Render frame with Brain colors & traffic light beacons
                    renderer.Render(engine, showSignals: true, targetCamera: cam);
                    cam.Render();

                    RenderTexture prevActive = RenderTexture.active;
                    RenderTexture.active = rt;
                    readTex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    readTex.Apply(false, false);
                    RenderTexture.active = prevActive;

                    if (raw != null)
                    {
                        readTex.GetRawTextureData<byte>().CopyTo(pixels);
                        raw.Write(pixels, 0, pixels.Length);
                    }
                    if (raw == null || tick % shotLength == shotLength / 2)
                        File.WriteAllBytes(Path.Combine(framesDir, $"frame_{tick:D04}.png"), readTex.EncodeToPNG());

                    // Emit an ASS HUD event every 0.2 seconds.
                    if (tick % hudInterval == 0)
                    {
                        double startSec = tick * (double)fixedDt;
                        double endSec = Math.Min(recordTicks, tick + hudInterval) * (double)fixedDt;
                        float tickMeanKmh = activeCount > 0 ? (float)(tickSpeedSumKmh / activeCount) : 0f;
                        AppendAssHudDialogue(
                            assBuilder,
                            startSec,
                            endSec,
                            tick,
                            recordTicks,
                            activeCount,
                            targetVehicles,
                            tickMeanKmh,
                            provider.Telemetry,
                            boulevardFocus,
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
                {
                    int middle = shot * shotLength + shotLength / 2;
                    CopyPreviewIfExists(Path.Combine(framesDir, $"frame_{middle:D04}.png"),
                        Path.Combine(outDir, $"preview_shot{shot + 1}.png"));
                }

                // 10. Save brain_demo_report.json
                BrainDecisionTelemetry telemetry = provider.Telemetry;
                var report = new BrainDemoReport
                {
                    ScenePath = activeScenePath,
                    TargetVehicles = targetVehicles,
                    InitialVehicles = initial.ActiveVehicles,
                    InitialMotorbikes = initial.MotorbikeCount,
                    InitialCars = initial.CarCount,
                    InitialTrucks = initial.TruckCount,
                    InitialBuses = initial.BusCount,
                    InitialSpeedKmh = initial.AverageSpeedKmh,
                    MinActiveVehicles = minActive,
                    PeakActiveVehicles = peakActive,
                    FinalActiveVehicles = finalActive,
                    RecordedCompletedTrips = engine.Metrics.TotalCompletedTrips - tripsAtStart,
                    RadiusMeters = reqRadius,
                    BoundaryEntries = graph.BoundaryEntryLanes.Length,
                    BoundaryExits = graph.BoundaryExitLanes.Length,
                    WarmupTicks = warmupTicks,
                    RecordedTicks = recordTicks,
                    FixedDt = fixedDt,
                    TotalSteps = telemetry.TotalSteps,
                    TotalErrors = telemetry.TotalErrors,
                    TotalFallbacks = telemetry.TotalFallbacks,
                    BrainSelectionCounts = ConvertSortedNamedCounts(telemetry.BrainSelectionCounts),
                    QueryReadCounts = ConvertSortedNamedCounts(telemetry.QueryReadCounts),
                    MeanStepMs = (float)(sumStepMs / (simConfig.RandomizeInitialFleet ? recordTicks - 1 : recordTicks)),
                    MeanSpeedKmh = speedSampleCount > 0 ? (float)(sumSpeedKmh / speedSampleCount) : 0f,
                    TotalCompletedTrips = engine.Metrics.TotalCompletedTrips
                };

                string reportPath = Path.Combine(outDir, "brain_demo_report.json");
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true), new UTF8Encoding(false));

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
                if (cam != null)
                {
                    cam.targetTexture = null;
                    if (reusedSceneCam)
                    {
                        cam.transform.position = savedCamPos;
                        cam.transform.rotation = savedCamRot;
                        cam.clearFlags = savedClearFlags;
                        cam.fieldOfView = savedFov;
                        cam.nearClipPlane = savedNear;
                        cam.farClipPlane = savedFar;
                    }
                }

                if (tempCamObj != null)
                {
                    UnityEngine.Object.DestroyImmediate(tempCamObj);
                }

                if (rt != null)
                {
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                }

                if (readTex != null)
                {
                    UnityEngine.Object.DestroyImmediate(readTex);
                }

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

        private static TrafficMapDescriptor FilterBoulevardDescriptor(TrafficMapDescriptor source, float focusRadiusMeters)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            float maxR = Mathf.Max(40f, focusRadiusMeters) * 1.15f;
            float maxRSq = maxR * maxR;

            // Index lanes by ParentSegmentId for fast spatial check
            var lanesBySegment = new Dictionary<long, List<TrafficLaneDescriptor>>(source.Segments != null ? source.Segments.Count : 0);
            if (source.Lanes != null)
            {
                for (int i = 0; i < source.Lanes.Count; i++)
                {
                    var lane = source.Lanes[i];
                    if (lane == null) continue;
                    if (!lanesBySegment.TryGetValue(lane.ParentSegmentId, out var segLanes))
                    {
                        segLanes = new List<TrafficLaneDescriptor>(4);
                        lanesBySegment[lane.ParentSegmentId] = segLanes;
                    }
                    segLanes.Add(lane);
                }
            }

            HashSet<long> keptSegmentIds = null;
            HashSet<ulong> keptOsmWayIds = null;
            HashSet<string> keptLaneIds = null;

            // Pass 0: Main arterials & multi-lane roads; Pass 1 fallback: include Tertiary if < 20 lanes kept
            for (int pass = 0; pass < 2; pass++)
            {
                bool includeTertiary = pass == 1;
                keptSegmentIds = new HashSet<long>();
                keptOsmWayIds = new HashSet<ulong>();
                keptLaneIds = new HashSet<string>(StringComparer.Ordinal);

                if (source.Segments != null)
                {
                    for (int i = 0; i < source.Segments.Count; i++)
                    {
                        var seg = source.Segments[i];
                        if (seg == null) continue;

                        if (seg.RoadClass == TrafficRoadClass.Footway ||
                            seg.RoadClass == TrafficRoadClass.Pedestrian ||
                            seg.RoadClass == TrafficRoadClass.Cycleway)
                        {
                            continue;
                        }

                        bool isMajorArterial =
                            seg.RoadClass == TrafficRoadClass.Motorway ||
                            seg.RoadClass == TrafficRoadClass.Trunk ||
                            seg.RoadClass == TrafficRoadClass.Primary ||
                            seg.RoadClass == TrafficRoadClass.Secondary ||
                            seg.ForwardLaneCount >= 2 ||
                            seg.BackwardLaneCount >= 2 ||
                            (includeTertiary && seg.RoadClass == TrafficRoadClass.Tertiary);

                        if (!isMajorArterial) continue;

                        if (!lanesBySegment.TryGetValue(seg.SegmentId, out var segLanes) || segLanes.Count == 0)
                            continue;

                        bool withinRadius = false;
                        for (int k = 0; k < segLanes.Count; k++)
                        {
                            var l = segLanes[k];
                            Vector3 mid = (l.EntryPosition + l.ExitPosition) * 0.5f;
                            if (mid.x * mid.x + mid.z * mid.z <= maxRSq)
                            {
                                withinRadius = true;
                                break;
                            }
                        }

                        if (!withinRadius) continue;

                        keptSegmentIds.Add(seg.SegmentId);
                        if (seg.OsmWayId != 0UL) keptOsmWayIds.Add(seg.OsmWayId);
                        for (int k = 0; k < segLanes.Count; k++)
                        {
                            if (!string.IsNullOrEmpty(segLanes[k].LaneId))
                            {
                                keptLaneIds.Add(segLanes[k].LaneId);
                            }
                        }
                    }
                }

                if (keptLaneIds.Count >= 20)
                {
                    break;
                }
            }

            // If still empty (degenerate tiny synthetic map), return original descriptor intact
            if (keptLaneIds == null || keptLaneIds.Count == 0)
            {
                return source;
            }

            var filtered = new TrafficMapDescriptor
            {
                Metadata = new TrafficMapMetadata
                {
                    OriginLatitude = source.Metadata != null ? source.Metadata.OriginLatitude : 0.0,
                    OriginLongitude = source.Metadata != null ? source.Metadata.OriginLongitude : 0.0,
                    OriginElevation = source.Metadata != null ? source.Metadata.OriginElevation : 0.0,
                    RadiusMeters = focusRadiusMeters,
                    ScaleCorrection = source.Metadata != null ? source.Metadata.ScaleCorrection : 1.0f,
                    BoundingBoxLocal = source.Metadata != null ? source.Metadata.BoundingBoxLocal : default(Bounds)
                },
                Segments = new List<TrafficSegmentDescriptor>(keptSegmentIds.Count),
                Lanes = new List<TrafficLaneDescriptor>(keptLaneIds.Count),
                Junctions = new List<TrafficJunctionDescriptor>(),
                Restrictions = new List<TrafficTurnRestrictionDescriptor>()
            };

            if (source.Segments != null)
            {
                for (int i = 0; i < source.Segments.Count; i++)
                {
                    var seg = source.Segments[i];
                    if (seg != null && keptSegmentIds.Contains(seg.SegmentId))
                    {
                        filtered.Segments.Add(seg);
                    }
                }
            }

            if (source.Lanes != null)
            {
                for (int i = 0; i < source.Lanes.Count; i++)
                {
                    var lane = source.Lanes[i];
                    if (lane == null || !keptLaneIds.Contains(lane.LaneId)) continue;

                    var keptSuccs = new List<string>();
                    if (lane.SuccessorLaneIds != null)
                    {
                        for (int s = 0; s < lane.SuccessorLaneIds.Count; s++)
                        {
                            string id = lane.SuccessorLaneIds[s];
                            if (keptLaneIds.Contains(id)) keptSuccs.Add(id);
                        }
                    }

                    var keptPreds = new List<string>();
                    if (lane.PredecessorLaneIds != null)
                    {
                        for (int p = 0; p < lane.PredecessorLaneIds.Count; p++)
                        {
                            string id = lane.PredecessorLaneIds[p];
                            if (keptLaneIds.Contains(id)) keptPreds.Add(id);
                        }
                    }

                    filtered.Lanes.Add(new TrafficLaneDescriptor
                    {
                        LaneId = lane.LaneId,
                        ParentSegmentId = lane.ParentSegmentId,
                        OsmWayId = lane.OsmWayId,
                        RelativeLaneIndex = lane.RelativeLaneIndex,
                        TravelDirection = lane.TravelDirection,
                        Width = lane.Width,
                        SpeedLimitMps = lane.SpeedLimitMps,
                        AllowedTurnMask = lane.AllowedTurnMask,
                        CenterlinePoints = lane.CenterlinePoints != null ? new List<Vector3>(lane.CenterlinePoints) : new List<Vector3>(),
                        EntryPosition = lane.EntryPosition,
                        ExitPosition = lane.ExitPosition,
                        EntryForward = lane.EntryForward,
                        ExitForward = lane.ExitForward,
                        IsBoundaryEntry = keptPreds.Count == 0 && keptSuccs.Count > 0,
                        IsBoundaryExit = keptSuccs.Count == 0 && keptPreds.Count > 0,
                        IsRoundabout = lane.IsRoundabout,
                        Layer = lane.Layer,
                        IsMinorService = lane.IsMinorService,
                        SuccessorLaneIds = keptSuccs,
                        PredecessorLaneIds = keptPreds
                    });
                }
            }

            var keptJunctionIds = new HashSet<ulong>();
            if (source.Junctions != null)
            {
                for (int j = 0; j < source.Junctions.Count; j++)
                {
                    var junc = source.Junctions[j];
                    if (junc == null) continue;

                    var keptInc = new List<string>();
                    if (junc.IncomingLaneIds != null)
                    {
                        for (int k = 0; k < junc.IncomingLaneIds.Count; k++)
                        {
                            string id = junc.IncomingLaneIds[k];
                            if (keptLaneIds.Contains(id)) keptInc.Add(id);
                        }
                    }

                    var keptOut = new List<string>();
                    if (junc.OutgoingLaneIds != null)
                    {
                        for (int k = 0; k < junc.OutgoingLaneIds.Count; k++)
                        {
                            string id = junc.OutgoingLaneIds[k];
                            if (keptLaneIds.Contains(id)) keptOut.Add(id);
                        }
                    }

                    var keptConns = new List<TrafficTurnConnectionDescriptor>();
                    if (junc.TurnConnections != null)
                    {
                        for (int c = 0; c < junc.TurnConnections.Count; c++)
                        {
                            var conn = junc.TurnConnections[c];
                            if (conn != null && keptLaneIds.Contains(conn.FromLaneId) && keptLaneIds.Contains(conn.ToLaneId))
                            {
                                keptConns.Add(conn);
                            }
                        }
                    }

                    if (keptInc.Count == 0 && keptOut.Count == 0 && keptConns.Count == 0)
                        continue;

                    keptJunctionIds.Add(junc.JunctionId);
                    filtered.Junctions.Add(new TrafficJunctionDescriptor
                    {
                        JunctionId = junc.JunctionId,
                        OsmNodeId = junc.OsmNodeId,
                        Position = junc.Position,
                        Layer = junc.Layer,
                        ControlKind = junc.ControlKind,
                        SignalCycleTime = junc.SignalCycleTime,
                        IncomingLaneIds = keptInc,
                        OutgoingLaneIds = keptOut,
                        TurnConnections = keptConns
                    });
                }
            }

            if (source.Restrictions != null)
            {
                for (int r = 0; r < source.Restrictions.Count; r++)
                {
                    var rest = source.Restrictions[r];
                    if (rest == null) continue;

                    bool segMatch = (rest.FromSegmentId == 0L || keptSegmentIds.Contains(rest.FromSegmentId)) &&
                                    (rest.ToSegmentId == 0L || keptSegmentIds.Contains(rest.ToSegmentId));
                    bool osmMatch = (rest.FromOsmWayId == 0UL || keptOsmWayIds.Contains(rest.FromOsmWayId)) &&
                                    (rest.ToOsmWayId == 0UL || keptOsmWayIds.Contains(rest.ToOsmWayId));
                    bool viaMatch = rest.ViaJunctionId == 0UL || keptJunctionIds.Contains(rest.ViaJunctionId);

                    if (segMatch && osmMatch && viaMatch)
                    {
                        filtered.Restrictions.Add(rest);
                    }
                }
            }

            filtered.BuildIndexes();
            return filtered;
        }

        private static void PositionBoulevardShotCamera(
            Transform camTransform,
            int tick,
            int totalTicks,
            Vector3 boulevardCenter,
            Vector3 boulevardForward,
            Vector3 focusJuncPos,
            int focusStreetLane,
            TrafficGraphData graph)
        {
            int shotLen = totalTicks / 3; // 180 ticks = 6s per shot
            Vector3 blvdFwd = new Vector3(boulevardForward.x, 0f, boulevardForward.z);
            blvdFwd = blvdFwd.sqrMagnitude >= 0.01f ? blvdFwd.normalized : Vector3.forward;
            Vector3 blvdRight = new Vector3(blvdFwd.z, 0f, -blvdFwd.x);

            if (tick < shotLen)
            {
                // Shot 1 (0-179): Wide aerial view showing the entire R=100m scene edges (vehicles entering & exiting outer boundaries)
                float t = tick / (float)Math.Max(1, shotLen - 1);
                float sweepAngle = Mathf.Lerp(-22f, 22f, t) * Mathf.Deg2Rad;
                Vector3 backDir = (-blvdFwd * Mathf.Cos(sweepAngle) + blvdRight * Mathf.Sin(sweepAngle)).normalized;
                Vector3 anchor = boulevardCenter;
                Vector3 pos = anchor + backDir * 95f + new Vector3(0f, 82f, 0f);
                Vector3 lookTarget = anchor + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else if (tick < shotLen * 2)
            {
                // Shot 2 (180-359): Angled close-up (height=24m, dist=34m) on busiest arterial junction along boulevard axis
                float t = (tick - shotLen) / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(-26f, 26f, t) * Mathf.Deg2Rad;
                Vector3 approachDir = (-blvdFwd * Mathf.Cos(angle) + blvdRight * Mathf.Sin(angle)).normalized;
                Vector3 pos = focusJuncPos + approachDir * 34f + new Vector3(0f, 24f, 0f);
                Vector3 lookTarget = focusJuncPos + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else
            {
                // Shot 3 (360-539): Low street-level tracking glide (height=13.5m) centered over 4-5 lane boulevard looking 28m ahead
                float t = (tick - shotLen * 2) / (float)Math.Max(1, totalTicks - shotLen * 2 - 1);
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    LaneData lane = graph.Lanes[focusStreetLane];
                    float camDist = Mathf.Lerp(lane.Length * 0.12f, lane.Length * 0.65f, t);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints,
                        graph.LaneCenterlineCumDist,
                        lane.CenterlineStart,
                        lane.CenterlineCount,
                        camDist,
                        lane.EntryPosition,
                        lane.EntryForward,
                        out float3 camCenter,
                        out float3 camFwd);

                    Vector3 fwd = new Vector3(camFwd.x, 0f, camFwd.z);
                    fwd = fwd.sqrMagnitude >= 0.01f ? fwd.normalized : blvdFwd;

                    Vector3 pos = (Vector3)camCenter + new Vector3(0f, 13.5f, 0f);
                    Vector3 lookTarget = (Vector3)camCenter + fwd * 28f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
                else
                {
                    Vector3 pos = boulevardCenter - blvdFwd * 24f + new Vector3(0f, 13.5f, 0f);
                    Vector3 lookTarget = boulevardCenter + blvdFwd * 16f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
            }
        }

        private static void PositionShotCamera(
            Transform camTransform,
            int tick,
            int totalTicks,
            Vector3 overviewCenter,
            float overviewRadius,
            Vector3 focusJuncPos,
            int focusStreetLane,
            TrafficGraphData graph)
        {
            int shotLen = totalTicks / 3; // 180 ticks = 6s per shot

            if (tick < shotLen)
            {
                // Shot 1 (0-179): Elevated orbit overview around road network center
                float t = tick / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(-30f, 30f, t) * Mathf.Deg2Rad;
                float clampedR = Mathf.Clamp(overviewRadius, 80f, 220f);
                float orbitDist = clampedR * 0.72f;
                float height = Mathf.Clamp(clampedR * 0.48f, 65f, 115f);
                Vector3 pos = overviewCenter + new Vector3(
                    Mathf.Sin(angle) * orbitDist,
                    height,
                    -Mathf.Cos(angle) * orbitDist);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((overviewCenter - pos).normalized, Vector3.up);
            }
            else if (tick < shotLen * 2)
            {
                // Shot 2 (180-359): Angled close-up orbiting slightly around busiest signaled junction (~38m dist, ~22m height)
                float t = (tick - shotLen) / (float)Math.Max(1, shotLen - 1);
                float angle = Mathf.Lerp(20f, 68f, t) * Mathf.Deg2Rad;
                Vector3 pos = focusJuncPos + new Vector3(
                    Mathf.Sin(angle) * 38f,
                    22f,
                    -Mathf.Cos(angle) * 38f);
                Vector3 lookTarget = focusJuncPos + new Vector3(0f, 1.5f, 0f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
            }
            else
            {
                // Shot 3 (360-539): Elevated road-centered tracking glide along busiest wide boulevard (~14.5m height)
                float t = (tick - shotLen * 2) / (float)Math.Max(1, totalTicks - shotLen * 2 - 1);
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    LaneData lane = graph.Lanes[focusStreetLane];
                    float camDist = Mathf.Lerp(lane.Length * 0.12f, lane.Length * 0.65f, t);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints,
                        graph.LaneCenterlineCumDist,
                        lane.CenterlineStart,
                        lane.CenterlineCount,
                        camDist,
                        lane.EntryPosition,
                        lane.EntryForward,
                        out float3 camCenter,
                        out float3 camFwd);

                    Vector3 fwd = new Vector3(camFwd.x, 0f, camFwd.z);
                    if (fwd.sqrMagnitude < 0.01f)
                    {
                        fwd = Vector3.forward;
                    }
                    else
                    {
                        fwd.Normalize();
                    }

                    Vector3 pos = (Vector3)camCenter + new Vector3(0f, 14.5f, 0f);
                    Vector3 lookTarget = (Vector3)camCenter + fwd * 26f + new Vector3(0f, 1.2f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
                else
                {
                    Vector3 pos = focusJuncPos + new Vector3(-22f, 14.5f, -22f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((focusJuncPos - pos).normalized, Vector3.up);
                }
            }
        }

        private static void ComputeOverviewCenter(RoadNetworkData data, out Vector3 center, out float radius)
        {
            float reqRadius = data.Metadata != null ? data.Metadata.RadiusMeters : 0f;
            if (reqRadius > 1f && data.Lanes != null && data.Lanes.Count > 0)
            {
                float maxR = reqRadius * 1.15f;
                float maxRSq = maxR * maxR;
                Vector3 sum = Vector3.zero;
                int count = 0;

                for (int i = 0; i < data.Lanes.Count; i++)
                {
                    var lane = data.Lanes[i];
                    if (lane == null) continue;
                    Vector3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    if (mid.x * mid.x + mid.z * mid.z <= maxRSq)
                    {
                        sum += mid;
                        count++;
                    }
                }

                center = count > 0 ? new Vector3(sum.x / count, 0f, sum.z / count) : Vector3.zero;
                radius = Mathf.Clamp(reqRadius, 60f, 250f);
                return;
            }

            center = Vector3.zero;
            radius = 120f;
        }

        private static int PickBusiestSignaledJunction(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            // Pass 1: Prefer a true multi-way signaled intersection in the core area
            // (SignalIndex >= 0, PhaseCount >= 2, IncomingLaneCount >= 3) with highest live traffic.
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                JunctionData jd = graph.Junctions[j];
                if (jd.SignalIndex < 0 || jd.PhaseCount < 2 || jd.IncomingLaneCount < 3) continue;
                float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                if (dSq > coreRSq) continue;

                float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = j;
                }
            }

            // Pass 2: Any multi-way signaled intersection anywhere on the map if none in core
            if (best < 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    if (jd.SignalIndex < 0 || jd.PhaseCount < 2 || jd.IncomingLaneCount < 3) continue;
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;

                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            // Pass 3: Any signaled junction in core
            if (best < 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    if (jd.SignalIndex < 0) continue;
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                    if (dSq > coreRSq) continue;

                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            // Pass 4: Fallback to busiest multi-lane junction of any type by live vehicle count
            if (best < 0 && graph.Junctions.Length > 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    JunctionData jd = graph.Junctions[j];
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                    float score = ScoreSignaledJunction(graph, state, j, jd, dSq);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }

            return best;
        }

        private static float ScoreSignaledJunction(
            TrafficGraphData graph,
            TrafficSimulationState state,
            int junctionIndex,
            in JunctionData jd,
            float distSqFromOrigin)
        {
            int incomingVeh = 0;
            int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
            for (int k = jd.IncomingLaneStart; k < incEnd; k++)
            {
                incomingVeh += state.LaneVehicleCount[graph.JunctionIncomingLanes[k]];
            }

            int traversingVeh = (junctionIndex >= 0 && junctionIndex < state.JunctionVehicleCount.Length)
                ? state.JunctionVehicleCount[junctionIndex]
                : 0;

            return (incomingVeh + traversingVeh * 2) * 12f
                + jd.PhaseCount * 12f
                + jd.IncomingLaneCount * 4f
                + jd.TransitionCount * 1.5f
                - Mathf.Sqrt(distSqFromOrigin) * 0.02f;
        }

        private static int PickBusyMultiLaneInCore(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            for (int pass = 0; pass < 2 && best < 0; pass++)
            {
                float minLen = pass == 0 ? 35f : 15f;
                for (int l = 0; l < graph.Lanes.Length; l++)
                {
                    LaneData lane = graph.Lanes[l];
                    if (lane.AllowedVehicleMask == 0) continue;
                    if (pass == 0 && (lane.Layer != 0 || (lane.Flags & (byte)LaneFlags.MinorService) != 0)) continue;
                    if (lane.Length < minLen) continue;

                    float3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    float dSq = mid.x * mid.x + mid.z * mid.z;
                    if (pass == 0 && dSq > coreRSq) continue;

                    int parallelLanes = 1;
                    int corridorVehicles = state.LaneVehicleCount[l];

                    int leftIdx = lane.AdjacentLeftLaneIndex;
                    int guard = 0;
                    while (leftIdx >= 0 && leftIdx < graph.Lanes.Length && guard < 8)
                    {
                        parallelLanes++;
                        corridorVehicles += state.LaneVehicleCount[leftIdx];
                        leftIdx = graph.Lanes[leftIdx].AdjacentLeftLaneIndex;
                        guard++;
                    }

                    int rightIdx = lane.AdjacentRightLaneIndex;
                    guard = 0;
                    while (rightIdx >= 0 && rightIdx < graph.Lanes.Length && guard < 8)
                    {
                        parallelLanes++;
                        corridorVehicles += state.LaneVehicleCount[rightIdx];
                        rightIdx = graph.Lanes[rightIdx].AdjacentRightLaneIndex;
                        guard++;
                    }

                    bool isMiddleWideLane = lane.AdjacentLeftLaneIndex >= 0 && lane.AdjacentRightLaneIndex >= 0;
                    float widthBonus = isMiddleWideLane
                        ? 140f
                        : (parallelLanes >= 3 ? 90f : (parallelLanes == 2 ? 30f : 0f));

                    float score = widthBonus
                        + corridorVehicles * 12f
                        + Mathf.Min(lane.Length, 140f) * 0.35f
                        - Mathf.Sqrt(dSq) * 0.02f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = l;
                    }
                }
            }

            return best;
        }

        private static void AppendAssHeader(StringBuilder sb, int width, int height)
        {
            sb.AppendLine("[Script Info]");
            sb.AppendLine("Title: Traffic Framework + BrainFramework Live Demo HUD");
            sb.AppendLine("ScriptType: v4.00+");
            sb.AppendLine($"PlayResX: {width}");
            sb.AppendLine($"PlayResY: {height}");
            sb.AppendLine("WrapStyle: 2");
            sb.AppendLine("ScaledBorderAndShadow: yes");
            sb.AppendLine();
            sb.AppendLine("[V4+ Styles]");
            sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
            sb.AppendLine("Style: HUD,Consolas,18,&H00F8FAFC,&H0000FFFF,&H4818100C,&H4818100C,0,0,0,0,100,100,0,0,3,8,0,7,18,18,14,1");
            sb.AppendLine();
            sb.AppendLine("[Events]");
            sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        }

        private static void AppendAssHudDialogue(
            StringBuilder sb,
            double startSec,
            double endSec,
            int tick,
            int totalTicks,
            int activeVehicles,
            int targetVehicles,
            float meanSpeedKmh,
            BrainDecisionTelemetry telemetry,
            bool boulevardFocus,
            bool medianShot)
        {
            int shotLen = totalTicks / 3;
            string shotLabel;
            if (tick < shotLen)
            {
                shotLabel = boulevardFocus ? "Shot 1/3: Boulevard Overview" : "Shot 1/3: City Overview";
            }
            else if (tick < shotLen * 2)
            {
                shotLabel = medianShot ? "Shot 2/3: Boulevard Side View" :
                    boulevardFocus ? "Shot 2/3: Major Arterial Junction" : "Shot 2/3: Signaled Junction";
            }
            else
            {
                shotLabel = boulevardFocus ? "Shot 3/3: Rush Hour Multi-Lane" : "Shot 3/3: Multi-Lane Corridor";
            }

            long agg = telemetry.GetBrainSelectionCount(AggressiveCruiseBrain.DefaultBrainId);
            long norm = telemetry.GetBrainSelectionCount(NormalIdmBrain.DefaultBrainId);
            long caut = telemetry.GetBrainSelectionCount(CautiousCruiseBrain.DefaultBrainId);
            long keep = telemetry.GetBrainSelectionCount(KeepLaneBrain.DefaultBrainId);
            long ovt = telemetry.GetBrainSelectionCount(CongestionOvertakeBrain.DefaultBrainId);
            long flw = telemetry.GetBrainSelectionCount(FollowPlannedRouteBrain.DefaultBrainId);
            long lowC = telemetry.GetBrainSelectionCount(LeastCongestedTurnBrain.DefaultBrainId);

            string startStr = FormatAssTime(startSec);
            string endStr = FormatAssTime(endSec);

            string text = string.Format(
                CultureInfo.InvariantCulture,
                "{{\\an7}}{{\\b1\\c&H00F8BD38&}}TRAFFIC FRAMEWORK + BRAIN DEMO{{\\b0\\c&H00F8FAFC&}}  |  {0}  |  t={1:F1}s\\N" +
                "Active: {2}/{3}  |  Mean Speed: {4:F1} km/h  |  Brain Steps: {5}  |  Errors: {6}\\N" +
                "Long: Agg {7} / Norm {8} / Caut {9}  |  Lat: Keep {10} / Ovt {11}  |  Rte: Flw {12} / LowC {13}\\N" +
                "Legend: {{\\c&H00FFD11F&}}Cyan=Aggressive{{\\c&H00F8FAFC&}} | {{\\c&H005CE033&}}Green=Normal{{\\c&H00F8FAFC&}} | {{\\c&H001F5CFF&}}Orange=Cautious{{\\c&H00F8FAFC&}} | {{\\c&H0033E0FF&}}Gold=Overtake",
                shotLabel,
                startSec,
                activeVehicles,
                targetVehicles,
                meanSpeedKmh,
                telemetry.TotalSteps,
                telemetry.TotalErrors,
                agg,
                norm,
                caut,
                keep,
                ovt,
                flw,
                lowC);

            sb.Append("Dialogue: 0,")
              .Append(startStr)
              .Append(',')
              .Append(endStr)
              .Append(",HUD,,0,0,0,,")
              .AppendLine(text);
        }

        private static string FormatAssTime(double seconds)
        {
            if (seconds < 0.0) seconds = 0.0;
            int totalCs = (int)Math.Round(seconds * 100.0);
            int cs = totalCs % 100;
            int totalSec = totalCs / 100;
            int sec = totalSec % 60;
            int min = (totalSec / 60) % 60;
            int hr = totalSec / 3600;
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}.{3:D2}", hr, min, sec, cs);
        }

        private static void CopyPreviewIfExists(string sourcePath, string destPath)
        {
            if (File.Exists(sourcePath))
            {
                File.Copy(sourcePath, destPath, overwrite: true);
            }
        }

        private static List<NamedCount> ConvertSortedNamedCounts(IReadOnlyDictionary<string, long> source)
        {
            var list = new List<NamedCount>(source != null ? source.Count : 0);
            if (source == null) return list;

            foreach (KeyValuePair<string, long> kv in source)
            {
                list.Add(new NamedCount { Name = kv.Key, Count = kv.Value });
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return list;
        }
    }
}
