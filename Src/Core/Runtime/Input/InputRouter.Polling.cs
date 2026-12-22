using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Presentation;

namespace Atria.Core.Runtime.Input;

public sealed partial class InputRouter
{
    public bool Connected(int slot) => slot >= 0 && samples[slot].Connected;
    internal bool ProfileMenuPressed() => Take(0x3c) || PadButtonPressed(3); // F2 / physical Y
    internal bool PadButtonPressed(int button, bool repeat = false)
    {
        for (int slot = 0; slot < PadCount; slot++)
            if (Take(PadTokenStart + slot * PadTokenStride + button, repeat)) return true;
        return false;
    }
    /// <summary>Samples the shared window, physical devices, and activity source.</summary>
    public void Poll(IGameWindow window)
    {
        var size = window.ClientSize;
        int mouseX = window.MouseX, mouseY = window.MouseY;
        bool focused = window.Focused;
        bool sameViewport = lastWindowMouseX != int.MinValue && size == lastWindowSize;
        bool moved = mouseX != lastWindowMouseX || mouseY != lastWindowMouseY;
        bool mouseMoved = focused && ((sameViewport && moved) || window.MouseWheelDelta != 0);
        if (!sameViewport || moved)
        {
            bool inside = Viewport.Fit(size.Width, size.Height).TryMapInput(mouseX, mouseY, out int x, out int y);
            MouseX = inside ? x : -1;
            MouseY = inside ? y : -1;
            lastWindowSize = size;
            lastWindowMouseX = mouseX;
            lastWindowMouseY = mouseY;
        }
        if (!focused) lastWindowMouseX = lastWindowMouseY = int.MinValue;
        InputActivity externalActivity = window is IInputActivitySource activitySource ? activitySource.LastInputActivity : default;

        Poll(
            window.ScanKeys,
            window.ScanPressed,
            [window.LeftButton, window.RightButton, window.MiddleButton],
            focused,
            Environment.TickCount64,
            window.MousePressed,
            mouseMoved,
            externalActivity,
            window as IMobileUiChannel,
            (window as IButtonEvents)?.Buttons
        );
        if (focused)
        {
            wheel += window.MouseWheelDelta;
        }

    }

    /// <summary>Samples keyboard, mouse, and physical pads at one timestamp.</summary>
    public void Poll(
        ReadOnlySpan<bool> keys,
        ReadOnlySpan<bool> pressed,
        ReadOnlySpan<bool> mouse,
        bool focused,
        long now,
        ReadOnlySpan<bool> mousePressed = default
    ) => Poll(keys, pressed, mouse, focused, now, mousePressed, false, default, null, null);

    private void Poll(
        ReadOnlySpan<bool> keys,
        ReadOnlySpan<bool> pressed,
        ReadOnlySpan<bool> mouse,
        bool focused,
        long now,
        ReadOnlySpan<bool> mousePressed,
        bool mouseMoved,
        InputActivity externalActivity,
        IMobileUiChannel? mobileChannel,
        ButtonEvents? buttons)
    {
        hasActivityCandidate = false;
        hasAuthoritativeActivity = false;
        bool resumed = !wasFocused && focused;
        if (focused && mouseMoved) RecordInputActivity(InputSourceKind.Mouse, 0, now);
        if (externalActivity.Sequence > externalActivitySequence)
        {
            externalActivitySequence = externalActivity.Sequence;
            if (focused && !resumed)
            {
                activityCandidate = externalActivity;
                hasActivityCandidate = hasAuthoritativeActivity = true;
            }
        }
        Now = now;
        Array.Copy(held, previous, held.Length);
        Array.Clear(held);
        if (wasFocused && !focused)
        {
            FocusPauseRequested |= observedFocus;
            if (pads is IGamepadChanges buffered) buffered.DiscardChanges();
            Array.Fill(waitForPadNeutral, true);
            Clear();
            Array.Clear(blocked);
            Array.Clear(repeat);
            StopVibration();
        }

        observedFocus |= focused;
        wasFocused = focused;
        if (focused)
        {
            keys[..KeyCount].CopyTo(held);
            mouse[..MouseButtonCount].CopyTo(held.AsSpan(MouseTokenStart));
        }

        for (int slot = 0; slot < PadCount; slot++)
        {
            if (now >= rumbleEnd[slot] && rumbleEnd[slot] != 0)
            {
                pads.Vibrate(slot, 0, 0);
                rumbleEnd[slot] = 0;
            }

            if (pads is IGamepadChanges changes)
            {
                if (!focused) continue;
                bool more;
                do
                {
                    var change = changes.ReadChange(slot, out more);
                    ApplyPad(slot, change.Sample, change.Time, focused, resumed);
                } while (more);
            }
            else if (samples[slot].Connected || now >= nextProbe[slot])
            {
                nextProbe[slot] = now + ReconnectPollMilliseconds;
                ApplyPad(slot, pads.Read(slot), now, focused, resumed);
            }
        }

        if (focused && !resumed && mobileChannel is not null)
            while (mobileChannel.TryDequeueTouchState(out var touch)) ApplyMobileTouchState(touch);

        if (buttons is not null)
        {
            while (buttons.TryTake(out var e))
            {
                if (!focused) continue;
                // Expand the wrapping OS clock around this poll. Equal stamps keep delivery order.
                long captured = now + unchecked((int)(e.Time - (uint)now));
                if (!e.Down)
                {
                    blocked[e.Token] = false;
                    repeat[e.Token] = 0;
                }
                else if (!blocked[e.Token])
                {
                    QueuePress(e.Token, captured);
                    if (!resumed) ReportTokenSource(e.Token, captured);
                }
            }
        }
        else if (!held.AsSpan(0, KeyboardMouseTokenEnd).SequenceEqual(previous.AsSpan(0, KeyboardMouseTokenEnd))
            || pressed.Contains(true) || mousePressed.Contains(true))
        {
            for (int i = 0; i < KeyboardMouseTokenEnd; i++)
            {
                bool tap = focused && (i < KeyCount ? pressed[i]
                    : mousePressed.Length == MouseButtonCount && mousePressed[i - MouseTokenStart]);
                if (UpdateEdge(i, tap, now) && !resumed) ReportTokenSource(i, now);
            }
        }

        if (hasActivityCandidate)
            SetInputSource(activityCandidate.Kind, activityCandidate.Identity);
    }

