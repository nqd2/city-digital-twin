using UnityEngine;
using UnityEngine.UI;

namespace Project.Visualization.UI
{
    /// <summary>
    /// Full-screen uGUI loading overlay with golden-hour street backdrop, directional vignette,
    /// clean typography, compact keybind hints, and bottom-edge progress bar.
    /// </summary>
    public sealed class WorldLoadingOverlay
    {
        private GameObject _canvasObj;
        private CanvasGroup _canvasGroup;
        private RectTransform _backdropRect;
        private Image _progressFill;
        private Text _statusText;
        private Text _percentText;
        private Texture2D _vignetteTex;
        private float _displayedProgress;
        private float _elapsed;
        private bool _fadingOut;
        private bool _disposed;

        public bool IsActive => !_disposed && _canvasObj != null;

        public WorldLoadingOverlay(string title = "Nguyễn Trãi", string initialStatus = "Đang tải bản đồ")
        {
            BuildUi(title, initialStatus);
        }

        public void SetProgress(float normalizedProgress, string status)
        {
            if (_disposed || _fadingOut) return;
            float clamped = Mathf.Clamp01(normalizedProgress);
            _displayedProgress = Mathf.Max(_displayedProgress, clamped);

            if (_progressFill != null)
            {
                _progressFill.rectTransform.anchorMax = new Vector2(_displayedProgress, 1f);
            }
            if (_statusText != null && !string.IsNullOrEmpty(status))
            {
                _statusText.text = status;
            }
            if (_percentText != null)
            {
                _percentText.text = $"{Mathf.RoundToInt(_displayedProgress * 100f)}%";
            }
        }

        public void BeginFadeOut()
        {
            if (_disposed || _fadingOut) return;
            SetProgress(1f, "Sẵn sàng");
            _fadingOut = true;
        }

        /// <summary>Advances subtle backdrop zoom and fade-out. Returns true once dismissed.</summary>
        public bool TickFade(float unscaledDt)
        {
            if (_disposed) return true;

            float dt = Mathf.Clamp(unscaledDt, 0.001f, 0.1f);
            _elapsed += dt;

            if (_backdropRect != null)
            {
                float t = Mathf.Clamp01(_elapsed / 14f);
                float scale = Mathf.Lerp(1.02f, 1.09f, t);
                _backdropRect.localScale = new Vector3(scale, scale, 1f);
            }

            if (!_fadingOut) return false;

            if (_canvasGroup == null)
            {
                Dispose();
                return true;
            }

            _canvasGroup.alpha = Mathf.MoveTowards(_canvasGroup.alpha, 0f, dt * 2.4f);
            if (_canvasGroup.alpha <= 0.005f)
            {
                Dispose();
                return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_canvasObj != null)
            {
                Object.Destroy(_canvasObj);
                _canvasObj = null;
            }
            if (_vignetteTex != null)
            {
                Object.Destroy(_vignetteTex);
                _vignetteTex = null;
            }
            _canvasGroup = null;
            _backdropRect = null;
            _progressFill = null;
            _statusText = null;
            _percentText = null;
        }

