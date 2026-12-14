# Phase 0: baseline and process model gate

Question: can the fullscreen hub run inside the elevated bridge process
(Option A) without hurting the controller path, or does it need its own
process (Option B, [02](02-architecture.md#process-model))?

## Method

`--hub-gate 30` (`UI/HubGate.cs`) in one process:

- A probe thread at `AboveNormal` (the BT read thread's priority) waits on a
  high-resolution waitable timer every 1 ms and records how late it woke. A
  thread returning from a native wait blocks while the GC has the runtime
  suspended, the same way the BT read thread does after `ReadFile` returns.
- Every GC is recorded: generation, blocking or background, pause time, peak
  heap, and its reason from the runtime's own `GCStart` events.
- Phase 1, idle: no window. Phase 2: a hub-like window on its own dispatcher
  thread with a 500-cover virtualised grid (7 columns, recycling, 150-entry
  thumbnail cache, decode at 300 px width on 4 workers) scrolling continuously
  at 900 px/s, a full-width background crossfading every 1.2 s (decoded at 1920
  px), and a focus scale animation every 140 ms. Real art: 300 Steam
  `library_600x900` covers and 40 `library_hero` images from this PC.
- Run as is (`ConcurrentGarbageCollection=false`, the shipped setting) and with
  `DOTNET_gcConcurrent=1`.

PC: the development machine, 2026-12-01, app version 0.11.0-alpha.2, with the
user's own Zerk Sense 5 running in the background as usual.

## Results

Probe lateness in microseconds. The timer's own granularity puts the median at
about 0.52 ms; what matters is the tail.

| GC mode | Phase | p99 | p99.9 | max | wakes > 1 ms late (of ~20,000) |
| --- | --- | --- | --- | --- | --- |
| blocking (shipped) | idle | 576 | 836 | 4,314 | 5 |
| blocking (shipped) | grid | 628 | 1,830 | 3,916 | 42 |
| concurrent | idle | 578 | 900 | 2,432 | 7 |
| concurrent | grid | 623 | 967 | 5,301 | 11 |

Garbage collections during the 30 s grid phase:

| GC mode | GCs | gen2 | blocking gen2 | background | forced | total pause | longest pause | peak heap |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| blocking (shipped) | 37 | 37 | 37 | 0 | 37 | 80.3 ms | 3.65 ms | 57 MB |
| concurrent | 31 | 28 | 0 | 28 | 28 | 23.2 ms | 5.12 ms | 78 MB |

An earlier run of each mode gave the same picture (blocking: 37 blocking gen2,
73 ms paused, 3.67 ms longest, 44 late wakes; concurrent: 27 background,
34.5 ms paused, 5.01 ms longest, 13 late wakes). Idle had no GCs in any run.

## Findings

1. **Almost every GC under load is forced, not caused by our allocations.**
   The managed heap stays under 80 MB. The collections come from WPF's
   bitmap memory-pressure handling, which forces a full collection as native
   image memory grows (about one per 0.8 s while covers decode). A real hub
   decodes covers all the time while browsing, so this cannot be designed
   away inside WPF by allocating less.
2. **With the shipped blocking GC, the hub turns every one of those into a
   full blocking gen2.** p99.9 lateness on the probe goes from 0.84 ms to
   1.83 ms, and late wakes grow eightfold. Pauses reach 3.7 ms.
3. **Concurrent GC helps but does not fix it.** Pause time drops by about
   two thirds and p99.9 returns to idle level, but background GCs still have
   short suspensions; the longest pause was 5.1 ms, above the 2 ms limit set
   in the plan. Switching the whole app to concurrent GC also changes the
   bridge's behaviour when the hub is not used, which is not justified by
   this test alone.

## Decision

The gate in [02](02-architecture.md#gate-before-choosing) says Option B is
required if any GC pause exceeds 2 ms. Both modes exceed it. **The fullscreen
hub runs in its own non-elevated process (Option B).** The bridge keeps its
current GC settings, and its heap stays free of artwork.

The desktop window is unchanged: it already shows covers in the bridge
process. The same mechanism applies to it at a smaller scale (fewer, smaller
images, only while the window is open). That is worth one `--latency --load`
style check on real hardware later, but it is outside this phase.

## Still to run on real hardware

The probe stands in for the BT read thread. The direct measurement needs the
paired DualSense, an admin terminal and the app closed:

```powershell
dotnet bin\Release\net8.0-windows\ZerkSense5.dll --latency 60
```

```powershell
dotnet bin\Release\net8.0-windows\ZerkSense5.dll --latency 60 --load
```

Compare the "added" p99/max and the "virtual out" jitter between the two
reports. If `--load` adds noticeably more, that confirms the decision with the
real input path; if it does not, Option B still stands for the crash
isolation and elevation reasons in [02](02-architecture.md#process-model).

## Local store

Not decided by this gate; still open in the README (SQLite package or
file-based store).
