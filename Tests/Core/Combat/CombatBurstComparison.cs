using System.Diagnostics;
using System.Runtime.CompilerServices;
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
    internal const uint Start = 1000;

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
    internal static void Verify(Trial a, Trial b, CombatExecutionRuntime left, CombatExecutionRuntime right)
    {
        void Fail(string field) => throw new InvalidDataException($"{field} mismatch at {a.Now - Start} ms.");
        if (a.Random.CaptureRuntime() != b.Random.CaptureRuntime()) Fail("RNG");
        if (!a.Audio.SequenceEqual(b.Audio)) Fail($"Sound commands [{string.Join(',', a.Audio)}] vs [{string.Join(',', b.Audio)}]");
        a.Audio.Clear();
        b.Audio.Clear();
        int global = a.Party.Globals.AsSpan().CommonPrefixLength(b.Party.Globals);
        if (global != a.Party.Globals.Length) Fail($"Globals[{global}]");
        int target = left.Runtime.TargetIndices.AsSpan().CommonPrefixLength(right.Runtime.TargetIndices);
        if (target != left.Runtime.TargetIndices.Length) Fail($"Target[{target}]");
        void Match<T>(T expected, T actual, int slot = -1, [CallerArgumentExpression(nameof(expected))] string field = "")
            where T : IEquatable<T>
        {
            if (!expected.Equals(actual))
                Fail($"{(slot < 0 ? "Scene" : $"Particle {slot}")} {field}={expected}/{actual}");
        }

        Match(left.Camera.Primary.X, right.Camera.Primary.X);
        Match(left.Camera.Primary.Y, right.Camera.Primary.Y);
        Match(left.Frames.EncounterCounter, right.Frames.EncounterCounter);
        Match(left.Frames.EmptyPassCounter, right.Frames.EmptyPassCounter);
        Match(left.Frames.Shake.Amplitude, right.Frames.Shake.Amplitude);
        Match(left.Frames.Shake.Phase, right.Frames.Shake.Phase);
        Match(left.Frames.Shake.Remaining, right.Frames.Shake.Remaining);
        Match(left.GlobalEffectBusy, right.GlobalEffectBusy);
        Match(left.Particles.NextSlot, right.Particles.NextSlot);
        Match(left.Runtime.NextStatusExpiry, right.Runtime.NextStatusExpiry);
        if (!CombatStatusCodec.Encode(left.Magic.GlobalStatus).AsSpan().SequenceEqual(CombatStatusCodec.Encode(right.Magic.GlobalStatus)))
            Fail("Global status");
        for (int i = 0; i < CombatParticleSystem.Capacity; i++)
        {
            var x = left.Particles.Slots[i];
            var y = right.Particles.Slots[i];
            Match(x.Assets is null, y.Assets is null, i);
            Match(x.ContainerAssets is null, y.ContainerAssets is null, i);
            Match(x.Kind, y.Kind, i);
            Match(x.X, y.X, i);
            Match(x.Y, y.Y, i);
            Match(x.Depth, y.Depth, i);
            Match(x.FrameIndex, y.FrameIndex, i);
            Match(x.NextFrameTime, y.NextFrameTime, i);
            Match(x.SequenceIndex, y.SequenceIndex, i);
            Match(x.VelocityX, y.VelocityX, i);
            Match(x.VelocityY, y.VelocityY, i);
            Match(x.HitDelay, y.HitDelay, i);
            Match(x.CompletedCycles, y.CompletedCycles, i);
            Match(x.Facing, y.Facing, i);
            Match(x.SpriteX, y.SpriteX, i);
            Match(x.SpriteY, y.SpriteY, i);
            Match(x.AccelerationY, y.AccelerationY, i);
            Match(x.FrameInterval, y.FrameInterval, i);
            Match(x.DepthTolerance, y.DepthTolerance, i);
            Match(x.ExpiryRule, y.ExpiryRule, i);
        }
        for (int i = 0; i < left.Runtime.Actors.Count; i++)
        {
            var x = left.Runtime.Actors[i];
            var y = right.Runtime.Actors[i];
            string? field = x.CurrentCommandIndex != y.CurrentCommandIndex ? "command" :
                x.ControlPlayer != y.ControlPlayer ? "player" :
                left.Controller.Spells?.NextDecision(i) != right.Controller.Spells?.NextDecision(i) ? "spell deadline" :
                x.Animation?.SequenceIndex != y.Animation?.SequenceIndex ? "sequence" :
                x.Animation?.BoundFrameIndex != y.Animation?.BoundFrameIndex ? "marker" :
                x.State.Health != y.State.Health ? "health" : x.State.Mana != y.State.Mana ? "mana" :
                x.State.Motion != y.State.Motion ? "motion" : null;
            var expected = CombatActorCodec.Encode(x.State);
            var actual = CombatActorCodec.Encode(y.State);
            int offset = expected.AsSpan().CommonPrefixLength(actual);
            if (field == null && offset < expected.Length)
                field = $"record[0x{offset:X}]={expected[offset]}/{actual[offset]}";
            if (field != null)
                Fail($"Actor {i} {field}, {Marker(x)} vs {Marker(y)}");
        }
    }

    internal static string Marker(CombatActorImage actor) =>
        $"command={actor.CurrentCommandIndex} animation={actor.Animation?.SequenceIndex}/{actor.Animation?.BoundFrameIndex} " +
        $"due={actor.State.AnimationDeadline} hp={actor.State.Health} mana={actor.State.Mana}";

    /// <summary>Separate mutable party, input edges, resources and sound recorder for each simulation.</summary>
    internal sealed class Trial : ICombatPresentationHost, IDisposable
    {
        public uint Now = Start;
        public int Key = -1;
        public readonly List<int> Audio = [];
        public readonly CombatEntryPreparation Entry;
        public readonly GameState Party;
        public readonly LegacyRandom Random;
        public readonly ControlBindings Bindings;
        public readonly CombatScanInput Input;

        public Trial(string root, uint seed, bool scripted = false)
        {
            var items = ItemCatalog.Parse(File.ReadAllBytes(Path.Combine(root, "ATITEM.DAT")));
            Party = InitialGameState.Create(items, LegacyTextTables.ParseMessages(File.ReadAllBytes(Path.Combine(root, "TEXTmsg.dat"))));
            Bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(root, "BATTLE.CFG")));
            Input = new(scan => Key >= 0 && scan == Bindings[0, Key]);
            int voice = 0;
            CombatEntryRequest encounter = scripted ? new(FixedEncounterKind.Scripted, 2)
                : new(FixedEncounterKind.Forced, 916);
            Entry = new(root, encounter, new LegacyRandom(123), () => 123,
                Start, _ => new Voice(Audio, ++voice), bytes => Audio.Add(bytes.Length));
            if (scripted)
            {
                var initial = new CombatPartySelection(Party, 1);
                foreach (var command in new[] { CombatSelectionInput.Toggle, CombatSelectionInput.Next,
                             CombatSelectionInput.Toggle, CombatSelectionInput.Finish })
                    initial.ApplyInput((_, key) => key == command, _ => { });
                initial.Commit(Party);
                Entry.BindSelectedParty(initial, 0, Start);
                Random = Entry.CreateBattleRandom(seed);
                return;
            }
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
        internal int Presentations { get; private set; }
        public void Present(ReadOnlySpan<ushort> pixels) => Presentations++;
    }

    private sealed class Voice(List<int> events, int id) : IBufferedSoundEffect
    {
        public void SetCurrentVolume(int value) { }
        public void Play() => events.Add(id);
        public void StopAll() => events.Add(-id);
        public void Dispose() { }
    }
}
