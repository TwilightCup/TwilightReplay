# TwilightReplay

A BepInEx 5 plugin for *Human: Fall Flat* that records and plays back singleplayer speedrun replays (`.twr`), built on top of `HSRTimer`.

## Key Features

- **Full-scene singleplayer replay recording & playback** for Built-In, Editor Pick, Subscribed Workshop, and Local Workshop levels.
- **Automatic recording with save policies** (`Save on any pass` / `Save on PB`) tied directly to `HSRTimer` timing, validity flags, tag categories, and unified personal best (PB) tracking.
- **Single-file multi-level runs with automatic logical mapping**:
  - Multi-level runs record inter-level falling/loading motion and appear in `Any%`, `Steam%`, `Dark%`, `Aztec%` (with prefix inclusion showing the endpoint's cumulative time), `Misc`, and `Invalid`.
  - Every completed level inside a multi-level run automatically appears in that level's single-level replay list (trimmed to playable frames) and can be exported as a standalone single-level `.twr` file.
- **Shareable `.twr` files** tagged with the runner's Steam persona name (or custom override).
- **Rich playback controls**: play/pause, scrubbable timeline with per-level markers, speed-scaled rewind/fast-forward, `0.25x`–`4x` presets plus fine `+/-0.1x` speed control (`0.1x`–`4x`) and `1x` reset, single-frame step, three camera modes (Original, Free Orbit Follow, Full Freecam), ESC exit confirmation, and automatic `TwilightInputOverlay` playback support when installed.
- **Native game menu integration**: single-level replay overlay on the level preview area in `LevelSelectMenu2` plus a dedicated native `ReplaysMenu` accessible from the top bar.
- **HSRTimer settings panel tab** with English (`en`) and Simplified Chinese (`zh-Hans`) localization, plus in-game console commands (`replay ...`).

## Requirements

- BepInEx 5
- [HSRTimer](https://github.com/TwilightCup/HSRTimer) >= 1.11.0 (or `0.0.0` dev build; hard dependency)
- [TwilightInputOverlay](https://github.com/TwilightCup/TwilightInputOverlay) (optional, synchronized automatically during playback)

## Building

Set `GAME_MANAGED`, `BEPINEX_CORE`, and `HSRTIMER_DLL` in a gitignored `Directory.Build.user.props` (or environment variables), build `HSRTimer` first, then run:

```bash
dotnet build src/TwilightReplay/TwilightReplay.csproj
```

See [docs/README.md](docs/README.md) for the complete specification.
