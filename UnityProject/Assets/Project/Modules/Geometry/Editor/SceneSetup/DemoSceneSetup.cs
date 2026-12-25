using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.Rendering;
using Project.Visualization.UI;
using Project.Bootstrap;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Programmatically builds and saves TrafficSimulationDemo.unity at
    /// 334 Nguyễn Trãi (ĐH Khoa học Tự nhiên, Hà Nội, R=400m) using:
    ///   - VietnamUrbanRealistic road width calibration (balanced carriageways & sidewalks)
    ///   - Full OSM zoning (Campus, Sports, Parks, Commercial, Residential)
    ///   - Continuous-curve + Service-alley + Interior-block Hanoi building infill
    ///   - Free Esri World Imagery satellite ground aligned to Web Mercator (no API key)
    ///   - Clean-room Burst/Jobs TrafficSimulationManager + MinecraftViewerController + uGUI HUD
    /// </summary>
    public static class DemoSceneSetup
    {
        public const string DemoScenePath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
        public const string DemoNetworkAssetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";

        public const double DefaultDemoLat = 20.996300;
        public const double DefaultDemoLon = 105.808000;
        public const float DefaultDemoRadius = 400.0f;

        [MenuItem("OSM2Unity/Build Demo Scene")]
        public static void BuildDemoScene()
        {
            BuildDemoSceneInternal(isBatchmode: false, renderPreviewScreenshots: false);
        }

        public static void BuildDemoSceneBatchmode()
        {
            BuildDemoSceneInternal(isBatchmode: true, renderPreviewScreenshots: true);
        }

        private static void BuildDemoSceneInternal(bool isBatchmode, bool renderPreviewScreenshots)
        {
            Debug.Log("[DemoSceneSetup] Building TrafficSimulationDemo.unity (Nguyễn Trãi — ĐH KHTN, R=400m)...");

            // 1. Acquire OSM data for 334 Nguyễn Trãi (ĐH KHTN); fall back to offline Hoan Kiem snapshot if offline
            var req = new GeoAreaRequest(
                DefaultDemoLat,
                DefaultDemoLon,
                DefaultDemoRadius,
                includeBuildings: true,
                includeVegetation: true,
                profileId: RoadWidthProfile.ProfileIdVietnamRealistic,
                forceRefresh: false,
                roadWidthScale: 1.0f);

            var parser = new OsmToRoadNetworkParser();
            RoadNetworkData networkData = null;
            string sourceDesc = "Overpass/Cache (334 Nguyễn Trãi, ĐH KHTN)";

            try
            {
                var cache = new LocalOsmCache();
                var client = new OverpassClient(cache) { Source = OsmDataSource.Auto };
                string xml = client.FetchOsmDataAsync(req).GetAwaiter().GetResult();
                networkData = parser.Parse(xml, req);
                sourceDesc = $"Nguyễn Trãi — ĐH KHTN (Source: {client.LastUsedEndpoint})";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[DemoSceneSetup] Live OSM fetch failed ({ex.Message}); falling back to offline Hoan Kiem snapshot.");
            }

            if (networkData == null || networkData.Lanes.Count == 0)
            {
                string fallbackPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../TestData/OSM/hanoi_hoankiem_r200.osm"));
                if (!File.Exists(fallbackPath))
                {
                    fallbackPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../TestData/Synthetic/simple_crossroad.osm"));
                }
                var fallbackReq = new GeoAreaRequest(21.028511, 105.854444, 200f, true, true, RoadWidthProfile.ProfileIdVietnamRealistic);
                networkData = parser.ParseFile(fallbackPath, fallbackReq);
                sourceDesc = $"Offline Fallback ({Path.GetFileName(fallbackPath)})";
            }

            Debug.Log($"[DemoSceneSetup] Parsed {sourceDesc}: {networkData.Segments.Count} segments, {networkData.Lanes.Count} lanes, " +
                      $"{networkData.Buildings.Count} OSM buildings, {networkData.LandAreas.Count} zoning areas.");

            // 2. Save RoadNetworkAsset ScriptableObject on disk
            var existingAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(DemoNetworkAssetPath);
            if (existingAsset != null)
            {
                existingAsset.Data = networkData;
                EditorUtility.SetDirty(existingAsset);
            }
            else
            {
                existingAsset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
                existingAsset.Data = networkData;
                AssetDatabase.CreateAsset(existingAsset, DemoNetworkAssetPath);
            }
            AssetDatabase.SaveAssets();

            // 3. Create new scene + Main Camera first so HanoiLighting enables URP PostProcessing & SMAA on Camera.main
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            var cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 58f;
            cam.nearClipPlane = 0.4f;
            cam.farClipPlane = 6000f;
            camObj.AddComponent<AudioListener>();

            HanoiLighting.Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.HanoiSoftDaylight);

            // 5. Generate full 3D urban scene (Roads + Markings + Balanced Sidewalks + Hanoi Buildings + Smart Infill + z19 Esri Masked Ground + Trees)
            var roadGenerator = new RoadGeometryGenerator
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true,
                GenerateSidewalks = true,
                GenerateBuildings = true,
                AutoFillStreetBuildings = true,
                EnableServiceAlleyInfill = true,
                EnableInteriorBlockInfill = true,
                GenerateWater = true,
                GenerateLandAreas = true,
                GenerateTrees = true,
                GenerateGroundPlane = true,
                GroundImagery = GroundImageryProvider.EsriWorldImagery,
                LightingPreset = HanoiLightingPreset.HanoiSoftDaylight,
                PersistGroundImageryAsset = true,
                BuildingStyle = BuildingStyleMode.HanoiHybrid,
                MeshSpacing = 5.0f
            };
            var roadRoot = roadGenerator.Generate(networkData);
            Debug.Log("[DemoSceneSetup] Generated full 3D urban geometry + Esri satellite ground.");

            // 6. Bake NavMesh on Road Surface
            var navSurface = NavMeshRoadBaker.AddNavMeshSurfaceComponent(roadRoot);
            Debug.Log($"[DemoSceneSetup] NavMeshSurface baked: {navSurface != null}");

            // 7. Attach TrafficSimulationManager, MinecraftViewerController & uGUI HUD
            var simManagerObj = new GameObject("TrafficSimulationManager");
            var simManager = simManagerObj.AddComponent<TrafficSimulationManager>();
            simManager.NetworkAsset = existingAsset;
            simManager.VehicleCount = 200;
            simManager.TargetSpeedMps = 13.9f;
            simManager.AutoStart = true;

            var viewer = camObj.AddComponent<MinecraftViewerController>();
            viewer.TrafficManager = simManager;
            viewer.FrameNetworkData(networkData, ViewerPreset.Overview);

            var hud = simManagerObj.AddComponent<TrafficSimulationHud>();
            hud.Manager = simManager;
            hud.Viewer = viewer;
            hud.StartDrawerExpanded = false;

            // 8. Save Scene & Build Settings
            string sceneDir = Path.GetDirectoryName(DemoScenePath);
            if (!Directory.Exists(sceneDir))
            {
                Directory.CreateDirectory(sceneDir);
            }

            bool saved = EditorSceneManager.SaveScene(scene, DemoScenePath);
            Debug.Log($"[DemoSceneSetup] Scene saved to {DemoScenePath}: {saved}");

            var scenes = EditorBuildSettings.scenes;
            bool alreadyInBuild = false;
            foreach (var s in scenes)
            {
                if (s.path == DemoScenePath)
                {
                    alreadyInBuild = true;
                    break;
                }
            }

            if (!alreadyInBuild)
            {
                var newScenes = new EditorBuildSettingsScene[scenes.Length + 1];
                scenes.CopyTo(newScenes, 0);
                newScenes[scenes.Length] = new EditorBuildSettingsScene(DemoScenePath, true);
                EditorBuildSettings.scenes = newScenes;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (renderPreviewScreenshots)
            {
                RenderPreviewShots(cam, networkData);
            }

            if (!isBatchmode)
            {
                EditorUtility.DisplayDialog("Build Demo Scene",
                    $"Successfully built {DemoScenePath}!\n\n- Source: {sourceDesc}\n- Segments: {networkData.Segments.Count}\n- Lanes: {networkData.Lanes.Count}\n- Zoning Areas: {networkData.LandAreas.Count}\n- Ground: Esri World Imagery (Free)",
                    "OK");
            }
        }

        private static void RenderPreviewShots(Camera cam, RoadNetworkData data)
        {
            if (cam == null || data == null) return;

            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string outDir = Path.Combine(repoRoot, "TestResults", "UrbanRealism");
            Directory.CreateDirectory(outDir);

            // Warm up traffic simulation for 30 ticks so preview shots show live vehicles on Nguyen Trai
            using (var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(data), 200, 13.9f, TrafficConfig.Default, 512, true))
            using (var renderer = new TrafficVisualRenderer())
            {
                for (int i = 0; i < 45; i++) engine.Step(1f / 30f);

                const int w = 1280, h = 720;
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                var readTex = new Texture2D(w, h, TextureFormat.RGB24, false);
                cam.targetTexture = rt;

                try
                {
                    // Shot 1: High overview showing circular OSM radial fade + 320m soft shadows + z19 Esri ground
                    RenderShot(cam, rt, readTex, engine, renderer,
                        new Vector3(-230f, 250f, -290f), new Vector3(15f, 0f, 10f),
                        Path.Combine(outDir, "01_nguyen_trai_overview.png"));

                    // Shot 2: Mid-altitude oblique view along Nguyen Trai boulevard (road soft shadows + z19 detail)
                    RenderShot(cam, rt, readTex, engine, renderer,
                        new Vector3(-110f, 68f, -70f), new Vector3(30f, 4f, 40f),
                        Path.Combine(outDir, "02_nguyen_trai_boulevard.png"));

                    // Shot 3: Centered narrow urban canyon (Vu Trong Phung) verifying soft SkyBounceFill & SSAO on shaded walls
                    Vector3 streetCamPos = new Vector3(-45f, 13f, -15f);
                    Vector3 streetLookAt = new Vector3(45f, 3f, 45f);
                    foreach (var seg in data.Segments)
                    {
                        if (seg != null && seg.Layer == 0 && seg.Polyline != null && seg.Polyline.Length >= 2 &&
                            seg.RoadName != null && seg.RoadName.IndexOf("Vũ Trọng Phụng", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            seg.Length >= 60f)
                        {
                            Vector3 a = seg.Polyline[0];
                            Vector3 b = seg.Polyline[seg.Polyline.Length - 1];
                            Vector3 dir = new Vector3(b.x - a.x, 0f, b.z - a.z).normalized;
                            streetCamPos = new Vector3(a.x + dir.x * 15f, 12.5f, a.z + dir.z * 15f);
                            streetLookAt = new Vector3(a.x + dir.x * 58f, 3.2f, a.z + dir.z * 58f);
                            break;
                        }
                    }
                    RenderShot(cam, rt, readTex, engine, renderer,
                        streetCamPos, streetLookAt,
                        Path.Combine(outDir, "03_narrow_street_lighting.png"));

                    // Shot 4: Low HUS campus courtyard close-up checking z19 Esri ground sharpness & OSM mask integration
                    RenderShot(cam, rt, readTex, engine, renderer,
                        new Vector3(-75f, 48f, -35f), new Vector3(5f, 4f, 25f),
                        Path.Combine(outDir, "04_hus_campus_z19_closeup.png"));
                }
                finally
                {
                    cam.targetTexture = null;
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                    UnityEngine.Object.DestroyImmediate(readTex);
                }
            }

            Debug.Log($"[DemoSceneSetup] Rendered 4 visual verification PNGs to {outDir}");
        }

        private static void RenderShot(
            Camera cam,
            RenderTexture rt,
            Texture2D readTex,
            TrafficSimulationEngine engine,
            TrafficVisualRenderer renderer,
            Vector3 camPos,
            Vector3 lookAt,
            string outPath)
        {
            cam.transform.position = camPos;
            cam.transform.rotation = Quaternion.LookRotation((lookAt - camPos).normalized, Vector3.up);
            renderer.Render(engine, showSignals: true, targetCamera: cam);
            cam.Render();

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            readTex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            readTex.Apply(false, false);
            RenderTexture.active = prev;
            File.WriteAllBytes(outPath, readTex.EncodeToPNG());
        }
    }
}
