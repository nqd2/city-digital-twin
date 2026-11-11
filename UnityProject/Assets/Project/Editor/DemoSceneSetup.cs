using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Project.Runtime.MapData;
using Project.Runtime.Traffic;

namespace Project.Editor
{
    /// <summary>
    /// Programmatically sets up and builds the integration demo scene (M5 Demo Scene).
    /// Connects the entire end-to-end pipeline:
    /// OsmToRoadNetworkParser -> RoadGeometryGenerator -> NavMeshRoadBaker -> TrafficSimulationManager.
    /// </summary>
    public static class DemoSceneSetup
    {
        public const string DemoScenePath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
        public const string DemoNetworkAssetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";

        [MenuItem("OSM2Unity/Build Demo Scene")]
        public static void BuildDemoScene()
        {
            BuildDemoSceneInternal(false);
        }

        public static void BuildDemoSceneBatchmode()
        {
            BuildDemoSceneInternal(true);
        }

        private static void BuildDemoSceneInternal(bool isBatchmode)
        {
            Debug.Log("[DemoSceneSetup] Building TrafficSimulationDemo.unity scene...");

            // 1. Locate synthetic fixture
            string fixturePath = Path.Combine(Application.dataPath, "../../TestData/Synthetic/simple_crossroad.osm");
            if (!File.Exists(fixturePath))
            {
                fixturePath = Path.GetFullPath("TestData/Synthetic/simple_crossroad.osm");
            }

            if (!File.Exists(fixturePath))
            {
                Debug.LogError($"[DemoSceneSetup] Could not locate simple_crossroad.osm at {fixturePath}");
                return;
            }

            // 2. Parse OSM into canonical RoadNetworkData
            var parser = new OsmToRoadNetworkParser();
            var networkData = parser.ParseFile(fixturePath);
            Debug.Log($"[DemoSceneSetup] Parsed OSM fixture: {networkData.Segments.Count} segments, {networkData.Lanes.Count} lanes, {networkData.Junctions.Count} junctions.");

            // 3. Create RoadNetworkAsset ScriptableObject on disk
            var networkAsset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
            networkAsset.Data = networkData;
            AssetDatabase.CreateAsset(networkAsset, DemoNetworkAssetPath);
            AssetDatabase.SaveAssets();

            // 4. Create new empty scene
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 5. Add Main Camera
            var camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            var cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 60f;
            camObj.transform.position = new Vector3(0, 85f, -70f);
            camObj.transform.rotation = Quaternion.Euler(50f, 0f, 0f);
            camObj.AddComponent<AudioListener>();

            // 6. Add Directional Light
            var lightObj = new GameObject("Directional Light");
            var light = lightObj.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1f, 0.95f, 0.85f);
            light.intensity = 1.2f;
            lightObj.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // 7. Procedural Road Geometry (M3)
            var roadGenerator = new RoadGeometryGenerator
            {
                GenerateColliders = true,
                GenerateMarkings = true,
                GenerateJunctions = true,
                MeshSpacing = 5.0f
            };
            var roadRoot = roadGenerator.Generate(networkData);
            Debug.Log("[DemoSceneSetup] Generated procedural road meshes and colliders.");

            // 8. Bake NavMesh on Road Surface (M5-01 / F-07)
            var navSurface = NavMeshRoadBaker.AddNavMeshSurfaceComponent(roadRoot);
            Debug.Log($"[DemoSceneSetup] Configured and built NavMeshSurface on roadRoot: {navSurface != null}");

            // 9. Attach TrafficSimulationManager (M4-05 / M5-03)
            var simManagerObj = new GameObject("TrafficSimulationManager");
            var simManager = simManagerObj.AddComponent<TrafficSimulationManager>();
            simManager.NetworkAsset = networkAsset;
            simManager.VehicleCount = 20;
            simManager.TargetSpeedMps = 11.1f;
            simManager.AutoStart = true;
            Debug.Log("[DemoSceneSetup] Configured TrafficSimulationManager with 20 vehicle agents.");

            // 10. Save Scene to disk
            string sceneDir = Path.GetDirectoryName(DemoScenePath);
            if (!Directory.Exists(sceneDir))
            {
                Directory.CreateDirectory(sceneDir);
            }

            bool saved = EditorSceneManager.SaveScene(scene, DemoScenePath);
            Debug.Log($"[DemoSceneSetup] Scene saved to {DemoScenePath}: {saved}");

            // Add scene to EditorBuildSettings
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

            if (!isBatchmode)
            {
                EditorUtility.DisplayDialog("Build Demo Scene",
                    $"Successfully created and saved {DemoScenePath}!\n\nPipeline:\n- OSM Fixture: simple_crossroad.osm\n- Road Segments: {networkData.Segments.Count}\n- NavMesh Baked: OK\n- Vehicle Simulator: 20 agents (AutoStart)",
                    "OK");
            }
        }
    }
}
