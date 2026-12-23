using System.Buffers.Binary;
using System.Text;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Dialogue;
using Atria.Core.Game.Menu;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Persistence.Controls;
using Atria.Core.Presentation;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Dialogue;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Resources.Audio;
using Atria.Core.Resources.Sprites;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;
using Atria.Platforms.Windows.Win32;
using Tests.Core;
using Tests.Core.Combat;
using Tests.Core.Script;
using Tests.Windows.Combat;
using Tests.Windows.Menu;

namespace Tests.Windows.Controls;

public static class ControlRedesignTests
{
    private static void Check(bool value, string message)
    {
        if (!value)
        {
            throw new Exception("Controls: " + message);
        }
    }

    private static int I(object b, int at) => LegacyActorFixture.ReadInt32LittleEndian(b.FixtureSpan(at));
    private static void W(object b, int at, int v) => LegacyActorFixture.WriteInt32LittleEndian(b.FixtureSpan(at), v);
    private sealed class Pads : IGamepadDevice
    {
        public PadSample[] Samples = new PadSample[4];
        public int Rumbles;
        public PadSample Read(int slot) => Samples[slot];
        public void Vibrate(int slot, ushort left, ushort right)
        {
            if (left + right > 0)
            {
                Rumbles++;
            }
        }
    }

    private sealed class Window : IGameWindow, IInputActivitySource, IMobileUiChannel
    {
        private readonly Queue<MobileTouchState> mobileTouches = new();
        private readonly Queue<MobileUiCommand> mobileCommands = new();
        private MobileTouchState lastMobileTouch;
        private ulong uiRevision, uiContextId;

        public bool Closed { get; set; }
        public bool Focused { get; set; } = true;
        public (int Width, int Height) ClientSize { get; set; } = (640, 480);
        public bool[] ScanKeys { get; } = new bool[256];
        public bool[] ScanPressed { get; } = new bool[256];
        public int MouseX { get; set; } = 100;
        public int MouseY { get; set; } = 100;
        public bool LeftButton { get; set; }
        public bool RightButton { get; set; }
        public bool MiddleButton { get; set; }
        public bool[] MousePressed { get; } = new bool[3];
        public int MouseWheelDelta { get; set; }
        public uint InputClockMilliseconds => 0;
        public InputActivity LastInputActivity { get; set; }
        public ulong UiRevision => uiRevision;
        public ulong UiContextId => uiContextId;
        public void Pump() { }
        public bool TryDequeueScanInput(out TimestampedScanInput input) { input = default; return false; }
        public string TakeTextInput() => "";
        public void RequestClose() => Closed = true;
        public int CopyUiSnapshot(Span<byte> destination) => 0;
        public void PublishUiSnapshot(MobileUiSnapshot snapshot)
        {
            if (uiContextId != snapshot.ContextId)
            {
                mobileTouches.Clear();
                mobileCommands.Clear();
                lastMobileTouch = new(snapshot.ContextId, 0, 0, MobileTouchButtons.None);
            }
            uiContextId = snapshot.ContextId;
            uiRevision = snapshot.Revision;
        }
        public void SubmitUiCommand(MobileUiCommand command) => mobileCommands.Enqueue(command);
        public bool TryDequeueUiCommand(out MobileUiCommand command) => mobileCommands.TryDequeue(out command);
        public void SubmitTouchState(MobileTouchState state)
        {
            if (!Focused || state.ContextId != uiContextId || state == lastMobileTouch) return;
            mobileTouches.Enqueue(state);
            lastMobileTouch = state;
        }
        public bool TryDequeueTouchState(out MobileTouchState state) => mobileTouches.TryDequeue(out state);
    }

    private sealed class TestModalClock : IModalClock
    {
        public uint Milliseconds => 0;
        public void Yield() { }
    }

    private sealed class TestPresenter : IFramePresenter
    {
        public void Resize(int width, int height) { }
        public void SetFrameSize(int width, int height) { }
        public void Present(ReadOnlySpan<uint> pixels) { }
    }

    private sealed class Effects : ICombatControlEffects
    {
        public bool GlobalEffectBusy => false;

        public void PlaySound(int id)
        {
        }

        public void SpawnActorParticle(int actor, int id, uint now)
        {
        }

        public void ApplyFrameEffect(int actor, int id, int argument, uint now)
        {
        }

        public void ShowConsumedItemNotice(int id, uint now)
        {
        }

        public void ShowRankNotice(int rank, uint now)
        {
        }
    }

