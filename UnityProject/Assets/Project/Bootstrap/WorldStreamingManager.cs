using System;
using Project.Configuration.Hanoi;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.Visualization.Camera;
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
    /// Opt-in runtime MonoBehaviour host wiring <see cref="WorldStreamingController"/> and
    /// <see cref="SimulationResidencyCoordinator"/> to <see cref="MinecraftViewerController"/>,
    /// <see cref="TrafficSimulationManager"/>, and <see cref="HanoiMaterialCatalog"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WorldStreamingManager : MonoBehaviour
    {
        [Header("Data & Regional Materials")]
        public RoadNetworkAsset SourceNetworkAsset;
        public HanoiMaterialCatalog MaterialCatalog;
        public Transform WorldRoot;

        [Header("Runtime Hosts")]
        public TrafficSimulationManager TrafficManager;
        public MinecraftViewerController ViewerController;
        public Transform AnchorTransform;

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

        private WorldStreamingController _controller;
        private SimulationResidencyCoordinator _simResidency;
        private Vector3 _lastAnchorPos;
        private bool _hasLastAnchorPos;

        public bool IsRunning => _controller != null;
        public WorldStreamingController Controller => _controller;
        public SimulationResidencyCoordinator SimulationResidency => _simResidency;
        public StreamingTelemetrySnapshot Telemetry => _controller != null ? _controller.Telemetry : default;

        private void Start()
        {
            if (AutoStart && SourceNetworkAsset != null && SourceNetworkAsset.Data != null)
            {
                InitializeWithNetwork(SourceNetworkAsset.Data);
            }
        }

        private void Update()
        {
            if (_controller == null) return;

            StreamingAnchorState anchor = CaptureAnchorState(Time.unscaledDeltaTime);
            StepStreaming(anchor);
        }

        private void OnDisable()
        {
            Shutdown();
        }

        private void OnDestroy()
        {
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
            if (dataSource == null) throw new ArgumentNullException(nameof(dataSource));
            Shutdown();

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
        }

        public void StepStreaming(StreamingAnchorState anchor)
        {
            if (_controller == null) return;

            _controller.Policy = Policy;
            _controller.Budget = Budget;
            _controller.GenerateColliders = GenerateColliders;
            _controller.Tick(anchor);

            if (EnableSimulationResidency && _simResidency != null &&
                TrafficManager != null && TrafficManager.IsInitialized)
            {
                _simResidency.TickAtStepBoundary(
                    anchor,
                    _controller.Grid,
                    in Policy,
                    _controller.Topology,
                    TrafficManager.Engine);
            }
        }

        public void Shutdown()
        {
            _controller?.Dispose();
            _controller = null;
            _simResidency?.Reset();
            _simResidency = null;
            _hasLastAnchorPos = false;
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
                : (Camera.main != null ? Camera.main.transform : transform);

            Vector3 pos = anchor.position;
            Vector3 vel = Vector3.zero;
            if (_hasLastAnchorPos && dt > 1e-4f)
            {
                Vector3 delta = pos - _lastAnchorPos;
                // Ignore teleport jumps (e.g. camera preset switches) so velocity prefetch does not spike
                if (delta.sqrMagnitude <= 250f * 250f)
                {
                    vel = Vector3.ClampMagnitude(delta / dt, 250f);
                }
            }
            _lastAnchorPos = pos;
            _hasLastAnchorPos = true;
            return new StreamingAnchorState(pos, vel, anchor.forward);
        }

        private ChunkMaterialProviders BuildMaterialProviders()
        {
            if (MaterialCatalog == null) return new ChunkMaterialProviders();
            return new ChunkMaterialProviders
            {
                Roads = MaterialCatalog,
                Buildings = MaterialCatalog,
                BuildingVariants = MaterialCatalog,
                BuildingVariantMeshes = MaterialCatalog,
                Environment = MaterialCatalog
            };
        }
    }
}
