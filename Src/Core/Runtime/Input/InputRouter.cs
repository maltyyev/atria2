using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Progression;
using Atria.Core.Presentation;
using Atria.Core.Resources;

namespace Atria.Core.Runtime.Input;

/// <summary>Device polling is independent of simulation. Each physical edge has one consumer.</summary>
public sealed partial class InputRouter : IDisposable
{
    private readonly IGamepadDevice pads;
    private const int KeyCount = 256;
    private const int MouseButtonCount = 3;
    private const int MouseTokenStart = KeyCount;
    private const int KeyboardMouseTokenEnd = MouseTokenStart + MouseButtonCount;
    private const int PadCount = 4;
    private const int PadTokenStart = 300;
    private const int PadTokenStride = 32;
    private const int DpadDirectionCount = 4;
    private const int QuickChordTokenStart = PadTokenStart + PadCount * PadTokenStride;
    private const int InputTokenCapacity = QuickChordTokenStart + PadCount * DpadDirectionCount;
    private const int DpadUp = 10;
    private const int DpadLeft = 13;
    private const int LeftTrigger = 14;
    private const int RightTrigger = 15;
    private const int LeftStickLeft = 16;
    private const int LeftStickRight = 17;
    private const int LeftStickUp = 18;
    private const int LeftStickDown = 19;
    private const int RightStickLeft = 20;
    private const int RightStickUp = 22;
    private const int PadControlCount = 24;
    private const int WheelUnitsPerNotch = 120;
    private const int ReconnectPollMilliseconds = 1500;
    private const int InitialRepeatMilliseconds = 350;
    private const int RepeatIntervalMilliseconds = 90;
    private const int AxisHysteresis = 1800;
    private const int TouchRunThreshold = 24576;
    private const ushort RumbleLowFrequencyStrength = 10000;
    private const ushort RumbleHighFrequencyStrength = 6000;
    private const int RumbleMilliseconds = 80;
    private static readonly GamepadButtons[] buttonMasks =
    [
        GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y,
        GamepadButtons.LeftShoulder, GamepadButtons.RightShoulder,
        GamepadButtons.Back, GamepadButtons.Start, GamepadButtons.LeftThumb, GamepadButtons.RightThumb,
        GamepadButtons.DpadUp, GamepadButtons.DpadRight, GamepadButtons.DpadDown, GamepadButtons.DpadLeft
    ];
    private readonly ControlBindings legacy;
    private readonly bool[] held = new bool[InputTokenCapacity], previous = new bool[InputTokenCapacity], blocked = new bool[InputTokenCapacity];
    private readonly long[] repeat = new long[InputTokenCapacity], nextProbe = new long[PadCount], rumbleEnd = new long[PadCount];
    private readonly PadSample[] samples = new PadSample[PadCount];
    private readonly PadSample[] axisActivityBaselines = new PadSample[PadCount];
    private readonly bool[] connectedBefore = new bool[PadCount];
    // Keep real connection samples visible while blocking held action tokens until neutral.
    private readonly bool[] waitForPadNeutral = new bool[PadCount];
    private bool wasFocused = true;
    private bool observedFocus;
    private readonly Presses[] pending = new Presses[InputTokenCapacity];
    private long touchTime, activityTime;

    /// <summary>Keep each unconsumed press until the scene takes it or clears its bindings.</summary>
    private readonly record struct Edge(long Time)
    {
#if ATRIA_FRAME_STATS
        public long Id { get; init; }
        public long Routed { get; init; }
        public ulong Context { get; init; }
#endif
    }

    private Edge Capture(long time)
    {
#if ATRIA_FRAME_STATS
        return new(time) { Id = ++nextEdgeId, Context = mobileContextId, Routed = Environment.TickCount64 };
#else
        return new(time);
#endif
    }

    private struct Presses
    {
        private Queue<Edge>? edges;

        public void Add(Edge edge)
        {
            edges ??= new();
            if (edges.Count < 255) edges.Enqueue(edge);
        }

        public bool Take(out Edge edge)
        {
            edge = default;
            return edges is not null && edges.TryDequeue(out edge);
        }

        public void Clear() => edges?.Clear();
    }

