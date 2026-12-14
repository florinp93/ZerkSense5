# 3. Fullscreen UI specification

All of this is **Proposed**. Built in WPF with its own resource dictionary
`UI/Hub/HubTheme.xaml`; the desktop `Theme.xaml` is not changed.

## Scaling model

- Layout is authored in a 1920x1080 reference space. A root `Viewbox` is not
  used (it scales text bitmaps and breaks hit testing on ultrawide). Instead a
  single `Hub.Scale` value is computed on size and DPI change and fed into
  token resources:
  `Scale = clamp(min(widthPx / 1920, heightPx / 1080), 0.62, 2.2)`, where
  `widthPx`, `heightPx` are physical pixels divided by the WPF DPI factor.
- Ultrawide (21:9, 32:9): `Scale` follows height; extra width goes to more
  grid columns and wider rails, never to stretched art. Hero art is anchored
  right and fades into the background on the left.
- 720p handhelds (1280x720 or 1280x800 at 7"): `Scale` ≈ 0.67, with a
  `Compact` flag (height < 820 px) that raises text minimums so body text is
  never below 16 physical px.
- 4K TV at 200% DPI: WPF logical pixels already double; `Scale` ≈ 1.0 in
  logical space.

## Tokens

| Token | Value (1080p reference) |
| --- | --- |
| `Bg` | #090C12 |
| `Surface` | #121823 |
| `Elevated` | #1C2635 |
| `Accent` (default) | #8DBAFF |
| `Text` | #F2F4F8 |
| `TextDim` | #98A4B7 |
| `Success` / `Warning` / `Error` | #6DD6AA / #EDBB71 / #E77A80 |
| Font | Segoe UI Variable (Display for 28 px and up, Text below); fallback Segoe UI |
| Margin outer | 56 |
| Gutter | 24 (tiles), 40 (sections) |
| Type: Display / H1 / H2 / Body / Caption | 52 / 40 / 28 / 21 / 17 |
| Control height min | 52 |
| Focus: scale / duration | 1.05 / 130 ms ease-out |
| Background crossfade | 250 ms |
| Corner radius | 6 (tiles), 4 (controls); no pills, no outlines on rest state |

Adaptive accent: on hero change, sample the hero thumbnail (64x36) in a worker
thread, take the most saturated cluster, convert to OKLCH, clamp lightness to
0.72-0.82 and chroma to ≤ 0.12, and check contrast ≥ 4.5:1 against `Bg` and
`Elevated`. If it fails, keep `#8DBAFF`. Accent changes cross-fade over 250 ms.

Reduced motion: when Windows "Show animations" is off (`Motion` already reads
it) or the hub setting says so, focus scale becomes 1.0 with a 2 px accent
underline, background changes cut instead of fading, and no parallax.

Contrast: all text on artwork sits on a gradient scrim (`Bg` at 0% -> 85%
alpha over the lower 55% of the hero and a left-to-right scrim behind the
text column). Text over art must meet 4.5:1 against the scrim's darkest
covered point, checked in a debug overlay mode.

## Frame

```
┌───────────────────────────────────────────────────────────────────────────┐
│ ZS5   Home  Library  Discover  Controllers  Performance  My PC     🎮 83% 21:40 │  top bar 72
│                                                                           │
│                         (screen content)                                  │
│                                                                           │
│ Ⓐ Select   Ⓑ Back   Ⓨ Details   ☰ Quick menu                    (prompts) │  bottom bar 64
└───────────────────────────────────────────────────────────────────────────┘
```

- Top bar: destinations switch with L1/R1 (LB/RB, Q/E on keyboard). Right side:
  connected controllers with battery glyphs, Wi-Fi/offline marker, clock.
- Bottom prompts are contextual: the focused element publishes its actions;
  the bar renders up to five with the active glyph set.

## Screens

### Home

```
┌─────────────────────────────────────────────────────────────┐
│  [hero background, full bleed, 62% of height]                │
│  LOGO (max 560x200, aligned left)                            │
│  2023 · Action RPG · Steam                                   │
│  Last played yesterday · 41 h                                │
│  [ ▶ Play ] [ Details ] [ Performance: 92 fps last run ]     │
│  DualSense: haptics, adaptive triggers                       │
├─────────────────────────────────────────────────────────────┤
│ Continue playing   ▢ ▢ ▢ ▢ ▢ ▢ ▢                            │  rail, landscape tiles
│ Favorites          ▯ ▯ ▯ ▯ ▯ ▯ ▯ ▯                          │  rail, portrait tiles
└─────────────────────────────────────────────────────────────┘
```

- The hero follows focus: moving along a rail changes the hero after a 180 ms
  dwell (so fast scrolling does not churn backgrounds).
- Rails: built from `RailDefinition(id, title, query, tileKind, visible,
  order)` stored in `HubHomeLayout`. Built-in queries: recent, continue
  (played in last 14 days, not finished-flagged), favorites, recently
  installed, recommended for hardware (needs prediction data, hidden when
  empty), native DualSense (PCGW `SupportsDualSense`), advanced haptics
  (PCGW haptics = Yes), reaches target FPS (local sessions or prediction with
  confidence ≥ medium), emulated, each user collection.
- A rail with no items is hidden, never shown empty. "Edit home" (quick menu or
  Menu button on a rail title) reorders and hides rails.
- No auto-rotation.

### Library

- Default: portrait grid, columns = `floor((usableWidth + gutter) / (220 *
  Scale + gutter))`, about 6-7 at 1080p.
- Views: portrait grid, landscape grid, compact list, by platform (grouped
  rails). Toggled with View (Square/X).
- Tile: art; title under art only when focused or when art is a generated
  fallback; one corner glyph slot for a single state in priority order: not
  installed, favourite, controller warning. Platform and performance appear in
  the focused tile's info strip under the grid, not on every tile.
- Store badge: every library tile (portrait and landscape) has the store icon
  in its top-right corner on an `HScrim` circle (`StoreBadge` in
  `HubTemplates.xaml`), right of the not-installed glyph. The list view shows
  it before "Starts with", the game page before year and genre, and the
  by-platform view before each store rail title. Store items that are not
  owned have none.
- Filter panel (Y/Triangle): side sheet with sections Platform, Store, Genre,
  Installed, Controller, Emulator, Expected performance, Collection; Sort:
  name, recently played, playtime, release date, recently added.
- Search: Start typing on a keyboard focuses the search box; controller opens
  the on-screen keyboard. Results filter live with a 120 ms debounce.
- Alphabet jump: right stick click or a letter rail on the right edge in the
  name sort; keyboard letters jump directly.
- Virtualisation: `VirtualizingWrapPanel` (custom; WPF has none built in)
  with item container recycling, realising visible rows + 2 rows above and
  below. Artwork requests cancelled on recycle.

### Discover

- Search box at top, facet chips under it (platform, genre, year).
- Results grid like the library, with an installed marker and a performance
  line only when a prediction exists: "Expected 70-85 fps at 1440p High"
  or "No reliable prediction yet".
- Collections listed in document 10 (not public);
  each is a server query with a minimum-confidence filter. A collection with
  too few qualifying games is not shown.
- Offline: cached results only, with "Catalog offline" in the header.

### Game details

Tabs on a horizontal strip under the hero (R1/L1 inside this screen moves
tabs; top-level navigation stays on the top bar through B then L1/R1):
Overview, Performance, Recommended settings, Controller, Information, Media,
Launch options. Emulated games replace Launch options with Emulation
(emulator, core, renderer, internal resolution, patches, compatibility).

Primary action: Play (installed), otherwise Stores / Add to wishlist /
Performance. Store links open in the default browser through `ShellLaunch`.

### Controllers

Reuses the desktop feature list (mode, triggers, haptics, lightbar, gyro,
touchpad, buttons, audio) as large rows, driving the same view model logic.
Adds connection type, firmware (feature report 0x20 version, where already
read), an input test (live stick/trigger/button view using `ControllerView`),
and per-game profile selection. Xbox and other pads show battery and input test
only, with a line that advanced features are DualSense-only.

### Performance

Three tabs: My sessions (list + session detail with frame time chart and
comparison picker), Community (search, filters for GPU, resolution, preset,
upscaler, FG), Overlay (the existing overlay settings, same `PerfMetric` IDs).

### My PC

Hardware cards (CPU, GPU, memory, board, OS, storage, displays, controllers),
live strip (CPU %, GPU %, VRAM, RAM, temperatures where available), "Used for
matching" panel listing exactly the fields sent with predictions, target
resolution and FPS pickers, Export report, and Contribution settings
([09](09-privacy.md)).

### Quick menu

Right-side sheet, 480 px wide, over whatever is showing. Opened by PS/Guide
short press (configurable chord), Ctrl+Alt+Z replacement hotkey, or the
Menu key. Sections: Current game (name, time played, Close game), Controller
(battery, mode, overlay toggle), Audio (volume slider, output device list via
`IMMDeviceEnumerator` / `IPolicyConfig`), Display (resolution, refresh, HDR
toggle via `DisplayConfig` APIs, read-only in the first version),
Notifications, Settings, Return to desktop mode, Power (Sleep, Restart, Shut
down, each with a confirm step).

During gameplay the menu is a topmost `WS_EX_NOACTIVATE` window first (like
the performance overlay) so the game keeps focus; it takes focus only when the
user moves into it, and gives focus back to the game window on close. Over
exclusive fullscreen it cannot be drawn: the controller chord then shows a
toast that the menu is unavailable while the game is in exclusive fullscreen,
and the long-press variant switches to the hub (Alt+Tab-equivalent via
`SetForegroundWindow` after `AllowSetForegroundWindow`). No injection.

## Reusable components

| Component | Purpose |
| --- | --- |
| `HubFrame` | top bar, content host, prompt bar, toast layer |
| `FocusScopeHost` | owns spatial navigation for a region, remembers last focus |
| `ArtTile` (portrait, landscape, square, icon) | art with fallback, focus scale, single state glyph |
| `Rail` | horizontal virtualised list with title and "see all" |
| `HeroPresenter` | background crossfade, logo or styled title, scrim |
| `PromptBar` / `Glyph` | contextual prompts with glyph set switching |
| `SideSheet` | filters, quick menu, pickers |
| `OptionRow`, `SliderRow`, `ToggleRow`, `ChoiceRow` | settings rows sized for 52+ px targets |
| `OnScreenKeyboard` | controller text entry |
| `StatBlock`, `RangeBar`, `FrameTimeChart` | performance figures, prediction ranges, charts |
| `ConfidenceTag` | Verified / Inferred / Uncertain / Unknown / Measured / Predicted labels |
| `EmptyState` | explicit "no reliable data" / "offline" states |

## Artwork fallbacks

- No hero: blurred cover (radius 60 on a 320 px thumbnail, scaled), darkened to
  35% luminance, plus a 2-stop gradient from `Bg`.
- No logo: title in Display weight 600, letter spacing -0.5, max two lines.
- No portrait cover: the box art at its own aspect ratio centred in the tile
  on `Surface` with a blurred copy behind it; never stretched or cropped beyond
  6%.
- Nothing at all: `Surface` tile with the title and platform glyph.
