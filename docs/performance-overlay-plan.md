# Performance overlay: research and plan

Goal: an in-app performance overlay with FPS always available and every other
metric switchable, covering what RTSS/Afterburner show, configured inside Zerk
Sense 5. The same data feeds recorded captures that can later be shared, so
users can compare expected performance on similar hardware.

## 1. How frame data is collected

Two ways exist.

| | ETW (PresentMon approach) | Injection (RTSS approach) |
| --- | --- | --- |
| How | Windows emits an event for every Present call; a real-time trace session reads them | Hook `Present` inside the game process and draw into the game's own frame |
| APIs covered | DX9-12, Vulkan, OpenGL (via DxgKrnl events) | Each API hooked separately |
| Anti-cheat | Nothing touches the game | Hooks can trip EAC/BattlEye/Vanguard unless whitelisted |
| Crash risk to the game | None | Real |
| Exclusive fullscreen | Data still collected | Can draw over it |
| Needs | Admin or Performance Log Users (the app already runs elevated) | DLL per architecture, per-API renderer |

**Decision: ETW.** It fits "games stay in charge", needs no code in the game,
and the app is already elevated. Injection was out of scope; it is now planned
as an addition for games cleared as single player without anti-cheat, see
`injected-overlay-plan.md`. Frame data stays on ETW.

Providers to enable (verify GUIDs and event IDs against PresentMon's
`PresentData/` source, which is MIT-licensed by Intel):

- `Microsoft-Windows-DXGI`: Present start/stop for DX10-12.
- `Microsoft-Windows-D3D9`: Present start/stop for DX9.
- `Microsoft-Windows-DxgKrnl`: kernel present, flip and blit events. Covers
  Vulkan and OpenGL, and tells how the frame reached the screen.
- `Microsoft-Windows-Win32k` and `Microsoft-Windows-Dwm-Core`: composition
  tokens, needed to know whether a frame was displayed or dropped.

Two stages:

1. **Application frames** (what RTSS shows): time between Present calls per
   process. Gives FPS, frame time, 1% / 0.1% lows, frame time graph. Small
   consumer: DXGI + D3D9 + DxgKrnl present events, filtered by the game's PID
   from `GameDetector`.
2. **Displayed frames** (PresentMon 2 metrics): present mode (independent flip
   vs composed), displayed vs dropped frames, display latency, GPU busy. This
   needs a C# port of the relevant parts of PresentMon's trace consumer. Larger
   job, done after the overlay ships.

Implementation without packages: P/Invoke `StartTrace`, `EnableTraceEx2`,
`OpenTrace`, `ProcessTrace`, `ControlTrace` (advapi32). One named session
(`ZerkSense5 Frames`). Stop a leftover session with the same name at start,
because ETW sessions outlive a crashed process. The session only runs while the
overlay is visible or a capture is recording.

Known gaps, the same as RTSS/PresentMon:

- Driver-level frame generation (AMD AFMF, NVIDIA Smooth Motion) does not go
  through the game's Present calls, so those frames are not counted.
- In-game frame generation (DLSS FG, FSR FG) does present through the game and
  is counted. Telling generated from rendered frames is a stage 2 item.

## 2. Hardware sensors

Vendor-neutral first, vendor APIs on top. All P/Invoke into DLLs that ship with
Windows or the GPU driver; nothing to bundle.

| Metric | Source | Notes |
| --- | --- | --- |
| CPU usage, total and per core | PDH `\Processor Information(*)\% Processor Utility` | Same numbers as Task Manager |
| CPU clock | PDH `% Processor Performance` x base clock | Task Manager's method; no driver |
| Game process CPU and RAM | Process times, working set | |
| System RAM used | `GlobalMemoryStatusEx` | |
| GPU usage, per engine and per process | PDH `\GPU Engine(*)\Utilization Percentage` | Any vendor |
| VRAM, total and game's own | PDH `GPU Adapter Memory`, `GPU Process Memory` | Any vendor |
| GPU temperature, fan, memory clock, power | `D3DKMTQueryAdapterInfo` adapter perf data (WDDM 2.4+) | What Task Manager uses; check which fields each vendor fills |
| GPU core clock, hotspot, power in watts, fan % (NVIDIA) | NVML (`nvml.dll`, installed with the driver) | Documented C API |
| Same (AMD) | ADLX (installed with Adrenalin) | C interfaces with vtables; needs hand-written function pointer bindings |
| Same (Intel Arc) | IGCL (`ControlLib.dll`) | C API |
| CPU temperature, CPU package power | Needs a kernel driver to read MSRs | See decision below |
| Laptop / handheld battery | `GetSystemPowerStatus` | |
| Controller battery | Already in `BridgeService` | |

