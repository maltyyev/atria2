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
using Atria.Core.Runtime.Timing;

namespace Tests.Core.Combat;

public static class CombatExecutionHostTests
{
    public static string Run(string root)
    {
        CheckRecovery(root);
        Check(SwitchAndHit(root, false).SequenceEqual(SwitchAndHit(root, true)),
            "Deferred rendering must use the captured actors, bars and notice, even when live state changes.");
        var sparse = Replay(root, 0);
        var frequent = Replay(root, 7);
        Check(sparse.State.SequenceEqual(frequent.State) && sparse.Pixels.SequenceEqual(frequent.Pixels) && sparse.RandomState == frequent.RandomState
&& sparse.RandomCalls == frequent.RandomCalls, "Extra presentations cannot alter the connected battle state, RNG or completed logical image.");
        Check(frequent.Presents > sparse.Presents, "Comparison actually exercised additional presentations.");
        return "Connected combat host: real actor/hit/UI pipeline, initial rank notice, held shortcut, pause clock, magic gate and presentation invariance passed.";
    }

    private static void CheckRecovery(string root)
    {
        using var trial = new CombatBurstComparison.Trial(root, 123);
        var host = new CombatExecutionHost(root, trial.Entry, trial.Party, trial.Random, trial.Bindings,
            trial.Input, () => -10000, trial, () => trial.Now, trial.Now);
        ICombatSerialHost serial = host;
        var scene = host.Execution.Runtime;
        int leader = scene.Scene.PartyStartIndex;
        var hero = scene.Actors[leader].State;
        var other = scene.Actors[leader + 1].State;
        var enemy = scene.Actors[0].State;
        foreach (var actor in new[] { hero, other, enemy })
        {
            Array.Fill(actor.Equipment, -1);
            actor.Mana = actor.ManaRecoveryDeadline = 0;
            actor.MaximumMana = 10;
        }
        void Step(uint offset)
        {
            uint time = trial.Now + offset;
            serial.AdvanceVisualState(time, false);
            serial.ProcessFrameInput(time, host.Ui.Schedule);
        }

        hero.ControlRole = 1;
        hero.Equipment[5] = ItemIds.ManaRing;
        scene.TargetIndices[leader] = 0;
        hero.TargetBarDeadline = (int)trial.Now + 3;
        Step(1);
        Check(hero.Mana == 0 && enemy.Mana == 0 && hero.ManaRecoveryDeadline == 0 && enemy.ManaRecoveryDeadline == 0,
            "A visible target without a ring cannot borrow the leader's ring or reset either timer.");
        enemy.Equipment[2] = ItemIds.ManaRing;
        Step(2);
        Check(hero.Mana == 0 && enemy.Mana == 1, "The visible opponent must use its own ring.");
        enemy.Equipment[2] = -1;
        hero.Mana = hero.MaximumMana;
        Step(3);
        int deadline = (int)trial.Now + 1003;
        Check(hero.ManaRecoveryDeadline == deadline, "The leader's full ring refreshes on target expiry.");
        hero.Mana--;
        Step(4);
        Step(1003);
        Check(hero.Mana == 9 && hero.ManaRecoveryDeadline == deadline, "Spending after a full tick cannot bypass the deadline.");
        Step(1004);
        Check(hero.Mana == 10 && hero.ManaRecoveryDeadline == deadline + 1001, "Strict deadline or slot six lost.");
        hero.ControlRole = 0;
        other.ControlRole = 1;
        other.Equipment[0] = ItemIds.ManaRing;
        scene.TargetIndices[leader + 1] = -1;
        Step(1005);
        Check(other.Mana == 1 && host.Execution.RenderedSerial == 0, "A new leader needs its own timer without drawing.");
        other.Equipment[0] = -1;
        Step(2006);
        Check(other.Mana == 1 && other.ManaRecoveryDeadline == (int)trial.Now + 2005, "An unequipped ring reset an expired timer.");

        hero.Health = 80;
        hero.DisplayedHealth = 101;
        hero.RecoverableHealth = 2;
        hero.HealthRecoveryDeadline = 50;
        hero.HealthRecoveryInterval = 30;
        CombatActorMaintenance.RegenerateAndUpdateDisplay(hero, 50);
        Check(hero.Health == 80 && hero.DisplayedHealth == 91 && hero.RecoverableHealth == 2, "Early recovery or missed display step.");
        CombatActorMaintenance.RegenerateAndUpdateDisplay(hero, 51);
        Check(hero.Health == 81 && hero.DisplayedHealth == 90 && hero.RecoverableHealth == 1 && hero.HealthRecoveryDeadline == 81,
            "Recover one before choosing the one-point display step at a gap of ten.");
        CombatActorMaintenance.RegenerateAndUpdateDisplay(hero, 51);
        Check(hero.Health == 81 && hero.DisplayedHealth == 89 && hero.RecoverableHealth == 1, "Same-time display repeated healing.");
    }