    /// <summary>Rearm at neutral and interpret each transition with the player's current thresholds.</summary>
    private void ApplyPad(int slot, PadSample s, long time, bool focused, bool resumed)
    {
        var before = samples[slot];
        samples[slot] = s;
        if (!s.Connected) waitForPadNeutral[slot] = true;
        else if (waitForPadNeutral[slot] && focused && !HasMeaningfulPadInput(s))
            waitForPadNeutral[slot] = false;

        bool firstConnection = s.Connected && !connectedBefore[slot];
        if (s.Connected) connectedBefore[slot] = true;
        bool active = focused && s.Connected && !waitForPadNeutral[slot];
        if (active && !resumed && (before.Connected || firstConnection))
        {
            bool moved = HasIntentionalAxisMovement(ref axisActivityBaselines[slot], s);
            if (HasGamepadActivity(before, s) || moved) RecordInputActivity(InputSourceKind.Gamepad, slot, time);
        }
        else axisActivityBaselines[slot] = s;
        if (before.Connected && !s.Connected && IsAssignedPad(slot))
        {
            FocusPauseRequested = true;
            Clear();
            StopVibration();
        }

        int start = PadTokenStart + slot * PadTokenStride;
        int chord = QuickChordTokenStart + slot * DpadDirectionCount;
        if (active) PollPadSample(start, chord, s);
        else
        {
            Array.Clear(held, start, PadControlCount);
            Array.Clear(held, chord, DpadDirectionCount);
        }
        SaveEdges(start, PadControlCount, time);
        SaveEdges(chord, DpadDirectionCount, time);
    }

    private void SaveEdges(int start, int count, long time)
    {
        if (held.AsSpan(start, count).SequenceEqual(previous.AsSpan(start, count))) return;
        for (int i = start; i < start + count; i++)
        {
            UpdateEdge(i, false, time);
            previous[i] = held[i];
        }
    }

    private bool UpdateEdge(int i, bool tap, long time)
    {
        if (!held[i]) repeat[i] = 0;
        if (blocked[i])
        {
            if (!held[i]) blocked[i] = false;
            pending[i].Clear();
            return false;
        }
        if (!tap && (!held[i] || previous[i])) return false;
        QueuePress(i, time);
        return true;
    }

    private void QueuePress(int i, long time)
    {
        var edge = Capture(time);
        pending[i].Add(edge);
#if ATRIA_FRAME_STATS
        unreadMovement[i] = edge;
#endif
        repeat[i] = held[i] ? time + InitialRepeatMilliseconds : 0;
    }

    private void ReportTokenSource(int token, long time)
        => RecordInputActivity(token < KeyCount ? InputSourceKind.Keyboard : InputSourceKind.Mouse, 0, time);

