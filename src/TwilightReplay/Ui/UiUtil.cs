using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using HSRTimer;
using HumanAPI;
using I2.Loc;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Button = UnityEngine.UI.Button;

namespace TwilightReplay
{
    /// <summary>
    /// Shared utilities for OS folder launching, level key resolution, and
    /// native uGUI / TextMeshPro element construction matching Human: Fall Flat.
    /// </summary>
    internal static class UiUtil
    {
        private static TMP_FontAsset _cachedCjkFont;
        private static TMP_FontAsset _cachedUiFont;

        // Unity 2017 TMP runs ConvertTextAlignmentEnumValues during Awake() if m_text is non-null
        // and m_isAlignmentEnumConverted is false, which corrupts modern enum values (e.g. Left=513)
        // to TopLeft on labels created under an inactive parent.
        private static readonly FieldInfo TmpAlignmentConvertedField =
            typeof(TMP_Text).GetField("m_isAlignmentEnumConverted", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>
        /// CJK sample characters used to pick the best in-game TMP font asset
        /// when displaying localized Simplified Chinese text.
        /// </summary>
        private const string CjkSample = "回放关卡刷新返回播放删除导出分类单关多关玩家时间日期状态全部最快最新";

        /// <summary>
        /// Opens the given directory in the operating system's file manager.
        /// Ensures the directory exists first and never throws.
        /// </summary>
        public static bool OpenDirectory(string path, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path) || path.Trim().Length == 0)
            {
                error = "Directory path is empty.";
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(path.Trim());
                if (!Directory.Exists(fullPath))
                    Directory.CreateDirectory(fullPath);

                RuntimePlatform platform = Application.platform;
                if (platform == RuntimePlatform.WindowsPlayer || platform == RuntimePlatform.WindowsEditor)
                {
                    Process.Start("explorer.exe", "\"" + fullPath + "\"");
                    return true;
                }
                if (platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.OSXEditor)
                {
                    Process.Start("open", "\"" + fullPath + "\"");
                    return true;
                }
                if (platform == RuntimePlatform.LinuxPlayer || platform == RuntimePlatform.LinuxEditor)
                {
                    try
                    {
                        var psi = new ProcessStartInfo("xdg-open", "\"" + fullPath + "\"");
                        psi.UseShellExecute = false;
                        Process.Start(psi);
                        return true;
                    }
                    catch
                    {
                        // Fall through to Application.OpenURL fallback.
                    }
                }

                string uri = fullPath.Replace('\\', '/');
                if (!uri.StartsWith("/", StringComparison.Ordinal))
                    uri = "/" + uri;
                Application.OpenURL("file://" + uri);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                ReplayLog.Warn("TwilightReplay: failed to open directory '" + path + "': " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Resolves the stable single-level key for a menu <see cref="WorkshopLevelMetadata"/>,
        /// delegating to <see cref="LevelIdentity.MetadataLevelKey"/> with safe fallbacks.
        /// </summary>
        public static string ResolveLevelKey(WorkshopLevelMetadata meta)
        {
            if (meta == null)
                return null;

            try
            {
                string key = LevelIdentity.MetadataLevelKey(meta.levelType, unchecked((int)meta.workshopId), meta);
                if (!string.IsNullOrEmpty(key))
                    return key;
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: MetadataLevelKey failed: " + ex.Message);
            }

            if (meta.workshopId != 0UL)
                return LevelIdentity.SanitizeId(meta.workshopId.ToString());

            if (!string.IsNullOrEmpty(meta.folder))
            {
                string folderName = Path.GetFileName(meta.folder.TrimEnd('/', '\\'));
                if (!string.IsNullOrEmpty(folderName))
                    return LevelIdentity.SanitizeId(folderName);
            }

            if (!string.IsNullOrEmpty(meta.title))
                return LevelIdentity.SanitizeId(meta.title);

            return null;
        }

        /// <summary>
        /// Ensures the parent Canvas of <paramref name="transform"/> has a
        /// <see cref="GraphicRaycaster"/> so pointer clicks and scroll wheels work.
        /// HFF's "Menu" Canvas ships without one by default (Appendix C.5).
        /// </summary>
        public static void EnsureGraphicRaycaster(Transform transform)
        {
            if (transform == null)
                return;

            Canvas canvas = transform.GetComponentInParent<Canvas>();
            if (canvas != null && canvas.GetComponent<GraphicRaycaster>() == null)
                canvas.gameObject.AddComponent<GraphicRaycaster>();
        }

        /// <summary>
        /// Creates a child GameObject with a <see cref="RectTransform"/> under <paramref name="parent"/>.
        /// </summary>
        public static GameObject NewUiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null)
                go.transform.SetParent(parent, false);
            return go;
        }

