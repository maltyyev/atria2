using Atria.Core.Game.Combat;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources.Codecs;

namespace Atria.Core.Presentation.Combat;

/// <summary>Rasterizes a completed scene without access to live actors, camera or effects.</summary>
internal sealed class CombatSceneRenderer(CombatBattleAssets assets)
{
    private readonly CombatBackgroundLayer primaryBackground = new(assets.BackgroundWidth, assets.BackgroundHeight, assets.Background);

    internal void DrawWorldAndMenu(CombatVisualFrame frame, ushort[] target)
    {
        if (target.Length != 640 * 480)
        {
            throw new ArgumentException("Combat target must be640x480.");
        }

        assets.Menu.CopyTo(target, 400 * 640);
        if (assets.Artwork is { } artwork)
        {
            var scroll = frame.Secondary ?? frame.Primary;
            artwork.DrawBackdrop(scroll.X, scroll.Y, frame.Secondary is null ? frame.ShakeX : 0, frame.ArtworkTick);
            DrawQueue(frame, artwork.World, CombatArtwork.WorldWidth, CombatArtwork.WorldWidth, artwork.ActorOffset);
            artwork.CopyCenter(target);
        }
        else
        {
            primaryBackground.Draw(target, frame.Primary, frame.ShakeX);
            assets.Secondary?.Draw(target, frame.Secondary ?? throw new InvalidOperationException("Second battle bitmap requires its native scroll layer."));
            DrawQueue(frame, target, 640, 639, 0);
        }
    }

    private static void DrawQueue(CombatVisualFrame frame, ushort[] target, int stride, int rightEdge, int offset)
    {
        var queue = frame.InDepthOrder();
        int detail = frame.Detail;
        RasterClip clip = new(0, 0, rightEdge, 400);
        for (int i = 0; i < queue.Count; i++)
        {
            CombatDrawItem item = queue[i] with { X = queue[i].X + offset };
            if (item.Y < 0)
            {
                continue;
            }

            if (item.Code is 999 or -999)
            {
                CombatSpecialRaster.DrawCrosshair(target, stride, clip, offset);
                continue;
            }

            SpriteFrame sprite = item.Sprite ?? throw new NotSupportedException("Combat special null-sprite draw command requires its dedicated raster.");
            int code = Math.Abs(item.Code);
            bool mirrored = item.Code < 0;
            switch (code)
            {
                case 1:
                    if (detail < 2)
                    {
                        Shadow(item, sprite, target, stride, mirrored, clip);
                    }

                    SpriteRaster.Draw565(sprite, target, stride, target.Length / stride, stride, item.X, item.Y, detail == 0 ? SpriteBlend.HalfType3 : SpriteBlend.Copy, mirrored, clip);
                    break;
                case 6:
                    if (detail != 2)
                    {
                        Shadow(item, sprite, target, stride, mirrored, clip);
                    }

                    CombatSpriteEffects.DrawTint(sprite, target, stride, item.X, item.Y, item.Color, mirrored, clip);
                    break;
                case 5:
                    CombatSpecialRaster.DrawHalfAll(sprite, target, stride, item.X, item.Y, mirrored, clip);
                    break;
                case 7:
                    CombatSpriteEffects.DrawFade(sprite, target, stride, item.X, item.Y, item.Divisor, mirrored, clip);
                    break;
                case 8:
                case 10:
                    SpriteRaster.Draw565(sprite, target, stride, target.Length / stride, stride, item.X, item.Y, SpriteBlend.Copy, mirrored, clip);
                    if (code == 8 && item.Depth >= 0 && item.Depth < 400)
                    {
                        int left = Math.Clamp(item.X, 0, rightEdge), right = Math.Clamp(unchecked(item.X + sprite.Width), 0, rightEdge);
                        if (right > left)
                        {
                            target.AsSpan(item.Depth * stride + left, right - left).Clear();
                        }
                    }

                    break;
                case 11:
                    CombatSpriteEffects.DrawAlpha(sprite, target, stride, item.X, item.Y, mirrored, clip);
                    break;
                case 12:
                    CombatSpriteEffects.DrawPacketColor(sprite, target, stride, item.X, item.Y, 0x7bef, mirrored, clip);
                    break;
                default:
                    if (detail < 2)
                    {
                        Shadow(item, sprite, target, stride, mirrored, clip);
                    }

                    SpriteRaster.Draw565(sprite, target, stride, target.Length / stride, stride, item.X, item.Y, detail == 0 ? SpriteBlend.HalfType3 : SpriteBlend.Copy, mirrored, clip);
                    break;
            }
        }
    }

    private static void Shadow(CombatDrawItem item, SpriteFrame sprite, ushort[] target, int stride, bool mirrored, RasterClip clip) => CombatShadowRaster.Draw(sprite, target, stride, target.Length / stride, stride, item.X, item.Depth - sprite.Height - 10, mirrored, clip);
}
