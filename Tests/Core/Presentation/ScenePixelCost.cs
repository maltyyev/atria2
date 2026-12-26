#if ATRIA_FRAME_STATS
using System.Diagnostics;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Sprites;

namespace Tests.Core.Presentation;

/// <summary>PC calibration of individual operations. No window, mobile locks, Metal or game clock.</summary>
internal static class ScenePixelCost
{
    internal static void Run(string interfaceRoot)
    {
        const int count = 600, size = OverlaySurface.Width * OverlaySurface.Height;
        const string town = "01MERCEN";
        if (!File.Exists(Path.Combine(interfaceRoot, "Artwork", "Water", town + ".json")))
            throw new InvalidDataException("Missing river layout.");
        var assets = ArtworkSceneAssets.LoadOptional(interfaceRoot, town, message => throw new InvalidDataException(message))
            ?? throw new InvalidDataException("Missing town artwork.");
        var surface = new ArtworkFrameBuffer(assets);
        var ui = new uint[size];
        var source = new ushort[size];
        for (int i = 0; i < source.Length; i++) source[i] = unchecked((ushort)i);
        var legacy = new uint[size];
        var stage = new uint[assets.Background.Length];
        var output = new uint[stage.Length];
        if (stage.Length < size) throw new InvalidDataException("Artwork smaller than the legacy buffer.");
        // Fixed selection, empty UI. Sample the default 21 ms schedule at ideal 60 Hz.
        ReadOnlySpan<uint> Compose(int frame, bool effects)
        {
            surface.Begin(ui, [0, 0], effects, (uint)(frame * 1000 / (60 * 21)));
            return surface.Finish();
        }

        int changes = 0;
        for (int i = 0; i < count; i++)
        {
            var pixels = Compose(i, true);
            if (i == 0 || !pixels.SequenceEqual(output)) changes++;
            pixels.CopyTo(output);
        }
        Console.WriteLine($"size={surface.Width}x{surface.Height} requests={count} distinctFromPrevious={changes}");

        void CopyPair(uint[] pixels)
        {
            pixels.AsSpan().CopyTo(stage);
            stage.AsSpan(0, pixels.Length).CopyTo(output);
        }

        (string Name, Action<int> Step)[] cases =
        [
            ("convert", _ =>
            {
                for (int i = 0; i < size; i++) legacy[i] = SpriteRaster.ToBgra32(source[i]);
            }),
            ("copyLegacy", _ => CopyPair(legacy)),
            ("copyArtwork", _ => CopyPair(assets.Background)),
            ("plate", i => Compose(i, false)),
            ("animated", i => Compose(i, true))
        ];
        using var process = Process.GetCurrentProcess();
        for (int round = 0; round < cases.Length; round++)
        for (int j = 0; j < cases.Length; j++)
        {
            var (name, step) = cases[(round + j) % cases.Length];
            for (int i = 0; i < 60; i++) step(i);
            var cpu = process.TotalProcessorTime;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++) step(i);
            var elapsed = Stopwatch.GetElapsedTime(start);
            cpu = process.TotalProcessorTime - cpu;
            Console.WriteLine(FormattableString.Invariant(
                $"round={round} case={name} wallMs={elapsed.TotalMilliseconds:F1} cpuMs={cpu.TotalMilliseconds:F1}"));
        }
    }
}
#endif
