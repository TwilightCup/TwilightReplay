# HSRTimer Integration

Part of the [TwilightReplay Specification](README.md). Covers **R2** and
**Appendix B**.

---

## R2. Unified PB System and Replay Hooks in `HSRTimer`

Because timing, validity, tag classification, and personal best (PB) tracking
belong to `HSRTimer`, `HSRTimer` is extended synchronously (prepared on a
feature branch for PR) with the following public capabilities:

- **R2.1 Always-On Unified PB Store (`HSRTimer.PbStore`)**
  - Tracks PBs unconditionally for valid singleplayer runs regardless of
    whether `HSRTimer`'s `Subsegment` module is enabled.
  - Persists atomically under `<BepInEx config dir>/HSRTimer/pb/records.json`.
  - On first initialization when `records.json` does not exist yet, optionally
    seeds initial records from existing valid `subsegment/pb` `meta.json` files
    if present.
  - **Tag category partitioning (`categoryKey`)**: derived identically to
    `SubsegmentManager` — sorted enabled canonical HSRTimer tag IDs joined by
    `+`, or `"Any"` when no tags are enabled (never 2-letter abbreviations).
    Every distinct `categoryKey` tracks PBs independently.
  - **Validity guard**: runs with any active hard invalid flag
    (`RunState.Flags.IsInvalid`) or with `RunState.SuppressPbRecording == true`
    MUST NEVER create or overwrite PB records.
  - **Single-level (IL) PBs**: keyed by `(levelKey, categoryKey)`, where
    `levelKey` uses `LevelIdentity.CurrentLevelKey(game,
    folderFallbackForLocalWorkshop: true)` (matching
    `LevelIdentity.MetadataLevelKey` in menus). Compares segment duration in
    milliseconds (`GameClock.ToMs`).
  - **Consecutive multi-level (ML) PBs from Mansion**:
    - Activates when a singleplayer run starts from Built-In level `0`
      (`Mansion` / `Intro`) entered from the menu (`MenuEntryPending` or fresh
      menu entry at `B0`) and advances consecutively (`B0 -> B1 -> ... -> Bk`,
      up to `B12` `Intro_Reprise`).
    - Records PB for **every** consecutive endpoint `k >= 1` (`B0..B1`,
      `B0..B2`, ..., `B0..B12`), keyed by `(endLevelNumber: k, categoryKey)`,
      comparing cumulative run game-time at the moment `Bk` completes.
    - Maps the four standard speedrun endpoints to named browsing categories:
      - `k == 8` -> `Aztec%`
      - `k == 9` -> `Dark%`
      - `k == 10` -> `Steam%`
      - `k == 12` -> `Any%`
    - All other `k >= 1` remain valid PB prefixes and are classified as
      non-standard (`null` standard category, browsed under `Misc` in
      `TwilightReplay`).
    - Continuing past a standard endpoint updates each reached endpoint in
      place (for example, completing `Any%` evaluates and updates `B0..B1`,
      ..., `B0..B8` (`Aztec%`), `B0..B9` (`Dark%`), `B0..B10` (`Steam%`),
      `B0..B11`, and `B0..B12` (`Any%`)).
  - Public APIs on `PbStore`: `GetIlPbMs`, `GetMlPrefixPbMs`,
    `GetAllIlRecords`, `GetAllMlRecords`, `ClearIlPb`, `ClearMlPb`, `ClearAll`,
    `StandardCategoryForEndLevel(int)`,
    `CoveredStandardCategories(int maxEndLevel)`.
- **R2.2 Public Run & Segment Lifecycle Events on `TimerCore`**
  - `SegmentStarted(SegmentStartInfo)`: fired when a playable segment begins
    (carries `LevelKey`, `MachineLevelId`, `LevelType`, `LevelNumber`,
    `WorkshopId`, `LevelFolder`, `DisplayName`, `StartTicks`, `CategoryKey`,
    `EnabledTags`, `IsMansionRunStart`, `IsEpilogue`, `IsLocal`).
  - `SegmentEnded(SegmentEndInfo)`: fired during `EndSegment` **after** tag
    `OnLevelExit` validation and **after** `PbStore` PB evaluation (carries
    `Completed`, `Retrying`, `Valid`, `InvalidReasons`, `CategoryKey`,
    `EnabledTags`, level identity fields, `SegmentDurationTicks`,
    `SegmentDurationMs`, `RunCumulativeTicks`, `RunCumulativeMs`, `IsNewIlPb`,
    `PreviousIlPbMs`, `IsMansionRun`, `MansionPrefixEndLevel`,
    `IsNewMlPrefixPb`, `PreviousMlPrefixPbMs`, `StandardMlCategory`).
  - `RunEnded(RunEndReason)`: fired when a run ends or resets (`MenuExit`,
    `AutoReset`, `ManualReset`, `CampaignComplete`, `StandaloneComplete`,
    `MenuEntryReset`).
  - `RetryStarted`: fired immediately when `RetryAction` begins a one-key
    retry, before level unload.
- **R2.3 Replay Suppression Registry on `TimerCore`**
  - `TimerCore.RegisterSuppression(string sourceId, Func<bool> predicate)` /
    `UnregisterSuppression(string sourceId)` and `TimerCore.IsSuppressed`.
  - While suppressed (e.g. during `TwilightReplay` playback), `TimerCore`,
    `TimingBoundaryPatches`, `PbStore`, `SubsegmentManager`, `MarkersManager`,
    and timer gameplay keybinds (`ResetKey`, `RetryKey`) are paused/ignored so
    playback cannot advance the clock, pollute validity flags, trigger retries,
    or write PBs.
