using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.ActionMenu;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Game.Progression;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Presentation.ActionMenu;

public sealed class ActionMenuRenderer
{
    private readonly SpriteFile tiles;
    private readonly BitmapFont font;
    public ActionMenuRenderer(SpriteFile etc, BitmapFont activeFont)
    {
        tiles = etc;
        font = activeFont;
    }

    //0x428d70 +428b50. Draw over a freshly recomposed town/interior frame, not over the previous shaded result.
    public void Draw(ActionMenuFrame frame, Span<ushort> target, Span<uint> overlay = default)
    {
        if (target.Length != 640 * 480 || (uint)frame.Selection >= (uint)frame.Labels.Length)
        {
            throw new ArgumentException("Invalid action menu frame.");
        }

        UiRaster.TintHalf(
            target,
            640,
            480,
            640,
            checked(frame.X + 14),
            checked(frame.Y + 14),
            checked(frame.HorizontalTiles * 32 + 36),
            checked(frame.VerticalTiles * 32 + 36),
            0,
            overlay
        );
        UiRaster.DrawPanel(tiles, frame.X, frame.Y, frame.HorizontalTiles, frame.VerticalTiles, target, arrows: true, overlay: overlay);
        int x = checked(frame.X + 45);
        // Native spaces text according to ROW COUNT parity, independent of font or tile count.
        int startY = checked(frame.Y + ((frame.Labels.Length & 1) == 0 ? 52 : 38));
        for (int i = 0; i < frame.Labels.Length; i++)
        {
            int y = checked(startY + i * 32);
            string text = GameText.Decode(frame.Labels[i].Span).Trim();
            int textWidth = (frame.HorizontalTiles + 2) * 32 - 67;
            if (i != frame.Selection)
            {
                TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x, y, x + textWidth, y + 32), 0x7bef, wrap: true, overlay: overlay);
                continue;
            }

            // Four diagonal black copies create the native outline; preserve draw order.
            TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x + 1, y + 1, x + 1 + textWidth, y + 1 + 32), 0, wrap: true, overlay: overlay);
            TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x + 1, y - 1, x + 1 + textWidth, y - 1 + 32), 0, wrap: true, overlay: overlay);
            TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x - 1, y + 1, x - 1 + textWidth, y + 1 + 32), 0, wrap: true, overlay: overlay);
            TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x - 1, y - 1, x - 1 + textWidth, y - 1 + 32), 0, wrap: true, overlay: overlay);
            if (frame.Flash == 0)
            {
                TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x, y, x + textWidth, y + 32), 0xffff, NativeUiPalette.Selected, wrap: true, overlay: overlay);
            }
            else
            {
                TextBoxRaster.Draw(font, text, target, 640, 480, 640, new(x, y, x + textWidth, y + 32), frame.Flash == 2 ? (ushort)0xffff : (ushort)0xffe0, wrap: true, overlay: overlay);
            }
        }
    }
}
