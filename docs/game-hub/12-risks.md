# 12. Risks, dependencies and validation

## Technical risks

| Risk | Impact | Mitigation |
| --- | --- | --- |
| Blocking gen2 GC (`ConcurrentGarbageCollection=false`) in a process that now holds an image-heavy UI | pauses on BT read / haptics / iso pacer threads, audible haptics glitches, input jitter | Phase 0 gate; Option B process split ([02](02-architecture.md#process-model)) |
| Duplicate input from the virtual controller | double navigation, wrong glyphs | exclusion by device identity, 2 s guard after mode switch ([04](04-navigation-and-input.md#duplicate-input)) |
| Elevated UI | UIPI blocks drag-drop, admin rights for anything the UI opens | non-elevated hub; all game and URL launches through `ShellLaunch` |
| ETW running for every game session | CPU cost, conflicts with other ETW tools (PresentMon, CapFrameX, Afterburner each use sessions) | measure; per-user setting; one named session, cleaned at start as today |
| WPF has no virtualising wrap panel | slow large libraries | custom panel with recycling in phase 5; tested with 5,000 items |
| WPF over exclusive fullscreen | quick menu and overlay cannot show | documented limitation; switch-to-hub fallback; no injection |
| Windows.Gaming.Input needs a Windows TFM | project file change | decide in phase 4; XInput-only fallback |
| Frame generation and displayed frames not measured until milestone 8 | community numbers could mix rendered and generated frames | FG state from config snapshots; FG and non-FG never merged; `displayedFps` null until measured |
| Config files written only at exit | wrong settings tied to a session | before/after snapshots; `settingsSource` flag; no backfilling |
| Semantic matcher false positives | misleading recommendations | Inferred is never phrased as an instruction; only Verified is writable |
| Emulator FPS/speed reading via window titles | breaks with emulator updates | per-emulator adapters with version ranges; null when unknown |

## External dependencies

| Dependency | Status | What's needed |
| --- | --- | --- |
| Cloudflare account, domain, Workers/D1 | not set up | owner decision; free tier hard-fails past daily limits since 2026-09-01 |
| IGDB (Twitch) credentials | not set up | read current IGDB/Twitch terms (commercial use, attribution); store secret as Worker secret |
| TheGamesDB key | not set up | apply for a key; check quota |
| LaunchBox Games Database | unknown | ask about third-party use of `Metadata.zip` |
| ScreenScraper | unknown | register a developer ID; users bring their own account |
| Libretro thumbnails | available | display cache only; publishers own the images |
| PCGamingWiki API / Cargo | in use (parse API) | Cargo field names and acceptable request rates to confirm; CC BY-NC-SA attribution for shown text |
| GPU/CPU relative performance data | none | own data model, or a licensed dataset |
| GPU device ID tables (laptop vs desktop, TGP) | none | maintain a table; sources must be redistributable |
| Packages | none added yet | decisions: SQLite (`Microsoft.Data.Sqlite`), xUnit for tests |

## Required validation (only possible on real hardware)

- `--latency` before/after each phase, in DualSense, DS4 and Xbox 360 modes.
- Haptics and audio under load: hub open on a second screen while playing.
- `--perf` vs PresentMon in DX9, DX11, DX12, Vulkan, OpenGL; windowed,
  borderless, exclusive.
- Session numbers vs `--perf` CSV on the same run.
- Hub at 720p handheld, 1080p, 1440p, 4K TV at 200%, 32:9 ultrawide.
- Navigation with DualSense over BT, Xbox pad, a generic pad, keyboard only,
  mouse only.
- Controller disconnect/reconnect during hub use and during a game.
- Config discovery read-only check: Process Monitor trace showing only
  resolved paths opened, no writes.
- Privacy: network capture with contributions off showing no `/sessions`
  traffic.

## Open questions for the owner

1. Process model (A or B) after the phase 0 numbers.
2. SQLite package or file-based store.
3. Test project packages.
4. Backend operator, domain, and contact route for deletion requests.
5. Which metadata providers to apply for (IGDB, TheGamesDB, LaunchBox,
   ScreenScraper).
6. Whether the hub ships inside the same release zips (recommended: same exe)
   and whether "start with Windows in fullscreen" is offered in setup.
