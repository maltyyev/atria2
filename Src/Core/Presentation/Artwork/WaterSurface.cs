using System.Text.Json;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Surface motion is independent of the town or arena using the painting.</summary>
internal enum WaterKind { River, Sea, Bay, Lake, Swamp }

/// <summary>Banks contain sections [x, far y, near y]. Each swamp disturbance has a center and a starting tick.</summary>
internal sealed record WaterLayout(int[][][] Banks, int[][][]? Falls = null, WaterKind Kind = WaterKind.River, int[][]? Rings = null);

/// <summary>Lights the painted water with two moving fields of short waves. Banks and occluders stay fixed.</summary>
internal sealed class WaterSurface
{
    private const int Period = 264, Rows = 256;
    private readonly record struct Run(int Start, int X, int Y, byte[] Weight, uint[] Paint, bool Falling);
    private readonly List<Run> runs = [];
    private readonly (int Swell, int Ripple)[] bend;
    private readonly int[][] rings;
    internal WaterKind Kind { get; }
    internal int LoopTicks => Kind switch
    {
        WaterKind.River => Period,
        WaterKind.Sea => Rows,
        WaterKind.Bay => Rows * 2,
        _ => Period * 2
    };
    public int Top { get; }
    public int Height { get; }

    /// <summary>Missing or invalid water data leaves the underlying painting usable.</summary>
    internal static WaterSurface? LoadOptional(string interfaceRoot, string id, int width, int height,
        ReadOnlySpan<uint> background, Action<string>? diagnostic)
    {
        string path = Path.Combine(interfaceRoot, "Artwork", "Water", id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Oversized water layout.");
            var layout = JsonSerializer.Deserialize(File.ReadAllBytes(path), ArtworkSceneJsonContext.Default.WaterLayout);
            if (layout?.Banks is not { Length: > 0 } || layout.Banks.Length + (layout.Falls?.Length ?? 0) > 32)
                throw new InvalidDataException("Invalid water reach count.");
            return new(width, height, layout, background);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            diagnostic?.Invoke($"Skipping water {id}: {error.Message}");
            return null;
        }
    }

    private WaterSurface(int width, int height, WaterLayout layout, ReadOnlySpan<uint> background)
    {
        Kind = layout.Kind;
        rings = layout.Rings ?? [];
        if (!Enum.IsDefined(Kind) || rings.Length > 16 || rings.Length > 0 && Kind != WaterKind.Swamp
            || layout.Falls is { Length: > 0 } && Kind != WaterKind.River)
            throw new InvalidDataException("Invalid water motion.");
        foreach (var ring in rings)
            if (ring is not { Length: 3 } || (uint)ring[0] >= width || (uint)ring[1] >= height || (uint)ring[2] >= LoopTicks)
                throw new InvalidDataException("Invalid ripple center or time.");
        int top = height, bottom = 0;
        int remaining = width * height;
        var falls = layout.Falls ?? [];
        for (int i = 0; i < layout.Banks.Length + falls.Length; i++)
        {
            bool falling = i >= layout.Banks.Length;
            var reach = falling ? falls[i - layout.Banks.Length] : layout.Banks[i];
            int previous = -1;
            if (reach is not { Length: >= 2 }) throw new InvalidDataException("Missing water bank sections.");
            foreach (var point in reach)
            {
                if (point is not { Length: 3 } || point[0] <= previous || point[0] > width
                    || point[1] < 0 || point[1] >= point[2] || point[2] > height)
                    throw new InvalidDataException("Invalid water bank coordinates.");
                previous = point[0];
                top = Math.Min(top, point[1]);
                bottom = Math.Max(bottom, point[2]);
            }
            BuildRuns(width, height, reach, background, falling, ref remaining);
        }
        Top = top;
        Height = bottom - top;
        bend = new (int, int)[width];
        for (int x = 0; x < width; x++)
        {
            int curve = (int)Math.Round(x * 0.06 + 9 * Math.Sin(x * 0.005) + 2 * Math.Sin(x * 0.023));
            bend[x] = Kind == WaterKind.River ? (curve, -curve / 2) : (curve / 4, -curve / 6);
        }
    }