    /// <summary>Time of the last one-shot command accepted by a scene, in device milliseconds.</summary>
    public long LastCommandTime { get; private set; }
    public long LastCommandTakenAt { get; private set; }
    public long CommandsTaken { get; private set; }

#if ATRIA_FRAME_STATS
    private long nextEdgeId;
    private readonly Edge[] unreadMovement = new Edge[InputTokenCapacity];
    private static readonly string[] actionNames = Enum.GetNames<GameAction>();
    internal SceneCommand LastRead { get; private set; }
    internal Action<SceneCommand>? CombatRead { get; set; }
    internal long Reads { get; private set; }

    /// <summary>Track a physical direction's first held read without consuming its press or generating repeats.</summary>
    private void RecordRead(Edge edge, int token, GameAction action, bool heldRead, long taken)
    {
        InputSourceKind source = token switch
        {
            < 0 => InputSourceKind.Touch,
            < MouseTokenStart => InputSourceKind.Keyboard,
            < PadTokenStart => InputSourceKind.Mouse,
            _ => InputSourceKind.Gamepad
        };
        if (token >= 0 && unreadMovement[token].Id == edge.Id) unreadMovement[token] = default;
        LastRead = new(edge.Id, source, action == GameAction.Count ? "Other" : actionNames[(int)action],
            heldRead, edge.Context, mobileContextId, edge.Time, taken) { Routed = edge.Routed };
        Reads++;
        if (action != GameAction.Count) CombatRead?.Invoke(LastRead);
    }
#endif

    private bool Consume(ref Presses presses, int token = -1, GameAction action = GameAction.Count)
    {
        if (!presses.Take(out var edge)) return false;
        LastCommandTime = edge.Time;
        LastCommandTakenAt = Environment.TickCount64;
        CommandsTaken++;
#if ATRIA_FRAME_STATS
        RecordRead(edge, token, action, false, LastCommandTakenAt);
#endif
        return true;
    }
    private long externalActivitySequence;
    private int lastWindowMouseX = int.MinValue, lastWindowMouseY = int.MinValue;
    private (int Width, int Height) lastWindowSize;
    private bool hasActivityCandidate;
    private bool hasAuthoritativeActivity;
    private MobileTouchState mobileTouch;
    private MobileOverlayKind mobileOverlay;
    private ulong mobileContextId;
    private bool mobileDirectionsAreMenu;
    private MobileTouchButtons mobileBlockedButtons;
    private bool mobileAxisBlocked;
    private readonly Presses[] mobilePendingActions = new Presses[(int)GameAction.Count];
    private readonly Presses[] mobilePendingQuick = new Presses[4];
    private readonly Presses[] mobilePendingSelection = new Presses[Enum.GetValues<CombatSelectionInput>().Length];
    private readonly Presses[] mobilePendingExperience = new Presses[Enum.GetValues<ExperienceInput>().Length];
    private int mobileQuickSector = -1;
    private (int Depth, int Type, bool Dialogue, NavigationWindow Window) navigationScope = (-1, -1, false, default);
    private InputActivity activityCandidate;
    private readonly int[] contextVersions = new int[2];
    public int ContextVersion(int player) => contextVersions[player];
    /// <summary>Gets a non-allocating menu action view over the shared input state.</summary>
    public MenuInputView MenuInput => new(this);
    /// <summary>Gets a non-allocating world action view over the shared input state.</summary>
    public WorldInputView WorldInput => new(this);
    /// <summary>Gets a non-allocating town action view over the shared input state.</summary>
    public TownInputView TownInput => new(this);
    /// <summary>Gets a non-allocating combat action view over the shared input state.</summary>
    public CombatInput CombatInput => new(this);
    /// <summary>Gets typed touch actions for the party-selection scene.</summary>
    public CombatSelectionInputView CombatSelection => new(this);
    /// <summary>Gets typed touch actions for XP allocation and notices.</summary>
    public ExperienceInputView Experience => new(this);
    private int wheel;
    public int TakeWheel()
    {
        int steps = wheel / WheelUnitsPerNotch;
        wheel -= steps * WheelUnitsPerNotch;
        return steps;
    }

