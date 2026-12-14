# 1. Repository assessment

About 19,600 lines of C# 12 / XAML, .NET 8 WPF, x64, elevated (admin
manifest), single instance. One package (Concentus). No tests project; checks
are CLI modes (`--selftest`, `--demo --snapshots`, `--perf`, `--latency`,
`--games`).

## What exists and how it is built

### Controller core (Implemented, keep as is)

- `BridgeService` owns the Bluetooth DualSense, the USB/IP virtual device
  (DualSense, DualShock 4, Xbox 360 modes), mode switching, battery state, and
  ownership of triggers, lightbar and haptics. It raises `Changed` and
  `RawInput(byte[], int)` on background threads.
- `InputMapper` sits on the input path (BT read thread -> mapper -> USB/IP).
  About 0.04 ms added. `BindingAction` already has `TogglePerfOverlay`, which
  is the pattern for a `ToggleQuickMenu` action.
- Threads that matter for latency: `BT read` (AboveNormal), `BT write`
  (Highest), `Haptics mixer`, `Audio sender`, `Loopback capture`
  (AboveNormal), `Iso pacer` (Highest). All are managed threads.
- `ZerkSense5.csproj` sets `ConcurrentGarbageCollection=false` and
  `ServerGarbageCollection=false` since the first commit. Every gen2 GC is a
  blocking collection that suspends these threads. Today the heap is small, so
  this is harmless. An artwork-heavy UI in the same process changes that (see
  [02](02-architecture.md#process-model)).

### Game library and launch (Implemented, extend)

- `GameLibrary.Scan` reads Steam (`appmanifest_*.acf`, `libraryfolders.vdf`),
  Epic (`.item` manifests), GOG (registry), Ubisoft (registry), Xbox
  (`XboxGames\*\Content\MicrosoftGame.config`), EA/Battle.net/Riot/Rockstar/
  Bethesda via uninstall keys, `X:\Games` folders and manual .exe entries.
  Output: `LibraryGame(Key, Name, Source, SteamAppId, InstallDir, Exe,
  Aliases)`. Dedupe is by Steam app ID or key.
- Keys are the de facto identity: `steam:<id>`, `epic:<AppName>`,
  `gog:<id>`, `ubisoft:<id>`, `xbox:<folder>`, `dir:<folder>`,
  `exe:<filename>`. `exe:` keys collide for two games with the same exe name
  (`game.exe`, `launcher.exe`). `dir:` keys collide across drives.
- `GameNames` cleans release-style folder names, reads `goggame-*.info`,
  `steam_appid.txt`, `steam_emu.ini`, and the uninstall display name.
- `GameDetector` polls every 2 s: foreground window -> library match,
  Steam `RunningAppID`, library processes, or a fullscreen 3D app
  (graphics DLL check). Rescans the library every 5 minutes.
- `GameManager` creates `GameSession`, applies the `GameProfile`, looks up
  PCGamingWiki and picks the controller mode (`Verdict`).
- `GameLauncher` starts launcher URIs (`steam://rungameid`, Epic, `uplay://`,
  `shell:AppsFolder\<AUMID>`) or the exe, always through `ShellLaunch`
  (Explorer's `ShellExecute`) so games never inherit admin rights. No launch
  arguments, no emulator support.
- `GameProfile` (in `config.json` under `games`) holds per-game controller
  settings, `CoverUrl`, `WideUrl`, `LastPlayed`, `ExePath`, `PcgwPage`. There
  is no playtime, favourite, collection or install-state field.

### PCGamingWiki (Implemented, extend)

- `PcgwClient` resolves a page via Steam app ID redirect (`api/appid.php`),
  OpenSearch and full-text search with a token-similarity threshold of 0.75,
  then `action=parse&prop=wikitext`. It parses only the `{{Input}}` template
  (controller fields) and the cover. Cache: `pcgw-cache.json`, 30 days,
  versioned (`CurrentVersion = 2`).
- Not parsed today: `{{Infobox game}}` (developer, publisher, engine, release
  dates), `{{Game data/config}}` (configuration file locations, the key input
  for configuration discovery), `{{Video}}` (upscalers, ray tracing, HDR, frame
  rate cap), `{{API}}` (DirectX/Vulkan versions), `{{System requirements}}`.
  Adding these is a version bump of `PcgwInfo` plus parsers; the fetch is the
  same request.
- PCGamingWiki also has a Cargo query API (`Special:CargoExport`,
  `action=cargoquery`) with tables such as `Infobox_game`, `Video`, `API`.
  That allows lookups by Steam/GOG ID and structured fields without wikitext
  parsing. **Assumption:** available and stable for this use; verify field
  names and rate expectations before relying on it.

### Artwork (Implemented, replace the core, keep the UI hooks)

- `UI/GameArt` loads icons from exes, Steam CDN capsules
  (`capsule_616x353`, `header.jpg`, `library_600x900`), the local Steam
  `appcache\librarycache`, PCGamingWiki covers and arbitrary URLs, with an
  in-memory `Task` cache and a disk cache under `%LOCALAPPDATA%\ZerkSense5\art`.
- `SteamGridDbClient` needs the user's own key (`Config.SteamGridDbKey`),
  searches grids and caches choices in `steamgriddb-cache.json`.
- `MainViewModel.Covers` handles manual picks (file copy into `art\`).
- Missing: logos, heroes, screenshots beyond Steam, provider priority,
  negative caching with expiry, thumbnails sized for the target tile, retro
  box art aspect handling.

### Performance (Implemented, extend)

- Own ETW consumer (`EtwSession`, `EventLayout`, `FrameTracker`) following
  PresentMon's rules, `FrameStats` (average, median, 1% and 0.1% lows as FPS at
  the 99th / 99.9th percentile frame time), `GraphicsApi` detection including
  translation layers.
- `PerfMonitor` runs only while the overlay is visible, keeps a 16,384-entry
  ring per target process, builds 1 s snapshots. CPU % from
  `GetSystemTimes`, RAM from `GlobalMemoryStatusEx`.
- `docs/performance-overlay-plan.md` already plans captures (milestone 7),
  sensors (PDH GPU engines, VRAM, D3DKMT, NVML/ADLX/IGCL), displayed-frame
  metrics (milestone 8) and sharing (milestone 9). This design continues that
  plan; it does not replace it.
- Missing for this brief: GPU utilisation and VRAM (planned milestone 3),
  session recording, recording without the overlay visible, loading/menu
  exclusion, rendered vs displayed frames, hardware snapshot.

### UI (Implemented, keep; fullscreen is new)

- `MainWindow.xaml` is a fixed 1200x720 window, three pages (Library,
  Controller, Settings), mouse and keyboard only. `MainViewModel` is one class
  in partials. `Theme.xaml` holds every colour and style. `Motion.cs` respects
  the Windows animation setting.
- The 0.9.0 changelog describes controller navigation of the desktop window;
  `AGENTS.md` now says it is mouse and keyboard only and that controller
  navigation belongs to the planned full-screen mode. The fullscreen mode is
  that plan.
- Overlays: `OverlayWindow` (game start card), `PerfOverlayWindow`
  (click-through, `WS_EX_NOACTIVATE`), `ToastWindow`, `TrayIcon`, hotkeys
  Ctrl+Alt+Z / Ctrl+Alt+F.
- `WindowFocus` + `App.WatchLaunched` already minimise on launch and restore
  after the game exits: the basis for "restore launcher and focus".

### Input outside the DualSense (Missing)

- The app reads only the Bluetooth DualSense. Xbox and other pads are never
  read. `LatencyTest` has an `XInputGetState` P/Invoke, nothing more.
- Duplicate input: in Xbox 360 mode the virtual pad appears as an XInput slot;
  in DualSense/DS4 mode it is a HID device that games and SDL see. A
  fullscreen UI reading "all controllers" would read the virtual pad and the
  BT pad twice. See [04](04-navigation-and-input.md#duplicate-input).

## Reuse / extend / missing summary

| Area | Reuse as is | Extend | Missing |
| --- | --- | --- | --- |
| Controller bridge, mapper, haptics, triggers, lightbar, gyro | all | `BindingAction.ToggleQuickMenu`, a read-only status snapshot for the hub | - |
| Library scan | store scanners | stable keys for `exe:`/`dir:`, playtime, install state, favourites, collections | emulator/ROM scanners, uninstalled-owned games |
| Detection | `GameDetector` | session start/stop events carrying PID for recording | emulator process mapping (emulator exe + loaded ROM) |
| Launch | `GameLauncher`, `ShellLaunch` | launch arguments, emulator command lines | - |
| PCGamingWiki | client, cache, matching | Infobox, config locations, Video, API, sysreqs | - |
| Identity | keys + `GameRef` | - | canonical work/release/installation model |
| Artwork | `GameArt` disk cache, manual picks | - | provider engine, logos, heroes, thumbnails, negative cache |
| Metadata for not-installed games | - | - | search catalog (needs backend for IGDB) |
| Performance | ETW tracker, `FrameStats`, `GraphicsApi` | recording independent of overlay, GPU/VRAM sensors | session store, segments, hardware snapshot |
| Config discovery | - | - | everything |
| Hardware info | - | - | CPU/GPU/RAM/board/displays/storage detection |
| Backend | - | - | everything |
| Fullscreen UI | `Theme.xaml` tokens pattern, `Motion` | - | everything |
| Tests | CLI self-tests | - | a unit test project for pure logic |

## Constraints this design keeps

From `AGENTS.md`: latency path untouched; games stay in charge; profiles
inherit (nullable per-game values through `Config.Now`); `config.json` is user
data (no renames without migration); downloads verified; no new packages or
background services without being asked; no comments in code; plain log text;
`ShellLaunch` for every game start.