    /// <summary>Rasterize each reach once. Fade ripples near the banks and bridge, but not at screen edges.</summary>
    private void BuildRuns(int width, int height, int[][] sections, ReadOnlySpan<uint> background, bool falling, ref int remaining)
    {
        int start = sections[0][0], end = sections[^1][0];
        var far = new int[end - start];
        var near = new int[end - start];
        for (int i = 1; i < sections.Length; i++)
        {
            int[] a = sections[i - 1], b = sections[i];
            for (int x = a[0]; x < b[0]; x++)
            {
                far[x - start] = a[1] + (b[1] - a[1]) * (x - a[0]) / (b[0] - a[0]);
                near[x - start] = a[2] + (b[2] - a[2]) * (x - a[0]) / (b[0] - a[0]);
            }
        }

        var row = new byte[end - start];
        int limit = Kind switch
        {
            WaterKind.Lake => 13,
            WaterKind.Bay => 22,
            WaterKind.Swamp => 23,
            _ => 32
        };
        int bottom = near.Max();
        for (int y = far.Min(); y < bottom; y++)
        {
            int first = -1;
            for (int x = start; x <= end; x++)
            {
                int i = x - start;
                if (x < end && y >= far[i] && y < near[i])
                {
                    if (first < 0) first = x;
                    int weight = y - far[i];
                    if (near[i] < height) weight = Math.Min(weight, near[i] - y);
                    if (start > 0) weight = Math.Min(weight, x - start);
                    if (end < width) weight = Math.Min(weight, end - x);
                    // Distant lakes can be just a few pixels deep. Keep a narrow feather at that scale.
                    weight = Math.Min(limit, Kind == WaterKind.Lake ? weight * 2 : weight);
                    // Bound the signed lighting adjustment so adding it to packed RGB cannot carry between channels.
                    uint pixel = background[y * width + x];
                    int r = (byte)(pixel >> 16), g = (byte)(pixel >> 8), b = (byte)pixel;
                    int range = Math.Min(Math.Min(r, Math.Min(g, b)), 255 - Math.Max(r, Math.Max(g, b)));
                    row[i] = (byte)Math.Min(weight, range);
                }
                else if (first >= 0)
                {
                    // Combat shades the panorama in place. Keep only the original paint under the moving water.
                    remaining -= x - first;
                    if (remaining < 0) throw new InvalidDataException("Water coverage exceeds the canvas.");
                    int offset = y * width + first;
                    runs.Add(new(offset, first, y, row[(first - start)..i], background.Slice(offset, x - first).ToArray(), falling));
                    first = -1;
                }
            }
        }
    }

    /// <summary>Combine two periodic wave fields in painting coordinates, with a separate clock for each habitat.</summary>
    public void Draw(Span<uint> target, uint tick)
    {
        int phase = (int)(tick % LoopTicks);
        var swell = Kind is WaterKind.Sea or WaterKind.Bay ? Waves.Roll : Waves.Swell;
        var ripple = Waves.Ripple;
        var lighting = Kind == WaterKind.Swamp ? Waves.StillLight : Waves.Light;
        var (dx, dy, wind, reflection) = Motion(phase);
        foreach (var run in runs)
        {
            if (run.Falling)
            {
                // Turn the wave field so highlights descend along the rock face.
                int fall = (run.Y + 5 * Period - phase * 5) % Period;
                for (int i = 0; i < run.Paint.Length; i++)
                {
                    int slope = ripple[((run.X + i) & (Rows - 1)) * Period + fall];
                    target[run.Start + i] = Shade(run.Paint[i], Waves.Light[144 + 2 * slope], run.Weight[i]);
                }
                continue;
            }
            int u = (run.X + dx + Period * 2) % (Period * 2);
            int v = (run.X + wind + Period * 2) % Period;
            int sy = run.Y + dy, ry = run.Y + reflection;
            for (int i = 0; i < run.Weight.Length; i += 2)
            {
                var curve = bend[run.X + i];
                int slope = swell[((sy + curve.Swell) & (Rows - 1)) * Period * 2 + u]
                          + ripple[((ry + curve.Ripple) & (Rows - 1)) * Period + v];
                int light = lighting[slope + 144];
                int at = run.Start + i;
                target[at] = Shade(run.Paint[i], light, run.Weight[i]);
                if (i + 1 < run.Weight.Length)
                    target[at + 1] = Shade(run.Paint[i + 1], light, run.Weight[i + 1]);
                u += 2;
                v += 2;
                if (u >= Period * 2) u -= Period * 2;
                if (v >= Period) v -= Period;
            }
            foreach (var ring in rings)
                DrawRing(target, run, ring, (phase + LoopTicks - ring[2]) % LoopTicks);
        }
    }