        private void BuildUi(string title, string initialStatus)
        {
            Font font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial", "Liberation Sans" }, 20);
            if (font == null)
            {
                font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }

            _canvasObj = new GameObject("WorldLoadingOverlayCanvas");
            var canvas = _canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;

            var scaler = _canvasObj.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _canvasGroup = _canvasObj.AddComponent<CanvasGroup>();
            _canvasGroup.alpha = 1f;
            _canvasGroup.blocksRaycasts = true;
            _canvasGroup.interactable = false;

            // Opaque base
            var rootBg = CreateStretchChild("Base", _canvasObj.transform);
            var rootImg = rootBg.AddComponent<Image>();
            rootImg.color = new Color(0.043f, 0.055f, 0.078f, 1f);

            // Full-bleed golden-hour backdrop image
            Texture2D backdropTex = Resources.Load<Texture2D>("LoadingBackdrop");
            if (backdropTex != null)
            {
                var imgObj = CreateStretchChild("BackdropImage", rootBg.transform);
                var raw = imgObj.AddComponent<RawImage>();
                raw.texture = backdropTex;
                raw.color = new Color(0.92f, 0.92f, 0.94f, 1f);
                var fitter = imgObj.AddComponent<AspectRatioFitter>();
                fitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                fitter.aspectRatio = (float)backdropTex.width / Mathf.Max(1, backdropTex.height);
                _backdropRect = raw.rectTransform;
                _backdropRect.localScale = new Vector3(1.02f, 1.02f, 1f);
            }

            // Directional dark vignette (bottom + left readable, upper-right vista open)
            _vignetteTex = CreateVignetteTexture();
            var vigObj = CreateStretchChild("Vignette", rootBg.transform);
            var vigImg = vigObj.AddComponent<RawImage>();
            vigImg.texture = _vignetteTex;

            // Bottom-left vertical stack (zero overlap at any resolution)
            var leftBlock = new GameObject("BottomLeft");
            leftBlock.transform.SetParent(rootBg.transform, false);
            var leftRt = leftBlock.AddComponent<RectTransform>();
            leftRt.anchorMin = new Vector2(0f, 0f);
            leftRt.anchorMax = new Vector2(0f, 0f);
            leftRt.pivot = new Vector2(0f, 0f);
            leftRt.anchoredPosition = new Vector2(72f, 48f);
            leftRt.sizeDelta = new Vector2(860f, 160f);

            var vlg = leftBlock.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 10f;
            vlg.childAlignment = TextAnchor.LowerLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            // 1. Title
            var titleObj = new GameObject("Title");
            titleObj.transform.SetParent(leftBlock.transform, false);
            var titleTxt = titleObj.AddComponent<Text>();
            titleTxt.font = font;
            titleTxt.fontSize = 54;
            titleTxt.fontStyle = FontStyle.Bold;
            titleTxt.alignment = TextAnchor.MiddleLeft;
            titleTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            titleTxt.color = new Color(0.96f, 0.97f, 0.98f, 1f);
            titleTxt.text = title;
            var titleShadow = titleObj.AddComponent<Shadow>();
            titleShadow.effectColor = new Color(0f, 0f, 0f, 0.60f);
            titleShadow.effectDistance = new Vector2(0f, -3f);
            var titleLe = titleObj.AddComponent<LayoutElement>();
            titleLe.preferredHeight = 64f;

            // 2. Short status line
            var statusObj = new GameObject("Status");
            statusObj.transform.SetParent(leftBlock.transform, false);
            _statusText = statusObj.AddComponent<Text>();
            _statusText.font = font;
            _statusText.fontSize = 18;
            _statusText.alignment = TextAnchor.MiddleLeft;
            _statusText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _statusText.color = new Color(0.74f, 0.78f, 0.84f, 1f);
            _statusText.text = initialStatus;
            var statusLe = statusObj.AddComponent<LayoutElement>();
            statusLe.preferredHeight = 26f;

            // 3. Compact single-row keybind hints (strictly 28px tall)
            var hintRow = new GameObject("ControlsRow");
            hintRow.transform.SetParent(leftBlock.transform, false);
            var hintLe = hintRow.AddComponent<LayoutElement>();
            hintLe.preferredHeight = 28f;
            var hlg = hintRow.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 22f;
            hlg.padding = new RectOffset(0, 0, 4, 0);
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            AddKeyHint(hintRow.transform, font, "WASD", "Đi", 56f);
            AddKeyHint(hintRow.transform, font, "Shift", "Chạy", 50f);
            AddKeyHint(hintRow.transform, font, "Space", "Nhảy", 58f);
            AddKeyHint(hintRow.transform, font, "F5", "Camera", 34f);
            AddKeyHint(hintRow.transform, font, "H", "HUD", 28f);

            // Bottom-right percentage
            var pctObj = new GameObject("Percent");
            pctObj.transform.SetParent(rootBg.transform, false);
            _percentText = pctObj.AddComponent<Text>();
            _percentText.font = font;
            _percentText.fontSize = 32;
            _percentText.fontStyle = FontStyle.Bold;
            _percentText.alignment = TextAnchor.LowerRight;
            _percentText.color = new Color(0.96f, 0.97f, 0.98f, 1f);
            _percentText.text = "0%";
            var pctShadow = pctObj.AddComponent<Shadow>();
            pctShadow.effectColor = new Color(0f, 0f, 0f, 0.55f);
            pctShadow.effectDistance = new Vector2(0f, -2f);
            var pctRt = _percentText.rectTransform;
            pctRt.anchorMin = new Vector2(1f, 0f);
            pctRt.anchorMax = new Vector2(1f, 0f);
            pctRt.pivot = new Vector2(1f, 0f);
            pctRt.anchoredPosition = new Vector2(-72f, 48f);
            pctRt.sizeDelta = new Vector2(140f, 44f);

            // Bottom-edge 4px HUST crimson progress bar
            var trackObj = new GameObject("ProgressTrack");
            trackObj.transform.SetParent(rootBg.transform, false);
            var trackImg = trackObj.AddComponent<Image>();
            trackImg.color = new Color(0.96f, 0.97f, 0.98f, 0.16f);
            var trackRt = trackImg.rectTransform;
            trackRt.anchorMin = new Vector2(0f, 0f);
            trackRt.anchorMax = new Vector2(1f, 0f);
            trackRt.pivot = new Vector2(0.5f, 0f);
            trackRt.anchoredPosition = Vector2.zero;
            trackRt.sizeDelta = new Vector2(0f, 4f);

            var fillObj = new GameObject("ProgressFill");
            fillObj.transform.SetParent(trackObj.transform, false);
            _progressFill = fillObj.AddComponent<Image>();
            _progressFill.color = new Color(0.80f, 0.15f, 0.18f, 1f);
            var fillRt = _progressFill.rectTransform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0.03f, 1f);
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
        }

