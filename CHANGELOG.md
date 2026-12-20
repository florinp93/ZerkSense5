# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- A DualSense plugged in by USB cable now works like one on Bluetooth: games see the virtual controller, and audio haptics, bindings, gyro aiming, trigger and light effects all work. The speaker, haptics and mic go through the controller's own sound device. Turn it off in Settings with Use a controller on a USB cable.
- Full range under Tune audio haptics, in the window and in Couch Mode: the grips play the sound itself up to 1300 Hz instead of only following the bass, so you can feel music. Add a music player or browser as a game to use it. It can be set per game.
- Stick directions can be bound like buttons, for example the left stick to W, A, S and D, or a button can push a stick all the way. A direction counts once the stick is pushed halfway; bound directions are hidden from the game. Left stick → WASD sets up all four in one click.
- A warning in the status line and the log when DS4Windows, DSX, DualSenseX, InputMapper, reWASD or x360ce is running, since they can take the controller away.
- The log says so when Windows hasn't attached the virtual controller 15 seconds after it was plugged in.

### Changed
- The status in DualShock 4 and Xbox 360 mode says the speaker needs DualSense mode.
- Hide the Bluetooth controller is now called Hide the real controller, as it also hides a controller on a cable.

### Fixed
- Over Bluetooth, rumble, lights and adaptive triggers could freeze mid-game until the controller was restarted, while buttons and sticks kept working. Repeated state reports are no longer sent over and over, and output that gets stuck is retried with the latest state.
- Games that only play HD haptics and controller speaker sound over a cable, such as Hogwarts Legacy and Silent Hill 2, now get them in DualSense mode instead of plain rumble. The virtual DualSense now reports itself as connected by USB, as a wired one does.
- Audio haptics no longer carries a short tail of the previous game's sound when it switches to another game.
- Start with Windows now also works on a laptop running on battery, and Windows no longer stops Zerk Sense 5 after it has run for three days. Existing setups are updated on the next start, and the task follows the app when its folder is moved, for example after an update.
- The Steam sign-in no longer runs out after a short time. Zerk Sense 5 renews it before it expires and keeps the renewed sign-in, and when Steam can't be reached it shows the games from the last update instead of asking you to sign in again.

## [0.14.0-beta.1] - 2026-12-14

