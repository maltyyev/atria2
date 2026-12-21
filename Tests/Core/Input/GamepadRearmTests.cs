using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Window;
using Atria.Core.Runtime.Input;
using Atria.Core.Resources;

namespace Tests.Core.Input;

public static class GamepadRearmTests
{
    private sealed class Pads : IGamepadDevice
    {
        public PadSample[] Samples { get; } = new PadSample[4];
        public PadSample Read(int slot) => Samples[slot];
        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    private sealed class Window : IGameWindow, IMobileUiChannel
    {
        private readonly Queue<MobileTouchState> touches = new();
        private readonly bool[] keys = new bool[256];
        private readonly bool[] pressed = new bool[256];
        private readonly bool[] mousePressed = new bool[3];

        public bool Closed => false;
        public bool Focused => true;
        public (int Width, int Height) ClientSize => (640, 480);
        public bool[] ScanKeys => keys;
        public bool[] ScanPressed => pressed;
        public int MouseX => -1;
        public int MouseY => -1;
        public bool LeftButton => false;
        public bool RightButton => false;
        public bool MiddleButton => false;
        public bool[] MousePressed => mousePressed;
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

    public static string Run()
    {
        var legacy = ControlBindings.Parse(new byte[64]);
        InitialAttachmentAndReconnect(legacy);
        StablePollingAndDisconnect(legacy);
        FocusResume(legacy);
        ProfileThresholdChanges(legacy);
        KeyboardAndTouchRemainAvailable(legacy);
        NavigationHandoff(legacy);
        return "Gamepad rearm: attach, reconnect, focus, thresholds and independent inputs passed.";
    }

    /// <summary>Check the steady combat poll and distinguish assigned from unused controller slots.</summary>
    private static void StablePollingAndDisconnect(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = pads.Samples[3] = Neutral;
        var window = new Window();
        using var input = new InputRouter(ControlProfile.Defaults(legacy), legacy, pads) { InBattle = true };
        input.Poll(window);
        input.Poll(window);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++) input.Poll(window);
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "Steady gamepad polling allocated memory.");

        pads.Samples[3] = default;
        input.Poll(window);
        Check(!input.FocusPauseRequested, "An unused pad paused combat.");
        pads.Samples[0] = default;
        input.Poll(window);
        Check(input.FocusPauseRequested, "Disconnecting the player's pad did not pause combat.");
    }

    /// <summary>A world step or an unused dialogue axis must never move a freshly opened menu.</summary>
    private static void NavigationHandoff(ControlBindings legacy)
    {
        var pads = new Pads();
        using var input = new InputRouter(ControlProfile.Defaults(legacy), legacy, pads);
        int tick = 0;
        void Send(PadSample sample)
        {
            pads.Samples[0] = sample;
            Poll(input, tick++);
        }

        Send(Neutral);
        var right = Neutral with { LX = 30000 };
        var confirm = Neutral with { Buttons = (ushort)GamepadButtons.A };
        Send(right);
        Check(input.WorldInput.Held(0, WorldAction.Right), "World missed the stick.");
        Send(Neutral);
        Send(confirm);
        Check(input.WorldInput.Press(0, WorldAction.Confirm), "World menu did not open.");
        input.SetNavigationScope(0, 1, false);
        Send(Neutral);
        Check(!input.MenuInput.Menu(MenuAction.Right), "Released world direction moved the menu.");

        input.SetNavigationScope(-1, -1, true);
        Send(right);
        input.SetNavigationScope(0, 5, false);
        Poll(input, tick += 1000);
        Check(!input.MenuInput.Menu(MenuAction.Right, true), "A held dialogue direction repeated in the inn.");
        Send(Neutral);
        Send(right);
        Send(Neutral);
        Check(input.MenuInput.Menu(MenuAction.Right) && !input.MenuInput.Menu(MenuAction.Right),
            "Fresh menu direction must arrive exactly once.");
        for (int i = 0; i < 2; i++)
        {
            Send(confirm);
            Send(Neutral);
            input.SetNavigationScope(0, 5, false);
        }
        Check(input.MenuInput.Menu(MenuAction.Confirm) && input.MenuInput.Menu(MenuAction.Confirm)
            && !input.MenuInput.Menu(MenuAction.Confirm), "Repeated pumps merged two quick confirmations.");
    }