        /// <summary>
        /// Stretches a <see cref="RectTransform"/> to fill its parent with optional padding.
        /// </summary>
        public static void Stretch(RectTransform rt, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
        {
            if (rt == null)
                return;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        /// <summary>
        /// Finds the best available native TMP font from <see cref="MenuSystem"/> or loaded assets.
        /// </summary>
        public static TMP_FontAsset FindUiFont()
        {
            if (_cachedUiFont != null && _cachedUiFont)
                return _cachedUiFont;

            if (MenuSystem.instance != null)
            {
                TextMeshProUGUI[] texts = MenuSystem.instance.GetComponentsInChildren<TextMeshProUGUI>(true);
                for (int i = 0; i < texts.Length; i++)
                {
                    if (texts[i] != null && texts[i].font != null)
                    {
                        _cachedUiFont = texts[i].font;
                        break;
                    }
                }
            }

            if (_cachedUiFont == null || !_cachedUiFont)
                _cachedUiFont = TMP_Settings.defaultFontAsset;

            return _cachedUiFont;
        }

        /// <summary>
        /// Swaps <paramref name="tmp"/>'s font to an in-game CJK-capable TMP_FontAsset
        /// if the current font lacks glyphs for the displayed string.
        /// </summary>
        public static void EnsureFontForText(TMP_Text tmp)
        {
            if (tmp == null || !tmp)
                return;

            if (tmp.font == null)
            {
                TMP_FontAsset baseFont = FindUiFont();
                if (baseFont != null)
                    tmp.font = baseFont;
            }

            string text = tmp.text;
            if (string.IsNullOrEmpty(text))
                return;

            if (tmp.font != null && tmp.font.HasCharacters(text))
                return;

            TMP_FontAsset cjk = GetGameCjkFont();
            if (cjk != null && cjk.HasCharacters(text))
            {
                tmp.font = cjk;
                return;
            }

            if (cjk != null && ContainsNonAscii(text))
                tmp.font = cjk;
        }

        private static bool ContainsNonAscii(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 127)
                    return true;
            }
            return false;
        }

        private static TMP_FontAsset GetGameCjkFont()
        {
            if (_cachedCjkFont != null && _cachedCjkFont)
                return _cachedCjkFont;

            TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            TMP_FontAsset best = null;
            int bestScore = 0;

            for (int i = 0; i < fonts.Length; i++)
            {
                TMP_FontAsset fa = fonts[i];
                if (fa == null || !fa)
                    continue;
                int score = 0;
                for (int c = 0; c < CjkSample.Length; c++)
                {
                    if (fa.HasCharacter(CjkSample[c]))
                        score++;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = fa;
                }
            }

            if (best != null && bestScore > 0)
                _cachedCjkFont = best;

            return _cachedCjkFont;
        }

        /// <summary>
        /// Creates a <see cref="TextMeshProUGUI"/> label configured with clean contrast and font fallback.
        /// </summary>
        public static TextMeshProUGUI CreateLabel(
            string name,
            Transform parent,
            string text,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment = TextAlignmentOptions.Left,
            bool bold = false)
        {
            GameObject go = NewUiObject(name, parent);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (TmpAlignmentConvertedField != null)
                TmpAlignmentConvertedField.SetValue(tmp, true);
            TMP_FontAsset font = FindUiFont();
            if (font != null)
                tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.enableAutoSizing = false;
            tmp.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            tmp.raycastTarget = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.text = text ?? "";
            EnsureFontForText(tmp);
            return tmp;
        }

        /// <summary>
        /// Strips all <c>I2.Loc.Localize</c> components from a GameObject hierarchy so
        /// HFF's localization never overwrites cloned button labels.
        /// </summary>
        public static void StripLocalizeComponents(GameObject go)
        {
            if (go == null)
                return;

            Localize[] locs = go.GetComponentsInChildren<Localize>(true);
            for (int i = 0; i < locs.Length; i++)
            {
                if (locs[i] != null)
                    UnityEngine.Object.DestroyImmediate(locs[i]);
            }
        }

