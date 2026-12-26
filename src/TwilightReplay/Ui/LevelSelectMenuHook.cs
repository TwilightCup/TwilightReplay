using System;
using System.Collections.Generic;
using System.Reflection;
using HumanAPI;
using Multiplayer;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Button = UnityEngine.UI.Button;

namespace TwilightReplay
{
    /// <summary>
    /// Injects the native <see cref="ReplaysMenu"/> page into <see cref="MenuSystem"/>
    /// and attaches the top-bar "Replays" button plus preview-area single-level replay
    /// overlay onto <see cref="LevelSelectMenu2"/> in singleplayer modes only (R7.1, R7.2).
    /// </summary>
    public sealed class LevelSelectMenuHook : MonoBehaviour
    {
        private const string ReplaysButtonName = "TwilightReplayButton";
        private const string OverlayPanelName = "TwilightReplayLevelOverlay";

        private static readonly FieldInfo BoundLevelField =
            typeof(LevelSelectMenu2).GetField("boundLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo IsMultiplayerField =
            typeof(LevelSelectMenu2).GetField("isMultiplayer", BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class HookState
        {
            public LevelSelectMenu2 Menu;
            public GameObject TopButtonGo;
            public Button TopButton;
            public GameObject OverlayRoot;
            public RectTransform OverlayRt;
            public TextMeshProUGUI OverlayTitle;
            public Button ToggleButton;
            public TextMeshProUGUI ToggleButtonLabel;
            public GameObject ScrollGo;
            public RectTransform ListContent;
            public TextMeshProUGUI EmptyLabel;
            public string LastLevelKey;
            public bool Expanded = true;
            public bool Dirty = true;
        }

        private readonly Dictionary<int, HookState> _hooks = new Dictionary<int, HookState>();
        private readonly List<int> _staleIds = new List<int>();
        private readonly Vector3[] _targetCorners = new Vector3[4];

        private bool _replaysMenuInjected;
        private float _nextScanTime;
        private bool _subscribed;

        private void OnEnable()
        {
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
        }

        private void Subscribe()
        {
            if (_subscribed)
                return;
            _subscribed = true;
            ReplayLibrary.Instance.LibraryChanged += MarkAllDirty;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            ReplayLibrary.Instance.LibraryChanged -= MarkAllDirty;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void MarkAllDirty()
        {
            foreach (KeyValuePair<int, HookState> kv in _hooks)
                kv.Value.Dirty = true;
        }

        private void OnLanguageChanged()
        {
            foreach (KeyValuePair<int, HookState> kv in _hooks)
            {
                HookState st = kv.Value;
                if (st.TopButtonGo != null && st.TopButtonGo)
                    UiUtil.SetButtonText(st.TopButtonGo, LocalizationService.Instance.Get("MENU_BTN_REPLAYS").ToUpper());
                st.Dirty = true;
            }
        }

        private void Update()
        {
            MenuSystem ms = MenuSystem.instance;
            if (ms == null)
                return;

            if (Time.unscaledTime >= _nextScanTime)
            {
                _nextScanTime = Time.unscaledTime + 0.5f;
                EnsureReplaysMenuInjected(ms);
                DiscoverLevelSelectMenus(ms);
            }

            _staleIds.Clear();
            foreach (KeyValuePair<int, HookState> kv in _hooks)
            {
                HookState st = kv.Value;
                if (st.Menu == null || !st.Menu)
                {
                    _staleIds.Add(kv.Key);
                    continue;
                }
                UpdateHook(st);
            }

            for (int i = 0; i < _staleIds.Count; i++)
                _hooks.Remove(_staleIds[i]);
        }

        private void EnsureReplaysMenuInjected(MenuSystem ms)
        {
            if (_replaysMenuInjected)
            {
                ReplaysMenu existing = ms.GetComponentInChildren<ReplaysMenu>(true);
                if (existing != null)
                    return;
                _replaysMenuInjected = false;
            }

            ReplaysMenu found = ms.GetComponentInChildren<ReplaysMenu>(true);
            if (found != null)
            {
                _replaysMenuInjected = true;
                return;
            }

            // Create inactive before AddComponent so OnEnable waits for real menu transition (Appendix C.5).
            var go = new GameObject("ReplaysMenu");
            go.SetActive(false);
            go.transform.SetParent(ms.transform, false);
            go.AddComponent<ReplaysMenu>();
            _replaysMenuInjected = true;
            ReplayLog.Info("TwilightReplay: ReplaysMenu injected into MenuSystem.");
        }

        private void DiscoverLevelSelectMenus(MenuSystem ms)
        {
            LevelSelectMenu2[] menus = ms.GetComponentsInChildren<LevelSelectMenu2>(true);
            if (menus == null)
                return;

            for (int i = 0; i < menus.Length; i++)
            {
                LevelSelectMenu2 lsm2 = menus[i];
                if (lsm2 == null || !lsm2)
                    continue;

                int id = lsm2.GetInstanceID();
                if (_hooks.ContainsKey(id))
                    continue;

                var state = new HookState { Menu = lsm2 };
                EnsureTopButton(state);
                EnsureOverlay(state);
                _hooks[id] = state;
            }
        }

        private void EnsureTopButton(HookState st)
        {
            LevelSelectMenu2 lsm2 = st.Menu;
            Transform existing = FindChildRecursive(lsm2.transform, ReplaysButtonName);
            if (existing != null)
            {
                st.TopButtonGo = existing.gameObject;
                st.TopButton = existing.GetComponentInChildren<Button>(true);
                UiUtil.SetButtonText(st.TopButtonGo, LocalizationService.Instance.Get("MENU_BTN_REPLAYS").ToUpper());
                if (st.TopButton != null)
                {
                    st.TopButton.onClick = new Button.ButtonClickedEvent();
                    st.TopButton.onClick.AddListener(() => OpenReplaysMenu(lsm2));
                }
                return;
            }

            GameObject template = UiUtil.FindTemplateButton(lsm2);
            Transform parent = (lsm2.topPanel != null && lsm2.topPanel)
                ? lsm2.topPanel.transform
                : (template != null ? template.transform.parent : lsm2.transform);

            if (parent == null)
                return;

            // Preserve the cloned template's native text sizing (fontSize <= 0) just like TwilightCore.
            GameObject rootGo;
            Button btn = UiUtil.CloneOrCreateButton(
                template,
                ReplaysButtonName,
                parent,
                LocalizationService.Instance.Get("MENU_BTN_REPLAYS").ToUpper(),
                0f,
                () => OpenReplaysMenu(lsm2),
                out rootGo);

            if (btn == null || rootGo == null)
                return;

            LayoutGroup parentLayout = parent.GetComponent<LayoutGroup>();
            var rt = rootGo.GetComponent<RectTransform>();
            if (parentLayout == null && rt != null)
            {
                // Match TwilightCore's screen-edge nudge and shift cleanly away from any overlapping
                // top-panel sibling (such as TwilightCore's CollectionsTitle button).
                rt.anchoredPosition += new Vector2(-8f, -8f);
                AvoidTopButtonOverlap(parent, rt);
            }
            else
            {
                // Keep near the start of AutoNavigation / HorizontalLayoutGroup order.
                rootGo.transform.SetAsFirstSibling();
            }

            rootGo.SetActive(true);

            st.TopButtonGo = rootGo;
            st.TopButton = btn;
            if (lsm2.topPanel != null && lsm2.topPanel)
                lsm2.topPanel.Invalidate();

            ReplayLog.Info(
                "TwilightReplay: injected top Replays button under '" + parent.name +
                "' using template '" + (template != null ? template.name : "fallback") +
                "' (layoutGroup=" + (parentLayout != null ? parentLayout.GetType().Name : "none") +
                ", anchoredPos=" + (rt != null ? rt.anchoredPosition.ToString() : "n/a") + ").");
        }

        private static void AvoidTopButtonOverlap(Transform parent, RectTransform myRt)
        {
            if (parent == null || myRt == null)
                return;

            float width = myRt.rect.width;
            if (width < 40f)
                width = Mathf.Max(180f, myRt.sizeDelta.x);
            float step = width + 14f;
            float dir = myRt.anchorMax.x > 0.5f ? -1f : 1f;

            for (int attempt = 0; attempt < 6; attempt++)
            {
                bool overlaps = false;
                for (int i = 0; i < parent.childCount; i++)
                {
                    Transform child = parent.GetChild(i);
                    if (child == null || child == myRt || !child.gameObject.activeSelf)
                        continue;
                    if (child.GetComponentInChildren<Button>(true) == null)
                        continue;

                    var otherRt = child as RectTransform;
                    if (otherRt == null)
                        continue;

                    float dx = Mathf.Abs(otherRt.anchoredPosition.x - myRt.anchoredPosition.x);
                    float dy = Mathf.Abs(otherRt.anchoredPosition.y - myRt.anchoredPosition.y);
                    if (dx < width * 0.85f && dy < 40f)
                    {
                        overlaps = true;
                        break;
                    }
                }

                if (!overlaps)
                    break;

                myRt.anchoredPosition += new Vector2(dir * step, 0f);
            }
        }

        private void EnsureOverlay(HookState st)
        {
            LevelSelectMenu2 lsm2 = st.Menu;
            Transform parent = (lsm2.levelInfoPanel != null && lsm2.levelInfoPanel)
                ? lsm2.levelInfoPanel.transform
                : lsm2.transform;

            Transform existing = FindChildRecursive(parent, OverlayPanelName);
            if (existing != null)
                Destroy(existing.gameObject);

            GameObject root = UiUtil.NewUiObject(OverlayPanelName, parent);
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.anchorMin = new Vector2(0.5f, 0.5f);
            rootRt.anchorMax = new Vector2(0.5f, 0.5f);
            rootRt.pivot = new Vector2(0.5f, 0f);
            var rootIgnore = root.AddComponent<LayoutElement>();
            rootIgnore.ignoreLayout = true;
            root.SetActive(false);

            var bg = root.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = new Color(0.04f, 0.06f, 0.09f, 0.78f);
            bg.raycastTarget = true;

            var vlg = root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(6, 6, 6, 6);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            // Header bar
            GameObject header = UiUtil.NewUiObject("Header", root.transform);
            var headerLe = header.AddComponent<LayoutElement>();
            headerLe.minHeight = 28f;
            headerLe.preferredHeight = 28f;
            var hlg = header.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            TextMeshProUGUI title = UiUtil.CreateLabel(
                "Title",
                header.transform,
                LocalizationService.Instance.Get("OVERLAY_TITLE"),
                18f,
                new Color(0.95f, 0.97f, 1f, 1f),
                TextAlignmentOptions.Left,
                true);
            var titleLe = title.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;

            TextMeshProUGUI toggleLbl;
            Button toggleBtn = UiUtil.CreateStyledButton(
                "ToggleBtn",
                header.transform,
                LocalizationService.Instance.Get("OVERLAY_COLLAPSE"),
                14f,
                new Color(0.18f, 0.24f, 0.34f, 0.90f),
                new Color(0.90f, 0.94f, 1f, 1f),
                out toggleLbl);
            var toggleLe = toggleBtn.gameObject.AddComponent<LayoutElement>();
            toggleLe.preferredWidth = 86f;
            toggleBtn.onClick.AddListener(() =>
            {
                st.Expanded = !st.Expanded;
                st.Dirty = true;
            });

            // Scrollable replay rows container
            RectTransform content;
            ScrollRect scroll = UiUtil.CreateVerticalScrollView(
                "ReplayScroll",
                root.transform,
                new Color(0f, 0f, 0f, 0.22f),
                3f,
                new RectOffset(3, 3, 3, 3),
                out content);
            var scrollLe = scroll.gameObject.AddComponent<LayoutElement>();
            scrollLe.flexibleHeight = 1f;
            scrollLe.minHeight = 40f;

            TextMeshProUGUI emptyLabel = UiUtil.CreateLabel(
                "EmptyLabel",
                content,
                LocalizationService.Instance.Get("OVERLAY_EMPTY"),
                15f,
                new Color(0.75f, 0.80f, 0.88f, 0.90f),
                TextAlignmentOptions.Center);
            var emptyLe = emptyLabel.gameObject.AddComponent<LayoutElement>();
            emptyLe.preferredHeight = 36f;

            st.OverlayRoot = root;
            st.OverlayRt = rootRt;
            st.OverlayTitle = title;
            st.ToggleButton = toggleBtn;
            st.ToggleButtonLabel = toggleLbl;
            st.ScrollGo = scroll.gameObject;
            st.ListContent = content;
            st.EmptyLabel = emptyLabel;
        }

        private void UpdateHook(HookState st)
        {
            LevelSelectMenu2 lsm2 = st.Menu;
            bool isMp = IsMultiplayerMode(lsm2);

            if (st.TopButtonGo != null && st.TopButtonGo)
            {
                bool shouldBeActive = !isMp;
                if (st.TopButtonGo.activeSelf != shouldBeActive)
                    st.TopButtonGo.SetActive(shouldBeActive);

                if (shouldBeActive && lsm2.gameObject.activeInHierarchy)
                {
                    Transform parent = st.TopButtonGo.transform.parent;
                    if (parent != null && parent.GetComponent<LayoutGroup>() == null)
                    {
                        var rt = st.TopButtonGo.GetComponent<RectTransform>();
                        if (rt != null)
                            AvoidTopButtonOverlap(parent, rt);
                    }
                }
            }

            if (st.OverlayRoot == null || !st.OverlayRoot)
                return;

            if (isMp || !lsm2.gameObject.activeInHierarchy)
            {
                if (st.OverlayRoot.activeSelf)
                    st.OverlayRoot.SetActive(false);
                return;
            }

            // Pick active preview region: levelImage or LevelDescriptionPanel.
            GameObject target = GetActivePreviewTarget(lsm2);
            WorkshopLevelMetadata bound = ReadBoundLevel(lsm2);
            if (target == null || bound == null)
            {
                if (st.OverlayRoot.activeSelf)
                    st.OverlayRoot.SetActive(false);
                return;
            }

            string levelKey = UiUtil.ResolveLevelKey(bound);
            if (!string.Equals(levelKey, st.LastLevelKey, StringComparison.OrdinalIgnoreCase))
            {
                st.LastLevelKey = levelKey;
                st.Dirty = true;
            }

            if (!st.OverlayRoot.activeSelf)
            {
                st.OverlayRoot.SetActive(true);
                UiUtil.EnsureGraphicRaycaster(lsm2.transform);
            }

            PositionOverlayOverTarget(st, target);

            if (st.Dirty)
            {
                st.Dirty = false;
                RebuildOverlayList(st, levelKey);
            }
        }

        private void PositionOverlayOverTarget(HookState st, GameObject target)
        {
            var targetRt = target.GetComponent<RectTransform>();
            var parentRt = st.OverlayRt.parent as RectTransform;
            if (targetRt == null || parentRt == null)
                return;

            targetRt.GetWorldCorners(_targetCorners);
            Vector3 bl = parentRt.InverseTransformPoint(_targetCorners[0]);
            Vector3 tr = parentRt.InverseTransformPoint(_targetCorners[2]);

            float width = Mathf.Max(180f, tr.x - bl.x - 12f);
            float fullHeight = Mathf.Max(80f, tr.y - bl.y - 12f);
            float height = st.Expanded ? Mathf.Clamp(fullHeight * 0.48f, 110f, 260f) : 40f;

            st.OverlayRt.localPosition = new Vector3((bl.x + tr.x) * 0.5f, bl.y + 6f, 0f);
            st.OverlayRt.sizeDelta = new Vector2(width, height);
            st.OverlayRoot.transform.SetAsLastSibling();
        }

        private void RebuildOverlayList(HookState st, string levelKey)
        {
            LocalizationService loc = LocalizationService.Instance;
            List<ReplayProjectedItem> items = ReplayLibrary.Instance.GetSingleLevelItems(
                levelKey, "All", ReplaySortMode.FastestTime);

            st.OverlayTitle.text = loc.Format("OVERLAY_TITLE_COUNT", items.Count);
            UiUtil.EnsureFontForText(st.OverlayTitle);

            st.ToggleButtonLabel.text = st.Expanded
                ? loc.Get("OVERLAY_COLLAPSE")
                : loc.Format("OVERLAY_EXPAND", items.Count);
            UiUtil.EnsureFontForText(st.ToggleButtonLabel);

            st.ScrollGo.SetActive(st.Expanded);
            if (!st.Expanded)
                return;

            // Clear old dynamic row objects (keep EmptyLabel).
            for (int i = st.ListContent.childCount - 1; i >= 0; i--)
            {
                Transform child = st.ListContent.GetChild(i);
                if (child != null && child.gameObject != st.EmptyLabel.gameObject)
                    Destroy(child.gameObject);
            }

            if (items.Count == 0)
            {
                st.EmptyLabel.gameObject.SetActive(true);
                st.EmptyLabel.text = loc.Get("OVERLAY_EMPTY");
                UiUtil.EnsureFontForText(st.EmptyLabel);
                return;
            }

            st.EmptyLabel.gameObject.SetActive(false);
            for (int i = 0; i < items.Count; i++)
            {
                ReplayProjectedItem item = items[i];
                AddOverlayRow(st.ListContent, item, loc);
            }
        }

        private static void AddOverlayRow(RectTransform content, ReplayProjectedItem item, LocalizationService loc)
        {
            var badges = "";
            if (item.IsPbBadge)
                badges += " [" + loc.Get("HUD_PB_BADGE") + "]";
            if (!item.IsValid)
                badges += " [" + loc.Get("HUD_INVALID_BADGE") + "]";

            string timeStr = TwrFormat.FormatDurationMs(item.DisplayDurationMs);
            string runner = !string.IsNullOrEmpty(item.PlayerName) ? item.PlayerName : "Player";
            string tag = !string.IsNullOrEmpty(item.CategoryKey) ? item.CategoryKey : "Any";

            Color bg = item.IsValid
                ? new Color(0.14f, 0.20f, 0.28f, 0.88f)
                : new Color(0.30f, 0.12f, 0.14f, 0.88f);

            TextMeshProUGUI lbl;
            Button btn = UiUtil.CreateStyledButton(
                "ReplayRow",
                content,
                "",
                15f,
                bg,
                Color.white,
                out lbl,
                TextAlignmentOptions.Left);
            lbl.gameObject.SetActive(false);

            var le = btn.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 32f;
            le.preferredHeight = 32f;

            var rowLayout = btn.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(8, 8, 2, 2);
            rowLayout.spacing = 6f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            TextMeshProUGUI runnerText = UiUtil.CreateLabel("Runner", btn.transform, runner, 15f, Color.white, TextAlignmentOptions.Left, true);
            runnerText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI tagText = UiUtil.CreateLabel("Tag", btn.transform, tag + badges, 13f,
                item.IsValid ? new Color(0.76f, 0.86f, 1f, 1f) : new Color(1f, 0.56f, 0.56f, 1f),
                TextAlignmentOptions.Right);
            tagText.gameObject.AddComponent<LayoutElement>().preferredWidth = 110f;

            TextMeshProUGUI timeText = UiUtil.CreateLabel("Time", btn.transform, timeStr, 15f,
                new Color(1f, 0.90f, 0.55f, 1f),
                TextAlignmentOptions.Right, true);
            timeText.gameObject.AddComponent<LayoutElement>().preferredWidth = 92f;

            ReplayProjectedItem captured = item;
            btn.onClick.AddListener(() =>
            {
                if (ReplayPlaybackManager.Instance == null)
                    return;
                string err;
                if (!ReplayPlaybackManager.Instance.StartSingleLevel(captured.Source, captured.SegmentIndex, out err))
                    ReplayLog.Warn("TwilightReplay: failed to launch overlay replay: " + err);
            });
        }

        private static void OpenReplaysMenu(LevelSelectMenu2 lsm2)
        {
            if (lsm2 == null || MenuSystem.instance == null)
                return;
            if (MenuSystem.instance.GetComponentInChildren<ReplaysMenu>(true) != null)
                lsm2.TransitionForward<ReplaysMenu>();
            else
                ReplayLog.Warn("TwilightReplay: ReplaysMenu missing from MenuSystem.");
        }

        private static GameObject GetActivePreviewTarget(LevelSelectMenu2 lsm2)
        {
            if (lsm2.LevelDescriptionPanel != null && lsm2.LevelDescriptionPanel.activeInHierarchy)
                return lsm2.LevelDescriptionPanel;
            if (lsm2.levelImage != null && lsm2.levelImage.activeInHierarchy)
                return lsm2.levelImage;
            return null;
        }

        private static bool IsMultiplayerMode(LevelSelectMenu2 lsm2)
        {
            if (NetGame.isNetStarted)
                return true;
            LevelSelectMenuMode mode = LevelSelectMenu2.displayMode;
            if (mode == LevelSelectMenuMode.BuiltInLobbies || mode == LevelSelectMenuMode.WorkshopLobbies)
                return true;
            if (lsm2 != null && IsMultiplayerField != null)
            {
                try
                {
                    object val = IsMultiplayerField.GetValue(lsm2);
                    if (val is bool && (bool)val)
                        return true;
                }
                catch
                {
                    // Ignore reflection read failure.
                }
            }
            return false;
        }

        private static WorkshopLevelMetadata ReadBoundLevel(LevelSelectMenu2 lsm2)
        {
            if (lsm2 == null || BoundLevelField == null)
                return null;
            try
            {
                return BoundLevelField.GetValue(lsm2) as WorkshopLevelMetadata;
            }
            catch
            {
                return null;
            }
        }

        private static Transform FindChildRecursive(Transform root, string name)
        {
            if (root == null)
                return null;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child.name == name)
                    return child;
                Transform nested = FindChildRecursive(child, name);
                if (nested != null)
                    return nested;
            }
            return null;
        }
    }
}