    private static void InitialAttachmentAndReconnect(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);
        var profile = ControlProfile.Defaults(legacy);
        using var input = new InputRouter(profile, legacy, pads);
        int sourceChanges = 0;
        input.InputSourceChanged += _ => sourceChanges++;
        Poll(input, 0);
        Check(input.Connected(0), "A held first sample lost physical connection state.");
        Check(!input.CombatInput.Press(0, CombatAction.Attack) && !input.CombatInput.Held(0, CombatAction.Attack), "A held first sample bypassed neutral rearm.");
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard && sourceChanges == 0, "A held first sample changed the activity hint.");

        pads.Samples[0] = Neutral;
        Poll(input, 1);
        pads.Samples[0] = ButtonX;
        Poll(input, 2);
        Check(input.CombatInput.Press(0, CombatAction.Attack), "A fresh press after first-attach neutral did not work.");
        Check(input.CurrentInputSource is { Kind: InputSourceKind.Gamepad, Identity: 0 } && sourceChanges == 1, "A fresh press after attach did not update the pad hint.");

        var reconnectPads = new Pads();
        reconnectPads.Samples[0] = Neutral;
        reconnectPads.Samples[1] = Neutral;
        using var reconnect = new InputRouter(ControlProfile.Defaults(legacy), legacy, reconnectPads);
        Poll(reconnect, 0);
        reconnectPads.Samples[0] = default;
        reconnectPads.Samples[1] = ButtonX;
        Poll(reconnect, 1);
        Check(!reconnect.Connected(0) && reconnect.Connected(1), "Reconnect setup changed physical connection states.");
        Check(reconnect.CombatInput.Press(1, CombatAction.Attack), "Disconnecting one pad blocked a different controller.");

        reconnectPads.Samples[0] = ButtonX;
        reconnectPads.Samples[1] = Neutral;
        Poll(reconnect, 1600);
        Check(reconnect.Connected(0), "A suppressed reconnect was reported as physically disconnected.");
        Check(!reconnect.CombatInput.Press(0, CombatAction.Attack), "A held reconnect created an action edge.");
        reconnectPads.Samples[0] = Neutral;
        Poll(reconnect, 1601);
        reconnectPads.Samples[0] = ButtonX;
        Poll(reconnect, 1602);
        Check(reconnect.CombatInput.Press(0, CombatAction.Attack), "A fresh press after reconnect neutral did not work.");
    }

    private static void FocusResume(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = Neutral;
        pads.Samples[1] = Neutral;
        var profile = ControlProfile.Defaults(legacy);
        using var input = new InputRouter(profile, legacy, pads);
        bool[] keys = new bool[256], pressed = new bool[256], mouse = new bool[3];
        Poll(input, 0, keys, true);
        keys[30] = true;
        Poll(input, 1, keys, true);
        Check(input.WorldInput.Press(0, WorldAction.Left), "Keyboard focus-test setup failed.");
        keys[30] = false;
        Poll(input, 2, keys, true);
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "Keyboard activity did not select its hint.");

        pads.Samples[0] = ButtonX;
        pads.Samples[1] = ButtonX;
        Poll(input, 3, keys, false, pressed, mouse);
        Poll(input, 4, keys, true, pressed, mouse);
        Check(input.Connected(0) && input.Connected(1), "Focus rearm changed physical connection states.");
        Check(!input.CombatInput.Press(0, CombatAction.Attack) && !input.CombatInput.Press(1, CombatAction.Attack), "Held pads became active on focus regain.");
        Poll(input, 5, keys, true, pressed, mouse);
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "Held pads changed the activity hint while waiting for neutral.");

        pads.Samples[0] = Neutral;
        pads.Samples[1] = Neutral;
        Poll(input, 6, keys, true, pressed, mouse);
        pads.Samples[1] = ButtonX;
        Poll(input, 7, keys, true, pressed, mouse);
        Check(input.CombatInput.Press(1, CombatAction.Attack), "Controller one did not rearm after focus neutral.");
        pads.Samples[0] = ButtonX;
        Poll(input, 8, keys, true, pressed, mouse);
        Check(input.CombatInput.Press(0, CombatAction.Attack), "Controller zero did not rearm after focus neutral.");
    }

    private static void ProfileThresholdChanges(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = Neutral;
        var profile = ControlProfile.Defaults(legacy);
        using var input = new InputRouter(profile, legacy, pads);
        Poll(input, 0);
        pads.Samples[0] = default;
        Poll(input, 1);
        pads.Samples[0] = new(true, 0, 50, 0, 11000, 0, 0, 0);
        Poll(input, 1600);
        Check(!input.WorldInput.Held(0, WorldAction.Right) && !input.CombatInput.Held(0, CombatAction.Run), "Held axis or trigger bypassed reconnect rearm.");

        profile.DeadZone = 12000;
        profile.TriggerThreshold = 60;
        Poll(input, 1601);
        Check(!input.WorldInput.Held(0, WorldAction.Right) && !input.CombatInput.Held(0, CombatAction.Run), "Rearm ignored the updated dead zone or trigger threshold.");
        pads.Samples[0] = new(true, 0, 70, 0, 13000, 0, 0, 0);
        Poll(input, 1602);
        Check(input.WorldInput.Held(0, WorldAction.Right) && input.CombatInput.Held(0, CombatAction.Run), "Fresh axis and trigger activity failed under updated thresholds.");
    }

    private static void KeyboardAndTouchRemainAvailable(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = ButtonX;
        using var input = new InputRouter(ControlProfile.Defaults(legacy), legacy, pads);
        input.SetMobileContext(9, MobileOverlayKind.Navigation);
        var window = new Window();
        window.ScanKeys[30] = true;
        window.SubmitTouchState(new(9, 0, 0, MobileTouchButtons.Up));
        input.Poll(window);
        Check(input.Connected(0), "The pad was disconnected while its held input was rearming.");
        Check(input.WorldInput.Press(0, WorldAction.Left), "Gamepad rearm consumed a keyboard edge.");
        Check(input.WorldInput.Press(0, WorldAction.Up), "Gamepad rearm consumed a touch edge.");
    }

    private static void Poll(InputRouter input, long now, bool[]? keys = null, bool focused = true, bool[]? pressed = null, bool[]? mouse = null) =>
        input.Poll(keys ?? new bool[256], pressed ?? new bool[256], mouse ?? new bool[3], focused, now);

    private static PadSample Neutral => new(true, 0, 0, 0, 0, 0, 0, 0);
    private static PadSample ButtonX => new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Gamepad rearm: {message}");
    }
}
