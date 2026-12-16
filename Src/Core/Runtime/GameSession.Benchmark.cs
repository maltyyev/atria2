#if ATRIA_FRAME_STATS
using System.Diagnostics;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.State;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private const int BenchmarkSeconds = 75;
    private readonly Stopwatch benchmarkClock = new();
    private bool benchmarkRequested, benchmarkCancelled;
    private bool oneStepPerFrame;
    private string? benchmarkScene;
    private int benchmarkSecond;
    private long rolandFirstAttackMs, rolandMovingMs, rolandSampleMs;
    private bool rolandWasMoving;

    /// <summary>Run an isolated combat fixture without touching the campaign, profiles or reward pipeline.</summary>
    private void RunCombatBenchmark(IMobileUiChannel channel)
    {
        var previousNotice = mobileUiNotice;
        benchmarkClock.Reset();
        benchmarkCancelled = false;
        battleActive = true;
        controls.Clear();
        controls.InBattle = true;
        int rounds = 0;
        try
        {
            StopAudio();
            exclusiveSound.Stop();
            Console.WriteLine($"Benchmark start scenario=EBAT916 seed=123 seconds={BenchmarkSeconds}.");
            do
            {
                benchmarkScene = "benchmark.loading";
                benchmarkSecond = -1;
                mobileUiNotice = "Бенчмарк…";
                PublishMobileUiSnapshot(channel);
                RunBenchmarkRound(++rounds);
            }
            while (benchmarkClock.ElapsedMilliseconds < BenchmarkSeconds * 1000);
            Console.WriteLine($"Benchmark complete activeMs={benchmarkClock.ElapsedMilliseconds} rounds={rounds}.");
        }
        catch (OperationCanceledException) when (!window.Closed && (benchmarkCancelled || !host.Focused || controls.FocusPauseRequested))
        {
            Console.WriteLine($"Benchmark cancelled activeMs={benchmarkClock.ElapsedMilliseconds}.");
        }
        finally
        {
            benchmarkClock.Stop();
            benchmarkScene = null;
            mobileUiNotice = previousNotice;
            battleActive = false;
            battleArtwork = null;
            controls.InBattle = false;
            // Consume a mid-frame focus loss here so the menu does not open the campaign pause screen.
            if (!window.Closed && !window.Focused) controls.Poll(window);
            controls.FocusPauseRequested = false;
            controls.Clear();
            exclusiveSound.Stop();
            StopAudio();
            gate.RebaseSchedule();
            if (!window.Closed) PublishMobileUiSnapshot(channel);
        }
    }

    /// <summary>Give both sides enough health for sustained action. Reload if a side still wins early.</summary>
    private void RunBenchmarkRound(int round)
    {
        var party = InitialGameState.Create(items, messages);
        for (int i = 0; i < party.Heroes.Length; i++)
        {
            var hero = party.Heroes[i];
            hero.MemberStatus = hero.SelectedForBattle = i < 6 ? 1 : 0;
            hero.CombatForm = hero.MagicRank = 5;
            hero.Level = 10;
            hero.Mana = hero.MaximumMana = 1000;
            hero.Health = hero.MaximumHealth = 20000;
        }
        var selection = new CombatPartySelection(party, 1);
        selection.ApplyInput(static (_, action) => action == CombatSelectionInput.Finish, static _ => { });
        selection.Commit(party);
        var encounter = new LegacyRandom(123);
        using var entry = new CombatEntryPreparation(root, new(FixedEncounterKind.Forced, 916), encounter,
            static () => 123, gate.Clock.Milliseconds, audio.LoadEffect,
            bytes => exclusiveSound.PlayWave(bytes, CurrentEffectsVolume));
        entry.BindSelectedParty(selection, 6, gate.Clock.Milliseconds);
        int allies = 0, enemies = 0;
        foreach (var image in entry.Runtime.Actors)
        {
            var actor = image.State;
            if (image.Binding is null || actor.Active == 0 || actor.SpawnCondition != 0) continue;
            actor.Health = actor.MaximumHealth = actor.DisplayedHealth = actor.HealthBarMaximum = 20000;
            if (actor.Team >= 100) allies++;
            else enemies++;
        }
        entry.Runtime.CaptureEncounterStrength();
        battleArtwork = entry.Assets.Artwork;
        using var transport = new NativeCombatPresentationHost(window, host, 1,
            () => music.Update(entry.MusicTrack), CheckLifetime);
        // Build 28 started combat at this state after ten setup rolls for EBAT916.
        var battle = entry.CreateBattleRandom(1_839_214_261);
        var combat = new CombatExecutionHost(root, entry, party, battle, defaultBindings,
            new CombatScanInput(static _ => false), () => CurrentEffectsVolume, transport,
            () => gate.Clock.Milliseconds, gate.Clock.Milliseconds);
        combat.Execution.Controller.SetAutomation(true);
        rolandFirstAttackMs = -1;
        rolandMovingMs = 0;
        rolandWasMoving = false;
        Console.WriteLine($"Benchmark round={round} allies={allies} enemies={enemies}.");
        var limiter = presenter as IFrameWaitLimiter;
        if (limiter is not null)
            limiter.WaitBudgetMilliseconds = () => combat.PresentationWaitBudget(gate.Clock.Milliseconds);
        try
        {
            RunLegacyCombatDiagnostic(combat, transport);
        }
        catch (InvalidOperationException error) when (!host.Focused || window.Closed)
        {
            // iOS can deactivate the surface between the input poll and the frame submission.
            benchmarkCancelled = true;
            Console.WriteLine($"Benchmark surface lost during combat. {error.Message}");
            throw new OperationCanceledException("Benchmark surface lost.", error);
        }
        finally
        {
            if (limiter is not null) limiter.WaitBudgetMilliseconds = null;
            benchmarkClock.Stop();
        }
        combat.Execution.Timings.Report();
        Console.WriteLine($"Benchmark roundEnd frames={combat.Coordinator.FrameSerial} randomCalls={battle.Calls} setupCalls={encounter.Calls} rolandFirstAttackMs={rolandFirstAttackMs} rolandMovingMs={rolandMovingMs}.");
        if (combat.Coordinator.FrameSerial < 2)
            throw new InvalidDataException("Benchmark encounter ended before combat started.");
    }

    /// <summary>Count active time after the first presented frame, excluding setup and reloads.</summary>
    private bool BenchmarkFrame(CombatExecutionHost combat, ulong passes)
    {
        if (!benchmarkClock.IsRunning)
        {
            benchmarkScene = "benchmark";
            benchmarkClock.Start();
        }
        long now = benchmarkClock.ElapsedMilliseconds;
        var runtime = combat.Execution.Runtime;
        var roland = runtime.ActorSlots[runtime.Scene.PartyStartIndex].State;
        if (rolandWasMoving) rolandMovingMs += now - rolandSampleMs;
        rolandSampleMs = now;
        rolandWasMoving = roland.Active != 0 && roland.JumpStage == 0
            && roland.Motion is (int)CombatMotionKind.Walk or (int)CombatMotionKind.Run;
        if (rolandFirstAttackMs < 0 && roland.Motion == (int)CombatMotionKind.Attack)
            rolandFirstAttackMs = now;
        int elapsed = (int)(now / 1000);
        if (elapsed == benchmarkSecond) return false;
        benchmarkSecond = elapsed;
        if (elapsed % 15 == 0 || elapsed >= BenchmarkSeconds)
        {
            int alive = 0, health = 0;
            foreach (var image in combat.Execution.Runtime.Actors)
            {
                var actor = image.State;
                if (image.Binding is null || actor.Active == 0 || actor.SpawnCondition != 0 || actor.Health <= 0) continue;
                alive++;
                health += actor.Health;
            }
            Console.WriteLine($"Benchmark elapsed={elapsed} alive={alive} hp={health} frames={combat.Coordinator.FrameSerial} opportunities={passes}.");
        }
        if (elapsed >= BenchmarkSeconds) return true;
        mobileUiNotice = $"Бенчмарк  {elapsed / 60}:{elapsed % 60:00} / {BenchmarkSeconds / 60}:{BenchmarkSeconds % 60:00}";
        return false;
    }
}
#endif
