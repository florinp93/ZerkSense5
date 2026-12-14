# 5. Game identity, metadata and artwork

## Identity model (Proposed)

Three levels, so that "the game", "a version of the game on a platform" and
"this copy on this PC" never get confused.

| Entity | Meaning | Key |
| --- | --- | --- |
| `GameWork` | The game as a creative work: "Persona 4" | `zs:w:<ulid>` locally; server ID when known |
| `GameRelease` | A specific release: PS2 original, PC port (Golden), remaster. Performance is grouped at this level | `zs:r:<ulid>`; links to one work |
| `Installation` | A launchable copy on this PC: a Steam install, an exe, a ROM file + emulator | the existing library key (`steam:123`, `epic:...`) plus a stable suffix where keys collide |

```
GameWork 1 ── * GameRelease 1 ── * Installation
                    │
                    └── * ExternalId (provider, id, confidence, source)
```

`ExternalId.provider` values: `steam`, `gog`, `epic`, `xbox` (package family
name), `ubisoft`, `pcgw` (page title), `igdb`, `tgdb`, `launchbox`,
`screenscraper`, `steamgriddb`, `serial` (e.g. `SLUS-21782`), `crc32`, `md5`,
`sha1` (ROM), `exe` (product name + file version + SHA-256 of the first 1 MB
for manual exes), `port` (project slug for recompilations and native ports).

Ports and recompilations (for example a recompiled Xbox 360 game) are a
`GameRelease` with `platform = pc`, `kind = port`, linked to the same work as
the console release. They never share performance data with the console
release or an official PC port.

### Resolver

`IdentityResolver.Resolve(Installation) -> (ReleaseId, confidence, evidence)`
in this order; the first strong signal wins:

1. Store ID present (Steam app ID, GOG ID, Epic AppName, Xbox package):
   confidence 1.0.
2. ROM hash in a hash database (No-Intro/Redump DATs via ScreenScraper or
   libretro databases) or disc serial: 1.0.
3. PCGamingWiki page via Steam ID or confirmed user match (existing
   `PcgwPage`): 0.95.
4. Exe version resources (`ProductName`, `CompanyName`) + normalised title
   match against provider search: 0.6-0.9 depending on similarity (existing
   `PcgwClient.Similarity` and `GameNames.Clean` reused).
5. Folder name only: ≤ 0.6.

Below 0.85, or when the top two candidates are within 0.1 of each other, the
match is marked **Ambiguous**: the game page shows "Is this X?" with the
candidates and a search; nothing that needs identity (community data,
config knowledge) is used until confirmed. User confirmations are stored with
`source = user` and never overwritten by automatic matching.

Key collisions in today's keys: `exe:<filename>` and `dir:<folder>` get a
short hash of the full path appended for new entries (`exe:game.exe#a1b2c3`).
Existing profiles keep their old keys; a one-time migration maps old key ->
installation by `ExePath`. No `config.json` property is renamed.

## Metadata (Implemented in part)

Built in `Core/Games/Metadata.cs` and `Core/Games/Pcgw.cs`:

- `IMetadataProvider.GetAsync(id)` only; search comes with Discover. Providers: Steam (`appdetails`) and GOG (`api.gog.com/v2/games`), each cached per provider ID in the `metadata` table for 30 days (7 days when the store has no entry).
- PCGamingWiki stays in `pcgw-cache.json`, now version 3 with the infobox, `Video`, `API`, Windows `System requirements` and Windows `Game data/config` paths (kept as written on the wiki, `{{P|...}}` tokens unresolved until config discovery).
- Merge: title, developers, publishers, genres and description from Steam, then GOG, then PCGW; engine and release year from PCGW first, since Steam's date is the store listing date (GTA San Andreas shows 2008 there).
- The Steam and GOG IDs come from the store key, or from the PCGW page when the game has none.


`IMetadataProvider`:

