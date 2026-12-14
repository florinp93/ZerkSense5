# Game Hub: design set

Status: proposal. No production code has been written for any of this. Each
document separates what exists today (**Implemented**), what is proposed
(**Proposed**), what is assumed without verification (**Assumption**) and what
depends on someone else (**External**).

Written against `main` at `7a8e56f` (Release 0.11.0-alpha.1), with the local
uncommitted change to `UI/PerfOverlayWindow.cs` left untouched.

| # | Document | Covers (brief section) |
| --- | --- | --- |
| 1 | [01-assessment.md](01-assessment.md) | Repository assessment: reuse, extend, missing |
| 2 | [02-architecture.md](02-architecture.md) | Architecture, process model, threading, persistence |
| 3 | [03-fullscreen-ui.md](03-fullscreen-ui.md) | Design system, screens, components |
| 4 | [04-navigation-and-input.md](04-navigation-and-input.md) | Focus engine, controller input, glyphs, text entry |
| 5 | [05-identity-and-artwork.md](05-identity-and-artwork.md) | Canonical identity, metadata and artwork providers |
| 6 | [06-config-discovery.md](06-config-discovery.md) | Configuration discovery and semantic interpretation |
| 7 | [07-performance-sessions.md](07-performance-sessions.md) | Local session data model |
| 8 | [08-community-backend.md](08-community-backend.md) | Cloudflare Worker + D1 API and schema |
| 9 | [09-privacy.md](09-privacy.md) | Contribution and privacy model |
| 10 | Not public | Hardware matching, predictions, settings recommendations |
| 11 | [11-roadmap.md](11-roadmap.md) | Phased plan with scope and acceptance criteria |
| 12 | [12-risks.md](12-risks.md) | Risks, open dependencies, required validation |
| 13 | Not public | Store prices from GG.deals: API, terms, Worker cache, Store tab |
| 14 | [14-gog-account.md](14-gog-account.md) | GOG account: sign-in, owned library, installs without GOG Galaxy |

## Decisions needed before Phase 1

These conflict with current project rules or carry large consequences, so they
are not made silently here. Each is argued in the linked document.

1. **Where the fullscreen UI runs** ([02](02-architecture.md#process-model)).
   Decided by the phase 0 gate ([baseline.md](baseline.md)): a second,
   non-elevated process of the same exe (`ZerkSense5.exe --hub`) talking to
   the elevated core over a named pipe. In-process, WPF's bitmap handling
   forced a GC about every 0.8 s, with pauses of 3.7 ms (blocking GC) and
   5.1 ms (concurrent GC). The `--latency --load` run on real hardware is still
   to do.
2. **Local database:** decided, SQLite through `Microsoft.Data.Sqlite` (`Core/Storage/LocalStore.cs`, `%LOCALAPPDATA%/ZerkSense5/zerksense5.db`).

3. **Backend ownership** ([08](08-community-backend.md)). A Cloudflare account,
   a domain and an operator for abuse handling and deletion requests. The free
   tier now hard-fails queries past its daily limits.
4. **Metadata provider credentials** ([05](05-identity-and-artwork.md)). IGDB
   and TheGamesDB need keys that must live in the Worker, not the exe; their
   terms need to be read and accepted by the project owner.
5. **License position on artwork.** Cached third-party artwork is shown, never
   redistributed through our backend. The Worker returns URLs and IDs, not
   images.
6. **Scope of "Close game", "Sleep", "Restart", "Shutdown"** in the quick menu
   (confirmation always; close game = `WM_CLOSE` then optional terminate after
   confirmation).

## Design preview

`ZerkSense5.exe --hub --demo` (or `dotnet bin\HubPreview\ZerkSense5.dll --hub --demo`) runs
the fullscreen interface in `UI/Hub/` with sample content. What is real and
what is sample:

| Part | State |
| --- | --- |
| Layout, focus engine, keyboard, mouse | Working (checked with keyboard-driven snapshots) |
| Xbox pads (XInput), DualSense (read from the virtual wired controller) | Written, not yet tried with a real controller |
| Controllers screen and Settings sections from the desktop app | Bound to the real `MainViewModel` on the demo bridge; every desktop option is present |
| Performance overlay settings and live preview | Real (`MainViewModel` section 7) |
| Library, Discover, sessions, community results, recommendations, hardware cards | Sample data in `HubMock.cs`; art from the local Steam cache and Steam's CDN |
| Play, art picker, store links, power actions, contributions | Show what would happen; nothing is performed |
| Runs in its own process | Yes for `--hub` (phase 4): separate non-admin process over a named pipe, with the real library, art, settings and controller status. `--hub --demo` keeps the in-process sample preview. |
