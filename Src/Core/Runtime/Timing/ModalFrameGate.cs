using System.Diagnostics;

namespace Atria.Core.Runtime.Timing;

public interface IModalClock
{
    uint Milliseconds
    {
        get;
    }

    void Yield();
}

/// <summary>Project a single monotonic clock onto foreground time and unpaused game time.</summary>
public sealed class MonotonicModalClock : IModalClock
{
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly Func<long>? device;
    private long suspendedAt, pausedAt, backgroundUs, pausedUs;
    private bool suspended, paused;

    public MonotonicModalClock() { }

    internal MonotonicModalClock(Func<long> deviceMicroseconds) => device = deviceMicroseconds;

    /// <summary>Monotonic elapsed time for local waits. Platform input keeps its own timestamp origin.</summary>
    internal long DeviceMicroseconds => device?.Invoke() ?? watch.Elapsed.Ticks / 10;

    /// <summary>Menus keep running during a game pause. Background time advances neither timeline.</summary>
    internal long PresentationMicroseconds => (suspended ? suspendedAt : DeviceMicroseconds) - backgroundUs;
    internal long GameMicroseconds => (paused ? pausedAt : PresentationMicroseconds) - pausedUs;
    public uint Milliseconds => unchecked((uint)(GameMicroseconds / 1000));

    internal void SetSuspended(bool value)
    {
        if (suspended == value) return;
        if (value) suspendedAt = DeviceMicroseconds;
        else backgroundUs += DeviceMicroseconds - suspendedAt;
        suspended = value;
    }

    public void Pause()
    {
        if (paused) return;
        pausedAt = PresentationMicroseconds;
        paused = true;
    }

    public void Continue()
    {
        if (!paused) return;
        pausedUs += PresentationMicroseconds - pausedAt;
        paused = false;
    }

    public void Yield() => Thread.Sleep(1);
}

/// <summary>Native strict-greater millisecond threshold; scheduled commits retain elapsed logical opportunities across GPU stalls.</summary>
public sealed class ModalFrameGate(IModalClock clock, uint previousFrameMilliseconds, int thresholdMilliseconds = 20)
{
    public IModalClock Clock { get; } = clock;
    public uint LastFrameMilliseconds { get; private set; } = previousFrameMilliseconds;
    public int ThresholdMilliseconds { get; private set; } = thresholdMilliseconds >= 0 ? thresholdMilliseconds : throw new ArgumentOutOfRangeException(nameof(thresholdMilliseconds));
    public bool IsDue => unchecked(Clock.Milliseconds - LastFrameMilliseconds) > (uint)ThresholdMilliseconds;
    public uint IntervalMilliseconds => checked((uint)ThresholdMilliseconds + 1u);
    public uint NextFrameMilliseconds => unchecked(LastFrameMilliseconds + IntervalMilliseconds);

    // Intentional scheduling policy: consume one logical opportunity, not all elapsed time.
    public void CommitScheduled() => LastFrameMilliseconds = NextFrameMilliseconds;
    // Legacy observed-current-time commit retained for native gate fixtures, not deterministic runtime scheduling.
    public void Commit() => LastFrameMilliseconds = Clock.Milliseconds;
    public uint ResumeGeneration
    {
        get; private set;
    }

    // Ownership changes discard modal scheduling debt, but keep the shared input/query latch.
    public void RebaseSchedule() => LastFrameMilliseconds = Clock.Milliseconds;
    public void Resume()
    {
        RebaseSchedule();
        ResumeGeneration = unchecked(ResumeGeneration + 1);
    }

    // Mode entry may change the native comparison threshold without resetting its prior timestamp.
    public void SetThresholdMilliseconds(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ThresholdMilliseconds = value;
    }

    public void AdjustSpeed(bool faster, bool slower)
    {
        if (faster && ThresholdMilliseconds > 15)
        {
            ThresholdMilliseconds--;
        }

        if (slower && ThresholdMilliseconds < 45)
        {
            ThresholdMilliseconds++;
        }
    }
}
