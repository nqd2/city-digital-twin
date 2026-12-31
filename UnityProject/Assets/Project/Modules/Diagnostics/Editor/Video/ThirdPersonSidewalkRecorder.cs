using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Project.Bootstrap;
using Project.Configuration.Hanoi;
using Project.Diagnostics.Editor.Recording;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Adapters;
using Project.Traffic.Meso;
using Project.Visualization.Player;
using Project.Visualization.Rendering;
using Project.WorldStreaming;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Unity.Mathematics;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Real-physics third-person walking &amp; jogging batchmode recorder along Duong Nguyen Trai
    /// (2 minutes = 3,600 frames @ 30 fps). Unlike noclip flythroughs, enables full PhysX colliders
    /// (<c>generateColliders: true</c>) on roads, 0.22 m kerbs, sidewalks, OSM buildings, V2 shophouses,
    /// trees, utility poles, sidewalk clutter, and NPCs, drives the custom HUST student protagonist
    /// (<c>Char_Protagonist_VN</c>) via Unity <see cref="CharacterController"/> + feeler obstacle steering
    /// + zero-GC vehicle OBB hitboxes, and films from a GTA-style Spring-Arm <see cref="ThirdPersonOrbitCamera"/>.
    /// </summary>
    public static class ThirdPersonSidewalkRecorder
    {
        private const int Width = 1280;
        private const int Height = 720;
        private const int Fps = 30;
        private const int DefaultFrames = 3600; // 120 s (2 min) @ 30 fps
        private const int WarmupSteps = 90;

        // Vibrant Nguyen Trai corridor stretch (open tiled sidewalk beside Tra Chanh shophouses -> Royal City)
        private const float StartCorridorMeters = 3408f;
        private const float SidewalkCenterOffsetBeyondAsphalt = 1.45f;
        private const float RoadEdgeDemoOffsetBeyondAsphalt = -0.85f; // Stepping down 0.22 m kerb onto curb lane edge

        public static void RecordNguyenTraiThirdPerson2MinBatchMode()
        {
            Record(walkOnly: false);
        }

        public static void RecordSidewalkWalkBatchMode() => Record(walkOnly: true);

        private static void Record(bool walkOnly)
        {
            string storeDir = Path.Combine(Application.streamingAssetsPath, "HanoiMap");
            if (!Directory.Exists(storeDir))
                throw new DirectoryNotFoundException($"Offline Hanoi store not found at {storeDir}");

            int runFrames = walkOnly ? 12 * Fps : DefaultFrames;
            if (int.TryParse(Environment.GetEnvironmentVariable("TPV_WALK_FRAMES"), out int envFrames) && envFrames > 0)
            {
                runFrames = Math.Min(runFrames, envFrames);
            }

            var layout = new RecordingOutputLayout(walkOnly ? "NguyenTraiWalk" : "WorldStreamingThirdPersonWalk");
            layout.ResetFrames();
            string outDir = layout.OutputDirectory;
            string rawPath = Path.Combine(outDir, "frames.rgb24");
            string summaryPath = Path.Combine(outDir, "thirdperson_walk_summary.json");

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            using var store = new OfflineChunkStore(storeDir, maxConcurrentReads: 4);
            WorldChunkGrid grid = store.Grid;
            OfflineSidewalkCorridorPath path = OfflineSidewalkCorridorPath.BuildNguyenTrai5km(store, targetLengthMeters: 5000f);

            path.SampleCorridorPoint(StartCorridorMeters, out Vector3 startCenter, out Vector3 startFwd, out Vector3 startRight, out float startHalfW);
            path.SampleCorridorPoint(Mathf.Min(path.TotalLengthMeters, StartCorridorMeters + 550f), out Vector3 endApproxCenter, out _, out _, out _);

            var policy = new ChunkResidencyPolicy
            {
                Lod0RadiusMeters = 260f,
                Lod1RadiusMeters = 480f,
                HysteresisMarginMeters = 28f,
                PrefetchLookaheadSeconds = 2.0f,
                PrefetchMinSpeedMps = 1.0f,
                PrefetchPriorityBonus = 160f,
                SimEnterRadiusMeters = 240f,
                SimExitRadiusMeters = 310f
            };

            var budget = new ChunkResourceBudget
            {
                FrameUploadBudgetMs = 8.0f,
                MaxConcurrentWorkerBuilds = 4,
                MaxResidentChunks = 48,
                MaxResidentMeshBytes = 512L * 1024L * 1024L,
                MaxDisposalsPerFrame = 4
            };

            TrafficSimulationEngine engine = null;
            TrafficVisualRenderer vehicleRenderer = null;
            GameObject protagonistGo = null;

            using var owner = new GeometryResourceOwner(UnityEditor.EditorUtility.IsPersistent);
            var worldRoot = new GameObject("ThirdPersonWalkRoot");
            owner.SetRoot(worldRoot);
            bool previousManualStepping = Ps2PedestrianActor.UseManualStepping;
            var catalog = ScriptableObject.CreateInstance<HanoiMaterialCatalog>();
            SimulationMode prevSimMode = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;

            try
            {
                DemoRecorderStaging.LoadMaterials(catalog);
                DemoRecorderStaging.SetupLighting(worldRoot.transform);

                // Horizon ground backdrop WITH collider as safety floor below streamed chunks
                Vector3 mid = (startCenter + endApproxCenter) * 0.5f;
                var backdropBp = EnvironmentSceneBuilder.BuildGridPlaneBlueprint(
                    "CorridorBackdrop", mid.x - 2200f, mid.x + 2200f, mid.z - 2200f, mid.z + 2200f, -0.58f, grid: 1, worldSpaceUvs: true);
                UnityMeshFactory.CreateMeshObject(
                    "StreamingHorizonBackdrop", worldRoot.transform, backdropBp, catalog.GroundPlaneMaterial,
                    addCollider: true, castShadows: false, receiveShadows: true, owner: owner);

                var providers = DemoRecorderStaging.CreateProviders(catalog);

                var simResidency = new SimulationResidencyCoordinator(
                    minTicksBetweenRebuilds: 60,
                    mesoFactory: g => new VoronoiMesoCoordinator(g));

                var initialChunks = new HashSet<ChunkCoord>();
                var allSeenChunks = new HashSet<ChunkCoord>();
                var freshChunksBeyondF0 = new HashSet<ChunkCoord>();
                var currentResidentScratch = new List<ChunkCoord>(64);
                var readySimChunks = new List<ChunkCoord>(32);
                var epochSwapFrames = new List<int>(32);
                var simMs = new List<double>(runFrames);

                int anchorNotLoadedFrames = 0;
                int anchorNotLod0Frames = 0;
                int groundedFrames = 0;
                int feelerSteerFrames = 0;
                float totalWalkedDistanceMeters = 0f;
                float minElevationY = float.MaxValue;
                float maxElevationY = float.MinValue;
                var swPhase = new Stopwatch();

                using (var controller = new WorldStreamingController(store, worldRoot.transform, policy, budget, providers, generateColliders: true))
                using (var capture = new OffscreenFrameCaptureSession(null, "ThirdPersonWalkCamera", Width, Height, samples: 4))
                using (var rawStream = new FileStream(rawPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    Camera cam = capture.Camera;
                    HanoiLighting.Apply(updateReflectionEnvironment: true, preset: HanoiLightingPreset.GoldenHourWet, targetCamera: cam);
                    cam.clearFlags = CameraClearFlags.Skybox;
                    cam.nearClipPlane = 0.18f;
                    cam.farClipPlane = 850f;
                    cam.fieldOfView = 56f;

                    Vector3 approxStartSidewalk = startCenter + startRight * (startHalfW + SidewalkCenterOffsetBeyondAsphalt) + Vector3.up * 0.25f;
                    var initialAnchor = new StreamingAnchorState(approxStartSidewalk, Vector3.zero, startFwd);

                    // 1. Settle initial collider-enabled world window completely before spawning protagonist
                    DemoRecorderStaging.Settle(controller, initialAnchor, policy);
                    Physics.SyncTransforms();

                    controller.CopyResidentChunks(currentResidentScratch);
                    foreach (var c in currentResidentScratch)
                    {
                        initialChunks.Add(c);
                        allSeenChunks.Add(c);
                    }

                    // 2. Spawn custom HUST student protagonist onto the real sidewalk collider via raycast
                    Vector3 spawnPos = approxStartSidewalk;
                    if (Physics.Raycast(approxStartSidewalk + Vector3.up * 6f, Vector3.down, out RaycastHit groundHit, 16f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        spawnPos = groundHit.point + Vector3.up * 0.04f;
                    }

                    if (catalog.ProtagonistPrefab != null)
                    {
                        protagonistGo = UnityEngine.Object.Instantiate(catalog.ProtagonistPrefab, spawnPos, Quaternion.LookRotation(startFwd, Vector3.up));
                        protagonistGo.name = "Protagonist_HUST_Student";
                    }
                    else
                    {
                        throw new InvalidOperationException("Missing Char_Protagonist_VN.prefab in HanoiMaterialCatalog. Run ImportProtagonistBatchMode first.");
                    }

                    var walker = protagonistGo.GetComponent<ThirdPersonWalkerController>()
                                 ?? protagonistGo.AddComponent<ThirdPersonWalkerController>();
                    walker.UseManualStepping = true;
                    walker.ConfigureCharacterController();
                    walker.TeleportTo(spawnPos, Quaternion.LookRotation(startFwd, Vector3.up));

                    var orbitCam = cam.gameObject.AddComponent<ThirdPersonOrbitCamera>();
                    orbitCam.Target = protagonistGo.transform;
                    orbitCam.UseManualStepping = true;
                    orbitCam.DefaultDistance = 3.20f;
                    orbitCam.ShoulderOffsetMeters = -0.45f; // Road-side left shoulder framing
                    orbitCam.SnapBehindTarget(pitchDegrees: 11.5f, distanceMeters: 3.20f);

                    // 3. Bootstrap dense Hanoi traffic directly from settled initial simulation window
                    controller.CollectReadySimulationWindowChunks(initialAnchor, in policy, readySimChunks);
                    RoadNetworkData initialStitched = controller.Topology.BuildStitchedNetwork(readySimChunks);
                    TrafficMapDescriptor initialDesc = OsmRoadNetworkMapAdapter.ToMapDescriptor(initialStitched, applyWidthTaper: true);

                    var trafficCfg = TrafficConfig.Default;
                    trafficCfg.RandomSeed = 12345u;
                    trafficCfg.RandomizeInitialFleet = true;
                    trafficCfg.MotorbikeRatio = 0.72f;
                    trafficCfg.CarRatio = 0.20f;
                    trafficCfg.TruckRatio = 0.04f;
                    trafficCfg.BusRatio = 0.04f;
                    trafficCfg.MaxPathfindsPerStep = 160;

                    engine = new TrafficSimulationEngine(
                        initialDesc,
                        targetVehicleCount: 900,
                        globalMaxSpeedMps: 8.5f,
                        config: trafficCfg,
                        initialCapacity: 2048,
                        spawnInitialFleet: true);

                    simResidency.Window.Evaluate(initialAnchor, grid, in policy, controller.Topology);
                    simResidency.Window.MarkEpochCommitted(controller.Topology.TopologyRevision, readySimChunks);
                    engine.SetMesoCoordinator(new VoronoiMesoCoordinator(engine.Graph));
                    walker.SetTrafficEngine(engine);

                    vehicleRenderer = new TrafficVisualRenderer();
                    vehicleRenderer.SetVehicleMeshes(catalog.MotorbikeMesh, catalog.SedanMesh, catalog.TruckMesh, catalog.BusMesh);

                    engine.CurrentSpawnProtection = SpawnProtectionVolume.Disabled;
                    float dt = 1f / Fps;
                    for (int s = 0; s < WarmupSteps; s++) engine.Step(dt);

                    Ps2PedestrianActor.UseManualStepping = true;
                    float corridorCursor = StartCorridorMeters;
                    float smoothedAvoidBias = 0f;
                    float stuckSeconds = 0f;
                    float bypassTimer = 0f;
                    Vector3 prevPlayerPos = protagonistGo.transform.position;
                    Vector3 anchorVel = Vector3.zero;
                    var feelerHits = new RaycastHit[12];

                    var animComp = protagonistGo.GetComponentInChildren<Animator>(true);
                    Debug.Log($"[ThirdPersonSidewalkRecorder] Settled F0000: {initialChunks.Count} collider chunks around {grid.WorldToChunk(spawnPos)}; " +
                              $"spawn={spawnPos}; frames={runFrames}; vehicles={engine.ActiveVehicleCount}; hasAvatar={(animComp != null && animComp.avatar != null)}.");

                    bool smokeJog = string.Equals(Environment.GetEnvironmentVariable("TPV_SMOKE_JOG"), "1", StringComparison.Ordinal);

                    for (int f = 0; f < runFrames; f++)
                    {
                        float timeSec = f * dt;
                        Vector3 playerPos = protagonistGo.transform.position;

                        // Advance corridor progress strictly based on actual physical player displacement
                        corridorCursor = AdvanceCorridorCursor(path, corridorCursor, playerPos);
                        float lookDist = playerPos.y < 0.14f ? 7.5f : 5.0f;
                        path.SampleCorridorPoint(Mathf.Min(path.TotalLengthMeters, corridorCursor + lookDist),
                            out Vector3 aheadCenter, out Vector3 aheadFwd, out Vector3 aheadRight, out float aheadHalfW);

                        // Scenario choreography:
                        //   0.0 -  2.5 s : Idle (frame HUST jacket, hood, backpack clearly)
                        //   2.5 - 18.0 s : Natural sidewalk walk (1.65 m/s) weaving around real trees/poles/NPCs
                        //  18.0 - 25.0 s : Step down 0.22 m kerb to curb-lane edge, then hop/step back up onto sidewalk
                        //  25.0 - 120.0 s: Sustained athletic jog (~4.05 m/s) along ~400m of Nguyen Trai crossing chunks
                        float targetSpeed;
                        float desiredLateralOffset = SidewalkCenterOffsetBeyondAsphalt;
                        bool jumpRequested = false;

                        if (walkOnly)
                        {
                            targetSpeed = 1.65f;
                        }
                        else if (smokeJog)
                        {
                            targetSpeed = timeSec < 1.0f ? 0f : (timeSec < 3.0f ? 1.65f : 4.05f);
                        }
                        else if (timeSec < 2.5f)
                        {
                            targetSpeed = 0f;
                        }
                        else if (timeSec < 18.0f)
                        {
                            targetSpeed = 1.65f;
                        }
                        else if (timeSec < 22.0f)
                        {
                            targetSpeed = 1.90f;
                            desiredLateralOffset = RoadEdgeDemoOffsetBeyondAsphalt;
                        }
                        else if (timeSec < 25.5f)
                        {
                            targetSpeed = 2.10f;
                            desiredLateralOffset = SidewalkCenterOffsetBeyondAsphalt;
                            if (f == 700) jumpRequested = true; // Crisp jump demo onto sidewalk!
                        }
                        else
                        {
                            targetSpeed = 4.05f;
                        }

                        // Real PhysX dual-height obstacle feelers + ground-ditch lookahead + auto-jump recovery
                        if (bypassTimer > 0f)
                        {
                            bypassTimer = Mathf.Max(0f, bypassTimer - dt);
                            desiredLateralOffset = RoadEdgeDemoOffsetBeyondAsphalt;
                        }

                        Vector3 goalPoint = aheadCenter + aheadRight * (aheadHalfW + desiredLateralOffset);
                        Vector3 toGoal = goalPoint - playerPos;
                        toGoal.y = 0f;
                        Vector3 desiredDir = toGoal.sqrMagnitude > 1e-4f ? toGoal.normalized : aheadFwd;

                        float rawAvoid = 0f;
                        if (targetSpeed > 0.1f)
                        {
                            rawAvoid = ComputePhysicalObstacleAvoidance(
                                playerPos, desiredDir, aheadRight, protagonistGo.transform, feelerHits, out bool shinLedgeAhead);
                            // If aiming to return to sidewalk while currently on road, don't let curb trees push further into traffic
                            if (desiredLateralOffset > 0f && playerPos.y < 0.14f && bypassTimer <= 0f)
                            {
                                rawAvoid = Mathf.Max(rawAvoid, -0.20f);
                            }
                            if (Mathf.Abs(rawAvoid) > 0.05f) feelerSteerFrames++;

                            // Detect sidewalk gap / drop below -0.15 m ahead so character steps cleanly onto asphalt
                            Vector3 probeAhead = playerPos + desiredDir * 1.55f + Vector3.up * 2.0f;
                            if (Physics.Raycast(probeAhead, Vector3.down, out RaycastHit dropHit, 5.0f, ~0, QueryTriggerInteraction.Ignore))
                            {
                                if (dropHit.point.y < -0.15f)
                                {
                                    rawAvoid -= 1.25f; // Steer left onto 0.0 m road edge past the gap
                                    bypassTimer = Mathf.Max(bypassTimer, 1.4f);
                                }
                            }

                            // If physically stuck against a ledge or prop, jump cleanly and sidestep toward road
                            if (f > 90 && walker.HorizontalSpeedMps < targetSpeed * 0.35f)
                            {
                                stuckSeconds += dt;
                                if (stuckSeconds >= 0.25f)
                                {
                                    jumpRequested = true;
                                    bypassTimer = Mathf.Max(bypassTimer, 1.8f);
                                    rawAvoid -= 1.15f;
                                    stuckSeconds = 0f;
                                }
                            }
                            else
                            {
                                stuckSeconds = Mathf.Max(0f, stuckSeconds - dt * 2f);
                            }

                            if (shinLedgeAhead && playerPos.y < -0.05f && walker.IsGrounded)
                            {
                                jumpRequested = true;
                            }
                        }
                        smoothedAvoidBias = Mathf.Lerp(smoothedAvoidBias, rawAvoid, 1f - Mathf.Exp(-10f * dt));

                        Vector3 steeredDir = (desiredDir + aheadRight * Mathf.Clamp(smoothedAvoidBias, -1.6f, 1.6f)).normalized;
                        Vector3 desiredVel = steeredDir * targetSpeed;

                        // Step streaming around real physical player position
                        var anchorState = new StreamingAnchorState(playerPos + aheadFwd * 8f, anchorVel, aheadFwd);
                        controller.SetExternalPinnedTopologyChunks(simResidency.Window.CommittedChunks);
                        controller.Tick(anchorState);
                        Physics.SyncTransforms();

                        ChunkCoord anchorChunk = grid.WorldToChunk(playerPos);
                        if (!controller.TryGetResidentLod(anchorChunk, out ChunkLodLevel anchorLod))
                        {
                            anchorNotLoadedFrames++;
                            anchorNotLod0Frames++;
                        }
                        else if (anchorLod != ChunkLodLevel.Lod0)
                        {
                            anchorNotLod0Frames++;
                        }

                        controller.CopyResidentChunks(currentResidentScratch);
                        for (int ci = 0; ci < currentResidentScratch.Count; ci++)
                        {
                            ChunkCoord c = currentResidentScratch[ci];
                            allSeenChunks.Add(c);
                            if (!initialChunks.Contains(c)) freshChunksBeyondF0.Add(c);
                        }

                        // Step traffic simulation & epoch swaps
                        SpawnProtectionVolume protection = WorldStreamingManager.BuildSpawnProtectionFromCamera(
                            cam, in anchorState, frustumMarginMeters: 8f, nearExclusionRadiusMeters: 22f, lookaheadSeconds: 1.0f);
                        engine.CurrentSpawnProtection = protection;
                        if (simResidency.TickAtStepBoundary(anchorState, grid, in policy, controller.Topology, engine))
                        {
                            epochSwapFrames.Add(f);
                        }

                        swPhase.Restart();
                        engine.Step(dt);
                        swPhase.Stop();
                        simMs.Add(swPhase.Elapsed.TotalMilliseconds);

                        Ps2PedestrianActor.StepAllDeterministic(dt);
                        Physics.SyncTransforms();

                        // Step REAL CharacterController physics + static colliders + kerb step-up + vehicle OBB hitboxes
                        walker.StepManual(dt, desiredVel, jumpRequested);
                        Physics.SyncTransforms();

                        Vector3 newPos = protagonistGo.transform.position;
                        Vector3 frameDeltaXz = newPos - prevPlayerPos;
                        frameDeltaXz.y = 0f;
                        anchorVel = frameDeltaXz / dt;
                        totalWalkedDistanceMeters += frameDeltaXz.magnitude;
                        prevPlayerPos = newPos;

                        if (walker.IsGrounded) groundedFrames++;
                        if (newPos.y < minElevationY) minElevationY = newPos.y;
                        if (newPos.y > maxElevationY) maxElevationY = newPos.y;

                        // Smooth GTA-style over-the-shoulder orbit camera following road heading with SphereCast anti-clip
                        float roadYaw = Mathf.Atan2(aheadFwd.x, aheadFwd.z) * Mathf.Rad2Deg;
                        float gentleYaw = roadYaw + (timeSec < 2.5f ? -12f : -4f); // Slight angle showing HUST crest & traffic!
                        float targetPitch = timeSec < 2.5f ? 10f : 12.5f;
                        orbitCam.StepManual(dt, gentleYaw, targetPitch, yawFollowSharpness: 3.5f);

                        vehicleRenderer.Render(engine, showSignals: true, targetCamera: cam);
                        if (walkOnly)
                        {
                            capture.Capture(pngPath: null, rawRgb24: rawStream);
                            continue;
                        }

                        string hud1 = string.Format(
                            CultureInfo.InvariantCulture,
                            "F{0:D4}  {1,-10}  SPD {2:F1}M/S  Y {3:F2}M  GND {4}  |  VEH {5}  EPOCH {6}",
                            f, walker.ActiveAnimState.ToString().ToUpperInvariant(),
                            walker.HorizontalSpeedMps, newPos.y, walker.IsGrounded ? "YES" : "AIR",
                            engine.ActiveVehicleCount, simResidency.CurrentEpochNumber);

                        string hud2 = string.Format(
                            CultureInfo.InvariantCulture,
                            "HUST STUDENT TPV  |  DIST {0:F0}M  KERB +{1}/-{2}  HIT S:{3} V:{4}  ARM {5:F1}M  FRESH {6}",
                            totalWalkedDistanceMeters, walker.KerbStepUpCount, walker.KerbStepDownCount,
                            walker.StaticSideCollisionCount, walker.VehicleHitCount,
                            orbitCam.CurrentDistance, freshChunksBeyondF0.Count);

                        capture.Capture(
                            pngPath: null,
                            rawRgb24: rawStream,
                            rawRgb24Overlay: (buf, w, h) => Rgb24BitmapHud.DrawBanner(buf, w, h, hud1, hud2));
                    }

                    WriteSummary(
                        summaryPath,
                        runFrames,
                        totalWalkedDistanceMeters,
                        minElevationY,
                        maxElevationY,
                        groundedFrames,
                        feelerSteerFrames,
                        walker,
                        orbitCam,
                        initialChunks.Count,
                        allSeenChunks.Count,
                        freshChunksBeyondF0.Count,
                        anchorNotLoadedFrames,
                        anchorNotLod0Frames,
                        epochSwapFrames,
                        simMs);

                    Debug.Log($"[ThirdPersonSidewalkRecorder] Done: walked={totalWalkedDistanceMeters:F1}m, grounded={groundedFrames}/{runFrames}, " +
                              $"kerbUp={walker.KerbStepUpCount}, kerbDown={walker.KerbStepDownCount}, staticHits={walker.StaticSideCollisionCount} ({walker.LastStaticColliderName}), " +
                              $"vehicleHits={walker.VehicleHitCount}, springArmCompressed={orbitCam.SpringArmCompressionFrames}, freshChunks={freshChunksBeyondF0.Count}, swaps={epochSwapFrames.Count}.");
                }
            }
            finally
            {
                Physics.simulationMode = prevSimMode;
                Ps2PedestrianActor.UseManualStepping = previousManualStepping;
                if (protagonistGo != null) UnityEngine.Object.DestroyImmediate(protagonistGo);
                vehicleRenderer?.Dispose();
                engine?.Dispose();
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

        private static float AdvanceCorridorCursor(OfflineSidewalkCorridorPath path, float currentCursor, Vector3 playerPos)
        {
            float bestS = currentCursor;
            float bestDistSq = float.MaxValue;
            float maxSearch = Mathf.Min(path.TotalLengthMeters, currentCursor + 12f);
            for (float s = Mathf.Max(0f, currentCursor - 2f); s <= maxSearch; s += 0.5f)
            {
                path.SampleCorridorPoint(s, out Vector3 c, out _, out _, out _);
                float dx = playerPos.x - c.x;
                float dz = playerPos.z - c.z;
                float dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestS = s;
                }
            }
            return bestS;
        }

        private static float ComputePhysicalObstacleAvoidance(
            Vector3 playerPos,
            Vector3 fwd,
            Vector3 right,
            Transform selfRoot,
            RaycastHit[] hitBuf,
            out bool shinLedgeAhead)
        {
            // Keep lower feeler sphere bottom >= 0.30 m above feet so 0.22 m kerbs are climbed, not dodged!
            Vector3 chest = playerPos + Vector3.up * 0.98f;
            Vector3 knee = playerPos + Vector3.up * 0.52f;
            bool ignoreWalkablePavement = playerPos.y >= -0.05f;

            float chestDist = CastObstacleRay(chest, fwd, 2.2f, 0.28f, selfRoot, hitBuf, ignoreWalkablePavement);
            float kneeDist = CastObstacleRay(knee, fwd, 1.7f, 0.22f, selfRoot, hitBuf, ignoreWalkablePavement);
            shinLedgeAhead = kneeDist < 1.0f && chestDist > 1.5f;

            float centerHitDist = Mathf.Min(chestDist, kneeDist);
            if (centerHitDist >= 2.1f) return 0f;

            Vector3 leftDir = (fwd * 0.84f - right * 0.54f).normalized;
            Vector3 rightDir = (fwd * 0.84f + right * 0.54f).normalized;
            float leftClear = Mathf.Min(
                CastObstacleRay(chest, leftDir, 2.4f, 0.26f, selfRoot, hitBuf, ignoreWalkablePavement),
                CastObstacleRay(knee, leftDir, 1.9f, 0.22f, selfRoot, hitBuf, ignoreWalkablePavement));
            float rightClear = Mathf.Min(
                CastObstacleRay(chest, rightDir, 2.4f, 0.26f, selfRoot, hitBuf, ignoreWalkablePavement),
                CastObstacleRay(knee, rightDir, 1.9f, 0.22f, selfRoot, hitBuf, ignoreWalkablePavement));

            float urgency = Mathf.Clamp01(1f - centerHitDist / 2.1f);
            // Prefer the sidewalk side on ties instead of steering into the curb lane.
            float sideSign = leftClear > rightClear ? -1f : 1f;
            return sideSign * (0.55f + 0.85f * urgency);
        }

        private static float CastObstacleRay(
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            float radius,
            Transform selfRoot,
            RaycastHit[] hitBuf,
            bool ignoreWalkablePavement)
        {
            int count = Physics.SphereCastNonAlloc(origin, radius, dir, hitBuf, maxDist, ~0, QueryTriggerInteraction.Ignore);
            // The knee cast is shorter than the avoidance threshold. A miss must not
            // be interpreted as a permanent obstacle at the end of that shorter cast.
            float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit h = hitBuf[i];
                if (h.collider == null) continue;
                if (h.collider.transform.IsChildOf(selfRoot)) continue;
                // Ignore ground / flat walkable surfaces
                if (h.normal.y > 0.65f) continue;
                if (ignoreWalkablePavement)
                {
                    string n = h.collider.gameObject.name;
                    if (n.IndexOf("Sidewalk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Kerb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Asphalt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("GroundPlane", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                }
                if (h.distance < closest) closest = h.distance;
            }
            return closest;
        }

        private static double Percentile(List<double> values, double p)
        {
            if (values == null || values.Count == 0) return 0.0;
            var copy = new List<double>(values);
            copy.Sort();
            if (p >= 1.0) return copy[copy.Count - 1];
            int idx = Mathf.Clamp(Mathf.FloorToInt((float)(p * (copy.Count - 1))), 0, copy.Count - 1);
            return copy[idx];
        }

        private static void WriteSummary(
            string path,
            int frames,
            float walkedMeters,
            float minY,
            float maxY,
            int groundedFrames,
            int feelerSteerFrames,
            ThirdPersonWalkerController walker,
            ThirdPersonOrbitCamera orbitCam,
            int initialChunks,
            int totalUniqueChunks,
            int freshChunksBeyondF0,
            int anchorNotLoadedFrames,
            int anchorNotLod0Frames,
            List<int> epochSwapFrames,
            List<double> simMs)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("{");
            sb.AppendLine($"  \"frames\": {frames},");
            sb.AppendLine($"  \"fps\": {Fps},");
            sb.AppendLine($"  \"generate_colliders\": true,");
            sb.AppendLine($"  \"walked_distance_m\": {walkedMeters.ToString("F1", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"min_elevation_y_m\": {minY.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"max_elevation_y_m\": {maxY.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"grounded_frames\": {groundedFrames},");
            sb.AppendLine($"  \"feeler_steer_frames\": {feelerSteerFrames},");
            sb.AppendLine($"  \"kerb_step_up_count\": {walker.KerbStepUpCount},");
            sb.AppendLine($"  \"kerb_step_down_count\": {walker.KerbStepDownCount},");
            sb.AppendLine($"  \"static_side_collision_count\": {walker.StaticSideCollisionCount},");
            sb.AppendLine($"  \"last_static_collider\": \"{walker.LastStaticColliderName}\",");
            sb.AppendLine($"  \"vehicle_hit_count\": {walker.VehicleHitCount},");
            sb.AppendLine($"  \"spring_arm_compressed_frames\": {orbitCam.SpringArmCompressionFrames},");
            sb.AppendLine($"  \"initial_chunks_f0\": {initialChunks},");
            sb.AppendLine($"  \"total_unique_chunks_loaded\": {totalUniqueChunks},");
            sb.AppendLine($"  \"fresh_chunks_beyond_f0\": {freshChunksBeyondF0},");
            sb.AppendLine($"  \"anchor_not_loaded_frames\": {anchorNotLoadedFrames},");
            sb.AppendLine($"  \"anchor_not_lod0_frames\": {anchorNotLod0Frames},");
            sb.AppendLine($"  \"epoch_swap_count\": {epochSwapFrames.Count},");
            sb.AppendLine($"  \"sim_p50_ms\": {Percentile(simMs, 0.50).ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"sim_p95_ms\": {Percentile(simMs, 0.95).ToString("F3", CultureInfo.InvariantCulture)}");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
