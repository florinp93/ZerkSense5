<p align="center">
  <img src="docs/images/banner.png" alt="Zerk Sense 5: your PC, played like a console" />
</p>

<p align="center">
  <a href="https://github.com/florinp93/ZerkSense5/releases">
    <img src="https://img.shields.io/github/v/release/florinp93/ZerkSense5?include_prereleases&style=for-the-badge&label=Latest%20release&color=3B82F6" alt="Latest release" />
  </a>
  <a href="https://ko-fi.com/zerkiller">
    <img src="https://img.shields.io/badge/Ko--Fi-Buy%20me%20a%20coffee-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Ko-fi" />
  </a>
  <a href="https://github.com/florinp93">
    <img src="https://img.shields.io/badge/Other-Projects-0AB4F5?style=for-the-badge&logo=github&logoColor=white" alt="Other Projects" />
  </a>
</p>

> **AI use.** Since v0.7.0-alpha.1, AI (Claude) is used for testing, such as writing the latency and jitter test, and for documentation. Everything it produces is reviewed by me before it goes public. Co-Author will be visible to any commits that have used AI. 

Zerk Sense 5 turns a Windows PC into something that plays like a console. Every game you have, from Steam, Epic, GOG, Xbox, your own folders and emulators, sits in one library you can browse from the couch with a DualSense. Pick a game, press Cross, and play.

It started as a way to use a DualSense over plain Bluetooth and still get everything the USB cable gives you: HD haptics, adaptive triggers, the speaker and the microphone. That is still at its core, and it now comes with a launcher built around the controller.

