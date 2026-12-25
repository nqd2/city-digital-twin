using System;
using System.Collections.Generic;
using System.IO;
using Project.Foundation.Spatial;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Editor;
using Project.Geometry.Editor.Hanoi;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.Rendering;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    /// <summary>
    /// Batchmode / Editor Traffic Behavior Auditor & Frame Recorder.
    /// Loads GeneratedRoadNetwork.asset (or hanoi_hoankiem_r200.osm fallback), builds the full 3D road/building scene,
    /// runs 600 simulation ticks (20s @ 30Hz), records 540 1280x720 PNG frames across 3 camera shots
    /// (Overview, Signaled Intersection Close-Up, Low Street-Level), and outputs a comprehensive behavioral audit JSON.
    /// </summary>
    public static class TrafficAuditRecorder
    {
        [Serializable]
        public class AuditReport
        {
            public string MapName;
            public float RequestRadiusMeters;
            public int TotalLanes;
            public int OutlierLanesOutsideRadius;
            public int TotalTransitions;
            public int SignaledJunctions;
            public int TargetVehicles;
            public int WarmupTicks;
            public int AuditedTicks;
            public float FixedDt;

            // Spawn & routing health
            public float AvgActiveVehicles;
            public float AvgVehiclesOutsideRadiusPercent;
            public int TotalCompletedTrips;
            public float AvgSingleLaneRoutePercent;
            public int DlsLaneChanges;
            public int ParallelMotorbikeSubLaneEvents;

            // Safety & physics integrity
            public int SameLaneRearEndOverlapTicks;
            public float WorstSameLanePenetrationMeters;
            public int JunctionCrossOverlapTicks;
            public int CrossLaneProximityOverlapTicks;
            public int PositionJumpEvents;
            public float MaxPositionJumpMeters;
            public int HeadingSnapEvents;
            public float MaxHeadingSnapDeg;

            // Signal & priority compliance
            public int SignalPhaseTransitions;
            public int JunctionEntriesGreen;
            public int JunctionEntriesYellow;
            public int RedLightViolationsNormal;
            public int RedLightViolationsReckless;
            public int AllRedViolations;

            // State breakdown & deadlock check
            public float PctCruising;
            public float PctApproaching;
            public float PctWaitingSignal;
            public float PctWaitingPriority;
            public float PctBlockedJunction;
            public float PctTraversingJunction;
            public int DeadlockTimeoutHits;
            public int VehiclesStuckOver15sNotAtSignal;

            // Kinematics & performance
            public float MeanSpeedKmh;
            public float P95SpeedKmh;
            public float MaxSpeedKmh;
            public float MeanStepMs;
            public float MaxStepMs;

            // Camera framing verification
            public Vector3 OverviewCameraPos;
            public Vector3 FocusJunctionPos;
            public int FocusJunctionIndex;
            public string FramesDirectory;
            public List<string> SampleAnomalies = new List<string>();
        }

        [MenuItem("OSM2Unity/Record Traffic Audit Video (Hanoi)")]
        public static void RunAuditAndRecordMenu()
        {
            RunAuditAndRecordInternal(isBatchmode: false);
        }

        public static void RunAuditAndRecordBatchmode()
        {
            RunAuditAndRecordInternal(isBatchmode: true, fetchHoanKiem500m: false);
        }

        [MenuItem("OSM2Unity/Record Hoan Kiem 500m IRL + Traffic Audit")]
        public static void RunHoanKiem500mAuditMenu()
        {
            RunAuditAndRecordInternal(isBatchmode: false, fetchHoanKiem500m: true);
        }

        public static void RunHoanKiem500mAuditBatchmode()
        {
            RunAuditAndRecordInternal(isBatchmode: true, fetchHoanKiem500m: true);
        }

        private static void RunAuditAndRecordInternal(bool isBatchmode, bool fetchHoanKiem500m = false)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string outDir = Path.Combine(projectRoot, "TestResults", "TrafficAudit");
            string framesDir = Path.Combine(outDir, "frames");
            if (Directory.Exists(framesDir)) Directory.Delete(framesDir, true);
            Directory.CreateDirectory(framesDir);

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
                    string osmPath = Path.Combine(projectRoot, "TestData", "OSM", "hanoi_hoankiem_r200.osm");
                    var parser = new OsmToRoadNetworkParser();
                    data = parser.ParseFile(osmPath, new GeoAreaRequest(21.028511, 105.854444, 200f, true, true));
                    mapName = "hanoi_hoankiem_r200.osm";
                }
            }

            Debug.Log($"[TrafficAuditRecorder] Loaded map: {mapName} | Segments={data.Segments.Count}, Lanes={data.Lanes.Count}, Junctions={data.Junctions.Count}, Water={data.WaterBodies?.Count ?? 0}, Land={data.LandAreas?.Count ?? 0}, Trees={data.Trees?.Count ?? 0}");

            // 2. Build clean 3D scene with roads, markings, buildings, water, parks, ground, and trees
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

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

            var camObj = new GameObject("AuditCamera");
            camObj.tag = "MainCamera";
            var cam = camObj.AddComponent<Camera>();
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
            float outlierThreshSq = (reqRadius * 1.2f) * (reqRadius * 1.2f);
            int outlierLanes = 0;
            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                float3 mid = (graph.Lanes[l].EntryPosition + graph.Lanes[l].ExitPosition) * 0.5f;
                if (mid.x * mid.x + mid.z * mid.z > outlierThreshSq) outlierLanes++;
            }

            // Warmup 60 ticks (2 seconds) so vehicles accelerate into realistic flow
            for (int w = 0; w < warmupTicks; w++)
            {
                engine.Step(fixedDt);
            }

            int focusJuncIdx = PickBusiestSignaledJunction(graph, engine.State, reqRadius);
            Vector3 focusJuncPos = focusJuncIdx >= 0 ? (Vector3)graph.Junctions[focusJuncIdx].Position : Vector3.zero;
            int focusStreetLane = PickBusyMultiLaneInCore(graph, engine.State, reqRadius);

            // RenderTexture setup for 1280x720 capture
            const int width = 1280;
            const int height = 720;
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 2;
            rt.Create();
            var readTex = new Texture2D(width, height, TextureFormat.RGB24, false);
            cam.targetTexture = rt;

            // Tracking arrays for frame-to-frame audit
            int cap = engine.State.Capacity;
            var prevActive = new byte[cap];
            var prevTripId = new uint[cap];
            var prevLane = new int[cap];
            var prevTrans = new int[cap];
            var prevPos = new float3[cap];
            var prevFwd = new float3[cap];
            var prevLightColor = new byte[math.max(1, graph.SignaledJunctionCount)];
            var prevLightPhase = new int[math.max(1, graph.SignaledJunctionCount)];
            var prevBlockTimer = new float[cap];
            var stuckNotAtSignalFlagged = new bool[cap];

            SnapshotPrevState(engine, prevActive, prevTripId, prevLane, prevTrans, prevPos, prevFwd, prevLightColor, prevLightPhase, prevBlockTimer);

            var report = new AuditReport
            {
                MapName = mapName,
                RequestRadiusMeters = reqRadius,
                TotalLanes = graph.Lanes.Length,
                OutlierLanesOutsideRadius = outlierLanes,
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

            long totalActiveSamples = 0;
            long totalOutsideSamples = 0;
            long totalSingleLaneRouteSamples = 0;
            long[] stateCounts = new long[6];
            var allSpeedsKmh = new List<float>(auditTicks * targetVehicles);
            double sumStepMs = 0.0;
            int stuckNotAtSignalCount = 0;

            try
            {
                for (int tick = 0; tick < auditTicks; tick++)
                {
                    engine.Step(fixedDt);

                    var st = engine.State;
                    float stepMs = engine.Metrics.LastStepDurationMs;
                    sumStepMs += stepMs;
                    if (stepMs > report.MaxStepMs) report.MaxStepMs = stepMs;

                    // Check signal phase switches
                    for (int s = 0; s < graph.SignaledJunctionCount; s++)
                    {
                        var l = st.JunctionLights[s];
                        if (l.CurrentColor != prevLightColor[s] || l.ActivePhase != prevLightPhase[s])
                        {
                            report.SignalPhaseTransitions++;
                        }
                    }

                    // Per-vehicle telemetry & anomaly checks
                    var activeIds = new List<int>(targetVehicles + 32);
                    for (int v = 0; v < cap; v++)
                    {
                        if (st.Active[v] == 0) continue;
                        activeIds.Add(v);
                        totalActiveSamples++;

                        var kin = st.Kinematics[v];
                        var beh = st.Behavior[v];
                        var hdr = st.RouteHeaders[v];

                        if (hdr.RouteLength <= 1) totalSingleLaneRouteSamples++;
                        if (kin.Position.x * kin.Position.x + kin.Position.z * kin.Position.z > outlierThreshSq)
                            totalOutsideSamples++;

                        if (beh.TransitState < 6) stateCounts[beh.TransitState]++;

                        float kmh = kin.Speed * 3.6f;
                        allSpeedsKmh.Add(kmh);
                        if (kmh > report.MaxSpeedKmh) report.MaxSpeedKmh = kmh;

                        if (beh.BlockTimer >= cfg.DeadlockTimeoutSec - 0.05f && prevBlockTimer[v] < cfg.DeadlockTimeoutSec - 0.05f)
                        {
                            report.DeadlockTimeoutHits++;
                        }

                        if (!stuckNotAtSignalFlagged[v] && beh.WaitTimer >= 15.0f &&
                            beh.TransitState != (byte)VehicleTransitState.WaitingSignal)
                        {
                            stuckNotAtSignalFlagged[v] = true;
                            stuckNotAtSignalCount++;
                            if (report.SampleAnomalies.Count < 25)
                            {
                                report.SampleAnomalies.Add($"[Tick {tick}] Stuck >15s (non-signal): veh={v} type={st.Types[v]} state={(VehicleTransitState)beh.TransitState} lane={kin.LaneIndex} pos=({kin.Position.x:F1},{kin.Position.z:F1})");
                            }
                        }

                        if (prevActive[v] != 0 && prevTripId[v] == beh.TripId)
                        {
                            // Detect DLS mid-lane switch (same segment, no junction traversal)
                            if (prevTrans[v] < 0 && kin.TransitionIndex < 0 && prevLane[v] != kin.LaneIndex &&
                                prevLane[v] >= 0 && kin.LaneIndex >= 0 &&
                                graph.Lanes[prevLane[v]].SegmentIndex == graph.Lanes[kin.LaneIndex].SegmentIndex)
                            {
                                report.DlsLaneChanges++;
                            }

                            // Detect teleport / position jump (> 1.5m in 1/30s = >162 km/h)
                            float disp = math.distance(prevPos[v], kin.Position);
                            if (disp > 1.5f)
                            {
                                report.PositionJumpEvents++;
                                if (disp > report.MaxPositionJumpMeters) report.MaxPositionJumpMeters = disp;
                                if (report.SampleAnomalies.Count < 25)
                                {
                                    report.SampleAnomalies.Add($"[Tick {tick}] Position jump {disp:F2}m: veh={v} prevLane={prevLane[v]}(tr={prevTrans[v]}) -> lane={kin.LaneIndex}(tr={kin.TransitionIndex})");
                                }
                            }

                            // Detect sudden heading snap (> 35 deg in 1/30s)
                            float dot = math.clamp(math.dot(math.normalizesafe(prevFwd[v]), math.normalizesafe(kin.Forward)), -1f, 1f);
                            float angleDeg = math.degrees(math.acos(dot));
                            if (angleDeg > 35f && disp < 1.5f)
                            {
                                report.HeadingSnapEvents++;
                                if (angleDeg > report.MaxHeadingSnapDeg) report.MaxHeadingSnapDeg = angleDeg;
                                if (report.SampleAnomalies.Count < 25)
                                {
                                    report.SampleAnomalies.Add($"[Tick {tick}] Heading snap {angleDeg:F1}deg: veh={v} lane={kin.LaneIndex}(tr={kin.TransitionIndex})");
                                }
                            }

                            // Detect junction entry & audit Traffic Signal compliance
                            if (prevTrans[v] < 0 && kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
                            {
                                var tr = graph.Transitions[kin.TransitionIndex];
                                if (tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length)
                                {
                                    var jd = graph.Junctions[tr.JunctionIndex];
                                    if (jd.ControlKind == TrafficControlKind.TrafficSignal &&
                                        jd.SignalIndex >= 0 && jd.SignalIndex < st.JunctionLights.Length)
                                    {
                                        SignalColor sig = TrafficGraphQueries.GetSignalColorForApproach(st.JunctionLights[jd.SignalIndex], tr.ApproachGroup);
                                        if (sig == SignalColor.Green) report.JunctionEntriesGreen++;
                                        else if (sig == SignalColor.Yellow) report.JunctionEntriesYellow++;
                                        else if (sig == SignalColor.AllRed) report.AllRedViolations++;
                                        else
                                        {
                                            if (beh.RecklessFlag != 0) report.RedLightViolationsReckless++;
                                            else
                                            {
                                                report.RedLightViolationsNormal++;
                                                if (report.SampleAnomalies.Count < 25)
                                                {
                                                    report.SampleAnomalies.Add($"[Tick {tick}] Red-light entry: veh={v} junc={tr.JunctionIndex} speed={kin.Speed:F1}m/s");
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // Same-lane rear-end overlap & parallel motorbike sub-lane audit
                    for (int l = 0; l < graph.Lanes.Length; l++)
                    {
                        int count = st.LaneVehicleCount[l];
                        if (count < 2) continue;
                        int start = st.LaneVehicleStart[l];
                        for (int a = 0; a < count - 1; a++)
                        {
                            var ea = st.SortedLaneVehicles[start + a];
                            for (int b = a + 1; b < count; b++)
                            {
                                var eb = st.SortedLaneVehicles[start + b];
                                float centerDiff = eb.DistanceAlongLane - ea.DistanceAlongLane;
                                if (centerDiff > 14f) break;

                                if ((ea.SubLaneMask & eb.SubLaneMask) != 0)
                                {
                                    float bumperGap = centerDiff - 0.5f * (ea.Length + eb.Length);
                                    if (bumperGap < -0.15f)
                                    {
                                        report.SameLaneRearEndOverlapTicks++;
                                        if (-bumperGap > report.WorstSameLanePenetrationMeters)
                                            report.WorstSameLanePenetrationMeters = -bumperGap;
                                    }
                                    break;
                                }
                                else if (centerDiff < 2.2f)
                                {
                                    report.ParallelMotorbikeSubLaneEvents++;
                                }
                            }
                        }
                    }

                    // Cross-vehicle 3D proximity overlap audit (inside junctions + adjacent/opposing lanes)
                    int actN = activeIds.Count;
                    for (int ia = 0; ia < actN; ia++)
                    {
                        int va = activeIds[ia];
                        var ka = st.Kinematics[va];
                        var sa = VehicleSpec.Get(st.Types[va], engine.Config.Profile);
                        for (int ib = ia + 1; ib < actN; ib++)
                        {
                            int vb = activeIds[ib];
                            var kb = st.Kinematics[vb];
                            if (math.abs(ka.Position.y - kb.Position.y) > 2.5f) continue;

                            float dx = ka.Position.x - kb.Position.x;
                            float dz = ka.Position.z - kb.Position.z;
                            float dSq = dx * dx + dz * dz;
                            if (dSq > 16f) continue;

                            var sb = VehicleSpec.Get(st.Types[vb], engine.Config.Profile);
                            float minRadius = 0.42f * (math.min(sa.Width, sa.Length) + math.min(sb.Width, sb.Length));
                            if (dSq < minRadius * minRadius)
                            {
                                if (ka.TransitionIndex >= 0 || kb.TransitionIndex >= 0)
                                {
                                    report.JunctionCrossOverlapTicks++;
                                }
                                else if (ka.LaneIndex != kb.LaneIndex)
                                {
                                    report.CrossLaneProximityOverlapTicks++;
                                }
                            }
                        }
                    }

                    SnapshotPrevState(engine, prevActive, prevTripId, prevLane, prevTrans, prevPos, prevFwd, prevLightColor, prevLightPhase, prevBlockTimer);

                    // Position camera for 3 cinematic audit shots & render frame to PNG
                    PositionAuditCamera(camObj.transform, tick, auditTicks, overviewStartPos, overviewStartRot, focusJuncPos, focusStreetLane, graph, engine.State);
                    renderer.Render(engine, showSignals: true, targetCamera: cam);
                    cam.Render();

                    RenderTexture.active = rt;
                    readTex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    readTex.Apply(false, false);
                    RenderTexture.active = null;

                    byte[] pngBytes = readTex.EncodeToPNG();
                    File.WriteAllBytes(Path.Combine(framesDir, $"frame_{tick:D04}.png"), pngBytes);
                }
            }
            finally
            {
                cam.targetTexture = null;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(readTex);
            }

            // Finalize aggregate audit stats
            report.AvgActiveVehicles = totalActiveSamples / (float)auditTicks;
            report.AvgVehiclesOutsideRadiusPercent = totalActiveSamples > 0 ? (100f * totalOutsideSamples / totalActiveSamples) : 0f;
            report.AvgSingleLaneRoutePercent = totalActiveSamples > 0 ? (100f * totalSingleLaneRouteSamples / totalActiveSamples) : 0f;
            report.TotalCompletedTrips = engine.Metrics.TotalCompletedTrips;
            report.VehiclesStuckOver15sNotAtSignal = stuckNotAtSignalCount;
            report.MeanStepMs = (float)(sumStepMs / auditTicks);

            if (totalActiveSamples > 0)
            {
                report.PctCruising = 100f * stateCounts[0] / totalActiveSamples;
                report.PctApproaching = 100f * stateCounts[1] / totalActiveSamples;
                report.PctWaitingSignal = 100f * stateCounts[2] / totalActiveSamples;
                report.PctWaitingPriority = 100f * stateCounts[3] / totalActiveSamples;
                report.PctBlockedJunction = 100f * stateCounts[4] / totalActiveSamples;
                report.PctTraversingJunction = 100f * stateCounts[5] / totalActiveSamples;
            }

            if (allSpeedsKmh.Count > 0)
            {
                allSpeedsKmh.Sort();
                double sumSpd = 0;
                for (int i = 0; i < allSpeedsKmh.Count; i++) sumSpd += allSpeedsKmh[i];
                report.MeanSpeedKmh = (float)(sumSpd / allSpeedsKmh.Count);
                report.P95SpeedKmh = allSpeedsKmh[Mathf.Clamp((int)(allSpeedsKmh.Count * 0.95f), 0, allSpeedsKmh.Count - 1)];
            }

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
            TrafficGraphData graph,
            TrafficSimulationState state)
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

        private static int PickBusiestSignaledJunction(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                var jd = graph.Junctions[j];
                if (jd.SignalIndex < 0) continue;
                float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                if (dSq > coreRSq) continue;

                // Score by number of incoming lanes + nearby vehicles + multi-phase signals
                int nearbyVeh = 0;
                int incEnd = jd.IncomingLaneStart + jd.IncomingLaneCount;
                for (int k = jd.IncomingLaneStart; k < incEnd; k++)
                {
                    nearbyVeh += state.LaneVehicleCount[graph.JunctionIncomingLanes[k]];
                }

                float score = jd.PhaseCount * 10f + jd.IncomingLaneCount * 3f + nearbyVeh * 5f - Mathf.Sqrt(dSq) * 0.02f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = j;
                }
            }

            // Fallback: busiest junction of any type near center
            if (best < 0 && graph.Junctions.Length > 0)
            {
                for (int j = 0; j < graph.Junctions.Length; j++)
                {
                    var jd = graph.Junctions[j];
                    float dSq = jd.Position.x * jd.Position.x + jd.Position.z * jd.Position.z;
                    float score = jd.IncomingLaneCount * 4f + jd.TransitionCount - Mathf.Sqrt(dSq) * 0.02f;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }
            }
            return best;
        }

        private static int PickBusyMultiLaneInCore(TrafficGraphData graph, TrafficSimulationState state, float reqRadius)
        {
            int best = -1;
            float bestScore = -1f;
            float coreRSq = (reqRadius * 0.85f) * (reqRadius * 0.85f);

            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                var lane = graph.Lanes[l];
                if (lane.Length < 30f) continue;
                float3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                float dSq = mid.x * mid.x + mid.z * mid.z;
                if (dSq > coreRSq) continue;

                bool multiLane = lane.AdjacentLeftLaneIndex >= 0 || lane.AdjacentRightLaneIndex >= 0;
                float score = (multiLane ? 25f : 0f) + state.LaneVehicleCount[l] * 8f + Mathf.Min(lane.Length, 120f) * 0.2f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = l;
                }
            }
            return best;
        }

        private static void SnapshotPrevState(
            TrafficSimulationEngine engine,
            byte[] prevActive,
            uint[] prevTripId,
            int[] prevLane,
            int[] prevTrans,
            float3[] prevPos,
            float3[] prevFwd,
            byte[] prevLightColor,
            int[] prevLightPhase,
            float[] prevBlockTimer)
        {
            var st = engine.State;
            for (int v = 0; v < st.Capacity; v++)
            {
                prevActive[v] = st.Active[v];
                prevTripId[v] = st.Behavior[v].TripId;
                var k = st.Kinematics[v];
                prevLane[v] = k.LaneIndex;
                prevTrans[v] = k.TransitionIndex;
                prevPos[v] = k.Position;
                prevFwd[v] = k.Forward;
                prevBlockTimer[v] = st.Behavior[v].BlockTimer;
            }
            for (int s = 0; s < engine.Graph.SignaledJunctionCount; s++)
            {
                prevLightColor[s] = st.JunctionLights[s].CurrentColor;
                prevLightPhase[s] = st.JunctionLights[s].ActivePhase;
            }
        }
    }
}