    /// <summary>Expose one snapshot per sample and signal only after all three have reached the adapter.</summary>
    private sealed class ScriptedPads : IGamepadDevice
    {
        public volatile bool Complete;
        private int reads;
        public PadSample Read(int slot)
        {
            if (slot != 0) return default;
            if (++reads >= 4) Complete = true;
            return new PadSample(true, reads == 2 ? (ushort)GamepadButtons.X : (ushort)0, 0, 0, 0, 0, 0, 0);
        }

        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    private sealed class TimedPads : IGamepadDevice
    {
        public readonly long[] Times = new long[401];
        public volatile bool Complete;
        private int count;

        public PadSample Read(int slot)
        {
            if (slot != 0) return default;
            if (!Complete)
            {
                Times[count++] = System.Diagnostics.Stopwatch.GetTimestamp();
                Complete = count == Times.Length;
            }
            // Two short presses separated by neutral while the game thread is idle.
            return new(true, count is 50 or 52 ? (ushort)GamepadButtons.DpadUp : (ushort)0, 0, 0, 0, 0, 0, 0);
        }

        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    /// <summary>Estimate misses before capture for uniformly phased pulses. Never gate CI on host scheduling.</summary>
    public static void MeasurePadSampling()
    {
        var device = new XInputDevice();
        Console.WriteLine($"Connected XInput slots: {Enumerable.Range(0, 4).Count(i => device.Read(i).Connected)}");
        var source = new TimedPads();
        var window = new Window();
        var bindings = ControlBindings.Parse(new byte[64]);
        using var sampled = new Atria.Infrastructure.Input.SampledGamepads(source, window);
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, sampled);
        Check(SpinWait.SpinUntil(() => source.Complete, 15000), "Controller sampling timed out.");
        router.Poll(window);
        Check(router.TownInput.TakeQuantityAdjustment() == 1 && router.TownInput.TakeQuantityAdjustment() == 1
            && router.TownInput.TakeQuantityAdjustment() == 0, "Buffered DPad presses dropped or duplicated.");
        double[] gaps = source.Times.Zip(source.Times.Skip(1),
            (a, b) => System.Diagnostics.Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).Order().ToArray();
        Console.WriteLine($"Synthetic pad: 2/2 delivered. {gaps.Length} intervals, median {gaps[199]:F2} ms, p95 {gaps[379]:F2} ms, max {gaps[^1]:F2} ms.");
        foreach (int width in new[] { 4, 8, 12, 16, 25, 50 })
        {
            double missed = gaps.Sum(gap => Math.Max(0, gap - width)) / gaps.Sum();
            Console.WriteLine($"Estimated miss fraction for {width} ms: {missed:P2}");
        }
    }

    /// <summary>A press and release while the game thread is idle must reach the next step exactly once.</summary>
    private static void CheckSnapshotCapture(ControlBindings legacy)
    {
        var source = new ScriptedPads();
        var window = new Window();
        using var sampled = new Atria.Infrastructure.Input.SampledGamepads(source, window);
        using var router = new InputRouter(ControlProfile.Defaults(legacy), legacy, sampled);
        Check(SpinWait.SpinUntil(() => source.Complete, 3000), "No samples between game ticks.");
        router.Poll(window);
        Check(router.CombatInput.Press(0, CombatAction.Attack) && !router.CombatInput.Press(0, CombatAction.Attack)
            && !router.CombatInput.Held(0, CombatAction.Attack), "Missed short snapshot press.");
    }

    public static string Run(string root)
    {
        var legacy = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(root, "BATTLE.CFG")));
        CheckSnapshotCapture(legacy);
        var profile = ControlProfile.Defaults(legacy);
        var pad = new Pads();
        // Establish a neutral connected sample before checking normal button and axis routing.
        pad.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        using var input = new InputRouter(profile, legacy, pad);
        bool[] keys = new bool[256], pressed = new bool[256];
        bool[] mouse = new bool[3];
        long time = 0;
        void Poll()
        {
            input.Poll(keys, pressed, mouse, true, time++);
            Array.Clear(pressed);
        }

