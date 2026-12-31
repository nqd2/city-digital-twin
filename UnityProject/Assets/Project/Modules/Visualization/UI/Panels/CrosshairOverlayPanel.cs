using UnityEngine;

namespace Project.Visualization.UI.Panels
{
    /// <summary>
    /// Minimal 18x18 center screen crosshair shown only while cursor is locked in Fly Look mode.
    /// </summary>
    public sealed class CrosshairOverlayPanel
    {
        private GameObject _crosshairObj;

        public GameObject Root => _crosshairObj;

        public void Build(Transform parent, UguiWidgetFactory factory)
        {
            _crosshairObj = factory.CreateUiObject("CenterCrosshair", parent);
            var rt = _crosshairObj.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(18f, 18f);
            rt.anchoredPosition = Vector2.zero;

            var hBar = factory.CreatePanel("HorizontalBar", _crosshairObj.transform, new Color(1f, 1f, 1f, 0.85f));
            var hRt = hBar.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0.5f, 0.5f);
            hRt.anchorMax = new Vector2(0.5f, 0.5f);
            hRt.sizeDelta = new Vector2(14f, 2f);
            hBar.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;

            var vBar = factory.CreatePanel("VerticalBar", _crosshairObj.transform, new Color(1f, 1f, 1f, 0.85f));
            var vRt = vBar.GetComponent<RectTransform>();
            vRt.anchorMin = new Vector2(0.5f, 0.5f);
            vRt.anchorMax = new Vector2(0.5f, 0.5f);
            vRt.sizeDelta = new Vector2(2f, 14f);
            vBar.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
        }

        public void SetVisible(bool visible)
        {
            if (_crosshairObj != null)
            {
                _crosshairObj.SetActive(visible);
            }
        }
    }
}
