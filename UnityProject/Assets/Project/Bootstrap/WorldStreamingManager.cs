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
using UnityEngine;

namespace Project.Bootstrap
{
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
        private readonly StreamingViewerJumpController _jumpController = new StreamingViewerJumpController();
        private bool _waitingForSimulationData;
        private bool _pendingOfflineTrafficBootstrap;
        private bool _pendingJumpReinitialize;
        private int _offlineTargetVehicles = 120;
        private uint _offlineRandomSeed = 12345u;
        private int _lastSimSwapFrame = -1;
        private readonly List<ChunkCoord> _readySimWindowScratch = new List<ChunkCoord>();

        public bool IsRunning => _controller != null;
        public bool IsWaitingForSimulationData => _waitingForSimulationData;
        public int LastViewerJumpGeneration => _jumpController.LastViewerJumpGeneration;
        public int TotalViewerJumps => _jumpController.TotalViewerJumps;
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

            StreamingAnchorState anchor = _jumpController.CaptureAnchorState(
                ViewerController, AnchorTransform, PrimaryCamera, transform, Time.unscaledDeltaTime);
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

            StreamingBootstrapService.ConfigureTrafficForOfflineStore(
                TrafficManager, _offlineTargetVehicles, _offlineRandomSeed);

            InitializeWithDataSourceInternal(store, ownedStore: store, enableOfflineBootstrap: true);
        }

        /// <summary>
        /// Teleports the viewer/anchor to a WGS84 latitude/longitude inside the active coordinate frame,
        /// increments <see cref="WorldStreamingController.RequestGeneration"/>, cancels stale disk/build tasks,
        /// and holds simulation stepping until destination chunks are ready.
        /// </summary>
        public void JumpToCoordinate(double latitude, double longitude, float elevation = 0f)
        {
            ViewerJumpResult result = _jumpController.JumpToCoordinate(
                _controller,
                in Policy,
                ViewerController,
                AnchorTransform,
                PrimaryCamera,
                transform,
                _simResidency,
                TrafficManager,
                latitude,
                longitude,
                elevation);

            if (result.RequiresTrafficReinitialize)
            {
                _pendingJumpReinitialize = true;
            }
            _waitingForSimulationData = result.WaitingForSimulationData;
        }

        /// <summary>
        /// Locates an OSM element in the active <see cref="OfflineChunkStore"/> via O(log N) disk binary search
        /// and jumps the viewer/anchor directly to its world position.
        /// </summary>
        public bool TryJumpToOsmFeature(OsmElementKind kind, ulong osmId)
        {
            if (!_jumpController.TryJumpToOsmFeature(
                    _controller,
                    _ownedOfflineStore,
                    in Policy,
                    ViewerController,
                    AnchorTransform,
                    PrimaryCamera,
                    transform,
                    _simResidency,
                    TrafficManager,
                    kind,
                    osmId,
                    out ViewerJumpResult result))
            {
                return false;
            }

            if (result.RequiresTrafficReinitialize)
            {
                _pendingJumpReinitialize = true;
            }
            _waitingForSimulationData = result.WaitingForSimulationData;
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
            return StreamingBootstrapService.BakeOfflineStoreFromPbfFile(
                pbfPath, outputStoreDir, originLatitude, originLongitude, chunkSizeMeters);
        }

        public static OfflineBakeSummary BakeOfflineStoreFromProjectedFile(
            string projectedBinPath,
            string outputStoreDir,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters)
        {
            return StreamingBootstrapService.BakeOfflineStoreFromProjectedFile(
                projectedBinPath, outputStoreDir, chunkSizeMeters);
        }

        /// <summary>
        /// Advances visual chunk streaming, evaluates local simulation readiness, and updates the latest anchor
        /// snapshot consumed by the simulation step-boundary hook (decoupling epoch debounce from render frame rate).
        /// </summary>
        public void StepStreaming(StreamingAnchorState anchor)
        {
            if (_controller == null) return;

            EnsureSessionHookBound();
            _jumpController.RecordAnchor(anchor);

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
            _jumpController.ResetAnchorTracking();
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
            return StreamingViewerJumpController.BuildSpawnProtectionFromCamera(
                cam, in anchor, frustumMarginMeters, nearExclusionRadiusMeters, lookaheadSeconds);
        }

        public static string ResolveOfflineStorePath(string configuredPath)
        {
            return StreamingBootstrapService.ResolveOfflineStorePath(configuredPath);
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
            ChunkMaterialProviders providers = StreamingBootstrapService.BuildMaterialProviders(
                MaterialCatalog, FeatureCatalog, ShowTechnicalOverlay);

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
            _jumpController.ResetAnchorTracking();
            _pendingOfflineTrafficBootstrap = enableOfflineBootstrap ||
                                             (TrafficManager != null && !TrafficManager.IsInitialized && !(dataSource is RoadNetworkPartitionSource));
            _pendingJumpReinitialize = false;
            EnsureSessionHookBound();
        }

        private void TryBootstrapLocalTrafficFromReadyTopology(StreamingAnchorState anchor)
        {
            StreamingBootstrapService.TryBootstrapLocalTraffic(
                _controller,
                TrafficManager,
                _simResidency,
                anchor,
                in Policy,
                _offlineRandomSeed,
                EnableVoronoiMesoOnSwap,
                _readySimWindowScratch,
                EnsureSessionHookBound,
                ref _pendingOfflineTrafficBootstrap,
                ref _pendingJumpReinitialize);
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

            StreamingAnchorState anchor = _jumpController.GetLatestOrCapturedAnchor(
                ViewerController, AnchorTransform, PrimaryCamera, transform, dt);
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

            if (EnableSimulationResidency && _simResidency != null && _lastSimSwapFrame != Time.frameCount)
            {
                _lastSimSwapFrame = Time.frameCount;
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
    }
}
