using System.Buffers.Text;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Presentation.Progression;

/// <summary>4247b0,426a50 and409a30. Input bytes remain CP1251 glyph IDs; no Unicode reflow.</summary>
public sealed class ExperienceAllocationRaster(SpriteFile etc, BitmapFont smallFont, IReadOnlyList<ReadOnlyMemory<byte>> battleLabels, X87Precision precision)
{
    public const int VisibleRows = 6;
    private const int LevelLabelX = 207;
    private const int BarLeft = 272;
    private const int BarRight = 407;
    private const int BarWidth = BarRight - BarLeft;

    public void Draw(
        IReadOnlyList<PartyMember> party,
        ReadOnlySpan<int> allocation,
        int selectedActor,
        int mode,
        short extraReward,
        Span<ushort> target,
        int width = 640,
        int height = 480,
        int stride = 640,
        HeroCatalog? heroCatalog = null, Span<uint> overlay = default
    )
    {
        if (party.Count != allocation.Length || battleLabels.Count < 50 || smallFont.Width != 8 || smallFont.Height != 16)
        {
            throw new ArgumentException("Incomplete native XP UI assets/state.");
        }

        if (width < 0 || height < 0 || stride < width || (long)stride * height > target.Length)
        {
            throw new ArgumentException("Invalid XP raster.");
        }

        UiRaster.TintHalf(target, width, height, stride, 124, 114, 452, 196, 0, overlay);
        UiRaster.DrawPanel(etc, 110, 100, 13, 5, target, width, height, stride, overlay: overlay);
        Span<byte> text = stackalloc byte[512];
        int first = Math.Max(0, selectedActor - VisibleRows + 1);
        heroCatalog ??= HeroCatalog.Default;
        for (int actor = first; actor < Math.Min(party.Count, first + VisibleRows); actor++)
        {
            var member = party[actor];
            if (member.MemberStatus == 0)
            {
                continue;
            }

            int row = 141 + (actor - first) * 22;
            if (actor == selectedActor)
            {
                Fill(target, width, height, stride, 136, row - 14, 204, row + 4, 0x000f, overlay);
            }

            smallFont.DrawText(heroCatalog[actor].Name, target, width, height, stride, 139, row - 12, NativeUiPalette.Normal[4], overlay: overlay);
            int xp = member.Experience, next = member.NextExperience, level = member.Level, length = 0;
            Append(xp, text, ref length);
            text[length++] = (byte)'+';
            Append(allocation[actor], text, ref length);
            text[length++] = (byte)'/';
            Append(next, text, ref length);
            smallFont.DrawText(text[..length], target, width, height, stride, 419, row - 12, NativeUiPalette.Normal[4], overlay: overlay);
            string rank = level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string levelLabel = GameText.Format("ui.progression.level", ("level", rank));
            smallFont.DrawText(levelLabel, target, width, height, stride, LevelLabelX, row - 12, 0xffe0, overlay: overlay);
            int earnedEnd = BarLeft + Math.Clamp(ExperienceBarMath.Ratio(BarWidth, next, xp, precision), 0, BarWidth);
            int awardEnd = earnedEnd + Math.Clamp(ExperienceBarMath.Ratio(BarWidth, next, allocation[actor], precision), 0, BarRight - earnedEnd);
            if (earnedEnd > BarLeft)
            {
                Gradient(target, width, height, stride, BarLeft, earnedEnd, row - 10, row, ExperiencePalette.Earned, overlay);
            }

            if (awardEnd > earnedEnd)
            {
                Gradient(target, width, height, stride, earnedEnd, awardEnd, row - 10, row, ExperiencePalette.Award, overlay);
            }

            if (awardEnd < BarRight)
            {
                Gradient(target, width, height, stride, awardEnd, BarRight, row - 10, row, ExperiencePalette.Remaining, overlay);
            }
        }

        if (extraReward != 0)
        {
            int length = 0;
            Copy(battleLabels[48].Span, text, ref length);
            text[length++] = (byte)' ';
            Append(extraReward / 10, text, ref length);
            text[length++] = (byte)' ';
            Copy(battleLabels[49].Span, text, ref length);
            smallFont.DrawText(text[..length], target, width, height, stride, 350, 293, 0, overlay: overlay);
            smallFont.DrawText(text[..length], target, width, height, stride, 349, 292, NativeUiPalette.Normal[0], overlay: overlay);
        }

        for (int i = 0; i < 3; i++)
        {
            int x = 149 + i * 140;
            ReadOnlySpan<byte> label = battleLabels[42 + i].Span;
            int nul = label.IndexOf((byte)0);
            if (nul >= 0)
            {
                label = label[..nul];
            }

            if (i == mode)
            {
                Fill(target, width, height, stride, x - 2, 267, x + 3 + label.Length * 8, 286, 0x000f, overlay);
            }

            smallFont.DrawText(label, target, width, height, stride, x, 269, NativeUiPalette.Normal[4], overlay: overlay);
        }
    }

    private static void Append(int value, Span<byte> target, ref int cursor)
    {
        if (!Utf8Formatter.TryFormat(value, target[cursor..], out int length))
        {
            throw new InvalidDataException("XP label exceeds native format capacity.");
        }

        cursor += length;
    }

    private static void Copy(ReadOnlySpan<byte> value, Span<byte> target, ref int cursor)
    {
        int nul = value.IndexOf((byte)0);
        if (nul >= 0)
        {
            value = value[..nul];
        }

        if (value.Length > target.Length - cursor)
        {
            throw new InvalidDataException("XP label exceeds native format capacity.");
        }

        value.CopyTo(target[cursor..]);
        cursor += value.Length;
    }

    private static void Fill(Span<ushort> target, int width, int height, int stride, int left, int top, int right, int bottom, ushort color, Span<uint> overlay)
    {
        left = Math.Max(0, left);
        right = Math.Min(width, right);
        top = Math.Max(0, top);
        bottom = Math.Min(height, bottom);
        if (right <= left)
        {
            return;
        }

        for (int y = top; y < bottom; y++)
        {
            target.Slice(y * stride + left, right - left).Fill(color);
            if (!overlay.IsEmpty) overlay.Slice(y * stride + left, right - left).Fill(SpriteRaster.ToBgra32(color));
        }
    }

    private static void Gradient(Span<ushort> target, int width, int height, int stride, int left, int right, int top, int bottom, ReadOnlySpan<ushort> palette, Span<uint> overlay)
    {
        for (int y = Math.Max(0, top); y <= Math.Min(height - 1, bottom); y++)
        {
            Fill(target, width, height, stride, left, y, right, y + 1, palette[(y - top) & 31], overlay);
        }
    }
}
