using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources.Codecs;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Draw portraits and equipment at presentation resolution, preserving later modal draws.</summary>
internal sealed class PanelArtwork(string directory)
{
    private const int Scale = 3, Width = 640, Icon = 96;
    internal const int OutputWidth = Width * Scale, OutputHeight = 480 * Scale;
    private readonly Dictionary<string, ArtworkRaster?> images = [];
    private readonly List<Slot> slots = [];
    private int count;
    private uint[]? status;

    private sealed class Slot
    {
        internal int X, Y, W, H, Source;
        internal ArtworkRaster Image = null!;
        internal ushort[] Background = [], Drawn = [];
    }

    internal static PanelArtwork? Open(string gameRoot)
    {
        var path = Path.Combine(gameRoot, "..", "interface", "Artwork", "Panels");
        return Directory.Exists(path) ? new(path) : null;
    }

    internal void BeginFrame() => count = 0;

    private ArtworkRaster? Load(string name, int w, int h)
    {
        if (!images.TryGetValue(name, out var image))
            images[name] = image = ArtworkRaster.Load(Path.Combine(directory, name + ".bgra"), h, w, w);
        return image;
    }

    internal void Item(Span<ushort> target, SpriteFrame sprite, int id, int x, int y, SpriteBlend blend = SpriteBlend.Copy)
    {
        int first = id / 16 * 16;
        var sheet = Load($"icons{first}", first == 96 ? Icon * 2 : Icon * 4, first == 96 ? Icon : Icon * 4);
        int source = (id % 16 / 4 * (sheet?.Width ?? 0) + id % 4) * Icon;
        Draw(target, sprite, blend, x, y, 32, 32, sheet, source);
    }

    internal void Portrait(Span<ushort> target, SpriteFrame sprite, int id, int x, int y, SpriteBlend blend, bool battle)
    {
        int w = battle ? 84 : 120, h = battle ? 55 : 80;
        Draw(target, sprite, blend, x, y, w, h, Load($"face{id}-{w * Scale}", w * Scale, h * Scale), 0);
    }

    private void Draw(Span<ushort> target, SpriteFrame sprite, SpriteBlend blend, int x, int y,
        int w, int h, ArtworkRaster? image, int source)
    {
        if (image is null || x < 0 || y < 0 || x + w > Width || y + h > 480 || sprite.Width > w || sprite.Height > h)
        {
            SpriteRaster.Draw565(sprite, target, Width, 480, Width, x, y, blend);
            return;
        }
        if (count == slots.Count) slots.Add(new());
        var slot = slots[count++];
        slot.X = x;
        slot.Y = y;
        slot.W = w;
        slot.H = h;
        slot.Image = image;
        slot.Source = source;
        if (slot.Background.Length < w * h)
        {
            slot.Background = new ushort[w * h];
            slot.Drawn = new ushort[w * h];
        }
        CopySlot(target, slot, slot.Background);
        SpriteRaster.Draw565(sprite, target, Width, 480, Width, x, y, blend);
        CopySlot(target, slot, slot.Drawn);
    }

    private static void CopySlot(ReadOnlySpan<ushort> frame, Slot slot, Span<ushort> destination)
    {
        for (int y = 0; y < slot.H; y++)
            frame.Slice((slot.Y + y) * Width + slot.X, slot.W).CopyTo(destination[(y * slot.W)..]);
    }

    /// <summary>Keep the existing status layout and integer pixel grid outside the art slots.</summary>
    internal ReadOnlySpan<uint> ComposeStatus(ReadOnlySpan<ushort> frame)
    {
        status ??= new uint[OutputWidth * OutputHeight];
        for (int y = 0; y < 480; y++)
        {
            int start = y * Scale * OutputWidth;
            var row = status.AsSpan(start, OutputWidth);
            for (int x = 0; x < Width; x++)
                row.Slice(x * Scale, Scale).Fill(SpriteRaster.ToBgra32(frame[y * Width + x]));
            for (int k = 1; k < Scale; k++) row.CopyTo(status.AsSpan(start + k * OutputWidth));
        }
        Composite(frame, status);
        return status;
    }

    /// <summary>Replace only pixels still belonging to the original draw, below menus and text.</summary>
    internal void Composite(ReadOnlySpan<ushort> frame, Span<uint> output, int stride = OutputWidth)
    {
        for (int i = 0; i < count; i++)
        {
            var slot = slots[i];
            for (int y = 0; y < slot.H; y++)
            for (int x = 0; x < slot.W; x++)
            {
                int local = y * slot.W + x;
                if (frame[(slot.Y + y) * Width + slot.X + x] != slot.Drawn[local]) continue;
                uint behind = SpriteRaster.ToBgra32(slot.Background[local]);
                int dst = ((slot.Y + y) * stride + slot.X + x) * Scale + (stride - OutputWidth) / 2;
                int src = slot.Source + (y * slot.Image.Width + x) * Scale;
                for (int v = 0; v < Scale; v++, dst += stride, src += slot.Image.Width)
                for (int u = 0; u < Scale; u++)
                {
                    uint color = slot.Image.Pixels[src + u];
                    output[dst + u] = behind;
                    OverlaySurface.Blend(output, dst + u, color, (byte)(color >> 24));
                }
            }
        }
    }
}
