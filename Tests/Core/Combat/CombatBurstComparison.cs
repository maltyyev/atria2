using System.Diagnostics;
using Atria.Core.Contracts.Audio;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;
using Atria.Core.Resources.Audio;
using Atria.Core.Runtime.Audio;

namespace Tests.Core.Combat;

/// <summary>Side-by-side EBAT916 replay. Only time, input and opportunity count cross into the experiment.</summary>
internal static class CombatBurstComparison
{
    private const uint Start = 1000;

    internal static void Run(string root, uint seed, int passes, int seconds, bool automatic)
    {
        if (passes <= 0) throw new ArgumentOutOfRangeException(nameof(passes));
        if (seconds is < 1 or > 75) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var original = new Trial(root, seed);
        using var trial = new Trial(root, seed);
        using var slow = new Trial(root, seed);
        var reference = new CombatExecutionHost(root, original.Entry, original.Party, original.Random,
            original.Bindings, original.Input, () => -10000, original, () => original.Now, Start);
        var candidate = new CombatBurst(root, trial.Entry, trial.Party, trial.Bindings, trial.Input, trial.Random, Start);
        var oncePerFrame = new CombatBurst(root, slow.Entry, slow.Party, slow.Bindings, slow.Input, slow.Random, Start);
        reference.Execution.Controller.SetAutomation(automatic);
        candidate.World.Controller.SetAutomation(automatic);
        oncePerFrame.World.Controller.SetAutomation(automatic);
        var baseline = new Observations();
        var limited = new Observations();
        int firstDifferentFrame = -1;
        int resume = 0, samples = 0;
        long total = 0, oldTicks = 0, newTicks = 0;
        bool rendered = false;
        for (int t = 0; t < seconds * 1000 && !reference.Coordinator.Completed; t++)
        {
            uint now = Start + (uint)t;
            int key = automatic ? -1 : (now % 2900) switch
            {
                < 160 => 1, >= 250 and < 305 => 4, >= 550 and < 600 => 5, >= 1560 and < 1900 => 0, _ => -1
            };
            if (t < resume && original.Key == key) continue;
            original.Now = trial.Now = now;
            original.Key = trial.Key = key;
            samples++;
            int count = 0;
            long mark = Stopwatch.GetTimestamp();
            while (count < passes && !reference.Coordinator.Completed)
            {
                var step = reference.OuterOpportunity();
                count++;
                if (step.LogicalFrameProduced) baseline.Record(t, reference.Execution);
                int delay = step.LogicalFrameProduced
                    ? Math.Min(t / 25 % 2 == 0 ? 5 : 13, reference.PresentationWaitBudget(now))
                    : rendered ? reference.IdleWaitBudget(now) : reference.SettledWaitBudget(now);
                rendered = step.LogicalFrameProduced;
                if (delay <= 0) continue;
                resume = t + delay;
                break;
            }
            oldTicks += Stopwatch.GetTimestamp() - mark;
            total += count;
            int priorFrames = candidate.Frames;
            mark = Stopwatch.GetTimestamp();
            candidate.Resolve(now, count);
            newTicks += Stopwatch.GetTimestamp() - mark;

            if (reference.Coordinator.TerminalResult != candidate.Result ||
                reference.Coordinator.FrameSerial != (ulong)candidate.Frames)
                throw new InvalidDataException($"Frame or outcome mismatch at {t} ms.");
            if (candidate.Frames != priorFrames &&
                !reference.Execution.CachedFrame.Span.SequenceEqual(candidate.World.CachedFrame.Span))
                throw new InvalidDataException($"Pixel mismatch at {t} ms.");
            Verify(original, trial, reference.Execution, candidate.World);
            if (candidate.Frames == priorFrames) continue;

            // The negative control receives exactly the same display times and held controls.
            if (now - Start != (uint)priorFrames * 25) throw new InvalidDataException("Expected a 40 Hz display trace.");
            slow.Now = now;
            slow.Key = key;
            if (oncePerFrame.Result is null) oncePerFrame.Resolve(now, 1);
            limited.Record(t, oncePerFrame.World);
            if (firstDifferentFrame < 0 &&
                !reference.Execution.CachedFrame.Span.SequenceEqual(oncePerFrame.World.CachedFrame.Span))
                firstDifferentFrame = t;
        }
        double ms = 1000d / Stopwatch.Frequency;
        Console.WriteLine(FormattableString.Invariant(
            $"PASS seed={seed} auto={automatic} rate={passes} seconds={seconds} samples={samples} frames={candidate.Frames} passes={total} steps={candidate.Steps} rng={trial.Random.Calls} skippedDraws={candidate.DiscardedDraws} oldMs={oldTicks * ms:F1} newMs={newTicks * ms:F1}"));
        Console.WriteLine($"40Hz firstPixelDiffMs={firstDifferentFrame} rng={slow.Random.Calls} reference={baseline} limited={limited}");
    }

