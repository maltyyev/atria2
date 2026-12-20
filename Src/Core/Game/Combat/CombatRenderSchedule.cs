using Atria.Core.Resources;
using Atria.Core.Runtime.Timing;

namespace Atria.Core.Game.Combat;

/// <summary>0x4083d0/0x407fe0 logical-render clock. It is not an actor simulation frequency.</summary>
public sealed class CombatRenderSchedule
{
    public const int MinimumPeriod = 25, MaximumPeriod = 225, PeriodStep = 20;
    public uint Deadline
    {
        get; private set;
    }
    public int Period
    {
        get; private set;
    }
    public uint SettingsNoticeDeadline
    {
        get; private set;
    }
#if ATRIA_FRAME_STATS
    // Session-only experiment. Keep the user's saved combat speed intact.
    internal bool Diagnostic80Hz { get; set; }
    private bool longInterval;

    /// <summary>Arm one B opportunity on its dedicated queue. Early signals leave it pending.</summary>
    internal bool TryBeginStep(SceneScheduler steps, long nowUs)
    {
        if (steps.Count == 0)
            steps.Schedule(steps.Owner(0), SceneScheduler.ResolveMilliseconds(nowUs, Deadline),
                StepPhase.Actors, ScheduledAction.Simulate);
        return steps.TryTake(nowUs, out _);
    }
#endif

    public CombatRenderSchedule(uint initialSample, int initialPeriod = MinimumPeriod)
    {
        if (initialPeriod < MinimumPeriod || initialPeriod > MaximumPeriod || (initialPeriod - MinimumPeriod) % PeriodStep != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialPeriod), "Period is outside the recovered25+20n sequence.");
        }

        Deadline = initialSample;
        Period = initialPeriod;
    }

    //0x40849c/0x40849e: original signed CMP/JL, including the original signed-tick boundary behavior.
    public bool IsDue(uint sampledNow)
    {
#if ATRIA_FRAME_STATS
        if (Diagnostic80Hz) return unchecked((int)(sampledNow - Deadline)) >= 0;
#endif
        return unchecked((int)sampledNow) >= unchecked((int)Deadline);
    }
    /// <summary>Invoke after stateful render, global UI and native presentation. No replay of missed renders.</summary>
    public void CompleteLogicalRender(uint sampledNow)
    {
#if ATRIA_FRAME_STATS
        if (Diagnostic80Hz)
        {
            // Two ticks span 25 ms. Anchor to the schedule so a late wake doesn't delay every later tick.
            int late = unchecked((int)(sampledNow - Deadline));
            if (late < 0) return; // A paused redraw reuses the last sample.
            if (late >= 25) Deadline = sampledNow; // Discard a long stall instead of replaying a backlog.
            Deadline = unchecked(Deadline + (longInterval ? 13u : 12u));
            longInterval = !longInterval;
            return;
        }
#endif
        Deadline = unchecked(sampledNow + (uint)Period);
    }
    //0x45ace8 is shared with the detail keys; their actual input handler may call this same refresh.
    public void RefreshSettingsNotice(uint sampledNow) => SettingsNoticeDeadline = unchecked(sampledNow + 5000);
    /// <summary>0x407fe0: E/0x12 takes priority over R/0x13; even a bounded key refreshes the notice.</summary>
    public bool PollSpeedKeys(Func<byte, bool> query, uint sampledNow)
    {
#if ATRIA_FRAME_STATS
        if (Diagnostic80Hz) return false;
#endif
        ArgumentNullException.ThrowIfNull(query);
        if (query(0x12))
        {
            if (Period > MinimumPeriod)
            {
                Period -= PeriodStep;
            }

            RefreshSettingsNotice(sampledNow);
            return true;
        }

        if (query(0x13))
        {
            if (Period < MaximumPeriod)
            {
                Period += PeriodStep;
            }

            RefreshSettingsNotice(sampledNow);
            return true;
        }

        return false;
    }
}
