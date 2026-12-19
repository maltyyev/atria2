using Atria.Core.Resources.Codecs;

namespace Atria.Core.Game.Combat;

/// <summary>Sprite and projection captured before later hits or animation changes can move the actor.</summary>
internal readonly record struct CombatDrawItem(int X, int Y, int Depth, int Code, SpriteFrame? Sprite, int Divisor = 0, ushort Color = 0);

/// <summary>Single-owner draw data. Reused on the next logical step, never shared with the display thread.</summary>
internal sealed class CombatVisualFrame(CombatSceneRuntime runtime, CombatCameraBounds camera, CombatCameraShake shake)
{
    internal List<CombatDrawItem> Items { get; } = new(runtime.Actors.Count + CombatParticleSystem.Capacity);
    internal int Detail { get; private set; }
    internal int ShakeX { get; private set; }
    internal uint ArtworkTick { get; private set; }
    internal (int X, int Y) Primary { get; private set; }
    internal (int X, int Y)? Secondary { get; private set; }
    internal ulong Serial { get; private set; }
    internal uint Milliseconds { get; private set; }

    /// <summary>Expire flash immunity before the particle pass. Selection and XP preserve actor counters.</summary>
    internal void PrepareActors(int visualDetail, bool advanceActors = true)
    {
        Items.Clear();
        if (advanceActors) ArtworkTick++;
        Detail = visualDetail;
        ShakeX = shake.AdvanceVisual();
        for (int actorIndex = 0; actorIndex < runtime.Actors.Count; actorIndex++)
        {
            CombatActorImage image = runtime.Actors[actorIndex];
            CombatActorState a = image.State;
            if (a.SpawnCondition != 0 || a.Active == 0)
            {
                continue;
            }

            if (image.Animation is null || image.Binding is null)
            {
                throw new InvalidOperationException("Visible combat actor lacks actual bindings.");
            }

            int code = unchecked((sbyte)a.Facing);
            if (a.Motion == 4)
            {
                code = -code;
            }

            int divisor = 0;
            ushort color = unchecked((ushort)a.FlashColor);
            if (advanceActors)
            {
                if (a.FlashTicks > 0)
                {
                    if ((a.FlashTicks & 15) == 15)
                    {
                        a.FlashPhase = a.FlashPhase == 0 ? 1 : 0;
                    }

                    if (a.FlashPhase != 0 && color != 0)
                    {
                        code = unchecked((sbyte)a.Facing) * 6;
                    }

                    a.FlashTicks = a.FlashTicks - 1;
                    if (a.FlashTicks == 0)
                    {
                        a.Invulnerable = 0;
                    }
                }

                if (a.Rank == 0)
                {
                    if (a.DeathFadeTicks != 0)
                    {
                        a.DeathFadeTicks = a.DeathFadeTicks - 1;
                    }

                    divisor = Math.Max(1, 5 - (a.DeathFadeTicks >> 3));
                    code = unchecked((sbyte)a.Facing) * 7;
                }

                if (a.Translucent != 0)
                {
                    code = unchecked((sbyte)a.Facing) * 5;
                }

                if (image.Binding.Info.Type > 45)
                {
                    code *= 6;
                    color = 0x4208;
                }
            }

            if (image.Binding.Info.Type is 13 or 25 or 26)
            {
                code = unchecked((sbyte)a.Facing);
                if (a.Motion == 4)
                {
                    code = -code;
                }

                code *= 5;
            }

            if (unchecked((sbyte)a.Team) > 99 && actorIndex < runtime.Scene.PartyStartIndex)
            {
                code *= 12;
            }

            if (a.Invulnerable > 10)
            {
                code *= 5;
            }

            Items.Add(new(a.SpriteX, a.SpriteY, a.Depth, code, image.Animation.CurrentSprite, divisor, color));
        }
    }

    /// <summary>Record the camera after all particle effects. Skipped images need no depth sort.</summary>
    internal void Complete(uint milliseconds)
    {
        Serial++;
        Milliseconds = milliseconds;
        Primary = (camera.Primary.X, camera.Primary.Y);
        Secondary = camera.Secondary is { } layer ? (layer.X, layer.Y) : null;
    }

    /// <summary>Order only the display list, preserving the original swap order for equal depths.</summary>
    internal List<CombatDrawItem> InDepthOrder()
    {
        for (int i = 0; i < Items.Count - 1; i++)
        {
            for (int j = i + 1; j < Items.Count; j++)
            {
                if (Items[j].Depth < Items[i].Depth)
                {
                    (Items[i], Items[j]) = (Items[j], Items[i]);
                }
            }
        }
        return Items;
    }
}
