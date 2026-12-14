# 2. Architecture

## Layers

```
Presentation      UI/ (desktop, unchanged)      UI/Hub/ (fullscreen, new)
                         \                         /
Application              HubServices facade (new, async, cancellable)
                 /      |        |        |        |        \
Domain     Library  Identity  Metadata  Artwork  Hardware  ConfigDiscovery
           (Games)  (new)     (new)     (new)    (new)     (new)
                 \      |        |        |        |        /
           Performance (extend)   Community client (new)   Controllers (existing)
                         \               |                   /
Persistence         LocalStore (new)  config.json (existing)  caches
Network             HttpClients per provider, one rate limiter each
```

New folders, following the existing namespace pattern:

| Folder | Namespace | Contents |
| --- | --- | --- |
| `Core/Games/Identity/` | `ZerkSense5.Games` | `GameWork`, `GameRelease`, `Installation`, `IdentityResolver`, `ExternalIds` |
| `Core/Games/Emulation/` | `ZerkSense5.Games.Emulation` | `IEmulator`, per-emulator adapters, ROM scanner, hashers |
| `Core/Metadata/` | `ZerkSense5.Metadata` | `IMetadataProvider`, providers, `MetadataStore` |
| `Core/Artwork/` | `ZerkSense5.Artwork` | `IArtworkProvider`, `ArtworkResolver`, `ArtworkCache`, `ThumbnailMaker` |
| `Core/Hardware/` | `ZerkSense5.Hardware` | `HardwareProbe`, `HardwareProfile`, `DisplayInfo` |
| `Core/GameConfig/` | `ZerkSense5.GameConfig` | locators, parsers, `SemanticMatcher`, knowledge packs |
| `Core/Performance/Sessions/` | `ZerkSense5.Performance` | `SessionRecorder`, `SessionSummary`, `SessionStore` |
| `Core/Community/` | `ZerkSense5.Community` | API client, contribution queue, token handling |
| `Core/Storage/` | `ZerkSense5.Storage` | `LocalStore` |
| `UI/Hub/` | `ZerkSense5.UI.Hub` | fullscreen windows, views, focus engine |
| `backend/` | - | Cloudflare Worker (TypeScript), D1 migrations, knowledge pack schemas |
| `tests/ZerkSense5.Tests/` | - | xUnit project for pure logic (needs approval: new test packages) |

## Process model

The current app is one elevated process. Two options for the fullscreen UI.

### Option A: second window in the existing process

- Reuses `GameManager`, `BridgeService` and view models directly.
- Risks:
  - Blocking gen2 GCs (`ConcurrentGarbageCollection=false`) suspend the BT
    read, haptics and iso pacer threads. A grid of 300 covers, decoded
    thumbnails and animated backgrounds raises allocation rate and LOH churn.
  - The hub runs elevated. Explorer drag-drop into it is blocked by UIPI, and
    any web content or file pickers run with admin rights.
  - A crash in the hub (bad image, provider parser) takes the bridge down
    mid-game.
- Mitigation: turn concurrent GC on (`<ConcurrentGarbageCollection>true`), use
  `GCLatencyMode.SustainedLowLatency` while a game runs, decode images with
  `DecodePixelWidth` so pixel buffers stay small and mostly native. Must pass
  the gate below.

### Option B (recommended): `ZerkSense5.exe --hub`, non-elevated

- Same exe, new mode in `Program.cs`. The elevated core starts it through
  `ShellLaunch` (already proven to drop admin rights) when fullscreen is
  requested, or Windows starts it at sign-in through a per-user Run key /
  Startup shortcut, and it asks the core to start if it is not running.
- Library scan, PCGamingWiki, metadata, artwork, hardware probe, config
  discovery and the community client all run in the hub process. None needs
  admin. `GameLauncher` works unchanged (it already launches unelevated).
- The core keeps: bridge, mapper, haptics, profiles, ETW (needs admin),
  session recording, `config.json` ownership.
- IPC: one named pipe `\\.\pipe\ZerkSense5.Core`, ACL'd to the current user,
  length-prefixed JSON messages. Contracts:
  - `status` stream: controllers (model, connection, battery, charging,
    active mode, active profile key), current game, overlay state.
  - `profile.get/set` for a game key (core writes `config.json`).
  - `perf.overlay.toggle`, `perf.sessions.list`, `perf.session.get`.
  - `quickmenu.open` (core forwards the controller chord to the hub).
  - `input.pad` stream: navigation-level events from the BT DualSense
    (see [04](04-navigation-and-input.md)), rate-limited, never raw reports.
