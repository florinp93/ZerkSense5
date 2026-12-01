# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.11.0-alpha.2] - 2026-12-01

### Added
- Performance overlay: GPU usage (the busiest part of the graphics card, as Task Manager shows it) and video memory in use out of the card's total. Both work with any GPU.

### Fixed
- The performance overlay no longer re-asserts itself on top of the game every second and redraws 4 times a second instead of 10, which could cause small stutters and upset G-Sync or FreeSync in borderless games.

## [0.11.0-alpha.1] - 2026-12-01

### Added
- Performance overlay: frame rate over the game, with frame time, 1% and 0.1% lows, a frame time graph, graphics API, CPU usage and memory to switch on as wanted. The graphics API names the exact version: DirectX 8, 9, 10, 11 or 12, Vulkan, OpenGL or DirectDraw, and shows translation layers such as DXVK as "DX11 on VK". It shows when a game starts if turned on, and Ctrl+Alt+F or a controller binding shows or hides it any time. It reads Windows' own frame events, so nothing is loaded into the game.
- Settings, Performance overlay: Minimal, Standard and Detailed sets, a switch for each reading, position, panel or bar layout, size and background. A preview shows the overlay on a screenshot of a game from your library, in your screen's proportions and at actual size, and updates as settings change, with live numbers while the overlay runs.
- `--perf` diagnostic: measures a game's frame rate, frame times and 1% and 0.1% lows from Windows' own frame events, and saves the frame times as a CSV. Without a game name it lists every app presenting frames.
- Library: the Games page is now Library, the first page the app opens on. Play starts a game from its page, or from the play button on its cover when you hover over it. Steam, Epic, Ubisoft Connect and Xbox games start through their launcher; other games start from their .exe. Games start as your normal Windows user, not with Zerk Sense 5's administrator rights.
- Zerk Sense 5 minimizes when it starts a game, and comes back to the front when that game closes. Games started elsewhere don't affect the window.
- 16:9 art: the library can show wide art instead of covers. Steam games use Steam's wide art; others get it from SteamGridDB.
- Change art on a game's page sets its cover or 16:9 art from an image on this PC or from a SteamGridDB search. Picked images are copied into the app's data, so the original can be moved or deleted.
- Library tile size: a slider next to the search box, or Ctrl + mouse wheel, makes covers and art bigger or smaller.
- Right-click a game in the library to play it, open its page, change its cover or 16:9 art, open its install folder, or remove it from the library.

### Changed
- Uninstalled games leave the library. Games you've played stay listed only while they're installed or their .exe still exists; their settings are kept in case they come back. The library is also checked again when you switch back to the app.
- Not a game is now Remove from library in the right-click menu. Removed games can be shown again from Settings, Game library.

## [0.10.0-alpha.1] - 2026-11-29

### Added
- Button remapping: a binding can press another controller button instead, and the game only sees the new one. R2 and L2 keep their analog pull when mapped to each other, and buttons can be mapped to the D-pad. Quick adds swap Circle and Square or Cross and Circle.
- Touchpad zones and gestures as inputs for bindings: left, centre and right click, left, centre and right touch, two-finger tap and two-finger click. A bound zone click is hidden from the game; clicks in other zones still reach it.
- Per-game bindings: a game's Buttons setting is Default, Own or None. Own starts as a copy of the Default bindings and only applies while that game runs.
- Per-game haptics tuning: a game can have its own rumble style and strength and its own audio haptics intensity, bass cut-off, noise gate and smoothness.
- Cover art from SteamGridDB for games without a Steam cover, using your own free API key from Settings, Game library. Change cover on a game's page searches SteamGridDB and lets you pick a cover; Use automatic goes back.


### Added
- DualShock 4 mode: games see a DualShock 4, so games that support PlayStation 4 controllers but not the DualSense show PlayStation button prompts without a mod. The game's rumble plays on the DualSense as HD haptics or classic rumble, the light bar colour it sets shows on the lightbar, and its gyro and touchpad work. Auto picks it for games PCGamingWiki lists with PlayStation but not DualSense support, which used Xbox 360 mode before.
- Gyro aiming: turn and tilt the controller to aim, as mouse movement or added to the right stick. It can aim always, while a button is held, until a button pauses it, or on a toggle. It uses the controller's own calibration and corrects drift while the controller lies still. Mode and sensitivity can be set per game. Games that PCGamingWiki lists with their own gyro support keep the gyro to themselves: they run in DualSense mode and Zerk Sense 5's gyro aiming stays off, unless the game's profile says otherwise.

### Changed
- New interface. Three pages: Controller, Games and Settings. The Controller page shows the DualSense, its battery and charging, and the profile in use as one list: game sees, triggers, haptics, lightbar, gyro, touchpad, buttons, and speaker and microphone. Each opens on its own screen. A game's profile uses the same list, marks what it changes from Default, and has Use Default to undo a change.
- The window has one fixed size and scales down on smaller screens.
- Games can be shown as a grid of covers or a list.
- The app can be used with the controller while its window is focused: L1 and R1 switch pages, the D-pad or left stick moves, Cross selects, Circle goes back, Triangle uses Default and Square switches the games view.
- The overlay shows what the controller is doing right now: who drives the triggers and how far they're pulled, haptics activity, gyro, lightbar and mic. What the game supports is a single line underneath.
- Short notices appear at the top of the screen when the cable is plugged in, the battery is full or low, the touchpad mouse switches, and gyro aiming is toggled.
- The game page and overlay show gyro support as "Native gyro", or "Gyro aiming" when Zerk Sense 5 adds it.
- Button bindings have a quick add for L3 + R3 to switch the touchpad mouse on and off.

