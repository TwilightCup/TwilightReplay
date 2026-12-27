using System;
using System.Collections.Generic;

namespace TwilightReplay
{
    /// <summary>
    /// Shared Tag filter and Sort mode state synchronized between <see cref="ReplaysMenu"/>
    /// and the <see cref="LevelSelectMenu2"/> single-level replay overlay.
    /// </summary>
    internal static class ReplayBrowseFilter
    {
        public static event Action Changed;

        private static ReplayTagFilterMode _tagFilterMode = ReplayTagFilterMode.All;
        private static ReplaySortMode _sortMode = ReplaySortMode.FastestTime;

        private static readonly List<string> _lastObservedHsrTags = new List<string>();
        private static string _cachedSelectedCategoryKey = "Any";
        private static bool _hasObservedHsrTags;

        public static ReplayTagFilterMode TagFilterMode
        {
            get { return _tagFilterMode; }
        }

        public static ReplaySortMode SortMode
        {
            get { return _sortMode; }
        }

        /// <summary>
        /// Resolves the effective <c>categoryKey</c> filter to pass to <see cref="ReplayLibrary"/>:
        /// <c>null</c> for <see cref="ReplayTagFilterMode.All"/> (no filtering),
        /// <c>"Any"</c> for <see cref="ReplayTagFilterMode.Any"/>, or HSRTimer's
        /// currently enabled tag combination key for <see cref="ReplayTagFilterMode.Selected"/>.
        /// </summary>
        public static string ResolveEffectiveTagFilter()
        {
            switch (_tagFilterMode)
            {
                case ReplayTagFilterMode.Any:
                    return "Any";
                case ReplayTagFilterMode.Selected:
                    SyncObservedHsrTags();
                    return _cachedSelectedCategoryKey;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Polls HSRTimer's live enabled tags while <see cref="ReplayTagFilterMode.Selected"/>
        /// is active and notifies subscribers if the effective tag combination changed.
        /// Allocates nothing when the enabled tag list is unchanged.
        /// </summary>
        public static void PollSelectedTags()
        {
            if (_tagFilterMode != ReplayTagFilterMode.Selected)
                return;

            string previousKey = _cachedSelectedCategoryKey;
            if (!SyncObservedHsrTags())
                return;

            if (!string.Equals(previousKey, _cachedSelectedCategoryKey, StringComparison.Ordinal))
                RaiseChanged();
        }

        /// <summary>
        /// Cycles <see cref="TagFilterMode"/> through <c>All</c>, <c>Any</c>, and <c>Selected</c>,
        /// notifying subscribers on change.
        /// </summary>
        public static void CycleTagFilter()
        {
            switch (_tagFilterMode)
            {
                case ReplayTagFilterMode.All:
                    _tagFilterMode = ReplayTagFilterMode.Any;
                    break;
                case ReplayTagFilterMode.Any:
                    _tagFilterMode = ReplayTagFilterMode.Selected;
                    SyncObservedHsrTags();
                    break;
                default:
                    _tagFilterMode = ReplayTagFilterMode.All;
                    break;
            }

            RaiseChanged();
        }

        /// <summary>
        /// Toggles <see cref="SortMode"/> between <see cref="ReplaySortMode.FastestTime"/>
        /// and <see cref="ReplaySortMode.NewestDate"/>, notifying subscribers.
        /// </summary>
        public static void ToggleSortMode()
        {
            _sortMode = _sortMode == ReplaySortMode.FastestTime
                ? ReplaySortMode.NewestDate
                : ReplaySortMode.FastestTime;
            RaiseChanged();
        }

        public static string FormatTagLabel()
        {
            string tagText;
            switch (_tagFilterMode)
            {
                case ReplayTagFilterMode.Any:
                    tagText = "Any";
                    break;
                case ReplayTagFilterMode.Selected:
                    tagText = "Selected";
                    break;
                default:
                    tagText = "All";
                    break;
            }
            return "Tag: " + tagText;
        }

        public static string FormatSortLabel()
        {
            string sortText = _sortMode == ReplaySortMode.FastestTime ? "Fastest" : "Newest";
            return "Sort: " + sortText;
        }

        private static bool SyncObservedHsrTags()
        {
            HSRTimer.ConfigService hsrCfg = HSRTimer.ConfigService.Instance;
            HSRTimer.EnabledTagsModel enabledTags = hsrCfg != null ? hsrCfg.EnabledTags : null;
            List<string> liveTags = enabledTags != null ? enabledTags.Tags : null;
            int liveCount = liveTags != null ? liveTags.Count : 0;

            if (_hasObservedHsrTags && liveCount == _lastObservedHsrTags.Count)
            {
                bool same = true;
                for (int i = 0; i < liveCount; i++)
                {
                    if (!string.Equals(liveTags[i], _lastObservedHsrTags[i], StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
                if (same)
                    return false;
            }

            _hasObservedHsrTags = true;
            _lastObservedHsrTags.Clear();
            for (int i = 0; i < liveCount; i++)
                _lastObservedHsrTags.Add(liveTags[i]);

            _cachedSelectedCategoryKey = HSRTimer.PbStore.ComputeCategoryKey(enabledTags);
            return true;
        }

        private static void RaiseChanged()
        {
            Action handler = Changed;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch (Exception ex)
                {
                    ReplayLog.Warn("TwilightReplay: ReplayBrowseFilter.Changed handler threw: " + ex.Message);
                }
            }
        }
    }
}
