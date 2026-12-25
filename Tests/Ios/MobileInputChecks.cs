using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Dialogue;
using Atria.Core.Persistence.Controls;
using Atria.Core.Resources;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;
using Atria.Platforms.Ios;

namespace Tests.Ios;

public static class MobileInputChecks
{
    public static void CheckSurfaceLoss()
    {
        var window = new MobileWindow();
        using var presenter = new MobilePresenter { WaitBudgetMilliseconds = () => 0 };
        var frames = new NativeDialogueFrameHost(window, presenter, ControlBindings.Parse(new byte[64]),
            new ScanCodeEdges(), new ModalFrameGate(new MonotonicModalClock(), 0),
            (_, _) => { }, _ => { }, _ => false, [], () => 0);
        int music = 0, checks = 0;
        using var combat = new NativeCombatPresentationHost(window, frames, 1, () => music++, () =>
        {
            // A quick suspend/resume can land just as the focus check completes.
            if (++checks == 2)
            {
                window.SetSurface(640, 480, false);
                window.SetSurface(640, 480, true);
            }
            Check(checks < 6, "Focus retry did not pump the pending resume.");
        });
        var pixels = new ushort[640 * 480];
        var copy = new uint[pixels.Length];
        combat.PumpEventsAndMusic();
        combat.Present(pixels);
        int first = presenter.CopyFrame(copy, out _, out _);
        Check(first > 0, "Missing initial combat image.");

        // Build 41 failed here when iOS suspended a fight between simulation and presentation.
        window.SetSurface(640, 480, false);
        combat.Present(pixels);
        int custom = 0;
        frames.PresentCustomFrame = () => { custom++; return true; };
        frames.Present();
        Check(custom == 0 && presenter.CopyFrame(copy, out _, out _) == first, "Published an inactive frame.");
        window.SetSurface(640, 480, true);
        Check(!combat.RefreshFrozenInput().Ready && combat.RefreshFrozenInput().Ready, "Lost the focus boundary.");
        combat.PumpEventsAndMusic();
        Check(window.Focused && music == 2, "Combat advanced while inactive or duplicated a music update.");

        frames.PresentCustomFrame = () => { window.SetSurface(0, 0, true); return false; };
        frames.Present();
        Check(presenter.CopyFrame(copy, out _, out _) == first, "Published a minimized frame.");
        frames.PresentCustomFrame = null;
        window.SetSurface(640, 480, true);
        pixels[0] = ushort.MaxValue;
        combat.Present(pixels);
        Check(presenter.CopyFrame(copy, out _, out _) == first + 1 && copy[0] != copy[1], "No fresh image after resume.");
        window.RequestClose();
        frames.Present();
        Check(presenter.CopyFrame(copy, out _, out _) == first + 1, "Published a closed frame.");
        try { combat.PumpEventsAndMusic(); }
        catch (OperationCanceledException) when (window.Closed) { return; }
        throw new InvalidOperationException("Closing combat did not cancel the session.");
    }

    /// <summary>Drive the real menu without a display callback and check the first changed raster in both directions.</summary>
    public static void CheckMenuFrames(MobileWindow window, MobilePresenter frames, uint[] pixels, int sequence)
    {
        using var snapshot = System.Text.Json.JsonDocument.Parse(CopySnapshot(window));
        Check(snapshot.RootElement.GetProperty("scene").GetString() == "main", "Cold start did not reach main.");
        uint[] original = pixels.ToArray();
        var neutral = new PadSample(true, 0, 0, 0, 0, 0, 0, 0);
        foreach (var button in new[] { GamepadButtons.DpadDown, GamepadButtons.DpadUp })
        {
            long start = Environment.TickCount64;
            window.SubmitPad(0, neutral with { Buttons = (ushort)button });
            window.SubmitPad(0, neutral);
            int next = sequence;
            while (next == sequence && Environment.TickCount64 - start < 3000)
            {
                Thread.Sleep(16);
                next = frames.CopyFrame(pixels, out _, out _, sequence);
            }
            long elapsed = Environment.TickCount64 - start;
            Check(next > sequence && pixels.AsSpan().SequenceEqual(original) == (button == GamepadButtons.DpadUp),
                $"First published image did not match {button}.");
            Console.WriteLine($"Menu {button}: copied changed image {sequence} -> {next} after {elapsed} ms.");
            sequence = next;
        }
    }

    private static byte[] CopySnapshot(MobileWindow window)
    {
        byte[] json = new byte[window.CopyUiSnapshot([])];
        Check(json.Length > 0 && window.CopyUiSnapshot(json) == json.Length, "Missing cold-start UI snapshot.");
        return json;
    }

    public static string RunContextHandoff()
    {
        CheckCapturedEdges();
        var bindings = ControlBindings.Parse(new byte[64]);
        var window = new MobileWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, window);

