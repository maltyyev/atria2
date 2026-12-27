using Atria.Core.Game.Exploration;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;

namespace Atria.Core.Game.Combat;

/// <summary>One serial owner for recovered actor/hit/visual stages. Caller supplies opportunities; no assumed frequency.</summary>
public sealed class CombatExecutionRuntime : ICombatControlEffects
{
    public CombatSceneRuntime Runtime => entry.Runtime;

    private readonly CombatEntryPreparation entry;
    private readonly GameState state;
    private readonly Func<int> nextRandom, attenuation;
    private readonly Action<int, uint> rankNotice, itemNotice;
    private readonly Action<int> sound;
    private readonly Action<CombatParticleState> collide;
    private readonly Action<CombatParticleState, int> transform;
    private readonly Func<bool> magicActive;
    private readonly Func<byte, bool> query;
    private readonly CombatParticleImpactAdapter impacts;
    private readonly CombatHitPass hitPass;
    private readonly ushort[] pixels = new ushort[640 * 480];
    private uint now;
    public CombatParticleSystem Particles
    {
        get;
    }
    public CombatHitExecutor Hits
    {
        get;
    }
    public CombatParticleMagicRuntime Magic
    {
        get;
    }
    public CombatCameraBounds Camera
    {
        get;
    }
    public CombatActorController Controller
    {
        get;
    }
    public CombatFrameRuntime Frames
    {
        get;
    }
    private readonly CombatSceneRenderer renderer;
    private readonly CombatHudRaster hudRaster;
    private readonly CombatVisualFrame frame;
    private readonly CombatHudFrame hud = new();
    private CombatGlobalUiRaster? overlay;
    private CombatUiFrame uiFrame;
    internal ulong FrameSerial => frame.Serial;
    internal uint FrameTime => frame.Milliseconds;
    internal ulong RenderedSerial { get; private set; }
    public bool HasCachedFrame => FrameSerial != 0;

    /// <summary>Resolve the latest logical step on demand. Repeated reads reuse its completed pixels.</summary>
    public ReadOnlyMemory<ushort> CachedFrame
    {
        get
        {
            if (RenderedSerial != FrameSerial)
            {
                renderer.DrawWorldAndMenu(frame, pixels);
                hudRaster.Draw(hud, pixels);
                overlay?.Draw(uiFrame, pixels);
                RenderedSerial = FrameSerial;
            }
            return pixels;
        }
    }

    public bool GlobalEffectBusy => Magic.ActiveMagic is not null;
    public int VisualDetail
    {
        get => Frames.VisualDetail; set => Frames.VisualDetail = value;
    }

    public CombatExecutionRuntime(
        string root,
        CombatEntryPreparation entry,
        GameState state,
        LegacyRandom random,
        ControlBindings bindings,
        CombatScanInput input,
        Func<int> currentAttenuation,
        Action<int, uint> showRankNotice,
        Action<int, uint> showConsumedItemNotice
    )
    {
        if (!entry.PartyBound)
        {
            throw new InvalidOperationException("Execution requires actual completed party binding.");
        }

        this.entry = entry;
        this.state = state;
        nextRandom = random.Next;
        query = input.Query;
        attenuation = currentAttenuation;
        rankNotice = showRankNotice;
        itemNotice = showConsumedItemNotice;
        sound = PlaySound;
        Particles = CombatParticleSystem.Load(root);
        Hits = new(entry.Runtime, state, nextRandom, SpawnHitParticle, sound);
        Magic = new(root, entry.Runtime, Particles, Hits, () => now, nextRandom, sound, ApplyScreenEffect)
        {
            GlobalDepth = entry.Runtime.Scene.Header73
        };
        Camera = entry.Assets.CreateCamera(entry.Runtime, Particles.Translate);
        Controller = new(entry.Runtime, state, bindings, input, this, nextRandom);
        Controller.Spells = new(entry.Runtime, Magic, random);
        Frames = new(entry.Runtime, state, Camera, Controller, this, nextRandom);
        impacts = new(entry.Runtime, Particles, Hits, () => now, () => VisualDetail, sound, Magic.Transform);
        hitPass = new(entry.Runtime, Hits);
        collide = Collide;
        magicActive = () => GlobalEffectBusy;
        transform = Magic.Transform;
        frame = new(entry.Runtime, Camera, Frames.Shake);
        renderer = new(entry.Assets);
        hudRaster = new(entry.Assets);
    }

