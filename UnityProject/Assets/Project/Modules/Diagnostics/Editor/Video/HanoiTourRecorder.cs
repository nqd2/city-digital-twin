using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor.Recording;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Resources;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Rendering;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.Diagnostics.Editor.Video
{
    internal static class HanoiTourRecorder
    {
        private const float Step = 1f / 30f;
        private const int OverviewFrames = 180;
        private const int OrbitFrames = 210;
        private const int BoulevardFrames = 210;
        private const int SidewalkFrames = 180;

        internal static void Record(bool tour)
        {
            string storeDir = Path.Combine(Application.streamingAssetsPath, HanoiSceneTools.OfflineStoreFolderName);
            using var store = new OfflineChunkStore(storeDir, maxConcurrentReads: 4);
            var catalog = AssetDatabase.LoadAssetAtPath<HanoiMaterialCatalog>(HanoiSceneTools.CatalogAssetPath);
            if (catalog == null) throw new FileNotFoundException(HanoiSceneTools.CatalogAssetPath);

            var center = new Vector3(-7300f, 0f, -5812f);
            var heading = Vector3.right;
            OfflineSidewalkCorridorPath corridor = null;
            if (tour)
            {
                corridor = OfflineSidewalkCorridorPath.BuildNguyenTrai5km(store, targetLengthMeters: 5000f);
                corridor.SampleCorridorPoint(260f, out var start, out heading, out _, out _);
                corridor.SampleCorridorPoint(460f, out var end, out _, out _, out _);
                center = (start + end) * 0.5f;
            }

            var layout = new RecordingOutputLayout(tour ? "NguyenTraiTour" : "VoronoiOverviewCheck");
            layout.ResetFrames();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            using var owner = new GeometryResourceOwner(EditorUtility.IsPersistent);
            var root = new GameObject("HanoiTourRoot");
            owner.SetRoot(root);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.transform.SetParent(root.transform, false);
            ground.transform.position = new Vector3(center.x, -0.58f, center.z);
            ground.transform.localScale = new Vector3(500f, 1f, 500f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = catalog.GroundPlaneMaterial;

            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = tour ? 240f : 220f,
                Lod1RadiusMeters = tour ? 440f : 420f,
                HysteresisMarginMeters = 24f,
                PrefetchLookaheadSeconds = tour ? 1.5f : 1f,
                PrefetchMinSpeedMps = 1f,
                PrefetchPriorityBonus = tour ? 140f : 120f,
                SimEnterRadiusMeters = tour ? 220f : 200f,
                SimExitRadiusMeters = tour ? 280f : 260f
            };
            var budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 16f,
                MaxConcurrentWorkerBuilds = 4,
                MaxResidentChunks = tour ? 44 : 36,
                MaxResidentMeshBytes = 512L * 1024 * 1024,
                MaxDisposalsPerFrame = 4
            };
            using var controller = new WorldStreamingController(store, root.transform, policy, budget,
                DemoRecorderStaging.CreateProviders(catalog), generateColliders: false);
            using var capture = new OffscreenFrameCaptureSession(null, "HanoiTourCamera", 1280, 720, samples: 4);
            Camera cam = capture.Camera;
            cam.fieldOfView = 56f;
            cam.nearClipPlane = tour ? 0.25f : 0.5f;
            cam.farClipPlane = 1200f;
            HanoiLighting.Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHourWet, targetCamera: cam);

            var anchor = new StreamingAnchorState(center, Vector3.zero, heading);
            DemoRecorderStaging.Settle(controller, anchor, policy);
            var ready = new List<ChunkCoord>();
            controller.CollectReadySimulationWindowChunks(anchor, in policy, ready);
            var network = controller.Topology.BuildStitchedNetwork(ready);
            var map = OsmRoadNetworkMapAdapter.ToMapDescriptor(network, applyWidthTaper: true);
            var config = TrafficConfig.Default;
            config.RandomSeed = 20261119u;
            config.RandomizeInitialFleet = true;
            using var engine = new TrafficSimulationEngine(map, 500, 10f, config, 1024, spawnInitialFleet: true);
            using var renderer = new TrafficVisualRenderer();
            renderer.SetVehicleMeshes(catalog.MotorbikeMesh, catalog.SedanMesh, catalog.TruckMesh, catalog.BusMesh);
            if (tour)
                for (int i = 0; i < 45; i++) engine.Step(Step);

            int frames = tour ? OrbitFrames + BoulevardFrames + SidewalkFrames : OverviewFrames;
            for (int frame = 0; frame < frames; frame++)
            {
                if (tour)
                {
                    PositionTourCamera(cam.transform, corridor, center, frame);
                    var pos = cam.transform.position;
                    controller.Tick(new StreamingAnchorState(new Vector3(pos.x, 0f, pos.z), Vector3.zero, cam.transform.forward));
                }
                else
                {
                    float drift = Mathf.Sin(frame * 2f * Mathf.PI / OverviewFrames);
                    cam.transform.SetPositionAndRotation(new Vector3(-7361.6f + drift * 8f, 165.5f, -5807.8f),
                        Quaternion.Euler(70f, 94f + drift * 6f, 0f));
                }
                engine.Step(Step);
                Ps2PedestrianActor.StepAllDeterministic(Step);
                renderer.Render(engine, showSignals: true, targetCamera: cam);
                capture.Capture(layout.FramePath(frame));
            }
            layout.CopyMidShotPreview(0, tour ? OrbitFrames : OverviewFrames);
            if (tour)
            {
                layout.CopyPreviewFrame(1, OrbitFrames + BoulevardFrames / 2);
                layout.CopyPreviewFrame(2, OrbitFrames + BoulevardFrames + SidewalkFrames / 2);
            }
            Debug.Log($"[HanoiTourRecorder] Recorded {frames} frames to {layout.OutputDirectory}");
        }

        private static void PositionTourCamera(Transform camera, OfflineSidewalkCorridorPath path, Vector3 center, int frame)
        {
            Vector3 position, target;
            if (frame < OrbitFrames)
            {
                float t = Mathf.SmoothStep(0f, 1f, frame / (OrbitFrames - 1f));
                float angle = Mathf.Lerp(-2.1f, 0.5f, t);
                float radius = Mathf.Lerp(155f, 105f, t);
                position = center + new Vector3(Mathf.Cos(angle) * radius, Mathf.Lerp(145f, 68f, t), Mathf.Sin(angle) * radius);
                target = center + Vector3.up * 4f;
            }
            else if (frame < OrbitFrames + BoulevardFrames)
            {
                float t = (frame - OrbitFrames) / (BoulevardFrames - 1f);
                float distance = Mathf.Lerp(260f, 430f, t);
                path.SampleCorridorPoint(distance, out var point, out _, out var right, out float width);
                path.SampleCorridorPoint(distance + 32f, out var ahead, out _, out _, out _);
                position = point + right * (width * 0.45f) + Vector3.up * Mathf.SmoothStep(14f, 5.5f, t);
                target = ahead + Vector3.up * 2.2f;
            }
            else
            {
                float t = (frame - OrbitFrames - BoulevardFrames) / (SidewalkFrames - 1f);
                float distance = Mathf.Lerp(280f, 345f, t);
                path.SampleCorridorPoint(distance, out var point, out _, out var right, out float width);
                path.SampleCorridorPoint(distance + 18f, out var ahead, out _, out var aheadRight, out float aheadWidth);
                position = point + right * (width + 1.55f) + Vector3.up * 2.15f;
                target = ahead + aheadRight * (aheadWidth + 0.8f) + Vector3.up * 1.65f;
            }
            camera.SetPositionAndRotation(position, Quaternion.LookRotation(target - position, Vector3.up));
        }
    }
}
