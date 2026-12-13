using Atria.Core.Presentation.Artwork;
using Atria.Core.Game.Dialogue;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.Town;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using System.Text;

namespace Tests.Windows.Artwork;

/// <summary>Verify the optional pack against the actual archive IDs in a published Windows build.</summary>
public static class ArtworkPackTests
{
    public static void Verify(string game)
    {
        VerifyDialogueBlending();
        string ui = Path.GetFullPath(Path.Combine(game, "..", "interface"));
        int scenes = 0, entrances = 0, effects = 0;
        foreach (var path in Directory.GetFiles(Path.Combine(ui, "Artwork"), "manifest.json", SearchOption.AllDirectories))
        {
            string id = new DirectoryInfo(Path.GetDirectoryName(path)!).Name;
            var art = ArtworkSceneAssets.LoadOptional(ui, id, Console.WriteLine) ?? throw new InvalidDataException(id);
            Check(art.Manifest.Width == 3840 && art.Manifest.Height == 2160, id);
            WaterKind? kind = id switch
            {
                "01MERCEN" or "02GATHA" or "04SOUL" or "07MILL" or "12RULSSE" or "30BAURU" => WaterKind.River,
                "03UGA" or "05ANCIEN" or "16ACKLIN" or "19REFUGE" or "23HOPE" or "27DIYAR" => WaterKind.Sea,
                "10VANUA" or "14SINOV" or "33CASTLE" or "46SAGE" => WaterKind.Bay,
                "13VELOT" or "48OPPORT" => WaterKind.Lake,
                "31SWAMP" => WaterKind.Swamp,
                _ => null
            };
            Check(art.Water?.Kind == kind, id + " water profile");
            if (kind.HasValue) VerifyWater(art);
            if (id == "02GATHA") VerifyPortraitTransition(art, ui);
            scenes++;
            if (!char.IsDigit(id[0])) continue;
            int number = int.Parse(id[..2]);
            var town = TownSceneAssets.Load(game, Encoding.ASCII.GetBytes(id));
            var layout = TownArtworkLayout.LoadOptional(ui, id, 3840, 2160, Console.WriteLine) ?? throw new InvalidDataException(id);
            Check(TownArtworkLayout.IsAnimationCompatible(art.Manifest, number, out var error), id + error);
            Check(layout.Manifest.Objects.Length == SodScenePresentation.SelectableCount(town.Scene), id + " object count");
            foreach (var item in layout.Manifest.Objects)
            {
                Check(layout.HitTest(item.X + item.Width / 2, item.Y + item.Height / 2) == item.Index, $"{id} object {item.Index}");
                Check(layout.HitTest(item.LabelX, item.LabelY) == item.Index, $"{id} label {item.Index}");
                foreach (var other in layout.Manifest.Objects.Where(other => other.Index < item.Index))
                    Check(item.X >= other.X + other.Width || other.X >= item.X + item.Width
                        || item.Y >= other.Y + other.Height || other.Y >= item.Y + item.Height,
                        $"{id} overlapping buildings {item.Index} and {other.Index}");
                var inside = town.Scene.GetObject(item.Index).GetString(0);
                if (!inside.IsEmpty) TownSceneAssets.Load(game, inside.Span, false);
                entrances++;
            }
            foreach (var effect in TownEffectCatalog.Records)
            {
                if (effect.Town != number) continue;
                var renderer = new ArtworkSceneRenderer(art);
                var frame = new uint[art.Background.Length];
                var cursors = new int[5];
                for (int i = 0; i < effect.FrameCount; i++)
                {
                    cursors[effect.Slot] = i;
                    renderer.Draw(frame, cursors, true, (uint)i);
                }
                effects++;
            }
        }
        Console.WriteLine($"Validated {scenes} backgrounds, {entrances} entrances, {effects} animated layers.");
        Check(scenes == 88 && entrances == 134, "Incomplete location pack.");
        for (int i = 1; i <= 158; i++)
        {
            var portrait = ArtworkRaster.Load(Path.Combine(ui, "Artwork", "Portraits", $"{i}.bgra"), 960, 2048);
            Check(portrait is not null && portrait.Pixels.Any(pixel => pixel >> 24 == 255)
                && portrait.Pixels.Any(pixel => pixel >> 24 == 0), $"Portrait {i}");
        }
        using var icons = BinderArchive.Open(Path.Combine(game, "AT2SPR.000"));
        byte[] bytes = icons.ReadMember(icons.FindResource("ITEM"u8));
        var original = SpriteFile.Decode(bytes);
        var replacement = ItemArtwork.Apply(game, SpriteFile.Decode(bytes));
        for (int i = 0; i < original.Frames.Length; i++)
        {
            var runs = original.Frames[i].Runs;
            Check(runs.Where((run, k) => !run.Colors.SequenceEqual(replacement.Frames[i].Runs[k].Colors)).Any(), $"Item {i}");
        }
        Console.WriteLine($"Validated 158 portraits and {original.Frames.Length} item icons.");
        VerifyPanelArt(game, ui, replacement);
        VerifySpriteScaling();
        using var battles = BinderArchive.Open(Path.Combine(game, "BMP.000"));
        int battleCount = 0;
        foreach (var entry in battles.Entries)
        {
            if (entry.Name == "BATMENU") continue;
            var bmp = BmpImage.Decode(battles.ReadMember(entry.Index));
            var art = CombatArtwork.Load(game, entry.Name, bmp.Width, bmp.Height) ?? throw new InvalidDataException(entry.Name);
            var target = new ushort[640 * 480];
            int end = bmp.Width - 639;
            if (entry.Name is "BRIDGE" or "FIELD01" or "FIELD1" or "PLANE_F4" or "RIVER_F1" or "RIVER_F2" or "RIVER_F3"
                or "SWAMP_F1" or "SWAMP_F2" or "DESER_F2")
                VerifyCombatWater(art, entry.Name, end);
            art.DrawBackdrop(0, 0);
            int initial = art.ActorOffset;
            var first = bmp.Width <= CombatArtwork.WorldWidth ? art.World.ToArray() : null;
            int middle = end / 2;
            art.DrawBackdrop(middle, 0);
            Check(middle - art.ActorOffset + initial == Math.Max(0, (bmp.Width - CombatArtwork.WorldWidth) / 2), entry.Name + " midpoint");
            art.DrawBackdrop(end, 0);
            Check(end - art.ActorOffset + initial == Math.Max(0, bmp.Width - CombatArtwork.WorldWidth), entry.Name + " scroll");
            if (first is not null)
                Check(first.AsSpan().SequenceEqual(art.World), entry.Name + " fixed backdrop");
            art.DrawBackdrop(end, bmp.Height - 400);
            art.World[50 * CombatArtwork.WorldWidth + 2] = 0xf81f;
            art.World[50 * CombatArtwork.WorldWidth + CombatArtwork.WorldWidth - 3] = 0xf81f;
            art.CopyCenter(target);
            target[640 * 50 + 27] = 0xf800;
            target[640 * 400] = 0x001f;
            target[^1] = 0x07e0;
            var output = art.Compose(target);
            int row = (50 * 3 + 1) * 2560;
            Check(output.Length == 2560 * 1440 && output[row + 320 + 27 * 3 + 1] == 0xffff0000, entry.Name);
            Check(output[1200 * 2560 + 320] == 0xff0000ff
                && output[^321] == 0xff00ff00, entry.Name + " centered HUD");
            foreach (int y in new[] { 1200, 1439 })
            {
                var line = output.Slice(y * 2560, 2560);
                Check(line[..320].ContainsAnyExcept(line[0]) && line[^320..].ContainsAnyExcept(line[^1]),
                    entry.Name + " floor beside HUD");
            }
            Check(output[row + 6] == 0xffff00ff && output[row + 2553] == 0xffff00ff, entry.Name + " sides");
            battleCount++;
        }
        Console.WriteLine($"Validated {battleCount} combat backgrounds at far camera bounds.");
    }

