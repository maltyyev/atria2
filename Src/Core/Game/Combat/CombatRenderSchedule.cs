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
    private int dispatches, lateDispatches, lateSteps, stepsRecorded;
    private uint firstDue, lastSample;
    private long scheduledMs;
    internal int RebaseCount { get; private set; }
    internal long ShiftMs { get; private set; }
    internal int MaxShiftMs { get; private set; }
    internal long ActiveMs => unchecked(lastSample - firstDue);
    internal long ScheduledMs => scheduledMs;

    /// <summary>Arm one B opportunity on its dedicated queue. Early signals leave it pending.</summary>
    internal bool TryBeginStep(SceneScheduler steps, long nowUs)
    {
        if (steps.Count == 0)
            steps.Schedule(steps.Owner(0), SceneScheduler.ResolveMilliseconds(nowUs, Deadline),
                StepPhase.Actors, ScheduledAction.Simulate);
        if (!steps.TryTake(nowUs, out var taken)) return false;
        dispatches++;
        if (nowUs > taken.DueUs) lateDispatches++;
        return true;
    }

    internal void ReportClock(long maxLatenessUs)
    {
        Console.WriteLine($"CombatClock maxLatenessUs={maxLatenessUs} dispatches={dispatches} lateDispatches={lateDispatches} steps={stepsRecorded} lateSteps={lateSteps} rebases={RebaseCount} shiftMs={ShiftMs} maxShiftMs={MaxShiftMs} activeMs={ActiveMs} scheduledMs={ScheduledMs} residualMs={ActiveMs - ScheduledMs - ShiftMs}.");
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
            if (stepsRecorded++ == 0) firstDue = Deadline;
            else scheduledMs += longInterval ? 12 : 13; // Interval preceding this sample.
            lastSample = sampledNow;
            if (late > 0) lateSteps++;
            uint interval = longInterval ? 13u : 12u;
            uint next = unchecked(Deadline + interval);
            if (late >= 25)
            {
                uint rebased = unchecked(sampledNow + interval);
                int shift = unchecked((int)(rebased - next));
                RebaseCount++;
                ShiftMs += shift;
                MaxShiftMs = Math.Max(MaxShiftMs, shift);
                next = rebased;
            }
            Deadline = next;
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
