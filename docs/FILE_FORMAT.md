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
  - **Per-Segment Metadata**: `levelKey`, `machineLevelId`, `levelType`
    (`WorkshopItemSource`), `levelNumber`, `workshopId`, `levelFolder`,
    `displayName`, `levelNetHash`, `segmentDurationTicks`, `segmentDurationMs`,
    `cumulativeDurationMs`, `isValid`, `invalidReasons[]`,
    `playableFrameCount`, `transitionFrameCount`, `payloadOffset`,
    `payloadCompressedLength`.
- **R4.3 Per-Frame Data Captured**
  - **Scene & Physics Objects (`NetScope` streams)**: every active
    `NetScope`'s bit-packed full-state `NetStream` (`UseBuffedSize()` bytes +
    exact bit length `position`) and optional `eventStream`, tagged with
    `ScopeKind` (`Player = 1`, `Scene = 2`, `Dynamic = 3`) and `originalNetId`
    so `NetPlayer` never collides with dynamic `ShatterBase` scopes across
    sessions ([Appendix C.2](ENGINE_INVARIANTS.md)).
  - **Dedicated 17-Segment Player Ragdoll Pose Track**: world position
    (`Vector3`) and rotation (`Quaternion`) of all 17 `Ragdoll` segments
    (`partBall`, `partHips`, `partWaist`, `partChest`, `partHead`,
    `partLeftArm`, `partLeftForearm`, `partLeftHand`, `partRightArm`,
    `partRightForearm`, `partRightHand`, `partLeftThigh`, `partLeftLeg`,
    `partLeftFoot`, `partRightThigh`, `partRightLeg`, `partRightFoot`). Serves
    both to reproduce the 4 non-networked hand/foot segments accurately during
    full-scene playback and as the forward-compatible data track for Phase 2
    Ghost Mode.
  - **Runner Camera Track**: world `position`, world `rotation`, `fieldOfView`,
    `CameraMode`, and `offset` captured from `CameraController3`.
  - **Player Input Track**:
    - Semantic controls: `walkForward`, `walkRight`, `cameraPitch`,
      `cameraYaw`, `leftExtend`, `rightExtend`, bitmask of actions (`Jump`,
      `LeftGrab`, `RightGrab`, `Unconscious`, `ShootFirework`, `MoveForward`,
      `MoveBack`, `MoveLeft`, `MoveRight`), plus raw mouse delta
      (`mouseDeltaX`, `mouseDeltaY` in GUI pixels matching
      `TwilightInputOverlay.MouseCursorOverlay`).
    - Used to drive `TwilightInputOverlay` during playback and preserved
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
   - Serialized `ReplayManifest` containing run metadata and `segments[]`,
     where each `SegmentManifest` stores `payloadOffset` (absolute byte offset
     from start of file) and `payloadCompressedLength` (byte count of the GZip
     blob).
   - Fast library scanning reads ONLY Preamble + Manifest (`< 4 KB` typically),
     never touching the payload blobs.
3. **Per-Segment Compressed Payload Blobs (1 per segment, contiguous after
   manifest)**
   - Each blob is a standard GZip stream (`System.IO.Compression.GZipStream`)
     decompressing to a binary `SegmentPayload`:
     - `int32 playableFrameCount`
     - `int32 transitionFrameCount`
     - `int32 totalFrameCount` (`playableFrameCount + transitionFrameCount`)
     - Repeated `totalFrameCount` times (`ReplayFrame`):
       - `int32 frameIndex`
       - **Player Ragdoll Pose** (17 segments): `byte hasPose`; if `1`, 17x
         `(float px, py, pz, float rx, ry, rz, rw)`.
       - **Runner Camera**: `byte hasCamera`; if `1`,
         `(float px, py, pz, float rx, ry, rz, rw, float fov, byte cameraMode,
         float offset)`.
       - **Player Input**: `byte hasInput`; if `1`,
         `(float walkForward, float walkRight, float cameraPitch, float
         cameraYaw, float leftExtend, float rightExtend, uint16 actionBits,
         float mouseDeltaX, float mouseDeltaY)`.
       - **NetScope Frames**: `uint16 scopeCount`; repeated `scopeCount` times:
         - `byte scopeKind` (`1 = Player`, `2 = Scene`, `3 = Dynamic`)
         - `uint32 originalNetId`
         - `int32 stateBitLength` (`0` if no state stream); if `> 0`,
           `int32 stateByteLength` + `byte[stateByteLength]`
         - `int32 eventBitLength` (`0` if no event stream); if `> 0`,
           `int32 eventByteLength` + `byte[eventByteLength]`

Writes are ALWAYS atomic (write to `<path>.tmp`, flush, then move/replace
`<path>`).