    /// <summary>End selection immunity on the exact step of a hit. The target bar redirects ring recovery.</summary>
    private static ushort[] SwitchAndHit(string root, bool defer)
    {
        using var trial = new CombatBurstComparison.Trial(root, 123);
        var host = new CombatExecutionHost(root, trial.Entry, trial.Party, trial.Random, trial.Bindings,
            trial.Input, () => -10000, trial, () => trial.Now, trial.Now);
        var execution = host.Execution;
        var scene = execution.Runtime;
        int first = scene.Scene.PartyStartIndex;
        int selected = CombatPartyControl.Cycle(scene.Actors, first, first);
        var hero = scene.Actors[selected].State;
        Check(selected != first && hero.FlashTicks > 0, "Switch to the second hero before the projectile arrives.");
        hero.FlashTicks = hero.Invulnerable = 1;
        hero.Health = hero.MaximumHealth = 10000;
        hero.HitPriority = 0;
        hero.ActionFlags = 0;
        var enemy = scene.Actors[0];
        scene.TargetIndices[selected] = 0;
        hero.TargetBarDeadline = (int)trial.Now + 1;
        foreach (var actor in new[] { hero, enemy.State })
        {
            actor.Equipment[2] = ItemIds.ManaRing;
            actor.Mana = actor.ManaRecoveryDeadline = 0;
            actor.MaximumMana = 100;
        }
        var shot = execution.Particles.SpawnProjectile(enemy, CombatParticleMagic.Load(root, 120),
            300, 200, hero.Depth, 1, trial.Now, execution.PlaySound, _ => { });
        shot.NextFrameTime = (int)trial.Now + 1;
        hero.HurtLeft = (short)shot.SpriteX;
        hero.HurtTop = (short)shot.SpriteY;
        hero.HurtRight = (short)(shot.SpriteX + shot.CurrentSprite.Width);
        hero.HurtBottom = (short)(shot.SpriteY + shot.CurrentSprite.Height);
        Check(!CombatParticleCollision.CanHit(shot, scene.Actors[selected]), "Flash still protects the selected hero.");

        // Isolate the visual step from actor AI, which could start another action before the test hit.
        ICombatSerialHost serial = host;
        serial.AdvanceVisualState(trial.Now, !defer);
        serial.ProcessFrameInput(trial.Now, host.Ui.Schedule);
        Check(hero.Health < 10000 && hero.Invulnerable == 15, "Selection flash must expire before impact.");
        Check(hero.Mana == 0 && enemy.State.Mana == 1, "The visible target receives the ring tick.");
        Check(execution.RenderedSerial == 0 && execution.FrameSerial == 1, "The entire step must work without pixels.");

        if (!defer) serial.PresentCachedFrame();
        int health = hero.Health, sounds = trial.Audio.Count;
        var rng = trial.Random.CaptureRuntime();
        hero.ControlRole = 0;
        scene.Actors[first].State.ControlRole = 1;
        hero.SpriteX += 80;
        hero.Equipment[2] = -1;
        enemy.State.Health = 0;
        host.Ui.ShowRankNotice(1);
        serial.PresentCachedFrame();
        Check(hero.Health == health && enemy.State.Mana == 1 && trial.Audio.Count == sounds
            && trial.Random.CaptureRuntime() == rng, "Drawing cannot repeat a hit, recovery, sound or random roll.");
        return execution.CachedFrame.ToArray();
    }

