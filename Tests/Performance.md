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

Set `ATRIA_FRAME_STATS=1` in the WSL environment of `Build/Ios/Build-Host.sh` for a measurement build. Omit the variable for normal builds. Use the same phone, power mode, brightness, charging state, starting temperature and scene for both runs. Keep a scene open for at least three full ten-second windows. Compare the main menu, the first conversation in the mercenary village, the idle river, world travel and active combat separately.

Read the latest host log with `Build/Ios/Read-Logs.py`. Each `FrameStats` line gives elapsed milliseconds, completed Metal submissions, distinct Core frame sequences, skipped sequence numbers and intervals between completions for fresh frames. A new sequence can contain the same pixels. These are submission measurements, not display scanout times. The first frame starts the clock. Scene changes, resizes and suspension split windows, and samples shorter than one second are omitted.

Use `1000 * new / ms` for the fresh frame rate. Compare median, p95, p99, maximum and counts above 50 ms alongside CPU time per elapsed second. Peak RSS is a process high-water mark. Use a memory profiler to investigate retained allocations. Thermal state and CPU time alone cannot establish battery savings. Measure discharge separately with the cable disconnected and a repeatable workload.
