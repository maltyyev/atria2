# Performance checks

[Current plan](OptimizationPlan.md) · [Response probe](#build-44-manual-response-probe) · [Manual battles](#build-43-manual-battles) · [Stage 7 results](#build-43-iphone-transfer-results) · [Transfer design](#stage-7-b-transfer-probe) · [Stage 6 profile](#stage-6-whole-game-profile) · [Profiling protocol](Profiling.md) · [Rendering experiments](RenderingPlan.md) · [PC combat](#combat) · [iPhone](#iphone) · [Clock experiments](#combat-clock-experiment-after-ios-build-31) · [Build 33 B](#iphone-16-build-33-five-consecutive-b-trials)

This is a chronological measurement log. Read each result with its build, scenario, units and instrumentation. The [acceptance criteria](OptimizationPlan.md#как-принимаем-изменения) describe future checks. A measured frame submission, a simulation step and an iteration of the old outer loop count different work.

## Combat

From the repository root in PowerShell, run the Release build with the original game data.

```powershell
dotnet build Tests/Windows/Atria.Tests.csproj -c Release -m:1
$actual = dotnet Tests/Windows/bin/Release/net10.0/Atria.Tests.dll Assets/Game --combat-baseline
if ($LASTEXITCODE) { throw "The encounter check failed." }
Compare-Object (Get-Content Tests/Core/Combat/SBATTL02.baseline.csv) $actual -SyncWindow 0
```

The reference uses Core at `94bb7e7`, 15 simulated seconds per run, both starting heroes and one initial scan code 30. Each replay starts with a fresh encounter. The first seven rows cover repeatability, additional cached presents and two deliberate changes to the frequency of actor updates. The last 100 rows vary the encounter seed from 1 to 100 with one update opportunity per millisecond. This workload measures early damage and timing. It ends before a win rate can be measured.

Each row records net HP decreases observed after each pass. It also includes SHA-256 of all composed 16-bit frames and a separate digest of sampled combat state at each logical frame. The state digest includes time, actor index, HP, displayed HP, mana, position, motion, action flags, activity, target and random state. Compare each seed individually. Investigate any differences under identical inputs and clocks, even if the averages match. Do not use the wall time of hashing as a gameplay performance measurement.

## iPhone

The [iPhone 16 trace](Ios/iPhone16.baseline.csv) comes from build 11, iOS 27.2.1, with diagnostics at `bd30098`. The session lasted 453.883 seconds. The log covers 443.62 seconds across 61 windows. The remaining time includes startup, short scene changes and the first frame of each window. Indices 16, 30 and 40 are the transitions before party selection. The active battles follow selection and end at experience allocation. Both dialogue and exploration in the village use the same town label.

| Scene | Sample seconds | Fresh frames/s | Metal completions/s | CPU seconds per 100 s | Intervals over 50 ms | Longest interval, ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Main menu | 33.74 | 59.67 | 59.96 | 61.72 | 1 | 66.08 |
| Village including dialogue | 116.13 | 59.72 | 60.08 | 53.17 | 5 | 84.33 |
| World | 31.12 | 59.22 | 60.06 | 31.60 | 0 | 49.89 |
| Inn | 19.24 | 57.69 | 60.02 | 32.36 | 2 | 50.20 |
| Battle 1 | 78.24 | 36.29 | 59.73 | 88.78 | 92 | 226.20 |
| Battle 2 | 55.89 | 36.02 | 59.64 | 87.54 | 76 | 174.21 |
| Battle 3 | 68.20 | 35.02 | 59.53 | 82.95 | 97 | 237.73 |

Peak RSS reached 380 MiB. All samples reported thermal state 0. The peak increased during resource loads. Use several repeated scene cycles to assess retention. Compare active scenes by elapsed time and long frames. For static content compare CPU time and redundant submissions, and check response to input separately.

From build 36 until optimization is complete, every iPhone build includes diagnostics. `Build/Ios/Compile-Object.ps1` sets `ATRIA_FRAME_STATS=1` for the managed build and `Build/Ios/Build-Host.sh` sets it for Swift. No shell setup is required. `Build/Ios/Verify-App.py` checks that both diagnostic commands are present on both sides of the bridge before installation. Remove these two build settings and the matching verification together when retiring the diagnostics. Windows and Xbox builds keep their own settings.

Use the same phone, power mode, brightness, charging state, starting temperature and scene for both runs. Keep a scene open for at least three full ten-second windows. Compare the main menu, the first conversation in the mercenary village, the idle river, world travel and active combat separately.

Read the latest host log with `Build/Ios/Read-Logs.py`. Each `FrameStats` line gives elapsed milliseconds, completed Metal submissions, distinct Core frame sequences, skipped sequence numbers and intervals between completions for fresh frames. A new sequence can contain the same pixels. These are submission measurements, not display scanout times. The first frame starts the clock. Scene changes, resizes and suspension split windows, and samples shorter than one second are omitted.

Use `1000 * new / ms` for the fresh frame rate. Compare median, p95, p99, maximum and counts above 50 ms alongside CPU time per elapsed second. Peak RSS is a process high-water mark. Use a memory profiler to investigate retained allocations. Thermal state and CPU time alone cannot establish battery savings. Measure discharge separately with the cable disconnected and a repeatable workload.

### Build 12 checks

Build 12 adds `polls`, the number of draw callbacks sampled while a texture was available. Input and native UI updates run before the frame reuse check. A static menu can report zero submissions while still receiving about 60 polls per second. Confirm selection, confirmation, cancellation, language changes, rotation and resume all repaint the correct view. Time between intentional screen changes includes the player's idle time.

The Windows-hosted mobile probe measured 11,120,440 bytes allocated across 10,000 unchanged combat overlay updates before caching and 440 bytes after caching. The allocation counter covers only the thread publishing snapshots. This test excludes Metal, audio and the rest of combat.

In a three-second managed idle test, the consumer saw one sequence across 180 polls after warmup. Check the physical device log separately. Compare per-battle opportunity counts against logical frames as well as wall-clock duration. Faster polling can change the number of actor updates in a real fight even when the controlled replay matches.

The [build 12 trace](Ios/iPhone16.build12.csv) covers the same phone at `c454eb4`. The table includes only uninterrupted menu windows, and excludes the transition and selection before each battle. The player stood still in the village **after battle 1** in windows 24–26. The closest reference in build 11 is windows 10–12 before entering the inn. The town label alone cannot confirm identical activity.

| Scene | Sample seconds | Fresh frames/s | Metal completions/s | CPU seconds per 100 s | Intervals over 50 ms | Longest interval, ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Idle menu | 30.01 | 0 | 0 | 3.83 | 0 | — |
| Village | 30.02 | 60.10 | 60.10 | 66.17 | 0 | 18.71 |
| World | 23.86 | 59.00 | 59.00 | 30.62 | 1 | 50.04 |
| Battle 1 | 86.73 | 35.63 | 35.64 | 84.72 | 148 | 379.63 |
| Battle 2 | 53.78 | 35.40 | 35.42 | 84.78 | 86 | 183.22 |
| Battle 3 | 73.80 | 35.84 | 35.84 | 85.61 | 107 | 241.86 |

Idle menu CPU time dropped from 62.16 seconds per 100 seconds in build 11 windows 1–2 to 3.83 with 60.11 polls per second. Across the three fights, fresh frames/s changed from 35.78 to 35.65 and intervals over 50 ms per minute rose from 78.59 to 95.47. The threshold includes samples near three display periods. The fights used live input and differed in length. The diagnostic summaries recorded 46,910,331 opportunities across 7,413 logical frames in build 11 and 65,150,650 across 7,804 in build 12. Recheck cadence before changing the loop.

Build 12 stopped on suspension during selection for the fourth fight. The system report recorded RUNNINGBOARD 0xDEAD10CC. Test suspension both in a quiet scene and in party selection, then verify the same host log records reactivation and the same party is still selected.

### Build 13 checks

After launch, check `ios-session.log` for `Managed advisory locks disabled: True`. The iOS NativeAOT host sets `System.IO.DisableFileLocking` at startup because .NET keeps resource archives and the session log open across suspension. Recheck the same session after returning from the Home Screen. Verify the latest autosave still loads.

In a separate uninterrupted fight, finish the battle and read both `CombatStats` lines. These measure the gap between completed logical frames on the game thread. The first frame establishes the reference. Repeated presents of cached frames are excluded. The `hpLoss` group includes frames where any actor's HP fell since the preceding frame. Multiple hits may share a frame, and recovery can mask a decrease.

Compare `over50 / frames` for each group. Among the gaps over 50 ms, `slowAudioOver10` counts those with over 10 ms of synchronous battle sound work. `slowDrawOver25` counts those with over 25 ms spent composing and handing off the frame, excluding sound calls. `slowGc` counts gaps spanning a generation 0 collection. These counts can overlap. Maxima are independent, and `soundId` identifies the longest individual sound call. Compare with the Swift trace separately. Suspend, pause and resume outside the measurement fight.

Build 13 on the iPhone 16 kept the same process on two returns from party selection. Both returned to an active application without any subsequent frame samples. A separate uninterrupted world encounter finished in 759 logical frames with 44 XP and 4 gold. Two full Metal windows covered 20.014 seconds and 734 fresh frames. These short samples are specific to that encounter.

| Managed interval | Frames | Over 50 ms | Slow with audio over 10 ms | Slow with draw over 25 ms | Slow with GC | Longest interval, ms | Max audio, ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| HP loss | 21 | 14 | 14 | 0 | 4 | 158 | 135 |
| Other | 737 | 5 | 5 | 0 | 2 | 106 | 77 |

### Build 14 checks

1. On party selection, switch to the Home Screen for at least ten seconds and return twice. Check that input and frame polling resume in the same session, including when an audio interruption begins without a matching end notification. Check music separately after an interruption ends.
2. Finish a fight without interruptions. Check that the sounds accompany the hits, the music continues, and no effects linger beyond the scene. Check the host log for effect decode or playback errors.
3. Compare both groups above and the Metal windows. Starting with build 14, synchronous effect time covers command submission and copying the first WAV for each voice. Playback runs on its own queue. Low submission times alone cannot establish audio latency or correct playback.

#### iPhone 16 observations, December 14

On iOS 27.2.1, one build 14 session resumed three times during combat and once on the world map. Each return produced new frames. The player confirmed that controls and sound worked. The host log contained no playback errors. Both battle autosaves succeeded. The fight awarded 44 XP and 4 gold. These were short interruptions of about two seconds each. A longer suspension during party selection remains a separate test.

| Measurement | Build 13 | Build 14 |
| --- | ---: | ---: |
| HP loss intervals over 50 ms | 14 of 21 | 0 of 25 |
| Longest HP loss interval, whole ms | 158 | 25 |
| Max synchronous audio work on HP loss, ms | 135 | <1 |
| Active combat sampled by Metal, seconds | 20.014 | 31.229 |
| Fresh frames | 734 | 1,245 |
| Fresh frames per second | 36.67 | 39.87 |
| Metal intervals over 50 ms | 24 | 3 |
| Longest Metal interval, ms | 151.19 | 62.78 |
| Process CPU seconds per 100 active seconds | 88.95 | 100.90 |

The managed timer spans suspension. Its longest interval outside HP loss was 3,262 ms in the interrupted run. Use the five active Metal windows for build 14 and the two post-selection combat windows for build 13. These exclude time in the background. CPU time covers all process threads and can exceed 100 seconds per 100 seconds elapsed. Repeat uninterrupted fights under matched conditions before attributing the CPU increase to a specific change or drawing conclusions about battery life.

### Build 15 checks

Build 14 delivered 8.7% more fresh frames per second than build 13. Process CPU time per fresh frame rose from 24.25 to 25.31 ms. The build 14 combat loop ran 11,626,469 passes for 1,251 logical frames. The render deadline limits drawing to one frame per 25 ms at normal speed. The game can process input, AI and hits again before that deadline.

Metal polls at 60 Hz. An extra poll of the previous frame could leave the presenter's event signalled. The next publication then returned immediately. Build 15 clears that signal under the frame lock before allowing the next poll. The existing 17 ms timeout still applies when polling stops. The mobile transport test issues repeated polls before publication with no subsequent consumer. It reproduced the failure on the old presenter.

On Windows, a local harness ran SBATTL02 with seed 123, the two starting heroes, one opening input and silent audio. A second thread polled the iOS presenter at 60 Hz. Three six-second samples per implementation included CPU time for both threads. These figures describe the harness only.

| Presenter | Fresh frames received | Publications under 1 ms | Process CPU seconds per 100 s |
| --- | ---: | ---: | ---: |
| Build 14 | 708 of 710 | 705 of 710 | 100.36 |
| Build 15 | 720 of 720 | 8 of 720 | 62.38 |

The 107 reference rows matched. A separate fixed-clock replay through both iOS presenters matched the seed 123 reference for 601 frames, both digests, team damage and 17,228 random calls. Live timing changes the number of actor passes and can change individual outcomes.

On the iPhone 16, build 15 completed an uninterrupted world encounter. Three active windows totalled 29.933 s, 1,195 fresh frames and 20.325 CPU seconds. This gives 39.92 fresh frames/s and 67.90 CPU seconds per 100 s. Metal recorded one interval over 50 ms. All 24 managed HP loss intervals were 33 ms or shorter. The draw timer includes time waiting for the display.

### Build 16 checks

A separate timing experiment used the same SBATTL02 opening for 20 seeds at 372 passes per simulated millisecond, close to build 14's average. After a frame at time t, a simulated wait of W ms skipped the remaining passes at t and resumed at t + W. All three schedules produced 601 frames over 15 simulated seconds.

| Simulated wait after alternating frames | First damage, ms | Mean party HP lost | Mean enemy HP lost |
| --- | ---: | ---: | ---: |
| None | 1,100 | 6.85 | 27.65 |
| 4 and 12 ms | 1,150 | 7.50 | 25.15 |
| 8 and 16 ms | 1,175 | 5.35 | 27.80 |

Each delayed animation step can move the next deadline because the actor schedules it from the time it actually advances. Build 16 bounds the display wait by the nearest active animation or jump update, with one millisecond for clock rounding. Only the iOS presenter requests this budget. The combat loop clears the callback before experience allocation, including on exceptional exit.

To probe sensitivity, vary the wait between two values on consecutive frames. For seed 1, test 1 and 372 passes per millisecond with pairs (0,4), (1,5), (2,6), (3,7), (4,8), (5,5), (6,6), (7,7), (8,8), (5,13), (1,9), (3,11), (6,14), (7,15) and (9,17). With the wait budget all 30 runs recorded first damage at 1,100 ms. These short trials cover the opening hit. They cannot establish win rates or identical live outcomes.

Use post-selection combat windows on the same iPhone. Sum CPU time, fresh frames and elapsed time separately before calculating rates. Check for skipped frames, late hits, delayed input, sound errors and slow HP loss frames. Check the menu, exploration and resuming play separately because they share the presenter.

The Windows harness repeated the six-second trials in the order 14, 16, 16, 14, 14, 16. The build 16 presenter used the live encounter's wait budget. Both presenters also matched the 601-frame fixed-clock reference. The harness uses a software consumer and silent audio. It cannot measure iPhone battery use.

| Presenter | Received / published | Fresh frames/s | Process CPU seconds per 100 s |
| --- | ---: | ---: | ---: |
| Build 14 | 699 / 710 | 38.81 | 96.21 |
| Build 16 | 719 / 720 | 39.94 | 72.03 |

#### iPhone 16 observations, December 15

Compare the three `battle1` windows in each trace. Each run covered one uninterrupted world encounter on iOS 27.2.1. The player selected the party and finished the fight. Both saves before and after each encounter succeeded. Each fight awarded 44 XP and 4 gold.

| Active combat | [Build 15](Ios/iPhone16.build15.csv) | [Build 16](Ios/iPhone16.build16.csv) |
| --- | ---: | ---: |
| Sampled seconds | 29.933 | 27.740 |
| Fresh frames | 1,195 | 1,104 |
| Fresh frames/s | 39.92 | 39.80 |
| Process CPU seconds | 20.325 | 21.487 |
| CPU seconds per 100 active seconds | 67.90 | 77.46 |
| CPU ms per fresh frame | 17.01 | 19.46 |
| Skipped frame sequences | 2 | 5 |
| Metal intervals over 50 ms | 1 | 3 |
| Longest Metal interval, ms | 57.56 | 68.83 |
| Managed HP loss intervals over 50 ms | 0 of 24 | 0 of 22 |
| Longest managed HP loss interval, whole ms | 33 | 43 |
| Combat passes / logical frames | 8,708,929 / 1,199 | 8,863,988 / 1,111 |
| Passes per logical frame | 7,263 | 7,978 |

Build 16 used 9.56 more CPU seconds per 100 seconds than build 15. Each build 16 window exceeded the busiest build 15 window. The tighter wait bound can let the loop run more often. Passes per logical frame rose 9.8%. The logs lack actual wait durations and per-stage CPU costs, so the share attributable to the wait policy remains unknown.

All three long intervals in build 16 were observed between fresh Metal completions. Neither managed group recorded an interval over 50 ms. Check presentation timing separately from hit processing. The measurements cover different live inputs and one fight per build. Retain the deadline guard while investigating the extra work.

### Build 17 combat profile

Build 17 adds stage timers to the build 16 loop when `ATRIA_FRAME_STATS=1`. The [iPhone 16 trace](Ios/iPhone16.build17.csv) contains a 38.487 s encounter with 1,538 fresh Metal frames (39.96/s), 30.418 process CPU seconds (79.03% of one core) and one Metal interval over 50 ms. All 30 managed HP loss intervals took at most 35 ms. Build 16 measured 77.46% in a different fight. One live run per build cannot isolate diagnostic overhead.

The game thread took a timestamp at each stage of one in 257 passes. This odd stride samples both phases of the music controller. Each percentage below uses the sum of sampled stage durations. These elapsed times include timestamp costs, synchronization and scheduling. The CPU column in the trace covers the entire process. Drawing and waits are measured separately.

| Stage | Sampled µs | Share |
| --- | ---: | ---: |
| Window pump, device polling, input routing and UI snapshot | 48,925 | 42.16% |
| Focus and combat controls | 5,024 | 4.33% |
| Music | 10,304 | 8.88% |
| Clock and status expiry | 5,791 | 4.99% |
| Scheduled input | 8,350 | 7.20% |
| Actor updates including AI and animation | 33,536 | 28.90% |
| Hit checks | 4,113 | 3.54% |

There were 12,670,850 passes for 1,541 logical frames. Of 49,303 samples, 49,172 shared the preceding millisecond. Actor updates ran in 46,766 samples and advanced the random stream in 29,510. Magic suppresses actor and hit work. Even before an attack becomes eligible, a moving bandit can draw a random number. Pending waves and displayed HP also depend on pass count.

Composition took 115,675 µs. Presentation took 9,422,209 µs including 8,740,505 µs waiting for the consumer. Of 1,541 waits, 149 had zero budget and 520 reached their timeout. The total requested budget was 12,786 ms. The remaining presentation time includes overlay rendering, conversion and copying.

### Reducing redundant work

The input router compares physical states after polling the devices. It processes edges when a state changed or a down/up tap was recorded. Scheduled scan codes need expiry work only after ordinary taps. The music controller reads the transport state once on its active phase.

On iOS the loop checks for idle time once after the first non-rendering pass following a new frame. This gives queued inputs a chance to run after presentation. Global magic suspends actor and hit processing. Otherwise the loop stays active for AI decisions, movement, chains, jumps, spawns, pending hits and falling HP bars. During a quiet animation it can wait up to 17 ms, leaving one clock tick before the earliest frame, animation, recovery or status deadline. New input, focus loss and shutdown signal the waiting thread. Windows and Xbox retain their existing scheduling.

The standard combat baseline now also simulates idle waits for seed 123, verifies that it skipped opportunities and compares both digests, damage, first damage time and random calls. This check runs without adding rows to the CSV.

On Windows a separate harness drove SBATTL02, both starting heroes, seed 123, 320 passes per simulated ms for 5 s. It used MobileWindow, InputRouter, scheduled scan codes, silent audio and touch attacks at 2, 1371, 2940 and 3767 ms. The mean CPU time of two fully polled runs at 1.6 million passes fell from 6.20 to 2.91 s with the input changes. A real-time loop can spend that saving on more passes.

Simulating the additional wait reduced 1,600,000 passes to 1,453,174. All 200 frames and sampled states matched, including first damage at 1,575 ms and 1,891,567 random calls. Limiting the entire loop to one pass per ms changed the digest and left 7,594 calls. A further 20 seeds at 12 passes per ms over 7.5 s matched all 6,000 frames and sampled states with 1,690,920 of 1,800,000 passes.

The original opening input at one pass per ms over 15 s matched both reference digests, first damage, damage to each team and random calls for seeds 1–100 and 123. This simulation skipped 201,952 of 1,515,101 opportunities (13.33%). The normal CSV check exercises the additional wait for seed 123 only.

Three pairs of Windows runs compared the updated loop with and without `ATRIA_FRAME_STATS`, alternating the first variant. Mean process CPU time was 3.15 s with timers and 3.25 s without. All six digests matched. This isolated harness uses a test transport and omits the native presentation callbacks. It detected no slowdown from the hooks it exercises. Run a separate device comparison to measure the full instrumentation cost.

### Build 18 on iPhone 16, December 15

The player repeated the same encounter twice in one build 18 session on iOS 27.2.1. Each fight finished with 44 XP and 4 gold. Both autosaves succeeded in each run. No pause or suspension interrupted active combat. Compare the [build 17 windows](Ios/iPhone16.build17.csv), [build 18 windows](Ios/iPhone16.build18.csv) and [game thread counters](Ios/iPhone16.combat17-18.csv). Use only rows where `scene=combat`. For pooled rates sum the counts and divide by the total time or frame count. The player made live decisions and the encounters had different durations.

| Active combat | 17 | 18, battle 1 | 18, battle 2 | 18, pooled |
| --- | ---: | ---: | ---: | ---: |
| Sampled seconds | 38.487 | 19.620 | 42.412 | 62.032 |
| Fresh Metal frames | 1,538 | 781 | 1,682 | 2,463 |
| Fresh frames/s | 39.96 | 39.81 | 39.66 | 39.71 |
| Process CPU seconds | 30.418 | 14.700 | 32.204 | 46.904 |
| CPU seconds per 100 active seconds | 79.03 | 74.92 | 75.93 | 75.61 |
| CPU ms per fresh frame | 19.78 | 18.82 | 19.15 | 19.04 |
| Passes per logical frame | 8,222 | 13,471 | 13,341 | 13,382 |
| Skipped sequence numbers | 1 | 2 | 10 | 12 |
| Fresh frame intervals over 50 ms | 1 | 1 | 5 | 6 |
| Longest fresh frame interval, ms | 50.21 | 88.39 | 128.14 | 128.14 |
| Longest managed interval, whole ms | 40 | 41 | 44 | 44 |
| Managed HP loss intervals over 50 ms | 0 of 30 | 0 of 19 | 0 of 46 | 0 of 65 |
| Peak RSS observed in combat, MiB | 305.48 | 309.25 | 370.38 | 370.38 |

Process CPU usage fell by 3.42 percentage points and CPU time per fresh frame fell by 3.71%. In a sensitivity check excluding the worst ten-second window, build 18 still used 76.00 CPU seconds per 100 s at 39.86 fresh frames/s. All reported thermal states were 0. Peak RSS spans the whole session, including the reload between fights. Check retained memory separately over repeated reloads. These traces do not measure battery discharge.

The sum of sampled stage times divided by the sample count fell from 2.354 to 1.391 µs per pass (40.9%). Window and device work dropped from 992 to 277 ns per sample, scheduled input from 169 to 11 ns and music from 209 to 115 ns. Actor updates averaged 680 and 671 ns across all samples, including passes suppressed by magic. Their share rose from 28.9% to 48.3%. Timing and sampling overhead are included.

The faster loop ran 62.8% more passes per logical frame. Of 129,033 samples, 128,843 shared the previous millisecond. Idle waiting accounted for 1.785 s across 149 calls, 2.88% of active time. The first fight spent 530 ms in those waits against 474 ms requested in aggregate. Check actual wake times against individual deadlines before widening the wait. Fixed-clock replays protect specific inputs and seeds. The live pass count still depends on available CPU time.

Four of the six long intervals and nine of the twelve skipped sequence numbers fell in window 13 of build 18, about 20–30 s into battle 2. The renderer polled 585 times in 10.002 s. Its p99 was 66.87 ms. Every other combat window in build 18 had a p99 at or below 34.03 ms. The game thread recorded no interval above 44 ms. The current renderer timer includes the gap between callbacks, copying the new frame, texture upload, drawable acquisition and waiting for Metal to finish. Track those times separately with the same frame sequence number to locate the stall. Check frame pacing across alternating runs before accepting this change as a battery or smoothness improvement.

### Build 19 frame diagnostics

With `ATRIA_FRAME_STATS=1`, each Swift window now has a `FrameStages` line and, when at least one fresh sequence completed, a `FramePeak` line. Match these to the immediately preceding `FrameStats` line. The peak covers the entire longest interval from the previous fresh Core sequence to the next, including intermediate polls and attempts that could not obtain a drawable. Timings are in microseconds. Scene changes, resizes and suspension reset the counters.

| Field | Measured work |
| --- | --- |
| outsideUs, maxGapUs | Sum and longest single gap between the end of one poll and entry into the next draw callback, including normal display pacing |
| inputUs | Snapshot refresh, controller sampling and error check |
| copyUs | Managed bridge and copy of a changed frame |
| uploadUs | Texture allocation or update and viewport refresh |
| drawableUs, missing | Time obtaining render pass and drawable, and failed attempts |
| encodeUs | Command buffer creation through commit |
| waitUs | Main thread blocked awaiting command completion |
| gpuUs | GPU execution within the command timeline. This overlaps CPU work and waiting. Zero can mean timestamps were unavailable. |

Compare `maxGapUs` with normal callback cadence. A single large gap can span several display periods. Multiple ordinary callbacks during one long interval require checking sequence changes and drawable availability. The managed log adds `CombatMemory` with estimated managed heap bytes at combat runtime construction and reporting, and the change in generation 0 collection count. These measurements do not force a collection. Compare at matching points across reloads.

Run the CPU-only check with Swift on Linux from the repository root.

```sh
swiftc -swift-version 6 -lm -D ATRIA_FRAME_STATS Src/Platforms/Ios/Swift/Sources/AtriaProbe/FramePath.swift Tests/Ios/FramePathChecks.swift -o /tmp/atria-frame-check
/tmp/atria-frame-check
```

### Build 19 on iPhone 16

Both fights completed in the same session on iOS 27.2.1. Each had a successful autosave before and after combat. See the [display windows](Ios/iPhone16.build19.csv), [stage totals and peaks](Ios/iPhone16.frames19.csv) and [managed counters](Ios/iPhone16.combat19.csv). Match Swift rows by window number. Combat totals use active windows only. CPU includes all process threads and is normalized to one core.

| Build and fight | Seconds | Fresh frames/s | CPU | CPU ms/fresh frame | Intervals >50 ms | Skipped sequences | Longest interval |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 18 combined | 62.032 | 39.71 | 75.61% | 19.04 | 6 | 12 | 128.14 ms |
| 19 first | 31.924 | 39.72 | 76.74% | 19.32 | 3 | 6 | 92.65 ms |
| 19 second | 45.306 | 39.75 | 75.26% | 18.93 | 2 | 4 | 85.94 ms |
| 19 combined | 77.230 | 39.74 | 75.87% | 19.09 | 5 | 10 | 92.65 ms |

Four windows captured a peak above 50 ms. Each spent 97.6% to 98.7% of that interval outside the draw callbacks. The 92.654 ms peak spanned sequences 1045 to 1049. The gap before callback entry was 91.454 ms, copying and upload took 0.141 ms combined and waiting for completion took 0.991 ms. No drawable acquisition failed. Across both fights the renderer waited 1.006 ms per fresh frame, with 0.476 ms of overlapping GPU execution. Defer additional texture buffers. The observations locate the gaps but do not identify what delayed callback entry.

All 73 intervals with HP loss on the game thread took at most 46 ms. Across 39,408,559 passes, 1,789 generation 0 collections occurred (23.16/s). Estimated managed heap size went from 188.71 to 186.17 MiB in the first fight and from 344.17 to 179.22 MiB in the second. These snapshots give no allocation rate or pause duration. Measure temporary allocations in the hot loop separately. Peak process RSS reached 374.88 MiB. Thermal state stayed at zero.

### Additional scheduling and retention checks

An offline experiment retried the idle decision on each changed clock millisecond as well as after rendering. In 101 SBATTL02 openings it skipped 268,978 of 1,515,101 passes, up from 201,952. Both digests, damage to each side, first damage time and random calls matched the reference for every seed.

The Windows touch harness used the same four attacks as above for 7.5 seconds with 12 opportunities per ms over 20 seeds. Retrying reduced the pass count by 2.89%. With alternating 5 and 13 ms display waits bounded by the actor deadlines, the reduction fell to 0.71% (1,301,661 to 1,292,361). The paired digests matched in both experiments. With the same waits, seed 123 and 320 opportunities per ms, four pairs with full input polling used median CPU times of 3.836 s for the existing loop and 3.883 s for the extra checks. The ranges overlapped and the mean moved in the opposite direction. The game keeps the single post-render check.

A separate Windows harness used the staged iOS game assets, silent audio and 12 consecutive SBATTL02 starts. Each ran 2.5 simulated seconds. It held weak references to the combat host, entry, runtime, assets, mobile window and input router. A full compacting collection after every third disposal left zero of 72 targets alive by the end. The post-collection heap grew from 12,787,176 to 12,798,016 bytes between batches one and four. Forced collections were confined to the harness. This check excludes the full session, native audio, Swift and Metal.

### Repeated HUD drawing on Windows

The same 7.5 s touch replay with display waits ran against the staged iOS assets for seeds 1–6 and 123. Each control and instrumented pair matched on the frame/state digest, random calls and first damage at 1,575 ms. The probe used a separate 640×480 RGB565 surface with a constant starting color. It compared the output of a single `CombatHudRaster.Draw` across consecutive frames. The bottom 80 rows were identical in 2,089 of 2,093 comparisons. All four changes occurred in seed 4. This sample covers the opening attacks only.

For timing, each logical frame repeated drawing 64 times with warm buffers. The median of the seven per-run means was 18.59 µs per draw. Copying 640×80 pixels into a second buffer took 3.12 µs. At 40 frames/s the difference amounts to about 0.62 ms per second on this PC, before cache invalidation and composition. These numbers exclude status advancement, the scene underneath the HUD and the native display path. Keep updating status deadlines and target selection in order. Defer caching until a device trace shows material cost.

### Build 20 allocation checks

Build 19 prompted an allocation probe in the Windows replay. Each call to `OuterOpportunity` was bracketed with `GC.GetAllocatedBytesForCurrentThread()`. Sampled allocation types included a range iterator and compiler-generated closures. The party index used to sum every hero's summon slots on each read. The game now sums them once per scene. Controller polling and spell selection no longer capture the pad slot and actor in predicates. The selection rules, clocks, rendering and random call order are unchanged.

The 7.5 s SBATTL02 replay used the staged iOS assets, silent sound effects, four attacks, 48 opportunities per ms, and alternating 5 and 13 ms display waits limited by actor deadlines. Each variant ran three times per seed in a fresh process per variant. The table shows the third run. Allocation totals include drawing passes and exclude allocations outside the measured calls.

| Seed | Passes | Frames | Before | After | Reduction |
| --- | ---: | ---: | ---: | ---: | ---: |
| 123 | 262,104 | 300 | 57.68 MiB | 13.55 MiB | 76.5% |
| 4 | 260,701 | 300 | 49.67 MiB | 4.63 MiB | 90.7% |

All six runs per seed agreed on the combined pixel and state digest, pass count, random calls and first damage at 1,575 ms. Input polling alone fell from 24 bytes per pass to zero in both final runs. Seed 123 still had 10,605 non-drawing passes allocating 880 bytes each. Both seeds showed occasional allocations near 2.4 MB. These observations concern temporary allocations on the PC. The live loop may spend saved CPU time on extra simulation passes.

An isolated follow-up counted calls to the jump forecast and measured effect loads. Seed 123 ran 10,616 jump forecasts. All 10,604 passes allocating exactly 880 bytes in that run included a jump forecast. Seed 4 ran none. Both fights loaded effect 113 twice, each load allocating about 2.39 MB. Both digests matched the original runs. Investigate reusing preview state and sharing immutable effect data within a fight separately. Preserve random state, effect ownership and the forecast results.

In diagnostic builds, `CombatMemory.threadBytes` counts cumulative managed allocations on the game thread from combat runtime construction to reporting. Compare bytes per second and per pass alongside process-wide collections, fresh frames, CPU and long intervals. Build 19 lacks this byte counter. Its collection count provides the initial device comparison.

### Build 20 on iPhone 16

The two fights ran in one session on iOS 27.2.1. Both ended successfully with a committed save before and after combat. The player noticed no microstutters. The comparison uses only active combat windows, with CPU time summed across process threads relative to one core. See the [display windows](Ios/iPhone16.build20.csv), [stage totals and peaks](Ios/iPhone16.frames20.csv) and [managed counters](Ios/iPhone16.combat20.csv).

| Build and fight | Seconds | Fresh frames/s | CPU | CPU ms/fresh frame | Gen 0 collections | Collections/s | Passes/logical frame |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 19 combined | 77.230 | 39.74 | 75.87% | 19.09 | 1,789 | 23.16 | 12,778 |
| 20 first | 43.501 | 39.68 | 74.23% | 18.71 | 16 | 0.37 | 13,982 |
| 20 second | 35.011 | 39.73 | 74.77% | 18.82 | 10 | 0.29 | 13,797 |
| 20 combined | 78.512 | 39.70 | 74.47% | 18.76 | 26 | 0.33 | 13,899 |

Collection frequency fell by 98.6%. Build 20 allocated 61.09 and 42.99 MiB on the game thread, averaging 1.33 MiB/s. The second fight ended with 364.77 MiB on the managed heap. Peak process RSS during combat rose from 374.88 to 379.45 MiB. Thermal state stayed at zero. Check memory over more reloads because less frequent collection changes when unreachable objects are reclaimed.

Mean sampled stage time per pass fell from 1.453 to 1.305 µs. The loop ran 8.8% more passes per logical frame and 99.85% of samples shared the previous millisecond. The proportion of sampled actor updates calling the RNG changed from 58.1% to 40.0%. The input sequences and battle mix differ, so the observed 1.40 percentage point reduction in CPU needs more runs. Additional optimizations should measure which passes can actually be skipped.

The game thread recorded 55 intervals with net HP loss, peaking at 38 and 35 ms. No game-thread interval exceeded 41 ms. The renderer saw six intervals over 50 ms (4.59/min, previously 3.88/min), with ten skipped sequences in each build. The 100.162 ms peak included 98.863 ms before callback entry and 1.068 ms waiting for Metal. All four combat windows with long peaks spent at least 97% of the peak interval outside draw callbacks. Every drawable request succeeded. These aggregates cannot associate individual renderer delays with hits.

### Temporary iPhone combat benchmark, starting with build 21

Build both Core and the Swift host with `ATRIA_FRAME_STATS=1`. Launch AtriaProbe and tap **Бенчмарк · 75 с** in the top right of the initial main menu. The button disappears once a campaign starts. Leave the game in the foreground until the menu returns. **Стоп** or loss of focus cancels the sample. Read the app log after the menu returns.

The timer starts on the first combat frame. The fixture uses EBAT916, seed 123, six automated level 10 heroes with form and magic rank 5, 1,000 MP per hero and nine enemies. Each fighter starts with 20,000 HP. An early victory starts a fresh round and excludes setup time. The fixture uses a separate game state and bypasses campaign scripts, saves, autosaves and rewards.

1. Check for `Benchmark start`, `allies=6 enemies=9` and `Benchmark complete` with at least 75,000 active milliseconds. Discard cancelled runs. Check the 15-second samples for changes in aggregate HP, live fighters, logical frames and loop passes. Separate runs with multiple rounds.
2. Use the `FrameStats scene=benchmark` windows and their stage and peak records for CPU per fresh frame, frame pacing, skips, peak RSS and thermal state. Exclude loading and menu windows. Read `CombatSamples`, `CombatRender`, `CombatWait`, `CombatIdle`, `CombatMemory` and both `CombatStats` groups for the same round. The last renderer window can arrive after the completion message.
3. Establish a new phone baseline for this workload. Live scheduling changes the number of actor updates and random draws even with a fixed seed. Compare multiple full runs and retain the fixed-clock checks above for gameplay equivalence. Build 20 used a different, manually played encounter.

**Required cleanup before completing optimization or shipping.** Remove `GameSession.Benchmark.cs`, all benchmark hooks and the `diagnostic.benchmark` command in GameSession, the Swift control, labels, timer, scene names and test-specific logs. Remove this temporary procedure and the local test harness. Review the changes since `e552a73` and run `git grep -in benchmark -- Src/Core/Runtime Src/Hosts/Ios`. Verify the startup menu in both profiling and ordinary builds.

### Build 21 on iPhone 16, December 16

Both launches on iOS 27.2.1 completed one full EBAT916 round and returned to the menu. All 15 actors were alive at each checkpoint. Aggregate health fell in every 15-second segment, with the largest drop between seconds 15 and 30 in both runs. The runs used the same seed but consumed 16,069,770 and 14,161,988 random draws. Keep both as the initial range for this workload. Build 20 used a smaller encounter with manual input.

See the [combat checkpoints](Ios/iPhone16.benchmark21.csv), [renderer windows](Ios/iPhone16.build21.csv), [stage totals and peaks](Ios/iPhone16.frames21.csv) and [game thread counters](Ios/iPhone16.combat21.csv). The renderer CSV includes only `scene=benchmark`. The `battle` numbers follow launch order. The renderer starts each window with a reference frame. Rates use summed window durations for fresh frames and process CPU, and the combat timer for logical frames.

| Run | Active s | Logical frames/s | Renderer s | Fresh frames/s | Skipped sequences | Intervals over 50 ms | Longest interval ms | CPU, one core | CPU ms/fresh frame |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 75.001 | 39.51 | 74.377 | 23.99 | 1,150 | 112 | 1,181.85 | 71.25% | 29.70 |
| 2 | 75.016 | 39.47 | 75.000 | 27.52 | 879 | 102 | 1,065.93 | 70.41% | 25.59 |
| Combined | 150.017 | 39.49 | 149.377 | 25.76 | 2,029 | 214 | 1,181.85 | 70.83% | 27.49 |

The game loop produced 5,924 logical frames. The renderer counted 3,848 fresh frames and skipped 2,029 sequence numbers between samples. Window boundaries leave some frames uncounted. In the longest gap of run 1 the sequence advanced from 2,051 to 2,098. The renderer spent 1,174.559 ms between callbacks and 4.878 ms waiting for Metal. Run 2 peaked at 1,065.929 ms with a 1,064.313 ms gap before the next callback. Every drawable request succeeded. At least 98.95% of the longest interval in each of the 16 windows fell outside the measured draw stages.

Only one game-thread interval exceeded 50 ms. Across 343 intervals with net HP loss the maximum was 45 ms. Separate aggregates cannot identify which hits coincided with display stalls. The process reached 373.19 MiB peak RSS in the measured windows. The game thread allocated 7.65 MiB/s, with 267 process-wide generation 0 collections. Thermal state was zero in every window.

The loop averaged 9,021 passes per logical frame. Of the sampled passes, 99.82% reused the preceding millisecond. Actor updates accounted for 53.1% of sampled stage time. These wall-time samples include waits. First trace the main run loop and display callbacks against frame sequence numbers, including time outside the measured draw stages. Determine whether the main thread stalls or display callbacks stop arriving. Recheck fresh frame rate, skipped sequences and long intervals before tuning simulation passes.

### Build 22 main thread diagnostics

Repeat the build 21 benchmark on the same iPhone. The diagnostic host observes the main run loop without adding a timer or display link. It samples thread CPU time at draw entry and at the preceding poll. Formatting the report and writing it to disk run on a background queue. The combat workload and the previous renderer counters stay the same.

- `FrameLoop` sums main loop activity between draw callbacks in a measurement window. `turns` counts the before-timers phase. `wakes` counts paired before-waiting and after-waiting notifications. `sleepUs` and `maxSleepUs` record total and longest time bracketed by those notifications. These spans include any delay in waking up.
- `FrameGap` reports each gap over 50 ms between a completed poll and the next draw entry. `from` and `to` identify Core frame sequences around it. Repeated sequences are possible. `FrameStats.over50` instead covers complete intervals between fresh submissions, which can include several callbacks.
- `mainCpuUs` measures time executing on the main thread in the gap. `layouts` and `layoutUs` cover the game controller's layout method. Layout time can overlap thread CPU time. Do not add these counters together.

For the longest gaps, check whether one wait covers most of the interval, the loop keeps turning without drawing, or the main thread spends substantial CPU time outside drawing. Long gaps with little CPU time and few recorded waits need a blocking or scheduling trace. Compare both runs against the build 21 range before changing the simulation.

### Build 22 on iPhone 16, December 16

One complete run produced 2,959 logical frames in 75.015 s (39.45/s). The renderer submitted 2,313 fresh frames in 74.937 s (30.87/s), skipped 640 sequences and used 23.07 ms of process CPU per fresh frame (71.21% of one core). The eight windows ranged from 23.82 to 36.00 fresh frames/s. The game thread recorded no intervals over 50 ms. The longest of the 260 intervals with HP loss took 46 ms.

The renderer recorded 97 intervals over 50 ms between fresh frames. Separately, 89 gaps over 50 ms between draw callbacks accounted for 17.848 s and 627 skipped sequences. During these gaps, the main thread used 52.619 ms of CPU time. Paired run loop waits covered 722.881 ms. Layout ran five times for a total of 151 microseconds. The longest gap, from sequence 288 to 327, took 980.692 ms with 1.552 ms of main thread CPU time, no paired wait and no layout. The following draw spent 1.106 ms waiting for completion. A stall outside the renderer explains this interval. These counters cannot identify which call blocked or whether the OS delayed the thread.

The combat thread allocated 785.57 MiB and observed 185 generation-zero collections. Peak RSS was 367.70 MiB. The thermal state stayed nominal. The number and timing of hits varied between runs, so the higher fresh frame rate compared with build 21 needs a repeat.

Data for this run include [checkpoints](Ios/iPhone16.benchmark22.csv), [renderer windows](Ios/iPhone16.build22.csv), [stage totals and peaks](Ios/iPhone16.frames22.csv), [main thread gaps](Ios/iPhone16.gaps22.csv) and [combat counters](Ios/iPhone16.combat22.csv). Each FrameLoop row covers the entire window, including its FrameGap rows.

### Build 23 music polling experiment

Build 22 ran 25,132,637 combat passes. Music updates took 20.27% of sampled elapsed time across the measured pass stages. This percentage includes waits. The iOS transport synchronously enters the audio queue for each playback query. Build 23 reuses a positive result for the same track within one millisecond. Track changes, stopping and snapshot capture invalidate the result. Negative responses stay uncached. Compare MusicPoll reads and queries, passes per second, fresh frame intervals, audio continuity and process CPU. Faster polling can increase the number of passes, so fewer queries alone do not establish a CPU saving.

In a separate Windows experiment, a fixed clock drove EBAT916 for 75 simulated seconds with silent audio. Reusing jump forecast state reduced allocation outside drawing from 240,129,400 to 58,641,432 bytes at 48 passes per awake millisecond and from 2,191,730,824 to 74,293,512 bytes at 540 passes. Each pair matched on the frame and actor digest, damage, random calls and logical frames. Both phone builds still use the original jump forecast.

### Build 23 on iPhone 16, December 16

Music and effects sounded normal. The two playback periods on track 22 made 45,934 synchronous queries for 13,377,408 state reads. The music share fell from 20.27% to 1.09% of sampled pass time. Process CPU averaged 68.62% of one core, with 23.16 ms per fresh frame. The latter was 23.07 ms in build 22. The test establishes the reduction in native queries. A reliable energy or frame pacing gain remains unproven.

During 75.013 s the game completed 2,955 logical frames (39.39/s). One interval reached 50 ms. The longest of the 170 HP-loss intervals lasted 46 ms. The renderer submitted 2,218 fresh frames over 74.848 s (29.63/s), skipped 729 sequences and recorded 113 intervals over 50 ms. The slowest ten-second window produced 146 fresh frames. The 104 gaps over 50 ms between callbacks totalled 20.574 s and accounted for 716 skipped sequences. During the worst gap, 972.634 ms, the main thread ran for 1.926 ms as the game advanced from sequence 1,326 to 1,365.

Actor updates occupied 60.30% of sampled pass time. This includes movement, projection, camera and animation along with decisions. The fight consumed 17,576,660 random draws compared with 10,491,275 in build 22. Keep the fixed-clock replay as the equivalence check.

See the [checkpoints](Ios/iPhone16.benchmark23.csv), [renderer windows](Ios/iPhone16.build23.csv), [stage totals and peaks](Ios/iPhone16.frames23.csv), [main thread gaps](Ios/iPhone16.gaps23.csv) and [combat counters](Ios/iPhone16.combat23.csv).

### Reusing jump forecast state

The original airborne reach test allocated 112,640 bytes for 128 repeated misses in the Windows party test. After the first forecast each animation cursor reuses its own actor and cursor. The repeated misses allocate zero bytes. All 168 flying-target cases and 107 combat baseline rows still match.

The final implementation replayed the Windows EBAT916 experiment above with 58,643,944 and 74,293,352 bytes outside drawing. At 540 passes per awake millisecond it ran 2,406,395 airborne forecasts, 3,000 logical frames and 13,819,915 random draws. Both cadences matched the original digests. This experiment measures allocation at fixed workloads. Device frame timing needs a separate run.

### Build 24 decision and sound diagnostics

Repeat the same 75-second encounter with sound enabled. This is the first phone build with reusable airborne forecasts. Compare thread allocations, generation-zero collections and missed sequences with builds 22 and 23. The live encounter can spend different amounts of time in the air.

- `CombatDecisions` samples all automatic decisions on passes halfway between the existing 257-pass samples. `totalUs` and `maxUs` describe automatic decisions only. `spellsUs` includes the initial clock and actor lookup through spell selection. `airUs` includes the ally's target check, fallback search and attempt to engage an airborne target. `targetUs` ends after normal acquisition of a new target. The remaining time includes continuations, issuing actions and measurement overhead. Counts refer to sampled calls. Use these to rank work within the sample. Do not subtract these times from `CombatSamples.actorsUs`, which measures separate passes and includes animation and camera work.
- `FrameLoop` and `FrameGap` include effects activity between consecutive draw entries, including the preceding draw. `fxCommands` counts operations started on the effects queue, including decodes (`fxLoads`) and play requests (`fxPlays`). `fxBusyUs` records elapsed time inside these operations, split at draw entries. `fxMaxDelayUs` measures the longest wait before an operation began in that interval. Music runs on a different queue. Compare the fraction of time busy in long gaps with that of the rest of the window. Overlap alone cannot establish a cause.

On Windows the 48-pass and 540-pass fixed-clock replays still matched their original digests with these probes enabled. Of 131,648 and 1,479,207 sampled automatic decisions, respectively, the ally target and air stage accounted for 10,350 of 22,754 microseconds and 93,990 of 205,546 microseconds. Only three and zero new normal target selections were sampled. This is too few to estimate the cost of a single selection. The two timings include clock reads and cover the whole air stage, including misses and early exits.

### Build 24 on iPhone 16, December 16

One 75.012 s run produced 2,967 logical frames (39.55/s) and 2,110 fresh frames over 75.032 renderer seconds (28.12/s). Process CPU reached 74.16% of one core, 26.37 ms per fresh frame. The game thread allocated 88.02 MiB with 14 generation-zero collections, down from 378.20 MiB and 87 collections in build 23. Two game intervals reached 50 ms. None of the 175 HP-loss intervals did. The renderer recorded 103 long intervals and skipped 839 sequences.

| Window length, s | Fresh frames/s | Callback gaps over 50 ms | Longest fresh interval, ms | Effects queue busy, s | Longest queue delay, ms |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 10.060 | 36.38 | 3 | 498 | 4.00 | 946 |
| 10.000 | 28.90 | 13 | 411 | 5.82 | 434 |
| 10.000 | 22.50 | 24 | 717 | 8.20 | 1536 |
| 10.015 | 32.65 | 7 | 652 | 5.94 | 1498 |
| 10.595 | 30.39 | 6 | 693 | 6.77 | 784 |
| 10.002 | 18.10 | 22 | 577 | 8.37 | 1346 |
| 10.000 | 25.00 | 16 | 838 | 7.60 | 492 |
| 4.360 | 34.40 | 2 | 96 | 1.33 | 189 |

The 93 long gaps between callbacks covered 22.924 s and 823 skipped sequences. The effects queue reported 22.546 s of work in these intervals, equivalent to 98.35% of gap time, versus 48.88% elsewhere. These counters include the preceding draw. Eighty-three gaps had busy times above 90% of gap length. The longest gap spanned 33 logical frames with 18 play requests and two decodes. The peak queue delay occurred in the third window, with a second surge in the sixth. The delay fell again in the last two windows.

The 1,524,793 sampled decisions took 68,289 microseconds in total. The longest sampled decision took 35 microseconds. Spell checks took 25,242 microseconds and the air stage 23,042. The probes cover a sample, so a rare long decision could escape detection.

Data for this run include [checkpoints](Ios/iPhone16.benchmark24.csv), [renderer windows](Ios/iPhone16.build24.csv), [stage totals and peaks](Ios/iPhone16.frames24.csv), [main thread and effect counters](Ios/iPhone16.gaps24.csv) and [combat counters](Ios/iPhone16.combat24.csv).

### Identical airborne forecasts

When a hero waits for an attack to connect, the game can simulate up to 128 future steps repeatedly in one millisecond. In the Windows EBAT916 probe, 201,386 of 206,432 forecasts at 48 passes and 2,401,145 of 2,406,395 at 540 passes repeated the previous inputs for that actor. Each animation binding now remembers just its last query and result. The key includes time, cadence, attack, motion, coordinates, statuses and target hit eligibility. Restoring a hurtbox and moving the attacker within the same tick both invalidate the result in the party test.

The sampled air stage dropped from 10,350 to 2,856 microseconds and from 93,990 to 27,743 microseconds in the two fixed-clock runs. The frame and actor digests, random call counts and first damage time (2,925 ms) matched. These timings are from Windows with silent test audio.

### Build 25 iOS effects mixer

The iOS adapter submits validated PCM on first use and reserves a bank of eight voice IDs. A single decoded buffer backs all eight. Each active slot borrows a player node attached to one shared engine. Completion returns the node to the pool for its format. Playback generation checks protect a new sound from an old completion callback. The engine can pause after the last voice finishes. Music retains its separate player.

Use the same benchmark with music and effects enabled. Compare gaps, fresh sequences, CPU per fresh frame, effect queue delay and thermal state. Decodes now count sound banks. Build 24 counted individual voices. Build 25 also reuses identical jump forecasts, so this comparison measures the combined change. Check overlapping sounds, pausing and resuming, and a quiet menu after returning from combat.

The Swift conversion check runs without Apple audio hardware.

```sh
swiftc -swift-version 6 Src/Platforms/Ios/Swift/Sources/AtriaProbe/EffectPCM.swift Tests/Ios/EffectPCMChecks.swift -o /tmp/atria-pcm-check
/tmp/atria-pcm-check
```

### Build 25 on iPhone 16, December 16

Both consecutive runs completed, with no perceptible freezes or audio problems reported. The renderer measured 5,905 fresh frames in 149.789 s. No callbacks had an outside gap greater than 50 ms. Every measurement window had a 99th percentile below 34.12 ms. The single long fresh-frame interval occurred 10–20 s into the second fight. No sequence was skipped in either fight.

| Build and run | Logical frames/s | Fresh frames/s | Skipped | Intervals over 50 ms | Worst ms | CPU, one core | CPU ms/fresh frame | Peak RSS MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 24 | 39.55 | 28.12 | 839 | 103 | 837.76 | 74.16% | 26.37 | 375.00 |
| 25 first | 39.49 | 39.47 | 0 | 0 | 34.34 | 74.09% | 18.77 | 374.64 |
| 25 second | 39.40 | 39.37 | 0 | 1 | 94.16 | 72.17% | 18.33 | 477.03 |

The two runs averaged 39.42 fresh frames/s at 73.13% of one core. CPU per fresh frame fell by 29.7% from build 24. Whole-process CPU remained close to the previous level. Battery use needs an unplugged measurement. Both runs stayed at thermal state 0.

The effects queue handled 1,138 and 1,223 play requests. Its busy time fell from 48.02 s in build 24 to 17.03 and 18.24 s. Peak command delays were 253 and 336 ms. The queue records operations such as loading and changing volume, so these maxima cannot establish audible latency. Check start latency separately.

The 94.16 ms interval advanced a single sequence (3,622 to 3,623). Input and UI work took 60.99 ms and the largest gap between callbacks was 16.51 ms. The game recorded one long interval with a collection in the non-damage group. There were no slow HP-loss frames across 428 HP-loss intervals. Managed heap estimates fell from 562.11 MiB to 200.09 MiB during the second fight. Peak RSS is a process high-water mark. It cannot measure retained memory after unloading.

See [checkpoints](Ios/iPhone16.benchmark25.csv), [renderer windows](Ios/iPhone16.build25.csv), [stage totals and peaks](Ios/iPhone16.frames25.csv), [main thread and effects counters](Ios/iPhone16.gaps25.csv) and [combat counters](Ios/iPhone16.combat25.csv). The first eight windows cover the first run. The second eight cover the repeat.

On Windows, 12 consecutive starts of EBAT916 with the staged iOS assets and silent audio ran five simulated seconds each. The external harness held weak references to the same six objects as the earlier retention test. After compacting every third disposal the retained counts were 0/18, 0/36, 0/54 and 0/72. Managed memory ranged from 12,794,192 to 12,801,952 bytes after collection. The test excludes the iOS audio engine and GPU. No collection was forced in game code.

### Build 26, projectile forecasts and effect submission

On Windows, replay EBAT916 with seed 123 and fixed clocks using the six allies and nine opponents from the phone benchmark. Count calls to `CombatAnimationAssets.Load` in a local diagnostic build and compare against `d0d1b4a`. Each replay covers 75 seconds of simulated time. The two versions produced matching frame and actor digests, random-call counts and first damage at 2,925 ms within each pair.

| Passes per available ms | Frames | Random calls | Sampled spell checks before → after | Game-thread allocations in bytes before → after | Gen 0 collections before → after |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 48 | 3,000 | 1,300,155 | 131,648 → 54,505 | 82,782,728 → 66,986,000 | 12 → 9 |
| 540 | 3,000 | 13,819,915 | 1,479,207 → 610,773 | 85,721,352 → 72,975,976 | 16 → 13 |

Each encounter now decodes EFFECT once. The second copy used about 3.27 MB during setup. Forecast and cast also share MAGIC13 (effect 113), saving a second 2.39 MB decode when both use it. The forecast owns separate particles, status slots, clock and random state. Only party members enter the spell selection check. Decision timings now cover a smaller set of calls.

On iOS, a player can accept another buffer after natural completion. An explicit stop still clears the player before reuse. The mixer pauses when idle or suspended. In diagnostic builds, `fxScheduled` counts actual submissions, `fxLate` counts submissions over 50 ms and `fxScheduleUs` records the longest interval from enqueue to submission, including starting the node. A play ignored because its slot is busy or deferred until resume contributes no timing. Audio output latency after submission requires separate measurement.

### Build 26 on iPhone 16, December 16

Both 75 s runs completed in one session. The app went inactive for 18 s in the menu between them and resumed without a restart. The tester reported no freezes or other issues. After each run, the effects mixer reported zero registered voices and PCM buffers, with 25 player nodes retained for reuse. Both runs stayed at thermal state 0. In all 16 windows the poll count matches the recorded draw callbacks.

After the second fight, six full idle menu windows following the transition covered 60.029 s. The process used 2.290 s of CPU (3.81% of one core) with 3,607 display polls and zero Metal submissions.

| Run | Fresh frames | Fresh frames/s | Skipped | Worst interval ms | CPU, one core | CPU ms/fresh frame | Peak RSS MiB | Game-thread allocations MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| First | 2,956 | 39.47 | 0 | 37.62 | 73.90% | 18.72 | 368.34 | 56.60 |
| After resume | 2,956 | 39.47 | 0 | 49.94 | 74.74% | 18.94 | 394.50 | 61.44 |

Across the two fights, game-thread allocations fell from 174.15 to 118.04 MiB and generation-zero collections from 27 to 18 compared with build 25. The effects queue spent 2.96 and 1.42 s on commands, down from 17.03 and 18.24 s. The first run had 100 of 1,252 submissions over 50 ms, the second 46 of 1,202. The maxima were 257.63 and 263.04 ms. The next audio check should separate stop, load and play costs.

Process CPU rose from 73.13% to 74.32% of one core, or 18.55 to 18.83 ms per fresh frame. The simulation made 61.40 million passes versus 58.00 million. With only two variable fights per build, these measurements do not establish a CPU or battery gain. Windows matched all 107 reference rows, 168 air cases and the audio tests. Portable core, architecture, mobile host, Swift frame and PCM checks passed. The Xbox host compiled.

### Sprite decode experiment on Windows, December 16

The EBAT916 roster loads six large character animations during setup. Time `CombatAnimationAssets.Load` for ROLAND, MIST, SWALLOW, BRAIUN, EMERALD and WARRIOR using the staged game archives. Compare a sequential loop with one background task decoding the odd indices while the caller decodes the even ones. Each decoder opens its own archives. The task writes references into predetermined slots, then the caller joins it. This excludes audio, actor binding and simulation.

Run original, revised, revised and original in separate Release processes. After two warm-up pairs per process, alternate the order of sequential and parallel work in each of 12 pairs. The table reports medians of 24 loads of the whole party per mode, including garbage collection during decoding. Compare animation words, sprite colors and alpha by digest outside the timer.

| Decoder | Extra workers | Elapsed ms | Process CPU ms | Allocated MB | Gen 0 collections |
| --- | ---: | ---: | ---: | ---: | ---: |
| Build 26 | 0 | 185.20 | 187.50 | 86.00 | 13 |
| Build 26 | 1 | 174.52 | 218.75 | 86.00 | 14 |
| Reuse run list and copy opaque words | 0 | 150.71 | 148.44 | 71.57 | 11 |
| Reuse run list and copy opaque words | 1 | 121.73 | 171.88 | 71.57 | 10 |

With the revised decoder, the worker finished faster in 23 of 24 pairs. Median dispatch took 0.092 ms and the join took 2.43 ms, reaching 35.70 ms in the slowest case. It also cost about 16% more CPU time than sequential decoding. Keep sequential decoding on all platforms for now. The experiment uses warm files, does not model cancellation on suspension and cannot predict phone energy use.

Compared the revised decoder to the original on both Windows and staged iOS SPR.000 archives. All 88 entries matched per archive, including 7,342 frames, their metadata, rectangles, points and 3,020,071 runs, of which 437,813 have alpha. The portable regression checks cover opaque words, isolated frame storage, interleaved alpha, truncated packets and alpha above 100.

### Build 27, effect queue timing and controller input

The build includes the revised sprite decoder. The iOS host still samples connected gamepads on every display callback and sends one disconnected sample when a controller leaves. An empty slot skips the call into managed code. An isolated Swift check replayed 3,607 polls without devices, then connected two simulated controllers and exercised a held A button, release, disconnect and reconnect. The empty-slot case skipped all 14,428 calls. Check physical controller behavior separately.

Diagnostic windows split effect command time into PCM loading (`fxLoadUs`), play requests (`fxPlayUs`), stop and release (`fxStopUs`), with volume changes making up the remainder of `fxBusyUs`. An operation crossing a display sample boundary contributes time to both intervals. The clock excludes completion callbacks and time waiting in the queue. Compare `fxScheduleUs` and `fxLate` with these durations in the same windows.

### Build 27 on iPhone 16, December 16

Both fixed-clock EBAT916 replays on Windows matched build 25, including the same first damage, random calls, frame and actor digests. Thread allocations were 62,635,384 and 66,743,464 bytes for the 48 and 540 pass cases.

After the first fight, six full idle windows without a Metal submission used 2.306 CPU seconds in 60.000 seconds with 3,606 display polls. At 3.84% of one core versus 3.81% in build 26, skipping empty controller slots made no measurable improvement in this sample.

| Run | Fresh frames/s | Skipped | Intervals over 50 ms | Worst ms | CPU, one core | CPU ms/fresh frame | Peak RSS MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| First | 39.50 | 0 | 0 | 34.78 | 76.60% | 19.39 | 361.13 |
| Repeat | 39.38 | 0 | 0 | 49.95 | 72.52% | 18.42 | 423.89 |

The two runs produced 5,908 fresh frames at 39.44 frames/s and 74.56% CPU, compared with 39.47 and 74.32% for build 26. The CPU difference is smaller than the spread between runs. All display windows recorded thermal state 0. In the second fight a single simulation interval with HP loss took 54 ms and overlapped a collection. Sound work in that group peaked at 1 ms. The longest display interval in the same fight was 49.95 ms.

| Run | PCM load ms | Play ms | Stop/release ms | Submissions over 50 ms | Max submission delay ms | Idle nodes after fight |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| First | 9.80 | 1,435.97 | 120.35 | 39 / 1,253 | 271.69 | 22 |
| Repeat | 14.30 | 2,098.36 | 180.35 | 73 / 1,222 | 266.55 | 23 |

Both fights ended with zero registered voices and buffers. The second fight started in the same process with 22 reusable nodes. Play commands still took 91.5% of measured queue time, including 676.81 ms during seconds 50–60. Pool growth alone cannot explain this pattern. Separate connection, engine start, buffer scheduling and player start costs before changing playback behavior. These are command timings. Measuring when the sound becomes audible requires a separate test.

### Build 28, serial combat work on Windows

The actor, camera and hit loops use the same slots in the same order. Each normal animation rebind keeps its validated frame and sprite for subsequent reads. The clock checks the earliest possible status expiry before scanning global and personal banks. Spells and on-hit effects register their deadlines even within one clock tick. A refresh or clear can trigger one early scan. Blink updates still follow rendering.

The 75 s EBAT916 replay used six automated heroes, nine enemies, seed 123 and alternating display waits of up to 5 and 13 ms, bounded by the simulation. The table shows process CPU seconds, including digest work, on the same Windows machine. The middle row uses medians of three runs per variant in rotating order. The others are individual runs.

| Passes per awake ms | Actual passes | Random calls | Build 27 CPU s | Build 28 CPU s | Reduction |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 48 | 2,489,120 | 1,300,155 | 13.20 | 11.33 | 14.2% |
| 160 | 7,914,038 | 4,312,496 | 24.47 | 19.19 | 21.6% |
| 540 | 27,920,205 | 13,819,915 | 64.33 | 46.69 | 27.4% |

For each schedule the SHA-256 digest matched across all 3,000 frames. It covers every pixel, HP, displayed HP, horizontal anchor, depth, motion, action flags and random state. First observed damage was at 2,925 ms. The schedules have different random call counts, so the comparison holds each schedule fixed. Live devices can spend saved time running additional passes.

An extra flag to skip the attacker loop when no attack was armed gave 19.16 s at 160 passes per awake ms, within the 18.47–19.33 s spread of the simpler loop. We dropped that flag. AI choices, wave counts, hit order, HP interpolation, camera steps and wait policy are unchanged.

A second comparison used seeds 1, 7, 42, 123 and 903, each for 20 simulated seconds at four passes per awake ms. After every pass it added the encoded actor records, command indices, player slots, bound frame indices, targets, global variables and statuses, camera position, wave counters, RNG state and call count to the digest. All five digests matched over 261,270 passes, including the 4,000 rendered frames. The five fights made 132,423 random calls in both versions.

### Build 28 on iPhone 16, December 16

Two 75 s EBAT916 fights ran with sound in the same process. Each lasted one round with six allies and nine enemies. See the [display windows](Ios/iPhone16.build28.csv), [frame timings](Ios/iPhone16.frames28.csv), [loop details](Ios/iPhone16.gaps28.csv), [combat samples](Ios/iPhone16.combat28.csv) and [15 s checkpoints](Ios/iPhone16.benchmark28.csv).

| Run | Fresh frames/s | Skipped | Intervals over 50 ms | Worst ms | CPU, one core | CPU ms/fresh frame | Peak RSS MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| First | 39.42 | 0 | 1 | 50.20 | 72.91% | 18.50 | 356.53 |
| Repeat | 39.44 | 0 | 0 | 49.92 | 72.69% | 18.43 | 422.56 |

The first fight had one 50.20 ms interval between fresh frames. Three display callbacks occurred in that interval with a maximum callback gap of 16.75 ms. Both fights finished without a simulation interval over 50 ms. The longest intervals with HP loss were 41 and 40 ms. Every display window reported thermal state 0.

| Both fights combined | Build 27 | Build 28 |
| --- | ---: | ---: |
| Fresh frames/s | 39.436 | 39.434 |
| CPU, one core | 74.56% | 72.80% |
| CPU ms/fresh frame | 18.91 | 18.46 |
| Actor update, ns per sampled actor pass | 931.7 | 576.2 |
| Hit checks, ns per sampled actor pass | 142.6 | 27.1 |
| Expiry check, ns per sampled clock read | 159.0 | 30.0 |
| Outer passes per logical frame | 10,734 | 17,000 |
| Outer passes | 63,536,193 | 100,607,760 |
| Random calls | 28,371,850 | 48,221,065 |

Stage means use sampled elapsed time including timer overhead. Process CPU covers all threads. The loop ran 58.35% more passes. The CPU change falls within the spread of the two build 27 runs. These plugged-in runs do not establish a battery benefit.

### Roland in automated EBAT916

The player noticed that Roland seemed to spend longer moving around. The iPhone checkpoints cover the whole party and cannot recover one actor's movements. The Windows probe followed the first party slot (type 0, saved player control, current control 0) after every pass for 75 simulated seconds. It used the same seed, encounter and wait rules as above. These fixed schedules explore sensitivity to pass frequency. They cannot reconstruct the two real-time recordings.

| Passes per awake ms | Total passes | First attack state, s | Walk or run, s | Longest walk/run, s | Attack state, s |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 48 | 2,489,120 | 1.281 | 23.844 | 3.223 | 31.826 |
| 160 | 7,914,038 | 5.379 | 28.007 | 3.449 | 30.912 |
| 540 | 27,920,205 | 1.281 | 24.607 | 2.436 | 28.170 |
| 590 | 29,418,456 | 1.281 | 25.119 | 3.504 | 32.430 |
| 630 | 32,239,124 | 1.281 | 25.643 | 3.837 | 34.117 |
| 930 | 46,840,052 | 2.984 | 17.144 | 2.014 | 33.963 |
| 950 | 46,410,896 | 11.200 | 27.836 | 4.283 | 28.339 |
| 980 | 49,500,034 | 2.984 | 26.184 | 4.879 | 41.223 |

Times measure how long the actor occupied each motion state, including holds during global effects. Attack includes variations and commands. A hit can occur later or miss entirely. Walking and running exclude jumps. Long periods in a movement state can occur in either build. A faster loop alone does not predict how much of a particular encounter Roland will spend attacking.

The old and new assemblies produced identical Roland summaries, RNG counts and frame/state digests at 630, 950 and 980 passes per awake ms. Both reproduced the 11.2 s opening delay at 950. On the phone, the number of decisions can change with throughput even when the code makes the same choice for the same input. Record per-actor motion and first attack timing in future cadence experiments before changing how often the simulation can run.

### Independent encounter and attempt seeds

The pre-battle snapshot still stores `NextBattleSeed`. A local generator resolves the encounter, music and enemy attributes. Once the party is bound, each campaign attempt starts its own random stream. Neither stream advances the exploration generator. Older snapshots keep their existing format.

The Windows `--autosave-session` check loaded each of two isolated pre-battle saves three times. SBATTL02 and the random fallback R4N02 kept identical ordered enemy types and complete encoded actor records at a fixed clock. Each group of three attempts had three different starting states.

EBAT916 uses encounter seed 123 and combat seed 1,839,214,261, the state at the start of combat in build 28. The diagnostic log splits the ten setup draws from the combat count. At 48 and 540 passes per awake millisecond the fixed-clock replays matched the previous 3,000-frame digests, pass counts, first damage and total random draws.

### Build 29 combat waits

The iOS host can wake on input. After the normal post-render check, it compares the first two further actor passes with the same millisecond timestamp. A change in targets, actor samples, scrolling or RNG calls keeps polling active for the rest of that tick. Pending spawns, jumps, HP animation, an unbound animation frame and armed hit rectangles also keep the loop active. The nearest simulation or render deadline limits the wait. Input and focus changes can wake it earlier. Windows and Xbox keep their polling paths.

An early version checked random calls and deadlines alone. At 9,337 ms in the 48-pass replay, a combatant entered an attack on the following pass without rolling. The final check also compares what earlier actors can see after later actors finish their turns.

Fixed-clock EBAT916 runs used six allies, nine opponents, 75 seconds, alternating 5 and 13 ms display budgets, and the same initial battle RNG state as build 28. Each row matched all 3,000 rendered frames and sampled actor states, the first damage time (2.925 s), combat RNG calls and Roland's motion timings.

| Passes per awake ms | Build 28 passes | Build 29 passes | Reduction | Roland first attack, s | Walk/run, s | Attack, s |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 48 | 2,489,120 | 2,078,263 | 16.51% | 1.281 | 23.844 | 31.826 |
| 160 | 7,914,038 | 6,456,181 | 18.42% | 5.379 | 28.007 | 30.912 |
| 540 | 27,920,205 | 22,909,425 | 17.95% | 1.281 | 24.607 | 28.170 |

With combat seeds 1, 7, 42, 123 and 903, eight passes per awake millisecond and 20 seconds per seed, the two schedules produced identical digests over 100,000 clock samples. These include encoded actors, targets, globals, global statuses, camera, wave counters, animation indices and RNG. The SBATTL02 baseline also compares eight passes per millisecond with and without simulated waits. Live device timings depend on how often a rolling decision actually runs. On iPhone, the temporary benchmark samples Roland's motion at logical frames, so times have roughly one frame of uncertainty.

A second set of five replays repeated the same comparison with scripted directions, jumps and attacks. The simulated input woke the host on both press and release. An initial mismatch in the manual movement timer exposed a step update that runs even when the player stands still. Including its deadline restored all five digests, with 488,813 passes compared with 556,033.

In three paired Windows runs of EBAT916 at 160 passes per awake millisecond, the harness used 19.125, 19.234 and 19.703 CPU seconds with only the post-render wait. Enabling the additional wait took 17.750, 17.313 and 17.563 CPU seconds. Median process CPU time fell 8.69%. The order was baseline/candidate, candidate/baseline, baseline/candidate. The harness simulates mobile waits by advancing the clock and hashes each frame. The live Windows host still polls. Device CPU and battery use require separate measurements.

### Build 29 on iPhone 16, December 16

The comparison uses two complete build 28 fights and four complete build 29 fights on iOS 27.2.1. Each EBAT916 fight lasted 75 seconds with six allies and nine opponents. The four repeats ran in one process. An earlier session became inactive 33.7 seconds into the benchmark and is excluded. See the [display windows](Ios/iPhone16.build29.csv), [frame timings](Ios/iPhone16.frames29.csv), [main loop](Ios/iPhone16.gaps29.csv), [combat samples](Ios/iPhone16.combat29.csv) and [15 s checkpoints](Ios/iPhone16.benchmark29.csv).

| Run | Fresh frames/s | CPU, one core | CPU ms/fresh frame | Longest display interval, ms | Roland first attack, s | Walk/run, s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 39.39 | 60.99% | 15.48 | 49.93 | 1.206 | 27.682 |
| 2 | 39.32 | 58.70% | 14.93 | 34.44 | 6.180 | 26.023 |
| 3 | 39.43 | 61.54% | 15.61 | 44.63 | 1.231 | 18.850 |
| 4 | 39.43 | 63.02% | 15.98 | 50.37 | 1.214 | 32.307 |

| Aggregate | Build 28 | Build 29 |
| --- | ---: | ---: |
| Fresh frames/s | 39.434 | 39.391 |
| CPU, one core | 72.80% | 61.06% |
| CPU ms/fresh frame | 18.46 | 15.50 |
| Passes per logical frame | 17,000 | 12,349 |
| Mean idle wait per fight, s | 10.23 | 20.00 |
| Mean outer passes per fight | 50,303,880 | 36,497,921 |
| Missed frame numbers | 0 | 0 |
| Peak RSS, MiB | 422.56 | 429.00 |
| Game thread allocations, MiB/s | 0.732 | 0.791 |

The 32 display windows cover 299,563 ms, 182,926 ms of process CPU and 11,800 fresh frames. Dividing totals over the same windows gives a 16.13% relative CPU reduction. Comparing only the first two fights in build 29 gives 59.84% CPU and 39.35 fresh frames/s. The highest reported thermal state was 0. Battery consumption remains unmeasured.

One display interval exceeded 50 ms across all four runs. It spanned three callbacks with no missing frame number. Two simulation intervals of 55 and 59 ms coincided with garbage collection. Neither involved HP loss. Among 638 intervals with HP loss the longest was 49 ms. The allocation increase and the two slow intervals warrant another measurement before attributing a cause.

Build 28 did not log Roland individually on the device. His first attack occurred later in run 2, while run 4 had the most movement. Fixed seeds reproduce the starting state. Live scheduling still changes the number of random draws. The controlled replays above provide the direct comparison of behavior.

### Build 30, sprite storage and unchanged input

In the fixed-clock EBAT916 replay, allocation tracing led back to the first use of spell animations, including projectile forecasts. Turning on the combat counters added 1,064 bytes in the 48-pass case and 104 bytes in the 160-pass case. The probe covers the managed combat loop, excluding Swift, audio playback and session log formatting.

Each decoded frame now stores its colors and alpha values in a shared word array. A comparison against 890f5a1 checked both SPR archives in the Windows and staged iOS assets. All 8,137 frames matched on each platform, including metadata, rectangles, points, packet positions, opcodes, colors and alpha. On the Windows corpus, cumulative allocations for SPR.000 fell from 348,664,384 to 177,081,576 bytes. AT2SPR.000 fell from 15,116,240 to 10,723,448 bytes.

The same Windows process ran the 48-pass replay first and the 160-pass replay second for each version. The first includes cold initialization. Compare matching rows across versions. Allocation totals measure bytes allocated over 75 simulated seconds, including temporary objects.

| Passes per awake ms | Build 29, MiB | Build 30, MiB | Reduction |
| ---: | ---: | ---: | ---: |
| 48 | 57.13 | 45.46 | 20.4% |
| 160 | 64.37 | 46.24 | 28.2% |

At 48, 160 and 540 passes per awake ms the hashes of all 3,000 rendered frames and sampled actor fields matched build 29 in each case. Pass counts, RNG calls and first HP loss at 2.925 s also matched.

The input router reads the window size once and reuses mapped coordinates until the pointer or window changes. Native menus still refresh input hints after polling. Other scenes skip the duplicate snapshot calculation and still process commands on each poll. A Windows probe ran MobileWindow.Pump and InputRouter.Poll with unchanged input in two batches per version in ABBA order. Each batch included one warm-up and five timed blocks of one million polls. Median elapsed time fell from 166.7 to 138.8 ns per poll with zero managed allocations in both versions. This probe excludes the session UI and physical controller transport.

The hosted mobile menu test passed with the 01MERCEN autosave. A separate October manual save from the 0.18.0 backup failed the uppercase location-label assertion with both the original and updated Core.

The decoder timing probe loaded SPR.000 members into memory once, then decoded one member at a time and discarded the result after counting frames. It alternated which decoder ran first and forced collection before each timed pass. After one warm-up pair, median elapsed time across five passes fell from 492.9 to 157.7 ms for all 7,342 frames. Median process CPU time fell from 437.5 to 156.2 ms. This measures a full archive sweep on Windows. The game loads only the animations needed by the encounter.

A separate replay compared 100,000 input samples with the same random seed. It included 4,440 resize requests, 4,424 focus loss requests, 13,729 pointer events and 7,262 input-source switches. Both versions produced the same hash of mapped coordinates, button states, focus, active source and switch count.

### Build 30 on iPhone 16, December 16

The device completed five 75-second EBAT916 fights with sound on iOS 27.2.1 in one process. The player reported no noticeable issues. The first four runs match the size of the build 29 series. The last column includes the additional fight. See the [display windows](Ios/iPhone16.build30.csv), [frame timings](Ios/iPhone16.frames30.csv), [main loop](Ios/iPhone16.gaps30.csv), [combat counters](Ios/iPhone16.combat30.csv) and [15 s checkpoints](Ios/iPhone16.benchmark30.csv).

| Metric | Build 29, four | Build 30, first four | Build 30, all five |
| --- | ---: | ---: | ---: |
| Fresh frames/s | 39.391 | 39.353 | 39.371 |
| CPU, one core | 61.06% | 59.59% | 60.96% |
| CPU ms/fresh frame | 15.50 | 15.14 | 15.48 |
| Game thread allocations, MiB/s | 0.791 | 0.590 | 0.571 |
| Gen 0 collections per minute | 7.40 | 5.60 | 5.28 |
| Peak RSS, MiB | 429.00 | 335.47 | 355.02 |
| Passes per logical frame | 12,349 | 12,767 | 13,189 |
| Sampled window pump, ns/pass | 291.82 | 229.81 | 230.90 |
| Skipped frame numbers | 0 | 0 | 0 |
| Simulation intervals over 50 ms | 2 | 0 | 0 |
| Display intervals over 50 ms | 1 | 1 | 1 |
| Longest display interval, ms | 50.37 | 50.06 | 50.06 |

In the fifth run the loop made 44.01 million passes and spent 16.11 seconds waiting for input or a deadline. The first four averaged 37.72 million passes and 21.14 seconds waiting. CPU reached 66.40% on the fifth run. A cheaper input poll can leave time for more iterations in the same millisecond. Run-to-run variation exceeds the change in process CPU. Battery consumption remains unmeasured.

Across all five runs the game thread allocated 214.22 MiB in 375.106 active seconds. All 878 intervals with HP loss lasted at most 43 ms. The longest simulation interval was under 50 ms. The 50.06 ms display interval spanned three callbacks with consecutive frame numbers. The two long simulation intervals coinciding with collections in build 29 did not recur. The highest thermal state was 0.

Frame composition averaged 0.539 ms per logical frame. On the presentation side the mean copy took 0.126 ms, upload 0.164 ms and GPU execution 0.489 ms per Metal frame. Waiting for the GPU averaged 1.234 ms. These elapsed times can overlap and include waiting. They cannot be added to estimate process CPU usage.

### Build 31, one more observation after a change

The warm Windows replay measured 0.030 ms per frame for the entire HUD, including 0.0045 ms for bars. The 3,000 frames spent 90.7 ms on the HUD and 815.4 ms on the scene draw queue. The HUD still draws every logical frame.

In the build 30 replay, a diagnostic classified repeated polls by the first reason the loop declined to wait in that millisecond. At 48 and 160 passes per awake ms, a random roll accounted for 55.3% and 54.6% of these polls. An actor change accounted for 11.2% and 9.3%. Allowing waits during automated jumps in a separate experiment saved only 0.34% and 0.74% of all passes. Jump checks stay in place.

Previously an actor moving or changing target between the two observations prevented waiting for the rest of that millisecond. Build 31 gives earlier actors one response pass. A changed snapshot replaces the actor observations once. The camera position and random call count keep their original reference values. Waiting still requires a stable pair, an unchanged camera and random count, and all existing timing and action checks. Any further change rules out waiting for the remainder of this millisecond.

| Passes per awake ms | Build 30 passes | Build 31 passes | Reduction | RNG calls, both |
| ---: | ---: | ---: | ---: | ---: |
| 48 | 2,078,263 | 1,987,146 | 4.38% | 1,300,145 |
| 160 | 6,456,181 | 6,197,786 | 4.00% | 4,312,486 |
| 540 | 22,909,425 | 21,827,727 | 4.72% | 13,819,905 |

All three 75-second EBAT916 replays retained the same frame and actor hashes, with first HP loss at 2.925 s. Ten further 20-second replays sampled state every simulated millisecond at eight passes per awake ms. Automated and scripted manual input each matched the previous reference for seeds 1, 7, 42, 123 and 903. The device determines the actual number of passes per millisecond, so the table alone cannot establish a CPU or battery gain.

### Build 31 on iPhone 16, December 16

Five consecutive EBAT916 runs with sound completed in one process on iOS 27.2.1. See the [display windows](Ios/iPhone16.build31.csv), [frame timings](Ios/iPhone16.frames31.csv), [main loop](Ios/iPhone16.gaps31.csv), [combat counters](Ios/iPhone16.combat31.csv) and [15 s checkpoints](Ios/iPhone16.benchmark31.csv).

| Run | Active ms | Fresh FPS | CPU % of one core | MiB/s allocated | Peak MiB | Gen 0 | Simulation >50 ms | Display >50 ms | Max display ms | Passes/frame |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 75019 | 39.397 | 62.21 | 0.538 | 306.38 | 6 | 0 | 0 | 34.38 | 13922 |
| 2 | 75004 | 39.349 | 56.44 | 0.548 | 351.13 | 6 | 1 | 1 | 50.41 | 11002 |
| 3 | 75001 | 39.456 | 63.45 | 0.517 | 358.70 | 5 | 1 | 0 | 49.94 | 14237 |
| 4 | 75016 | 39.311 | 59.73 | 0.622 | 358.70 | 8 | 0 | 1 | 50.14 | 12274 |
| 5 | 75004 | 39.324 | 61.56 | 0.467 | 358.70 | 4 | 0 | 1 | 50.14 | 13254 |

| Metric | Build 30, five runs | Build 31, five runs |
| --- | ---: | ---: |
| Fresh frames/s | 39.371 | 39.367 |
| Skipped frame numbers | 0 | 0 |
| Process CPU, one core | 60.96% | 60.67% |
| CPU ms/fresh frame | 15.48 | 15.41 |
| Passes per logical frame | 13,189 | 12,939 |
| Game thread allocations, MiB/s | 0.571 | 0.538 |
| Gen 0 collections per minute | 5.28 | 4.64 |
| Peak RSS, MiB | 355.02 | 358.70 |
| Simulation intervals over 50 ms | 0 | 2 |
| Display intervals over 50 ms | 1 | 3 |

Build 31 used 227,227 ms of process CPU across 374,500 ms of display windows and delivered 14,743 fresh frames. Passes per logical frame fell 1.90% on the device. CPU varied from 56.44% to 63.45% across individual runs. The change in mean CPU is too small to establish a repeatable reduction. The fixed-clock replay isolates the work saved for matched inputs. In live combat the number of random decisions and attack opportunities varies with timing.

The three display intervals lasted 50.411, 50.144 and 50.142 ms. Each covered three callbacks and consecutive frame numbers. Both simulation intervals over 50 ms were below 51 ms, and one coincided with a collection. Across 1,091 intervals with HP loss, the longest lasted under 43 ms. The highest thermal state was 0. These plugged-in runs do not establish a change in battery drain.

## Combat clock experiment after iOS build 31

The rollback point for the shipping loop and the five device runs is commit `7444a46`.
The alternative scheduler lives in Tests/Core only. The iOS 32 diagnostic button selects
either build 31 timing or one simulation pass per logical frame. It never selects the replay prototype.

### What the device logs establish

Across five 75-second fights, 191,170,642 opportunities produced 14,775 logical frames.
CombatSamples measures one pass in 257. Of 743,857 samples, 742,961 repeated the preceding
millisecond. The RNG advanced during 561,649 of 743,494 sampled actor passes. A repeated
clock value alone cannot establish that a pass was redundant.

| Record | Use for this experiment |
| --- | --- |
| Benchmark, CombatCadence | Identify the selected timing, compare opportunities to logical frames and follow total HP. |
| FrameStats, CombatMemory, CombatStats | Keep process CPU, fresh frames, gaps, allocations, collections and damage-related stalls as guardrails. |
| CombatSamples, CombatIdle, CombatRender | Separate repeated clock reads and actor draws from time spent waiting or presenting. |
| CombatDecisions | Stage costs helped locate work. The sample omits the decision outcome, so it cannot establish equivalent behavior. |
| FrameStages, FrameLoop, audio queue details | Keep for diagnosing a recurrence of display or sound stalls. These records cannot identify redundant simulation passes. |

One mode line per fight suffices on the phone. Per-pass state comparisons stay on the PC.
For a separate 20-second, 48-opportunity probe, 13,433 passes started a timestamp group,
3,501 subsequent passes changed encoded actors, 346,392 advanced only the RNG among the
observations and 201,206 left those observations unchanged. The probe also compared targets,
global status, globals, camera, wave counters, particle cursor and global magic activity.

### Input and output of a burst

A group begins at a clock or held-input change. Its input is the time, controls, prior
world and RNG state, and the number of opportunities in the reference schedule. One step
can expire statuses, advance actors, resolve hits, end combat or draw a due frame. A frame
also advances effects and HUD state. Subsequent passes can react to an earlier change
before time advances again.

The experimental loop has its own scheduling logic and reuses the game's domain operations.
After two consecutive unchanged observations with equal RNG consumption, it tries advancing
the random stream for the rest of the group without repeating the actor work. The test checks
the result after every group against a second, independently initialized world. It compares
actor records, targets, spell timers, globals, camera and shake, wave counters, particle
positions and timing, audio events, terminal result, RNG state and count, and every rendered
pixel. The count of opportunities is known only in replay. The stopping rule is empirical,
and unobserved state or a later random decision could invalidate it in other encounters.

Run `dotnet run --project Tests/Core/Atria.Core.Tests.csproj -c Release -- Assets/Game --combat-bursts 1839214261 48 75 auto`.
The last four arguments are battle seed, maximum opportunities per awake millisecond,
duration in seconds and control script (`auto` or `manual`). Encounter seed 123 stays fixed.

| EBAT916, 75 s | Reference passes | Prototype steps | RNG calls in both | First Roland attack | First HP loss |
| --- | ---: | ---: | ---: | ---: | ---: |
| 48 | 1,987,146 | 146,478 | 1,300,145 | 1,300 ms | 2,925 ms |
| 160 | 6,197,786 | 137,101 | 4,312,486 | 5,400 ms | 2,925 ms |
| 540 | 21,827,727 | 145,001 | 13,819,905 | 1,300 ms | 2,925 ms |
| One step per 25 ms | 3,000 | — | 4,334 | 1,475 ms | 2,075 ms |

The three matched replays and ten 20-second runs with 8 opportunities, battle seeds
1, 7, 42, 123 and 903, each automatic and scripted manual, matched on 17,000 frames.
The one-step control first differed visually at 75 ms in all 13 comparisons. This is a
change to battle timing. The player can compare the two modes on iOS before any decision
to change the default. Replay step counts alone do not measure device CPU savings.

### Trying the two modes in iOS 0.19.2-ios.22 (build 32)

The button below the benchmark displays the current mode. Tap to switch from
`Бой · обычный` to `Бой · 1 шаг/кадр` or back. The setting lives in the current
game session and also applies to campaign battles. The benchmark remains isolated
from campaign saves. Closing and relaunching the app restores the default.

The hosted mobile session on Windows completed 75.015 seconds with 2,326 opportunities
for 2,326 logical frames, then returned to the menu and restored the ordinary mode
on a second tap. That host averaged 31.01 frames/s. One pass per frame ties the
simulation frequency to the actual game frame rate, with a nominal 25 ms period.
Use the phone's own logs to measure it there. Compare the feel of movement, attacks,
hit reactions and manual control as well as the benchmark. Remove both diagnostic
buttons and the test cadence before release.

### iPhone 16, build 32, two sessions

Each trial ran the same 75-second benchmark with sound. The phone recorded B A A B B
followed by A B B A A. The `session` and `frameLocked` columns in
`Ios/iPhone16.combat32.csv` identify each battle. The other four build 32 CSVs use
the same chronological numbering. Each mode has five complete battles.

| Measurement | A, original | B, one pass per game frame |
|---|---:|---:|
| Active seconds | 375.059 | 375.050 |
| Outer passes | 188,494,602 | 14,243 |
| Passes per logical frame | 12,741.29 | 1.00 |
| Logical frames/s | 39.44 | 37.98 |
| Fresh frames/s | 39.43 | 37.94 |
| Process CPU, one core | 61.14% | 27.02% |
| CPU ms per fresh frame | 15.51 | 7.12 |
| Fresh frame intervals over 50 ms | 2 | 9 |
| Longest fresh frame interval, ms | 50.15 | 115.10 |
| Game thread allocations, MiB/s | 0.548 | 0.534 |
| Frames with net HP loss | 1,166 | 772 |

The display windows cover 374.491 and 374.446 seconds. CPU and fresh FPS use
totals from those windows. Logical rates use the full active duration. Peak RSS
is cumulative per process. The first fight after each launch reached 306.56 MiB
(B) and 306.52 MiB (A). The session peaks were 355.89 and 338.36 MiB. These
measurements do not establish a memory saving. Net health loss can combine
several hits in a frame. The player reported markedly slower action in B.
The 55.8% reduction in CPU time per second came with a gameplay change.

### iOS 0.19.2-ios.23 (build 33)

A remains the default. The same toggle now selects `Бой · 80 FPS` for B.
The game schedules one pass and one logical frame every 12.5 ms on average.
Alternating 12 and 13 ms deadlines retain fractional time. A delay of at least
25 ms resets the schedule to avoid a long burst of overdue frames. Metal requests
80 FPS during B and can take the latest frame without blocking the simulation.
Count produced and fresh frames separately. The physical display may present fewer.

In a fixed-clock Windows probe using the EBAT916 test party, the first controlled
hero received a single command at 1,100 ms. Walk was held for 500 ms. Attack and
jump each used a separate 60 ms press. The 1 ms column samples the original
controller once per millisecond for comparison. It does not emulate A's CPU load.

| Time from command or between poses, ms | 1 ms sampling | 40 Hz | 80 Hz |
|---|---:|---:|---:|
| First walking pose intervals | 60 | 75 | 62–63 |
| First airborne stage | 220 | 300 | 250 |
| First attack back to idle | 243 | 300 | 287 |

`CombatAnimationRuntime.Advance` advances one pose and schedules the next from
the time it actually ran. Each late pose shifts the next deadline. Displacement
and combat events also run there. The next experiment should separate simulation
time from presentation, preserve the event order at crossed deadlines, and
measure input latency. iOS touch already queues transitions. Physical controller
sampling still runs on the Metal callback. Preserve input ordering, release
edges and focus resets when moving capture off the display clock.

The hosted iOS session on Windows ran B twice with silent test devices.
The run concurrent with compilation produced 5,606 frames in 75.011 seconds.
The repeat produced 5,985 in 75.006 seconds (79.79/s). Both recorded one
opportunity per frame and returned to the menu, where the toggle restored A.
A separate schedule check covered 6,000 deadlines, a paused redraw, recovery
from a stall and preservation of a custom period.

### iPhone 16, build 33, five consecutive B trials

The device recorded one session, five complete EBAT916 battles with seed 123,
six allies and nine enemies, and a 12,500 µs target interval throughout. Each
battle ran for one round. The player judged the tempo and animations close to A.

| Trial | Logical frames | Logical FPS | Fresh FPS | CPU, one core | Longest fresh interval, ms |
|---|---:|---:|---:|---:|---:|
| 1 | 6,001 | 80.01 | 60.02 | 42.87% | 33.53 |
| 2 | 5,996 | 79.94 | 59.95 | 42.89% | 49.21 |
| 3 | 6,001 | 80.01 | 60.00 | 42.80% | 33.51 |
| 4 | 5,996 | 79.94 | 60.00 | 42.88% | 66.34 |
| 5 | 6,001 | 80.01 | 60.05 | 42.73% | 33.18 |

| Five trials per variant | 32 A | 32 B | 33 B |
|---|---:|---:|---:|
| Logical frames/s | 39.44 | 37.98 | 79.98 |
| Fresh frames submitted to Metal/s | 39.43 | 37.94 | 60.00 |
| Process CPU, one core | 61.14% | 27.02% | 42.83% |
| CPU ms per fresh frame | 15.51 | 7.12 | 7.14 |
| Highest window p99, ms | 34.35 | 35.33 | 17.71 |
| Fresh intervals over 50 ms | 2 | 9 | 1 |
| Logical intervals over 50 ms with HP loss | 0 | 3 | 0 |
| Game thread allocations, MiB/s | 0.548 | 0.534 | 0.555 |
| Effect buffers taking over 50 ms to submit | 228/6,271 | 160/4,400 | 319/5,800 |

Build 33 ran 29,995 passes for 29,995 logical frames in 375.027 active seconds.
The 40 display windows cover 374.446 seconds, 160.387 CPU seconds and 22,468
fresh submissions. Window boundaries exclude some frames. The renderer observed
7,470 skipped sequence numbers, or 24.95% of observed sequence advances. With
60.08 callbacks/s the latest-frame policy drops intermediate images even when
the display cadence is steady. Fresh submissions measure application output.
Physical scanout and battery use were not measured.

The only fresh interval above 50 ms occurred in the first window of trial 4.
That battle also had a 63 ms logical interval without HP loss and with a GC.
The counters cannot tie them to the same instant or establish causality.
The longest logical interval with HP loss was 26 ms. Peak RSS reached 304.70
MiB in the first battle and 346.98 MiB for the session. RSS is a cumulative
high-water mark. Thermal state stayed at 0. The fraction of late audio buffer
submissions rose from 3.64% to 5.50%. These timings stop at buffer submission.

Relative to 32 A, process CPU fell 29.9% and fresh FPS rose 52.2%. Compared with
32 B, CPU increased 58.5% as fresh FPS rose 58.1%. Keep 33 B as the reference
for separating simulation from rendering. First check which frame updates mutate
combat state. Skip only redundant drawing and copying, retaining event order
and validating the same state, inputs and random sequence against 33 B.
The perceived tempo alone cannot establish equivalent combat mechanics.

## Optimization plan

The [fourth plan](OptimizationPlan.md) has [fourteen stages](OptimizationPlan.md#порядок-работы). Stage 6 profiles the whole game. Stages 7 and 8 separate demand for frames from the cost of composing each frame. Stage 9 covers coordination and the recovery work formerly called stage 6. [The mapping](OptimizationPlan.md#соответствие-версии-3) preserves the meaning of the earlier records. These are planned experiments. The results above concern earlier builds.

Build 16 remains the historical reference for live combat profiling. For the next rendering experiment use build 33 B at identical simulation times. Compare gameplay separately with A before changing the default.

## Build 34 unplugged reference protocol

AtriaProbe 0.19.2-ios.24 (bundle 34) keeps build 33 combat, the diagnostic A/B switch and the 75-second fixture. The application package passed ARM64 verification including 130 resources. The phone reported build 34 after installation. The Windows-hosted iOS check used the **packaged** assets directory and reached a 1920×1080 town after starting a game. It uses silent substitutes for device audio and movies.

In a build with `ATRIA_FRAME_STATS=1`, [GameScreen](../Src/Hosts/Ios/Swift/Sources/AtriaProbe/GameScreen.swift) reports changes in foreground activity and battery source to [FrameStatistics](../Src/Platforms/Ios/Swift/Sources/AtriaProbe/FrameStatistics.swift). It samples on the main actor at start, stop, power-source changes and the end of existing frame windows (roughly ten seconds, or on scene or size changes after at least one second). There is no power timer or per-frame battery query. The host restores battery monitoring if it enabled it. Display brightness, volume and Low Power Mode are read only.

- Disconnect all chargers before launch. Select B, leave the menu alone for about a minute, then play normally from a save for a total of about 30 minutes. Include dialogue, the village, map, inn, combat and XP distribution. Keep the same route and comparable brightness, audio route, volume, power mode, starting battery level and thermal conditions for the next comparison. Keep the benchmark separate.
- Save progress, background the app while still unplugged, return, then reconnect. Read the host log with [Read-Logs.py](../Build/Ios/Read-Logs.py). Keep private logs under the ignored staging directory. Use the last valid sample before suspension if the process was terminated.
- Order `PowerStats` by monotonic `tickMs` within a launch. Window reports are written asynchronously. Group by launch and positive `segment`. The events are `start`, `window`, `source` and `stop`. The same discharge may span multiple scenes. A stopped, unknown or externally powered interval must never bridge two segments. State raw values are 0 unknown, 1 unplugged, 2 charging and 3 full. A missing battery level or screen brightness is logged as −1. Segment 0 is excluded.
- [BatteryRun](../Src/Platforms/Ios/Swift/Sources/AtriaProbe/BatteryRun.swift) reports elapsed `unpluggedMs`, initial `startPct`, current `batteryPct` and signed `dropPp` in percentage points. Use the last reading for a segment. Summing cumulative drops would count the same charge many times. For a sufficiently long run, compute points per hour as `dropPp × 3600000 / unpluggedMs`. Keep upward corrections. Short, flat or interrupted runs do not establish savings.
- Compare ranges of `brightnessPct`, system output `volumePct`, `lowPower` and the thermal state in `FrameStats`. These are system snapshots. They cannot measure speaker loudness, panel luminance, individual app energy or sub-window changes. The [battery level](https://developer.apple.com/documentation/uikit/uidevice/batterylevel) is the system estimate for the whole phone. Extra printed decimals do not increase its resolution. Repeat or extend the run if a single battery step would change the conclusion.
- Use summed `cpuMs` divided by summed `ms` for process CPU in single-core units and summed `new` per measured second for distinct frame submissions. A window percentile describes that window only. A static scene can legitimately have few fresh frames.

The [Swift fixture](Ios/BatteryRunChecks.swift) checks a 30-minute discharge, a charger, missing readings, upward correction and suspend/resume. Run it with the staged Swift toolchain on Linux.

```sh
swiftc -lm -D ATRIA_FRAME_STATS Src/Platforms/Ios/Swift/Sources/AtriaProbe/BatteryRun.swift Tests/Ios/BatteryRunChecks.swift -o /tmp/atria-battery-checks
/tmp/atria-battery-checks
```

## PC replay of build 33 B

The production C# code and assets at the start of this test matched `50cfaea`. The source of A before the timing switch is tagged `combat-before-rewrite-ios31` at `7444a46`. [Build 33's five device runs](Ios/iPhone16.combat33.csv) remain the reference for perceived tempo and CPU. They contain aggregates. The [recording](Core/Combat/Build33B.samples.csv) is a Windows capture at the existing host boundary with scripted controls. It cannot reconstruct touches from those five device logs.

### Combat step contract

1. [RunPendingBattle](../Src/Core/Runtime/GameSession.Combat.cs) owns the pending flag, reentry guard, region, pre-battle autosave, encounter seed and selection. It binds the selected party before creating the separate battle RNG. Keep this code outside both test drivers. Each driver gets its own party, assets, input history, clock, sound sink and RNG. The comparison boundary is the construction of [CombatExecutionHost](../Src/Core/Game/Combat/CombatExecutionHost.cs) in [CombatReplay.Open](Core/Combat/CombatReplay.cs).
2. On a focused B session with input waiting available, an early wake preserves the edge and waits again. A due pass pumps input and music, samples the clock once, expires due status banks and starts the input sample. Held and edge queries consume the supplied control state in legacy call order. The initial deadline is the starting clock. [CombatRenderSchedule](../Src/Core/Game/Combat/CombatRenderSchedule.cs) advances by alternating 12 and 13 ms. Lateness of at least 25 ms rebases to the actual sample before adding the interval. No invented catch-up steps.
3. [CombatSerialCoordinator](../Src/Core/Game/Combat/CombatSerialCoordinator.cs) checks active global magic once. A spell already running skips both actor work and hits. Otherwise actors run in order, including pending waves and decisions. A nonzero actor result terminates immediately, before hits, debug keys or drawing. If an actor started global magic on a continuing pass, the hit scan still runs. The original melee, projectile and magic tests retain the current rectangles.
4. A continuing pass processes held debug keys. When due, it checks the pause toggle, composes **stateful** visuals, handles frame input and presents the cache. It updates the serial and deadline last. A frozen iteration reuses the last sampled time, with no outer pump, expiry, actor or hit pass. Even the iteration that clears pause finishes rendering. A separate cached presentation cannot advance effects or consume input. Background suspension is independent of native pause.
5. The observable result includes the updated world and RNG, actor counts and result, hit effects, HP and mana, sound order, scene and particle state, serial, deadlines and image. After terminal return, the session handles fixed rewards, XP, audio and resource disposal. [CompleteBattleReturn](../Src/Core/Runtime/GameSession.CombatReturn.cs) finalizes stats for both codes 1 and 2 and applies script and world restoration. A time-limited test does not synthesize a victory or run the award pipeline.

### Repeat and diagnose

Use PowerShell from the repository root with the same assets. The two worlds start independently. Each sampled opportunity compares dispatch results, next deadline, RNG state and call count, ordered sound IDs, globals, targets, actor records, command and animation cursors, sampled scene and particle fields and all cached pixels. A difference stops the pair with step, clock, first detected mismatch, random cursors, deadlines, up to five samples and four preceding leader markers. Actor failures include the slot and command, sequence, frame and deadline on both sides. A record offset refers to [CombatActorCodec](../Src/Core/Resources/CombatActorCodec.cs). The checkpoint is **after dispatch**. It cannot identify an internal event that left no observable difference. Buffered audio uses load-order IDs and raw waves use length. These checks do not establish audible parity.

```powershell
dotnet build Tests/Core/Atria.Core.Tests.csproj -c Release -m:1 -p:ATRIA_FRAME_STATS=1
if ($LASTEXITCODE) { throw 'Build failed' }
$test = 'Tests/Core/bin/Release/net10.0/Atria.Core.Tests.dll'
$rows = dotnet $test Assets/Game --replay-combat-b Tests/Core/Combat/Build33B.samples.csv
if ($LASTEXITCODE) { throw 'Replay failed' }
$expected = Get-Content Tests/Core/Combat/Build33B.expected.txt
if (Compare-Object -CaseSensitive -SyncWindow 0 $expected $rows) { throw 'Baseline changed' }
```

For a **new** capture write `dotnet $test Assets/Game --record-combat-b` to a separate CSV. Recording uses a real stopwatch and waits, replay uses only the supplied times. The start is 1000 ms, the encounter seed is 123 and the battle seed is 1839214261. The 5,974 rows end at +75,002 ms, with 143 repeated times and a longest gap of 179 ms. Preserve row order even for equal timestamps. A row gives the elapsed milliseconds, held binding index (−1 released, 4 attack, 5 jump) and both signed joystick axes. Manual playback includes 52 attack presses and 26 jump presses, with releases implicit in successive samples. Automatic playback consumes the same clock with neutral controls. The recording covers sampled state, including simulated stick changes. It has no record of physical input transitions between samples.

| Independent pair | Steps | End ms | Passes gated by global magic | Leader airborne samples | Sound commands | Battle RNG calls |
|---|---:|---:|---:|---:|---:|---:|
| SBATTL02, two starting heroes, manual | 1,174 | 15,002 | 92 | 0 | 53 | 1,994 |
| EBAT916, manual | 5,974 | 75,002 | 1,011 | 212 | 962 | 6,063 |
| EBAT916, automatic | 5,974 | 75,002 | 1,012 | 130 | 1,069 | 6,722 |
| EBAT916, forced spell and delayed wave | 934 | 12,002 | 324 | 0 | 181 | 839 |

All four pairs matched. The last fixture requests effect 106 at sample index 10 and sets spawn condition 7 on slot zero. The wave cannot activate until the absolute clock exceeds 6000 ms. [Expected SHA-256 digests](Core/Combat/Build33B.expected.txt) cover the selected initial and per-step state, sound order and all produced images. Both sides currently run the same legacy path. The saved digests also catch changes common to both sides. To evaluate a replacement, keep the left side unchanged and replace only the right driver. Preserve the same input samples and seeds. No claim of equivalence with A or independence from display cadence follows from this test.

Negative control during verification temporarily subtracted one HP from the second SBATTL02 world immediately after dispatch at zero-based step 20. The comparator stopped at +427 ms on slot 11 with 208 versus 207 HP, sequence 0, bound frame 2 and zero RNG calls in both worlds. Removing the injected difference restored all four reference digests.

The existing [early-exit tests](Core/Combat/CombatSchedulingTests.cs), [real host tests](Core/Combat/CombatExecutionHostTests.cs), [wave tests](Core/Combat/WaveManaTests.cs), 168 air-attack checks and [107 SBATTL02 rows](Core/Combat/SBATTL02.baseline.csv) still pass. The older burst experiment is separate and needs a known pass count.

### Cost of Core diagnostics

[Ten alternating pairs on Windows](Core/Combat/Build34.cost.csv) used Release builds of the same test project with `-p:ATRIA_FRAME_STATS=0` and `=1`. Save each output directory separately and run `dotnet <path-to-Atria.Core.Tests.dll> Assets/Game --combat-cost` in fresh processes with `DOTNET_TieredCompilation=0`. Reverse the order every pair. Each process warms up a different world for 600 steps and measures 3,001 opportunities over 75 simulated seconds, including time zero, with 25 ms increments in both binaries. The common schedule avoids changing the amount of work. This test has no real-time waiting, per-step verification or digest computation inside the timed loop.

All 20 final images matched with 4,335 RNG calls. Median process CPU was 1,125.0 ms plain and 1,140.6 ms instrumented. Median **paired** change was +2.08%, ranging from −13.16% to +9.10%. Median wall times were 1,210.65 and 1,194.95 ms. Median calling-thread allocations were 36,052,728 and 36,052,832 bytes. The spread is too large to claim a precise small effect. These figures cover compiled Core diagnostics only. They exclude Swift, Metal, actual audio, phone logging and battery queries.

## iPhone 16 build 34 ordinary play

December 19, 2026. AtriaProbe 0.19.2-ios.24, iOS 27.2.1. One launch, normal campaign, eleven completed fights in B (12,500 µs target) and eleven post-battle autosaves. The current session recorded no fatal error. The independent error file contains an older settings exception from a different namespace. [GameExports](../Src/Hosts/Ios/GameExports.cs) rotates the session log on launch and writes the error file only on failure. The latter cannot be attributed to this run.

[Power samples](Ios/iPhone16.power34.csv) · [Frame windows](Ios/iPhone16.build34.csv) · [Frame stages and peaks](Ios/iPhone16.frames34.csv) · [Main loop and sound](Ios/iPhone16.gaps34.csv) · [Combat counters](Ios/iPhone16.combat34.csv)

Tables use relative time and zero-based window IDs. No device identifiers, absolute timestamps, save data or dialogue are included. The power table links each window to its segment, including combat windows named battle1 through battle11 in order. It rounds percentages to two decimals. The managed combat table omits benchmark-only fields. No exact per-fight elapsed timer was available. Its counts include intervals outside the Swift frame windows.

### Battery and conditions

All 268 samples reported unplugged power and Low Power Mode off. The recorded span was 2,060.109 s, including two short inactive gaps totalling about six seconds. Foreground time was 2,054.117 s. The last event was loss of focus in the main menu. No resume after that last event appears in this capture.

| Foreground interval | Seconds | Samples | Battery, start → end | Brightness | System volume |
|---|---:|---:|---:|---:|---:|
| 1 | 717.818 | 95 | 30% → 30% | 25–50% | 25% → 20% |
| 2 | 0.771 | 2 | 25% → 25% | 50% | 20% |
| 3 | 1,335.528 | 171 | 25% → 25% | 25–50% | 20% |

The only level change was between the last sample of segment 1 and the first sample of segment 2, 4.151 s later. The two endpoints differ by five percentage points for the whole phone. The readings do not locate when that charge was consumed. A zero within-segment change is inconclusive. Avoid estimating an hourly rate, individual scene drain or an energy saving from this run. The longest uninterrupted sample was 22 min 16 s and screen brightness changed. For an energy comparison, keep this build as the control and repeat a matched route before and after the change, with constant brightness, volume, power mode and comparable initial thermal conditions. Extend the test until the control shows multiple level changes. If values only update on resume, record comparable endpoint observations separately from active time.

### Performance by scene

262 measured windows covered 2,021.842 s (98.43% of foreground time). Scene and resolution changes close windows. Short tails under one second are omitted. The process used 769.2 CPU seconds, or 38.04% of one core across measured windows. Peak RSS was 324.06 MiB. Every measured thermal state was 0. This is a system thermal category, not a thermometer reading.

| Scene | Measured seconds | CPU, one core | Fresh frames/s | Over 50 ms | Longest interval, ms |
|---|---:|---:|---:|---:|---:|
| All gameplay except main menu and movie | 2,007.424 | 38.28% | 59.99 | 17 | 66.61 |
| Combat | 795.630 | 43.12% | 60.07 | 0 | 35.51 |
| Interiors | 416.735 | 32.44% | 59.96 | 9 | 66.61 |
| Settlements | 326.034 | 41.10% | 59.95 | 2 | 66.22 |
| Dungeons | 205.148 | 32.79% | 60.03 | 2 | 65.46 |
| Shop | 70.474 | 34.61% | 59.99 | 0 | 46.59 |
| World map | 56.717 | 32.56% | 59.63 | 2 | 50.79 |
| Inn | 40.297 | 31.80% | 59.95 | 0 | 31.51 |
| Status | 36.508 | 38.28% | 59.85 | 1 | 50.43 |
| Party selection | 29.142 | 31.46% | 59.71 | 0 | 33.62 |
| XP distribution | 22.831 | 32.04% | 59.79 | 1 | 63.86 |
| Save | 5.202 | 40.22% | 59.40 | 0 | 46.13 |
| World entry | 2.706 | 29.42% | 59.50 | 0 | 19.01 |

The remaining windows covered 8.716 s of main menu and 5.702 s of movie. The 4,228 ms main-menu interval spans 254 callbacks between successive distinct frames. The peak callback gap was 18.75 ms. This is consistent with an unchanged menu. The menu sample is too short to establish steady idle power. The movie uses a separate playback path. Fresh frame rates measure submissions to Metal.

The 17 gameplay intervals over 50 ms were spread over 15 windows outside active combat. In every one of those windows the worst interval spanned three or four callbacks, with consecutive Core sequence numbers, zero missing drawables and a maximum gap between callbacks below 17 ms at the peak. Inspect when Core publishes a changed scene before blaming GPU time. Window peaks do not describe the second slow interval in each of two windows.

### Where to investigate next

- Combat accounted for 44.60% of measured CPU seconds. The phone submitted 47,794 distinct combat frames, at 7.18 CPU ms per fresh frame. The worst combat window p99 was 18.94 ms. Build 33 B measured 42.83% CPU and 60.00 submissions/s on five fixed EBAT916 benchmarks. The story battles used different teams and scenes. Their 43.12% CPU cannot establish a version regression.
- The managed counter recorded 63,788 logical frames and 63,799 outer passes including eleven terminal passes. All eleven fights returned code 1. Of 63,777 measured logical intervals, 761 had an HP decrease. Their maximum was 17 ms in truncated whole milliseconds. No logical interval exceeded 50 ms. The counters do not show the earlier repeated hit-related stalls.
- [CombatFrameTimings](../Src/Core/Game/Combat/CombatFrameTimings.cs) measured mean wall times of 0.516 ms for logical composition including UI and 3.333 ms for the presentation call. Sampled actor and hit phases took about 25.0 µs and 0.81 µs respectively over 248 sampled actor passes. These are different measurements from process CPU. The presentation path includes the [frame copy](../Src/Core/Game/Combat/NativeCombatPresentationHost.cs), [artwork composition](../Src/Core/Runtime/GameSession.Artwork.cs) when available and [mobile publication](../Src/Platforms/Ios/MobilePresenter.cs). The timings do not isolate which operation dominates.
- Swift observed 15,841 skipped intermediate sequences in addition to 47,794 fresh submissions, about 24.9% of the sequence increments tracked inside combat windows. This fits 80 Hz simulation feeding roughly 60 Hz presentation. It is a reason to isolate stateful updates before avoiding unnecessary image work. Preserve every required logical step, hit, cue and input. Do not infer that a quarter of CPU can be recovered.
- Six of 5,135 combat effect submissions exceeded 50 ms from enqueue to scheduling. All six fell in window 190 of battle 9, with 111 submissions, zero effect loads, a maximum scheduling delay of 132.858 ms and a maximum fresh-frame interval of 17.32 ms. The [audio counters](../Src/Platforms/Ios/Swift/Sources/AtriaProbe/FramePath.swift) measure scheduling, not audible onset. Track recurrence separately from display stalls. The deferred audio work stays separate.
- Managed combat telemetry recorded 96 generation-0 collections and about 415 MiB of cumulative calling-thread allocations over eleven battles. These are not retained heap sizes. The allocations, peak RSS and stable frame rates alone do not determine whether memory leaks exist.

## PC combat display independence

Stage 2 uses the [build 33 B recording](Core/Combat/Build33B.samples.csv) and the [same four reference digests](Core/Combat/Build33B.expected.txt) as stage 1. The pre-extraction source is [89a2575](https://github.com/maltyyev/atria2/commit/89a2575). Run [the reference comparison](#repeat-and-diagnose) first. In the same diagnostic build run the second command below.

```powershell
$test = 'Tests/Core/bin/Release/net10.0/Atria.Core.Tests.dll'
dotnet $test Assets/Game --combat-display-rates Tests/Core/Combat/Build33B.samples.csv
if ($LASTEXITCODE) { throw 'Display comparison failed' }
```

Before and after extraction a temporary per-step probe compared 14,056 checkpoints across the four reference scenarios. It recorded the dispatch result, deadline, RNG, ordered audio, state and pixel digests. Every checkpoint matched. The probe was removed. The checked-in aggregate digests remain unchanged and can detect a change shared by both drivers.

The [display comparison](Core/Combat/CombatReplay.cs) runs two independent worlds. One draws every logical step. The other always advances the same input, clock, actors, hits, particles, HUD and UI with `present: false`. It requests the latest image only at sample boundaries. Positive rates schedule one request at time zero plus the whole intervals elapsed since then. Several requests can land on one step. Irregular mode requests three images at index 0 and one at indices 1, 4 and 7 in every 31-step block. No request triggers a change in the logic schedule.

| EBAT916 manual, 75,002 ms | Steps | Distinct steps drawn | Presentations |
| --- | ---: | ---: | ---: |
| No requests | 5,974 | 0 | 0 |
| 30 Hz | 5,974 | 2,244 | 2,251 |
| 40 Hz | 5,974 | 2,982 | 3,001 |
| 60 Hz | 5,974 | 4,400 | 4,501 |
| 80 Hz | 5,974 | 4,997 | 6,001 |
| 120 Hz | 5,974 | 5,226 | 9,001 |
| Irregular | 5,974 | 772 | 1,158 |

All seven pairs matched at every checkpoint, with 962 ordered sound commands and 6,063 RNG calls per manual run. Irregular auto play matched with 1,069 sounds and 6,722 RNG calls. The spell and wave pair matched over 934 steps. The 75-second recording ends before a natural victory. For a separate end-of-battle check both SBATTL02 worlds clear enemy and pending slots after ten steps. Both return victory with rewards on step 11, including the world that never requests an image. [Host tests](Core/Combat/CombatExecutionHostTests.cs) also switch leader, expire protection immediately before a real projectile hits and check the visible target receives the mana ring tick. Delaying the first draw past changes to live actors and the notice yields the same image.

The only retained snapshot belongs to the serial combat owner. Asking for pixels materializes it once. The next logical step reuses its storage, so a later render thread would need an explicit handoff. The display tests compare Core RGB565 pixels on common steps. They simulate image demand and do not measure physical refresh, GPU work, audio latency or battery drain. Normal play still requests every scheduled image. Production pacing, AI and collision rules are unchanged.

### Allocation check with every image requested

Three alternating [diagnostic cost runs](#cost-of-core-diagnostics) per revision used the existing build 34 PC binary and the stage 2 binary. Over 3,001 steps, the control allocated 36,052,832 bytes on the calling thread in each run. The revised code allocated 35,017,312, 35,004,976 and 35,004,976 bytes. The median fell by 1,047,856 bytes (2.91%). The particle pass appends directly to the reused sprite list and keeps the transform and input delegates for the battle. Every run ended on the same image digest and 4,335 random calls. This is cumulative allocation, independent of peak resident memory. Other builds and replays were running concurrently, so CPU timings from these runs are unsuitable for estimating a speedup.

## iPhone 16 build 36 ordinary play

December 20, 2026. AtriaProbe 0.19.3-ios.2, iOS 27.2.1. The uninterrupted foreground session lasted 2,783.056 seconds. All 22 campaign fights used B (12,500 µs target) and each had a post-battle autosave. The 375 measured windows covered 2,725.325 seconds (97.93%) and used 1,095.48 CPU seconds (40.20% of one core). CPU and frame rates below use total measured time in each group. Fresh frames count completions with a new Core sequence number. Gaps are measured between these completions within a window.

| Scene and frame size | Seconds | CPU, one core | Fresh frames/s | Gaps over 50 ms | Longest gap, ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| Combat, 640×480 | 1310.288 | 42.97% | 60.04 | 2 | 66.47 |
| Interiors, 640×480 | 508.161 | 33.57% | 59.94 | 8 | 69.49 |
| World map, 640×480 | 255.773 | 33.21% | 59.64 | 15 | 82.92 |
| Dungeons, 640×480 | 218.561 | 33.33% | 60.00 | 3 | 52.13 |
| Mercenary village, 1920×1080 | 181.611 | 66.06% | 59.94 | 2 | 50.57 |
| Other settlement windows, 640×480 | 119.328 | 32.15% | 59.69 | 3 | 67.02 |

**Combat.** Combat took 51.4% of process CPU time. The first eleven fights averaged 42.91% and the next eleven 43.08%, both at 60.04 fresh frames/s. The [build 34 route](#iphone-16-build-34-ordinary-play) averaged 43.12% in eleven different battles. The routes cannot establish a speedup. Within combat windows, 78,669 fresh frames and 26,102 skipped sequence numbers imply 79.96 sequence advances/s, with 24.91% skipped. The full managed battles recorded 105,033 logical frames, including window boundaries. Preserve all logical steps when testing less frequent image preparation.

Of 1,660 managed intervals with HP loss, the longest was 19 ms in whole milliseconds. Four other managed intervals exceeded 50 ms. Three coincided with a generation-0 collection. The counters cannot align them with the two long Metal intervals or establish a cause. One of 7,240 combat sound buffers took over 50 ms to schedule (54.55 ms). Audibility was not measured.

**Village.** The iPhone package has one 1080p settlement, `01MERCEN`. A 75.7-second stretch averaged 70.67% CPU. Across all 1080p settlement windows, frame acquisition and texture upload together took 3.54 ms per fresh frame, compared with 0.72 ms in 640×480 settlement windows. These are elapsed times including possible waits. The share of settlement time at 1080p changed from 29.1% in build 34 to 60.3% in build 36. Hold scene, animation, resolution and input constant when testing partial updates.

**Map.** Five of the session’s 37 long gaps occurred on the map between 35:40 and 36:20 elapsed. The worst spanned five draw callbacks between consecutive sequence numbers. The callbacks spent a combined 21.81 ms in the block covering UI refresh and input. Another 59.00 ms elapsed between callbacks. GPU time was 0.48 ms. No window reported a missing drawable. Record the relative timing of input, Core publication and frame acquisition before assigning a cause. Only the worst interval per window has a detailed breakdown.

**Power and memory.** All 377 samples showed unplugged power with Low Power Mode off. Brightness varied from 25% to 50% and volume from 25% to 20%. The only battery change was from 100% to 95%, first observed at 44:02. A matched test spanning multiple level changes is still required. Thermal state stayed at 0 in all measured windows. Peak RSS reached 360.5 MiB by 29:59 and stayed there for the remaining 16:24. Measure retained memory separately. See the [next checks](OptimizationPlan.md#приоритеты-после-сборки-37).

## iPhone 16 build 37 ordinary play

December 20, 2026. AtriaProbe 0.19.3-ios.3, iOS 27.2.1. Two sessions included 1,096.859 and 2,602.079 seconds in the foreground, including menus and pauses. The 507 measured windows covered 3,613.197 seconds (97.68%). Both sessions resumed outside combat. The player separately confirmed correct behavior when resuming active and paused combat on iPhone. This manual check closes [stage 3](OptimizationPlan.md#3-ввести-игровые-часы-и-планировщик). Both launches recorded `pause` before `main`. Check the visible screen and the initial focus events together.

| Scene and frame size | Seconds | CPU, one core | Fresh frames/s | Gaps over 50 ms | Longest gap, ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| Combat, 640×480 | 1134.479 | 42.75% | 60.04 | 1 | 62.93 |
| Interiors, 640×480 | 837.232 | 33.64% | 59.95 | 10 | 132.51 |
| World map, 640×480 | 509.267 | 32.92% | 59.81 | 12 | 69.09 |
| Dungeons, 640×480 | 347.121 | 32.31% | 60.06 | 0 | 30.46 |
| Mercenary village, 1920×1080 | 32.088 | 63.57% | 59.71 | 1 | 60.41 |
| Other settlement windows, 640×480 | 263.691 | 32.23% | 59.81 | 2 | 65.96 |

**Combat.** All 18 fights used B. Across combat windows, Metal received 68,112 fresh frames and skipped 22,606 intermediate sequence numbers (24.92%). The longest of 1,092 managed intervals with HP loss was 22 ms. Three fights had a maximum dispatch delay above 25 ms, peaking at 67.629 ms. A per-fight maximum cannot tell how often the schedule shifted or how much time was lost. Routes differed from build 36.

**Frame delivery.** Across all scenes 28 gaps exceeded 50 ms in 27 windows. For each window's worst gap, the sequence advanced by one over three to eight Metal callbacks. The longest gap occurred in an interior shortly after returning to the app. No window reported a missing drawable. Distinguish a cached static frame from a delayed response before counting visible stalls.

**Memory and power.** Peak RSS rose from about 314 to 384 MiB late in the second session. Check current resident and managed memory on repeated visits. Battery readings were 90% to 90% and 75% to 65%. The last drop from 70% to 65% was first observed after a 9 min 36 s interruption. These readings cannot establish foreground consumption per hour.

## Build 38 input and frame timing

AtriaProbe 0.19.3-ios.4. [Stage 4](OptimizationPlan.md#4-перевести-ввод-на-команды-и-события) retains the existing scene bindings. iPhone controller changes now arrive from GameController callbacks. The host resends the current state on activation. Touch remains an independent source. Keyboard and mouse transitions keep their message times. Each binding keeps unconsumed presses in arrival order. The scene retains its existing priority when several different actions are ready.

The Windows and Xbox gameplay hosts sample connected controllers independently of drawing, waiting 8 ms between reads. Empty slots are probed at 1,500 ms intervals. The worker only captures snapshots. Simulation and AI stay on the game thread. A press entirely between two hardware reads can still be missed. Measure actual spacing on the target hardware before drawing conclusions about the minimum detectable tap.

**PC checks.** Core, contract checks, managed iOS transport tests and Windows controls and dialogue tests passed. A scripted controller pressed and released X before a single input poll. The scene saw one attack and a released button. The managed mobile session loaded the staged assets, entered the 1920×1080 village and closed cleanly with silent test devices. The Xbox host compiled. The iOS ARM64 package passed verification with 130 resources. Hardware checks remain open.

**Reading the next device log.** Match `SceneFrame` in the managed log to the Swift frame sequence by `from` and `to` within the same run. For main-loop scenes, `inputMs` records arrival at the adapter and `actionMs` records consumption. A value of −1 means no one-shot command was recorded. `startMs` and `endMs` bracket the latest step. `publishMs` and `copyMs` mark publication and acquisition. Acquisition is earlier than physical display. Cached repeats carry the last command forward. Reports cover long acquisition gaps and sample ordinary commands at most four times per second. Moving, autosave and collection markers are correlations. Check transitions and suspend boundaries before attributing a stall.

Compare `rssBytes`, `heapBytes`, `collections` and `peakRSS` in matching FrameStats windows after warm-up. Repeat a route from the map through an interior and combat back to the starting scene. Check the first screen after a cold launch, rapid taps, held movement, switching devices, focus loss and controller reconnection. Keep scenario and benchmark results separate.

## Build 39 navigation and dialogue

**Device evidence from build 38.** The player mostly used a controller and reported no delayed action. Of 481 sampled commands, 449 were read within 50 ms. Six entries were older than a second (1,501–109,166 ms). All six corresponding acquisition intervals were 17 ms. In the inn, sequence 14,232 carried a 109,166 ms old press after dialogue. The nested dialogue kept rendering during the gap between main-loop observations. Build 38 did not identify the button, source device or affected state. None of these six records establishes a visible freeze or explains the individual action.

**Reproduction on PC.** A managed mobile session with the actual ground1.amf, isolated player data and a synthetic pad walked from (4,4) to (4,5). After returning the stick to neutral and waiting about 1.8 seconds, A opened the menu at index 1. The log showed a 1,939 ms old direction. Movement had already read the held state. The menu later consumed the pending press. After [navigation handoff](../Src/Core/Runtime/Input/InputRouter.cs) the same route opened at index 0. A fresh deflection advanced to 1 once. Scope changes retire the outgoing navigation bindings before polling fresh input. There is no age cutoff or new debounce interval. A separate new-game run reached the village through 11 dialogue completions.

**Build 39 measurements.** Read the following fields within one session. This is sampled evidence. A frame retains only the latest observed command in the same scene. Ordinary samples are spaced by 250 ms. Acquisition gaps of at least 50 ms, reads aged at least 100 ms and differing context IDs bypass that limit. Uncopied images, identical cached images and overwritten commands may produce no separate sample.

- `SceneFrame` carries an edge ID assigned at routing, device class, semantic action where known, and the mobile contexts at capture by the router and read. A held direction records its first world movement read without draining the press. Compare `read=held` with `read=edge`. The adapter can receive the event before routing. No text, raw key codes or profile contents are recorded.
- `inputMs` is adapter time. `actionMs` marks the read. `changedMs` samples the end of handling when the observed mode, action menu, selection, movement or dialogue state differs. The [dialogue loop](../Src/Core/Game/Dialogue/DialogueModalDriver.cs) checks paging, choice and completion itself. A value of −1 means no observation. Several inputs or a scheduled change may share a step. A difference alone cannot prove causation.
- `publishMs` and `copyMs` mark publication and acquisition. A pending command can span several logical updates before publication. Match `SceneFrame.to` with `FrameSubmit.sequence` in the Swift log. `copyToCommitUs` runs from the return of the native copy call to the return of Metal commit and includes drawable retries. −1 means another image replaced the pending sample. This interval excludes GPU completion and scanout. Do not subtract raw Swift timestamps from managed timestamps.
- Build 38 grouped statistics collection, native UI refresh and core error polling in `inputUs`. The 52,245 µs peak at 28,507 → 28,508 included 36,121 µs in that group. Check `statsUs`, `uiUs` and `errorCheckUs` separately in build 39. Compare a moving scene with a static menu before classifying gaps.

## Build 40 nested navigation

The iPhone build 39 shop trace contained 20 distinct gamepad direction presses read in a later context. Sixteen crossed from 120 to 121 and four from 122 to 123. The oldest was 3,459 ms old when read. This measures the age of a queued press. The player reported that the quantity stayed fixed and the category jumped after cancelling.

To reproduce on the managed mobile host, sell an item from a stack of five. Open the quantity selector with A, hold Up for four polls, release it, press and release Right, cancel with B and poll at neutral. In build 39 the quantity remained at one and the category advanced from zero to one on the neutral poll. Check both D-pad and stick with the touch overlay enabled. Also verify that a held touch changes the quantity once, that a held physical direction cannot cross windows and that releasing and pressing again works immediately.

On the same managed session with build 40, four polls with Up held produced 2, 2, 3, 3 on both D-pad and left stick. After Right, release and B, all three neutral polls retained category zero and row zero. Up, hold, release, Up, release, Down on the touch overlay ended at two. These are PC observations with an isolated save directory.

The [navigation tests](Core/Input/ShopNavigationScopeTests.cs) keep action depth and menu type fixed while switching the window that owns input. Changing either of those values would also clear the queue in build 39 and hide the regression. The [session](../Src/Core/Runtime/GameSession.Controls.cs) identifies the active window before polling devices. The [router](../Src/Core/Runtime/Input/InputRouter.Navigation.cs) retires unused presses and suppresses held controls until release. A fresh press in the same window has no age threshold.

### Build 40 iPhone session

On 23 December 2026, 19:46:35–19:50:39 UTC, the player reported normal operation. The session started in the main menu without a preceding pause. The last inactive period has no subsequent activation in this run. The player had already confirmed resume and controller reconnection in build 39.

| Sampled gamepad commands | Build 39, session starting 19:58 UTC on 22 December | Build 40 |
| --- | ---: | ---: |
| Shop commands with distinct IDs | 44 | 34 |
| Shop commands read in another context | 20 | 0 |

In build 40, all 166 distinct sampled IDs had equal `captureContext` and `readContext`. The sample included 33 status commands, 42 dialogue confirmations and 10 dungeon commands. All sampled inputs came from the gamepad. The player’s report covers the result on screen. The trace does not record exact quantities, item rows or equipment, and 74 first observations have `change=unknown`. This run cannot establish touch coverage or count every press.

For each ID take the first `SceneFrame` and match `to` to `FrameSubmit.sequence` in the same run. The median, nearest-rank p95 and maximum of `actionMs − inputMs` were 11, 30 and 32 ms. For `copyMs − inputMs + copyToCommitUs / 1000` they were 29.46, 47.60 and 69.44 ms. This estimates submission of the first matched sample, which may precede the intended visual change. Neither metric measures physical display latency.

**Work to isolate in [stage 10](OptimizationPlan.md#10-распространить-подход-на-остальные-сцены-графику-и-звук).**

- Shop inputs 49 (Back) and 50 (MenuDown) were 22,064 ms apart. The `FrameStats` window ending 19:47:22 UTC covered 10,003 ms, 601 new images and 3,516 ms of process CPU time (35.15% of one core). The selection arrow animates. Count actual changes and full redraws before estimating avoidable work.
- Managed copy gaps in dialogue were 50, 50 and 66 ms at sequences 3393, 3527 and 3603. The two post-combat dialogue samples at 6987 and 14235 had gaps of 63 and 97 ms. Attribute by sequence, since a nested dialogue can be reported under its parent in host statistics.
- Gaps ending in town (522), world (14698) and dungeon (14906) were 84, 67 and 66 ms. At 14698 an autosave marker and two collections coincided with the interval. ID 562 appears at both dialogue completion (14697) and return to the map (14698). The enclosing step began before the nested dialogue, so `sinceStepMs=−4045` cannot be used as latency. These gaps alone do not establish a visible stall or its cause.

## Build 41 input verification

**Repeat policy.** The quantity screen used to accept a physical direction immediately and again every two eligible polls. Four polls produced 2, 2, 3, 3 from a starting quantity of 1. At 60 eligible polls/s the first repeat could arrive after about 33 ms. The [shop](../Src/Core/Runtime/GameSession.Interiors.cs) and [torch selector](../Src/Core/Runtime/GameSession.Dungeon.cs) now consume the same timed menu commands. A fresh press is immediate, the first repeat is due at 350 ms and each following repeat 90 ms after the previous one was taken. A late poll takes one step. Touch remains edge-only. Retain the old torch counter for checkpoint compatibility and visibility alias 117.

The [regression](Core/Input/ShopNavigationScopeTests.cs) failed first on the missing timed repeat. It now checks 349 polls before the deadline, exact repeat boundaries, a late read, two complete taps between reads, stick movement and focus loss. [Dungeon tests](Core/Dungeon/DungeonTests.cs) reject adjustments from raw held state alone. Core, contracts, full Windows tests, the dialogue and controls suites, and the Windows-hosted mobile menu and world probes passed. The Xbox 0.19.3.1 NativeAOT package passed both local smoke runs and package verification. Checks included controller rearming, focus, menu routing, saves and entry into town. Physical Xbox play remains unverified.

**Windows sampling.** Run `dotnet Tests/Windows/bin/Release/net10.0/Atria.Tests.dll --pad-sampling` after building the Windows tests. On this PC XInput reported zero connected controllers. A synthetic source used the actual [sampling thread](../Src/Infrastructure/Input/SampledGamepads.cs) while the simulation did not poll. Each run delivered both buffered D-pad presses exactly once on the next poll. The six successful deliveries measure retention after capture.

| Run | Intervals | Median / p95 / max, ms | Estimated missed 16 ms pulse | 25 ms | 50 ms |
| --- | ---: | --- | ---: | ---: | ---: |
| 1 | 400 | 13.91 / 22.09 / 39.06 | 8.72% | 0.23% | 0% |
| 2 | 400 | 13.90 / 22.11 / 22.66 | 9.37% | 0% | 0% |
| 3 | 400 | 13.90 / 22.11 / 27.59 | 8.80% | 0.04% | 0% |

For an isolated pulse of duration d with a uniformly distributed start, the unsampled fraction is `sum(max(0, interval − d)) / sum(interval)`. These are estimates from observed Windows scheduling during other build activity. They exclude the cost and timing of a real controller. The requested 8 ms wait is not a guarantee. Do not extrapolate these figures to Xbox hardware or the event-driven iPhone adapter.

**Managed iOS host on Windows.** [Mobile checks](Ios/MobileInputChecks.cs) delivered 8 pad, 8 touch and 8 pad confirmations in three bursts without display requests. Each burst changed the active device and preserved all presses. Five cold launches using the assets from the build 41 app started in `main`. For each launch, the first copied frame following D-pad Down differed from the initial image. Up restored it pixel for pixel. Down/Up times were 47/31, 63/47, 47/62, 62/32 and 47/32 ms. This includes the test’s 16 ms sleep between requests and Windows scheduling. It ends at the managed copy, before any Metal work. Each run entered the 1920×1080 town with separate disposable player data and silent test devices.

**iPhone installation and play.** The 0.19.3-ios.7 ARM64 package passed verification with both diagnostic controls and 130 resources. After the initial provisioning errors, build 41 received a renewed profile expiring on 30 December 2026 at 21:20:08 UTC. In two sessions on 25 December, the first sampled scene was the main menu. The shop traces included 10 gamepad and 21 touch quantity changes. The player confirmed the adjusted D-pad response.

**Reading device traces.** Build 41 compares the active window, shop row, category, quantity, torch cost, status page, actor, equipment and text-list selection. It emits change labels without item or player data. Changed device, window, quantity, category and status reports bypass the usual 250 ms sampling throttle. A held repeat is not a fresh button press. A command can still be superseded before copying. Verify the visible count and first reaction on the device. In build 39, touch ID 237 after resume took 16 ms to read and about 151 ms to the sampled Metal commit. The enclosing step spanned combat and suspension and the state change was unknown. Do not attribute all 151 ms to the input queue.

**Memory evidence.** Build 38 contained three visits to the world map after dungeon combat in one process. The last map samples had current RSS of 330, 339 and 279 MiB and managed heap sizes of 175, 256 and 155 MiB. The process maximum was 373 MiB. This shows that usage can drop. The sample durations were short and the battles differed. Compare the same save, route and observation points on a single build before drawing a retention conclusion.

### Build 41 sampled input and memory

The sessions starting at 11:03 and 15:52 UTC on 25 December each have a host and a managed log. Match `SceneFrame.to` to `FrameSubmit.sequence` **within the same session**. All 430 command records have one matching submission and equal capture and read contexts. Six confirmations have a second observation when the outer step returns from a dialogue (IDs 185, 207, 214 in the first session and 122, 484, 508 in the second). Use the first submitted frame for each (session, ID). Retain the later observation for transition costs. For example, 508 completed a dialogue first and then returned to the map with an autosave.

For the first observations, estimate submission time as `copyMs + copyToCommitUs / 1000`. Use nearest-rank percentiles. This does not measure the time photons reach the player. Reports are sampled, favoring changes and long intervals.

| Sample | Count | Capture to read, median / p95 (ms) | Capture to first submission, median / p95 (ms) | Maximum (ms) |
| --- | ---: | ---: | ---: | ---: |
| Separate presses | 393 | 7 / 28 | 24.6 / 47.6 | 279.6 |
| Shop presses | 90 | 1 / 21 | 18.5 / 45.5 | 49.5 |
| Dialogue presses | 166 | 9 / 25 | 24.5 / 40.6 | 48.6 |

- 414 of the 424 distinct commands had an observed state change. The other ten lack an immediate tracked difference. The largest read delay for a fresh press was 33 ms. For the 31 held samples, the time **from read** to submission was at most 17.7 ms even when the input was 616 ms old.
- Seven fresh presses exceeded 50 ms through submission. Five involved a menu or scene change (59.9–75.7 ms). The two longest were Back in the enclosing dungeon step after combat (IDs 706 and 893). Capture to read took 30 and 3 ms. Read to publication took 242 and 205 ms. The enclosing steps lasted 47.7 and 44.3 seconds including the fights. Neither sample identified the first changed state. Measure the experience window exit and scene restoration separately at stage 10.
- In the second session, the first full ten-second dungeon samples before and after two battles show RSS of 307, 299 and 277 MiB, heap of 206, 153 and 83 MiB and cumulative collection counts of 46, 55 and 64. Peak RSS stayed at 312 MiB after the first of these fights. The map samples lasted only 1.0 and 2.5 seconds. A controlled same-save route on the device remains open.

## Build 42 mid-frame focus loss

**Reproduction.** On 25 December 2026 at 11:05:38.226 UTC, iOS reported the app inactive during the second fight on build 41. The user had only backgrounded the game or locked the phone. At 11:05:38.287 UTC the error log recorded `InvalidOperationException: Combat transport cannot present a closed or inactive surface.` The session worker had exited. Taking focus away between the combat poll and presentation in [CheckSurfaceLoss](Ios/MobileInputChecks.cs) reproduced the same exception before the fix.

**Contract.** The [frame host](../Src/Core/Game/Dialogue/DialogueModalDriver.cs) skips output on inactive, closed or zero-sized windows, including loss during frame composition. Normal combat rechecks the existing pause handler if focus changes while it returns. Closing the window still cancels the session. The diagnostic benchmark still cancels an interrupted run. The iOS and Xbox adapters preserve a brief loss through one poll even when the app becomes active again before that poll.

**PC verification.** The regression test exercises a lost frame, a rapid focus cycle during polling, a zero-sized modal surface during composition, new pixels after recovery, a single music update per active poll and cancellation on close. Mobile checks ran against the staged resources. Core, Windows, dialogue, contract and local Xbox NativeAOT checks passed, including the Xbox host's same-worker resume and input rearm. The 0.19.3-ios.8 ARM64 package passed verification with 130 resources.

**Installation.** The iPhone reported build 42 after the in-place update. All 12 saves and both profile and configuration files matched the pre-update archive byte for byte. The provisioning profile matched the renewed copy. The menu, world input and gamepad/touch handoff probes also passed on PC.

**Device check pending.** In a campaign fight, switch apps, return, resume and repeat with screen lock. Confirm that the same fight continues, the first new action works once and no held direction survives. Check a dialogue or the experience window too. Compare the inactive and active timestamps, first new frame and command, and worker lifetime within the same session.

## Stage 5 attack and projectile order

The reference was the Windows working tree at 5d19670 with the existing local balance and target-counter changes. The same assets and local edits were present on both sides. Reuse the [replay commands](#pc-scene-clocks-and-scheduling) on the same visual revision.

- Four recorded scenarios covered 14,056 simulation steps. State and pixel hashes, sound and RNG counts and terminal results matched the fresh pre-change run. All four state hashes also match the older checked-in sample. Three pixel hashes already differed from that historical sample before this work. The ten [display comparisons](Core/Combat/CombatReplay.cs) matched with no output, with regular output through 120 Hz and with irregular requests.
- [Animation](Core/Combat/CombatFrameSoundTests.cs) crossed five WARRIOR poses without drawing. The scheduled test used deadlines 32 through 160 ms. Cancelling after 96 ms prevented the later strike. [Melee](Core/Combat/CombatHitPassTests.cs) retained an armed attempt across a zero-width rectangle, spent a miss at depth 21, blocked then hit two different targets at depth 20, and verified a second swing, team change, protection, sounds and random order. In the constructed simultaneous strike the second fighter reached zero HP but remained active in launch reaction 8. Its already armed hit still took one HP off the first fighter, once. This is an isolated rules test, not a frequency estimate for ordinary encounters.
- [Particle checks](Core/Combat/CombatParticleTests.cs) cover exact depth and sprite corner contact, priority, continued flight past a guard, loss of the caster, repeated contact, direct buffs, healing and multi-projectile magic. [Summon checks](Core/Combat/NecromancerTests.cs) verify that a replacement does not inherit an attack or immunity.
- After warmup, 4,096 misses over 26 actor slots allocated 131,072 bytes through the read-only collection enumerator and zero through the existing slot span. The production call and test use the same view. This measurement excludes setup and effects on contact.
- Six paired Windows Release runs of `--combat-cost` alternated old/new order. Each ran 600 warmup steps and 3,001 measured steps. Game-thread allocations went from 35,004,872 to 34,952,840 bytes each time (52,032 fewer, about 0.15%). Median elapsed time was 1,199.6 vs 1,192.0 ms. Median process CPU time was 1,625.0 vs 1,570.3 ms, with overlapping ranges of 1,234–1,766 and 1,422–2,047 ms. All runs produced the same image and 4,335 random draws. This establishes a small allocation saving. CPU and iPhone energy gains are unproven.

## Stage 6 recovery and settings

The heading uses plan version 3. The completed checks below now belong to [stage 9 of version 4](OptimizationPlan.md#восстановление-эффекты-и-интерфейс). [The new stage 6](Profiling.md) starts with a review of measurements from all scenes.

The [host test](Core/Combat/CombatExecutionHostTests.cs) first ran against the old mana rule and then against [actor maintenance](../Src/Core/Game/Combat/CombatActorMaintenance.cs). The recipient still comes from the logical bar snapshot before input. While the target bar is visible, only the target's own ring qualifies. At bar expiry the hero qualifies again. Recovery still follows input and appears on the next snapshot. A full bar spends the tick, an absent ring leaves the deadline alone and equality does not trigger another tick. The test switches leaders without drawing.

For health, a call at the exact deadline of 50 ms kept 80 HP and two points in reserve. At 51 ms it restored one HP and spent one point. Another call at 51 ms did not heal again. The displayed value fell from 101 to 91, 90 and 89. This records the old step sizes. It does not establish smoothness on a physical display.

The [settings test](Core/Combat/CombatGlobalUiTests.cs) drew a visible notice 200 more times after the first draw. Thread allocations on Windows Release fell from 168,000 bytes to zero. The raster holds one string per battle, keyed by localization catalog, detail and period. Changing each key changed the pixels. Returning to the original values restored identical pixels. This saving applies only while the settings notice is visible.

All four recorded battles and ten display comparisons repeated the same results as the stage 5 reference, including state, pixels, sound counts and random draws. This held in both comparisons:

- The working tree retained the existing local balance and target-counter edits on both sides.
- An isolated build of 5d19670 and an isolated build with only the committed combat changes excluded those edits. All 14 rows matched each other. All four recorded battles also matched [the checked-in reference](Core/Combat/Build33B.expected.txt) exactly, including the three pixel hashes that differ in the working tree.

Windows Release tests and architecture checks passed. The Xbox NativeAOT self-test ran on Windows. The iOS ARM64 object compiled and the managed mobile tests passed on Windows with diagnostics enabled. No new package was deployed or measured on a device.

## PC scene clocks and scheduling

The [stage 3 clock](../Src/Core/Runtime/Timing/ModalFrameGate.cs) keeps foreground time running in pause menus. It subtracts suspended intervals once, including when a pause spans the whole suspension. Device timestamps retain their own origin. The [scene scheduler](../Src/Core/Runtime/Timing/SceneScheduler.cs) runs on the simulation thread. A scene owns its slots. Invalidate a slot before reusing it and rebuild pending deadlines from retained state on load. Each entry contains values only. Relative 32-bit deadlines must fall within half the counter range of the current time.

The live diagnostic B loop waits for one opportunity at a time. Its period still alternates between 12 and 13 ms. A wake at least 25 ms late retains the existing rebase policy. `CombatClock maxLatenessUs` records the largest delay observed at dispatch in one round. An early input wake preserves the queued edge and rechecks the clock. The legacy A schedule, combat rules and saved periods remain in effect. The independent clock and bounded catch-up policy run in tests until the separate cadence experiment.

Run from the repository root in PowerShell. Build the test runner with instrumentation to include the fixed-clock encounter and the recorded B comparison.

```powershell
dotnet build Tests/Core/Atria.Core.Tests.csproj -c Release -p:ATRIA_FRAME_STATS=1
if ($LASTEXITCODE) { throw 'Build failed' }
$test = 'Tests/Core/bin/Release/net10.0/Atria.Core.Tests.dll'
dotnet $test Assets/Game Assets/Music
if ($LASTEXITCODE) { throw 'Portable checks failed' }
dotnet $test --scheduler-cost
if ($LASTEXITCODE) { throw 'Scheduler check failed' }
$actual = dotnet $test Assets/Game --replay-combat-b Tests/Core/Combat/Build33B.samples.csv
if ($LASTEXITCODE) { throw 'Replay failed' }
if (Compare-Object (Get-Content Tests/Core/Combat/Build33B.expected.txt) $actual) { throw 'Compare with the same artwork and HUD revision' }
dotnet $test Assets/Game --combat-display-rates Tests/Core/Combat/Build33B.samples.csv
if ($LASTEXITCODE) { throw 'Display comparison failed' }
```

- The four [recorded comparisons](Core/Combat/CombatReplay.cs) matched the stage 2 reference over 14,056 steps. The ten display comparisons passed, including repeated frames, irregular requests and no presentation. When testing an unrelated visual change, record a reference on the same visual revision first. Keep the historical file intact.
- With a separate 12,500 µs timer the spell and reinforcement case produced 961 samples from zero through 12 seconds inclusive. A simulated 750 ms gap delayed the first outstanding step by 737,500 µs. All 60 due steps ran in batches of at most eight. The result included 167 sound commands and 1,047 random calls without drawing. This synthetic timeline differs from the recorded B timeline.
- [Strike](Core/Combat/CombatFrameSoundTests.cs) dispatch retained the 32 ms marker and the next deadline of 64 ms despite observation at 100 ms. [Travel](Core/Exploration/ExplorationTests.cs) advanced on millisecond 1 and then every 31 ms under a strict comparison. A mid-step pause, reset and restore produced one arrival, one footstep, one day and one five-gold payment.
- [The queue measurement](Core/Timing/SceneSchedulerTests.cs) warms up 100,000 recurring dispatches, then reports the median of five runs of 100,000. Removing one entry, scanning for the next and rearming took 55.0, 261.9 and 341.8 ns per dispatch with 1, 16 and 64 active entries on this Windows run. All three steady-state loops allocated zero managed bytes on the calling thread. This excludes setup, queue growth and gameplay handlers. CPU and energy on the phone require a separate device run.
- [Mobile checks](Ios/Program.cs) exercise a signal before sleep, a signal during sleep, text, resize, focus loss, resume and shutdown on the managed iOS adapter. Actual frame consumption still uses the presenter's completion signal. When adding an asynchronous scene operation, wake the owning loop on completion and recheck its queue before waiting again.

## Stage 6 whole-game profile

December 26, 2026 · plan v4 · PC baseline `c4ccae0` (last production change `61fd727`) · [protocol](Profiling.md) · [next experiment](RenderingPlan.md#порядок-эксперимента)

**Decision.** Keep stage 7 first. Measure the work between a finished combat raster and publication on iPhone B, while continuing to draw every scheduled frame. Test drawing on demand separately. In ordinary play, combat accounted for 36.61% of measured process CPU. Six common noncombat scenes together accounted for 51.46%. Those scenes matter even though the highest instantaneous cost was in HD town. No device build, runtime policy or combat rule changed in this study.

### Evidence and coverage

- Re-indexed 91 files in local `artifacts/stage/ios-{36..41}/DeviceLogs` trees by SHA-256 (33 distinct files across versions). Select the build inside the host log, pair the managed session by run, then join by sequence within that session. Different backup folders can contain the same session. Short hashes below identify the source files. Keep raw logs local. There was no build 42 session in the inspected log set.
- Ordinary B control: [iPhone 16 build 37](#iphone-16-build-37-ordinary-play), iOS 27.2.1, December 20, clock implementation `8c85980`. Host/managed pairs `20a85fb/e594409` and `fe67c88/f636c1c`. Excluded the other OS session `6b483f5`. Foreground 1096.859 and 2602.079 s, covered 1082.803 and 2530.394 s. Total 507 windows, 3613.197 s of 3698.938 s (97.68%), CPU 1324.723 s (36.66% of one core), 28 intervals over 50 ms. The uncovered 85.741 s include short scenes and boundaries. No imputation. These weights describe two play sessions, not a typical player's guaranteed mix.
- Separate stress control: [build 33 B](#iphone-16-build-33-five-consecutive-b-trials), code baseline `50cfaea`, five consecutive 75 s EBAT916 battles, 6 allies, 9 enemies, seed 123. Join [windows](Ios/iPhone16.build33.csv), [stage times](Ios/iPhone16.frames33.csv) and [loop times](Ios/iPhone16.gaps33.csv) by window, selecting `FrameStages` and `FrameLoop` once. Keep only `benchmark`. Match [battle totals](Ios/iPhone16.combat33.csv) by battle. 374.446 s covered of 375.027 active (99.85%). Per-run CPU 42.87, 42.89, 42.80, 42.88, 42.73%. Do not merge these with ordinary fights or the manual PC trace.
- Corroboration only: build 34 `7218972`, 36 `c78d619`, 38 `ee0ca1e`, 39 `ee11bdf/d63841d`, 40 `55196d6`, 41 `10ac6c2/cb76341` and `cc3e284/6055ef1` (host/managed). Build numbers identify device evidence, not a guarantee that a clean checkout reproduces the signed app. Routes, OS versions, local art and code changed. No controlled comparison of releases, A vs B, or energy follows from this set.

### Counter boundaries

Use the [instrument map and code links](Profiling.md#1-проверить-что-уже-измеряется) with these version-specific rules. Keep diagnostics enabled on iPhone. Checked the managed switch in [object build](../Build/Ios/Compile-Object.ps1) and [host](../Src/Hosts/Ios/Atria.Ios.csproj), the [Swift export](../Build/Ios/Build-Host.sh) and [package definition](../Src/Hosts/Ios/Swift/Package.swift). The older sessions contain both managed and Swift records. This does not certify a new installation.

| Question and owner | Clock, interval and coverage | Interpretation for reuse |
| --- | --- | --- |
| Scene cost, Swift display callback, `FrameStats` | First poll sets the baseline. Close at about 10 s, scene/size change or focus boundary. Keep ≥1 s. Process CPU from clock deltas, elapsed ms, counters per poll, intervals at completed fresh submissions | Sum integer ms before dividing. At most about 1 ms of truncation per window per sum. `polls` and `callbacks` agreed. `metal` includes repeats, `new` means a different submitted sequence, `skipped` counts intervening numbers. None identifies changed pixels or panel scanout. |
| Display stages, Swift main thread, `FrameStages/Peak/Loop` | Each callback, µs by path split. Copy includes the bridge and lock, upload includes texture replacement, then drawable, encoding/commit and completion wait. GPU timestamps overlap the wait. Main thread CPU and sleep between callbacks are separate | A peak is a subset of totals. Observer wakes are main run loop counts, not combat passes. `mainCpuUs` excludes the render callback. The other 96.2% of route CPU lacks a thread/operation attribution here. Never sum CPU, GPU and elapsed spans. |
| Simulation, managed game thread, `CombatCadence/Clock/Samples/Decisions` | Period and maximum lateness per fight. Time parts of one pass per 257, decisions on the offset pass at countdown 128, µs | Subcalls nest. Sampling is periodic, so do not extrapolate rare work from it. A maximum cannot recover missed deadlines. Keep pass counts for A and scheduled steps for B. |
| Drawing and waiting, managed game thread | `CombatRender` every drawn step, `CombatWait` inside handoff, `CombatIdle` between passes. Elapsed µs. `CombatStats` between observations by any HP loss, ms | Build 33 evaluated `CachedFrame` **after** BeginPresent. Build 37 does so **before** BeginPresent. Compare combined durations only across these versions. Neither measures exclusive CPU. HP loss is not an individual hit counter. |
| Command response, managed producer and Swift consumer | Sampled `SceneFrame` through publication/acquisition in ms, plus `FrameSubmit` copy-return to commit in µs. Long gaps, ownership changes and selected actions get extra samples | Join as below. Repeated outer observations measure transitions. Missing changes and replaced submissions are unknown, not zeros. |
| Sound, serial effect queue | `FrameLoop` counts commands, starts and submissions, apportions busy wall µs per window, records enqueue-to-schedule maximum and count over 50 ms | Queue delay and time to schedule differ. Neither measures speaker latency or mixer thread CPU. Commands can span window boundaries. |
| Memory, focus and energy | Managed bytes and collection deltas per fight. Host snapshots at window close include peak RSS, thermal state and, on later builds, current RSS, heap and cumulative collections. `PowerStats` snapshots at window/lifecycle boundaries, unplugged segment ms | No GC pause duration, retained-object count or energy per subsystem. Scene totals include nested work under the reported owner. Never add nested dialogue time a second time. |

### Device cost by scene

Times in seconds unless marked. CPU share uses the measured build 37 route only. CPU cost per fresh sequence includes the entire process. Percentile columns give the **maximum reported value of each window statistic** in ms. They can come from different windows. Individual intervals are unavailable. Gap rates in short scenes are descriptive. Main had no fresh sequence inside the measured intervals. The table does not include time to the first visible screen.

| Scene | Windows / seconds | CPU s / route share | One core / CPU ms per new | New per s / skipped | Worst p50/p95/p99/max | >50 ms count / min |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| combat | 121 / 1134.479 | 484.984 / 36.61% | 42.75% / 7.12 | 60.04 / 22606 | 16.67/18.23/18.91/62.93 | 1 / 0.05 |
| interior | 101 / 837.232 | 281.629 / 21.26% | 33.64% / 5.61 | 59.95 / 0 | 16.65/18.44/31.35/132.51 | 10 / 0.72 |
| world | 99 / 509.267 | 167.659 / 12.66% | 32.92% / 5.50 | 59.81 / 0 | 16.66/18.36/52.42/69.09 | 12 / 1.41 |
| dungeon | 38 / 347.121 | 112.161 / 8.47% | 32.31% / 5.38 | 60.06 / 0 | 16.66/17.32/18.78/30.46 | 0 / 0.00 |
| town | 57 / 263.691 | 84.987 / 6.42% | 32.23% / 5.39 | 59.81 / 3 | 16.67/33.07/49.18/65.96 | 2 / 0.46 |
| status | 26 / 208.017 | 80.140 / 6.05% | 38.53% / 6.42 | 60.01 / 0 | 16.65/18.57/18.88/49.82 | 0 / 0.00 |
| combat.selection | 11 / 104.941 | 35.662 / 2.69% | 33.98% / 5.66 | 60.01 / 0 | 16.65/16.89/17.18/50.41 | 1 / 0.57 |
| shop | 9 / 69.604 | 24.036 / 1.81% | 34.53% / 5.75 | 60.01 / 0 | 16.65/17.42/18.84/29.90 | 0 / 0.00 |
| town HD | 8 / 32.088 | 20.397 / 1.54% | 63.57% / 10.65 | 59.71 / 0 | 16.65/17.53/31.60/60.41 | 1 / 1.87 |
| inn | 5 / 35.323 | 11.282 / 0.85% | 31.94% / 5.34 | 59.79 / 0 | 16.65/18.49/19.04/63.46 | 1 / 1.70 |
| pause | 6 / 20.370 | 6.866 / 0.52% | 33.71% / 7.54 | 44.72 / 1 | 33.13/33.59/33.95/44.92 | 0 / 0.00 |
| combat.experience | 8 / 18.662 | 5.968 / 0.45% | 31.98% / 5.35 | 59.80 / 0 | 16.65/17.12/20.11/20.11 | 0 / 0.00 |
| load | 4 / 7.968 | 3.087 / 0.23% | 38.74% / 6.53 | 59.36 / 3 | 16.64/17.86/28.45/47.81 | 0 / 0.00 |
| save | 4 / 5.382 | 2.154 / 0.16% | 40.02% / 6.79 | 58.90 / 5 | 16.66/20.48/44.95/44.95 | 0 / 0.00 |
| load confirmation | 1 / 4.371 | 1.635 / 0.12% | 37.41% / 6.24 | 59.94 / 0 | 16.63/16.93/17.01/18.31 | 0 / 0.00 |
| worldEntry | 3 / 4.530 | 1.366 / 0.10% | 30.15% / 5.06 | 59.60 / 0 | 16.63/18.67/19.22/19.22 | 0 / 0.00 |
| main | 6 / 10.151 | 0.710 / 0.05% | 6.99% / — | 0.00 / 0 | — | 0 / 0.00 |
| EBAT916 (33) | 40 / 374.446 | 160.387 / separate | 42.83% / 7.14 | 60.00 / 7470 | 16.66/17.04/17.71/66.34 | 1 / 0.16 |

The two 37 sessions recorded 216,910 polls and 215,729 Metal submissions. In combat there were 68,163 polls, 68,113 submissions and 68,112 fresh sequences. In EBAT916 there were 22,498 polls, 22,469 submissions and 22,468 fresh sequences. The other scenes lack exact logical/draw/publication and changed-pixel counts. The screen labels do not separate every dialogue, paused selection, walk, inventory subwindow or transition. Build 34 recorded 5.7 s of movie at 3.1% CPU with no fresh game image. That is a different presentation path. No capture here measures the complete cold launch.

### Where the time goes

Per second of the row's wall time, in milliseconds. Only the first numeric column is measured thread CPU. Other columns are elapsed intervals. GPU work can extend into the wait. Acquisition and upload cover all callbacks in the window, including retries. These measurements cannot apportion the remaining CPU to drawing, system calls or game rules.

| Scenario | Main CPU between callbacks | Copy | Upload | Drawable | Encode | Wait | GPU |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Main | 13.43 | 0.68 | 0.02 | 0.00 | 0.00 | 0.00 | 0.00 |
| Interior | 9.89 | 15.46 | 22.72 | 46.42 | 6.27 | 94.68 | 31.40 |
| World | 10.27 | 16.86 | 23.71 | 69.30 | 6.46 | 95.63 | 32.91 |
| Dungeon | 12.01 | 15.09 | 22.94 | 147.26 | 6.91 | 93.82 | 30.25 |
| Inn | 11.85 | 15.37 | 23.65 | 13.20 | 6.22 | 94.34 | 31.91 |
| Shop | 11.60 | 16.83 | 23.62 | 141.29 | 6.23 | 97.95 | 33.50 |
| Town | 10.14 | 16.93 | 24.73 | 66.24 | 6.68 | 95.08 | 33.30 |
| Town HD | 12.14 | 91.32 | 118.48 | 14.01 | 6.91 | 119.50 | 60.90 |
| Combat | 20.68 | 19.04 | 21.05 | 108.67 | 7.00 | 98.41 | 34.55 |
| EBAT916 | 8.37 | 16.13 | 21.18 | 2.68 | 5.84 | 93.42 | 32.25 |

**Common work.** Interior, world, dungeon, ordinary town, inn and shop combined used 681.754 CPU s in 2062.238 s. Restricting to windows at least 10 s long still gives 33.75% in interiors (66), 33.14% on the map (25) and 32.41% in ordinary towns (13), all near 60 fresh sequences/s. This is not just a transition average. Build 38 also sustained 35.6% over 450 s of inn windows. These include activity and periods of waiting. None proves exactly how much time the player stood still.

The [outer loop](../Src/Core/Runtime/GameSession.cs) can present an existing buffer outside the due-step loop. The [default gate](../Src/Core/Runtime/Timing/ModalFrameGate.cs) advances every 21 ms unless the threshold changes. On the legacy path [Present](../Src/Core/Game/Dialogue/DialogueModalDriver.cs) expands 307,200 RGB565 values. With no reuse token [MobilePresenter](../Src/Platforms/Ios/MobilePresenter.cs) copies the result and advances the sequence even when the pixels match. A new sequence causes another copy into Swift and a [texture update](../Src/Platforms/Ios/Swift/Sources/AtriaProbe/MetalFrameRenderer.swift). By contrast the static menu can reuse a token. It saw 607 polls and zero new submissions in these windows. Its workload differs in other ways, so the CPU difference is not a savings estimate. Similar copy/upload costs across the six scenes and markedly different drawable waits support testing the shared producer path before tuning each scene's logic. Main-loop CPU between callbacks covers only 3.16% of their CPU. The renderer, game thread and other work are outside that measure.

**HD.** The [town path](../Src/Core/Runtime/GameSession.Artwork.cs) bypasses legacy expansion, retains rows in [ArtworkFrameBuffer](../Src/Core/Presentation/Artwork/ArtworkFrameBuffer.cs) but recomposes effects and hands off an entire buffer. At 60 full transfers per second each BGRA boundary carries 70.3 MiB/s at 640×480 or 474.6 MiB/s at 1920×1080 (6.75× payload, not measured memory bandwidth). In build 37 copy plus upload rose from 41.66 to 209.80 elapsed ms/s. The same comparison in builds 34 and 36 was 39.67 → 188.82 and 43.22 → 212.17. HD CPU was 62.4% over 95 s and 66.1% over 182 s respectively. Repetition across routes and the PC control below implicate both transfer size and local effects. No isolated iPhone CPU fraction for the river, layers or copying is available.

**Combat.** In 37 the 18 fights had 91,042 outer opportunities, 91,024 logical frames and 91,024 draws, zero frozen draws. The 12,500 µs target and zero display budget applied throughout. The corresponding 33 stress counts include 29,995 logical frames and draws at 79.98 steps/s. In 37 the sum of new and skipped sequence numbers was 90,718, short of the managed count by 306. The stress difference was 57. Baselines, partial windows and scene changes prevent exact reconciliation. The sequence ratios estimate how often an intermediate publication was superseded before submission. A missing intermediate sequence is not a lost simulation step.

| Managed measure | Ordinary B, 37 | EBAT916 B, 33 |
| --- | ---: | ---: |
| Skipped / (fresh + skipped) | 24.92% | 24.95% |
| Compose + handoff, elapsed ms per drawn step | 0.484 + 3.325 | 0.881 + 2.947 |
| Display wait total inside handoff, ms | 5.961 | 1.220 |
| Idle between passes, elapsed ms per step | 8.633 | 8.602 |
| Sampled passes / actor work µs / hit work µs | 362 / 7143 / 368 | 120 / 3531 / 65 |
| Sampled decisions / total µs | 1227 / 1941 | 1338 / 965 |
| HP loss intervals / >50 ms / max ms | 1092 / 0 / 22 | 1613 / 0 / 26 |
| Other intervals / >50 ms / max ms | 89914 / 2 / 76 | 28377 / 2 / 63 |
| Game-thread allocations MiB / collections | 647.70 / 147 | 207.96 / 32 |
| Effects scheduled / late / worst schedule ms | 6041 / 4 / 96.7 | 5800 / 319 / 323.5 |

The managed interval count excludes the first frame of each fight. Most time **between** steps is waiting. At build 37's observed skip rate the producer prepared about 19.93 more images/s than arrived as new sequences. Those 22,606 intermediate images represent about 26.5 GiB of BGRA output at the producer boundary. They were already skipped downstream. Do not count an extra Swift copy or texture upload saved for each. At 3.325 elapsed ms per handoff, equal cost per frame and entirely busy execution would give about 66.3 CPU ms/s, 15.5% of combat CPU or 5.67% of this route. This is an optimistic scenario, not a measured saving or a hard bound. The cost might be dominated by waits or one-time work. A removable 1 ms per skipped image would instead yield 4.66% in combat and 1.71% on this route before overhead. The comparable 33 envelope of 58.8 ms/s includes raster work due to its earlier timer boundary.

The decision and hit probes give no reason to rewrite AI first. Only 120 passes were sampled in the stress run, with 101,423 µs of music updates inside those samples. Preserve spikes for investigation without extrapolating their rate. Effect queue work occupied 25.56 elapsed ms/s in stress vs 2.3 in ordinary combat. Scheduling after 50 ms occurred in 5.50% vs 0.07% of submitted buffers. Recheck queue tails with sound enabled in the next matched stress test. Avoid attributing those waits to player creation, changing the pool or dropping effects.

### Input, transitions and lifecycle

Rejoined [build 41](#build-41-input-verification) by (session, command ID) and `SceneFrame.to = FrameSubmit.sequence` in that session. All 430 observations had matching contexts and nonnegative submissions. First observations yielded 393 edges and 31 held reads. Six later observations belong to returns from dialogue. For the 414 known changes use the managed deltas through copy, then add `copyToCommitUs / 1000`. For the other ten, the next publication is not proof of the intended visual change. Percentiles below use nearest rank on the sampled observations. No estimate of physical display latency.

| Sample | Count | Capture to read | Read to change | Change to publish | Publish to copy | Copy to commit | Total p50/p95/p99/max, ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Edges, p50/p95 in ms | 393, 384 known | 7/28 | 0/7 | 4/7 | 11/13 | 0.57/2.11 | 24.55/47.55/70.11/279.60 |
| Held, p50/p95 in ms | 31, 30 known | 215/529 | 0/0 | 4/5 | 13/13 | 0.58/0.66 | 231.61/546.53/633.61 |
| Back 706 | 1 | 30 | unknown | unknown | 7 | 0.595 | 279.595 |
| Back 893 | 1 | 3 | unknown | unknown | 11 | 0.577 | 219.577 |

- For 29 held movement samples, read to publication was at most 6 ms. Age before a direction becomes eligible is a different issue. For shop commands (90), dialogue (166) and town (52) estimated p95 to submission was 45.52, 40.58 and 48.58 ms. The six later return observations took 18–20 ms from read to publication except ID 508 (76 ms, world return with autosave). A single flag cannot price autosave.
- In the two post-combat Back cases the enclosing dungeon step ended **241 and 204 ms after the read**. Publication followed 1 ms later in both. Those 242/205 ms precede Swift acquisition. Both records had `changedMs=-1` and no outer autosave flag. The 9/8 collection deltas span entire 47.7/44.3 s enclosing steps. Neither GC nor disk nor a particular cleanup call can be blamed. [Outcome processing](../Src/Core/Runtime/GameSession.Combat.cs) can also present a cleared buffer before [world restoration](../Src/Core/Runtime/GameSession.CombatReturn.cs). Next trace the XP owner's last read, modal return, resources/audio, restored scene, save, first changed publication and submission separately. Preserve intermediate transitions.
- All 27 build 37 windows with gaps over 50 ms had a worst gap advancing by one sequence. The 132.51 ms interior peak shortly after resuming contained eight callbacks and 130.25 ms outside their measured work, maximum individual gap 16.66 ms. No missing drawable was logged. In stress the 66.34 ms peak (window 24) contained four callbacks, 18.18 ms input and 46.01 ms outside. These data cannot classify an intentional hold vs a late producer. The maximum managed combat lateness in 37 was 67.629 ms. Neither lost simulation time nor perceptible stutter follows from that maximum.
- Memory: peak RSS reached 384 MiB in 37 and 347 MiB in stress. In the second 41 session the observed RSS range was 256.0–307.4 MiB and heap 83.0–210.1 MiB. The last samples were 276.8 and 115.9 MiB. The [same-route retention check](#build-41-input-verification) remains open. A rising peak alone is insufficient. [Build 42](#build-42-mid-frame-focus-loss) focus loss during combat and the physical stage 4 checks remain deferred.
- Thermal status was nominal throughout both controls. The two build 37 sessions reported 90→90% and 75→65% battery, brightness 20–35%, volume 20–45%, low power mode off for the unplugged samples. There were interruptions and changes in settings. The last drop crossed a background gap. No discharge comparison is possible. Use matched unplugged routes at stage 11.

### PC controls and reproduction

Windows, .NET SDK 10.0.400, Release, tiered compilation disabled for these launches only, fresh process per battle measurement. Use an isolated tree with the same game data and the test changes from this entry. No actual Windows or Xbox frequency changed. The diagnostics-only test switches have no effect on shipping code.

Local supporting data under `artifacts/stage/profile6-c4ccae0/`: `verified.json` contains the 30 final runs, `runs.json` contains the earlier raster pilot and the plain/diagnostic comparison (use only the latter pairs), `scenes.out` records the five calibration rounds. The `clean.out`, `local.out` and `pixels.out` files preserve the three replay checks. These files are outside Git. Both diagnostic and plain Core test builds succeeded. The plain Core-only checks also passed.

```powershell
dotnet build Tests/Core/Atria.Core.Tests.csproj -c Release -m:1 -p:ATRIA_FRAME_STATS=1 -p:NuGetAudit=false
$test = 'Tests/Core/bin/Release/net10.0/Atria.Core.Tests.dll'
$trace = 'Tests/Core/Combat/Build33B.samples.csv'
# In a disposable PowerShell session for the measurements
$env:DOTNET_TieredCompilation = '0'
dotnet $test Assets/Game --replay-combat-b $trace
dotnet $test Assets/Game --combat-display-rates $trace
# Run each variant separately in the orders below.
dotnet $test Assets/Game --combat-pixel-cost $trace send-all
dotnet $test Assets/Game --combat-cost
# Use the packaged 1080p interface directory, not the 4K source.
$art = 'artifacts/stage/ios-37/Host/xtool/AtriaProbe.app/AtriaProbe_AtriaProbe.bundle/assets/interface'
dotnet $test $art --scene-pixel-cost
```

**Replay safety.** At clean `c4ccae0` the four recorded comparisons matched [all expected rows](Core/Combat/Build33B.expected.txt) over 14,056 steps. The ten display comparisons passed. With the local Rahu/HUD changes all four state histories matched, three pixel histories differed, and the ten within-tree checks passed. This is the known [visual baseline difference](#stage-5-attack-and-projectile-order). The new tests on clean production sources reproduced the original 14 rows unchanged. No references were regenerated.

**Raster vs producer.** [CombatReplay](Core/Combat/CombatReplay.cs) warms up a separate world over 600 samples, then runs all 5974 samples of manual EBAT916 (75,002 simulated ms, seed 1839214261). No physical input, waits, mixer, UI overlays, Swift, Metal or real display. Same no-present logical call in every variant. The `60` demand selects the first recorded step in each occupied 1/60 s slot. This leaves 4400 steps with requests, omitting repeated requests for the same state from the 4501-request correctness test. It is a workload model, not a proposed display limit.

For six rounds take the six permutations of `all,60,none` in that order of keys. After each triple run `send-all,send-60`, reversing the pair every other round. Both send variants rasterize all steps. They model just the legacy producer's RGB565 buffer copy, [conversion](../Src/Core/Presentation/Sprites/SpriteRaster.cs) and BGRA publication copy into preallocated buffers, without contention. The other three omit those operations. CPU is process time over the loop. Elapsed time is measured separately. Startup, construction, file reads, final hashes and logging are outside it.

| Demand | Drawn / producer copies of completed BGRA | CPU ms by round | Median CPU / elapsed ms |
| --- | ---: | --- | ---: |
| send-all | 5974 / 5974 | 9859.4, 10140.6, 9125.0, 9421.9, 9468.8, 9078.1 | 9445.35 / 9862.30 |
| send-60 | 5974 / 4400 | 7968.8, 7968.8, 7250.0, 7250.0, 7859.4, 7562.5 | 7710.95 / 7926.50 |
| all | 5974 / 0 | 2062.5, 1953.1, 2031.2, 2000.0, 2015.6, 2046.9 | 2023.40 / 2072.25 |
| 60 | 4400 / 0 | 1625.0, 1531.2, 1531.2, 1500.0, 1500.0, 1531.2 | 1531.20 / 1564.90 |
| none | 0 / 0 | 109.4, 125.0, 125.0, 109.4, 125.0, 109.4 | 117.20 / 115.60 |

All 30 trials produced 962 sound commands, 6063 random calls, identical final state SHA-256 prefix `F163FDF906FC` and final RGB565 prefix `A340555DA160`. The final image is requested outside timing even for `none`. These final hashes differ in scope from the full-history reference. Timing does not verify every step, the separate correctness test does. Per-pair CPU reduction median 19.86% (16.70–23.05%) for producer work skipped with all draws, and 24.81% (21.21–25.58%) for drawing on demand without the producer. Different denominators, never add the percentages or apply them to iPhone CPU. Game-thread allocations were 40,671,584–40,683,864 bytes across variants.

**Instrumentation control.** In separate clean builds with `ATRIA_FRAME_STATS=0` and `=1`, run `--combat-cost` in six alternating pairs starting plain. This existing test uses 600 warmup and 3001 measured automatic steps at 25 ms, a different workload. CPU ms, plain: 1078.1, 1046.9, 1031.2, 1000.0, 1000.0, 953.1. Diagnostic: 1078.1, 1093.8, 1031.2, 1046.9, 1031.2, 1000.0. Same 4335 RNG calls and final image. Extra 104 bytes on the measured thread. Paired CPU overhead median +3.80% (0 to +4.92%), elapsed +2.39% (−1.87 to +13.84%). CPU readings move in roughly 15.6 ms increments. Overlap and run order limit attribution. This covers Core only, excluding device log formatting, Swift and file I/O. Keep diagnostics identical between device variants.

**Scene calibration.** [ScenePixelCost](Core/Presentation/ScenePixelCost.cs) uses the build 37 packaged 1920×1080 `01MERCEN`, empty overlay, fixed selection, no text or input. Five rotated orders, 60 warmups then 600 operations each. Median CPU ms (range) for 600 iterations: RGB565 expansion at 640×480 453.1 (437.5–500.0), two sequential copies of a legacy BGRA frame 62.5 (46.9–156.2), two of an HD frame 1640.6 (1625.0–1734.4), retained HD plate without animation 187.5 (156.2–265.6), same with river, flag and guard 1265.6 (1234.4–1312.5). These are microbenchmarks using different buffers and cache footprints. They cannot be added to battle results. In a separate pixel comparison at 60 ideal requests/s and the default 21 ms step, there were 475 changes after the first image and 124 repeats. The instrumented iPhone never compared pixel content. Changing UI, moving cursors and different thresholds can invalidate this estimate.

### Candidate decisions for stages 7 to 10

| Scene and operation | Evidence, possible size and uncertainty | Smallest discriminating check, risk and stop rule |
| --- | --- | --- |
| 7 · B, after raster, before producer copies | 36.61% route weight. 24.92% intervening numbers. Equal-cost scenario up to 15.5% of combat CPU, 5.67% route, possibly zero after overhead. Strong standalone PC signal | First measure the unmodified control with distinct step, render, handoff and request counters. Then gate only the producer's legacy copy, conversion and publication together on demand. Keep every raster, 80 Hz target and current owner. Stop if the consumer waits on the next step, a mandatory image is lost, gameplay differs or CPU stays within noise. |
| 7 · B, before raster | Separate PC evidence. Under the same optimistic assumptions 0.484 ms × 19.93/s gives 9.6 ms/s, about 2.3% combat CPU or 0.83% of route CPU. The measured interval also contains mandatory work | Only after the handoff comparison, repeat with demand for pixels. Preserve effects and pause transitions. Reject any change to state, step timing, shared pixels or input. |
| 8 · graphics, HD town | 1.54% route CPU. Even removing the entire observed excess over ordinary towns at equal duration would give about 0.76% of this route. Larger HD coverage changes the weight. Size, effects and UI all differ | Count bytes and updates per layer, compare one retained result at equal pixels. Verify water, flags, guard, labels, dialogue and transitions. No resolution cut. Defer a GPU rewrite until the affected CPU share is known. |
| 9 · coordinator | Infrequent decision samples and 0.117 s of PC CPU without drawing for 75 s of simulated input cannot price the real full loop. No defensible removable share for tactics or actor work | Compare event order, deadlines, lost time and random calls on the recordings before changing dispatch. Stop on the first unexplained difference. Preserve the old path. No AI changes. |
| 10 · common noncombat path | 51.46% route CPU. If one in five publications could be removed across these six scenes, even scaling all costs proportionally would give about 10.3% of the route. This sensitivity example is not an observed duplicate rate for them | Record revision changes and full-buffer repeats in controlled idle vs moving samples on one scene. Invalidate on UI, time, input, overlays and resume. Stop if revisions are unreliable or the first response slows. |
| 10 · return, sound and retention | 204–241 ms in enclosing steps after read. Slow stress sound tails. Persistent growth not established. These require latency and correctness checks independent of mean CPU | Trace just the owner transitions above. Compare the same save before/after a warm return, current RSS, heap and collection deltas. Keep queue timing on a normal and stress run. Reject missing sounds, lost progress or repeated growth. |

### Stage 6 conclusions

1. Combat is the largest single CPU owner on this route. The common legacy path spans more CPU across scenes. EBAT916 has similar total CPU to ordinary combat with more audio pressure. High handoff wall time, intermediate sequences and paired PC measurements point to the producer first.
2. Slow returns are upstream of the final copy. No interval over 50 ms in the HP-loss group. Keep focus, audio, first-frame latency and memory checks open independently.
3. Retain existing device counters. PC diagnostics show a small, variable cost. Add only request/ownership counts, timed overruns and a bounded transition trace at the relevant experiments. No further uncontrolled phone session is needed to choose the first test.
4. Start with one transfer-only comparison against B on the same device and revision. Require lower process CPU beyond spread, stable pace and delivery, identical deterministic state and no input/audio regressions. Revert on failure and retain A as default. No new acceptance threshold.
5. [Resume at stage 7](OptimizationPlan.md#7-разделить-частоты-симуляции-движения-и-вывода-кадров) with [the control sequence](RenderingPlan.md#порядок-эксперимента), [mobile producer](../Src/Platforms/Ios/MobilePresenter.cs) and [combat presentation](../Src/Core/Game/Combat/NativeCombatPresentationHost.cs). Use the records and PC controls above, then obtain paired phone results. Do not change Windows/Xbox cadence or claim battery savings from these profiles.

## Stage 7 B transfer probe

26 December 2026. First [transfer experiment](RenderingPlan.md#порядок-эксперимента) after the [whole-game profile](#stage-6-whole-game-profile), starting from `061e321`. A stays the default. The owner deferred the 242 and 205 ms returns after XP until the very end, optionally. They are outside this comparison. No cadence change on Windows or Xbox.

### Build 43 design and reproduction

- AtriaProbe `0.19.3-ios.9`, bundle 43, diagnostics enabled. One session-only button cycles original A → B 80 control → B 80 test → A. Both B modes use the same 12/13 ms deadlines, input, AI, game clock, overlay and full raster on every logical draw. No benchmark settings or data enter saves. A fresh launch restores A. To abandon the experiment, choose control for the previous B transfer or A for ordinary combat.
- Control expands every 640×480 RGB565 image to BGRA on the producer and publishes a full BGRA copy. Test publishes a complete owned RGB565 copy after overlays. [MobilePresenter](../Src/Platforms/Ios/MobilePresenter.cs) swaps slots only after a claim, otherwise replaces the unread slot. A single serialized reader holds the selected array until expansion into the existing output completes outside the producer lock. At most two live reusable 614,400-byte compact slots versus one 1,228,800-byte BGRA publication buffer. This comparison excludes the existing raster, destination, GC reclamation and platform buffers. No new worker. A repeated sequence reuses the output. An explicit full refresh can expand the same version again. Blocking controls, paused output and custom scenes retain the old path.
- [Transfer counters](../Src/Platforms/Ios/CombatTransfer.cs) cover B only. `publications` counts produced versions. `superseded` counts unread versions replaced during the scope. A final `pending` version can still be consumed after detachment. `polls` includes repeats, `copies` counts acquisitions including forced refreshes and `expanded` counts compact acquisitions. Age ends at acquisition, before conversion. `CombatTransferPeak` identifies the largest acquisition gap and sequence pair. Join the same session to Swift `FrameStats`, `FrameStages` and `FramePeak` for output. An acquired image need not reach Metal. The acquisition and submission peaks can differ. The new conversion moves into `copyUs` on the display path. Faster producer `presentUs` alone cannot establish a win.
- [Clock counters](../Src/Core/Game/Combat/CombatRenderSchedule.cs) distinguish positive dispatch delay in microseconds from a late millisecond simulation sample and from an actual deadline rebase at ≥25 ms. Report each count per minute of active game clock. `activeMs` spans first due to last sample. `scheduledMs` sums completed intervals up to that sample. Their difference is `shiftMs` from rebases plus `residualMs` still recoverable at the final step. The benchmark stopwatch has different endpoints. No timer policy changed.
- Install verified with the existing application identity and profile. ARM64 Native AOT, Swift, both menu actions, both B variants and 130 resources verified. Before first launch the device reported 43. All 12 saves, profile and settings (5,211,121 bytes) matched the verified local backup byte for byte. Device build used the working tree with the pre-existing Rahu and HUD changes. All seven previously modified files remain outside the optimization commit.

### Build 43 PC checks

Release with `ATRIA_FRAME_STATS=1`. Build [Checks](Ios/Checks.csproj) with `-p:PublishAot=false`, then run `dotnet Tests/Ios/bin/Release/net10.0/Checks.dll <staged-Resources/assets> <new-output-path> --combat-transfer` where the output path must not exist. This drives the real hosted menu through both B modes, runs EBAT916 twice for 75 s, returns to A and reaches the first town on isolated data. Silent test devices and approximate 60 Hz polling on Windows. One final smoke pair, including startup and unrelated host load. No Metal, physical controls or phone CPU in this check.

| Mode | Steps = rasters = publications | Polls | Copies | RGB565 expansions, producer + reader | Superseded + pending | Rebases / shift ms | Active − scheduled − shift, ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Control | 5,979 | 4,498 | 4,270 | 5,979 + 0 | 1,708 + 1 | 11 / 351 | 75,081 − 74,725 − 351 = 5 |
| Test | 5,999 | 4,499 | 4,355 | 0 + 4,355 | 1,643 + 1 | 1 / 42 | 75,022 − 74,975 − 42 = 5 |

The test superseded 1,643 unclaimed rasters. Live runs have different clock samples and paths (7,092 vs 5,654 random calls). They check transport, not deterministic equivalence. A preliminary pair during other checks had 69 and 8 rebases. Do not infer device savings from either pair.

- Isolated tracked game baseline with the new schedule instrumentation, excluding the seven local changes. All four [recorded scenarios](#pc-combat-display-independence) matched the reference across 14,056 steps. Their four lines plus ten display variants matched the previous stage byte for byte. The recorded tests cover simulation and raster equivalence, not actual iOS acquisition.
- [Scheduler checks](Core/Timing/SceneSchedulerTests.cs) cover signed and unsigned wrap, early redraw, recoverable delay and two actual shifts. [Mobile checks](Ios/MobileInputChecks.cs) exercise all 65,536 input colors, ownership during concurrent replacement, overlay, duplicate requests, full refresh, short output, ordinary fallback, focus loss and closure.
- One cold hosted run failed its first D-pad Down assertion before B selection. Three alternating fresh launches each on `061e321` and the changed tree all passed, as did the final pair. Cause unresolved. Preserve this observation independently of the B results. Contracts, Core with assets, mobile checks with and without diagnostics and Release Windows/Xbox host compilation passed. No physical Windows or Xbox test here.

### Build 43 phone protocol

Three 75 s pairs in a single foreground session, sound on, order control/test, test/control, control/test. Keep thermal state, version, interruptions, frame and audio tails, ordinary input and per-round simulation timing visible. Compare process CPU normalized by covered time within each pair, plus the median and range of paired relative changes. Use whole runs as samples. Do not pool per-window percentiles. Check actual play separately before accepting the change. Keep raster suppression separate and keep the original path if savings do not exceed variation or responsiveness degrades.

### Build 43 iPhone transfer results

26 December 2026, iOS 27.3, AtriaProbe 43, revision `5cae8dc` with the [local HUD and balance changes](#stage-5-attack-and-projectile-order) used for the package. Raw files remain local under `artifacts/stage/ios-43/DeviceLogs/20261226T142410767248Z`. Session start 14:13:05 UTC. Host SHA-256 prefix `94cf432235`, managed `e8d1b78178`. The error log `cbefd06627` is byte-identical to the file archived with build 41. It does not establish a recurrence on 43.

**Selection.** Split the managed log at each EBAT916 seed 123 start. Require completion, one 75 s round and a 12,500 µs B cadence. Determine control (C) from `CombatTransfer onDemand=False` and all BGRA publications, test (T) from `onDemand=True` and all RGB565. The actual sequence was C T T **A cancelled at 619 ms** C C T. Exclude the cancelled A (`frameLocked=False`, 25,000 µs). Match each host benchmark window by the two `FramePeak` sequence numbers inside the corresponding managed first/last range. All 48 windows matched exactly once, eight per round, 449.388 s covered of 450.037 s. Each window starts a new interval baseline. Raw Metal counts therefore need not equal acquisitions. No missing drawable reported.

| # | B | First–last | Covered ms | CPU ms | CPU % of one core | CPU ms/new | Steps/s | New/s | Metal / new | p50 / p95 / p99 ms | Worst ms | RSS MiB | Alloc MiB / GC |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: | ---: | --- |
| 1 | C | 3–6001 | 74888 | 31794 | 42.455 | 7.078 | 79.977 | 59.983 | 4493 / 4492 | 16.649 / 16.984 / 17.424 | 35.410 | 302.6 | 37.53 / 5 |
| 2 | T | 6003–12005 | 74910 | 26847 | 35.839 | 5.971 | 80.030 | 60.019 | 4496 / 4496 | 16.640 / 16.815 / 16.919 | 32.891 | 270.5 | 36.18 / 5 |
| 3 | T | 12007–18005 | 74892 | 26941 | 35.973 | 5.995 | 79.975 | 60.006 | 4494 / 4494 | 16.640 / 16.818 / 16.912 | 47.498 | 312.6 | 45.74 / 7 |
| 4 | C | 18093–24093 | 74892 | 31304 | 41.799 | 6.964 | 80.011 | 60.020 | 4495 / 4495 | 16.645 / 16.984 / 17.423 | 49.606 | 314.8 | 37.38 / 6 |
| 5 | C | 24136–30132 | 74899 | 30808 | 41.133 | 6.857 | 79.959 | 59.987 | 4494 / 4493 | 16.642 / 16.954 / 17.335 | 49.467 | 317.7 | 40.86 / 6 |
| 6 | T | 30134–36131 | 74907 | 27454 | 36.651 | 6.112 | 79.968 | 59.968 | 4492 / 4492 | 16.640 / 16.830 / 17.163 | 49.906 | 319.8 | 40.95 / 7 |

CPU = 100 × sum(cpuMs) / sum(ms). New/s uses host coverage. Steps/s uses benchmark active duration. Percentiles are medians of the eight window percentiles in a run. A pooled percentile cannot be recovered. RSS is the largest sampled resident value in those windows, allocation is managed game-thread bytes, GC is the reported collection delta. No evidence of a memory improvement. Live workloads differ (5,587–8,162 random calls). Only [fixed recordings](#build-43-pc-checks) test exact step equivalence.

**Pairs.** Relative CPU reductions 1→2 **15.58%**, 4→3 **13.94%**, 5→6 **10.90%**. Median 13.94%, range 10.90–15.58%. Each run has one vote. Median process load went from 41.80% to 35.97% of a core, about 5.83 percentage points. Restricting to the six interior windows of each run gives 16.10%, 14.07% and 11.10%. Treat pair one as supporting evidence only. Power switched from charging to unplugged about 60 s into run 1, brightness changed from 25% to 60% by run 2. Runs 2–6 were unplugged at 60%. All benchmark windows had thermal state 0, Low Power Mode off and volume 30%. Inactivity at 14:17:52 UTC and 14:19:27–14:19:44 UTC (audio interruption) fell between full rounds. No interruption in a retained round. Restricting to the two pairs at unchanged power and brightness retains the direction and magnitude. No battery-life estimate.

| # | Steps = rasters = publications | Polls / copies / superseded | Mean / max age ms | Present µs/step | Copy µs/callback | Late dispatch / late step per min | Rebases (per min) | Shift total / max ms | Active − scheduled − shift, ms |
| --- | ---: | --- | --- | ---: | ---: | --- | --- | --- | --- |
| 1 | 5999 | 4508 / 4500 / 1498 | 6.11 / 15 | 2863.5 | 278.5 | 4798.7 / 4601.9 | 1 (0.8) | 31 / 31 | 75008 − 74975 − 31 = 2 |
| 2 | 6003 | 4508 / 4503 / 1499 | 6.26 / 16 | 236.7 | 2737.9 | 4800.6 / 4586.3 | 0 (0) | 0 / 0 | 75028 − 75025 = 3 |
| 3 | 5999 | 4508 / 4501 / 1497 | 6.31 / 16 | 231.4 | 2739.0 | 4798.4 / 4606.4 | 1 (0.8) | 35 / 35 | 75013 − 74975 − 35 = 3 |
| 4 | 6001 | 4508 / 4502 / 1498 | 6.18 / 16 | 2817.1 | 267.8 | 4800.8 / 4603.2 | 0 (0) | 0 / 0 | 75000 − 75000 = 0 |
| 5 | 5997 | 4507 / 4500 / 1496 | 6.18 / 16 | 2754.6 | 287.4 | 4797.5 / 4583.1 | 2 (1.6) | 51 / 26 | 75002 − 74950 − 51 = 1 |
| 6 | 5998 | 4508 / 4500 / 1497 | 6.28 / 23 | 238.7 | 2755.1 | 4796.5 / 4599.8 | 2 (1.6) | 66 / 40 | 75030 − 74962 − 66 = 2 |

**Work and pacing.** One publication remained pending at each boundary. In T, 4,493 unread versions were replaced and 13,504 out of 18,000 were expanded within scope. All 17,997 C versions were expanded. The producer median fell from 2.817 to 0.237 ms/step. Reader copy time increased from 0.278 to 2.739 ms/callback. These are overlapping elapsed times on different paths. Do not add them as CPU. Positive dispatch delay includes sub-millisecond wake jitter. Both variants rebased three times, totalling 82 ms (C) vs 101 ms (T) over about 225 s each. Dispatch and later simulation sample clocks are distinct. A sub-25 ms dispatch peak can coexist with a later rebase.

**Outliers.** Zero new-frame intervals above 50 ms in measured windows (0/min). Maximum window p99 was 17.786 ms C and 18.048 ms T. No completion interval above 50 ms among 616 C and 501 T HP-loss observations. One 52 ms producer interval without HP loss in run 6. The longest acquisition and display gaps there shared sequences 33707→33709, 49.906 ms on the host across three callbacks, copy 3.013 ms total. The producer maximum has no sequence tag. Do not assume identical events. The 52 ms interval was not flagged for audio above 10 ms, draw above 25 ms or a collection.

**Decision.** Retain T for the next check with real player input, especially latency while the display thread expands the image. Three rounds each suffice to select this candidate. Only two pairs had matched power and brightness. Keep A as default and C available. Before promotion, check walking, running, attack, magic, switching, pause and rewards under actual control. The automated benchmark cannot establish input latency, subjective audio quality, ordinary battery savings or equivalence of all live battles. Keep any raster suppression experiment separate.

### Build 43 manual battles

27 December 2026, iPhone 16, build 43. Local copy `ios-43/DeviceLogs/20261227T190521256673Z`, launch 18:52:05 UTC, managed SHA-256 prefix `4cdbd53f58`, host `d1df003068`. The previous session contains the six benchmark runs above. The error log matches the old build 41 report. Pair actual `CombatTransfer.onDemand` with host combat windows by peak sequence. Exclude the two brief 185-step 09_BAR segments. Both 09_EMPTY battles reached 618 XP and 61 gold. Unplugged, brightness and volume 35%, nominal thermal state.

| B mode | Sequence | Steps | Windows / measured s | Process CPU s / % of one core | New images / s | Worst interval ms | Mean publication to acquisition ms |
| --- | --- | ---: | --- | --- | --- | ---: | ---: |
| Control | 2481–7942 | 5462 | 7 / 68.180 | 28.954 / 42.47 | 4094 / 60.05 | 33.39 | 6.25 |
| Test | 10678–14799 | 4122 | 6 / 51.451 | 19.586 / 38.07 | 3089 / 60.04 | 32.68 | 6.66 |

CPU per measured second decreased 10.36% in this single pair. The first five full windows also gave 42.62% vs 38.01%. Different durations and player actions preclude causal or battery claims. No intervals above 50 ms or rebases in either main battle. Mean producer presentation fell from 3.316 to 0.825 ms per step while reader work grew from 0.254 to 2.781 ms per callback. Player reported a small, tolerable response delay without assigning it to one mode. These clocks start too late to measure button response.

**AI hypothesis only.** Sampled actor passes, including movement and automatic decisions, took 247 µs / 19 and 292 µs / 16 respectively. The six EBAT916 rounds totalled 4494 µs / 117 actor samples. The separate automatic decision sample totalled 1014 µs across 1604 decisions. These sparse elapsed times are neither CPU shares nor independent per-character costs. They do not establish a bottleneck. Preserve the existing decisions, update order, visibility rules and random calls. No new optimization step.

### Build 44 manual response probe

Base `46cf67e`, iOS `0.19.3-ios.10`, build 44. Manual battle only, diagnostics enabled. A remains default, both B choices remain selectable. No rule, AI or cadence changes.

- [InputRouter](../Src/Core/Runtime/Input/InputRouter.cs) preserves the mobile input timestamp through routing and first semantic read. Record attack, jump, move selection and first held direction read. Holding the stick does not count as repeated presses. The start is receipt in MobileWindow, after any device, Bluetooth and OS delivery time.
- [CombatResponseProbe](../Src/Core/Game/Combat/CombatResponseProbe.cs) compares the controlled actor immediately around semantic processing and tracks the first different sprite, position or facing for that motion, sequence and attack. A replacement invalidates a pending association. Busy drains, unchanged state, ownership changes and ambiguous secondary reads do not provide independent visible samples. Unread inputs are outside this measure. This measures a pose change, not a hit or guaranteed visibility through other sprites.
- Keep up to 256 command reads per battle and report overflow. Emit the managed batch at the end of that battle. An interrupted fight may have no batch. `first` is the first publication with the pose. `sequence` is the version actually picked up, which may be later. [Metal](../Src/Platforms/Ios/Swift/Sources/AtriaProbe/MetalFrameRenderer.swift) marks presentation on the drawable and writes `CombatShown` asynchronously. Missing confirmation or a dropped frame cannot count as zero delay.
- Read one matching launch with `python -B Build/Ios/Read-Responses.py <ios-session.log> <logs/host-…log>` using [the reader](../Build/Ios/Read-Responses.py). Positive sequence numbers can repeat across launches. Check UTC start and first frame. For a copied response with nonnegative Metal confirmation, use `readMs - inputMs`, `reactionMs - inputMs` and `pollMs - inputMs + pollToShownUs / 1000` respectively. The last formula joins clocks at the native call, using a duration on the Metal side. Allow for millisecond quantization and the short gap between call entry stamps. Avoid mixing modes, devices and actions. Inspect unmatched counts and sample sizes before interpreting medians.
- PC checks passed with the seven existing local balance/HUD/version/test edits left intact. Real EBAT916 simulation covered a busy attack, held right, a legal gamepad attack and a touch jump. Forced every other copy, confirmed first 201 → acquired 202 and no repeat acknowledgment. Four replay lines and ten display variants matched the stage 6 **local** reference exactly. Core suite, architecture contracts, diagnostic mobile hosted run to town with silent substitutes, plain mobile checks, Windows and Xbox managed builds passed. Tested the reader with simulated confirmations, losses, duplicates and an unrelated launch against the actual 43 log format.

**Delivery, 27 December 2026.** Verified the ARM64 binary (35,085,736 bytes before signing, SHA-256 `7e42414d9f4df3c5c01f0f7fe15d3f17cea4c875b559650ee577e11f3a1c1f7c`), both trace markers and 130 resources. Installed over 43 and independently read back 44 and the existing profile on iPhone. All 14 data files including 12 saves matched the verified pre-update backup byte for byte.

**Next check.** Play one ordinary fight from the same save in each B mode on the same device with the same input source. Include isolated attacks, jumps and changes of direction while free to act. Finish each fight and let the rewards screen appear. Keep a single launch if possible. No benchmark needed. Physical response, sound and subjective comparison remain open.