    /// <summary>Offsets for swell and wind. Open water rolls towards shore, sheltered water rocks back and forth.</summary>
    private (int X, int Y, int WindX, int WindY) Motion(int phase)
    {
        double angle = Math.Tau * phase / LoopTicks;
        return Kind switch
        {
            WaterKind.Sea => (Offset(30, 1), -phase, Offset(48, 2), -phase),
            WaterKind.Bay => (Offset(24, 2), Offset(12, 3), Offset(36, 2, Math.PI / 2), Offset(5, 4, Math.PI / 2)),
            WaterKind.Lake => (phase, 0, -phase, 0),
            WaterKind.Swamp => (Offset(10, 1), 0, Offset(14, 2, Math.PI / 2), 0),
            _ => (phase * 2, 0, phase, 0)
        };

        int Offset(int amplitude, int cycles, double shift = 0) => (int)Math.Round(amplitude * Math.Sin(angle * cycles + shift));
    }

    /// <summary>Two fading crests spread in perspective. Intersect each one with the visible water on this row.</summary>
    private static void DrawRing(Span<uint> target, Run run, int[] ring, int age)
    {
        const int duration = 104;
        int y = (run.Y - ring[1]) * 4;
        int radius = age * 2;
        if (age >= duration || Math.Abs(y) > radius) return;
        int center = ring[0] - run.X;
        int end = Math.Min(run.Paint.Length, center + radius + 1);
        for (int i = Math.Max(0, center - radius); i < end; i++)
        {
            int x = i - center;
            int distance = radius - (int)Math.Sqrt(x * x + y * y);
            if ((uint)distance >= Waves.Crests.Length) continue;
            int light = Waves.Crests[distance] * (duration - age) / duration;
            target[run.Start + i] = Shade(run.Paint[i], light, run.Weight[i]);
        }
    }

    private static uint Shade(uint pixel, int light, byte weight) =>
        unchecked(pixel + (uint)(((light * weight + 16) >> 5) * 0x010101));

    /// <summary>Periodic wave trains with varying wavelength, orientation and phase, shared across visits.</summary>
    private static class Waves
    {
        internal static readonly sbyte[] Swell = Build(Period * 2, 7, 19);
        internal static readonly sbyte[] Roll = Build(Period * 2, 3, 8);
        internal static readonly sbyte[] Ripple = Build(Period, 15, 31);
        internal static readonly int[] Crests = Enumerable.Range(0, 44)
            .Select(i => (int)(32 * Math.Sin(Math.Tau * i / 22) * (1 - i / 44.0))).ToArray();
        internal static readonly int[] Light = Enumerable.Range(-144, 289)
            .Select(slope => Math.Clamp((slope * 3 >> 3) + Math.Max(0, slope - 32), -32, 32)).ToArray();
        internal static readonly int[] StillLight = Enumerable.Range(-144, 289).Select(slope => Light[144 + (slope >> 2)]).ToArray();

        private static sbyte[] Build(int width, int low, int high)
        {
            var samples = new float[width * Rows];
            var random = new Random(width);
            for (int wave = 0; wave < 32; wave++)
            {
                double dx = Math.Tau * random.Next(-width / 64, width / 64 + 1) / width;
                double dy = Math.Tau * random.Next(low, high) / Rows;
                double phase = random.NextDouble() * Math.Tau;
                for (int x = 0; x < width; x++)
                {
                    double angle = x * dx + phase;
                    for (int y = 0; y < Rows; y++)
                        samples[y * width + x] += (float)Math.Sin(angle + y * dy);
                }
            }
            return Array.ConvertAll(samples, n => (sbyte)Math.Clamp((int)Math.Round(n * 4.5), -72, 72));
        }
    }
}
