using Atria.Core.Game.Combat;
using Atria.Core.Resources.Codecs;

namespace Tests.Core.Combat;

internal static class CombatHitPassTests
{
    public static string Run(string root)
    {
        var (runtime, state) = PartySpellTests.Fixture(root);
        int slot = runtime.Scene.PartyStartIndex;
        var hero = runtime.Actors[slot];
        var a = hero.State;
        var guard = runtime.Actors[slot + 1].State;
        var target = runtime.Actors[slot + 2].State;
        foreach (var image in runtime.Actors)
            image.State.HurtRight = image.State.HurtLeft;
        foreach (var d in new[] { guard, target })
        {
            d.Team = 1;
            d.HurtLeft = d.HurtTop = 10;
            d.HurtRight = d.HurtBottom = 20;
            d.Health = d.MaximumHealth = 1000;
            d.ActionFlags = (int)CombatActionFlags.Guarding;
        }
        guard.Facing = byte.MaxValue;
        target.Facing = a.Facing = 1;
        a.ControlledBy = 1;
        a.AttackLeft = a.AttackRight = a.AttackTop = 10;
        a.AttackBottom = 20;

        // Isolate the hit rules from incidental ANI data while retaining real defender reactions.
        var strike = new AnimationFrame(new ushort[AnimationFrame.WordCount], 0, 0, 0)
            { Damage = 30, HitPriority = 10, Reaction = 2 };
        var binding = hero.Binding!;
        var ani = binding.Assets.Animation;
        var assets = binding.Assets with { Animation = ani with { Sequences = [.. ani.Sequences, new(0, [strike])] } };
        hero.Animation = new(a, binding.Info, assets);
        hero.Animation.BeginSequenceCommand(ani.Sequences.Length, 32, 0);
        var events = new List<string>();
        int Roll() { events.Add("roll"); return 0; }
        void Arm() => CombatAnimationFrameEffects.ApplyEvents(a, binding.Info, strike, 0, Roll,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
            (_, _) => throw new InvalidOperationException());
        var executor = new CombatHitExecutor(runtime, state, Roll, p => events.Add($"p{p.Id}"), s => events.Add($"s{s}"));
        var pass = new CombatHitPass(runtime, executor);

        Arm();
        pass.Run(32);
        Check(a.HitLatch == 1 && events.Count == 0, "Empty attack must stay armed.");
        a.AttackRight = 20;
        guard.Depth = target.Depth = a.Depth + 21;
        pass.Run(33);
        Check(a.HitLatch == 0 && events.Count == 0, "Exact hero depth limit must miss and spend the attempt.");
        guard.Depth = target.Depth = a.Depth + 20;
        pass.Run(34);
        Check(events.Count == 0, "Moving into reach cannot revive a missed attempt.");
        Arm();
        pass.Run(64);
        Check(guard.Health == 1000 && guard.Motion == 14 && target.Health is > 0 and < 1000 &&
            a.HitLatch == 0 && a.HitConnected == 1 && executor.Hits.LastHitTargets[slot] == slot + 2 &&
            runtime.TargetIndices[slot] == slot + 2 && a.TargetBarDeadline == 7064,
            "One swing must block in front and hit through a rear guard in slot order.");
        Check(events.SequenceEqual(["p10", "s3", "roll", "roll", $"s{runtime.Actors[slot + 2].Binding!.Info.HitSound}"]),
            $"Unexpected block, damage and random order: {string.Join(",", events)}");
        events.Clear();
        int health = target.Health;
        pass.Run(65);
        Arm();
        pass.Run(96);
        Check(target.Health == health && a.HitLatch == 0 && events.Count == 0, "Rearmed hit ignored immunity.");
        target.Invulnerable = 0;
        target.Team = a.Team;
        Arm();
        pass.Run(128);
        Check(events.Count == 0 && target.Health == health, "A changed team was ignored.");
        target.Team = 1;
        Arm();
        pass.Run(160);
        Check(target.Health < health && events.Count(x => x == "roll") == 2,
            "A later strike in the same sequence must be able to hit again.");
        // A lethal launch rebinds the victim's frame but leaves its armed rectangle for this pass.
        guard.Active = guard.Health = 0;
        target.Health = 1;
        target.Invulnerable = 0;
        target.HitLatch = 1;
        target.AttackLeft = a.HurtLeft = 10;
        target.AttackRight = a.HurtRight = 20;
        target.AttackTop = a.HurtTop = 10;
        target.AttackBottom = a.HurtBottom = 20;
        events.Clear();
        int initial = a.Health;
        Arm();
        pass.Run(192);
        Check(target.Health == 0 && target.Motion == 8 && target.HitLatch == 0 && a.Health == initial - 1 &&
            executor.Hits.LastHitTargets[slot + 2] == slot && events.SequenceEqual([
                "roll", "roll", $"s{runtime.Actors[slot + 2].Binding!.Info.HitSound}",
                $"s{runtime.Actors[slot + 2].Binding!.Info.KnockdownSound}", "roll", "roll", "roll",
                $"s{binding.Info.KnockdownSound}"]), "A simultaneous lethal hit changed the response or random order.");
        events.Clear();
        pass.Run(193);
        Check(events.Count == 0 && a.Health == initial - 1, "A spent counterattack must not repeat.");
        return "Combat ordered attacks: latch, strict depth, slot order, opposing guards, immunity, team and repeated swings passed.";
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