        private static GameObject CreateStretchChild(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return go;
        }

        private static void AddKeyHint(Transform parent, Font font, string keyLabel, string actionLabel, float keyWidth)
        {
            var item = new GameObject("Hint_" + keyLabel);
            item.transform.SetParent(parent, false);
            var itemHlg = item.AddComponent<HorizontalLayoutGroup>();
            itemHlg.spacing = 8f;
            itemHlg.childAlignment = TextAnchor.MiddleLeft;
            itemHlg.childControlWidth = true;
            itemHlg.childControlHeight = true;
            itemHlg.childForceExpandWidth = false;
            itemHlg.childForceExpandHeight = false;

            var badge = new GameObject("Key");
            badge.transform.SetParent(item.transform, false);
            var badgeImg = badge.AddComponent<Image>();
            badgeImg.color = new Color(0.06f, 0.08f, 0.12f, 0.78f);
            var outline = badge.AddComponent<Outline>();
            outline.effectColor = new Color(0.96f, 0.97f, 0.98f, 0.28f);
            outline.effectDistance = new Vector2(1f, -1f);
            var badgeLe = badge.AddComponent<LayoutElement>();
            badgeLe.minWidth = keyWidth;
            badgeLe.preferredWidth = keyWidth;
            badgeLe.preferredHeight = 24f;
            badgeLe.flexibleHeight = 0f;

            var keyTxtObj = CreateStretchChild("Label", badge.transform);
            var keyTxt = keyTxtObj.AddComponent<Text>();
            keyTxt.font = font;
            keyTxt.fontSize = 12;
            keyTxt.fontStyle = FontStyle.Bold;
            keyTxt.alignment = TextAnchor.MiddleCenter;
            keyTxt.color = new Color(0.96f, 0.97f, 0.98f, 1f);
            keyTxt.text = keyLabel;

            var actObj = new GameObject("Action");
            actObj.transform.SetParent(item.transform, false);
            var actTxt = actObj.AddComponent<Text>();
            actTxt.font = font;
            actTxt.fontSize = 14;
            actTxt.alignment = TextAnchor.MiddleLeft;
            actTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            actTxt.color = new Color(0.80f, 0.84f, 0.90f, 1f);
            actTxt.text = actionLabel;
            var actLe = actObj.AddComponent<LayoutElement>();
            actLe.preferredHeight = 24f;
            actLe.minWidth = actionLabel.Length * 9f + 4f;
        }

        private static Texture2D CreateVignetteTexture()
        {
            const int w = 64;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = (float)y / (h - 1); // 0 = bottom, 1 = top
                float bottomDark = Mathf.Pow(1f - ny, 1.85f) * 0.92f;
                float topDark = Mathf.Pow(ny, 3.4f) * 0.24f;
                for (int x = 0; x < w; x++)
                {
                    float nx = (float)x / (w - 1); // 0 = left, 1 = right
                    float leftDark = Mathf.Pow(1f - nx, 2.4f) * 0.58f;
                    float a = Mathf.Clamp01(Mathf.Max(bottomDark, topDark) + leftDark * (1f - bottomDark * 0.5f));
                    pixels[y * w + x] = new Color(0.035f, 0.047f, 0.070f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }
    }
}
