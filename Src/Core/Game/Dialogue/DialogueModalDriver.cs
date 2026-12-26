using Atria.Core.Contracts.Audio;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Persistence.Controls;
using Atria.Core.Presentation;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Dialogue;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Resources.Audio;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Sprites;
using Atria.Core.Runtime.Audio;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;

namespace Atria.Core.Game.Dialogue;

public delegate void DialogueSceneDraw(GameState state, Span<ushort> target);
public delegate void FrameOverlay(Span<ushort> target);
public interface IDialogueFrameHost
{
    bool Closed
    {
        get;
    }

    bool Focused
    {
        get;
    }

    Span<ushort> FrameBuffer
    {
        get;
    }

    /// <summary>Returns explicit per-pixel UI coverage for hosts that compose over independent art.</summary>
    Span<uint> OverlayPixels => default;

    /// <summary>Returns true when the host draws a separate portrait instead of the legacy sprite.</summary>
    Func<DialogueRequest, int, bool>? PreparePortrait => null;

    ModalFrameGate Gate
    {
        get;
    }

    void Pump();
    void BeginLogicalFrame(uint scheduledMilliseconds);
    bool QueryScan(byte scan);
    bool QueryAction(DialogueInputAction action);
    void UpdateMusic(GameState state);
    bool BeforeModalInput(GameState state);
    void ComposeScene(GameState state);
    void PlaySound(int id);
    void Present();
}

/// <summary>Uses the session's platform services. Owns buffers only, never the window/devices/music.</summary>
public sealed class NativeDialogueFrameHost : IDialogueFrameHost
{
    public Func<DialogueRequest, int, bool>? PreparePortrait { get; set; }
    private readonly IGameWindow window;
    private readonly IFramePresenter presenter;
#if ATRIA_FRAME_STATS
    internal ISceneStepObserver? StepObserver => presenter as ISceneStepObserver;
#endif
    private readonly ControlBindings bindings;
    private readonly ScheduledScanInput scanInput;
    private readonly DialogueSceneDraw compose;
    private readonly Action<GameState> updateMusic;
    private readonly Func<GameState, bool> beforeInput;
    private readonly IReadOnlyList<IBufferedSoundEffect> effects;
    private readonly Func<int> effectAttenuation;
    private readonly Action? afterPump;
    private readonly ushort[] frameBuffer = new ushort[640 * 480];
    private readonly uint[] presentation = new uint[640 * 480];
    private readonly uint[] overlayPixels = new uint[640 * 480];
    private readonly ushort[] overlayFrame = new ushort[640 * 480];
    public InputRouter? Controls
    {
        get; set;
    }
    public Func<MobileOverlayKind?, IDisposable?>? BeginMobileOverlayScope
    {
        get; set;
    }
    public FrameOverlay? Overlay
    {
        get; set;
    }

    public Func<bool>? PresentCustomFrame
    {
        get; set;
    }

    private uint inputResumeGeneration;
    public ModalFrameGate Gate
    {
        get;
    }
    public bool Closed => window.Closed;

    public bool Focused
    {
        get
        {
            var size = window.ClientSize;
            return window.Focused && size.Width > 0 && size.Height > 0;
        }
    }

    public Span<ushort> FrameBuffer => frameBuffer;
    public bool CaptureOverlay { get; set; }
    public Span<uint> OverlayPixels => CaptureOverlay ? overlayPixels : default;

    public NativeDialogueFrameHost(
        IGameWindow window,
        IFramePresenter presenter,
        ControlBindings bindings,
        ScanCodeEdges edges,
        ModalFrameGate gate,
        DialogueSceneDraw composeScene,
        Action<GameState> updateMusic,
        Func<GameState, bool> beforeModalInput,
        IReadOnlyList<IBufferedSoundEffect> effects,
        Func<int> effectAttenuation,
        Action? afterPump = null
    )
    {
        this.window = window;
        this.presenter = presenter;
        this.bindings = bindings;
        Gate = gate;
        scanInput = new(window.InputClockMilliseconds, gate.Clock.Milliseconds, edges);
        inputResumeGeneration = gate.ResumeGeneration;
        scanInput.Resume(gate.Clock.Milliseconds);
        compose = composeScene;
        this.updateMusic = updateMusic;
        beforeInput = beforeModalInput;
        this.effects = effects;
        this.effectAttenuation = effectAttenuation;
        this.afterPump = afterPump;
    }

    public void Pump()
    {
        window.Pump();
        afterPump?.Invoke();
        SynchronizeInputResume();
        while (window.TryDequeueScanInput(out var input))
        {
            scanInput.Enqueue(input);
        }
    }

    //Input-only transport refresh for native frozen combat; no afterPump, music or modal gate commit.
    public void RefreshTransportInput()
    {
        window.Pump();
        SynchronizeInputResume();
        while (window.TryDequeueScanInput(out var input))
        {
            scanInput.Enqueue(input);
        }

        scanInput.BeginLogicalFrame(Gate.Clock.Milliseconds);
    }

