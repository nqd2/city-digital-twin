using System;
using Project.RoadNetwork;
using Project.Traffic.Adapters;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Pure non-MonoBehaviour traffic simulation session owning TrafficSimulationEngine,
    /// fixed-step clock accumulation, external decision provider lifecycle, and leak-free disposal.
    /// Directly unit-testable without Unity GameObjects or rendering dependencies.
    /// </summary>
    public sealed class TrafficSimulationSession : IDisposable
    {
        public const int DefaultMaxTargetVehicles = 3000;

        private TrafficSimulationEngine _engine;
        private float _stepAccumulator;
        private bool _isPaused;
        private ITrafficDecisionProvider _attachedDecisionProvider;
        private TrafficDecisionOptions _attachedDecisionOptions = TrafficDecisionOptions.Default;
        private Func<int, float, bool> _preStepGate;

        public event Action<TrafficSimulationEngine> OnSimulationInitialized;

        /// <summary>
        /// Optional step-boundary gate invoked immediately before each actual fixed simulation step
        /// in both <see cref="Advance"/> and <see cref="StepOnce"/> (never called when paused or 0 substeps run).
        /// Return false to hold the step when required streamed simulation data is still loading.
        /// </summary>
        public void SetPreStepGate(Func<int, float, bool> gate)
        {
            _preStepGate = gate;
        }

        public void ClearPreStepGate(Func<int, float, bool> gate)
        {
            if (_preStepGate == gate)
            {
                _preStepGate = null;
            }
        }

        public TrafficSimulationEngine Engine => _engine;
        public bool IsInitialized => _engine != null && _engine.IsInitialized;
        public bool IsPaused => _isPaused;
        public int ActiveVehicleCount => IsInitialized ? _engine.ActiveVehicleCount : 0;
        public int ActiveSignalCount => IsInitialized ? _engine.Graph.SignaledJunctionCount : 0;
        public TrafficSimulationMetrics Metrics => IsInitialized ? _engine.Metrics : default;
        public ITrafficDecisionProvider AttachedDecisionProvider => _attachedDecisionProvider;
        public TrafficDecisionOptions AttachedDecisionOptions => _attachedDecisionOptions;

        /// <summary>
        /// Converts RoadNetworkData via OsmRoadNetworkMapAdapter (optionally applying the arterial
        /// boulevard focus filter) and initializes the simulation engine.
        /// </summary>
        public bool Initialize(
            RoadNetworkData networkData,
            int vehicleCount,
            float targetSpeedMps,
            TrafficConfig config,
            bool useBoulevardFocusFilter = false,
            float boulevardFocusRadiusMeters = 220f,
            Vector3 boulevardFocusCenter = default,
            int maxTargetVehicles = DefaultMaxTargetVehicles,
            bool spawnInitialFleet = true,
            bool raiseInitializedEvent = true)
        {
            if (networkData == null || networkData.Lanes == null || networkData.Lanes.Count == 0)
            {
                return false;
            }

            TrafficMapDescriptor descriptor = OsmRoadNetworkMapAdapter.ToMapDescriptor(networkData);
            if (useBoulevardFocusFilter)
            {
                descriptor = OsmRoadNetworkMapAdapter.FilterBoulevardDescriptor(
                    descriptor,
                    boulevardFocusRadiusMeters,
                    boulevardFocusCenter);
            }

            return Initialize(
                descriptor,
                vehicleCount,
                targetSpeedMps,
                config,
                maxTargetVehicles,
                spawnInitialFleet,
                raiseInitializedEvent);
        }

        /// <summary>
        /// Compiles a map-agnostic TrafficMapDescriptor into TrafficGraphData, spawns the initial O-D fleet,
        /// re-attaches any stored external decision provider, and optionally raises OnSimulationInitialized.
        /// Disposes any previously active engine cleanly.
        /// </summary>
        public bool Initialize(
            TrafficMapDescriptor descriptor,
            int vehicleCount,
            float targetSpeedMps,
            TrafficConfig config,
            int maxTargetVehicles = DefaultMaxTargetVehicles,
            bool spawnInitialFleet = true,
            bool raiseInitializedEvent = true)
        {
            if (descriptor == null || descriptor.Lanes == null || descriptor.Lanes.Count == 0)
            {
                return false;
            }

            Clear();

            int capacity = Mathf.Max(maxTargetVehicles, vehicleCount + 128);
            _engine = new TrafficSimulationEngine(
                descriptor,
                vehicleCount,
                targetSpeedMps,
                config,
                initialCapacity: capacity,
                spawnInitialFleet: spawnInitialFleet);

            if (_attachedDecisionProvider != null)
            {
                _engine.SetDecisionProvider(_attachedDecisionProvider, _attachedDecisionOptions);
            }

            _stepAccumulator = 0f;
            _isPaused = false;

            if (raiseInitializedEvent)
            {
                OnSimulationInitialized?.Invoke(_engine);
            }

            return true;
        }

        /// <summary>
        /// Advances the fixed-timestep accumulator and steps the engine up to maxSubSteps times.
        /// Returns the number of fixed simulation steps executed.
        /// </summary>
        public int Advance(float deltaTime, float timeScale, float fixedStepSec, int maxSubSteps = 4)
        {
            if (!IsInitialized || _isPaused)
            {
                return 0;
            }

            float scaledDt = Mathf.Min(deltaTime, 0.1f) * Mathf.Clamp(timeScale, 0.05f, 4.0f);
            _stepAccumulator += scaledDt;

            float step = Mathf.Clamp(fixedStepSec, 1f / 120f, 0.05f);
            int subSteps = 0;
            while (_stepAccumulator >= step && subSteps < maxSubSteps)
            {
                if (_preStepGate != null && !_preStepGate(_engine.StepIndex, step))
                {
                    // Hold simulation state without burning steps when required chunk I/O is pending
                    _stepAccumulator = Mathf.Min(_stepAccumulator, step);
                    break;
                }

                _engine.Step(step);
                _stepAccumulator -= step;
                subSteps++;
            }

            // Avoid spiral of death if frame drops
            if (_stepAccumulator > step * 2f)
            {
                _stepAccumulator = 0f;
            }

            return subSteps;
        }

        /// <summary>
        /// Pauses continuous playback and advances the simulation by a single explicit timestep.
        /// </summary>
        public void StepOnce(float dt)
        {
            if (!IsInitialized) return;
            _isPaused = true;
            if (_preStepGate != null && !_preStepGate(_engine.StepIndex, dt))
            {
                return;
            }
            _engine.Step(dt);
        }

        public void TogglePause()
        {
            _isPaused = !_isPaused;
        }

        public void SetPaused(bool paused)
        {
            _isPaused = paused;
        }

        /// <summary>
        /// Stores an external per-vehicle decision provider and applies it immediately if initialized.
        /// Automatically re-applied across subsequent Initialize() calls.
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

        public void SetTargetVehicleCount(int count, int maxTargetVehicles = DefaultMaxTargetVehicles)
        {
            int clamped = Mathf.Clamp(count, 0, maxTargetVehicles);
            if (IsInitialized)
            {
                _engine.TargetVehicleCount = clamped;
            }
        }

        public void SyncConfig(TrafficConfig config, float targetSpeedMps, int vehicleCount)
        {
            if (!IsInitialized) return;
            _engine.Config = config;
            _engine.GlobalMaxSpeedMps = targetSpeedMps;
            _engine.TargetVehicleCount = vehicleCount;
        }

        public void RespawnVehicles(TrafficConfig config, float targetSpeedMps, int vehicleCount)
        {
            if (!IsInitialized) return;
            SyncConfig(config, targetSpeedMps, vehicleCount);
            _engine.RespawnAll();
        }

        /// <summary>
        /// Disposes the underlying unmanaged TrafficSimulationEngine and resets clock state.
        /// Preserves stored decision provider registration for future Initialize() calls.
        /// </summary>
        public void Clear()
        {
            _engine?.Dispose();
            _engine = null;
            _stepAccumulator = 0f;
            _isPaused = false;
        }

        public void Dispose()
        {
            Clear();
        }
    }
}