- **R2.4 HSRTimer Dev Console & Docs**
  - Add `hsr pb list`, `hsr pb get <il|ml> ...`, and `hsr pb clear ...` console
    commands to `HSRTimer`.
  - Document the new PB and lifecycle extension APIs in `HSRTimer`'s
    `docs/EXTENDING.md` and `docs/zh/EXTENDING.md`.
- **R2.5 HUD Display Override Registry (`HudDisplayOverride`)**
  - Exposes `HSRTimer.HudDisplayOverride` (`Register` / `Unregister` /
    `TryGetSnapshot` / `IsActive` / `ActiveSourceId`) and
    `HSRTimer.HudDisplaySnapshot` so external plugins can drive `HSRTimer`'s
    HUD display without mutating live `TimerCore.State`.
  - Providers are queried in registration order and the first non-null snapshot
    drives `TimerHud` for that frame (throwing providers are logged once until
    they recover).
  - While `TimerCore.IsSuppressed` is true, live `LeaderboardHud` and
    `MarkerOverlay` rendering are suppressed so live splits, PB ghosts, and
    leaderboard times do not bleed into the overridden view.
  - While a `HudDisplayOverride` snapshot is active, `TimerHud` renders from
    the snapshot and skips live-only extras (`DrawTagExtras`, soft flags,
    `RetryTargetInvalidHint`, and marker edit-mode overlays).
- **R2.6 Canonical Tag Abbreviations (`TagDisplay`)**
  - `HSRTimer` defines canonical 2-letter tag abbreviations through
    `IShortNamedTagRule` and `TagShortNames`:
    - `Checkpoint` = `CP`
    - `NoCheckpoint` = `NC`
    - `Jumpless` = `JL`
    - `Voiceline` = `VO`
    - `Glitchless` = `GL`
    - `NoEC` = `NE`
    - `Co-op` = `CO`
    - Untagged stays `Any`; custom tags without a short name fall back to their
      raw ID.
  - Exposes `HSRTimer.TagDisplay` (`FormatCategoryKeyShort`,
    `FormatCategoryKey`, `FormatTags`, `ShortName`, etc.) and the
    `UseShortTagNames` (`use_short_tag_names`) setting controlling `HSRTimer`'s
    HUD tags line, `{category}`, and marker category headers (rendering full
    canonical IDs or 2-letter abbreviations instead of localized tag names).
  - `TwilightReplay` keeps full canonical `categoryKey` and `enabledTags[]` in
    `.twr` manifests, PB partitioning, and `ReplayBrowseFilter`. It calls
    `HSRTimer.TagDisplay.FormatCategoryKeyShort(...)` for `+`-joined
    abbreviations in generated `.twr` filenames (`TwrFormat.GenerateFileName`),
    and `HSRTimer.TagDisplay.FormatTags(...)` for comma-space (`", "`)
    separated abbreviations in the `LevelSelectMenu2` overlay `Tag` column,
    `ReplaysMenu` row `Tag`/`Category` column (showing `short (full)` in the
    detail bar when tags are present), `PlaybackHud` top info bar `[tag]`
    badge, and `replay list` console output.

---

## Appendix B. `HSRTimer` PB & Lifecycle Contract

- `HSRTimer.PbStore.Instance` owns
  `<BepInEx config dir>/HSRTimer/pb/records.json`.
- `TimerCore.EndSegment` execution order on level completion:
  1. Run enabled tag rules `OnLevelExit` (raises any final-checkpoint /
     voiceline invalid flags).
  2. Call `PbStore.Instance.OnSegmentEnd(...)` -> evaluates IL PB and
     Mansion-prefix ML PB (skipped if `Flags.IsInvalid` or
     `SuppressPbRecording` or `!completed` or `retrying`), persists atomically
     if improved, returns `PbEvaluationResult`.
  3. Fire `TimerCore.SegmentEnded(SegmentEndInfo)` with timing, validity, tags,
     and `PbEvaluationResult`.
  4. Continue existing `SubsegmentManager.OnLevelEnd` and
     `MarkersManager.OnLevelEnd`.
  5. Complete `State.EndSegment` and `LastRunTicks` recording.
- `TimerCore.IsSuppressed`: evaluated from all registered external suppression
  predicates. When true, `TimerCore` skips `FixedUpdate`
  timing/transitions/rules, skips `Update` pause supplement & gameplay keybinds
  (while still allowing the settings panel toggle `MenuKey`!), and
  `TimingBoundaryPatches` become no-ops.
- `HudDisplayOverride`: external display snapshot registry driving `TimerHud`
  (including custom-text templates) while skipping live-only extras
  (`DrawTagExtras`, soft flags, `RetryTargetInvalidHint`, and marker edit-mode
  overlays) without mutating `TimerCore.State`; live `LeaderboardHud` and
  `MarkerOverlay` rendering are suppressed while `TimerCore.IsSuppressed` is
  true.
- `TagDisplay` / `UseShortTagNames` (`use_short_tag_names`): canonical IDs are
  always persisted and used for PB partitioning and filtering; `HSRTimer`
  formats its HUD tags line, `{category}`, and marker headers as full canonical
  IDs or 2-letter abbreviations per `UseShortTagNames`. `TwilightReplay` uses
  `FormatCategoryKeyShort(...)` for `+`-joined abbreviations in generated
  `.twr` filenames and `FormatTags(...)` for comma-space (`", "`) separated
  abbreviations across UI and console display surfaces.
