using System.Text;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Game;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Persistence;
using Atria.Core.Persistence.Controls;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Presentation.Persistence;
using Atria.Core.Presentation.Progression;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private bool battleActive;
    private CombatArtwork? battleArtwork;
    private OverlaySurface? battleUi;
    private bool awardingBattleExperience;
    //Development --session-probe only: recover the complete caller path with the ORIGINAL untimed
    //opportunity loop. This is not a selected production modernization cadence or pacing acceptance.
    private void RunPendingBattle()
    {
        if (state.EndingResetFlag == 0)
        {
            return;
        }

        if (battleActive)
        {
            throw new InvalidOperationException("A battle cannot reenter its owning game session.");
        }

        int region = map?.AreaIndex ?? throw new InvalidOperationException("Battle attributes require the loaded world region.");
        nextBattleSeed ??= ReadBattleSeed();
        if (activeScriptHost is null)
        {
            WriteAutosave(AutosaveReason.BeforeBattle);
        }

        uint encounterSeed = nextBattleSeed.Value;
        nextBattleSeed = null;
        battleActive = true;
        try
        {
            RunBattleTransition();
            StopAudio();
            exclusiveSound.Stop();
            state.Globals[61] = 0;
            host.FrameBuffer.Clear();
            host.Present();
            presents++;
            uint entered = gate.Clock.Milliseconds;
            using var entry = PrepareEncounter(encounterSeed, entered);
            awardMusicTrack = entry.MusicTrack;
            var backdrop = new CombatSelectionBackdrop(entry.Runtime, entry.Assets, retainedBattleVisualDetail);
            battleArtwork = entry.Assets.Artwork;
            CombatSelectionAssets? selectionAssets = CombatSelectionAssets.Load(root);
            CombatSelectionRaster? selectionRaster = new(selectionAssets);
            gate.RebaseSchedule();
            var selection = new CombatSelectionModal(state, host, selectionRaster, bindings, (_, target) => backdrop.Pixels.Span.CopyTo(target), () => music.Update(awardMusicTrack), name => exclusiveSound.PlayMember(Encoding.ASCII.GetBytes(name), CurrentEffectsVolume), exclusiveSound.Stop, chosen => entry.BindSelectedParty(chosen, region, gate.LastFrameMilliseconds), () =>
            {
                if (controls.CombatInput.Press(0, CombatAction.Pause) || controls.CombatInput.Press(1, CombatAction.Pause))
                {
                    ShowPause(true);
                }

                if (controls.CombatInput.Press(0, CombatAction.Reference) || controls.CombatInput.Press(1, CombatAction.Reference))
                {
                    ShowMoveReference(0);
                }
            });
            selection.Run(settings.PlayerCount);
            using var transport = new NativeCombatPresentationHost(window, host, settings.PlayerCount, () => music.Update(awardMusicTrack), AwaitCombatFocus);
            var combat = new CombatExecutionHost(
                root,
                entry,
                state,
                entry.CreateBattleRandom(),
                bindings,
                transport.Input,
                () => CurrentEffectsVolume,
                transport,
                () => gate.Clock.Milliseconds,
                gate.Clock.Milliseconds,
                retainedBattleRenderPeriod,
                retainedBattleVisualDetail
            );
            controls.Clear();
            controls.InBattle = true;
            transport.Input.Modern = controls.CombatInput;
            currentCombat = combat;
            combatControls = new(
                controls,
                entry.Runtime,
                combat.Execution.Controller,
                etc,
                smallFont,
                entry.Assets.MagicIcons,
                () => preferencesStore!.Write(new(controls.Profile, settings, configuredSettingsBindings!, GameText.Current.Language))
            );
            host.Overlay = combatControls.Draw;
            CombatFrameResult result;
            var limiter = presenter as IFrameWaitLimiter;
#if ATRIA_FRAME_STATS
            var output = presenter as ICombatFrameTransfer;
            var responses = output == null ? null : new CombatResponseProbe();
            if (output != null && responses != null)
            {
                controls.CombatRead = responses.Read;
                combat.Execution.Controller.Responses = responses;
                output.ResponseTrace = responses;
            }
#endif
            if (limiter is not null)
                limiter.WaitBudgetMilliseconds = () => combat.PresentationWaitBudget(gate.Clock.Milliseconds);
            try
            {
                result = RunLegacyCombatDiagnostic(combat, transport);
            }
            finally
            {
#if ATRIA_FRAME_STATS
                if (output != null) output.ResponseTrace = null;
                controls.CombatRead = null;
                combat.Execution.Controller.Responses = null;
#endif
                if (limiter is not null) limiter.WaitBudgetMilliseconds = null;
            }
#if ATRIA_FRAME_STATS
            combat.Execution.Timings.Report();
            responses?.Report(Console.Out);
#endif
            host.Overlay = null;
            controls.InBattle = false;
            controls.Clear();
            combatControls = null;
            currentCombat = null;
            transport.Dispose(); //End deferred combat UI taps before XP takes ownership of the shared input bank.
            retainedBattleRenderPeriod = combat.Ui.Schedule.Period;
            retainedBattleVisualDetail = combat.Execution.VisualDetail;
            var outcome = new CombatOutcomeInput(
                result.ReturnCode,
                state.Globals[61] == 1,
                entry.Runtime.AccumulatedAward,
                state.BattleVariant,
                region
            );
            var reward = CombatOutcomeRewards.Complete(state, entry.Runtime.Actors, entry.Runtime.Scene.PartyStartIndex, outcome, effect =>
            {
                switch (effect.Kind)
                {
                    case CombatOutcomeEffectKind.AwardExperience:
                        AwardBattleExperience(combat.Execution, effect.Value);
                        break;
                    case CombatOutcomeEffectKind.ReleaseBattleMenu:
                        selectionRaster = null;
                        selectionAssets = null;
                        break;
                    case CombatOutcomeEffectKind.ReleaseCombatResources:
                        entry.Dispose();
                        break;
                    case CombatOutcomeEffectKind.ResetDisplayAndClear:
                        battleArtwork = null;
                        host.FrameBuffer.Clear();
                        host.Present();
                        presents++;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(effect));
                }
            });
            if (reward is { } awarded)
                Console.WriteLine($"Combat reward: base={outcome.BaseAward}, variant={outcome.Variant}, region={outcome.RegionIndex}, total={awarded.FullValue}, signedXP={awarded.SignedAward}, gold={awarded.MoneyDelta}.");
            //Retain the modern window/devices and immutable scene assets through the native owner change.
            exclusiveSound.Stop();
            StopAudio();
            music.Update(musicId);
            CompleteBattleReturn(result.ReturnCode);
        }
        finally
        {
            battleArtwork = null;
            battleUi = null;
            host.Overlay = null;
            controls.InBattle = false;
            controls.Clear();
            combatControls = null;
            currentCombat = null;
            exclusiveSound.Stop();
            battleActive = false;
            gate.RebaseSchedule();
        }

        if (activeScriptHost is null && state.Mode != GameMode.Defeat)
        {
            WriteAutosave(AutosaveReason.AfterBattle);
        }
    }

    private void RunBattleTransition()
    {
        ushort[] source = new ushort[640 * 480];
        DrawExperienceBackdrop(state, source);
        var font = BitmapFont.DecodeEng(File.ReadAllBytes(Path.Combine(root, "eng.fnt")), false);
        //458538 is retained zero-fill BSS; no nonempty writer has been recovered. Do not invent a label.
        var raster = new CombatTransitionRaster(source, font, []);
        var transition = new CombatTransitionRuntime();
        while (!transition.Completed)
        {
            host.Pump();
            CheckLifetime();
            AwaitCombatFocus();
            raster.Draw(transition.Frame, host.FrameBuffer);
            host.Present();
            presents++;
            transition.AfterPresented();
        }
    }

    private CombatFrameResult RunLegacyCombatDiagnostic(CombatExecutionHost combat, NativeCombatPresentationHost transport)
    {
        ulong outer = 0, frozen = 0;
        var waiter = window as IInputWait;
#if ATRIA_FRAME_STATS
        bool frameLocked = FastCombatEnabled && waiter is not null;
        combat.Ui.Schedule.Diagnostic80Hz = frameLocked;
        var steps = frameLocked ? new SceneScheduler(1) : null;
        // A 60 Hz screen can take the latest completed image without blocking the 80 Hz simulation.
        if (frameLocked && presenter is IFrameWaitLimiter limiter)
        {
            limiter.WaitBudgetMilliseconds = () => blockingControls || combat.Coordinator.NativePause ? 17 : 0;
            if (presenter is ICombatFrameTransfer transfer)
                transfer.BeginCombatTransfer(combatProbe == CombatProbe.OnDemand);
        }
        Console.WriteLine($"CombatCadence frameLocked={frameLocked} periodUs={(frameLocked ? 12500 : combat.Ui.Schedule.Period * 1000)}.");
#endif
        bool afterRender = false;
        while (!combat.Coordinator.Completed)
        {
            CheckLifetime();
            if (combat.Coordinator.NativePause)
            {
                afterRender = false;
                var current = transport.RefreshFrozenInput();
                PollSessionInput();
                CheckLifetime();
                if (!current.Ready)
                {
                    Thread.Sleep(10);
                    continue;
                }

                combat.FrozenRenderOpportunity();
                frozen++;
            }
            else
            {
#if ATRIA_FRAME_STATS
                // An early input signal leaves its edge queued. Only the due frame may run an actor pass.
                if (steps is not null && window.Focused && !controls.FocusPauseRequested)
                {
                    long nowUs = clock.GameMicroseconds;
                    if (!combat.Ui.Schedule.TryBeginStep(steps, nowUs))
                    {
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
                        int delay = steps.Wait(waiter!, nowUs);
                        combat.Execution.Timings.IdleWait(start, delay);
                        continue;
                    }
                }
                else if (steps is { Count: > 0 }) steps.Invalidate(0);
#endif
                var pass = combat.OuterOpportunity();
                outer++;
#if ATRIA_FRAME_STATS
                if (pass.LogicalFrameProduced && benchmarkScene is not null && BenchmarkFrame(combat, outer))
                    break;
#endif
                // Pump once after the display wait before deciding whether the simulation can rest.
                if (waiter is not null && !pass.LogicalFrameProduced)
                {
                    uint sampled = pass.SampledMilliseconds;
                    int budget = afterRender ? combat.IdleWaitBudget(sampled) : combat.SettledWaitBudget(sampled);
                    if (budget > 0) budget -= unchecked((int)(gate.Clock.Milliseconds - sampled));
                    if (budget > 0)
                    {
#if ATRIA_FRAME_STATS
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                        waiter.WaitForInput(budget);
#if ATRIA_FRAME_STATS
                        combat.Execution.Timings.IdleWait(start, budget);
#endif
                    }
                }
                afterRender = pass.LogicalFrameProduced;
            }
        }

#if ATRIA_FRAME_STATS
        if (steps is not null) combat.Ui.Schedule.ReportClock(steps.MaxLatenessUs);
        if (!combat.Coordinator.Completed) return default; // Timed benchmark ended mid-round.
#endif
        Console.WriteLine($"Diagnostic combat: original untimed opportunities={outer}, frozenRenders={frozen}, logicalFrames={combat.Coordinator.FrameSerial}, return={combat.Coordinator.TerminalResult!.Value.ReturnCode}. Production cadence remains unverified.");
        return combat.Coordinator.TerminalResult!.Value;
    }

    private void AwaitCombatFocus()
    {
        while (!host.Focused)
        {
            CheckLifetime();
            Thread.Sleep(10);
            host.Pump();
        }

        CheckLifetime();
        if (currentCombat is not null)
        {
            if (controls.FocusPauseRequested || controls.CombatInput.Press(0, CombatAction.Pause) || controls.CombatInput.Press(1, CombatAction.Pause))
            {
                ShowPause(true, currentCombat);
            }

            for (int p = 0; p < 2; p++)
            {
                if (controls.CombatInput.Press(p, CombatAction.Reference))
                {
                    int actor = combatControls!.ActorForPlayer(p);
                    ShowMoveReference(actor < 0 ? 0 : actor - currentCombat.Execution.Runtime.Scene.PartyStartIndex);
                }
            }

            combatControls?.Update();
        }
    }

    /// <summary>Rebuild the saved encounter without advancing the exploration or battle generator.</summary>
    private CombatEntryPreparation PrepareEncounter(uint seed, uint entered)
    {
        var encounter = new LegacyRandom(seed);
        void Play(ReadOnlyMemory<byte> bytes) => exclusiveSound.PlayWave(bytes, CurrentEffectsVolume);
        return state.BattleVariant == (int)FixedEncounterKind.RandomField
            ? CombatEntryPreparation.PrepareRandom(root, CombatRandomEncounterInputs.FromGlobals(state.Globals, state.PendingBattle),
                encounter, () => seed, entered, audio.LoadEffect, Play, state.HeroCatalog)
            : new CombatEntryPreparation(root, new((FixedEncounterKind)state.BattleVariant, state.PendingBattle),
                encounter, () => seed, entered, audio.LoadEffect, Play, state.HeroCatalog);
    }

    private static uint ReadBattleSeed() => unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private void AwardBattleExperience(CombatExecutionRuntime execution, int signedAward)
    {
        using var assets = new ExperienceAssets(root, audio, ExperienceAssetContext.Battle);
        var sound = new SessionExperienceNoticeSound(exclusiveSound, assets.LevelUp);
        using var modal = new NativeExperienceModalEffects(state, host, new ExperienceAllocationRaster(assets.Etc, assets.Font, assets.Labels, X87Precision.Bits53), assets.Font, sound, bindings, host.IsHeld, DrawExperienceBackdrop, () => music.Update(awardMusicTrack), exclusiveSound.Stop, () => CurrentEffectsVolume, () => true, battleBackground: (_, target, nativeTime) =>
        {
            execution.AdvanceLogicalVisual(nativeTime, false);
            execution.CopyCachedFrame(target);
        }) { BattleUi = battleArtwork is null ? null : battleUi ??= new() };
        Exception? awardFailure = null;
        try
        {
            awardingBattleExperience = true;
            gate.RebaseSchedule();
            new CombatExperienceAward(modal).Run(state, signedAward);
        }
        catch (Exception exception)
        {
            awardFailure = exception;
            throw;
        }
        finally
        {
            awardingBattleExperience = false;
            try
            {
                exclusiveSound.Stop();
            }
            catch when (awardFailure is not null)
            {
                // Preserve the modal failure while still detaching its borrowed sound.
            }

            gate.RebaseSchedule();
        }
    }
}
