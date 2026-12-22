using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Window;

namespace Tests.Core.Input;

internal sealed class InputTestWindow : IGameWindow, IMobileUiChannel
{
    private readonly Queue<MobileTouchState> touches = new();

    public bool Closed => false;
    public bool Focused => true;
    public (int Width, int Height) ClientSize => (640, 480);
    public bool[] ScanKeys { get; } = new bool[256];
    public bool[] ScanPressed { get; } = new bool[256];
    public bool[] MousePressed { get; } = new bool[3];
    public int MouseX => -1;
    public int MouseY => -1;
    public bool LeftButton => false;
    public bool RightButton => false;
    public bool MiddleButton => false;
    public int MouseWheelDelta => 0;
    public uint InputClockMilliseconds => 0;
    public ulong UiRevision => 0;
    public ulong UiContextId => 0;
    public void Pump() { }
    public bool TryDequeueScanInput(out TimestampedScanInput input) { input = default; return false; }
    public string TakeTextInput() => string.Empty;
    public void RequestClose() { }
    public int CopyUiSnapshot(Span<byte> destination) => 0;
    public void PublishUiSnapshot(MobileUiSnapshot snapshot) { }
    public void SubmitUiCommand(MobileUiCommand command) { }
    public bool TryDequeueUiCommand(out MobileUiCommand command) { command = default; return false; }
    public void SubmitTouchState(MobileTouchState state) => touches.Enqueue(state);
    public bool TryDequeueTouchState(out MobileTouchState state) => touches.TryDequeue(out state);
}
