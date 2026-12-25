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
    private readonly LegacyRandom random;
    private enum Observation { FirstComparison, FinalComparison, Done }
    private uint observedAt;
    private Observation observation;
    private ulong observedRolls;
    private (int X, int Y) observedCamera;
    private DecisionSample[]? observations;

    // An actor can react on the next pass to someone processed later in this one.
    private readonly record struct DecisionSample(int Active, int Flags, int Motion, int Frame, int Health,
        int X, int Y, int Depth, int TrackingX, int Facing, int Target)
    {
        public DecisionSample(CombatActorState a, int target) : this(a.Active, a.ActionFlags, a.Motion,
            a.FrameIndex, a.Health, a.SpriteX, a.SpriteY, a.Depth, a.TrackingX, a.Facing, target) { }
    }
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
        this.random = random;
#if ATRIA_FRAME_STATS
        if (presentation is NativeCombatPresentationHost native) native.Timings = Execution.Timings;
#endif
        Coordinator = new(this, schedule);
        sampleInputClock = SampleInputClock;
        //4083d0 displays rank45acfc (413930 initializes3) before its first outer iteration.
        Ui.ShowRankNotice(Execution.Controller.ControlRank);
    }

    public CombatDispatchResult OuterOpportunity(bool present = true) => Coordinator.OuterOpportunity(sampleInputClock, present);
    public CombatDispatchResult FrozenRenderOpportunity(bool present = true) => Coordinator.FrozenRenderOpportunity(present);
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
        return BeforeDeadline(next, unchecked((int)milliseconds));

        static int EarlierExpiry(int next, ReadOnlySpan<CombatStatusSlot> slots)
        {
            foreach (var slot in slots)
                if (slot.Deadline != 0) next = Math.Min(next, slot.Deadline);
            return next;
        }
    }

    // Leave the final millisecond to the game thread and bound the time until the next pump.
    private static int BeforeDeadline(int next, int now) => (int)Math.Clamp((long)next - now - 1, 0, 17);

    /// <summary>Wait only after two consecutive matching passes. Allow one further comparison after an actor changes.</summary>
    internal int SettledWaitBudget(uint milliseconds)
    {
        if (observation == Observation.Done && observedAt == milliseconds) return 0;
        var runtime = Execution.Runtime;
        var actors = runtime.ActorSlots;
        var camera = Execution.Camera.Primary;
        if (observations is null || observedAt != milliseconds)
        {
            observedAt = milliseconds;
            observedRolls = random.Calls;
            observedCamera = (camera.X, camera.Y);
            observation = Observation.FirstComparison;
            CaptureActors();
            return 0;
        }
        bool canRetry = observation == Observation.FirstComparison;
        observation = Observation.Done;
        if (observedRolls != random.Calls || observedCamera != (camera.X, camera.Y)
            || Coordinator.Completed || Coordinator.NativePause) return 0;
        if (Execution.GlobalEffectBusy) return IdleWaitBudget(milliseconds);

        int now = unchecked((int)milliseconds);
        int next = Math.Min(unchecked((int)Ui.Schedule.Deadline), runtime.NextStatusExpiry);
        for (int i = 0; i < actors.Length; i++)
        {
            var image = actors[i];
            var actor = image.State;
            if (actor.SpawnCondition != 0) return 0;
            if (observations[i] != new DecisionSample(actor, runtime.TargetIndices[i]))
            {
                // Give earlier actors a pass to react. Keep the original RNG and camera guards for the entire tick.
                if (canRetry)
                {
                    CaptureActors();
                    observation = Observation.FinalComparison;
                }
                return 0;
            }
            if (actor.Active == 0) continue;
            // An empty attack rectangle can stay latched until a different sprite is bound.
            if (actor.JumpStage != 0 || actor.DisplayedHealth > actor.Health
                || image.Animation?.BoundFrameIndex != actor.FrameIndex
                || (actor.HitLatch != 0 && actor.AttackLeft != actor.AttackRight)) return 0;
            if (actor.ControlledBy != 0)
            {
                // Manual walking updates the step timer even with both directions released.
                if (actor.ActionFlags == 0 && actor.Motion == (int)CombatMotionKind.Idle)
                    next = Math.Min(next, actor.MovementDeadline);
                else if (actor.ActionFlags < 2 || (actor.ActionFlags & (int)CombatActionFlags.CanChain) != 0)
                    return 0;
            }
            else if (actor.ActionFlags == (int)CombatActionFlags.Ready) return 0;
            else if (actor.ActionFlags == (int)CombatActionFlags.Moving)
            {
                next = Math.Min(next, actor.MovementDeadline);
                if (actor.AttackDecisionDeadline >= now) next = Math.Min(next, actor.AttackDecisionDeadline);
                if (actor.SpecialActionDeadline >= now) next = Math.Min(next, actor.SpecialActionDeadline);
                int turn = unchecked(actor.FacingDecisionTime + BanditAiDecision.FacingInterval);
                if (turn >= now) next = Math.Min(next, turn);
                if (actor.Team >= 100 && Execution.Controller.Spells is { } spells)
                    next = Math.Min(next, unchecked((int)spells.NextDecision(i)));
            }
            if (actor.RecoverableHealth > 0) next = Math.Min(next, actor.HealthRecoveryDeadline);
            next = Math.Min(next, actor.AnimationDeadline);
        }
        return BeforeDeadline(next, now);
    }

    /// <summary>Record the actor state visible to the next pass without replacing the tick's other guards.</summary>
    private void CaptureActors()
    {
        var runtime = Execution.Runtime;
        var actors = runtime.ActorSlots;
        observations ??= new DecisionSample[actors.Length];
        for (int i = 0; i < actors.Length; i++)
            observations[i] = new(actors[i].State, runtime.TargetIndices[i]);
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
    void ICombatSerialHost.AdvanceVisualState(uint now, bool presenting)
    {
#if ATRIA_FRAME_STATS
        if (presenting) Execution.Timings.BeginDraw();
#endif
        Execution.AdvanceLogicalVisual(now);
    }
    void ICombatSerialHost.ProcessFrameInput(uint now, CombatRenderSchedule schedule)
    {
        if (!ReferenceEquals(schedule, Ui.Schedule))
        {
            throw new InvalidOperationException("Battle must share one render schedule.");
        }

        Execution.CompleteLogicalStep(Ui, uiRaster, now, Coordinator.NativePause);
        presentation.CompleteFrameInput();
    }

    void ICombatSerialHost.PresentCachedFrame()
    {
        var pixels = Execution.CachedFrame.Span;
#if ATRIA_FRAME_STATS
        Execution.Timings.BeginPresent();
#endif
        presentation.Present(pixels);
#if ATRIA_FRAME_STATS
        Execution.Timings.EndDraw(Execution.Runtime.Actors);
#endif
    }
}
