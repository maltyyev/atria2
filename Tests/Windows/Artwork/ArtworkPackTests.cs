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
        string ui = Path.GetFullPath(Path.Combine(game, "..", "interface"));
        int scenes = 0, entrances = 0, effects = 0;
        foreach (var path in Directory.GetFiles(Path.Combine(ui, "Artwork"), "manifest.json", SearchOption.AllDirectories))
        {
            string id = new DirectoryInfo(Path.GetDirectoryName(path)!).Name;
            var art = ArtworkSceneAssets.LoadOptional(ui, id, Console.WriteLine) ?? throw new InvalidDataException(id);
            Check(art.Manifest.Width == 3840 && art.Manifest.Height == 2160, id);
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
        using var battles = BinderArchive.Open(Path.Combine(game, "BMP.000"));
        int battleCount = 0;
        foreach (var entry in battles.Entries)
        {
            if (entry.Name == "BATMENU") continue;
            var bmp = BmpImage.Decode(battles.ReadMember(entry.Index));
            var art = CombatArtwork.Load(game, entry.Name, bmp.Width, bmp.Height) ?? throw new InvalidDataException(entry.Name);
            var target = new ushort[640 * 480];
            art.DrawBackdrop(target, bmp.Width - 639, bmp.Height - 400);
            target[640 * 50 + 27] = 0xf800;
            target[^1] = 0x07e0;
            var output = art.Compose(target);
            Check(output.Length == 1920 * 1440 && (output[(50 * 3 + 1) * 1920 + 27 * 3 + 1] & 0xff0000) != 0 && (output[^1] & 0xff00) != 0, entry.Name);
            battleCount++;
        }
        Console.WriteLine($"Validated {battleCount} combat backgrounds at far camera bounds.");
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
