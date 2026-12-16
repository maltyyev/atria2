using Atria.Core.Game.Exploration;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;

namespace Atria.Core.Game.Combat;

/// <summary>Required owning platform operations; no game-state mutation belongs in Present.</summary>
public interface ICombatPresentationHost
{
    void PumpEventsAndMusic();
    void BeginInputSample(uint milliseconds);
    void CompleteFrameInput();
    void Present(ReadOnlySpan<ushort> completedPixels);
}

/// <summary>Connected4083d0 actor/hit/UI host. The caller still supplies each simulation opportunity.</summary>
public sealed class CombatExecutionHost : ICombatSerialHost
{
    private readonly GameState state;
    private readonly CombatScanInput input;
    private readonly ICombatPresentationHost presentation;
    private readonly Func<uint> readClock, sampleInputClock;
    private readonly CombatGlobalUiRaster uiRaster;
#if ATRIA_FRAME_STATS
    private readonly LegacyRandom random;
#endif
    public CombatExecutionRuntime Execution
    {
        get;
    }
    public CombatGlobalUiRuntime Ui
    {
        get;
    }
    public CombatSerialCoordinator Coordinator
    {
        get;
    }

    public CombatExecutionHost(
        string root,
        CombatEntryPreparation entry,
        GameState state,
        LegacyRandom random,
        ControlBindings bindings,
        CombatScanInput input,
        Func<int> attenuation,
        ICombatPresentationHost presentation,
        Func<uint> readClock,
        uint initialRenderDeadline,
        int initialRenderPeriod = 25,
        int initialVisualDetail = 0
    )
    {
        this.state = state;
        this.input = input;
        this.presentation = presentation;
        this.readClock = readClock;
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentNullException.ThrowIfNull(readClock);
        if ((uint)initialVisualDetail > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(initialVisualDetail));
        }