    /// <summary>Compare actual water frames while keeping the banks, bridges and waterfall roof fixed.</summary>
    private static void VerifyWater(ArtworkSceneAssets art)
    {
        string id = art.Manifest.ResourceId;
        var water = art.Water ?? throw new InvalidDataException(id + " missing water");
        var frame = art.Background.ToArray();
        water.Draw(frame, 0);
        var first = frame.ToArray();
        water.Draw(frame, 37);
        Check(!first.AsSpan().SequenceEqual(frame), id + " motion");
        (int x, int y) = id switch
        {
            "02GATHA" => (568, 151),
            "05ANCIEN" => (282, 123),
            "30BAURU" => (538, 296),
            "12RULSSE" => (540, 268),
            "14SINOV" => (397, 207),
            "16ACKLIN" => (168, 230),
            "19REFUGE" => (236, 217),
            "23HOPE" => (426, 179),
            "27DIYAR" => (112, 154),
            "31SWAMP" => (337, 203),
            "46SAGE" => (175, 223),
            _ => (320, 100)
        };
        for (int row = y * 6 - 8; row < y * 6 + 8; row++)
        {
            int offset = row * art.Manifest.Width + x * 6 - 8;
            Check(frame.AsSpan(offset, 16).SequenceEqual(art.Background.AsSpan(offset, 16)), id + " dry landmark");
        }
        water.Draw(frame, (uint)water.LoopTicks);
        Check(first.AsSpan().SequenceEqual(frame), id + " water loop");
    }

