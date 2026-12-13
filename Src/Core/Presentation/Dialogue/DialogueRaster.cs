using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.Dialogue;
using Atria.Core.Game.Progression;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Presentation.Dialogue;

public static class DialogueRaster
{
    public static void Draw(
        DialogueRequest request,
        DialogueFrame frame,
        SpriteFile tiles,
        SpriteFrame? face,
        BitmapFont smallFont,
        Span<ushort> target,
        int width = 640,
        int height = 480,
        int stride = 640,
        int textPhase = 0,
        Span<uint> overlay = default
    )
    {
        if (stride < width || (long)stride * height > target.Length || width < 0 || height < 0)
        {
            throw new ArgumentException("Invalid dialogue raster.");
        }

        if (smallFont.Width != 8 || smallFont.Height != 16)
        {
            throw new ArgumentException("Dialogue requires small ENG font.");
        }

        if (request.Placement is 0 or 1)
        {
            if (face is null)
            {
                throw new InvalidDataException("Native face placement requires a loaded face sprite.");
            }

            bool alpha = face.Runs.Any(run => run.Alpha.Length != 0);
            int inset = alpha ? 0 : -64;
            SpriteRaster.Draw565(
                face,
                target,
                width,
                height,
                stride,
                request.Placement == 0 ? inset : width - inset - face.Width,
                480 - face.Height + frame.OpeningOffset,
                blend: alpha ? SpriteBlend.AlphaPercent : SpriteBlend.Copy,
                mirrored: request.Placement == 0,
                overlay: overlay
            );
        }

        int x = frame.PanelX, y = frame.PanelY + frame.OpeningOffset;
        for (int row = Math.Max(0, y + 13); row < Math.Min(height, y + 83); row++)
        {
            for (int column = Math.Max(0, x + 13); column < Math.Min(width, x + 467); column++)
            {
                int p = row * stride + column;
                target[p] = (ushort)((target[p] & 0xe79c) >> 2);
                if (!overlay.IsEmpty) OverlaySurface.Blend565(overlay, p, 0, 191);
            }
        }

        UiRaster.DrawPanel(tiles, x, y, 13, 1, target, width, height, stride, true, overlay);
        if (!frame.TextVisible)
        {
            return;
        }

        for (int row = 0; row < 4; row++)
        {
            int line = frame.FirstLine + row;
            if (line >= (request.DisplayLines?.Length ?? request.Lines.Count))
            {
                continue;
            }

            smallFont.DrawText(request.DisplayLines is { } display ? display[line] : GameText.Decode(request.Lines[line].Span), target, width, height, stride, x + 25, y + 18 + row * 16, 0, overlay: overlay);
        }

        for (int row = 0; row < 4; row++)
        {
            int line = frame.FirstLine + row;
            if (line >= (request.DisplayLines?.Length ?? request.Lines.Count))
            {
                continue;
            }

            if (request.IsQuestion && (request.ChoiceByRow is { } choices ? choices[line] == choices[frame.SelectedLine] : row == frame.SelectedLine))
            {
                UiRaster.DrawStyledText(smallFont, request.DisplayLines is { } display ? display[line] : GameText.Decode(request.Lines[line].Span), NativeUiPalette.Dialogue, textPhase, target, width, height, stride, x + 24, y + 17 + row * 16, overlay: overlay);
            }
            else
            {
                smallFont.DrawText(request.DisplayLines is { } display ? display[line] : GameText.Decode(request.Lines[line].Span), target, width, height, stride, x + 24, y + 17 + row * 16, 0xffff, overlay: overlay);
            }
        }

        if (request.IsQuestion)
        {
            SpriteRaster.Draw565(tiles.Frames[13], target, width, height, stride, x + 30 + frame.ArrowXOffset, 385 + (frame.SelectedLine - frame.FirstLine) * 16 + frame.ArrowYOffset, overlay: overlay);
        }
        else
        {
            SpriteRaster.Draw565(tiles.Frames[19], target, width, height, stride, x + 444, 446 - frame.ArrowYOffset, SpriteBlend.HalfType3, overlay: overlay);
            SpriteRaster.Draw565(tiles.Frames[19], target, width, height, stride, x + 444, 448 - frame.ArrowYOffset, overlay: overlay);
        }
    }
}
