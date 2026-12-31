using Project.Traffic;
using Project.Visualization.Camera;
using UnityEngine;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Decoupled HUD presenter mediating between TrafficSimulationHostBehaviour / optional MinecraftViewerController
    /// and the uGUI panels. Produces immutable TrafficHudState snapshots and dispatches all user commands safely
    /// without per-frame FindObjectOfType polling or requiring an active Camera.
    /// </summary>
    public sealed class TrafficHudPresenter
    {
        public const float DefaultStepDeltaSeconds = 1f / 30f;

        private TrafficSimulationHostBehaviour _manager;
        private MinecraftViewerController _viewer;
        private float _fpsSmoothed = 60f;
        private bool _hasAttemptedSceneLookup;

        public TrafficHudPresenter(
            TrafficSimulationHostBehaviour manager = null,
            MinecraftViewerController viewer = null)
        {
            _manager = manager;
            _viewer = viewer;
        }

        public TrafficSimulationHostBehaviour Manager => _manager;
        public MinecraftViewerController Viewer => _viewer;
        public float FpsSmoothed => _fpsSmoothed;
        public bool HasAttemptedSceneLookup => _hasAttemptedSceneLookup;

        /// <summary>
        /// Explicitly binds manager and optional viewer references without scanning the scene.
        /// </summary>
        public void Bind(TrafficSimulationHostBehaviour manager, MinecraftViewerController viewer)
        {
            _manager = manager;
            _viewer = viewer;
        }

        /// <summary>
        /// Performs a single one-shot lazy scene lookup for missing Manager/Viewer references
        /// during HUD initialization. Safely no-ops camera attachment when Camera.main is absent (headless).
        /// Never polls FindObjectOfType on subsequent calls.
        /// </summary>
        public void InitializeSceneBindingsOnce(Component hostComponent, bool autoAttachViewerToMainCamera)
        {
            if (_hasAttemptedSceneLookup)
            {
                return;
            }
            _hasAttemptedSceneLookup = true;

            if (_manager == null && hostComponent != null)
            {
                _manager = hostComponent.GetComponent<TrafficSimulationHostBehaviour>();
            }
            if (_manager == null)
            {
                _manager = Object.FindObjectOfType<TrafficSimulationHostBehaviour>();
            }

            if (_viewer == null)
            {
                _viewer = Object.FindObjectOfType<MinecraftViewerController>();
            }

            if (_viewer == null && autoAttachViewerToMainCamera)
            {
                UnityEngine.Camera mainCam = UnityEngine.Camera.main;
                if (mainCam != null)
                {
                    _viewer = mainCam.GetComponent<MinecraftViewerController>();
                    if (_viewer == null)
                    {
                        _viewer = mainCam.gameObject.AddComponent<MinecraftViewerController>();
                    }
                    _viewer.TrafficManager = _manager;
                }
            }
        }

        public void RecordFrameDelta(float unscaledDeltaTime)
        {
            if (unscaledDeltaTime > 0.0001f)
            {
                _fpsSmoothed = Mathf.Lerp(_fpsSmoothed, 1f / unscaledDeltaTime, 0.1f);
            }
        }

        /// <summary>
        /// Captures an immutable snapshot of simulation metrics, config/visual flags, and optional viewer state.
        /// Safe when Manager == null and/or Viewer == null.
        /// </summary>
        public TrafficHudState CaptureState()
        {
            bool hasManager = _manager != null;
            TrafficSimulationMetrics metrics = hasManager ? _manager.Metrics : default;
            TrafficConfig config = hasManager ? _manager.Config : TrafficConfig.Default;

            bool hasViewer = _viewer != null;
            Vector3 camPos = hasViewer ? _viewer.transform.position : Vector3.zero;
            string cardinal = hasViewer ? _viewer.GetCardinalDirection() : "--";
            float yaw = hasViewer ? _viewer.Yaw : 0f;
            float pitch = hasViewer ? _viewer.Pitch : 0f;
            float flySpeed = hasViewer ? _viewer.FlySpeed : 0f;
            ViewerPreset preset = hasViewer ? _viewer.ActivePreset : ViewerPreset.Overview;
            bool cursorLocked = hasViewer && _viewer.IsCursorLocked;

            return new TrafficHudState(
                hasManager: hasManager,
                fpsSmoothed: _fpsSmoothed,
                lastStepDurationMs: metrics.LastStepDurationMs,
                activeVehicles: metrics.ActiveVehicles,
                targetVehicles: hasManager ? _manager.VehicleCount : 0,
                averageSpeedKmh: metrics.AverageSpeedKmh,
                stoppedPercent: metrics.StoppedPercent,
                totalCompletedTrips: metrics.TotalCompletedTrips,
                isPaused: hasManager && _manager.IsPaused,
                motorbikeCount: metrics.MotorbikeCount,
                carCount: metrics.CarCount,
                truckCount: metrics.TruckCount,
                busCount: metrics.BusCount,
                signaledJunctionCount: metrics.SignaledJunctionCount,
                waitingSignalVehicles: metrics.WaitingSignalVehicles,
                blockedJunctionVehicles: metrics.BlockedJunctionVehicles,
                timeScale: hasManager ? _manager.TimeScale : 1f,
                motorbikeRatio: config.MotorbikeRatio,
                profile: config.Profile,
                enableAdaptiveSignals: config.EnableAdaptiveSignals,
                enableDynamicLaneSelection: config.EnableDynamicLaneSelection,
                enableCongestionRouting: config.EnableCongestionRouting,
                enableBlockedJunctionCheck: config.EnableBlockedJunctionCheck,
                showSignalBeacons: hasManager && _manager.ShowSignalBeacons,
                noTextureLaneView: hasManager && _manager.NoTextureLaneView,
                showCongestionHeatmap: hasManager && _manager.ShowCongestionHeatmap,
                showSampleRoutes: hasManager && _manager.ShowSampleRoutes,
                showJunctionCurves: hasManager && _manager.ShowJunctionCurves,
                hasViewer: hasViewer,
                cameraPosition: camPos,
                cardinalDirection: cardinal,
                yaw: yaw,
                pitch: pitch,
                flySpeed: flySpeed,
                activePreset: preset,
                isCursorLocked: cursorLocked);
        }

        // =========================================================================
        // Simulation Playback & Profile Commands
        // =========================================================================

        public void TogglePause()
        {
            if (_manager == null) return;
            _manager.TogglePause();
        }

        public void StepOnce(float dt = DefaultStepDeltaSeconds)
        {
            if (_manager == null) return;
            _manager.StepOnce(dt);
        }

        public void Respawn()
        {
            if (_manager == null) return;
            _manager.RespawnVehicles();
        }

        public void ApplyProfile(TrafficProfile profile)
        {
            if (_manager == null) return;
            _manager.Config.ApplyProfileDefaults(profile);
            _manager.SyncConfigToEngine();
            _manager.RespawnVehicles();
        }

        // =========================================================================
        // Traffic & Fleet Parameter Commands
        // =========================================================================

        public void SetTimeScale(float value)
        {
            if (_manager == null) return;
            _manager.TimeScale = value;
        }

        public int SetTargetVehicleCount(int count)
        {
            int clamped = Mathf.Clamp(count, 0, TrafficSimulationHostBehaviour.MaxTargetVehicles);
            if (_manager == null) return clamped;
            _manager.SetTargetVehicleCount(clamped);
            return _manager.VehicleCount;
        }

        public int SetTargetVehicleCountSnapped(float rawSliderValue)
        {
            int snapped = Mathf.RoundToInt(rawSliderValue / 10f) * 10;
            return SetTargetVehicleCount(snapped);
        }

        public void SetMotorbikeRatio(float ratio)
        {
            if (_manager == null) return;
            _manager.Config.MotorbikeRatio = ratio;
            _manager.Config.CarRatio = Mathf.Max(0.05f, 0.88f - ratio);
            _manager.SyncConfigToEngine();
        }

        // =========================================================================
        // TM:PE Simulation Rule Toggles
        // =========================================================================

        public void SetAdaptiveSignals(bool enabled)
        {
            if (_manager == null) return;
            _manager.Config.EnableAdaptiveSignals = enabled;
            _manager.SyncConfigToEngine();
        }

        public void SetDynamicLaneSelection(bool enabled)
        {
            if (_manager == null) return;
            _manager.Config.EnableDynamicLaneSelection = enabled;
            _manager.SyncConfigToEngine();
        }

        public void SetCongestionRouting(bool enabled)
        {
            if (_manager == null) return;
            _manager.Config.EnableCongestionRouting = enabled;
            _manager.SyncConfigToEngine();
        }

        public void SetBlockedJunctionCheck(bool enabled)
        {
            if (_manager == null) return;
            _manager.Config.EnableBlockedJunctionCheck = enabled;
            _manager.SyncConfigToEngine();
        }

        // =========================================================================
        // Visual & Debug Gizmo Toggles
        // =========================================================================

        public void SetShowSignalBeacons(bool enabled)
        {
            if (_manager == null) return;
            _manager.ShowSignalBeacons = enabled;
        }

        public void SetNoTextureLaneView(bool enabled)
        {
            if (_manager == null) return;
            _manager.NoTextureLaneView = enabled;
        }

        public bool ToggleNoTextureLaneView()
        {
            if (_manager == null) return false;
            _manager.NoTextureLaneView = !_manager.NoTextureLaneView;
            return _manager.NoTextureLaneView;
        }

        public void SetShowCongestionHeatmap(bool enabled)
        {
            if (_manager == null) return;
            _manager.ShowCongestionHeatmap = enabled;
        }

        public void SetShowSampleRoutes(bool enabled)
        {
            if (_manager == null) return;
            _manager.ShowSampleRoutes = enabled;
        }

        public void SetShowJunctionCurves(bool enabled)
        {
            if (_manager == null) return;
            _manager.ShowJunctionCurves = enabled;
        }

        // =========================================================================
        // Viewer Camera Commands (Safe No-Op When Headless / Viewer == null)
        // =========================================================================

        public void ApplyCameraPreset(ViewerPreset preset)
        {
            if (_viewer == null) return;
            _viewer.ApplyPreset(preset);
        }

        public void SetFlySpeed(float speed)
        {
            if (_viewer == null) return;
            _viewer.SetFlySpeed(speed);
        }
    }
}