```
Task<IReadOnlyList<CatalogHit>> SearchAsync(CatalogQuery q, CancellationToken ct)
Task<GameMetadata?> GetAsync(ExternalId id, CancellationToken ct)
ProviderCaps Caps { get; }  // search, byId, platforms covered, fields
```

`GameMetadata`: title, alternative titles, description, release dates per
platform, developers, publishers, genres, franchise, platforms, age ratings,
store links, system requirements (PC), PCGW technical fields (engine, APIs,
upscalers, ray tracing, HDR, config locations).

Merge rules: per field, highest-priority provider with a value wins; user
corrections beat everything; descriptions keep their provider for attribution.

## Providers

**Status of terms: External, must be read and accepted by the project owner
before integration.** Notes below are what is known; nothing here is legal
advice, and some points could not be confirmed.

| Provider | Gives | Access | Where it runs | Notes |
| --- | --- | --- | --- | --- |
| Local stores | Steam `librarycache` (covers, heroes, logos for owned games), Epic/GOG/Xbox local images | files on disk | client | best first source, no network |
| Steam CDN / Store API | capsule, header, library_600x900, library_hero, logo, screenshots, descriptions | public URLs, unauthenticated store API | client | already used; store API is rate-limited, Steam only |
| PCGamingWiki | technical data, config locations, cover | MediaWiki / Cargo API, no key | client | already used; CC BY-NC-SA content: show with attribution and link, do not republish in the backend |
| IGDB | search across all platforms, metadata, covers, artworks, screenshots, logos | Twitch client ID + secret (client-credentials token) | **Worker only** | secret cannot ship in the exe; commercial-use and attribution terms unclear in public sources; check the current IGDB / Twitch developer agreement |
| TheGamesDB | metadata, box art, fanart, clear logos for console games | API key with request quota | Worker | key per application |
| LaunchBox Games Database | metadata and many artwork types, especially emulated platforms | bulk `Metadata.zip` used by LaunchBox | Worker (periodic import) | redistribution and third-party use terms unknown; ask the LaunchBox team first |
| ScreenScraper | ROM hash lookup, box art (2D/3D), wheels/logos, screenshots for retro | developer ID + per-user account, thread/quota per user | client, user's own account | optional; user enters their ScreenScraper login |
| Libretro thumbnails | boxart, titles, snaps named by No-Intro title | GitHub / thumbnails.libretro.com | client | images are publishers' copyrighted art; use as display cache only |
| SteamGridDB | grids, heroes, logos, icons for anything | user's API key | client | stays optional (existing feature) |
| GOG | product API images and descriptions | public product API | client | for owned GOG games |

Baseline without any user key: local stores, Steam, PCGamingWiki, GOG,
libretro thumbnails, plus the Worker-proxied catalog (IGDB / TheGamesDB) when
the backend exists. SteamGridDB and ScreenScraper become enhancements.

Discover search needs a server-side catalog: the Worker queries IGDB with its
own credentials, caches responses in the Cache API (and the subset of IDs and
titles needed for search in D1), and returns `CatalogHit` records with image
URLs that point at the provider's CDN. Our backend never stores or serves
image bytes.

## Artwork engine (Implemented in part)

Built in `Core/Games/Artwork.cs`; differences from the proposal below:

- Chains as built (first hit wins, user pick always checked first):
  Cover: Steam local cache (`library_600x900`, `library_capsule`) -> Steam CDN -> Steam store assets API (new hashed paths) -> Epic `catcache.bin` `DieselGameBoxTall` -> GOG `boxArtImage` -> SteamGridDB* -> PCGW cover.
  Wide: Steam capsule/header -> Epic `DieselGameBox` -> GOG Galaxy background -> Xbox `SplashScreenImage` -> SteamGridDB*.
  Hero and Logo: Steam -> Epic -> GOG (-> Xbox splash for Hero).
