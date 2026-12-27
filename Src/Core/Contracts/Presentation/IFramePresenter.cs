using Atria.Core.Game.Progression;
namespace Atria.Core.Contracts.Presentation;

#if ATRIA_FRAME_STATS
/// <summary>One observed input and the state difference sampled immediately after handling it. No typed text or key codes.</summary>
public readonly record struct SceneCommand(long Id, Input.InputSourceKind Device, string Action, bool Held,
    ulong CaptureContext, ulong ReadContext, long Captured, long Taken, long? Changed = null, string? Change = null)
{
    public long Routed { get; init; }
    /// <summary>Sample only observable changes. A command may have no tracked immediate effect.</summary>
    public SceneCommand WithChange(string? change) =>
        change == null ? this : this with { Change = change, Changed = Environment.TickCount64 };
}

/// <summary>Device milliseconds for a scene step, including the nested dialogue loop.</summary>
public readonly record struct SceneStepTiming(string Scene, long Start, long End, SceneCommand? Command,
    bool Moving, bool Saved, int Collections);

/// <summary>Allows the diagnostic host to correlate scene work with acquisition of the next image.</summary>
public interface ISceneStepObserver
{
    void ObserveStep(SceneStepTiming timing);
}

/// <summary>Called under the frame lock. A copy can skip multiple producer publications.</summary>
public interface ICombatResponseTrace
{
    void Published(int sequence, long time);
    bool Acquired(int sequence, long pollStart);
}

/// <summary>Optional B experiment. A successful handoff owns a copy, never the game buffer.</summary>
public interface ICombatFrameTransfer
{
    ICombatResponseTrace? ResponseTrace { set; }
    void BeginCombatTransfer(bool onDemand);
    bool TryPublishCombat565(ReadOnlySpan<ushort> pixels);
}
#endif

/// <summary>Lets a scene limit a blocking presenter to the time left before its next update.</summary>
public interface IFrameWaitLimiter
{
    /// <summary>Read on the game thread immediately before waiting. Null restores normal presentation.</summary>
    Func<int>? WaitBudgetMilliseconds { set; }
}

/// <summary>
/// Transfers complete 32-bit BGRA frames from the game thread to a platform presenter.
/// <see cref="SetFrameSize"/> establishes the dimensions required by the next frame;
/// <see cref="Present"/> consumes the span synchronously, so callers may reuse its memory on return.
/// Implementations may pace the producer, but must not advance game simulation or retain the span.
/// </summary>
public interface IFramePresenter
{
    /// <summary>Updates the display surface size without changing the logical frame dimensions.</summary>
    void Resize(int width, int height);

    /// <summary>Sets the dimensions of each subsequent tightly packed BGRA frame.</summary>
    void SetFrameSize(int width, int height);

    /// <summary>Consumes a tightly packed BGRA frame before returning; may wait to pace presentation.</summary>
    void Present(ReadOnlySpan<uint> pixels);

    /// <summary>Repeated presentations with the same token have identical pixels. Hosts may reuse their last copy.</summary>
    void PresentCached(ReadOnlySpan<uint> pixels, object token) => Present(pixels);
}
