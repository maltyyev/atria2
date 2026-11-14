using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Window;

namespace Atria.Platforms.Xbox;

/// <summary>Supplies focus and surface state to Core while the UWP dispatcher owns polling.</summary>
public sealed class XboxMenuWindow : IGameWindow
{
    private readonly bool[] keys = new bool[256];
    private readonly bool[] pressed = new bool[256];
    private readonly bool[] mousePressed = new bool[3];
    private int width = 1280, height = 720;

    public bool Closed { get; private set; }
    public bool Focused { get; private set; } = true;
    public (int Width, int Height) ClientSize => (width, height);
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

    public void SetSurface(int width, int height)
    {
        this.width = Math.Max(0, width);
        this.height = Math.Max(0, height);
    }

    public void SetFocused(bool focused) => Focused = focused;
    public void Pump() { }
    public bool TryDequeueScanInput(out TimestampedScanInput input) { input = default; return false; }
    public string TakeTextInput() => string.Empty;
    public void RequestClose() => Closed = true;
}
