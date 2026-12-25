using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Window;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Progression;
using Atria.Core.Resources;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;

namespace Atria.Platforms.Ios;

/// <summary>Transports host input to the game thread without sharing physical and touch slots.</summary>
public sealed class MobileWindow : IGameWindow, IGamepadChanges, IButtonEvents, IInputActivitySource, IMobileUiChannel, IInputWait
{
    /// <summary>Number of independent physical controller slots.</summary>
    public const int PadCount = 4;
    private readonly ScanInputCapture scans = new();
    private readonly ConcurrentQueue<(uint Time, byte Scan, bool Down)> keys = new();
    private readonly ConcurrentQueue<string> text = new();
    private readonly ConcurrentQueue<(uint Time, int X, int Y, bool Down)> pointer = new();
    private readonly object sync = new();
    private readonly PadChangeBuffer[] padChanges = Enumerable.Range(0, PadCount).Select(_ => new PadChangeBuffer()).ToArray();
    private readonly List<MobileTouchState> touchChanges = new();
    private readonly Queue<MobileUiCommand> uiCommands = new();
    private MobileTouchState touchState, lastTouchState;
    private MobileUiSnapshot? uiSnapshot;
    private byte[] uiSnapshotJson = [];
    private InputActivity lastInputActivity;
    private long inputSequence;
    private volatile bool focused = true;
    private bool requestedFocus = true;
    private bool focusReset;
    private volatile bool closed;
    private bool inputSignalled;
    private (int Width, int Height) size = (1280, 720);

    public bool Closed => closed;
    public bool Focused => focused;
    public (int Width, int Height) ClientSize { get { lock (sync) return size; } }
    public bool[] ScanKeys => scans.Keys;
    public bool[] ScanPressed => scans.Pressed;
    public ButtonEvents Buttons => scans.Buttons;
    public int MouseX { get; private set; } = -1;
    public int MouseY { get; private set; } = -1;
    public bool LeftButton { get; private set; }
    public bool RightButton => false;
    public bool MiddleButton => false;
    public bool[] MousePressed { get; } = new bool[3];
    public int MouseWheelDelta => 0;
    public uint InputClockMilliseconds => unchecked((uint)Environment.TickCount64);
    /// <summary>Gets the latest sequenced direct touch interaction reported by the host.</summary>
    public InputActivity LastInputActivity { get { lock (sync) return lastInputActivity; } }
    public ulong UiRevision { get { lock (sync) return uiSnapshot?.Revision ?? 0; } }
    public ulong UiContextId { get { lock (sync) return uiSnapshot?.ContextId ?? 0; } }

    /// <summary>Copies the last Core-owned UTF-8 snapshot; returns its required byte count.</summary>
    public int CopyUiSnapshot(Span<byte> destination)
    {
        lock (sync)
        {
            if (destination.Length < uiSnapshotJson.Length) return uiSnapshotJson.Length;
            uiSnapshotJson.CopyTo(destination);
            return uiSnapshotJson.Length;
        }
    }

    public void PublishUiSnapshot(MobileUiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (sync)
        {
            if (uiSnapshot is { } current && snapshot.ContextId == current.ContextId && snapshot.Revision == current.Revision) return;
            if (uiSnapshot is { } previous && snapshot.ContextId != previous.ContextId)
            {
                touchChanges.Clear();
                touchState = lastTouchState = new(snapshot.ContextId, 0, 0, MobileTouchButtons.None);
                touchChanges.Add(touchState);
                uiCommands.Clear();
            }

            uiSnapshot = snapshot;
            uiSnapshotJson = JsonSerializer.SerializeToUtf8Bytes(snapshot, MobileUiJsonContext.Default.MobileUiSnapshot);
        }
    }

    public void SubmitUiCommand(MobileUiCommand command)
    {
        lock (sync)
        {
            if (!focused || uiSnapshot is null || command.ContextId != uiSnapshot.ContextId) return;
            if (uiCommands.Count == 128) uiCommands.Dequeue();
            uiCommands.Enqueue(command);
            RecordActivity(InputSourceKind.Touch, 0);
        }
    }

    public bool TryDequeueUiCommand(out MobileUiCommand command)
    {
        lock (sync) return uiCommands.TryDequeue(out command);
    }

    public void SubmitTouchState(MobileTouchState state)
    {
        lock (sync)
        {
            if (!focused || uiSnapshot is null || state.ContextId != uiSnapshot.ContextId || state == lastTouchState) return;
            QueueTouchSample(touchChanges, touchState, state with { CapturedAt = Environment.TickCount64 });
            lastTouchState = state;
            SignalInput();
        }
    }

    public bool TryDequeueTouchState(out MobileTouchState state)
    {
        lock (sync)
        {
            if (touchChanges.Count == 0) { state = touchState; return false; }
            touchState = touchChanges[0];
            touchChanges.RemoveAt(0);
            state = touchState;
            return true;
        }
    }

    /// <summary>Updates drawable size and flushes input when the surface loses focus.</summary>
    public void SetSurface(int width, int height, bool active)
    {
        lock (sync)
        {
            if (active && (size != (width, height) || !requestedFocus)) SignalInput();
            size = (width, height);
            requestedFocus = active;
            if (!active)
            {
                focused = false;
                focusReset = true;
                foreach (var changes in padChanges) changes.Reset();
                touchChanges.Clear();
                uiCommands.Clear();
                touchState = lastTouchState = new(uiSnapshot?.ContextId ?? 0, 0, 0, MobileTouchButtons.None);
                if (uiSnapshot is { } current) touchChanges.Add(new(current.ContextId, 0, 0, MobileTouchButtons.None));
                keys.Clear();
                text.Clear();
                pointer.Clear();
                SignalInput();
            }
        }
    }

