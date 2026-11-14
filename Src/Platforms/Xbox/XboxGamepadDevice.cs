using System.Runtime.InteropServices;
using Atria.Core.Contracts.Input;
using Atria.Core.Runtime.Input;
using Windows.Gaming.Input;
using NativeButtons = Windows.Gaming.Input.GamepadButtons;
using SharedButtons = Atria.Core.Contracts.Input.GamepadButtons;

namespace Atria.Platforms.Xbox;

/// <summary>Reads raw UWP gamepad samples; Core owns connection and input-edge policy.</summary>
public sealed class XboxGamepadDevice : IGamepadDevice
{
    public PadSample Read(int slot)
    {
        var gamepads = Gamepad.Gamepads;
        if ((uint)slot >= (uint)gamepads.Count)
            return default;

        try
        {
            var reading = gamepads[slot].GetCurrentReading();
            return new(true, Map(reading.Buttons), Trigger(reading.LeftTrigger), Trigger(reading.RightTrigger),
                Axis(reading.LeftThumbstickX), Axis(reading.LeftThumbstickY), Axis(reading.RightThumbstickX), Axis(reading.RightThumbstickY));
        }
        catch (COMException error) when (IsDisconnected(error))
        {
            return default;
        }
    }

    public void Vibrate(int slot, ushort left, ushort right)
    {
        var gamepads = Gamepad.Gamepads;
        if ((uint)slot >= (uint)gamepads.Count)
            return;

        try
        {
            gamepads[slot].Vibration = new GamepadVibration
            {
                LeftMotor = left / (double)ushort.MaxValue,
                RightMotor = right / (double)ushort.MaxValue
            };
        }
        catch (COMException error) when (IsDisconnected(error))
        {
        }
    }

    private static bool IsDisconnected(COMException error) =>
        error.HResult is unchecked((int)0x80010108) or unchecked((int)0x80000013) or unchecked((int)0x8007048f);

    private static ushort Map(NativeButtons value)
    {
        SharedButtons result = 0;
        if (value.HasFlag(NativeButtons.DPadUp)) result |= SharedButtons.DpadUp;
        if (value.HasFlag(NativeButtons.DPadDown)) result |= SharedButtons.DpadDown;
        if (value.HasFlag(NativeButtons.DPadLeft)) result |= SharedButtons.DpadLeft;
        if (value.HasFlag(NativeButtons.DPadRight)) result |= SharedButtons.DpadRight;
        if (value.HasFlag(NativeButtons.Menu)) result |= SharedButtons.Start;
        if (value.HasFlag(NativeButtons.View)) result |= SharedButtons.Back;
        if (value.HasFlag(NativeButtons.LeftThumbstick)) result |= SharedButtons.LeftThumb;
        if (value.HasFlag(NativeButtons.RightThumbstick)) result |= SharedButtons.RightThumb;
        if (value.HasFlag(NativeButtons.LeftShoulder)) result |= SharedButtons.LeftShoulder;
        if (value.HasFlag(NativeButtons.RightShoulder)) result |= SharedButtons.RightShoulder;
        if (value.HasFlag(NativeButtons.A)) result |= SharedButtons.A;
        if (value.HasFlag(NativeButtons.B)) result |= SharedButtons.B;
        if (value.HasFlag(NativeButtons.X)) result |= SharedButtons.X;
        if (value.HasFlag(NativeButtons.Y)) result |= SharedButtons.Y;
        return (ushort)result;
    }

    private static byte Trigger(double value) => (byte)Math.Clamp(Math.Round(value * byte.MaxValue), 0, byte.MaxValue);
    private static short Axis(double value) => (short)Math.Clamp(Math.Round(value * short.MaxValue), short.MinValue, short.MaxValue);
}
