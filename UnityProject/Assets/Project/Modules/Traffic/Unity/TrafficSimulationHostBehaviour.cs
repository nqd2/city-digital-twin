using System;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Abstract MonoBehaviour runtime host for the Jobs + Burst traffic simulation engine.
    /// Owns all serialized Inspector fields, delegates simulation lifecycle to pure TrafficSimulationSession,
    /// and exposes virtual renderer hooks overridden by Bootstrap's TrafficSimulationManager.
    ///
    /// Living in Project.Traffic breaks the Bootstrap <-> Visualization / TrafficAI cycle while
    /// preserving binary Unity scene PPtr references to TrafficSimulationManager.
    /// </summary>
    public abstract class TrafficSimulationHostBehaviour : MonoBehaviour
    {
        [Header("Network & Fleet Configuration")]
        [Tooltip("Canonical RoadNetworkAsset to simulate. Can also be initialized from code via InitializeSimulation().")]
        public RoadNetworkAsset NetworkAsset;

        public const int MaxTargetVehicles = TrafficSimulationSession.DefaultMaxTargetVehicles;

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

        private readonly TrafficSimulationSession _session = new TrafficSimulationSession();

        public event Action<TrafficSimulationEngine> OnSimulationInitialized;

        public TrafficSimulationSession Session => _session;
        public bool IsInitialized => _isInitialized && _session.IsInitialized;
        public bool IsPaused => _isPaused;
        public int ActiveVehicleCount => IsInitialized ? _session.ActiveVehicleCount : _activeVehicleCount;
        public TrafficSimulationEngine Engine => _session.Engine;
        public TrafficSimulationMetrics Metrics => IsInitialized ? _session.Metrics : default;
        public ITrafficDecisionProvider AttachedDecisionProvider => _session.AttachedDecisionProvider;

        public IVehicleBrainRoleProvider BrainRoleProvider { get; private set; }

        public void RegisterBrainRoleProvider(IVehicleBrainRoleProvider provider)
        {
            BrainRoleProvider = provider;
        }

        public void UnregisterBrainRoleProvider(IVehicleBrainRoleProvider provider)
        {
            if (ReferenceEquals(BrainRoleProvider, provider))
                BrainRoleProvider = null;
        }

        protected virtual void Start()
        {
            if (AutoStart && NetworkAsset != null && NetworkAsset.Data != null)
            {
                InitializeSimulation(NetworkAsset.Data);
            }
        }

        protected virtual void Update()
        {
            if (!IsInitialized) return;

            if (!_isPaused)
            {
                _session.Advance(Time.deltaTime, TimeScale, FixedStepSec);
                _activeVehicleCount = _session.ActiveVehicleCount;
            }
        }

        protected virtual void LateUpdate()
        {
            if (!IsInitialized) return;
            OnRenderFrame();
        }

        protected virtual void OnDisable()
        {
            ClearSimulation();
        }

        protected virtual void OnDestroy()
        {
            ClearSimulation();
        }

        protected virtual void OnDrawGizmos()
        {
            if (!IsInitialized) return;
            OnDrawDebugGizmos();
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

            TrafficMapDescriptor descriptor = Adapters.OsmRoadNetworkMapAdapter.ToMapDescriptor(networkData);
            if (UseBoulevardFocusFilter)
            {
                descriptor = Adapters.OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(
                    descriptor, BoulevardFocusRadiusMeters, BoulevardFocusCenter);
            }
            InitializeSimulation(descriptor);
        }

        /// <summary>
        /// Compiles a map-agnostic TrafficMapDescriptor into unmanaged TrafficGraphData, spawns the initial O-D fleet,
        /// re-attaches any stored external decision provider, initializes visuals via virtual hooks,
        /// and raises OnSimulationInitialized. Disposes any previous unmanaged resources cleanly.
        /// </summary>
        public void InitializeSimulation(TrafficMapDescriptor descriptor)
        {
            if (descriptor == null || descriptor.Lanes == null || descriptor.Lanes.Count == 0)
            {
                Debug.LogWarning("[TrafficSimulationManager] Cannot initialize simulation: TrafficMapDescriptor is null or has 0 lanes.");
                return;
            }

            ClearSimulation();

            bool initialized = _session.Initialize(
                descriptor,
                VehicleCount,
                TargetSpeedMps,
                Config,
                maxTargetVehicles: MaxTargetVehicles,
                spawnInitialFleet: true,
                raiseInitializedEvent: false);

            if (!initialized)
            {
                return;
            }

            _isInitialized = true;
            _isPaused = false;
            _activeVehicleCount = _session.ActiveVehicleCount;
            _activeSignalCount = _session.ActiveSignalCount;

            OnInitializeRenderers();

            TrafficSimulationEngine engine = _session.Engine;
            Debug.Log($"[TrafficSimulationManager] Clean-room Jobs+Burst simulation initialized: " +
                      $"{_activeVehicleCount} active vehicles, {engine.Graph.Lanes.Length} lanes, " +
                      $"{engine.Graph.Transitions.Length} transitions, {_activeSignalCount} signaled junctions.");

            OnSimulationInitialized?.Invoke(engine);
        }

        /// <summary>
        /// Stores an external per-vehicle decision provider (e.g. BrainFramework adapter) and applies it
        /// immediately if the engine is initialized. Automatically re-applied whenever InitializeSimulation runs.
        /// </summary>
        public void AttachDecisionProvider(ITrafficDecisionProvider provider, TrafficDecisionOptions options = default)
        {
            _session.AttachDecisionProvider(provider, options);
        }

        /// <summary>
        /// Detaches the stored external decision provider and resumes pure Burst simulation.
        /// </summary>
        public void DetachDecisionProvider()
        {
            _session.DetachDecisionProvider();
        }

        public void TogglePause()
        {
            SetPaused(!_isPaused);
        }

        public void SetPaused(bool paused)
        {
            _isPaused = paused;
            _session.SetPaused(paused);
        }

        public void StepOnce(float dt)
        {
            if (!IsInitialized) return;
            _isPaused = true;
            _session.StepOnce(dt);
            _activeVehicleCount = _session.ActiveVehicleCount;
        }

        public void SetTargetVehicleCount(int count)
        {
            VehicleCount = Mathf.Clamp(count, 0, MaxTargetVehicles);
            _session.SetTargetVehicleCount(VehicleCount, MaxTargetVehicles);
        }

        public void SyncConfigToEngine()
        {
            _session.SyncConfig(Config, TargetSpeedMps, VehicleCount);
        }

        public void RespawnVehicles()
        {
            if (!IsInitialized) return;
            _session.RespawnVehicles(Config, TargetSpeedMps, VehicleCount);
            _activeVehicleCount = _session.ActiveVehicleCount;
        }

        /// <summary>
        /// Disposes all unmanaged NativeArrays, pathfinder buffers, and procedural GPU resources.
        /// </summary>
        public void ClearSimulation()
        {
            _session.Clear();
            OnDisposeRenderers();

            _isInitialized = false;
            _isPaused = false;
            _activeVehicleCount = 0;
            _activeSignalCount = 0;
        }

        /// <summary>
        /// Optional hook invoked right after the simulation engine is initialized and before
        /// OnSimulationInitialized is broadcast. Subclasses initialize GPU/debug renderers here.
        /// </summary>
        protected virtual void OnInitializeRenderers()
        {
        }

        /// <summary>
        /// Invoked every LateUpdate() while IsInitialized is true after simulation stepping and camera updates.
        /// </summary>
        protected virtual void OnRenderFrame()
        {
        }

        /// <summary>
        /// Invoked from OnDrawGizmos() while IsInitialized is true.
        /// </summary>
        protected virtual void OnDrawDebugGizmos()
        {
        }

        /// <summary>
        /// Invoked from ClearSimulation() to dispose any renderer/GPU resources owned by subclasses.
        /// </summary>
        protected virtual void OnDisposeRenderers()
        {
        }
    }
}