> **Beta.** Expect rough edges, and please [open an issue](https://github.com/florinp93/ZerkSense5/issues) when something doesn't work.

![Couch Mode](docs/images/showcase-couch.jpg)

## Couch Mode

A full-screen interface made for the TV and the controller. Open it from the window, the tray, or by pressing **Create + Options** on the controller, or set it to open every time Zerk Sense 5 starts.

- **Home:** your last game up front, then Continue playing, Full DualSense support, Recently added and more.
- **Library:** covers, 16:9 art, a list or a view per platform, a store icon on every game, with filters for installed, not installed, favorites, PC, emulated and DualSense support.
- **Game pages:** overview, your performance in that game or what players with a PC like yours measured, the graphics settings the game is using (read from its settings files, never changed), controller support, details and system requirements, screenshots and launch options.
- **My PC:** your hardware, live CPU and GPU load, GPU temperature, how you like to play, a system report you can save, community sharing and community predictions.
- **Downloads:** Steam downloads show in the top bar and on Home. Install a game you own with one press and pick the drive with the controller.
- **Quick menu** with the PS button, a game menu with Options, an on-screen keyboard for search, and navigation sounds.
- **A start screen** covers the TV while a game launches.

| | |
|---|---|
| ![Couch Mode game page](docs/images/couch-game.jpg) | ![Couch Mode library](docs/images/couch-library.jpg) |
| ![Game menu](docs/images/couch-game-menu.jpg) | ![Controllers](docs/images/couch-controllers.jpg) |

## One library, two ways to use it

![Desktop and Couch Mode](docs/images/showcase-modes.jpg)

The window is built for mouse and keyboard; Couch Mode for the controller. Both show the same library and settings, and everything you can do in one you can do in the other.

- **Every store and folder:** installed games from Steam, Epic, GOG, Ubisoft Connect, Xbox, EA and Battle.net, every game in your game folders (any `Games` folder on a drive is picked up automatically), emulated games, and any .exe you add.
- **Emulators:** RetroArch, DuckStation, PCSX2, RPCS3, PPSSPP, Dolphin, Cemu and Xenia are found on their own. Their game lists, Xenia Manager's library and your ROM folders become games that start full screen in the right emulator, with playtime and performance tracked per game.
- **Your whole Steam library:** sign in with a QR code from the Steam phone app to see every game you own, installed or not. Install picks a Steam drive and Steam downloads it in the background without opening its window.
- **Launching:** launcher games start through their launcher, the rest from their .exe, always as your normal Windows user. The window gets out of the way while you play and comes back when the game closes.
- **Art:** covers and 16:9 art from Steam or SteamGridDB, or an image of your own.
- **Favorites, search and filters,** and a right-click menu (or the Options button) for everything else: play, art, install folder, uninstall and remove.
- **Uninstall and download control** open Steam's own pages, so Steam stays in charge of its games.

![Desktop library](docs/images/desktop-library.jpg)

## Performance

![Performance](docs/images/showcase-performance.jpg)

- **Overlay:** frame rate, frame time, 1% and 0.1% lows, a frame time graph, graphics API, GPU and CPU usage and memory. Ctrl+Alt+F or a controller binding shows or hides it.
- **Inside the game:** in DirectX 11, DirectX 12 and Vulkan games that are single player without anti-cheat, the overlay is drawn in the game's own frames, so it also shows in exclusive fullscreen. Other games get the overlay window. Each game can be set to Auto, On or Off.
- **History:** every session is saved on your PC with its frame times, GPU and CPU use, resolution, graphics API, driver and game version, and shows on the game's page and on the Performance screen. Loading screens and menus at the start are left out.

Performance data stays on your PC. Optional, anonymous sharing to compare results with other players is planned for a later update.

## The DualSense, wired over Bluetooth

The controller connects to Windows over Bluetooth as usual. Zerk Sense 5 reads it and plugs a virtual **wired** DualSense into Windows through a local USB/IP connection; [usbip-win2](https://github.com/vadimgrn/usbip-win2) provides the virtual USB port. Windows loads its normal drivers, so games see a USB DualSense with its 4-channel audio device. The app translates everything in both directions: input, output reports, the haptics audio stream, speaker audio (Opus) and the microphone.

For games that support the PlayStation 4 controller but not the DualSense, it can plug in a virtual **DualShock 4**, so they show PlayStation button prompts without a mod. For games without PlayStation support it can plug in a virtual **Xbox 360 controller** instead, using Windows' built-in driver. Either way it keeps adding DualSense features on top.

The idea comes from [DS5Dongle](https://github.com/awalol/DS5Dongle), which does the wired-over-wireless part with a Raspberry Pi Pico. Zerk Sense 5 does it in software, with the PC's own Bluetooth.

- **Wired features over Bluetooth:** HD haptics, speaker, headset jack, microphone, adaptive triggers and lightbar.
- **Also on a USB cable:** a DualSense plugged in by cable goes through the same virtual controller, so audio haptics, bindings, gyro, trigger and light effects work wired too. It can be turned off in Settings.
- **PCGamingWiki matching:** each game's controller support is looked up on [PCGamingWiki](https://www.pcgamingwiki.com), so Auto picks the right mode per game. A wrong or missing match can be fixed from the game's page.
- **DualShock 4 and Xbox 360 modes** for games without DualSense support, with rumble played as HD haptics or classic rumble.
- **Haptics from game audio:** the game's bass drives the grips in games without their own haptics. Only the game's audio is captured, not music or voice chat. Full range plays the sound itself through the grips, up to 1300 Hz, which suits music players added as games.
- **DSX mods:** game mods made for DSX drive the adaptive triggers and lights without DSX installed. See [DSX mods](#dsx-mods).
- **PlayStation button prompt mods:** when PCGamingWiki lists one, the game's page shows the steps and links.
- **Per-game profiles:** controller mode, haptics and trigger strength, lightbar colour, audio haptics, trigger effects, touchpad mouse, gyro aiming and bindings.
- **Touchpad as mouse, gyro aiming and button bindings,** including remapping, touchpad zones, stick directions (for example the left stick as W, A, S and D) and combos.
- **Games stay in charge:** when a game drives the triggers, lightbar or haptics itself, Zerk Sense 5 steps aside until it closes.
- **Trigger Lab, lightbar effects and an overlay** that shows what the controller is doing in the current game.
- **Battery** in the app, the tray and Couch Mode, with charging and low battery notices.

| Controller | Overlay |
|---|---|
| ![Controller](docs/images/home.png) | ![Overlay](docs/images/overlay.png) |

| PlayStation prompt mods | Trigger Lab |
|---|---|
| ![Prompt mods](docs/images/prompt-mod.png) | ![Trigger Lab](docs/images/trigger-lab.png) |

| Haptics from game audio | Lighting |
|---|---|
| ![Audio haptics](docs/images/audio-haptics.png) | ![Lighting](docs/images/lighting.png) |

The library and Couch Mode screenshots show a real library. The controller screenshots use the built-in showcase mode (`ZerkSense5.exe --demo`); `--demo --snapshots <folder>` saves every page as PNG files.

## Requirements

- Windows 10 version 2004 or later, or Windows 11 (x64)
- A Bluetooth adapter
- For the framework-dependent download only: [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- [usbip-win2](https://github.com/vadimgrn/usbip-win2/releases) for wired mode, Xbox 360 mode, haptics and audio. Battery, lighting, the library and Couch Mode work without it.
- [HidHide](https://github.com/nefarius/HidHide/releases), optional but recommended. It hides the Bluetooth controller so games only see the virtual one.

## Getting started

1. Download the latest release from the [Releases page](https://github.com/florinp93/ZerkSense5/releases). `ZerkSense5-<version>-win-x64.zip` is self-contained; the `-framework-dependent` zip is smaller but needs the .NET 8 Desktop Runtime.
2. Unzip it anywhere and run `ZerkSense5.exe`. It asks for administrator rights because `usbip attach` and HidHide need them. Games and Couch Mode still run as your normal Windows user.
3. Let it install usbip-win2 and HidHide when it asks (restart Windows after HidHide).
4. Pair the DualSense in Windows Bluetooth settings: hold PS and Create until the light flashes.
5. Optionally sign in to Steam and GOG in Settings, Game library, to see every game you own and install it from the app.

The virtual controller is plugged in when the DualSense connects and removed when it disconnects or is switched off. Closing the window keeps the app running in the tray. Use the tray menu to exit.

## DSX mods

Many games get adaptive triggers and lighting from mods written for [DSX](https://github.com/Paliverse/DualSenseX). Those mods send their effects to DSX over a local connection. Zerk Sense 5 listens for the same messages, so the mods work without DSX.

1. Close DSX if it's installed. Both apps use port 6969, and only one can listen on it.
2. In Zerk Sense 5, check that **DSX mods** is on (Settings, under Mods). It's on by default.
3. Install the mod as its page describes, but skip installing or starting DSX.
4. Start the game. The Controller page shows **DSX mods: Active** once the mod connects.

Notes:

- Mods work in both DualSense and Xbox 360 mode. Most DSX mods are for games without DualSense support, which Auto runs in Xbox 360 mode.
- A mod's trigger effects take priority over the game profile's custom effects and over rumble on the triggers. They are cleared when the game closes.
- Supported: trigger effects (including custom values), lightbar colour, player LEDs, mic LED and reset to user settings. The reply mods wait for includes the real battery level.
- Mods written for the newer DSX v3 protocol only aren't supported yet.
- Mods that talk to the controller themselves instead of through DSX don't need this. They see the virtual wired DualSense in DualSense mode, as they would a USB-connected controller.

## Latency and jitter

Bridging adds about **0.04 ms** of input latency, and no jitter of its own.

| Mode | Reports measured | Median | p95 | p99 | Dropped reports |
|---|---|---|---|---|---|
| DualSense | 18,319 | 37 µs | 48 µs | 62 µs | 0 |
| Xbox 360 | 19,097 | 35 µs | 45 µs | 59 µs | 0 |

The controller sent about 800 reports a second, one every 1.25 ms. Most reports arrived on time, but about 1 in 100 came after a gap of 11 to 15 ms, occasionally up to 25 ms. Those gaps were already there in the controller's own timestamps and on arrival over Bluetooth, before the bridge. The virtual controller passed them through unchanged: the spread of report intervals was the same going in and coming out (standard deviation 2,176 µs in, 2,175 µs out in DualSense mode). A game reading the DualSense directly over Bluetooth would see the same gaps.

**How it was measured.** One DualSense over Bluetooth, 30 seconds per mode, with the built-in `--latency` diagnostic. Every Bluetooth report was timestamped as it reached the app, which is when a game reading the controller directly over Bluetooth would get it. The same report was timestamped again when it came out of the virtual controller:

- **DualSense mode:** read from the virtual wired DualSense as a HID device, the way games read it. Reports were paired by the controller's packet number and timestamp, which pass through unchanged.
- **Xbox 360 mode:** read through XInput, checked continuously while the sticks moved. Each change was paired with the latest Bluetooth report that produced the same buttons, triggers and stick positions.

Both timestamps come from the same high-resolution clock. The time from pressing a button to the report reaching Windows is the same with or without the bridge, so it isn't part of the measurement. To measure your own setup, see `--latency` under [Diagnostics](#diagnostics).

## Building

```
native\overlay\build.ps1
dotnet build -c Release
```

The first line builds the in-game overlay DLLs and the Vulkan layer; it needs Visual Studio 2022 (for the Windows SDK), CMake, Ninja and LLVM's clang-cl. `dotnet build` copies them next to the app. The output goes to `bin/Release/net8.0-windows`. Release packages are made with:

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish -c Release -r win-x64 --self-contained false
```

The Store, GG.deals prices and the spec-based estimate are not part of this source. A build from this repository has every other feature and no Store tab.

Versions follow [Semantic Versioning](https://semver.org); pre-releases are tagged like `v0.12.0-beta.1`. See [CHANGELOG.md](CHANGELOG.md). Package dependencies are [Concentus](https://github.com/lostromb/concentus) for Opus and Microsoft.Data.Sqlite for the local database.

## Diagnostics

These run without the GUI. Use `dotnet ZerkSense5.dll` to skip the admin prompt.

| Command | What it does |
|---|---|
| `--selftest` | Drives the virtual devices with a built-in USB/IP client and a simulated controller, and checks the library database |
| `--probe` | Talks to the paired controller: feature reports, input rate, a lightbar change and a short haptics buzz |
| `--games [appid:name or title ...]` | Runs the PCGamingWiki lookup for every game in the library, or for the given ones |
| `--capture [pid]` | Records 3 seconds of a process's audio, or all system audio, through the audio haptics filter |
| `--latency [seconds] [--xbox]` | Measures the latency and jitter the bridge adds, in DualSense or Xbox 360 mode. Needs an admin terminal and the app closed; saves a report next to the executable |
| `--perf [game or pid] [seconds]` | Measures a game's frame rate, frame times and 1% and 0.1% lows every second, then saves the frame times as a CSV next to the executable. The game can be given by process name (`--perf eldenring`) or process ID, and can be started after the command. Without a game it lists every app presenting frames. Needs an admin terminal |
| `--sessions` | Lists the recorded performance sessions |
| `--hardware` | Shows what Zerk Sense 5 reads about this PC |
| `--inject-check` | Shows, for every game in the library, whether the overlay would be drawn inside it and why |
| `--roms` | Lists the emulators found and every emulated game with the command it starts with |
| `--configs [name]` | Shows, for every game or the ones matching a name, where its settings files are and what is read from them |
| `--share-check [folder]` | Builds the community payload for recent sessions without sending anything, and writes them to the folder if given |

## Settings and data

Settings and per-game profiles are saved to `config.json` next to the executable. The library database (art choices, favorites, play history and performance sessions), caches and logs are in `%LOCALAPPDATA%\ZerkSense5`, with a daily database backup in its `backups` folder. The Steam and GOG sign-ins are kept there too, in `steam-account.bin` and `gog-account.bin`, encrypted for your Windows user; Sign out deletes them.

## Known limitations

- Games with anti-cheat, multiplayer games and games set to Off get the overlay window, which doesn't appear over exclusive fullscreen.
- A DualSense Edge is presented as a regular DualSense.
- An emulated game started from the emulator's own menu is only recognised when the emulator's window title names the game. Games started from Zerk Sense 5 are recognised from the emulator's command line.
- Once Steam has started a game on one drive, it keeps it there; picking another drive for it has no effect until it's uninstalled in Steam.
- Steam doesn't share live download progress, so progress and speed are worked out from the download rate Steam logs about once a minute and can differ a little from Steam's own numbers. Pausing and cancelling downloads happen in Steam.
- Audio quality depends on the Bluetooth adapter. If the speaker stutters, switch the packet mode to Single or raise the audio buffer.
- Other controller apps such as DS4Windows, DSX or reWASD can take the controller first. Zerk Sense 5 warns when one is running; close it while using Zerk Sense 5.
- On a USB cable, speaker and haptics sound goes through the controller's own Windows sound device, which adds a little delay compared with a game playing to it directly.
- Switching between DualSense and Xbox 360 mode while a game is running relies on the game handling controller hotplug.

## Credits

- [DS5Dongle](https://github.com/awalol/DS5Dongle) by awalol for the Bluetooth and USB protocol details
- [GP2040-CE](https://github.com/OpenStickCommunity/GP2040-CE) for the Xbox 360 and DualShock 4 USB descriptors
- [Concentus](https://github.com/lostromb/concentus) for Opus encoding and decoding
- [dualsense-tester](https://github.com/daidr/dualsense-tester) by daidr for the controller artwork
- [PCGamingWiki](https://www.pcgamingwiki.com) for game controller data
- [SteamGridDB](https://www.steamgriddb.com) for cover and 16:9 art
- [MinHook](https://github.com/TsudaKageyu/minhook), [Dear ImGui](https://github.com/ocornut/imgui) and [Vulkan-Headers](https://github.com/KhronosGroup/Vulkan-Headers) for the in-game overlay
- [usbip-win2](https://github.com/vadimgrn/usbip-win2) and [HidHide](https://github.com/nefarius/HidHide)

See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for their licenses.

## License

[MIT](LICENSE)
