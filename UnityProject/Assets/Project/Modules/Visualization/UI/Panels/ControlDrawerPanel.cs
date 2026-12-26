using System;
using Project.Traffic;
using Project.Visualization.Camera;
using UnityEngine;

namespace Project.Visualization.UI.Panels
{
    /// <summary>
    /// Collapsible scrollable left control drawer hosting playback buttons, camera presets,
    /// traffic profile switcher, simulation/viewer sliders, fleet details card, TM:PE rule toggles,
    /// and visual/gizmo toggles. Dispatches all commands through TrafficHudPresenter.
    /// </summary>
    public sealed class ControlDrawerPanel
    {
        private GameObject _drawerObj;
        private bool _suppressCallbacks;

        private UnityEngine.UI.Text _pauseBtnText;
        private UnityEngine.UI.Text _fleetDetailsText;

        private UnityEngine.UI.Slider _timeScaleSlider;
        private UnityEngine.UI.Text _timeScaleValueText;
        private UnityEngine.UI.Slider _vehicleCountSlider;
        private UnityEngine.UI.Text _vehicleCountValueText;
        private UnityEngine.UI.Slider _motoRatioSlider;
        private UnityEngine.UI.Text _motoRatioValueText;
        private UnityEngine.UI.Slider _flySpeedSlider;
        private UnityEngine.UI.Text _flySpeedValueText;

        private UnityEngine.UI.Image _vnProfileBtnBg;
        private UnityEngine.UI.Text _vnProfileBtnText;
        private UnityEngine.UI.Image _intlProfileBtnBg;
        private UnityEngine.UI.Text _intlProfileBtnText;

        private UnityEngine.UI.Toggle _adaptiveToggle;
        private UnityEngine.UI.Toggle _dlsToggle;
        private UnityEngine.UI.Toggle _congestionToggle;
        private UnityEngine.UI.Toggle _blockedToggle;
        private UnityEngine.UI.Toggle _beaconsToggle;
        private UnityEngine.UI.Toggle _noTextureToggle;
        private UnityEngine.UI.Toggle _heatmapToggle;
        private UnityEngine.UI.Toggle _routesToggle;
        private UnityEngine.UI.Toggle _curvesToggle;

        public GameObject Root => _drawerObj;

        public void Build(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter,
            Action<TrafficProfile> onApplyProfile,
            Action onTelemetryDirty)
        {
            _drawerObj = factory.CreatePanel("ControlDrawer", parent, UguiWidgetFactory.PanelBg);
            var rt = _drawerObj.GetComponent<RectTransform>();
            // Left edge stretch with safe margins below TopStatsBar (top=88) and above BottomHintBar (bottom=56)
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.offsetMin = new Vector2(16f, 56f);
            rt.offsetMax = new Vector2(362f, -88f);

            // Standard uGUI ScrollView hierarchy: ScrollView -> Viewport (Image + Mask) -> Content (VLG + ContentSizeFitter)
            var scrollViewObj = factory.CreateUiObject("ScrollView", _drawerObj.transform);
            UguiWidgetFactory.StretchFull(scrollViewObj.GetComponent<RectTransform>(), 0f);

            var scrollRect = scrollViewObj.AddComponent<UnityEngine.UI.ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = UnityEngine.UI.ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 30f;

            var viewportObj = factory.CreateUiObject("Viewport", scrollViewObj.transform);
            var vpRt = viewportObj.GetComponent<RectTransform>();
            UguiWidgetFactory.StretchFull(vpRt, 0f);
            var vpImg = viewportObj.AddComponent<UnityEngine.UI.Image>();
            vpImg.sprite = factory.WhiteSprite;
            vpImg.color = Color.white;
            var mask = viewportObj.AddComponent<UnityEngine.UI.Mask>();
            mask.showMaskGraphic = false;

            var contentObj = factory.CreateUiObject("Content", viewportObj.transform);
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

            BuildPlaybackSection(contentObj.transform, factory, presenter, onTelemetryDirty);
            BuildCameraPresetSection(contentObj.transform, factory, presenter);
            BuildTrafficProfileSection(contentObj.transform, factory, onApplyProfile);
            BuildSlidersAndFleetSection(contentObj.transform, factory, presenter);
            BuildRuleTogglesSection(contentObj.transform, factory, presenter);
            BuildVisualTogglesSection(contentObj.transform, factory, presenter);
        }