        var schedule = new CombatRenderSchedule(initialRenderDeadline, initialRenderPeriod);
        var assets = CombatGlobalUiAssets.Load(root);
        Ui = new(schedule, assets.Messages);
        uiRaster = new(assets);
        Execution = new(root, entry, state, random, bindings, input, attenuation, (rank, _) =>
        {
            Ui.ShowRankNotice(rank);
        }, (item, _) =>
        {
            Ui.ShowConsumedItemNotice(item);
        });
        Execution.VisualDetail = initialVisualDetail;
#if ATRIA_FRAME_STATS
        this.random = random;
        if (presentation is NativeCombatPresentationHost native) native.Timings = Execution.Timings;
#endif
        Coordinator = new(this, schedule);
        sampleInputClock = SampleInputClock;
        //4083d0 displays rank45acfc (413930 initializes3) before its first outer iteration.
        Ui.ShowRankNotice(Execution.Controller.ControlRank);
    }

    public CombatDispatchResult OuterOpportunity() => Coordinator.OuterOpportunity(sampleInputClock);
    public CombatDispatchResult FrozenRenderOpportunity() => Coordinator.FrozenRenderOpportunity();
    public bool PresentCached() => Coordinator.TryPresentCached();

    /// <summary>Keep the next actor update reachable while the display consumes a completed frame.</summary>
    public int PresentationWaitBudget(uint milliseconds)
    {
        if (Coordinator.NativePause || Execution.GlobalEffectBusy) return int.MaxValue;
        var actors = Execution.Runtime.Actors;
        int next = int.MaxValue;
        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i].State;
            if (actor.Active == 0 || actor.SpawnCondition != 0) continue;
            if (actor.JumpStage != 0)
            {
                next = Math.Min(next, Math.Min(actor.MovementDeadline, actor.JumpAnimationDeadline));
                if (actor.Motion == (int)CombatMotionKind.Idle) continue;
            }
            next = Math.Min(next, actor.AnimationDeadline);
        }
        // The clock truncates fractional milliseconds. Leave the last tick to the game thread.
        long remaining = (long)next - unchecked((int)milliseconds) - 1;
        return (int)Math.Clamp(remaining, 0, int.MaxValue);
    }

    /// <summary>After the first pass following a render, wait only while the actors have no decisions to make.</summary>
    public int IdleWaitBudget(uint milliseconds)
    {
        if (Coordinator.Completed || Coordinator.NativePause) return 0;
        int next = unchecked((int)Ui.Schedule.Deadline);
        bool magic = Execution.GlobalEffectBusy;
        var actors = Execution.Runtime.Actors;
        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i].State;
            next = EarlierExpiry(next, actor.StatusBank);
            if (magic) continue;
            if (actor.SpawnCondition != 0) return 0;
            if (actor.Active == 0) continue;
            // Moving AI can roll even when its attack timer is in the future.
            bool playerIdle = actor.ControlledBy != 0 && actor.ActionFlags == 0 && actor.Motion == (int)CombatMotionKind.Idle;
            if ((!playerIdle && actor.ActionFlags < 2) || (actor.ActionFlags & (int)CombatActionFlags.CanChain) != 0
                || actor.JumpStage != 0 || actor.HitLatch != 0 || actor.DisplayedHealth > actor.Health)
                return 0;
            if (actor.RecoverableHealth > 0) next = Math.Min(next, actor.HealthRecoveryDeadline);
            next = Math.Min(next, actor.AnimationDeadline);
        }
        next = EarlierExpiry(next, Execution.Magic.GlobalStatus);
        return (int)Math.Clamp((long)next - unchecked((int)milliseconds) - 1, 0, 17);

        static int EarlierExpiry(int next, ReadOnlySpan<CombatStatusSlot> slots)
        {
            foreach (var slot in slots)
                if (slot.Deadline != 0) next = Math.Min(next, slot.Deadline);
            return next;
        }
    }

    private uint SampleInputClock()
    {
        uint now = readClock();
        if (unchecked((int)now) >= Execution.Runtime.NextStatusExpiry)
            Execution.AdvanceStatuses(now);
#if ATRIA_FRAME_STATS
        if (Execution.Timings.Sampling) Execution.Timings.StatusUpdated();
#endif
        presentation.BeginInputSample(now);
#if ATRIA_FRAME_STATS
        if (Execution.Timings.Sampling) Execution.Timings.InputSampled(now, Coordinator.LastSampledMilliseconds, random);
#endif
        return now;
    }

    void ICombatSerialHost.PumpEventsAndMusic()
    {
#if ATRIA_FRAME_STATS
        Execution.Timings.BeginPass();
#endif
        presentation.PumpEventsAndMusic();
#if ATRIA_FRAME_STATS
        if (Execution.Timings.Sampling) Execution.Timings.PumpFinished();
#endif
    }
    bool ICombatSerialHost.ActiveMagic => Execution.GlobalEffectBusy;

    CombatFrameResult ICombatSerialHost.ActorPass(uint now)
    {
#if ATRIA_FRAME_STATS
        if (Execution.Timings.SampleDecisions) Execution.Controller.DecisionTimings = Execution.Timings;
#endif
        var result = Execution.AdvanceActors(now);
#if ATRIA_FRAME_STATS
        if (Execution.Timings.SampleDecisions) Execution.Controller.DecisionTimings = null;
        if (Execution.Timings.Sampling) Execution.Timings.ActorsUpdated(random);
#endif
        return result;
    }
    void ICombatSerialHost.HitPass(uint now)
    {
        Execution.AdvanceHits(now);
#if ATRIA_FRAME_STATS
        if (Execution.Timings.Sampling) Execution.Timings.HitsChecked();
#endif
    }
    void ICombatSerialHost.ProcessDebugHeldKeys(uint now)
    {
        if (input.Modern is null)
        {
            CombatDebugInput.ApplyHeldShortcut(state, input);
        }
    }

    bool ICombatSerialHost.QueryNativePauseToggle() => input.Query(0x19);
    void ICombatSerialHost.ComposeLogicalFrame(uint now)
    {
#if ATRIA_FRAME_STATS
        Execution.Timings.BeginDraw();
#endif
        Execution.AdvanceLogicalVisual(now);
    }
    void ICombatSerialHost.ProcessFrameInput(uint now, CombatRenderSchedule schedule)
    {
        if (!ReferenceEquals(schedule, Ui.Schedule))
        {
            throw new InvalidOperationException("Battle must share one render schedule.");
        }

        Execution.AdvanceGlobalUi(Ui, uiRaster, input, now, Coordinator.NativePause);
        presentation.CompleteFrameInput();
    }

    void ICombatSerialHost.PresentCachedFrame()
    {
#if ATRIA_FRAME_STATS
        Execution.Timings.BeginPresent();
#endif
        presentation.Present(Execution.CachedFrame.Span);
#if ATRIA_FRAME_STATS
        Execution.Timings.EndDraw(Execution.Runtime.Actors);
#endif
    }
}
