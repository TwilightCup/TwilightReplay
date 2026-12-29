# Full-Scene Playback Engine

Part of the [TwilightReplay Specification](README.md). Covers **R6**.

---

## R6. Full-Scene Playback Engine, Controls, Cameras, and Overlay Sync

- **R6.1 Level Launch and Multi-Level Chaining**
  - Launches Built-In (`LaunchSinglePlayer`), Editor Pick
    (`LaunchSinglePlayer`), Subscribed Workshop
    (`LaunchSinglePlayer(workshopId, Subscription)`), and Local Workshop
    (`LaunchCustomLevel("lvl:...", LocalWorkshop)`).
  - Always clears `Game.instance.currentLevelNumber = -1` before loading (and
    clears `workshopLevel = null; workshopLevelIsCustom = false` for
    non-workshop targets) so replaying the same level or switching Local
    Workshop levels never silently skips scene load
    ([Appendix C.3](ENGINE_INVARIANTS.md)).
  - Arms playback on `Game.AfterLoad` before live simulation disturbs the
    scene.
  - In multi-level mode, crossing from segment `i`'s playable frames
    (`playableFrameCount`) into its recorded inter-level transition frames
    follows HFF's vanilla level-passing mechanism directly inside level `i`'s
    scene without loading `"Empty"`: it calls
    `Game.currentLevel.CompleteLevel()` (triggering `DisableOnExit.ExitingLevel`
    to hide level geometry and `NetScope.ExitingLevel` to mark level scopes as
    exiting), sets `Game.instance.state = GameState.LoadingLevel`, releases
    segment `i`'s `Scene`/`Dynamic` scope streams while retaining its frame
    list and `NetPlayer` event stream, and preserves level `i`'s own sky, fog,
    lighting, clouds, and camera attachment so all three camera modes remain
    active.
  - While normal playback advances through the transition frames, the engine
    concurrently decodes segment `i + 1`'s `.twr` payload on a background
    thread and (after matching vanilla `Game.PassLevel`'s 1-frame yield)
    preloads segment `i + 1`'s scene directly via `LoadSceneAsync(..., Single)`
    with `allowSceneActivation = false` (displaying HFF's vanilla
    `SubtitleManager` loading progress ring).
    - If playback preloads faster than recording (or playback is slowed down /
      paused), scene activation is held until all recorded transition frames
      finish and playback is unpaused.
    - If playback loads slower than recording (or `transitionFrameCount == 0`),
      playback pauses and waits at the tail end of the transition segment
      (`frameCount - 1`, bumping `Application.backgroundLoadingPriority` to
      `High`) until preloading finishes, then activates segment `i + 1` at
      frame `0` seamlessly.
  - Scrubbing or single-frame stepping directly into a transition frame of the
    currently loaded segment calls `CompleteLevel()` immediately in an idle
    inspection state (displaying that frame's falling pose and camera without
    launching an uncancellable preload until playback resumes and scrubbing
    ends). Seeking into a transition frame of a different segment loads that
    segment's scene and completes it inside `Game.AfterLoad` before the first
    frame renders. While a background preload or scene load is in flight,
    timeline seeking, rewind/fast-forward, and single-frame stepping are locked
    while pause, speed presets, camera switching, and ESC exit remain
    responsive.
  - Scrubbing or clicking a level marker that targets a playable frame of
    another segment (or back into segment `i`'s playable frames after
    `CompleteLevel()` has run) reloads that target level cleanly and seeks
    immediately to the target frame.
- **R6.2 Simulation Isolation and Smooth Interpolation**
  - Keeps `ReplayRecorder.isPlaying == true` (while overriding
    `ReplayRecorder.Update`, `PostSimulate`, and `Play`) so HFF's ~35 networked
    gameplay scripts disable simulation cleanly.
  - Sets `Physics.autoSimulation = false` for the duration of playback
    (restoring `true` on exit) and suppresses `Level.LateUpdate`,
    `FreeRoamCam.Update`, `HumanHead.PlayBubble`, `GameSave.*`,
    `GameProgress.CustomLevelProgress`, `Game.EnterCheckpoint`,
    `StatsAndAchievements.*`, `RatingMenu.LevelOver`, and `HSRTimer`
    ([Appendix C.4](ENGINE_INVARIANTS.md)).
  - Keeps `Time.timeScale == 1f`; advances a floating-point `frameCursor`
    during `NetGamePre.LateUpdate` (`PreLateUpdate`) using
    `Time.unscaledDeltaTime * playbackSpeed / fixedDeltaTime`.
  - Applies interpolated `NetScope.RenderState(frames, frameInt, frameFrac)`
    and `NetScope.PlaybackEvents` for every matched `Scene`/`Dynamic` scope
    (matched by `netId`, with run-length state plateaus pushed using
    refcounted `NetStream` endpoints). For `NetPlayer` (`ScopeKind.Player`,
    matched by `scope is NetPlayer`), replays only `NetScope.PlaybackEvents`
    while driving all 17 player ragdoll segment transforms directly from the
    unified pose track (`fullOverride = true`) and restoring underwater audio
    via `HumanHead.ApplyUnderwaterState` (resetting to `0` on non-reset stop).
- **R6.3 Transport Controls**
  - **Play / Pause** toggle (button + hotkey, default `Space`).
  - **Scrubbable timeline slider** spanning the entire playback session (global
    frame axis across all segments in multi-level mode, or playable frames in
    single-level mode), supporting click-to-seek and drag-to-scrub.
  - **Per-level boundary markers** rendered on the timeline at the end of each
    level segment in multi-level playback; clicking a marker jumps directly to
    that boundary (or level start/end).
  - **Playback speed controls**:
    - **5 speed presets**: `0.25x`, `0.5x`, `1x`, `2x`, `4x` (selectable via
      HUD buttons or preset speed hotkeys, default `[` / `]`).
    - **Fine speed adjustment**: steps playback speed by `+/-0.1x` within
      `0.1x`–`4x` (default `DownArrow` / `UpArrow`) and resets directly back to
      `1x` (default `Delete`, or clicking the `1x` HUD slot).
  - **Rewind / Fast-Forward**: jumps backward or forward by a speed-scaled
    replay duration (`5s * playbackSpeed`, e.g., `5s` at `1x`, `2.5s` at `0.5x`,
    `10s` at `2x`) while preserving the current play/pause state (HUD buttons
    displaying the current step + hotkeys, default `LeftArrow` / `RightArrow`).
  - **Single-frame stepping**: Previous Frame / Next Frame (buttons + hotkeys,
    default `,` / `.`), automatically pausing playback so users can inspect
    exact frames. While paused, scrolling the mouse wheel over the timeline
    scrubber also steps frame-by-frame (scroll up for next frame, scroll down
    for previous frame).
- **R6.4 Three Camera Modes**
  - Disables `CameraController3.enabled` during playback and drives
    `cameraController.transform` and `cameraController.gameCam.fieldOfView`
    directly in `LateUpdate` (after `NetScope.Apply`), updating
    `cameraController.offset` so `RagdollTransparency` behaves properly:
    1. **Original Runner Camera**: linearly/spherically interpolates the
       recorded runner camera `position`, `rotation`, and `FOV`.
    2. **Free Orbit Follow Camera**: orbits around the player's
       `partHips`/`partHead` target; viewer drags with right-mouse (or
       left-mouse off HUD) to rotate yaw/pitch and scrolls mouse wheel to
       adjust distance.
    3. **Full Freecam (Fly Camera)**: 6-DOF free camera controlled by `WASD`
       (horizontal), `Q`/`Z` (up/down), `LeftShift` (boost), mouse look while
       holding right-mouse or cursor-locked, scroll wheel adjusts fly speed,
       and calls `Listener.instance.OverrideTransform(gameCam.transform)`
       (restored when switching out of Freecam or exiting playback).
  - Mode cycle via HUD button or hotkey (default `C`).
- **R6.5 Playback Control Bar (IMGUI)**
  - Anchored to the bottom of the screen during playback, displaying: runner
    name, current level & category badge, scrubbable timeline with level-end
    markers, current/total formatted time (`MM:SS.mmm` / frame number),
    Play/Pause, Rewind/Fast-Forward, Prev/Next Frame, speed buttons
    (`0.25x`–`4x`, displaying any custom non-preset speed highlighted in orange
    in the `1x` slot where clicking resets back to `1x`), camera mode toggle,
    and Exit button.
  - Visibility toggled by configurable hotkey (default `H`) for unobstructed
    viewing/recording.
  - Releases the mouse cursor whenever the HUD bar is visible and not actively
    dragging orbit/freecam look (via `MenuSystem.BindCursor` patch /
    `EnterMenuInputMode`).
- **R6.6 ESC Exit Confirmation**
  - Intercepts `Game.ShowPause` during playback so pressing `ESC` (or
    controller Menu) directly opens a **Confirm Exit Replay** dialog (pausing
    playback while open and unlocking the cursor).
  - When entering playback from a restorable main-menu screen
    (`App.state == AppSate.Menu` and `MenuSystem.state == MainMenu`), captures
    the originating `MenuTransition` and screen-specific browsing state
    (`ReplaysMenu` category/level, focus pane, selected replay, and scroll
    offsets; `LevelSelectMenu2` `displayMode`, selected level card, and
    single-level overlay scroll offset; or any other restorable main-menu
    page when launched via console), preserving that original return target
    across replay-to-replay switches while already playing.
  - **Confirm**: cleanly restores all modified engine state
    (`cameraController.enabled = true`, `Listener` override cleared,
    `SubtitleManager` progress cleared, `ReplayRecorder` state `None`,
    `HSRTimer` unsuppressed, `TwilightInputOverlay` override cleared,
    `MenuSystem.keyboardState = KeyboardState.None`, `Time.timeScale = 1f`),
    drains any in-flight `allowSceneActivation = false` transition preload
    before leaving ([Appendix C.6](ENGINE_INVARIANTS.md)), invokes
    `App.instance.PauseLeave(false)` with a lowest-priority `App.PauseLeave`
    prefix active only for TwilightReplay's exit so other mods' `PauseLeave`
    hooks still execute while replacing vanilla's hardcoded `MainMenu` /
    `ShowSubscribed` / `RatingMenu` redirects with level unload + `"Empty"`
    scene transition, resets the persistent local player character via
    `NetGame.instance.StopLocalGame()` / `NetGame.instance.StartLocalGame()`
    (matching vanilla customization exit so the ragdoll never receives a snap
    impulse or abnormal posture), shows the captured origin screen (falling
    back to `MainMenu` if playback was started outside a restorable menu, e.g.
    from live gameplay via console), and finally restores
    `Physics.autoSimulation = true`.
  - **Cancel** (or pressing `ESC` again): dismisses the dialog and resumes
    playback.
- **R6.7 `TwilightInputOverlay` Synchronization (Optional Soft Hook)**
  - On startup, checks if assembly/type `TwilightInputOverlay.InputState` and
    `TwilightInputOverlay.MouseCursorOverlay` are loaded.
  - If present, installs Harmony prefixes active ONLY while `TwilightReplay` is
    playing a replay:
    - `InputState.IsHeld(KeyCode key)`: resolves `key` against the viewer's
      `Options.keyboardBindings`
      (Forward/Back/Left/Right/Jump/LeftHand/RightHand/Unconscious) and returns
      the corresponding bit from the current replay frame's recorded input
      snapshot.
    - `MouseCursorOverlay.ReadMouseDelta(SettingsModel)`: returns the recorded
      frame's mouse delta scaled by playback speed (or `Vector2.zero` while
      paused, during blocking level loads, or while waiting at the tail end of
      an inter-level transition), so both key grids, Raining Keys, and the
      mouse cursor trail play back faithfully.