        router.SetMobileContext(1, MobileOverlayKind.Navigation, directionsAreMenu: true);
        window.PublishUiSnapshot(Snapshot(1, 1));
        window.SubmitTouchState(new(1, 0, 0, MobileTouchButtons.A));
        router.Poll(window);
        Check(router.MenuInput.Menu(MenuAction.Confirm), "Initial-context A did not reach Core.");

        // Match GameSession: Core switches context before publishing the new snapshot.
        router.SetMobileContext(2, MobileOverlayKind.Navigation, directionsAreMenu: true);
        window.PublishUiSnapshot(Snapshot(2, 2));
        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.None)); // Swift's reset sample.
        router.Poll(window);

        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.A));
        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.None));
        router.Poll(window);
        Check(router.MenuInput.Menu(MenuAction.Confirm), "First fresh A press after a context change was lost.");

        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.A));
        router.Poll(window);
        Check(router.MenuInput.Menu(MenuAction.Confirm), "A did not rearm after a release.");
        router.Poll(window);
        Check(!router.MenuInput.Menu(MenuAction.Confirm), "A repeated while the contact stayed held.");

        router.SetMobileContext(3, MobileOverlayKind.Navigation, directionsAreMenu: false);
        window.PublishUiSnapshot(Snapshot(3, 3));
        window.SubmitTouchState(new(3, 0, 0, MobileTouchButtons.Right));
        window.SubmitTouchState(new(3, 0, 0, MobileTouchButtons.None));
        window.SubmitTouchState(new(3, 0, 0, MobileTouchButtons.Right));
        window.SubmitTouchState(new(3, 0, 0, MobileTouchButtons.None));
        router.Poll(window);
        Check(router.WorldInput.Press(0, WorldAction.Right)
            && router.WorldInput.Press(0, WorldAction.Right)
            && !router.WorldInput.Press(0, WorldAction.Right),
            "Two rapid world-direction taps were not preserved as separate one-shot actions.");

        // No presenter or Metal requests. Alternate physical and touch confirmation bursts.
        router.SetMobileContext(4, MobileOverlayKind.Navigation, directionsAreMenu: true);
        window.PublishUiSnapshot(Snapshot(4, 4));
        var neutral = new PadSample(true, 0, 0, 0, 0, 0, 0, 0);
        window.SubmitPad(0, neutral);
        router.Poll(window);
        foreach (bool physical in new[] { true, false, true })
        {
            for (int i = 0; i < 8; i++)
            {
                if (physical)
                {
                    window.SubmitPad(0, neutral with { Buttons = (ushort)GamepadButtons.A });
                    window.SubmitPad(0, neutral);
                }
                else
                {
                    window.SubmitTouchActivity(0);
                    window.SubmitTouchState(new(4, 0, 0, MobileTouchButtons.A));
                    window.SubmitTouchState(new(4, 0, 0, MobileTouchButtons.None));
                }
            }
            router.Poll(window);
            Check(router.CurrentInputSource.Kind == (physical ? InputSourceKind.Gamepad : InputSourceKind.Touch),
                "The active device did not follow the confirmation burst.");
            for (int i = 0; i < 8; i++)
                Check(router.MenuInput.Menu(MenuAction.Confirm), "Lost confirmation before display request.");
            Check(!router.MenuInput.Menu(MenuAction.Confirm), "Extra confirmation after release.");
        }
        return "Mobile handoff PASS: fresh press, held direction, rapid world taps, 24 pad/touch/pad confirmations without rendering.";
    }

    /// <summary>Drive all events before polling, as happens during a long frame or a paused renderer.</summary>
    public static void CheckCapturedEdges()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var window = new MobileWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, window);
        window.SetSurface(1280, 720, false);
        window.Pump();
        router.Poll(window);
        window.SetSurface(1280, 720, true);
        window.Pump();
        router.Poll(window);
        Check(!router.FocusPauseRequested, "First activation opened the pause menu.");

        for (int i = 0; i < 2; i++)
        {
            window.SubmitKey(28, true);
            window.SubmitKey(28, true);
            window.SubmitKey(28, false);
        }
        window.Pump();
        router.Poll(window);
        Check(router.MenuInput.Menu(MenuAction.Confirm) && router.MenuInput.Menu(MenuAction.Confirm)
            && !router.MenuInput.Menu(MenuAction.Confirm), "Keyboard taps merged or repeated.");

        var released = new PadSample(true, 0, 0, 0, 0, 0, 0, 0);
        window.SubmitPad(0, released);
        for (int i = 0; i < 2; i++)
        {
            window.SubmitPad(0, released with { Buttons = (ushort)GamepadButtons.X });
            window.SubmitPad(0, released);
        }
        long captured = Environment.TickCount64;
        window.Pump();
        router.Poll(window);
        Check(router.CombatInput.Press(0, CombatAction.Attack) && router.LastCommandTime <= captured
            && router.CombatInput.Press(0, CombatAction.Attack) && !router.CombatInput.Press(0, CombatAction.Attack)
            && !router.CombatInput.Held(0, CombatAction.Attack), "Two controller taps must arrive once each, released.");
        window.SubmitKey(28, true);
        window.Pump();
        router.Poll(window);
        router.Clear();
        window.SubmitKey(28, false);
        window.SubmitKey(28, true);
        window.Pump();
        router.Poll(window);
        Check(router.MenuInput.Menu(MenuAction.Confirm) && !router.MenuInput.Menu(MenuAction.Confirm),
            "A new press after a context reset was blocked.");
        window.SetSurface(1280, 720, false);
        window.Pump();
        router.Poll(window);
        Check(router.FocusPauseRequested, "Real focus loss did not request a pause.");
    }