    public bool QueryWithHeldScan(byte scan, Func<byte, bool> held) => scanInput.QueryWithHeld(scan, held);
    public void DeferScanTapsUntilPoll(ReadOnlySpan<byte> scans) => scanInput.DeferTapsUntilPoll(scans);
    public void CompleteDeferredScanPoll() => scanInput.CompleteDeferredPoll();
    public void StopDeferringScanTaps() => scanInput.StopDeferringTaps();
    public void BeginLogicalFrame(uint scheduledMilliseconds)
    {
        SynchronizeInputResume();
        scanInput.BeginLogicalFrame(scheduledMilliseconds);
    }

    private void SynchronizeInputResume()
    {
        if (inputResumeGeneration == Gate.ResumeGeneration)
        {
            return;
        }

        scanInput.Resume(Gate.LastFrameMilliseconds);
        inputResumeGeneration = Gate.ResumeGeneration;
    }

    public bool QueryScan(byte scan) => Controls?.MenuInput.QueryLegacyMenuScan(scan) ?? scanInput.Query(scan);
    public bool IsHeld(byte scan) => Controls?.MenuInput.HeldLegacyMenuScan(scan) ?? scanInput.IsHeld(scan);
    /// <summary>Consumes a legacy world/dungeon scan using the configured movement bindings.</summary>
    public bool QueryWorldScan(byte scan) => Controls?.WorldInput.QueryLegacyWorldScan(scan) ?? scanInput.Query(scan);
    /// <summary>Reads held world/dungeon movement while keeping dialogue navigation separate.</summary>
    public bool IsWorldScanHeld(byte scan) => Controls?.WorldInput.HeldLegacyWorldScan(scan) ?? scanInput.IsHeld(scan);
    public void ClearScanLatch(byte scan) => scanInput.ClearQueryLatch(scan);
    public bool QueryAction(DialogueInputAction action) => QueryScan(action switch
    {
        DialogueInputAction.Confirm => bindings.Confirm,
        DialogueInputAction.Up => bindings.Up,
        _ => bindings.Down
    });
    public void UpdateMusic(GameState state) => updateMusic(state);
    public bool BeforeModalInput(GameState state) => beforeInput(state);
    public void ComposeScene(GameState state)
    {
        compose(state, frameBuffer);
    }
    public void PlaySound(int id)
    {
        if ((uint)id >= (uint)effects.Count)
        {
            throw new InvalidDataException("Required native dialogue sound is unavailable.");
        }

        effects[id].SetCurrentVolume(effectAttenuation());
        effects[id].Play();
    }

    internal ReadOnlySpan<ushort> WithOverlay()
    {
        if (Overlay is null) return frameBuffer;
        frameBuffer.CopyTo(overlayFrame, 0);
        Overlay(overlayFrame);
        return overlayFrame;
    }

    public void Present() => PresentCore(false);

    internal void PresentCore(bool combat)
    {
        if (Closed || !Focused) return;
        if (PresentCustomFrame?.Invoke() == true)
            return;
        var completed = WithOverlay();
#if ATRIA_FRAME_STATS
        if (combat && presenter is ICombatFrameTransfer transfer)
        {
            if (Closed || !Focused) return;
            if (transfer.TryPublishCombat565(completed)) return;
        }
#endif
        for (int i = 0; i < frameBuffer.Length; i++)
        {
            presentation[i] = SpriteRaster.ToBgra32(completed[i]);
        }

        PresentFrame(presentation, 640, 480);
    }

    // A suspend or minimize during composition only invalidates this presentation.
    internal void PresentFrame(ReadOnlySpan<uint> pixels, int width, int height, object? token = null)
    {
        var size = window.ClientSize;
        if (Closed || !window.Focused || size.Width <= 0 || size.Height <= 0) return;
        presenter.Resize(size.Width, size.Height);
        presenter.SetFrameSize(width, height);
        if (token is null) presenter.Present(pixels);
        else presenter.PresentCached(pixels, token);
    }
}

/// <summary>Synchronous native42cde0 bridge with scheduled logical updates independent of GPU presentation.</summary>
public sealed class DialogueModalDriver : IDialogueModalDriver
{
    private readonly IDialogueFrameHost host;
    private readonly SpriteFile tiles;
    private readonly BitmapFont font;
    private readonly Func<int, SpriteFrame> loadFace;
    private readonly Func<DialogueInputAction, bool> readPressed;
    private readonly Action<int> sound;
    private readonly DialogueSceneDraw? finalOverlay;
    public DialogueModalDriver(IDialogueFrameHost host, SpriteFile tiles, BitmapFont smallFont, FaceSpriteSource faces, DialogueSceneDraw? finalOverlay = null) : this(host, tiles, smallFont, faces.Load, finalOverlay)
    {
    }

