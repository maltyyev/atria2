using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Presentation;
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
    public static void CheckSurfaceLoss(bool onDemand = false)
    {
        var window = new MobileWindow();
        using var presenter = new MobilePresenter { WaitBudgetMilliseconds = () => 0 };
#if ATRIA_FRAME_STATS
        if (onDemand) presenter.BeginCombatTransfer(true);
#endif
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
#if ATRIA_FRAME_STATS
        if (onDemand)
        {
            for (int i = 0; i < pixels.Length; i++) pixels[i] = unchecked((ushort)i);
            frames.Overlay = target => target[0] = 123;
            combat.Present(pixels);
            combat.Present(pixels);
            Array.Clear(pixels);
            int latest = presenter.CopyFrame(copy, out _, out _, first + 1);
            Check(latest == first + 3, "Did not acquire the latest complete step.");
            for (int i = 0; i < copy.Length; i++)
                Check(copy[i] == Atria.Core.Presentation.Sprites.SpriteRaster.ToBgra32(i == 0 ? (ushort)123 : unchecked((ushort)i)),
                    "The display lost a color or the overlay.");
            copy[1] = 7;
            Check(presenter.CopyFrame(copy, out _, out _, latest) == latest && copy[1] == 7, "Duplicate conversion.");
            Check(presenter.CopyFrame(copy, out _, out _) == latest && copy[1] != 7, "Failed full refresh.");
            Check(presenter.CopyFrame(copy.AsSpan(1), out _, out _) == -1, "Accepted a short destination.");
            frames.Overlay = null;
            frames.Present();
            Check(presenter.CopyFrame(copy, out _, out _) == latest + 1 && copy[0] != copy[123],
                "Returning to normal BGRA used the pending overlay.");
            first = latest;
            presenter.WaitBudgetMilliseconds = null;
        }
#endif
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
                $"First published image did not match {button} ({sequence} -> {next}, {elapsed} ms).");
            Console.WriteLine($"Menu {button}: copied changed image {sequence} -> {next} after {elapsed} ms.");
            sequence = next;
        }
    }

#if ATRIA_FRAME_STATS
    // The producer may replace unread publications while the single reader expands a claimed slot.
    public static void CheckConcurrentTransfer()
    {
        using var presenter = new MobilePresenter { WaitBudgetMilliseconds = () => 0 };
        presenter.BeginCombatTransfer(true);
        const int last = 120;
        var copy = new uint[640 * 480];
        using var reading = new ManualResetEventSlim();
        var producer = Task.Run(() =>
        {
            var pixels = new ushort[copy.Length];
            for (ushort i = 1; i <= last; i++)
            {
                Array.Fill(pixels, i);
                Check(presenter.TryPublishCombat565(pixels), "Missed the B transfer path.");
                if (i == 1) Check(reading.Wait(5000), "Reader did not start.");
            }
        });
        int previous = 0;
        long start = Environment.TickCount64;
        while (previous < last && Environment.TickCount64 - start < 10000)
        {
            int next = presenter.CopyFrame(copy, out _, out _, previous);
            if (next == previous) { Thread.Yield(); continue; }
            reading.Set();
            uint expected = Atria.Core.Presentation.Sprites.SpriteRaster.ToBgra32((ushort)next);
            Check(next > previous && !copy.AsSpan().ContainsAnyExcept(expected), "Torn or stale B frame.");
            previous = next;
        }
        producer.GetAwaiter().GetResult();
        Check(previous == last, "The final publication was lost.");
    }

    /// <summary>Drive the actual diagnostic menu and two unmodified 75 s rounds using a simulated display.</summary>
    public static void CompareTransfer(MobileWindow window, MobilePresenter frames, uint[] pixels, Task game)
    {
        int previous = 0;
        ulong context = 0;
        string? label = null;
        void WaitFor(string scene, int timeoutMs, string? previousLabel = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long poll = 0;
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                if (game.IsCompleted) throw new InvalidOperationException("Game ended during transfer check.", game.Exception);
                int sequence = frames.CopyFrame(pixels, out _, out _, previous);
                if (sequence > 0) previous = sequence;
                if (poll % 6 == 0)
                {
                    using var json = System.Text.Json.JsonDocument.Parse(CopySnapshot(window));
                    var ui = json.RootElement;
                    if (ui.GetProperty("scene").GetString() == scene)
                    {
                        context = ui.GetProperty("contextId").GetUInt64();
                        label = ui.TryGetProperty("combatModeLabel", out var mode) ? mode.GetString() : null;
                        if (previousLabel == null || label != null && label != previousLabel) return;
                    }
                }
                poll = Math.Max(poll + 1, clock.ElapsedMilliseconds * 60 / 1000);
                int wait = (int)(poll * 1000 / 60 - clock.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
            }
            throw new TimeoutException($"No {scene} transition after {timeoutMs} ms.");
        }

        WaitFor("main", 3000);
        string? original = label;
        for (int mode = 0; mode < 3; mode++)
        {
            window.SubmitUiCommand(new(context, MobileUiAction.Activate, "diagnostic.combatMode"));
            WaitFor("main", 3000, label);
            if (mode == 2) break;
            Check(label?.Contains("80") == true, "B must retain the 80 Hz target.");
            window.SubmitUiCommand(new(context, MobileUiAction.Activate, "diagnostic.benchmark"));
            WaitFor("benchmark", 15000);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            WaitFor("main", 100000);
            Check(timer.ElapsedMilliseconds >= 73000, "Timed benchmark was interrupted.");
        }
        Check(original != null && label == original, "Failed to restore default combat.");
    }
#endif

    private static byte[] CopySnapshot(MobileWindow window)
    {
        // The scene can change between measuring and copying the snapshot.
        byte[] json = new byte[window.CopyUiSnapshot([])];
        int count;
        while ((count = window.CopyUiSnapshot(json)) > json.Length) json = new byte[count];
        Check(count > 0, "Missing UI snapshot.");
        return count == json.Length ? json : json[..count];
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
    private sealed class Response : ICombatResponseTrace
    {
        public int Last, Count;
        public void Published(int sequence, long time) => Last = sequence;
        public bool Acquired(int sequence, long pollStart)
        {
            Count++;
            return sequence == Last && pollStart == 123;
        }
    }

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
            var response = new Response();
            frames.ResponseTrace = response;
            frames.ObserveStep(new("world", 20, 24, null, true, true, 1));
            frames.Present(pixels);
            int second = frames.CopyFrame(pixels, out _, out _, first, 123);
            Check(frames.TraceResponse && response.Count == 1, "Missing combat trace on acquired frame.");
            Check(frames.TraceCopy, "Missing Metal report for a newly sampled frame.");
            frames.CopyFrame(pixels, out _, out _, second);
            Check(!frames.TraceResponse && response.Count == 1, "Duplicate combat trace on repeated frame.");
            frames.ResponseTrace = null;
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
