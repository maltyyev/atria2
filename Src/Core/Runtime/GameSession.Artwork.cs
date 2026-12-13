using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Town;
using Atria.Core.Presentation.UI;
using Atria.Core.Game;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private uint townArtworkTick;

    private bool IsArtworkTownActive => townArtworkBuffer is not null && townArtworkLayout is not null && state.Mode == GameMode.Town
        && navigation.ScreenDepth == 0 && !blockingControls && !battleActive && host.Overlay is null;

    private bool PresentCustomSceneFrame()
    {
        if (PresentMainMenu()) return true;
        if (!IsArtworkTownActive || presentedTownFrame is not { } frame) return false;

        var size = window.ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return true;
        var surface = townArtworkBuffer!;
        int artworkWidth = townArtwork!.Manifest.Width, artworkHeight = townArtwork.Manifest.Height;
        var feather = etc.Frames[13];
        int scale = Math.Max(1, artworkHeight / 720);
        int markerX = 0, markerY = 0, labelHeight = 0;
        TextMask? mask = null;
        if (frame.DrawLabel)
        {
            TownArtworkObject selected = townArtworkLayout!.Find(frame.Selection)
                ?? throw new InvalidDataException("Town artwork layout has no selected object.");
            string? key = ResourceLabelKeys.Scene(townAssets!.ResourceId, frame.Selection);
            string label = key is null ? GameText.Decode(townAssets.Scene.GetObject(frame.Selection).GetString(4).Span) : GameText.Get(key);
            mask = UnicodeText.Layout(label, Math.Max(16, artworkHeight / 45), bold: true);
            markerX = selected.LabelX + frame.MotionX * scale;
            markerY = selected.LabelY + frame.MotionY * scale;
            labelHeight = Math.Max(mask.Height + scale, feather.Height * scale);
            surface.Invalidate(markerY, labelHeight);
        }

        var target = surface.Begin(host.OverlayPixels, frame.EffectFrames, frame.DrawEffects, townArtworkTick);
        if (mask is not null)
        {
            SpriteRaster.DrawBgra32(feather, target, artworkWidth, artworkHeight, artworkWidth, markerX, markerY, scale);
            int textX = markerX + (feather.Width + 2) * scale;
            DrawArtworkMask(target, artworkWidth, artworkHeight, mask, 0, textX + scale, markerY + scale);
            DrawArtworkMask(target, artworkWidth, artworkHeight, mask, SpriteRaster.ToBgra32(0xffe0), textX, markerY);
            surface.Invalidate(markerY, labelHeight);
        }

        presenter.Resize(size.Width, size.Height);
        presenter.SetFrameSize(artworkWidth, artworkHeight);
        presenter.Present(surface.Finish());
        return true;
    }

    private static void DrawArtworkMask(Span<uint> target, int width, int height, TextMask mask, uint color, int left, int top)
    {
        for (int row = 0; row < mask.Height; row++)
        {
            int py = top + row;
            if ((uint)py >= (uint)height) continue;
            for (int column = 0; column < mask.Width; column++)
            {
                int px = left + column;
                byte alpha = mask.Coverage[row * mask.Width + column];
                if (alpha != 0 && (uint)px < (uint)width)
                    OverlaySurface.Blend(target, py * width + px, color, alpha);
            }
        }
    }
}