CPU temperature and CPU package power (decided): **support both a driver of our
own and external tools, and let the user install whichever they prefer.** Any
CPU temperature reading needs a kernel driver; Windows' ACPI thermal zone is
not the real CPU temperature on most PCs. Never ship WinRing0.

Sources, in the order used when several are available (the user can pick one in
settings):

1. **PawnIO** (driver used directly by Zerk Sense 5).
2. **HWiNFO** (its own driver, while it runs).
3. **LibreHardwareMonitor** (uses PawnIO itself, while it runs).

HWiNFO and LibreHardwareMonitor also provide motherboard, fan and memory
sensors that PawnIO alone does not, so they stay useful when PawnIO is in use.

### PawnIO

- Installed from the official `namazso/PawnIO.Setup` GitHub releases through
  `DependencyInstaller`, Authenticode checked, same flow as usbip-win2 and
  HidHide. Detected through its service registry key.
- PawnIO runs small signed modules; reading the CPU means loading the right
  module and calling it:
  - Intel: MSR reads (`IA32_PACKAGE_THERM_STATUS`, `TEMPERATURE_TARGET`,
    `MSR_PKG_ENERGY_STATUS` for power).
  - AMD Ryzen: SMN reads (Tctl/Tdie offsets per family, RAPL energy MSR for
    power), per CPU generation.
- Check the PawnIO modules' license before bundling the module binaries; if
  they cannot be bundled, download them with the same verification.
- CPU coverage is limited to the families tested; others fall back to HWiNFO or
  LibreHardwareMonitor and say so.

### HWiNFO

- Install: download the official installer, check that it is signed by
  HWiNFO's publisher, run it with the user's OK. If the download location or
  signer cannot be checked reliably, open the official download page instead.
  Detected through its uninstall registry entry or a running `HWiNFO64.exe`.
- Read its shared memory (`Global\HWiNFO_SENS_SM2`, documented
  layout of sensor and reading records). The user turns on "Shared Memory
  Support" in HWiNFO. The free version switches it off after 12 hours; detect
  that and say so in the overlay settings ("HWiNFO stopped sharing sensors").

### LibreHardwareMonitor

- Releases are an unsigned zip on GitHub, which cannot pass the Authenticode
  check, so the app opens the official release page rather than installing it.
  Detected through a running `LibreHardwareMonitor.exe`.
- Read `data.json` from its built-in web server (default
  `http://localhost:8085`, user turns it on). Its WMI provider would need the
  `System.Management` package, which the no-new-packages rule rules out.

### Shared rules

