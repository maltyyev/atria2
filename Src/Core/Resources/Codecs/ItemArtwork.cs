namespace Atria.Core.Resources.Codecs;

/// <summary>Replaces item colors while retaining original run coverage and frame metadata.</summary>
public static class ItemArtwork
{
    private const int IconSize = 32, Columns = 4, PerSheet = Columns * Columns;

    public static SpriteFile Apply(string gameRoot, SpriteFile original)
    {
        string directory = Path.Combine(gameRoot, "..", "interface", "Artwork", "Items");
        if (!Directory.Exists(directory)) return original;
        for (int first = 0; first < original.Frames.Length; first += PerSheet)
        {
            string path = Path.Combine(directory, $"icons{first}.bmp");
            if (!File.Exists(path)) continue;
            try
            {
                int count = Math.Min(PerSheet, original.Frames.Length - first);
                var file = new FileInfo(path);
                if (file.Length > 128 * 1024) throw new InvalidDataException("Item sheet too large.");
                var sheet = BmpImage.Decode(File.ReadAllBytes(path));
                if (sheet.Width != Math.Min(Columns, count) * IconSize || sheet.Height != (count + Columns - 1) / Columns * IconSize)
                    throw new InvalidDataException("Item sheet dimensions do not match the sprite bank.");
                var colors = sheet.ToRgb565();
                for (int i = 0; i < count; i++)
                {
                    var frame = original.Frames[first + i];
                    if (frame.Width != IconSize || frame.Height != IconSize) continue;
                    int origin = (i / Columns * sheet.Width + i % Columns) * IconSize;
                    foreach (var run in frame.Runs)
                        colors.AsSpan(origin + run.Y * sheet.Width + run.X, run.Colors.Length).CopyTo(run.Colors);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.WriteLine($"Skipping item artwork {path}: {error.Message}");
            }
        }
        return original;
    }
}
