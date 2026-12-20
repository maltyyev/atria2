using Atria.Core.Game.Progression;
namespace Atria.Core.Contracts.Input;

[Flags]
public enum GamepadButtons : ushort
{
    DpadUp = 0x0001,
    DpadDown = 0x0002,
    DpadLeft = 0x0004,
    DpadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000
}

public readonly record struct PadSample(bool Connected, ushort Buttons, byte LeftTrigger, byte RightTrigger, short LX, short LY, short RX, short RY);
public interface IGamepadDevice
{
    PadSample Read(int slot);
    void Vibrate(int slot, ushort left, ushort right);
}

/// <summary>One controller change in monotonic milliseconds, captured before the simulation consumes it.</summary>
public readonly record struct PadChange(PadSample Sample, long Time);

/// <summary>Drains ordered changes without waiting for a display callback or polling an absent device.</summary>
public interface IGamepadChanges : IGamepadDevice
{
    PadChange ReadChange(int slot, out bool more);
    void DiscardChanges();
}

/// <summary>One slot, serialized by its adapter. Preserve button edges and trigger extrema between steps.</summary>
public sealed class PadChangeBuffer
{
    private readonly List<PadChange> changes = new();
    private PadChange current;
    private bool initialized;

    public bool Submit(PadSample sample, long time)
    {
        var last = changes.Count == 0 ? current.Sample : changes[^1].Sample;
        if (initialized && last == sample) return false;
        initialized = true;
        if (changes.Count != 0)
        {
            var before = changes.Count > 1 ? changes[^2].Sample : current.Sample;
            if (before.Connected == last.Connected && last.Connected == sample.Connected &&
                before.Buttons == last.Buttons && last.Buttons == sample.Buttons &&
                Monotonic(before.LeftTrigger, last.LeftTrigger, sample.LeftTrigger) &&
                Monotonic(before.RightTrigger, last.RightTrigger, sample.RightTrigger) &&
                AxisContinues(before.LX, last.LX, sample.LX) && AxisContinues(before.LY, last.LY, sample.LY) &&
                AxisContinues(before.RX, last.RX, sample.RX) && AxisContinues(before.RY, last.RY, sample.RY))
            {
                changes[^1] = new(sample, time);
                return true;
            }
        }
        if (changes.Count == 128) changes.RemoveAt(0);
        changes.Add(new(sample, time));
        return true;
    }

    public PadChange Read(out bool more)
    {
        if (changes.Count != 0)
        {
            current = changes[0];
            changes.RemoveAt(0);
        }
        more = changes.Count != 0;
        return current;
    }

    public void Reset()
    {
        changes.Clear();
        current = default;
        initialized = false;
    }

    // Ignore jitter entirely within the smallest configurable stick dead zone.
    private static bool AxisContinues(int before, int last, int next) =>
        Monotonic(before, last, next) || Math.Abs(before) < 2000 && Math.Abs(last) < 2000 && Math.Abs(next) < 2000;

    private static bool Monotonic(int before, int last, int next)
        => before <= last && last <= next || before >= last && last >= next;
}

/// <summary>Names the device family that produced the latest meaningful user activity.</summary>
public enum InputSourceKind
{
    Keyboard,
    Mouse,
    Gamepad,
    Touch
}

/// <summary>Identifies one meaningful input activity without allocating an event object.</summary>
public readonly record struct InputActivity(long Sequence, InputSourceKind Kind, int Identity);

/// <summary>Exposes meaningful platform activity such as direct touch gestures.</summary>
public interface IInputActivitySource
{
    /// <summary>Gets the latest activity; increment Sequence only for a new intentional action.</summary>
    InputActivity LastInputActivity { get; }
}
