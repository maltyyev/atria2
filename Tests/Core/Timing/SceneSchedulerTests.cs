using System.Diagnostics;
using Atria.Core.Contracts.Window;
using Atria.Core.Game.Combat;
using Atria.Core.Runtime.Timing;

namespace Tests.Core.Timing;

internal static class SceneSchedulerTests
{
    /// <summary>Measure a recurring dispatch including the rescan for the next deadline, excluding setup.</summary>
    internal static void Measure()
    {
        const int count = 100_000;
        foreach (int active in new[] { 1, 16, 64 })
        {
            var queue = new SceneScheduler(active);
            for (int i = 0; i < active; i++)
                queue.Schedule(queue.Owner(i), i * 12_500 / active, StepPhase.Actors, ScheduledAction.Simulate, 12_500);

            long[] times = new long[5];
            for (int sample = -1; sample < times.Length; sample++)
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                    if (!queue.TryTake(queue.NextDueUs, out _)) throw new InvalidOperationException("Lost recurring step.");
                long elapsed = Stopwatch.GetTimestamp() - start;
                Check(GC.GetAllocatedBytesForCurrentThread() == bytes, "Recurring dispatch allocated.");
                if (sample >= 0) times[sample] = elapsed;
            }
            Array.Sort(times);
            Console.WriteLine($"active={active} medianNsPerDispatch={times[2] * 1e9 / Stopwatch.Frequency / count:F1} allocatedBytes=0");
        }
    }

    internal static void Run()
    {
        Clocks();
        OrderAndLifetime();
        CatchUp();
#if ATRIA_FRAME_STATS
        DiagnosticCombat();
#endif
        Console.WriteLine("Scene clocks, pause, suspension, ordering, cancellation, wake and bounded catch-up passed.");
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private static void Clocks()
    {
        long device = 12_500;
        var clock = new MonotonicModalClock(() => device);
        var gate = new ModalFrameGate(clock, 0);
        clock.Pause();
        device += 600;
        clock.Pause();
        clock.SetSuspended(true);
        device += 90_000_000;
        clock.SetSuspended(true);
        Check(clock.DeviceMicroseconds == device && clock.PresentationMicroseconds == 13_100
            && clock.GameMicroseconds == 12_500, "A pause and background interval overlap.");
        clock.SetSuspended(false);
        device += 3_000;
        Check(clock.PresentationMicroseconds == 16_100 && clock.GameMicroseconds == 12_500,
            "Resume must leave an open pause menu running without a game tick.");
        clock.Continue();
        device += 8_499;
        clock.Continue();
        Check(!gate.IsDue && clock.GameMicroseconds == 20_999, "Strict threshold advanced before 21 ms.");
        device++;
        Check(gate.IsDue, "Fractional time lost across pause.");
        gate.CommitScheduled();
        gate.AdjustSpeed(true, false);
        Check(gate.NextFrameMilliseconds == 41, "Speed change lost.");
        gate.SetThresholdMilliseconds(35);
        clock.SetSuspended(true);
        device += 5_000_000;
        clock.SetSuspended(false);
        Check(!gate.IsDue && gate.NextFrameMilliseconds == 57, "Background time advanced a saved schedule.");

        const long wrap = (1L << 32) * 1000;
        Check(SceneScheduler.ResolveMilliseconds(wrap - 10_000, 2) == wrap + 2000
            && SceneScheduler.ResolveMilliseconds(wrap + 5000, uint.MaxValue, true) == wrap,
            "Wrapped deadlines must keep their original epoch.");
        Check(SceneScheduler.ResolveMilliseconds(30_999, 30, true) == 31_000, "Strict deadline at equality.");
    }

    private static void OrderAndLifetime()
    {
        var queue = new SceneScheduler(3);
        var a = queue.Owner(0);
        var b = queue.Owner(1);
        var c = queue.Owner(2);
        var other = new SceneScheduler(1);
        Check(!other.Schedule(a, 1, StepPhase.Actors, ScheduledAction.Move)
            && !other.Schedule(c, 1, StepPhase.Actors, ScheduledAction.Move),
            "A handle from another scene reached a replacement slot.");
        queue.Schedule(c, 30, StepPhase.Hits, ScheduledAction.AttackMarker);
        queue.Schedule(b, 30, StepPhase.Actors, ScheduledAction.Move);
        queue.Schedule(a, 30, StepPhase.Actors, ScheduledAction.Move);
        queue.Schedule(a, 30, StepPhase.Actors, ScheduledAction.AttackMarker);
        queue.Schedule(c, 30, StepPhase.Status, ScheduledAction.Expire);
        queue.Schedule(c, 10, StepPhase.Visuals, ScheduledAction.Simulate);
        List<long> order = [];
        queue.RunBatch(30, step => order.Add(step.Order));
        Check(order.SequenceEqual(new long[] { 5, 4, 2, 3, 1, 0 }), "Deadline, phase, slot or insertion order changed.");
        for (int i = 0; i < 1000; i++)
        {
            queue.Invalidate(1);
            queue.Schedule(queue.Owner(1), 1000 + i, StepPhase.Status, ScheduledAction.Expire);
        }
        Check(queue.Count == 1 && queue.NextDueUs == 1999 && !queue.Schedule(b, 0, StepPhase.Hits, ScheduledAction.AttackMarker),
            "Refresh retained a stale action or let a previous occupant enqueue work.");
        queue.Schedule(a, 1999, StepPhase.Status, ScheduledAction.Expire);
        queue.RunBatch(1999, step =>
        {
            Check(step.Owner == a, "Death failed to cancel a pending action in the same phase.");
            queue.Invalidate(1);
        });
        queue.Schedule(c, 2000, StepPhase.Actors, ScheduledAction.Move);
        queue.Reset();
        Check(queue.Count == 0 && !queue.Schedule(c, 2000, StepPhase.Actors, ScheduledAction.Move),
            "A previous scene survived a load.");
    }

    private sealed class Signal : IInputWait
    {
        internal int Delay;
        public void WaitForInput(int milliseconds) => Delay = milliseconds;
    }

    private static void CatchUp()
    {
        var queue = new SceneScheduler(2);
        var wake = new Signal();
        queue.Schedule(queue.Owner(0), 12_500, StepPhase.Actors, ScheduledAction.Simulate, 12_500);
        Check(queue.Wait(wake, 0, 4100) == 5 && wake.Delay == 5, "Earlier active movement ignored.");
        Check(queue.Wait(wake, 6000) == 7 && !queue.TryTake(12_499, out _), "Input inserted an extra step.");
        queue.Schedule(queue.Owner(1), 30_000, StepPhase.Hits, ScheduledAction.AttackMarker);
        int simulations = 0, hits = 0, images = 0, batches = 0;
        void Run(ScheduledStep step)
        {
            if (step.Action == ScheduledAction.AttackMarker)
            {
                Check(simulations == 2, "A step overtook the marker.");
                hits++;
            }
            else Check(step.DueUs == ++simulations * 12_500L, "Drift in the 12.5 ms schedule.");
        }
        do
        {
            batches++;
            if (queue.RunBatch(1_000_000, Run)) images++;
            else Check(queue.Wait(wake, 1_000_000) == 0, "Slept with work overdue.");
        } while (images == 0 && batches < 12);
        Check(batches == 11 && simulations == 80 && hits == 1 && images == 1
            && queue.MaxLatenessUs == 987_500 && queue.NextDueUs == 1_012_500, "Catch-up lost work or replayed stale images.");
        queue.Invalidate(0);
        Check(queue.Count == 0, "A cancelled recurring action ran again.");
    }

#if ATRIA_FRAME_STATS
    private static void DiagnosticCombat()
    {
        foreach (uint start in new uint[] { 0, 0x7ffffff8, 0xfffffff8 })
        {
            var schedule = new CombatRenderSchedule(start) { Diagnostic80Hz = true };
            var queue = new SceneScheduler(1);
            foreach (int ms in new[] { 0, 12, 25, 45, 50, 87, 100 })
            {
                long us = ((long)start + ms) * 1000;
                uint now = unchecked(start + (uint)ms);
                Check(schedule.IsDue(now) && schedule.TryBeginStep(queue, us), "B missed a step.");
                schedule.CompleteLogicalRender(now);
                Check(!schedule.TryBeginStep(queue, us) && queue.Count == 1, "Repeated input consumed the next step.");
            }
            Check(schedule.Deadline == unchecked(start + 112), "B late-wake rebasing changed.");
            Check(schedule.RebaseCount == 1 && schedule.ShiftMs == 25 && schedule.MaxShiftMs == 25
                && schedule.ActiveMs == 100 && schedule.ScheduledMs == 75,
                "A recovered delay, wrap or partial final step changed measured clock debt.");
            schedule.CompleteLogicalRender(unchecked(start + 100));
            Check(schedule.ScheduledMs == 75, "Frozen presentation counted a new step.");
            schedule.CompleteLogicalRender(unchecked(start + 152));
            Check(schedule.ShiftMs == 65 && schedule.RebaseCount == 2 && schedule.MaxShiftMs == 40
                && schedule.ActiveMs == schedule.ScheduledMs + schedule.ShiftMs, "Lost a second deadline shift.");
        }
    }
#endif
}