        /// <summary>
        /// Sets the label text of a cloned or custom button (supports TMP and legacy UI Text).
        /// </summary>
        public static void SetButtonText(GameObject buttonGo, string text)
        {
            if (buttonGo == null || !buttonGo)
                return;

            TextMeshProUGUI tmp = buttonGo.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp != null && tmp)
            {
                tmp.text = text ?? "";
                EnsureFontForText(tmp);
                return;
            }

            Text legacy = buttonGo.GetComponentInChildren<Text>(true);
            if (legacy != null && legacy)
                legacy.text = text ?? "";
        }

        /// <summary>
        /// Finds a safe template button on <see cref="LevelSelectMenu2"/> suitable for cloning.
        /// Avoids BackButton when possible to prevent inherited back-transition listeners.
        /// </summary>
        public static GameObject FindTemplateButton(LevelSelectMenu2 preferred)
        {
            LevelSelectMenu2 lsm2 = preferred;
            if (lsm2 == null && MenuSystem.instance != null)
            {
                LevelSelectMenu2[] all = MenuSystem.instance.GetComponentsInChildren<LevelSelectMenu2>(true);
                if (all != null && all.Length > 0)
                    lsm2 = all[0];
            }
            if (lsm2 == null)
                return null;

            GameObject[] candidates =
            {
                lsm2.showCustomButton,
                lsm2.showSubscribedButton,
                lsm2.ShowSubscribedLevelButton,
                lsm2.ShowLocalLevelButton,
                lsm2.PlayButton,
                lsm2.BackButton
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (candidates[i] != null && candidates[i])
                    return candidates[i];
            }
            return null;
        }

