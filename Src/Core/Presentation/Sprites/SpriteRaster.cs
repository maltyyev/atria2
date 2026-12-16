using Atria.Core.Game.Progression;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
namespace Atria.Core.Presentation.Sprites;

public enum SpriteBlend
{
    Copy,
    HalfType3,
    HalfAll,
    ComponentAverageAll,
    AlphaPercent
}

public readonly record struct RasterClip(int Left, int Top, int RightExclusive, int BottomExclusive);
public static class SpriteRaster
{
    // Sources: 0x4375f0, 0x437bd0, 0x4383d0, 0x438140, 0x439c50.
    // RGB565 is the unconverted asset/native display mode (0x434da0 / 0x4354a0).
    public static void Draw565(
        SpriteFrame frame,
        Span<ushort> destination,
        int width,
        int height,
        int stride,
        int x,
        int y,
        SpriteBlend blend = SpriteBlend.Copy,
        bool mirrored = false,
        RasterClip? clip = null,
        bool preserveLegacyClipping = false,
        Span<uint> overlay = default
    )
    {
        if (width < 0 || height < 0 || stride < width || (long)stride * height > destination.Length)
        {
            throw new ArgumentException("Invalid destination raster.");
        }

        RasterClip bounds = clip ?? new(0, 0, width, height);
        if (bounds.Left < 0 || bounds.Top < 0 || bounds.RightExclusive > width || bounds.BottomExclusive > height || bounds.RightExclusive < bounds.Left
|| bounds.BottomExclusive < bounds.Top)
        {
            throw new ArgumentException("Clip is outside destination.");
        }

        if (mirrored && blend == SpriteBlend.AlphaPercent && preserveLegacyClipping)
        {
            throw new NotSupportedException("Legacy mirrored alpha clipping has no recovered contract.");
        }

        foreach (var run in frame.Runs)
        {
            long row = (long)y + run.Y;
            if (row < bounds.Top || row >= bounds.BottomExclusive)
            {
                continue;
            }

            var colors = run.Colors;
            var alpha = run.Alpha;
            long start = (long)x + run.X, end = start + colors.Length;
            bool paired = alpha.Length != 0;
            if (paired && blend != SpriteBlend.AlphaPercent)
            {
                throw new InvalidOperationException("Alpha-pair sprite requires its recovered alpha raster mode.");
            }
            // Native forward clipping drops runs spanning BOTH edges. Native type3 half/alpha
            // paths also drop a run clipped on the left. Preserve explicitly for baseline comparisons.
            if (!mirrored && preserveLegacyClipping && start < bounds.Left
&& (end > bounds.RightExclusive || (run.Opcode == 3 && blend is SpriteBlend.HalfType3 or SpriteBlend.AlphaPercent)))
            {
                continue;
            }

            if (!mirrored && preserveLegacyClipping && blend == SpriteBlend.AlphaPercent && run.Opcode == 0 && start < bounds.Left && end > bounds.Left)
            {
                throw new NotSupportedException("Legacy alpha raster has a misaligned scratch-buffer write when clipped on the left.");
            }

            for (int i = 0; i < colors.Length; i++)
            {
                // Native mirrored origin is x+width, not x+width-1 (0x438a50).
                long column = mirrored ? (long)x + frame.Width - run.X - i : start + i;
                if (column < bounds.Left || column >= bounds.RightExclusive)
                {
                    continue;
                }

                int target = (int)row * stride + (int)column;
                ushort source = colors[i], old = destination[target];
                if (!overlay.IsEmpty)
                {
                    byte opacity = blend switch
                    {
                        SpriteBlend.Copy => 255,
                        SpriteBlend.HalfType3 when run.Opcode == 0 => 255,
                        SpriteBlend.HalfType3 or SpriteBlend.HalfAll or SpriteBlend.ComponentAverageAll => 128,
                        SpriteBlend.AlphaPercent when run.Opcode == 0 => 255,
                        SpriteBlend.AlphaPercent when paired => (byte)(alpha[i] * 255 / 100),
                        _ => throw new InvalidOperationException("Missing per-pixel alpha.")
                    };
                    OverlaySurface.Blend565(overlay, target, source, opacity);
                }
                destination[target] = blend switch
                {
                    SpriteBlend.Copy => source,
                    SpriteBlend.HalfType3 when run.Opcode == 0 => source,
                    SpriteBlend.HalfType3 or SpriteBlend.HalfAll => Half565(source, old),
                    SpriteBlend.ComponentAverageAll => AverageComponents565(source, old),
                    SpriteBlend.AlphaPercent when run.Opcode == 0 => source,
                    SpriteBlend.AlphaPercent when paired => Alpha565(source, old, alpha[i]),
                    SpriteBlend.AlphaPercent => throw new InvalidOperationException("Missing per-pixel alpha."),
                    _ => throw new ArgumentOutOfRangeException(nameof(blend))
                };
            }
        }
    }

    /// <summary>Draws opaque recovered sprite runs directly onto an ARGB artwork surface.</summary>
    public static void DrawBgra32(SpriteFrame frame, Span<uint> destination, int width, int height, int stride, int x, int y, int scale = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 1);
        if (width < 0 || height < 0 || stride < width || (long)stride * height > destination.Length)
            throw new ArgumentException("Invalid ARGB artwork destination.");
        foreach (SpriteRun run in frame.Runs)
        {
            var colors = run.Colors;
            for (int row = 0; row < scale; row++)
            {
                long targetY = y + (long)run.Y * scale + row;
                if ((ulong)targetY >= (uint)height) continue;
                for (int i = 0; i < colors.Length; i++)
                {
                    long targetX = x + ((long)run.X + i) * scale;
                    int left = (int)Math.Clamp(targetX, 0, width);
                    int right = (int)Math.Clamp(targetX + scale, 0, width);
                    destination.Slice((int)targetY * stride + left, right - left).Fill(ToBgra32(colors[i]));
                }
            }
        }
    }

    public static ushort Half565(ushort source, ushort destination) => (ushort)(((source & 0xF7DE) >> 1) + ((destination & 0xF7DE) >> 1));
    public static ushort AverageComponents565(ushort source, ushort destination) => (ushort)(((((source >> 11) + (destination >> 11)) >> 1) << 11) | (((((source >> 5) & 63) + ((destination >> 5) & 63)) >> 1) << 5) | (((source & 31) + (destination & 31)) >> 1));
    public static ushort Alpha565(ushort source, ushort destination, int percent)
    {
        if ((uint)percent > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(percent));
        }

        int inverse = 100 - percent;
        // Two divisions per component deliberately retain native truncation.
        return (ushort)((((source >> 11) * percent / 100 + (destination >> 11) * inverse / 100) << 11) | ((((source >> 5) & 63) * percent / 100 + ((destination >> 5) & 63) * inverse / 100) << 5) | ((source & 31) * percent / 100 + (destination & 31) * inverse / 100));
    }

    // Display expansion is a new presentation boundary. Blend in 565 before expanding.
    public static uint ToBgra32(ushort pixel)
    {
        uint r = (uint)pixel >> 11, g = ((uint)pixel >> 5) & 63, b = (uint)pixel & 31;
        return 0xFF000000u | ((r << 3 | r >> 2) << 16) | ((g << 2 | g >> 4) << 8) | (b << 3 | b >> 2);
    }
}
