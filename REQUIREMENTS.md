# TwilightReplay Requirements Specification

This document is the authoritative specification for **TwilightReplay**, a BepInEx 5 replay plugin for *Human: Fall Flat* developed under the `TwilightCup` organization.

Every runtime behavior, file format contract, UI surface, and `HSRTimer` integration boundary is indexed by a stable requirement ID (**R1**–**R9** and **Appendices A–C**).

---

## R1. Scope, Dependencies, and Roadmap

- **R1.1 Plugin Identity**
  - Plugin name and BepInEx GUID: `TwilightReplay`.
  - Development version on the `dev` branch: `0.0.0` (SemVer releases merged to `main`).
  - Target framework: `netstandard2.0` (`NoStdLib=true`, compiled against Human Fall Flat's Unity Mono BCL assemblies matching `HSRTimer`).
  - License: MIT (`Copyright (c) 2026 TwilightCup`).
  - Replay file extension: `.twr`.
- **R1.2 Hard Dependency on `HSRTimer`**
  - `TwilightReplay` declares `[BepInDependency("HSRTimer")]` and references `HSRTimer.dll` at compile time.
  - Authoritative game-time ticks, level identity, validity flags, enabled tag categories, run/segment lifecycle boundaries, unified PB tracking, settings panel hosting, and language selection all come from `HSRTimer`.
  - Compatibility with `TwilightTimer` is out of scope.
- **R1.3 Optional Soft Integration with `TwilightInputOverlay`**
  - `TwilightReplay` has no compile-time reference to `TwilightInputOverlay`.
  - When `TwilightInputOverlay` is present at runtime, `TwilightReplay` feeds recorded player inputs and mouse deltas into it during replay playback via runtime Harmony patches (see **R6.7**).
- **R1.4 Gameplay Scope**
  - **Singleplayer only** (`NetGame.isLocal && !NetGame.isServer && !NetGame.isClient`). Recording is inactive in multiplayer lobbies and sessions; native menu replay entry points are hidden in multiplayer/lobby modes.
  - Supported level sources: Built-In campaign levels (`WorkshopItemSource.BuiltIn`), Editor Pick levels (`WorkshopItemSource.EditorPick`), Subscribed Steam Workshop levels (`WorkshopItemSource.Subscription`), and Local Workshop levels (`WorkshopItemSource.LocalWorkshop`).
- **R1.5 Phased Playback Roadmap**
  - **Phase 1 (Current Scope)**: Full-scene replay theater playback reproducing the player character, all interactive/physics scene objects, scene events, runner camera, and player inputs.
  - **Phase 2 (Deferred)**: Ghost companion mode (rendering a non-colliding replay character alongside live gameplay). To keep `.twr` files forward-compatible without migration, Phase 1 MUST store a dedicated per-frame 17-segment player ragdoll pose track cleanly separated from world `NetScope` state payloads (**R4.3**).

---

## R2. Unified PB System and Replay Hooks in `HSRTimer`

Because timing, validity, tag classification, and personal best (PB) tracking belong to `HSRTimer`, `HSRTimer` is extended synchronously (prepared on a feature branch for PR) with the following public capabilities:

- **R2.1 Always-On Unified PB Store (`HSRTimer.PbStore`)**
  - Tracks PBs unconditionally for valid singleplayer runs regardless of whether `HSRTimer`'s `Subsegment` module is enabled.
  - Persists atomically under `<BepInEx config dir>/HSRTimer/pb/records.json`.
  - On first initialization when `records.json` does not exist yet, optionally seeds initial records from existing valid `subsegment/pb` `meta.json` files if present.
  - **Tag category partitioning (`categoryKey`)**: derived identically to `SubsegmentManager` — sorted enabled HSRTimer tags joined by `+`, or `"Any"` when no tags are enabled. Every distinct `categoryKey` tracks PBs independently.
  - **Validity guard**: runs with any active hard invalid flag (`RunState.Flags.IsInvalid`) or with `RunState.SuppressPbRecording == true` MUST NEVER create or overwrite PB records.
  - **Single-level (IL) PBs**: keyed by `(levelKey, categoryKey)`, where `levelKey` uses `LevelIdentity.CurrentLevelKey(game, folderFallbackForLocalWorkshop: true)` (matching `LevelIdentity.MetadataLevelKey` in menus). Compares segment duration in milliseconds (`GameClock.ToMs`).
  - **Consecutive multi-level (ML) PBs from Mansion**:
    - Activates when a singleplayer run starts from Built-In level `0` (`Mansion` / `Intro`) entered from the menu (`MenuEntryPending` or fresh menu entry at `B0`) and advances consecutively (`B0 -> B1 -> ... -> Bk`, up to `B12` `Intro_Reprise`).
    - Records PB for **every** consecutive endpoint `k >= 1` (`B0..B1`, `B0..B2`, ..., `B0..B12`), keyed by `(endLevelNumber: k, categoryKey)`, comparing cumulative run game-time at the moment `Bk` completes.
    - Maps the four standard speedrun endpoints to named browsing categories:
      - `k == 8` -> `Aztec%`
      - `k == 9` -> `Dark%`
      - `k == 10` -> `Steam%`
      - `k == 12` -> `Any%`
    - All other `k >= 1` remain valid PB prefixes and are classified as non-standard (`null` standard category, browsed under `Misc` in `TwilightReplay`).
    - Continuing past a standard endpoint updates each reached endpoint in place (for example, completing `Any%` evaluates and updates `B0..B1`, ..., `B0..B8` (`Aztec%`), `B0..B9` (`Dark%`), `B0..B10` (`Steam%`), `B0..B11`, and `B0..B12` (`Any%`)).
  - Public APIs on `PbStore`: `GetIlPbMs`, `GetMlPrefixPbMs`, `GetAllIlRecords`, `GetAllMlRecords`, `ClearIlPb`, `ClearMlPb`, `ClearAll`, `StandardCategoryForEndLevel(int)`, `CoveredStandardCategories(int maxEndLevel)`.
- **R2.2 Public Run & Segment Lifecycle Events on `TimerCore`**
  - `SegmentStarted(SegmentStartInfo)`: fired when a playable segment begins (carries `LevelKey`, `MachineLevelId`, `LevelType`, `LevelNumber`, `WorkshopId`, `LevelFolder`, `DisplayName`, `StartTicks`, `CategoryKey`, `EnabledTags`, `IsMansionRunStart`, `IsEpilogue`, `IsLocal`).
  - `SegmentEnded(SegmentEndInfo)`: fired during `EndSegment` **after** tag `OnLevelExit` validation and **after** `PbStore` PB evaluation (carries `Completed`, `Retrying`, `Valid`, `InvalidReasons`, `CategoryKey`, `EnabledTags`, level identity fields, `SegmentDurationTicks`, `SegmentDurationMs`, `RunCumulativeTicks`, `RunCumulativeMs`, `IsNewIlPb`, `PreviousIlPbMs`, `IsMansionRun`, `MansionPrefixEndLevel`, `IsNewMlPrefixPb`, `PreviousMlPrefixPbMs`, `StandardMlCategory`).
  - `RunEnded(RunEndReason)`: fired when a run ends or resets (`MenuExit`, `AutoReset`, `ManualReset`, `CampaignComplete`, `StandaloneComplete`, `MenuEntryReset`).
  - `RetryStarted`: fired immediately when `RetryAction` begins a one-key retry, before level unload.
- **R2.3 Replay Suppression Registry on `TimerCore`**
  - `TimerCore.RegisterSuppression(string sourceId, Func<bool> predicate)` / `UnregisterSuppression(string sourceId)` and `TimerCore.IsSuppressed`.
  - While suppressed (e.g. during `TwilightReplay` playback), `TimerCore`, `TimingBoundaryPatches`, `PbStore`, `SubsegmentManager`, `MarkersManager`, and timer gameplay keybinds (`ResetKey`, `RetryKey`) are paused/ignored so playback cannot advance the clock, pollute validity flags, trigger retries, or write PBs.
- **R2.4 HSRTimer Dev Console & Docs**
  - Add `hsr pb list`, `hsr pb get <il|ml> ...`, and `hsr pb clear ...` console commands to `HSRTimer`.
  - Document the new PB and lifecycle extension APIs in `HSRTimer`'s `docs/EXTENDING.md` and `docs/zh/EXTENDING.md`.
- **R2.5 HUD Display Override Registry (`HudDisplayOverride`)**
  - Exposes `HSRTimer.HudDisplayOverride` (`Register` / `Unregister` / `TryGetSnapshot` / `IsActive` / `ActiveSourceId`) and `HSRTimer.HudDisplaySnapshot` so external plugins can drive `HSRTimer`'s HUD display without mutating live `TimerCore.State`.
  - Providers are queried in registration order and the first non-null snapshot drives `TimerHud` for that frame (throwing providers are logged once until they recover).
  - While `TimerCore.IsSuppressed` is true, live `LeaderboardHud` and `MarkerOverlay` rendering are suppressed so live splits, PB ghosts, and leaderboard times do not bleed into the overridden view.
  - While a `HudDisplayOverride` snapshot is active, `TimerHud` renders from the snapshot and skips live-only extras (`DrawTagExtras`, soft flags, `RetryTargetInvalidHint`, and marker edit-mode overlays).

---

## R3. Automatic Recording and Save Policies

- **R3.1 Master Toggle**
  - Controlled by `RecordingEnabled` (boolean, default `true`).
  - When disabled, no recording occurs and no frame buffers are allocated.
  - When enabled in singleplayer (`NetGame.isLocal && !NetGame.isServer && !NetGame.isClient`) and not playing back a replay, recording starts automatically on every playable level entry (excluding the Credits epilogue `InEpilogueSegment`).
- **R3.2 Save Policies (`SavePolicy`)**
  - **`SaveOnAnyPass`** (default): when a recording session finalizes, save a `.twr` file if at least one level was completed (`completedSegments.Count >= 1`). Invalid runs ARE saved, flagged `IsValid = false` with recorded `InvalidReasons`, and routed to the `Invalid` category.
  - **`SaveOnPb`**: when a recording session finalizes, save a `.twr` file ONLY if a valid completed run (or valid completed prefix prior to invalidation) broke at least one IL PB (`IsNewIlPb`) OR at least one Mansion-starting consecutive prefix PB (`IsNewMlPrefixPb`). Invalid runs never trigger saving under `SaveOnPb`.
    - Edge case: if a player completes Level 1 validly (breaking Level 1 IL PB) and later becomes invalid on Level 2, evaluating the valid prefix (Level 1) preserves that valid PB replay rather than silently discarding it.
- **R3.3 Session Boundaries, Mid-Run Exit, Pause, and Retry**
  - **Pause**: when the game is paused (`GameState.Paused` / `Time.timeScale == 0`), physics steps halt; no empty/duplicate frames are recorded during pause.
  - **Level Completion (Built-In Campaign advance)**:
    - When `Game.Fall` detects a pass (`GameFallBoundaryPatch` / `SegmentEnded` with `Completed == true`), the current segment's playable portion ends at that exact physics tick (`PlayableFrameCount`).
    - Because the player character continues falling through the sky while the next level loads (`Game.PassLevel` -> `Game.LoadLevel`), the recorder MUST continue capturing transition frames (`NetPlayer` scope + 17-segment player pose + runner camera + player inputs) into the completed segment's `TransitionFrames` list until the next level's `SegmentStarted` fires (or the session ends).
    - `Game.Fall` MUST NOT be aborted by `ReplayRecorder.isRecording == true` (**Appendix C.1**).
  - **Level Completion (Final Campaign Level / Standalone EditorPick / Workshop)**:
    - Finalizes the completed segment and immediately evaluates the save policy when the run completes (`RunEnded` / Credits entry / exit to menu).
  - **Mid-Run Exit to Menu, Manual Reset, or One-Key Retry**:
    - Any in-progress, unfinished current level buffer is discarded.
    - All already-completed segments in the current session are evaluated against the active `SavePolicy` and saved if qualified, then the session resets cleanly for the next run.

---

## R4. Recorded Data and `.twr` Binary File Format

- **R4.1 Self-Contained Shareable File**
  - Each saved run produces a single `.twr` file under the configured replays directory (default `<BepInEx config dir>/TwilightReplay/replays/`).
  - Sharing a replay requires sending only that single `.twr` file; placing a received `.twr` file into the replays directory and refreshing makes it immediately playable with the original runner's name, timing, tags, and validity preserved.
- **R4.2 Runner Identity and Metadata**
  - **Player Name**: populated at save time from `PlayerNameOverride` if non-empty; otherwise from `SteamFriends.GetPersonaName()` when `SteamManager.Initialized` is true; otherwise `"Player"`.
  - **No Skin Data**: player customization/skin textures and models are NOT stored; playback renders using the local viewer's active character appearance.
  - **Run Metadata**: format version, `TwilightReplay` version, `HSRTimer` version, replay GUID, UTC timestamp (`createdUtc`), `playerName`, `categoryKey`, `enabledTags[]`, `isValid`, `invalidReasons[]`, `isMansionRun`, `maxMansionEndLevel`, `totalPlayableTicks`, `totalDurationMs`, `fixedDeltaTime`, and `segments[]`.
  - **Per-Segment Metadata**: `levelKey`, `machineLevelId`, `levelType` (`WorkshopItemSource`), `levelNumber`, `workshopId`, `levelFolder`, `displayName`, `levelNetHash`, `segmentDurationTicks`, `segmentDurationMs`, `cumulativeDurationMs`, `isValid`, `invalidReasons[]`, `playableFrameCount`, `transitionFrameCount`, `payloadOffset`, `payloadCompressedLength`.
- **R4.3 Per-Frame Data Captured**
  - **Scene & Physics Objects (`NetScope` streams)**: every active `NetScope`'s bit-packed full-state `NetStream` (`UseBuffedSize()` bytes + exact bit length `position`) and optional `eventStream`, tagged with `ScopeKind` (`Player = 1`, `Scene = 2`, `Dynamic = 3`) and `originalNetId` so `NetPlayer` never collides with dynamic `ShatterBase` scopes across sessions (**Appendix C.2**).
  - **Dedicated 17-Segment Player Ragdoll Pose Track**: world position (`Vector3`) and rotation (`Quaternion`) of all 17 `Ragdoll` segments (`partBall`, `partHips`, `partWaist`, `partChest`, `partHead`, `partLeftArm`, `partLeftForearm`, `partLeftHand`, `partRightArm`, `partRightForearm`, `partRightHand`, `partLeftThigh`, `partLeftLeg`, `partLeftFoot`, `partRightThigh`, `partRightLeg`, `partRightFoot`). Serves both to reproduce the 4 non-networked hand/foot segments accurately during full-scene playback and as the forward-compatible data track for Phase 2 Ghost Mode.
  - **Runner Camera Track**: world `position`, world `rotation`, `fieldOfView`, `CameraMode`, and `offset` captured from `CameraController3`.
  - **Player Input Track**:
    - Semantic controls: `walkForward`, `walkRight`, `cameraPitch`, `cameraYaw`, `leftExtend`, `rightExtend`, bitmask of actions (`Jump`, `LeftGrab`, `RightGrab`, `Unconscious`, `ShootFirework`, `MoveForward`, `MoveBack`, `MoveLeft`, `MoveRight`), plus raw mouse delta (`mouseDeltaX`, `mouseDeltaY` in GUI pixels matching `TwilightInputOverlay.MouseCursorOverlay`).
    - Used to drive `TwilightInputOverlay` during playback and preserved cleanly in the file for offline analysis.
- **R4.4 Fast-Index Binary Container Layout**
  - See **Appendix A** for the exact byte layout.
  - Uncompressed UTF-8 JSON header/manifest at the beginning of `.twr` enables scanning hundreds of replay files in milliseconds without decompressing frame payloads.
  - Each segment's frame payload is compressed independently with `GZipStream` (`CompressionMode.Compress`, .NET 3.5 compatible) and addressed via `(payloadOffset, payloadCompressedLength)` in the manifest. This enables fast single-level loading from multi-level files and fast single-level export.

---

## R5. Logical Mapping, Categorization, and Standalone Export

- **R5.1 Single-File Multi-View Projection**
  - A multi-level `.twr` (`segments.Count >= 2`) is stored once on disk and projected logically by the Replay Library into all applicable views:
    - **Single-Level (IL) Views**: each segment `i` in every `.twr` (both single-level and multi-level files) appears as an entry under its level (`levelKey`), displaying `segment.segmentDurationMs`. Playing it loads that level and plays ONLY frames `[0 .. playableFrameCount - 1]` (omitting `transitionFrameCount`).
    - **Multi-Level (ML) Views** (for files with `segments.Count >= 2`):
      - If `!isValid`: projected into the **`Invalid`** category (showing total duration and invalid reasons).
      - If `isValid && isMansionRun`: projected with **prefix inclusion** into every reached standard category:
        - `Aztec%` (`maxMansionEndLevel >= 8`): displays `cumulativeDurationMs` of the `B8` (`Aztec`) segment.
        - `Dark%` (`maxMansionEndLevel >= 9`): displays `cumulativeDurationMs` of the `B9` (`Dark`) segment.
        - `Steam%` (`maxMansionEndLevel >= 10`): displays `cumulativeDurationMs` of the `B10` (`Steam`) segment.
        - `Any%` (`maxMansionEndLevel >= 12`): displays `cumulativeDurationMs` of the `B12` (`Intro_Reprise`) segment.
      - **`Misc`** category: valid multi-level runs whose final endpoint is NOT one of the four standard endpoints (`8`, `9`, `10`, `12`) or that did not start from Mansion (`B0`). (A valid Mansion run ending at `B11` appears in `Aztec%`, `Dark%`, `Steam%` via prefix inclusion and in `Misc` for its full `B0..B11` run.)
- **R5.2 Prefix-Included Multi-Level Playback**
  - Launching a prefix-included entry (for example, opening an `Any%` replay from the `Steam%` list) plays the entire multi-level replay from its first level (`Mansion`) through its final recorded level, using normal per-level end markers on the timeline (no forced early stop and no special extra markers).
- **R5.3 Standalone Single-Level Export**
  - Any single-level entry projected from a multi-level `.twr` supports an **Export Single Level** action.
  - Exporting decompresses only that segment, keeps ONLY `[0 .. playableFrameCount - 1]` (stripping `transitionFrameCount`), resets `isMansionRun` / `maxMansionEndLevel` to single-level metadata (`segments.Count == 1`, `totalDurationMs = segmentDurationMs`), and writes a new standalone `.twr` file atomically to the replays directory, then refreshes the index.

---

## R6. Full-Scene Playback Engine, Controls, Cameras, and Overlay Sync

- **R6.1 Level Launch and Multi-Level Chaining**
  - Launches Built-In (`LaunchSinglePlayer`), Editor Pick (`LaunchSinglePlayer`), Subscribed Workshop (`LaunchSinglePlayer(workshopId, Subscription)`), and Local Workshop (`LaunchCustomLevel("lvl:...", LocalWorkshop)`).
  - Always clears `Game.instance.currentLevelNumber = -1` before loading (and clears `workshopLevel = null; workshopLevelIsCustom = false` for non-workshop targets) so replaying the same level or switching Local Workshop levels never silently skips scene load (**Appendix C.3**).
  - Arms playback on `Game.AfterLoad` before live simulation disturbs the scene.
  - In multi-level mode, playing past the end of segment `i` (`playableFrameCount + transitionFrameCount`) automatically loads segment `i + 1` and resumes seamlessly.
  - Scrubbing or clicking a level marker that targets a different segment reloads that target level and seeks immediately to the target frame.
- **R6.2 Simulation Isolation and Smooth Interpolation**
  - Keeps `ReplayRecorder.isPlaying == true` (while overriding `ReplayRecorder.Update`, `PostSimulate`, and `Play`) so HFF's ~35 networked gameplay scripts disable simulation cleanly.
  - Sets `Physics.autoSimulation = false` for the duration of playback (restoring `true` on exit) and suppresses `Level.LateUpdate`, `FreeRoamCam.Update`, `HumanHead.PlayBubble`, `GameSave.*`, `GameProgress.CustomLevelProgress`, `Game.EnterCheckpoint`, `StatsAndAchievements.*`, `RatingMenu.LevelOver`, and `HSRTimer` (**Appendix C.4**).
  - Keeps `Time.timeScale == 1f`; advances a floating-point `frameCursor` during `NetGamePre.LateUpdate` (`PreLateUpdate`) using `Time.unscaledDeltaTime * playbackSpeed / fixedDeltaTime`.
  - Applies interpolated `NetScope.RenderState(frames, frameInt, frameFrac)` for every matched scope (`ScopeKind.Player` matched to `NetPlayer`; `Scene`/`Dynamic` matched by `netId`), invokes `NetScope.PlaybackEvents` when advancing forward across frames, and applies interpolated 17-segment player ragdoll transforms (ensuring the 4 non-`NetBody` hands/feet match accurately).
- **R6.3 Transport Controls**
  - **Play / Pause** toggle (button + hotkey, default `Space`).
  - **Scrubbable timeline slider** spanning the entire playback session (global frame axis across all segments in multi-level mode, or playable frames in single-level mode), supporting click-to-seek and drag-to-scrub.
  - **Per-level boundary markers** rendered on the timeline at the end of each level segment in multi-level playback; clicking a marker jumps directly to that boundary (or level start/end).
  - **Playback speed presets**: `0.25x`, `0.5x`, `1x`, `2x`, `4x` (selectable via HUD buttons or speed hotkeys, default `[` / `]`).
  - **Single-frame stepping**: Previous Frame / Next Frame (buttons + hotkeys, default `,` / `.`), automatically pausing playback so users can inspect exact frames.
- **R6.4 Three Camera Modes**
  - Disables `CameraController3.enabled` during playback and drives `cameraController.transform` and `cameraController.gameCam.fieldOfView` directly in `LateUpdate` (after `NetScope.Apply`), updating `cameraController.offset` so `RagdollTransparency` behaves properly:
    1. **Original Runner Camera**: linearly/spherically interpolates the recorded runner camera `position`, `rotation`, and `FOV`.
    2. **Free Orbit Follow Camera**: orbits around the player's `partHips`/`partHead` target; viewer drags with right-mouse (or left-mouse off HUD) to rotate yaw/pitch and scrolls mouse wheel to adjust distance.
    3. **Full Freecam (Fly Camera)**: 6-DOF free camera controlled by `WASD` (horizontal), `Q`/`Z` (up/down), `LeftShift` (boost), mouse look while holding right-mouse or cursor-locked, scroll wheel adjusts fly speed, and calls `Listener.instance.OverrideTransform(gameCam.transform)` (restored when switching out of Freecam or exiting playback).
  - Mode cycle via HUD button or hotkey (default `C`).
- **R6.5 Playback Control Bar (IMGUI)**
  - Anchored to the bottom of the screen during playback, displaying: runner name, current level & category badge, scrubbable timeline with level-end markers, current/total formatted time (`MM:SS.mmm` / frame number), Play/Pause, Prev/Next Frame, speed buttons (`0.25x`–`4x`), camera mode toggle, and Exit button.
  - Visibility toggled by configurable hotkey (default `H`) for unobstructed viewing/recording.
  - Releases the mouse cursor whenever the HUD bar is visible and not actively dragging orbit/freecam look (via `MenuSystem.BindCursor` patch / `EnterMenuInputMode`).
- **R6.6 ESC Exit Confirmation**
  - Intercepts `Game.ShowPause` during playback so pressing `ESC` (or controller Menu) directly opens a **Confirm Exit Replay** dialog (pausing playback while open and unlocking the cursor).
  - **Confirm**: cleanly restores all modified engine state (`cameraController.enabled = true`, `Listener` override cleared, `ReplayRecorder` state `None`, `HSRTimer` unsuppressed, `TwilightInputOverlay` override cleared, `MenuSystem.keyboardState = KeyboardState.None`, `Time.timeScale = 1f`), exits back to the menu (`App.instance.PauseLeave(false)`), resets the persistent local player character via `NetGame.instance.StopLocalGame()` / `NetGame.instance.StartLocalGame()` (matching vanilla customization exit so the ragdoll never receives a snap impulse or abnormal posture), and finally restores `Physics.autoSimulation = true`.
  - **Cancel** (or pressing `ESC` again): dismisses the dialog and resumes playback.
- **R6.7 `TwilightInputOverlay` Synchronization (Optional Soft Hook)**
  - On startup, checks if assembly/type `TwilightInputOverlay.InputState` and `TwilightInputOverlay.MouseCursorOverlay` are loaded.
  - If present, installs Harmony prefixes active ONLY while `TwilightReplay` is playing a replay:
    - `InputState.IsHeld(KeyCode key)`: resolves `key` against the viewer's `Options.keyboardBindings` (Forward/Back/Left/Right/Jump/LeftHand/RightHand/Unconscious) and returns the corresponding bit from the current replay frame's recorded input snapshot.
    - `MouseCursorOverlay.ReadMouseDelta(SettingsModel)`: returns the recorded frame's mouse delta scaled by playback speed (or `Vector2.zero` while paused), so both key grids, Raining Keys, and the mouse cursor trail play back faithfully.
- **R6.8 `HSRTimer` HUD Time Synchronization**
  - Registers a zero-allocation `HudDisplayOverride` provider (`ReplayPlaybackManager.SuppressionSourceId`) alongside `TimerCore.RegisterSuppression`, populating a reusable `HudDisplaySnapshot` from the single authoritative `ComputeCurrentTiming` helper shared with `PlaybackHud` (`CurrentElapsedMs` and `CurrentSegmentElapsedMs`).
  - Synchronizes Game Time, Segment Time, Last Segment, Total at Last Segment, Current State (`LoadingLevel`, `PlayingLevel`, `Paused`), recorded `EnabledTags` (empty array hides the tags line and renders no-tags in `{category}`), and accumulated recorded `InvalidReasons` (accumulated case-insensitively across segments `0..i` with fallback to `manifest.invalidReasons`), ensuring `HSRTimer` custom-text templates stay consistent with the replay without mutating `TimerCore.State` or `Time.timeScale`.
  - Real-time, WakeUp, and Last Run fields are left `null`; during inter-level transition frames and upon reaching the final completed frame, Game Time and Segment Time freeze at the exact recorded segment/cumulative endpoint duration (honoring `segmentDurationTicks` and pause deltas for `ForceFrameTiming`-compatible playback).
  - Cleanly unregisters the override and resets display tags/completion flags on exit (`Stop` / `OnDestroy`), immediately restoring `HSRTimer`'s live HUD state.

---

## R7. Native Game Menu Integration

- **R7.1 `LevelSelectMenu2` Preview Overlay (Singleplayer Only)**
  - In `LevelSelectMenu2`, when not in multiplayer/lobby mode (`!isMultiplayer && !NetGame.isNetStarted && displayMode != BuiltInLobbies && displayMode != WorkshopLobbies`):
    - Overlays a semi-transparent, scrollable uGUI **Single-Level Replays Panel** directly over the large level preview area (`levelImage` for Campaign / EditorPicks / SubscribedWorkshop; `LevelDescriptionPanel` for LocalWorkshop), anchored cleanly (e.g., right/bottom portion of the preview card with a collapse/expand toggle if desired so the thumbnail stays readable).
    - Automatically refreshes whenever `boundLevel` changes (`BindLevel` / `SelectItem` / `Rebind`).
    - Displays local single-level replays mapped to that level, showing valid-only rank (`#N`, skipping invalid runs), player name, segment time, and Tag category (invalid runs highlighted); clicking an item launches single-level playback immediately.
    - Places Tag filter and Sort mode buttons directly below the bottom-left edge of the preview area; their state stays synchronized with `ReplaysMenu` and filters/sorts the level-select replay list live.
    - Hidden automatically in multiplayer / lobby selection modes.
- **R7.2 `LevelSelectMenu2` Top-Bar "Replays" Button**
  - Clones an existing native button into `LevelSelectMenu2.topPanel` (stripping `I2.Loc.Localize` components, guarding against duplicate injection across scene loads, following `TwilightCore` best practices).
  - Hidden in multiplayer/lobby modes.
  - Clicking transitions smoothly via `TransitionForward<ReplaysMenu>()` to the dedicated native `ReplaysMenu`.
- **R7.3 Dedicated Native `ReplaysMenu` (`MenuTransition`)**
  - Injected as a child of `MenuSystem.instance` (created inactive before `AddComponent`, ensuring `RectTransform` + `CanvasGroup` in `Awake`, ensuring `GraphicRaycaster` on parent `"Menu"` `Canvas` in `OnTansitionedIn`).
  - Layout:
    - **Left Column — Categories**:
      - Multi-Level categories: `Any%`, `Steam%`, `Dark%`, `Aztec%`, `Misc`, `Invalid` (showing item counts).
      - Single-Level section: list of levels that have local replays (using localized/display level names).
    - **Center/Right Column — Replay List & Details**:
      - Filter bar: Tag filter cycle (`All`, `Any`, `Selected` — where `All` shows all replays, `Any` shows untagged `"Any"` replays, and `Selected` filters by the currently enabled tag combination in `HSRTimer`, updating live when `HSRTimer` tags change) and Sort toggle (`Fastest Time` / `Newest Date`).
      - Scrollable replay list showing: valid-only rank (`#N`, blank header, skipping invalid runs), Player Name, formatted Time (endpoint cumulative time for prefix-included ML items; level segment time for IL items), Tag Category, and Date (invalid runs highlighted in the list and detailed in the action bar).
      - Detail/Action bar for the selected replay:
        - **Play** (single-level or multi-level depending on active view)
        - **Export Single Level** (visible when viewing an IL entry projected from a multi-level `.twr`)
        - **Delete** (with inline confirmation prompt before deleting the `.twr` file from disk)
        - **Open Folder** (opens the replays directory in the OS file manager)
        - **Refresh** (rescans `.twr` files on disk)
        - **Back** (returns to `LevelSelectMenu2`)

---

## R8. Settings Panel (HSRTimer Tab), Config Persistence, and Localization

- **R8.1 HSRTimer Settings Panel Tab**
  - Registers one tab with `HSRTimer.SettingsPanelTabRegistry.Instance.Register(this, tab)` implementing `ILocalizableSettingsPanelTab`.
  - Subscribes to `SettingsPanelTabRegistry.Instance.SettingsSaved` to save `settings.ini` in lockstep with `HSRTimer` (unsubscribes in `OnDestroy`).
  - No standalone IMGUI settings window is required because `HSRTimer` is a hard dependency.
- **R8.2 Configurable Settings (`<BepInEx config dir>/TwilightReplay/settings.ini`)**
  - Tolerant `key = value` INI persistence (malformed lines warn and fall back to defaults).
  - Options exposed in the tab:
    - `RecordingEnabled` (`bool`, default `true`)
    - `SavePolicy` (`SaveOnAnyPass` | `SaveOnPb`, default `SaveOnAnyPass`)
    - `PlayerNameOverride` (`string`, default `""` — blank uses Steam persona name)
    - `ReplaysDirectory` (`string`, default `"replays"` relative to `<BepInEx config dir>/TwilightReplay/`)
    - `FreecamSpeed` (`float`, default `12.0`, range `1.0`–`60.0`)
    - `OrbitSensitivity` (`float`, default `2.5`, range `0.2`–`10.0`)
    - Hotkeys (interactive press-to-rebind matching `HSRTimer` style):
      - `KeyPlayPause` (`Space`)
      - `KeyToggleHud` (`H`)
      - `KeyFramePrev` (`Comma`)
      - `KeyFrameNext` (`Period`)
      - `KeyCycleCamera` (`C`)
      - `KeySpeedDown` (`LeftBracket`)
      - `KeySpeedUp` (`RightBracket`)
    - `DebugLogging` (`bool`, default `false` — when enabled, logs extra lifecycle and normal-usage performance diagnostics to BepInEx log)
- **R8.3 Localization**
  - Follows `HSRTimer`'s localization format (`KEY:Value`, `#` comments, `__LANG_NAME__`, UTF-8 without BOM) and lookup chain (`active -> en -> key`).
  - Ships embedded `en.txt` (mandatory English base) and `zh-Hans.txt` (Simplified Chinese), seeded to `<BepInEx config dir>/TwilightReplay/lang/` on first run so users can override/add translations.
  - All settings tab labels, playback HUD labels, exit dialog strings, `LevelSelectMenu2` overlay/button strings, and console feedback are localized (`ReplaysMenu` and console logs remain English-only).

---

## R9. In-Game Dev Console Commands

- Registers `replay` (and alias `twr`) with HFF's `Shell.RegisterCommand` (`~` / `F1`) so every subsystem is inspectable and testable from inside the game:
  - `replay help` — list subcommands.
  - `replay status` — dump recorder state, playback state, active session segments, active replay/frame/speed/camera, and library count.
  - `replay list [all|any|steam|dark|aztec|misc|invalid|<levelKey>]` — list indexed replays with short IDs, player names, times, tags, and validity.
  - `replay play <indexOrId> [segmentIndex]` — start multi-level or single-level playback.
  - `replay stop` — cleanly stop playback and return to menu.
  - `replay pause` — toggle playback pause.
  - `replay seek <frame|ms>` — seek to a global frame (`123`) or timestamp (`12.5s` / `12500ms`).
  - `replay step <delta>` — step forward/backward by integer frames.
  - `replay speed <0.25|0.5|1|2|4>` — set playback speed.
  - `replay camera <original|orbit|freecam>` — switch camera mode.
  - `replay hud <on|off|toggle>` — toggle playback control bar.
  - `replay export <indexOrId> <segmentIndex>` — export a standalone single-level `.twr`.
  - `replay delete <indexOrId>` — delete a `.twr` file and refresh.
  - `replay refresh` — rescan the replays directory.
  - `replay get [key]` / `replay set <key> <value>` — inspect or update settings and save.

---

## Appendix A. `.twr` Binary File Format Specification

All integers are **little-endian**. Strings use UTF-8.

1. **Fixed File Preamble**
   - `byte[4] magic`: ASCII `"TWR1"` (`0x54 0x57 0x52 0x31`).
   - `uint16 formatVersion`: `1`.
   - `uint16 flags`: reserved (`0`).
   - `uint32 manifestByteLength`: byte length of the following UTF-8 JSON manifest.
2. **Uncompressed JSON Manifest (`manifestByteLength` bytes)**
   - Serialized `ReplayManifest` containing run metadata and `segments[]`, where each `SegmentManifest` stores `payloadOffset` (absolute byte offset from start of file) and `payloadCompressedLength` (byte count of the GZip blob).
   - Fast library scanning reads ONLY Preamble + Manifest (`< 4 KB` typically), never touching the payload blobs.
3. **Per-Segment Compressed Payload Blobs (1 per segment, contiguous after manifest)**
   - Each blob is a standard GZip stream (`System.IO.Compression.GZipStream`) decompressing to a binary `SegmentPayload`:
     - `int32 playableFrameCount`
     - `int32 transitionFrameCount`
     - `int32 totalFrameCount` (`playableFrameCount + transitionFrameCount`)
     - Repeated `totalFrameCount` times (`ReplayFrame`):
       - `int32 frameIndex`
       - **Player Ragdoll Pose** (17 segments): `byte hasPose`; if `1`, 17x `(float px, py, pz, float rx, ry, rz, rw)`.
       - **Runner Camera**: `byte hasCamera`; if `1`, `(float px, py, pz, float rx, ry, rz, rw, float fov, byte cameraMode, float offset)`.
       - **Player Input**: `byte hasInput`; if `1`, `(float walkForward, float walkRight, float cameraPitch, float cameraYaw, float leftExtend, float rightExtend, uint16 actionBits, float mouseDeltaX, float mouseDeltaY)`.
       - **NetScope Frames**: `uint16 scopeCount`; repeated `scopeCount` times:
         - `byte scopeKind` (`1 = Player`, `2 = Scene`, `3 = Dynamic`)
         - `uint32 originalNetId`
         - `int32 stateBitLength` (`0` if no state stream); if `> 0`, `int32 stateByteLength` + `byte[stateByteLength]`
         - `int32 eventBitLength` (`0` if no event stream); if `> 0`, `int32 eventByteLength` + `byte[eventByteLength]`

Writes are ALWAYS atomic (write to `<path>.tmp`, flush, then move/replace `<path>`).

---

## Appendix B. `HSRTimer` PB & Lifecycle Contract

- `HSRTimer.PbStore.Instance` owns `<BepInEx config dir>/HSRTimer/pb/records.json`.
- `TimerCore.EndSegment` execution order on level completion:
  1. Run enabled tag rules `OnLevelExit` (raises any final-checkpoint / voiceline invalid flags).
  2. Call `PbStore.Instance.OnSegmentEnd(...)` -> evaluates IL PB and Mansion-prefix ML PB (skipped if `Flags.IsInvalid` or `SuppressPbRecording` or `!completed` or `retrying`), persists atomically if improved, returns `PbEvaluationResult`.
  3. Fire `TimerCore.SegmentEnded(SegmentEndInfo)` with timing, validity, tags, and `PbEvaluationResult`.
  4. Continue existing `SubsegmentManager.OnLevelEnd` and `MarkersManager.OnLevelEnd`.
  5. Complete `State.EndSegment` and `LastRunTicks` recording.
- `TimerCore.IsSuppressed`: evaluated from all registered external suppression predicates. When true, `TimerCore` skips `FixedUpdate` timing/transitions/rules, skips `Update` pause supplement & gameplay keybinds (while still allowing the settings panel toggle `MenuKey`!), and `TimingBoundaryPatches` become no-ops.
- `HudDisplayOverride`: external display snapshot registry driving `TimerHud` (including custom-text templates) while skipping live-only extras (`DrawTagExtras`, soft flags, `RetryTargetInvalidHint`, and marker edit-mode overlays) without mutating `TimerCore.State`; live `LeaderboardHud` and `MarkerOverlay` rendering are suppressed while `TimerCore.IsSuppressed` is true.

---

## Appendix C. Human Fall Flat Engine Invariants and Mitigations

- **C.1 `Game.Fall` vs `ReplayRecorder.isRecording`**: HFF's `Game.Fall` aborts level passing if `ReplayRecorder.isRecording` is true. During `TwilightReplay` recording, Harmony prefix/finalizer around `Game.Fall` temporarily suppresses `ReplayRecorder.isRecording` so level completion and campaign transitions proceed normally while `NetScope.Collect()` and the 12 event-emitting gameplay classes still see `isRecording == true`. Vanilla `ReplayRecorder.Update`, `PostSimulate`, `SubmitFrame`, and `Stop` are prefixed while `TwilightReplay` owns recording/playback so vanilla hotkeys (`KeypadMultiply`, `Space`, arrows) and `ReplayUI` never interfere.
- **C.2 `NetPlayer.netId` Non-Determinism**: `NetPlayer.netId` increments across Customization/MP visits (`8, 9, 10...`) and can collide with dynamic `ShatterBase` shard scopes. All `.twr` scope frames classify `NetPlayer` as `ScopeKind.Player` and match it by type (`scope is NetPlayer`) on playback rather than raw `netId`.
- **C.3 Level Reload Skipping**: `Game.LoadLevel` skips reloading if `currentLevelNumber == (int)levelNumber`, and `LaunchCustomLevel` always passes `0`. Before launching any replay level, `TwilightReplay` resets `Game.instance.currentLevelNumber = -1` and clears `workshopLevel`/`workshopLevelIsCustom` when loading non-workshop targets.
- **C.4 Playback Side-Effect Prevention**: During playback, `TwilightReplay` sets `Physics.autoSimulation = false` and installs playback-gated Harmony guards on `Level.LateUpdate`, `FreeRoamCam.Update`, `HumanHead.PlayBubble`, `Game.ShowPause`, `MenuSystem.BindCursor`, `GameSave.PassCheckpoint*`/`CompleteGame`/`StartFromBeginning`, `GameProgress.CustomLevelProgress`, `Game.EnterCheckpoint`, `StatsAndAchievements.*`, and `RatingMenu.LevelOver`. Every guard checks `ReplayPlaybackManager.IsPlaying` and immediately falls through to vanilla behavior when false.
- **C.5 Native Menu Safety**: `MenuSystem` and `LevelSelectMenu2` persist across scene loads; injected buttons/overlays MUST check for existing instances to avoid leaking duplicates. Custom `MenuTransition` pages MUST be created inactive before `AddComponent`, add `RectTransform` and `CanvasGroup` in `Awake()`, and ensure a `GraphicRaycaster` exists on the parent `Canvas` in `OnTansitionedIn()`.
