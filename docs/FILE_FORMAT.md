# Recorded Data and `.twr` Binary File Format

Part of the [TwilightReplay Specification](README.md). Covers **R4** and
**Appendix A**.

---

## R4. Recorded Data and `.twr` Binary File Format

- **R4.1 Self-Contained Shareable File**
  - Each saved run produces a single `.twr` file under the configured replays
    directory (default `<BepInEx config dir>/TwilightReplay/replays/`).
  - Sharing a replay requires sending only that single `.twr` file; placing a
    received `.twr` file into the replays directory and refreshing makes it
    immediately playable with the original runner's name, timing, tags, and
    validity preserved.
- **R4.2 Runner Identity and Metadata**
  - **Player Name**: populated at save time from `PlayerNameOverride` if
    non-empty; otherwise from `SteamFriends.GetPersonaName()` when
    `SteamManager.Initialized` is true; otherwise `"Player"`.
  - **No Skin Data**: player customization/skin textures and models are NOT
    stored; playback renders using the local viewer's active character
    appearance.
  - **Run Metadata**: format version, `TwilightReplay` version, `HSRTimer`
    version, replay GUID, UTC timestamp (`createdUtc`), `playerName`,
    `categoryKey`, `enabledTags[]`, `isValid`, `invalidReasons[]`,
    `isMansionRun`, `maxMansionEndLevel`, `totalPlayableTicks`,
    `totalDurationMs`, `fixedDeltaTime`, and `segments[]`.
  - **Canonical Tags & Filename Abbreviation**: `categoryKey` and
    `enabledTags[]` always store full canonical `HSRTimer` tag IDs (never
    2-letter abbreviations; untagged is `"Any"`). Generated `.twr` filenames
    (`TwrFormat.GenerateFileName`) format the category segment with
    `HSRTimer.TagDisplay.FormatCategoryKeyShort(...)` (2-letter codes such as
    `CP`, `NC`, `JL`, `VO`, `GL`, `NE`, `CO`, or `Any`; custom tags without a
    short name fall back to their raw ID).
  - **Per-Segment Metadata**: `levelKey`, `machineLevelId`, `levelType`
    (`WorkshopItemSource`), `levelNumber`, `workshopId`, `levelFolder`,
    `displayName`, `levelNetHash`, `segmentDurationTicks`, `segmentDurationMs`,
    `cumulativeDurationMs`, `isValid`, `invalidReasons[]`,
    `playableFrameCount`, `transitionFrameCount`, `payloadOffset`,
    `payloadCompressedLength`, and optional `wakeUps[]` (`startFrame`,
    `wakeFrame`, `wakeTicks`, `wakePauseMs`).
