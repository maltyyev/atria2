using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.Town;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Presentation.Town;

public sealed class TownLeaveModalRenderer
{
    private readonly SpriteFile etc;
    private readonly BitmapFont font;
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> messages;
    private ReadOnlyMemory<byte> yes => messages[171];
    private ReadOnlyMemory<byte> no => messages[172];
    public TownLeaveModalRenderer(SpriteFile etc, BitmapFont activeFont, ReadOnlySpan<byte> textMessages)
    {
        this.etc = etc;
        font = activeFont;
        messages = GameText.Messages(LegacyTextTables.ParseMessages(textMessages));
    }

    public void Draw(TownFrame frame, Span<ushort> target, Span<uint> overlay = default)
    {
        if (!frame.LeaveConfirmation || target.Length != 640 * 480)
        {
            throw new ArgumentException("Invalid town leave frame.");
        }

        UiRaster.TintHalf(target, 640, 480, 640, 206, 174, 228, 100, 0, overlay);
        UiRaster.DrawPanel(etc, 192, 160, 6, 2, target, overlay: overlay);
        DrawLine(yes.Span, 192, frame.LeaveYes, frame.LeaveFlash, target, overlay);
        DrawLine(no.Span, 236, !frame.LeaveYes, frame.LeaveFlash, target, overlay);
    }

    private void DrawLine(ReadOnlySpan<byte> text, int y, bool selected, int flash, Span<ushort> target, Span<uint> overlay)
    {
        if (!selected)
        {
            font.DrawText(text, target, 640, 480, 640, 232, y, 0x7bef, overlay: overlay);
            return;
        }

        if (flash != 0)
        {
            font.DrawText(text, target, 640, 480, 640, 232, y, flash == 2 ? (ushort)0xffff : (ushort)0xffe0, overlay: overlay);
            return;
        }

        font.DrawText(text, target, 640, 480, 640, 233, y + 1, 0, overlay: overlay);
        UiRaster.DrawStyledText(font, text, NativeUiPalette.Selected, 0, target, 640, 480, 640, 232, y, overlay: overlay);
    }
}
