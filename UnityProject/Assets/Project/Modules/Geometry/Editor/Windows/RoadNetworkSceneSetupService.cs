using System;
using System.IO;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.RoadNetwork;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    internal sealed class RoadNetworkSceneSetupService
    {
        internal struct GenerationOptions
        {
            internal bool GenerateColliders;
            internal bool GenerateMarkings;
            internal bool GenerateJunctions;
            internal bool GenerateSidewalks;
            internal bool GenerateBuildings;
            internal bool AutoFillStreetBuildings;
            internal bool EnableServiceAlleyInfill;
            internal bool EnableInteriorBlockInfill;
            internal bool GenerateWater;
            internal bool GenerateLandAreas;
            internal bool GenerateTrees;
            internal bool GenerateGroundPlane;
            internal GroundImageryProvider GroundImagery;
            internal HanoiLightingPreset LightingPreset;
            internal BuildingStyleMode BuildingStyle;
            internal float MeshSpacing;
            internal float NightLights;
            internal bool ApplyHanoiSky;
            internal bool BakeNavMesh;
            internal bool SetupTrafficSimulation;
            internal int InitialVehicleCount;
        }

        private readonly RoadGeometryGenerator _generator = new RoadGeometryGenerator();

        internal static void ClearGeneratedRoads()
        {
            RoadGeometryGenerator.Clear();
            EditorUtility.DisplayDialog("Clear", "Đã xóa toàn bộ lưới đường được sinh trong Scene.", "OK");
        }

        internal static void OpenDemoScene()
        {
            string demoPath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
            if (File.Exists(Path.Combine(Application.dataPath, "Project/Scenes/TrafficSimulationDemo.unity")))
            {
                UnityEditor.SceneManagement.EditorSceneManager.OpenScene(demoPath);
            }
            else
            {
                EditorUtility.DisplayDialog("Demo Scene", $"Scene not found at {demoPath}", "OK");
            }
        }

        internal static void ApplyLighting(HanoiLightingPreset preset)
        {
            HanoiLighting.Apply(updateReflectionEnvironment: true, preset: preset);
            SyncSceneBackdropColor(preset);
        }

        private static void SyncSceneBackdropColor(HanoiLightingPreset preset)
        {
            Color col = HanoiLighting.GetHorizonBackdropColor(preset);
            var satRoot = GameObject.Find("BaseGroundPlane_Satellite");
            if (satRoot != null)
            {
                foreach (var mr in satRoot.GetComponentsInChildren<MeshRenderer>())
                {
                    if (mr != null && mr.sharedMaterial != null && mr.sharedMaterial.HasProperty("_BackdropColor"))
                    {
                        mr.sharedMaterial.SetColor("_BackdropColor", col);
                        EditorUtility.SetDirty(mr.sharedMaterial);
                    }
                }
            }
            var backdrop = GameObject.Find("BaseGroundBackdrop");
            if (backdrop != null)
            {
                var mr = backdrop.GetComponent<MeshRenderer>();
                if (mr != null && mr.sharedMaterial != null)
                {
                    if (mr.sharedMaterial.HasProperty("_BaseColor")) mr.sharedMaterial.SetColor("_BaseColor", col);
                    if (mr.sharedMaterial.HasProperty("_Color")) mr.sharedMaterial.SetColor("_Color", col);
                    EditorUtility.SetDirty(mr.sharedMaterial);
                }
            }
        }

        internal void Generate(RoadNetworkData data, ref RoadNetworkAsset networkAsset, in GenerationOptions options)
        {
            if (data == null)
            {
                EditorUtility.DisplayDialog("Thiếu Dữ Liệu", "Vui lòng tải hoặc phân tích dữ liệu OSM trước khi sinh hình học đường.", "OK");
                return;
            }

            _generator.GenerateColliders = options.GenerateColliders;
            _generator.GenerateMarkings = options.GenerateMarkings;
            _generator.GenerateJunctions = options.GenerateJunctions;
            _generator.GenerateSidewalks = options.GenerateSidewalks;
            _generator.GenerateBuildings = options.GenerateBuildings;
            _generator.AutoFillStreetBuildings = options.AutoFillStreetBuildings;
            _generator.EnableServiceAlleyInfill = options.EnableServiceAlleyInfill;
            _generator.EnableInteriorBlockInfill = options.EnableInteriorBlockInfill;
            _generator.GenerateWater = options.GenerateWater;
            _generator.GenerateLandAreas = options.GenerateLandAreas;
            _generator.GenerateTrees = options.GenerateTrees;
            _generator.GenerateGroundPlane = options.GenerateGroundPlane;
            _generator.GroundImagery = options.GroundImagery;
            _generator.LightingPreset = options.LightingPreset;
            _generator.BuildingStyle = options.BuildingStyle;
            _generator.MeshSpacing = options.MeshSpacing;

            HanoiMaterialManager.SetNightLights(options.NightLights);

            EditorUtility.DisplayProgressBar("Sinh Lưới Đường", "Đang tạo lưới 3D, tòa nhà, MeshColliders và vạch kẻ làn...", 0.5f);

            try
            {
                var root = _generator.Generate(data);
                if (root != null)
                {
                    if (options.ApplyHanoiSky)
                    {
                        ApplyLighting(options.LightingPreset);
                    }

                    if (options.BakeNavMesh)
                    {
                        EditorUtility.DisplayProgressBar("Bake NavMesh", "Đang tính toán NavMeshData trên mặt đường...", 0.8f);
                        NavMeshRoadBaker.AddNavMeshSurfaceComponent(root);
                    }

                    if (options.SetupTrafficSimulation)
                    {
                        EditorUtility.DisplayProgressBar("Thiết Lập Traffic Sim", "Đang gắn TrafficSimulationManager & HUD vào Scene...", 0.92f);
                        SetupTrafficSimulationInScene(data, ref networkAsset, options.InitialVehicleCount);
                    }

                    Selection.activeGameObject = root;

                    EditorUtility.ClearProgressBar();
                    EditorUtility.DisplayDialog("Sinh Bản Đồ Thành Công",
                        $"Đã sinh hoàn tất hệ thống đường bộ và kiến trúc 3D:\n\n" +
                        $"- Số đoạn đường (Segments): {data.Segments.Count}\n" +
                        $"- Số làn đường (Lanes): {data.Lanes.Count}\n" +
                        $"- Số nút giao (Junctions): {data.Junctions.Count}\n" +
                        $"- Số tòa nhà (Buildings): {(options.GenerateBuildings ? $"{data?.Buildings?.Count ?? 0} tòa nhà" : "Tắt")}\n" +
                        $"- MeshColliders: {(options.GenerateColliders ? "Bật" : "Tắt")}\n" +
                        $"- Vạch kẻ làn: {(options.GenerateMarkings ? "Bật" : "Tắt")}\n" +
                        $"- NavMesh: {(options.BakeNavMesh ? "Đã Bake" : "Tắt")}\n" +
                        $"- Traffic Simulation: {(options.SetupTrafficSimulation ? $"Sẵn sàng ({options.InitialVehicleCount} xe — nhấn Play để chạy)" : "Tắt")}",
                        "OK");
                }
            }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog("Lỗi Sinh Hình Học", $"Lỗi trong quá trình sinh lưới đường:\n\n{ex.Message}", "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static void SetupTrafficSimulationInScene(RoadNetworkData data, ref RoadNetworkAsset networkAsset, int initialVehicleCount)
        {
            const string generatedAssetPath = "Assets/Project/Scenes/GeneratedRoadNetwork.asset";
            string dir = Path.GetDirectoryName(generatedAssetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            RoadNetworkAsset asset = networkAsset;
            if (asset == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(asset)))
            {
                asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(generatedAssetPath);
                if (asset == null)
                {
                    asset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
                    asset.Data = data;
                    AssetDatabase.CreateAsset(asset, generatedAssetPath);
                }
                else
                {
                    asset.Data = data;
                    EditorUtility.SetDirty(asset);
                }
                AssetDatabase.SaveAssets();
                networkAsset = asset;
            }
            else if (asset.Data != data)
            {
                asset.Data = data;
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
            }

            var manager = UnityEngine.Object.FindObjectOfType<TrafficSimulationManager>();
            if (manager == null)
            {
                var go = new GameObject("TrafficSimulationManager");
                manager = go.AddComponent<TrafficSimulationManager>();
            }

            manager.NetworkAsset = asset;
            manager.VehicleCount = initialVehicleCount;
            manager.AutoStart = true;

            var hud = manager.GetComponent<TrafficSimulationHud>();
            if (hud == null)
            {
                hud = manager.gameObject.AddComponent<TrafficSimulationHud>();
            }
            hud.Manager = manager;

            // Attach & frame Minecraft-style Viewer Controller on Main Camera
            Camera mainCam = Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>();
            if (mainCam == null)
            {
                var camObj = new GameObject("Main Camera");
                camObj.tag = "MainCamera";
                mainCam = camObj.AddComponent<Camera>();
                mainCam.clearFlags = CameraClearFlags.Skybox;
                mainCam.fieldOfView = 60f;
                camObj.AddComponent<AudioListener>();
            }

            var viewer = mainCam.GetComponent<MinecraftViewerController>();
            if (viewer == null)
            {
                viewer = mainCam.gameObject.AddComponent<MinecraftViewerController>();
            }
            viewer.TrafficManager = manager;
            viewer.FrameNetworkData(data, ViewerPreset.Overview);
            hud.Viewer = viewer;

            EditorUtility.SetDirty(viewer);
            EditorUtility.SetDirty(manager);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(manager.gameObject.scene);
        }

        internal static void SaveAsAsset(RoadNetworkData data, ref RoadNetworkAsset networkAsset, string defaultName)
        {
            string path = EditorUtility.SaveFilePanelInProject("Lưu RoadNetworkAsset", defaultName, "asset", "Chọn vị trí lưu asset bản đồ");
            if (!string.IsNullOrEmpty(path))
            {
                var asset = ScriptableObject.CreateInstance<RoadNetworkAsset>();
                asset.Data = data;
                AssetDatabase.CreateAsset(asset, path);
                AssetDatabase.SaveAssets();
                networkAsset = asset;
                EditorUtility.DisplayDialog("Đã Lưu Asset", $"Đã lưu RoadNetworkAsset thành công tại:\n{path}", "OK");
            }
        }
    }
}
