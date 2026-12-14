# Lighting (RGB): plan

Status: on hold. Zerk Sense 5 is MIT-licensed; this plan uses OpenRGB's
GPL-2.0 code and only works after relicensing Zerk Sense 5 as GPL-2.0-only.

Goal: everything OpenRGB can control, controlled from Zerk Sense 5, with our
own UI on top. OpenRGB's device code does the hardware work; Zerk Sense 5 adds
the Lighting page, effects, per-game lighting and the link to the DualSense
lightbar.

## 1. What OpenRGB's source looks like (checked on GitLab, release_1.1)

- Tags: `release_1.0` (2026-09-11) and `release_1.1` (2026-10-16), the newest.
- Build: qmake only (`OpenRGB.pro`, `TEMPLATE = app`). No CMake, no library
  target, no C API.
- **The device layer has no Qt dependency.** `ResourceManager`,
  `RGBController`, `DetectionManager`, `SettingsManager`, `ProfileManager`,
  `LogManager` and `NetworkServer` use only the standard library, nlohmann
  json, hidapi and libusb. `QT_TRANSLATE_NOOP` is defined as a no-op. Qt is
  used by `qt/` (the GUI) and `startup/` (`main_Windows.cpp`, `startup.cpp`).
- 201 controller folders under `Controllers/`. Detectors register themselves
  through static initializers (`REGISTER_HID_DETECTOR(name, func, vid, pid)`,
  `REGISTER_I2C_DETECTOR`, ...) into `DetectionManager`.
- Windows x64 dependencies, all in `dependencies/`: hidapi (hotplug build),
  libusb 1.0.27, mbedtls 3.2.1, PawnIO (`PawnIOLib.dll` plus the SMBus `.bin`
  modules), nlohmann json, hueplusplus, libe131, httplib, mdns, NVFC, AMD
  display-library, CRCpp, stb.
- PawnIO modules are loaded from the folder of the host .exe
  (`GetModuleFileNameA(NULL)`), so they ship next to `ZerkSense5.exe`.
- Not yet verified: whether any controller or `SuspendResume_Windows.cpp` uses
  Qt; which controller needs which library. The first build answers both.

## 2. Approach: build OpenRGB's device layer into a native DLL

```
native/
  OpenRGB/            OpenRGB source as a git submodule, pinned to a release tag
  zerkrgb/
    CMakeLists.txt    our build: OpenRGB core + all Controllers + i2c_smbus +
                      dependencies, without qt/ and startup/, into ZerkRgb.dll
    zerkrgb.cpp       our C API on top of ResourceManager (GPL-2.0)
    patches/          small patches to OpenRGB, if any are needed
  build.ps1           configures and builds with clang-cl, Ninja, Windows SDK
Core/Lighting/        C# side (P/Invoke, device model, effects)
UI/                   Lighting page
```

