# Changelog

This file contains user-facing release notes for TwilightReplay. Only changes that plugin users can observe belong here.

## 0.0.0

- **Release Date:** Unreleased
- **Highlights:** _To be filled during version branch preparation._
- **Details:**
  - Initial implementation of full-scene singleplayer replay recording and playback (`.twr` format) for Built-In, Editor Pick, and Steam Workshop levels.
  - Added automatic recording with configurable save policies (`Save on any pass` and `Save on PB`) powered by HSRTimer's unified PB, timing, validity, and tag-category system.
  - Added multi-level replay recording (including inter-level falling and loading motion) with logical single-level mapping, prefix inclusion across `Aztec%`, `Dark%`, `Steam%`, and `Any%`, standalone single-level `.twr` export, and runner name tagging for sharing.
  - Added full-scene replay playback with play/pause, scrubbable timeline, per-level boundary markers, speed presets (`0.25x`–`4x`), single-frame stepping, three camera modes (Original Runner, Free Orbit Follow, Full Freecam), ESC exit confirmation, and optional `TwilightInputOverlay` synchronization.
  - Added live `HSRTimer` HUD synchronization during replay playback via `HudDisplayOverride`, displaying the replay's game time, segment time, previous/cumulative segment totals, state, recorded tags, and invalid reasons without affecting live timer state.
  - Added a local single-level replay list overlaid on the level preview image in `LevelSelectMenu2` plus a top-bar **Replays** button opening a dedicated native `ReplaysMenu` browser, both sharing synchronized Tag (`All` / `Any` / `Selected` HSRTimer tags) and Sort (`Fastest` / `Newest`) filters.
  - Added an HSRTimer settings panel tab (`en` and `zh-Hans` localization), an opt-in debug logging toggle with runtime performance diagnostics, and in-game dev console commands (`replay ...` / `twr ...`).
  - Optimized `.twr` replay payload compression with columnar predictive encoding, live deduplication of unchanged scene states, and removal of redundant player network state data for significantly smaller replay file sizes and lower memory usage.
  - Fixed `TwilightInputOverlay` not showing held mouse buttons during replay playback while the character is spawning, unconscious, or playing dead.
  - Added `HSRTimer` Wake Up Time synchronization during replay playback (respecting the viewer's `OnlyRecordFirstWakeUpTime` setting).
  - Fixed 1-frame timing and Wake Up Time synchronization offsets during replay recording and playback so per-frame segment time, level-end time, and wake-up time match live `HSRTimer` display.
  - Added vanilla-faithful inter-level transition playback for multi-level replays (`Level.CompleteLevel` / `DisableOnExit` without loading `"Empty"`), with concurrent background next-level preloading, tail-frame waiting when loading takes longer than recording, and vanilla loading indicator synchronization.
  - Fixed Wake Up Time replay recording so consecutive respawns or checkpoint reloads before waking up preserve the initial clear frame instead of showing the previous wake-up time during playback.
  - Changed the default save policy to `Save on PB` (`SaveOnPb`) so casual non-PB passes do not accumulate unbounded replay files unless `Save on any pass` is explicitly enabled.
  - Added virtualized scrolling, smooth wheel scrolling, and auto-hiding scrollbars to both the `LevelSelectMenu2` replay overlay and `ReplaysMenu` lists (including the category/level sidebar), keeping browsing responsive with hundreds or thousands of replays.
  - Optimized replay library indexing with incremental updates and file-metadata manifest caching so opening `ReplaysMenu` and saving, exporting, or deleting replays stay fast even with large replay folders.
  - Updated replay lists (`LevelSelectMenu2` overlay and `ReplaysMenu`), the playback HUD, `replay list`, and generated `.twr` filenames to display 2-letter `HSRTimer` tag abbreviations (`CP`, `NC`, `JL`, `VO`, `GL`, `NE`, `CO`; untagged as `Any`), separating multiple tags with `", "` in UI/console displays while keeping `+`-joined abbreviations in `.twr` filenames (and showing full canonical IDs alongside abbreviations in `ReplaysMenu` details). Canonical full tag IDs remain preserved in `.twr` manifests and tag filters.
  - Added a startup `HSRTimer` minimum version check requiring v1.11.0 or newer (while allowing `0.0.0` dev builds), cleanly aborting plugin initialization with an error log if an older version is installed.
  - Added keyboard navigation (Arrow keys, `WASD`, and `HJKL`, plus `Enter`/`Space` to launch playback) to `ReplaysMenu`: focus starts on the left category sidebar without auto-selecting the first replay, moving right enters the category's replay list (restoring the last selected item if focus returned left without switching categories), and moving left returns focus to the sidebar while deselecting the replay list.
  - Added rewind and fast-forward playback controls (HUD buttons + rebindable hotkeys defaulting to Left/Right Arrow) that jump by a speed-scaled duration (`5s` at `1x`, scaling proportionally with playback speed) while preserving the current play/pause state.
  - Added fine playback speed adjustment (`+/-0.1x` within `0.1x`–`4x`, defaulting to Up/Down Arrow) and `1x` speed reset (defaulting to `Delete`) alongside the existing five speed presets (`[` / `]`), displaying custom non-preset speeds highlighted in orange in the HUD's `1x` slot (clicking resets to `1x`).
  - Added mouse-wheel single-frame stepping when hovering over the playback timeline scrubber while paused (scroll up for next frame, scroll down for previous frame).
  - Updated replay exit so exiting playback returns directly to the screen from which playback was entered (`ReplaysMenu` with its active category, focus, selected replay, and scroll positions restored; `LevelSelectMenu2` with its display mode, selected level, and replay list scroll position restored; or other main-menu pages when launched via console, falling back to `MainMenu` when launched from live gameplay).
- **External Contributions:** _To be filled from PRs merged into dev._
