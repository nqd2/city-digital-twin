using System;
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
    /// Captures an offscreen 720p@30fps flythrough demo of Phase 3 World Streaming over the full
    /// dense Hanoi Nguyen Trai dataset (NguyenTrai400mRoadNetwork.asset):
    /// continuous horizon backdrop (no checkerboard gaps), clear LOD1 proxy -> LOD0 Hanoi building
    /// promotion ahead of camera, debounced traffic epoch swaps, and zero empty-sky tail.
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

            RoadNetworkData network = LoadDenseDemoNetwork();
            if (network == null)
            {
                Debug.LogError("[WorldStreamingDemoRecorder] Could not load RoadNetworkData.");
                return;
            }

            Debug.Log($"[WorldStreamingDemoRecorder] Loaded dataset: {network.Segments.Count} segments, " +
                      $"{network.Buildings.Count} buildings, {network.Junctions.Count} junctions.");

            // Compute populated data center & span so camera stays strictly over urban fabric
            Bounds dataBounds = ComputeDataBounds(network);
            Vector3 center = new Vector3(dataBounds.center.x, 0f, dataBounds.center.z);
            float halfSpan = Mathf.Clamp(Mathf.Min(dataBounds.extents.x, dataBounds.extents.z) * 0.72f, 110f, 220f);

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SetupLighting();
            CreateHorizonBackdrop(center);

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

            var grid = new WorldChunkGrid(128f);
            var dataSource = new RoadNetworkPartitionSource(network, grid);

            // Inner LOD0 ring (~120m) shows full Hanoi hybrid buildings + markings + sidewalks;
            // wide LOD1 ring (~380m) keeps mid-field populated with batched proxy buildings & coarse roads.
            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = 120f,
                Lod1RadiusMeters = 380f,
                HysteresisMarginMeters = 28f,
                PrefetchLookaheadSeconds = 1.8f,
                PrefetchMinSpeedMps = 4.0f,
                PrefetchPriorityBonus = 140f,
                SimEnterRadiusMeters = 210f,
                SimExitRadiusMeters = 265f
            };
            var budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 6.0f,
                MaxConcurrentWorkerBuilds = 2,
                MaxResidentChunks = 48,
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
                var initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(network);
                var trafficConfig = TrafficConfig.Default;
                trafficConfig.RandomSeed = 12345u;
                engine = new TrafficSimulationEngine(initialDesc, targetVehicleCount: 160, globalMaxSpeedMps: 13.9f, trafficConfig);
                vehicleRenderer = new TrafficVisualRenderer();

                // Debounce epoch swaps to >= 75 ticks (2.5s) so vehicles flow smoothly without thrashing
                var simResidency = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: 75,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                using (var controller = new WorldStreamingController(dataSource, worldRoot.transform, policy, budget, providers, generateColliders: false))
                using (var capture = new OffscreenFrameCaptureSession(null, "WorldStreamingDemoCamera", Width, Height, samples: 4))
                using (var rawStream = new FileStream(rawPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    Camera cam = capture.Camera;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0.55f, 0.66f, 0.78f, 1f);
                    cam.nearClipPlane = 0.5f;
                    cam.farClipPlane = 2000f;
                    cam.fieldOfView = 48f;

                    float dt = 1f / Fps;
                    EvaluateCameraRig(0f, center, halfSpan, out Vector3 prevAnchor, out _, out _);

                    // Warm-up initial anchor so frame 0 opens on a rich populated scene (LOD0 near + LOD1 far)
                    for (int w = 0; w < 40; w++)
                    {
                        controller.Tick(new StreamingAnchorState(prevAnchor, Vector3.zero, Vector3.forward));
                        Thread.Sleep(5);
                    }
                    // Pre-step traffic 45 ticks so vehicles are already cruising smoothly at frame 0
                    for (int s = 0; s < 45; s++) engine.Step(dt);

                    for (int f = 0; f < TotalFrames; f++)
                    {
                        float t = f / (float)(TotalFrames - 1);
                        EvaluateCameraRig(t, center, halfSpan, out Vector3 anchorPos, out Vector3 camPos, out Vector3 lookTarget);

                        Vector3 vel = f > 0 ? (anchorPos - prevAnchor) / dt : Vector3.zero;
                        prevAnchor = anchorPos;

                        cam.transform.position = camPos;
                        cam.transform.LookAt(lookTarget, Vector3.up);

                        var anchorState = new StreamingAnchorState(anchorPos, vel, (lookTarget - camPos).normalized);

                        controller.Tick(anchorState);
                        if (controller.Telemetry.InFlightWorkerCount > 0)
                        {
                            Thread.Sleep(3);
                            controller.Tick(anchorState);
                        }

                        engine.Step(dt);
                        simResidency.TickAtStepBoundary(anchorState, grid, in policy, controller.Topology, engine);

                        vehicleRenderer.Render(engine, true);
                        capture.Capture(pngPath: null, rawRgb24: rawStream);

                        var tel = controller.Telemetry;
                        string phaseLabel = t < 0.35f
                            ? "SW Cruise (LOD1 Proxy -> LOD0 Hanoi Detail)"
                            : (t < 0.72f ? "Corridor Flythrough (Live Epoch Swap)" : "High Overview (LOD0 Core + LOD1 Ring)");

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

        private static void EvaluateCameraRig(
            float t,
            Vector3 center,
            float halfSpan,
            out Vector3 anchorPos,
            out Vector3 camPos,
            out Vector3 lookTarget)
        {
            if (t < 0.72f)
            {
                // Smooth diagonal flythrough strictly inside the populated urban bounds
                float u = t / 0.72f;
                float smooth = u * u * (3f - 2f * u);
                float x = Mathf.Lerp(center.x - halfSpan, center.x + halfSpan * 0.85f, smooth);
                float z = Mathf.Lerp(center.z - halfSpan, center.z + halfSpan * 0.85f, smooth) + Mathf.Sin(u * Mathf.PI) * 28f;
                anchorPos = new Vector3(x, 0f, z);
                camPos = anchorPos + new Vector3(-76f, 68f, -86f);
                lookTarget = anchorPos + new Vector3(48f, 4f, 48f);
            }
            else
            {
                // Last 28%: pull up smoothly into an elevated orbit over center to show LOD0 inner + LOD1 outer ring
                float u = (t - 0.72f) / 0.28f;
                float smooth = u * u * (3f - 2f * u);
                Vector3 endAnchor = new Vector3(center.x + halfSpan * 0.85f, 0f, center.z + halfSpan * 0.85f);
                anchorPos = Vector3.Lerp(endAnchor, center, smooth);

                Vector3 startCam = endAnchor + new Vector3(-76f, 68f, -86f);
                Vector3 endCam = center + new Vector3(-130f, 145f, -150f);
                camPos = Vector3.Lerp(startCam, endCam, smooth);

                Vector3 startLook = endAnchor + new Vector3(48f, 4f, 48f);
                lookTarget = Vector3.Lerp(startLook, center, smooth);
            }
        }

        private static RoadNetworkData LoadDenseDemoNetwork()
        {
            string[] candidates =
            {
                "Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset",
                "Assets/Project/Scenes/DemoRoadNetwork.asset",
                "Assets/Project/Scenes/GeneratedRoadNetwork.asset"
            };
            foreach (string path in candidates)
            {
                var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(path);
                if (asset != null && asset.Data != null && asset.Data.Segments.Count > 0)
                {
                    return asset.Data;
                }
            }

            string osmPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestData", "OSM", "nguyen_trai_r200.osm"));
            return File.Exists(osmPath) ? new OsmToRoadNetworkParser().ParseFile(osmPath) : null;
        }

        private static Bounds ComputeDataBounds(RoadNetworkData network)
        {
            bool init = false;
            Bounds b = new Bounds(Vector3.zero, Vector3.one * 200f);
            if (network.Segments != null)
            {
                for (int i = 0; i < network.Segments.Count; i++)
                {
                    var poly = network.Segments[i]?.Polyline;
                    if (poly == null) continue;
                    for (int k = 0; k < poly.Length; k++)
                    {
                        if (!init) { b = new Bounds(poly[k], Vector3.zero); init = true; }
                        else b.Encapsulate(poly[k]);
                    }
                }
            }
            return b;
        }

        private static void CreateHorizonBackdrop(Vector3 center)
        {
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.name = "StreamingHorizonBackdrop";
            plane.transform.position = new Vector3(center.x, -0.58f, center.z);
            plane.transform.localScale = new Vector3(260f, 1f, 260f); // 2600m x 2600m continuous base
            var col = plane.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);

            var mr = plane.GetComponent<MeshRenderer>();
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = new Material(shader)
            {
                name = "HorizonBackdropMat",
                color = new Color(0.28f, 0.31f, 0.27f, 1f)
            };
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.05f);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
        }

        private static void SetupLighting()
        {
            var sunGo = new GameObject("DemoSunLight");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.96f, 0.89f, 1f);
            sun.intensity = 1.3f;
            sun.shadows = LightShadows.Soft;
            sunGo.transform.rotation = Quaternion.Euler(46f, -38f, 0f);

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.58f, 0.67f, 0.78f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.46f, 0.49f, 0.51f, 1f);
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
