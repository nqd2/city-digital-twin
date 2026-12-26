using Project.Traffic;
using Project.Visualization.Camera;
using Project.Visualization.UI.Panels;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Responsive, zero-prefab uGUI HUD for Traffic Simulation &amp; Minecraft Viewer:
    /// - Thin MonoBehaviour lifecycle + hotkey wiring (H, F3, V).
    /// - Delegates state snapshot capture and command dispatch to TrafficHudPresenter.
    /// - Delegates uGUI construction and rendering to TopStatsBarPanel, ControlDrawerPanel,
    ///   CrosshairOverlayPanel, and BottomHintPanel.
    /// - Headless-safe: never polls FindObjectOfType in Update() and safely no-ops camera attachment
    ///   when Camera.main is absent.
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

        private TrafficHudPresenter _presenter;
        private UguiWidgetFactory _widgetFactory;
        private GameObject _canvasObj;

        private TopStatsBarPanel _topStatsBar;
        private ControlDrawerPanel _controlDrawer;
        private CrosshairOverlayPanel _crosshairOverlay;
        private BottomHintPanel _bottomHintBar;

        private bool _isDrawerExpanded;
        private float _uiRefreshTimer;
        private bool _lastLockedState;

        public bool IsDrawerExpanded => _isDrawerExpanded;
        public GameObject CanvasRoot => _canvasObj;
        public TrafficHudPresenter Presenter => _presenter ?? (_presenter = new TrafficHudPresenter(Manager, Viewer));

        private void Awake()
        {
            if (Manager == null)
            {
                Manager = GetComponent<TrafficSimulationHostBehaviour>();
            }
            _presenter = new TrafficHudPresenter(Manager, Viewer);
        }

        private void Start()
        {
            var presenter = Presenter;
            presenter.Bind(Manager, Viewer);
            presenter.InitializeSceneBindingsOnce(this, AutoAttachViewerToMainCamera);
            Manager = presenter.Manager;
            Viewer = presenter.Viewer;

            _isDrawerExpanded = StartDrawerExpanded;
            EnsureEventSystem();
            BuildHudHierarchy(presenter);

            TrafficHudState initialState = presenter.CaptureState();
            _controlDrawer.SyncControls(initialState);
            RenderTelemetry(initialState);

            _lastLockedState = initialState.IsCursorLocked;
            UpdateCursorVisuals(_lastLockedState);
        }

        private void Update()
        {
            var presenter = Presenter;
            if (Manager != presenter.Manager || Viewer != presenter.Viewer)
            {
                presenter.Bind(Manager, Viewer);
            }

            presenter.RecordFrameDelta(Time.unscaledDeltaTime);

            if (Input.GetKeyDown(ToggleKey))
            {
                ToggleDrawer();
            }

            if (Input.GetKeyDown(ToggleF3Key))
            {
                SetF3Visible(!ShowF3Info);
            }

            if (Input.GetKeyDown(ToggleWireframeKey) && presenter.Manager != null)
            {
                presenter.ToggleNoTextureLaneView();
                SyncControlsFromPresenter();
            }

            bool isLocked = presenter.Viewer != null && presenter.Viewer.IsCursorLocked;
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
                if (Application.isPlaying)
                {
                    Destroy(_canvasObj);
                }
                else
                {
                    DestroyImmediate(_canvasObj);
                }
                _canvasObj = null;
            }

            _widgetFactory?.Dispose();
            _widgetFactory = null;
        }

        public void Bind(TrafficSimulationHostBehaviour manager, MinecraftViewerController viewer)
        {
            Manager = manager;
            Viewer = viewer;
            Presenter.Bind(manager, viewer);
            if (_controlDrawer != null)
            {
                TrafficHudState state = Presenter.CaptureState();
                _controlDrawer.SyncControls(state);
                RenderTelemetry(state);
                _lastLockedState = state.IsCursorLocked;
                UpdateCursorVisuals(_lastLockedState);
            }
        }

        public void ToggleDrawer()
        {
            SetDrawerExpanded(!_isDrawerExpanded);
        }

        public void SetDrawerExpanded(bool expanded)
        {
            _isDrawerExpanded = expanded;
            _controlDrawer?.SetExpanded(_isDrawerExpanded);
            _topStatsBar?.SetDrawerExpandedVisual(_isDrawerExpanded);
        }

        public void SetF3Visible(bool visible)
        {
            ShowF3Info = visible;
            _topStatsBar?.SetF3Visible(ShowF3Info);
        }

        public void ApplyTrafficProfile(TrafficProfile profile)
        {
            var presenter = Presenter;
            if (presenter.Manager == null) return;
            presenter.ApplyProfile(profile);

            TrafficHudState state = presenter.CaptureState();
            _controlDrawer?.SyncControls(state);
            RenderTelemetry(state);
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

        private void BuildHudHierarchy(TrafficHudPresenter presenter)
        {
            _widgetFactory = new UguiWidgetFactory();
            _canvasObj = _widgetFactory.CreateOverlayCanvas("TrafficHudCanvas", sortingOrder: 100);

            _topStatsBar = new TopStatsBarPanel();
            _topStatsBar.Build(_canvasObj.transform, _widgetFactory, ToggleDrawer);

            _controlDrawer = new ControlDrawerPanel();
            _controlDrawer.Build(
                _canvasObj.transform,
                _widgetFactory,
                presenter,
                ApplyTrafficProfile,
                RefreshTelemetryText);

            _crosshairOverlay = new CrosshairOverlayPanel();
            _crosshairOverlay.Build(_canvasObj.transform, _widgetFactory);

            _bottomHintBar = new BottomHintPanel();
            _bottomHintBar.Build(_canvasObj.transform, _widgetFactory);

            SetDrawerExpanded(_isDrawerExpanded);
            SetF3Visible(ShowF3Info);
        }

        private void SyncControlsFromPresenter()
        {
            if (_controlDrawer == null) return;
            TrafficHudState state = Presenter.CaptureState();
            _controlDrawer.SyncControls(state);
        }

        private void RefreshTelemetryText()
        {
            TrafficHudState state = Presenter.CaptureState();
            RenderTelemetry(state);
        }

        private void RenderTelemetry(in TrafficHudState state)
        {
            _topStatsBar?.Render(state, ShowF3Info);
            _controlDrawer?.RenderTelemetry(state);
        }

        private void UpdateCursorVisuals(bool isLocked)
        {
            _crosshairOverlay?.SetVisible(isLocked);
            _bottomHintBar?.Render(isLocked);
        }
    }
}