        /// <summary>
        /// Creates a flat styled row button without a child label GameObject.
        /// Intended for multi-column virtualized rows that populate their own content.
        /// </summary>
        public static Button CreateStyledRowButton(
            string name,
            Transform parent,
            Color normalBg)
        {
            GameObject go = NewUiObject(name, parent);
            var img = go.AddComponent<RawImage>();
            img.texture = Texture2D.whiteTexture;
            img.color = Color.white;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = btn.colors;
            colors.normalColor = normalBg;
            colors.highlightedColor = ShiftForState(normalBg, 0.16f);
            colors.pressedColor = ShiftForState(normalBg, 0.28f);
            colors.disabledColor = new Color(normalBg.r, normalBg.g, normalBg.b, normalBg.a * 0.4f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.08f;
            btn.colors = colors;
            // Cancel the initial Color.white -> normalBg crossfade triggered by setting btn.colors.
            img.CrossFadeColor(normalBg, 0f, true, true);

            Navigation nav = btn.navigation;
            nav.mode = Navigation.Mode.None;
            btn.navigation = nav;
            go.AddComponent<NonStickyButtonHandler>();

            return btn;
        }

        /// <summary>
        /// Creates a clean flat dark-styled uGUI button with hover/press/disabled colors.
        /// Ideal for compact toolbars, category tabs, and list rows.
        /// </summary>
        public static Button CreateStyledButton(
            string name,
            Transform parent,
            string text,
            float fontSize,
            Color normalBg,
            Color textColor,
            out TextMeshProUGUI label,
            TextAlignmentOptions alignment = TextAlignmentOptions.Center,
            bool bold = false)
        {
            Button btn = CreateStyledRowButton(name, parent, normalBg);
            label = CreateLabel("Label", btn.transform, text, fontSize, textColor, alignment, bold);
            Stretch(label.rectTransform, 8f, 2f, 8f, 2f);
            return btn;
        }

        /// <summary>
        /// Creates a native-style translucent white button (black text) that turns fully
        /// opaque white on hover/press, or a semi-transparent black button (white text)
        /// when <paramref name="selected"/> is true.
        /// </summary>
        public static Button CreateNativeButton(
            string name,
            Transform parent,
            string text,
            float fontSize,
            out TextMeshProUGUI label,
            TextAlignmentOptions alignment = TextAlignmentOptions.Center,
            bool bold = false,
            bool selected = false,
            float normalAlpha = 0.22f)
        {
            GameObject go = NewUiObject(name, parent);
            var img = go.AddComponent<RawImage>();
            img.texture = Texture2D.whiteTexture;
            img.color = Color.white;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;

            Navigation nav = btn.navigation;
            nav.mode = Navigation.Mode.None;
            btn.navigation = nav;
            go.AddComponent<NonStickyButtonHandler>();

            label = CreateLabel("Label", go.transform, text, fontSize, Color.white, alignment, bold);
            Stretch(label.rectTransform, 8f, 2f, 8f, 2f);

            ApplyNativeButtonState(btn, label, selected, true, normalAlpha);
            return btn;
        }

        /// <summary>
        /// Applies selected or unselected native button colors with an optional smooth crossfade.
        /// </summary>
        public static void ApplyNativeButtonState(
            Button btn,
            TextMeshProUGUI label,
            bool selected,
            bool instant,
            float normalAlpha = 0.22f)
        {
            if (btn == null)
                return;

            const float fadeDuration = 0.14f;
            ColorBlock colors = btn.colors;
            Color targetBg;
            Color targetFg;

            if (selected)
            {
                targetBg = new Color(0f, 0f, 0f, 0.65f);
                colors.normalColor = targetBg;
                colors.highlightedColor = new Color(0f, 0f, 0f, 0.78f);
                colors.pressedColor = new Color(0f, 0f, 0f, 0.86f);
                colors.disabledColor = new Color(0f, 0f, 0f, 0.30f);
                targetFg = Color.white;
            }
            else
            {
                targetBg = new Color(1f, 1f, 1f, normalAlpha);
                colors.normalColor = targetBg;
                colors.highlightedColor = new Color(1f, 1f, 1f, 1f);
                colors.pressedColor = new Color(1f, 1f, 1f, Mathf.Lerp(normalAlpha, 1f, 0.5f));
                colors.disabledColor = new Color(1f, 1f, 1f, normalAlpha * 0.45f);
                targetFg = Color.black;
            }

            colors.colorMultiplier = 1f;
            colors.fadeDuration = fadeDuration;
            btn.colors = colors;

            if (instant && btn.targetGraphic != null && btn.targetGraphic.isActiveAndEnabled)
                btn.targetGraphic.CrossFadeColor(targetBg, 0f, true, true);

            if (label != null)
            {
                if (instant || !label.isActiveAndEnabled)
                {
                    // Set vertex color directly so SetActive(false/true) never resets text to white,
                    // and avoid TMP CrossFadeColor on inactive/unawakened labels (NRE in Unity 2017 TMP).
                    label.color = targetFg;
                    if (label.isActiveAndEnabled)
                        label.CrossFadeColor(Color.white, 0f, true, true);
                }
                else
                {
                    if (label.color != Color.white)
                    {
                        Color prev = label.color;
                        label.color = Color.white;
                        label.CrossFadeColor(prev, 0f, true, true);
                    }
                    label.CrossFadeColor(targetFg, fadeDuration, true, true);
                }
            }
        }

        /// <summary>
        /// Clones a native HFF button if available, stripping localization and listeners;
        /// falls back to <see cref="CreateStyledButton"/> if no template is found.
        /// Pass <paramref name="fontSize"/> &lt;= 0 to preserve the cloned template's native text sizing.
        /// </summary>
        public static Button CloneOrCreateButton(
            GameObject template,
            string name,
            Transform parent,
            string text,
            float fontSize,
            Action onClick)
        {
            GameObject rootGo;
            return CloneOrCreateButton(template, name, parent, text, fontSize, onClick, out rootGo);
        }

        /// <summary>
        /// Clones a native HFF button if available and outputs the created root <see cref="GameObject"/>
        /// (which may differ from <c>btn.gameObject</c> if the <see cref="Button"/> sits on a child).
        /// </summary>
        public static Button CloneOrCreateButton(
            GameObject template,
            string name,
            Transform parent,
            string text,
            float fontSize,
            Action onClick,
            out GameObject rootGo)
        {
            Button btn;
            if (template != null && template)
            {
                GameObject go = UnityEngine.Object.Instantiate(template, parent, false);
                go.name = name;
                StripLocalizeComponents(go);
                go.SetActive(true);
                rootGo = go;

                btn = go.GetComponentInChildren<Button>(true);
                if (btn == null)
                    btn = go.AddComponent<Button>();

                btn.onClick = new Button.ButtonClickedEvent();
                TextMeshProUGUI tmp = go.GetComponentInChildren<TextMeshProUGUI>(true);
                if (tmp != null)
                {
                    if (fontSize > 0f)
                    {
                        tmp.fontSize = fontSize;
                        tmp.enableAutoSizing = false;
                    }
                    tmp.text = text ?? "";
                    EnsureFontForText(tmp);
                }
                else
                {
                    SetButtonText(go, text);
                }
            }
            else
            {
                TextMeshProUGUI lbl;
                btn = CreateStyledButton(
                    name,
                    parent,
                    text,
                    fontSize > 0f ? fontSize : 20f,
                    new Color(0.18f, 0.22f, 0.28f, 0.92f),
                    Color.white,
                    out lbl);
                rootGo = btn.gameObject;
            }

            if (onClick != null)
                btn.onClick.AddListener(() => onClick());

            return btn;
        }

        /// <summary>
        /// Builds a vertically scrollable container using <see cref="ScrollRect"/>,
        /// <see cref="RectMask2D"/>, <see cref="VerticalLayoutGroup"/>, and <see cref="ContentSizeFitter"/>.
        /// </summary>
        public static ScrollRect CreateVerticalScrollView(
            string name,
            Transform parent,
            Color backgroundColor,
            float spacing,
            RectOffset padding,
            out RectTransform content,
            bool smoothScroll = false,
            bool addScrollbar = false)
        {
            GameObject root = NewUiObject(name, parent);
            var bg = root.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = backgroundColor;
            bg.raycastTarget = true;

            ScrollRect scroll = smoothScroll
                ? (ScrollRect)root.AddComponent<SmoothScrollRect>()
                : root.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32f;

            GameObject viewport = NewUiObject("Viewport", root.transform);
            RectTransform vpRt = viewport.GetComponent<RectTransform>();
            Stretch(vpRt);
            var vpImg = viewport.AddComponent<RawImage>();
            vpImg.texture = Texture2D.whiteTexture;
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;
            viewport.AddComponent<RectMask2D>();

            GameObject contentGo = NewUiObject("Content", viewport.transform);
            content = contentGo.GetComponent<RectTransform>();
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 0f);

            var vlg = contentGo.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = spacing;
            vlg.padding = padding ?? new RectOffset(4, 4, 4, 4);
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = vpRt;
            scroll.content = content;
            if (addScrollbar)
                AttachVerticalScrollbar(scroll, vpRt, root.transform);

            return scroll;
        }

