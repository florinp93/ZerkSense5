# 7. Local performance sessions

Extends `Core/Performance` and milestone 7 (captures) of
`docs/performance-overlay-plan.md`. No second monitoring engine.

## Changes to the existing monitor (Proposed)

- `PerfMonitor` today starts ETW only while the overlay is visible. Recording
  needs it while a game runs. New rule: the ETW session runs when the overlay
  is visible **or** session recording is on (`Config.RecordSessions`, default
  on, local only) and a game is detected. Cost to measure in Phase 10: target
  < 0.3% CPU for the consumer at 240 fps.
- The ring buffer stays for the overlay. A `SessionRecorder` subscribes to the
  same `OnPresent` callback and folds each frame into running aggregates
  without storing every frame:
  - frame time histogram: 0.05 ms bins to 50 ms, 1 ms bins to 1000 ms, an
    overflow count (about 2,000 `int` bins, fixed memory) -> exact enough
    percentiles for 1% / 0.1% lows and median;
  - Welford mean/variance;
  - per-second FPS series (one `float` per second, 4 h = 57 KB);
  - stutter count (frame > 2.5x the rolling median of the last 60 frames and
    > 25 ms).
- Optional full-frame capture (`.csv`, the `--perf` format) only when the user
  asks for a capture.
- Sensor sampling once per second while recording: CPU %, RAM, and from
  milestone 3 the PDH GPU engine utilisation, dedicated VRAM (adapter and game
  process), and D3DKMT temperature where present.

## Excluding non-gameplay time

| Condition | Detection | Reliability |
| --- | --- | --- |
| Game not foreground | `GetForegroundWindow` PID ≠ game PID | reliable |
| Minimised / occluded | no presents for > 1 s, or `IsIconic` | reliable |
| Paused / menus / loading | not detectable in general | **not** reliable |
| Loading screens | heuristic: FPS pinned to a cap with < 5% GPU usage, or presents stall > 250 ms | heuristic only |

Reliable exclusions remove time from the active segment. Heuristic ones only
flag seconds (`flags` per second) and the summary is computed twice: all
active seconds and heuristic-filtered. The community submission uses the
all-active value unless the user marks the session as clean gameplay. Nothing
is claimed as "gameplay only" when only heuristics were used.

## Rendered vs displayed FPS

- Today: application presents = **rendered by the game** as seen through
  Present. In-game frame generation (DLSS FG, FSR FG) presents through the
  game and inflates this. Driver frame generation (AFMF, Smooth Motion) is not
  seen.
- Until milestone 8 (displayed frames, present mode, frame generation
  detection) exists, sessions record `frameGen = unknown` unless the config
  snapshot reports it, and `displayedFps = null`. The UI says "Displayed FPS
  not measured". No estimate is made.

## Segments

A session is split into segments when a verified change happens:

- configuration snapshot diff shows a changed Verified/Inferred concept and
  the change is confirmed by a file write timestamp during the session (files
  are watched with `FileSystemWatcher` on the resolved config files only);
- resolution or present mode change seen in ETW / window size;
- graphics API change (rare; translation layer reload).

A settings change only saved at exit is **not** applied to earlier segments.
If the game writes its config only on exit, the session's settings are the
pre-launch snapshot, flagged `settingsSource = beforeLaunch`, and the after
snapshot is kept separately.

## Data model

```
PerfSession
  id                ULID
  installationKey   library key
  releaseId         canonical release (nullable until confirmed)
  gameVersion       exe FileVersion / Steam buildid / emulator build
  startedAt, endedAt, activeSeconds
  hardwareProfileId → HardwareProfile
  driverVersion     GPU driver at session time
  api               GraphicsApi (+ translation layer)
  outputResolution  window client size in physical px
  renderResolution  nullable; from config (resolution × scale) or emulator
  upscaler, upscalerQuality, frameGen, rayTracing   from config snapshot; unknown allowed
  emulator          nullable: id, version, renderer, internalRes, speedLimit, frameskip, patches[]
  quality           { foregroundSeconds, excludedSeconds, heuristicFlags, frameCount, droppedEtwEvents }
  configBeforeId, configAfterId → ConfigSnapshot
  segments[]

PerfSegment
  index, startOffsetS, endOffsetS
  configSnapshotId
  frames, avgFps, medianFps, p1LowFps, p01LowFps, frameTimeP50/P90/P95/P99/P999 (ms)
  stutters, fpsSeries (float[]), frameTimeHistogram (compressed bins)
  cpuAvg, cpuP95, gpuAvg, gpuP95, vramAvgMb, vramPeakMb, ramAvgMb, ramPeakMb
  renderedFps (same as avgFps today), displayedFps (null until measured)
  emulationSpeedAvg (emulated only), intendedFps (emulated only)

ConfigSnapshot
  id, takenAt, phase (before|afterInit|after), packIds[], fingerprint, coverage
  settings[] : NormalizedSetting (no file contents, no paths outside the game root
               written as templates: "{localappdata}\\Game\\...")

HardwareProfile   (local; see 10 for the shared subset)
  id = SHA-256 of the canonical shared fields (local only, never uploaded)
  cpu { model, vendor, cores, threads, baseMhz }
  gpu { model, vendor, vramMb, isLaptop, pciDeviceId, subsysId }
  ramMb, ramType, ramMhz, board (local only), os build
  display at session time { width, height, refresh, hdr, vrr }
```

Definitions (one place, used everywhere and sent with submissions as
`metricsVersion = 1`):

- average FPS = frames / sum(frame times);
- 1% low = 1000 / P99 frame time; 0.1% low = 1000 / P99.9 frame time (the
  current `FrameStats` definition);
- median FPS = 1000 / P50 frame time.

## Emulation specifics

- Emulators expose speed and FPS differently. Adapters read what each offers:
  PCSX2/RPCS3/Dolphin/PPSSPP/Xenia window titles carry FPS/VPS/speed in known
  formats; RetroArch has a network command interface (`GET_STATUS`) when
  enabled. Where none exists, `emulationSpeed` stays null.
- `intendedFps`: per release from the knowledge pack (e.g. 30 for a 30 fps PS2
  game), else unknown. A session at intended FPS and ~100% speed is "full
  speed", never "underperforming".
- ETW presents from the emulator are host frames; they are recorded as
  `renderedFps` (host) and kept separate from native PC sessions.

## Storage and retention

- Stored through `LocalStore` ([02](02-architecture.md#local-persistence)).
- About 10-80 KB per session. Kept until the user deletes them; a setting caps
  history (default unlimited). Export per session as JSON.
- History is independent of community participation.

## Personal comparisons

Session detail offers compare with: previous session of the same release,
best session, any picked session. Differences shown per metric with the
config diff and driver/game version diff listed under it. Comparisons across
different `outputResolution`, `api` or emulator versions carry a warning line.