#if ATRIA_FRAME_STATS
    /// <summary>A cached frame must not acknowledge a command. The next newly copied frame owns it.</summary>
    public static void CheckFrameCorrelation()
    {
        using var frames = new MobilePresenter { WaitBudgetMilliseconds = () => 0 };
        frames.SetFrameSize(1, 1);
        uint[] pixels = [0];
        var token = new object();
        var previous = Console.Out;
        using var log = new StringWriter();
        try
        {
            Console.SetOut(log);
            frames.PresentCached(pixels, token);
            int first = frames.CopyFrame(pixels, out _, out _);
            frames.ObserveStep(new("world", 12, 16,
                new(42, InputSourceKind.Gamepad, "Down", true, 3, 3, 9, 14, 15, "movement"), false, false, 0));
            frames.PresentCached(pixels, token);
            frames.CopyFrame(pixels, out _, out _, first);
            Check(!frames.TraceCopy, "Cached frame requested a Metal report.");
            frames.ObserveStep(new("world", 20, 24, null, true, true, 1));
            frames.Present(pixels);
            int second = frames.CopyFrame(pixels, out _, out _, first);
            Check(frames.TraceCopy, "Missing Metal report for a newly sampled frame.");
            frames.CopyFrame(pixels, out _, out _, second);
            Check(!frames.TraceCopy, "Repeated Metal report for one sample.");
            frames.Present(pixels);
            string trace = log.ToString();
            Check(trace.Contains("from=1 to=2") && trace.Contains("cached=1")
                && trace.Contains("inputMs=9 actionMs=14 id=42 device=Gamepad action=Down read=held")
                && trace.Contains("captureContext=3 readContext=3 change=movement changedMs=15")
                && trace.Contains("autosave=True collections=1"),
                "Timing lost a cached update or attributed it to an old frame.");

            // A different scene cannot inherit a cached command. Report an old read even inside the sampling interval.
            frames.ObserveStep(new("world", 25, 26,
                new(43, InputSourceKind.Gamepad, "Right", false, 3, 3, 24, 25), false, false, 0));
            frames.ObserveStep(new("dialogue", 27, 28, null, false, false, 0));
            frames.Present(pixels);
            int third = frames.CopyFrame(pixels, out _, out _, second);
            frames.ObserveStep(new("dialogue", 160, 162,
                new(44, InputSourceKind.Touch, "Confirm", false, 4, 4, 30, 160, 161, "completed"), false, false, 0));
            frames.Present(pixels);
            frames.CopyFrame(pixels, out _, out _, third);
            Check(frames.TraceCopy, "Aged command lost to ordinary rate limiting.");
            frames.Present(pixels);
            trace = log.ToString();
            Check(!trace.Contains("id=43 ") && trace.Contains("scene=dialogue")
                && trace.Contains("id=44 device=Touch action=Confirm read=edge")
                && trace.Contains("change=completed changedMs=161"), "Incorrect dialogue attribution.");

            // These steps can fall inside the normal 250 ms sampling window.
            int previousFrame = frames.CopyFrame(pixels, out _, out _, third);
            foreach (var (device, change) in new[] { (InputSourceKind.Gamepad, "selection"),
                (InputSourceKind.Gamepad, "quantity"), (InputSourceKind.Touch, "quantity") })
            {
                frames.ObserveStep(new("shop", 170, 172,
                    new(45 + previousFrame, device, "MenuUp", false, 5, 5, 169, 170, 171, change), false, false, 0));
                pixels[0]++;
                frames.Present(pixels);
                uint[] copy = [0];
                previousFrame = frames.CopyFrame(copy, out _, out _, previousFrame);
                Check(frames.TraceCopy && copy[0] == pixels[0], "Missed a changed quantity or device switch.");
            }
        }
        finally { Console.SetOut(previous); }
    }
#endif

    private static MobileUiSnapshot Snapshot(ulong context, ulong revision) => new(
        context,
        revision,
        "dialogue",
        MobileOverlayKind.Navigation,
        false,
        new("up", "down", "left", "right", "confirm", "back", "attack", "jump", "modifier", "language", "movement", "profiles"));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