    /// <summary>Player-visible events at matching display times, including the first loss of health on either side.</summary>
    private sealed class Observations
    {
        private int attack = -1, damage = -1, health;
        private int[]? previous;

        internal void Record(int time, CombatExecutionRuntime world)
        {
            var actors = world.Runtime.ActorSlots;
            if (attack < 0 && actors[world.Runtime.Scene.PartyStartIndex].State.Motion == (int)CombatMotionKind.Attack)
                attack = time;
            previous ??= new int[actors.Length];
            health = 0;
            for (int i = 0; i < actors.Length; i++)
            {
                int current = actors[i].State.Health;
                if (current < previous[i] && damage < 0) damage = time;
                previous[i] = current;
                health += current;
            }
        }

        public override string ToString() => $"(attackMs={attack},damageMs={damage},hp={health})";
    }

    /// <summary>Check more state than the proposed stopping rule uses, outside the measured region.</summary>
    private static void Verify(Trial a, Trial b, CombatExecutionRuntime left, CombatExecutionRuntime right)
    {
        void Fail(string field) => throw new InvalidDataException($"{field} mismatch at {a.Now - Start} ms.");
        if (a.Random.CaptureRuntime() != b.Random.CaptureRuntime()) Fail("RNG");
        if (!a.Audio.SequenceEqual(b.Audio)) Fail("Sound commands");
        a.Audio.Clear();
        b.Audio.Clear();
        if (!a.Party.Globals.AsSpan().SequenceEqual(b.Party.Globals)) Fail("Globals");
        if (!left.Runtime.TargetIndices.AsSpan().SequenceEqual(right.Runtime.TargetIndices)) Fail("Targets");
        if (left.Camera.Primary.X != right.Camera.Primary.X || left.Camera.Primary.Y != right.Camera.Primary.Y ||
            left.Frames.EncounterCounter != right.Frames.EncounterCounter ||
            left.Frames.EmptyPassCounter != right.Frames.EmptyPassCounter ||
            left.Frames.Shake.Amplitude != right.Frames.Shake.Amplitude ||
            left.Frames.Shake.Phase != right.Frames.Shake.Phase ||
            left.Frames.Shake.Remaining != right.Frames.Shake.Remaining ||
            left.GlobalEffectBusy != right.GlobalEffectBusy || left.Particles.NextSlot != right.Particles.NextSlot ||
            !CombatStatusCodec.Encode(left.Magic.GlobalStatus).AsSpan().SequenceEqual(CombatStatusCodec.Encode(right.Magic.GlobalStatus)))
            Fail("Scene");
        for (int i = 0; i < CombatParticleSystem.Capacity; i++)
        {
            var x = left.Particles.Slots[i];
            var y = right.Particles.Slots[i];
            if ((x.Assets is null) != (y.Assets is null) || x.Kind != y.Kind ||
                x.X != y.X || x.Y != y.Y || x.Depth != y.Depth || x.FrameIndex != y.FrameIndex ||
                x.NextFrameTime != y.NextFrameTime || x.SequenceIndex != y.SequenceIndex ||
                x.VelocityX != y.VelocityX || x.VelocityY != y.VelocityY ||
                x.HitDelay != y.HitDelay || x.CompletedCycles != y.CompletedCycles)
                Fail($"Particle {i}");
        }
        for (int i = 0; i < left.Runtime.Actors.Count; i++)
        {
            var x = left.Runtime.Actors[i];
            var y = right.Runtime.Actors[i];
            if (x.CurrentCommandIndex != y.CurrentCommandIndex || x.ControlPlayer != y.ControlPlayer ||
                left.Controller.Spells?.NextDecision(i) != right.Controller.Spells?.NextDecision(i) ||
                x.Animation?.BoundFrameIndex != y.Animation?.BoundFrameIndex ||
                !CombatActorCodec.Encode(x.State).AsSpan().SequenceEqual(CombatActorCodec.Encode(y.State)))
                Fail($"Actor {i}");
        }
    }

