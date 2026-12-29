# Native Game Menu Integration

Part of the [TwilightReplay Specification](README.md). Covers **R7**.

---

## R7. Native Game Menu Integration

- **R7.1 `LevelSelectMenu2` Preview Overlay (Singleplayer Only)**
  - In `LevelSelectMenu2`, when not in multiplayer/lobby mode
    (`!isMultiplayer && !NetGame.isNetStarted &&
    displayMode != BuiltInLobbies && displayMode != WorkshopLobbies`):
    - Overlays a semi-transparent, scrollable uGUI **Single-Level Replays
      Panel** directly over the large level preview area (`levelImage` for
      Campaign / EditorPicks / SubscribedWorkshop; `LevelDescriptionPanel` for
      LocalWorkshop), anchored to the top of the preview area and always
      filling down to just above the bottom level name bar (including when
      empty) so it never overlaps the level name.
    - Automatically refreshes whenever `boundLevel` changes (`BindLevel` /
      `SelectItem` / `Rebind`).
    - Displays local single-level replays mapped to that level using
      virtualized row recycling with a vertical scrollbar and smooth wheel
      scrolling, showing valid-only rank (`#N`, skipping invalid runs), player
      name, segment time, and Tag category (2-letter abbreviations separated by
      `", "` via `HSRTimer.TagDisplay.FormatTags(...)`, e.g. `CP`, `NC, JL`, or
      `Any`; invalid runs highlighted); visible
      rows animate in sequentially from top to bottom with a fade and slight
      right-to-left slide on load (fade-only when a single item is shown), and
      clicking an item launches single-level playback immediately; exiting
      playback returns directly to `LevelSelectMenu2` with the originating
      `displayMode`, selected level card, and overlay scroll offset restored.
    - Places Tag filter and Sort mode buttons directly below the bottom-left
      edge of the preview area; their state stays synchronized with
      `ReplaysMenu` and filters/sorts the level-select replay list live.
    - Hidden automatically in multiplayer / lobby selection modes.
- **R7.2 `LevelSelectMenu2` Top-Bar "Replays" Button**
  - Clones an existing native button into `LevelSelectMenu2.topPanel`
    (stripping `I2.Loc.Localize` components, guarding against duplicate
    injection across scene loads, following `TwilightCore` best practices and
    [Appendix C.5](ENGINE_INVARIANTS.md)).
  - Hidden in multiplayer/lobby modes.
  - Clicking transitions smoothly via `TransitionForward<ReplaysMenu>()` to the
    dedicated native `ReplaysMenu`.
- **R7.3 Dedicated Native `ReplaysMenu` (`MenuTransition`)**
  - Injected as a child of `MenuSystem.instance` (created inactive before
    `AddComponent`, ensuring `RectTransform` + `CanvasGroup` in `Awake`,
    ensuring `GraphicRaycaster` on parent `"Menu"` `Canvas` in
    `OnTansitionedIn`).
  - Layout:
    - **Left Column — Categories**:
      - Virtualized scrollable sidebar with smooth wheel scrolling and a
        vertical scrollbar:
        - Multi-Level categories: `Any%`, `Steam%`, `Dark%`, `Aztec%`, `Misc`,
          `Invalid`.
        - Single-Level section: list of levels that have local replays (using
          localized/display level names).
    - **Center/Right Column — Replay List & Details**:
      - Filter bar: Tag filter cycle (`All`, `Any`, `Selected` — where `All`
        shows all replays, `Any` shows untagged `"Any"` replays, and `Selected`
        filters by the currently enabled tag combination in `HSRTimer`,
        matching full canonical `categoryKey` values and updating live when
        `HSRTimer` tags change) and Sort toggle
        (`Fastest Time` / `Newest Date`).
      - Scrollable replay list using virtualized row recycling with smooth wheel
        scrolling and a vertical scrollbar, showing: valid-only rank (`#N`,
        blank header, skipping invalid runs), Player Name, formatted Time
        (endpoint cumulative time for prefix-included ML items; level segment
        time for IL items), Tag Category (2-letter abbreviations separated by
        `", "` via `HSRTimer.TagDisplay.FormatTags(...)`, e.g. `CP`, `NC, JL`,
        or `Any`), and Date (invalid runs highlighted in
        the list and detailed in the action bar), animating visible rows in
        sequentially from top to bottom with a fade and slight right-to-left
        slide whenever the list loads (fade-only when a single item is shown).
      - Detail/Action bar for the selected replay (shows `short (full)` with
        `", "` separation when tags are present, e.g.
        `CP, VO (Checkpoint, Voiceline)`, or `Any` when untagged):
        - **Play** (single-level or multi-level depending on active view)
        - **Export Single Level** (visible when viewing an IL entry projected
          from a multi-level `.twr`)
        - **Delete** (with inline confirmation prompt before deleting the
          `.twr` file from disk)
        - **Open Folder** (opens the replays directory in the OS file manager)
        - **Refresh** (rescans `.twr` files on disk)
        - **Back** (returns to `LevelSelectMenu2`)
  - **Keyboard Navigation**:
    - Supports Arrow keys, `WASD`, and Vim-style `HJKL` (`Up`/`W`/`K`,
      `Down`/`S`/`J`, `Left`/`A`/`H`, `Right`/`D`/`L`) with hold-to-repeat on
      vertical movement and automatic smooth scroll-into-view for both
      virtualized lists.
    - Entering `ReplaysMenu` from `LevelSelectMenu2` focuses the left category
      sidebar by default with no item selected in the replay list. Returning to
      `ReplaysMenu` after exiting replay playback restores the active
      category/level, focus pane, selected replay (matched by file path and
      segment index with clamped fallback if deleted), and sidebar/list scroll
      offsets.
    - Moving up/down in the left sidebar switches categories (skipping section
      headers and empty notices) without auto-selecting the first replay.
    - Pressing right moves focus into the active category's replay list and
      selects the first replay — or restores the temporarily remembered last
      selected replay if focus previously returned to the sidebar without
      switching categories or changing filters/sort/library (no-op when the
      category is empty); pressing up/down moves selection across replays;
      pressing `Enter` or `Space` launches playback for the selected replay
      (unless delete confirmation is open).
    - Pressing left from the replay list returns focus to the left sidebar,
      temporarily remembers the last selected replay index, and deselects the
      replay list item.
    - Mouse clicks synchronize focus between sidebar and replay list, and
      keyboard navigation is suspended while text input, the dev console
      (`Shell`), or `HSRTimer`'s settings panel is open.
