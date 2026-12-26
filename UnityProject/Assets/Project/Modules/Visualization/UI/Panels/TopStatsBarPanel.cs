using System;
using UnityEngine;

namespace Project.Visualization.UI.Panels
{
    /// <summary>
    /// Top-left HUD bar showing live traffic telemetry, drawer toggle button,
    /// and collapsible Minecraft-style F3 camera coordinate strip.
    /// </summary>
    public sealed class TopStatsBarPanel
    {
        private GameObject _rootObj;
        private GameObject _f3RowObj;
        private UnityEngine.UI.Text _trafficStatsText;
        private UnityEngine.UI.Text _f3Text;
        private UnityEngine.UI.Text _drawerToggleText;

        public GameObject Root => _rootObj;

        public void Build(Transform parent, UguiWidgetFactory factory, Action onToggleDrawer)
        {
            _rootObj = factory.CreatePanel("TopStatsBar", parent, UguiWidgetFactory.HeaderBg);
            var rt = _rootObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(16f, -14f);

            var vlg = _rootObj.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 8, 8);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            var csf = _rootObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
            csf.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            // Row 1: Traffic Stats + Drawer Toggle Button
            var row1 = factory.CreateUiObject("StatsRow", _rootObj.transform);
            var hlg = row1.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            _trafficStatsText = factory.CreateText(
                "TrafficStatsText",
                row1.transform,
                "Initializing Traffic Simulation...",
                15,
                UguiWidgetFactory.TextPrimary,
                TextAnchor.MiddleLeft);
            _trafficStatsText.supportRichText = true;
            var statsLe = _trafficStatsText.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            statsLe.minWidth = 520f;

            var toggleBtn = factory.CreateButton(
                "ToggleDrawerButton",
                row1.transform,
                "[H] Controls ▲",
                132f,
                28f,
                UguiWidgetFactory.AccentBlue,
                UguiWidgetFactory.ActiveButtonText,
                onToggleDrawer);
            _drawerToggleText = toggleBtn.GetComponentInChildren<UnityEngine.UI.Text>();

            // Row 2: Compact Minecraft F3 Telemetry
            _f3RowObj = factory.CreateUiObject("F3Row", _rootObj.transform);
            var f3Layout = _f3RowObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            f3Layout.childControlWidth = true;
            f3Layout.childControlHeight = true;
            f3Layout.childForceExpandWidth = false;

            _f3Text = factory.CreateText(
                "F3TelemetryText",
                _f3RowObj.transform,
                "XYZ: 0.0, 55.0, -75.0  |  Fly: 24 m/s",
                13,
                UguiWidgetFactory.TextMuted,
                TextAnchor.MiddleLeft);
            _f3Text.supportRichText = true;
        }

        public void SetDrawerExpandedVisual(bool expanded)
        {
            if (_drawerToggleText != null)
            {
                _drawerToggleText.text = expanded ? "[H] Controls ▲" : "[H] Controls ▼";
            }
        }

        public void SetF3Visible(bool visible)
        {
            if (_f3RowObj != null)
            {
                _f3RowObj.SetActive(visible);
            }
        }

        public void Render(in TrafficHudState state, bool showF3Info)
        {
            if (state.HasManager && _trafficStatsText != null)
            {
                _trafficStatsText.text = state.FormatTrafficStatsLine();
            }

            if (state.HasViewer && _f3Text != null && showF3Info)
            {
                _f3Text.text = state.FormatF3TelemetryLine();
            }
        }
    }
}
