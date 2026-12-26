using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Configuration.Hanoi;
using Project.Geometry.Editor;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Diagnostics.Editor
{
    internal static class DemoSceneMaintenanceTools
    {
        internal static void PatchDemoSceneFootwaysAndRender()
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
            AuditAnglesVideoRecorder.Record(assetPath, texturedScene: true);
        }

        internal static void RebuildAllSidewalksInDemoSceneAndRender()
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

            AuditAnglesVideoRecorder.Record(assetPath, texturedScene: true);
        }

        internal static void DiagnoseSidewalksAtJunctions(string outputDir)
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

            string outPath = Path.Combine(outputDir, "sidewalk_diag.txt");
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(outPath, sb.ToString());
            Debug.Log($"[LaneTopologyAudit] Wrote sidewalk diag to {outPath}");
        }

        internal static void DiagnoseShotDisappearances(string outputDir)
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
            string outPath = Path.Combine(outputDir, "vanish_diag.txt");
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(outPath, sb.ToString());
            Debug.Log($"[LaneTopologyAudit] Wrote vanish diagnostic to {outPath}");
        }
    }
}