        Poll();
        keys[17] = true;
        Poll();
        Check(input.Held(0, GameAction.Up), "W moves up");
        Check(input.Menu(GameAction.MenuUp), "W menu alias");
        Check(!input.Menu(GameAction.MenuUp), "one physical edge consumed once");
        keys[17] = false;
        Poll();
        keys[36] = true;
        Poll();
        Check(input.Press(0, GameAction.Attack), "J attacks");
        Check(!input.Press(0, GameAction.Attack), "holding cannot queue repeats");
        pressed[36] = true; // A release and repress can occur between physical samples.
        Poll();
        Check(input.Press(0, GameAction.Attack), "timestamped press survives release and repress between polls");
        input.Clear();
        keys[36] = false;
        keys[32] = true;
        Poll();
        keys[36] = true;
        Poll();
        var worldInput = input.WorldInput;
        var combatInput = input.CombatInput;
        bool invalidWorldActionRejected = false;
        try
        {
            worldInput.Press(0, (WorldAction)int.MaxValue);
        }
        catch (ArgumentOutOfRangeException)
        {
            invalidWorldActionRejected = true;
        }
        Check(invalidWorldActionRejected, "invalid world action values fail at the typed context boundary");
        Check(combatInput.Press(0, CombatAction.Attack), "the typed combat context consumes the attack edge");
        Check(!combatInput.Press(0, CombatAction.Attack), "a consumed combat edge cannot be consumed twice");
        Check(input.WorldInput.Held(0, WorldAction.Right), "scene views preserve held movement without a blanket reset");
        keys[32] = false;
        Poll();
        input.Clear();
        Check(!input.Held(0, GameAction.Attack), "held input blocked across context");
        keys[36] = false;
        Poll();
        keys[36] = true;
        Poll();
        Check(input.Press(0, GameAction.Attack), "release rearms blocked key");
        keys[36] = false;
        Poll();
        pressed[36] = true;
        Poll();
        Poll();
        Check(input.Press(0, GameAction.Attack), "short tap retained until logic consumes it");
        input.Poll(keys, pressed, mouse, true, time++, [true, false, false]);
        Poll();
        Check(input.Press(0, GameAction.Attack), "mouse down/up in one pump is retained");
        keys[17] = true;
        Poll();
        Check(input.Menu(GameAction.MenuUp, true), "menu initial edge");
        time += 348;
        Poll();
        Check(!input.Menu(GameAction.MenuUp, true), "menu repeat initial delay");
        time += 2;
        Poll();
        Check(input.Menu(GameAction.MenuUp, true), "menu repeat after delay");
        keys[17] = false;
        Poll();
        pad.Samples[0] = new(true, 0x4000, 0, 0, 9000, 0, 0, 0);
        time = 2000;
        Poll();
        Check(input.Press(0, GameAction.Attack) && input.Held(0, GameAction.Right), "XInput X and right stick threshold");
        Check(!input.Press(1, GameAction.Attack), "pad0 does not control player2");
        pad.Samples[0] = pad.Samples[0] with
        {
            LX = 7000
        };
        Poll();
        Check(input.Held(0, GameAction.Right), "stick hysteresis retains direction");
        pad.Samples[0] = pad.Samples[0] with
        {
            LX = 5000
        };
        Poll();
        Check(!input.Held(0, GameAction.Right), "stick exits deadzone hysteresis");
        input.Rumble(0);
        Check(pad.Rumbles == 1, "bounded optional rumble");
        pad.Samples[0] = default;
        Poll();
        Check(input.FocusPauseRequested && !input.Held(0, GameAction.Attack), "unplug releases and requests pause");
        time += 2000;
        pad.Samples[1] = new(true, 0, 0, 0, 0, 0, 0, 0);
        Poll();
        pad.Samples[1] = new(true, 0x1000, 0, 0, 0, 0, 0, 0);
        Poll();
        Check(input.Press(1, GameAction.Jump) && !input.Press(0, GameAction.Jump), "second gamepad ownership");
        pad.Samples[1] = pad.Samples[1] with
        {
            LX = 16000,
            LY = 16000
        };
        Poll();
        Check(input.Held(1, GameAction.Up) && input.Held(1, GameAction.Right), "independent pad diagonal");
        input.ClearPlayer(0);
        Check(input.Held(1, GameAction.Right), "player1 context clear preserves player2 held input");
        keys[30] = true;
        Poll();
        input.Poll(keys, pressed, mouse, false, time++);
        Check(!input.Held(0, GameAction.Left) && input.FocusPauseRequested, "focus loss clears movement");
        Array.Clear(keys);
        Poll();
        VerifyInputSourceChanges(legacy);
        profile.Players[0].Quick[0][0] = "v:1:32";
        profile.Players[0].Direct["0/p:6"] = [InputBinding.Key(34), default, InputBinding.Pad(15)];
        var decoded = ControlProfileStore.Decode(ControlProfileStore.Encode(profile));
        Check(decoded.Players[0].Quick[0][0] == "v:1:32" && decoded.Players[0].Direct["0/p:6"][2].Code == 15, "explicit AOT-compatible profile schema");
        decoded.Players[1].PadSlot = decoded.Players[0].PadSlot;
        bool rejected = false;
        try
        {
            ControlProfileStore.Decode(ControlProfileStore.Encode(decoded));
        }
        catch (InvalidDataException)
        {
            rejected = true;
        }

