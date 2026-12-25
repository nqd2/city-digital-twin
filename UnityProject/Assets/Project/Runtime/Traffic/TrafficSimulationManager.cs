using System;
using Project.Runtime.MapData;
using Project.Traffic.Framework;
using UnityEngine;

namespace Project.Runtime.Traffic
{
    /// <summary>
    /// High-level MonoBehaviour runtime host for the clean-room Jobs + Burst traffic simulation engine.
    /// Consumes canonical RoadNetworkAsset / RoadNetworkData, runs fixed-step Burst simulation,
    /// renders vehicles & traffic lights via single-mesh GPU instancing, and ensures leak-free disposal.
    /// </summary>
    [DisallowMultipleComponent]
    public class TrafficSimulationManager : MonoBehaviour
    {
        [Header("Network & Fleet Configuration")]
        [Tooltip("Canonical RoadNetworkAsset to simulate. Can also be initialized from code via InitializeSimulation().")]
        public RoadNetworkAsset NetworkAsset;

        public const int MaxTargetVehicles = 3000;

        [Range(0, MaxTargetVehicles)]
        [Tooltip("Target number of active vehicles maintained via continuous O-D demand.")]
        public int VehicleCount = 150;

        [Range(3f, 35f)]
        [Tooltip("Global cruise speed ceiling in meters per second (~11.1 m/s = 40 km/h).")]
        public float TargetSpeedMps = 13.9f;

        [Range(0.1f, 4f)]
        [Tooltip("Simulation time multiplier.")]
        public float TimeScale = 1.0f;

        [Tooltip("Fixed simulation timestep in seconds (e.g. 1/30 = 0.0333s) for deterministic behavior.")]
        public float FixedStepSec = 1f / 30f;

        [Tooltip("Automatically initialize simulation in Start() if NetworkAsset is assigned.")]
        public bool AutoStart = true;

        [Header("Arterial Focus & Brain Visuals")]
        [Tooltip("When enabled, filters RoadNetworkData to major multi-lane arterials within BoulevardFocusRadiusMeters.")]
        public bool UseBoulevardFocusFilter = false;
        public Vector3 BoulevardFocusCenter = Vector3.zero;
        [Range(40f, 600f)]
        public float BoulevardFocusRadiusMeters = 220f;
        [Tooltip("When enabled, renders vehicles using per-instance colors (e.g. live Brain state colors from TrafficBrainHost).")]
        public bool ColorVehiclesByBrain = false;

        [Header("TM:PE Simulation Mechanics")]
        public TrafficConfig Config = TrafficConfig.Default;

        [Header("Visuals & Scene Debug Overlays")]
        public bool RenderVehicles = true;
        public bool ShowSignalBeacons = true;
        public bool NoTextureLaneView = false;
        public bool ShowLaneCenterlines = false;
        public bool ShowCongestionHeatmap = false;
        public bool ShowJunctionCurves = false;
        public bool ShowSampleRoutes = false;

        [Header("Runtime Status (Read-Only)")]
        [SerializeField] private bool _isInitialized = false;
        [SerializeField] private bool _isPaused = false;
        [SerializeField] private int _activeVehicleCount = 0;
        [SerializeField] private int _activeSignalCount = 0;

        private TrafficSimulationEngine _engine;
        private TrafficVisualRenderer _renderer;
        private TrafficLaneWireframeRenderer _wireframeRenderer;
        private float _stepAccumulator = 0f;
        private ITrafficDecisionProvider _attachedDecisionProvider;
        private TrafficDecisionOptions _attachedDecisionOptions = TrafficDecisionOptions.Default;

        public event Action<TrafficSimulationEngine> OnSimulationInitialized;

        public bool IsInitialized => _isInitialized && _engine != null && _engine.IsInitialized;
        public bool IsPaused => _isPaused;
        public int ActiveVehicleCount => IsInitialized ? _engine.ActiveVehicleCount : _activeVehicleCount;
        public TrafficSimulationEngine Engine => _engine;
        public TrafficSimulationMetrics Metrics => IsInitialized ? _engine.Metrics : default;
        public ITrafficDecisionProvider AttachedDecisionProvider => _attachedDecisionProvider;

        private void Start()
        {
            if (AutoStart && NetworkAsset != null && NetworkAsset.Data != null)
            {
                InitializeSimulation(NetworkAsset.Data);
            }
        }

        private void Update()
        {
            if (!IsInitialized) return;

            if (!_isPaused)
            {
                float scaledDt = Mathf.Min(Time.deltaTime, 0.1f) * Mathf.Clamp(TimeScale, 0.05f, 4.0f);
                _stepAccumulator += scaledDt;

                float step = Mathf.Clamp(FixedStepSec, 1f / 120f, 0.05f);
                int maxSubSteps = 4;
                int subSteps = 0;
                while (_stepAccumulator >= step && subSteps < maxSubSteps)
                {
                    _engine.Step(step);
                    _stepAccumulator -= step;
                    subSteps++;
                }

                // Avoid spiral of death if frame drops
                if (_stepAccumulator > step * 2f) _stepAccumulator = 0f;

                _activeVehicleCount = _engine.ActiveVehicleCount;
            }

            if (RenderVehicles && _renderer != null)
            {
                _renderer.UseInstanceColors = ColorVehiclesByBrain;
                _renderer.Render(_engine, ShowSignalBeacons);
            }

            if (NoTextureLaneView)
            {
                if (_wireframeRenderer == null) _wireframeRenderer = new TrafficLaneWireframeRenderer();
                _wireframeRenderer.Render(_engine, true);
            }
            else if (_wireframeRenderer != null)
            {
                _wireframeRenderer.Render(_engine, false);
            }
        }