- Index: `art_files(url, file, bytes, state, pinned, fetched_at, retry_at, used_at)` per download and `artwork(subject, kind, provider, url, expires_at)` per resolved choice; subject is the release ID, or `key:<installation>` before identity has one. Resolved choices are re-checked after 30 days; adding a SteamGridDB key clears SteamGridDB and PCGW choices. Width and height are not stored.
- Thumbnails live in `art	humbs` and are made in the UI layer, at the tile width times the display scale rounded up to 60 px.
- Chains are fixed in code, not yet reorderable in settings. BoxArt, Screenshot and Icon kinds still use their old paths.


```
ArtworkRequest(ReleaseId, ArtKind, targetPx, priority)
    -> ArtworkResolver (provider chain per kind, configurable order)
    -> ArtworkCache (disk + memory)
    -> ThumbnailMaker (sized for target, aspect kept)
    -> ImageSource (frozen) to UI
```

`ArtKind`: `Cover` (portrait 2:3), `BoxArt` (original aspect), `Wide` (16:9
or 460:215), `Hero` (cinematic background, ~96:31 or 16:9), `Logo`
(transparent PNG), `Screenshot`, `Icon`.

Default chains (user-reorderable per kind in settings):

| Kind | Chain |
| --- | --- |
| Cover | user pick -> local store cache -> Steam `library_600x900` -> SteamGridDB* -> IGDB cover -> GOG -> PCGW cover -> generated |
| BoxArt (emulated) | user pick -> ScreenScraper* -> libretro boxart -> TheGamesDB -> IGDB cover |
| Wide | user pick -> Steam capsule/header -> SteamGridDB* -> IGDB artwork crop -> generated from hero/cover |
| Hero | user pick -> Steam `library_hero` -> SteamGridDB* hero -> IGDB artwork -> best screenshot -> blurred cover |
| Logo | user pick -> Steam `logo.png` -> SteamGridDB* logo -> TheGamesDB clearlogo -> ScreenScraper wheel* -> styled title |
| Screenshot | Steam -> IGDB -> ScreenScraper* -> libretro snaps |

`*` only when configured.

Cache:

- Files: `%LOCALAPPDATA%\ZerkSense5\art\<kind>\<sha1(url)>.<ext>`, original
  plus thumbnails at 1x/2x of the tile width (`_w440`, `_w880`), written via
  temp file + rename. The current `art\` folder and user picks stay where
  they are.
- Index rows: `(release_id, kind, provider, url, file, width, height, state,
  fetched_at, expires_at)`; `state` ∈ `ok`, `missing` (negative cache, retry
  after 7 days, 1 day if the provider was offline), `failed` (retry with
  backoff), `user`.
- Dedup: one in-flight `Task` per URL (existing `GameArt.Cache` pattern) and
  per `(release, kind)` resolution.
- Concurrency: max 6 concurrent downloads total, max 2 per host, per-provider
  token bucket (SteamGridDB 4/s, existing 250 ms spacing kept).
- Size cap: 2 GB default, LRU eviction by last access, user picks never
  evicted.
- Offline: anything in cache is used; requests fail fast once a provider is
  marked offline (one failed probe per 60 s).

Retro aspect: `BoxArt` keeps its aspect; the tile shows it letterboxed per
[03](03-fullscreen-ui.md#artwork-fallbacks). A cover is only cropped when the
source aspect is within 6% of the tile.

## Data contracts (client side)

```csharp
sealed record ExternalId(string Provider, string Value, double Confidence, string Source);
sealed record GameRelease(string Id, string WorkId, string Title, string Platform, ReleaseKind Kind, int? Year, IReadOnlyList<ExternalId> Ids);
sealed record Installation(string Key, string ReleaseId, string Source, string InstallDir, string? Exe, LaunchSpec Launch, bool Confirmed);
sealed record LaunchSpec(LaunchKind Kind, string Target, string? Arguments, string? WorkingDir, string? EmulatorId);
sealed record ArtworkRef(string ReleaseId, ArtKind Kind, string Provider, string Url, int Width, int Height, ArtState State);
```