- **R4.3 Per-Frame Data Captured**
  - **Scene & Physics Objects (`NetScope` columnar tracks)**: every active
    `Scene` and `Dynamic` `NetScope`'s bit-packed full-state `NetStream`
    (`UseBuffedSize()` bytes + exact bit length `position`) is run-length
    deduplicated live across consecutive identical frames into
    `ScopeStateTrack` runs (`[startFrame .. startFrame + holdFrames]`), and
    optional `eventStream` entries are recorded in `ScopeEventTrack` across
    all kinds (`Player = 1`, `Scene = 2`, `Dynamic = 3`) tagged with
    `originalNetId` so `NetPlayer` never collides with dynamic `ShatterBase`
    scopes across sessions ([Appendix C.2](ENGINE_INVARIANTS.md)). The
    redundant `NetPlayer` `NetBody` full-state stream is omitted because the
    unified 17-segment pose track plus 2-bit `underwaterState` replaces it.
  - **Dedicated 17-Segment Player Ragdoll Pose Track + `underwaterState`**:
    world position (`Vector3`) and rotation (`Quaternion`) of all 17 `Ragdoll`
    segments (`partBall`, `partHips`, `partWaist`, `partChest`, `partHead`,
    `partLeftArm`, `partLeftForearm`, `partLeftHand`, `partRightArm`,
    `partRightForearm`, `partRightHand`, `partLeftThigh`, `partLeftLeg`,
    `partLeftFoot`, `partRightThigh`, `partRightLeg`, `partRightFoot`) plus
    the 2-bit `HumanHead.underwaterState` (`0` = above water, `1` = underwater,
    `2` = drowned). Drives player transforms and underwater audio directly
    during full-scene playback (including the 4 non-networked hands/feet) and
    serves as the forward-compatible data track for Phase 2 Ghost Mode.
    Stored with precision-bounded skeletal predictive encoding (root/ball at
    1.0 mm, child local residuals at 2.0 mm, rotations via 2nd-order angular
    prediction + Log-Map at 0.05 deg step).
  - **Runner Camera Track**: world `position`, world `rotation`, `fieldOfView`,
    `CameraMode`, and `offset` captured from `CameraController3`. Stored with
    precision-bounded 2nd-order predictive encoding (1.0 mm position, 0.01 deg
    rotation using 2-DOF pitch/yaw when roll-free and away from gimbal lock or
    3-DOF Log-Map fallback, 0.01 deg FOV; `offset` recomputed on decode from
    camera-to-head distance).
  - **Player Input Track**:
    - Semantic controls: `walkForward`, `walkRight`, `cameraPitch`,
      `cameraYaw`, `leftExtend`, `rightExtend`, bitmask of actions (`Jump`,
      `LeftGrab`, `RightGrab`, `Unconscious`, `ShootFirework`, `MoveForward`,
      `MoveBack`, `MoveLeft`, `MoveRight`), plus raw mouse delta
      (`mouseDeltaX`, `mouseDeltaY` in GUI pixels matching
      `TwilightInputOverlay.MouseCursorOverlay`).
    - Stored with precision-bounded columnar delta encoding (axes quantized by
      `127`, angles by `100` with `cameraYaw` encoded as a residual against
      reconstructed camera yaw, XOR-delta `actionBits`, mouse deltas quantized by
      `10`). Used to drive `TwilightInputOverlay` during playback and preserved
      cleanly in the file for offline analysis.
- **R4.4 Fast-Index Binary Container Layout**
  - See **Appendix A** below for the exact byte layout.
  - Uncompressed UTF-8 JSON header/manifest at the beginning of `.twr` enables
    scanning hundreds of replay files in milliseconds without decompressing
    frame payloads.
  - Each segment's frame payload is compressed independently with `GZipStream`
    (`CompressionMode.Compress`, .NET 3.5 compatible) and addressed via
    `(payloadOffset, payloadCompressedLength)` in the manifest. This enables
    fast single-level loading from multi-level files and fast single-level
    export.

---

## Appendix A. `.twr` Binary File Format Specification

All integers are **little-endian**. Strings use UTF-8.

1. **Fixed File Preamble**
   - `byte[4] magic`: ASCII `"TWR1"` (`0x54 0x57 0x52 0x31`).
   - `uint16 formatVersion`: `1`.
   - `uint16 flags`: reserved (`0`).
   - `uint32 manifestByteLength`: byte length of the following UTF-8 JSON
     manifest.
2. **Uncompressed JSON Manifest (`manifestByteLength` bytes)**
   - Serialized `ReplayManifest` containing run metadata (with full canonical
     `categoryKey` and `enabledTags[]`) and `segments[]`,
     where each `SegmentManifest` stores `payloadOffset` (absolute byte offset
     from start of file) and `payloadCompressedLength` (byte count of the GZip
     blob).
   - Fast library scanning reads ONLY Preamble + Manifest (`< 4 KB` typically),
     never touching the payload blobs.
