using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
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

        private bool _built;
        private bool _subscribed;

        // Current view state
        private bool _viewingSingleLevel;
        private ReplayBrowseCategory _activeCategory = ReplayBrowseCategory.AnyPercent;
        private string _activeLevelKey;
        private string _tagFilter = "All";
        private ReplaySortMode _sortMode = ReplaySortMode.FastestTime;
        private List<ReplayProjectedItem> _currentItems = new List<ReplayProjectedItem>();
        private int _selectedIndex = -1;
        private float _lastClickTime = -10f;
        private int _lastClickedIndex = -1;
        private bool _confirmDeleteOpen;

        // Cached UI references
        private TextMeshProUGUI _tagFilterLabel;
        private TextMeshProUGUI _sortLabel;

        private RectTransform _categoryContent;
        private RectTransform _listContent;
        private TextMeshProUGUI _emptyListText;

        private TextMeshProUGUI _detailText;
        private TextMeshProUGUI _statusText;
        private Button _playBtn;
        private Button _exportBtn;
        private Button _deleteBtn;
        private Button _confirmDeleteBtn;
        private Button _cancelDeleteBtn;

        private struct SidebarButtonVisual
        {
            public Button Button;
            public TextMeshProUGUI Label;
            public bool IsSingleLevel;
            public ReplayBrowseCategory Category;
            public string LevelKey;
        }

        private struct RowVisual
        {
            public Button Button;
            public TextMeshProUGUI Runner;
            public TextMeshProUGUI Time;
            public TextMeshProUGUI Tag;
            public TextMeshProUGUI Date;
            public TextMeshProUGUI Status;
        }

        private readonly List<SidebarButtonVisual> _sidebarButtons = new List<SidebarButtonVisual>();
        private readonly List<RowVisual> _rows = new List<RowVisual>();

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
            Subscribe();
            _confirmDeleteOpen = false;
            ReplayLibrary.Instance.Refresh();
            RebuildAll();
        }

        public override void OnLostFocus()
        {
            base.OnLostFocus();
            Unsubscribe();
            _confirmDeleteOpen = false;
        }

        private void OnDestroy()
        {
            Unsubscribe();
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
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            ReplayLibrary.Instance.LibraryChanged -= OnLibraryChanged;
        }

        private void OnLibraryChanged()
        {
            if (!_built || !gameObject.activeInHierarchy)
                return;
            RebuildAll();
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
            titleText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            Button tagBtn = UiUtil.CreateNativeButton("TagFilterBtn", bar.transform, "", 19f, out _tagFilterLabel, TextAlignmentOptions.Center, true);
            tagBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 175f;
            tagBtn.onClick.AddListener(CycleTagFilter);

            Button sortBtn = UiUtil.CreateNativeButton("SortBtn", bar.transform, "", 19f, out _sortLabel, TextAlignmentOptions.Center, true);
            sortBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 170f;
            sortBtn.onClick.AddListener(ToggleSortMode);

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
            ScrollRect catScroll = UiUtil.CreateVerticalScrollView(
                "CategoriesScroll",
                body.transform,
                new Color(0f, 0f, 0f, 0.22f),
                4f,
                new RectOffset(6, 6, 6, 6),
                out _categoryContent);
            var catLe = catScroll.gameObject.AddComponent<LayoutElement>();
            catLe.preferredWidth = 250f;
            catLe.minWidth = 220f;

            // Right column: Header + List + Detail/Action Bar
            GameObject rightCol = UiUtil.NewUiObject("RightColumn", body.transform);
            rightCol.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var rvlg = rightCol.AddComponent<VerticalLayoutGroup>();
            rvlg.spacing = 6f;
            rvlg.childAlignment = TextAnchor.UpperCenter;
            rvlg.childForceExpandWidth = true;
            rvlg.childForceExpandHeight = false;

            BuildListHeader(rightCol.transform);

            ScrollRect listScroll = UiUtil.CreateVerticalScrollView(
                "ReplayListScroll",
                rightCol.transform,
                new Color(0f, 0f, 0f, 0.22f),
                3f,
                new RectOffset(4, 4, 4, 4),
                out _listContent);
            listScroll.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;

            _emptyListText = UiUtil.CreateLabel("EmptyText", _listContent, "", 18f,
                new Color(1f, 1f, 1f, 0.72f), TextAlignmentOptions.Center);
            _emptyListText.gameObject.AddComponent<LayoutElement>().preferredHeight = 60f;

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
            le.minHeight = 30f;
            le.preferredHeight = 30f;
            le.flexibleHeight = 0f;

            var hlg = hdr.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(10, 10, 2, 2);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            Color hdrColor = new Color(1f, 1f, 1f, 0.90f);
            TextMeshProUGUI colRunner = UiUtil.CreateLabel("ColRunner", hdr.transform, "Runner", 15f, hdrColor, TextAlignmentOptions.Left, true);
            colRunner.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            TextMeshProUGUI colTime = UiUtil.CreateLabel("ColTime", hdr.transform, "Time", 15f, hdrColor, TextAlignmentOptions.Right, true);
            colTime.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            TextMeshProUGUI colTag = UiUtil.CreateLabel("ColTag", hdr.transform, "Category", 15f, hdrColor, TextAlignmentOptions.Center, true);
            colTag.gameObject.AddComponent<LayoutElement>().preferredWidth = 120f;

            TextMeshProUGUI colDate = UiUtil.CreateLabel("ColDate", hdr.transform, "Date", 15f, hdrColor, TextAlignmentOptions.Center, true);
            colDate.gameObject.AddComponent<LayoutElement>().preferredWidth = 155f;

            TextMeshProUGUI colStatus = UiUtil.CreateLabel("ColStatus", hdr.transform, "Status", 15f, hdrColor, TextAlignmentOptions.Center, true);
            colStatus.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;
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
                _confirmDeleteOpen = false;
                UpdateActionBar();
            });

            _statusText = UiUtil.CreateLabel("StatusText", actionRow.transform, "", 14f,
                new Color(1f, 0.90f, 0.55f, 1f), TextAlignmentOptions.Right);
            _statusText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        private void RefreshFilterButtons()
        {
            string tagText = _tagFilter == "All" ? "All" : _tagFilter;
            SetText(_tagFilterLabel, "Tag: " + tagText);
            string sortText = _sortMode == ReplaySortMode.FastestTime ? "Fastest" : "Newest";
            SetText(_sortLabel, "Sort: " + sortText);
        }

        private void RebuildAll()
        {
            ValidateTagFilter();
            RefreshFilterButtons();
            RebuildCategorySidebar();
            RebuildReplayList();
            UpdateActionBar();
        }

        private void ValidateTagFilter()
        {
            if (_tagFilter == "All")
                return;
            List<string> tags = ReplayLibrary.Instance.GetAvailableTagCategories();
            for (int i = 0; i < tags.Count; i++)
            {
                if (string.Equals(tags[i], _tagFilter, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            _tagFilter = "All";
        }

        private void RebuildCategorySidebar()
        {
            for (int i = _categoryContent.childCount - 1; i >= 0; i--)
            {
                GameObject childGo = _categoryContent.GetChild(i).gameObject;
                childGo.SetActive(false);
                Destroy(childGo);
            }
            _sidebarButtons.Clear();

            ReplayLibrary lib = ReplayLibrary.Instance;

            AddSidebarHeader("Multi-Level");
            for (int i = 0; i < MultiLevelCategories.Length; i++)
            {
                ReplayBrowseCategory cat = MultiLevelCategories[i];
                int count = lib.GetCategoryCount(cat);
                bool active = !_viewingSingleLevel && _activeCategory == cat;
                string label = GetCategoryDisplayName(cat) + "  (" + count + ")";
                AddSidebarButton(label, active, false, cat, null, () =>
                {
                    _viewingSingleLevel = false;
                    _activeCategory = cat;
                    _confirmDeleteOpen = false;
                    _selectedIndex = -1;
                    UpdateSidebarHighlights();
                    RebuildReplayList();
                    UpdateActionBar();
                });
            }

            AddSidebarHeader("Single-Level");
            List<SingleLevelCatalogEntry> levels = lib.GetSingleLevelEntries();
            if (levels.Count == 0)
            {
                TextMeshProUGUI empty = UiUtil.CreateLabel("EmptyIl", _categoryContent,
                    "No single-level replays available yet.", 14f, new Color(1f, 1f, 1f, 0.65f));
                empty.enableWordWrapping = true;
                empty.gameObject.AddComponent<LayoutElement>().preferredHeight = 40f;
            }
            else
            {
                for (int i = 0; i < levels.Count; i++)
                {
                    SingleLevelCatalogEntry entry = levels[i];
                    bool active = _viewingSingleLevel &&
                                  string.Equals(_activeLevelKey, entry.LevelKey, StringComparison.OrdinalIgnoreCase);
                    string label = entry.DisplayName + "  (" + entry.Count + ")";
                    string capturedKey = entry.LevelKey;
                    AddSidebarButton(label, active, true, ReplayBrowseCategory.SingleLevel, capturedKey, () =>
                    {
                        _viewingSingleLevel = true;
                        _activeLevelKey = capturedKey;
                        _confirmDeleteOpen = false;
                        _selectedIndex = -1;
                        UpdateSidebarHighlights();
                        RebuildReplayList();
                        UpdateActionBar();
                    });
                }
            }
        }

        private void AddSidebarHeader(string text)
        {
            TextMeshProUGUI hdr = UiUtil.CreateLabel("CatSection", _categoryContent, text, 14f,
                new Color(1f, 1f, 1f, 0.86f), TextAlignmentOptions.Left, true);
            hdr.gameObject.AddComponent<LayoutElement>().preferredHeight = 26f;
        }

        private void AddSidebarButton(
            string text,
            bool active,
            bool isSingleLevel,
            ReplayBrowseCategory category,
            string levelKey,
            Action onClick)
        {
            TextMeshProUGUI lbl;
            Button btn = UiUtil.CreateNativeButton("CatBtn", _categoryContent, text, 18f,
                out lbl, TextAlignmentOptions.Left, true, active);
            btn.gameObject.AddComponent<LayoutElement>().preferredHeight = 32f;
            btn.onClick.AddListener(() => onClick());
            _sidebarButtons.Add(new SidebarButtonVisual
            {
                Button = btn,
                Label = lbl,
                IsSingleLevel = isSingleLevel,
                Category = category,
                LevelKey = levelKey
            });
        }

        private void UpdateSidebarHighlights()
        {
            for (int i = 0; i < _sidebarButtons.Count; i++)
            {
                SidebarButtonVisual sb = _sidebarButtons[i];
                bool active = sb.IsSingleLevel
                    ? (_viewingSingleLevel && string.Equals(_activeLevelKey, sb.LevelKey, StringComparison.OrdinalIgnoreCase))
                    : (!_viewingSingleLevel && _activeCategory == sb.Category);
                UiUtil.ApplyNativeButtonState(sb.Button, sb.Label, active, false);
            }
        }

        private void RebuildReplayList()
        {
            for (int i = _listContent.childCount - 1; i >= 0; i--)
            {
                Transform child = _listContent.GetChild(i);
                if (child != null && child.gameObject != _emptyListText.gameObject)
                {
                    child.gameObject.SetActive(false);
                    Destroy(child.gameObject);
                }
            }
            _rows.Clear();

            ReplayLibrary lib = ReplayLibrary.Instance;

            _currentItems = _viewingSingleLevel
                ? lib.GetSingleLevelItems(_activeLevelKey, _tagFilter, _sortMode)
                : lib.GetCategoryItems(_activeCategory, _tagFilter, _sortMode);

            if (_currentItems.Count == 0)
            {
                _selectedIndex = -1;
                _emptyListText.gameObject.SetActive(true);
                SetText(_emptyListText, "No replays found in this category.");
                return;
            }

            _emptyListText.gameObject.SetActive(false);
            if (_selectedIndex < 0 || _selectedIndex >= _currentItems.Count)
                _selectedIndex = 0;

            for (int i = 0; i < _currentItems.Count; i++)
            {
                ReplayProjectedItem item = _currentItems[i];
                bool selected = (i == _selectedIndex);
                _rows.Add(CreateReplayRow(item, i, selected));
            }
        }

        private RowVisual CreateReplayRow(ReplayProjectedItem item, int index, bool selected)
        {
            Color bg = GetRowColor(item, selected);
            TextMeshProUGUI dummy;
            Button btn = UiUtil.CreateStyledButton("Row_" + index, _listContent, "", 15f, bg, Color.white, out dummy);
            dummy.gameObject.SetActive(false);

            var le = btn.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 36f;
            le.preferredHeight = 36f;
            le.flexibleHeight = 0f;

            var hlg = btn.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(10, 10, 2, 2);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            string runner = !string.IsNullOrEmpty(item.PlayerName) ? item.PlayerName : "Player";
            TextMeshProUGUI runnerLbl = UiUtil.CreateLabel("Runner", btn.transform, runner, 18f,
                Color.white, TextAlignmentOptions.Left, true);
            runnerLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            string timeStr = TwrFormat.FormatDurationMs(item.DisplayDurationMs);
            TextMeshProUGUI timeLbl = UiUtil.CreateLabel("Time", btn.transform, timeStr, 18f,
                Color.white, TextAlignmentOptions.Right, true);
            timeLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            string tagStr = !string.IsNullOrEmpty(item.CategoryKey) ? item.CategoryKey : "Any";
            TextMeshProUGUI tagLbl = UiUtil.CreateLabel("Tag", btn.transform, tagStr, 16f,
                Color.white, TextAlignmentOptions.Center, true);
            tagLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 120f;

            string dateStr = UiUtil.FormatDateShort(item.CreatedUtc);
            TextMeshProUGUI dateLbl = UiUtil.CreateLabel("Date", btn.transform, dateStr, 15f,
                Color.white, TextAlignmentOptions.Center, true);
            dateLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 155f;

            string statusStr = !item.IsValid ? "INVALID" : (item.IsPbBadge ? "PB" : "Valid");
            TextMeshProUGUI statusLbl = UiUtil.CreateLabel("Status", btn.transform, statusStr, 16f,
                Color.white, TextAlignmentOptions.Center, true);
            statusLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            var visual = new RowVisual
            {
                Button = btn,
                Runner = runnerLbl,
                Time = timeLbl,
                Tag = tagLbl,
                Date = dateLbl,
                Status = statusLbl
            };
            ApplyRowColors(visual, item, selected, true);

            int capturedIdx = index;
            btn.onClick.AddListener(() => OnRowClicked(capturedIdx));
            return visual;
        }

        private void OnRowClicked(int index)
        {
            float now = Time.unscaledTime;
            bool doubleClick = (index == _lastClickedIndex && (now - _lastClickTime) < 0.35f);
            _lastClickTime = now;
            _lastClickedIndex = index;

            _selectedIndex = index;
            _confirmDeleteOpen = false;
            UpdateRowHighlights();
            UpdateActionBar();

            if (doubleClick)
                OnPlayClicked();
        }

        private void UpdateRowHighlights()
        {
            for (int i = 0; i < _rows.Count && i < _currentItems.Count; i++)
            {
                ApplyRowColors(_rows[i], _currentItems[i], i == _selectedIndex, false);
            }
        }

        private static void ApplyRowColors(RowVisual row, ReplayProjectedItem item, bool selected, bool instant)
        {
            const float fadeDuration = 0.14f;
            float dur = instant ? 0f : fadeDuration;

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
                colors.fadeDuration = fadeDuration;
                row.Button.colors = colors;
                if (instant && row.Button.targetGraphic != null)
                    row.Button.targetGraphic.CrossFadeColor(bg, 0f, true, true);
            }

            if (selected)
            {
                row.Runner.CrossFadeColor(Color.white, dur, true, true);
                row.Time.CrossFadeColor(new Color(1f, 0.90f, 0.55f, 1f), dur, true, true);
                row.Tag.CrossFadeColor(new Color(0.88f, 0.90f, 0.94f, 1f), dur, true, true);
                row.Date.CrossFadeColor(new Color(0.78f, 0.82f, 0.88f, 1f), dur, true, true);
                if (!item.IsValid)
                    row.Status.CrossFadeColor(new Color(1f, 0.45f, 0.45f, 1f), dur, true, true);
                else if (item.IsPbBadge)
                    row.Status.CrossFadeColor(new Color(0.45f, 1f, 0.60f, 1f), dur, true, true);
                else
                    row.Status.CrossFadeColor(new Color(0.80f, 0.92f, 0.84f, 1f), dur, true, true);
            }
            else
            {
                row.Runner.CrossFadeColor(Color.black, dur, true, true);
                row.Time.CrossFadeColor(new Color(0.10f, 0.10f, 0.10f, 1f), dur, true, true);
                row.Tag.CrossFadeColor(new Color(0.12f, 0.12f, 0.12f, 0.92f), dur, true, true);
                row.Date.CrossFadeColor(new Color(0.15f, 0.15f, 0.15f, 0.88f), dur, true, true);
                if (!item.IsValid)
                    row.Status.CrossFadeColor(new Color(0.65f, 0.05f, 0.08f, 1f), dur, true, true);
                else if (item.IsPbBadge)
                    row.Status.CrossFadeColor(new Color(0.04f, 0.42f, 0.14f, 1f), dur, true, true);
                else
                    row.Status.CrossFadeColor(new Color(0.14f, 0.24f, 0.16f, 0.95f), dur, true, true);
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
            parts.Add("Category: " + (sel.CategoryKey ?? "Any"));
            parts.Add("Segments: " + segCount);

            string line1 = string.Join("   |   ", parts.ToArray());
            string line2 = "Date: " + UiUtil.FormatDateShort(sel.CreatedUtc);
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
            var options = new List<string>();
            options.Add("All");
            options.AddRange(ReplayLibrary.Instance.GetAvailableTagCategories());

            int idx = 0;
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i], _tagFilter, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            _tagFilter = options[(idx + 1) % options.Count];
            _selectedIndex = -1;
            _confirmDeleteOpen = false;
            RebuildAll();
        }

        private void ToggleSortMode()
        {
            _sortMode = _sortMode == ReplaySortMode.FastestTime
                ? ReplaySortMode.NewestDate
                : ReplaySortMode.FastestTime;
            _selectedIndex = -1;
            _confirmDeleteOpen = false;
            RebuildAll();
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
