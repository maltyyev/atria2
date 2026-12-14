# Performance checks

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

For a measurement build, set `$env:ATRIA_FRAME_STATS = "1"` in PowerShell before running `Build/Ios/Compile-Object.ps1` and `ATRIA_FRAME_STATS=1` in WSL when running `Build/Ios/Build-Host.sh`. Omit the variable at both steps for normal builds. Use the same phone, power mode, brightness, charging state, starting temperature and scene for both runs. Keep a scene open for at least three full ten-second windows. Compare the main menu, the first conversation in the mercenary village, the idle river, world travel and active combat separately.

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
