using System.Numerics;
using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Blends explicit 640 by 480 UI coverage over an independent scene background.</summary>
public sealed class OverlaySurface
{
    public const int Width = 640;
    public const int Height = 480;
    private readonly uint[] pixels = new uint[Width * Height];
    private ushort[]? scratch;

    /// <summary>Give legacy UI draw calls a reusable target without writing into the scene they overlay.</summary>
    public Span<ushort> BeginIsolatedDraw()
    {
        Clear();
        scratch ??= new ushort[Width * Height];
        Array.Clear(scratch);
        return scratch;
    }

    /// <summary>Returns a straight-alpha ARGB layer in top-down row order.</summary>
    public Span<uint> Pixels => pixels;

    /// <summary>Clears this frame's overlay coverage before the UI is composed.</summary>
    public void Clear() => Array.Clear(pixels);

    /// <summary>Composites a straight-alpha RGB565 source pixel into the captured UI layer.</summary>
    public static void Blend565(Span<uint> target, int index, ushort color, byte alpha)
    {
        if ((uint)index >= (uint)target.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (alpha == 0) return;
        uint source = SpriteRaster.ToBgra32(color);
        Blend(target, index, source, alpha);
    }

    /// <summary>Composites a straight-alpha 32-bit source pixel into the captured UI layer.</summary>
    public static void Blend(Span<uint> target, int index, uint source, byte opacity)
    {
        if ((uint)index >= (uint)target.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (opacity == 0) return;

        uint destination = target[index];
        if (opacity == 255)
        {
            target[index] = 0xff000000u | (source & 0x00ffffffu);
            return;
        }
        int sa = opacity;
        int da = (int)(destination >> 24);
        int inverse = 255 - sa;
        if (da == 255)
        {
            target[index] = BlendOpaque(destination, source, sa, inverse);
            return;
        }
        int outA = sa + (da * inverse + 127) / 255;
        int r = BlendChannel((int)(source >> 16) & 255, (int)(destination >> 16) & 255, sa, da, inverse, outA);
        int g = BlendChannel((int)(source >> 8) & 255, (int)(destination >> 8) & 255, sa, da, inverse, outA);
        int b = BlendChannel((int)source & 255, (int)destination & 255, sa, da, inverse, outA);
        target[index] = (uint)(outA << 24 | r << 16 | g << 8 | b);
    }

    /// <summary>Blend one scaled portrait row, preserving straight alpha on transparent side margins.</summary>
    internal static void BlendRow(Span<uint> target, ReadOnlySpan<uint> source)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var opaque = new Vector<uint>(255);
            for (; i <= source.Length - Vector<uint>.Count; i += Vector<uint>.Count)
            {
                var fg = new Vector<uint>(source[i..]);
                var alpha = fg >> 24;
                if (alpha == Vector<uint>.Zero) continue;
                var bg = new Vector<uint>(target[i..]);
                if ((bg >> 24) != opaque)
                {
                    for (int j = i; j < i + Vector<uint>.Count; j++)
                        Blend(target, j, source[j], (byte)(source[j] >> 24));
                    continue;
                }
                var rb = MixPair(fg, bg, alpha);
                var green = MixPair(fg >> 8, bg >> 8, alpha) << 8;
                (rb | green | new Vector<uint>(0xff000000)).CopyTo(target[i..]);
            }
        }
        for (; i < source.Length; i++) Blend(target, i, source[i], (byte)(source[i] >> 24));
    }

    // Two independent 16-bit lanes. Rounded division by 255 matches BlendOpaque exactly.
    private static Vector<uint> MixPair(Vector<uint> fg, Vector<uint> bg, Vector<uint> alpha)
    {
        var mask = new Vector<uint>(0x00ff00ff);
        var sum = (fg & mask) * alpha + (bg & mask) * (new Vector<uint>(255) - alpha) + new Vector<uint>(0x00800080);
        return ((sum + ((sum >> 8) & mask)) >> 8) & mask;
    }