### Added
- Sign in to GOG in Settings, Game library, or in Couch Mode settings, Accounts, to see every Windows game you own on GOG in the Library and in Couch Mode, marked GOG. Update now and Sign out work as for Steam.
- GOG games you own but haven't installed get an Install button. Zerk Sense 5 downloads the game's files from GOG straight into GOG Games on the drive you pick, the way GOG Galaxy does, with no installer window and no administrator prompt for the game itself. Progress shows under Downloads, and the game is added to the library. GOG Galaxy isn't needed. A download can be cancelled. Games GOG can't serve this way are installed with GOG's offline installer instead.
- GOG downloads continue where they stopped, also after Zerk Sense 5 restarts; finished parts are kept.
- GOG installs also add the DLCs you own, and the game's files in your language when GOG has them.
- Each GOG file is checked against GOG's checksums before it is used. Installers from the fallback are checked by their signature, or by GOG's checksum when they have none. File paths that would land outside the game folder are refused.
- GOG games get the redistributables they need, such as DirectX and Visual C++, installed silently. When Zerk Sense 5 runs without administrator rights it asks once for all of them; if that is declined, the game is still installed and the message says which ones were skipped.
- When a game falls back to GOG's offline installer and the installer can't run on its own, it opens so you can finish the install there.
- Uninstall for GOG games asks first, then deletes the folder of a game Zerk Sense 5 installed (only the folder recorded for that game), or runs the game's own uninstaller for others, then updates the library.
- The on-screen keyboard in Couch Mode has a symbols layout (&123) for characters such as @, /, : and _.
- Store in Couch Mode (preview) recommends games from the ones you play most and leaves out games you already own, in your library or on your Steam account. It looks like a store: a featured game with picks beside it, rails such as Because you played, Top rated in your favourite tags, Top sellers and At their lowest price ever, and search across the Steam store. Prices are from GG.deals.
- The Store is also in the window, as a Store tab next to Library, with the same picks, search and GG.deals prices. A game opens its own page with prices, how it should run on your PC and similar games. Rails scroll with the arrow buttons or Shift and the mouse wheel.
- Game pages in Couch Mode list similar games with matching Steam tags and their GG.deals prices.
- Searching the Store shows a game from your library when you already have it, otherwise its store page.
- In the Couch Mode browser, a code copied on a page (such as a GG.deals discount code) goes to the clipboard, and the on-screen keyboard gets a Paste key for it.
- In the Couch Mode browser the DualSense touchpad works as a mouse: slide to move, press the left or right half to left or right click, slide two fingers to scroll.
- Every game in the Library and in Couch Mode shows the store it comes from as an icon: Steam, GOG, Epic Games, Ubisoft Connect, EA app, Xbox, Battle.net, Riot Games or Rockstar Games, an emulator icon for emulated games and a folder icon for games added manually or found in a games folder. The icon is on each tile and list row, next to the store name on the game page, and on the store rails of the by-platform view in Couch Mode. Owned games that aren't installed show it too.
- The Library can be filtered by store, in the window and in Couch Mode: All stores, then each store you have games from, with its icon.
- When a fallback GOG installer has to open its own window during Couch Mode, the window is brought to the front and the controller works as a mouse in it until it closes: the left stick moves the pointer, Cross clicks, Triangle right-clicks.
- Games nobody with a PC like yours has shared yet get an estimate from their system requirements and your graphics card, processor and memory: May run poorly, Should run on low settings, Should run well or Should run great. It says which part limits it, and real frame rates replace it once enough players share the game. Requirements come from PCGamingWiki, or from the Steam store page.
- Hits only for audio haptics, under Tune audio haptics in the window and in Couch Mode: the pad reacts to sudden sounds such as impacts, gunshots and explosions and ignores steady sound such as music and engine drone. It can be set per game.
- Games with only a few shared sessions get a Rough estimate: frame rates other players measured on desktop graphics cards up to twice as fast or as slow as yours, at your resolution, scaled to your card. It needs at least 3 sessions from 2 players, always shows the counts and has low confidence. Matching hardware, the same GPU and similar hardware still come first.
- Installing a game shows how big it is before the download starts: GOG's download size for the game in your language, or the space Steam lists in the system requirements. In the window and in Couch Mode.
- A setup guide opens on first start, and once after updating: drivers, pairing the controller and its main settings, Steam and GOG accounts, game folders and fullscreen detection, recording and sharing performance, and starting with Windows. Open it again from Settings, General.

### Changed
- The Steam account section in Couch Mode settings is now called Accounts and holds Steam and GOG. The downloads list in the Library is called Downloads and covers both.
- Discover in Couch Mode is now called Store, and price buttons show the GG.deals logo.
- Store prices are asked for store games first; games you own are no longer priced.
- The Store in the window has a Prices for button next to Prices by GG.deals, to pick which country's prices it shows, as in Couch Mode settings.
- The audio haptics Intensity slider goes from 0 to 200%, so 100% is in the middle. Values above 200% are lowered to 200%.
- The Store leaves out games that are free on Steam, such as Wuthering Waves, in picks, rails, similar games and search.
- Detect other fullscreen games is now off by default, also for existing installs, so apps such as video players and streaming tools are no longer added as games. Games from launchers, your game folders and games you add are still detected. Fullscreen apps found earlier are hidden from the Library while it is off and come back when you turn it on.
- Recompiled and fan PC ports are shared as their own game, apart from the official release, so their frame rates never mix into the official game's predictions. A game counts as a port when it has no store id and its folder or name says recomp, or when PCGamingWiki lists no Windows release for it yet.

### Fixed
- Declining the administrator prompt for a GOG offline installer keeps the download, so Install continues without downloading it again.
- Store prices for games GG.deals doesn't list are no longer asked for again every minute.
- Cancelling a GOG download from its game page in Couch Mode cancels it instead of opening Steam.
- A GOG game you own but haven't installed says it is in your GOG library, not your Steam library.
- Store prices did not load: requests for many games at once failed on the server.
- Opening a GG.deals page from the window now brings the browser to the front.
- The text cursor in the Library and Store search boxes starts where the placeholder text is.
- In Couch Mode the focused game in the Library grid is no longer cut off at the top of the list.
- GOG installs that use the offline installer show their progress while it runs, and a GOG installer that stops after it has installed the files no longer opens the installer window again.
- GOG installs that use the offline installer ask Windows for administrator rights when Zerk Sense 5 runs without them, then install silently instead of falling back to the installer window. When a silent install fails, the installer's own log is written to the Zerk Sense 5 log.
- In the Couch Mode browser, Done or Circle on the on-screen keyboard leaves the text box instead of opening the keyboard again, and clicking a code to copy it no longer opens the keyboard.
- Focused buttons in Couch Mode keep their text readable; the focus is now a ring around the button.
- The quick menu power buttons and the volume label fit the menu.
- Controller navigation on the Store page and between rails follows the layout instead of jumping to the last remembered item.