    public ControlProfile Profile
    {
        get; set;
    }
    public bool FocusPauseRequested
    {
        get; set;
    }
    /// <summary>Gets the source that most recently produced meaningful user activity.</summary>
    public InputActivity CurrentInputSource { get; private set; } = new(0, InputSourceKind.Keyboard, 0);
    /// <summary>Raised once when meaningful activity changes the active input source.</summary>
    public event Action<InputActivity>? InputSourceChanged;
    /// <summary>Compatibility view for older callers that only distinguish gamepads.</summary>
    public bool LastWasPad => CurrentInputSource.Kind == InputSourceKind.Gamepad;
    /// <summary>Gets the profile-menu binding appropriate to the latest active source.</summary>
    public string ProfileMenuHint => CurrentInputSource.Kind switch
    {
        InputSourceKind.Gamepad => ControlNames.Binding(InputBinding.Pad(3)),
        InputSourceKind.Touch => GameText.Get("ui.controls.touch"),
        _ => ControlNames.Binding(InputBinding.Key(0x3c))
    };
    /// <summary>Gets the profile rename binding appropriate to the latest active source.</summary>
    public string ProfileRenameHint => CurrentInputSource.Kind switch
    {
        InputSourceKind.Gamepad => ControlNames.Binding(InputBinding.Pad(2)),
        InputSourceKind.Touch => GameText.Get("ui.controls.touch"),
        _ => ControlNames.Binding(InputBinding.Key(0x3d))
    };
    public bool InBattle
    {
        get; set;
    }
    public int MouseX { get; private set; } = -1;
    public int MouseY { get; private set; } = -1;
    public string Notice { get; set; } = "";
    public long Now
    {
        get; private set;
    }

    public InputRouter(ControlProfile profile, ControlBindings legacy, IGamepadDevice pads)
    {
        Profile = profile;
        this.legacy = legacy;
        this.pads = pads;
        Array.Fill(waitForPadNeutral, true);
    }

    private int Token(int player, InputBinding b)
    {
        var p = Profile.Players[player];
        return b.Kind switch
        {
            InputKind.Key when p.Keyboard => b.Code,
            InputKind.Mouse when p.Keyboard => MouseTokenStart + b.Code,
            InputKind.Pad when p.PadSlot >= 0 => PadTokenStart + p.PadSlot * PadTokenStride + b.Code,
            _ => -1
        };
    }

    internal bool Held(int player, GameAction action, bool worldMovement = false)
    {
#if ATRIA_FRAME_STATS
        bool trace = CombatRead != null && action is >= GameAction.Left and <= GameAction.Down;
        worldMovement |= trace;
#endif
        if (Held(player, Profile.Players[player].Bindings[(int)action], worldMovement ? action : GameAction.Count)) return true;
        if (player != 0 || !(TouchMovement(action) || TouchHeld(action))) return false;
#if ATRIA_FRAME_STATS
        if (trace && touchMovementEdges[(int)action] is { Id: > 0 } edge)
        {
            touchMovementEdges[(int)action] = default;
            RecordRead(edge, -1, action, true, Environment.TickCount64);
        }
#endif
        return true;
    }
    internal bool Held(int player, InputBinding[] row, GameAction movement = GameAction.Count)
    {
        foreach (var b in row)
        {
            int t = Token(player, b);
            if (t >= 0 && held[t] && !blocked[t])
            {
#if ATRIA_FRAME_STATS
                if (movement != GameAction.Count && unreadMovement[t] is { Id: > 0 } edge)
                    RecordRead(edge, t, movement, true, Environment.TickCount64);
#endif
                return true;
            }
        }

        return false;
    }

    public void DiscardPointerConfirmation()
    {
        for (int player = 0; player < Profile.Players.Length; player++)
        {
            foreach (var binding in Profile.Players[player].Bindings[(int)GameAction.Confirm])
            {
                if (binding.Kind == InputKind.Mouse)
                    Take(Token(player, binding));
            }
        }
    }

    public void Clear()
    {
        contextVersions[0]++;
        contextVersions[1]++;
        wheel = 0;
        Array.Clear(pending);
        Array.Copy(held, blocked, held.Length);
        ResetMobileTouch(blockHeld: true);
    }

    private void Retire(int token, bool resetRepeat = false)
    {
        if (token < 0) return;
        pending[token].Clear();
        blocked[token] = held[token];
        if (resetRepeat) repeat[token] = 0;
    }

