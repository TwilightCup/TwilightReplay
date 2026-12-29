using System;

namespace TwilightReplay
{
    /// <summary>
    /// Logical browsing categories projected from on-disk .twr files (R5.1).
    /// </summary>
    public enum ReplayBrowseCategory
    {
        AnyPercent,
        SteamPercent,
        DarkPercent,
        AztecPercent,
        Misc,
        Invalid,
        SingleLevel
    }

    /// <summary>
    /// Sorting options available in the Replays menu.
    /// </summary>
    public enum ReplaySortMode
    {
        FastestTime,
        NewestDate
    }

    /// <summary>
    /// Tag filter options available in the Replays menu and level-select overlay.
    /// </summary>
    public enum ReplayTagFilterMode
    {
        All,
        Any,
        Selected
    }

    /// <summary>
    /// Indexed on-disk .twr replay file entry holding only its fast-loaded manifest.
    /// </summary>
    public sealed class ReplayFileEntry
    {
        public string FilePath;
        public string ShortId;
        public ReplayManifest Manifest;
        public long CreatedUtcTicks;
        public long FileLength;
        public long FileLastWriteUtcTicks;
        public string FormattedDate;
    }

    /// <summary>
    /// Logical view item projected from a <see cref="ReplayFileEntry"/> into a category
    /// or single-level listing (R5.1).
    /// </summary>
    public sealed class ReplayProjectedItem
    {
        public ReplayFileEntry Source;
        public ReplayBrowseCategory Category;
        public int SegmentIndex;
        public string LevelKey;
        public string LevelDisplayName;
        public long DisplayDurationMs;
        public string PlayerName;
        public string CategoryKey;
        public bool IsValid;
        public string[] InvalidReasons;
        public bool CanExportSingleLevel;
        public string CreatedUtc;
        public string FormattedDate;
    }

    /// <summary>
    /// Summary entry for a single-level key available in the Replay Library.
    /// </summary>
    public sealed class SingleLevelCatalogEntry
    {
        public string LevelKey;
        public string DisplayName;
        public int Count;
        public int LevelType;
        public int LevelNumber;
        public ulong WorkshopId;
    }
}