    /// <summary>Composites a legacy 640 by 480 UI plane centered without stretching over a wide scene.</summary>
    public static void CompositeCenteredUi(Span<uint> target, int width, int height, ReadOnlySpan<uint> ui,
        ReadOnlySpan<bool> changedRows = default)
    {
        if (width <= 0 || height <= 0 || target.Length != (long)width * height || ui.Length != Width * Height)
            throw new ArgumentException("UI composition dimensions do not match the source and scene surfaces.");
        double scale = Math.Min((double)width / Width, (double)height / Height);
        int viewWidth = (int)(Width * scale), viewHeight = (int)(Height * scale);
        int offsetX = (width - viewWidth) / 2, offsetY = (height - viewHeight) / 2;
        if (scale == Math.Truncate(scale))
        {
            int factor = (int)scale;
            for (int sourceY = 0; sourceY < Height; sourceY++)
            {
                if (!changedRows.IsEmpty && !changedRows[sourceY]) continue;
                int top = (offsetY + sourceY * factor) * width + offsetX;
                int sourceRow = sourceY * Width;
                for (int sourceX = 0; sourceX < Width; sourceX++)
                {
                    uint pixel = ui[sourceRow + sourceX];
                    byte alpha = (byte)(pixel >> 24);
                    if (alpha == 0) continue;
                    int left = top + sourceX * factor;
                    uint color = pixel & 0x00ffffffu;
                    for (int dy = 0; dy < factor; dy++)
                    {
                        int destination = left + dy * width;
                        int rowEnd = destination + factor;
                        if (alpha == 255)
                        {
                            uint opaque = 0xff000000u | color;
                            for (; destination < rowEnd; destination++) target[destination] = opaque;
                        }
                        else
                        {
                            for (; destination < rowEnd; destination++)
                            {
                                uint background = target[destination];
                                if ((background >> 24) == 255)
                                    target[destination] = BlendOpaque(background, pixel, alpha, 255 - alpha);
                                else
                                    Blend(target, destination, pixel, alpha);
                            }
                        }
                    }
                }
            }
            return;
        }

        // Expand each source pixel over its exact nearest-neighbor footprint instead of scanning transparent output pixels.
        for (int sourceY = 0; sourceY < Height; sourceY++)
        {
            if (!changedRows.IsEmpty && !changedRows[sourceY]) continue;
            int top = (int)(((long)sourceY * viewHeight + Height - 1) / Height);
            int bottom = (int)(((long)(sourceY + 1) * viewHeight + Height - 1) / Height);
            if (top == bottom) continue;
            int sourceRow = sourceY * Width;
            for (int sourceX = 0; sourceX < Width; sourceX++)
            {
                uint pixel = ui[sourceRow + sourceX];
                byte alpha = (byte)(pixel >> 24);
                if (alpha == 0) continue;
                int left = (int)(((long)sourceX * viewWidth + Width - 1) / Width);
                int right = (int)(((long)(sourceX + 1) * viewWidth + Width - 1) / Width);
                uint color = pixel & 0x00ffffffu;
                for (int y = top; y < bottom; y++)
                {
                    int destination = (offsetY + y) * width + offsetX + left;
                    int rowEnd = destination + (right - left);
                    if (pixel == 0xbf000000)
                    {
                        // Dialogue shade leaves 64/255 of each opaque channel, exactly round(channel / 4).
                        for (; destination < rowEnd; destination++)
                        {
                            uint bg = target[destination];
                            if ((bg >> 24) == 255)
                                target[destination] = 0xff000000 | ((bg >> 2) & 0x3f3f3f) + ((bg >> 1) & 0x010101);
                            else
                                Blend(target, destination, pixel, alpha);
                        }
                    }
                    else if (alpha == 255)
                    {
                        uint opaque = 0xff000000u | color;
                        for (; destination < rowEnd; destination++) target[destination] = opaque;
                    }
                    else
                    {
                        for (; destination < rowEnd; destination++)
                        {
                            uint background = target[destination];
                            if ((background >> 24) == 255)
                                target[destination] = BlendOpaque(background, pixel, alpha, 255 - alpha);
                            else
                                Blend(target, destination, pixel, alpha);
                        }
                    }
                }
            }
        }
    }

    private static uint BlendOpaque(uint destination, uint source, int opacity, int inverse)
    {
        int red = ((int)(source >> 16 & 255) * opacity + (int)(destination >> 16 & 255) * inverse + 127) / 255;
        int green = ((int)(source >> 8 & 255) * opacity + (int)(destination >> 8 & 255) * inverse + 127) / 255;
        int blue = ((int)(source & 255) * opacity + (int)(destination & 255) * inverse + 127) / 255;
        return 0xff000000u | (uint)(red << 16 | green << 8 | blue);
    }

    private static int BlendChannel(int source, int destination, int sourceAlpha, int destinationAlpha, int inverse, int outputAlpha)
    {
        if (outputAlpha == 0) return 0;
        int premultiplied = source * sourceAlpha + destination * destinationAlpha * inverse / 255;
        return Math.Clamp((premultiplied + outputAlpha / 2) / outputAlpha, 0, 255);
    }
}
