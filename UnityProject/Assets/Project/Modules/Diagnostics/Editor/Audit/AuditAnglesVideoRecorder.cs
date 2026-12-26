using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Bootstrap;
using Project.Diagnostics.Editor.Recording;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.Rendering;
using Project.Visualization.UI;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    internal static class AuditAnglesVideoRecorder
    {
        internal static void Record(string roadNetworkAssetPath, bool texturedScene)
        {
            var output = new RecordingOutputLayout("LaneAudit", texturedScene ? "frames_textured" : "frames");
            output.ResetFrames();
            string outDir = output.OutputDirectory;
            string framesDir = output.FramesDirectory;

            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(roadNetworkAssetPath);
            if (asset == null || asset.Data == null)
            {
                Debug.LogError($"[LaneTopologyAudit] Could not load RoadNetworkAsset at {roadNetworkAssetPath}");
                return;
            }

            Camera sceneCamera = null;

            if (texturedScene)
            {
                // Open the full textured urban scene (roads, buildings, satellite ground, skybox, URP lighting)
                const string demoScenePath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
                EditorSceneManager.OpenScene(demoScenePath, OpenSceneMode.Single);

                // Diagnose and fix any missing/error materials (e.g. magenta SatelliteChunk) in memory for clean rendering
                Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
                int fixedMatCount = 0;
                foreach (var mr in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
                {
                    var mats = mr.sharedMaterials;
                    bool changed = false;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        var mat = mats[m];
                        if (mat == null || mat.shader == null || !mat.shader.isSupported ||
                            ShaderUtil.ShaderHasError(mat.shader) ||
                            mat.shader.name == "Hidden/InternalErrorShader")
                        {
                            string shName = mat?.shader != null ? mat.shader.name : "NULL";
                            bool hasErr = mat?.shader != null && ShaderUtil.ShaderHasError(mat.shader);
                            Debug.LogWarning($"[LaneTopologyAudit] Broken material on '{mr.gameObject.name}' slot {m}: mat='{mat?.name}' shader='{shName}' supported={mat?.shader?.isSupported} hasError={hasErr}");
                            if (urpLit != null)
                            {
                                var replacement = new Material(urpLit);
                                Texture tex = mat != null && mat.HasProperty("_BaseMap") ? mat.GetTexture("_BaseMap") : null;
                                if (tex != null) replacement.SetTexture("_BaseMap", tex);
                                replacement.SetColor("_BaseColor", tex != null ? Color.white : new Color(0.28f, 0.31f, 0.27f, 1f));
                                replacement.SetFloat("_Smoothness", 0.08f);
                                mats[m] = replacement;
                                changed = true;
                                fixedMatCount++;
                            }
                        }
                    }
                    if (changed) mr.sharedMaterials = mats;
                }
                if (fixedMatCount > 0)
                    Debug.Log($"[LaneTopologyAudit] Replaced {fixedMatCount} broken material slot(s) in memory with URP/Lit.");

                foreach (var mgr in UnityEngine.Object.FindObjectsOfType<TrafficSimulationManager>())
                    mgr.gameObject.SetActive(false);
                foreach (var hud in UnityEngine.Object.FindObjectsOfType<TrafficSimulationHud>())
                    hud.gameObject.SetActive(false);
                foreach (var viewer in UnityEngine.Object.FindObjectsOfType<MinecraftViewerController>())
                    viewer.enabled = false;

                sceneCamera = Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>();
            }
            else
            {
                // Empty dark scene (zero textures, zero buildings) so lanes, curves, and 1800 vehicles pop
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var lightObj = new GameObject("Directional Light");
                var dirLight = lightObj.AddComponent<Light>();
                dirLight.type = LightType.Directional;
                dirLight.intensity = 1.35f;
                dirLight.color = new Color(0.95f, 0.97f, 1.0f);
                lightObj.transform.rotation = Quaternion.Euler(58f, -35f, 0f);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.45f, 0.48f, 0.54f);

            }

            using var capture = new OffscreenFrameCaptureSession(sceneCamera,
                texturedScene ? "AuditTexturedCamera" : "AuditWireframeCamera", 1280, 720, 4);
            Camera cam = capture.Camera;
            GameObject camObj = cam.gameObject;
            if (sceneCamera == null) camObj.tag = "MainCamera";
            if (!texturedScene)
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.07f, 0.10f, 1f);
            }
            else if (sceneCamera == null)
            {
                cam.clearFlags = CameraClearFlags.Skybox;
            }
            cam.fieldOfView = 52f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = texturedScene ? 3000f : 2500f;

            TrafficMapDescriptor desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data);
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 42u;
            cfg.EnableAdaptiveSignals = true;
            cfg.EnableDynamicLaneSelection = true;
            cfg.EnableCongestionRouting = true;

            const int targetVehicles = 1800;
            const float dt = 1f / 30f;
            const int warmupTicks = 90;
            const int framesPerShot = 120; // 4s per shot @ 30fps
            int[] targetJunctions = { 16, 206, 64, 52, 58 };
            int totalShots = 1 + targetJunctions.Length; // Shot 0 = Overview + 5 audited junctions = 24s (720 frames)
            int totalFrames = totalShots * framesPerShot;

            using var engine = new TrafficSimulationEngine(
                desc,
                targetVehicleCount: targetVehicles,
                globalMaxSpeedMps: 14.0f,
                config: cfg,
                initialCapacity: 2200,
                spawnInitialFleet: true);
            using var vehicleRenderer = new TrafficVisualRenderer();
            using var wireframeRenderer = texturedScene ? null : new TrafficLaneWireframeRenderer();

            for (int w = 0; w < warmupTicks; w++)
            {
                engine.Step(dt);
            }

            TrafficGraphData graph = engine.Graph;
            var shotTargets = new List<(string label, Vector3 center, float height, float dist)>();
            shotTargets.Add(("Overview — Nguyen Trai 400m", new Vector3(-20f, 0f, 10f), 320f, 210f));
            for (int i = 0; i < targetJunctions.Length; i++)
            {
                int jIdx = targetJunctions[i];
                Vector3 pos = (jIdx >= 0 && jIdx < graph.Junctions.Length)
                    ? (Vector3)graph.Junctions[jIdx].Position
                    : Vector3.zero;
                float h = jIdx == 64 ? 54f : (texturedScene ? 44f : 40f);
                float d = jIdx == 64 ? 32f : (texturedScene ? 26f : 22f);
                shotTargets.Add(($"Audited Junction #{jIdx} ({pos.x:F0}, {pos.z:F0})", pos, h, d));
            }

            int maxObservedActive = 0;
            for (int frame = 0; frame < totalFrames; frame++)
            {
                engine.Step(dt);
                if (engine.Metrics.ActiveVehicles > maxObservedActive)
                {
                    maxObservedActive = engine.Metrics.ActiveVehicles;
                }

                int shotIdx = math.min(totalShots - 1, frame / framesPerShot);
                float u = (frame % framesPerShot) / (float)framesPerShot;
                var shot = shotTargets[shotIdx];

                // Gentle orbital sweep around the target junction so every turn is crystal clear
                float orbitDeg = shotIdx == 0
                    ? Mathf.Lerp(-25f, 20f, u)
                    : Mathf.Lerp(-28f, 28f, u);
                float rad = orbitDeg * Mathf.Deg2Rad;
                Vector3 offset = new Vector3(Mathf.Sin(rad) * shot.dist, shot.height, -Mathf.Cos(rad) * shot.dist);
                camObj.transform.position = shot.center + offset;
                camObj.transform.LookAt(shot.center, Vector3.up);

                if (wireframeRenderer != null)
                {
                    wireframeRenderer.Render(engine, noTextureMode: true, targetCamera: cam);
                }
                vehicleRenderer.Render(engine, showSignals: true, targetCamera: cam);
                capture.Capture(output.FramePath(frame));
            }

            var metaSb = new StringBuilder();
            metaSb.AppendLine($"Mode={(texturedScene ? "Textured" : "Wireframe")}");
            metaSb.AppendLine($"TotalFrames={totalFrames}");
            metaSb.AppendLine($"ActiveVehiclesEnd={engine.Metrics.ActiveVehicles}");
            metaSb.AppendLine($"MaxObservedActive={maxObservedActive}");
            metaSb.AppendLine($"CompletedTrips={engine.Metrics.TotalCompletedTrips}");
            metaSb.AppendLine($"AvgSpeedMps={engine.Metrics.AverageSpeedMps:F2}");
            for (int i = 0; i < shotTargets.Count; i++)
            {
                metaSb.AppendLine($"Shot{i}={shotTargets[i].label}");
            }
            File.WriteAllText(Path.Combine(outDir, texturedScene ? "demo_textured_meta.txt" : "demo_meta.txt"), metaSb.ToString());
            Debug.Log($"[LaneTopologyAudit] Recorded {totalFrames} {(texturedScene ? "textured" : "wireframe")} demo frames (maxActive={maxObservedActive}, endActive={engine.Metrics.ActiveVehicles}, trips={engine.Metrics.TotalCompletedTrips}) to {framesDir}");
        }
    }
}
