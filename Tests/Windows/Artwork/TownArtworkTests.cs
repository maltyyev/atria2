using Atria.Core.Game.Town;
using Atria.Core.Presentation;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Town;
using Atria.Core.Resources;
using System.Diagnostics;

namespace Tests.Windows.Artwork;

public static class TownArtworkTests
{
    /// <summary>Checks independently measured door positions against the original scene and its destinations.</summary>
    public static string VerifyEntrances(string gameRoot, string interfaceRoot)
    {
        const string scene = "01MERCEN";
        var town = TownSceneAssets.Load(gameRoot, "01mercen.sod"u8);
        var plate = BmpImage.Decode(File.ReadAllBytes(Path.Combine(interfaceRoot, "Artwork", scene, "background.bmp")));
        var layout = TownArtworkLayout.LoadOptional(interfaceRoot, scene, plate.Width, plate.Height)
            ?? throw new InvalidDataException("Missing or malformed town layout.");
        (int X, int Y, string Member, int Mode)[] doors = [
            (1676, 1167, "01_ALAN", 410), (2024, 1119, "01_SHOP", 430),
            (2324, 1025, "01_GUILD", 410), (2626, 1193, "01_BAR", 420)
        ];
        foreach (var (width, height) in new[] { (3840, 2160), (2560, 1440), (1280, 960) })
        {
            var view = Viewport.Fit(width, height, plate.Width, plate.Height);
            int Pick(int x, int y)
            {
                int px = view.X + x * view.Width / 3840, py = view.Y + y * view.Height / 2160;
                return view.TryMapInput(px, py, plate.Width, plate.Height, out int sx, out int sy) ? layout.HitTest(sx, sy) : -1;
            }
            Check(Pick(1810, 1120) == -1 && Pick(2185, 1100) == -1 && Pick(2130, 830) == -1, "paths and tower are not entrances");
            var controller = new TownController();
            var commands = new List<TownCommand>();
            controller.Initialize(town.Scene, town.Objects, 1, "01mercen.sod"u8.ToArray(), default, TownCatalog.Get(1).MusicTrack, commands.Add);
            controller.Input(default, false, commands.Add);
            for (int i = 0; i < doors.Length; i++)
            {
                var door = doors[i];
                int index = Pick(door.X, door.Y);
                Check(index == i, $"{width}x{height} door {door.Member}");
                var point = layout.Find(index)!;
                Check(layout.HitTest(point.LabelX, point.LabelY) == i, $"marker for {door.Member}");
                controller.PointerSelect(index);
                controller.Input(new(Next: true), false, commands.Add);
                Check(controller.Selection == (i + 1) % doors.Length, "next building");
                controller.Input(new(Previous: true), false, commands.Add);
                Check(controller.Selection == i, "previous building");
                controller.Input(new(Accept: true), false, commands.Add);
                Check(commands[^1].Kind == TownEffectKind.OpenActionMenu, "entrance menu");
                controller.ChooseAction(0, commands.Add);
                controller.CompletePreEnter(true, 400, commands.Add);
                Check(commands[^1] == new TownCommand(TownEffectKind.ChangeMode, door.Mode), $"mode for {door.Member}");
                var reference = controller.Scene.GetObject(controller.Selection).GetString(0);
                var inside = TownSceneAssets.Load(gameRoot, reference.Span, loadObjects: door.Mode != 420);
                Check(inside.ResourceId.Equals(door.Member, StringComparison.OrdinalIgnoreCase), $"destination for {door.Member}");
            }
        }
        return "All four doorways, selection markers, navigation and interior resources passed in three viewports.";
    }

