using Atria.Core.Contracts.Presentation;

namespace Atria.Platforms.Ios;

/// <summary>Owns copied BGRA frames and bounds the producer until the host copies the latest frame.</summary>
public sealed class MobilePresenter : IFramePresenter, IFrameWaitLimiter, IDisposable
{
    public const int MaximumPixels = 2560 * 1440;
    private readonly object sync = new();
    private readonly AutoResetEvent consumed = new(false);
    private uint[] frame = [];
    private int width = 640, height = 480, sequence;
    private bool hasFrame;
    private object? lastToken;

    /// <summary>A scene can request the game thread back before the next display poll.</summary>
    public Func<int>? WaitBudgetMilliseconds { private get; set; }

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
    public void PresentCached(ReadOnlySpan<uint> pixels, object? token)
    {
        lock (sync)
        {
            if (pixels.Length != width * height) throw new ArgumentException("Frame dimensions do not match pixels.");
            if (!hasFrame || token is null || !ReferenceEquals(lastToken, token))
            {
                if (frame.Length != pixels.Length) frame = new uint[pixels.Length];
                pixels.CopyTo(frame);
                sequence = sequence == int.MaxValue ? 1 : sequence + 1;
                lastToken = token;
                hasFrame = true;
            }
            // A poll before this publication only saw the previous frame. Arm under the copy lock.
            consumed.Reset();
        }
        // Sample after copying, outside the lock. Never wait beyond one 60 Hz display interval.
        int budget = WaitBudgetMilliseconds?.Invoke() ?? 17;
        if (budget > 0) consumed.WaitOne(Math.Min(17, budget));
    }

    /// <summary>Releases a producer waiting for a consumer so session shutdown can finish.</summary>
    public void Wake()
    {
        lock (sync) consumed.Set();
    }

    /// <summary>Pass the last copied sequence to reuse the previous destination. Zero requests a full copy.</summary>
    public int CopyFrame(Span<uint> destination, out int w, out int h, int previousSequence = 0)
    {
        lock (sync)
        {
            w = width;
            h = height;
            if (!hasFrame) return 0;
            if (destination.Length < frame.Length) return -1;
            if (previousSequence != sequence) frame.CopyTo(destination);
            consumed.Set();
            return sequence;
        }
    }

    public void Dispose() => consumed.Dispose();
}