        /// <summary>
        /// Builds a vertically scrollable container tailored for <see cref="VirtualListView"/>,
        /// omitting <see cref="VerticalLayoutGroup"/> and <see cref="ContentSizeFitter"/> on
        /// the content transform so row slots can be positioned directly.
        /// </summary>
        public static ScrollRect CreateVirtualScrollView(
            string name,
            Transform parent,
            Color backgroundColor,
            out RectTransform content,
            bool smoothScroll = true,
            bool addScrollbar = true)
        {
            GameObject root = NewUiObject(name, parent);
            var bg = root.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = backgroundColor;
            bg.raycastTarget = true;

            ScrollRect scroll = smoothScroll
                ? (ScrollRect)root.AddComponent<SmoothScrollRect>()
                : root.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32f;

            GameObject viewport = NewUiObject("Viewport", root.transform);
            RectTransform vpRt = viewport.GetComponent<RectTransform>();
            vpRt.pivot = new Vector2(0f, 1f);
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = Vector2.zero;
            vpRt.offsetMax = Vector2.zero;
            var vpImg = viewport.AddComponent<RawImage>();
            vpImg.texture = Texture2D.whiteTexture;
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;
            viewport.AddComponent<RectMask2D>();

            GameObject contentGo = NewUiObject("Content", viewport.transform);
            content = contentGo.GetComponent<RectTransform>();
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = Vector2.zero;

            scroll.viewport = vpRt;
            scroll.content = content;
            if (addScrollbar)
                AttachVerticalScrollbar(scroll, vpRt, root.transform);

            return scroll;
        }

