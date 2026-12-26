using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor.Recording;
using Project.Import.Osm;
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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Captures an offscreen 720p@30fps flythrough demo of Phase 3 World Streaming:
    /// shows live 128m chunks streaming in at LOD1 proxy, promoting to LOD0 full Hanoi detail,
    /// demoting/evicting behind the camera, and migrating live Burst traffic across epoch swaps.
    /// Outputs raw RGB24 frames + ASS HUD telemetry in TestResults/Recordings/WorldStreamingDemo/.
    /// </summary>
    public static class WorldStreamingDemoRecorder
    {
        private const int Width = 1280;
        private const int Height = 720;
        private const int Fps = 30;
        private const int TotalFrames = 480; // 16 seconds @ 30fps

        [MenuItem("CityDigitalTwin/Diagnostics/Record World Streaming Demo Video")]
        public static void RecordFromMenu()
        {
            RecordBatchMode();
        }

        public static void RecordBatchMode()
        {
            var layout = new RecordingOutputLayout("WorldStreamingDemo", "frames");
            layout.ResetFrames();
            string outDir = layout.OutputDirectory;
            string rawPath = Path.Combine(outDir, "frames.rgb24");
            string assPath = Path.Combine(outDir, "hud.ass");

            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            if (!File.Exists(osmPath))
            {
                Debug.LogError($"[WorldStreamingDemoRecorder] Missing fixture: {osmPath}");
                return;
            }

            // Build clean lighting scene
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SetupLighting();

            HanoiMaterialCatalog catalog = LoadHanoiCatalog();
            ChunkMaterialProviders providers = catalog != null
                ? new ChunkMaterialProviders
                {
                    Roads = catalog,
                    Buildings = catalog,
                    BuildingVariants = catalog,
                    BuildingVariantMeshes = catalog,
                    Environment = catalog,
                    IsPersistentAsset = EditorUtility.IsPersistent
                }
                : new ChunkMaterialProviders { IsPersistentAsset = EditorUtility.IsPersistent };

            RoadNetworkData network = new OsmToRoadNetworkParser().ParseFile(osmPath);
            var grid = new WorldChunkGrid(128f);
            var dataSource = new RoadNetworkPartitionSource(network, grid);

            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = 135f,
                Lod1RadiusMeters = 285f,
                HysteresisMarginMeters = 22f,
                PrefetchLookaheadSeconds = 2.0f,
                PrefetchMinSpeedMps = 4.0f,
                PrefetchPriorityBonus = 150f,
                SimEnterRadiusMeters = 175f,
                SimExitRadiusMeters = 220f
            };
            var budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 6.0f,
                MaxConcurrentWorkerBuilds = 2,
                MaxResidentChunks = 32,
                MaxResidentMeshBytes = 256L * 1024L * 1024L,
                MaxDisposalsPerFrame = 4
            };

            var worldRoot = new GameObject("WorldStreamingDemoRoot");
            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer vehicleRenderer = null;

            var assLines = new StringBuilder(32768);
            WriteAssHeader(assLines);

            try
            {
                // Initialize Burst traffic engine on the full network initially, then let residency swap epochs live
                var initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(network);
                var trafficConfig = TrafficConfig.Default;
                trafficConfig.RandomSeed = 12345u;
                engine = new TrafficSimulationEngine(initialDesc, targetVehicleCount: 160, globalMaxSpeedMps: 13.9f, trafficConfig);
                vehicleRenderer = new TrafficVisualRenderer();

                var simResidency = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: 18,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                using (var controller = new WorldStreamingController(dataSource, worldRoot.transform, policy, budget, providers, generateColliders: false))
                using (var capture = new OffscreenFrameCaptureSession(null, "WorldStreamingDemoCamera", Width, Height, samples: 4))
                using (var rawStream = new FileStream(rawPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    Camera cam = capture.Camera;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0.46f, 0.56f, 0.67f, 1f);
                    cam.nearClipPlane = 0.5f;
                    cam.farClipPlane = 1800f;
                    cam.fieldOfView = 50f;

                    float dt = 1f / Fps;
                    Vector3 prevAnchor = EvaluateAnchorPos(0f);

                    // Warm-up initial anchor so frame 0 has first chunks ready
                    for (int w = 0; w < 18; w++)
                    {
                        controller.Tick(new StreamingAnchorState(prevAnchor, Vector3.zero, Vector3.forward));
                        Thread.Sleep(6);
                    }

                    for (int f = 0; f < TotalFrames; f++)
                    {
                        float t = f / (float)(TotalFrames - 1);
                        Vector3 anchorPos = EvaluateAnchorPos(t);
                        Vector3 vel = f > 0 ? (anchorPos - prevAnchor) / dt : Vector3.zero;
                        prevAnchor = anchorPos;

                        // Position camera slightly behind & above the streaming anchor looking ahead along the corridor
                        Vector3 lookTarget = anchorPos + new Vector3(38f, 0f, 38f);
                        Vector3 camPos = anchorPos + new Vector3(-92f, 108f, -112f);
                        cam.transform.position = camPos;
                        cam.transform.LookAt(lookTarget, Vector3.up);

                        var anchorState = new StreamingAnchorState(anchorPos, vel, (lookTarget - anchorPos).normalized);

                        // Give background worker threads a tiny slice so streaming looks smooth in offline batchmode
                        controller.Tick(anchorState);
                        if (controller.Telemetry.InFlightWorkerCount > 0)
                        {
                            Thread.Sleep(4);
                            controller.Tick(anchorState);
                        }

                        // Step Burst traffic & evaluate step-boundary epoch swap
                        engine.Step(dt);
                        simResidency.TickAtStepBoundary(anchorState, grid, in policy, controller.Topology, engine);

                        // Queue GPU-instanced vehicles + signal beacons for this frame
                        vehicleRenderer.Render(engine, true);

                        // Render & write raw RGB24 frame
                        capture.Capture(pngPath: null, rawRgb24: rawStream);

                        // Append ASS telemetry line for this frame
                        var tel = controller.Telemetry;
                        string phaseLabel = t < 0.30f
                            ? "SW Approach (LOD1 -> LOD0 Promote)"
                            : (t < 0.72f ? "Arterial Cruise (Live Epoch Swap)" : "NE Exit & Eviction");
                        string hudText = string.Format(
                            CultureInfo.InvariantCulture,
                            "Phase 3 World Streaming  |  {0}\\NAnchor ({1:F0}m, {2:F0}m)  |  Chunks: LOD0={3}  LOD1={4}  |  Loads={5}  Evicts={6}\\NSim Epoch #{7}  |  Vehicles={8}  |  Upload={9:F2} ms  |  EstMem={10:F1} MB",
                            phaseLabel,
                            anchorPos.x, anchorPos.z,
                            tel.ResidentLod0Count, tel.ResidentLod1Count,
                            tel.TotalLoadsCompleted, tel.TotalEvictionsCompleted,
                            simResidency.CurrentEpochNumber,
                            engine.ActiveVehicleCount,
                            tel.LastFrameUploadMs,
                            tel.EstimatedResidentBytes / (1024f * 1024f));

                        AppendAssDialogue(assLines, f, Fps, hudText);
                    }
                }

                File.WriteAllText(assPath, assLines.ToString(), new UTF8Encoding(false));
                Debug.Log($"[WorldStreamingDemoRecorder] Captured {TotalFrames} frames ({Width}x{Height}@{Fps}fps) to {rawPath} and {assPath}");
            }
            finally
            {
                vehicleRenderer?.Dispose();
                engine?.Dispose();
                if (worldRoot != null) UnityEngine.Object.DestroyImmediate(worldRoot);
            }
        }

        private static Vector3 EvaluateAnchorPos(float t)
        {
            // Smooth S-curve flythrough from SW (-220, -220) across Nguyen Trai center (0, 0) to NE (+250, +250)
            // then sweeping out to (+340, +340) so trailing chunks demote & evict cleanly.
            float x = Mathf.Lerp(-220f, 330f, t);
            float z = Mathf.Lerp(-210f, 320f, t) + Mathf.Sin(t * Mathf.PI * 2f) * 35f;
            return new Vector3(x, 0f, z);
        }

        private static void SetupLighting()
        {
            var sunGo = new GameObject("DemoSunLight");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.96f, 0.89f, 1f);
            sun.intensity = 1.25f;
            sun.shadows = LightShadows.Soft;
            sunGo.transform.rotation = Quaternion.Euler(48f, -35f, 0f);

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.64f, 0.76f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.48f, 0.50f, 1f);
            RenderSettings.ambientGroundColor = new Color(0.28f, 0.27f, 0.25f, 1f);
        }

        private static HanoiMaterialCatalog LoadHanoiCatalog()
        {
            string[] guids = AssetDatabase.FindAssets("t:HanoiMaterialCatalog");
            if (guids != null && guids.Length > 0)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                return AssetDatabase.LoadAssetAtPath<HanoiMaterialCatalog>(path);
            }
            return null;
        }

        private static void WriteAssHeader(StringBuilder sb)
        {
            sb.AppendLine("[Script Info]");
            sb.AppendLine("ScriptType: v4.00+");
            sb.AppendLine($"PlayResX: {Width}");
            sb.AppendLine($"PlayResY: {Height}");
            sb.AppendLine("ScaledBorderAndShadow: yes");
            sb.AppendLine();
            sb.AppendLine("[V4+ Styles]");
            sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
            sb.AppendLine("Style: HUD,Consolas,20,&H00FFFFFF,&H000000FF,&H00101010,&HB0000000,1,0,0,0,100,100,0,0,3,8,0,7,20,20,18,1");
            sb.AppendLine();
            sb.AppendLine("[Events]");
            sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        }

        private static void AppendAssDialogue(StringBuilder sb, int frameIndex, int fps, string text)
        {
            string start = FormatAssTime(frameIndex / (double)fps);
            string end = FormatAssTime((frameIndex + 1) / (double)fps);
            sb.Append("Dialogue: 0,").Append(start).Append(',').Append(end).Append(",HUD,,0,0,0,,").AppendLine(text);
        }

        private static string FormatAssTime(double seconds)
        {
            int totalCs = (int)Math.Round(seconds * 100.0);
            int cs = totalCs % 100;
            int totalSec = totalCs / 100;
            int sec = totalSec % 60;
            int min = (totalSec / 60) % 60;
            int hrs = totalSec / 3600;
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}.{3:00}", hrs, min, sec, cs);
        }
    }
}