        private void OnDisable()
        {
            ClearSimulation();
        }

        private void OnDestroy()
        {
            ClearSimulation();
        }

        private void OnDrawGizmos()
        {
            if (!IsInitialized) return;
            TrafficDebugOverlay.DrawGizmos(
                _engine,
                ShowLaneCenterlines,
                ShowCongestionHeatmap,
                ShowJunctionCurves,
                ShowSampleRoutes);
        }

        /// <summary>
        /// Converts RoadNetworkData via OsmRoadNetworkMapAdapter and initializes the traffic simulation engine.
        /// </summary>
        public void InitializeSimulation(RoadNetworkData networkData)
        {
            if (networkData == null || networkData.Lanes == null || networkData.Lanes.Count == 0)
            {
                Debug.LogWarning("[TrafficSimulationManager] Cannot initialize simulation: RoadNetworkData is null or has 0 lanes.");
                return;
            }

            TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(networkData);
            if (UseBoulevardFocusFilter)
            {
                descriptor = OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(
                    descriptor, BoulevardFocusRadiusMeters, BoulevardFocusCenter);
            }
            InitializeSimulation(descriptor);
        }

        /// <summary>
        /// Compiles a map-agnostic TrafficMapDescriptor into unmanaged TrafficGraphData, spawns the initial O-D fleet,
        /// re-attaches any stored external decision provider, initializes GPU instanced visuals, and raises OnSimulationInitialized.
        /// Disposes any previous unmanaged resources cleanly.
        /// </summary>
        public void InitializeSimulation(TrafficMapDescriptor descriptor)
        {
            if (descriptor == null || descriptor.Lanes == null || descriptor.Lanes.Count == 0)
            {
                Debug.LogWarning("[TrafficSimulationManager] Cannot initialize simulation: TrafficMapDescriptor is null or has 0 lanes.");
                return;
            }

            ClearSimulation();

            int capacity = Mathf.Max(MaxTargetVehicles, VehicleCount + 128);
            _engine = new TrafficSimulationEngine(
                descriptor,
                VehicleCount,
                TargetSpeedMps,
                Config,
                initialCapacity: capacity,
                spawnInitialFleet: true);

            if (_attachedDecisionProvider != null)
            {
                _engine.SetDecisionProvider(_attachedDecisionProvider, _attachedDecisionOptions);
            }

            if (RenderVehicles)
            {
                _renderer = new TrafficVisualRenderer { UseInstanceColors = ColorVehiclesByBrain };
            }

            _stepAccumulator = 0f;
            _isInitialized = true;
            _isPaused = false;
            _activeVehicleCount = _engine.ActiveVehicleCount;
            _activeSignalCount = _engine.Graph.SignaledJunctionCount;

            Debug.Log($"[TrafficSimulationManager] Clean-room Jobs+Burst simulation initialized: " +
                      $"{_activeVehicleCount} active vehicles, {_engine.Graph.Lanes.Length} lanes, " +
                      $"{_engine.Graph.Transitions.Length} transitions, {_activeSignalCount} signaled junctions.");

            OnSimulationInitialized?.Invoke(_engine);
        }

        /// <summary>
        /// Stores an external per-vehicle decision provider (e.g. BrainFramework adapter) and applies it
        /// immediately if the engine is initialized. Automatically re-applied whenever InitializeSimulation runs.
        /// </summary>
        public void AttachDecisionProvider(ITrafficDecisionProvider provider, TrafficDecisionOptions options = default)
        {
            if (provider == null)
            {
                DetachDecisionProvider();
                return;
            }

            _attachedDecisionProvider = provider;
            _attachedDecisionOptions = options;

            if (IsInitialized)
            {
                _engine.SetDecisionProvider(_attachedDecisionProvider, _attachedDecisionOptions);
            }
        }

        /// <summary>
        /// Detaches the stored external decision provider and resumes pure Burst simulation.
        /// </summary>
        public void DetachDecisionProvider()
        {
            _attachedDecisionProvider = null;
            _attachedDecisionOptions = TrafficDecisionOptions.Default;
            _engine?.ClearDecisionProvider();
        }

        public void TogglePause()
        {
            SetPaused(!_isPaused);
        }

        public void SetPaused(bool paused)
        {
            _isPaused = paused;
        }

        public void StepOnce(float dt)
        {
            if (!IsInitialized) return;
            _isPaused = true;
            _engine.Step(dt);
            _activeVehicleCount = _engine.ActiveVehicleCount;
        }

        public void SetTargetVehicleCount(int count)
        {
            VehicleCount = Mathf.Clamp(count, 0, MaxTargetVehicles);
            if (IsInitialized)
            {
                _engine.TargetVehicleCount = VehicleCount;
            }
        }

        public void SyncConfigToEngine()
        {
            if (IsInitialized)
            {
                _engine.Config = Config;
                _engine.GlobalMaxSpeedMps = TargetSpeedMps;
                _engine.TargetVehicleCount = VehicleCount;
            }
        }

        public void RespawnVehicles()
        {
            if (!IsInitialized) return;
            SyncConfigToEngine();
            _engine.RespawnAll();
            _activeVehicleCount = _engine.ActiveVehicleCount;
        }

        /// <summary>
        /// Disposes all unmanaged NativeArrays, pathfinder buffers, and procedural GPU resources.
        /// </summary>
        public void ClearSimulation()
        {
            _engine?.Dispose();
            _engine = null;

            _renderer?.Dispose();
            _renderer = null;

            _wireframeRenderer?.Dispose();
            _wireframeRenderer = null;

            _stepAccumulator = 0f;
            _isInitialized = false;
            _isPaused = false;
            _activeVehicleCount = 0;
            _activeSignalCount = 0;
        }
    }
}
