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
        private TextMeshProUGUI _titleText;
        private TextMeshProUGUI _tagFilterLabel;
        private TextMeshProUGUI _sortLabel;
        private TextMeshProUGUI _openFolderLabel;
        private TextMeshProUGUI _refreshLabel;
        private TextMeshProUGUI _backLabel;

        private TextMeshProUGUI _colRunnerText;
        private TextMeshProUGUI _colTimeText;
        private TextMeshProUGUI _colTagText;
        private TextMeshProUGUI _colDateText;
        private TextMeshProUGUI _colStatusText;

        private RectTransform _categoryContent;
        private RectTransform _listContent;
        private TextMeshProUGUI _emptyListText;

        private TextMeshProUGUI _detailText;
        private TextMeshProUGUI _statusText;
        private Button _playBtn;
        private TextMeshProUGUI _playLabel;
        private Button _exportBtn;
        private TextMeshProUGUI _exportLabel;
        private Button _deleteBtn;
        private TextMeshProUGUI _deleteLabel;
        private Button _confirmDeleteBtn;
        private TextMeshProUGUI _confirmDeleteLabel;
        private Button _cancelDeleteBtn;
        private TextMeshProUGUI _cancelDeleteLabel;

        private readonly List<Button> _rowButtons = new List<Button>();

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
            RefreshStaticLabels();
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
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            ReplayLibrary.Instance.LibraryChanged -= OnLibraryChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLibraryChanged()
        {
            if (!_built || !gameObject.activeInHierarchy)
                return;
            RebuildAll();
        }

        private void OnLanguageChanged()
        {
            if (!_built)
                return;
            RefreshStaticLabels();
            RebuildAll();
        }

        private void BuildOnce()
        {
            if (_built)
                return;
            _built = true;

            RectTransform root = GetComponent<RectTransform>();
            UiUtil.Stretch(root);

            // Card container
            GameObject card = UiUtil.NewUiObject("Card", transform);
            RectTransform cardRt = card.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.04f, 0.06f);
            cardRt.anchorMax = new Vector2(0.96f, 0.94f);
            cardRt.offsetMin = Vector2.zero;
            cardRt.offsetMax = Vector2.zero;

            var cardBg = card.AddComponent<RawImage>();
            cardBg.texture = Texture2D.whiteTexture;
            cardBg.color = new Color(0.05f, 0.07f, 0.11f, 0.88f);
            cardBg.raycastTarget = true;

            var cardVlg = card.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(14, 14, 12, 12);
            cardVlg.spacing = 8f;
            cardVlg.childAlignment = TextAnchor.UpperCenter;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            BuildHeader(card.transform);
            BuildBody(card.transform);
            RefreshStaticLabels();
        }

        private void BuildHeader(Transform parent)
        {
            GameObject bar = UiUtil.NewUiObject("HeaderBar", parent);
            var barLe = bar.AddComponent<LayoutElement>();
            barLe.minHeight = 40f;
            barLe.preferredHeight = 40f;
            barLe.flexibleHeight = 0f;

            var hlg = bar.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            _titleText = UiUtil.CreateLabel("Title", bar.transform, "", 30f, Color.white, TextAlignmentOptions.Left, true);
            _titleText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            Button tagBtn = UiUtil.CreateStyledButton("TagFilterBtn", bar.transform, "", 16f,
                new Color(0.16f, 0.22f, 0.30f, 0.95f), Color.white, out _tagFilterLabel);
            tagBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 175f;
            tagBtn.onClick.AddListener(CycleTagFilter);

            Button sortBtn = UiUtil.CreateStyledButton("SortBtn", bar.transform, "", 16f,
                new Color(0.16f, 0.22f, 0.30f, 0.95f), Color.white, out _sortLabel);
            sortBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 170f;
            sortBtn.onClick.AddListener(ToggleSortMode);

            Button openBtn = UiUtil.CreateStyledButton("OpenFolderBtn", bar.transform, "", 16f,
                new Color(0.18f, 0.24f, 0.32f, 0.95f), Color.white, out _openFolderLabel);
            openBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 136f;
            openBtn.onClick.AddListener(OnOpenFolderClicked);

            Button refreshBtn = UiUtil.CreateStyledButton("RefreshBtn", bar.transform, "", 16f,
                new Color(0.18f, 0.24f, 0.32f, 0.95f), Color.white, out _refreshLabel);
            refreshBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 104f;
            refreshBtn.onClick.AddListener(OnRefreshClicked);

            Button backBtn = UiUtil.CreateStyledButton("BackBtn", bar.transform, "", 16f,
                new Color(0.28f, 0.20f, 0.22f, 0.95f), Color.white, out _backLabel);
            backBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 96f;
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
                new Color(0f, 0f, 0f, 0.30f),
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
                new Color(0f, 0f, 0f, 0.26f),
                3f,
                new RectOffset(4, 4, 4, 4),
                out _listContent);
            listScroll.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;

            _emptyListText = UiUtil.CreateLabel("EmptyText", _listContent, "", 18f,
                new Color(0.75f, 0.80f, 0.88f, 0.85f), TextAlignmentOptions.Center);
            _emptyListText.gameObject.AddComponent<LayoutElement>().preferredHeight = 60f;

            BuildDetailAndActions(rightCol.transform);
        }

        private void BuildListHeader(Transform parent)
        {
            GameObject hdr = UiUtil.NewUiObject("ListHeader", parent);
            var bg = hdr.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = new Color(0.12f, 0.16f, 0.22f, 0.90f);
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

            Color hdrColor = new Color(0.78f, 0.86f, 0.96f, 1f);
            _colRunnerText = UiUtil.CreateLabel("ColRunner", hdr.transform, "", 15f, hdrColor, TextAlignmentOptions.Left, true);
            _colRunnerText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _colTimeText = UiUtil.CreateLabel("ColTime", hdr.transform, "", 15f, hdrColor, TextAlignmentOptions.Right, true);
            _colTimeText.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            _colTagText = UiUtil.CreateLabel("ColTag", hdr.transform, "", 15f, hdrColor, TextAlignmentOptions.Center, true);
            _colTagText.gameObject.AddComponent<LayoutElement>().preferredWidth = 120f;

            _colDateText = UiUtil.CreateLabel("ColDate", hdr.transform, "", 15f, hdrColor, TextAlignmentOptions.Center, true);
            _colDateText.gameObject.AddComponent<LayoutElement>().preferredWidth = 155f;

            _colStatusText = UiUtil.CreateLabel("ColStatus", hdr.transform, "", 15f, hdrColor, TextAlignmentOptions.Center, true);
            _colStatusText.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;
        }

        private void BuildDetailAndActions(Transform parent)
        {
            GameObject box = UiUtil.NewUiObject("DetailBox", parent);
            var bg = box.AddComponent<RawImage>();
            bg.texture = Texture2D.whiteTexture;
            bg.color = new Color(0.08f, 0.11f, 0.16f, 0.92f);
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
                new Color(0.90f, 0.94f, 0.99f, 1f), TextAlignmentOptions.TopLeft);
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

            _playBtn = UiUtil.CreateStyledButton("PlayBtn", actionRow.transform, "", 16f,
                new Color(0.18f, 0.48f, 0.78f, 0.96f), Color.white, out _playLabel, TextAlignmentOptions.Center, true);
            _playBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 116f;
            _playBtn.onClick.AddListener(OnPlayClicked);

            _exportBtn = UiUtil.CreateStyledButton("ExportBtn", actionRow.transform, "", 15f,
                new Color(0.20f, 0.42f, 0.34f, 0.95f), Color.white, out _exportLabel);
            _exportBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 176f;
            _exportBtn.onClick.AddListener(OnExportClicked);

            _deleteBtn = UiUtil.CreateStyledButton("DeleteBtn", actionRow.transform, "", 15f,
                new Color(0.50f, 0.18f, 0.18f, 0.95f), Color.white, out _deleteLabel);
            _deleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 104f;
            _deleteBtn.onClick.AddListener(() =>
            {
                _confirmDeleteOpen = true;
                UpdateActionBar();
            });

            _confirmDeleteBtn = UiUtil.CreateStyledButton("ConfirmDeleteBtn", actionRow.transform, "", 15f,
                new Color(0.72f, 0.16f, 0.16f, 0.98f), Color.white, out _confirmDeleteLabel, TextAlignmentOptions.Center, true);
            _confirmDeleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 148f;
            _confirmDeleteBtn.onClick.AddListener(OnConfirmDeleteClicked);

            _cancelDeleteBtn = UiUtil.CreateStyledButton("CancelDeleteBtn", actionRow.transform, "", 15f,
                new Color(0.24f, 0.28f, 0.34f, 0.95f), Color.white, out _cancelDeleteLabel);
            _cancelDeleteBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 100f;
            _cancelDeleteBtn.onClick.AddListener(() =>
            {
                _confirmDeleteOpen = false;
                UpdateActionBar();
            });

            _statusText = UiUtil.CreateLabel("StatusText", actionRow.transform, "", 14f,
                new Color(1f, 0.88f, 0.55f, 1f), TextAlignmentOptions.Right);
            _statusText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        private void RefreshStaticLabels()
        {
            LocalizationService loc = LocalizationService.Instance;
            SetText(_titleText, loc.Get("RM_TITLE"));
            SetText(_openFolderLabel, loc.Get("RM_BTN_OPEN_FOLDER"));
            SetText(_refreshLabel, loc.Get("RM_BTN_REFRESH"));
            SetText(_backLabel, loc.Get("RM_BTN_BACK"));

            SetText(_colRunnerText, loc.Get("RM_COL_RUNNER"));
            SetText(_colTimeText, loc.Get("RM_COL_TIME"));
            SetText(_colTagText, loc.Get("RM_COL_TAG"));
            SetText(_colDateText, loc.Get("RM_COL_DATE"));
            SetText(_colStatusText, loc.Get("RM_COL_STATUS"));

            SetText(_playLabel, loc.Get("RM_BTN_PLAY"));
            SetText(_exportLabel, loc.Get("RM_BTN_EXPORT"));
            SetText(_deleteLabel, loc.Get("RM_BTN_DELETE"));
            SetText(_confirmDeleteLabel, loc.Get("RM_BTN_CONFIRM_DELETE"));
            SetText(_cancelDeleteLabel, loc.Get("RM_BTN_CANCEL"));

            RefreshFilterButtons();
        }

        private void RefreshFilterButtons()
        {
            LocalizationService loc = LocalizationService.Instance;
            string tagText = _tagFilter == "All" ? loc.Get("RM_FILTER_ALL") : _tagFilter;
            SetText(_tagFilterLabel, loc.Get("RM_FILTER_TAG") + " " + tagText);
            string sortText = _sortMode == ReplaySortMode.FastestTime
                ? loc.Get("RM_SORT_FASTEST")
                : loc.Get("RM_SORT_NEWEST");
            SetText(_sortLabel, loc.Get("RM_SORT_LABEL") + " " + sortText);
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
                Destroy(_categoryContent.GetChild(i).gameObject);

            LocalizationService loc = LocalizationService.Instance;
            ReplayLibrary lib = ReplayLibrary.Instance;

            AddSidebarHeader(loc.Get("RM_CAT_ML_HEADER"));
            for (int i = 0; i < MultiLevelCategories.Length; i++)
            {
                ReplayBrowseCategory cat = MultiLevelCategories[i];
                int count = lib.GetCategoryCount(cat);
                bool active = !_viewingSingleLevel && _activeCategory == cat;
                string label = GetCategoryDisplayName(cat, loc) + "  (" + count + ")";
                AddSidebarButton(label, active, () =>
                {
                    _viewingSingleLevel = false;
                    _activeCategory = cat;
                    _confirmDeleteOpen = false;
                    _selectedIndex = -1;
                    RebuildAll();
                });
            }

            AddSidebarHeader(loc.Get("RM_CAT_IL_HEADER"));
            List<SingleLevelCatalogEntry> levels = lib.GetSingleLevelEntries();
            if (levels.Count == 0)
            {
                TextMeshProUGUI empty = UiUtil.CreateLabel("EmptyIl", _categoryContent,
                    loc.Get("RM_EMPTY_SINGLE"), 14f, new Color(0.72f, 0.78f, 0.86f, 0.80f));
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
                    AddSidebarButton(label, active, () =>
                    {
                        _viewingSingleLevel = true;
                        _activeLevelKey = capturedKey;
                        _confirmDeleteOpen = false;
                        _selectedIndex = -1;
                        RebuildAll();
                    });
                }
            }
        }

        private void AddSidebarHeader(string text)
        {
            TextMeshProUGUI hdr = UiUtil.CreateLabel("CatSection", _categoryContent, text, 14f,
                new Color(0.68f, 0.82f, 0.98f, 1f), TextAlignmentOptions.Left, true);
            hdr.gameObject.AddComponent<LayoutElement>().preferredHeight = 26f;
        }

        private void AddSidebarButton(string text, bool active, Action onClick)
        {
            Color bg = active
                ? new Color(0.20f, 0.48f, 0.78f, 0.95f)
                : new Color(0.14f, 0.18f, 0.24f, 0.86f);
            TextMeshProUGUI lbl;
            Button btn = UiUtil.CreateStyledButton("CatBtn", _categoryContent, text, 15f, bg,
                Color.white, out lbl, TextAlignmentOptions.Left, active);
            btn.gameObject.AddComponent<LayoutElement>().preferredHeight = 32f;
            btn.onClick.AddListener(() => onClick());
        }

        private void RebuildReplayList()
        {
            for (int i = _listContent.childCount - 1; i >= 0; i--)
            {
                Transform child = _listContent.GetChild(i);
                if (child != null && child.gameObject != _emptyListText.gameObject)
                    Destroy(child.gameObject);
            }
            _rowButtons.Clear();

            LocalizationService loc = LocalizationService.Instance;
            ReplayLibrary lib = ReplayLibrary.Instance;

            _currentItems = _viewingSingleLevel
                ? lib.GetSingleLevelItems(_activeLevelKey, _tagFilter, _sortMode)
                : lib.GetCategoryItems(_activeCategory, _tagFilter, _sortMode);

            if (_currentItems.Count == 0)
            {
                _selectedIndex = -1;
                _emptyListText.gameObject.SetActive(true);
                SetText(_emptyListText, loc.Get("RM_EMPTY_CATEGORY"));
                return;
            }

            _emptyListText.gameObject.SetActive(false);
            if (_selectedIndex < 0 || _selectedIndex >= _currentItems.Count)
                _selectedIndex = 0;

            for (int i = 0; i < _currentItems.Count; i++)
            {
                ReplayProjectedItem item = _currentItems[i];
                bool selected = (i == _selectedIndex);
                Button rowBtn = CreateReplayRow(item, i, selected, loc);
                _rowButtons.Add(rowBtn);
            }
        }

        private Button CreateReplayRow(ReplayProjectedItem item, int index, bool selected, LocalizationService loc)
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
            TextMeshProUGUI runnerLbl = UiUtil.CreateLabel("Runner", btn.transform, runner, 15f, Color.white, TextAlignmentOptions.Left, true);
            runnerLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            string timeStr = TwrFormat.FormatDurationMs(item.DisplayDurationMs);
            TextMeshProUGUI timeLbl = UiUtil.CreateLabel("Time", btn.transform, timeStr, 15f,
                new Color(1f, 0.90f, 0.55f, 1f), TextAlignmentOptions.Right, true);
            timeLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            string tagStr = !string.IsNullOrEmpty(item.CategoryKey) ? item.CategoryKey : "Any";
            TextMeshProUGUI tagLbl = UiUtil.CreateLabel("Tag", btn.transform, tagStr, 14f,
                new Color(0.80f, 0.88f, 1f, 1f), TextAlignmentOptions.Center);
            tagLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 120f;

            string dateStr = UiUtil.FormatDateShort(item.CreatedUtc);
            TextMeshProUGUI dateLbl = UiUtil.CreateLabel("Date", btn.transform, dateStr, 13f,
                new Color(0.76f, 0.82f, 0.90f, 1f), TextAlignmentOptions.Center);
            dateLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 155f;

            string statusStr;
            Color statusColor;
            if (!item.IsValid)
            {
                statusStr = loc.Get("RM_BADGE_INVALID");
                statusColor = new Color(1f, 0.45f, 0.45f, 1f);
            }
            else if (item.IsPbBadge)
            {
                statusStr = loc.Get("RM_BADGE_PB");
                statusColor = new Color(0.45f, 1f, 0.60f, 1f);
            }
            else
            {
                statusStr = loc.Get("RM_BADGE_VALID");
                statusColor = new Color(0.72f, 0.88f, 0.78f, 0.90f);
            }

            TextMeshProUGUI statusLbl = UiUtil.CreateLabel("Status", btn.transform, statusStr, 14f, statusColor, TextAlignmentOptions.Center, true);
            statusLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 115f;

            int capturedIdx = index;
            btn.onClick.AddListener(() => OnRowClicked(capturedIdx));
            return btn;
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
            for (int i = 0; i < _rowButtons.Count && i < _currentItems.Count; i++)
            {
                UiUtil.SetButtonColor(_rowButtons[i], GetRowColor(_currentItems[i], i == _selectedIndex));
            }
        }

        private void UpdateActionBar()
        {
            LocalizationService loc = LocalizationService.Instance;
            ReplayProjectedItem sel = GetSelectedItem();

            if (sel == null)
            {
                SetText(_detailText, loc.Get("RM_DETAIL_NONE"));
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
            parts.Add(loc.Format("RM_DETAIL_RUNNER", sel.PlayerName ?? "Player"));
            if (!string.IsNullOrEmpty(sel.LevelDisplayName))
                parts.Add(loc.Format("RM_DETAIL_LEVEL", sel.LevelDisplayName));
            parts.Add(loc.Format("RM_DETAIL_TIME", TwrFormat.FormatDurationMs(sel.DisplayDurationMs)));
            parts.Add(loc.Format("RM_DETAIL_TAG", sel.CategoryKey ?? "Any"));
            parts.Add(loc.Format("RM_DETAIL_SEGMENTS", segCount));

            string line1 = string.Join("   |   ", parts.ToArray());
            string line2 = loc.Format("RM_DETAIL_DATE", UiUtil.FormatDateShort(sel.CreatedUtc));
            if (sel.Source != null && !string.IsNullOrEmpty(sel.Source.FilePath))
                line2 += "   |   " + Path.GetFileName(sel.Source.FilePath);
            if (sel.CanExportSingleLevel)
                line2 += "   |   " + loc.Get("RM_DETAIL_SOURCE_ML");
            if (!sel.IsValid && sel.InvalidReasons != null && sel.InvalidReasons.Length > 0)
                line2 += "\n" + loc.Format("RM_DETAIL_INVALID_REASONS", string.Join(", ", sel.InvalidReasons));

            SetText(_detailText, line1 + "\n" + line2);

            _playBtn.interactable = true;
            _exportBtn.gameObject.SetActive(sel.CanExportSingleLevel);
            _exportBtn.interactable = sel.CanExportSingleLevel;

            if (_confirmDeleteOpen)
            {
                _deleteBtn.gameObject.SetActive(false);
                _confirmDeleteBtn.gameObject.SetActive(true);
                _cancelDeleteBtn.gameObject.SetActive(true);
                SetText(_statusText, loc.Get("RM_STATUS_DELETE_CONFIRM"));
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
                SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_LAUNCH_FAILED", err ?? "unknown"));
        }

        private void OnExportClicked()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            if (sel == null || !sel.CanExportSingleLevel)
                return;

            string exportedPath;
            string err;
            if (ReplayLibrary.Instance.ExportSingleLevel(sel, out exportedPath, out err))
                SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_EXPORTED", Path.GetFileName(exportedPath)));
            else
                SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_EXPORT_FAILED", err ?? "unknown"));
        }

        private void OnConfirmDeleteClicked()
        {
            ReplayProjectedItem sel = GetSelectedItem();
            _confirmDeleteOpen = false;
            if (sel == null)
                return;

            string err;
            if (ReplayLibrary.Instance.DeleteReplay(sel.Source, out err))
                SetText(_statusText, LocalizationService.Instance.Get("RM_STATUS_DELETED"));
            else
                SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_DELETE_FAILED", err ?? "unknown"));
        }

        private void OnOpenFolderClicked()
        {
            string err;
            if (UiUtil.OpenDirectory(ConfigService.Instance.ResolveReplaysDirectory(), out err))
                SetText(_statusText, LocalizationService.Instance.Get("RM_STATUS_OPENED_FOLDER"));
            else
                SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_OPEN_FOLDER_FAILED", err ?? "unknown"));
        }

        private void OnRefreshClicked()
        {
            ReplayLibrary.Instance.Refresh();
            SetText(_statusText, LocalizationService.Instance.Format("RM_STATUS_REFRESHED", ReplayLibrary.Instance.AllEntries.Count));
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
                return new Color(0.22f, 0.44f, 0.72f, 0.94f);
            if (!item.IsValid)
                return new Color(0.26f, 0.11f, 0.13f, 0.80f);
            return new Color(0.11f, 0.15f, 0.21f, 0.80f);
        }

        private static string GetCategoryDisplayName(ReplayBrowseCategory cat, LocalizationService loc)
        {
            switch (cat)
            {
                case ReplayBrowseCategory.AnyPercent: return loc.Get("RM_CAT_ANY");
                case ReplayBrowseCategory.SteamPercent: return loc.Get("RM_CAT_STEAM");
                case ReplayBrowseCategory.DarkPercent: return loc.Get("RM_CAT_DARK");
                case ReplayBrowseCategory.AztecPercent: return loc.Get("RM_CAT_AZTEC");
                case ReplayBrowseCategory.Misc: return loc.Get("RM_CAT_MISC");
                case ReplayBrowseCategory.Invalid: return loc.Get("RM_CAT_INVALID");
                default: return loc.Get("RM_CAT_SINGLE");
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
