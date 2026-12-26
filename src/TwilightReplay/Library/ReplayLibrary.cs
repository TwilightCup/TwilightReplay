using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace TwilightReplay
{
    /// <summary>
    /// Scans <c>*.twr</c> manifests in the replays directory and projects single files
    /// into all applicable IL and ML browsing views (R5.1, R5.3).
    /// </summary>
    public sealed class ReplayLibrary
    {
        private static ReplayLibrary _instance;

        public static ReplayLibrary Instance
        {
            get
            {
                if (_instance == null)
                    _instance = new ReplayLibrary();
                return _instance;
            }
        }

        public event Action LibraryChanged;

        private readonly List<ReplayFileEntry> _entries = new List<ReplayFileEntry>();
        private readonly Dictionary<ReplayBrowseCategory, List<ReplayProjectedItem>> _byCategory =
            new Dictionary<ReplayBrowseCategory, List<ReplayProjectedItem>>();
        private readonly Dictionary<string, List<ReplayProjectedItem>> _byLevelKey =
            new Dictionary<string, List<ReplayProjectedItem>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SingleLevelCatalogEntry> _levelMeta =
            new Dictionary<string, SingleLevelCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _tagCategories = new List<string>();

        public IList<ReplayFileEntry> AllEntries
        {
            get { return _entries; }
        }

        /// <summary>
        /// Rescans all <c>*.twr</c> files in the configured replays directory using manifest-only reads.
        /// </summary>
        public void Refresh()
        {
            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            _entries.Clear();
            _byCategory.Clear();
            _byLevelKey.Clear();
            _levelMeta.Clear();
            _tagCategories.Clear();

            InitCategoryBucket(ReplayBrowseCategory.AnyPercent);
            InitCategoryBucket(ReplayBrowseCategory.SteamPercent);
            InitCategoryBucket(ReplayBrowseCategory.DarkPercent);
            InitCategoryBucket(ReplayBrowseCategory.AztecPercent);
            InitCategoryBucket(ReplayBrowseCategory.Misc);
            InitCategoryBucket(ReplayBrowseCategory.Invalid);
            InitCategoryBucket(ReplayBrowseCategory.SingleLevel);

            string dir = ConfigService.Instance.ResolveReplaysDirectory();
            if (!Directory.Exists(dir))
            {
                try
                {
                    Directory.CreateDirectory(dir);
                }
                catch
                {
                    RaiseLibraryChanged();
                    return;
                }
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.twr");
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to scan replays directory '" + dir + "': " + ex.Message);
                RaiseLibraryChanged();
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            long tAfterScan = debug ? Stopwatch.GetTimestamp() : 0L;
            int corruptCount = 0;

            var usedShortIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tagSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Length; i++)
            {
                string path = files[i];
                ReplayManifest manifest;
                string err;
                if (!TwrFormat.TryReadManifest(path, out manifest, out err))
                {
                    corruptCount++;
                    ReplayLog.Warn("TwilightReplay: skipping corrupt replay '" + Path.GetFileName(path) + "': " + err);
                    continue;
                }

                string shortId = AllocateShortId(manifest, path, usedShortIds);
                long createdTicks = ParseUtcTicks(manifest.createdUtc, path);

                var entry = new ReplayFileEntry
                {
                    FilePath = path,
                    ShortId = shortId,
                    Manifest = manifest,
                    CreatedUtcTicks = createdTicks
                };

                _entries.Add(entry);
                if (!string.IsNullOrEmpty(manifest.categoryKey))
                    tagSet.Add(manifest.categoryKey);

                ProjectEntry(entry);
            }

            _tagCategories.AddRange(tagSet);
            _tagCategories.Sort(StringComparer.OrdinalIgnoreCase);

            if (debug)
            {
                long tEnd = Stopwatch.GetTimestamp();
                double totalMs = ReplayLog.TicksToMs(tEnd - tStart);
                double scanMs = ReplayLog.TicksToMs(tAfterScan - tStart);
                double parseMs = ReplayLog.TicksToMs(tEnd - tAfterScan);
                double perFileMs = files.Length > 0 ? (parseMs / files.Length) : 0.0;
                int ilCount = GetCategoryCount(ReplayBrowseCategory.SingleLevel);
                double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Perf[LibraryRefresh] files={0} valid={1} corrupt={2} ilItems={3} levels={4} tags={5} | total={6:0.2}ms (dir={7:0.2}ms parse={8:0.2}ms avg={9:0.3}ms/file) heap={10:0.1}MB",
                    files.Length, _entries.Count, corruptCount, ilCount, _byLevelKey.Count, _tagCategories.Count,
                    totalMs, scanMs, parseMs, perFileMs, heapMb));
            }

            RaiseLibraryChanged();
        }

        /// <summary>
        /// Notifies the library that a new replay file was saved and rescans the directory.
        /// </summary>
        public void NotifySaved()
        {
            Refresh();
        }

        /// <summary>
        /// Returns projected replay items for a category, optionally filtered by HSRTimer <c>categoryKey</c>.
        /// </summary>
        public List<ReplayProjectedItem> GetCategoryItems(ReplayBrowseCategory category, string tagFilter, ReplaySortMode sort)
        {
            List<ReplayProjectedItem> source;
            if (!_byCategory.TryGetValue(category, out source))
                return new List<ReplayProjectedItem>();

            return FilterAndSort(source, tagFilter, sort);
        }

        public int GetCategoryCount(ReplayBrowseCategory category)
        {
            List<ReplayProjectedItem> list;
            return _byCategory.TryGetValue(category, out list) ? list.Count : 0;
        }

        /// <summary>
        /// Returns single-level replay items for the given <paramref name="levelKey"/>.
        /// </summary>
        public List<ReplayProjectedItem> GetSingleLevelItems(string levelKey, string tagFilter, ReplaySortMode sort)
        {
            if (string.IsNullOrEmpty(levelKey))
                return new List<ReplayProjectedItem>();

            List<ReplayProjectedItem> source;
            if (!_byLevelKey.TryGetValue(levelKey, out source))
                return new List<ReplayProjectedItem>();

            return FilterAndSort(source, tagFilter, sort);
        }

        /// <summary>
        /// Returns sorted single-level keys present in the library in canonical level order.
        /// </summary>
        public List<string> GetSingleLevelKeys()
        {
            List<SingleLevelCatalogEntry> entries = GetSingleLevelEntries();
            var keys = new List<string>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                keys.Add(entries[i].LevelKey);
            return keys;
        }

        /// <summary>
        /// Returns single-level catalog entries with display names and counts, sorted by
        /// game level order: BuiltIn (main dreams) -> EditorPick (extra dreams) -> Workshop (by numeric ID).
        /// </summary>
        public List<SingleLevelCatalogEntry> GetSingleLevelEntries()
        {
            var result = new List<SingleLevelCatalogEntry>(_byLevelKey.Count);
            foreach (KeyValuePair<string, List<ReplayProjectedItem>> kv in _byLevelKey)
            {
                SingleLevelCatalogEntry meta;
                if (_levelMeta.TryGetValue(kv.Key, out meta))
                {
                    result.Add(new SingleLevelCatalogEntry
                    {
                        LevelKey = kv.Key,
                        DisplayName = !string.IsNullOrEmpty(meta.DisplayName) ? meta.DisplayName : kv.Key,
                        Count = kv.Value.Count,
                        LevelType = meta.LevelType,
                        LevelNumber = meta.LevelNumber,
                        WorkshopId = meta.WorkshopId
                    });
                }
                else
                {
                    result.Add(new SingleLevelCatalogEntry
                    {
                        LevelKey = kv.Key,
                        DisplayName = kv.Key,
                        Count = kv.Value.Count,
                        LevelType = (int)WorkshopItemSource.NotSpecified,
                        LevelNumber = int.MaxValue,
                        WorkshopId = 0UL
                    });
                }
            }

            result.Sort(CompareSingleLevelEntries);
            return result;
        }

        private static int GetLevelSortGroup(int levelType)
        {
            switch ((WorkshopItemSource)levelType)
            {
                case WorkshopItemSource.BuiltIn: return 0;
                case WorkshopItemSource.EditorPick: return 1;
                case WorkshopItemSource.Subscription:
                case WorkshopItemSource.LocalWorkshop: return 2;
                default: return 3;
            }
        }

        private static int CompareSingleLevelEntries(SingleLevelCatalogEntry a, SingleLevelCatalogEntry b)
        {
            int groupA = GetLevelSortGroup(a.LevelType);
            int groupB = GetLevelSortGroup(b.LevelType);
            if (groupA != groupB)
                return groupA.CompareTo(groupB);

            if (groupA == 0 || groupA == 1)
            {
                int numCmp = a.LevelNumber.CompareTo(b.LevelNumber);
                if (numCmp != 0)
                    return numCmp;
            }
            else if (groupA == 2)
            {
                bool hasIdA = a.WorkshopId > 0UL;
                bool hasIdB = b.WorkshopId > 0UL;
                if (hasIdA != hasIdB)
                    return hasIdA ? -1 : 1;
                if (hasIdA)
                {
                    int idCmp = a.WorkshopId.CompareTo(b.WorkshopId);
                    if (idCmp != 0)
                        return idCmp;
                }
            }
            else
            {
                int numCmp = a.LevelNumber.CompareTo(b.LevelNumber);
                if (numCmp != 0)
                    return numCmp;
            }

            int nameCmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            if (nameCmp != 0)
                return nameCmp;

            return string.Compare(a.LevelKey, b.LevelKey, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns distinct sorted tag category keys (e.g. "Any", "Glitchless") present in loaded replays.
        /// </summary>
        public List<string> GetAvailableTagCategories()
        {
            return new List<string>(_tagCategories);
        }

        /// <summary>
        /// Finds a replay file entry by 1-based list index, ShortId, or replayId prefix.
        /// </summary>
        public ReplayFileEntry FindByIdOrIndex(string idOrIndex)
        {
            if (string.IsNullOrEmpty(idOrIndex))
                return null;

            string token = idOrIndex.Trim();
            int oneBased;
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out oneBased))
            {
                if (oneBased >= 1 && oneBased <= _entries.Count)
                    return _entries[oneBased - 1];
            }

            for (int i = 0; i < _entries.Count; i++)
            {
                ReplayFileEntry e = _entries[i];
                if (string.Equals(e.ShortId, token, StringComparison.OrdinalIgnoreCase))
                    return e;
                if (e.Manifest != null && string.Equals(e.Manifest.replayId, token, StringComparison.OrdinalIgnoreCase))
                    return e;
            }

            for (int i = 0; i < _entries.Count; i++)
            {
                ReplayFileEntry e = _entries[i];
                if (e.ShortId != null && e.ShortId.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    return e;
                if (e.Manifest != null && !string.IsNullOrEmpty(e.Manifest.replayId) &&
                    e.Manifest.replayId.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    return e;
            }

            return null;
        }

        /// <summary>
        /// Deletes the replay's <c>.twr</c> file from disk and refreshes the library.
        /// </summary>
        public bool DeleteReplay(ReplayFileEntry entry, out string error)
        {
            error = null;
            if (entry == null || string.IsNullOrEmpty(entry.FilePath))
            {
                error = "Replay entry is invalid.";
                return false;
            }

            try
            {
                if (File.Exists(entry.FilePath))
                    File.Delete(entry.FilePath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                ReplayLog.Warn("TwilightReplay: failed to delete '" + entry.FilePath + "': " + ex.Message);
                return false;
            }

            Refresh();
            return true;
        }

        /// <summary>
        /// Exports a projected single-level item from a multi-level replay into its own .twr file
        /// and refreshes the library (R5.3).
        /// </summary>
        public bool ExportSingleLevel(ReplayProjectedItem item, out string exportedPath, out string error)
        {
            exportedPath = null;
            error = null;

            if (item == null || item.Source == null || item.Source.Manifest == null)
            {
                error = "Replay item is invalid.";
                return false;
            }
            if (item.SegmentIndex < 0)
            {
                error = "Selected item is not a single-level segment.";
                return false;
            }

            string outDir = ConfigService.Instance.ResolveReplaysDirectory();
            if (!ReplayExporter.ExportSingleLevel(item.Source.FilePath, item.Source.Manifest, item.SegmentIndex, outDir, out exportedPath, out error))
                return false;

            Refresh();
            return true;
        }

        private void ProjectEntry(ReplayFileEntry entry)
        {
            ReplayManifest manifest = entry.Manifest;
            int segCount = manifest.segments.Count;

            // 1. Project every segment into its Single-Level (IL) view regardless of validity.
            for (int i = 0; i < segCount; i++)
            {
                SegmentManifest seg = manifest.segments[i];
                string levelKey = !string.IsNullOrEmpty(seg.levelKey) ? seg.levelKey : seg.machineLevelId;
                if (string.IsNullOrEmpty(levelKey))
                    levelKey = "unknown";

                string displayName = ResolveSegmentDisplayName(seg, levelKey);
                SingleLevelCatalogEntry meta;
                if (!_levelMeta.TryGetValue(levelKey, out meta))
                {
                    _levelMeta[levelKey] = new SingleLevelCatalogEntry
                    {
                        LevelKey = levelKey,
                        DisplayName = displayName,
                        LevelType = seg.levelType,
                        LevelNumber = seg.levelNumber,
                        WorkshopId = seg.GetWorkshopId()
                    };
                }
                else
                {
                    if (string.IsNullOrEmpty(meta.DisplayName) && !string.IsNullOrEmpty(displayName))
                        meta.DisplayName = displayName;
                    if (meta.WorkshopId == 0UL)
                        meta.WorkshopId = seg.GetWorkshopId();
                }

                var ilItem = new ReplayProjectedItem
                {
                    Source = entry,
                    Category = ReplayBrowseCategory.SingleLevel,
                    SegmentIndex = i,
                    LevelKey = levelKey,
                    LevelDisplayName = displayName,
                    DisplayDurationMs = seg.segmentDurationMs,
                    PlayerName = manifest.playerName,
                    CategoryKey = manifest.categoryKey,
                    IsValid = seg.isValid,
                    InvalidReasons = SegmentManifest.CloneStrings(seg.invalidReasons),
                    IsPbBadge = seg.wasIlPb,
                    CanExportSingleLevel = segCount >= 2,
                    CreatedUtc = manifest.createdUtc
                };

                _byCategory[ReplayBrowseCategory.SingleLevel].Add(ilItem);

                List<ReplayProjectedItem> levelBucket;
                if (!_byLevelKey.TryGetValue(levelKey, out levelBucket))
                {
                    levelBucket = new List<ReplayProjectedItem>();
                    _byLevelKey[levelKey] = levelBucket;
                }
                levelBucket.Add(ilItem);
            }

            // 2. All invalid files (single-level or multi-level) appear in Invalid category.
            if (!manifest.isValid)
            {
                string invalidLabel = segCount == 1
                    ? ResolveSegmentDisplayName(manifest.segments[0], manifest.segments[0].levelKey)
                    : FormatMultiRunLabel(manifest);

                _byCategory[ReplayBrowseCategory.Invalid].Add(new ReplayProjectedItem
                {
                    Source = entry,
                    Category = ReplayBrowseCategory.Invalid,
                    SegmentIndex = segCount == 1 ? 0 : -1,
                    LevelKey = segCount == 1 ? manifest.segments[0].levelKey : "",
                    LevelDisplayName = invalidLabel,
                    DisplayDurationMs = manifest.totalDurationMs,
                    PlayerName = manifest.playerName,
                    CategoryKey = manifest.categoryKey,
                    IsValid = false,
                    InvalidReasons = SegmentManifest.CloneStrings(manifest.invalidReasons),
                    IsPbBadge = false,
                    CanExportSingleLevel = false,
                    CreatedUtc = manifest.createdUtc
                });
                return;
            }

            // 3. Valid multi-level files (R5.1 prefix inclusion + Misc routing).
            if (segCount >= 2)
            {
                if (manifest.isMansionRun)
                {
                    ProjectStandardMansionPrefix(entry, ReplayBrowseCategory.AztecPercent, 8, "Aztec%");
                    ProjectStandardMansionPrefix(entry, ReplayBrowseCategory.DarkPercent, 9, "Dark%");
                    ProjectStandardMansionPrefix(entry, ReplayBrowseCategory.SteamPercent, 10, "Steam%");
                    ProjectStandardMansionPrefix(entry, ReplayBrowseCategory.AnyPercent, 12, "Any%");

                    if (!IsStandardMansionEndLevel(manifest.maxMansionEndLevel))
                    {
                        bool prefixPb = manifest.segments[segCount - 1].wasMlPrefixPb;
                        _byCategory[ReplayBrowseCategory.Misc].Add(new ReplayProjectedItem
                        {
                            Source = entry,
                            Category = ReplayBrowseCategory.Misc,
                            SegmentIndex = -1,
                            LevelKey = "",
                            LevelDisplayName = FormatMultiRunLabel(manifest),
                            DisplayDurationMs = manifest.totalDurationMs,
                            PlayerName = manifest.playerName,
                            CategoryKey = manifest.categoryKey,
                            IsValid = true,
                            InvalidReasons = new string[0],
                            IsPbBadge = prefixPb,
                            CanExportSingleLevel = false,
                            CreatedUtc = manifest.createdUtc
                        });
                    }
                }
                else
                {
                    _byCategory[ReplayBrowseCategory.Misc].Add(new ReplayProjectedItem
                    {
                        Source = entry,
                        Category = ReplayBrowseCategory.Misc,
                        SegmentIndex = -1,
                        LevelKey = "",
                        LevelDisplayName = FormatMultiRunLabel(manifest),
                        DisplayDurationMs = manifest.totalDurationMs,
                        PlayerName = manifest.playerName,
                        CategoryKey = manifest.categoryKey,
                        IsValid = true,
                        InvalidReasons = new string[0],
                        IsPbBadge = false,
                        CanExportSingleLevel = false,
                        CreatedUtc = manifest.createdUtc
                    });
                }
            }
        }

        private void ProjectStandardMansionPrefix(ReplayFileEntry entry, ReplayBrowseCategory category, int endLevel, string label)
        {
            ReplayManifest manifest = entry.Manifest;
            if (manifest.maxMansionEndLevel < endLevel)
                return;

            SegmentManifest endpoint = FindMansionEndpointSegment(manifest, endLevel);
            if (endpoint == null)
                return;

            _byCategory[category].Add(new ReplayProjectedItem
            {
                Source = entry,
                Category = category,
                SegmentIndex = -1,
                LevelKey = endpoint.levelKey,
                LevelDisplayName = label,
                DisplayDurationMs = endpoint.cumulativeDurationMs > 0 ? endpoint.cumulativeDurationMs : manifest.totalDurationMs,
                PlayerName = manifest.playerName,
                CategoryKey = manifest.categoryKey,
                IsValid = true,
                InvalidReasons = new string[0],
                IsPbBadge = endpoint.wasMlPrefixPb,
                CanExportSingleLevel = false,
                CreatedUtc = manifest.createdUtc
            });
        }

        private static SegmentManifest FindMansionEndpointSegment(ReplayManifest manifest, int targetLevelNumber)
        {
            for (int i = 0; i < manifest.segments.Count; i++)
            {
                SegmentManifest seg = manifest.segments[i];
                if (seg.levelType == (int)WorkshopItemSource.BuiltIn && seg.levelNumber == targetLevelNumber)
                    return seg;
            }
            return null;
        }

        private static bool IsStandardMansionEndLevel(int levelNumber)
        {
            return levelNumber == 8 || levelNumber == 9 || levelNumber == 10 || levelNumber == 12;
        }

        private static string ResolveSegmentDisplayName(SegmentManifest seg, string fallback)
        {
            if (!string.IsNullOrEmpty(seg.displayName))
                return seg.displayName;
            if (!string.IsNullOrEmpty(seg.machineLevelId))
                return seg.machineLevelId;
            return fallback;
        }

        private static string FormatMultiRunLabel(ReplayManifest manifest)
        {
            int count = manifest.segments.Count;
            if (count == 0)
                return "Empty";

            string first = ResolveSegmentDisplayName(manifest.segments[0], "Start");
            string last = ResolveSegmentDisplayName(manifest.segments[count - 1], "End");
            if (count == 1)
                return first;
            return first + " -> " + last;
        }

        private void InitCategoryBucket(ReplayBrowseCategory category)
        {
            _byCategory[category] = new List<ReplayProjectedItem>();
        }

        private static List<ReplayProjectedItem> FilterAndSort(List<ReplayProjectedItem> source, string tagFilter, ReplaySortMode sort)
        {
            bool filterByTag = !string.IsNullOrEmpty(tagFilter) &&
                               !string.Equals(tagFilter, "All", StringComparison.OrdinalIgnoreCase);

            var result = new List<ReplayProjectedItem>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                ReplayProjectedItem item = source[i];
                if (filterByTag && !string.Equals(item.CategoryKey, tagFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(item);
            }

            if (sort == ReplaySortMode.FastestTime)
            {
                result.Sort((a, b) =>
                {
                    if (a.IsValid != b.IsValid)
                        return a.IsValid ? -1 : 1;
                    int cmp = a.DisplayDurationMs.CompareTo(b.DisplayDurationMs);
                    if (cmp != 0) return cmp;
                    return b.Source.CreatedUtcTicks.CompareTo(a.Source.CreatedUtcTicks);
                });
            }
            else
            {
                result.Sort((a, b) =>
                {
                    int cmp = b.Source.CreatedUtcTicks.CompareTo(a.Source.CreatedUtcTicks);
                    if (cmp != 0) return cmp;
                    return a.DisplayDurationMs.CompareTo(b.DisplayDurationMs);
                });
            }

            return result;
        }

        private static string AllocateShortId(ReplayManifest manifest, string filePath, HashSet<string> usedShortIds)
        {
            string seed = !string.IsNullOrEmpty(manifest.replayId)
                ? manifest.replayId
                : Path.GetFileNameWithoutExtension(filePath);

            if (string.IsNullOrEmpty(seed))
                seed = "replay";

            string baseId = seed.Length > 8 ? seed.Substring(0, 8) : seed;
            string candidate = baseId;
            int suffix = 2;
            while (!usedShortIds.Add(candidate) && suffix < 10000)
            {
                candidate = baseId + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            return candidate;
        }

        private static long ParseUtcTicks(string createdUtc, string filePath)
        {
            DateTime dt;
            if (!string.IsNullOrEmpty(createdUtc) &&
                DateTime.TryParse(createdUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return dt.Ticks;
            }

            try
            {
                return File.GetLastWriteTimeUtc(filePath).Ticks;
            }
            catch
            {
                return 0L;
            }
        }

        private void RaiseLibraryChanged()
        {
            Action handler = LibraryChanged;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch (Exception ex)
                {
                    ReplayLog.Warn("TwilightReplay: LibraryChanged handler threw: " + ex.Message);
                }
            }
        }
    }
}