- The desktop window keeps working in-process exactly as today. When the hub
  is not running, nothing changes.
- Cost: an IPC layer and two processes to keep in step. Benefit: the latency
  path never shares a GC heap or a crash with the UI.

### Result

Option B, decided by the gate below; numbers in [baseline.md](baseline.md).

### Gate before choosing

Run `--latency` with the BT pad for 120 s in three states: app idle, desktop
library page open and scrolled, prototype hub grid of 500 covers scrolling
in-process. If p99 added latency or max jitter moves by more than 0.1 ms, or
any GC pause over 2 ms shows in `dotnet-counters` / ETW GC events, Option B is
required. Otherwise Option A is acceptable for the first phases and B stays
the target.

## Threading rules

- Input path threads: no new work, no new subscribers that allocate.
  `BridgeService.RawInput` is raised on the BT read thread; the hub's pad
  reader copies the 10 bytes it needs into a lock-free single-slot buffer and
  returns. Decoding into navigation events happens on a separate
  BelowNormal-priority thread at 120 Hz.
- All network, disk, image decode, hashing, config parsing and aggregation run
  on the thread pool through `Channel<T>` work queues with bounded capacity
  (`BoundedChannelFullMode.DropOldest` for UI-driven prefetch,
  `Wait` for user-initiated work).
- Every public async API takes a `CancellationToken`. Scrolling cancels
  artwork requests for tiles that left the realised range.
- UI updates via `Dispatcher.BeginInvoke` at `DispatcherPriority.Background`
  for artwork and metadata arrivals; they never move focus.
- Image decoding: `BitmapImage` with `DecodePixelWidth` set to the tile's
  physical pixel width, `CacheOption.OnLoad`, `Freeze()` on the worker thread.

## Local persistence

`config.json` stays the store for settings and per-game controller profiles
(user data, migration rules apply). New data does not belong there: it is
large, frequently written and not hand-edited.

New data, under `%LOCALAPPDATA%\ZerkSense5\`:

| Data | Size class | Write pattern |
| --- | --- | --- |
| Identity map (installations -> releases -> works, external IDs) | 1-10k rows | on scan |
| Metadata cache (per work: description, dates, genres, companies) | 1-50k rows | on lookup |
| Artwork index (per work and kind: provider, URL, local file, state, expiry) | 5-200k rows | on lookup |
| Playtime and launches | small | on session end |
| Collections, favourites, home layout | small | on edit |
| Performance sessions (summary, segments, histogram) | grows | on session end |
| Config snapshots (normalised settings, fingerprint) | grows | per session |
| Contribution queue and history | small | on submit |

Two ways, decision needed:

1. **SQLite through `Microsoft.Data.Sqlite`** (recommended). Native
   `e_sqlite3.dll` via `SQLitePCLRaw.bundle_e_sqlite3`. Gives indexes,
   transactions, queries for library filters and session history. Adds a
   package and a native DLL to both release zips.
2. **No package.** `sessions\<yyyy>\<id>.json` per session plus small JSON
   index files rewritten atomically (write temp, `File.Replace`). Library
   filtering stays in memory (fine below ~20k games). Simpler to ship, harder
   to query and to migrate.

Either way the store sits behind `LocalStore` interfaces so the choice can be
changed. Schema in [07](07-performance-sessions.md) and
[05](05-identity-and-artwork.md) is written as tables; option 2 maps each
table to a file.

Migration: `GameProfile.CoverUrl` and `WideUrl` stay readable; the artwork
engine treats them as user picks (highest priority). Nothing is removed from
`config.json`.

## Mode switching and startup

- New `Config` properties (safe defaults, clamped in `Validate()`):
  `HubStartWithWindows` (false), `HubDisplay` (device name, empty = primary),
  `HubOnControllerConnect` (false), `HubQuickMenuChord` (PS button short
  press), `HubLastScreen`, `HubFocusMemory`.
- Desktop -> fullscreen: a button on the desktop Library page and a tray menu
  item. Fullscreen -> desktop: quick menu item.
- Launch from the hub: hub minimises itself, `GameDetector` reports the game,
  the hub restores on `GameStopped` for that key and restores the focus path
  (screen, row, item) saved before launch.
- Display selection: the hub window is placed on the configured monitor using
  `EnumDisplayMonitors`; if it is gone, the primary.

## Offline behaviour

Every provider and the community client report `Online`, `Degraded`,
`Offline`. Screens render from local caches first and show a small status
line when data is stale. Discover shows cached catalog results and says the
catalog is offline; it never shows an empty "no games" state for a network
failure.
