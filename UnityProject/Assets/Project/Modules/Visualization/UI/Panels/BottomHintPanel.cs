using UnityEngine;

namespace Project.Visualization.UI.Panels
{
    /// <summary>
    /// Bottom-center pill displaying live cursor mode badge (FLY LOOK vs CURSOR) and hotkey legend.
    /// </summary>
    public sealed class BottomHintPanel
    {
        private GameObject _rootObj;
        private UnityEngine.UI.Text _bottomHintText;

        public GameObject Root => _rootObj;

        public void Build(Transform parent, UguiWidgetFactory factory)
        {
            _rootObj = factory.CreatePanel("BottomHintBar", parent, UguiWidgetFactory.HeaderBg);
            var rt = _rootObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 12f);

            var hlg = _rootObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(16, 16, 6, 6);
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;

            var csf = _rootObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
            csf.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            _bottomHintText = factory.CreateText(
                "BottomHintText",
                _rootObj.transform,
                string.Empty,
                13,
                UguiWidgetFactory.TextMuted,
                TextAnchor.MiddleCenter);
            _bottomHintText.supportRichText = true;
            _rootObj.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
            _bottomHintText.raycastTarget = false;
        }

        public void Render(bool isCursorLocked)
        {
            if (_bottomHintText == null) return;
            _bottomHintText.text = TrafficHudState.FormatBottomHintLine(isCursorLocked);
        }
    }
}
