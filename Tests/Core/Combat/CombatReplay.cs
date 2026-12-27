using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Atria.Core.Game.Combat;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Runtime.Timing;
using Trial = Tests.Core.Combat.CombatBurstComparison.Trial;

namespace Tests.Core.Combat;

/// <summary>Isolated PC recording and replay at the real CombatExecutionHost boundary.</summary>
internal static class CombatReplay
{
    private const uint Start = CombatBurstComparison.Start;
    private const uint Seed = 1_839_214_261;

    private readonly record struct Sample(uint Milliseconds, int Key, int X, int Y)
    {
        public void Apply(Trial trial, bool auto)
        {
            trial.Now = Start + Milliseconds;
            if (auto) return;
            trial.Key = Key;
            trial.Input.Joystick = new(X, Y, false, false, false, false);
        }

        public override string ToString() => $"{Milliseconds},{Key},{X},{Y}";
    }

    internal static CombatExecutionHost Open(string root, Trial trial, bool auto)
    {
        var host = new CombatExecutionHost(root, trial.Entry, trial.Party, trial.Random, trial.Bindings,
            trial.Input, () => -10000, trial, () => trial.Now, Start);
        host.Execution.Controller.SetAutomation(auto);
        return host;
    }

    /// <summary>Compare diagnostic and plain Core using the same 40 Hz work and no recording.</summary>
    internal static void Measure(string root)
    {
        using var process = Process.GetCurrentProcess();
        using var warmup = new Trial(root, Seed);
        Run(warmup, Open(root, warmup, true), 600);
        using var trial = new Trial(root, Seed);
        var host = Open(root, trial, true);
        var cpu = process.TotalProcessorTime;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Run(trial, host, 3001);
        var elapsed = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        cpu = process.TotalProcessorTime - cpu;
        string hash = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(host.Execution.CachedFrame.Span)));
        Console.WriteLine(FormattableString.Invariant(
            $"wallMs={elapsed.TotalMilliseconds:F1} cpuMs={cpu.TotalMilliseconds:F1} bytes={bytes} rng={trial.Random.Calls} image={hash}"));

        static void Run(Trial trial, CombatExecutionHost host, int count)
        {
            for (uint i = 0; i < count; i++)
            {
                trial.Now = Start + 25 * i;
                if (!host.OuterOpportunity().LogicalFrameProduced)
                    throw new InvalidDataException($"Unexpected end of cost run at {i}.");
                trial.Audio.Clear();
            }
        }
    }

