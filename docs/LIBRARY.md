# Logical Mapping, Categorization, and Standalone Export

Part of the [TwilightReplay Specification](README.md). Covers **R5**.

---

## R5. Logical Mapping, Categorization, and Standalone Export

- **R5.1 Single-File Multi-View Projection**
  - A multi-level `.twr` (`segments.Count >= 2`) is stored once on disk and
    projected logically by the Replay Library into all applicable views:
    - **Single-Level (IL) Views**: each segment `i` in every `.twr` (both
      single-level and multi-level files) appears as an entry under its level
      (`levelKey`), displaying `segment.segmentDurationMs`. Playing it loads
      that level and plays ONLY frames `[0 .. playableFrameCount - 1]`
      (omitting `transitionFrameCount`).
    - **Multi-Level (ML) Views** (for files with `segments.Count >= 2`):
      - If `!isValid`: projected into the **`Invalid`** category (showing total
        duration and invalid reasons).
      - If `isValid && isMansionRun`: projected with **prefix inclusion** into
        every reached standard category:
        - `Aztec%` (`maxMansionEndLevel >= 8`): displays `cumulativeDurationMs`
          of the `B8` (`Aztec`) segment.
        - `Dark%` (`maxMansionEndLevel >= 9`): displays `cumulativeDurationMs`
          of the `B9` (`Dark`) segment.
        - `Steam%` (`maxMansionEndLevel >= 10`): displays
          `cumulativeDurationMs` of the `B10` (`Steam`) segment.
        - `Any%` (`maxMansionEndLevel >= 12`): displays `cumulativeDurationMs`
          of the `B12` (`Intro_Reprise`) segment.
      - **`Misc`** category: valid multi-level runs whose final endpoint is NOT
        one of the four standard endpoints (`8`, `9`, `10`, `12`) or that did
        not start from Mansion (`B0`). (A valid Mansion run ending at `B11`
        appears in `Aztec%`, `Dark%`, `Steam%` via prefix inclusion and in
        `Misc` for its full `B0..B11` run.)
- **R5.2 Prefix-Included Multi-Level Playback**
  - Launching a prefix-included entry (for example, opening an `Any%` replay
    from the `Steam%` list) plays the entire multi-level replay from its first
    level (`Mansion`) through its final recorded level, using normal per-level
    end markers on the timeline (no forced early stop and no special extra
    markers).
- **R5.3 Standalone Single-Level Export**
  - Any single-level entry projected from a multi-level `.twr` supports an
    **Export Single Level** action.
  - Exporting decompresses only that segment, keeps ONLY
    `[0 .. playableFrameCount - 1]` (stripping `transitionFrameCount`), resets
    `isMansionRun` / `maxMansionEndLevel` to single-level metadata
    (`segments.Count == 1`, `totalDurationMs = segmentDurationMs`), and writes
    a new standalone `.twr` file atomically to the replays directory, then
    refreshes the index.
- **Indexing & Caching**
  - The Replay Library caches parsed manifests by file path, size, and
    last-write timestamp during refreshes and applies incremental index updates
    on save, delete, and single-level export so large replay folders refresh
    without re-reading unchanged files.
