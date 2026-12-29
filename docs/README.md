# TwilightReplay Requirements Specification

This documentation set is the authoritative specification for
**TwilightReplay**, a BepInEx 5 replay plugin for *Human: Fall Flat* developed
under the `TwilightCup` organization.

Every runtime behavior, file format contract, UI surface, and `HSRTimer`
integration boundary is indexed by a stable requirement ID (**R1**–**R9** and
**Appendices A–C**).

## Document Index

- **[Scope, Dependencies, and Roadmap](README.md)** (**R1**): Plugin identity,
  dependencies, gameplay scope, and phased playback roadmap.
- **[HSRTimer Integration](HSRTIMER_INTEGRATION.md)** (**R2**,
  **Appendix B**): Unified PB store, lifecycle events, replay suppression, dev
  console extensions, and HUD display override contract.
- **[Automatic Recording and Save Policies](RECORDING.md)** (**R3**): Master
  recording toggle, save policies, session boundaries, pause, and retry rules.
- **[Recorded Data and .twr Binary File Format](FILE_FORMAT.md)** (**R4**,
  **Appendix A**): Self-contained `.twr` files, metadata, per-frame tracks, and
  binary container specification.
- **[Logical Mapping, Categorization, and Export](LIBRARY.md)** (**R5**):
  Single-file multi-view projection, prefix inclusion, and standalone export.
- **[Full-Scene Playback Engine](PLAYBACK.md)** (**R6**): Level launch,
  simulation isolation, transport controls, camera modes, playback HUD, exit
  confirmation, `TwilightInputOverlay` sync, and `HSRTimer` HUD sync.
- **[Native Game Menu Integration](NATIVE_UI.md)** (**R7**): `LevelSelectMenu2`
  overlay and top-bar entry point, plus the dedicated `ReplaysMenu`.
- **[Settings, Config, and Localization](CONFIG.md)** (**R8**): `HSRTimer`
  settings panel tab, `settings.ini` persistence, and localization files.
- **[In-Game Dev Console Commands](CONSOLE.md)** (**R9**): `replay` / `twr`
  console commands for inspection and control.
- **[Engine Invariants and Mitigations](ENGINE_INVARIANTS.md)**
  (**Appendix C**): *Human: Fall Flat* engine quirks and safety guards.

---

## R1. Scope, Dependencies, and Roadmap

- **R1.1 Plugin Identity**
  - Plugin name and BepInEx GUID: `TwilightReplay`.
  - Development version on the `dev` branch: `0.0.0` (SemVer releases merged to
    `main`).
  - Target framework: `netstandard2.0` (`NoStdLib=true`, compiled against Human
    Fall Flat's Unity Mono BCL assemblies matching `HSRTimer`).
  - License: MIT (`Copyright (c) 2026 TwilightCup`).
  - Replay file extension: `.twr`.
- **R1.2 Hard Dependency on `HSRTimer`**
  - `TwilightReplay` declares `[BepInDependency("HSRTimer")]` and references
    `HSRTimer.dll` at compile time.
  - Minimum supported `HSRTimer` version is **`1.11.0`**, while also allowing
    development builds (`0.0.0`). Because BepInEx 5's attribute-level
    `MinimumVersion` rejects `0.0.0 < 1.11.0` in `Chainloader`, this version
    gate is enforced at the start of `Plugin.Awake()` (before any `HSRTimer`
    types are JIT-resolved) via `Chainloader.PluginInfos`; unsupported versions
    log an error and abort plugin initialization cleanly.
  - Authoritative game-time ticks, level identity, validity flags, enabled tag
    categories, run/segment lifecycle boundaries, unified PB tracking, settings
    panel hosting, and language selection all come from `HSRTimer`.
  - Compatibility with `TwilightTimer` is out of scope.
- **R1.3 Optional Soft Integration with `TwilightInputOverlay`**
  - `TwilightReplay` has no compile-time reference to `TwilightInputOverlay`.
  - When `TwilightInputOverlay` is present at runtime, `TwilightReplay` feeds
    recorded player inputs and mouse deltas into it during replay playback via
    runtime Harmony patches (see [R6.7](PLAYBACK.md)).
- **R1.4 Gameplay Scope**
  - **Singleplayer only**
    (`NetGame.isLocal && !NetGame.isServer && !NetGame.isClient`). Recording is
    inactive in multiplayer lobbies and sessions; native menu replay entry
    points are hidden in multiplayer/lobby modes.
  - Supported level sources: Built-In campaign levels
    (`WorkshopItemSource.BuiltIn`), Editor Pick levels
    (`WorkshopItemSource.EditorPick`), Subscribed Steam Workshop levels
    (`WorkshopItemSource.Subscription`), and Local Workshop levels
    (`WorkshopItemSource.LocalWorkshop`).
- **R1.5 Phased Playback Roadmap**
  - **Phase 1 (Current Scope)**: Full-scene replay theater playback reproducing
    the player character, all interactive/physics scene objects, scene events,
    runner camera, and player inputs.
  - **Phase 2 (Deferred)**: Ghost companion mode (rendering a non-colliding
    replay character alongside live gameplay). To keep `.twr` files
    forward-compatible without migration, Phase 1 MUST store a dedicated
    per-frame 17-segment player ragdoll pose track cleanly separated from world
    `NetScope` state payloads ([R4.3](FILE_FORMAT.md)).