    /// <summary>Return to the same camera and phase after scrolling and verify both the HD and legacy layers.</summary>
    private static void VerifyCombatWater(CombatArtwork art, string id, int end)
    {
        var target = new ushort[640 * 480];
        int start = id == "DESER_F2" ? end : 0; // The oasis is at the right edge.
        uint loop = id switch { "SWAMP_F1" or "DESER_F2" => 528, "SWAMP_F2" => 512, _ => 264 };
        art.DrawBackdrop(start, 0);
        art.CopyCenter(target);
        var first = art.Compose(target).ToArray();
        var underlay = art.World.ToArray();
        art.DrawBackdrop(start, 0, tick: 37);
        art.CopyCenter(target);
        Check(!art.World.AsSpan().SequenceEqual(underlay) && !art.Compose(target).SequenceEqual(first), id + " current");
        art.DrawBackdrop(end - start, 80, tick: 83);
        art.DrawBackdrop(start, 0, tick: loop);
        art.CopyCenter(target);
        Check(art.World.AsSpan().SequenceEqual(underlay) && art.Compose(target).SequenceEqual(first), id + " camera return");
    }

    private static void VerifySpriteScaling()
    {
        const int width = CombatArtwork.WorldWidth, pitch = CombatArtwork.OutputWidth;
        var backdrop = new ushort[width * 400];
        var world = new ushort[backdrop.Length];
        var output = new uint[pitch * 1200];
        Array.Fill(output, 0xff0000ffu);
        world[0] = world[width + 1] = world[^1] = 0xf800;
        new CombatSpriteScaler().Draw(world, backdrop, output);
        Check(output[pitch] == 0xffff0000 && output[^1] == 0xffff0000, "Clipped sprite centers at both edges");
        Check(output[2 * pitch + 1] == 0xffff0000, "Continuous diagonal between red samples");
        Check(output[pitch + 1] == 0xffbf003f && output[pitch + 3] == 0xff0000ff, "Blend edges over the HD backdrop only");
    }

