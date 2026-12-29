# In-Game Dev Console Commands

Part of the [TwilightReplay Specification](README.md). Covers **R9**.

---

## R9. In-Game Dev Console Commands

- Registers `replay` (and alias `twr`) with HFF's `Shell.RegisterCommand`
  (`~` / `F1`) so every subsystem is inspectable and testable from inside the
  game:
  - `replay help` — list subcommands.
  - `replay status` — dump recorder state, playback state, active session
    segments, active replay/frame/speed/camera, and library count.
  - `replay list [all|any|steam|dark|aztec|misc|invalid|<levelKey>]` — list
    indexed replays with short IDs, player names, times, tags (comma-space
    `", "` separated 2-letter abbreviations via
    `HSRTimer.TagDisplay.FormatTags(...)`; untagged as `Any`, custom tags
    falling back to raw ID), and validity.
  - `replay play <indexOrId> [segmentIndex]` — start multi-level or
    single-level playback.
  - `replay stop` — cleanly stop playback and return to the originating menu
    screen (or `MainMenu` fallback).
  - `replay pause` — toggle playback pause.
  - `replay seek <frame|ms>` — seek to a global frame (`123`) or timestamp
    (`12.5s` / `12500ms`).
  - `replay step <delta>` — step forward/backward by integer frames.
  - `replay speed <0.1-4|reset>` — set playback speed or reset to `1x`.
  - `replay camera <original|orbit|freecam>` — switch camera mode.
  - `replay hud <on|off|toggle>` — toggle playback control bar.
  - `replay export <indexOrId> <segmentIndex>` — export a standalone
    single-level `.twr`.
  - `replay delete <indexOrId>` — delete a `.twr` file and refresh.
  - `replay refresh` — rescan the replays directory.
  - `replay get [key]` / `replay set <key> <value>` — inspect or update
    settings and save.