- **OpenRGB stays unmodified where possible.** Our own files sit next to it;
  any change goes into `patches/` and is reapplied on update (the same pattern
  as the SDK patches in the Dante's Inferno port). Updating OpenRGB means
  moving the submodule to the next tag and rebuilding.
- **C API (ours, small):**
  - `zrgb_init(config_dir)`, `zrgb_detect()`, `zrgb_detect_progress()`,
    `zrgb_shutdown()`
  - `zrgb_devices_json()`: every device with name, vendor, type, location,
    zones, LEDs, matrix maps and hardware modes, as JSON (OpenRGB already
    serialises controllers; C# reads it with System.Text.Json)
  - `zrgb_set_leds(device, colors, count)`, `zrgb_set_zone(...)`,
    `zrgb_set_mode(device, mode)`, `zrgb_custom_mode(device)`
  - a callback for "device list changed" (hotplug)
- **C#:** `Core/Lighting/OpenRgbNative.cs` (P/Invoke), `RgbDevice` model, the
  generalised `LightingEngine`, effects, profiles.

Compared with bundling OpenRGB.exe and talking to its SDK server, this keeps
one process, no Qt runtime (about 40 MB less) and full control over detection
and settings, at the cost of a native build step.

## 3. Things that need care

- **The DualSense.** OpenRGB has Sony DualSense and DualShock 4 controllers.
  They must be disabled in our build (detector settings or excluded from the
  build); otherwise OpenRGB would open the Bluetooth DualSense the bridge uses,
  and the virtual DualSense/DS4 we plug in. The lightbar stays ours.
- **Settings folder.** OpenRGB writes `OpenRGB.json` to `%APPDATA%\OpenRGB`.
  Ours goes to `%LOCALAPPDATA%\ZerkSense5\openrgb` so it never touches a real
  OpenRGB install's settings.
- **Detection runs in the background** (it takes seconds); the Lighting page
  shows progress. Never on the controller input path.
- **Static registration in a DLL** runs under the Windows loader lock. It only
  fills lists of functions, but this has to be confirmed in the first build;
  if it does more, registration moves into `zrgb_init`.
- **Hardware safety:** only live "direct/custom" modes; OpenRGB's SaveMode
  (writes to device flash) is never called. OpenRGB's own safety settings
  (HID safe mode, disabled-by-default detectors) are kept.
- **Vendor software** (G HUB, iCUE, Armoury Crate, Synapse, SignalRGB, a
  running OpenRGB) can fight over the same devices. The Lighting page detects
  and names them.
- **SMBus devices** (RAM, many motherboards, some GPUs) need PawnIO. Zerk Sense
  5 already runs as administrator; PawnIO is offered through the existing
  installer flow (official release, Authenticode checked), shared with the CPU
  temperature plan.
- **Licenses of bundled libraries** must each be checked before release:
  libusb (LGPL-2.1), hidapi, mbedtls (Apache-2.0 or GPL-2.0-or-later, used
  under GPL), httplib (MIT), and in particular **hueplusplus**, which may be
  LGPL-3.0 and so not combinable with GPL-2.0-only. If so, the Philips Hue
  controller is left out of our build. Every library goes into
  `THIRD_PARTY_NOTICES.md`, plus OpenRGB's own license and copyright.

## 4. Build and release impact

- Building Zerk Sense 5 now needs the native part first: LLVM (clang-cl),
  CMake, Ninja and the Windows SDK (all present on the dev machine).
  `dotnet build` copies `ZerkRgb.dll` and its dependencies from
  `native/bin`. Without a native build, Lighting is unavailable and the rest
  of the app works as before.
- Release zips gain `ZerkRgb.dll`, `libusb-1.0.dll`, `hidapi-hotplug.dll`,
  `PawnIOLib.dll` and the PawnIO `.bin` modules next to the exe. The
  single-file build must keep the `.bin` files outside the bundle.
- GPL source requirement: the submodule pins the exact OpenRGB source; our
  repo and tags cover the rest.
- A GitHub Actions job builds the native part for releases.

## 5. Lighting page

Name: **Lighting**, in the top bar between Controller and Settings.

- Status: detecting / number of devices / what's missing (PawnIO for RAM and
  motherboard SMBus) / conflicting software.
- Device list with icon by type, live colour preview, on/off, brightness.
- Per device: **our effects** or **the device's own effect** (OpenRGB exposes
  each device's hardware modes, with speed and colour where the device
  supports them).
- Our effects across all devices: static, breathing, rainbow wave, battery,
  audio reactive, game colour (mirrors the lightbar colour a game sets), off.
  The existing lightbar settings move here, and the DualSense lightbar is one
  device in the same list.
- Per-game lighting, with the same Default / this game / Use Default pattern as
  controller profiles.
- Exit behaviour: keep colours, turn off, or back to device effects.

## 6. Milestones

1. **Native build proof:** submodule at `release_1.1`, CMake build of the
   whole device layer without Qt, `ZerkRgb.dll` loads, a `--rgb` command
   lists the devices it detects on this PC and runs a short colour sweep.
   This answers the open questions (Qt use in controllers, library needs,
   loader lock, license list).
2. **C API and C# side:** device model, generalised lighting engine, DualSense
   lightbar as a device, OpenRGB's Sony controllers disabled, settings folder
   moved, hotplug.
3. **Lighting page:** devices, our effects, device effects, brightness, exit
   behaviour, status and warnings.
4. **Game-aware lighting:** per-game profiles, game colour sync, battery and
   audio effects on all devices.
5. **Release packaging:** native files in both zips, PawnIO offer, CI job,
   third-party notices.
6. **Spatial effects:** OpenRGB's matrix maps for per-key keyboards and
   desk-wide waves.
7. Optional: a switch to run OpenRGB's SDK server so other apps can use the
   devices too.

## Open decisions

- Pin to `release_1.1` (stable) or follow `master` (newest devices, less
  tested). Proposed: release tags.
- Adding the native build step changes how the project is built and released;
  this plan assumes that is accepted.