    private static void VerifyPanelArt(string game, string ui, SpriteFile items)
    {
        var panels = PanelArtwork.Open(game) ?? throw new InvalidDataException("Missing panel art.");
        var target = new ushort[640 * 480];
        for (int first = 0; first < items.Frames.Length; first += 16)
        {
            int size = first == 96 ? 192 : 384;
            var sheet = ArtworkRaster.Load(Path.Combine(ui, "Artwork", "Panels", $"icons{first}.bgra"),
                first == 96 ? 96 : 384, size, size) ?? throw new InvalidDataException($"Panel sheet {first}");
            panels.BeginFrame();
            int count = Math.Min(16, items.Frames.Length - first);
            for (int i = 0; i < count; i++)
                panels.Item(target, items.Frames[first + i], first + i, (i % 4) * 32, (i / 4) * 32);
            var result = panels.ComposeStatus(target);
            for (int y = 0; y < sheet.Height; y++)
                Check(result.Slice(y * PanelArtwork.OutputWidth, size).SequenceEqual(sheet.Pixels.AsSpan(y * size, size)),
                    $"Full resolution panel icons {first}, row {y}");
            target[0] = (ushort)~target[0];
            Check(panels.ComposeStatus(target)[0] == SpriteRaster.ToBgra32(target[0]), "A later modal must cover equipment.");
        }
        var heroes = Atria.Core.Game.State.HeroCatalog.Default;
        for (int i = 0; i < heroes.Count; i++)
        foreach (var (width, height) in new[] { (360, 240), (252, 165) })
        {
            int hero = heroes[i].Portrait;
            var image = ArtworkRaster.Load(Path.Combine(ui, "Artwork", "Panels", $"face{hero}-{width}.bgra"), height, width, width);
            Check(image is not null && image.Pixels.Any(p => p >> 24 == 255) && image.Pixels.Any(p => p >> 24 == 0),
                $"Character portrait {hero} at {width}");
        }
    }

    /// <summary>Optimized portrait and panel paths must match scalar composition byte for byte.</summary>
    private static void VerifyDialogueBlending()
    {
        var random = new Random(17);
        uint[] foreground = new uint[513], row = new uint[513];
        for (int x = 0; x < row.Length; x++)
        {
            foreground[x] = (uint)random.Next(1 << 24) | (uint)(x % 256) << 24;
            row[x] = (uint)random.Next(1 << 24) | (x < 256 ? 0xff000000u : (uint)(x % 256) << 24);
        }
        var expected = row.ToArray();
        for (int x = 0; x < row.Length; x++)
            OverlaySurface.Blend(expected, x, foreground[x], (byte)(foreground[x] >> 24));
        OverlaySurface.BlendRow(row, foreground);
        Check(row.SequenceEqual(expected), "Portrait blending including transparent margins and partial vectors");

        var ui = new uint[640 * 480];
        Array.Fill(ui, 0xbf000000u, 0, 640);
        var scene = new uint[960 * 720];
        for (int x = 0; x < 256; x++)
        {
            scene[x] = expected[x] = 0xff000000u | (uint)x * 0x010101u;
            OverlaySurface.Blend(expected, x, 0, 191);
        }
        OverlaySurface.CompositeCenteredUi(scene, 960, 720, ui);
        Check(scene.AsSpan(0, 256).SequenceEqual(expected.AsSpan(0, 256)), "Dialogue shade rounding");
    }

    private static void VerifyPortraitTransition(ArtworkSceneAssets art, string ui)
    {
        var frame = new ArtworkFrameBuffer(art);
        var portraits = new DialogueArtwork(Path.Combine(ui, "Artwork", "Portraits"));
        var overlay = new uint[640 * 480];
        foreach (int id in new[] { 3, 4, 46, 157 })
        {
            Check(portraits.Prepare(new DialogueRequest(id % 2, id, false, []), 0, [], true), $"Portrait {id}");
            frame.Begin(overlay, [], false, 0, portraits);
            var shown = frame.Finish();
            Check(!shown[^art.Manifest.Width..].SequenceEqual(art.Background.AsSpan(^art.Manifest.Width)),
                $"Portrait {id} must reach the lower edge");
            overlay[430 * 640 + id] = 0xa0000000;
            frame.Begin(overlay, [], false, 0, portraits);
            var fresh = new ArtworkFrameBuffer(art);
            fresh.Begin(overlay, [], false, 0, portraits);
            Check(frame.Finish().SequenceEqual(fresh.Finish()), $"Cached portrait {id}");
        }
        portraits.Clear();
        Array.Clear(overlay);
        frame.Begin(overlay, [], false, 0, portraits);
        Check(frame.Finish().SequenceEqual(art.Background), "Dialogue left portrait pixels behind.");
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
    }
}
