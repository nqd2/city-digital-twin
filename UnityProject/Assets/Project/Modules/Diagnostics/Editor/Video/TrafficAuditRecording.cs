using System.IO;
using Project.Diagnostics.Editor.Recording;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Editor;
using Project.Geometry.Editor.Hanoi;
using Project.Import.Osm;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using AuditReport = Project.Diagnostics.Editor.TrafficAuditRecorder.AuditReport;

namespace Project.Diagnostics.Editor
{
    internal static class TrafficAuditRecording
    {
        internal static void Record(bool fetchHoanKiem500m)
        {
            var output = new RecordingOutputLayout("TrafficAudit");
            output.ResetFrames();
            string outDir = output.OutputDirectory;
            string framesDir = output.FramesDirectory;

            // 1. Load requested map
            RoadNetworkData data = null;
            string mapName = "Unknown";
            if (fetchHoanKiem500m)
            {
                var req = new GeoAreaRequest(21.028511, 105.854444, 500f, includeBuildings: true, includeVegetation: true);
                var client = new OverpassClient();
                string xml = client.FetchOsmDataAsync(req).GetAwaiter().GetResult();
                var parser = new OsmToRoadNetworkParser();
                data = parser.Parse(xml, req);
                mapName = $"HoanKiem_500m_IRL (Lat={req.Latitude:F4}, Lon={req.Longitude:F4}, R=500m, Source={client.LastUsedEndpoint})";
            }
            else
            {
                var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/GeneratedRoadNetwork.asset");
                if (asset != null && asset.Data != null && asset.Data.Lanes.Count > 0)
                {
                    data = asset.Data;
                    mapName = $"GeneratedRoadNetwork.asset (Lat={data.Metadata?.OriginLatitude:F4}, Lon={data.Metadata?.OriginLongitude:F4}, R={data.Metadata?.RadiusMeters:F0}m)";
                }
                else
                {
                    string osmPath = Path.Combine(RecordingOutputLayout.RepositoryRoot, "TestData", "OSM", "hanoi_hoankiem_r200.osm");
                    var parser = new OsmToRoadNetworkParser();
                    data = parser.ParseFile(osmPath, new GeoAreaRequest(21.028511, 105.854444, 200f, true, true));
                    mapName = "hanoi_hoankiem_r200.osm";
                }
            }

            Debug.Log($"[TrafficAuditRecorder] Loaded map: {mapName} | Segments={data.Segments.Count}, Lanes={data.Lanes.Count}, Junctions={data.Junctions.Count}, Water={data.WaterBodies?.Count ?? 0}, Land={data.LandAreas?.Count ?? 0}, Trees={data.Trees?.Count ?? 0}");

            // 2. Build clean 3D scene with roads, markings, buildings, water, parks, ground, and trees
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            HanoiLighting.Apply(updateReflectionEnvironment: true);

            var roadGen = new RoadGeometryGenerator
            {
                GenerateColliders = false,
                GenerateMarkings = true,
                GenerateJunctions = true,
                GenerateSidewalks = true,
                GenerateBuildings = true,
                AutoFillStreetBuildings = true,
                GenerateWater = true,
                GenerateLandAreas = true,
                GenerateTrees = true,
                GenerateGroundPlane = true,
                BuildingStyle = BuildingStyleMode.HanoiHybrid,
                MeshSpacing = 5.0f
            };
            roadGen.Generate(data);

            using var capture = new OffscreenFrameCaptureSession(null, "AuditCamera", 1280, 720, 2);
            Camera cam = capture.Camera;
            GameObject camObj = cam.gameObject;
            camObj.tag = "MainCamera";
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 2500f;

            var viewer = camObj.AddComponent<MinecraftViewerController>();
            viewer.AutoFrameOnStart = false;
            viewer.FrameNetworkData(data, ViewerPreset.Overview);
            Vector3 overviewStartPos = camObj.transform.position;
            Quaternion overviewStartRot = camObj.transform.rotation;

            // 3. Initialize Clean-Room Traffic Engine + Visual Renderer
            int targetVehicles = 250;
            float fixedDt = 1f / 30f;
            int warmupTicks = 60;
            int auditTicks = 540; // 18 seconds @ 30fps

            var cfg = TrafficConfig.Default;
            using var engine = new TrafficSimulationEngine(OsmRoadNetworkMapAdapter.ToMapDescriptor(data), targetVehicles, 13.9f, cfg, initialCapacity: 512, spawnInitialFleet: true);
            using var renderer = new TrafficVisualRenderer();

            // Pre-compute map geometry telemetry & pick busiest core signaled junction for Shot 2
            var graph = engine.Graph;
            float reqRadius = data.Metadata != null && data.Metadata.RadiusMeters > 0f ? data.Metadata.RadiusMeters : 250f;

            // Warmup 60 ticks (2 seconds) so vehicles accelerate into realistic flow
            for (int w = 0; w < warmupTicks; w++)
            {
                engine.Step(fixedDt);
            }

            int focusJuncIdx = TrafficCameraTargetPicker.PickBusiestSignaledJunction(graph, engine.State, reqRadius);
            Vector3 focusJuncPos = focusJuncIdx >= 0 ? (Vector3)graph.Junctions[focusJuncIdx].Position : Vector3.zero;
            int focusStreetLane = TrafficCameraTargetPicker.PickBusyMultiLaneInCore(graph, engine.State, reqRadius);

            var report = new AuditReport
            {
                MapName = mapName,
                RequestRadiusMeters = reqRadius,
                TotalLanes = graph.Lanes.Length,
                TotalTransitions = graph.Transitions.Length,
                SignaledJunctions = graph.SignaledJunctionCount,
                TargetVehicles = targetVehicles,
                WarmupTicks = warmupTicks,
                AuditedTicks = auditTicks,
                FixedDt = fixedDt,
                OverviewCameraPos = overviewStartPos,
                FocusJunctionPos = focusJuncPos,
                FocusJunctionIndex = focusJuncIdx,
                FramesDirectory = framesDir
            };

            var auditor = new TrafficBehaviorAuditor(engine, report, cfg.DeadlockTimeoutSec);
            for (int tick = 0; tick < auditTicks; tick++)
            {
                engine.Step(fixedDt);

                auditor.ObserveFrame(tick);

                // Position camera for 3 cinematic audit shots & render frame to PNG
                PositionAuditCamera(camObj.transform, tick, auditTicks, overviewStartPos, overviewStartRot, focusJuncPos, focusStreetLane, graph);
                renderer.Render(engine, showSignals: true, targetCamera: cam);
                capture.Capture(output.FramePath(tick));
            }

            auditor.Complete();
            string reportPath = Path.Combine(outDir, "traffic_audit_report.json");
            File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
            Debug.Log($"[TrafficAuditRecorder] Audit complete! Saved {auditTicks} frames to {framesDir} and report to {reportPath}");
            Debug.Log($"[TrafficAuditRecorder] SUMMARY: Active={report.AvgActiveVehicles:F1}, OutsideR={report.AvgVehiclesOutsideRadiusPercent:F1}%, " +
                      $"MeanSpd={report.MeanSpeedKmh:F1}km/h, Trips={report.TotalCompletedTrips}, DLS={report.DlsLaneChanges}, " +
                      $"RearOverlap={report.SameLaneRearEndOverlapTicks}, JuncOverlap={report.JunctionCrossOverlapTicks}, " +
                      $"Jumps={report.PositionJumpEvents}, RedViol={report.RedLightViolationsNormal}, Stuck15s={report.VehiclesStuckOver15sNotAtSignal}");
        }

