using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TwilightReplay
{
    /// <summary>
    /// Native HFF <see cref="MenuTransition"/> page providing categorized multi-level
    /// and single-level replay browsing, filtering, sorting, playback launch,
    /// standalone IL export, and confirmed deletion (R7.3).
    /// </summary>
    public sealed class ReplaysMenu : MenuTransition
    {
        private static readonly ReplayBrowseCategory[] MultiLevelCategories =
        {
            ReplayBrowseCategory.AnyPercent,
            ReplayBrowseCategory.SteamPercent,
            ReplayBrowseCategory.DarkPercent,
            ReplayBrowseCategory.AztecPercent,
            ReplayBrowseCategory.Misc,
            ReplayBrowseCategory.Invalid
        };

        private const float RowSpacing = 6f;
        private const float ListVerticalPadding = 8f;
        private const float SidebarRowHeight = 32f;
        private const float SidebarRowSpacing = 4f;
        private const float RevealSlideOffsetX = 28f;
        private const float RevealItemDuration = 0.24f;
        private const float RevealStaggerDelay = 0.032f;
        private const int RevealMaxStaggerSteps = 18;
        private const float MenuOpenRevealDelay = 0.10f;
        private const float NavRepeatInitialDelay = 0.35f;
        private const float NavRepeatInterval = 0.07f;
        private const float FocusBarWidth = 4f;

        private enum FocusPane
        {
            Sidebar,
            ReplayList
        }

        internal sealed class PlaybackReturnState
        {
            public bool ViewingSingleLevel;
            public ReplayBrowseCategory ActiveCategory;
            public string ActiveLevelKey;
            public bool FocusReplayList;
            public string SelectedFilePath;
            public int SelectedSegmentIndex;
            public int SelectedIndexFallback;
            public int RememberedReplayIndex;
            public float SidebarScrollY;
            public float ListScrollY;
        }

        private bool _built;
        private bool _subscribed;
        private PlaybackReturnState _pendingReturnState;

        // Current view state
        private FocusPane _focusPane = FocusPane.Sidebar;
        private bool _viewingSingleLevel;
        private ReplayBrowseCategory _activeCategory = ReplayBrowseCategory.AnyPercent;
        private string _activeLevelKey;
        private List<ReplayProjectedItem> _currentItems = new List<ReplayProjectedItem>();
        private int[] _currentRanks = new int[0];
        private int _selectedIndex = -1;
        private int _rememberedReplayIndex = -1;
        private float _lastClickTime = -10f;
        private int _lastClickedIndex = -1;
        private bool _confirmDeleteOpen;

        // Keyboard navigation repeat and focus-entry guard state
        private int _focusFrame = -1;
        private int _repeatVerticalDir;
        private float _nextVerticalRepeatTime;

        // Cached UI references
        private TextMeshProUGUI _tagFilterLabel;
        private TextMeshProUGUI _sortLabel;

        private RectTransform _categoryContent;
        private VirtualListView _sidebarView;
        private ScrollRect _listScroll;
        private RectTransform _listContent;
        private VirtualListView _listView;
        private ListRevealAnimator _listReveal;
        private TextMeshProUGUI _emptyListText;

        private TextMeshProUGUI _detailText;
        private TextMeshProUGUI _statusText;
        private Button _playBtn;
        private Button _exportBtn;
        private Button _deleteBtn;
        private Button _confirmDeleteBtn;
        private Button _cancelDeleteBtn;

        private enum SidebarEntryKind
        {
            Header,
            MultiCategory,
            SingleLevel,
            EmptyNotice
        }

        private struct SidebarEntry
        {
            public SidebarEntryKind Kind;
            public string Label;
            public ReplayBrowseCategory Category;
            public string LevelKey;
        }

        private sealed class SidebarRowView
        {
            public TextMeshProUGUI HeaderLabel;
            public Button Button;
            public TextMeshProUGUI ButtonLabel;
            public RawImage FocusIndicator;
            public int BoundIndex = -1;
        }

        private sealed class ReplayRowView
        {
            public Button Button;
            public TextMeshProUGUI Rank;
            public TextMeshProUGUI Runner;
            public TextMeshProUGUI Time;
            public TextMeshProUGUI Tag;
            public TextMeshProUGUI Date;
            public RawImage FocusIndicator;
            public int BoundIndex = -1;
        }

        private readonly List<SidebarEntry> _sidebarEntries = new List<SidebarEntry>();

        private void Awake()
        {
            if (GetComponent<RectTransform>() == null)
                gameObject.AddComponent<RectTransform>();
            if (GetComponent<CanvasGroup>() == null)
                gameObject.AddComponent<CanvasGroup>();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            BuildOnce();
        }

        public override void OnGotFocus()
        {
            base.OnGotFocus();
            BuildOnce();
            CloseDeleteConfirmation();
            _focusFrame = Time.frameCount;
            ResetVerticalRepeat();
            ClearEventSystemSelection();

            PlaybackReturnState returnState = _pendingReturnState;
            _pendingReturnState = null;

            if (returnState != null)
            {
                _viewingSingleLevel = returnState.ViewingSingleLevel;
                _activeCategory = returnState.ActiveCategory;
                _activeLevelKey = returnState.ActiveLevelKey;
                _focusPane = returnState.FocusReplayList ? FocusPane.ReplayList : FocusPane.Sidebar;
                _selectedIndex = -1;
                _rememberedReplayIndex = returnState.RememberedReplayIndex;

                ReplayLibrary.Instance.Refresh();
                Subscribe();
                RefreshFilterButtons();

                bool categoryReset = RebuildCategorySidebar(false);
                if (categoryReset)
                {
                    RebuildReplayList(MenuOpenRevealDelay, true);
                    EnsureActiveSidebarVisible(false);
                }
                else
                {
                    if (_sidebarView != null)
                        _sidebarView.RestoreScrollY(returnState.SidebarScrollY);
                    EnsureActiveSidebarVisible(false);
                    RebuildReplayListForReturn(returnState, MenuOpenRevealDelay);
                }

                UpdateActionBar();
                return;
            }

            _focusPane = FocusPane.Sidebar;
            _selectedIndex = -1;
            _rememberedReplayIndex = -1;
            ReplayLibrary.Instance.Refresh();
            Subscribe();
            RebuildAll(MenuOpenRevealDelay, true);
            EnsureActiveSidebarVisible(false);
        }

        internal PlaybackReturnState CapturePlaybackReturnState()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            return new PlaybackReturnState
            {
                ViewingSingleLevel = _viewingSingleLevel,
                ActiveCategory = _activeCategory,
                ActiveLevelKey = _activeLevelKey,
                FocusReplayList = _focusPane == FocusPane.ReplayList,
                SelectedFilePath = (sel != null && sel.Source != null) ? sel.Source.FilePath : null,
                SelectedSegmentIndex = sel != null ? sel.SegmentIndex : -1,
                SelectedIndexFallback = _selectedIndex,
                RememberedReplayIndex = _rememberedReplayIndex,
                SidebarScrollY = _sidebarView != null ? _sidebarView.CurrentScrollY : 0f,
                ListScrollY = _listView != null ? _listView.CurrentScrollY : 0f
            };
        }

        internal void ArmPlaybackReturnState(PlaybackReturnState state)
        {
            _pendingReturnState = state;
        }

        public override void OnLostFocus()
        {
            base.OnLostFocus();
            Unsubscribe();
            CloseDeleteConfirmation();
            _rememberedReplayIndex = -1;
            ResetVerticalRepeat();
        }

        private void OnDestroy()
        {
            Unsubscribe();
        }

        protected override void Update()
        {
            base.Update();
            if (_built && _subscribed)
            {
                ReplayBrowseFilter.PollSelectedTags();
                PollKeyboardNavigation();
            }
        }

        public override void OnTansitionedIn()
        {
            base.OnTansitionedIn();
            UiUtil.EnsureGraphicRaycaster(transform);
            if (MenuSystem.instance != null)
                MenuSystem.instance.FocusOnMouseOver(false);
        }

        public override void ApplyMenuEffects()
        {
            MenuCameraEffects.FadeInPauseMenu();
        }

        public override void OnBack()
        {
            TransitionBack<LevelSelectMenu2>();
        }

        private void Subscribe()
        {
            if (_subscribed)
                return;
            _subscribed = true;
            ReplayLibrary.Instance.LibraryChanged += OnLibraryChanged;
            ReplayBrowseFilter.Changed += OnFilterChanged;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            ReplayLibrary.Instance.LibraryChanged -= OnLibraryChanged;
            ReplayBrowseFilter.Changed -= OnFilterChanged;
        }

        private void OnLibraryChanged()
        {
            _rememberedReplayIndex = -1;
            if (!_built || !gameObject.activeInHierarchy)
                return;
            RebuildAll(0f, false);
        }

        private void OnFilterChanged()
        {
            CloseDeleteConfirmation();
            _rememberedReplayIndex = -1;
            _selectedIndex = _focusPane == FocusPane.ReplayList ? 0 : -1;
            if (!_built || !gameObject.activeInHierarchy)
                return;
            RefreshFilterButtons();
            RebuildReplayList(0f, true);
            UpdateActionBar();
        }

        private void BuildOnce()
        {
            if (_built)
                return;
            _built = true;

            RectTransform root = GetComponent<RectTransform>();
            UiUtil.Stretch(root);

            // Root layout container (transparent over HFF's native blurred menu backdrop)
            GameObject card = UiUtil.NewUiObject("Card", transform);
            RectTransform cardRt = card.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.04f, 0.08f);
            cardRt.anchorMax = new Vector2(0.96f, 0.94f);
            cardRt.offsetMin = Vector2.zero;
            cardRt.offsetMax = Vector2.zero;

            var cardVlg = card.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(8, 8, 4, 4);
            cardVlg.spacing = 10f;
            cardVlg.childAlignment = TextAnchor.UpperCenter;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            BuildHeader(card.transform);
            BuildBody(card.transform);
            RefreshFilterButtons();
        }

        private void BuildHeader(Transform parent)
        {
            GameObject bar = UiUtil.NewUiObject("HeaderBar", parent);
            var barLe = bar.AddComponent<LayoutElement>();
            barLe.minHeight = 46f;
            barLe.preferredHeight = 46f;
            barLe.flexibleHeight = 0f;

            var hlg = bar.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            TextMeshProUGUI titleText = UiUtil.CreateLabel("Title", bar.transform, "Replays", 38f, Color.white, TextAlignmentOptions.Left, false);
            var titleLe = titleText.gameObject.AddComponent<LayoutElement>();
            titleLe.preferredWidth = 252f;
            titleLe.minWidth = 252f;

            Button tagBtn = UiUtil.CreateNativeButton("TagFilterBtn", bar.transform, "", 19f, out _tagFilterLabel, TextAlignmentOptions.Left, true);
            tagBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 185f;
            tagBtn.onClick.AddListener(CycleTagFilter);

            Button sortBtn = UiUtil.CreateNativeButton("SortBtn", bar.transform, "", 19f, out _sortLabel, TextAlignmentOptions.Left, true);
            sortBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 170f;
            sortBtn.onClick.AddListener(ToggleSortMode);

            GameObject spacer = UiUtil.NewUiObject("HeaderSpacer", bar.transform);
            spacer.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI unusedLabel;
            Button openBtn = UiUtil.CreateNativeButton("OpenFolderBtn", bar.transform, "Open Folder", 19f, out unusedLabel, TextAlignmentOptions.Center, true);
            openBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 140f;
            openBtn.onClick.AddListener(OnOpenFolderClicked);

            Button refreshBtn = UiUtil.CreateNativeButton("RefreshBtn", bar.transform, "Refresh", 19f, out unusedLabel, TextAlignmentOptions.Center, true);
            refreshBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 108f;
            refreshBtn.onClick.AddListener(OnRefreshClicked);

            Button backBtn = UiUtil.CreateNativeButton("BackBtn", bar.transform, "Back", 19f, out unusedLabel, TextAlignmentOptions.Center, true);
            backBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 98f;
            backBtn.onClick.AddListener(OnBack);
        }

        private void BuildBody(Transform parent)
        {
            GameObject body = UiUtil.NewUiObject("Body", parent);
            var bodyLe = body.AddComponent<LayoutElement>();
            bodyLe.flexibleHeight = 1f;

            var hlg = body.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 10f;
            hlg.childAlignment = TextAnchor.UpperLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Left column: Categories
            ScrollRect catScroll = UiUtil.CreateVirtualScrollView(
                "CategoriesScroll",
                body.transform,
                new Color(0f, 0f, 0f, 0.22f),
                out _categoryContent,
                true,
                true);
            catScroll.scrollSensitivity = 64f;
            var catLe = catScroll.gameObject.AddComponent<LayoutElement>();
            catLe.preferredWidth = 250f;
            catLe.minWidth = 250f;
            _sidebarView = catScroll.gameObject.AddComponent<VirtualListView>();
            _sidebarView.Initialize(
                catScroll,
                _categoryContent,
                SidebarRowHeight,
                SidebarRowSpacing,
                6f,
                6f,
                6f,
                6f,
                CreateSidebarRowSlot,
                BindSidebarRow,
                2,
                18);

            // Right column: Header + List + Detail/Action Bar
            GameObject rightCol = UiUtil.NewUiObject("RightColumn", body.transform);
            rightCol.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var rvlg = rightCol.AddComponent<VerticalLayoutGroup>();
            rvlg.spacing = 6f;
            rvlg.childAlignment = TextAnchor.UpperCenter;
            rvlg.childForceExpandWidth = true;
            rvlg.childForceExpandHeight = false;

            BuildListHeader(rightCol.transform);

            _listScroll = UiUtil.CreateVirtualScrollView(
                "ReplayListScroll",
                rightCol.transform,
                new Color(0f, 0f, 0f, 0.22f),
                out _listContent,
                true,
                true);
            _listScroll.scrollSensitivity = 80f;
            _listScroll.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            _listView = _listScroll.gameObject.AddComponent<VirtualListView>();
            _listReveal = _listScroll.gameObject.AddComponent<ListRevealAnimator>();
            _listView.Initialize(
                _listScroll,
                _listContent,
                LevelSelectMenuHook.CurrentRowHeight,
                RowSpacing,
                ListVerticalPadding,
                ListVerticalPadding,
                ListVerticalPadding,
                ListVerticalPadding,
                CreateReplayRowSlot,
                BindReplayRow,
                2,
                20);

            _emptyListText = UiUtil.CreateLabel("EmptyText", _listScroll.viewport, "", 24f,
                new Color(1f, 1f, 1f, 0.72f), TextAlignmentOptions.Center);
            RectTransform emptyRt = _emptyListText.rectTransform;
            emptyRt.anchorMin = new Vector2(0f, 1f);
            emptyRt.anchorMax = new Vector2(1f, 1f);
            emptyRt.pivot = new Vector2(0.5f, 1f);
            emptyRt.offsetMin = new Vector2(ListVerticalPadding, -ListVerticalPadding - 60f);
            emptyRt.offsetMax = new Vector2(-ListVerticalPadding, -ListVerticalPadding);

            BuildDetailAndActions(rightCol.transform);
        }

        private void BuildListHeader(Transform parent)
        {
            GameObject hdr = UiUtil.NewUiObject("ListHeader", parent);
            var bg = hdr.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = new Color(0f, 0f, 0f, 0.42f);
            bg.raycastTarget = false;

            var le = hdr.AddComponent<LayoutElement>();
            le.minHeight = 36f;
            le.preferredHeight = 36f;
            le.flexibleHeight = 0f;

            var hlg = hdr.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(14, 14, 3, 3);
            hlg.spacing = 12f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            Color hdrColor = new Color(1f, 1f, 1f, 0.90f);
            TextMeshProUGUI colRank = UiUtil.CreateLabel("ColRank", hdr.transform, "", 19f, hdrColor, TextAlignmentOptions.Left, true);
            colRank.enableWordWrapping = false;
            colRank.gameObject.AddComponent<LayoutElement>().preferredWidth = 66f;

            TextMeshProUGUI colRunner = UiUtil.CreateLabel("ColRunner", hdr.transform, "Runner", 19f, hdrColor, TextAlignmentOptions.Left, true);
            colRunner.enableWordWrapping = false;
            colRunner.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI colTime = UiUtil.CreateLabel("ColTime", hdr.transform, "Time", 19f, hdrColor, TextAlignmentOptions.Right, true);
            colTime.enableWordWrapping = false;
            colTime.gameObject.AddComponent<LayoutElement>().preferredWidth = 156f;

            TextMeshProUGUI colTag = UiUtil.CreateLabel("ColTag", hdr.transform, "Category", 19f, hdrColor, TextAlignmentOptions.Right, true);
            colTag.enableWordWrapping = false;
            colTag.gameObject.AddComponent<LayoutElement>().preferredWidth = 160f;

            TextMeshProUGUI colDate = UiUtil.CreateLabel("ColDate", hdr.transform, "Date", 19f, hdrColor, TextAlignmentOptions.Right, true);
            colDate.enableWordWrapping = false;
            colDate.gameObject.AddComponent<LayoutElement>().preferredWidth = 225f;
        }

        private void BuildDetailAndActions(Transform parent)
        {
            GameObject box = UiUtil.NewUiObject("DetailBox", parent);
            var bg = box.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = new Color(0f, 0f, 0f, 0.36f);
            bg.raycastTarget = false;

            var boxLe = box.AddComponent<LayoutElement>();
            boxLe.minHeight = 118f;
            boxLe.preferredHeight = 118f;
            boxLe.flexibleHeight = 0f;

            var vlg = box.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(12, 12, 8, 8);
            vlg.spacing = 6f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            _detailText = UiUtil.CreateLabel("DetailText", box.transform, "", 15f,
                new Color(1f, 1f, 1f, 0.92f), TextAlignmentOptions.TopLeft);
            _detailText.enableWordWrapping = true;
            var detLe = _detailText.gameObject.AddComponent<LayoutElement>();
            detLe.minHeight = 40f;
            detLe.flexibleHeight = 1f;

            GameObject actionRow = UiUtil.NewUiObject("ActionRow", box.transform);
            var actLe = actionRow.AddComponent<LayoutElement>();
            actLe.minHeight = 36f;
            actLe.preferredHeight = 36f;
            actLe.flexibleHeight = 0f;

            var hlg = actionRow.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            TextMeshProUGUI unusedLabel;
            _playBtn = UiUtil.CreateNativeButton("PlayBtn", actionRow.transform, "Play", 19f, out unusedLabel, TextAlignmentOptions.Center, true);
            _playBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 116f;
            _playBtn.onClick.AddListener(OnPlayClicked);

            _exportBtn = UiUtil.CreateNativeButton("ExportBtn", actionRow.transform, "Export", 18f, out unusedLabel, TextAlignmentOptions.Center, true);
            _exportBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 112f;
            _exportBtn.onClick.AddListener(OnExportClicked);

            _deleteBtn = UiUtil.CreateNativeButton("DeleteBtn", actionRow.transform, "Delete", 18f, out unusedLabel, TextAlignmentOptions.Center, true);
            _deleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 104f;
            _deleteBtn.onClick.AddListener(() =>
            {
                _confirmDeleteOpen = true;
                UpdateActionBar();
            });

            _confirmDeleteBtn = UiUtil.CreateStyledButton("ConfirmDeleteBtn", actionRow.transform, "Confirm Delete", 17f,
                new Color(0.76f, 0.16f, 0.18f, 0.94f), Color.white, out unusedLabel, TextAlignmentOptions.Center, true);
            _confirmDeleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 148f;
            _confirmDeleteBtn.onClick.AddListener(OnConfirmDeleteClicked);

            _cancelDeleteBtn = UiUtil.CreateNativeButton("CancelDeleteBtn", actionRow.transform, "Cancel", 18f, out unusedLabel, TextAlignmentOptions.Center, true);
            _cancelDeleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 100f;
            _cancelDeleteBtn.onClick.AddListener(() =>
            {
                CloseDeleteConfirmation();
                UpdateActionBar();
            });

            _statusText = UiUtil.CreateLabel("StatusText", actionRow.transform, "", 14f,
                new Color(1f, 0.90f, 0.55f, 1f), TextAlignmentOptions.Right);
            _statusText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        private void RefreshFilterButtons()
        {
            SetText(_tagFilterLabel, ReplayBrowseFilter.FormatTagLabel());
            SetText(_sortLabel, ReplayBrowseFilter.FormatSortLabel());
        }

        private void RebuildAll(float initialRevealDelay = 0f, bool resetScroll = false)
        {
            RefreshFilterButtons();
            bool categoryReset = RebuildCategorySidebar(false);
            RebuildReplayList(initialRevealDelay, resetScroll || categoryReset);
            if (categoryReset)
                EnsureActiveSidebarVisible(false);
            UpdateActionBar();
        }

        private bool RebuildCategorySidebar(bool resetScroll = false)
        {
            _sidebarEntries.Clear();

            ReplayLibrary lib = ReplayLibrary.Instance;

            _sidebarEntries.Add(new SidebarEntry
            {
                Kind = SidebarEntryKind.Header,
                Label = "Multi-Level"
            });
            for (int i = 0; i < MultiLevelCategories.Length; i++)
            {
                ReplayBrowseCategory cat = MultiLevelCategories[i];
                _sidebarEntries.Add(new SidebarEntry
                {
                    Kind = SidebarEntryKind.MultiCategory,
                    Label = GetCategoryDisplayName(cat),
                    Category = cat
                });
            }

            _sidebarEntries.Add(new SidebarEntry
            {
                Kind = SidebarEntryKind.Header,
                Label = "Single-Level"
            });
            List<SingleLevelCatalogEntry> levels = lib.GetSingleLevelEntries();
            if (levels.Count == 0)
            {
                _sidebarEntries.Add(new SidebarEntry
                {
                    Kind = SidebarEntryKind.EmptyNotice,
                    Label = "No single-level replays available yet."
                });
            }
            else
            {
                for (int i = 0; i < levels.Count; i++)
                {
                    SingleLevelCatalogEntry entry = levels[i];
                    _sidebarEntries.Add(new SidebarEntry
                    {
                        Kind = SidebarEntryKind.SingleLevel,
                        Label = entry.DisplayName,
                        Category = ReplayBrowseCategory.SingleLevel,
                        LevelKey = entry.LevelKey
                    });
                }
            }

            bool categoryReset = EnsureActiveSidebarSelectionValid();

            if (_sidebarView != null)
                _sidebarView.SetItemCount(_sidebarEntries.Count, resetScroll, true);

            return categoryReset;
        }

        private VirtualRowSlot CreateSidebarRowSlot(Transform parent, int poolIdx)
        {
            GameObject slotGo = UiUtil.NewUiObject("SidebarSlot_" + poolIdx, parent);
            RectTransform slotRt = slotGo.GetComponent<RectTransform>();

            TextMeshProUGUI headerLbl = UiUtil.CreateLabel(
                "Header",
                slotGo.transform,
                "",
                14f,
                new Color(1f, 1f, 1f, 0.86f),
                TextAlignmentOptions.Left,
                true);
            UiUtil.Stretch(headerLbl.rectTransform);
            headerLbl.enableWordWrapping = true;

            TextMeshProUGUI btnLbl;
            Button btn = UiUtil.CreateNativeButton(
                "CatBtn",
                slotGo.transform,
                "",
                18f,
                out btnLbl,
                TextAlignmentOptions.Left,
                true,
                false);
            UiUtil.Stretch(btn.GetComponent<RectTransform>());
            RawImage focusIndicator = CreateFocusAccentBar(btn.transform);

            var view = new SidebarRowView
            {
                HeaderLabel = headerLbl,
                Button = btn,
                ButtonLabel = btnLbl,
                FocusIndicator = focusIndicator
            };
            btn.onClick.AddListener(() =>
            {
                if (view.BoundIndex >= 0)
                    OnSidebarClicked(view.BoundIndex);
            });

            return new VirtualRowSlot
            {
                Root = slotGo,
                SlotRt = slotRt,
                VisualRt = null,
                VisualCg = null,
                View = view
            };
        }

        private void BindSidebarRow(VirtualRowSlot slot, int index)
        {
            if (slot == null || index < 0 || index >= _sidebarEntries.Count)
                return;
            var view = slot.View as SidebarRowView;
            if (view == null)
                return;

            view.BoundIndex = index;
            SidebarEntry entry = _sidebarEntries[index];
            bool isTextOnly = entry.Kind == SidebarEntryKind.Header || entry.Kind == SidebarEntryKind.EmptyNotice;

            if (isTextOnly)
            {
                if (view.FocusIndicator != null)
                    view.FocusIndicator.gameObject.SetActive(false);
                view.Button.gameObject.SetActive(false);
                view.HeaderLabel.gameObject.SetActive(true);
                if (entry.Kind == SidebarEntryKind.Header)
                {
                    view.HeaderLabel.fontStyle = FontStyles.Bold;
                    view.HeaderLabel.color = new Color(1f, 1f, 1f, 0.86f);
                }
                else
                {
                    view.HeaderLabel.fontStyle = FontStyles.Normal;
                    view.HeaderLabel.color = new Color(1f, 1f, 1f, 0.65f);
                }
                view.HeaderLabel.text = entry.Label ?? "";
                UiUtil.EnsureFontForText(view.HeaderLabel);
            }
            else
            {
                view.HeaderLabel.gameObject.SetActive(false);
                view.Button.gameObject.SetActive(true);
                view.ButtonLabel.text = entry.Label ?? "";
                UiUtil.EnsureFontForText(view.ButtonLabel);
                ApplySidebarButtonState(view, IsSidebarEntryActive(entry), _focusPane == FocusPane.Sidebar, true);
            }
        }

        private bool IsSidebarEntryActive(SidebarEntry entry)
        {
            if (entry.Kind == SidebarEntryKind.MultiCategory)
                return !_viewingSingleLevel && _activeCategory == entry.Category;
            if (entry.Kind == SidebarEntryKind.SingleLevel)
                return _viewingSingleLevel &&
                       string.Equals(_activeLevelKey, entry.LevelKey, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private static bool IsSidebarEntrySelectable(SidebarEntry entry)
        {
            return entry.Kind == SidebarEntryKind.MultiCategory || entry.Kind == SidebarEntryKind.SingleLevel;
        }

        private bool EnsureActiveSidebarSelectionValid()
        {
            if (FindActiveSidebarIndex() >= 0)
                return false;

            _viewingSingleLevel = false;
            _activeCategory = ReplayBrowseCategory.AnyPercent;
            _activeLevelKey = null;
            _focusPane = FocusPane.Sidebar;
            _selectedIndex = -1;
            _rememberedReplayIndex = -1;
            CloseDeleteConfirmation();
            return true;
        }

        private int FindActiveSidebarIndex()
        {
            for (int i = 0; i < _sidebarEntries.Count; i++)
            {
                if (IsSidebarEntryActive(_sidebarEntries[i]))
                    return i;
            }
            return -1;
        }

        private int FindFirstSelectableSidebarIndex()
        {
            for (int i = 0; i < _sidebarEntries.Count; i++)
            {
                if (IsSidebarEntrySelectable(_sidebarEntries[i]))
                    return i;
            }
            return -1;
        }

        private void OnSidebarClicked(int index)
        {
            SelectSidebarEntry(index, false);
        }

        private void SelectSidebarEntry(int index, bool scrollIntoView)
        {
            if (index < 0 || index >= _sidebarEntries.Count)
                return;
            SidebarEntry entry = _sidebarEntries[index];
            if (!IsSidebarEntrySelectable(entry))
                return;

            bool categoryChanged = !IsSidebarEntryActive(entry);
            if (entry.Kind == SidebarEntryKind.MultiCategory)
            {
                _viewingSingleLevel = false;
                _activeCategory = entry.Category;
            }
            else
            {
                _viewingSingleLevel = true;
                _activeLevelKey = entry.LevelKey;
            }

            CloseDeleteConfirmation();
            int prevSelected = _selectedIndex;
            if (categoryChanged)
                _rememberedReplayIndex = -1;
            else if (_focusPane == FocusPane.ReplayList && prevSelected >= 0)
                _rememberedReplayIndex = prevSelected;

            _focusPane = FocusPane.Sidebar;
            _selectedIndex = -1;

            UpdateSidebarHighlights();
            if (scrollIntoView)
                EnsureSidebarIndexVisible(index, true);

            if (categoryChanged)
                RebuildReplayList(0f, true);
            else if (prevSelected >= 0)
                UpdateSingleRowHighlight(prevSelected, false);

            UpdateActionBar();
        }

        private void UpdateSidebarHighlights()
        {
            if (_sidebarView == null)
                return;
            bool sidebarFocused = _focusPane == FocusPane.Sidebar;
            _sidebarView.ForEachActiveSlot((slot, idx) =>
            {
                if (idx < 0 || idx >= _sidebarEntries.Count)
                    return;
                SidebarEntry entry = _sidebarEntries[idx];
                if (!IsSidebarEntrySelectable(entry))
                    return;
                var view = slot.View as SidebarRowView;
                if (view == null || view.Button == null)
                    return;
                ApplySidebarButtonState(view, IsSidebarEntryActive(entry), sidebarFocused, false);
            });
        }

        private void ApplySidebarButtonState(SidebarRowView view, bool active, bool focused, bool instant)
        {
            if (view == null || view.Button == null)
                return;

            if (view.FocusIndicator != null)
                view.FocusIndicator.gameObject.SetActive(active && focused);

            if (!active)
            {
                UiUtil.ApplyNativeButtonState(view.Button, view.ButtonLabel, false, instant);
                return;
            }

            if (focused)
            {
                UiUtil.ApplyNativeButtonState(view.Button, view.ButtonLabel, true, instant);
                return;
            }

            // Keep the active category recognizable while visually yielding focus to the replay list.
            const float fadeDuration = 0.14f;
            Color targetBg = new Color(0f, 0f, 0f, 0.38f);
            Color targetFg = new Color(1f, 1f, 1f, 0.85f);

            ColorBlock colors = view.Button.colors;
            colors.normalColor = targetBg;
            colors.highlightedColor = new Color(0f, 0f, 0f, 0.56f);
            colors.pressedColor = new Color(0f, 0f, 0f, 0.72f);
            colors.disabledColor = new Color(0f, 0f, 0f, 0.22f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = fadeDuration;
            view.Button.colors = colors;

            if (instant && view.Button.targetGraphic != null && view.Button.targetGraphic.isActiveAndEnabled)
                view.Button.targetGraphic.CrossFadeColor(targetBg, 0f, true, true);

            ApplyLabelColor(view.ButtonLabel, targetFg, fadeDuration, instant);
        }

        private void RebuildReplayList(float initialRevealDelay = 0f, bool resetScroll = false)
        {
            if (_listReveal != null)
                _listReveal.Clear();

            ReplayLibrary lib = ReplayLibrary.Instance;
            string effectiveTagFilter = ReplayBrowseFilter.ResolveEffectiveTagFilter();

            _currentItems = _viewingSingleLevel
                ? lib.GetSingleLevelItems(_activeLevelKey, effectiveTagFilter, ReplayBrowseFilter.SortMode)
                : lib.GetCategoryItems(_activeCategory, effectiveTagFilter, ReplayBrowseFilter.SortMode);

            int count = _currentItems.Count;
            if (_currentRanks.Length < count)
                _currentRanks = new int[count];
            int validRank = 0;
            for (int i = 0; i < count; i++)
                _currentRanks[i] = _currentItems[i].IsValid ? ++validRank : 0;

            if (count == 0)
            {
                _selectedIndex = -1;
                if (_focusPane == FocusPane.ReplayList)
                {
                    _focusPane = FocusPane.Sidebar;
                    UpdateSidebarHighlights();
                }
                if (_listView != null)
                    _listView.SetItemCount(0, resetScroll);
                _emptyListText.gameObject.SetActive(true);
                SetText(_emptyListText, "No replays found in this category.");
                return;
            }

            _emptyListText.gameObject.SetActive(false);
            if (_focusPane == FocusPane.ReplayList)
            {
                if (_selectedIndex < 0)
                    _selectedIndex = 0;
                else if (_selectedIndex >= count)
                    _selectedIndex = count - 1;
            }
            else
            {
                _selectedIndex = -1;
            }

            if (_listView != null)
            {
                _listView.SetItemCount(count, resetScroll, true);
                if (_focusPane == FocusPane.ReplayList && _selectedIndex >= 0 && !resetScroll)
                    _listView.EnsureItemVisible(_selectedIndex, false);
                _listView.PlayReveal(
                    _listReveal,
                    RevealSlideOffsetX,
                    RevealItemDuration,
                    RevealStaggerDelay,
                    RevealMaxStaggerSteps,
                    initialRevealDelay);
            }
        }

        private void RebuildReplayListForReturn(PlaybackReturnState state, float initialRevealDelay)
        {
            if (_listReveal != null)
                _listReveal.Clear();

            ReplayLibrary lib = ReplayLibrary.Instance;
            string effectiveTagFilter = ReplayBrowseFilter.ResolveEffectiveTagFilter();

            _currentItems = _viewingSingleLevel
                ? lib.GetSingleLevelItems(_activeLevelKey, effectiveTagFilter, ReplayBrowseFilter.SortMode)
                : lib.GetCategoryItems(_activeCategory, effectiveTagFilter, ReplayBrowseFilter.SortMode);

            int count = _currentItems.Count;
            if (_currentRanks.Length < count)
                _currentRanks = new int[count];
            int validRank = 0;
            for (int i = 0; i < count; i++)
                _currentRanks[i] = _currentItems[i].IsValid ? ++validRank : 0;

            if (count == 0)
            {
                _selectedIndex = -1;
                _rememberedReplayIndex = -1;
                if (_focusPane == FocusPane.ReplayList)
                {
                    _focusPane = FocusPane.Sidebar;
                    UpdateSidebarHighlights();
                }
                if (_listView != null)
                    _listView.SetItemCount(0, true);
                _emptyListText.gameObject.SetActive(true);
                SetText(_emptyListText, "No replays found in this category.");
                return;
            }

            _emptyListText.gameObject.SetActive(false);

            if (_focusPane == FocusPane.ReplayList)
            {
                int matched = FindReplayItemIndex(state.SelectedFilePath, state.SelectedSegmentIndex);
                if (matched >= 0)
                    _selectedIndex = matched;
                else if (state.SelectedIndexFallback >= 0)
                    _selectedIndex = Mathf.Clamp(state.SelectedIndexFallback, 0, count - 1);
                else
                    _selectedIndex = 0;
            }
            else
            {
                _selectedIndex = -1;
                if (_rememberedReplayIndex >= count)
                    _rememberedReplayIndex = count - 1;
            }

            if (_listView != null)
            {
                _listView.SetItemCount(count, false, true);
                _listView.RestoreScrollY(state.ListScrollY);
                if (_focusPane == FocusPane.ReplayList && _selectedIndex >= 0)
                    _listView.EnsureItemVisible(_selectedIndex, false);
                _listView.PlayReveal(
                    _listReveal,
                    RevealSlideOffsetX,
                    RevealItemDuration,
                    RevealStaggerDelay,
                    RevealMaxStaggerSteps,
                    initialRevealDelay);
            }
        }

        private int FindReplayItemIndex(string filePath, int segmentIndex)
        {
            if (string.IsNullOrEmpty(filePath))
                return -1;
            for (int i = 0; i < _currentItems.Count; i++)
            {
                ReplayProjectedItem item = _currentItems[i];
                if (item == null || item.Source == null)
                    continue;
                if (item.SegmentIndex == segmentIndex &&
                    string.Equals(item.Source.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private VirtualRowSlot CreateReplayRowSlot(Transform parent, int poolIdx)
        {
            GameObject slotGo = UiUtil.NewUiObject("RowSlot_" + poolIdx, parent);
            RectTransform slotRt = slotGo.GetComponent<RectTransform>();

            Button btn = UiUtil.CreateStyledRowButton("Row_" + poolIdx, slotGo.transform, Color.white);
            RectTransform btnRt = btn.GetComponent<RectTransform>();
            UiUtil.Stretch(btnRt);
            CanvasGroup cg = btn.gameObject.AddComponent<CanvasGroup>();

            var hlg = btn.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(14, 14, 3, 3);
            hlg.spacing = 12f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            TextMeshProUGUI rankLbl = UiUtil.CreateLabel("Rank", btn.transform, "", 24f,
                Color.white, TextAlignmentOptions.Left, true);
            rankLbl.enableWordWrapping = false;
            rankLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 66f;

            TextMeshProUGUI runnerLbl = UiUtil.CreateLabel("Runner", btn.transform, "", 27f,
                Color.white, TextAlignmentOptions.Left, true);
            runnerLbl.enableWordWrapping = false;
            runnerLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI timeLbl = UiUtil.CreateLabel("Time", btn.transform, "", 27f,
                Color.white, TextAlignmentOptions.Right, true);
            timeLbl.enableWordWrapping = false;
            timeLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 156f;

            TextMeshProUGUI tagLbl = UiUtil.CreateLabel("Tag", btn.transform, "", 24f,
                Color.white, TextAlignmentOptions.Right, true);
            tagLbl.enableWordWrapping = false;
            tagLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 160f;

            TextMeshProUGUI dateLbl = UiUtil.CreateLabel("Date", btn.transform, "", 22f,
                Color.white, TextAlignmentOptions.Right, true);
            dateLbl.enableWordWrapping = false;
            dateLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 225f;

            RawImage focusIndicator = CreateFocusAccentBar(btn.transform);

            var view = new ReplayRowView
            {
                Button = btn,
                Rank = rankLbl,
                Runner = runnerLbl,
                Time = timeLbl,
                Tag = tagLbl,
                Date = dateLbl,
                FocusIndicator = focusIndicator
            };
            btn.onClick.AddListener(() =>
            {
                if (view.BoundIndex >= 0)
                    OnRowClicked(view.BoundIndex);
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

        private void BindReplayRow(VirtualRowSlot slot, int index)
        {
            if (slot == null || index < 0 || index >= _currentItems.Count)
                return;
            var view = slot.View as ReplayRowView;
            if (view == null)
                return;

            view.BoundIndex = index;
            ReplayProjectedItem item = _currentItems[index];
            int rank = index < _currentRanks.Length ? _currentRanks[index] : 0;

            view.Rank.text = rank > 0 ? "#" + rank : "";
            view.Runner.text = !string.IsNullOrEmpty(item.PlayerName) ? item.PlayerName : "Player";
            UiUtil.EnsureFontForText(view.Runner);
            view.Time.text = TwrFormat.FormatDurationMs(item.DisplayDurationMs);
            view.Tag.text = UiUtil.FormatCategoryTagsShort(item.CategoryKey);
            UiUtil.EnsureFontForText(view.Tag);
            view.Date.text = !string.IsNullOrEmpty(item.FormattedDate) ? item.FormattedDate : UiUtil.FormatDateShort(item.CreatedUtc);

            ApplyRowColors(view, item, index == _selectedIndex, true);
        }

        private void OnRowClicked(int index)
        {
            if (index < 0 || index >= _currentItems.Count)
                return;

            float now = Time.unscaledTime;
            bool doubleClick = (index == _lastClickedIndex && (now - _lastClickTime) < 0.35f);
            _lastClickTime = now;
            _lastClickedIndex = index;

            bool paneChanged = _focusPane != FocusPane.ReplayList;
            _focusPane = FocusPane.ReplayList;

            int prevSelected = _selectedIndex;
            _selectedIndex = index;
            _rememberedReplayIndex = -1;
            CloseDeleteConfirmation();
            if (paneChanged)
                UpdateSidebarHighlights();
            if (prevSelected != _selectedIndex)
            {
                UpdateSingleRowHighlight(prevSelected, false);
                UpdateSingleRowHighlight(_selectedIndex, false);
            }
            UpdateActionBar();

            if (doubleClick)
                OnPlayClicked();
        }

        private void PollKeyboardNavigation()
        {
            if (!CanProcessKeyboardNavigation())
            {
                ResetVerticalRepeat();
                return;
            }

            if (IsConfirmKeyDown())
            {
                ResetVerticalRepeat();
                ClearEventSystemSelection();
                if (_focusPane == FocusPane.ReplayList && !_confirmDeleteOpen && GetSelectedItem() != null)
                    OnPlayClicked();
                return;
            }

            bool leftDown = IsLeftKeyDown();
            bool rightDown = IsRightKeyDown();
            if (leftDown != rightDown)
            {
                ResetVerticalRepeat();
                ClearEventSystemSelection();
                if (leftDown)
                    MoveFocusToSidebar();
                else
                    MoveFocusToReplayList();
                return;
            }

            int verticalStep = ReadVerticalNavigationStep();
            if (verticalStep != 0)
            {
                ClearEventSystemSelection();
                if (_focusPane == FocusPane.Sidebar)
                    MoveSidebarSelection(verticalStep);
                else
                    MoveReplaySelection(verticalStep);
            }
        }

        private bool CanProcessKeyboardNavigation()
        {
            if (!_built || !_subscribed || !gameObject.activeInHierarchy)
                return false;
            if (Time.frameCount == _focusFrame)
                return false;
            if (MenuSystem.instance == null || MenuSystem.instance.activeMenu != this)
                return false;
            if (MenuSystem.keyboardState != KeyboardState.None || Shell.visible)
                return false;
            if (HSRTimer.SettingsPanel.Instance != null && HSRTimer.SettingsPanel.Instance.IsVisible)
                return false;
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
                Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand))
                return false;

            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                GameObject selectedGo = es.currentSelectedGameObject;
                if (selectedGo.GetComponent<TMP_InputField>() != null ||
                    selectedGo.GetComponent<InputField>() != null)
                    return false;
            }

            return true;
        }

        private int ReadVerticalNavigationStep()
        {
            bool upDown = IsUpKeyDown();
            bool downDown = IsDownKeyDown();
            bool upHeld = IsUpKeyHeld();
            bool downHeld = IsDownKeyHeld();
            float now = Time.unscaledTime;

            if (upDown && !downDown)
            {
                _repeatVerticalDir = -1;
                _nextVerticalRepeatTime = now + NavRepeatInitialDelay;
                return -1;
            }
            if (downDown && !upDown)
            {
                _repeatVerticalDir = 1;
                _nextVerticalRepeatTime = now + NavRepeatInitialDelay;
                return 1;
            }

            if (_repeatVerticalDir == -1 && upHeld && !downHeld)
            {
                if (now >= _nextVerticalRepeatTime)
                {
                    _nextVerticalRepeatTime = now + NavRepeatInterval;
                    return -1;
                }
                return 0;
            }

            if (_repeatVerticalDir == 1 && downHeld && !upHeld)
            {
                if (now >= _nextVerticalRepeatTime)
                {
                    _nextVerticalRepeatTime = now + NavRepeatInterval;
                    return 1;
                }
                return 0;
            }

            _repeatVerticalDir = 0;
            return 0;
        }

        private void MoveSidebarSelection(int delta)
        {
            if (_sidebarEntries.Count == 0)
                return;

            int currentIdx = FindActiveSidebarIndex();
            if (currentIdx < 0)
            {
                int first = FindFirstSelectableSidebarIndex();
                if (first >= 0)
                    SelectSidebarEntry(first, true);
                return;
            }

            int nextIdx = -1;
            for (int i = currentIdx + delta; i >= 0 && i < _sidebarEntries.Count; i += delta)
            {
                if (IsSidebarEntrySelectable(_sidebarEntries[i]))
                {
                    nextIdx = i;
                    break;
                }
            }

            if (nextIdx >= 0)
                SelectSidebarEntry(nextIdx, true);
            else
                EnsureSidebarIndexVisible(currentIdx, true);
        }

        private void MoveFocusToReplayList()
        {
            if (_focusPane != FocusPane.Sidebar)
                return;
            if (_currentItems.Count == 0)
                return;

            _focusPane = FocusPane.ReplayList;
            _selectedIndex = _rememberedReplayIndex >= 0
                ? Mathf.Clamp(_rememberedReplayIndex, 0, _currentItems.Count - 1)
                : 0;
            _rememberedReplayIndex = -1;
            CloseDeleteConfirmation();

            UpdateSidebarHighlights();
            EnsureReplayIndexVisible(_selectedIndex, true);
            UpdateSingleRowHighlight(_selectedIndex, false);
            UpdateActionBar();
        }

        private void MoveFocusToSidebar()
        {
            if (_focusPane != FocusPane.ReplayList)
                return;

            int prevSelected = _selectedIndex;
            _rememberedReplayIndex = prevSelected >= 0 ? prevSelected : -1;
            _focusPane = FocusPane.Sidebar;
            _selectedIndex = -1;
            CloseDeleteConfirmation();

            UpdateSingleRowHighlight(prevSelected, false);
            UpdateSidebarHighlights();
            EnsureActiveSidebarVisible(true);
            UpdateActionBar();
        }

        private void MoveReplaySelection(int delta)
        {
            if (_focusPane != FocusPane.ReplayList)
                return;
            if (_currentItems.Count == 0)
            {
                MoveFocusToSidebar();
                return;
            }

            int nextIdx = Mathf.Clamp(_selectedIndex + delta, 0, _currentItems.Count - 1);
            if (nextIdx == _selectedIndex)
            {
                EnsureReplayIndexVisible(_selectedIndex, true);
                return;
            }

            int prevSelected = _selectedIndex;
            _selectedIndex = nextIdx;
            CloseDeleteConfirmation();

            UpdateSingleRowHighlight(prevSelected, false);
            UpdateSingleRowHighlight(_selectedIndex, false);
            EnsureReplayIndexVisible(_selectedIndex, true);
            UpdateActionBar();
        }

        private void EnsureActiveSidebarVisible(bool smooth)
        {
            int activeIdx = FindActiveSidebarIndex();
            if (activeIdx >= 0)
                EnsureSidebarIndexVisible(activeIdx, smooth);
        }

        private void EnsureSidebarIndexVisible(int index, bool smooth)
        {
            if (_sidebarView == null || index < 0 || index >= _sidebarEntries.Count)
                return;

            // Keep the leading section header visible when returning to the first selectable entry.
            int firstSelectable = FindFirstSelectableSidebarIndex();
            int scrollTarget = (index == firstSelectable && index > 0 && _sidebarEntries[index - 1].Kind == SidebarEntryKind.Header)
                ? index - 1
                : index;
            _sidebarView.EnsureItemVisible(scrollTarget, smooth);
        }

        private void EnsureReplayIndexVisible(int index, bool smooth)
        {
            if (_listView == null || index < 0 || index >= _currentItems.Count)
                return;
            _listView.EnsureItemVisible(index, smooth);
        }

        private void ResetVerticalRepeat()
        {
            _repeatVerticalDir = 0;
            _nextVerticalRepeatTime = 0f;
        }

        private void CloseDeleteConfirmation()
        {
            if (!_confirmDeleteOpen)
                return;
            _confirmDeleteOpen = false;
            SetText(_statusText, "");
        }

        private void ClearEventSystemSelection()
        {
            lastFocusedElement = null;
            EventSystem es = EventSystem.current;
            if (es != null && !es.alreadySelecting && es.currentSelectedGameObject != null)
                es.SetSelectedGameObject(null);
        }

        private static bool IsUpKeyDown()
        {
            return Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.K);
        }

        private static bool IsUpKeyHeld()
        {
            return Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.K);
        }

        private static bool IsDownKeyDown()
        {
            return Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.J);
        }

        private static bool IsDownKeyHeld()
        {
            return Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.J);
        }

        private static bool IsLeftKeyDown()
        {
            return Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.H);
        }

        private static bool IsRightKeyDown()
        {
            return Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.L);
        }

        private static bool IsConfirmKeyDown()
        {
            return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space);
        }

        private static RawImage CreateFocusAccentBar(Transform parent)
        {
            GameObject barGo = UiUtil.NewUiObject("FocusIndicator", parent);
            RectTransform rt = barGo.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = new Vector2(FocusBarWidth, 0f);

            var le = barGo.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            var img = barGo.AddComponent<RawImage>();
            img.texture = Texture2D.whiteTexture;
            img.color = Color.white;
            img.raycastTarget = false;
            barGo.SetActive(false);
            return img;
        }

        private void UpdateSingleRowHighlight(int index, bool instant)
        {
            if (_listView == null || index < 0 || index >= _currentItems.Count)
                return;
            VirtualRowSlot slot = _listView.FindSlotForIndex(index);
            if (slot == null)
                return;
            var view = slot.View as ReplayRowView;
            if (view == null)
                return;
            ApplyRowColors(view, _currentItems[index], index == _selectedIndex, instant);
        }

        private static void ApplyRowColors(ReplayRowView row, ReplayProjectedItem item, bool selected, bool instant)
        {
            const float fadeDuration = 0.14f;

            if (row.FocusIndicator != null)
                row.FocusIndicator.gameObject.SetActive(selected);

            Color bg = GetRowColor(item, selected);
            if (row.Button != null)
            {
                ColorBlock colors = row.Button.colors;
                colors.normalColor = bg;
                if (selected)
                {
                    colors.highlightedColor = new Color(0f, 0f, 0f, 0.78f);
                    colors.pressedColor = new Color(0f, 0f, 0f, 0.86f);
                }
                else
                {
                    colors.highlightedColor = new Color(bg.r, bg.g, bg.b, 1f);
                    colors.pressedColor = new Color(bg.r, bg.g, bg.b, 1f);
                }
                colors.disabledColor = new Color(bg.r, bg.g, bg.b, bg.a * 0.45f);
                colors.fadeDuration = fadeDuration;
                row.Button.colors = colors;
                if (instant && row.Button.targetGraphic != null && row.Button.targetGraphic.isActiveAndEnabled)
                    row.Button.targetGraphic.CrossFadeColor(bg, 0f, true, true);
            }

            Color textColor = selected ? Color.white : Color.black;
            ApplyLabelColor(row.Rank, textColor, fadeDuration, instant);
            ApplyLabelColor(row.Runner, textColor, fadeDuration, instant);
            ApplyLabelColor(row.Time, textColor, fadeDuration, instant);
            ApplyLabelColor(row.Tag, textColor, fadeDuration, instant);
            ApplyLabelColor(row.Date, textColor, fadeDuration, instant);
        }

        private static void ApplyLabelColor(TextMeshProUGUI label, Color targetFg, float fadeDuration, bool instant)
        {
            if (label == null)
                return;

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

        private void UpdateActionBar()
        {
            ReplayProjectedItem sel = GetSelectedItem();

            if (sel == null)
            {
                SetText(_detailText, "Select a replay to view details.");
                _playBtn.interactable = false;
                _exportBtn.gameObject.SetActive(false);
                _deleteBtn.gameObject.SetActive(true);
                _deleteBtn.interactable = false;
                _confirmDeleteBtn.gameObject.SetActive(false);
                _cancelDeleteBtn.gameObject.SetActive(false);
                return;
            }

            int segCount = sel.Source != null && sel.Source.Manifest != null && sel.Source.Manifest.segments != null
                ? sel.Source.Manifest.segments.Count
                : 0;

            var parts = new List<string>(5);
            parts.Add("Runner: " + (sel.PlayerName ?? "Player"));
            if (!string.IsNullOrEmpty(sel.LevelDisplayName))
                parts.Add("Level: " + sel.LevelDisplayName);
            parts.Add("Time: " + TwrFormat.FormatDurationMs(sel.DisplayDurationMs));
            string shortCategory = UiUtil.FormatCategoryTagsShort(sel.CategoryKey);
            string fullCategory = UiUtil.FormatCategoryTagsFull(sel.CategoryKey);
            string categoryDisplay = string.Equals(shortCategory, fullCategory, StringComparison.Ordinal)
                ? shortCategory
                : shortCategory + " (" + fullCategory + ")";
            parts.Add("Category: " + categoryDisplay);
            parts.Add("Segments: " + segCount);

            string line1 = string.Join("   |   ", parts.ToArray());
            string dateStr = !string.IsNullOrEmpty(sel.FormattedDate) ? sel.FormattedDate : UiUtil.FormatDateShort(sel.CreatedUtc);
            string line2 = "Date: " + dateStr;
            if (sel.Source != null && !string.IsNullOrEmpty(sel.Source.FilePath))
                line2 += "   |   " + Path.GetFileName(sel.Source.FilePath);
            if (sel.CanExportSingleLevel)
                line2 += "   |   Projected from a multi-level replay";
            if (!sel.IsValid && sel.InvalidReasons != null && sel.InvalidReasons.Length > 0)
                line2 += "\nInvalid reasons: " + string.Join(", ", sel.InvalidReasons);

            SetText(_detailText, line1 + "\n" + line2);

            _playBtn.interactable = true;
            _exportBtn.gameObject.SetActive(sel.CanExportSingleLevel);
            _exportBtn.interactable = sel.CanExportSingleLevel;

            if (_confirmDeleteOpen)
            {
                _deleteBtn.gameObject.SetActive(false);
                _confirmDeleteBtn.gameObject.SetActive(true);
                _cancelDeleteBtn.gameObject.SetActive(true);
                SetText(_statusText, "Delete this .twr file permanently?");
            }
            else
            {
                _deleteBtn.gameObject.SetActive(true);
                _deleteBtn.interactable = true;
                _confirmDeleteBtn.gameObject.SetActive(false);
                _cancelDeleteBtn.gameObject.SetActive(false);
            }
        }

        private void OnPlayClicked()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            if (sel == null || ReplayPlaybackManager.Instance == null)
                return;

            string err;
            bool ok = sel.SegmentIndex >= 0
                ? ReplayPlaybackManager.Instance.StartSingleLevel(sel.Source, sel.SegmentIndex, out err)
                : ReplayPlaybackManager.Instance.StartMultiLevel(sel.Source, out err);

            if (!ok)
                SetText(_statusText, "Failed to launch replay: " + (err ?? "unknown"));
        }

        private void OnExportClicked()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            if (sel == null || !sel.CanExportSingleLevel)
                return;

            string exportedPath;
            string err;
            if (ReplayLibrary.Instance.ExportSingleLevel(sel, out exportedPath, out err))
                SetText(_statusText, "Exported single-level replay: " + Path.GetFileName(exportedPath));
            else
                SetText(_statusText, "Export failed: " + (err ?? "unknown"));
        }

        private void OnConfirmDeleteClicked()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            _confirmDeleteOpen = false;
            if (sel == null)
                return;

            string err;
            if (ReplayLibrary.Instance.DeleteReplay(sel.Source, out err))
                SetText(_statusText, "Deleted replay file.");
            else
                SetText(_statusText, "Delete failed: " + (err ?? "unknown"));
        }

        private void OnOpenFolderClicked()
        {
            string err;
            if (UiUtil.OpenDirectory(ConfigService.Instance.ResolveReplaysDirectory(), out err))
                SetText(_statusText, "Opened replays folder.");
            else
                SetText(_statusText, "Failed to open folder: " + (err ?? "unknown"));
        }

        private void OnRefreshClicked()
        {
            ReplayLibrary.Instance.Refresh();
            SetText(_statusText, "Loaded " + ReplayLibrary.Instance.AllEntries.Count + " replay file(s).");
        }

        private void CycleTagFilter()
        {
            ReplayBrowseFilter.CycleTagFilter();
        }

        private void ToggleSortMode()
        {
            ReplayBrowseFilter.ToggleSortMode();
        }

        private ReplayProjectedItem GetSelectedItem()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _currentItems.Count)
                return null;
            return _currentItems[_selectedIndex];
        }

        private static Color GetRowColor(ReplayProjectedItem item, bool selected)
        {
            if (selected)
                return new Color(0f, 0f, 0f, 0.65f);
            if (!item.IsValid)
                return new Color(0.95f, 0.68f, 0.68f, 0.28f);
            return new Color(1f, 1f, 1f, 0.22f);
        }

        private static string GetCategoryDisplayName(ReplayBrowseCategory cat)
        {
            switch (cat)
            {
                case ReplayBrowseCategory.AnyPercent: return "Any%";
                case ReplayBrowseCategory.SteamPercent: return "Steam%";
                case ReplayBrowseCategory.DarkPercent: return "Dark%";
                case ReplayBrowseCategory.AztecPercent: return "Aztec%";
                case ReplayBrowseCategory.Misc: return "Misc";
                case ReplayBrowseCategory.Invalid: return "Invalid";
                default: return "Single Level";
            }
        }

        private static void SetText(TextMeshProUGUI tmp, string text)
        {
            if (tmp == null || !tmp)
                return;
            tmp.text = text ?? "";
            UiUtil.EnsureFontForText(tmp);
        }
    }
}