    private void RecordInputActivity(InputSourceKind kind, int identity, long time)
    {
        if (hasAuthoritativeActivity) return;
        // Preserve the existing tie break for sources observed in the same millisecond.
        if (!hasActivityCandidate || time > activityTime || time == activityTime &&
            ((int)kind > (int)activityCandidate.Kind || kind == activityCandidate.Kind && identity < activityCandidate.Identity))
        {
            activityCandidate = new(0, kind, identity);
            activityTime = time;
            hasActivityCandidate = true;
        }
    }

    private bool HasIntentionalAxisMovement(ref PadSample baseline, PadSample after)
    {
        int minimum = Math.Max(AxisHysteresis, Profile.DeadZone / 4);
        bool active = MeaningfulAxisDelta(baseline.LX, after.LX, minimum) || MeaningfulAxisDelta(baseline.LY, after.LY, minimum)
            || MeaningfulAxisDelta(baseline.RX, after.RX, minimum) || MeaningfulAxisDelta(baseline.RY, after.RY, minimum);
        baseline = active ? after : baseline with
        {
            LX = Math.Abs((int)after.LX) < Profile.DeadZone ? after.LX : baseline.LX,
            LY = Math.Abs((int)after.LY) < Profile.DeadZone ? after.LY : baseline.LY,
            RX = Math.Abs((int)after.RX) < Profile.DeadZone ? after.RX : baseline.RX,
            RY = Math.Abs((int)after.RY) < Profile.DeadZone ? after.RY : baseline.RY
        };
        return active;
    }

    private bool MeaningfulAxisDelta(short before, short after, int minimum) =>
        Math.Abs((int)after) >= Profile.DeadZone &&
        (Math.Abs((int)before) < Profile.DeadZone || Math.Abs((int)after - before) >= minimum);

    /// <summary>Only disconnecting a controller assigned to a player requests a pause.</summary>
    private bool IsAssignedPad(int slot)
    {
        foreach (var player in Profile.Players)
            if (player.PadSlot == slot) return true;
        return false;
    }

    private bool HasGamepadActivity(PadSample before, PadSample after)
    {
        for (int i = 0; i < buttonMasks.Length; i++)
            if (((GamepadButtons)after.Buttons & buttonMasks[i]) != 0 && ((GamepadButtons)before.Buttons & buttonMasks[i]) == 0)
                return true;
        return after.LeftTrigger >= Profile.TriggerThreshold && before.LeftTrigger < Profile.TriggerThreshold
            || after.RightTrigger >= Profile.TriggerThreshold && before.RightTrigger < Profile.TriggerThreshold;
    }

    private bool HasMeaningfulPadInput(PadSample sample) => sample.Buttons != 0
        || sample.LeftTrigger >= Profile.TriggerThreshold || sample.RightTrigger >= Profile.TriggerThreshold
        || Math.Abs((int)sample.LX) >= Profile.DeadZone || Math.Abs((int)sample.LY) >= Profile.DeadZone
        || Math.Abs((int)sample.RX) >= Profile.DeadZone || Math.Abs((int)sample.RY) >= Profile.DeadZone;

    private void SetInputSource(InputSourceKind kind, int identity)
    {
        if (CurrentInputSource.Kind == kind && CurrentInputSource.Identity == identity) return;
        CurrentInputSource = new(CurrentInputSource.Sequence + 1, kind, identity);
        InputSourceChanged?.Invoke(CurrentInputSource);
    }

    private void PollPadSample(int tokenStart, int quickChordStart, PadSample sample)
    {
        for (int b = 0; b < buttonMasks.Length; b++)
            held[tokenStart + b] = ((GamepadButtons)sample.Buttons & buttonMasks[b]) != 0;
        held[tokenStart + LeftTrigger] = sample.LeftTrigger >= Profile.TriggerThreshold;
        held[tokenStart + RightTrigger] = sample.RightTrigger >= Profile.TriggerThreshold;
        for (int d = 0; d < DpadDirectionCount; d++)
            held[quickChordStart + d] = held[tokenStart + RightTrigger] && held[tokenStart + DpadUp + d];
        Axis(tokenStart + LeftStickLeft, sample.LX, false);
        Axis(tokenStart + LeftStickUp, sample.LY, true);
        Axis(tokenStart + RightStickLeft, sample.RX, false);
        Axis(tokenStart + RightStickUp, sample.RY, true);
    }

    private void Axis(int at, int value, bool positiveFirst)
    {
        int negative = positiveFirst ? at + 1 : at, positive = positiveFirst ? at : at + 1;
        held[negative] = value < -(Profile.DeadZone - (previous[negative] ? AxisHysteresis : 0));
        held[positive] = value > Profile.DeadZone - (previous[positive] ? AxisHysteresis : 0);
    }
}