        private static void AttachVerticalScrollbar(ScrollRect scroll, RectTransform vpRt, Transform root)
        {
            // Pivot at top-left so AutoHideAndExpandViewport shrinks cleanly from the right edge.
            vpRt.pivot = new Vector2(0f, 1f);
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = Vector2.zero;
            vpRt.offsetMax = Vector2.zero;

            Scrollbar scrollbar = CreateVerticalScrollbar(root);
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            scroll.verticalScrollbarSpacing = 4f;
        }

        private static Scrollbar CreateVerticalScrollbar(Transform parent, float width = 8f)
        {
            GameObject trackGo = NewUiObject("Scrollbar", parent);
            RectTransform trackRt = trackGo.GetComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(1f, 0f);
            trackRt.anchorMax = new Vector2(1f, 1f);
            trackRt.pivot = new Vector2(1f, 1f);
            trackRt.sizeDelta = new Vector2(width, 0f);
            trackRt.anchoredPosition = Vector2.zero;

            var trackImg = trackGo.AddComponent<RawImage>();
            trackImg.texture = Texture2D.whiteTexture;
            trackImg.color = new Color(0f, 0f, 0f, 0.22f);
            trackImg.raycastTarget = true;

            GameObject slidingGo = NewUiObject("SlidingArea", trackGo.transform);
            RectTransform slidingRt = slidingGo.GetComponent<RectTransform>();
            Stretch(slidingRt, 0f, 2f, 0f, 2f);

            GameObject handleGo = NewUiObject("Handle", slidingGo.transform);
            RectTransform handleRt = handleGo.GetComponent<RectTransform>();
            Stretch(handleRt);
            var handleImg = handleGo.AddComponent<RawImage>();
            handleImg.texture = Texture2D.whiteTexture;
            handleImg.color = Color.white;
            handleImg.raycastTarget = true;

            var scrollbar = trackGo.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handleRt;
            scrollbar.targetGraphic = handleImg;
            scrollbar.transition = Selectable.Transition.ColorTint;

            Color normalColor = new Color(1f, 1f, 1f, 0.36f);
            ColorBlock colors = scrollbar.colors;
            colors.normalColor = normalColor;
            colors.highlightedColor = new Color(1f, 1f, 1f, 0.65f);
            colors.pressedColor = new Color(1f, 1f, 1f, 0.85f);
            colors.disabledColor = new Color(1f, 1f, 1f, 0.15f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.10f;
            scrollbar.colors = colors;
            handleImg.CrossFadeColor(normalColor, 0f, true, true);

            Navigation nav = scrollbar.navigation;
            nav.mode = Navigation.Mode.None;
            scrollbar.navigation = nav;

            return scrollbar;
        }

        /// <summary>
        /// Updates the target graphic normal color of a styled button (for selection highlights).
        /// </summary>
        public static void SetButtonColor(Button btn, Color normalBg)
        {
            if (btn == null)
                return;
            ColorBlock colors = btn.colors;
            colors.normalColor = normalBg;
            colors.highlightedColor = ShiftForState(normalBg, 0.16f);
            colors.pressedColor = ShiftForState(normalBg, 0.28f);
            btn.colors = colors;
        }

        /// <summary>
        /// Formats a <c>'+'</c>-delimited category key as abbreviated tag names separated by <c>", "</c>,
        /// returning <c>"Any"</c> for null, empty, or <c>"Any"</c> keys.
        /// </summary>
        public static string FormatCategoryTagsShort(string categoryKey)
        {
            return FormatCategoryTags(categoryKey, true);
        }

        /// <summary>
        /// Formats a <c>'+'</c>-delimited category key as full canonical tag names separated by <c>", "</c>,
        /// returning <c>"Any"</c> for null, empty, or <c>"Any"</c> keys.
        /// </summary>
        public static string FormatCategoryTagsFull(string categoryKey)
        {
            return FormatCategoryTags(categoryKey, false);
        }

        private static string FormatCategoryTags(string categoryKey, bool useShort)
        {
            if (string.IsNullOrEmpty(categoryKey))
                return "Any";
            string trimmed = categoryKey.Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, "Any", StringComparison.OrdinalIgnoreCase))
                return "Any";

