# Human Fall Flat Engine Invariants and Mitigations

Part of the [TwilightReplay Specification](README.md). Covers **Appendix C**.

---

## Appendix C. Human Fall Flat Engine Invariants and Mitigations

- **C.1 `Game.Fall` vs `ReplayRecorder.isRecording`**: HFF's `Game.Fall` aborts
  level passing if `ReplayRecorder.isRecording` is true. During
  `TwilightReplay` recording, Harmony prefix/finalizer around `Game.Fall`
  temporarily suppresses `ReplayRecorder.isRecording` so level completion and
  campaign transitions proceed normally while `NetScope.Collect()` and the 12
  event-emitting gameplay classes still see `isRecording == true`. Vanilla
  `ReplayRecorder.Update`, `PostSimulate`, `SubmitFrame`, and `Stop` are
  prefixed while `TwilightReplay` owns recording/playback so vanilla hotkeys
  (`KeypadMultiply`, `Space`, arrows) and `ReplayUI` never interfere.
- **C.2 `NetPlayer.netId` Non-Determinism**: `NetPlayer.netId` increments
  across Customization/MP visits (`8, 9, 10...`) and can collide with dynamic
  `ShatterBase` shard scopes. All `.twr` event tracks classify `NetPlayer` as
  `ScopeKind.Player` and match it by type (`scope is NetPlayer`) on playback
  rather than raw `netId` (while player transforms and underwater state are
  driven directly by the unified 17-segment pose track).
- **C.3 Level Reload Skipping**: `Game.LoadLevel` skips reloading if
  `currentLevelNumber == (int)levelNumber`, and `LaunchCustomLevel` always
  passes `0`. Before launching any replay level, `TwilightReplay` resets
  `Game.instance.currentLevelNumber = -1` and clears
  `workshopLevel`/`workshopLevelIsCustom` when loading non-workshop targets.
- **C.4 Playback Side-Effect Prevention**: During playback, `TwilightReplay`
  sets `Physics.autoSimulation = false` and installs playback-gated Harmony
  guards on `Level.LateUpdate`, `FreeRoamCam.Update`, `HumanHead.PlayBubble`,
  `Game.ShowPause`, `MenuSystem.BindCursor`, `GameSave.PassCheckpoint*`,
  `GameSave.CompleteGame`, `GameSave.StartFromBeginning`,
  `GameProgress.CustomLevelProgress`, `Game.EnterCheckpoint`,
  `StatsAndAchievements.*`, and `RatingMenu.LevelOver`. Every guard checks
  `ReplayPlaybackManager.IsPlaying` and immediately falls through to vanilla
  behavior when false.
- **C.5 Native Menu Safety**: `MenuSystem` and `LevelSelectMenu2` persist
  across scene loads; injected buttons/overlays MUST check for existing
  instances to avoid leaking duplicates. Custom `MenuTransition` pages MUST be
  created inactive before `AddComponent`, add `RectTransform` and `CanvasGroup`
  in `Awake()`, and ensure a `GraphicRaycaster` exists on the parent `Canvas`
  in `OnTansitionedIn()`.
- **C.6 Vanilla `CompleteLevel()` One-Way State & Unity 2017 Async Preload Drain**:
  Vanilla `BuiltinLevel.CompleteLevel()` invokes `DisableOnExit.ExitingLevel`
  and `NetScope.ExitingLevel` directly inside the active level scene (without
  loading `"Empty"`), deactivating level geometry and marking scene scopes as
  exiting. Because many `HumanAPI` components (such as `SoundManager.OnEnable`)
  are not safe to re-enable after `DisableOnExit`, seeking back from a
  completed transition state into playable frames of the same segment always
  reloads the level cleanly. Furthermore, Unity 2017 cannot cancel an in-flight
  `AsyncOperation` held at `allowSceneActivation = false` — calling
  `LoadScene("Empty")` (such as inside `App.PauseLeave`) before releasing it
  deadlocks Unity's scene queue. On abort or exit during preload,
  `TwilightReplay` sets `allowSceneActivation = true`, keeps `HSRTimer`
  suppressed and `Physics.autoSimulation = false` until `isDone`, skips
  `Game.AfterLoad`, ensures `App.state == AppSate.PlayLevel` before calling
  `App.PauseLeave`, and then completes menu teardown, player reset, and
  restoration of the originating menu screen cleanly.
