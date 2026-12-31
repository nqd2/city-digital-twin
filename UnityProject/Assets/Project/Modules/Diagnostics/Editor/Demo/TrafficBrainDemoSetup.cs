using System;
using System.IO;
using System.Linq;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor;
using Project.Geometry.Editor.Hanoi;
using Project.RoadNetwork;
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
    /// <summary>Build local Brain variants from the same maps, lighting and HUD used for Play.</summary>
    public static class TrafficBrainDemoSetup
    {
        public const string BrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainDemo.unity";
        public const string BoulevardBrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainBoulevardDemo.unity";
        public const string NguyenTrai200mNetworkAssetPath = "Assets/Project/Scenes/NguyenTrai200mRoadNetwork.asset";
        public const float NguyenTraiRadiusMeters = 200f;
        public const int NguyenTraiVehicleTarget = 3000;

        [MenuItem("TrafficFramework/Build Brain Demo Scene")]
        public static void BuildBrainDemoScene()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) BuildBrainDemoSceneBatchmode();
        }

        public static void BuildBrainDemoSceneBatchmode() => Build(BrainDemoScenePath);

        [MenuItem("TrafficFramework/Build Boulevard Rush Hour Brain Demo Scene")]
        public static void BuildBoulevardBrainDemoScene()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) BuildBoulevardBrainDemoSceneBatchmode();
        }

        public static void BuildBoulevardBrainDemoSceneBatchmode() => Build(BoulevardBrainDemoScenePath);

        internal static TrafficSimulationManager OpenForRecording(string path)
        {
            bool boulevard = IsBoulevard(path);
            if (!File.Exists(path)) Build(path);
            // Reload the serialized variant, not an unsaved change to the source scene.
            return GetManager(EditorSceneManager.OpenScene(path, OpenSceneMode.Single), boulevard);
        }

        private static bool IsBoulevard(string path) => path switch
        {
            BrainDemoScenePath => false,
            BoulevardBrainDemoScenePath => true,
            _ => throw new ArgumentException("Unknown Brain demo scene.", nameof(path))
        };

        private static TrafficSimulationManager GetManager(Scene scene, bool boulevard)
        {
            var manager = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<TrafficSimulationManager>()).Single();
            string expected = boulevard ? NguyenTrai200mNetworkAssetPath : DemoSceneSetup.DemoNetworkAssetPath;
            if (AssetDatabase.GetAssetPath(manager.NetworkAsset) != expected ||
                !(manager.NetworkAsset.Data?.Lanes?.Count > 0))
                throw new InvalidDataException($"{scene.path} needs a populated network at {expected}.");
            return manager;
        }

        private static void Build(string path)
        {
            bool boulevard = IsBoulevard(path);
            Scene scene;
            TrafficSimulationManager manager;
            MinecraftViewerController viewer;
            string sourceLabel;

            if (boulevard)
            {
                var networkAsset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(NguyenTrai200mNetworkAssetPath);
                if (networkAsset == null || !(networkAsset.Data?.Lanes?.Count > 0))
                    throw new InvalidDataException($"Missing populated network at {NguyenTrai200mNetworkAssetPath}.");

                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var camObj = new GameObject("Main Camera");
                camObj.tag = "MainCamera";
                var cam = camObj.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.fieldOfView = 58f;
                cam.nearClipPlane = 0.4f;
                cam.farClipPlane = 6000f;
                camObj.AddComponent<AudioListener>();

                HanoiLighting.Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHourWet, targetCamera: cam);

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
                    GroundImagery = GroundImageryProvider.ProceduralOnly,
                    LightingPreset = HanoiLightingPreset.GoldenHourWet,
                    PersistGroundImageryAsset = false,
                    BuildingStyle = BuildingStyleMode.HanoiHybrid,
                    MeshSpacing = 5.0f
                };
                roadGenerator.Generate(networkAsset.Data);

                var simObj = new GameObject("TrafficSimulationManager");
                manager = simObj.AddComponent<TrafficSimulationManager>();
                manager.NetworkAsset = networkAsset;
                manager.MaterialCatalog = AssetDatabase.LoadAssetAtPath<HanoiMaterialCatalog>(HanoiSceneTools.CatalogAssetPath);
                manager.TargetSpeedMps = 13.9f;
                manager.AutoStart = true;

                viewer = camObj.AddComponent<MinecraftViewerController>();
                viewer.TrafficManager = manager;
                viewer.AutoFrameOnStart = false;

                var hud = simObj.AddComponent<TrafficSimulationHud>();
                hud.Manager = manager;
                hud.Viewer = viewer;
                hud.StartDrawerExpanded = false;
                sourceLabel = NguyenTrai200mNetworkAssetPath;
            }
            else
            {
                scene = EditorSceneManager.OpenScene(DemoSceneSetup.DemoScenePath, OpenSceneMode.Single);
                manager = GetManager(scene, boulevard: false);
                viewer = manager.GetComponent<TrafficSimulationHud>().Viewer;
                sourceLabel = DemoSceneSetup.DemoScenePath;
            }

            var brain = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<TrafficBrainHost>()).SingleOrDefault();
            if (brain == null) brain = new GameObject("TrafficBrainHost").AddComponent<TrafficBrainHost>();
            brain.SimulationManager = manager;
            brain.UseBuiltInDemoPreset = true;
            brain.DecisionIntervalSec = boulevard ? 0.066f : 0.1f;
            brain.TintVehiclesByBrain = boulevard;
            manager.ColorVehiclesByBrain = boulevard;
            manager.VehicleCount = boulevard ? NguyenTraiVehicleTarget : 120;
            manager.FixedStepSec = 1f / 30f;
            manager.UseBoulevardFocusFilter = false;
            manager.BoulevardFocusRadiusMeters = NguyenTraiRadiusMeters;
            manager.Config = TrafficConfig.Default;
            if (boulevard)
            {
                manager.Config.StrictBoundaryToBoundaryFlow = true;
                manager.Config.RandomizeInitialFleet = true;
                viewer.AutoFrameOnStart = false;
                PositionBoulevardOverviewCamera(viewer.transform, manager.NetworkAsset.Data, NguyenTraiRadiusMeters, Vector3.zero);
            }

            // Save As only. Generated demos are editor outputs, not player build dependencies.
            if (!EditorSceneManager.SaveScene(scene, path))
                throw new IOException($"Could not save {path} from {sourceLabel}.");
            Debug.Log($"[TrafficBrainDemoSetup] Built {path} from {sourceLabel}: {manager.VehicleCount} vehicles.");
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
