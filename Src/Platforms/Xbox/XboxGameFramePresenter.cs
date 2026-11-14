using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Diagnostics;
using Atria.Core.Contracts.Presentation;
using Windows.System;
using Windows.UI.Xaml.Media.Imaging;

namespace Atria.Platforms.Xbox;

/// <summary>Coalesces game-thread frames into one dispatcher-owned XAML bitmap.</summary>
public sealed class XboxGameFramePresenter : IFramePresenter, IDisposable
{
    public const int MaximumPixels = 2560 * 1440;
    private readonly object sync = new();
    private readonly DispatcherQueue dispatcher;
    private readonly Action<WriteableBitmap> setBitmap;
    private readonly Action<Exception> reportFailure;
    private uint[] frame = [];
    private WriteableBitmap? bitmap;
    private int configuredWidth = 640, configuredHeight = 480;
    private int frameWidth, frameHeight;
    private long nextFrameAt;
    private bool queued, disposed;
    private static readonly long frameInterval = Stopwatch.Frequency / 60;

    public XboxGameFramePresenter(DispatcherQueue dispatcher, Action<WriteableBitmap> setBitmap, Action<Exception> reportFailure)
    {
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        this.setBitmap = setBitmap ?? throw new ArgumentNullException(nameof(setBitmap));
        this.reportFailure = reportFailure ?? throw new ArgumentNullException(nameof(reportFailure));
    }

    public void Resize(int width, int height)
    {
        if (width < 0 || height < 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        // XAML Image.Stretch handles the physical fit; logical frame size is configured separately.
    }

    public void SetFrameSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels)
            throw new ArgumentOutOfRangeException(nameof(width), "The Xbox presenter frame exceeds its supported size.");
        lock (sync)
        {
            configuredWidth = width;
            configuredHeight = height;
        }
    }

    public void Present(ReadOnlySpan<uint> pixels)
    {
        PaceFrame();
        bool enqueue;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (pixels.Length != configuredWidth * configuredHeight)
                throw new ArgumentException("Frame dimensions do not match the configured size.", nameof(pixels));
            if (frame.Length != pixels.Length)
                frame = new uint[pixels.Length];
            pixels.CopyTo(frame);
            frameWidth = configuredWidth;
            frameHeight = configuredHeight;
            enqueue = !queued;
            queued = true;
        }

        if (enqueue && !dispatcher.TryEnqueue(PresentLatestFrame))
        {
            lock (sync) queued = false;
            throw new InvalidOperationException("Could not queue a frame because the Xbox dispatcher is shutting down.");
        }

    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            queued = false;
            frame = [];
            bitmap = null;
        }
    }

    private void PresentLatestFrame()
    {
        try
        {
            lock (sync)
            {
                if (disposed || frameWidth == 0 || frameHeight == 0 || frame.Length != frameWidth * frameHeight)
                {
                    queued = false;
                    return;
                }
                if (bitmap is null || bitmap.PixelWidth != frameWidth || bitmap.PixelHeight != frameHeight)
                {
                    bitmap = new WriteableBitmap(frameWidth, frameHeight);
                    setBitmap(bitmap);
                }

                using Stream stream = bitmap.PixelBuffer.AsStream();
                stream.Position = 0;
                stream.Write(MemoryMarshal.AsBytes(frame.AsSpan(0, frameWidth * frameHeight)));
                bitmap.Invalidate();
                queued = false;
            }
        }
        catch (Exception error)
        {
            lock (sync) queued = false;
            reportFailure(error);
        }
    }

    private void PaceFrame()
    {
        long deadline = nextFrameAt;
        long now = Stopwatch.GetTimestamp();
        while (deadline > now)
        {
            long remaining = deadline - now;
            int sleepMilliseconds = (int)(remaining * 1000 / Stopwatch.Frequency);
            if (sleepMilliseconds > 0)
                Thread.Sleep(sleepMilliseconds);
            else
                Thread.Yield();
            now = Stopwatch.GetTimestamp();
        }
        nextFrameAt = now + frameInterval;
    }
}