- External tools: match sensors by name ("CPU Package", "Core Max", "CPU
  Package Power"), with a manual pick in settings when the guess is wrong.
- They can also fill gaps the GPU APIs leave (for example a GPU hotspot the
  driver API does not report). Driver APIs stay the first choice for GPU data.
- A "CPU sensors" screen in the performance settings shows each source as
  installed / running / not installed, with Install or Open download page next
  to the ones that are missing, and which source is in use.
- When no source is available, CPU temperature and CPU power are hidden from
  the metric list with a short line pointing to that screen.
- Captures record which source produced CPU temperature, since tools can
  differ by a few degrees.

## 3. Drawing the overlay

A new `PerfOverlayWindow`, separate from the game-start overlay, using the same
click-through styles (`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE |
WS_EX_TOOLWINDOW`), placed on the game's monitor via `GameDetector.MonitorOf`.

- Works over windowed, borderless and flip-model fullscreen (most DX12/Vulkan
  games and DX11 games under fullscreen optimizations).
- Does not show over true exclusive fullscreen (existing known limitation).
  Frame data is still recorded there.
- Risk: a topmost window over a game can stop Windows from using independent
  flip and force composition, adding latency. Stage 2 reports the present mode,
  so this is measured rather than guessed. If it costs latency, look at
  smaller windows, hiding the graph, or Game Bar-style alternatives.
- Text updates 2-4 times a second; the frame time graph about 30 times a second,
  drawn into one `WriteableBitmap`. Target: overlay plus sensors below 0.5%
  CPU, measured with the overlay's own counters.

## 4. Detail levels and settings

Presets that fill a metric list; every metric can still be switched on or off.

| Level | Shows |
| --- | --- |
| Off | Nothing |
| FPS | FPS |
| Basic | FPS, frame time, 1% low |
| Standard | Basic + CPU and GPU usage, GPU temperature, VRAM, RAM |
| Full | Standard + per-core usage, clocks, power, fan, 0.1% low, frame time graph |
| Custom | Any metric list |

Settings: position (corner), scale, opacity, horizontal or vertical layout,
units, toggle hotkey. A new `BindingAction` (show/hide, next level) so a
controller combo can drive it.

Config follows the existing rules:

- New `Config` properties with safe defaults (overlay off), clamped in
  `Validate()`.
- Metrics stored as a list of stable string IDs (`"fps"`, `"gpu.temp"`), so
  adding metrics never breaks old `config.json` files.
- Per-game override as a nullable `GameProfile` property read through
  `Config.Now`, shown in the profile list with "changed from Default".

## 5. Captures (groundwork for sharing)

- Start/stop by hotkey or controller combo, or record the whole game session.
- Store per-frame records (timestamp, frame time) and once-a-second sensor
  samples in `%LOCALAPPDATA%\ZerkSense5\captures\`. An hour at 144 FPS is about
  8 MB.
- Summary per capture: average and median FPS, 1% and 0.1% lows, stutter
  count, duration, average CPU/GPU usage, peak temperatures.
- One definition of 1% low, written down and used everywhere. Proposed: FPS at
  the 99th percentile frame time. Tools disagree on this, so shared results only
  compare when everyone uses the same one.
- Hardware snapshot: CPU model and core count, GPU model and driver version,
  RAM size and speed, OS build, display resolution and refresh rate, game
  resolution, game version (exe version or Steam build ID).
- Graphics settings cannot be read reliably, so the user tags the preset and
  upscaler when saving a capture.
- No user names, serial numbers or machine IDs in the snapshot. Uploading is a
  later feature and always shows the user what will be sent first.

## 6. Code layout

```
Core/Performance/        namespace ZerkSense5.Performance
  EtwSession.cs          P/Invoke trace session
  FrameTracker.cs        present events per PID, ring buffer, stats
  FrameStats.cs          FPS, percentiles, lows
  Sensors/Pdh.cs         CPU, GPU engine, VRAM counters
  Sensors/D3dkmt.cs      adapter perf data
  Sensors/Nvml.cs, Adlx.cs, Igcl.cs
  Sensors/PawnIo.cs      driver access, Intel and AMD CPU readers
  Sensors/HwInfo.cs      HWiNFO shared memory
  Sensors/Lhm.cs         LibreHardwareMonitor web server
  PerfMonitor.cs         owns the above, publishes snapshots
  Capture.cs             recording and summaries
  HardwareInfo.cs        snapshot for captures
UI/PerfOverlayWindow.xaml(.cs)
UI/MainViewModel.Performance.cs
```

Threads: the ETW consumer and sensor poller run at normal or below-normal
priority, never above the Bluetooth or haptics threads, and never touch the
input path. Snapshots reach the UI with `Dispatcher.BeginInvoke` as elsewhere.

New command-line mode `--perf [pid|name] [seconds]` prints FPS and frame times
to the console, used to check results against PresentMon and RTSS. `--demo`
gets fake performance data so `--snapshots` can show the overlay.

## 7. Milestones

Status: milestone 1 written (`--perf`), milestone 2 written together with the
settings part of milestone 6 (presets, per-reading switches, position, layout,
size, background, live preview) and CPU usage and memory from milestone 3.
Per-game overrides are still open. Neither has been checked against
PresentMon in real games yet.

1. ETW frame tracker and `--perf`. Check against PresentMon on DX9, DX11,
   DX12, Vulkan and OpenGL games, in windowed, borderless and exclusive modes.
2. Overlay window with FPS and frame time, hotkey, config.
3. Vendor-neutral sensors (PDH, D3DKMT, memory).
4. NVML, ADLX, IGCL for GPU details.
5. CPU sensors: HWiNFO and LibreHardwareMonitor readers first (smaller), then
   PawnIO with Intel and AMD readers, then the CPU sensors screen with
   install / download options.
6. Detail levels, per-metric switches, per-game override, controller binding,
   Settings screen.
7. Captures, hardware snapshot, local results list.
8. Stage 2 frame metrics (present mode, displayed frames, latency, GPU busy).
9. Sharing (backend, schema, review before upload): planned separately.

Everything from milestone 1 onward needs checking in real games on the user's
hardware; `--perf` against PresentMon is the reference.

## Open decisions

- No new NuGet packages assumed (own ETW and sensor bindings). The alternatives
  would be `Microsoft.Diagnostics.Tracing.TraceEvent` and
  `LibreHardwareMonitorLib` (MPL 2.0, needs PawnIO).
- 1% low definition. Milestone 1 uses FPS at the 99th / 99.9th percentile
  frame time (`FrameStats`); confirm before captures are shared.
- PawnIO module license (bundle or download).
