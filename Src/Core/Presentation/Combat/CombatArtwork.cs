using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Combat;

/// <summary>Composites live battle sprites over a scrolling painting at three output pixels per logical pixel.</summary>
public sealed class CombatArtwork
{
    private const int Width = 640, WorldHeight = 400, Height = 480, Scale = 3;
    public const int OutputWidth = Width * Scale, OutputHeight = Height * Scale;
    private const int Transparent = -1;
    private readonly ArtworkRaster painting;
    internal PanelArtwork? Panels { get; private init; }
    private readonly ushort[] underlay = new ushort[Width * WorldHeight];
    private readonly int[] foreground = new int[Width * WorldHeight];
    private readonly uint[] output = new uint[OutputWidth * OutputHeight];
    private int left, top;

    private CombatArtwork(ArtworkRaster painting) => this.painting = painting;

    public static CombatArtwork? Load(string root, string member, int width, int height)
    {
        if (height != Height || width is < Width or > 1280) return null;
        string id = member.ToUpperInvariant() switch
        {
            "FIELD1" => "FIELD01",
            "MOUNT_~1" or "MOUNT__1" => "MOUNT_F5",
            _ => member.ToUpperInvariant()
        };
        if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) return null;
        string path = Path.Combine(root, "..", "interface", "Artwork", "Battles", id + ".bgra");
        var raster = ArtworkRaster.Load(path, 2160, 5760, width * 9 / 2);
        return raster is null ? null : new(raster) { Panels = PanelArtwork.Open(root) };
    }

    /// <summary>Use the same camera origin for legacy blend operations and final HD sampling.</summary>
    public void DrawBackdrop(Span<ushort> target, int x, int y)
    {
        Panels?.BeginFrame();
        left = Math.Clamp(x * 9 / 2, 0, painting.Width - Width * 9 / 2);
        top = y * 9 / 2;
        for (int row = 0; row < WorldHeight; row++)
        {
            int source = (top + row * 9 / 2 + 2) * painting.Width + left;
            for (int col = 0; col < Width; col++)
            {
                uint color = painting.Pixels[source + col * 9 / 2 + 2];
                underlay[row * Width + col] = (ushort)(((color >> 8) & 0xf800) | ((color >> 5) & 0x7e0) | ((color >> 3) & 31));
            }
        }
        underlay.CopyTo(target);
    }

    /// <summary>Resolve transparency by comparison to the sampled background before scaling changed edges.</summary>
    public ReadOnlySpan<uint> Compose(ReadOnlySpan<ushort> completed, ReadOnlySpan<uint> ui = default)
    {
        for (int i = 0; i < foreground.Length; i++)
            foreground[i] = completed[i] == underlay[i] ? Transparent : completed[i];

        for (int y = 0; y < WorldHeight * Scale; y++)
        {
            int source = (top + y * 3 / 2) * painting.Width + left;
            int destination = y * OutputWidth;
            for (int x = 0; x < OutputWidth; x++)
                output[destination + x] = painting.Pixels[source + x * 3 / 2];
        }

        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int i = y * Width + x;
            int dst = y * Scale * OutputWidth + x * Scale;
            if (y >= WorldHeight || y == 0 || y == WorldHeight - 1 || x == 0 || x == Width - 1)
            {
                if (y >= WorldHeight || foreground[i] != Transparent) Fill(dst, completed[i]);
                continue;
            }

            int e = foreground[i], b = foreground[i - Width], d = foreground[i - 1];
            int f = foreground[i + 1], h = foreground[i + Width];
            if (b == h || d == f)
            {
                if (e != Transparent) Fill(dst, (ushort)e);
                continue;
            }

            // Scale3x uses a 3 by 3 neighborhood. Its exact center always retains the source pixel.
            int a = foreground[i - Width - 1], c = foreground[i - Width + 1];
            int g = foreground[i + Width - 1], j = foreground[i + Width + 1];
            Put(dst, d == b ? d : e);
            Put(dst + 1, (d == b && e != c) || (b == f && e != a) ? b : e);
            Put(dst + 2, b == f ? f : e);
            dst += OutputWidth;
            Put(dst, (d == b && e != g) || (d == h && e != a) ? d : e);
            Put(dst + 1, e);
            Put(dst + 2, (b == f && e != j) || (h == f && e != c) ? f : e);
            dst += OutputWidth;
            Put(dst, d == h ? d : e);
            Put(dst + 1, (d == h && e != j) || (h == f && e != g) ? h : e);
            Put(dst + 2, h == f ? f : e);
        }
        Panels?.Composite(completed, output);
        // Keep the font grid and translucent panels independent of Scale3x and the sampled underlay.
        if (!ui.IsEmpty) OverlaySurface.CompositeCenteredUi(output, OutputWidth, OutputHeight, ui);
        return output;
    }

    private void Put(int at, int pixel)
    {
        if (pixel != Transparent) output[at] = SpriteRaster.ToBgra32((ushort)pixel);
    }

    private void Fill(int at, ushort color)
    {
        uint value = SpriteRaster.ToBgra32(color);
        for (int i = 0; i < Scale; i++, at += OutputWidth)
            output[at] = output[at + 1] = output[at + 2] = value;
    }
}
