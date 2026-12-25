using System;
using System.IO;
using BrainFrameWork;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor;
using Project.Geometry.Editor.Hanoi;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.TrafficAI.BrainAdapter;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    /// <summary>
    /// Programmatically builds and saves Assets/Project/Scenes/TrafficBrainDemo.unity showcasing
    /// Project.Traffic.Framework + OsmRoadNetworkMapAdapter + BrainFramework (TrafficBrainHost)
    /// without modifying TrafficSimulationDemo.unity.
    /// </summary>
    public static class TrafficBrainDemoSetup
    {
        public const string BrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainDemo.unity";
        public const string BoulevardBrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainBoulevardDemo.unity";
        public const string SharedDemoNetworkAssetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";
        public const string NguyenTrai200mNetworkAssetPath = "Assets/Project/Scenes/NguyenTrai200mRoadNetwork.asset";
        public const string FallbackNetworkAssetPath = "Assets/Project/Scenes/TrafficBrainDemoRoadNetwork.asset";

        // Center directly on Đường Nguyễn Trãi (in front of 334 Nguyễn Trãi, Hà Nội)
        public const double NguyenTraiLat = 20.995620;
        public const double NguyenTraiLon = 105.809100;
        public const float NguyenTraiRadiusMeters = 200.0f;
        public const int NguyenTraiVehicleTarget = 3000;

        [MenuItem("TrafficFramework/Build Brain Demo Scene")]
        public static void BuildBrainDemoScene()
        {
            BuildBrainDemoSceneInternal(isBatchmode: false, boulevardRushHour: false);
        }

        public static void BuildBrainDemoSceneBatchmode()
        {
            BuildBrainDemoSceneInternal(isBatchmode: true, boulevardRushHour: false);
        }

        [MenuItem("TrafficFramework/Build Boulevard Rush Hour Brain Demo Scene")]
        public static void BuildBoulevardBrainDemoScene()
        {
            BuildBrainDemoSceneInternal(isBatchmode: false, boulevardRushHour: true);
        }

        public static void BuildBoulevardBrainDemoSceneBatchmode()
        {
            BuildBrainDemoSceneInternal(isBatchmode: true, boulevardRushHour: true);
        }

        private static void BuildBrainDemoSceneInternal(bool isBatchmode, bool boulevardRushHour)
        {
            string targetScenePath = boulevardRushHour ? BoulevardBrainDemoScenePath : BrainDemoScenePath;
            Debug.Log($"[TrafficBrainDemoSetup] Building {targetScenePath}...");

            // 1. Acquire OSM RoadNetworkData (clipped R=200m on Nguyễn Trãi for boulevardRushHour; shared asset for default)
            RoadNetworkAsset networkAsset = null;
            RoadNetworkData networkData = null;
            string sourceDesc = SharedDemoNetworkAssetPath;

            if (boulevardRushHour)
            {
                var ntReq = new GeoAreaRequest(
                    NguyenTraiLat,
                    NguyenTraiLon,
                    NguyenTraiRadiusMeters,
                    includeBuildings: true,
                    includeVegetation: true,
                    profileId: RoadWidthProfile.ProfileIdVietnamRealistic,
                    forceRefresh: false,
                    roadWidthScale: 1.0f);

                // The saved extract clips highway centerlines to the 200 m circle before
                // parsing. A raw OSM bbox can include complete ways several km long.
                const string extract = "TestData/OSM/nguyen_trai_r200.osm";
                string path = Path.GetFullPath(Path.Combine(Application.dataPath, "../..", extract));
                networkData = new OsmToRoadNetworkParser().ParseFile(path, ntReq);
                if (networkData?.Lanes == null || networkData.Lanes.Count == 0)
                    throw new InvalidDataException($"No lanes in {extract}; refusing to build a different map.");
                sourceDesc = $"{extract} ({NguyenTraiLat:F5}, {NguyenTraiLon:F5}, R={NguyenTraiRadiusMeters:F0}m)";

                string assetDir = Path.GetDirectoryName(NguyenTrai200mNetworkAssetPath);
                if (!string.IsNullOrEmpty(assetDir) && !Directory.Exists(assetDir))
                {
                    Directory.CreateDirectory(assetDir);
                }

                networkAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(NguyenTrai200mNetworkAssetPath);
                if (networkAsset != null)
                {
                    networkAsset.Data = networkData;
                    EditorUtility.SetDirty(networkAsset);
                }
                else
                {
                    networkAsset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
                    networkAsset.Data = networkData;
                    AssetDatabase.CreateAsset(networkAsset, NguyenTrai200mNetworkAssetPath);
                }
                AssetDatabase.SaveAssets();
            }

            if (networkData == null || networkData.Lanes == null || networkData.Lanes.Count == 0)
            {
                networkAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(SharedDemoNetworkAssetPath);
                networkData = networkAsset != null ? networkAsset.Data : null;
                sourceDesc = SharedDemoNetworkAssetPath;
            }

            if (networkData == null || networkData.Lanes == null || networkData.Lanes.Count == 0)
            {
                string fallbackPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../TestData/OSM/hanoi_hoankiem_r200.osm"));
                if (!File.Exists(fallbackPath))
                {
                    fallbackPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../TestData/Synthetic/simple_crossroad.osm"));
                }

                if (!File.Exists(fallbackPath))
                {
                    throw new FileNotFoundException(
                        $"[TrafficBrainDemoSetup] Neither {SharedDemoNetworkAssetPath} nor offline OSM fallback could be found.",
                        fallbackPath);
                }

                var parser = new OsmToRoadNetworkParser();
                var fallbackReq = new GeoAreaRequest(
                    21.028511,
                    105.854444,
                    200f,
                    includeBuildings: true,
                    includeVegetation: true,
                    profileId: RoadWidthProfile.ProfileIdVietnamRealistic);
                networkData = parser.ParseFile(fallbackPath, fallbackReq);
                sourceDesc = $"Offline Fallback ({Path.GetFileName(fallbackPath)})";

                string assetDir = Path.GetDirectoryName(FallbackNetworkAssetPath);
                if (!string.IsNullOrEmpty(assetDir) && !Directory.Exists(assetDir))
                {
                    Directory.CreateDirectory(assetDir);
                }

                networkAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(FallbackNetworkAssetPath);
                if (networkAsset != null)
                {
                    networkAsset.Data = networkData;
                    EditorUtility.SetDirty(networkAsset);
                }
                else
                {
                    networkAsset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
                    networkAsset.Data = networkData;
                    AssetDatabase.CreateAsset(networkAsset, FallbackNetworkAssetPath);
                }
                AssetDatabase.SaveAssets();
            }

            Debug.Log($"[TrafficBrainDemoSetup] Loaded {sourceDesc}: {networkData.Segments.Count} segments, " +
                      $"{networkData.Lanes.Count} lanes, {networkData.Junctions.Count} junctions.");

            // 2. Create clean empty scene + Main Camera first so HanoiLighting configures URP PostProcessing & SMAA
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

            // 3. Generate 3D road/urban geometry + NavMeshSurface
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
            var navSurface = NavMeshRoadBaker.AddNavMeshSurfaceComponent(roadRoot);
            Debug.Log($"[TrafficBrainDemoSetup] Generated 3D road/urban geometry; NavMeshSurface baked: {navSurface != null}");

            // 4. Attach TrafficSimulationManager + BrainRuntime + TrafficBrainHost
            var simManagerObj = new GameObject("TrafficSimulationManager");
            var simManager = simManagerObj.AddComponent<TrafficSimulationManager>();
            simManager.NetworkAsset = networkAsset;
            simManager.VehicleCount = boulevardRushHour ? NguyenTraiVehicleTarget : 120;
            simManager.TargetSpeedMps = 13.9f;
            simManager.AutoStart = true;
            simManager.UseBoulevardFocusFilter = false;
            simManager.BoulevardFocusCenter = Vector3.zero;
            simManager.BoulevardFocusRadiusMeters = NguyenTraiRadiusMeters;
            simManager.ColorVehiclesByBrain = boulevardRushHour;
            if (boulevardRushHour)
            {
                var cfg = TrafficConfig.Default;
                cfg.StrictBoundaryToBoundaryFlow = true;
                cfg.RandomizeInitialFleet = true;
                simManager.Config = cfg;
            }

            var brainHostObj = new GameObject("TrafficBrainHost");
            var brainRuntime = brainHostObj.AddComponent<BrainRuntime>();
            var brainHost = brainHostObj.AddComponent<TrafficBrainHost>();
            brainHost.SimulationManager = simManager;
            brainHost.UseBuiltInDemoPreset = true;
            brainHost.ControlledVehicleTypes = VehicleTypeMask.All;
            brainHost.MaxControlledVehicles = -1;
            brainHost.DecisionIntervalSec = boulevardRushHour ? 0.066f : 0.1f;
            brainHost.EnableStaggeredUpdates = true;
            brainHost.NeighborScanRangeMeters = 25f;
            brainHost.EnableLongitudinalScope = true;
            brainHost.EnableLateralScope = true;
            brainHost.EnableRoutingScope = true;
            brainHost.TintVehiclesByBrain = boulevardRushHour;

            // 5. Attach MinecraftViewerController & TrafficSimulationHud
            var viewer = camObj.AddComponent<MinecraftViewerController>();
            viewer.TrafficManager = simManager;
            if (boulevardRushHour)
            {
                viewer.AutoFrameOnStart = false;
                PositionBoulevardOverviewCamera(camObj.transform, networkData, NguyenTraiRadiusMeters, Vector3.zero);
            }
            else
            {
                viewer.FrameNetworkData(networkData, ViewerPreset.Overview);
            }

            var hud = simManagerObj.AddComponent<TrafficSimulationHud>();
            hud.Manager = simManager;
            hud.Viewer = viewer;
            hud.StartDrawerExpanded = false;

            // Keep references marked dirty for clean scene serialization
            EditorUtility.SetDirty(simManager);
            EditorUtility.SetDirty(brainRuntime);
            EditorUtility.SetDirty(brainHost);
            EditorUtility.SetDirty(viewer);
            EditorUtility.SetDirty(hud);

            // 6. Save scene & ensure it is in EditorBuildSettings
            string sceneDir = Path.GetDirectoryName(targetScenePath);
            if (!string.IsNullOrEmpty(sceneDir) && !Directory.Exists(sceneDir))
            {
                Directory.CreateDirectory(sceneDir);
            }

            bool saved = EditorSceneManager.SaveScene(scene, targetScenePath);
            Debug.Log($"[TrafficBrainDemoSetup] Scene saved to {targetScenePath}: {saved}");

            var scenes = EditorBuildSettings.scenes;
            bool alreadyInBuild = false;
            for (int i = 0; i < scenes.Length; i++)
            {
                if (scenes[i].path == targetScenePath)
                {
                    alreadyInBuild = true;
                    break;
                }
            }

            if (!alreadyInBuild)
            {
                var newScenes = new EditorBuildSettingsScene[scenes.Length + 1];
                scenes.CopyTo(newScenes, 0);
                newScenes[scenes.Length] = new EditorBuildSettingsScene(targetScenePath, true);
                EditorBuildSettings.scenes = newScenes;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (!isBatchmode)
            {
                EditorUtility.DisplayDialog(
                    boulevardRushHour ? "Build Boulevard Rush Hour Brain Demo Scene" : "Build Brain Demo Scene",
                    $"Successfully built {targetScenePath}!\n\n" +
                    $"- Map Source: {sourceDesc}\n" +
                    $"- Vehicles: {simManager.VehicleCount}\n" +
                    $"- Boulevard Focus: {(boulevardRushHour ? "Nguyễn Trãi (R=200m, Full Network, Strict Outer-Rim Boundary-to-Boundary)" : "Full Network")}\n" +
                    $"- BrainFramework Scopes: Longitudinal, Lateral, Routing (Built-In Demo Preset)",
                    "OK");
            }
        }

        private static void PositionBoulevardOverviewCamera(
            Transform camTransform,
            RoadNetworkData networkData,
            float focusRadiusMeters,
            Vector3 focusCenter)
        {
            TrafficMapDescriptor filtered = OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(
                OsmRoadNetworkMapAdapter.ToMapDescriptor(networkData),
                focusRadiusMeters,
                focusCenter);

            Vector3 blvdCenter = focusCenter;
            Vector3 blvdFwd = Vector3.forward;

            if (filtered != null && filtered.Lanes != null && filtered.Lanes.Count > 0)
            {
                Vector3 sum = Vector3.zero;
                int count = 0;
                float bestScore = -1f;

                for (int i = 0; i < filtered.Lanes.Count; i++)
                {
                    var lane = filtered.Lanes[i];
                    if (lane == null) continue;
                    Vector3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                    sum += mid;
                    count++;

                    float len = Vector3.Distance(lane.EntryPosition, lane.ExitPosition);
                    float distFromCenter = new Vector2(mid.x - focusCenter.x, mid.z - focusCenter.z).magnitude;
                    float score = len - distFromCenter * 0.25f;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        Vector3 fwd = lane.ExitPosition - lane.EntryPosition;
                        fwd.y = 0f;
                        if (fwd.sqrMagnitude > 0.01f)
                        {
                            blvdFwd = fwd.normalized;
                        }
                    }
                }

                if (count > 0)
                {
                    blvdCenter = new Vector3(sum.x / count, 0f, sum.z / count);
                }
            }

            float camBack = Mathf.Clamp(focusRadiusMeters * 0.38f, 58f, 180f);
            float camHeight = Mathf.Clamp(focusRadiusMeters * 0.28f, 44f, 130f);
            Vector3 pos = blvdCenter - blvdFwd * camBack + new Vector3(0f, camHeight, 0f);
            Vector3 lookTarget = blvdCenter + blvdFwd * 24f + new Vector3(0f, 1.5f, 0f);
            camTransform.position = pos;
            camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
        }
    }
}
