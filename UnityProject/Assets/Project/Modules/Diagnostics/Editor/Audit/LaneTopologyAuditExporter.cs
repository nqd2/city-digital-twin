using System.IO;
using System.Text;
using Project.Diagnostics.Editor.Recording;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    /// <summary>
    /// Menu, batchmode, and public entry points for lane topology audits and demo recordings.
    /// </summary>
    public static class LaneTopologyAuditExporter
    {
        private static string DefaultOutputDir => RecordingOutputLayout.ResolveOutputDirectory("LaneTopologyAudit");

        [MenuItem("OSM2Unity/Audit Nguyen Trai 400m Lane Topology (No-Texture PNG)")]
        public static void ExportNguyenTrai400mMenu()
        {
            ExportAudit("Assets/Project/Scenes/DemoRoadNetwork.asset", DefaultOutputDir);
        }

        public static void ExportNguyenTrai400mBatchmode()
        {
            string assetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";
            if (!File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath))))
            {
                assetPath = "Assets/Project/Scenes/NguyenTrai400mRoadNetwork.asset";
            }
            ExportAudit(assetPath, DefaultOutputDir);
        }

        public static void ExportNguyenTrai400mAfterBatchmode()
        {
            string assetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";
            string afterDir = DefaultOutputDir + "_after";
            ExportAudit(assetPath, afterDir, pinnedJunctions: new[] { 16, 206, 64, 52 });
        }

        [MenuItem("OSM2Unity/Record No-Texture Audit Angles Demo (1800 Vehicles)")]
        public static void RecordAuditAnglesDemoMenu()
        {
            RecordAuditAnglesDemo("Assets/Project/Scenes/DemoRoadNetwork.asset", texturedScene: false);
        }

        public static void RecordAuditAnglesDemoBatchmode()
        {
            RecordAuditAnglesDemo("Assets/Project/Scenes/DemoRoadNetwork.asset", texturedScene: false);
        }

        [MenuItem("OSM2Unity/Record Textured Audit Angles Demo (1800 Vehicles)")]
        public static void RecordAuditAnglesTexturedDemoMenu()
        {
            RecordAuditAnglesDemo("Assets/Project/Scenes/DemoRoadNetwork.asset", texturedScene: true);
        }

        public static void RecordAuditAnglesTexturedDemoBatchmode()
        {
            RecordAuditAnglesDemo("Assets/Project/Scenes/DemoRoadNetwork.asset", texturedScene: true);
        }

        public static void PatchDemoSceneFootwaysAndRenderBatchmode()
        {
            DemoSceneMaintenanceTools.PatchDemoSceneFootwaysAndRender();
        }

        public static void RebuildAllSidewalksInDemoSceneAndRenderBatchmode()
        {
            DemoSceneMaintenanceTools.RebuildAllSidewalksInDemoSceneAndRender();
        }

        public static void DiagnoseSidewalksAtJunctionsBatchmode()
        {
            DemoSceneMaintenanceTools.DiagnoseSidewalksAtJunctions(DefaultOutputDir);
        }

        public static void DiagnoseShotDisappearancesBatchmode()
        {
            DemoSceneMaintenanceTools.DiagnoseShotDisappearances(DefaultOutputDir);
        }

        public static void RecordAuditAnglesDemo(string roadNetworkAssetPath, bool texturedScene = false)
        {
            AuditAnglesVideoRecorder.Record(roadNetworkAssetPath, texturedScene);
        }

        public static void ExportAudit(string roadNetworkAssetPath, string outputDir, int[] pinnedJunctions = null)
        {
            Directory.CreateDirectory(outputDir);
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(roadNetworkAssetPath);
            if (asset == null || asset.Data == null)
            {
                Debug.LogError($"[LaneTopologyAudit] Could not load RoadNetworkAsset at {roadNetworkAssetPath}");
                return;
            }

            TrafficMapDescriptor desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data);
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 42u;

            using var engine = new TrafficSimulationEngine(
                desc,
                targetVehicleCount: 200,
                globalMaxSpeedMps: 14.0f,
                config: cfg,
                initialCapacity: 512,
                spawnInitialFleet: true);

            TrafficGraphData graph = engine.Graph;
            var analysis = LaneTopologyAnalyzer.Analyze(engine, desc);
            TopDownTopologyRasterizer.ExportImages(graph, analysis, outputDir, pinnedJunctions);
            WriteReport(graph, analysis, roadNetworkAssetPath, outputDir);
        }

        private static void WriteReport(TrafficGraphData graph, LaneTopologyAnalyzer.Analysis analysis,
            string roadNetworkAssetPath, string outputDir)
        {
            var anomalies = analysis.Anomalies;
            var spinEvents = analysis.SpinEvents;
            var sb = new StringBuilder();
            sb.AppendLine($"Asset: {roadNetworkAssetPath}");
            sb.AppendLine($"Lanes: {graph.Lanes.Length}, Junctions: {graph.Junctions.Length}, Transitions: {graph.Transitions.Length}");
            sb.AppendLine($"Static anomalous transitions: {anomalies.Count}");
            sb.AppendLine($"Dynamic spin events (>155 deg or >65 deg excess): {spinEvents.Count}");
            sb.AppendLine();
            sb.AppendLine("=== TOP 25 STATIC ANOMALOUS TRANSITIONS ===");
            for (int i = 0; i < math.min(25, anomalies.Count); i++)
            {
                var a = anomalies[i];
                sb.AppendLine($"#{i + 1} tr={a.TransitionIndex} j={a.JunctionIndex} (in={a.JunctionIncomingCount}, out={a.JunctionOutgoingCount}) " +
                              $"lane {a.FromLane}->{a.ToLane} [{a.TurnType}] exp={a.ExpectedTurnDeg:F0}deg cumYaw={a.CumAbsYawDeg:F0}deg signed={a.SignedYawDeg:F0}deg " +
                              $"entrySnap={a.EntrySnapDeg:F0}deg exitSnap={a.ExitSnapDeg:F0}deg chord={a.Chord:F1}m len={a.CurveLength:F1}m " +
                              $"fwdProj={a.ForwardProj:F1}m tgtProj={a.TargetProj:F1}m pos=({a.MidPos.x:F1},{a.MidPos.z:F1}) | {a.Reason}");
            }
            sb.AppendLine();
            sb.AppendLine("=== TOP 20 DYNAMIC VEHICLE SPIN EVENTS (600 steps) ===");
            for (int i = 0; i < math.min(20, spinEvents.Count); i++)
            {
                var e = spinEvents[i];
                sb.AppendLine($"#{i + 1} veh={e.VehicleId} tr={e.TransitionIndex} j={e.JunctionIndex} lane {e.FromLane}->{e.ToLane} [{e.TurnType}] " +
                              $"exp={e.ExpectedTurnDeg:F0}deg cumAbsYaw={e.CumAbsYawDeg:F0}deg netSigned={e.NetSignedYawDeg:F0}deg " +
                              $"pos=({e.JunctionPos.x:F1},{e.JunctionPos.z:F1}) pts={e.TrailXZ.Count}");
            }

            File.WriteAllText(Path.Combine(outputDir, "audit_report.txt"), sb.ToString());
            Debug.Log($"[LaneTopologyAudit] Done! Static anomalies={anomalies.Count}, Dynamic spins={spinEvents.Count}. Output: {outputDir}");
        }
    }
}