    public static string Run(string interfaceRoot)
    {
        ArtworkSceneAssets assets = ArtworkSceneAssets.LoadOptional(interfaceRoot, "01MERCEN.SOD")
            ?? throw new InvalidDataException("The packaged 01MERCEN artwork manifest was not loaded.");
        TownArtworkLayout layout = TownArtworkLayout.LoadOptional(interfaceRoot, "01MERCEN", assets.Manifest.Width, assets.Manifest.Height)
            ?? throw new InvalidDataException("The packaged 01MERCEN town layout was not loaded.");
        Check(assets.Manifest.Width == 3840 && assets.Manifest.Height == 2160, "UHD canvas dimensions");
        Check(assets.Layers.Length == 2, "watchman and pennant");
        Check(assets.Water is not null, "mercenary water layout");
        var guard = assets.Layers[0].Manifest;
        var flag = assets.Layers[1].Manifest;
        Check(guard.FrameCount == 11 && guard.FrameMap?.Length == 132 && guard.FrameTicks == 2, "watchman timeline");
        Check(flag.FrameCount == 33 && flag.FrameTicks == 1, "pennant timeline");
        Check(TownArtworkLayout.IsAnimationCompatible(assets.Manifest, 1, out string bindingError), "native slot/frame bindings: " + bindingError);
        ArtworkSceneManifest badSlot = assets.Manifest with
        {
            Layers = [assets.Layers[0].Manifest with { AnimationSlot = 5 }, flag]
        };
        Check(!TownArtworkLayout.IsAnimationCompatible(badSlot, 1, out _), "unavailable TownController cursor selects legacy fallback");
        ArtworkSceneManifest shortTimeline = assets.Manifest with
        {
            Layers = [assets.Layers[0].Manifest with { FrameTicks = 0, FrameMap = [0, 1, 2] }, flag]
        };
        Check(!TownArtworkLayout.IsAnimationCompatible(shortTimeline, 1, out _), "short frame map selects legacy fallback");
        for (int index = 0; index < 4; index++)
        {
            TownArtworkObject item = layout.Find(index) ?? throw new InvalidDataException($"Selectable house {index} has no artwork layout.");
            Check(layout.HitTest(item.X + item.Width / 2, item.Y + item.Height / 2) == index, $"house {index} hit target");
        }
        Check(layout.HitTest(4, 4) == -1, "empty artwork space does not select a house");

        var renderer = new ArtworkSceneRenderer(assets);
        var target = new uint[assets.Manifest.Width * assets.Manifest.Height];
        Span<int> cursors = stackalloc int[5];
        renderer.Draw(target, cursors);
        uint[] firstFrame = target.ToArray();
        const int loopTicks = 264;
        var seen = new HashSet<int>();
        for (int tick = 0; tick < loopTicks; tick++)
        {
            renderer.Draw(target, cursors, sceneTick: (uint)tick);
            int pose = guard.FrameMap![tick / guard.FrameTicks];
            seen.Add(pose);
            if (tick > 0)
                Check(Math.Abs(pose - guard.FrameMap[(tick - 1) / guard.FrameTicks]) <= 1, "continuous head turn");
            Check(Difference(assets.Background, target, 1160, 785, 1350, 890, assets.Manifest.Width) > 100, "watchman on tower");
            Check(Difference(firstFrame, target, 1168, 917, 1298, 1007, assets.Manifest.Width) == 0, "stationary boots");
            Check(Difference(assets.Background, target, 1832, 725, 1838, 815, assets.Manifest.Width) > 10, "flag attached");
            if (tick == 52)
            {
                Check(Difference(firstFrame, target, 1160, 785, 1350, 895, assets.Manifest.Width) > 100, "watchman turns");
                Check(Difference(firstFrame, target, 0, 1760, 1150, 2140, 3840) > 200000, "foreground current");
                Check(Difference(firstFrame, target, 3020, 1560, 3500, 1730, 3840) > 30000, "upstream current");
                Check(Difference(firstFrame, target, 2800, 1590, 2820, 1630, 3840) > 100, "ripples below the railing");
                Check(Difference(assets.Background, target, 2550, 1500, 2730, 1840, 3840) == 0, "fixed bridge deck");
                Check(Difference(assets.Background, target, 2870, 1580, 2920, 1780, 3840) == 0, "fixed bridge post");
                Check(Difference(assets.Background, target, 2160, 1820, 3840, 2160, 3840) == 0, "fixed grass bank");
            }
            if (tick % flag.FrameCount != 0)
                Check(Difference(firstFrame, target, 1830, 702, 1988, 838, assets.Manifest.Width) > 100, "flag moves");
        }
        Check(seen.Count == guard.FrameCount, "all watchman poses used");
        renderer.Draw(target, cursors, sceneTick: loopTicks);
        Check(target.AsSpan().SequenceEqual(firstFrame), "watchman, pennant and current loop back to the initial frame");
        renderer.Draw(target, cursors, drawAnimatedLayers: false);
        Check(target.AsSpan().SequenceEqual(assets.Background), "animation gate");
        var ui = new uint[OverlaySurface.Width * OverlaySurface.Height];
        OverlaySurface.Blend565(ui, 20 * OverlaySurface.Width + 20, 0, 191);
        OverlaySurface.Blend565(ui, 20 * OverlaySurface.Width + 21, 0x07e0, 128);
        const int sample = 90 * 3840 + 480 + 90;
        uint original = target[sample];
        OverlaySurface.CompositeCenteredUi(target, assets.Manifest.Width, assets.Manifest.Height, ui);
        Check(target[sample] != original, "centered 4:3 UI overlay is composited over widescreen art");
        Check(target[0] == assets.Background[0], "wide decorative edges stay outside the legacy UI plane");
        var retained = new ArtworkFrameBuffer(assets);
        foreach (int tick in new[] { 0, 1, 2, 52, 188, 189, 190, 261, 264 })
        {
            if (tick == 1) Array.Fill(ui, 0x95002010u, OverlaySurface.Width * 320, OverlaySurface.Width * 140);
            if (tick == 188) Array.Clear(ui);
            bool animate = tick is not (52 or 190);
            bool showLabel = tick < 52;
            if (showLabel) retained.Invalidate(1025, 3);
            Span<uint> current = retained.Begin(ui, cursors, animate, (uint)tick);
            renderer.Draw(target, cursors, animate, (uint)tick);
            if (showLabel)
            {
                int marker = 1025 * assets.Manifest.Width + 1640 + tick;
                current[marker] = target[marker] = 0xffffff00;
                retained.Invalidate(1025, 3);
            }
            OverlaySurface.CompositeCenteredUi(target, assets.Manifest.Width, assets.Manifest.Height, ui);
            Check(retained.Finish().SequenceEqual(target), $"retained frame matches full redraw at tick {tick}");
        }
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
        {
            retained.Begin(ui, cursors, true, (uint)i);
            retained.Finish();
        }
        timer.Stop();

        Span<uint> pixel = stackalloc uint[1];
        pixel[0] = 0xffff0000;
        OverlaySurface.Blend565(pixel, 0, 0, 191);
        Check((pixel[0] >> 24) == 255 && ((pixel[0] >> 16) & 255) is >= 62 and <= 66,
            "quarter-dark dialogue overlay preserves an opaque black operation");
        OverlaySurface.Blend565(pixel, 0, 0x07e0, 128);
        Check(((pixel[0] >> 8) & 255) > 95, "half tint composites over the independent background");
        return $"Packaged mercenary artwork loaded; four object regions, flag, guard, water, bridge and overlays passed. Warmed HD scene: {timer.Elapsed.TotalMilliseconds / 20:F2} ms/frame.";
    }

    private static int Difference(uint[] first, Span<uint> second, int left, int top, int right, int bottom, int stride)
    {
        int changed = 0;
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
                if (first[y * stride + x] != second[y * stride + x]) changed++;
        return changed;
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Town artwork: " + detail);
    }
}
