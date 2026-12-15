using Atria.Core.Contracts.Input;

namespace Atria.Core.Contracts.Window;

/// <summary>Waits on the game thread for input, loss of focus, shutdown or the next scene deadline.</summary>
public interface IInputWait
{
    void WaitForInput(int milliseconds);
}

/// <summary>Transport state sampled by the game thread; pumping never advances simulation.</summary>
public interface IGameWindow
{
    bool Closed { get; }
    bool Focused { get; }
    (int Width, int Height) ClientSize { get; }
    bool[] ScanKeys { get; }
    bool[] ScanPressed { get; }
    int MouseX { get; }
    int MouseY { get; }
    bool LeftButton { get; }
    bool RightButton { get; }
    bool MiddleButton { get; }
    bool[] MousePressed { get; }
    int MouseWheelDelta { get; }
    uint InputClockMilliseconds { get; }
    void Pump();
    bool TryDequeueScanInput(out TimestampedScanInput input);
    string TakeTextInput();
    void RequestClose();
}
