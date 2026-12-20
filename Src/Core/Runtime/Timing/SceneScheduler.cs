using Atria.Core.Contracts.Window;

namespace Atria.Core.Runtime.Timing;

// The order of phases is part of the simulation. A phase can contain several different actions.
internal enum StepPhase { Status, Actors, Hits, Visuals }
internal enum ScheduledAction { Expire, Move, AttackMarker, Simulate }
internal readonly record struct ScheduleOwner(int Slot, long Generation);
internal readonly record struct ScheduledStep(long DueUs, StepPhase Phase, ScheduleOwner Owner,
    ScheduledAction Action, long Order, long PeriodUs);

/// <summary>One scene, one simulation thread. Entries retain only values, never actors or callbacks.</summary>
internal sealed class SceneScheduler
{
    // A fresh scene may reuse slot zero immediately after a load. Never reuse its old token.
    private static long lastGeneration;
    private readonly long[] generations;
    private readonly List<ScheduledStep> pending;
    private long order;
    private int next = -1;

    internal SceneScheduler(int slots)
    {
        generations = new long[slots];
        pending = new(slots);
        Reset();
    }

    internal int Count => pending.Count;
    internal long NextDueUs => next < 0 ? long.MaxValue : pending[next].DueUs;
    internal long MaxLatenessUs { get; private set; }
    internal ScheduleOwner Owner(int slot) => new(slot, generations[slot]);

    /// <summary>Expand a nearby 32-bit ticket around the current epoch. Strict timers require the next whole tick.</summary>
    internal static long ResolveMilliseconds(long nowUs, uint deadline, bool strictlyAfter = false)
    {
        long nowMs = nowUs / 1000;
        int delta = unchecked((int)(deadline - (uint)nowMs));
        return Math.Max(0, nowMs + delta + (strictlyAfter ? 1 : 0)) * 1000;
    }

    /// <summary>Cancel the old occupant immediately, including any unconsumed markers of its action.</summary>
    internal void Invalidate(int slot)
    {
        generations[slot] = Interlocked.Increment(ref lastGeneration);
        for (int i = pending.Count - 1; i >= 0; i--)
            if (pending[i].Owner.Slot == slot) Remove(i);
        FindNext();
    }

    /// <summary>Rebuild deadlines from the new scene or loaded state. Old handles stay invalid.</summary>
    internal void Reset()
    {
        pending.Clear();
        next = -1;
        MaxLatenessUs = 0;
        Array.Fill(generations, Interlocked.Increment(ref lastGeneration));
    }

    /// <summary>Queue one action or a recurring series. A previous owner cannot schedule into a reused slot.</summary>
    internal bool Schedule(ScheduleOwner owner, long dueUs, StepPhase phase, ScheduledAction action, long periodUs = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dueUs);
        ArgumentOutOfRangeException.ThrowIfNegative(periodUs);
        if ((uint)owner.Slot >= (uint)generations.Length || owner.Generation != generations[owner.Slot]) return false;
        var step = new ScheduledStep(dueUs, phase, owner, action, order++, periodUs);
        if (next < 0 || Earlier(step, pending[next])) next = pending.Count;
        pending.Add(step);
        return true;
    }

    private static bool Earlier(in ScheduledStep a, in ScheduledStep b)
    {
        if (a.DueUs != b.DueUs) return a.DueUs < b.DueUs;
        if (a.Phase != b.Phase) return a.Phase < b.Phase;
        if (a.Owner.Slot != b.Owner.Slot) return a.Owner.Slot < b.Owner.Slot;
        return a.Order < b.Order;
    }

    // Stable order comes from the ticket, so removing one item never shifts a range.
    private void Remove(int index)
    {
        pending[index] = pending[^1];
        pending.RemoveAt(pending.Count - 1);
    }

    private void FindNext()
    {
        next = pending.Count - 1;
        for (int i = 0; i < pending.Count - 1; i++)
            if (Earlier(pending[i], pending[next])) next = i;
    }

    /// <summary>Remove before dispatch so that the handler can cancel later work at the same instant.</summary>
    internal bool TryTake(long nowUs, out ScheduledStep step)
    {
        if (next < 0 || nowUs < NextDueUs)
        {
            step = default;
            return false;
        }
        step = pending[next];
        MaxLatenessUs = Math.Max(MaxLatenessUs, nowUs - step.DueUs);
        Remove(next);
        FindNext();
        // Preserve fractional milliseconds and missed ticks. The handler can still invalidate the owner.
        if (step.PeriodUs != 0)
            Schedule(step.Owner, checked(step.DueUs + step.PeriodUs), step.Phase, step.Action, step.PeriodUs);
        return true;
    }

    /// <summary>Keep all simulation debt. Only a caught-up batch may offer its last image for display.</summary>
    internal bool RunBatch(long nowUs, Action<ScheduledStep> run)
    {
        for (int i = 0; i < 8 && TryTake(nowUs, out var step); i++) run(step);
        return next < 0 || NextDueUs > nowUs;
    }

    /// <summary>Wait once. On any wake the owner pumps external queues and reads the clock again.</summary>
    internal int Wait(IInputWait signals, long nowUs, long activeDeadlineUs = long.MaxValue)
    {
        long due = Math.Min(NextDueUs, activeDeadlineUs);
        if (due <= nowUs) return 0;
        int delay = (int)Math.Min(int.MaxValue, 1 + (due - nowUs - 1) / 1000);
        signals.WaitForInput(delay);
        return delay;
    }
}
