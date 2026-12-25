using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Window;

namespace Atria.Platforms.Xbox;

/// <summary>Provides focus and drawable dimensions to the hosted Core game loop.</summary>
public sealed class XboxGameWindow : IGameWindow
{
    private readonly bool[] keys = new bool[256];
    private readonly bool[] pressed = new bool[256];
    private readonly bool[] mousePressed = new bool[3];
    private readonly object sync = new();
    private int width = 1280, height = 720;
    private volatile bool focused = true;
    private bool requestedFocus = true;
    // Keeps a brief focus loss observable to Core when suspend and resume beat the next pump.
    private bool focusReset;
    private volatile bool closed;

    public bool Closed => closed;
    public bool Focused => focused;
    public (int Width, int Height) ClientSize { get { lock (sync) return (width, height); } }
    public bool[] ScanKeys => keys;
    public bool[] ScanPressed => pressed;
    public int MouseX => -1;
    public int MouseY => -1;
    public bool LeftButton => false;
    public bool RightButton => false;
    public bool MiddleButton => false;
    public bool[] MousePressed => mousePressed;
    public int MouseWheelDelta => 0;
    public uint InputClockMilliseconds => unchecked((uint)Environment.TickCount64);

    public void SetSurface(int surfaceWidth, int surfaceHeight)
    {
        if (surfaceWidth < 0 || surfaceHeight < 0)
            throw new ArgumentOutOfRangeException(nameof(surfaceWidth));
        lock (sync)
        {
            width = surfaceWidth;
            height = surfaceHeight;
        }
    }

    /// <summary>Records requested focus and preserves each loss through one Core pump.</summary>
    public void SetFocused(bool value)
    {
        lock (sync)
        {
            if (requestedFocus == value) return;
            requestedFocus = value;
            if (!value)
            {
                focused = false;
                focusReset = true;
            }
        }
    }

    /// <summary>Publishes requested focus after exposing any pending focus loss.</summary>
    public void Pump()
    {
        if (focused) return;
        lock (sync)
        {
            focused = requestedFocus && !focusReset;
            focusReset = false;
        }
    }
    public bool TryDequeueScanInput(out TimestampedScanInput input) { input = default; return false; }
    public string TakeTextInput() => string.Empty;
    public void RequestClose() => closed = true;
}
