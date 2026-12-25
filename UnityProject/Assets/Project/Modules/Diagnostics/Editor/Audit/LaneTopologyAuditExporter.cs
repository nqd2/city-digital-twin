using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Geometry.Editor;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Visualization.Camera;
using Project.Visualization.Rendering;
using Project.Visualization.UI;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    /// <summary>
    /// Diagnostic tool that loads the Nguyen Trai 400m RoadNetworkAsset, compiles TrafficGraphData,
    /// audits every junction transition and runs a 600-step live simulation to catch 270-degree /
    /// backtracking / looping turn anomalies, and exports crisp no-texture top-down PNG diagrams + JSON report.
    /// </summary>
    public static class LaneTopologyAuditExporter
    {
        private const string DefaultOutputDir = @"C:\Users\ducnq\.gemini\antigravity\brain\edc0d542-2406-4dbb-87be-6acf7f333b53\scratch\lane_audit";

        private struct TransitionAudit
        {
            public int TransitionIndex;
            public int JunctionIndex;
            public int FromLane;
            public int ToLane;
            public TurnKind TurnType;
            public float Chord;
            public float CurveLength;
            public float ForwardProj;
            public float TargetProj;
            public float ExpectedTurnDeg;
            public float EntrySnapDeg;
            public float ExitSnapDeg;
            public float CumAbsYawDeg;
            public float SignedYawDeg;
            public float3 MidPos;
            public int JunctionIncomingCount;
            public int JunctionOutgoingCount;
            public string Reason;
        }

        private struct DynamicSpinEvent
        {
            public int VehicleId;
            public int TransitionIndex;
            public int JunctionIndex;
            public int FromLane;
            public int ToLane;
            public TurnKind TurnType;
            public float CumAbsYawDeg;
            public float NetSignedYawDeg;
            public float ExpectedTurnDeg;
            public List<float2> TrailXZ;
            public float3 JunctionPos;
        }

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
            const string demoScenePath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
            const string assetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(assetPath);
            if (asset == null || asset.Data == null)
            {
                Debug.LogError("[LaneTopologyAudit] Missing DemoRoadNetwork.asset");
                return;
            }

            EditorSceneManager.OpenScene(demoScenePath, OpenSceneMode.Single);
            var gen = new RoadGeometryGenerator();
            int updated = gen.RebuildClippedFootways(asset.Data);
            Debug.Log($"[LaneTopologyAudit] Rebuilt and clipped {updated} Footway/Cycleway objects in {demoScenePath}.");
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), demoScenePath);

            // Re-render textured demo video to visually verify Shot 3 (10s) and Shot 4 (13s)
            RecordAuditAnglesDemo(assetPath, texturedScene: true);
        }

        public static void RebuildAllSidewalksInDemoSceneAndRenderBatchmode()
        {
            const string demoScenePath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
            const string assetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(assetPath);
            if (asset == null || asset.Data == null)
            {
                Debug.LogError("[LaneTopologyAudit] Missing DemoRoadNetwork.asset");
                return;
            }

            EditorSceneManager.OpenScene(demoScenePath, OpenSceneMode.Single);
            var root = GameObject.Find(RoadGeometryGenerator.DefaultRootName);
            if (root == null)
            {
                Debug.LogError("[LaneTopologyAudit] Could not find [GeneratedRoadNetwork] root in demo scene.");
                return;
            }

            // (a) Permanently repair SatelliteChunk_0_0..1_1 materials & re-bake T_OsmGroundMask_Active.png
            float satMinX = float.MaxValue, satMaxX = float.MinValue;
            float satMinZ = float.MaxValue, satMaxZ = float.MinValue;
            var satMaterials = new List<Material>(4);
            int repairedChunks = 0;
            Shader satShader = Shader.Find("Hanoi/SatelliteGround");

            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    string chunkName = $"SatelliteChunk_{r}_{c}";
                    string matPath = $"Assets/Project/Hanoi/Materials/SatelliteChunks/M_SatChunk_{r}_{c}.mat";
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                    if (mat != null)
                    {
                        if (satShader != null && (mat.shader == null || !mat.shader.isSupported || mat.shader.name == "Hidden/InternalErrorShader"))
                        {
                            mat.shader = satShader;
                        }
                        satMaterials.Add(mat);
                    }
                    else
                    {
                        Debug.LogWarning($"[LaneTopologyAudit] Missing satellite chunk material at {matPath}");
                    }

                    Transform chunkTr = root.transform.Find($"Environment/BaseGroundPlane_Satellite/{chunkName}")
                        ?? GameObject.Find(chunkName)?.transform;
                    if (chunkTr == null)
                    {
                        Debug.LogWarning($"[LaneTopologyAudit] Could not find {chunkName} in {demoScenePath}");
                        continue;
                    }

                    var mr = chunkTr.GetComponent<MeshRenderer>();
                    if (mr != null && mat != null)
                    {
                        mr.sharedMaterials = new[] { mat };
                        EditorUtility.SetDirty(mr);
                        repairedChunks++;
                    }

                    var mf = chunkTr.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null)
                    {
                        Bounds lb = mf.sharedMesh.bounds;
                        Vector3[] corners =
                        {
                            new Vector3(lb.min.x, lb.center.y, lb.min.z),
                            new Vector3(lb.max.x, lb.center.y, lb.min.z),
                            new Vector3(lb.max.x, lb.center.y, lb.max.z),
                            new Vector3(lb.min.x, lb.center.y, lb.max.z)
                        };
                        for (int k = 0; k < corners.Length; k++)
                        {
                            Vector3 w = chunkTr.TransformPoint(corners[k]);
                            if (w.x < satMinX) satMinX = w.x;
                            if (w.x > satMaxX) satMaxX = w.x;
                            if (w.z < satMinZ) satMinZ = w.z;
                            if (w.z > satMaxZ) satMaxZ = w.z;
                        }
                    }
                    else if (mr != null)
                    {
                        Bounds wb = mr.bounds;
                        satMinX = Mathf.Min(satMinX, wb.min.x);
                        satMaxX = Mathf.Max(satMaxX, wb.max.x);
                        satMinZ = Mathf.Min(satMinZ, wb.min.z);
                        satMaxZ = Mathf.Max(satMaxZ, wb.max.z);
                    }
                }
            }

            if (satMaxX <= satMinX || satMaxZ <= satMinZ)
            {
                // Fallback to existing _MaskBounds on first loaded chunk material if chunk meshes were unavailable
                if (satMaterials.Count > 0 && satMaterials[0].HasProperty("_MaskBounds"))
                {
                    Vector4 mb = satMaterials[0].GetVector("_MaskBounds");
                    if (mb.z > 1e-6f && mb.w > 1e-6f)
                    {
                        satMinX = mb.x;
                        satMinZ = mb.y;
                        satMaxX = mb.x + 1f / mb.z;
                        satMaxZ = mb.y + 1f / mb.w;
                    }
                }
            }

            if (satMaxX > satMinX && satMaxZ > satMinZ)
            {
                Vector3 sw = new Vector3(satMinX, 0f, satMinZ);
                Vector3 ne = new Vector3(satMaxX, 0f, satMaxZ);
                Texture2D osmMaskTex = OsmGroundMaskGenerator.Generate(asset.Data, sw, ne, persistAsset: true);
                Vector4 maskBounds = OsmGroundMaskGenerator.ComputeMaskBoundsVector(sw, ne);

                for (int i = 0; i < satMaterials.Count; i++)
                {
                    var mat = satMaterials[i];
                    if (osmMaskTex != null && mat.HasProperty("_OsmMaskMap")) mat.SetTexture("_OsmMaskMap", osmMaskTex);
                    if (mat.HasProperty("_MaskBounds")) mat.SetVector("_MaskBounds", maskBounds);
                    EditorUtility.SetDirty(mat);
                }
                AssetDatabase.SaveAssets();
                Debug.Log($"[LaneTopologyAudit] Repaired {repairedChunks}/4 SatelliteChunk renderers, rebaked {OsmGroundMaskGenerator.SavedMaskAssetPath} bounds=({satMinX:F1},{satMinZ:F1})..({satMaxX:F1},{satMaxZ:F1}), updated {satMaterials.Count}/4 M_SatChunk materials.");
            }
            else
            {
                Debug.LogWarning("[LaneTopologyAudit] Could not determine satellite chunk bounds; skipped T_OsmGroundMask_Active.png rebake.");
            }

            // (b) Regenerate StreetBuildings FIRST and scatter pocket trees under Environment
            var oldInfill = root.transform.Find("StreetBuildings");
            if (oldInfill != null) UnityEngine.Object.DestroyImmediate(oldInfill.gameObject);

            var infillGen = new StreetLotInfillGenerator
            {
                EnableServiceAlleyInfill = true,
                EnableInteriorBlockInfill = true
            };
            var newInfill = infillGen.Generate(
                asset.Data,
                root.transform,
                baseElevationY: SidewalkAndKerbGenerator.KerbHeight,
                hasSidewalks: true);

            Transform envRoot = root.transform.Find("Environment");
            if (envRoot == null)
            {
                var envGo = new GameObject("Environment");
                envGo.transform.SetParent(root.transform, false);
                envRoot = envGo.transform;
            }
            var oldPocketTrees = envRoot.Find("PocketTrees");
            if (oldPocketTrees != null) UnityEngine.Object.DestroyImmediate(oldPocketTrees.gameObject);

            var treeGen = new TreeScatterGenerator();
            var pocketTreesObj = treeGen.GeneratePocketTrees(infillGen.PocketGreenSpots, envRoot);
            int pocketChunkCount = pocketTreesObj != null ? pocketTreesObj.transform.childCount : 0;
            Debug.Log($"[LaneTopologyAudit] Regenerated StreetBuildings and scattered PocketTrees from {infillGen.PocketGreenSpots.Count} pocket spots into {pocketChunkCount} chunk(s).");

            // (c) Rebuild tapered vehicular roads + markings AND clipped footways/cycleways
            var roadGen = new RoadGeometryGenerator();
            int taperedRoads = roadGen.RebuildTaperedRoadsAndMarkings(asset.Data, root);
            int clippedFw = roadGen.RebuildClippedFootways(asset.Data, root);
            Debug.Log($"[LaneTopologyAudit] Rebuilt {taperedRoads} tapered road ribbon(s) + markings and clipped {clippedFw} Footway/Cycleway objects.");

            // (d) Collect updated StreetBuildings rotated XZ obstacles and regenerate Sidewalks
            var extraObstacles = new List<SidewalkAndKerbGenerator.ObstacleFootprint>();
            var infillRoot = newInfill != null ? newInfill.transform : root.transform.Find("StreetBuildings");
            if (infillRoot != null)
            {
                foreach (var mr in infillRoot.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null) continue;
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    Bounds lb = mf.sharedMesh.bounds;
                    Transform tr = mr.transform;
                    Vector3[] localCorners =
                    {
                        new Vector3(lb.min.x, 0f, lb.min.z),
                        new Vector3(lb.max.x, 0f, lb.min.z),
                        new Vector3(lb.max.x, 0f, lb.max.z),
                        new Vector3(lb.min.x, 0f, lb.max.z)
                    };
                    var poly = new Vector2[4];
                    Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 max = new Vector2(float.MinValue, float.MinValue);
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 w = tr.TransformPoint(localCorners[i]);
                        Vector2 p = new Vector2(w.x, w.z);
                        poly[i] = p;
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                    extraObstacles.Add(new SidewalkAndKerbGenerator.ObstacleFootprint { Min = min, Max = max, PolyXZ = poly });
                }
            }

            var oldSw = root.transform.Find("Sidewalks");
            if (oldSw != null) UnityEngine.Object.DestroyImmediate(oldSw.gameObject);

            var swGen = new SidewalkAndKerbGenerator { GenerateColliders = true };
            var newSw = swGen.Generate(asset.Data, root.transform, extraObstacles);
            int streetBuildingCount = infillRoot != null ? infillRoot.GetComponentsInChildren<BuildingVariant>(true).Length : 0;
            int walkVerts = newSw?.transform.Find("Street_Sidewalks")?.GetComponent<MeshFilter>()?.sharedMesh?.vertexCount ?? 0;
            int kerbVerts = newSw?.transform.Find("Street_Kerbs")?.GetComponent<MeshFilter>()?.sharedMesh?.vertexCount ?? 0;
            int apronVerts = newSw?.transform.Find("Street_CornerAprons")?.GetComponent<MeshFilter>()?.sharedMesh?.vertexCount ?? 0;
            Debug.Log($"[LaneTopologyAudit] Rebuilt ALL sidewalks with StreetBuildings={streetBuildingCount} ({extraObstacles.Count} renderer obstacles): Street_Sidewalks={walkVerts} verts, Street_Kerbs={kerbVerts} verts, Street_CornerAprons={apronVerts} verts.");

            // (e) Save TrafficSimulationDemo.unity and render 720-frame textured audit video
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), demoScenePath);

            RecordAuditAnglesDemo(assetPath, texturedScene: true);
        }

        public static void DiagnoseSidewalksAtJunctionsBatchmode()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/DemoRoadNetwork.asset");
            var data = asset.Data;
            EditorSceneManager.OpenScene("Assets/Project/Scenes/TrafficSimulationDemo.unity", OpenSceneMode.Single);

            Vector2[] targets = { new Vector2(96.3f, 246.7f), new Vector2(-131.6f, -237.4f) };
            string[] names = { "J#206", "J#64" };

            var sb = new StringBuilder();
            for (int t = 0; t < targets.Length; t++)
            {
                sb.AppendLine($"=== {names[t]} ({targets[t].x:F1}, {targets[t].y:F1}) ===");
                foreach (var j in data.Junctions)
                {
                    Vector2 jp = new Vector2(j.Position.x, j.Position.z);
                    if (Vector2.Distance(jp, targets[t]) < 16f)
                    {
                        sb.AppendLine($"  Junction id={j.JunctionId} layer={j.Layer} pos=({jp.x:F1},{jp.y:F1}) segs={j.ConnectedSegmentIds.Count}");
                        foreach (var sid in j.ConnectedSegmentIds)
                        {
                            if (data.TryGetSegment(sid, out var s))
                                sb.AppendLine($"    seg={sid} class={s.RoadClass} layer={s.Layer} w={s.TotalWidth:F2} fw={s.ForwardWidth:F2} bw={s.BackwardWidth:F2} oneway={s.Oneway} pts={s.Polyline.Length} p0=({s.Polyline[0].x:F1},{s.Polyline[0].z:F1}) pEnd=({s.Polyline[s.Polyline.Length - 1].x:F1},{s.Polyline[s.Polyline.Length - 1].z:F1})");
                        }
                    }
                }
            }

            var swObj = GameObject.Find("Street_Sidewalks");
            var kbObj = GameObject.Find("Street_Kerbs");
            sb.AppendLine($"\nScene Street_Sidewalks={(swObj != null ? swObj.GetComponent<MeshFilter>().sharedMesh.vertexCount.ToString() : "NULL")} verts");
            sb.AppendLine($"Scene Street_Kerbs={(kbObj != null ? kbObj.GetComponent<MeshFilter>().sharedMesh.vertexCount.ToString() : "NULL")} verts");

            // Check if ANY vertex of Street_Sidewalks lies right inside J#206 or J#64 side-street mouths
            if (swObj != null)
            {
                var mesh = swObj.GetComponent<MeshFilter>().sharedMesh;
                var verts = mesh.vertices;
                for (int t = 0; t < targets.Length; t++)
                {
                    int nearCount = 0;
                    for (int i = 0; i < verts.Length; i++)
                    {
                        Vector2 p = new Vector2(verts[i].x, verts[i].z);
                        if (Vector2.Distance(p, targets[t]) < 10f) nearCount++;
                    }
                    sb.AppendLine($"Existing Street_Sidewalks verts within 10m of {names[t]}: {nearCount}");
                }
            }

            // Now regenerate sidewalks in memory with current SidewalkAndKerbGenerator and compare!
            var tempRoot = new GameObject("TempSidewalkCheck");
            var swGen = new SidewalkAndKerbGenerator { GenerateColliders = false };
            var newSw = swGen.Generate(data, tempRoot.transform);
            if (newSw != null)
            {
                var newMesh = newSw.transform.Find("Street_Sidewalks")?.GetComponent<MeshFilter>()?.sharedMesh;
                sb.AppendLine($"Freshly generated Street_Sidewalks={(newMesh != null ? newMesh.vertexCount.ToString() : "NULL")} verts");
                if (newMesh != null)
                {
                    var verts = newMesh.vertices;
                    for (int t = 0; t < targets.Length; t++)
                    {
                        int nearCount = 0;
                        for (int i = 0; i < verts.Length; i++)
                        {
                            Vector2 p = new Vector2(verts[i].x, verts[i].z);
                            if (Vector2.Distance(p, targets[t]) < 10f) nearCount++;
                        }
                        sb.AppendLine($"Fresh Street_Sidewalks verts within 10m of {names[t]}: {nearCount}");
                    }
                }
            }
            UnityEngine.Object.DestroyImmediate(tempRoot);

            string outPath = Path.Combine(DefaultOutputDir, "sidewalk_diag.txt");
            Directory.CreateDirectory(DefaultOutputDir);
            File.WriteAllText(outPath, sb.ToString());
            Debug.Log($"[LaneTopologyAudit] Wrote sidewalk diag to {outPath}");
        }

        public static void DiagnoseShotDisappearancesBatchmode()
        {
            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>("Assets/Project/Scenes/DemoRoadNetwork.asset");
            TrafficMapDescriptor desc = OsmRoadNetworkMapAdapter.ToMapDescriptor(asset.Data);
            var cfg = TrafficConfig.Default;
            cfg.RandomSeed = 42u;
            cfg.EnableAdaptiveSignals = true;
            cfg.EnableDynamicLaneSelection = true;
            cfg.EnableCongestionRouting = true;

            int[] targetJunctions = { 16, 206, 64, 52, 58 };
            var sb = new StringBuilder();

            using var engine = new TrafficSimulationEngine(desc, 1800, 14.0f, cfg, 2200, true);
            var graph = engine.Graph;

            sb.AppendLine("=== JUNCTION TOPOLOGY CHECK ===");
            foreach (int jIdx in targetJunctions)
            {
                var j = graph.Junctions[jIdx];
                sb.AppendLine($"\nJunction #{jIdx} pos=({j.Position.x:F1},{j.Position.z:F1}) inc={j.IncomingLaneCount} tr={j.TransitionCount} sig={j.SignalIndex}");
                for (int k = 0; k < j.IncomingLaneCount; k++)
                {
                    int lIdx = graph.JunctionIncomingLanes[j.IncomingLaneStart + k];
                    var l = graph.Lanes[lIdx];
                    sb.AppendLine($"  IN  lane={lIdx} len={l.Length:F2}m tr={l.TransitionCount} flags={(LaneFlags)l.Flags} p0=({l.EntryPosition.x:F1},{l.EntryPosition.z:F1}) p1=({l.ExitPosition.x:F1},{l.ExitPosition.z:F1})");
                }
                for (int k = 0; k < desc.Junctions[jIdx].OutgoingLaneIds.Count; k++)
                {
                    string lid = desc.Junctions[jIdx].OutgoingLaneIds[k];
                    for (int lIdx = 0; lIdx < desc.Lanes.Count; lIdx++)
                    {
                        if (desc.Lanes[lIdx].LaneId == lid)
                        {
                            var l = graph.Lanes[lIdx];
                            sb.AppendLine($"  OUT lane={lIdx} len={l.Length:F2}m tr={l.TransitionCount} flags={(LaneFlags)l.Flags}");
                            break;
                        }
                    }
                }
            }

            // Check camera vs lane visibility + track ALL despawns/vanishes during warmup + 720 frames
            int cap = engine.State.Capacity;
            var prevActive = new byte[cap];
            var prevLane = new int[cap];
            var prevTrans = new int[cap];
            var prevPos = new float3[cap];
            var prevVis = new byte[cap];
            var prevDest = new int[cap];
            var prevStep = new int[cap];
            var prevRouteLen = new int[cap];

            int[] despawnNearJunc = new int[targetJunctions.Length];
            int[] despawnPlannedNeg = new int[targetJunctions.Length];
            int[] despawnMidMapNonExit = new int[targetJunctions.Length];
            int[] vehiclesSeenInShot = new int[targetJunctions.Length];
            int[] invisibleActive = new int[1];

            for (int tick = 0; tick < 90 + 720; tick++)
            {
                var st = engine.State;
                for (int v = 0; v < cap; v++)
                {
                    prevActive[v] = st.Active[v];
                    prevLane[v] = st.Kinematics[v].LaneIndex;
                    prevTrans[v] = st.Kinematics[v].TransitionIndex;
                    prevPos[v] = st.Kinematics[v].Position;
                    prevVis[v] = st.InstanceVisible[v];
                    prevDest[v] = st.RouteHeaders[v].DestinationLaneIndex;
                    prevStep[v] = st.RouteHeaders[v].CurrentStep;
                    prevRouteLen[v] = st.RouteHeaders[v].RouteLength;
                }

                engine.Step(1f / 30f);

                int shotIdx = (tick - 90) / 120 - 1; // 0..4 for j16,206,64,52,58
                for (int v = 0; v < cap; v++)
                {
                    if (st.Active[v] != 0 && st.InstanceVisible[v] == 0) invisibleActive[0]++;

                    if (prevActive[v] != 0 && st.Active[v] == 0)
                    {
                        float3 p = prevPos[v];
                        bool isExit = (graph.Lanes[prevLane[v]].Flags & (byte)LaneFlags.BoundaryExit) != 0;
                        bool isPlannedNeg = st.Behavior[v].PlannedTransitionIndex < 0;
                        for (int ji = 0; ji < targetJunctions.Length; ji++)
                        {
                            float3 jp = graph.Junctions[targetJunctions[ji]].Position;
                            if (math.distance(p.xz, jp.xz) <= 35f)
                            {
                                despawnNearJunc[ji]++;
                                if (isPlannedNeg) despawnPlannedNeg[ji]++;
                                if (!isExit) despawnMidMapNonExit[ji]++;
                                if (despawnNearJunc[ji] <= 5)
                                    sb.AppendLine($"  VANISH tick={tick} j=#{targetJunctions[ji]} v={v} lane={prevLane[v]} dest={prevDest[v]} step={prevStep[v]}/{prevRouteLen[v]} trans={prevTrans[v]} plannedTr={st.Behavior[v].PlannedTransitionIndex} isExit={isExit} flags={(LaneFlags)graph.Lanes[prevLane[v]].Flags} pos=({p.x:F1},{p.z:F1})");
                            }
                        }
                    }

                    if (tick >= 90 && shotIdx >= 0 && shotIdx < targetJunctions.Length && st.Active[v] != 0)
                    {
                        float3 jp = graph.Junctions[targetJunctions[shotIdx]].Position;
                        if (math.distance(st.Kinematics[v].Position.xz, jp.xz) <= 35f)
                            vehiclesSeenInShot[shotIdx]++;
                    }
                }
            }

            sb.AppendLine("\n=== SUMMARY ===");
            sb.AppendLine($"Active-but-invisible samples: {invisibleActive[0]}");
            sb.AppendLine($"Total BoundaryExit lanes: {graph.BoundaryExitLanes.Length}, BoundaryEntry: {graph.BoundaryEntryLanes.Length}, Drivable: {graph.DrivableLanes.Length}");
            sb.AppendLine($"Total completed trips: {engine.Metrics.TotalCompletedTrips}");
            int midMapExits = 0;
            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                if ((graph.Lanes[l].Flags & (byte)LaneFlags.BoundaryExit) != 0 && l < graph.Lanes.Length)
                {
                    if (math.length(graph.Lanes[l].ExitPosition.xz) < 300f) midMapExits++;
                }
            }
            sb.AppendLine($"BoundaryExit lanes within 300m of origin: {midMapExits}");
            for (int ji = 0; ji < targetJunctions.Length; ji++)
            {
                sb.AppendLine($"Junction #{targetJunctions[ji]}: despawnsNear={despawnNearJunc[ji]}, plannedTr<0={despawnPlannedNeg[ji]}, nonExitDespawn={despawnMidMapNonExit[ji]}, vehSamplesInShot={vehiclesSeenInShot[ji]}");
            }

            // Also check global despawn stats across whole map (all lanes)
            string outPath = Path.Combine(DefaultOutputDir, "vanish_diag.txt");
            Directory.CreateDirectory(DefaultOutputDir);
            File.WriteAllText(outPath, sb.ToString());
            Debug.Log($"[LaneTopologyAudit] Wrote vanish diagnostic to {outPath}");
        }

        public static void RecordAuditAnglesDemo(string roadNetworkAssetPath, bool texturedScene = false)
        {
            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string outDir = Path.Combine(repoRoot, "TestResults", "LaneAudit");
            string framesDir = Path.Combine(outDir, texturedScene ? "frames_textured" : "frames");
            if (Directory.Exists(framesDir)) Directory.Delete(framesDir, true);
            Directory.CreateDirectory(framesDir);

            var asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(roadNetworkAssetPath);
            if (asset == null || asset.Data == null)
            {
                Debug.LogError($"[LaneTopologyAudit] Could not load RoadNetworkAsset at {roadNetworkAssetPath}");
                return;
            }

            Camera cam;
            GameObject camObj;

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

                cam = Camera.main ?? UnityEngine.Object.FindObjectOfType<Camera>();
                if (cam == null)
                {
                    camObj = new GameObject("AuditTexturedCamera");
                    camObj.tag = "MainCamera";
                    cam = camObj.AddComponent<Camera>();
                    cam.clearFlags = CameraClearFlags.Skybox;
                }
                else
                {
                    camObj = cam.gameObject;
                }
                cam.fieldOfView = 52f;
                cam.nearClipPlane = 0.5f;
                cam.farClipPlane = 3000f;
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

                camObj = new GameObject("AuditWireframeCamera");
                camObj.tag = "MainCamera";
                cam = camObj.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.07f, 0.10f, 1f);
                cam.fieldOfView = 52f;
                cam.nearClipPlane = 0.5f;
                cam.farClipPlane = 2500f;
            }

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

            const int width = 1280;
            const int height = 720;
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 4;
            rt.Create();
            var readTex = new Texture2D(width, height, TextureFormat.RGB24, false);
            cam.targetTexture = rt;

            int maxObservedActive = 0;
            try
            {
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
                    cam.Render();

                    RenderTexture.active = rt;
                    readTex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    readTex.Apply(false, false);
                    RenderTexture.active = null;

                    File.WriteAllBytes(Path.Combine(framesDir, $"frame_{frame:D04}.png"), readTex.EncodeToPNG());
                }
            }
            finally
            {
                cam.targetTexture = null;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(readTex);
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

            // 1. Static audit of all transitions
            var anomalies = new List<TransitionAudit>();
            var anomalousTransitionSet = new HashSet<int>();
            int totalTransitions = graph.Transitions.Length;

            for (int t = 0; t < totalTransitions; t++)
            {
                LaneTransition tr = graph.Transitions[t];
                if (tr.FromLaneIndex < 0 || tr.ToLaneIndex < 0 || tr.CurvePointCount < 2) continue;

                LaneData src = graph.Lanes[tr.FromLaneIndex];
                LaneData dst = graph.Lanes[tr.ToLaneIndex];

                float3 p0 = graph.TransitionCurvePoints[tr.CurvePointStart];
                float3 p3 = graph.TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1];
                float3 f0 = math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z), new float3(0f, 0f, 1f));
                float3 f1 = math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z), new float3(0f, 0f, 1f));
                float3 delta = p3 - p0;
                delta.y = 0f;
                float chord = math.length(delta);
                float fwdProj = math.dot(delta, f0);
                float tgtProj = math.dot(delta, f1);
                float expectedSigned = SignedAngleXZDeg(f0, f1);

                float cumAbs = 0f;
                float signedSum = 0f;
                float entrySnap = 0f;
                float exitSnap = 0f;
                float3 prevDir = f0;
                bool firstSeg = true;

                for (int p = 0; p < tr.CurvePointCount - 1; p++)
                {
                    float3 seg = graph.TransitionCurvePoints[tr.CurvePointStart + p + 1] - graph.TransitionCurvePoints[tr.CurvePointStart + p];
                    seg.y = 0f;
                    if (math.lengthsq(seg) < 1e-4f) continue;
                    float3 dir = math.normalize(seg);
                    float stepSigned = SignedAngleXZDeg(prevDir, dir);
                    if (firstSeg)
                    {
                        entrySnap = math.abs(stepSigned);
                        firstSeg = false;
                    }
                    cumAbs += math.abs(stepSigned);
                    signedSum += stepSigned;
                    prevDir = dir;
                }

                float finalSigned = SignedAngleXZDeg(prevDir, f1);
                exitSnap = math.abs(finalSigned);
                cumAbs += exitSnap;
                signedSum += finalSigned;

                // Flag anomalies: large excess rotation (> 45 deg above expected), wrong-way entry/exit snap (> 75 deg),
                // backtracking (fwdProj < -0.5 or tgtProj < -0.5 with non-trivial chord), or unexpected U-turn
                float excessYaw = cumAbs - math.abs(expectedSigned);
                var reasons = new List<string>();
                if (cumAbs > 150f && (TurnKind)tr.TurnType != TurnKind.UTurn) reasons.Add($"cumYaw={cumAbs:F0}deg");
                if (excessYaw > 55f) reasons.Add($"excessYaw={excessYaw:F0}deg");
                if (entrySnap > 75f) reasons.Add($"entrySnap={entrySnap:F0}deg");
                if (exitSnap > 75f) reasons.Add($"exitSnap={exitSnap:F0}deg");
                if (fwdProj < -0.75f) reasons.Add($"fwdProj={fwdProj:F1}m");
                if (tgtProj < -0.75f) reasons.Add($"tgtProj={tgtProj:F1}m");
                if ((TurnKind)tr.TurnType == TurnKind.UTurn) reasons.Add("UTurn");

                if (reasons.Count > 0)
                {
                    int incCount = 0;
                    int outCount = 0;
                    if (tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length)
                    {
                        incCount = graph.Junctions[tr.JunctionIndex].IncomingLaneCount;
                        outCount = desc.Junctions[tr.JunctionIndex].OutgoingLaneIds.Count;
                    }
                    float3 mid = (p0 + p3) * 0.5f;
                    anomalies.Add(new TransitionAudit
                    {
                        TransitionIndex = t,
                        JunctionIndex = tr.JunctionIndex,
                        FromLane = tr.FromLaneIndex,
                        ToLane = tr.ToLaneIndex,
                        TurnType = (TurnKind)tr.TurnType,
                        Chord = chord,
                        CurveLength = tr.CurveLength,
                        ForwardProj = fwdProj,
                        TargetProj = tgtProj,
                        ExpectedTurnDeg = expectedSigned,
                        EntrySnapDeg = entrySnap,
                        ExitSnapDeg = exitSnap,
                        CumAbsYawDeg = cumAbs,
                        SignedYawDeg = signedSum,
                        MidPos = mid,
                        JunctionIncomingCount = incCount,
                        JunctionOutgoingCount = outCount,
                        Reason = string.Join(", ", reasons)
                    });
                    anomalousTransitionSet.Add(t);
                }
            }

            // 2. Dynamic simulation audit (600 steps @ 30 Hz = 20s): catch real vehicle 270-deg spins!
            int cap = engine.State.Capacity;
            var prevActive = new bool[cap];
            var prevTr = new int[cap];
            var prevFwd = new float3[cap];
            var trCumAbs = new float[cap];
            var trSigned = new float[cap];
            var trTrails = new List<float2>[cap];
            var spinEvents = new List<DynamicSpinEvent>();

            for (int v = 0; v < cap; v++)
            {
                prevTr[v] = -1;
                trTrails[v] = new List<float2>(32);
            }

            for (int step = 0; step < 600; step++)
            {
                engine.Step(1f / 30f);
                var st = engine.State;
                for (int v = 0; v < cap; v++)
                {
                    bool act = st.Active[v] != 0;
                    if (!act)
                    {
                        prevActive[v] = false;
                        prevTr[v] = -1;
                        trTrails[v].Clear();
                        continue;
                    }

                    var kin = st.Kinematics[v];
                    float3 curFwd = math.normalizesafe(new float3(kin.Forward.x, 0f, kin.Forward.z), new float3(0f, 0f, 1f));

                    if (prevActive[v])
                    {
                        if (kin.TransitionIndex >= 0)
                        {
                            if (prevTr[v] != kin.TransitionIndex)
                            {
                                trCumAbs[v] = 0f;
                                trSigned[v] = 0f;
                                trTrails[v].Clear();
                                trTrails[v].Add(kin.Position.xz);
                            }
                            else
                            {
                                float dYaw = SignedAngleXZDeg(prevFwd[v], curFwd);
                                trCumAbs[v] += math.abs(dYaw);
                                trSigned[v] += dYaw;
                                trTrails[v].Add(kin.Position.xz);
                            }
                        }
                        else if (prevTr[v] >= 0)
                        {
                            // Finished a junction transition; also include final alignment step
                            float dYaw = SignedAngleXZDeg(prevFwd[v], curFwd);
                            trCumAbs[v] += math.abs(dYaw);
                            trSigned[v] += dYaw;
                            trTrails[v].Add(kin.Position.xz);

                            int finishedTr = prevTr[v];
                            LaneTransition tr = graph.Transitions[finishedTr];
                            LaneData src = graph.Lanes[tr.FromLaneIndex];
                            LaneData dst = graph.Lanes[tr.ToLaneIndex];
                            float expDeg = SignedAngleXZDeg(
                                math.normalizesafe(new float3(src.ExitForward.x, 0f, src.ExitForward.z)),
                                math.normalizesafe(new float3(dst.EntryForward.x, 0f, dst.EntryForward.z)));

                            if (trCumAbs[v] > 155f || (trCumAbs[v] - math.abs(expDeg)) > 65f)
                            {
                                float3 jp = tr.JunctionIndex >= 0 && tr.JunctionIndex < graph.Junctions.Length
                                    ? graph.Junctions[tr.JunctionIndex].Position
                                    : kin.Position;
                                spinEvents.Add(new DynamicSpinEvent
                                {
                                    VehicleId = v,
                                    TransitionIndex = finishedTr,
                                    JunctionIndex = tr.JunctionIndex,
                                    FromLane = tr.FromLaneIndex,
                                    ToLane = tr.ToLaneIndex,
                                    TurnType = (TurnKind)tr.TurnType,
                                    CumAbsYawDeg = trCumAbs[v],
                                    NetSignedYawDeg = trSigned[v],
                                    ExpectedTurnDeg = expDeg,
                                    TrailXZ = new List<float2>(trTrails[v]),
                                    JunctionPos = jp
                                });
                            }
                            trTrails[v].Clear();
                        }
                    }

                    prevActive[v] = true;
                    prevTr[v] = kin.TransitionIndex;
                    prevFwd[v] = curFwd;
                }
            }

            // Sort anomalies by worst cumulative yaw / excess yaw first
            anomalies.Sort((a, b) => (b.CumAbsYawDeg - math.abs(b.ExpectedTurnDeg)).CompareTo(a.CumAbsYawDeg - math.abs(a.ExpectedTurnDeg)));
            spinEvents.Sort((a, b) => b.CumAbsYawDeg.CompareTo(a.CumAbsYawDeg));

            // 3. Pick distinct anomalous junctions to zoom in on
            var focusJunctions = new List<(int juncIdx, float2 center, string tag)>();
            var seenJunc = new HashSet<int>();
            foreach (var ev in spinEvents)
            {
                if (ev.JunctionIndex >= 0 && seenJunc.Add(ev.JunctionIndex))
                {
                    focusJunctions.Add((ev.JunctionIndex, ev.JunctionPos.xz, $"SPIN_{ev.CumAbsYawDeg:F0}deg_tr{ev.TransitionIndex}"));
                    if (focusJunctions.Count >= 6) break;
                }
            }
            foreach (var an in anomalies)
            {
                if (an.JunctionIndex >= 0 && seenJunc.Add(an.JunctionIndex))
                {
                    focusJunctions.Add((an.JunctionIndex, graph.Junctions[an.JunctionIndex].Position.xz, $"STATIC_{an.CumAbsYawDeg:F0}deg_tr{an.TransitionIndex}"));
                    if (focusJunctions.Count >= 6) break;
                }
            }

            // 4. Render crisp No-Texture Overview PNG (2048x2048)
            float2 minB = new float2(float.MaxValue, float.MaxValue);
            float2 maxB = new float2(float.MinValue, float.MinValue);
            for (int i = 0; i < graph.LaneCenterlinePoints.Length; i++)
            {
                float2 p = graph.LaneCenterlinePoints[i].xz;
                minB = math.min(minB, p);
                maxB = math.max(maxB, p);
            }
            float2 centerAll = (minB + maxB) * 0.5f;
            float spanAll = math.max(maxB.x - minB.x, maxB.y - minB.y) * 1.06f;
            RenderTopDownPng(
                graph, anomalousTransitionSet, spinEvents, focusJunctions,
                centerAll, spanAll, 2048,
                Path.Combine(outputDir, "overview_400m.png"),
                drawArrows: false, drawEndpoints: false, drawFocusCircles: true);

            // 5. Render zoomed-in 52m x 52m close-ups of top 6 anomalous junctions
            for (int i = 0; i < focusJunctions.Count; i++)
            {
                var fj = focusJunctions[i];
                RenderTopDownPng(
                    graph, anomalousTransitionSet, spinEvents, focusJunctions,
                    fj.center, 52f, 1024,
                    Path.Combine(outputDir, $"zoom_{i + 1:D2}_j{fj.juncIdx}_{fj.tag}.png"),
                    drawArrows: true, drawEndpoints: true, drawFocusCircles: false);
            }

            if (pinnedJunctions != null)
            {
                for (int i = 0; i < pinnedJunctions.Length; i++)
                {
                    int jIdx = pinnedJunctions[i];
                    if (jIdx < 0 || jIdx >= graph.Junctions.Length) continue;
                    RenderTopDownPng(
                        graph, anomalousTransitionSet, spinEvents, focusJunctions,
                        graph.Junctions[jIdx].Position.xz, 52f, 1024,
                        Path.Combine(outputDir, $"pinned_j{jIdx}.png"),
                        drawArrows: true, drawEndpoints: true, drawFocusCircles: false);
                }
            }

            // 6. Write JSON/text summary report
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

        private static void RenderTopDownPng(
            TrafficGraphData graph,
            HashSet<int> anomalousTr,
            List<DynamicSpinEvent> spinEvents,
            List<(int juncIdx, float2 center, string tag)> focusJunctions,
            float2 worldCenter,
            float worldSpan,
            int size,
            string path,
            bool drawArrows,
            bool drawEndpoints,
            bool drawFocusCircles)
        {
            var pixels = new Color32[size * size];
            Color32 bg = new Color32(13, 17, 23, 255);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = bg;

            float scale = size / math.max(1f, worldSpan);
            float half = size * 0.5f;

            Vector2Int ToPx(float2 w)
            {
                int px = Mathf.RoundToInt(half + (w.x - worldCenter.x) * scale);
                int py = Mathf.RoundToInt(half + (w.y - worldCenter.y) * scale);
                return new Vector2Int(px, py);
            }

            bool InView(float2 w) => math.abs(w.x - worldCenter.x) <= worldSpan * 0.65f &&
                                     math.abs(w.y - worldCenter.y) <= worldSpan * 0.65f;

            // Subtle 10m grid in zoomed views
            if (worldSpan <= 100f)
            {
                Color32 grid = new Color32(28, 36, 48, 255);
                int gx0 = Mathf.FloorToInt((worldCenter.x - worldSpan * 0.5f) / 10f) * 10;
                int gx1 = Mathf.CeilToInt((worldCenter.x + worldSpan * 0.5f) / 10f) * 10;
                int gz0 = Mathf.FloorToInt((worldCenter.y - worldSpan * 0.5f) / 10f) * 10;
                int gz1 = Mathf.CeilToInt((worldCenter.y + worldSpan * 0.5f) / 10f) * 10;
                for (int x = gx0; x <= gx1; x += 10)
                    DrawLine(pixels, size, ToPx(new float2(x, gz0)), ToPx(new float2(x, gz1)), grid, 1);
                for (int z = gz0; z <= gz1; z += 10)
                    DrawLine(pixels, size, ToPx(new float2(gx0, z)), ToPx(new float2(gx1, z)), grid, 1);
            }

            // 1. Draw lane centerlines
            Color32 fwdLane = new Color32(45, 200, 245, 255);
            Color32 bwdLane = new Color32(245, 145, 55, 255);
            int laneThick = worldSpan <= 80f ? 2 : 1;

            for (int l = 0; l < graph.Lanes.Length; l++)
            {
                LaneData lane = graph.Lanes[l];
                if (lane.CenterlineCount < 2) continue;
                if (!InView(lane.EntryPosition.xz) && !InView(lane.ExitPosition.xz)) continue;

                Color32 c = lane.TravelDirection > 0 ? fwdLane : bwdLane;
                int start = lane.CenterlineStart;
                for (int p = 0; p < lane.CenterlineCount - 1; p++)
                {
                    DrawLine(pixels, size,
                        ToPx(graph.LaneCenterlinePoints[start + p].xz),
                        ToPx(graph.LaneCenterlinePoints[start + p + 1].xz),
                        c, laneThick);
                }

                if (drawArrows && lane.Length > 2.0f)
                {
                    float sampleD = math.max(0.5f, lane.Length - 2.5f);
                    TrafficGraphQueries.EvaluatePolyline(
                        graph.LaneCenterlinePoints, graph.LaneCenterlineCumDist,
                        lane.CenterlineStart, lane.CenterlineCount,
                        sampleD, lane.EntryPosition, lane.EntryForward,
                        out float3 tip3, out float3 fwd3);
                    float2 tip = tip3.xz;
                    float2 f = math.normalizesafe(fwd3.xz);
                    float2 r = new float2(f.y, -f.x);
                    DrawLine(pixels, size, ToPx(tip), ToPx(tip - f * 1.4f + r * 0.65f), c, 2);
                    DrawLine(pixels, size, ToPx(tip), ToPx(tip - f * 1.4f - r * 0.65f), c, 2);
                }

                if (drawEndpoints)
                {
                    DrawCircleFilled(pixels, size, ToPx(lane.EntryPosition.xz), 4, new Color32(80, 140, 255, 255)); // blue = entry
                    DrawCircleFilled(pixels, size, ToPx(lane.ExitPosition.xz), 4, new Color32(60, 235, 120, 255));  // green = exit
                }
            }

            // 2. Draw normal transitions first, then anomalous transitions on top in bright red
            Color32 straightCol = new Color32(55, 210, 105, 255);
            Color32 leftCol = new Color32(250, 215, 45, 255);
            Color32 rightCol = new Color32(190, 110, 255, 255);
            Color32 badCol = new Color32(255, 45, 55, 255);

            for (int pass = 0; pass < 2; pass++)
            {
                bool drawBad = pass == 1;
                for (int t = 0; t < graph.Transitions.Length; t++)
                {
                    bool isBad = anomalousTr.Contains(t);
                    if (isBad != drawBad) continue;

                    LaneTransition tr = graph.Transitions[t];
                    if (tr.CurvePointCount < 2) continue;
                    float2 p0 = graph.TransitionCurvePoints[tr.CurvePointStart].xz;
                    float2 pEnd = graph.TransitionCurvePoints[tr.CurvePointStart + tr.CurvePointCount - 1].xz;
                    if (!InView(p0) && !InView(pEnd)) continue;

                    Color32 c = isBad
                        ? badCol
                        : (tr.TurnType == (byte)TurnKind.Straight
                            ? straightCol
                            : (tr.TurnType == (byte)TurnKind.Left ? leftCol : rightCol));
                    int thick = isBad ? (worldSpan <= 80f ? 4 : 2) : (worldSpan <= 80f ? 2 : 1);

                    for (int p = 0; p < tr.CurvePointCount - 1; p++)
                    {
                        DrawLine(pixels, size,
                            ToPx(graph.TransitionCurvePoints[tr.CurvePointStart + p].xz),
                            ToPx(graph.TransitionCurvePoints[tr.CurvePointStart + p + 1].xz),
                            c, thick);
                    }
                }
            }

            // 3. Draw dynamic vehicle spin trails in bright white/magenta on zoomed views
            if (worldSpan <= 80f)
            {
                Color32 trailCol = new Color32(255, 255, 255, 255);
                for (int i = 0; i < spinEvents.Count; i++)
                {
                    var ev = spinEvents[i];
                    if (!InView(ev.JunctionPos.xz) || ev.TrailXZ == null || ev.TrailXZ.Count < 2) continue;
                    for (int p = 0; p < ev.TrailXZ.Count - 1; p++)
                    {
                        DrawLine(pixels, size, ToPx(ev.TrailXZ[p]), ToPx(ev.TrailXZ[p + 1]), trailCol, 2);
                    }
                }
            }

            // 4. Draw junction markers & focus circles
            Color32 juncCol = new Color32(235, 240, 250, 255);
            for (int j = 0; j < graph.Junctions.Length; j++)
            {
                float2 jp = graph.Junctions[j].Position.xz;
                if (!InView(jp)) continue;
                var px = ToPx(jp);
                DrawLine(pixels, size, new Vector2Int(px.x - 4, px.y), new Vector2Int(px.x + 4, px.y), juncCol, 1);
                DrawLine(pixels, size, new Vector2Int(px.x, px.y - 4), new Vector2Int(px.x, px.y + 4), juncCol, 1);
            }

            if (drawFocusCircles)
            {
                Color32 ring = new Color32(255, 60, 80, 255);
                for (int i = 0; i < focusJunctions.Count; i++)
                {
                    DrawCircleOutline(pixels, size, ToPx(focusJunctions[i].center), 34, ring, 3);
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static float SignedAngleXZDeg(float3 a, float3 b)
        {
            float dot = math.clamp(a.x * b.x + a.z * b.z, -1f, 1f);
            float crossY = a.x * b.z - a.z * b.x;
            return math.degrees(math.atan2(crossY, dot));
        }

        private static void DrawLine(Color32[] pixels, int size, Vector2Int a, Vector2Int b, Color32 c, int thickness)
        {
            int dx = Mathf.Abs(b.x - a.x);
            int dy = Mathf.Abs(b.y - a.y);
            int steps = Mathf.Max(dx, dy);
            if (steps == 0)
            {
                PutDot(pixels, size, a.x, a.y, c, thickness);
                return;
            }
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(a.x, b.x, t));
                int y = Mathf.RoundToInt(Mathf.Lerp(a.y, b.y, t));
                PutDot(pixels, size, x, y, c, thickness);
            }
        }

        private static void PutDot(Color32[] pixels, int size, int cx, int cy, Color32 c, int thickness)
        {
            int r = thickness / 2;
            for (int dy = -r; dy <= r; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= size) continue;
                int row = y * size;
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = cx + dx;
                    if (x < 0 || x >= size) continue;
                    pixels[row + x] = c;
                }
            }
        }

        private static void DrawCircleFilled(Color32[] pixels, int size, Vector2Int center, int radius, Color32 c)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int y = center.y + dy;
                if (y < 0 || y >= size) continue;
                int row = y * size;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy > r2) continue;
                    int x = center.x + dx;
                    if (x < 0 || x >= size) continue;
                    pixels[row + x] = c;
                }
            }
        }

        private static void DrawCircleOutline(Color32[] pixels, int size, Vector2Int center, int radius, Color32 c, int thickness)
        {
            int steps = math.max(36, radius * 6);
            for (int i = 0; i < steps; i++)
            {
                float ang = (i / (float)steps) * math.PI * 2f;
                int x = center.x + Mathf.RoundToInt(math.cos(ang) * radius);
                int y = center.y + Mathf.RoundToInt(math.sin(ang) * radius);
                PutDot(pixels, size, x, y, c, thickness);
            }
        }
    }
}
