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
        private const string FilterBarName = "TwilightReplayLevelFilterBar";
        private const float FilterBarMinVerticalMargin = 8f;
        private const float FilterBarMinHeight = 24f;
        private const float FilterBarMaxHeight = 46f;
        private const float FilterBarFallbackSlotHeight = 54f;
        private const float FilterBarPreferredWidth = 363f;
        private const float OverlayMinHeight = 80f;
        private const float OverlayFallbackBottomClearance = 72f;
        private const int OverlayVisibleRowCount = 8;
        private const float OverlayListPadding = 8f;
        private const float OverlayListSpacing = 6f;
        private const float OverlayMinRowHeight = 36f;
        private const float OverlayMaxRowHeight = 60f;
        internal const float DefaultRowHeight = 52f;
        private const float RevealItemDuration = 0.24f;
        private const float RevealStaggerDelay = 0.032f;
        private const int RevealMaxStaggerSteps = 10;
        private const float MenuOpenRevealDelay = 0.10f;

        /// <summary>
        /// Most recently computed replay row height from <see cref="LevelSelectMenu2"/>'s
        /// preview overlay, shared with <see cref="ReplaysMenu"/> so both replay lists
        /// maintain consistent item height.
        /// </summary>
        internal static float CurrentRowHeight { get; private set; } = DefaultRowHeight;

        private static readonly FieldInfo BoundLevelField =
            typeof(LevelSelectMenu2).GetField("boundLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo IsMultiplayerField =
            typeof(LevelSelectMenu2).GetField("isMultiplayer", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ListViewButtonsField =
            typeof(ListView).GetField("buttons", BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class OverlayRowView
        {
            public Button Button;
            public TextMeshProUGUI RankText;
            public TextMeshProUGUI RunnerText;
            public TextMeshProUGUI TimeText;
            public TextMeshProUGUI TagText;
            public ReplayProjectedItem CurrentItem;
        }

        private sealed class HookState
        {
            public LevelSelectMenu2 Menu;
            public GameObject TopButtonGo;
            public Button TopButton;
            public GameObject OverlayRoot;
            public RectTransform OverlayRt;
            public GameObject FilterBarRoot;
            public RectTransform FilterBarRt;
            public TextMeshProUGUI TagFilterLabel;
            public TextMeshProUGUI SortLabel;
            public VirtualListView VirtualList;
            public ListRevealAnimator RevealAnimator;
            public TextMeshProUGUI EmptyLabel;
            public List<ReplayProjectedItem> Items = new List<ReplayProjectedItem>();
            public int[] Ranks = new int[0];
            public bool HasAppliedOverlayRect;
            public Vector3 LastOverlayPos;
            public Vector2 LastOverlaySize;
            public bool HasAppliedFilterBarRect;
            public Vector3 LastFilterBarPos;
            public Vector2 LastFilterBarSize;
            public string LastLevelKey;
            public float RowHeight = DefaultRowHeight;
            public bool Dirty = true;
            public bool HasPendingReturnScroll;
            public string PendingReturnScrollLevelKey;
            public float PendingReturnScrollY;
        }

        private static LevelSelectMenuHook _instance;

        private readonly Dictionary<int, HookState> _hooks = new Dictionary<int, HookState>();
        private readonly List<int> _staleIds = new List<int>();
        private readonly Vector3[] _targetCorners = new Vector3[4];
        private readonly Vector3[] _legendCorners = new Vector3[4];
        private readonly Vector3[] _auxCorners = new Vector3[4];

        private bool _replaysMenuInjected;
        private float _nextScanTime;
        private bool _subscribed;

        private void OnEnable()
        {
            _instance = this;
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            if (_instance == this)
                _instance = null;
        }

        private void Subscribe()
        {
            if (_subscribed)
                return;
            _subscribed = true;
            ReplayLibrary.Instance.LibraryChanged += MarkAllDirty;
            ReplayBrowseFilter.Changed += MarkAllDirty;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            ReplayLibrary.Instance.LibraryChanged -= MarkAllDirty;
            ReplayBrowseFilter.Changed -= MarkAllDirty;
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

            Transform existingFilterBar = FindChildRecursive(parent, FilterBarName);
            if (existingFilterBar != null)
                Destroy(existingFilterBar.gameObject);

            GameObject root = UiUtil.NewUiObject(OverlayPanelName, parent);
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.anchorMin = new Vector2(0.5f, 0.5f);
            rootRt.anchorMax = new Vector2(0.5f, 0.5f);
            rootRt.pivot = new Vector2(0.5f, 1f);
            var rootIgnore = root.AddComponent<LayoutElement>();
            rootIgnore.ignoreLayout = true;
            root.SetActive(false);

            // Scrollable virtualized replay rows container matching ReplaysMenu styling
            RectTransform content;
            ScrollRect scroll = UiUtil.CreateVirtualScrollView(
                "ReplayScroll",
                root.transform,
                new Color(0f, 0f, 0f, 0.40f),
                out content,
                true,
                true);
            scroll.scrollSensitivity = 80f;
            UiUtil.Stretch(scroll.GetComponent<RectTransform>());

            VirtualListView virtualList = scroll.gameObject.AddComponent<VirtualListView>();
            ListRevealAnimator revealAnimator = scroll.gameObject.AddComponent<ListRevealAnimator>();
            virtualList.Initialize(
                scroll,
                content,
                st.RowHeight,
                OverlayListSpacing,
                OverlayListPadding,
                OverlayListPadding,
                OverlayListPadding,
                OverlayListPadding,
                (slotParent, poolIdx) => CreateOverlayRowSlot(slotParent, poolIdx),
                (slot, dataIdx) => BindOverlayRow(st, slot, dataIdx),
                2,
                OverlayVisibleRowCount + 2);

            TextMeshProUGUI emptyLabel = UiUtil.CreateLabel(
                "EmptyLabel",
                scroll.viewport,
                LocalizationService.Instance.Get("OVERLAY_EMPTY"),
                24f,
                new Color(1f, 1f, 1f, 0.72f),
                TextAlignmentOptions.Center);
            RectTransform emptyRt = emptyLabel.rectTransform;
            emptyRt.anchorMin = new Vector2(0f, 1f);
            emptyRt.anchorMax = new Vector2(1f, 1f);
            emptyRt.pivot = new Vector2(0.5f, 1f);
            emptyRt.sizeDelta = new Vector2(-OverlayListPadding * 2f, st.RowHeight);
            emptyRt.anchoredPosition = new Vector2(0f, -OverlayListPadding);

            // Tag filter and Sort mode buttons anchored below the bottom-left of the preview image
            GameObject filterBar = UiUtil.NewUiObject(FilterBarName, parent);
            var filterBarRt = filterBar.GetComponent<RectTransform>();
            filterBarRt.anchorMin = new Vector2(0.5f, 0.5f);
            filterBarRt.anchorMax = new Vector2(0.5f, 0.5f);
            filterBarRt.pivot = new Vector2(0f, 1f);
            var filterBarIgnore = filterBar.AddComponent<LayoutElement>();
            filterBarIgnore.ignoreLayout = true;
            filterBar.SetActive(false);

            var filterHlg = filterBar.AddComponent<HorizontalLayoutGroup>();
            filterHlg.spacing = 8f;
            filterHlg.childAlignment = TextAnchor.MiddleLeft;
            filterHlg.childForceExpandWidth = false;
            filterHlg.childForceExpandHeight = true;

            TextMeshProUGUI tagLabel;
            Button tagBtn = UiUtil.CreateNativeButton(
                "TagFilterBtn",
                filterBar.transform,
                ReplayBrowseFilter.FormatTagLabel(),
                19f,
                out tagLabel,
                TextAlignmentOptions.Left,
                true);
            tagLabel.enableWordWrapping = false;
            tagBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 185f;
            tagBtn.onClick.AddListener(ReplayBrowseFilter.CycleTagFilter);

            TextMeshProUGUI sortLabel;
            Button sortBtn = UiUtil.CreateNativeButton(
                "SortBtn",
                filterBar.transform,
                ReplayBrowseFilter.FormatSortLabel(),
                19f,
                out sortLabel,
                TextAlignmentOptions.Left,
                true);
            sortLabel.enableWordWrapping = false;
            sortBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 170f;
            sortBtn.onClick.AddListener(ReplayBrowseFilter.ToggleSortMode);

            st.OverlayRoot = root;
            st.OverlayRt = rootRt;
            st.FilterBarRoot = filterBar;
            st.FilterBarRt = filterBarRt;
            st.TagFilterLabel = tagLabel;
            st.SortLabel = sortLabel;
            st.VirtualList = virtualList;
            st.RevealAnimator = revealAnimator;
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
                SetOverlayActive(st, false);
                return;
            }

            // Pick active preview region: levelImage or LevelDescriptionPanel.
            GameObject target = GetActivePreviewTarget(lsm2);
            WorkshopLevelMetadata bound = ReadBoundLevel(lsm2);
            if (target == null || bound == null)
            {
                SetOverlayActive(st, false);
                return;
            }

            bool becameVisible = !st.OverlayRoot.activeSelf;
            string levelKey = UiUtil.ResolveLevelKey(bound);
            if (!string.Equals(levelKey, st.LastLevelKey, StringComparison.OrdinalIgnoreCase))
            {
                st.LastLevelKey = levelKey;
                st.Dirty = true;
            }

            if (becameVisible || (st.FilterBarRoot != null && !st.FilterBarRoot.activeSelf))
            {
                SetOverlayActive(st, true);
                UiUtil.EnsureGraphicRaycaster(lsm2.transform);
                if (becameVisible)
                    st.Dirty = true;
            }

            ReplayBrowseFilter.PollSelectedTags();
            PositionOverlayOverTarget(st, target);

            if (st.Dirty)
            {
                st.Dirty = false;
                CanvasGroup menuGroup = lsm2.GetComponent<CanvasGroup>();
                float initialDelay = (menuGroup != null && menuGroup.alpha < 0.85f)
                    ? MenuOpenRevealDelay
                    : 0f;
                RebuildOverlayList(st, levelKey, initialDelay);
            }
        }

        private static void SetOverlayActive(HookState st, bool active)
        {
            if (st.OverlayRoot != null && st.OverlayRoot && st.OverlayRoot.activeSelf != active)
                st.OverlayRoot.SetActive(active);
            if (st.FilterBarRoot != null && st.FilterBarRoot && st.FilterBarRoot.activeSelf != active)
                st.FilterBarRoot.SetActive(active);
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

            float width = Mathf.Max(180f, tr.x - bl.x);
            float fullHeight = Mathf.Max(OverlayMinHeight, tr.y - bl.y);
            float height = ResolveOverlayMaxHeight(st, target, targetRt, parentRt, bl.y, tr.y, fullHeight);

            Vector3 nextPos = new Vector3((bl.x + tr.x) * 0.5f, tr.y, 0f);
            Vector2 nextSize = new Vector2(width, height);
            if (!st.HasAppliedOverlayRect ||
                (nextPos - st.LastOverlayPos).sqrMagnitude > 0.0025f ||
                (nextSize - st.LastOverlaySize).sqrMagnitude > 0.0025f)
            {
                st.OverlayRt.localPosition = nextPos;
                st.OverlayRt.sizeDelta = nextSize;
                st.LastOverlayPos = nextPos;
                st.LastOverlaySize = nextSize;
                st.HasAppliedOverlayRect = true;

                float rowHeight = ComputeOverlayRowHeight(height);
                if (Mathf.Abs(rowHeight - st.RowHeight) > 0.5f)
                {
                    st.RowHeight = rowHeight;
                    CurrentRowHeight = rowHeight;
                    if (st.VirtualList != null)
                    {
                        st.VirtualList.ConfigureMetrics(
                            rowHeight,
                            OverlayListSpacing,
                            OverlayListPadding,
                            OverlayListPadding,
                            OverlayListPadding,
                            OverlayListPadding);
                    }
                    if (st.EmptyLabel != null && st.EmptyLabel)
                    {
                        RectTransform emptyRt = st.EmptyLabel.rectTransform;
                        Vector2 emptySize = emptyRt.sizeDelta;
                        emptySize.y = rowHeight;
                        emptyRt.sizeDelta = emptySize;
                    }
                }
            }

            Transform filterBarTransform = null;
            if (st.FilterBarRt != null && st.FilterBarRoot != null && st.FilterBarRoot)
            {
                filterBarTransform = st.FilterBarRoot.transform;
                float availableSlot = ResolveFilterBarSlotHeight(parentRt, bl.y);
                float barHeight = Mathf.Clamp(
                    availableSlot - FilterBarMinVerticalMargin * 2f,
                    FilterBarMinHeight,
                    FilterBarMaxHeight);
                float topGap = Mathf.Max(0f, (availableSlot - barHeight) * 0.5f);
                float barWidth = Mathf.Min(FilterBarPreferredWidth, width);
                Vector3 nextBarPos = new Vector3(bl.x, bl.y - topGap, 0f);
                Vector2 nextBarSize = new Vector2(barWidth, barHeight);
                if (!st.HasAppliedFilterBarRect ||
                    (nextBarPos - st.LastFilterBarPos).sqrMagnitude > 0.0025f ||
                    (nextBarSize - st.LastFilterBarSize).sqrMagnitude > 0.0025f)
                {
                    st.FilterBarRt.localPosition = nextBarPos;
                    st.FilterBarRt.sizeDelta = nextBarSize;
                    st.LastFilterBarPos = nextBarPos;
                    st.LastFilterBarSize = nextBarSize;
                    st.HasAppliedFilterBarRect = true;
                }
            }

            EnsureSiblingOrder(st.OverlayRoot.transform, filterBarTransform);
        }

        private static void EnsureSiblingOrder(Transform overlayTransform, Transform filterBarTransform)
        {
            if (overlayTransform == null)
                return;

            Transform p = overlayTransform.parent;
            if (p == null)
                return;

            int count = p.childCount;
            if (filterBarTransform != null && filterBarTransform.parent == p && count >= 2)
            {
                if (overlayTransform.GetSiblingIndex() != count - 2 ||
                    filterBarTransform.GetSiblingIndex() != count - 1)
                {
                    overlayTransform.SetAsLastSibling();
                    filterBarTransform.SetAsLastSibling();
                }
                return;
            }

            if (overlayTransform.GetSiblingIndex() != count - 1)
                overlayTransform.SetAsLastSibling();
        }

        private static float ComputeOverlayRowHeight(float overlayHeight)
        {
            float verticalChrome = OverlayListPadding * 2f + (OverlayVisibleRowCount - 1) * OverlayListSpacing;
            float computed = Mathf.Floor((overlayHeight - verticalChrome) / OverlayVisibleRowCount);
            return Mathf.Clamp(computed, OverlayMinRowHeight, OverlayMaxRowHeight);
        }

        private float ResolveOverlayMaxHeight(
            HookState st,
            GameObject target,
            RectTransform targetRt,
            RectTransform parentRt,
            float previewBottomY,
            float previewTopY,
            float fullHeight)
        {
            LevelSelectMenu2 lsm2 = st.Menu;
            float bottomLimitY = previewBottomY;
            bool foundBottomObstacle = false;

            if (lsm2 != null && target == lsm2.levelImage)
            {
                float nameBottomY = previewBottomY;
                bool hasNameBounds = false;

                if (lsm2.levelName != null && lsm2.levelName.gameObject.activeInHierarchy)
                {
                    RectTransform nameRt = lsm2.levelName.rectTransform;
                    if (nameRt != null)
                    {
                        float labelBottomY;
                        float labelTopY;
                        GetVerticalBounds(nameRt, parentRt, out labelBottomY, out labelTopY);
                        if (labelTopY > previewBottomY && labelTopY < previewTopY - 40f)
                        {
                            nameBottomY = labelBottomY;
                            hasNameBounds = true;
                            bottomLimitY = labelTopY;
                            foundBottomObstacle = true;
                        }

                        // Include the title bar container if levelName sits inside a bottom strip under levelImage.
                        var nameParentRt = nameRt.parent as RectTransform;
                        if (nameParentRt != null &&
                            nameParentRt != targetRt &&
                            nameParentRt != parentRt &&
                            nameParentRt.IsChildOf(target.transform))
                        {
                            float pBottomY;
                            float pTopY;
                            GetVerticalBounds(nameParentRt, parentRt, out pBottomY, out pTopY);
                            float pHeight = pTopY - pBottomY;
                            if (pHeight > 0f &&
                                pHeight < fullHeight * 0.45f &&
                                pTopY > previewBottomY &&
                                pTopY < previewTopY - 40f &&
                                (!foundBottomObstacle || pTopY > bottomLimitY))
                            {
                                bottomLimitY = pTopY;
                                foundBottomObstacle = true;
                            }
                        }
                    }
                }

                // Also detect a bottom title-bar Graphic that is a sibling of levelName under levelImage.
                Transform thumbTransform = lsm2.levelThumbnail != null ? lsm2.levelThumbnail.transform : null;
                for (int i = 0; i < target.transform.childCount; i++)
                {
                    Transform child = target.transform.GetChild(i);
                    if (child == null || !child.gameObject.activeInHierarchy)
                        continue;
                    if (child.gameObject == st.OverlayRoot || child.gameObject == st.FilterBarRoot)
                        continue;
                    if (thumbTransform != null && child == thumbTransform)
                        continue;
                    if (child.GetComponent<Graphic>() == null)
                        continue;

                    var childRt = child as RectTransform;
                    if (childRt == null)
                        continue;

                    float cBottomY;
                    float cTopY;
                    GetVerticalBounds(childRt, parentRt, out cBottomY, out cTopY);
                    float cHeight = cTopY - cBottomY;
                    if (cHeight > 0f &&
                        cHeight < fullHeight * 0.35f &&
                        cBottomY <= previewBottomY + 12f &&
                        cTopY > previewBottomY &&
                        cTopY < previewTopY - 40f &&
                        (!hasNameBounds || cTopY >= nameBottomY) &&
                        (!foundBottomObstacle || cTopY > bottomLimitY))
                    {
                        bottomLimitY = cTopY;
                        foundBottomObstacle = true;
                    }
                }

                // Avoid overlapping levelSpecialDescription when it is displayed in the lower half.
                if (lsm2.levelSpecialDescription != null &&
                    lsm2.levelSpecialDescription.gameObject.activeInHierarchy &&
                    !string.IsNullOrEmpty(lsm2.levelSpecialDescription.text))
                {
                    RectTransform specRt = lsm2.levelSpecialDescription.rectTransform;
                    if (specRt != null)
                    {
                        float sBottomY;
                        float sTopY;
                        GetVerticalBounds(specRt, parentRt, out sBottomY, out sTopY);
                        if (sTopY > previewBottomY &&
                            sTopY < previewBottomY + fullHeight * 0.45f &&
                            sTopY < previewTopY - 40f &&
                            (!foundBottomObstacle || sTopY > bottomLimitY))
                        {
                            bottomLimitY = sTopY;
                            foundBottomObstacle = true;
                        }
                    }
                }
            }

            if (foundBottomObstacle)
                return Mathf.Max(OverlayMinHeight, previewTopY - bottomLimitY);

            return Mathf.Max(OverlayMinHeight, fullHeight - OverlayFallbackBottomClearance);
        }

        private void GetVerticalBounds(RectTransform rt, RectTransform parentRt, out float bottomY, out float topY)
        {
            rt.GetWorldCorners(_auxCorners);
            bottomY = parentRt.InverseTransformPoint(_auxCorners[0]).y;
            topY = parentRt.InverseTransformPoint(_auxCorners[1]).y;
        }

        private float ResolveFilterBarSlotHeight(RectTransform parentRt, float previewBottomY)
        {
            ButtonLegendBar legend = ButtonLegendBar.instance;
            if (legend == null || legend.LegendBar == null || !legend.LegendBar.activeInHierarchy)
                return FilterBarFallbackSlotHeight;

            float bestTopY;
            if (TryGetBottomBarTopY(legend.LegendBar.transform, parentRt, previewBottomY, out bestTopY))
            {
                float slot = previewBottomY - bestTopY;
                if (slot >= FilterBarMinHeight && slot <= 180f)
                    return slot;
            }

            return FilterBarFallbackSlotHeight;
        }

        private bool TryGetBottomBarTopY(Transform legendRoot, RectTransform parentRt, float previewBottomY, out float topY)
        {
            topY = 0f;
            bool found = false;

            var rootRt = legendRoot as RectTransform;
            if (rootRt != null)
            {
                rootRt.GetWorldCorners(_legendCorners);
                float candidateY = parentRt.InverseTransformPoint(_legendCorners[1]).y;
                if (candidateY < previewBottomY - 4f)
                {
                    topY = candidateY;
                    return true;
                }
            }

            // LegendBar may be a full-screen wrapper; inspect active visual children to find the bar itself.
            for (int i = 0; i < legendRoot.childCount; i++)
            {
                Transform child = legendRoot.GetChild(i);
                if (child == null || !child.gameObject.activeInHierarchy)
                    continue;
                if (child.GetComponent<Graphic>() == null)
                    continue;
                var childRt = child as RectTransform;
                if (childRt == null)
                    continue;

                childRt.GetWorldCorners(_legendCorners);
                float candidateY = parentRt.InverseTransformPoint(_legendCorners[1]).y;
                if (candidateY < previewBottomY - 4f && (!found || candidateY > topY))
                {
                    topY = candidateY;
                    found = true;
                }
            }

            return found;
        }

        private void RebuildOverlayList(HookState st, string levelKey, float initialRevealDelay)
        {
            LocalizationService loc = LocalizationService.Instance;
            RefreshFilterButtons(st);

            if (st.RevealAnimator != null)
                st.RevealAnimator.Clear();

            List<ReplayProjectedItem> items = ReplayLibrary.Instance.GetSingleLevelItems(
                levelKey, ReplayBrowseFilter.ResolveEffectiveTagFilter(), ReplayBrowseFilter.SortMode);
            st.Items = items;

            if (st.Ranks == null || st.Ranks.Length < items.Count)
                st.Ranks = new int[items.Count];
            int validRank = 0;
            for (int i = 0; i < items.Count; i++)
                st.Ranks[i] = items[i].IsValid ? ++validRank : 0;

            bool restoreScroll = false;
            float restoreScrollY = 0f;
            if (st.HasPendingReturnScroll)
            {
                if (string.Equals(st.PendingReturnScrollLevelKey, levelKey, StringComparison.OrdinalIgnoreCase))
                {
                    restoreScroll = true;
                    restoreScrollY = st.PendingReturnScrollY;
                }
                st.HasPendingReturnScroll = false;
                st.PendingReturnScrollLevelKey = null;
                st.PendingReturnScrollY = 0f;
            }

            if (items.Count == 0)
            {
                if (st.VirtualList != null)
                    st.VirtualList.SetItemCount(0, true);
                st.EmptyLabel.gameObject.SetActive(true);
                st.EmptyLabel.text = loc.Get("OVERLAY_EMPTY");
                UiUtil.EnsureFontForText(st.EmptyLabel);
                return;
            }

            st.EmptyLabel.gameObject.SetActive(false);
            if (st.VirtualList != null)
            {
                if (restoreScroll)
                {
                    st.VirtualList.SetItemCount(items.Count, false, true);
                    st.VirtualList.RestoreScrollY(restoreScrollY);
                }
                else
                {
                    st.VirtualList.SetItemCount(items.Count, true, true);
                }
            }

            if (st.RevealAnimator != null && st.VirtualList != null)
            {
                float slideOffset = Mathf.Clamp(st.RowHeight * 0.72f, 26f, 44f);
                st.VirtualList.PlayReveal(
                    st.RevealAnimator,
                    slideOffset,
                    RevealItemDuration,
                    RevealStaggerDelay,
                    RevealMaxStaggerSteps,
                    initialRevealDelay);
            }
        }

        private static void RefreshFilterButtons(HookState st)
        {
            if (st.TagFilterLabel != null && st.TagFilterLabel)
            {
                st.TagFilterLabel.text = ReplayBrowseFilter.FormatTagLabel();
                UiUtil.EnsureFontForText(st.TagFilterLabel);
            }

            if (st.SortLabel != null && st.SortLabel)
            {
                st.SortLabel.text = ReplayBrowseFilter.FormatSortLabel();
                UiUtil.EnsureFontForText(st.SortLabel);
            }
        }

        private static VirtualRowSlot CreateOverlayRowSlot(Transform parent, int poolIdx)
        {
            GameObject slotGo = UiUtil.NewUiObject("ReplayRowSlot_" + poolIdx, parent);
            RectTransform slotRt = slotGo.GetComponent<RectTransform>();

            Button btn = UiUtil.CreateStyledRowButton("ReplayRow", slotGo.transform, Color.white);
            RectTransform btnRt = btn.GetComponent<RectTransform>();
            UiUtil.Stretch(btnRt);

            var cg = btn.gameObject.AddComponent<CanvasGroup>();

            var rowLayout = btn.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(14, 14, 3, 3);
            rowLayout.spacing = 12f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            TextMeshProUGUI rankText = UiUtil.CreateLabel("Rank", btn.transform, "", 24f,
                Color.black, TextAlignmentOptions.Left, true);
            rankText.enableWordWrapping = false;
            rankText.gameObject.AddComponent<LayoutElement>().preferredWidth = 66f;

            TextMeshProUGUI runnerText = UiUtil.CreateLabel("Runner", btn.transform, "", 27f,
                Color.black, TextAlignmentOptions.Left, true);
            runnerText.enableWordWrapping = false;
            runnerText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI timeText = UiUtil.CreateLabel("Time", btn.transform, "", 27f,
                Color.black, TextAlignmentOptions.Right, true);
            timeText.enableWordWrapping = false;
            timeText.gameObject.AddComponent<LayoutElement>().preferredWidth = 156f;

            TextMeshProUGUI tagText = UiUtil.CreateLabel("Tag", btn.transform, "", 24f,
                Color.black, TextAlignmentOptions.Right, true);
            tagText.enableWordWrapping = false;
            tagText.gameObject.AddComponent<LayoutElement>().preferredWidth = 132f;

            var view = new OverlayRowView
            {
                Button = btn,
                RankText = rankText,
                RunnerText = runnerText,
                TimeText = timeText,
                TagText = tagText
            };

            btn.onClick.AddListener(() =>
            {
                ReplayProjectedItem captured = view.CurrentItem;
                if (captured == null || ReplayPlaybackManager.Instance == null)
                    return;
                string err;
                if (!ReplayPlaybackManager.Instance.StartSingleLevel(captured.Source, captured.SegmentIndex, out err))
                    ReplayLog.Warn("TwilightReplay: failed to launch overlay replay: " + err);
            });

            return new VirtualRowSlot
            {
                Root = slotGo,
                SlotRt = slotRt,
                VisualRt = btnRt,
                VisualCg = cg,
                View = view
            };
        }

        private static void BindOverlayRow(HookState st, VirtualRowSlot slot, int dataIndex)
        {
            if (slot == null)
                return;
            var view = slot.View as OverlayRowView;
            if (view == null)
                return;
            if (st.Items == null || dataIndex < 0 || dataIndex >= st.Items.Count)
            {
                view.CurrentItem = null;
                return;
            }

            ReplayProjectedItem item = st.Items[dataIndex];
            view.CurrentItem = item;

            int rank = (st.Ranks != null && dataIndex < st.Ranks.Length) ? st.Ranks[dataIndex] : 0;
            view.RankText.text = rank > 0 ? "#" + rank : "";

            string runner = !string.IsNullOrEmpty(item.PlayerName) ? item.PlayerName : "Player";
            if (!string.Equals(view.RunnerText.text, runner, StringComparison.Ordinal))
            {
                view.RunnerText.text = runner;
                UiUtil.EnsureFontForText(view.RunnerText);
            }

            view.TimeText.text = TwrFormat.FormatDurationMs(item.DisplayDurationMs);

            string tag = UiUtil.FormatCategoryTagsShort(item.CategoryKey);
            if (!string.Equals(view.TagText.text, tag, StringComparison.Ordinal))
            {
                view.TagText.text = tag;
                UiUtil.EnsureFontForText(view.TagText);
            }

            Color bg = item.IsValid
                ? new Color(1f, 1f, 1f, 0.22f)
                : new Color(0.95f, 0.68f, 0.68f, 0.28f);

            Button btn = view.Button;
            ColorBlock colors = btn.colors;
            colors.normalColor = bg;
            colors.highlightedColor = new Color(bg.r, bg.g, bg.b, 1f);
            colors.pressedColor = new Color(bg.r, bg.g, bg.b, Mathf.Lerp(bg.a, 1f, 0.5f));
            colors.disabledColor = new Color(bg.r, bg.g, bg.b, bg.a * 0.4f);
            colors.fadeDuration = 0.14f;
            btn.colors = colors;
            if (btn.targetGraphic != null && btn.targetGraphic.isActiveAndEnabled)
                btn.targetGraphic.CrossFadeColor(bg, 0f, true, true);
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

        internal static bool IsMenuMultiplayer(LevelSelectMenu2 lsm2)
        {
            return IsMultiplayerMode(lsm2);
        }

        internal static bool TryCaptureLevelSelectState(
            LevelSelectMenu2 lsm2,
            out LevelSelectMenuMode displayMode,
            out bool hasBoundLevel,
            out string folder,
            out string levelKey,
            out ulong workshopId,
            out WorkshopItemSource levelType,
            out float overlayScrollY)
        {
            displayMode = LevelSelectMenu2.displayMode;
            hasBoundLevel = false;
            folder = null;
            levelKey = null;
            workshopId = 0UL;
            levelType = WorkshopItemSource.BuiltIn;
            overlayScrollY = 0f;

            if (lsm2 == null || !lsm2)
                return false;

            WorkshopLevelMetadata bound = ReadBoundLevel(lsm2);
            if (bound != null)
            {
                hasBoundLevel = true;
                folder = bound.folder;
                levelKey = UiUtil.ResolveLevelKey(bound);
                workshopId = bound.workshopId;
                levelType = bound.levelType;
            }

            if (_instance != null)
            {
                HookState st;
                if (_instance._hooks.TryGetValue(lsm2.GetInstanceID(), out st) && st != null && st.VirtualList != null)
                    overlayScrollY = st.VirtualList.CurrentScrollY;
            }

            return true;
        }

        internal static void ArmOverlayReturnScroll(LevelSelectMenu2 lsm2, string levelKey, float scrollY)
        {
            if (_instance == null || lsm2 == null || !lsm2 || string.IsNullOrEmpty(levelKey))
                return;

            HookState st;
            if (_instance._hooks.TryGetValue(lsm2.GetInstanceID(), out st) && st != null)
            {
                st.HasPendingReturnScroll = true;
                st.PendingReturnScrollLevelKey = levelKey;
                st.PendingReturnScrollY = Mathf.Max(0f, scrollY);
            }
        }

        /// <summary>
        /// Restores the previously selected level card inside <see cref="LevelSelectMenu2"/>
        /// after <c>OnGotFocus()</c> / <c>Rebind()</c> populates its carousel list.
        /// </summary>
        internal static bool RestoreLevelSelection(
            LevelSelectMenu2 lsm2,
            string folder,
            string levelKey,
            ulong workshopId,
            WorkshopItemSource levelType)
        {
            if (lsm2 == null || !lsm2 || lsm2.list == null || lsm2.list.itemContainer == null)
                return false;

            var items = CollectLiveMenuItems(lsm2.list);
            if (items.Count == 0)
                return false;

            WorkshopMenuItem best = null;
            int bestPriority = int.MaxValue;
            bool bestInterior = false;
            float bestMidDist = float.MaxValue;
            float mid = (items.Count - 1) * 0.5f;

            for (int i = 0; i < items.Count; i++)
            {
                WorkshopMenuItem candidate = items[i];
                int priority = MatchLevelPriority(candidate.level, folder, levelKey, workshopId, levelType);
                if (priority == int.MaxValue)
                    continue;

                bool interior = !lsm2.list.isCarousel || (candidate.index > 0 && candidate.index < items.Count - 1);
                float midDist = Mathf.Abs(candidate.index - mid);

                bool better = false;
                if (priority < bestPriority)
                {
                    better = true;
                }
                else if (priority == bestPriority)
                {
                    if (interior && !bestInterior)
                        better = true;
                    else if (interior == bestInterior && midDist < bestMidDist)
                        better = true;
                }

                if (better)
                {
                    best = candidate;
                    bestPriority = priority;
                    bestInterior = interior;
                    bestMidDist = midDist;
                }
            }

            if (best == null)
                return false;

            lsm2.list.FocusItem(best);
            if (lsm2.list.onSelect != null)
                lsm2.list.onSelect(best);
            else
                lsm2.BindLevel(best.level);

            return true;
        }

        private static List<WorkshopMenuItem> CollectLiveMenuItems(ListView listView)
        {
            var items = new List<WorkshopMenuItem>();
            if (listView == null)
                return items;

            if (ListViewButtonsField != null)
            {
                try
                {
                    var buttons = ListViewButtonsField.GetValue(listView) as List<Button>;
                    if (buttons != null && buttons.Count > 0)
                    {
                        for (int i = 0; i < buttons.Count; i++)
                        {
                            Button btn = buttons[i];
                            if (btn == null || !btn)
                                continue;
                            WorkshopMenuItem item = btn.GetComponent<WorkshopMenuItem>();
                            if (item != null && item.level != null)
                                items.Add(item);
                        }
                        if (items.Count > 0)
                            return items;
                    }
                }
                catch
                {
                    // Fall back to enumerating active children under itemContainer.
                }
            }

            if (listView.itemContainer != null)
            {
                Transform container = listView.itemContainer.transform;
                for (int i = 0; i < container.childCount; i++)
                {
                    Transform child = container.GetChild(i);
                    if (child == null || !child.gameObject.activeSelf)
                        continue;
                    WorkshopMenuItem item = child.GetComponent<WorkshopMenuItem>();
                    if (item != null && item.level != null)
                        items.Add(item);
                }
            }

            return items;
        }

        private static int MatchLevelPriority(
            WorkshopLevelMetadata meta,
            string folder,
            string levelKey,
            ulong workshopId,
            WorkshopItemSource levelType)
        {
            if (meta == null)
                return int.MaxValue;

            if (!string.IsNullOrEmpty(folder) &&
                string.Equals(meta.folder, folder, StringComparison.OrdinalIgnoreCase))
                return 0;

            if (!string.IsNullOrEmpty(levelKey) &&
                string.Equals(UiUtil.ResolveLevelKey(meta), levelKey, StringComparison.OrdinalIgnoreCase))
                return 1;

            if (meta.levelType == levelType &&
                meta.workshopId == workshopId &&
                (levelType == WorkshopItemSource.BuiltIn ||
                 levelType == WorkshopItemSource.EditorPick ||
                 workshopId != 0UL))
                return 2;

            return int.MaxValue;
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