## [0.13.0-beta.1] - 2026-12-06

### Added
- Game pages show the graphics settings each game is using, read from its own settings files. Locations come from PCGamingWiki, with Unreal Engine, Unity and Source games also found from the game's folder. Each value is marked Verified (a known engine format), Inferred or Uncertain (matched by name). Files are only read, never changed. In Couch Mode the tab is now called Graphics settings; the window shows them on the game page.
- The Information tab in Couch Mode shows the game's minimum and recommended system requirements from PCGamingWiki.
- My PC shows the GPU temperature, for any graphics card whose driver reports it.
- My PC remembers how you like to play (resolution, frame rate, quality, upscaling, frame generation, ray tracing).
- Export a system report from My PC. It is saved as a text file in Documents, without serial numbers or the PC's name.
- Community sharing, off until you accept it. When the app opens it explains what would be shared and why, and asks: Accept and share, Decline (don't ask again), or Remind me next time. Couch Mode asks with the controller.
- Once you accept, sessions of 5 minutes or more are sent when the game closes. Turn off Send sessions without asking to review each one first in Settings, Community or in My PC, where each one shows the exact data before you send or discard it.
- See and delete what you shared, one session at a time or everything at once, which also removes the token that links your sessions. Turning sharing off clears the waiting sessions and offers to delete what was sent.
- Frame rate predictions from the community on game pages, in the window and in Couch Mode: the range players with a PC like yours measured, at the resolution you play at, always with how it was matched (matching hardware, the same GPU, or similar hardware estimated from specifications), how many sessions and players it comes from, and a confidence. Games without enough shared sessions say there is no reliable prediction. Reading predictions sends only your GPU model, CPU model, laptop or desktop and resolution, without a token; your games are matched on this PC. It can be turned off in Settings, Community and in My PC.
- PRIVACY.md lists every field that is sent and what never is.
- A Support on Ko-fi button in the top bar of the window and of Couch Mode, on every page. It opens ko-fi.com/zerkiller in your browser.

## [0.12.0-beta.3] - 2026-12-05

### Added
- Emulated games in the library. RetroArch, DuckStation, PCSX2, RPCS3, PPSSPP, Dolphin, Cemu and Xenia are found in the usual install folders, Steam and folders named `EMU`, `Emulators` or `Emulation` at a drive root, or added by hand. Games come from each emulator's own game list (and Xenia Manager's), from ROM folders you add, and from `ROMs` and `Emulation` folders at a drive root. Disc images are told apart by reading the disc.
- Emulated games start full screen in their emulator, are detected while they run, count playtime and record performance sessions like any other game. PlayStation games use DualSense mode, other systems Xbox 360 mode when automatic Xbox mode is on.
- Emulated games get the in-game performance overlay. For Vulkan emulators it is set up before the emulator starts, so it shows from the first launch.
- RPCS3 games start in borderless fullscreen, so clicking another window no longer blanks the screen. Zerk Sense 5 gives RPCS3 a copy of your settings (the game's own config if it has one) with only Exclusive Fullscreen Mode changed from Automatic to Disable; your RPCS3 files are not touched. A mode you set to Enable is kept.
- An emulator that starts behind another window or minimized is brought to the front.
- While an emulated game runs, pressing Create + Options together opens the Couch Mode overlay without reaching the game, so RPCS3 and other emulators that use Select + Start no longer react to it as well. Each button on its own still reaches the game, and a binding of your own for Create + Options takes priority.
- Covers and backgrounds for emulated games come from the emulator (Xenia Manager, RPCS3), the libretro thumbnail sets, or SteamGridDB.
- Settings, Game library has an Emulators card in the window and in Couch Mode. An emulated game's page in Couch Mode shows its emulator, system and file.
- The game page in the window shows total playtime and the last time you played.

### Fixed
- usbip-win2 installed to a custom folder is now found from its Windows uninstall entry. A folder can also be entered as the usbip path.

## [0.12.0-beta.2] - 2026-12-03

### Fixed
- The window no longer freezes for several seconds when it opens or briefly when you switch back to it. The library only creates the tiles on screen and keeps the ones it already has when nothing changed.
- Steam downloads no longer stay on Queued while Steam is downloading. The stage now comes from Steam's download log, and progress and speed are worked out from the download rate Steam reports.

## [0.12.0-beta.1] - 2026-12-03

### Added
- Couch Mode: a full-screen way to use Zerk Sense 5 from the couch with the controller. Home shows your last game, Continue playing and rows such as Full DualSense support and Recently added. Library has covers, 16:9 art, a list and a by-platform view, with filters, sorting and search. Each game has a page with Overview, Performance, Recommended settings, Controller, Information, Media and Launch options. Controllers, Performance and My PC have their own screens, and Settings covers the same options as the desktop window.
- Open Couch Mode from the button in the window, the tray menu, or by pressing Create + Options (View + Menu on an Xbox controller). Settings, General can open it instead of the window every time Zerk Sense 5 starts.
- Couch Mode navigation: the D-pad or left stick moves, L1 and R1 switch screens, L2 and R2 switch sections, Options opens a game's menu and the PS button opens the quick menu. Navigation sounds can be turned off in Settings.
- Search in Couch Mode: with a controller, an on-screen keyboard opens; typing on a physical keyboard goes straight into the search box. Ctrl+F jumps to search.
- A start screen covers the TV while a game launches, until the game's window appears.
- Downloads in Couch Mode: the top bar shows active Steam downloads and opens a list of them. Pause, resume or cancel opens Steam's downloads page.
- Uninstall: in both the window and Couch Mode, Uninstall opens Steam's uninstall for Steam games and Windows' Installed apps for the rest.
- Couch Mode game menu: play, favorite, collections, change cover or 16:9 art, open the install folder, uninstall and remove from library.
- In-game overlay: in DirectX 11, DirectX 12 and Vulkan games that are single player without anti-cheat, the performance overlay is drawn inside the game, so it also shows in exclusive fullscreen. Games with anti-cheat keep the window overlay. Each game can be set to Auto, On or Off on its page. Vulkan games get it from their next launch, through a layer that is only enabled for that game.
- Performance history: with Record performance while playing on, each game session is saved on this PC when the game closes. It keeps the average, median, 1% and 0.1% lows, a frame time graph, GPU and CPU use, video and system memory, resolution, graphics API, driver and game version. Loading and menus at the start are left out.
- Performance page in the window: every recorded session and a summary of this PC. A game's page shows its recent sessions.
- Favorites in the window: add or remove from a game's page or the right-click menu. The library can show All, Installed or Favorites.
- Steam account: sign in by scanning a QR code with the Steam app on your phone (Settings, Game library, or Couch Mode settings). No password is typed into Zerk Sense 5. The sign-in is stored encrypted for your Windows user, and your owned games are updated every 6 hours or when you press Update.
- Games you own on Steam but haven't installed show in the library with an Install button, and in Couch Mode under the Not installed filter. Settings can hide them.
- Install picks one of the drives Steam can install to (Steam's Settings, Storage), with the free space on each, then Steam downloads the game in the background. Steam's own window doesn't open, and it works with a controller in Couch Mode.
- Steam downloads show their stage, percent, speed and size on the game's tile and page, in a Downloads list on the Library page and a Downloads row on the Couch Mode home screen, with a summary in the top bar.
- Library data, art choices, play history and performance sessions are kept in a local database with a daily backup. A damaged database is set aside and the newest backup is restored.

### Changed
- The window can be resized and maximized. The layout fills the space, shrinks to fit small windows and grows a little on large screens.

### Fixed
- Couch Mode: a resting mouse no longer takes the highlight when the screen scrolls under it.
- Couch Mode: left and right now move along the row of games instead of jumping to another row or the top bar.
- Couch Mode: after switching screens with L1 or R1, the old screen's tab no longer stays highlighted.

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

[0.12.0-beta.3]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.3
[0.12.0-beta.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.2
[0.12.0-beta.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.1
[0.11.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.2
[0.11.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.1
[0.9.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.9.0-alpha.1
[0.8.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.8.0-alpha.1
[0.7.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.7.0-alpha.1
[0.6.0-alpha.3]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.3
[0.6.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.2
[0.6.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.1




## [0.13.0-beta.1] - 2026-12-06

### Added
- Game pages show the graphics settings each game is using, read from its own settings files. Locations come from PCGamingWiki, with Unreal Engine, Unity and Source games also found from the game's folder. Each value is marked Verified (a known engine format), Inferred or Uncertain (matched by name). Files are only read, never changed. In Couch Mode the tab is now called Graphics settings; the window shows them on the game page.
- The Information tab in Couch Mode shows the game's minimum and recommended system requirements from PCGamingWiki.
- My PC shows the GPU temperature, for any graphics card whose driver reports it.
- My PC remembers how you like to play (resolution, frame rate, quality, upscaling, frame generation, ray tracing).
- Export a system report from My PC. It is saved as a text file in Documents, without serial numbers or the PC's name.
- Community sharing, off until you accept it. When the app opens it explains what would be shared and why, and asks: Accept and share, Decline (don't ask again), or Remind me next time. Couch Mode asks with the controller.
- Once you accept, sessions of 5 minutes or more are sent when the game closes. Turn off Send sessions without asking to review each one first in Settings, Community or in My PC, where each one shows the exact data before you send or discard it.
- See and delete what you shared, one session at a time or everything at once, which also removes the token that links your sessions. Turning sharing off clears the waiting sessions and offers to delete what was sent.
- Frame rate predictions from the community on game pages, in the window and in Couch Mode: the range players with a PC like yours measured, at the resolution you play at, always with how it was matched (matching hardware, the same GPU, or similar hardware estimated from specifications), how many sessions and players it comes from, and a confidence. Games without enough shared sessions say there is no reliable prediction. Reading predictions sends only your GPU model, CPU model, laptop or desktop and resolution, without a token; your games are matched on this PC. It can be turned off in Settings, Community and in My PC.
- PRIVACY.md lists every field that is sent and what never is.
- A Support on Ko-fi button in the top bar of the window and of Couch Mode, on every page. It opens ko-fi.com/zerkiller in your browser.

## [0.12.0-beta.3] - 2026-12-05

### Added
- Emulated games in the library. RetroArch, DuckStation, PCSX2, RPCS3, PPSSPP, Dolphin, Cemu and Xenia are found in the usual install folders, Steam and folders named `EMU`, `Emulators` or `Emulation` at a drive root, or added by hand. Games come from each emulator's own game list (and Xenia Manager's), from ROM folders you add, and from `ROMs` and `Emulation` folders at a drive root. Disc images are told apart by reading the disc.
- Emulated games start full screen in their emulator, are detected while they run, count playtime and record performance sessions like any other game. PlayStation games use DualSense mode, other systems Xbox 360 mode when automatic Xbox mode is on.
- Emulated games get the in-game performance overlay. For Vulkan emulators it is set up before the emulator starts, so it shows from the first launch.
- RPCS3 games start in borderless fullscreen, so clicking another window no longer blanks the screen. Zerk Sense 5 gives RPCS3 a copy of your settings (the game's own config if it has one) with only Exclusive Fullscreen Mode changed from Automatic to Disable; your RPCS3 files are not touched. A mode you set to Enable is kept.
- An emulator that starts behind another window or minimized is brought to the front.
- While an emulated game runs, pressing Create + Options together opens the Couch Mode overlay without reaching the game, so RPCS3 and other emulators that use Select + Start no longer react to it as well. Each button on its own still reaches the game, and a binding of your own for Create + Options takes priority.
- Covers and backgrounds for emulated games come from the emulator (Xenia Manager, RPCS3), the libretro thumbnail sets, or SteamGridDB.
- Settings, Game library has an Emulators card in the window and in Couch Mode. An emulated game's page in Couch Mode shows its emulator, system and file.
- The game page in the window shows total playtime and the last time you played.

### Fixed
- usbip-win2 installed to a custom folder is now found from its Windows uninstall entry. A folder can also be entered as the usbip path.

## [0.12.0-beta.2] - 2026-12-03

### Fixed
- The window no longer freezes for several seconds when it opens or briefly when you switch back to it. The library only creates the tiles on screen and keeps the ones it already has when nothing changed.
- Steam downloads no longer stay on Queued while Steam is downloading. The stage now comes from Steam's download log, and progress and speed are worked out from the download rate Steam reports.

## [0.12.0-beta.1] - 2026-12-03

### Added
- Couch Mode: a full-screen way to use Zerk Sense 5 from the couch with the controller. Home shows your last game, Continue playing and rows such as Full DualSense support and Recently added. Library has covers, 16:9 art, a list and a by-platform view, with filters, sorting and search. Each game has a page with Overview, Performance, Recommended settings, Controller, Information, Media and Launch options. Controllers, Performance and My PC have their own screens, and Settings covers the same options as the desktop window.
- Open Couch Mode from the button in the window, the tray menu, or by pressing Create + Options (View + Menu on an Xbox controller). Settings, General can open it instead of the window every time Zerk Sense 5 starts.
- Couch Mode navigation: the D-pad or left stick moves, L1 and R1 switch screens, L2 and R2 switch sections, Options opens a game's menu and the PS button opens the quick menu. Navigation sounds can be turned off in Settings.
- Search in Couch Mode: with a controller, an on-screen keyboard opens; typing on a physical keyboard goes straight into the search box. Ctrl+F jumps to search.
- A start screen covers the TV while a game launches, until the game's window appears.
- Downloads in Couch Mode: the top bar shows active Steam downloads and opens a list of them. Pause, resume or cancel opens Steam's downloads page.
- Uninstall: in both the window and Couch Mode, Uninstall opens Steam's uninstall for Steam games and Windows' Installed apps for the rest.
- Couch Mode game menu: play, favorite, collections, change cover or 16:9 art, open the install folder, uninstall and remove from library.
- In-game overlay: in DirectX 11, DirectX 12 and Vulkan games that are single player without anti-cheat, the performance overlay is drawn inside the game, so it also shows in exclusive fullscreen. Games with anti-cheat keep the window overlay. Each game can be set to Auto, On or Off on its page. Vulkan games get it from their next launch, through a layer that is only enabled for that game.
- Performance history: with Record performance while playing on, each game session is saved on this PC when the game closes. It keeps the average, median, 1% and 0.1% lows, a frame time graph, GPU and CPU use, video and system memory, resolution, graphics API, driver and game version. Loading and menus at the start are left out.
- Performance page in the window: every recorded session and a summary of this PC. A game's page shows its recent sessions.
- Favorites in the window: add or remove from a game's page or the right-click menu. The library can show All, Installed or Favorites.
- Steam account: sign in by scanning a QR code with the Steam app on your phone (Settings, Game library, or Couch Mode settings). No password is typed into Zerk Sense 5. The sign-in is stored encrypted for your Windows user, and your owned games are updated every 6 hours or when you press Update.
- Games you own on Steam but haven't installed show in the library with an Install button, and in Couch Mode under the Not installed filter. Settings can hide them.
- Install picks one of the drives Steam can install to (Steam's Settings, Storage), with the free space on each, then Steam downloads the game in the background. Steam's own window doesn't open, and it works with a controller in Couch Mode.
- Steam downloads show their stage, percent, speed and size on the game's tile and page, in a Downloads list on the Library page and a Downloads row on the Couch Mode home screen, with a summary in the top bar.
- Library data, art choices, play history and performance sessions are kept in a local database with a daily backup. A damaged database is set aside and the newest backup is restored.

### Changed
- The window can be resized and maximized. The layout fills the space, shrinks to fit small windows and grows a little on large screens.

### Fixed
- Couch Mode: a resting mouse no longer takes the highlight when the screen scrolls under it.
- Couch Mode: left and right now move along the row of games instead of jumping to another row or the top bar.
- Couch Mode: after switching screens with L1 or R1, the old screen's tab no longer stays highlighted.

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

[0.12.0-beta.3]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.3
[0.12.0-beta.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.2
[0.12.0-beta.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.12.0-beta.1
[0.11.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.2
[0.11.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.11.0-alpha.1
[0.9.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.9.0-alpha.1
[0.8.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.8.0-alpha.1
[0.7.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.7.0-alpha.1
[0.6.0-alpha.3]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.3
[0.6.0-alpha.2]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.2
[0.6.0-alpha.1]: https://github.com/florinp93/ZerkSense5/releases/tag/v0.6.0-alpha.1
