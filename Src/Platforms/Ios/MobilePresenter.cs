using Atria.Core.Contracts.Presentation;

namespace Atria.Platforms.Ios;

/// <summary>Owns complete frames and presents the latest one to a single serial display reader.</summary>
public sealed class MobilePresenter : IFramePresenter, IFrameWaitLimiter, IDisposable
#if ATRIA_FRAME_STATS
    , ISceneStepObserver, ICombatFrameTransfer
#endif
{
    public const int MaximumPixels = 2560 * 1440;
    private readonly object sync = new();
    private readonly AutoResetEvent consumed = new(false);
    private uint[] frame = [];
    private int width = 640, height = 480, sequence;
    private bool hasFrame;
    private object? lastToken;
    private Func<int>? waitBudget;

    /// <summary>A scene can request the game thread back before the next display poll.</summary>
    public Func<int>? WaitBudgetMilliseconds
    {
        private get => waitBudget;
        set
        {
#if ATRIA_FRAME_STATS
            if (value is null && waitBudget is not null)
            {
                CombatTransfer? finished;
                lock (sync)
                {
                    finished = transfer;
                    transfer = null;
                }
                finished?.Report();
                long us = (long)(waitTicks * (1_000_000d / System.Diagnostics.Stopwatch.Frequency));
                Console.WriteLine($"CombatWait polls={polls} zero={zero} expired={expired} budgetMs={budgetMs} waitedUs={us}.");
                polls = zero = expired = 0;
                budgetMs = waitTicks = 0;
            }
#endif
            waitBudget = value;
        }
    }
#if ATRIA_FRAME_STATS
    private CombatTransfer? transfer;
    private ICombatResponseTrace? responseTrace;
    public ICombatResponseTrace? ResponseTrace { set { lock (sync) responseTrace = value; } }
    public bool TraceResponse { get; private set; }
    private ushort[]? latest565, spare565;
    private bool claimed565;

    public void BeginCombatTransfer(bool onDemand)
    {
        lock (sync)
        {
            if (waitBudget is null || transfer is not null)
                throw new InvalidOperationException("Expected one transfer probe per combat wait scope.");
            transfer = new CombatTransfer(onDemand);
        }
    }

    public bool TryPublishCombat565(ReadOnlySpan<ushort> pixels)
    {
        // Only the ordinary, nonblocking B path. Menus and frozen draws keep their original pacing.
        if (transfer is not { OnDemand: true } || waitBudget?.Invoke() != 0) return false;
        if (pixels.Length != 640 * 480) throw new ArgumentException("Expected a complete legacy frame.");
        Publish([], null, pixels);
        return true;
    }

    private int polls, zero, expired;
    private long budgetMs, waitTicks;
    private SceneStepTiming? step, publishedStep;
    private long publishedAt, acquiredAt, lastReport, lastStep;
    private Atria.Core.Contracts.Input.InputSourceKind? lastReportedDevice;
    private int repeats;
    private Acquisition? report;
    /// <summary>Only the copy thread sets this marker. A cached poll must never request a second submission trace.</summary>
    public bool TraceCopy { get; private set; }

    private readonly record struct Acquisition(SceneStepTiming Step, int From, int To, long Gap, long Idle,
        long Published, long Acquired, int Repeats);

    /// <summary>Keep the last accepted command across several logical steps sharing a single frame.</summary>
    public void ObserveStep(SceneStepTiming timing)
    {
        lock (sync)
        {
            if (step is { } before && before.Scene == timing.Scene)
                timing = timing with
                {
                    Start = timing.Command is null && before.Command is not null ? before.Start : timing.Start,
                    Command = timing.Command ?? before.Command,
                    Saved = before.Saved || timing.Saved,
                    Collections = before.Collections + timing.Collections
                };
            step = timing;
        }
    }

    /// <summary>Record at most one pending report. The producer writes it outside the Metal copy lock.</summary>
    private void Acquired(int previous)
    {
        long now = Environment.TickCount64;
        long gap = now - acquiredAt;
        if (publishedStep is { } s)
        {
            bool sample = s.Command is { } c && (now - lastReport >= 250 || c.Device != lastReportedDevice ||
                c.Change is "quantity" or "category" or "status" or "menu" ||
                c.Taken - c.Captured >= 100 || c.CaptureContext != c.ReadContext);
            if (previous > 0 && acquiredAt != 0 && (gap >= 50 || sample))
            {
                TraceCopy = true;
                report = new(s, previous, sequence, gap, lastStep == 0 ? 0 : s.Start - lastStep,
                    publishedAt, now, repeats);
                lastReport = now;
                if (s.Command is { } input) lastReportedDevice = input.Device;
            }
            lastStep = s.End;
        }
        acquiredAt = now;
        publishedStep = null;
        repeats = 0;
    }
#endif

    public void Resize(int width, int height) { }
    public void SetFrameSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels)
            throw new ArgumentOutOfRangeException(nameof(width));
        lock (sync)
        {
            if (this.width != width || this.height != height) hasFrame = false;
            this.width = width;
            this.height = height;
        }
    }

    public void Present(ReadOnlySpan<uint> pixels) => PresentCached(pixels, null);

    /// <summary>Keep the input and simulation pacing even when the display already owns this image.</summary>
    public void PresentCached(ReadOnlySpan<uint> pixels, object? token) => Publish(pixels, token, []);

    private void Publish(ReadOnlySpan<uint> pixels, object? token, ReadOnlySpan<ushort> compact)
    {
#if ATRIA_FRAME_STATS
        Acquisition? observed;
#endif
        lock (sync)
        {
#if ATRIA_FRAME_STATS
            if (!compact.IsEmpty)
            {
                width = 640;
                height = 480;
            }
            else
#endif
            if (pixels.Length != width * height) throw new ArgumentException("Frame dimensions do not match pixels.");
            if (!hasFrame || token is null || !ReferenceEquals(lastToken, token))
            {
#if ATRIA_FRAME_STATS
                if (!compact.IsEmpty)
                {
                    // CopyFrame has one serial reader. Never overwrite its slot during conversion.
                    frame = []; // The menu may have left a much larger BGRA buffer.
                    if (claimed565) (latest565, spare565) = (spare565, latest565);
                    latest565 ??= new ushort[compact.Length];
                    compact.CopyTo(latest565);
                    claimed565 = false;
                }
                else
#endif
                {
#if ATRIA_FRAME_STATS
                    latest565 = spare565 = null;
                    claimed565 = false;
#endif
                    if (frame.Length != pixels.Length) frame = new uint[pixels.Length];
                    pixels.CopyTo(frame);
                }
                sequence = sequence == int.MaxValue ? 1 : sequence + 1;
                lastToken = token;
                hasFrame = true;
#if ATRIA_FRAME_STATS
                publishedAt = Environment.TickCount64;
                transfer?.Published(sequence, !compact.IsEmpty, publishedAt);
                responseTrace?.Published(sequence, publishedAt);
                publishedStep = step;
                step = null;
#endif
            }
#if ATRIA_FRAME_STATS
            else repeats++;
            observed = report;
            report = null;
#endif
            // A poll before this publication only saw the previous frame. Arm under the copy lock.
            consumed.Reset();
        }
#if ATRIA_FRAME_STATS
        if (observed is { } trace)
        {
            var s = trace.Step;
            var input = s.Command;
            string detail = input is { } c
                ? $" id={c.Id} device={c.Device} action={c.Action} read={(c.Held ? "held" : "edge")} captureContext={c.CaptureContext} readContext={c.ReadContext} change={c.Change ?? "unknown"} changedMs={c.Changed ?? -1}"
                : "";
            Console.WriteLine($"SceneFrame scene={s.Scene} from={trace.From} to={trace.To} gapMs={trace.Gap} cached={trace.Repeats} sinceStepMs={trace.Idle} startMs={s.Start} endMs={s.End} inputMs={input?.Captured ?? -1} actionMs={input?.Taken ?? -1}{detail} publishMs={trace.Published} copyMs={trace.Acquired} moving={s.Moving} autosave={s.Saved} collections={s.Collections}.");
        }
#endif
        // Sample after copying, outside the lock. Never wait beyond one 60 Hz display interval.
        int budget = Math.Min(17, WaitBudgetMilliseconds?.Invoke() ?? 17);
#if ATRIA_FRAME_STATS
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        bool timedOut = budget > 0 && !consumed.WaitOne(budget);
#if ATRIA_FRAME_STATS
        if (WaitBudgetMilliseconds is not null)
        {
            waitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            budgetMs += budget;
            polls++;
            if (budget <= 0) zero++;
            if (timedOut) expired++;
        }
#endif
    }

    /// <summary>Releases a producer waiting for a consumer so session shutdown can finish.</summary>
    public void Wake()
    {
        lock (sync) consumed.Set();
    }

    /// <summary>Pass the last copied sequence to reuse the previous destination. Zero requests a full copy.</summary>
    public int CopyFrame(Span<uint> destination, out int w, out int h, int previousSequence = 0, long pollStart = 0)
    {
        int acquired;
#if ATRIA_FRAME_STATS
        ushort[]? source = null;
#endif
        lock (sync)
        {
            w = width;
            h = height;
#if ATRIA_FRAME_STATS
            TraceCopy = false;
            TraceResponse = false;
#endif
            if (!hasFrame) return 0;
            if (destination.Length < w * h) return -1;
            acquired = sequence;
#if ATRIA_FRAME_STATS
            transfer?.Requested(sequence, previousSequence, Environment.TickCount64);
#endif
            if (previousSequence != sequence)
            {
#if ATRIA_FRAME_STATS
                if (latest565 is not null)
                {
                    source = latest565;
                    claimed565 = true;
                }
                else frame.CopyTo(destination);
                Acquired(previousSequence);
                TraceResponse = responseTrace?.Acquired(sequence, pollStart) == true;
#else
                frame.CopyTo(destination);
#endif
            }
            consumed.Set();
        }
#if ATRIA_FRAME_STATS
        // MobileSession serializes readers. The producer lock is free during RGB expansion.
        if (source is not null)
            for (int i = 0; i < source.Length; i++)
                destination[i] = Atria.Core.Presentation.Sprites.SpriteRaster.ToBgra32(source[i]);
#endif
        return acquired;
    }

    public void Dispose() => consumed.Dispose();
}
