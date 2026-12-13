using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Combat;

/// <summary>Enlarge the moving layer 3x, interpolating along the lower-contrast diagonal of each cell.</summary>
internal sealed class CombatSpriteScaler
{
    private const int Width = CombatArtwork.WorldWidth, Height = 400, Pitch = CombatArtwork.OutputWidth;
    private readonly uint[] pixels = new uint[Width * Height];

    public void Draw(ReadOnlySpan<ushort> world, ReadOnlySpan<ushort> backdrop, Span<uint> output)
    {
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = world[i] == backdrop[i] ? 0 : SpriteRaster.ToBgra32(world[i]);

        // Restore local contrast in painted interiors only. Ignore transparent pixels at the silhouette.
        for (int y = 1; y < Height - 1; y++)
        for (int i = y * Width + 1; i < (y + 1) * Width - 1; i++)
        {
            if (pixels[i] == 0 || pixels[i - 1] == 0 || pixels[i + 1] == 0 || pixels[i - Width] == 0 || pixels[i + Width] == 0) continue;
            int delta = 4 * Luma(world[i]) - Luma(world[i - 1]) - Luma(world[i + 1]) - Luma(world[i - Width]) - Luma(world[i + Width]);
            int amount = Math.Clamp(delta / 8, -14, 14);
            uint color = pixels[i];
            pixels[i] = 0xff000000u | Adjust(color, amount) | Adjust(color >> 8, amount) << 8 | Adjust(color >> 16, amount) << 16;
        }

        for (int y = 0; y < Height; y++)
        {
            int next = Math.Min(Height - 1, y + 1) * Width;
            int dst = (y * 3 + 1) * Pitch;
            for (int x = 0; x < Width; x++, dst += 3)
            {
                int right = Math.Min(x + 1, Width - 1);
                uint a = pixels[y * Width + x], b = pixels[y * Width + right];
                uint c = pixels[next + x], d = pixels[next + right];
                if ((a | b | c | d) == 0) continue;

                if (a != 0) output[dst] = a;
                bool end = x == Width - 1;
                if (!end)
                {
                    Mix(output, dst + 1, a, b, a, b, 0);
                    Mix(output, dst + 2, b, a, b, a, 0);
                }
                if (y == 0)
                {
                    if (a != 0) output[dst - Pitch] = a;
                    if (!end)
                    {
                        Mix(output, dst - Pitch + 1, a, b, a, b, 0);
                        Mix(output, dst - Pitch + 2, b, a, b, a, 0);
                    }
                }
                Mix(output, dst + Pitch, a, c, a, c, 0);
                if (y + 1 < Height) Mix(output, dst + Pitch * 2, c, a, c, a, 0);
                if (end) continue;

                // Connect thin diagonals even when the opposite pair consists of two empty samples.
                int difference = (b | c) == 0 && a != 0 && d != 0 ? 1024
                    : (a | d) == 0 && b != 0 && c != 0 ? -1024
                    : Distance(b, c) - Distance(a, d);
                int bias = difference > 48 ? 1 : difference < -48 ? -1 : 0;
                Mix(output, dst + Pitch + 1, a, b, c, d, bias);
                Mix(output, dst + Pitch + 2, b, a, d, c, -bias);
                if (y + 1 == Height) continue;
                Mix(output, dst + Pitch * 2 + 1, c, d, a, b, -bias);
                Mix(output, dst + Pitch * 2 + 2, d, c, b, a, bias);
            }
        }
    }

    private static int Luma(ushort color) => ((color >> 11) + ((color >> 5) & 63) + (color & 31)) * 2;
    private static uint Adjust(uint color, int delta) => (uint)Math.Clamp((byte)color + delta, 0, 255);

    private static int Distance(uint a, uint b)
    {
        if (a == b) return 0;
        if (a == 0 || b == 0) return 1024;
        return Math.Abs((byte)a - (byte)b) + 2 * Math.Abs((byte)(a >> 8) - (byte)(b >> 8)) + Math.Abs((byte)(a >> 16) - (byte)(b >> 16));
    }

    // Transparent weights show the actual HD background pixel. The four weights always sum to 16.
    private static void Mix(Span<uint> output, int at, uint a, uint b, uint c, uint d, int bias)
    {
        if ((a | b | c | d) == 0) return;
        uint behind = output[at];
        if (a == 0) a = behind;
        if (b == 0) b = behind;
        if (c == 0) c = behind;
        if (d == 0) d = behind;
        uint diagonal = bias > 0 ? 4u : bias < 0 ? 0u : 1u;
        uint adjacent = 4 - diagonal;
        output[at] = 0xff000000u | MixChannels(a, b, c, d, diagonal, adjacent, 0xff00ff)
            | MixChannels(a, b, c, d, diagonal, adjacent, 0xff00);
    }

    private static uint MixChannels(uint a, uint b, uint c, uint d, uint diagonal, uint adjacent, uint mask) =>
        (((a & mask) * (8 + diagonal) + ((b & mask) + (c & mask)) * adjacent + (d & mask) * diagonal) >> 4) & mask;
}
