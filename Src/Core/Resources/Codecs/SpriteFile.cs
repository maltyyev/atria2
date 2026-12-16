using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Atria.Core.Game.Progression;
using Atria.Core.Resources;

namespace Atria.Core.Resources.Codecs;

// Format read by 0x4364d0/0x4367d0. Disk metadata is retained without guessing gameplay meanings.
public readonly record struct SpriteRectangle(short A, short B, short C, short D);
public readonly record struct SpritePoint(short X, short Y);

/// <summary>A visible row segment. Its colors and optional alpha values occupy adjacent slices of the frame buffer.</summary>
public readonly struct SpriteRun
{
    private readonly ushort[] words;
    private readonly int offset;
    private readonly bool paired;
    public ushort X { get; }
    public ushort Y { get; }
    public ushort Opcode { get; }
    public ushort Length { get; }
    public Span<ushort> Colors => words.AsSpan(offset, Length);
    public Span<ushort> Alpha => paired ? words.AsSpan(offset + Length, Length) : [];

    internal SpriteRun(int x, int y, ushort opcode, ushort[] words, int offset, int length, bool paired)
    {
        X = checked((ushort)x);
        Y = checked((ushort)y);
        Opcode = opcode;
        this.words = words;
        this.offset = offset;
        Length = checked((ushort)length);
        this.paired = paired;
    }

    public SpriteRun(int x, int y, ushort opcode, ushort[] colors, ushort[] alpha)
        : this(x, y, opcode, alpha.Length == 0 ? colors : [.. colors, .. alpha], 0, colors.Length, alpha.Length != 0)
    {
        if (alpha.Length != 0 && alpha.Length != colors.Length)
            throw new ArgumentException("Sprite colors and alpha must have matching lengths.", nameof(alpha));
    }
}

public sealed record SpriteFrame(
    ushort Metadata0,
    ushort Metadata1,
    ushort Metadata2,
    SpriteRectangle[] Rectangles,
    SpritePoint[] Points,
    int Width,
    int Height,
    SpriteRun[] Runs
);
public sealed record SpriteFile(bool PerPixelAlpha, SpriteFrame[] Frames)
{
    public static SpriteFile Decode(ReadOnlySpan<byte> data)
    {
        var reader = new CodecReader(data);
        var header = reader.Take(80);
        if (!header.StartsWith("JAMIE SYSTEM SPRITE TOOL"u8))
        {
            throw new InvalidDataException("Unknown sprite signature.");
        }

        uint alphaFormat = BinaryPrimitives.ReadUInt32LittleEndian(header[36..]);
        if (alphaFormat > 1)
        {
            throw new InvalidDataException("Unknown sprite alpha format.");
        }

        int frameCount = reader.U16(), rectangleCount = reader.U16(), pointCount = reader.U16();
        var frames = new SpriteFrame[frameCount];
        // Each frame owns its final array. Reuse the temporary list while decoding this file.
        var runs = new List<SpriteRun>();
        for (int frame = 0; frame < frameCount; frame++)
        {
            ushort m0 = reader.U16(), m1 = reader.U16(), m2 = reader.U16();
            var rectangles = new SpriteRectangle[rectangleCount];
            for (int i = 0; i < rectangles.Length; i++)
            {
                rectangles[i] = new(reader.I16(), reader.I16(), reader.I16(), reader.I16());
            }

            var points = new SpritePoint[pointCount];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new(reader.I16(), reader.I16());
            }

            int width = reader.U16(), height = reader.U16();
            uint streamSize = reader.U32();
            if (streamSize > int.MaxValue)
            {
                throw new InvalidDataException("Sprite stream is too large.");
            }

            var stream = new CodecReader(reader.Take((int)streamSize));
            // Packet headers and skips consume space too, so the stream bounds all decoded words.
            var words = new ushort[streamSize / sizeof(ushort)];
            int used = 0;
            runs.Clear();
            int x = 0, y = 0;
            bool ended = false;
            while (stream.Remaining != 0)
            {
                ushort op = stream.U16();
                if (op == 4)
                {
                    ended = true;
                    break;
                }

                if (op == 2)
                {
                    if (x != width || y >= height)
                    {
                        throw new InvalidDataException("Invalid sprite row boundary.");
                    }

                    x = 0;
                    y++;
                    continue;
                }

                if (op is not (0 or 1 or 3))
                {
                    throw new InvalidDataException("Unknown sprite packet opcode.");
                }

                int count = stream.I16(); // Rasterizers sign-extend the run count.
                if (count < 0 || y >= height || count > width - x)
                {
                    throw new InvalidDataException("Sprite run exceeds its frame.");
                }

                if (op != 1)
                {
                    bool paired = alphaFormat == 1 && op == 3;
                    int wordCount = paired ? count * 2 : count;
                    if (wordCount * sizeof(ushort) > stream.Remaining)
                        throw new InvalidDataException("Truncated sprite run.");

                    var run = new SpriteRun(x, y, op, words, used, count, paired);
                    var colors = run.Colors;
                    var alpha = run.Alpha;
                    // Opaque runs store contiguous little-endian words. Alpha runs interleave two words.
                    if (alpha.Length == 0 && BitConverter.IsLittleEndian)
                    {
                        stream.Take(count * sizeof(ushort)).CopyTo(MemoryMarshal.AsBytes(colors));
                    }
                    else
                    {
                        for (int i = 0; i < count; i++)
                        {
                            colors[i] = stream.U16();
                            if (alpha.Length == 0) continue;
                            alpha[i] = stream.U16();
                            if (alpha[i] > 100)
                            {
                                throw new InvalidDataException("Sprite alpha exceeds 100 percent.");
                            }
                        }
                    }

                    used += wordCount;
                    runs.Add(run);
                }

                x += count;
            }

            if (!ended || stream.Remaining != 0 || y != height || x != 0)
            {
                throw new InvalidDataException("Incomplete sprite packet stream.");
            }

            frames[frame] = new(m0, m1, m2, rectangles, points, width, height, runs.ToArray());
        }

        if (reader.Remaining != 0)
        {
            throw new InvalidDataException("Unexpected trailing sprite bytes.");
        }

        return new(alphaFormat == 1, frames);
    }
}

internal ref struct CodecReader(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> remaining = data;
    public readonly int Remaining => remaining.Length;

    public ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > remaining.Length)
        {
            throw new InvalidDataException("Truncated graphics resource.");
        }

        var part = remaining[..count];
        remaining = remaining[count..];
        return part;
    }

    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
}