### Fixed
- HidHide showed as "not installed" when it was installed to a folder other than the default one.

## [0.8.0-alpha.1] - 2026-11-11

### Added
- Touchpad as mouse: one finger moves the pointer, two fingers scroll, and clicking or tapping the touchpad clicks. Set it globally on the Controls tab or per game.
- Button bindings: map a button, or several held together, to a key, a mouse button, the scroll wheel, turning the touchpad mouse on or off, or turning the controller off. Keys stay held as long as the buttons, so push-to-talk works. Bindings can be turned off per game.

### Changed
- Games that drive DualSense features themselves now take them over. Global trigger effects, lighting effects and haptics from game audio pause once the game sends its own, and come back when it closes. Settings made for a single game still win.
- New tabs: Home, Games, Feedback and Controls. Feedback holds haptics, the Trigger Lab and the lightbar. Xbox 360 mode moved to Games; audio, Bluetooth streaming and DSX mods moved to Settings.
- A game's profile is grouped into Mode, Feedback, Lightbar and Controls.
- The window fits smaller sizes: rows wrap when space is short, and the Games list and details scroll separately.
- Animations for tabs, pages, buttons, switches and scrolling. They follow the Windows "Animation effects" setting.
- The Home page shows which features the running game controls.

### Fixed
- The mouse wheel got stuck on small lists instead of scrolling the page.
- Long lines in the activity log were cut off.

## [0.7.0-alpha.1] - 2026-11-01

### Added
- DSX mod support: mods written for DSX drive the adaptive triggers, lightbar, player LEDs and mic LED without DSX installed. Can be turned off on the Triggers page.
- Live controller view on the Home page: buttons, sticks, triggers, touchpad and lightbar light up as you use the controller.
- `--latency` diagnostic that measures the input latency and jitter the bridge adds, in DualSense or Xbox 360 mode.

### Changed
- New look: warm dark theme with an orange accent, a top tab bar instead of the sidebar, and a Home page built around the controller.
- The demo mode (`--demo`) shows sample controller input.

## [0.6.0-alpha.3] - 2026-11-01

### Changed
- Updates are checked at launch, before the main window opens. If a newer version is available, an update window offers Update now, Not now or Skip this version. Update now downloads, verifies and restarts straight into the new version.
- Updates found while the app is running download in the background, and a banner at the top of every page offers to restart into the new version.
- The controller bridge starts after the update check, so an update no longer connects the controller only to drop it again.

### Fixed
- Clicking a tray notification now opens the app.
- The update button was only on the Overview page. It is now also in Settings, next to the update status.

## [0.6.0-alpha.2] - 2026-11-01

### Fixed
- The controller speaker stayed silent when the DualSense was picked as the Windows output device. The speaker volume and mute state are now sent to the controller when audio starts.
- Speaker audio cut out because it reached the controller in bursts. Audio reports are now buffered and sent on a steady clock.
- The mic button did nothing. It now toggles the microphone mute and the mute light, and the virtual microphone sends silence while muted.
- After a crash, or when running from a new folder, the app could not see a controller that HidHide was still hiding. The app now registers itself with HidHide at startup.

### Added
- `--speaker-test` diagnostic that plays a test tone through the controller speaker.

## [0.6.0-alpha.1] - 2026-10-31

First public pre-release.

### Added
- Virtual wired DualSense over Bluetooth through usbip-win2: HD haptics, speaker, headset jack, microphone, adaptive triggers and lightbar.
- Virtual Xbox 360 controller for games without DualSense support, with rumble played as HD haptics or classic rumble and player LEDs.
- Desktop app with tray icon, battery level and low battery alert.
- Game library for Steam, Epic, GOG, Ubisoft Connect, Xbox, EA, Battle.net and game folders, with icons and Steam cover art.
- PCGamingWiki lookup of each game's DualSense support, manual matching, and PlayStation button prompt mod hints.
- In-game overlay (Ctrl+Alt+Z) and per-game profiles.
- Haptics generated from the game's own audio.
- Trigger Lab: build, capture and replay adaptive trigger effects.
- Lightbar effects: breathing, rainbow, battery level, audio reactive.
- Guided install of usbip-win2 and HidHide from their official GitHub releases.
- Automatic updates from GitHub releases with checksum verification.
- Showcase mode (`--demo`) and diagnostics (`--selftest`, `--probe`, `--games`, `--capture`).

### Known issues
- The overlay doesn't appear over exclusive-fullscreen games.
- A DualSense Edge is presented as a regular DualSense.
- Covers are shown for Steam games only.

[0.11.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.2
[0.11.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.1
[0.9.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.9.0-alpha.1
[0.8.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.8.0-alpha.1
[0.7.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.7.0-alpha.1
[0.6.0-alpha.3]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.3
[0.6.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.2
[0.6.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.1
