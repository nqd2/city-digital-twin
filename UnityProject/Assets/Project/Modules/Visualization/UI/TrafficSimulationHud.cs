using System;
using Project.Traffic;
using Project.Visualization.Camera;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Responsive, zero-prefab uGUI HUD for Traffic Simulation & Minecraft Viewer:
    /// - CanvasScaler (ScaleWithScreenSize 1920x1080, match=0.5) so it never clips across aspect ratios.
    /// - Top-Left Mini-Stats & Compact F3 Bar (toggle coordinates with F3).
    /// - Left Collapsible Scrollable Control Drawer (toggle with H, ScrollRect + Mask + ContentSizeFitter).
    /// - Center Crosshair (visible only while cursor is locked in Minecraft Fly Look mode).
    /// - Bottom-Center Control Hint Pill showing live cursor mode and hotkeys.
    /// </summary>
    [DisallowMultipleComponent]
    [MovedFrom(true, "Project.Runtime.Traffic", "Project.Runtime.Traffic", "TrafficSimulationHud")]
    public class TrafficSimulationHud : MonoBehaviour
    {
        public TrafficSimulationHostBehaviour Manager;
        public MinecraftViewerController Viewer;

        public KeyCode ToggleKey = KeyCode.H;
        public KeyCode ToggleF3Key = KeyCode.F3;
        public KeyCode ToggleWireframeKey = KeyCode.V;
        public bool StartDrawerExpanded = true;
        public bool ShowF3Info = true;
        public bool AutoAttachViewerToMainCamera = true;

        // Palette (high-contrast dark slate)
        private static readonly Color PanelBg = new Color(0.06f, 0.09f, 0.16f, 0.88f);
        private static readonly Color HeaderBg = new Color(0.09f, 0.14f, 0.24f, 0.94f);
        private static readonly Color ButtonBg = new Color(0.15f, 0.22f, 0.34f, 0.95f);
        private static readonly Color ButtonHoverBg = new Color(0.22f, 0.32f, 0.48f, 1.0f);
        private static readonly Color AccentBlue = new Color(0.22f, 0.74f, 0.97f, 1.0f);
        private static readonly Color AccentGreen = new Color(0.20f, 0.83f, 0.48f, 1.0f);
        private static readonly Color AccentAmber = new Color(0.98f, 0.75f, 0.14f, 1.0f);
        private static readonly Color TextPrimary = new Color(0.96f, 0.97f, 0.99f, 1.0f);
        private static readonly Color TextMuted = new Color(0.72f, 0.79f, 0.89f, 1.0f);
        private static readonly Color SliderTrackBg = new Color(0.18f, 0.24f, 0.35f, 1.0f);
        private static readonly Color ToggleOffBg = new Color(0.18f, 0.24f, 0.35f, 1.0f);

        private GameObject _canvasObj;
        private GameObject _drawerObj;
        private GameObject _f3RowObj;
        private GameObject _crosshairObj;
        private Sprite _whiteSprite;
        private Texture2D _whiteTex;
        private Font _uiFont;

        // Dynamic text elements
        private UnityEngine.UI.Text _trafficStatsText;
        private UnityEngine.UI.Text _f3Text;
        private UnityEngine.UI.Text _drawerToggleText;
        private UnityEngine.UI.Text _pauseBtnText;
        private UnityEngine.UI.Text _fleetDetailsText;
        private UnityEngine.UI.Text _bottomHintText;

        // Slider references + value labels
        private UnityEngine.UI.Slider _timeScaleSlider;
        private UnityEngine.UI.Text _timeScaleValueText;
        private UnityEngine.UI.Slider _vehicleCountSlider;
        private UnityEngine.UI.Text _vehicleCountValueText;
        private UnityEngine.UI.Slider _motoRatioSlider;
        private UnityEngine.UI.Text _motoRatioValueText;
        private UnityEngine.UI.Slider _flySpeedSlider;
        private UnityEngine.UI.Text _flySpeedValueText;

        // Profile switcher buttons
        private UnityEngine.UI.Image _vnProfileBtnBg;
        private UnityEngine.UI.Text _vnProfileBtnText;
        private UnityEngine.UI.Image _intlProfileBtnBg;
        private UnityEngine.UI.Text _intlProfileBtnText;

        // Toggles
        private UnityEngine.UI.Toggle _adaptiveToggle;
        private UnityEngine.UI.Toggle _dlsToggle;
        private UnityEngine.UI.Toggle _congestionToggle;
        private UnityEngine.UI.Toggle _blockedToggle;
        private UnityEngine.UI.Toggle _beaconsToggle;
        private UnityEngine.UI.Toggle _noTextureToggle;
        private UnityEngine.UI.Toggle _heatmapToggle;
        private UnityEngine.UI.Toggle _routesToggle;
        private UnityEngine.UI.Toggle _curvesToggle;

        private bool _isDrawerExpanded;
        private bool _suppressCallbacks;
        private float _fpsSmoothed = 60f;
        private float _uiRefreshTimer;
        private bool _lastLockedState;

        public bool IsDrawerExpanded => _isDrawerExpanded;
        public GameObject CanvasRoot => _canvasObj;

        private void Awake()
        {
            if (Manager == null) Manager = GetComponent<TrafficSimulationHostBehaviour>();
            if (Viewer == null) Viewer = FindObjectOfType<MinecraftViewerController>();
        }

        private void Start()
        {
            if (Manager == null) Manager = FindObjectOfType<TrafficSimulationHostBehaviour>();
            if (Viewer == null) Viewer = FindObjectOfType<MinecraftViewerController>();
            if (Viewer == null && AutoAttachViewerToMainCamera)
            {
                UnityEngine.Camera mainCam = UnityEngine.Camera.main ?? FindObjectOfType<UnityEngine.Camera>();
                if (mainCam != null)
                {
                    Viewer = mainCam.gameObject.AddComponent<MinecraftViewerController>();
                    Viewer.TrafficManager = Manager;
                }
            }

            _isDrawerExpanded = StartDrawerExpanded;
            EnsureEventSystem();
            BuildHudHierarchy();
            SyncControlsFromModel();
            RefreshTelemetryText();
        }

        private void Update()
        {
            if (Manager == null) Manager = FindObjectOfType<TrafficSimulationHostBehaviour>();
            if (Viewer == null) Viewer = FindObjectOfType<MinecraftViewerController>();

            if (Time.unscaledDeltaTime > 0.0001f)
            {
                _fpsSmoothed = Mathf.Lerp(_fpsSmoothed, 1f / Time.unscaledDeltaTime, 0.1f);
            }

            if (Input.GetKeyDown(ToggleKey))
            {
                ToggleDrawer();
            }

            if (Input.GetKeyDown(ToggleF3Key))
            {
                SetF3Visible(!ShowF3Info);
            }

            if (Input.GetKeyDown(ToggleWireframeKey) && Manager != null)
            {
                Manager.NoTextureLaneView = !Manager.NoTextureLaneView;
                SyncControlsFromModel();
            }

            bool isLocked = Viewer != null && Viewer.IsCursorLocked;
            if (isLocked != _lastLockedState)
            {
                _lastLockedState = isLocked;
                UpdateCursorVisuals(isLocked);
            }

            // Throttle telemetry text updates to 10 Hz for minimal CPU/GC overhead
            _uiRefreshTimer += Time.unscaledDeltaTime;
            if (_uiRefreshTimer >= 0.1f)
            {
                _uiRefreshTimer = 0f;
                RefreshTelemetryText();
            }
        }

        private void OnDestroy()
        {
            if (_canvasObj != null)
            {
                Destroy(_canvasObj);
                _canvasObj = null;
            }
            if (_whiteSprite != null)
            {
                Destroy(_whiteSprite);
                _whiteSprite = null;
            }
            if (_whiteTex != null)
            {
                Destroy(_whiteTex);
                _whiteTex = null;
            }
        }

        public void ToggleDrawer()
        {
            SetDrawerExpanded(!_isDrawerExpanded);
        }

        public void SetDrawerExpanded(bool expanded)
        {
            _isDrawerExpanded = expanded;
            if (_drawerObj != null)
            {
                _drawerObj.SetActive(_isDrawerExpanded);
            }
            if (_drawerToggleText != null)
            {
                _drawerToggleText.text = _isDrawerExpanded ? "[H] Controls ▲" : "[H] Controls ▼";
            }
        }

        public void SetF3Visible(bool visible)
        {
            ShowF3Info = visible;
            if (_f3RowObj != null)
            {
                _f3RowObj.SetActive(ShowF3Info);
            }
        }

        public void ApplyTrafficProfile(TrafficProfile profile)
        {
            if (Manager == null) return;
            Manager.Config.ApplyProfileDefaults(profile);
            Manager.SyncConfigToEngine();
            Manager.RespawnVehicles();
            SyncControlsFromModel();
            RefreshTelemetryText();
        }

        private void UpdateProfileButtonVisuals()
        {
            if (Manager == null) return;
            bool isVn = Manager.Config.Profile == TrafficProfile.VietnamUrban;
            Color activeText = new Color(0.05f, 0.1f, 0.16f, 1f);

            if (_vnProfileBtnBg != null) _vnProfileBtnBg.color = isVn ? AccentBlue : ButtonBg;
            if (_vnProfileBtnText != null) _vnProfileBtnText.color = isVn ? activeText : TextPrimary;
            if (_intlProfileBtnBg != null) _intlProfileBtnBg.color = !isVn ? AccentBlue : ButtonBg;
            if (_intlProfileBtnText != null) _intlProfileBtnText.color = !isVn ? activeText : TextPrimary;
        }

        private void UpdateCursorVisuals(bool isLocked)
        {
            if (_crosshairObj != null)
            {
                _crosshairObj.SetActive(isLocked);
            }
            UpdateBottomHintText(isLocked);
        }

        private void UpdateBottomHintText(bool isLocked)
        {
            if (_bottomHintText == null) return;
            string modeBadge = isLocked
                ? "<color=#38BDF8><b>[FLY LOOK — Tab/Esc: Unlock Cursor]</b></color>"
                : "<color=#FBBF24><b>[CURSOR — Click 3D: Fly Look | Hold RMB: Quick Look]</b></color>";
            _bottomHintText.text = $"{modeBadge}   WASD Move · Space/Shift Up/Down · Ctrl Sprint · Scroll Speed · 1/2/3/R View · H Panel · P Pause · F3 Coords";
        }

        private void RefreshTelemetryText()
        {
            if (Manager != null && _trafficStatsText != null)
            {
                var m = Manager.Metrics;
                string pauseTag = Manager.IsPaused ? "  <color=#FBBF24><b>[PAUSED]</b></color>" : string.Empty;
                _trafficStatsText.text =
                    $"<b>FPS</b> {_fpsSmoothed:F0}   |   <b>Step</b> {m.LastStepDurationMs:F2} ms   |   " +
                    $"<b>Vehicles</b> {m.ActiveVehicles}/{Manager.VehicleCount}   |   " +
                    $"<b>Avg</b> {m.AverageSpeedKmh:F1} km/h   |   <b>Stop</b> {m.StoppedPercent:F0}%   |   <b>Trips</b> {m.TotalCompletedTrips}{pauseTag}";

                if (_fleetDetailsText != null)
                {
                    _fleetDetailsText.text =
                        $"Fleet: Moto {m.MotorbikeCount} · Car {m.CarCount} · Truck {m.TruckCount} · Bus {m.BusCount}\n" +
                        $"Signals: {m.SignaledJunctionCount}  |  WaitSig: {m.WaitingSignalVehicles}  |  Blocked: {m.BlockedJunctionVehicles}";
                }

                if (_pauseBtnText != null)
                {
                    _pauseBtnText.text = Manager.IsPaused ? "Resume [P]" : "Pause [P]";
                }
            }

            if (Viewer != null && _f3Text != null && ShowF3Info)
            {
                Vector3 p = Viewer.transform.position;
                _f3Text.text =
                    $"<b>XYZ</b> {p.x:F1}, {p.y:F1}, {p.z:F1}   |   <b>Facing</b> {Viewer.GetCardinalDirection()} ({Viewer.Yaw:F0}° / {Viewer.Pitch:F0}°)   |   " +
                    $"<b>Fly</b> {Viewer.FlySpeed:F0} m/s   |   <b>View</b> {Viewer.ActivePreset}";

                if (_flySpeedSlider != null && Mathf.Abs(_flySpeedSlider.value - Viewer.FlySpeed) > 0.5f)
                {
                    _suppressCallbacks = true;
                    _flySpeedSlider.SetValueWithoutNotify(Viewer.FlySpeed);
                    if (_flySpeedValueText != null) _flySpeedValueText.text = $"{Viewer.FlySpeed:F0} m/s";
                    _suppressCallbacks = false;
                }
            }
        }

        private void SyncControlsFromModel()
        {
            _suppressCallbacks = true;
            if (Manager != null)
            {
                if (_timeScaleSlider != null)
                {
                    _timeScaleSlider.SetValueWithoutNotify(Manager.TimeScale);
                    _timeScaleValueText.text = $"{Manager.TimeScale:F2}x";
                }
                if (_vehicleCountSlider != null)
                {
                    _vehicleCountSlider.SetValueWithoutNotify(Manager.VehicleCount);
                    _vehicleCountValueText.text = $"{Manager.VehicleCount}";
                }
                if (_motoRatioSlider != null)
                {
                    _motoRatioSlider.SetValueWithoutNotify(Manager.Config.MotorbikeRatio);
                    _motoRatioValueText.text = $"{Manager.Config.MotorbikeRatio * 100f:F0}%";
                }
                UpdateProfileButtonVisuals();
                if (_adaptiveToggle != null) _adaptiveToggle.SetIsOnWithoutNotify(Manager.Config.EnableAdaptiveSignals);
                if (_dlsToggle != null) _dlsToggle.SetIsOnWithoutNotify(Manager.Config.EnableDynamicLaneSelection);
                if (_congestionToggle != null) _congestionToggle.SetIsOnWithoutNotify(Manager.Config.EnableCongestionRouting);
                if (_blockedToggle != null) _blockedToggle.SetIsOnWithoutNotify(Manager.Config.EnableBlockedJunctionCheck);
                if (_beaconsToggle != null) _beaconsToggle.SetIsOnWithoutNotify(Manager.ShowSignalBeacons);
                if (_noTextureToggle != null) _noTextureToggle.SetIsOnWithoutNotify(Manager.NoTextureLaneView);
                if (_heatmapToggle != null) _heatmapToggle.SetIsOnWithoutNotify(Manager.ShowCongestionHeatmap);
                if (_routesToggle != null) _routesToggle.SetIsOnWithoutNotify(Manager.ShowSampleRoutes);
                if (_curvesToggle != null) _curvesToggle.SetIsOnWithoutNotify(Manager.ShowJunctionCurves);
            }

            if (Viewer != null && _flySpeedSlider != null)
            {
                _flySpeedSlider.SetValueWithoutNotify(Viewer.FlySpeed);
                _flySpeedValueText.text = $"{Viewer.FlySpeed:F0} m/s";
            }
            _suppressCallbacks = false;
        }

        private void EnsureEventSystem()
        {
            if (FindObjectOfType<EventSystem>() == null)
            {
                var esObj = new GameObject("TrafficHudEventSystem");
                esObj.AddComponent<EventSystem>();
                esObj.AddComponent<StandaloneInputModule>();
            }
        }

        private void BuildHudHierarchy()
        {
            _uiFont = LoadUiFont();
            _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply();
            _whiteSprite = Sprite.Create(_whiteTex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f));

            // 1. Root Canvas + CanvasScaler (Scale With Screen Size) + GraphicRaycaster
            _canvasObj = new GameObject("TrafficHudCanvas");
            var canvas = _canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;

            var scaler = _canvasObj.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = UnityEngine.UI.CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _canvasObj.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            BuildTopStatsBar(_canvasObj.transform);
            BuildControlDrawer(_canvasObj.transform);
            BuildCenterCrosshair(_canvasObj.transform);
            BuildBottomHintBar(_canvasObj.transform);

            SetDrawerExpanded(_isDrawerExpanded);
            SetF3Visible(ShowF3Info);
            UpdateCursorVisuals(Viewer != null && Viewer.IsCursorLocked);
        }

        private void BuildTopStatsBar(Transform parent)
        {
            var barObj = CreatePanel("TopStatsBar", parent, HeaderBg);
            var rt = barObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(16f, -14f);

            var vlg = barObj.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 8, 8);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            var csf = barObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
            csf.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            // Row 1: Traffic Stats + Drawer Toggle Button
            var row1 = CreateUiObject("StatsRow", barObj.transform);
            var hlg = row1.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            _trafficStatsText = CreateText("TrafficStatsText", row1.transform, "Initializing Traffic Simulation...", 15, TextPrimary, TextAnchor.MiddleLeft);
            _trafficStatsText.supportRichText = true;
            var statsLe = _trafficStatsText.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            statsLe.minWidth = 520f;

            var toggleBtn = CreateButton("ToggleDrawerButton", row1.transform, "[H] Controls ▲", 132f, 28f, AccentBlue, new Color(0.05f, 0.1f, 0.16f, 1f), ToggleDrawer);
            _drawerToggleText = toggleBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            // Row 2: Compact Minecraft F3 Telemetry
            _f3RowObj = CreateUiObject("F3Row", barObj.transform);
            var f3Layout = _f3RowObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            f3Layout.childControlWidth = true;
            f3Layout.childControlHeight = true;
            f3Layout.childForceExpandWidth = false;

            _f3Text = CreateText("F3TelemetryText", _f3RowObj.transform, "XYZ: 0.0, 55.0, -75.0  |  Fly: 24 m/s", 13, TextMuted, TextAnchor.MiddleLeft);
            _f3Text.supportRichText = true;
        }

        private void BuildControlDrawer(Transform parent)
        {
            _drawerObj = CreatePanel("ControlDrawer", parent, PanelBg);
            var rt = _drawerObj.GetComponent<RectTransform>();
            // Left edge stretch with safe margins below TopStatsBar (top=88) and above BottomHintBar (bottom=56)
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.offsetMin = new Vector2(16f, 56f);
            rt.offsetMax = new Vector2(362f, -88f);

            // Standard uGUI ScrollView hierarchy: ScrollView -> Viewport (Image + Mask) -> Content (VLG + ContentSizeFitter)
            var scrollViewObj = CreateUiObject("ScrollView", _drawerObj.transform);
            StretchFull(scrollViewObj.GetComponent<RectTransform>(), 0f);

            var scrollRect = scrollViewObj.AddComponent<UnityEngine.UI.ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = UnityEngine.UI.ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 30f;

            var viewportObj = CreateUiObject("Viewport", scrollViewObj.transform);
            var vpRt = viewportObj.GetComponent<RectTransform>();
            StretchFull(vpRt, 0f);
            var vpImg = viewportObj.AddComponent<UnityEngine.UI.Image>();
            vpImg.sprite = _whiteSprite;
            vpImg.color = Color.white;
            var mask = viewportObj.AddComponent<UnityEngine.UI.Mask>();
            mask.showMaskGraphic = false;

            var contentObj = CreateUiObject("Content", viewportObj.transform);
            var contentRt = contentObj.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.offsetMin = Vector2.zero;
            contentRt.offsetMax = Vector2.zero;

            var vlg = contentObj.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 12, 14);
            vlg.spacing = 8f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
            csf.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            scrollRect.viewport = vpRt;
            scrollRect.content = contentRt;

            // Section 1: Playback
            CreateSectionHeader(contentObj.transform, "SIMULATION PLAYBACK");
            var playbackRow = CreateRow("PlaybackRow", contentObj.transform, 32f, 6f);
            var pauseBtn = CreateButton("PauseButton", playbackRow.transform, "Pause [P]", 0f, 32f, ButtonBg, TextPrimary, () =>
            {
                if (Manager != null) Manager.TogglePause();
                RefreshTelemetryText();
            });
            _pauseBtnText = pauseBtn.GetComponentInChildren<UnityEngine.UI.Text>();
            CreateButton("StepButton", playbackRow.transform, "Step +1", 0f, 32f, ButtonBg, TextPrimary, () =>
            {
                if (Manager != null) Manager.StepOnce(1f / 30f);
                RefreshTelemetryText();
            });
            CreateButton("RespawnButton", playbackRow.transform, "Respawn", 0f, 32f, ButtonBg, TextPrimary, () =>
            {
                if (Manager != null) Manager.RespawnVehicles();
                RefreshTelemetryText();
            });

            // Section 2: Viewer Presets
            CreateSectionHeader(contentObj.transform, "CAMERA PRESETS (MINECRAFT FLY)");
            var presetRow = CreateRow("PresetRow", contentObj.transform, 30f, 6f);
            CreateButton("StreetBtn", presetRow.transform, "1 Street", 0f, 30f, ButtonBg, TextPrimary, () => Viewer?.ApplyPreset(ViewerPreset.StreetLevel));
            CreateButton("OverviewBtn", presetRow.transform, "2 Overview", 0f, 30f, ButtonBg, TextPrimary, () => Viewer?.ApplyPreset(ViewerPreset.Overview));
            CreateButton("TopDownBtn", presetRow.transform, "3 Top", 0f, 30f, ButtonBg, TextPrimary, () => Viewer?.ApplyPreset(ViewerPreset.TopDown));
            CreateButton("ResetCamBtn", presetRow.transform, "R Reset", 0f, 30f, ButtonBg, AccentBlue, () => Viewer?.ApplyPreset(ViewerPreset.Overview));

            // Section 2b: Traffic Scale & Driving Profile
            CreateSectionHeader(contentObj.transform, "TRAFFIC PROFILE");
            var profileRow = CreateRow("ProfileRow", contentObj.transform, 30f, 6f);
            var vnBtn = CreateButton("VnProfileBtn", profileRow.transform, "Vietnam Urban", 0f, 30f, AccentBlue, new Color(0.05f, 0.1f, 0.16f, 1f),
                () => ApplyTrafficProfile(TrafficProfile.VietnamUrban));
            _vnProfileBtnBg = vnBtn.GetComponent<UnityEngine.UI.Image>();
            _vnProfileBtnText = vnBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            var intlBtn = CreateButton("IntlProfileBtn", profileRow.transform, "Intl Highway", 0f, 30f, ButtonBg, TextPrimary,
                () => ApplyTrafficProfile(TrafficProfile.InternationalHighway));
            _intlProfileBtnBg = intlBtn.GetComponent<UnityEngine.UI.Image>();
            _intlProfileBtnText = intlBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            // Section 3: Sliders
            CreateSectionHeader(contentObj.transform, "TRAFFIC & VIEWER CONTROLS");

            CreateLabeledSlider(contentObj.transform, "Time Scale", 0.25f, 4.0f, 1.0f, false,
                out _timeScaleSlider, out _timeScaleValueText, val =>
                {
                    if (_suppressCallbacks || Manager == null) return;
                    Manager.TimeScale = val;
                    _timeScaleValueText.text = $"{val:F2}x";
                });

            CreateLabeledSlider(contentObj.transform, "Target Vehicles", 0f, TrafficSimulationHostBehaviour.MaxTargetVehicles, 200f, true,
                out _vehicleCountSlider, out _vehicleCountValueText, val =>
                {
                    if (_suppressCallbacks || Manager == null) return;
                    int snapped = Mathf.RoundToInt(val / 10f) * 10;
                    Manager.SetTargetVehicleCount(snapped);
                    _vehicleCountValueText.text = $"{snapped}";
                });

            CreateLabeledSlider(contentObj.transform, "Motorbike Ratio", 0f, 0.85f, 0.45f, false,
                out _motoRatioSlider, out _motoRatioValueText, val =>
                {
                    if (_suppressCallbacks || Manager == null) return;
                    Manager.Config.MotorbikeRatio = val;
                    Manager.Config.CarRatio = Mathf.Max(0.05f, 0.88f - val);
                    Manager.SyncConfigToEngine();
                    _motoRatioValueText.text = $"{val * 100f:F0}%";
                });

            CreateLabeledSlider(contentObj.transform, "Fly Speed", 4f, 180f, 24f, false,
                out _flySpeedSlider, out _flySpeedValueText, val =>
                {
                    if (_suppressCallbacks || Viewer == null) return;
                    Viewer.SetFlySpeed(val);
                    _flySpeedValueText.text = $"{val:F0} m/s";
                });

            // Live Fleet Breakdown Card
            var detailsCard = CreatePanel("FleetDetailsCard", contentObj.transform, new Color(0.11f, 0.16f, 0.26f, 0.85f));
            var dVlg = detailsCard.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            dVlg.padding = new RectOffset(10, 10, 8, 8);
            dVlg.childControlWidth = true;
            dVlg.childControlHeight = true;
            _fleetDetailsText = CreateText("FleetDetailsText", detailsCard.transform, "Fleet: --", 13, TextMuted, TextAnchor.UpperLeft);

            // Section 4: TM:PE Mechanics Toggles
            CreateSectionHeader(contentObj.transform, "TM:PE SIMULATION RULES");
            _adaptiveToggle = CreateToggleRow(contentObj.transform, "Adaptive Signals (Flow/Wait)", true, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.Config.EnableAdaptiveSignals = v;
                Manager.SyncConfigToEngine();
            });
            _dlsToggle = CreateToggleRow(contentObj.transform, "Dynamic Lane Selection (DLS)", true, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.Config.EnableDynamicLaneSelection = v;
                Manager.SyncConfigToEngine();
            });
            _congestionToggle = CreateToggleRow(contentObj.transform, "Congestion-Aware A* Routing", true, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.Config.EnableCongestionRouting = v;
                Manager.SyncConfigToEngine();
            });
            _blockedToggle = CreateToggleRow(contentObj.transform, "Blocked-Junction Protection", true, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.Config.EnableBlockedJunctionCheck = v;
                Manager.SyncConfigToEngine();
            });

            // Section 5: Visuals & Debug Overlays
            CreateSectionHeader(contentObj.transform, "VISUALS & SCENE GIZMOS");
            _beaconsToggle = CreateToggleRow(contentObj.transform, "3D Traffic Signal Beacons", true, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.ShowSignalBeacons = v;
            });
            _noTextureToggle = CreateToggleRow(contentObj.transform, "No-Texture Lane/Path View [V]", false, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.NoTextureLaneView = v;
            });
            _heatmapToggle = CreateToggleRow(contentObj.transform, "Scene Gizmo: Congestion Heatmap", false, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.ShowCongestionHeatmap = v;
            });
            _routesToggle = CreateToggleRow(contentObj.transform, "Scene Gizmo: Sample O-D Routes", false, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.ShowSampleRoutes = v;
            });
            _curvesToggle = CreateToggleRow(contentObj.transform, "Scene Gizmo: Junction Curves", false, v =>
            {
                if (_suppressCallbacks || Manager == null) return;
                Manager.ShowJunctionCurves = v;
            });
        }

        private void BuildCenterCrosshair(Transform parent)
        {
            _crosshairObj = CreateUiObject("CenterCrosshair", parent);
            var rt = _crosshairObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(18f, 18f);
            rt.anchoredPosition = Vector2.zero;

            var hBar = CreatePanel("HorizontalBar", _crosshairObj.transform, new Color(1f, 1f, 1f, 0.85f));
            var hRt = hBar.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0.5f, 0.5f);
            hRt.anchorMax = new Vector2(0.5f, 0.5f);
            hRt.sizeDelta = new Vector2(14f, 2f);
            hBar.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;

            var vBar = CreatePanel("VerticalBar", _crosshairObj.transform, new Color(1f, 1f, 1f, 0.85f));
            var vRt = vBar.GetComponent<RectTransform>();
            vRt.anchorMin = new Vector2(0.5f, 0.5f);
            vRt.anchorMax = new Vector2(0.5f, 0.5f);
            vRt.sizeDelta = new Vector2(2f, 14f);
            vBar.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
        }

        private void BuildBottomHintBar(Transform parent)
        {
            var barObj = CreatePanel("BottomHintBar", parent, HeaderBg);
            var rt = barObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 12f);

            var hlg = barObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(16, 16, 6, 6);
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;

            var csf = barObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
            csf.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            _bottomHintText = CreateText("BottomHintText", barObj.transform, string.Empty, 13, TextMuted, TextAnchor.MiddleCenter);
            _bottomHintText.supportRichText = true;
            barObj.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
            _bottomHintText.raycastTarget = false;
        }

        // =========================================================================
        // uGUI Factory Helpers (fully qualified UnityEngine.UI types)
        // =========================================================================

        private GameObject CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private GameObject CreatePanel(string name, Transform parent, Color bgColor)
        {
            var go = CreateUiObject(name, parent);
            var img = go.AddComponent<UnityEngine.UI.Image>();
            img.sprite = _whiteSprite;
            img.color = bgColor;
            return go;
        }

        private UnityEngine.UI.Text CreateText(string name, Transform parent, string text, int fontSize, Color color, TextAnchor alignment)
        {
            var go = CreateUiObject(name, parent);
            var t = go.AddComponent<UnityEngine.UI.Text>();
            t.font = _uiFont;
            t.text = text;
            t.fontSize = fontSize;
            t.color = color;
            t.alignment = alignment;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        private void CreateSectionHeader(Transform parent, string title)
        {
            var t = CreateText($"Header_{title}", parent, title, 12, AccentBlue, TextAnchor.MiddleLeft);
            t.fontStyle = FontStyle.Bold;
            var le = t.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = 20f;
            le.preferredHeight = 20f;
        }

        private GameObject CreateRow(string name, Transform parent, float height, float spacing)
        {
            var row = CreateUiObject(name, parent);
            var hlg = row.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            var le = row.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            return row;
        }

        private UnityEngine.UI.Button CreateButton(
            string name,
            Transform parent,
            string label,
            float fixedWidth,
            float height,
            Color bgColor,
            Color textColor,
            Action onClick)
        {
            var go = CreatePanel(name, parent, bgColor);
            var btn = go.AddComponent<UnityEngine.UI.Button>();
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.18f, 1.18f, 1.18f, 1f);
            colors.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            colors.selectedColor = Color.white;
            btn.colors = colors;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var le = go.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (fixedWidth > 0f)
            {
                le.minWidth = fixedWidth;
                le.preferredWidth = fixedWidth;
            }

            var txt = CreateText("Label", go.transform, label, 13, textColor, TextAnchor.MiddleCenter);
            txt.fontStyle = FontStyle.Bold;
            StretchFull(txt.rectTransform, 2f);
            txt.raycastTarget = false;
            return btn;
        }

        private void CreateLabeledSlider(
            Transform parent,
            string label,
            float min,
            float max,
            float defaultValue,
            bool wholeNumbers,
            out UnityEngine.UI.Slider slider,
            out UnityEngine.UI.Text valueText,
            Action<float> onChanged)
        {
            var container = CreateUiObject($"SliderGroup_{label}", parent);
            var vlg = container.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            vlg.spacing = 3f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var headerRow = CreateRow("LabelRow", container.transform, 18f, 4f);
            var lbl = CreateText("Title", headerRow.transform, label, 13, TextPrimary, TextAnchor.MiddleLeft);
            valueText = CreateText("Value", headerRow.transform, $"{defaultValue:F1}", 13, AccentBlue, TextAnchor.MiddleRight);
            valueText.fontStyle = FontStyle.Bold;
            lbl.raycastTarget = false;
            valueText.raycastTarget = false;

            var sliderObj = CreateUiObject("Slider", container.transform);
            var le = sliderObj.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = 22f;
            le.preferredHeight = 22f;

            // Background track
            var bg = CreatePanel("Background", sliderObj.transform, SliderTrackBg);
            var bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.32f);
            bgRt.anchorMax = new Vector2(1f, 0.68f);
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;

            // Fill Area
            var fillArea = CreateUiObject("FillArea", sliderObj.transform);
            var faRt = fillArea.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.32f);
            faRt.anchorMax = new Vector2(1f, 0.68f);
            faRt.offsetMin = new Vector2(4f, 0f);
            faRt.offsetMax = new Vector2(-4f, 0f);

            var fill = CreatePanel("Fill", fillArea.transform, AccentBlue);
            var fillRt = fill.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;

            // Handle Slide Area
            var handleArea = CreateUiObject("HandleSlideArea", sliderObj.transform);
            var haRt = handleArea.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero;
            haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(8f, 0f);
            haRt.offsetMax = new Vector2(-8f, 0f);

            var handle = CreatePanel("Handle", handleArea.transform, TextPrimary);
            var hRt = handle.GetComponent<RectTransform>();
            hRt.sizeDelta = new Vector2(14f, 18f);

            slider = sliderObj.AddComponent<UnityEngine.UI.Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = hRt;
            slider.targetGraphic = handle.GetComponent<UnityEngine.UI.Image>();
            slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.wholeNumbers = wholeNumbers;
            slider.value = defaultValue;
            if (onChanged != null) slider.onValueChanged.AddListener(v => onChanged(v));
        }

        private UnityEngine.UI.Toggle CreateToggleRow(Transform parent, string label, bool initialValue, Action<bool> onChanged)
        {
            var row = CreateUiObject($"Toggle_{label}", parent);
            var hlg = row.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.spacing = 10f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var le = row.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = 24f;
            le.preferredHeight = 24f;

            var box = CreatePanel("Box", row.transform, ToggleOffBg);
            var boxLe = box.AddComponent<UnityEngine.UI.LayoutElement>();
            boxLe.minWidth = 18f;
            boxLe.preferredWidth = 18f;
            boxLe.minHeight = 18f;
            boxLe.preferredHeight = 18f;

            var check = CreatePanel("Checkmark", box.transform, AccentGreen);
            StretchFull(check.GetComponent<RectTransform>(), 3f);

            var txt = CreateText("Label", row.transform, label, 13, TextPrimary, TextAnchor.MiddleLeft);
            var txtLe = txt.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            txtLe.flexibleWidth = 1f;

            var toggle = row.AddComponent<UnityEngine.UI.Toggle>();
            toggle.targetGraphic = box.GetComponent<UnityEngine.UI.Image>();
            toggle.graphic = check.GetComponent<UnityEngine.UI.Image>();
            toggle.isOn = initialValue;
            if (onChanged != null) toggle.onValueChanged.AddListener(v => onChanged(v));
            return toggle;
        }

        private static void StretchFull(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        private static Font LoadUiFont()
        {
            Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f != null) return f;
            f = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial", "Liberation Sans" }, 14);
            return f;
        }
    }
}