            string[] parts = trimmed.Split('+');
            return TagDisplay.FormatTags(parts, useShort, ", ", "Any");
        }

        /// <summary>
        /// Formats an ISO UTC timestamp string into compact local/UTC display form (<c>YYYY-MM-DD HH:mm</c>).
        /// </summary>
        public static string FormatDateShort(string createdUtc)
        {
            if (string.IsNullOrEmpty(createdUtc))
                return "-";
            DateTime dt;
            if (DateTime.TryParse(
                createdUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out dt))
                return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return createdUtc.Length > 16 ? createdUtc.Substring(0, 16) : createdUtc;
        }

        private static Color ShiftForState(Color c, float amount)
        {
            float lum = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            if (lum > 0.65f)
            {
                float d = amount * 0.65f;
                return new Color(
                    Mathf.Clamp01(c.r - d),
                    Mathf.Clamp01(c.g - d),
                    Mathf.Clamp01(c.b - d),
                    Mathf.Clamp01(c.a + (amount * 0.25f)));
            }
            return Brighten(c, amount);
        }

        private static Color Brighten(Color c, float amount)
        {
            return new Color(
                Mathf.Clamp01(c.r + amount),
                Mathf.Clamp01(c.g + amount),
                Mathf.Clamp01(c.b + amount),
                Mathf.Clamp01(c.a + (amount * 0.5f)));
        }

        /// <summary>
        /// Prevents Unity 2017 uGUI buttons from remaining stuck in the Highlighted
        /// state after mouse click (where EventSystem selection shares highlightedColor
        /// and HFF's MenuSystem caches lastFocusedElement).
        /// </summary>
        private sealed class NonStickyButtonHandler : MonoBehaviour, IPointerUpHandler, IPointerExitHandler
        {
            public void OnPointerUp(PointerEventData eventData)
            {
                ClearSelection();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                ClearSelection();
            }

            private void ClearSelection()
            {
                MenuSystem ms = MenuSystem.instance;
                if (ms != null && ms.activeMenu != null && ms.activeMenu.lastFocusedElement == gameObject)
                    ms.activeMenu.lastFocusedElement = null;

                EventSystem es = EventSystem.current;
                if (es != null && es.currentSelectedGameObject == gameObject && !es.alreadySelecting)
                    es.SetSelectedGameObject(null);
            }
        }
    }

    /// <summary>
    /// <see cref="ScrollRect"/> subclass that smoothly interpolates mouse-wheel
    /// vertical scrolling while preserving native drag-and-inertia behavior.
    /// </summary>
    internal sealed class SmoothScrollRect : ScrollRect
    {
        public float SmoothSpeed = 16f;

        private bool _hasTarget;
        private float _targetY;
        private bool _applyingSmooth;

        /// <summary>
        /// Gets the target vertical scroll offset when a smooth scroll is active,
        /// or the current content anchored Y position otherwise.
        /// </summary>
        public float EffectiveScrollY
        {
            get
            {
                if (_hasTarget)
                    return _targetY;
                return content != null ? content.anchoredPosition.y : 0f;
            }
        }

        public void ResetToTop()
        {
            _hasTarget = false;
            _targetY = 0f;
            StopMovement();
            if (content != null)
            {
                bool prev = _applyingSmooth;
                _applyingSmooth = true;
                try
                {
                    Vector2 pos = content.anchoredPosition;
                    pos.y = 0f;
                    content.anchoredPosition = pos;
                }
                finally
                {
                    _applyingSmooth = prev;
                }
            }
        }

        public void ScrollToY(float y)
        {
            _hasTarget = false;
            StopMovement();
            if (content == null)
                return;

            float clampedY = Mathf.Clamp(y, 0f, GetMaxScrollY());
            _targetY = clampedY;
            bool prev = _applyingSmooth;
            _applyingSmooth = true;
            try
            {
                Vector2 pos = content.anchoredPosition;
                pos.y = clampedY;
                content.anchoredPosition = pos;
            }
            finally
            {
                _applyingSmooth = prev;
            }
        }

        /// <summary>
        /// Smoothly interpolates vertical scroll position toward <paramref name="y"/>
        /// using the same easing curve as wheel scrolling.
        /// </summary>
        public void SmoothScrollToY(float y)
        {
            if (content == null)
                return;

            float maxY = GetMaxScrollY();
            if (maxY <= 0.5f)
            {
                ScrollToY(0f);
                return;
            }

            float clampedY = Mathf.Clamp(y, 0f, maxY);
            if (Mathf.Abs(clampedY - content.anchoredPosition.y) < 0.5f)
            {
                ScrollToY(clampedY);
                return;
            }

            _targetY = clampedY;
            _hasTarget = true;
            StopMovement();
        }

        protected override void SetNormalizedPosition(float value, int axis)
        {
            if (axis == 1 && !_applyingSmooth)
                _hasTarget = false;
            base.SetNormalizedPosition(value, axis);
        }

        protected override void LateUpdate()
        {
            // Scrollbar value sync in base.LateUpdate() echoes back through SetNormalizedPosition;
            // keep _applyingSmooth set so smooth wheel animation is not cancelled by its own update.
            bool prev = _applyingSmooth;
            _applyingSmooth = true;
            try
            {
                base.LateUpdate();
            }
            finally
            {
                _applyingSmooth = prev;
            }
        }

        protected override void OnDisable()
        {
            _hasTarget = false;
            _applyingSmooth = false;
            base.OnDisable();
        }

        public override void OnBeginDrag(PointerEventData eventData)
        {
            _hasTarget = false;
            ClearChildSelection();
            base.OnBeginDrag(eventData);
        }

        public override void OnEndDrag(PointerEventData eventData)
        {
            base.OnEndDrag(eventData);
            ClearChildSelection();
        }

        private void ClearChildSelection()
        {
            if (content == null)
                return;

            EventSystem es = EventSystem.current;
            if (es == null || es.alreadySelecting)
                return;

            GameObject selected = es.currentSelectedGameObject;
            if (selected != null && selected.transform.IsChildOf(content))
            {
                MenuSystem ms = MenuSystem.instance;
                if (ms != null && ms.activeMenu != null && ms.activeMenu.lastFocusedElement == selected)
                    ms.activeMenu.lastFocusedElement = null;
                es.SetSelectedGameObject(null);
            }
        }

        public override void OnScroll(PointerEventData data)
        {
            if (!IsActive() || content == null)
                return;

            float maxY = GetMaxScrollY();
            if (maxY <= 0.5f)
            {
                _hasTarget = false;
                return;
            }

            if (!_hasTarget)
                _targetY = content.anchoredPosition.y;

            float deltaY = data.scrollDelta.y;
            if (Mathf.Abs(deltaY) < 0.0001f)
                deltaY = -data.scrollDelta.x;

            _targetY = Mathf.Clamp(_targetY - deltaY * scrollSensitivity, 0f, maxY);
            _hasTarget = true;
            StopMovement();
            ClearChildSelection();
        }

        private void Update()
        {
            if (!_hasTarget || content == null)
                return;

            float maxY = GetMaxScrollY();
            if (maxY <= 0.5f)
            {
                _hasTarget = false;
                Vector2 resetPos = content.anchoredPosition;
                if (Mathf.Abs(resetPos.y) > 0.01f)
                {
                    resetPos.y = 0f;
                    bool prev = _applyingSmooth;
                    _applyingSmooth = true;
                    try
                    {
                        content.anchoredPosition = resetPos;
                    }
                    finally
                    {
                        _applyingSmooth = prev;
                    }
                }
                return;
            }

            _targetY = Mathf.Clamp(_targetY, 0f, maxY);
            Vector2 pos = content.anchoredPosition;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float t = 1f - Mathf.Exp(-SmoothSpeed * dt);
            float nextY = Mathf.Lerp(pos.y, _targetY, t);

            if (Mathf.Abs(_targetY - nextY) < 0.25f)
            {
                nextY = _targetY;
                _hasTarget = false;
            }

            pos.y = nextY;
            bool wasApplying = _applyingSmooth;
            _applyingSmooth = true;
            try
            {
                content.anchoredPosition = pos;
            }
            finally
            {
                _applyingSmooth = wasApplying;
            }
        }

        private float GetMaxScrollY()
        {
            if (content == null)
                return 0f;
            RectTransform vp = viewport != null ? viewport : GetComponent<RectTransform>();
            if (vp == null)
                return 0f;
            return Mathf.Max(0f, content.rect.height - vp.rect.height);
        }
    }
}
