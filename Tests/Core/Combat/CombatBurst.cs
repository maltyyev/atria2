using Atria.Core.Game.Combat;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Resources;

namespace Tests.Core.Combat;

/// <summary>
/// Experimental clock for a replay with a known number of opportunities at each input sample.
/// No wall clock, window polling, sleep policy or production coordinator participates in this path.
/// </summary>
internal sealed class CombatBurst
{
    private readonly CombatScanInput input;
    private readonly CombatGlobalUiRuntime ui;
    private readonly CombatGlobalUiRaster raster;
    private readonly LegacyRandom random;
    private readonly ActorOutput[] previous;
    internal CombatExecutionRuntime World { get; }
    internal int Frames { get; private set; }
    internal long Steps { get; private set; }
    internal ulong DiscardedDraws { get; private set; }
    internal CombatFrameResult? Result { get; private set; }

    internal CombatBurst(string root, CombatEntryPreparation entry, GameState state, ControlBindings bindings,
        CombatScanInput input, LegacyRandom random, uint start)
    {
        this.input = input;
        this.random = random;
        var assets = CombatGlobalUiAssets.Load(root);
        ui = new(new CombatRenderSchedule(start), assets.Messages);
        raster = new(assets);
        World = new(root, entry, state, random, bindings, input, () => -10000,
            (rank, _) => ui.ShowRankNotice(rank), (item, _) => ui.ShowConsumedItemNotice(item));
        ui.ShowRankNotice(World.Controller.ControlRank);
        previous = new ActorOutput[entry.Runtime.Actors.Count];
    }

    /// <summary>
    /// Each clock or control edge starts a fresh burst. Two matching changes in RNG position
    /// with otherwise stable outputs are a hypothesis checked against the other simulation.
    /// </summary>
    internal void Resolve(uint time, int count)
    {
        ulong? previousDraws = null;
        var last = default(SceneOutput);
        for (int i = 0; i < count; i++)
        {
            ulong before = random.Calls;
            Steps++;
            World.AdvanceStatuses(time);
            if (!World.GlobalEffectBusy)
            {
                var outcome = World.AdvanceActors(time);
                if (outcome.ReturnCode != 0)
                {
                    Result = outcome;
                    return;
                }
                World.AdvanceHits(time);
            }
            bool frame = time >= ui.Schedule.Deadline;
            if (frame)
            {
                World.AdvanceLogicalVisual(time);
                World.AdvanceGlobalUi(ui, raster, input, time, false);
                ui.Schedule.CompleteLogicalRender(time);
                Frames++;
            }
            if (i + 1 == count) return;

            var camera = World.Camera.Primary;
            var current = new SceneOutput(camera.X, camera.Y, World.Frames.EncounterCounter,
                World.Frames.EmptyPassCounter, World.Particles.NextSlot, World.GlobalEffectBusy);
            bool changed = i == 0 || frame || current != last;
            last = current;
            var actors = World.Runtime.ActorSlots;
            for (int slot = 0; slot < actors.Length; slot++)
            {
                var a = actors[slot].State;
                var output = new ActorOutput(a.Active, a.Health, a.DisplayedHealth, a.Mana, a.SpriteX, a.SpriteY,
                    a.Depth, a.Motion, a.FrameIndex, a.Facing, a.ActionFlags, a.JumpStage, a.HitLatch,
                    World.Runtime.TargetIndices[slot]);
                changed |= previous[slot] != output;
                previous[slot] = output;
            }

            ulong draws = random.Calls - before;
            if (!changed && previousDraws == draws)
            {
                ulong remaining = (ulong)(count - i - 1) * draws;
                DiscardedDraws += remaining;
                for (ulong draw = 0; draw < remaining; draw++) random.Next();
                return;
            }
            previousDraws = changed ? null : draws;
        }
    }

    private readonly record struct SceneOutput(int X, int Y, int Wave, int Empty, int Particle, bool Magic);
    private readonly record struct ActorOutput(int Active, int Health, int Bar, int Mana, int X, int Y,
        int Depth, int Motion, int Frame, int Facing, int Flags, int Jump, int Contact, int Target);
}