        private static void PositionAuditCamera(
            Transform camTransform,
            int tick,
            int totalTicks,
            Vector3 overviewPos,
            Quaternion overviewRot,
            Vector3 focusJuncPos,
            int focusStreetLane,
            TrafficGraphData graph)
        {
            int shotLen = totalTicks / 3; // 180 ticks = 6 seconds per shot

            if (tick < shotLen)
            {
                // Shot 1 (0..6s): Overview sweep over city center
                float t = tick / (float)shotLen;
                float angle = Mathf.Lerp(-22f, 22f, t) * Mathf.Deg2Rad;
                Vector3 center = new Vector3(overviewPos.x, 0f, overviewPos.z + overviewPos.y * 1.35f);
                float dist = overviewPos.y * 1.25f;
                Vector3 pos = center + new Vector3(Mathf.Sin(angle) * dist, overviewPos.y * 0.85f, -Mathf.Cos(angle) * dist);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((center - pos).normalized, Vector3.up);
            }
            else if (tick < shotLen * 2)
            {
                // Shot 2 (6..12s): Close-up on busiest signaled intersection (clear view of signals + Bezier curves + yielding)
                float t = (tick - shotLen) / (float)shotLen;
                float angle = Mathf.Lerp(25f, 70f, t) * Mathf.Deg2Rad;
                Vector3 pos = focusJuncPos + new Vector3(Mathf.Sin(angle) * 32f, 30f, -Mathf.Cos(angle) * 32f);
                camTransform.position = pos;
                camTransform.rotation = Quaternion.LookRotation((focusJuncPos - pos).normalized, Vector3.up);
            }
            else
            {
                // Shot 3 (12..18s): Low-altitude glide along a busy multi-lane street (car-following, motorbike sub-lanes, DLS)
                float t = (tick - shotLen * 2) / (float)shotLen;
                if (focusStreetLane >= 0 && focusStreetLane < graph.Lanes.Length)
                {
                    var lane = graph.Lanes[focusStreetLane];
                    Vector3 a = (Vector3)lane.EntryPosition;
                    Vector3 b = (Vector3)lane.ExitPosition;
                    Vector3 fwd = (b - a).normalized;
                    if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                    Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                    Vector3 anchor = Vector3.Lerp(a, b, Mathf.Lerp(0.15f, 0.85f, t));
                    Vector3 pos = anchor - fwd * 18f + right * 7f + new Vector3(0f, 11f, 0f);
                    Vector3 lookTarget = anchor + fwd * 12f + new Vector3(0f, 1.0f, 0f);
                    camTransform.position = pos;
                    camTransform.rotation = Quaternion.LookRotation((lookTarget - pos).normalized, Vector3.up);
                }
                else
                {
                    camTransform.position = overviewPos;
                    camTransform.rotation = overviewRot;
                }
            }
        }
    }
}