        public void SetExpanded(bool expanded)
        {
            if (_drawerObj != null)
            {
                _drawerObj.SetActive(expanded);
            }
        }

        public void SyncControls(in TrafficHudState state)
        {
            _suppressCallbacks = true;
            if (state.HasManager)
            {
                if (_timeScaleSlider != null)
                {
                    _timeScaleSlider.SetValueWithoutNotify(state.TimeScale);
                    _timeScaleValueText.text = $"{state.TimeScale:F2}x";
                }
                if (_vehicleCountSlider != null)
                {
                    _vehicleCountSlider.SetValueWithoutNotify(state.TargetVehicles);
                    _vehicleCountValueText.text = $"{state.TargetVehicles}";
                }
                if (_motoRatioSlider != null)
                {
                    _motoRatioSlider.SetValueWithoutNotify(state.MotorbikeRatio);
                    _motoRatioValueText.text = $"{state.MotorbikeRatio * 100f:F0}%";
                }
                UpdateProfileButtonVisuals(state.Profile);
                if (_adaptiveToggle != null) _adaptiveToggle.SetIsOnWithoutNotify(state.EnableAdaptiveSignals);
                if (_dlsToggle != null) _dlsToggle.SetIsOnWithoutNotify(state.EnableDynamicLaneSelection);
                if (_congestionToggle != null) _congestionToggle.SetIsOnWithoutNotify(state.EnableCongestionRouting);
                if (_blockedToggle != null) _blockedToggle.SetIsOnWithoutNotify(state.EnableBlockedJunctionCheck);
                if (_beaconsToggle != null) _beaconsToggle.SetIsOnWithoutNotify(state.ShowSignalBeacons);
                if (_noTextureToggle != null) _noTextureToggle.SetIsOnWithoutNotify(state.NoTextureLaneView);
                if (_heatmapToggle != null) _heatmapToggle.SetIsOnWithoutNotify(state.ShowCongestionHeatmap);
                if (_routesToggle != null) _routesToggle.SetIsOnWithoutNotify(state.ShowSampleRoutes);
                if (_curvesToggle != null) _curvesToggle.SetIsOnWithoutNotify(state.ShowJunctionCurves);
            }

            if (state.HasViewer && _flySpeedSlider != null)
            {
                _flySpeedSlider.SetValueWithoutNotify(state.FlySpeed);
                _flySpeedValueText.text = $"{state.FlySpeed:F0} m/s";
            }
            _suppressCallbacks = false;
        }

        public void RenderTelemetry(in TrafficHudState state)
        {
            if (state.HasManager)
            {
                if (_fleetDetailsText != null)
                {
                    _fleetDetailsText.text = state.FormatFleetDetails();
                }

                if (_pauseBtnText != null)
                {
                    _pauseBtnText.text = state.PauseButtonLabel;
                }
            }

            if (state.HasViewer && _flySpeedSlider != null && Mathf.Abs(_flySpeedSlider.value - state.FlySpeed) > 0.5f)
            {
                _suppressCallbacks = true;
                _flySpeedSlider.SetValueWithoutNotify(state.FlySpeed);
                if (_flySpeedValueText != null) _flySpeedValueText.text = $"{state.FlySpeed:F0} m/s";
                _suppressCallbacks = false;
            }
        }

        private void BuildPlaybackSection(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter,
            Action onTelemetryDirty)
        {
            factory.CreateSectionHeader(parent, "SIMULATION PLAYBACK");
            var playbackRow = factory.CreateRow("PlaybackRow", parent, 32f, 6f);
            var pauseBtn = factory.CreateButton(
                "PauseButton",
                playbackRow.transform,
                "Pause [P]",
                0f,
                32f,
                UguiWidgetFactory.ButtonBg,
                UguiWidgetFactory.TextPrimary,
                () =>
                {
                    presenter.TogglePause();
                    onTelemetryDirty?.Invoke();
                });
            _pauseBtnText = pauseBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            factory.CreateButton(
                "StepButton",
                playbackRow.transform,
                "Step +1",
                0f,
                32f,
                UguiWidgetFactory.ButtonBg,
                UguiWidgetFactory.TextPrimary,
                () =>
                {
                    presenter.StepOnce();
                    onTelemetryDirty?.Invoke();
                });

            factory.CreateButton(
                "RespawnButton",
                playbackRow.transform,
                "Respawn",
                0f,
                32f,
                UguiWidgetFactory.ButtonBg,
                UguiWidgetFactory.TextPrimary,
                () =>
                {
                    presenter.Respawn();
                    onTelemetryDirty?.Invoke();
                });
        }