    //4083d0 tests active magic before invoking this stage. Keep the subsequent hit pass explicit:
    //a frame effect can start magic DURING actor processing without suppressing that same pass's hits.
    public CombatFrameResult AdvanceActors(uint sampledMilliseconds, bool returnOnNoFriendly)
    {
        now = sampledMilliseconds;
        return Frames.Step(now, returnOnNoFriendly);
    }

    public CombatFrameResult AdvanceActors(uint sampledMilliseconds)
    {
        now = sampledMilliseconds;
        return Frames.Step(now);
    }

    public void AdvanceStatuses(uint sampledMilliseconds) => CombatStatusRuntime.Advance(Runtime, Magic.GlobalStatus, sampledMilliseconds);
    public void AdvanceHits(uint sampledMilliseconds)
    {
        now = sampledMilliseconds;
        hitPass.Run(now);
    }

    /// <summary>Advance the old visual tick in order, including impacts and status timers, without drawing pixels.</summary>
    public void AdvanceLogicalVisual(uint sampledMilliseconds, bool advanceActorVisuals = true)
    {
        now = sampledMilliseconds;
        frame.PrepareActors(VisualDetail, advanceActorVisuals);
#if ATRIA_FRAME_STATS
        Controller.Responses?.Prepare(Runtime.ActorSlots);
#endif
        if (!Particles.Advance(frame.Items, now, sound, transform, collide))
            Magic.ReleaseActiveMagic();

        frame.Complete(now);
        hud.Advance(Runtime, Magic.GlobalStatus, now, Controller.CommandSelectionActive);
        overlay = null;
    }

    public void CopyCachedFrame(Span<ushort> destination)
    {
        if (!HasCachedFrame)
        {
            throw new InvalidOperationException("Combat has no completed logical visual frame.");
        }

        if (destination.Length != pixels.Length)
        {
            throw new ArgumentException("Combat target must be640x480.");
        }

        CachedFrame.Span.CopyTo(destination);
    }

    /// <summary>Complete input and ring recovery after the snapshot. New MP and detail appear on the next step.</summary>
    public void CompleteLogicalStep(CombatGlobalUiRuntime ui, CombatGlobalUiRaster raster, uint sampledMilliseconds, bool paused)
    {
        if (!HasCachedFrame)
        {
            throw new InvalidOperationException("Global combat UI requires the preceding world/HUD frame.");
        }

        var recipient = Runtime.ActorSlots[hud.CurrentActorIndex].State;
        VisualDetail = ui.Advance(query, sampledMilliseconds, VisualDetail);
        CombatActorMaintenance.RestoreRingMana(recipient, sampledMilliseconds);
        uiFrame = ui.Capture(Controller.AutomationEnabled, paused);
        overlay = raster;
        RenderedSerial = 0;
    }

#if ATRIA_FRAME_STATS
    internal CombatFrameTimings Timings { get; } = new();
#endif

    public void PlaySound(int id)
    {
#if ATRIA_FRAME_STATS
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        entry.Sounds.Play(id, attenuation());
#if ATRIA_FRAME_STATS
        Timings.Sound(id, started);
#endif
    }
    public void SpawnActorParticle(int actorIndex, int id, uint milliseconds) => Particles.SpawnActor(entry.Runtime.Actors[actorIndex], id, milliseconds, VisualDetail, sound);
    public void ApplyFrameEffect(int actorIndex, int id, int argument, uint milliseconds)
    {
        now = milliseconds;
        Magic.ApplyFrameEffect(actorIndex, id, argument);
    }

    public void ShowConsumedItemNotice(int noticeIndex, uint milliseconds) => itemNotice(noticeIndex, milliseconds);
    public void ShowRankNotice(int rank, uint milliseconds) => rankNotice(rank, milliseconds);
    private void SpawnHitParticle(CombatHitParticle value) => Particles.SpawnPositional(value, now, VisualDetail, sound);
    private void ApplyScreenEffect(uint flags) => Frames.Shake.ApplyFrame(flags);
    private void Collide(CombatParticleState particle) => CombatParticleCollision.Apply(particle, entry.Runtime.ActorSlots, state, magicActive, nextRandom, impacts);
}