    /// <summary>Separate mutable party, input edges, resources and sound recorder for each simulation.</summary>
    private sealed class Trial : ICombatPresentationHost, IDisposable
    {
        public uint Now = Start;
        public int Key = -1;
        public readonly List<int> Audio = [];
        public readonly CombatEntryPreparation Entry;
        public readonly GameState Party;
        public readonly LegacyRandom Random;
        public readonly ControlBindings Bindings;
        public readonly CombatScanInput Input;

        public Trial(string root, uint seed)
        {
            var items = ItemCatalog.Parse(File.ReadAllBytes(Path.Combine(root, "ATITEM.DAT")));
            Party = InitialGameState.Create(items, LegacyTextTables.ParseMessages(File.ReadAllBytes(Path.Combine(root, "TEXTmsg.dat"))));
            Bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(root, "BATTLE.CFG")));
            Input = new(scan => Key >= 0 && scan == Bindings[0, Key]);
            for (int i = 0; i < Party.Heroes.Length; i++)
            {
                var hero = Party.Heroes[i];
                hero.MemberStatus = hero.SelectedForBattle = i < 6 ? 1 : 0;
                hero.CombatForm = hero.MagicRank = 5;
                hero.Level = 10;
                hero.Mana = hero.MaximumMana = 1000;
                hero.Health = hero.MaximumHealth = 20000;
            }
            var selected = new CombatPartySelection(Party, 1);
            selected.ApplyInput((_, action) => action == CombatSelectionInput.Finish, _ => { });
            selected.Commit(Party);
            int voice = 0;
            Entry = new(root, new(FixedEncounterKind.Forced, 916), new LegacyRandom(123), () => 123,
                Start, _ => new Voice(Audio, ++voice), bytes => Audio.Add(bytes.Length));
            Entry.BindSelectedParty(selected, 6, Start);
            foreach (var image in Entry.Runtime.Actors)
            {
                var actor = image.State;
                if (image.Binding is null || actor.Active == 0 || actor.SpawnCondition != 0) continue;
                actor.Health = actor.MaximumHealth = actor.DisplayedHealth = actor.HealthBarMaximum = 20000;
            }
            Entry.Runtime.CaptureEncounterStrength();
            Random = Entry.CreateBattleRandom(seed);
        }

        public void Dispose() => Entry.Dispose();
        public void PumpEventsAndMusic() { }
        public void BeginInputSample(uint milliseconds) { }
        public void CompleteFrameInput() { }
        public void Present(ReadOnlySpan<ushort> pixels) { }
    }

    private sealed class Voice(List<int> events, int id) : IBufferedSoundEffect
    {
        public void SetCurrentVolume(int value) { }
        public void Play() => events.Add(id);
        public void StopAll() => events.Add(-id);
        public void Dispose() { }
    }
}