    private static Snapshot Replay(string root, int cachedCopies)
    {
        var items = ItemCatalog.Parse(File.ReadAllBytes(Path.Combine(root, "ATITEM.DAT")));
        var state = InitialGameState.Create(items, LegacyTextTables.ParseMessages(File.ReadAllBytes(Path.Combine(root, "TEXTmsg.dat"))));
        var encounter = new LegacyRandom(1);
        var held = new HashSet<byte>();
        uint now = 1000;
        int clockReads = 0;
        using var entry = new CombatEntryPreparation(root, new(FixedEncounterKind.Scripted, 2), encounter, () => 123, now, _ => new Voice(), _ =>
        {
        });
        var selection = new CombatPartySelection(state, 1);
        selection.ApplyInput((_, key) => key is CombatSelectionInput.Toggle or CombatSelectionInput.Finish, _ =>
        {
        });
        selection.Commit(state);
        entry.BindSelectedParty(selection, 0, now);
        var prepared = encounter.CaptureRuntime();
        var previousAttempt = entry.CreateBattleRandom(456);
        previousAttempt.Next();
        var random = entry.CreateBattleRandom(456);
        Check(random.State == 456 && random.Calls == 0 && previousAttempt.Calls == 1,
            "A fixed-seed replay must have its own generator, independent of earlier attempts.");
        var transport = new Transport();
        var input = new CombatScanInput(held.Contains);
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(root, "BATTLE.CFG")));
        var host = new CombatExecutionHost(root, entry, state, random, bindings, input, () => -10000, transport, () =>
        {
            clockReads++;
            return now;
        }, now);
        Check(host.Ui.NoticePhase == 1 && host.Ui.NoticeX == 410 && host.Execution.Controller.ControlRank == 3, "Battle entry creates original rank3 notice before the first outer iteration.");
        var first = host.OuterOpportunity();
        Check(first.LogicalFrameProduced && !first.Terminal, "Actual scene starts a live battle.");
        CopyExtra();
        int originalXp = state.GetPartyInt(0, 192);
        held.Add(3);
        held.Add(9);
        //Same timestamp is a distinct actual simulation opportunity; no arbitrary deduplication.
        var second = host.OuterOpportunity();
        Check(!second.LogicalFrameProduced && state.GetPartyInt(0, 192) == originalXp + 10, "Untimed held shortcut runs after actors even when no logical draw is due.");
        CopyExtra();
        held.Clear();
        now = 1025;
        held.Add(0x13);
        held.Add(0x11);
        host.OuterOpportunity();
        Check(host.Ui.Schedule.Period == 45 && host.Execution.VisualDetail == 1, "Actual global UI changes shared render schedule and next-frame detail.");
        CopyExtra();
        held.Clear();
        now = 1070;
        held.Add(0x19);
        var paused = host.OuterOpportunity();
        Check(paused.FrozenRenderRequired && host.Coordinator.NativePause, "Pause begins after the current actor pass.");
        Check(host.PresentationWaitBudget(now) == int.MaxValue, "A frozen battle used a stale actor deadline.");
        Check(host.IdleWaitBudget(now) == 0, "Paused control polling cannot use a simulation wait.");
        int pumpCount = transport.Pumps, inputSamples = transport.Samples, reads = clockReads;
        held.Clear();
        host.FrozenRenderOpportunity();
        CopyExtra();
        held.Add(0x19);
        var resumed = host.FrozenRenderOpportunity();
        held.Clear();
        Check(!resumed.FrozenRenderRequired && resumed.SampledMilliseconds == 1070 && clockReads == reads && transport.Pumps == pumpCount
&& transport.Samples == inputSamples, "Frozen render retains sampled time and performs no outer pump/input sampling/clock read.");
        //Frozen visual stages may mutate visual counters; they must not run the raw held XP shortcut.
        Check(state.GetPartyInt(0, 192) == originalXp + 10, "Frozen visual loop cannot advance the outer held shortcut.");
        int party = entry.Runtime.Scene.PartyStartIndex;
        host.Execution.ApplyFrameEffect(party, 106, 10, 1070);
        now = 1071;
        held.Add(3);
        held.Add(9);
        var magic = host.OuterOpportunity();
        Check(host.PresentationWaitBudget(now) == int.MaxValue, "Suppressed actors shortened a magic frame.");
        Check(host.IdleWaitBudget(1112) == 2, "Magic cannot delay the next particle update.");
        Check(magic.Actors is null && state.GetPartyInt(0, 192) == originalXp + 20 && transport.Samples == inputSamples + 1, "Active magic suppresses actors but retains sampled input and outer debug shortcut.");
        held.Clear();
        now = 1115;
        host.OuterOpportunity();
        CopyExtra();
        int[] particleState = host.Execution.Particles.Particles.SelectMany(p => new[] { p.X, p.Y, p.Depth, p.SpriteX, p.SpriteY, p.FrameIndex, p.Facing, p.NextFrameTime, p.FrameInterval, p.HitDelay, p.VelocityX, p.VelocityY, p.AccelerationY, p.DepthTolerance, p.ExpiryRule, p.Kind, p.CompletedCycles }).ToArray();
        byte[] snapshot = entry.Runtime.Actors.SelectMany(a => a.State.ToArray()).Concat(PartyCodec.Encode(state.Party)).Concat(state.Globals.SelectMany(v => BitConverter.GetBytes(v))).Concat(particleState.SelectMany(v => BitConverter.GetBytes(v))).Concat(CombatStatusCodec.Encode(host.Execution.Magic.GlobalStatus)).ToArray();
        var retained = new CombatExecutionHost(root, entry, state, random, bindings, input, () => -10000, new Transport(), () => now, now, 205, 3);
        Check(retained.Ui.Schedule.Period == 205 && retained.Execution.VisualDetail == 3, "A later battle receives retained E/R speed and Q/W detail rather than reinitializing application defaults.");
        CheckWaitBudget(retained, random);
        CheckStatusDeadlines(retained, ref now);
        Check(encounter.CaptureRuntime() == prepared, "The battle changed the encounter generator.");
        return new(snapshot, transport.Pixels, random.State, random.Calls, transport.Presents);
        void CopyExtra()
        {
            for (int i = 0; i < cachedCopies; i++)
            {
                Check(host.PresentCached(), "A completed frame must be available.");
            }
        }
    }

    /// <summary>Exercise the live clock with new, refreshed, cleared and simultaneous effects.</summary>
    private static void CheckStatusDeadlines(CombatExecutionHost host, ref uint now)
    {
        var execution = host.Execution;
        var scene = execution.Runtime;
        int party = scene.Scene.PartyStartIndex;
        var actor = scene.Actors[party].State;
        var global = execution.Magic.GlobalStatus;
        foreach (var image in scene.Actors) Array.Clear(image.State.StatusBank);
        execution.AdvanceStatuses(now);
        Check(scene.NextStatusExpiry == int.MaxValue, "Empty banks requested an expiry scan.");

        execution.ApplyFrameEffect(party, 107, 0, now);
        int start = (int)now;
        Check(scene.NextStatusExpiry == start + (actor.Rank + 5) * 4000, "A new spell did not wake the expiry pass.");
        var wake = new SceneScheduler(1);
        uint NextExpiry()
        {
            long due = SceneScheduler.ResolveMilliseconds(start * 1000L, (uint)scene.NextStatusExpiry);
            wake.Schedule(wake.Owner(0), due, StepPhase.Status, ScheduledAction.Expire);
            Check(!wake.TryTake(due - 1, out _) && wake.NextDueUs == due, "Status expiry fired early.");
            if (!wake.TryTake(due, out var step)) throw new InvalidOperationException("Lost status expiry.");
            return (uint)(step.DueUs / 1000);
        }
        scene.InsertStatus(actor.StatusBank, 7, 0, 0, start + 2, 0, start);
        scene.InsertStatus(actor.StatusBank, 7, 0, 0, start + 5, 0, start);
        scene.InsertStatus(global, 16, 1, 0, start + 3, 0, start);
        now = NextExpiry();
        Check(now == start + 2, "The cached wake for the previous spell moved.");
        host.OuterOpportunity();
        Check(actor.CriticalBonus != 0 && scene.NextStatusExpiry == start + 3, "A refreshed spell expired at its old deadline.");

        Array.Clear(global);
        now = NextExpiry();
        host.OuterOpportunity();
        Check(actor.CriticalBonus != 0 && scene.NextStatusExpiry == start + 5, "Clearing a global spell lost the personal deadline.");
        scene.InsertStatus(global, 16, 1, 0, start + 5, 0, start);
        now = NextExpiry();
        host.OuterOpportunity();
        Check(actor.CriticalBonus == 0 && global[0].Deadline == 0 && scene.NextStatusExpiry == int.MaxValue,
            "Personal and global spells must both expire on the deadline.");

        actor.DefenseBonus = 5;
        scene.InsertStatus(actor.StatusBank, 8, 0, 0, (int)now, 0, (int)now);
        host.OuterOpportunity();
        Check(actor.DefenseBonus == 0, "An effect inserted between samples at the same millisecond survived.");
    }

    /// <summary>Check the wait bound on a spent encounter after taking the replay snapshot.</summary>
    private static void CheckWaitBudget(CombatExecutionHost host, LegacyRandom random)
    {
        var actors = host.Execution.Runtime.Actors;
        foreach (var image in actors) image.State.Active = 0;
        var actor = actors[0].State;
        actor.Active = 1;
        actor.SpawnCondition = actor.JumpStage = 0;
        actor.AnimationDeadline = 1010;
        Check(host.PresentationWaitBudget(1000) == 9 && host.PresentationWaitBudget(1010) == 0,
            "A display wait could overrun the next actor update.");
        actor.JumpStage = 1;
        actor.MovementDeadline = 1007;
        actor.JumpAnimationDeadline = 1004;
        Check(host.PresentationWaitBudget(1000) == 3, "Jump animation deadline ignored.");
        actor.MovementDeadline = 1002;
        Check(host.PresentationWaitBudget(1000) == 1, "Jump movement deadline ignored.");

        host.Ui.Schedule.CompleteLogicalRender(1000);
        foreach (var image in actors)
        {
            image.State.SpawnCondition = 0;
            Array.Clear(image.State.StatusBank);
        }
        actor.ActionFlags = (int)CombatActionFlags.Busy;
        actor.DisplayedHealth = actor.Health;
        actor.RecoverableHealth = actor.HitLatch = 0;
        Check(host.IdleWaitBudget(1000) == 0, "A jump needs actor updates.");
        actor.JumpStage = 0;
        Check(host.IdleWaitBudget(1000) == 9, "A busy actor can wait until just before its update.");
        actor.StatusBank[0].Deadline = 1005;
        Check(host.IdleWaitBudget(1000) == 4, "An earlier status expiry must shorten idle time.");
        actor.StatusBank[0].Deadline = 0;
        actor.DisplayedHealth++;
        Check(host.IdleWaitBudget(1000) == 0, "HP loss animation requires immediate passes.");
        actor.DisplayedHealth--;
        actor.ControlledBy = 0;
        actor.ActionFlags = (int)CombatActionFlags.Moving;
        Check(host.IdleWaitBudget(1000) == 0, "AI attack decisions need the original opportunities.");
        CheckSettledWait(host, random);
        actor.ActionFlags = (int)CombatActionFlags.Busy;
        actor.SpawnCondition = 1;
        Check(host.IdleWaitBudget(1000) == 0, "Wave counters must run on every opportunity.");
    }

    /// <summary>A decision made later in a pass must remain visible to earlier actors on the next pass.</summary>
    private static void CheckSettledWait(CombatExecutionHost host, LegacyRandom random)
    {
        var runtime = host.Execution.Runtime;
        var image = runtime.Actors[0];
        var actor = image.State;
        host.Execution.AdvanceStatuses(1000);
        actor.FrameIndex = checked((short)image.Animation!.BoundFrameIndex);
        actor.AnimationDeadline = 1050;
        actor.MovementDeadline = 1020;
        actor.AttackDecisionDeadline = 1014;
        actor.SpecialActionDeadline = 0;
        actor.FacingDecisionTime = 1000;
        actor.HitLatch = 1;
        actor.AttackLeft = actor.AttackRight;
        Check(Pair(1000) == 13 && host.SettledWaitBudget(1000) == 0, "Wait once, before the next attack decision.");
        Check(Pair(1001, () => random.Next()) == 0, "A rolling attack may run again during this tick.");
        Check(host.SettledWaitBudget(1001) == 0, "A roll blocks a retry in this tick.");
        Check(Pair(1002, () => actor.TrackingX++) == 0, "An actor moved after its pursuer chose a move.");
        Check(host.SettledWaitBudget(1002) == 11 && host.SettledWaitBudget(1002) == 0,
            "One matching response pass can wait once before the original decision deadline.");
        Check(Pair(1003, () => runtime.TargetIndices[0]++) == 0, "The target changed between passes.");
        random.Next();
        Check(host.SettledWaitBudget(1003) == 0, "A roll during the response pass prevents waiting.");
        runtime.TargetIndices[0]--;
        actor.TrackingX--;
        actor.AttackLeft++;
        Check(Pair(1004) == 0, "An armed attack prevents waiting.");
        actor.AttackLeft--;
        actor.MovementDeadline = 1007;
        Check(Pair(1005) == 1, "A step comes before the next attack.");
        actor.JumpStage = 1;
        actor.MovementDeadline = 1020;
        Check(Pair(1006) == 0, "Jump forecasts require each opportunity.");
        actor.JumpStage = 0;
        actor.DisplayedHealth++;
        Check(Pair(1007) == 0, "The visible health bar is still catching up.");
        actor.DisplayedHealth--;
        actor.SpawnCondition = 1;
        Check(Pair(1008) == 0, "Pending waves must keep advancing.");
        actor.SpawnCondition = actor.HitLatch = 0;
        actor.ControlledBy = 1;
        actor.ActionFlags = actor.Motion = 0;
        actor.MovementDeadline = 1011;
        Check(Pair(1009) == 1, "Manual idle updates the movement deadline even without a direction.");
        actor.ControlledBy = 0;
        actor.ActionFlags = (int)CombatActionFlags.Moving;
        actor.MovementDeadline = 1020;
        Check(Pair(1010, () => actor.TrackingX++) == 0, "The first change allows one further comparison.");
        actor.TrackingX++;
        Check(host.SettledWaitBudget(1010) == 0 && host.SettledWaitBudget(1010) == 0,
            "Repeated movement blocks all remaining waits in this tick.");
        Check(Pair(1011) == 2, "A later tick takes a fresh pair of samples.");

        int Pair(uint time, Action? between = null)
        {
            Check(host.SettledWaitBudget(time) == 0, "The first observation cannot prove stability.");
            between?.Invoke();
            return host.SettledWaitBudget(time);
        }
    }

    private sealed record Snapshot(byte[] State, ushort[] Pixels, uint RandomState, ulong RandomCalls, int Presents);
    private sealed class Transport : ICombatPresentationHost
    {
        public int Pumps, Samples, Presents;
        public ushort[] Pixels = new ushort[640 * 480];
        public void PumpEventsAndMusic() => Pumps++;
        public void BeginInputSample(uint milliseconds) => Samples++;
        public void CompleteFrameInput()
        {
        }

        public void Present(ReadOnlySpan<ushort> completedPixels)
        {
            completedPixels.CopyTo(Pixels);
            Presents++;
        }
    }

    private sealed class Voice : IBufferedSoundEffect
    {
        public void SetCurrentVolume(int value)
        {
        }

        public void Play()
        {
        }

        public void StopAll()
        {
        }

        public void Dispose()
        {
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value)
        {
            throw new Exception(message);
        }
    }
}
