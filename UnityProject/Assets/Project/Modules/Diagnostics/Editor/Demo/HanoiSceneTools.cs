using System;
using System.IO;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor.Video;
using Project.Geometry.Editor.Hanoi;
using Project.Traffic;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    /// <summary>
    /// Canonical Hanoi scene setup tools: refreshes HanoiMaterialCatalog, applies GoldenHourWet lighting
    /// and HUST third-person mode across scenes, and builds the WorldStreaming 5km NguyenTrai scene.
    /// </summary>
    public static class HanoiSceneTools
    {
        public const string CatalogAssetPath = "Assets/Project/Hanoi/HanoiMaterialCatalog.asset";
        public const string OfflineStoreFolderName = "HanoiMap";
        private const float StartCorridorMeters = 280f;
        private const float SidewalkCenterOffsetBeyondAsphalt = 1.65f;

        private static readonly string[] TargetScenes =
        {
            "Assets/Project/Scenes/TrafficSimulationDemo.unity",
            "Assets/Project/Scenes/NguyenTrai.unity",
            "Assets/NgaTuSo500.unity"
        };

        [MenuItem("OSM2Unity/Hanoi/Sync Lighting, Catalog & HUST Mode on All Scenes")]
        public static void SyncAllScenesMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            SyncAllScenesBatchMode();
        }

        public static void SyncAllScenesBatchMode()
        {
            HanoiMaterialCatalog catalog = EnsureCatalogAsset();

            foreach (string scenePath in TargetScenes)
            {
                string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenePath));
                if (!File.Exists(fullPath))
                {
                    Debug.LogWarning($"[HanoiSceneTools] Skipping missing scene: {scenePath}");
                    continue;
                }

                Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                Camera mainCam = Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>();

                HanoiLighting.Apply(
                    updateReflectionEnvironment: true,
                    preset: HanoiLightingPreset.GoldenHourWet,
                    targetCamera: mainCam);

                var simManager = UnityEngine.Object.FindObjectOfType<TrafficSimulationManager>();
                var streaming = UnityEngine.Object.FindObjectOfType<WorldStreamingManager>();
                if (simManager != null)
                {
                    simManager.MaterialCatalog = catalog;
                    EditorUtility.SetDirty(simManager);

                    var switcher = simManager.GetComponent<ThirdPersonModeSwitcher>()
                                   ?? simManager.gameObject.AddComponent<ThirdPersonModeSwitcher>();
                    switcher.StreamingManager = streaming;
                    switcher.TrafficManager = simManager;
                    switcher.PrimaryCamera = mainCam;
                    switcher.FreeFlyController = mainCam != null ? mainCam.GetComponent<MinecraftViewerController>() : null;
                    switcher.MaterialCatalog = catalog;
                    switcher.ProtagonistPrefabOverride = catalog.ProtagonistPrefab;
                    switcher.ToggleKey = KeyCode.F5;
                    switcher.StartInThirdPerson = streaming != null;
                    EditorUtility.SetDirty(switcher);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene, scenePath))
                    throw new IOException($"[HanoiSceneTools] Failed to save {scenePath}");

                Debug.Log($"[HanoiSceneTools] Synced {scenePath}: GoldenHourWet, catalog={catalog.BuildingLibrary.Count} buildings, startInThirdPerson={streaming != null}.");
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        [MenuItem("OSM2Unity/Hanoi/Build Nguyen Trai WorldStreaming 5km Scene")]
        public static void BuildNguyenTraiStreamingSceneMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            BuildNguyenTraiStreamingSceneBatchMode();
        }

        public static void BuildNguyenTraiStreamingSceneBatchMode()
        {
            string storeDir = Path.Combine(Application.streamingAssetsPath, OfflineStoreFolderName);
            if (!Directory.Exists(storeDir))
            {
                throw new DirectoryNotFoundException(
                    $"[HanoiSceneTools] Required offline chunk store not found: {storeDir}");
            }

            HanoiMaterialCatalog catalog = EnsureCatalogAsset();

            Vector3 startCenter, startFwd, startRight, endApproxCenter;
            float startHalfW;
            using (var store = new OfflineChunkStore(storeDir, maxConcurrentReads: 2))
            {
                OfflineSidewalkCorridorPath path = OfflineSidewalkCorridorPath.BuildNguyenTrai5km(store, targetLengthMeters: 5000f);
                path.SampleCorridorPoint(StartCorridorMeters, out startCenter, out startFwd, out startRight, out startHalfW);
                path.SampleCorridorPoint(Mathf.Min(path.TotalLengthMeters, StartCorridorMeters + 550f), out endApproxCenter, out _, out _, out _);
            }

            Vector3 startSidewalk = startCenter + startRight * (startHalfW + SidewalkCenterOffsetBeyondAsphalt) + Vector3.up * 1.6f;
            Vector3 mid = (startCenter + endApproxCenter) * 0.5f;

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            camObj.transform.SetPositionAndRotation(startSidewalk, Quaternion.LookRotation(startFwd, Vector3.up));
            var cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 56f;
            cam.nearClipPlane = 0.18f;
            cam.farClipPlane = 850f;
            camObj.AddComponent<AudioListener>();

            HanoiLighting.Apply(
                updateReflectionEnvironment: true,
                preset: HanoiLightingPreset.GoldenHourWet,
                targetCamera: cam);

            var backdrop = GameObject.CreatePrimitive(PrimitiveType.Plane);
            backdrop.name = "StreamingHorizonBackdrop";
            backdrop.transform.position = new Vector3(mid.x, -0.58f, mid.z);
            backdrop.transform.localScale = new Vector3(500f, 1f, 500f);
            var backdropRenderer = backdrop.GetComponent<MeshRenderer>();
            if (backdropRenderer != null)
            {
                backdropRenderer.sharedMaterial = catalog.GroundPlaneMaterial;
                backdropRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            var worldRoot = new GameObject("WorldStreamingRoot");

            var simManagerObj = new GameObject("TrafficSimulationManager");
            var simManager = simManagerObj.AddComponent<TrafficSimulationManager>();
            simManager.NetworkAsset = null;
            simManager.MaterialCatalog = catalog;
            simManager.VehicleCount = 500;
            simManager.TargetSpeedMps = 8.5f;
            simManager.FixedStepSec = 1f / 60f;
            simManager.AutoStart = false;
            simManager.ColorVehiclesByBrain = false;
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 20261119u;
            cfg.RandomizeInitialFleet = true;
            cfg.MotorbikeRatio = 0.72f;
            cfg.CarRatio = 0.20f;
            cfg.TruckRatio = 0.04f;
            cfg.BusRatio = 0.04f;
            cfg.MaxPathfindsPerStep = 160;
            simManager.Config = cfg;

            var viewer = camObj.AddComponent<MinecraftViewerController>();
            viewer.TrafficManager = simManager;
            viewer.AutoFrameOnStart = false;

            var streaming = simManagerObj.AddComponent<WorldStreamingManager>();
            streaming.SourceNetworkAsset = null;
            streaming.MaterialCatalog = catalog;
            streaming.WorldRoot = worldRoot.transform;
            streaming.TrafficManager = simManager;
            streaming.ViewerController = viewer;
            streaming.AnchorTransform = camObj.transform;
            streaming.PrimaryCamera = cam;
            streaming.OfflineStoreRelativePath = OfflineStoreFolderName;
            streaming.RequireOfflineStore = true;
            streaming.OfflineTargetVehicles = 500;
            streaming.OfflineRandomSeed = 20261119u;
            streaming.GenerateColliders = true;
            streaming.EnableSimulationResidency = true;
            streaming.EnableVoronoiMesoOnSwap = true;
            streaming.MinTicksBetweenSimRebuilds = 60;
            streaming.AutoStart = true;
            streaming.Policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = 160f,
                Lod1RadiusMeters = 320f,
                HysteresisMarginMeters = 24f,
                PrefetchLookaheadSeconds = 1.5f,
                PrefetchMinSpeedMps = 1.0f,
                PrefetchPriorityBonus = 160f,
                SimEnterRadiusMeters = 200f,
                SimExitRadiusMeters = 260f
            };
            streaming.Budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 6.0f,
                MaxConcurrentWorkerBuilds = 4,
                MaxResidentChunks = 32,
                MaxResidentMeshBytes = 384L * 1024L * 1024L,
                MaxDisposalsPerFrame = 4
            };

            var switcher = simManagerObj.AddComponent<ThirdPersonModeSwitcher>();
            switcher.StreamingManager = streaming;
            switcher.TrafficManager = simManager;
            switcher.FreeFlyController = viewer;
            switcher.PrimaryCamera = cam;
            switcher.MaterialCatalog = catalog;
            switcher.ProtagonistPrefabOverride = catalog.ProtagonistPrefab;
            switcher.ToggleKey = KeyCode.F5;
            switcher.StartInThirdPerson = true;

            var hud = simManagerObj.AddComponent<TrafficSimulationHud>();
            hud.Manager = simManager;
            hud.Viewer = viewer;
            hud.StartDrawerExpanded = false;

            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, NguyenTraiFleet.ScenePath))
            {
                throw new IOException($"[HanoiSceneTools] Failed to save {NguyenTraiFleet.ScenePath}");
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[HanoiSceneTools] Built WorldStreaming 5km scene at {NguyenTraiFleet.ScenePath} (store={storeDir}, buildings={catalog.BuildingLibrary.Count}, startInThirdPerson=true).");
        }

        // Preserve existing -executeMethod names for batch capture scripts.
        public static void RecordVoronoiOverviewCheckBatchMode() => HanoiTourRecorder.Record(tour: false);
        public static void RecordNguyenTraiTourBatchMode() => HanoiTourRecorder.Record(tour: true);

        private static HanoiMaterialCatalog EnsureCatalogAsset()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<HanoiMaterialCatalog>(CatalogAssetPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<HanoiMaterialCatalog>();
                DemoRecorderStaging.LoadMaterials(catalog);
                AssetDatabase.CreateAsset(catalog, CatalogAssetPath);
            }
            else
            {
                DemoRecorderStaging.LoadMaterials(catalog);
                EditorUtility.SetDirty(catalog);
            }
            AssetDatabase.SaveAssets();
            return catalog;
        }
    }
}