    public void ClearPlayer(int player)
    {
        contextVersions[player]++;
        foreach (var row in Profile.Players[player].Bindings)
            foreach (var binding in row) Retire(Token(player, binding));

        foreach (var row in Profile.Players[player].Direct.Values)
            foreach (var binding in row) Retire(Token(player, binding));

        int slot = Profile.Players[player].PadSlot;
        if (slot >= 0)
        {
            for (int d = 0; d < DpadDirectionCount; d++)
            {
                int t = QuickChordTokenStart + slot * DpadDirectionCount + d;
                Retire(t);
            }
        }

        if (player == 0)
        {
            ResetMobileTouch(blockHeld: true);
        }
    }

    public InputBinding Capture(int player, InputKind kind, int? assignedPad = null)
    {
        int pad = assignedPad ?? Profile.Players[player].PadSlot;
        if (kind == InputKind.Pad && pad < 0) return default;

        int start = kind == InputKind.Pad ? PadTokenStart + pad * PadTokenStride : 0;
        int end = kind == InputKind.Pad ? start + PadControlCount : KeyboardMouseTokenEnd;
        for (int i = start; i < end; i++)
        {
            if (!Take(i)) continue;
            if (i >= PadTokenStart) return new(InputKind.Pad, i - start);
            return i >= MouseTokenStart ? new(InputKind.Mouse, i - MouseTokenStart) : new(InputKind.Key, i);
        }

        return default;
    }

    internal string Hint(int player, GameAction a)
    {
        if (CurrentInputSource.Kind == InputSourceKind.Touch) return TouchHint(a);
        var row = Profile.Players[player].Bindings[(int)a];
        InputKind preferred = CurrentInputSource.Kind switch
        {
            InputSourceKind.Mouse => InputKind.Mouse,
            InputSourceKind.Gamepad => InputKind.Pad,
            _ => InputKind.Key
        };
        var binding = HintBinding(row, preferred);
        return a is >= GameAction.Quick1 and <= GameAction.Quick4 ? QuickBindingHint(binding) : binding.ToString();
    }

    /// <summary>Gets the button used to assign a quick slot, without its execution chord.</summary>
    internal string QuickAssignHint(int player, int slot)
    {
        if (CurrentInputSource.Kind == InputSourceKind.Touch) return TouchHint((GameAction)((int)GameAction.Quick1 + slot));
        var row = Profile.Players[player].Bindings[(int)GameAction.Quick1 + slot];
        InputKind preferred = CurrentInputSource.Kind == InputSourceKind.Gamepad ? InputKind.Pad : InputKind.Key;
        return HintBinding(row, preferred).ToString();
    }

    private static InputBinding HintBinding(InputBinding[] row, InputKind preferred)
    {
        InputBinding fallback = default;
        foreach (var binding in row)
        {
            if (binding.Kind == preferred) return binding;
            if (fallback.Kind == InputKind.None && binding.Kind is InputKind.Key or InputKind.Mouse or InputKind.Pad)
                fallback = binding;
        }
        return fallback;
    }

    private static string TouchHint(GameAction action) => action switch
    {
        GameAction.Left or GameAction.MenuLeft => "←",
        GameAction.Right or GameAction.MenuRight => "→",
        GameAction.Up or GameAction.MenuUp => "↑",
        GameAction.Down or GameAction.MenuDown => "↓",
        GameAction.Confirm or GameAction.Jump => "A",
        GameAction.Back => "B",
        GameAction.Attack => "X",
        GameAction.Quick1 => "B+↑",
        GameAction.Quick2 => "B+→",
        GameAction.Quick3 => "B+↓",
        GameAction.Quick4 => "B+←",
        GameAction.Run => GameText.Get("ui.controls.movementStick"),
        GameAction.Branch => "B",
        _ => GameText.Get("ui.controls.touch")
    };

    public void Rumble(int player)
    {
        int slot = Profile.Players[player].PadSlot;
        if (Profile.Vibration && slot >= 0 && Connected(slot))
        {
            pads.Vibrate(slot, RumbleLowFrequencyStrength, RumbleHighFrequencyStrength);
            rumbleEnd[slot] = Now + RumbleMilliseconds;
        }
    }

    public void StopVibration()
    {
        for (int s = 0; s < PadCount; s++)
        {
            if (samples[s].Connected)
            {
                pads.Vibrate(s, 0, 0);
                rumbleEnd[s] = 0;
            }
        }
    }

    public void Dispose() => StopVibration();
}