    public DialogueModalDriver(IDialogueFrameHost host, SpriteFile tiles, BitmapFont smallFont, Func<int, SpriteFrame> loadFace, DialogueSceneDraw? finalOverlay = null)
    {
        this.host = host;
        this.tiles = tiles;
        font = smallFont;
        this.loadFace = loadFace;
        readPressed = host.QueryAction;
        sound = host.PlaySound;
        this.finalOverlay = finalOverlay;
    }

    public void Run(DialogueSession session, GameState state)
    {
        // Both callbacks load the requested face even when the pending transition bypasses the loop.
        SpriteFrame? face = session.Request.Face == -1 ? null : loadFace(session.Request.Face);
        if (state.EndingResetFlag != 0)
        {
            session.BypassNativeLoop(state);
            return;
        }

        session.PrepareLayout(font);
        bool hasFrame = false;
        bool separatePortrait = false;
        int lastPortraitOffset = 0;
        int mouseX = -1, mouseY = -1;
        const int maximumTicksPerBatch = 8;
        while (!session.Completed)
        {
            AwaitFocused();
            int ticks = 0;
            bool movingPortrait = false;
            while (!session.Completed && host.Gate.IsDue && ticks < maximumTicksPerBatch)
            {
                AwaitFocused();
                if (!host.Gate.IsDue)
                {
                    break; // focus resume discarded only paused wall time.
                }

#if ATRIA_FRAME_STATS
                long started = Environment.TickCount64;
                int collections = GC.CollectionCount(0);
                var native = host as NativeDialogueFrameHost;
                long reads = native?.Controls?.Reads ?? 0;
#endif
                host.Gate.CommitScheduled();
                session.PrepareLayout(font);
                host.BeginLogicalFrame(host.Gate.LastFrameMilliseconds);
                if (state.Mode != 1)
                {
                    host.UpdateMusic(state);
                }
                // Input speed changes select the NEXT opportunity; the current deadline was already due.
                bool faster = host.QueryScan(0x4e), slower = host.QueryScan(0x4a);
                host.Gate.AdjustSpeed(faster, slower);
                if (host is NativeDialogueFrameHost { Controls: { } control } && (mouseX != control.MouseX || mouseY != control.MouseY))
                {
                    mouseX = control.MouseX;
                    mouseY = control.MouseY;
                    session.PointerSelect(mouseX, mouseY);
                }

#if ATRIA_FRAME_STATS
                int first = session.FirstLine, selected = session.SelectedLine;
#endif
                if (host.BeforeModalInput(state))
                {
                    session.ApplyInput(readPressed, state, sound);
                }
#if ATRIA_FRAME_STATS
                SceneCommand? command = null;
                if (native?.Controls is { } router && router.Reads > reads)
                {
                    string? change = session.Completed ? "completed" : first != session.FirstLine ? "page"
                        : selected != session.SelectedLine ? "choice" : null;
                    command = router.LastRead.WithChange(change);
                }
#endif

                host.ComposeScene(state);
                if (!session.Completed)
                {
                    var frame = session.AdvancePresentation();
                    var request = session.Request;
                    separatePortrait = host.PreparePortrait?.Invoke(request, frame.OpeningOffset) == true;
                    if (separatePortrait)
                    {
                        request = request with { Placement = -1 };
                        movingPortrait = frame.OpeningOffset != lastPortraitOffset;
                        lastPortraitOffset = frame.OpeningOffset;
                    }
                    DialogueRaster.Draw(request, frame, tiles, face, font, host.FrameBuffer, overlay: host.OverlayPixels);
                }

                finalOverlay?.Invoke(state, host.FrameBuffer);
#if ATRIA_FRAME_STATS
                native?.StepObserver?.ObserveStep(new("dialogue", started, Environment.TickCount64,
                    command, false, false, GC.CollectionCount(0) - collections));
#endif
                hasFrame = true;
                ticks++;
                // A later tick would overwrite this pose before it ever reached the screen.
                if (movingPortrait) break;
            }

            // Bound each batch without dropping debt or blocking the input pump behind presentation.
            if (!movingPortrait && !session.Completed && host.Gate.IsDue)
            {
                continue;
            }

            if (hasFrame && (!separatePortrait || ticks > 0))
            {
                host.Present(); // Pure redraw of cached pixels: no logical state changes.
            }

            if (!session.Completed && (!separatePortrait || !host.Gate.IsDue))
            {
                host.Gate.Clock.Yield();
            }
        }
    }

    private void AwaitFocused()
    {
        host.Pump();
        if (host.Closed)
        {
            throw new OperationCanceledException("The game window closed during dialogue.");
        }

        if (host.Focused)
        {
            return;
        }

        do
        {
            host.Gate.Clock.Yield();
            host.Pump();
            if (host.Closed)
            {
                throw new OperationCanceledException("The game window closed during dialogue.");
            }
        }
        while (!host.Focused);
        host.Gate.Resume(); // Intentional focus-pause policy: no catch-up or automatic answer on restore.
    }
}
