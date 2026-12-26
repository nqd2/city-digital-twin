using System;
using UnityEngine;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Reusable zero-prefab uGUI widget builder and shared dark-slate palette for TrafficSimulationHud panels.
    /// Owns the procedural 1x1 white Sprite/Texture2D resource and disposes them cleanly on teardown.
    /// </summary>
    public sealed class UguiWidgetFactory : IDisposable
    {
        // High-contrast dark slate HUD palette
        public static readonly Color PanelBg = new Color(0.06f, 0.09f, 0.16f, 0.88f);
        public static readonly Color HeaderBg = new Color(0.09f, 0.14f, 0.24f, 0.94f);
        public static readonly Color ButtonBg = new Color(0.15f, 0.22f, 0.34f, 0.95f);
        public static readonly Color ButtonHoverBg = new Color(0.22f, 0.32f, 0.48f, 1.0f);
        public static readonly Color AccentBlue = new Color(0.22f, 0.74f, 0.97f, 1.0f);
        public static readonly Color AccentGreen = new Color(0.20f, 0.83f, 0.48f, 1.0f);
        public static readonly Color AccentAmber = new Color(0.98f, 0.75f, 0.14f, 1.0f);
        public static readonly Color ActiveButtonText = new Color(0.05f, 0.1f, 0.16f, 1.0f);
        public static readonly Color TextPrimary = new Color(0.96f, 0.97f, 0.99f, 1.0f);
        public static readonly Color TextMuted = new Color(0.72f, 0.79f, 0.89f, 1.0f);
        public static readonly Color SliderTrackBg = new Color(0.18f, 0.24f, 0.35f, 1.0f);
        public static readonly Color ToggleOffBg = new Color(0.18f, 0.24f, 0.35f, 1.0f);
        public static readonly Color DetailsCardBg = new Color(0.11f, 0.16f, 0.26f, 0.85f);

        private Texture2D _whiteTex;
        private Sprite _whiteSprite;
        private readonly Font _uiFont;

        public Sprite WhiteSprite => _whiteSprite;
        public Font UiFont => _uiFont;

        public UguiWidgetFactory()
        {
            _uiFont = LoadUiFont();
            _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply();
            _whiteSprite = Sprite.Create(_whiteTex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f));
        }

        public GameObject CreateOverlayCanvas(string name, int sortingOrder = 100)
        {
            var canvasObj = new GameObject(name);
            var canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;

            var scaler = canvasObj.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = UnityEngine.UI.CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasObj.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            return canvasObj;
        }

        public GameObject CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        public GameObject CreatePanel(string name, Transform parent, Color bgColor)
        {
            var go = CreateUiObject(name, parent);
            var img = go.AddComponent<UnityEngine.UI.Image>();
            img.sprite = _whiteSprite;
            img.color = bgColor;
            return go;
        }

        public UnityEngine.UI.Text CreateText(
            string name,
            Transform parent,
            string text,
            int fontSize,
            Color color,
            TextAnchor alignment)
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

        public void CreateSectionHeader(Transform parent, string title)
        {
            var t = CreateText($"Header_{title}", parent, title, 12, AccentBlue, TextAnchor.MiddleLeft);
            t.fontStyle = FontStyle.Bold;
            var le = t.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = 20f;
            le.preferredHeight = 20f;
        }

        public GameObject CreateRow(string name, Transform parent, float height, float spacing)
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

        public UnityEngine.UI.Button CreateButton(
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

        public void CreateLabeledSlider(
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

        public UnityEngine.UI.Toggle CreateToggleRow(
            Transform parent,
            string label,
            bool initialValue,
            Action<bool> onChanged)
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

        public static void StretchFull(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        public void Dispose()
        {
            SafeDestroy(_whiteSprite);
            _whiteSprite = null;
            SafeDestroy(_whiteTex);
            _whiteTex = null;
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(obj);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }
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
