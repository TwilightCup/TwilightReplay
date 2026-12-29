# Settings Panel, Config Persistence, and Localization

Part of the [TwilightReplay Specification](README.md). Covers **R8**.

---

## R8. Settings Panel (HSRTimer Tab), Config Persistence, and Localization

- **R8.1 HSRTimer Settings Panel Tab**
  - Registers one tab with
    `HSRTimer.SettingsPanelTabRegistry.Instance.Register(this, tab)`
    implementing `ILocalizableSettingsPanelTab`.
  - Subscribes to `SettingsPanelTabRegistry.Instance.SettingsSaved` to save
    `settings.ini` in lockstep with `HSRTimer` (unsubscribes in `OnDestroy`).
  - No standalone IMGUI settings window is required because `HSRTimer` is a
    hard dependency.
- **R8.2 Configurable Settings
  (`<BepInEx config dir>/TwilightReplay/settings.ini`)**
  - Tolerant `key = value` INI persistence (malformed lines warn and fall back
    to defaults).
  - Options exposed in the tab:
    - `RecordingEnabled` (`bool`, default `true`)
    - `SavePolicy` (`SaveOnAnyPass` | `SaveOnPb`, default `SaveOnPb`)
    - `PlayerNameOverride` (`string`, default `""` — blank uses Steam persona
      name)
    - `ReplaysDirectory` (`string`, default `"replays"` relative to
      `<BepInEx config dir>/TwilightReplay/`)
    - `FreecamSpeed` (`float`, default `12.0`, range `1.0`–`60.0`)
    - `OrbitSensitivity` (`float`, default `2.5`, range `0.2`–`10.0`)
    - Hotkeys (interactive press-to-rebind matching `HSRTimer` style):
      - `KeyPlayPause` (`Space`)
      - `KeyToggleHud` (`H`)
      - `KeyRewind` (`LeftArrow`)
      - `KeyFastForward` (`RightArrow`)
      - `KeyFramePrev` (`Comma`)
      - `KeyFrameNext` (`Period`)
      - `KeyCycleCamera` (`C`)
      - `KeySpeedDown` (`LeftBracket`)
      - `KeySpeedUp` (`RightBracket`)
      - `KeySpeedFineDown` (`DownArrow`)
      - `KeySpeedFineUp` (`UpArrow`)
      - `KeySpeedReset` (`Delete`)
    - `DebugLogging` (`bool`, default `false` — when enabled, logs extra
      lifecycle and normal-usage performance diagnostics to BepInEx log)
- **R8.3 Localization**
  - Follows `HSRTimer`'s localization format (`KEY:Value`, `#` comments,
    `__LANG_NAME__`, UTF-8 without BOM) and lookup chain
    (`active -> en -> key`).
  - Ships embedded `en.txt` (mandatory English base) and `zh-Hans.txt`
    (Simplified Chinese), seeded to
    `<BepInEx config dir>/TwilightReplay/lang/` on first run so users can
    override/add translations.
  - All settings tab labels, playback HUD labels, exit dialog strings,
    `LevelSelectMenu2` overlay/button strings, and console feedback are
    localized (`ReplaysMenu` and console logs remain English-only).
