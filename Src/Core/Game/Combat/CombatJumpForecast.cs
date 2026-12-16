using Atria.Core.Presentation.Combat;
using Atria.Core.Resources.Codecs;

namespace Atria.Core.Game.Combat;

/// <summary>Predict an airborne hit without advancing the live actor or consuming random numbers.</summary>
internal sealed class CombatJumpForecast
{
    private readonly CombatActorState preview = new();
    private readonly CombatAnimationCursor cursor;
    private Query? previous;
    private bool reachable;

    internal CombatJumpForecast(CombatInfoCharacter info, CombatAnimationAssets assets)
    {
        cursor = new(preview, info, assets);
    }

    // One entry per animation binding. Include the clock and every live input used by the forecast
    // and CanHit, since another actor can move or change vulnerability within the same millisecond.
    private readonly record struct Query(
        uint Now, uint Interval, int Attack, int Active, int Health, byte Team, byte Facing,
        int AnchorX, int AnchorY, int SpriteX, int SpriteY, int Depth, int JumpStage,
        int JumpOriginMotion, int JumpSequenceIndex, short JumpFrameIndex, int JumpX, int JumpY,
        int JumpRiseTicks, int HorizontalVelocity, int VerticalVelocity, int MovementInterval,
        int MovementDeadline, int JumpFrameInterval, int JumpAnimationDeadline, int Haste, int Slow,
        byte TargetTeam, int TargetHealth, int TargetDepth, short Left, short Top, short Right, short Bottom,
        int Priority, int Invulnerable, ushort FramePriority, uint FrameFlags);

    internal bool CanReach(CombatActorState a, CombatActorImage target, int attack, uint now, uint interval)
    {
        var t = target.State;
        var frame = target.Animation!.CurrentFrame;
        var query = new Query(now, interval, attack, a.Active, a.Health, a.Team, a.Facing,
            a.AnchorX, a.AnchorY, a.SpriteX, a.SpriteY, a.Depth, a.JumpStage,
            a.JumpOriginMotion, a.JumpSequenceIndex, a.JumpFrameIndex, a.JumpX, a.JumpY,
            a.JumpRiseTicks, a.HorizontalVelocity, a.VerticalVelocity, a.MovementInterval,
            a.MovementDeadline, a.JumpFrameInterval, a.JumpAnimationDeadline, a.Haste, a.Slow,
            t.Team, t.Health, t.Depth, t.HurtLeft, t.HurtTop, t.HurtRight, t.HurtBottom,
            t.HitPriority, t.Invulnerable, frame.HitPriority, frame.FinalDword);
        if (previous == query) return reachable;
        reachable = Simulate(in query, t, frame);
        previous = query;
        return reachable;
    }

    private bool Simulate(in Query query, CombatActorState target, AnimationFrame frame)
    {
        preview.Active = query.Active;
        preview.Health = query.Health;
        preview.Team = query.Team;
        preview.Facing = query.Facing;
        preview.AnchorX = query.AnchorX;
        preview.AnchorY = query.AnchorY;
        preview.SpriteX = query.SpriteX;
        preview.SpriteY = query.SpriteY;
        preview.Depth = query.Depth;
        preview.JumpStage = query.JumpStage;
        preview.JumpOriginMotion = query.JumpOriginMotion;
        preview.JumpSequenceIndex = query.JumpSequenceIndex;
        preview.JumpX = query.JumpX;
        preview.JumpY = query.JumpY;
        preview.JumpRiseTicks = query.JumpRiseTicks;
        preview.HorizontalVelocity = query.HorizontalVelocity;
        preview.VerticalVelocity = query.VerticalVelocity;
        preview.MovementInterval = query.MovementInterval;
        preview.MovementDeadline = query.MovementDeadline;
        preview.JumpFrameInterval = query.JumpFrameInterval;
        preview.JumpAnimationDeadline = query.JumpAnimationDeadline;
        preview.Haste = query.Haste;
        preview.Slow = query.Slow;
        cursor.BindJumpSequence(query.JumpSequenceIndex, false);
        preview.JumpFrameIndex = query.JumpFrameIndex;
        uint now = query.Now;
        cursor.BeginVariation(query.Attack, now);
        const int MaximumJumpForecastSteps = 128;
        for (int step = 0; step < MaximumJumpForecastSteps && preview.JumpStage != 0; step++)
        {
            cursor.RebindFromFrameCounter();
            CombatSpriteProjection.Update(preview, cursor.Info.Type, cursor.CurrentFrame, cursor.CurrentSprite);
            CombatJumpRuntime.Step(preview, cursor.Info, cursor, now);
            CombatHitEligibility.RebuildRectangles(preview, cursor.CurrentSprite);
            if (cursor.CurrentFrame.Damage > 0 && CombatHitEligibility.CanHit(0, 1, preview, cursor.Info.Type,
                cursor.CurrentFrame, target, frame, testHitLatch: false))
            {
                return true;
            }
            if (preview.Motion != (int)CombatMotionKind.Attack)
            {
                return false;
            }
            now += Math.Max(1, query.Interval);
        }
        return false;
    }
}
