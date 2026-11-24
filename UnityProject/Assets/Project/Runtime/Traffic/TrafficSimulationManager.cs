using Project.Runtime.MapData;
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

        [Range(0, 2000)]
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

        [Header("TM:PE Simulation Mechanics")]
        public TrafficConfig Config = TrafficConfig.Default;

        [Header("Visuals & Scene Debug Overlays")]
        public bool RenderVehicles = true;
        public bool ShowSignalBeacons = true;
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
        private float _stepAccumulator = 0f;

        public bool IsInitialized => _isInitialized && _engine != null && _engine.IsInitialized;
        public bool IsPaused => _isPaused;
        public int ActiveVehicleCount => IsInitialized ? _engine.ActiveVehicleCount : _activeVehicleCount;
        public TrafficSimulationEngine Engine => _engine;
        public TrafficSimulationMetrics Metrics => IsInitialized ? _engine.Metrics : default;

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
                _renderer.Render(_engine, ShowSignalBeacons);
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
        /// Compiles RoadNetworkData into unmanaged TrafficGraphData, spawns the initial O-D fleet,
        /// and initializes GPU instanced visuals. Disposes any previous unmanaged resources cleanly.
        /// </summary>
        public void InitializeSimulation(RoadNetworkData networkData)
        {
            if (networkData == null || networkData.Lanes == null || networkData.Lanes.Count == 0)
            {
                Debug.LogWarning("[TrafficSimulationManager] Cannot initialize simulation: RoadNetworkData is null or has 0 lanes.");
                return;
            }

            ClearSimulation();

            int capacity = Mathf.Max(2048, VehicleCount + 128);
            _engine = new TrafficSimulationEngine(
                networkData,
                VehicleCount,
                TargetSpeedMps,
                Config,
                initialCapacity: capacity,
                spawnInitialFleet: true);

            if (RenderVehicles)
            {
                _renderer = new TrafficVisualRenderer();
            }

            _stepAccumulator = 0f;
            _isInitialized = true;
            _isPaused = false;
            _activeVehicleCount = _engine.ActiveVehicleCount;
            _activeSignalCount = _engine.Graph.SignaledJunctionCount;

            Debug.Log($"[TrafficSimulationManager] Clean-room Jobs+Burst simulation initialized: " +
                      $"{_activeVehicleCount} active vehicles, {_engine.Graph.Lanes.Length} lanes, " +
                      $"{_engine.Graph.Transitions.Length} transitions, {_activeSignalCount} signaled junctions.");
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
            VehicleCount = Mathf.Clamp(count, 0, 2000);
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

            _stepAccumulator = 0f;
            _isInitialized = false;
            _isPaused = false;
            _activeVehicleCount = 0;
            _activeSignalCount = 0;
        }
    }
}