- **R6.8 `HSRTimer` HUD Time Synchronization**
  - Registers a zero-allocation `HudDisplayOverride` provider
    (`ReplayPlaybackManager.SuppressionSourceId`, see
    [R2.5](HSRTIMER_INTEGRATION.md)) alongside `TimerCore.RegisterSuppression`,
    populating a reusable `HudDisplaySnapshot` from the single authoritative
    `ComputeCurrentTiming` helper shared with `PlaybackHud` (`CurrentElapsedMs`
    and `CurrentSegmentElapsedMs`).
  - Synchronizes Game Time, Segment Time, Last Segment, Total at Last Segment,
    Current State (`LoadingLevel`, `PlayingLevel`, `Paused`), Wake Up Time
    (recorded authoritatively from `HSRTimer`'s `RunState.WakeUpTicks` whenever
    `HSRTimer` tracks the active measurement, with respawn fallback when the
    recorder had `OnlyRecordFirstWakeUpTime` enabled; evaluated from
    per-segment recorded `wakeUps[]` respecting the viewer's
    `OnlyRecordFirstWakeUpTime` setting, clearing to `null` before wake-up,
    during respawns, and during loading/transition frames), recorded
    `EnabledTags` (empty array hides the tags line and renders no-tags in
    `{category}`), and accumulated recorded `InvalidReasons` (accumulated
    case-insensitively across segments `0..i` with fallback to
    `manifest.invalidReasons`), ensuring `HSRTimer` custom-text templates stay
    consistent with the replay without mutating `TimerCore.State` or
    `Time.timeScale`.
  - Playable frame `f` (`0 .. playableFrameCount - 1`), captured at
    `PostSimulate` after physics step `f + 1`, displays `f + 1` elapsed ticks
    (clamped to `segmentDurationMs`) so every frame—including the wake-up frame
    and the final pass frame when scrubbing or single-frame stepping—matches
    live `HSRTimer` frame-for-frame.
  - Real-time and Last Run fields are left `null`; during inter-level
    transition frames and upon reaching the final completed frame, Game Time
    and Segment Time freeze at the exact recorded segment/cumulative endpoint
    duration (honoring `segmentDurationTicks` and pause deltas for
    `ForceFrameTiming`-compatible playback).
  - Cleanly unregisters the override and resets display tags/completion flags
    on exit (`Stop` / `OnDestroy`), immediately restoring `HSRTimer`'s live HUD
    state.
