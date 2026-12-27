# Automatic Recording and Save Policies

Part of the [TwilightReplay Specification](README.md). Covers **R3**.

---

## R3. Automatic Recording and Save Policies

- **R3.1 Master Toggle**
  - Controlled by `RecordingEnabled` (boolean, default `true`).
  - When disabled, no recording occurs and no frame buffers are allocated.
  - When enabled in singleplayer
    (`NetGame.isLocal && !NetGame.isServer && !NetGame.isClient`) and not
    playing back a replay, recording starts automatically on every playable
    level entry (excluding the Credits epilogue `InEpilogueSegment`).
- **R3.2 Save Policies (`SavePolicy`)**
  - **`SaveOnAnyPass`** (default): when a recording session finalizes, save a
    `.twr` file if at least one level was completed
    (`completedSegments.Count >= 1`). Invalid runs ARE saved, flagged
    `IsValid = false` with recorded `InvalidReasons`, and routed to the
    `Invalid` category.
  - **`SaveOnPb`**: when a recording session finalizes, save a `.twr` file ONLY
    if a valid completed run (or valid completed prefix prior to invalidation)
    broke at least one IL PB (`IsNewIlPb`) OR at least one Mansion-starting
    consecutive prefix PB (`IsNewMlPrefixPb`). Invalid runs never trigger
    saving under `SaveOnPb`.
    - Edge case: if a player completes Level 1 validly (breaking Level 1 IL PB)
      and later becomes invalid on Level 2, evaluating the valid prefix
      (Level 1) preserves that valid PB replay rather than silently discarding
      it.
- **R3.3 Session Boundaries, Mid-Run Exit, Pause, and Retry**
  - **Pause**: when the game is paused (`GameState.Paused` /
    `Time.timeScale == 0`), physics steps halt; no empty/duplicate frames are
    recorded during pause.
  - **Level Completion (Built-In Campaign advance)**:
    - When `Game.Fall` detects a pass (`GameFallBoundaryPatch` / `SegmentEnded`
      with `Completed == true`), the current segment's playable portion ends at
      that exact physics tick (`PlayableFrameCount`).
    - Because the player character continues falling through the sky while the
      next level loads (`Game.PassLevel` -> `Game.LoadLevel`), the recorder
      MUST continue capturing transition frames (17-segment player pose +
      2-bit `underwaterState` + `NetPlayer` events + runner camera + player
      inputs) into the completed segment until the next level's
      `SegmentStarted` fires (or the session ends).
    - `Game.Fall` MUST NOT be aborted by `ReplayRecorder.isRecording == true`
      ([Appendix C.1](ENGINE_INVARIANTS.md)).
  - **Level Completion (Final Campaign Level / Standalone EditorPick /
    Workshop)**:
    - Finalizes the completed segment and immediately evaluates the save policy
      when the run completes (`RunEnded` / Credits entry / exit to menu).
  - **Mid-Run Exit to Menu, Manual Reset, or One-Key Retry**:
    - Any in-progress, unfinished current level buffer is discarded.
    - All already-completed segments in the current session are evaluated
      against the active `SavePolicy` and saved if qualified, then the session
      resets cleanly for the next run.