        Check(rejected, "duplicate pad ownership rejected");
        pad.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        time += 2000;
        Poll();
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 1
        };
        Poll();
        Check(!input.PressQuick(0, 0), "bare D-pad does not execute quick slot");
        pad.Samples[0] = pad.Samples[0] with
        {
            RightTrigger = 255
        };
        Poll();
        Check(input.PressQuick(0, 0), "RT pressed after held D-pad forms chord");
        Poll();
        Check(!input.PressQuick(0, 0), "held chord fires only once");
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 0
        };
        Poll();
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 1
        };
        Poll();
        Check(input.PressQuick(0, 0), "held RT plus fresh D-pad fires");
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 0,
            RightTrigger = 0
        };
        Poll();
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 1,
            RightTrigger = 255
        };
        Poll();
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 0,
            RightTrigger = 0
        };
        Poll();
        Check(input.PressQuick(0, 0) && !input.PressQuick(0, 0), "short complete chord retained exactly once after release");
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 0,
            RightTrigger = 0
        };
        Poll();
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 1
        };
        Poll();
        Check(input.PressQuick(0, 0, true), "selector assignment needs no RT");
        pad.Samples[0] = pad.Samples[0] with
        {
            Buttons = 0
        };
        Poll();
        keys[2] = true;
        Poll();
        Check(input.PressQuick(0, 0), "keyboard digit needs no modifier");
        keys[2] = false;
        Poll();
        var clock = new MonotonicModalClock();
        clock.Pause();
        uint paused = clock.Milliseconds;
        Thread.Sleep(15);
        Check(clock.Milliseconds == paused, "pause freezes logical time");
        clock.Continue();
        Thread.Sleep(5);
        Check(clock.Milliseconds >= paused + 1, "resume clock");
        var catalog = new MoveCatalog(root);
        var assets = new Dictionary<string, CombatAnimationAssets>();
        int variants = 0, commands = 0;
        var scene = CombatSceneDefinition.Load(root, new(FixedEncounterKind.Scripted, 2));
        var runtime = new CombatSceneRuntime(root, scene, 0);
        byte[] controls = [10, 11, 12, 13, 14, 15, 16, 17];
        for (int party = 0; party < 6; party++)
        {
            for (int form = 1; form <= 5; form++)
            {
                var info = catalog.Info(party, form);
                string name = Encoding.ASCII.GetString(info.AnimationResource.Span);
                if (!assets.TryGetValue(name, out var art))
                {
                    art = CombatAnimationAssets.Load(root, info.AnimationResource.Span);
                    assets.Add(name, art);
                }

                CombatActorImage Actor(int flags = 32, int mode = 6, int jump = 0, int facing = 1)
                {
                    var image = new CombatActorImage();
                    image.Binding = new(0, 0, info, art);
                    image.Animation = new(image.State, image.Binding.Info, art);
                    image.Animation.BeginMotion(0, 100);
                    W(image.State, 0xad, flags);
                    W(image.State, 0xb1, mode);
                    W(image.State, 0xb9, jump);
                    image.State.Facing = unchecked((byte)facing);
                    W(image.State, 0x70, 300);
                    W(image.State, 0x78, 350);
                    W(image.State, 0x178, 2000);
                    W(image.State, 0x17c, 9);
                    W(image.State, 0x170, 100);
                    W(image.State, 0x224, 1);
                    for (int i = 0; i < 6; i++)
                    {
                        W(image.State, 0x208 + 4 * i, -1);
                    }

                    return image;
                }

                for (int v = info.FirstVariation; v < info.VariationEnd; v++)
                {
                    int d = info.Attacks[v].Direction, flags = info.Attacks[v].RequiredFlags;
                    if (d is not (1 or 2 or 3 or 4 or 6 or 7 or 8 or 9))
                    {
                        continue;
                    }

                    Check(catalog.All(party).Any(m => m.Id == $"v:{d}:{flags}"), "catalog covers every directed V row");
                    foreach (int facing in new[]
                    {
                        1,
                        -1
                    }
                    )
                    {
                        var expected = Actor(flags, facing: facing);
                        var actual = Actor(flags, facing: facing);
                        var held = new HashSet<byte>
                        {
                            15
                        };
                        if (d is 1 or 2 or 3)
                        {
                            held.Add(13);
                        }

                        if (d is 7 or 8 or 9)
                        {
                            held.Add(12);
                        }

                        if (d is 1 or 4 or 7)
                        {
                            held.Add(facing == 1 ? (byte)10 : (byte)11);
                        }

                        if (d is 3 or 6 or 9)
                        {
                            held.Add(facing == 1 ? (byte)11 : (byte)10);
                        }

                        CombatManualControl.ContinueAction(expected, controls, new(held.Contains), 500);
                        Check(CombatSemanticControl.Variation(actual, d, flags, 500), "legal direct transition accepted");
                        Check(expected.State.AsSpan().SequenceEqual(actual.State) && expected.Animation!.SequenceIndex == actual.Animation!.SequenceIndex, $"transition parity {party}/{form}/{v}/{facing}");
                        variants++;
                        var invalid = Actor(0);
                        byte[] before = invalid.State.ToArray();
                        Check(!CombatSemanticControl.Variation(invalid, d, flags, 500) && before.AsSpan().SequenceEqual(invalid.State), "reject closed continuation window without mutation");
                        string id = $"v:{d}:{flags}";
                        var quick = Actor(0, 0, facing: facing);
                        var direct = Actor(0, 0, facing: facing);
                        Check(CombatSemanticControl.QuickVariation(quick, id, 500), "quick move starts from rest");
                        int selected = Enumerable.Range(info.FirstVariation, info.VariationEnd - info.FirstVariation)
                            .First(i => info.Attacks[i].Direction == d && info.Attacks[i].RequiredFlags == flags);
                        direct.Animation!.BeginVariation(selected, 500);
                        Check(quick.State.AsSpan().SequenceEqual(direct.State)
                            && quick.Animation!.SequenceIndex == direct.Animation.SequenceIndex,
                            "quick move binds exactly the chosen original variation, without a prelude");
                        foreach (var blocked in new[] { Actor(64, 7), Actor(290, 0, 16), Actor(0, 0) })
                        {
                            if (blocked.State.ActionFlags == 0) blocked.State.Health = 0;
                            byte[] snapshot = blocked.State.ToArray();
                            Check(!CombatSemanticControl.QuickVariation(blocked, id, 501)
                                && snapshot.AsSpan().SequenceEqual(blocked.State), "busy/airborne/dead quick request rejected without mutation");
                        }
                    }
                }

                var airOld = Actor(290, 0, 16);
                var airNew = Actor(290, 0, 16);
                CombatManualControl.ContinueAction(airOld, controls, new(scan => scan == 14), 500);
                CombatSemanticControl.AirAttack(airNew, 500);
                Check(airOld.State.AsSpan().SequenceEqual(airNew.State) && airOld.Animation!.SequenceIndex == airNew.Animation!.SequenceIndex, "aerial attack parity including duplicate rows");
                for (int a = 0; a < info.BasicAttackCount; a++)
                {
                    var attack = Actor(1, 0);
                    attack.Animation!.BeginAttack(a, 500);
                    Check(attack.Animation.SequenceIndex == info.Attacks[a].Animation, "all A sequences resolve");
                }

                var runOld = Actor(1, 2);
                var runNew = Actor(1, 2);
                CombatManualControl.Walk(runOld.State, info, runOld.Animation!, controls, new(scan => scan == 11), 500);
                CombatManualControl.Walk(runNew.State, info, runNew.Animation!, controls, new(scan => scan == 11), 500, true);
                Check(runOld.State.AsSpan().SequenceEqual(runNew.State), "run button preserves native running speed and timing");
                CombatManualControl.Attack(runOld.State, info, runOld.Animation!, 600);
                CombatManualControl.Attack(runNew.State, info, runNew.Animation!, 600);
                Check(runOld.State.AsSpan().SequenceEqual(runNew.State) && runOld.Animation!.SequenceIndex == runNew.Animation!.SequenceIndex, "running attack parity");
                for (int p = 0; p < info.Commands.Count; p++)
                {
                    var command = info.Commands[p];
                    int cat = command.Category;
                    if (cat == 0)
                    {
                        continue;
                    }

                    string id = "p:" + command.Icon;
                    Check(catalog.All(party).Any(m => m.Id == id), "catalog covers P row");
                    var old = Actor(1, 0);
                    var modern = Actor(1, 0);
                    int first = p;
                    while (first > 0 && info.Commands[first - 1].Category == cat)
                    {
                        first--;
                    }

                    W(old.State, 0x2c, cat);
                    W(old.State, 0x34, p - first);
                    W(old.State, 0x30, 0);
                    CombatManualControl.ExecuteCommand(runtime, old, new GameState(), 500, false, _ =>
                    {
                    }, _ =>
                    {
                    }, _ =>
                    {
                    });
                    Check(CombatSemanticControl.Execute(id, runtime, modern, new GameState(), 500, false, _ =>
                    {
                    }, _ =>
                    {
                    }, _ =>
                    {
                    }), "legal MP command fires");
                    Check(old.State.AsSpan().SequenceEqual(modern.State) && old.Animation!.SequenceIndex == modern.Animation!.SequenceIndex, "MP command parity " + id);
                    commands++;
                    var locked = Actor(1, 0);
                    W(locked.State, 0x17c, 0);
                    byte[] before = locked.State.ToArray();
                    Check(!CombatSemanticControl.Execute(id, runtime, locked, new GameState(), 500, false, _ =>
                    {
                    }, _ =>
                    {
                    }, _ =>
                    {
                    }) && before.AsSpan().SequenceEqual(locked.State), "rank lock cannot be bypassed");
                    var busy = Actor(1, 0);
                    before = busy.State.ToArray();
                    Check(!CombatSemanticControl.Execute(id, runtime, busy, new GameState(), 500, true, _ =>
                    {
                    }, _ =>
                    {
                    }, _ =>
                    {
                    }) && before.AsSpan().SequenceEqual(busy.State), "global effect lock");
                    if (command.ManaCost > 0)
                    {
                        var empty = Actor(1, 0);
                        W(empty.State, 0x178, 0);
                        before = empty.State.ToArray();
                        Check(!CombatSemanticControl.Execute(id, runtime, empty, new GameState(), 500, false, _ =>
                        {
                        }, _ =>
                        {
                        }, _ =>
                        {
                        }) && before.AsSpan().SequenceEqual(empty.State), "MP shortage rejects without mutation");
                    }
                }
            }
        }

        // Exercise the actual controller, not only isolated move handlers.
        var state = InitialGameState.Create(ItemCatalog.Parse(File.ReadAllBytes(Path.Combine(root, "ATITEM.DAT"))), LegacyTextTables.ParseMessages(File.ReadAllBytes(Path.Combine(root, "TEXTmsg.dat"))));
        var combat = new CombatSceneRuntime(root, scene, 0);
        combat.BindDeclaredAnimations(0);
        var chosen = new CombatPartySelection(state, 1);
        chosen.ApplyInput((_, a) => a is CombatSelectionInput.Toggle or CombatSelectionInput.Finish, _ =>
        {
        });
        combat.PopulateSelectedParty(chosen);
        combat.BindAllAttributes(0, 0, 0, () => 1);
        combat.BindPlayerRoles(chosen);
        var liveProfile = ControlProfile.Defaults(legacy);
        var livePads = new Pads();
        using var live = new InputRouter(liveProfile, legacy, livePads);
        var adapter = new CombatScanInput(_ => false)
        {
            Modern = live.CombatInput
        };
        var controller = new CombatActorController(combat, state, legacy, adapter, new Effects(), () => 1);
        int index = combat.Scene.PartyStartIndex;
        var hero = combat.Actors[index];
        Array.Clear(keys);
        Array.Clear(pressed);
        Array.Clear(mouse);
        live.Poll(keys, pressed, mouse, true, 0);
        keys[36] = true;
        live.Poll(keys, pressed, mouse, true, 1);
        W(hero.State, 0xad, 1);
        controller.Process(index, 500);
        Check(hero.Animation!.SequenceIndex == hero.Binding!.Info.Attacks[0].Animation, "physical J reaches native first attack through controller");
        keys[36] = false;
        live.Poll(keys, pressed, mouse, true, 2);
        W(hero.State, 0xad, 0);
        hero.State.ChainMode = 0;
        keys[2] = true;
        live.Poll(keys, pressed, mouse, true, 3);
        byte[] rejectedFields = hero.State.ToArray();
        controller.Process(index, 501);
        Check(!rejectedFields.AsSpan().SequenceEqual(hero.State) && hero.Animation!.SequenceIndex != hero.Binding!.Info.Attacks[0].Animation, "digit quick slot immediately starts variation through controller");
        live.Clear();
        W(hero.State, 0xad, 0);
        controller.Process(index, 502);
        Check(I(hero.State, 0xad) < 2, "context change does not leave a delayed action");
        keys[2] = false;
        live.Poll(keys, pressed, mouse, true, 4);
        W(hero.State, 0xad, 32);
        W(hero.State, 0xb9, 0);
        W(hero.State, 0xb1, 6);
        keys[2] = true;
        live.Poll(keys, pressed, mouse, true, 5);
        controller.Process(index, 503);
        Check(I(hero.State, 0xad) != 32, "fresh legal quick request dispatches variation");
        Array.Clear(keys);
        livePads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        live.Poll(keys, pressed, mouse, true, 2000);
        hero.Animation!.BeginMotion(0, 600);
        W(hero.State, 0xad, 0);
        hero.State.ChainMode = 0;
        livePads.Samples[0] = livePads.Samples[0] with
        {
            Buttons = 1,
            RightTrigger = 255
        };
        live.Poll(keys, pressed, mouse, true, 2001);
        controller.Process(index, 601);
        Check(hero.Animation.SequenceIndex != hero.Binding!.Info.Attacks[0].Animation && I(hero.State, 0xad) != 32, "RT+D-pad immediately starts variation through actual controller");
        return $"Controls: physical/chord edges, controller lifecycle, profiles, pause clock, 30 real INF forms; {variants} directed transitions AND immediate quick moves from rest (both facings), rejected states, aerial/A sequences and {commands} MP commands verified against legacy handlers.";
    }

    private static void VerifyInputSourceChanges(ControlBindings legacy)
    {
        var initiallyActivePads = new Pads();
        initiallyActivePads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        using (var initiallyActive = new InputRouter(ControlProfile.Defaults(legacy), legacy, initiallyActivePads))
        {
            int initialChanges = 0;
            initiallyActive.InputSourceChanged += _ => initialChanges++;
            var activeWindow = new Window();
            initiallyActive.Poll(activeWindow);
            initiallyActivePads.Samples[0] = new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);
            initiallyActive.Poll(activeWindow);
            Check(initiallyActive.CurrentInputSource is { Kind: InputSourceKind.Gamepad, Identity: 0 } && initialChanges == 1,
                "a meaningful button after neutral rearm selects its controller");
        }

        var pads = new Pads();
        pads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        using var input = new InputRouter(ControlProfile.Defaults(legacy), legacy, pads);
        var window = new Window();
        int changes = 0;
        input.InputSourceChanged += _ => changes++;
        void Poll() => input.Poll(window);

        Poll();
        Check(changes == 0 && input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "startup polling does not invent source activity");
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "neutral first connection does not select a gamepad source");
        window.ClientSize = (1280, 960);
        Poll();
        Poll();
        Check(input.MouseX == 50 && input.MouseY == 50 && changes == 0, "stationary pointer remaps across resize without movement");
        window.ClientSize = (960, 480);
        Poll();
        Check(input.MouseX == -1 && input.MouseY == -1 && changes == 0, "stationary pointer maps outside the letterboxed viewport");
        window.ClientSize = (640, 480);
        Poll();
        Check(input.MouseX == 100 && input.MouseY == 100 && changes == 0, "stationary pointer returns to the game viewport");
        window.MouseX++;
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Mouse && changes == 1, "native pointer movement selects mouse");
        window.MouseWheelDelta = 120;
        Poll();
        window.MouseWheelDelta = 0;
        window.LeftButton = true;
        window.MousePressed[0] = true;
        Poll();
        window.LeftButton = false;
        window.MousePressed[0] = false;
        Check(changes == 1 && input.Hint(0, GameAction.Attack) == input.Profile.Players[0].Bindings[(int)GameAction.Attack][1].ToString(), "wheel keeps mouse hint active without duplicate events");

        pads.Samples[0] = new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);
        Poll();
        Check(input.CurrentInputSource is { Kind: InputSourceKind.Gamepad, Identity: 0 } && input.LastWasPad, "physical slot identity selects gamepad");
        Check(input.Hint(0, GameAction.Attack) == input.Profile.Players[0].Bindings[(int)GameAction.Attack][2].ToString(), "gamepad activity updates action hints");
        int heldChanges = changes;
        Poll();
        pads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        Poll();
        Check(changes == heldChanges, "held polls and releases do not change the active source");

        window.ScanKeys[36] = true;
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard && !input.LastWasPad, "keyboard press selects keyboard");
        Check(input.Hint(0, GameAction.Attack) == input.Profile.Players[0].Bindings[(int)GameAction.Attack][0].ToString(), "keyboard activity updates action hints");
        window.ScanKeys[36] = false;
        Poll();

        pads.Samples[0] = new(true, 0, 0, 0, 9000, 0, 0, 0);
        Poll();
        window.ScanKeys[36] = true;
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "keyboard input remains current while an active stick moves within the noise band");
        pads.Samples[0] = pads.Samples[0] with { LX = 10000 };
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "small active-axis deltas do not flap the input source");
        pads.Samples[0] = pads.Samples[0] with { LX = 12000 };
        Poll();
        Check(input.CurrentInputSource is { Kind: InputSourceKind.Gamepad, Identity: 0 }, "intentional analog movement selects its physical controller");
        window.ScanKeys[36] = false;
        Poll();

        window.LastInputActivity = new(1, InputSourceKind.Touch, 9);
        Poll();
        Check(input.CurrentInputSource is { Kind: InputSourceKind.Touch, Identity: 9 } && !input.LastWasPad, "touch metadata remains an independent input source");
        Check(input.Hint(0, GameAction.Attack) == "X", "touch hints use semantic control labels instead of gamepad bindings");
        Check(input.Hint(0, GameAction.Run) == GameText.Get("ui.controls.movementStick"), "touch run hint omits the localized movement-stick label");
        int touchChanges = changes;
        Poll();
        Check(changes == touchChanges, "unchanged touch activity does not re-emit source changes");

        pads.Samples[0] = new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Gamepad && changes == touchChanges + 1, "physical gamepad activity switches back from touch");
        int gamepadChanges = changes;
        window.ClientSize = (800, 600);
        window.MouseX++;
        Poll();
        Check(changes == gamepadChanges, "resize coordinate remapping does not look like mouse activity");
        window.Focused = false;
        window.ScanKeys[36] = true;
        Poll();
        window.Focused = true;
        Poll();
        Check(changes == gamepadChanges && input.CurrentInputSource.Kind == InputSourceKind.Gamepad, "held keyboard and focus-reset mouse state do not change source on resume");
        window.ScanKeys[36] = false;
        Poll();

        var reconnectPads = new Pads();
        reconnectPads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        using var reconnectInput = new InputRouter(ControlProfile.Defaults(legacy), legacy, reconnectPads);
        bool[] reconnectKeys = new bool[256], reconnectPressed = new bool[256], reconnectMouse = new bool[3];
        void PollReconnect(long now) => reconnectInput.Poll(reconnectKeys, reconnectPressed, reconnectMouse, true, now);
        PollReconnect(0);
        reconnectKeys[36] = true;
        PollReconnect(1);
        reconnectKeys[36] = false;
        PollReconnect(2);
        reconnectPads.Samples[0] = default;
        PollReconnect(3);
        reconnectPads.Samples[0] = new(true, (ushort)GamepadButtons.X, 0, 0, 0, 0, 0, 0);
        PollReconnect(1600);
        Check(reconnectInput.CurrentInputSource.Kind == InputSourceKind.Keyboard, "a held button on reconnection does not steal the active source");
        reconnectPads.Samples[0] = reconnectPads.Samples[0] with { Buttons = (ushort)(GamepadButtons.X | GamepadButtons.A) };
        PollReconnect(1601);
        Check(reconnectInput.CurrentInputSource.Kind == InputSourceKind.Keyboard, "additional held buttons stay suppressed until the pad is neutral");
        reconnectPads.Samples[0] = reconnectPads.Samples[0] with { Buttons = 0 };
        PollReconnect(1602);
        reconnectPads.Samples[0] = reconnectPads.Samples[0] with { Buttons = (ushort)(GamepadButtons.X | GamepadButtons.A) };
        PollReconnect(1603);
        Check(reconnectInput.CurrentInputSource.Kind == InputSourceKind.Gamepad, "a new button press after neutral reconnection selects the controller");

        var touchProfile = ControlProfile.Defaults(legacy);
        touchProfile.Players[0].PadSlot = -1;
        var touchPads = new Pads();
        using var touchInput = new InputRouter(touchProfile, legacy, touchPads);
        var touchWindow = new Window();
        static MobileTouchLabels TouchLabels() => new("up", "down", "left", "right", "confirm", "back", "attack", "jump", "modifier", "language", "movement", "profiles");
        void SetTouchScene(ulong context, string scene, MobileOverlayKind overlay)
        {
            touchWindow.PublishUiSnapshot(new(context, context, scene, overlay, false, TouchLabels()));
            touchInput.SetMobileContext(context, overlay, directionsAreMenu: scene != "world");
        }
        void Touch(short x, short y, MobileTouchButtons buttons, ulong context)
        {
            touchWindow.SubmitTouchState(new(context, x, y, buttons));
            touchInput.Poll(touchWindow);
        }

        SetTouchScene(1, "combat", MobileOverlayKind.Combat);
        Touch(0, 0, MobileTouchButtons.X, 1);
        Check(touchInput.CurrentInputSource is { Kind: InputSourceKind.Touch, Identity: 0 } && touchInput.CombatInput.Press(0, CombatAction.Attack),
            "touch X raises semantic attack without a physical pad slot");
        Check(touchInput.CombatInput.Held(0, CombatAction.Attack) && !touchPads.Read(0).Connected
            && touchInput.Capture(0, InputKind.Pad).Kind == InputKind.None,
            "held touch attack stays independent of physical pad state and binding capture");
        touchInput.Poll(touchWindow);
        Check(touchInput.CombatInput.Held(0, CombatAction.Attack) && !touchInput.CombatInput.Press(0, CombatAction.Attack),
            "held touch attack does not create another action edge");
        Touch(0, 0, MobileTouchButtons.None, 1);
        Touch(0, 0, MobileTouchButtons.A, 1);
        Check(touchInput.CombatInput.Press(0, CombatAction.Jump), "touch A raises semantic jump");
        Touch(0, 0, MobileTouchButtons.None, 1);
        Touch(0, 32767, MobileTouchButtons.B, 1);
        Check(touchInput.CombatInput.PressQuick(0, 0), "touch B plus up invokes quick slot one without a physical pad");

        SetTouchScene(2, "status", MobileOverlayKind.Navigation);
        Touch(0, 0, MobileTouchButtons.Up, 2);
        Check(touchInput.MenuInput.Menu(MenuAction.Up) && !touchInput.MenuInput.Menu(MenuAction.Up),
            "touch direction reaches shared menu navigation as a single edge");

        SetTouchScene(3, "combat", MobileOverlayKind.Combat);
        Touch(0, 0, MobileTouchButtons.X, 3);
        touchInput.ClearPlayer(1);
        Check(touchInput.CombatInput.Press(0, CombatAction.Attack), "player two reset leaves player one touch input intact");
        Touch(0, 0, MobileTouchButtons.None, 3);
        Touch(0, 0, MobileTouchButtons.X, 3);
        touchInput.ClearPlayer(0);
        Check(!touchInput.CombatInput.Press(0, CombatAction.Attack), "player one reset blocks a held touch edge");
        Touch(0, 0, MobileTouchButtons.None, 3);
        Touch(0, 0, MobileTouchButtons.X, 3);
        Check(touchInput.CombatInput.Press(0, CombatAction.Attack), "released touch input rearms after player reset");

        VerifyWorldLegacyQueries(legacy);
        VerifySlowAxisActivity(legacy);
    }

    private static void VerifySlowAxisActivity(ControlBindings legacy)
    {
        var pads = new Pads();
        pads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        var profile = ControlProfile.Defaults(legacy);
        using var input = new InputRouter(profile, legacy, pads);
        bool[] keys = new bool[256], pressed = new bool[256], mouse = new bool[3];
        long now = 0;
        void Poll() => input.Poll(keys, pressed, mouse, true, now++);
        Poll();
        for (short axis = 100; axis < profile.DeadZone; axis += 100)
        {
            pads.Samples[0] = pads.Samples[0] with { LX = axis };
            Poll();
            Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "stick motion inside the configured deadzone does not select a source");
        }
        pads.Samples[0] = pads.Samples[0] with { LX = (short)profile.DeadZone };
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Gamepad, "a slow stick ramp selects its source when crossing the deadzone");
        keys[36] = true;
        Poll();
        Check(input.CurrentInputSource.Kind == InputSourceKind.Keyboard, "keyboard activity takes over from a held analog stick");
        keys[36] = false;
        for (int delta = 100; delta <= Math.Max(1800, profile.DeadZone / 4) + 100; delta += 100)
        {
            pads.Samples[0] = pads.Samples[0] with { LX = (short)(profile.DeadZone + delta) };
            Poll();
        }
        Check(input.CurrentInputSource.Kind == InputSourceKind.Gamepad, "cumulative slow movement outside the deadzone reselects the gamepad");
    }

    private static void VerifyWorldLegacyQueries(ControlBindings legacy)
    {
        var profile = ControlProfile.Defaults(legacy);
        profile.Players[0].PadSlot = 0;
        profile.Players[0].Set(GameAction.Left, InputBinding.Key(36), pad: InputBinding.Pad(16));
        var pads = new Pads();
        pads.Samples[0] = new(true, 0, 0, 0, 0, 0, 0, 0);
        var window = new Window();
        using var input = new InputRouter(profile, legacy, pads);
        var host = CreateNativeHost(window, legacy, input);
        window.ScanKeys[36] = true;
        input.Poll(window);
        Check(host.QueryWorldScan(legacy.Previous), "world legacy scan routes a remapped keyboard movement binding");
        Check(!host.QueryScan(legacy.Previous), "the shared legacy menu query does not consume the world movement binding");

        window.ScanKeys[36] = false;
        input.Poll(window);
        Check(!host.IsWorldScanHeld(legacy.Previous), "world held query releases the custom keyboard binding before analog input");
        pads.Samples[0] = new(true, 0, 0, 0, -12000, 0, 0, 0);
        input.Poll(window);
        Check(host.IsWorldScanHeld(legacy.Previous), "world legacy held scan routes configured analog movement");
        Check(!host.IsHeld(legacy.Previous), "the shared legacy menu held query does not expose world analog movement");
    }

    private static NativeDialogueFrameHost CreateNativeHost(Window window, ControlBindings legacy, InputRouter controls)
    {
        var host = new NativeDialogueFrameHost(
            window,
            new TestPresenter(),
            legacy,
            new ScanCodeEdges(),
            new ModalFrameGate(new TestModalClock(), 0),
            (_, _) => { },
            _ => { },
            _ => true,
            Array.Empty<Atria.Core.Contracts.Audio.IBufferedSoundEffect>(),
            () => 0
        )
        {
            Controls = controls
        };
        return host;
    }
}
