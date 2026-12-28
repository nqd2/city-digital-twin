using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.Visualization.Camera;
using Project.Visualization.UI;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Bootstrap
{
    public sealed class OfflineBakeSummary
    {
        public string OutputDirectory = string.Empty;
        public string SnapshotId = string.Empty;
        public float ChunkSizeMeters;
        public int MinChunkX;
        public int MaxChunkX;
        public int MinChunkZ;
        public int MaxChunkZ;
        public int IndexedChunkCount;
        public int VerifiedChunkChecksumCount;
        public int ElementCount;
        public int TotalRoadSegments;
        public int TotalLanes;
        public int TotalJunctions;
        public int TotalBuildings;
        public int TotalLosslessFeatures;
        public long PackSizeBytes;
    }

    /// <summary>
    /// Opt-in runtime MonoBehaviour host wiring <see cref="WorldStreamingController"/>,
    /// <see cref="OfflineChunkStore"/>, and <see cref="SimulationResidencyCoordinator"/> to
    /// <see cref="MinecraftViewerController"/>, <see cref="TrafficSimulationManager"/>,
    /// explicit <see cref="PrimaryCamera"/> spawn protection, and <see cref="HanoiMaterialCatalog"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WorldStreamingManager : MonoBehaviour
    {
        [Header("Data & Regional Materials")]
        public RoadNetworkAsset SourceNetworkAsset;
        public HanoiMaterialCatalog MaterialCatalog;
        public HanoiFeatureCatalog FeatureCatalog;
        public bool ShowTechnicalOverlay = false;
        public Transform WorldRoot;

        [Header("Runtime Hosts")]
        public TrafficSimulationManager TrafficManager;
        public MinecraftViewerController ViewerController;
        public Transform AnchorTransform;
        [Tooltip("Explicitly assigned primary camera used to compute numerical off-screen spawn protection volumes.")]
        public Camera PrimaryCamera;

        [Header("Offline Store Auto-Start")]
        [Tooltip("Subfolder under StreamingAssets (e.g. 'HanoiMap') or absolute path to a baked OfflineChunkStore directory.")]
        public string OfflineStoreRelativePath = "";
        public bool RequireOfflineStore = false;
        public int OfflineTargetVehicles = 500;
        public uint OfflineRandomSeed = 20261119u;

        [Header("Streaming Configuration")]
        [Range(32f, 1024f)]
        public float ChunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters;
        public ChunkResidencyPolicy Policy = ChunkResidencyPolicy.Default;
        public ChunkResourceBudget Budget = ChunkResourceBudget.Default;
        public bool GenerateColliders = false;
        public bool EnableSimulationResidency = true;
        public bool EnableVoronoiMesoOnSwap = false;
        public int MinTicksBetweenSimRebuilds = 15;
        public bool AutoStart = true;
        public bool ShowLoadingOverlay = true;

        private WorldStreamingController _controller;
        private WorldLoadingOverlay _loadingOverlay;
        private int _loadingReadyFrames;
        private OfflineChunkStore _ownedOfflineStore;
        private SimulationResidencyCoordinator _simResidency;
        private TrafficSimulationSession _boundSession;
        private Func<int, float, bool> _preStepGateDelegate;
        private StreamingAnchorState _latestAnchor;
        private Vector3 _lastAnchorPos;
        private bool _hasLastAnchorPos;
        private bool _hasLatestAnchor;
        private bool _waitingForSimulationData;
        private bool _pendingOfflineTrafficBootstrap;
        private bool _pendingJumpReinitialize;
        private int _offlineTargetVehicles = 120;
        private uint _offlineRandomSeed = 12345u;
        private readonly List<ChunkCoord> _readySimWindowScratch = new List<ChunkCoord>();

        public bool IsRunning => _controller != null;
        public bool IsWaitingForSimulationData => _waitingForSimulationData;
        public int LastViewerJumpGeneration { get; private set; }
        public int TotalViewerJumps { get; private set; }
        public WorldStreamingController Controller => _controller;
        public OfflineChunkStore ActiveOfflineStore => _ownedOfflineStore;
        public SimulationResidencyCoordinator SimulationResidency => _simResidency;
        public StreamingTelemetrySnapshot Telemetry => _controller != null ? _controller.Telemetry : default;

        private void Awake()
        {
            if (AutoStart && ShowLoadingOverlay && !Application.isBatchMode)
            {
                _loadingOverlay = new WorldLoadingOverlay("Nguyễn Trãi", "Đang tải bản đồ");
                _loadingOverlay.SetProgress(0.05f, "Đang tải bản đồ");
                _loadingReadyFrames = 0;
            }
        }

        private void Start()
        {
            if (!AutoStart) return;

            if (!string.IsNullOrWhiteSpace(OfflineStoreRelativePath))
            {
                string resolved = ResolveOfflineStorePath(OfflineStoreRelativePath);

                if (Directory.Exists(resolved))
                {
                    OpenOfflineStore(resolved, OfflineTargetVehicles, OfflineRandomSeed);
                    return;
                }

                if (RequireOfflineStore)
                {
                    throw new DirectoryNotFoundException(
                        $"[WorldStreamingManager] Required offline chunk store not found: {resolved}");
                }
            }

            if (SourceNetworkAsset != null && SourceNetworkAsset.Data != null)
            {
                InitializeWithNetwork(SourceNetworkAsset.Data);
            }
        }

        private void Update()
        {
            if (_controller == null) return;

            StreamingAnchorState anchor = CaptureAnchorState(Time.unscaledDeltaTime);
            StepStreaming(anchor);
            UpdateLoadingOverlay(Time.unscaledDeltaTime);
        }

        private void UpdateLoadingOverlay(float unscaledDt)
        {
            if (_loadingOverlay == null) return;

            if (_loadingOverlay.TickFade(unscaledDt))
            {
                _loadingOverlay = null;
                return;
            }

            StreamingTelemetrySnapshot t = Telemetry;
            int resident = t.TotalResidentCount;
            int activeWork = t.InFlightWorkerCount + t.PendingUploadCount;
            bool simBootstrapped = TrafficManager == null || TrafficManager.IsInitialized;
            bool worldReady = !_waitingForSimulationData && resident > 0 && activeWork == 0 && simBootstrapped;

            if (worldReady)
            {
                _loadingReadyFrames++;
                _loadingOverlay.SetProgress(0.98f, "Sẵn sàng");
                if (_loadingReadyFrames >= 3)
                {
                    _loadingOverlay.BeginFadeOut();
                }
            }
            else
            {
                _loadingReadyFrames = 0;
                float chunkRatio = resident + activeWork > 0
                    ? (float)resident / Mathf.Max(1, resident + activeWork)
                    : 0.1f;
                float progress = Mathf.Clamp(0.10f + chunkRatio * 0.75f + (simBootstrapped ? 0.12f : 0f), 0.08f, 0.95f);
                string status = _waitingForSimulationData
                    ? "Đang tải bản đồ"
                    : !simBootstrapped
                        ? "Đang tạo giao thông"
                        : "Đang dựng cảnh";
                _loadingOverlay.SetProgress(progress, status);
            }
        }

        private void OnDisable()
        {
            _loadingOverlay?.Dispose();
            _loadingOverlay = null;
            _loadingReadyFrames = 0;
            Shutdown();
        }

        private void OnDestroy()
        {
            _loadingOverlay?.Dispose();
            _loadingOverlay = null;
            _loadingReadyFrames = 0;
            Shutdown();
        }

        public void InitializeWithNetwork(RoadNetworkData network)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            var grid = new WorldChunkGrid(ChunkSizeMeters);
            var source = new RoadNetworkPartitionSource(network, grid);
            InitializeWithDataSource(source);
        }

        public void InitializeWithDataSource(IChunkDataSource dataSource)
        {
            InitializeWithDataSourceInternal(dataSource, ownedStore: null, enableOfflineBootstrap: false);
        }

        /// <summary>
        /// Opens a verified citywide <see cref="OfflineChunkStore"/> directory, configures local streaming,
        /// and bootstraps local traffic around the current viewer/anchor once near simulation chunks finish disk I/O.
        /// </summary>
        public void OpenOfflineStore(string storeDirectory, int targetVehicles = 120, uint randomSeed = 12345u)
        {
            var store = new OfflineChunkStore(storeDirectory);
            ChunkSizeMeters = store.Grid.ChunkSizeMeters;
            _offlineTargetVehicles = Mathf.Max(0, targetVehicles);
            _offlineRandomSeed = randomSeed == 0u ? 1u : randomSeed;

            if (TrafficManager != null)
            {
                TrafficManager.AutoStart = false;
                TrafficManager.SetTargetVehicleCount(_offlineTargetVehicles);
                TrafficManager.Config.RandomSeed = _offlineRandomSeed;
                if (TrafficManager.IsInitialized)
                {
                    TrafficManager.ClearSimulation();
                }
            }

            InitializeWithDataSourceInternal(store, ownedStore: store, enableOfflineBootstrap: true);
        }

        /// <summary>
        /// Teleports the viewer/anchor to a WGS84 latitude/longitude inside the active coordinate frame,
        /// increments <see cref="WorldStreamingController.RequestGeneration"/>, cancels stale disk/build tasks,
        /// and holds simulation stepping until destination chunks are ready.
        /// </summary>
        public void JumpToCoordinate(double latitude, double longitude, float elevation = 0f)
        {
            if (_controller == null)
            {
                throw new InvalidOperationException("Cannot JumpToCoordinate before WorldStreamingManager is initialized.");
            }

            if (_controller.Grid.WorldOrigin == null)
            {
                throw new InvalidOperationException("Active WorldChunkGrid has no geodetic WorldOrigin configured.");
            }

            Vector3 localPos = _controller.Grid.WorldOrigin.Forward(latitude, longitude, elevation);
            ExecuteViewerJump(localPos);
        }

        /// <summary>
        /// Locates an OSM element in the active <see cref="OfflineChunkStore"/> via O(log N) disk binary search
        /// and jumps the viewer/anchor directly to its world position.
        /// </summary>
        public bool TryJumpToOsmFeature(OsmElementKind kind, ulong osmId)
        {
            if (_controller == null || _ownedOfflineStore == null)
            {
                return false;
            }

            if (!_ownedOfflineStore.TryLocateElement(kind, osmId, out _, out Vector3 worldPos))
            {
                return false;
            }

            ExecuteViewerJump(worldPos);
            return true;
        }

        /// <summary>
        /// Bakes a verified <see cref="OfflineChunkStore"/> from a pre-projected <c>"OSMP"</c> v1 file
        /// and verifies 100% of baked chunk payload CRC-32 checksums.
        /// Exposed on <see cref="WorldStreamingManager"/> so Editor tooling in <c>Project.Geometry.Editor</c>
        /// can invoke offline baking without requiring direct <c>Project.WorldStreaming</c> assembly references.
        /// </summary>
        public static OfflineBakeSummary BakeOfflineStoreFromPbfFile(
            string pbfPath,
            string outputStoreDir,
            double originLatitude = OsmPbfReader.DefaultHanoiOriginLat,
            double originLongitude = OsmPbfReader.DefaultHanoiOriginLon,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters)
        {
            ProjectedOsmDocument doc = OsmPbfReader.ReadProjectedFile(pbfPath, originLatitude, originLongitude);
            OfflineStoreBakeReport report = OfflineChunkStore.BakeFromProjectedDocument(doc, outputStoreDir, chunkSizeMeters);
            int verified;
            using (var store = new OfflineChunkStore(outputStoreDir))
            {
                verified = store.VerifyAllChunkChecksums();
            }
            return new OfflineBakeSummary
            {
                OutputDirectory = report.OutputDirectory,
                SnapshotId = report.SnapshotId,
                ChunkSizeMeters = report.ChunkSizeMeters,
                MinChunkX = report.MinChunkX,
                MaxChunkX = report.MaxChunkX,
                MinChunkZ = report.MinChunkZ,
                MaxChunkZ = report.MaxChunkZ,
                IndexedChunkCount = report.IndexedChunkCount,
                VerifiedChunkChecksumCount = verified,
                ElementCount = report.ElementCount,
                TotalRoadSegments = report.TotalRoadSegments,
                TotalLanes = report.TotalLanes,
                TotalJunctions = report.TotalJunctions,
                TotalBuildings = report.TotalBuildings,
                TotalLosslessFeatures = report.TotalLosslessFeatures,
                PackSizeBytes = report.PackSizeBytes
            };
        }

        public static OfflineBakeSummary BakeOfflineStoreFromProjectedFile(
            string projectedBinPath,
            string outputStoreDir,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters)
        {
            if (string.IsNullOrWhiteSpace(projectedBinPath) || !File.Exists(projectedBinPath))
            {
                throw new FileNotFoundException($"Projected OSMP binary file not found: {projectedBinPath}", projectedBinPath);
            }

            OfflineStoreBakeReport report;
            using (var fs = new FileStream(projectedBinPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                report = OfflineChunkStore.BakeFromProjectedStream(
                    fs,
                    outputStoreDir,
                    chunkSizeMeters,
                    RoadWidthCalibrationMode.VietnamUrbanRealistic);
            }

            int verifiedChunks;
            using (var store = new OfflineChunkStore(outputStoreDir))
            {
                verifiedChunks = store.VerifyAllChunkChecksums();
            }

            return new OfflineBakeSummary
            {
                OutputDirectory = report.OutputDirectory,
                SnapshotId = report.SnapshotId,
                ChunkSizeMeters = report.ChunkSizeMeters,
                MinChunkX = report.MinChunkX,
                MaxChunkX = report.MaxChunkX,
                MinChunkZ = report.MinChunkZ,
                MaxChunkZ = report.MaxChunkZ,
                IndexedChunkCount = report.IndexedChunkCount,
                VerifiedChunkChecksumCount = verifiedChunks,
                ElementCount = report.ElementCount,
                TotalRoadSegments = report.TotalRoadSegments,
                TotalLanes = report.TotalLanes,
                TotalJunctions = report.TotalJunctions,
                TotalBuildings = report.TotalBuildings,
                TotalLosslessFeatures = report.TotalLosslessFeatures,
                PackSizeBytes = report.PackSizeBytes
            };
        }

        /// <summary>
        /// Advances visual chunk streaming, evaluates local simulation readiness, and updates the latest anchor
        /// snapshot consumed by the simulation step-boundary hook (decoupling epoch debounce from render frame rate).
        /// </summary>
        public void StepStreaming(StreamingAnchorState anchor)
        {
            if (_controller == null) return;

            EnsureSessionHookBound();
            _latestAnchor = anchor;
            _hasLatestAnchor = true;

            _controller.Policy = Policy;
            _controller.Budget = Budget;
            _controller.GenerateColliders = GenerateColliders;
            if (_simResidency != null)
            {
                _controller.SetExternalPinnedTopologyChunks(_simResidency.Window.CommittedChunks);
            }
            _controller.Tick(anchor);

            bool simReady = _controller.AreSimulationChunksReady(anchor, in Policy);
            _waitingForSimulationData = !simReady;

            if (simReady && (_pendingOfflineTrafficBootstrap || _pendingJumpReinitialize))
            {
                TryBootstrapLocalTrafficFromReadyTopology(anchor);
            }
        }

        public void Shutdown()
        {
            UnbindSessionHook();
            _controller?.Dispose();
            _controller = null;

            _ownedOfflineStore?.Dispose();
            _ownedOfflineStore = null;

            _simResidency?.Reset();
            _simResidency = null;
            _hasLastAnchorPos = false;
            _hasLatestAnchor = false;
            _waitingForSimulationData = false;
            _pendingOfflineTrafficBootstrap = false;
            _pendingJumpReinitialize = false;
        }

        public static SpawnProtectionVolume BuildSpawnProtectionFromCamera(
            Camera cam,
            in StreamingAnchorState anchor,
            float frustumMarginMeters = 10f,
            float nearExclusionRadiusMeters = 28f,
            float lookaheadSeconds = 1.35f)
        {
            if (cam == null) return SpawnProtectionVolume.Disabled;

            Matrix4x4 vpMat = cam.projectionMatrix * cam.worldToCameraMatrix;
            float4x4 vp = new float4x4(
                new float4(vpMat.m00, vpMat.m10, vpMat.m20, vpMat.m30),
                new float4(vpMat.m01, vpMat.m11, vpMat.m21, vpMat.m31),
                new float4(vpMat.m02, vpMat.m12, vpMat.m22, vpMat.m32),
                new float4(vpMat.m03, vpMat.m13, vpMat.m23, vpMat.m33));

            Vector3 camPos = cam.transform.position;
            return SpawnProtectionVolume.FromViewProjectionMatrix(
                in vp,
                new float3(camPos.x, camPos.y, camPos.z),
                new float3(anchor.Position.x, anchor.Position.y, anchor.Position.z),
                new float3(anchor.Velocity.x, anchor.Velocity.y, anchor.Velocity.z),
                frustumMarginMeters,
                nearExclusionRadiusMeters,
                lookaheadSeconds);
        }

        private void InitializeWithDataSourceInternal(
            IChunkDataSource dataSource,
            OfflineChunkStore ownedStore,
            bool enableOfflineBootstrap)
        {
            if (dataSource == null) throw new ArgumentNullException(nameof(dataSource));
            Shutdown();

            _ownedOfflineStore = ownedStore;
            Transform root = WorldRoot != null ? WorldRoot : transform;
            ChunkMaterialProviders providers = BuildMaterialProviders();

            _controller = new WorldStreamingController(
                dataSource,
                root,
                Policy,
                Budget,
                providers,
                GenerateColliders);

            Func<TrafficGraphData, IMesoCoordinator> mesoFactory = EnableVoronoiMesoOnSwap
                ? (Func<TrafficGraphData, IMesoCoordinator>)(g => new VoronoiMesoCoordinator(g))
                : null;

            _simResidency = new SimulationResidencyCoordinator(MinTicksBetweenSimRebuilds, mesoFactory);
            _hasLastAnchorPos = false;
            _hasLatestAnchor = false;
            _pendingOfflineTrafficBootstrap = enableOfflineBootstrap ||
                                             (TrafficManager != null && !TrafficManager.IsInitialized && !(dataSource is RoadNetworkPartitionSource));
            _pendingJumpReinitialize = false;
            EnsureSessionHookBound();
        }

        private void ExecuteViewerJump(Vector3 targetWorldPos)
        {
            ChunkCoord prevChunk = _hasLatestAnchor
                ? _controller.Grid.WorldToChunk(_latestAnchor.Position)
                : _controller.Grid.WorldToChunk(CaptureAnchorState(0f).Position);
            ChunkCoord destChunk = _controller.Grid.WorldToChunk(targetWorldPos);

            int chebyshevJump = Math.Max(Math.Abs(destChunk.X - prevChunk.X), Math.Abs(destChunk.Z - prevChunk.Z));
            int clearThreshold = Math.Max(2, Mathf.CeilToInt((Policy.Lod1RadiusMeters + Policy.HysteresisMarginMeters) / _controller.Grid.ChunkSizeMeters) + 1);
            bool isFarJump = chebyshevJump >= clearThreshold;

            _controller.CancelAllPendingAndAdvanceGeneration(evictDistantImmediately: isFarJump);
            LastViewerJumpGeneration = _controller.RequestGeneration;
            TotalViewerJumps++;

            MoveViewerTransforms(targetWorldPos);

            _lastAnchorPos = targetWorldPos;
            _hasLastAnchorPos = true;
            _latestAnchor = new StreamingAnchorState(targetWorldPos, Vector3.zero, ResolveViewerForward());
            _hasLatestAnchor = true;

            if (isFarJump)
            {
                _simResidency?.Reset();
                if (TrafficManager != null)
                {
                    if (TrafficManager.IsInitialized)
                    {
                        TrafficManager.ClearSimulation();
                    }
                    _pendingJumpReinitialize = true;
                }
            }

            bool ready = _controller.AreSimulationChunksReady(_latestAnchor, in Policy);
            _waitingForSimulationData = !ready;
        }

        private void MoveViewerTransforms(Vector3 targetWorldPos)
        {
            if (ViewerController != null)
            {
                float alt = Mathf.Max(ViewerController.MinAltitude, ViewerController.transform.position.y);
                ViewerController.transform.position = new Vector3(targetWorldPos.x, targetWorldPos.y > 0.01f ? targetWorldPos.y : alt, targetWorldPos.z);
            }

            if (AnchorTransform != null)
            {
                AnchorTransform.position = targetWorldPos;
            }
            else if (PrimaryCamera != null && (ViewerController == null || PrimaryCamera.transform != ViewerController.transform))
            {
                float camY = Mathf.Max(1.8f, PrimaryCamera.transform.position.y);
                PrimaryCamera.transform.position = new Vector3(targetWorldPos.x, targetWorldPos.y > 0.01f ? targetWorldPos.y : camY, targetWorldPos.z);
            }
            else if (ViewerController == null)
            {
                transform.position = targetWorldPos;
            }
        }

        private Vector3 ResolveViewerForward()
        {
            if (ViewerController != null) return ViewerController.transform.forward;
            if (AnchorTransform != null) return AnchorTransform.forward;
            if (PrimaryCamera != null) return PrimaryCamera.transform.forward;
            return transform.forward;
        }

        private void TryBootstrapLocalTrafficFromReadyTopology(StreamingAnchorState anchor)
        {
            if (_controller == null || TrafficManager == null)
            {
                _pendingOfflineTrafficBootstrap = false;
                _pendingJumpReinitialize = false;
                return;
            }

            if (TrafficManager.IsInitialized && !_pendingJumpReinitialize)
            {
                _pendingOfflineTrafficBootstrap = false;
                return;
            }

            _controller.CollectReadySimulationWindowChunks(anchor, in Policy, _readySimWindowScratch);
            if (_readySimWindowScratch.Count == 0)
            {
                return;
            }

            RoadNetworkData localStitched = _controller.Topology.BuildStitchedNetwork(_readySimWindowScratch);
            if (localStitched.Lanes == null || localStitched.Lanes.Count == 0)
            {
                // Roadless area: remain waiting quietly without crashing; once viewer moves to roaded chunks, traffic initializes.
                return;
            }

            if (_offlineRandomSeed != 0u)
            {
                TrafficManager.Config.RandomSeed = _offlineRandomSeed;
            }

            TrafficManager.InitializeSimulation(localStitched);
            EnsureSessionHookBound();

            if (TrafficManager.IsInitialized && _simResidency != null)
            {
                _simResidency.Reset();
                _simResidency.Window.Evaluate(anchor, _controller.Grid, in Policy, _controller.Topology);
                _simResidency.Window.MarkEpochCommitted(_controller.Topology.TopologyRevision, _readySimWindowScratch);

                if (EnableVoronoiMesoOnSwap && TrafficManager.Engine != null && TrafficManager.Engine.MesoCoordinator == null)
                {
                    TrafficManager.Engine.SetMesoCoordinator(new VoronoiMesoCoordinator(TrafficManager.Engine.Graph));
                }
            }

            _pendingOfflineTrafficBootstrap = false;
            _pendingJumpReinitialize = false;
        }

        private void EnsureSessionHookBound()
        {
            TrafficSimulationSession targetSession = TrafficManager != null ? TrafficManager.Session : null;
            if (ReferenceEquals(_boundSession, targetSession)) return;

            UnbindSessionHook();
            if (targetSession != null)
            {
                _preStepGateDelegate ??= OnBeforeTrafficSimulationStep;
                targetSession.SetPreStepGate(_preStepGateDelegate);
                _boundSession = targetSession;
            }
        }

        private void UnbindSessionHook()
        {
            if (_boundSession != null && _preStepGateDelegate != null)
            {
                if (_boundSession.Engine != null)
                {
                    _boundSession.Engine.CurrentSpawnProtection = SpawnProtectionVolume.Disabled;
                }
                _boundSession.ClearPreStepGate(_preStepGateDelegate);
            }
            _boundSession = null;
        }

        private bool OnBeforeTrafficSimulationStep(int stepIndex, float dt)
        {
            if (_controller == null)
            {
                return true;
            }

            StreamingAnchorState anchor = _hasLatestAnchor ? _latestAnchor : CaptureAnchorState(dt);
            if (!_controller.AreSimulationChunksReady(anchor, in Policy))
            {
                _waitingForSimulationData = true;
                return false;
            }

            _waitingForSimulationData = false;

            if (TrafficManager == null)
            {
                return true;
            }

            if (!TrafficManager.IsInitialized)
            {
                if (_pendingOfflineTrafficBootstrap || _pendingJumpReinitialize)
                {
                    TryBootstrapLocalTrafficFromReadyTopology(anchor);
                }
                return TrafficManager.IsInitialized;
            }

            TrafficSimulationEngine engine = TrafficManager.Engine;
            engine.CurrentSpawnProtection = BuildSpawnProtectionFromCamera(PrimaryCamera, in anchor);

            if (EnableSimulationResidency && _simResidency != null)
            {
                _simResidency.Window.MinTicksBetweenRebuilds = Math.Max(0, MinTicksBetweenSimRebuilds);
                _simResidency.TickAtStepBoundary(
                    anchor,
                    _controller.Grid,
                    in Policy,
                    _controller.Topology,
                    engine);
            }

            return true;
        }

        private StreamingAnchorState CaptureAnchorState(float dt)
        {
            if (ViewerController != null)
            {
                Transform t = ViewerController.transform;
                return new StreamingAnchorState(t.position, ViewerController.CurrentVelocity, t.forward);
            }

            Transform anchor = AnchorTransform != null
                ? AnchorTransform
                : (PrimaryCamera != null ? PrimaryCamera.transform : transform);

            Vector3 pos = anchor.position;
            Vector3 vel = Vector3.zero;
            if (_hasLastAnchorPos && dt > 1e-4f)
            {
                Vector3 delta = pos - _lastAnchorPos;
                if (delta.sqrMagnitude <= 250f * 250f)
                {
                    vel = Vector3.ClampMagnitude(delta / dt, 250f);
                }
            }
            _lastAnchorPos = pos;
            _hasLastAnchorPos = true;
            return new StreamingAnchorState(pos, vel, anchor.forward);
        }

        public static string ResolveOfflineStorePath(string configuredPath)
        {
            if (Path.IsPathRooted(configuredPath))
                return Path.GetFullPath(configuredPath);

            string streamingCandidate = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, configuredPath));
            if (Directory.Exists(streamingCandidate))
                return streamingCandidate;

            string projectCandidate = Path.GetFullPath(Path.Combine(Application.dataPath, "..", configuredPath));
            if (Directory.Exists(projectCandidate))
                return projectCandidate;

            return streamingCandidate;
        }

        private ChunkMaterialProviders BuildMaterialProviders()
        {
            if (MaterialCatalog == null && FeatureCatalog == null) return new ChunkMaterialProviders();
            return new ChunkMaterialProviders
            {
                Roads = MaterialCatalog,
                Buildings = MaterialCatalog,
                BuildingVariants = MaterialCatalog,
                BuildingVariantMeshes = MaterialCatalog,
                BuildingPrefabs = MaterialCatalog,
                Environment = MaterialCatalog,
                StreetDressing = MaterialCatalog,
                Features = FeatureCatalog,
                ShowTechnicalOverlay = ShowTechnicalOverlay
            };
        }
    }
}