        private void BuildCameraPresetSection(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter)
        {
            factory.CreateSectionHeader(parent, "CAMERA PRESETS (MINECRAFT FLY)");
            var presetRow = factory.CreateRow("PresetRow", parent, 30f, 6f);
            factory.CreateButton("StreetBtn", presetRow.transform, "1 Street", 0f, 30f, UguiWidgetFactory.ButtonBg, UguiWidgetFactory.TextPrimary,
                () => presenter.ApplyCameraPreset(ViewerPreset.StreetLevel));
            factory.CreateButton("OverviewBtn", presetRow.transform, "2 Overview", 0f, 30f, UguiWidgetFactory.ButtonBg, UguiWidgetFactory.TextPrimary,
                () => presenter.ApplyCameraPreset(ViewerPreset.Overview));
            factory.CreateButton("TopDownBtn", presetRow.transform, "3 Top", 0f, 30f, UguiWidgetFactory.ButtonBg, UguiWidgetFactory.TextPrimary,
                () => presenter.ApplyCameraPreset(ViewerPreset.TopDown));
            factory.CreateButton("ResetCamBtn", presetRow.transform, "R Reset", 0f, 30f, UguiWidgetFactory.ButtonBg, UguiWidgetFactory.AccentBlue,
                () => presenter.ApplyCameraPreset(ViewerPreset.Overview));
        }

        private void BuildTrafficProfileSection(
            Transform parent,
            UguiWidgetFactory factory,
            Action<TrafficProfile> onApplyProfile)
        {
            factory.CreateSectionHeader(parent, "TRAFFIC PROFILE");
            var profileRow = factory.CreateRow("ProfileRow", parent, 30f, 6f);
            var vnBtn = factory.CreateButton(
                "VnProfileBtn",
                profileRow.transform,
                "Vietnam Urban",
                0f,
                30f,
                UguiWidgetFactory.AccentBlue,
                UguiWidgetFactory.ActiveButtonText,
                () => onApplyProfile?.Invoke(TrafficProfile.VietnamUrban));
            _vnProfileBtnBg = vnBtn.GetComponent<UnityEngine.UI.Image>();
            _vnProfileBtnText = vnBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            var intlBtn = factory.CreateButton(
                "IntlProfileBtn",
                profileRow.transform,
                "Intl Highway",
                0f,
                30f,
                UguiWidgetFactory.ButtonBg,
                UguiWidgetFactory.TextPrimary,
                () => onApplyProfile?.Invoke(TrafficProfile.InternationalHighway));
            _intlProfileBtnBg = intlBtn.GetComponent<UnityEngine.UI.Image>();
            _intlProfileBtnText = intlBtn.GetComponentInChildren<UnityEngine.UI.Text>();
        }

