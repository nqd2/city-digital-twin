using Project.Foundation.Rendering;
using Project.Traffic;
using Project.Visualization.Camera;
using UnityEngine;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Immutable read-only snapshot of traffic simulation telemetry, control settings,
    /// and optional viewer camera state consumed by HUD panels.
    /// Never exposes mutable NativeArrays or engine internals.
    /// </summary>
    public readonly struct TrafficHudState
    {
        public readonly bool HasManager;
        public readonly float FpsSmoothed;
        public readonly float LastStepDurationMs;
        public readonly int ActiveVehicles;
        public readonly int TargetVehicles;
        public readonly float AverageSpeedKmh;
        public readonly float StoppedPercent;
        public readonly int TotalCompletedTrips;
        public readonly bool IsPaused;

        public readonly int MotorbikeCount;
        public readonly int CarCount;
        public readonly int TruckCount;
        public readonly int BusCount;
        public readonly int SignaledJunctionCount;
        public readonly int WaitingSignalVehicles;
        public readonly int BlockedJunctionVehicles;

        public readonly float TimeScale;
        public readonly float MotorbikeRatio;
        public readonly TrafficProfile Profile;
        public readonly bool EnableAdaptiveSignals;
        public readonly bool EnableDynamicLaneSelection;
        public readonly bool EnableCongestionRouting;
        public readonly bool EnableBlockedJunctionCheck;

        public readonly bool ShowSignalBeacons;
        public readonly bool NoTextureLaneView;
        public readonly bool ShowCongestionHeatmap;
        public readonly bool ShowSampleRoutes;
        public readonly bool ShowJunctionCurves;

        public readonly bool HasViewer;
        public readonly Vector3 CameraPosition;
        public readonly string CardinalDirection;
        public readonly float Yaw;
        public readonly float Pitch;
        public readonly float FlySpeed;
        public readonly ViewerPreset ActivePreset;
        public readonly bool IsCursorLocked;

        public TrafficHudState(
            bool hasManager,
            float fpsSmoothed,
            float lastStepDurationMs,
            int activeVehicles,
            int targetVehicles,
            float averageSpeedKmh,
            float stoppedPercent,
            int totalCompletedTrips,
            bool isPaused,
            int motorbikeCount,
            int carCount,
            int truckCount,
            int busCount,
            int signaledJunctionCount,
            int waitingSignalVehicles,
            int blockedJunctionVehicles,
            float timeScale,
            float motorbikeRatio,
            TrafficProfile profile,
            bool enableAdaptiveSignals,
            bool enableDynamicLaneSelection,
            bool enableCongestionRouting,
            bool enableBlockedJunctionCheck,
            bool showSignalBeacons,
            bool noTextureLaneView,
            bool showCongestionHeatmap,
            bool showSampleRoutes,
            bool showJunctionCurves,
            bool hasViewer,
            Vector3 cameraPosition,
            string cardinalDirection,
            float yaw,
            float pitch,
            float flySpeed,
            ViewerPreset activePreset,
            bool isCursorLocked)
        {
            HasManager = hasManager;
            FpsSmoothed = fpsSmoothed;
            LastStepDurationMs = lastStepDurationMs;
            ActiveVehicles = activeVehicles;
            TargetVehicles = targetVehicles;
            AverageSpeedKmh = averageSpeedKmh;
            StoppedPercent = stoppedPercent;
            TotalCompletedTrips = totalCompletedTrips;
            IsPaused = isPaused;
            MotorbikeCount = motorbikeCount;
            CarCount = carCount;
            TruckCount = truckCount;
            BusCount = busCount;
            SignaledJunctionCount = signaledJunctionCount;
            WaitingSignalVehicles = waitingSignalVehicles;
            BlockedJunctionVehicles = blockedJunctionVehicles;
            TimeScale = timeScale;
            MotorbikeRatio = motorbikeRatio;
            Profile = profile;
            EnableAdaptiveSignals = enableAdaptiveSignals;
            EnableDynamicLaneSelection = enableDynamicLaneSelection;
            EnableCongestionRouting = enableCongestionRouting;
            EnableBlockedJunctionCheck = enableBlockedJunctionCheck;
            ShowSignalBeacons = showSignalBeacons;
            NoTextureLaneView = noTextureLaneView;
            ShowCongestionHeatmap = showCongestionHeatmap;
            ShowSampleRoutes = showSampleRoutes;
            ShowJunctionCurves = showJunctionCurves;
            HasViewer = hasViewer;
            CameraPosition = cameraPosition;
            CardinalDirection = string.IsNullOrEmpty(cardinalDirection) ? "--" : cardinalDirection;
            Yaw = yaw;
            Pitch = pitch;
            FlySpeed = flySpeed;
            ActivePreset = activePreset;
            IsCursorLocked = isCursorLocked;
        }

        public string PauseButtonLabel => IsPaused ? "Resume [P]" : "Pause [P]";

        public string FormatTrafficStatsLine()
        {
            string pauseTag = IsPaused ? "  <color=#FBBF24><b>[PAUSED]</b></color>" : string.Empty;
            return $"<b>FPS</b> {FpsSmoothed:F0}   |   <b>Step</b> {LastStepDurationMs:F2} ms   |   " +
                   $"<b>Vehicles</b> {ActiveVehicles}/{TargetVehicles}   |   " +
                   $"<b>Avg</b> {AverageSpeedKmh:F1} km/h   |   <b>Stop</b> {StoppedPercent:F0}%   |   <b>Trips</b> {TotalCompletedTrips}{pauseTag}";
        }

        public string FormatFleetDetails()
        {
            return $"Fleet: Moto {MotorbikeCount} · Car {CarCount} · Truck {TruckCount} · Bus {BusCount}\n" +
                   $"Signals: {SignaledJunctionCount}  |  WaitSig: {WaitingSignalVehicles}  |  Blocked: {BlockedJunctionVehicles}";
        }

        public string FormatF3TelemetryLine()
        {
            string baseLine = $"<b>XYZ</b> {CameraPosition.x:F1}, {CameraPosition.y:F1}, {CameraPosition.z:F1}   |   " +
                              $"<b>Facing</b> {CardinalDirection} ({Yaw:F0}° / {Pitch:F0}°)   |   " +
                              $"<b>Fly</b> {FlySpeed:F0} m/s   |   <b>View</b> {ActivePreset}";
            var cull = CameraCullingContext.Current;
            if (cull != null && cull.IsValid)
            {
                return baseLine + "\n" + cull.Telemetry.FormatCompactLine();
            }
            return baseLine;
        }

        public static string FormatBottomHintLine(bool isCursorLocked)
        {
            string modeBadge = isCursorLocked
                ? "<color=#38BDF8><b>[FLY LOOK — Tab/Esc: Unlock Cursor]</b></color>"
                : "<color=#FBBF24><b>[CURSOR — Click 3D: Fly Look | Hold RMB: Quick Look]</b></color>";
            return $"{modeBadge}   WASD Move · Space/Shift Up/Down · Ctrl Sprint · Scroll Speed · 1/2/3/R View · H Panel · P Pause · F3 Coords · F6 Quality · F7 Freeze Cull";
        }
    }
}