    /// <summary>Queues state changes for one physical controller slot.</summary>
    public void SubmitPad(int slot, PadSample sample)
    {
        if (slot is < 0 or >= PadCount) return;
        lock (sync)
        {
            if (requestedFocus && padChanges[slot].Submit(sample, Environment.TickCount64)) SignalInput();
        }
    }

    public PadSample Read(int slot) => ReadChange(slot, out _).Sample;

    /// <summary>Deliver each queued transition, including a release between two game steps.</summary>
    public PadChange ReadChange(int slot, out bool more)
    {
        if (slot is < 0 or >= PadCount) { more = false; return default; }
        lock (sync) return padChanges[slot].Read(out more);
    }

    /// <summary>SetSurface already drops stale changes before accepting resumed controller input.</summary>
    public void DiscardChanges()
    {
        lock (sync)
            if (!requestedFocus)
                foreach (var changes in padChanges) changes.Reset();
    }

    /// <summary>Records a touch contact even when no touch-control state changes.</summary>
    public void SubmitTouchActivity(int identity)
    {
        lock (sync)
        {
            if (focused) RecordActivity(InputSourceKind.Touch, identity);
        }
    }

    // shortcut: controller rumble is deferred until physical Xbox input has been calibrated on iOS.
    public void Vibrate(int slot, ushort left, ushort right) { }
    public void SubmitKey(byte scan, bool down)
    {
        lock (sync)
        {
            if (!focused) return;
            keys.Enqueue((InputClockMilliseconds, scan, down));
            SignalInput();
        }
    }
    public void SubmitText(string value)
    {
        lock (sync)
        {
            if (!focused) return;
            text.Enqueue(value);
            SignalInput();
        }
    }
    public void SubmitPointer(int x, int y, bool down)
    {
        lock (sync)
        {
            if (!focused) return;
            pointer.Enqueue((InputClockMilliseconds, x, y, down));
            SignalInput();
        }
    }

    /// <summary>Preserve a signal that arrived between polling the queues and beginning the wait.</summary>
    public void WaitForInput(int milliseconds)
    {
        lock (sync)
        {
            if (!inputSignalled && focused && !closed && milliseconds > 0)
                Monitor.Wait(sync, milliseconds);
            inputSignalled = false;
        }
    }

    // The session has one consumer. All producers already hold sync.
    private void SignalInput()
    {
        inputSignalled = true;
        Monitor.Pulse(sync);
    }

    public void Pump()
    {
        Buttons.Clear();
        Array.Clear(scans.Pressed);
        Array.Clear(MousePressed);
        // Only restore on the game thread, serialized with SetSurface. A brief loss lasts one pump.
        if (!focused)
        {
            lock (sync)
            {
                if (focusReset || requestedFocus)
                {
                    scans.Reset(InputClockMilliseconds);
                    LeftButton = false;
                    MouseX = MouseY = -1;
                }
                focused = requestedFocus && !focusReset;
                focusReset = false;
            }
        }
        while (pointer.TryDequeue(out var position))
        {
            MouseX = position.X;
            MouseY = position.Y;
            if (position.Down != LeftButton) Buttons.Mouse(position.Time, 0, position.Down);
            MousePressed[0] |= position.Down && !LeftButton;
            LeftButton = position.Down;
        }
        while (keys.TryDequeue(out var key))
        {
            if (key.Down) scans.Down(key.Time, key.Scan, false);
            else scans.Up(key.Time, key.Scan);
        }
    }

    public bool TryDequeueScanInput(out TimestampedScanInput input) => scans.TryDequeue(out input);
    public string TakeTextInput()
    {
        var result = new System.Text.StringBuilder();
        while (text.TryDequeue(out var value)) result.Append(value);
        return result.ToString();
    }

    public void RequestClose()
    {
        lock (sync)
        {
            closed = true;
            SignalInput();
        }
    }

    private void RecordActivity(InputSourceKind kind, int identity)
    {
        lastInputActivity = new InputActivity(++inputSequence, kind, identity);
        SignalInput();
    }

    private static void QueueTouchSample(List<MobileTouchState> changes, MobileTouchState consumed, MobileTouchState sample)
    {
        if (changes.Count != 0)
        {
            var last = changes[^1];
            var before = changes.Count > 1 ? changes[^2] : consumed;
            bool modifier = (sample.Buttons & MobileTouchButtons.B) != 0;
            if (!modifier && before.Buttons == last.Buttons && last.Buttons == sample.Buttons &&
                Monotonic(before.LeftX, last.LeftX, sample.LeftX) && Monotonic(before.LeftY, last.LeftY, sample.LeftY))
            {
                changes[^1] = sample;
                return;
            }
        }
        // shortcut: keep at most 128 touch transitions, raise this if the game thread can stall during active input.
        if (changes.Count == 128) changes.RemoveAt(0);
        changes.Add(sample);
    }

    private static bool Monotonic(short before, short last, short next)
        => before <= last && last <= next || before >= last && last >= next;

}

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MobileUiSnapshot))]
internal partial class MobileUiJsonContext : JsonSerializerContext;