3. **Per-Segment Compressed Payload Blobs (1 per segment, contiguous after
   manifest)**
   - Each blob is a standard GZip stream (`System.IO.Compression.GZipStream`)
     decompressing to a columnar predictive binary `SegmentPayload`
     (`TwrPayloadCodec`). All signed channels use ZigZag64 + unsigned LEB128
     VarInt64; presence masks use `byte mode` (`0 = None`, `1 = AllPresent`,
     `2 = LSB-first bitmask[ceil(totalFrameCount / 8)]`). All vector and
     quaternion math uses pure C# `double` arithmetic for bit-exact
     encoder/decoder parity.
   - **Payload Header**:
     - `uint32 payloadMagic`: `0x53505754` (ASCII `"TWPS"`, little-endian)
     - `int32 playableFrameCount`
     - `int32 transitionFrameCount`
     - `int32 totalFrameCount`
   - **Section 1 — Player Pose + `underwaterState`**:
     - Presence mask for valid 17-segment poses. If `presentPoseCount > 0`:
       - `float rootPosScale` (`1000`), `float childPosScale` (`500`),
         `float rotStepDeg` (`0.05`), `byte poseFlags` (`0`).
       - `15 * 3` `float32` mean local rest offsets for child segments `2..16`
         (written in segment index order `2..16`).
       - 51 SoA position channels (ZigZag64-VarInt64, serialized in segment
         index order `0..16`, `x, y, z` per segment): Hips (`1`) world 2nd-order
         delta (`rootPosScale`), Ball (`0`) Hips-local 2nd-order delta
         (`rootPosScale`), segments `2..16` parent-local residual from rest
         offset (0th-order, `childPosScale`), closed-loop against reconstructed
         parent poses in topological order (`1` Hips root -> `0` Ball,
         `2..16` children).
       - 51 SoA rotation channels (ZigZag64-VarInt64, serialized in segment
         index order `0..16`, `x, y, z` per segment): world-space 2nd-order
         angular-velocity prediction + Log-Map quantized by `rotStepDeg`,
         closed-loop via Exp-Map.
     - `byte hasUnderwater` (`0` or `1`); if `1`, `byte[totalFrameCount]`
       clamped to `0..2`.
   - **Section 2 — Runner Camera**:
     - Presence mask. If `presentCamCount > 0`:
       - `byte camRotMode` (`0 = 2-DOF pitch/yaw`, `1 = 3-DOF Log-Map` when
         any frame has `|pitch| > 89°` or roll error `> 0.05°`),
         `float camPosScale` (`1000`), `float camAngleScale` (`100`),
         `float camFovScale` (`100`).
       - 3 position channels (2nd-order delta, closed-loop).
       - 2 rotation channels (`pitch`, unwrapped `yaw`, 2nd-order delta) if
         `camRotMode == 0`, or 3 Log-Map channels (`rotStepDeg = 1/camAngleScale`)
         if `camRotMode == 1`.
       - 1 FOV channel (2nd-order delta).
       - `byte[presentCamCount]` camera mode values.
       - `offset` is recomputed on decode from distance to head segment `4`
         (or `6f` when pose is absent).
   - **Section 3 — Player Input**:
     - Presence mask. If `presentInpCount > 0`:
       - `float axisScale` (`127`), `float angleScale` (`100`),
         `float mouseScale` (`10`).
       - SoA channels: `walkForward`, `walkRight`, `leftExtend`, `rightExtend`
         (1st-order delta), `cameraPitch` (1st-order delta), `cameraYawResidual`
         relative to reconstructed camera yaw (wrapped to `[-180, 180)`,
         unwrapped 1st-order delta), `actionBits` (XOR delta, unsigned VarInt64),
         `mouseDeltaX`, `mouseDeltaY` (direct 0th-order).
   - **Section 4 — Scene & Dynamic `NetScope` State Tracks (Lossless)**:
     - Sorted deterministically by `(scopeKind, originalNetId)`. Excludes
       `ScopeKind.Player`.
     - `ushort trackCount`; per track:
       - `byte scopeKind`, `uint32 originalNetId`, `int32 runCount`,
         `byte isFixedSize`.
       - `runCount` unsigned VarInt64 `frameDelta` (relative to previous run's
         `startFrame + holdFrames`, `0` baseline for first).
       - `runCount` unsigned VarInt64 `holdFrames`.
       - If `isFixedSize == 1`: `int32 fixedBitLength`, `int32 stride`, then
         `stride` columns of `runCount` bytes encoded with consecutive byte
         subtraction (`(cur - prev) & 0xFF`).
       - If `isFixedSize == 0`: repeated `runCount` times: `int32 bitLength`,
         `int32 byteLength`, `byte[byteLength]`.
   - **Section 5 — `NetScope` Event Tracks (All `ScopeKind`)**:
     - Sorted deterministically by `(scopeKind, originalNetId)`.
     - `ushort eventTrackCount`; per track:
       - `byte scopeKind`, `uint32 originalNetId`, `int32 eventCount`.
       - `eventCount` unsigned VarInt64 `frameDelta` (relative to previous
         event's `frameIndex`, `0` baseline for first).
       - `eventCount` unsigned VarInt64 `eventBitLength`.
       - `eventCount` unsigned VarInt64 `eventByteLength`.
       - Concatenated raw `eventBytes`.

Writes are ALWAYS atomic (write to `<path>.tmp`, flush, then move/replace
`<path>`).