#if ATRIA_FRAME_STATS
    private const string Header = "elapsedMs,heldAction,stickX,stickY";

    /// <summary>Record observed PC wake times and scripted inputs at the sample boundary of build 33 B.</summary>
    internal static void Record(string root, TextWriter output)
    {
        using var trial = new Trial(root, Seed);
        var host = Open(root, trial, false);
        var schedule = host.Ui.Schedule;
        schedule.Diagnostic80Hz = true;
        var samples = new List<Sample>(6100);
        var clock = Stopwatch.StartNew();
        while (!host.Coordinator.Completed)
        {
            uint elapsed = (uint)clock.ElapsedMilliseconds;
            if (!schedule.IsDue(Start + elapsed))
            {
                Thread.Sleep((int)(schedule.Deadline - Start - elapsed));
                continue;
            }

            uint t = elapsed % 2900;
            var sample = new Sample(elapsed, t switch
            {
                >= 250 and < 310 => 4,
                >= 550 and < 610 => 5,
                >= 2100 and < 2160 => 4,
                _ => -1
            }, t switch { < 180 => 850, >= 1560 and < 1900 => -750, _ => 0 },
               t switch { >= 900 and < 1050 => -600, >= 1200 and < 1350 => 600, _ => 0 });
            sample.Apply(trial, false);
            samples.Add(sample);
            if (!host.OuterOpportunity().LogicalFrameProduced)
                throw new InvalidDataException("Recording ended before the last B frame.");
            if (elapsed >= 75_000) break;
        }

        output.WriteLine(Header);
        foreach (var sample in samples) output.WriteLine(sample);
    }

    private static List<Sample> ReadSamples(string path)
    {
        using var input = File.OpenText(path);
        if (input.ReadLine() != Header) throw new InvalidDataException("Invalid combat trace header.");
        var samples = new List<Sample>();
        while (input.ReadLine() is { } row)
        {
            if (row.Split(',') is not [var time, var key, var x, var y])
                throw new InvalidDataException($"Invalid sample {samples.Count}.");
            var sample = new Sample(uint.Parse(time), int.Parse(key), int.Parse(x), int.Parse(y));
            if ((samples.Count == 0 ? sample.Milliseconds != 0 : sample.Milliseconds < samples[^1].Milliseconds)
                || sample.Key is not (-1 or 4 or 5) || sample.X is < -1000 or > 1000 || sample.Y is < -1000 or > 1000)
                throw new InvalidDataException($"Unexpected input at {samples.Count}: {row}");
            samples.Add(sample);
        }
        if (samples.Count < 2 || samples[^1].Milliseconds < 75000 || samples[^2].Milliseconds >= 75000)
            throw new InvalidDataException("Trace must stop at the first sample at or after 75 seconds.");
        return samples;
    }

    /// <summary>Keep all recorded steps. Vary raster demand or isolate producer-side buffer work after raster.</summary>
    internal static void MeasurePixels(string root, string path, string demand)
    {
        var samples = ReadSamples(path);
        if (samples.Count < 600) throw new InvalidDataException("Trace too short for warmup.");
        bool send = demand is "send-all" or "send-60";
        bool drawAll = send || demand == "all";
        ushort[] frame = send ? new ushort[640 * 480] : [];
        uint[] converted = new uint[frame.Length], published = new uint[frame.Length];
        using var process = Process.GetCurrentProcess();
        using (var warmup = new Trial(root, Seed))
            Run(warmup, Open(root, warmup, false), 600);
        using var trial = new Trial(root, Seed);
        var host = Open(root, trial, false);
        var cpu = process.TotalProcessorTime;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var (drawn, sent, sounds) = Run(trial, host, samples.Count);
        var elapsed = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        cpu = process.TotalProcessorTime - cpu;

        // Force the final image outside the measured interval, even for the no-demand control.
        string image = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(host.Execution.CachedFrame.Span)));
        if (send && (sent == 0 || !published.AsSpan().SequenceEqual(converted)))
            throw new InvalidDataException("Producer buffer was not copied.");
        using var state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendState(state, trial);
        Console.WriteLine(FormattableString.Invariant(
            $"demand={demand} steps={samples.Count} drawn={drawn} sent={sent} sounds={sounds} rng={trial.Random.Calls} wallMs={elapsed.TotalMilliseconds:F1} cpuMs={cpu.TotalMilliseconds:F1} bytes={bytes} state={Convert.ToHexString(state.GetHashAndReset())} image={image}"));

        (int Drawn, int Sent, int Sounds) Run(Trial world, CombatExecutionHost driver, int count)
        {
            driver.Ui.Schedule.Diagnostic80Hz = true;
            int drawn = 0, sent = 0, sounds = 0, lastSlot = -1;
            for (int i = 0; i < count; i++)
            {
                var sample = samples[i];
                sample.Apply(world, false);
                if (!driver.OuterOpportunity(present: false).LogicalFrameProduced)
                    throw new InvalidDataException($"Missing logical step at {i}.");
                int slot = (int)(sample.Milliseconds * 60 / 1000);
                if (drawAll || (demand == "60" && slot != lastSlot))
                {
                    if (!driver.PresentCached()) throw new InvalidDataException($"Missing frame at {i}.");
                    drawn++;
                }
                if (send && (demand == "send-all" || slot != lastSlot))
                {
                    // Model only the legacy producer's two copies and RGB565 expansion. No locks, waits or GPU.
                    driver.Execution.CachedFrame.Span.CopyTo(frame);
                    for (int j = 0; j < frame.Length; j++) converted[j] = SpriteRaster.ToBgra32(frame[j]);
                    converted.AsSpan().CopyTo(published);
                    sent++;
                }
                lastSlot = slot;
                sounds += world.Audio.Count;
                world.Audio.Clear();
            }
            return (drawn, sent, sounds);
        }
    }

    /// <summary>Reuse observed deadlines and held states. No wall clock, sleeps or inferred ticks on replay.</summary>
    internal static void Replay(string root, string path, bool varyDisplay)
    {
        var samples = ReadSamples(path);
        if (varyDisplay)
        {
            foreach (int hz in new[] { 0, 30, 40, 60, 80, 120, -1 })
                Compare(root, samples, "EBAT916", false, 75_000, hz);
            Compare(root, samples, "EBAT916", true, 75_000, -1);
            Compare(root, samples, "spell+wave", true, 12_000, -1);
            Compare(root, samples, "SBATTL02+end", false, 15_000, 0);
            return;
        }

        Compare(root, samples, "SBATTL02", false, 15_000);
        Compare(root, samples, "EBAT916", false, 75_000);
        Compare(root, samples, "EBAT916", true, 75_000);
        Compare(root, samples, "spell+wave", true, 12_000);
    }

    /// <summary>Compare actual spell and wave dispatch under a stalled clock against exact 12/13 ms deadlines.</summary>
    internal static void CheckFixedClock(string root)
    {
        var queue = new SceneScheduler(1);
        queue.Schedule(queue.Owner(0), 0, StepPhase.Actors, ScheduledAction.Simulate, 12_500);
        var samples = new List<Sample>();
        void Record(ScheduledStep step)
        {
            int n = samples.Count;
            uint expectedMs = (uint)(n / 2 * 25 + n % 2 * 12);
            if (step.DueUs / 1000 != expectedMs) throw new InvalidOperationException("The exact clock drifted from B.");
            samples.Add(new(expectedMs, -1, 0, 0));
        }
        // Six steps per ordinary wake. The simulated stall spans sixty steps.
        for (long wake = 0; wake <= 12_000_000; wake += 75_000)
        {
            if (wake is > 3_000_000 and < 3_750_000) continue;
            while (!queue.RunBatch(wake, Record)) { }
        }
        if (samples.Count != 961 || queue.MaxLatenessUs != 737_500)
            throw new InvalidOperationException("The stall changed the simulation timeline.");
        Compare(root, samples, "spell+wave", true, 12_000, 0);
    }

    /// <summary>Keep both worlds independent, including input history, RNG, resources and sound order.</summary>
    private static void Compare(string root, List<Sample> samples, string name, bool auto, uint duration, int? displayHz = null)
    {
        bool scripted = name is "SBATTL02" or "SBATTL02+end";
        using var a = new Trial(root, Seed, scripted);
        using var b = new Trial(root, Seed, scripted);
        var left = Open(root, a, auto);
        var right = Open(root, b, auto);
        left.Ui.Schedule.Diagnostic80Hz = right.Ui.Schedule.Diagnostic80Hz = true;
        var scheduled = new SceneScheduler(1);
        int party = a.Entry.Runtime.Scene.PartyStartIndex;
        if (name == "spell+wave")
        {
            // Spawn condition 7 requires a clock strictly past 6000 ms with this start time.
            foreach (var trial in new[] { a, b })
            {
                var actor = trial.Entry.Runtime.Actors[0].State;
                actor.SpawnCondition = 7;
                actor.SpawnEncounterThreshold = actor.SpawnStartTime = actor.SpawnPlacement = 0;
            }
        }
        using var state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var pixels = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var recentMarkers = new Queue<string>();
        int steps = 0, magic = 0, jumping = 0, sounds = 0;
        int drawn = 0, presented = 0;
        uint? spawnedAt = null;
        CombatBurstComparison.Verify(a, b, left.Execution, right.Execution);
        AppendState(state, a);
        foreach (var sample in samples)
        {
            sample.Apply(a, auto);
            sample.Apply(b, auto);
            // Both worlds enter the same terminal actor pass with no enemies or pending reinforcements.
            if (name == "SBATTL02+end" && steps == 10)
            {
                foreach (var trial in new[] { a, b })
                    for (int i = 0; i < party; i++)
                    {
                        var enemy = trial.Entry.Runtime.Actors[i].State;
                        enemy.Active = enemy.Health = enemy.SpawnCondition = 0;
                    }
            }
            if (name == "spell+wave" && steps == 10)
            {
                left.Execution.ApplyFrameEffect(party, 106, 10, a.Now);
                right.Execution.ApplyFrameEffect(party, 106, 10, b.Now);
            }
            try
            {
                if (!left.Ui.Schedule.IsDue(a.Now)) throw new InvalidDataException("Input precedes deadline.");
                if (!right.Ui.Schedule.TryBeginStep(scheduled, b.Now * 1000L))
                    throw new InvalidDataException("Scheduled B missed a recorded opportunity.");
                var x = left.OuterOpportunity();
                var y = right.OuterOpportunity(present: displayHz is null);
                if (x != y || x.SampledMilliseconds != a.Now || left.Ui.Schedule.Deadline != right.Ui.Schedule.Deadline)
                    throw new InvalidDataException($"Dispatch: {x} vs {y}.");
                int requests = 0;
                if (x.LogicalFrameProduced)
                {
                    if (right.Execution.FrameSerial != x.FrameSerial || right.Execution.FrameTime != a.Now)
                        throw new InvalidDataException("Wrong visual snapshot.");
                    if (displayHz.HasValue && right.Execution.RenderedSerial == x.FrameSerial)
                        throw new InvalidDataException("Rasterized before a display request.");

                    // Group display requests at recorded sample boundaries. Irregular output includes
                    // long gaps and bursts of repeated presents of the same frame.
                    requests = displayHz switch
                    {
                        null => 1,
                        0 => 0,
                        -1 => (steps % 31) switch { 0 => 3, 1 or 4 or 7 => 1, _ => 0 },
                        int hz => (int)sample.Milliseconds * hz / 1000 + 1 - presented
                    };
                    if (displayHz.HasValue)
                        for (int i = 0; i < requests; i++)
                            if (!right.PresentCached()) throw new InvalidDataException("Missing presentation.");
                    presented += requests;
                    if ((requests > 0) != (right.Execution.RenderedSerial == x.FrameSerial))
                        throw new InvalidDataException("Unexpected presentation or rasterization.");
                }
                if (b.Presentations != presented)
                    throw new InvalidDataException("Unrequested display or missing presentation.");
                if (x.Actors is null) magic++;
                if (name == "spell+wave" && a.Entry.Runtime.Actors[0].State.SpawnCondition == 0)
                    spawnedAt ??= a.Now;
                if (a.Entry.Runtime.Actors[party].State.JumpStage != 0) jumping++;
                sounds += a.Audio.Count;
                AppendState(state, a);
                CombatBurstComparison.Verify(a, b, left.Execution, right.Execution);
                if (requests > 0)
                {
                    drawn++;
                    var image = left.Execution.CachedFrame.Span;
                    int diff = image.CommonPrefixLength(right.Execution.CachedFrame.Span);
                    if (diff < image.Length) throw new InvalidDataException($"Presentation pixel {diff}.");
                    pixels.AppendData(MemoryMarshal.AsBytes(image));
                }
                if (recentMarkers.Count == 4) recentMarkers.Dequeue();
                recentMarkers.Enqueue(CombatBurstComparison.Marker(a.Entry.Runtime.Actors[party]));
                steps++;
                if (x.Terminal || sample.Milliseconds >= duration) break;
            }
            catch (InvalidDataException error)
            {
                var recent = samples.GetRange(Math.Max(0, steps - 4), Math.Min(5, steps + 1));
                throw new InvalidDataException(
                    $"{name} auto={auto} hz={displayHz} step={steps} ms={sample.Milliseconds} after dispatch: {error.Message} " +
                    $"rng={a.Random.CaptureRuntime()}/{b.Random.CaptureRuntime()} " +
                    $"due={left.Ui.Schedule.Deadline}/{right.Ui.Schedule.Deadline} samples=[{string.Join("; ", recent)}] " +
                    $"previous leader=[{string.Join("; ", recentMarkers)}]", error);
            }
        }

        if (name == "SBATTL02+end" && (left.Coordinator.TerminalResult?.ReturnCode != 1 || steps != 11))
            throw new InvalidDataException("Expected victory on the first pass after clearing the enemy slots.");
        if (name == "spell+wave" && (magic == 0 || spawnedAt is null or <= 6000))
            throw new InvalidDataException("Expected both a spell pause and a wave.");
        if (name == "EBAT916" && (a.Now - Start < duration || jumping == 0))
            throw new InvalidDataException("Missing full benchmark or jump coverage.");
        if (displayHz.HasValue)
        {
            string rate = displayHz == -1 ? "irregular" : $"{displayHz}Hz";
            Console.WriteLine($"{name} auto={auto} display={rate} steps={steps} drawn={drawn} presented={presented} " +
                $"terminal={left.Coordinator.TerminalResult} sounds={sounds} rng={a.Random.Calls}");
            return;
        }
        Console.WriteLine($"{name} auto={auto} steps={steps} ms={a.Now - Start} terminal={left.Coordinator.TerminalResult} " +
            $"magic={magic} jump={jumping} sounds={sounds} rng={a.Random.Calls} " +
            $"state={Convert.ToHexString(state.GetHashAndReset())} pixels={Convert.ToHexString(pixels.GetHashAndReset())}");
    }

    /// <summary>Reference digest of ordered sound commands, actor records, party globals, targets and random stream.</summary>
    private static void AppendState(IncrementalHash hash, Trial trial)
    {
        hash.AppendData(BitConverter.GetBytes(trial.Now));
        hash.AppendData(BitConverter.GetBytes(trial.Random.State));
        hash.AppendData(BitConverter.GetBytes(trial.Random.Calls));
        hash.AppendData(BitConverter.GetBytes(trial.Audio.Count));
        hash.AppendData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(trial.Audio)));
        hash.AppendData(MemoryMarshal.AsBytes(trial.Party.Globals.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(trial.Entry.Runtime.TargetIndices.AsSpan()));
        foreach (var actor in trial.Entry.Runtime.Actors) hash.AppendData(CombatActorCodec.Encode(actor.State));
    }
#endif
}
