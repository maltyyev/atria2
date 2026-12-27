#if ATRIA_FRAME_STATS
using Atria.Core.Contracts.Presentation;

namespace Atria.Core.Game.Combat;

/// <summary>Manual commands only. Never polls an input, advances an actor or retains a game buffer.</summary>
internal sealed class CombatResponseProbe : ICombatResponseTrace
{
    internal readonly record struct Pose(int Motion, int Sequence, int Attack, int Jump, int X, int Y,
        int Facing, int SpriteX, int SpriteY, object? Sprite, int Owner, int Role)
    {
        internal static Pose Of(CombatActorImage image)
        {
            var a = image.State;
            return new(a.Motion, image.Animation!.SequenceIndex, a.AttackIndex, a.JumpStage, a.AnchorX,
                a.Depth, a.Facing, a.SpriteX, a.SpriteY, image.Animation.CurrentSprite, image.ControlPlayer, a.ControlRole);
        }

        internal bool VisuallyDiffers(Pose old) => SpriteX != old.SpriteX || SpriteY != old.SpriteY
            || Facing != old.Facing || !ReferenceEquals(Sprite, old.Sprite);
    }

    private struct Sample
    {
        internal SceneCommand Command;
        internal int Actor, Player, Flags, Motion, First, Copied;
        internal long Reaction, PoseTime, Published, PollStart;
        internal string? Outcome;
    }

    // The game thread owns pending commands. Only Published and Acquired share the frame lock.
    private readonly Sample[] samples = new Sample[256];
    private readonly int[] pending = [-1, -1], prepared = [-1, -1], published = [-1, -1];
    private readonly Pose[] previous = new Pose[2], expected = new Pose[2];
    private int count, overflow, actor, player, flags, start;
    private Pose before;
    private bool processing;
    internal bool Discarding { get; set; }

    internal void Begin(int slot, int owner, int actionFlags, Pose pose)
    {
        processing = true;
        Discarding = false;
        actor = slot;
        player = owner;
        flags = actionFlags;
        before = pose;
        start = count;
    }

    internal void Read(SceneCommand input)
    {
        if (!processing) return;
        if (count == samples.Length) { overflow++; return; }
        samples[count++] = new() { Command = input, Actor = actor, Player = player, Flags = flags,
            Outcome = Discarding ? "discarded" : null };
    }

    internal void End(Pose after)
    {
        processing = false;
        int selected = -1;
        for (int i = start; i < count; i++)
        {
            ref var s = ref samples[i];
            if (s.Outcome != null) continue;
            if (s.Command.CaptureContext != s.Command.ReadContext) s.Outcome = "context";
            else if (after == before) s.Outcome = "unchanged";
            else if (selected >= 0) s.Outcome = "combined";
            else selected = i;
        }
        if (selected < 0) return;
        ref var action = ref samples[selected];
        action.Reaction = Environment.TickCount64;
        action.Motion = after.Motion;
        // Switching is confirmed by ownership. A HUD change isn't a new sprite pose.
        bool switched = before.Owner != after.Owner || before.Role != after.Role;
        action.Outcome = switched ? "control" : "noPose";
        pending[player] = switched ? -1 : selected;
        previous[player] = before;
        expected[player] = after;
    }

    internal void Prepare(ReadOnlySpan<CombatActorImage> actors)
    {
        for (int p = 0; p < pending.Length; p++)
        {
            prepared[p] = -1;
            int i = pending[p];
            if (i < 0) continue;
            var image = actors[samples[i].Actor];
            var a = image.State;
            if (a.Active == 0 || a.SpawnCondition != 0 || image.ControlPlayer != p || image.Animation == null)
                pending[p] = -1;
            else PreparePlayer(p, Pose.Of(image));
        }
    }

    internal void PreparePlayer(int p, Pose current)
    {
        int i = pending[p];
        if (i < 0) return;
        ref var action = ref samples[i];
        var target = expected[p];
        // Never attribute a replacement attack, hit reaction or return to idle to an old button.
        if (target.Motion != current.Motion || target.Sequence != current.Sequence || target.Attack != current.Attack)
        {
            pending[p] = -1;
            return;
        }
        if (!current.VisuallyDiffers(previous[p])) return;
        if (action.PoseTime == 0) action.PoseTime = Environment.TickCount64;
        prepared[p] = i;
    }

    public void Published(int sequence, long time)
    {
        for (int p = 0; p < prepared.Length; p++)
        {
            int i = published[p] = prepared[p];
            prepared[p] = -1;
            if (i < 0) continue;
            ref var action = ref samples[i];
            if (action.First == 0)
            {
                action.First = sequence;
                action.Published = time;
            }
            if (action.Copied != 0 && pending[p] == i) pending[p] = -1;
        }
    }

    public bool Acquired(int sequence, long pollStart)
    {
        bool trace = false;
        foreach (int i in published)
        {
            if (i < 0 || samples[i].Copied != 0) continue;
            samples[i].Copied = sequence;
            samples[i].PollStart = pollStart;
            trace = true;
        }
        return trace;
    }

    internal void Report(TextWriter output)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine($"CombatResponses count={count} overflow={overflow}.");
        foreach (ref readonly var s in samples.AsSpan(0, count))
        {
            var c = s.Command;
            string outcome = s.Copied > 0 ? "copied" : s.First > 0 ? "unread" : s.Outcome ?? "unknown";
            text.AppendLine($"CombatResponse id={c.Id} device={c.Device} player={s.Player} actor={s.Actor} action={c.Action} held={c.Held} flags={s.Flags} motion={s.Motion} outcome={outcome} inputMs={c.Captured} routedMs={c.Routed} readMs={c.Taken} reactionMs={s.Reaction} poseMs={s.PoseTime} first={s.First} publishMs={s.Published} sequence={s.Copied} pollMs={s.PollStart}.");
        }
        output.Write(text.ToString());
    }
}
#endif