        private void BuildSlidersAndFleetSection(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter)
        {
            factory.CreateSectionHeader(parent, "TRAFFIC & VIEWER CONTROLS");

            factory.CreateLabeledSlider(parent, "Time Scale", 0.25f, 4.0f, 1.0f, false,
                out _timeScaleSlider, out _timeScaleValueText, val =>
                {
                    if (_suppressCallbacks || presenter.Manager == null) return;
                    presenter.SetTimeScale(val);
                    _timeScaleValueText.text = $"{val:F2}x";
                });

            factory.CreateLabeledSlider(parent, "Target Vehicles", 0f, TrafficSimulationHostBehaviour.MaxTargetVehicles, 200f, true,
                out _vehicleCountSlider, out _vehicleCountValueText, val =>
                {
                    if (_suppressCallbacks || presenter.Manager == null) return;
                    int snapped = presenter.SetTargetVehicleCountSnapped(val);
                    _vehicleCountValueText.text = $"{snapped}";
                });

            factory.CreateLabeledSlider(parent, "Motorbike Ratio", 0f, 0.85f, 0.45f, false,
                out _motoRatioSlider, out _motoRatioValueText, val =>
                {
                    if (_suppressCallbacks || presenter.Manager == null) return;
                    presenter.SetMotorbikeRatio(val);
                    _motoRatioValueText.text = $"{val * 100f:F0}%";
                });

            factory.CreateLabeledSlider(parent, "Fly Speed", 4f, 180f, 24f, false,
                out _flySpeedSlider, out _flySpeedValueText, val =>
                {
                    if (_suppressCallbacks || presenter.Viewer == null) return;
                    presenter.SetFlySpeed(val);
                    _flySpeedValueText.text = $"{val:F0} m/s";
                });

            // Live Fleet Breakdown Card
            var detailsCard = factory.CreatePanel("FleetDetailsCard", parent, UguiWidgetFactory.DetailsCardBg);
            var dVlg = detailsCard.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            dVlg.padding = new RectOffset(10, 10, 8, 8);
            dVlg.childControlWidth = true;
            dVlg.childControlHeight = true;
            _fleetDetailsText = factory.CreateText(
                "FleetDetailsText",
                detailsCard.transform,
                "Fleet: --",
                13,
                UguiWidgetFactory.TextMuted,
                TextAnchor.UpperLeft);
        }

        private void BuildRuleTogglesSection(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter)
        {
            factory.CreateSectionHeader(parent, "TM:PE SIMULATION RULES");
            _adaptiveToggle = factory.CreateToggleRow(parent, "Adaptive Signals (Flow/Wait)", true, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetAdaptiveSignals(v);
            });
            _dlsToggle = factory.CreateToggleRow(parent, "Dynamic Lane Selection (DLS)", true, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetDynamicLaneSelection(v);
            });
            _congestionToggle = factory.CreateToggleRow(parent, "Congestion-Aware A* Routing", true, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetCongestionRouting(v);
            });
            _blockedToggle = factory.CreateToggleRow(parent, "Blocked-Junction Protection", true, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetBlockedJunctionCheck(v);
            });
        }

        private void BuildVisualTogglesSection(
            Transform parent,
            UguiWidgetFactory factory,
            TrafficHudPresenter presenter)
        {
            factory.CreateSectionHeader(parent, "VISUALS & SCENE GIZMOS");
            _beaconsToggle = factory.CreateToggleRow(parent, "3D Traffic Signal Beacons", true, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetShowSignalBeacons(v);
            });
            _noTextureToggle = factory.CreateToggleRow(parent, "No-Texture Lane/Path View [V]", false, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetNoTextureLaneView(v);
            });
            _heatmapToggle = factory.CreateToggleRow(parent, "Scene Gizmo: Congestion Heatmap", false, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetShowCongestionHeatmap(v);
            });
            _routesToggle = factory.CreateToggleRow(parent, "Scene Gizmo: Sample O-D Routes", false, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetShowSampleRoutes(v);
            });
            _curvesToggle = factory.CreateToggleRow(parent, "Scene Gizmo: Junction Curves", false, v =>
            {
                if (_suppressCallbacks) return;
                presenter.SetShowJunctionCurves(v);
            });
        }

        private void UpdateProfileButtonVisuals(TrafficProfile profile)
        {
            bool isVn = profile == TrafficProfile.VietnamUrban;
            Color activeText = UguiWidgetFactory.ActiveButtonText;

            if (_vnProfileBtnBg != null) _vnProfileBtnBg.color = isVn ? UguiWidgetFactory.AccentBlue : UguiWidgetFactory.ButtonBg;
            if (_vnProfileBtnText != null) _vnProfileBtnText.color = isVn ? activeText : UguiWidgetFactory.TextPrimary;
            if (_intlProfileBtnBg != null) _intlProfileBtnBg.color = !isVn ? UguiWidgetFactory.AccentBlue : UguiWidgetFactory.ButtonBg;
            if (_intlProfileBtnText != null) _intlProfileBtnText.color = !isVn ? activeText : UguiWidgetFactory.TextPrimary;
        }
    }
}
