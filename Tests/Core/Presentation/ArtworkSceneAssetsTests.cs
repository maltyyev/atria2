using System.Buffers.Binary;
using System.Text.Json;
using Atria.Core.Presentation.Artwork;

namespace Tests.Core.Presentation;

public static class ArtworkSceneAssetsTests
{
    public static string Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "AtriaArtwork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Check(ArtworkSceneAssets.NormalizeResourceId("01mercen.sod") == "01MERCEN", "stable resource ID normalization");
            string interfaceRoot = Path.Combine(root, "interface");
            string scene = Path.Combine(interfaceRoot, "Artwork", "01MERCEN");
            Directory.CreateDirectory(scene);
            File.WriteAllBytes(Path.Combine(scene, "background.bmp"), Bmp24(2, 2, [0x12, 0x34, 0x56]));
            File.WriteAllBytes(Path.Combine(scene, "layer.bmp"), Bmp24(2, 2, [0x78, 0x9a, 0xbc]));
            File.WriteAllBytes(Path.Combine(scene, "opacity.bmp"), Bmp8(2, 2, [0, 64, 128, 255]));

            Check(ArtworkSceneAssets.LoadOptional(interfaceRoot, "01MERCEN") is null, "missing manifest keeps legacy fallback without diagnostic");
            WriteManifest(scene, Manifest("background.bmp", "layer.bmp", "opacity.bmp"));
            ArtworkSceneAssets loaded = ArtworkSceneAssets.LoadOptional(interfaceRoot, "01MERCEN.sod")
                ?? throw new Exception("Artwork: valid manifest did not load.");
            Check(loaded.Manifest.Width == 2 && loaded.Manifest.Height == 2, "canvas dimensions loaded");
            Check(loaded.Background.Length == 4 && loaded.Layers.Length == 1, "bounded background and layer decoded");
            Check(loaded.Layers[0].Opacity.SequenceEqual(new byte[] { 0, 64, 128, 255 }), "grayscale opacity decoded independently from color");

            string? diagnostic = null;
            WriteManifest(scene, Manifest("background.bmp", "../outside.bmp", "opacity.bmp"));
            Check(ArtworkSceneAssets.LoadOptional(interfaceRoot, "01MERCEN", message => diagnostic = message) is null, "path traversal selects fallback");
            Check(diagnostic?.Contains("rejected", StringComparison.Ordinal) == true, "invalid installed data reports the fallback");

            diagnostic = null;
            WriteManifest(scene, Manifest("background.bmp", "layer.bmp", "opacity.bmp") with
            {
                Layers = [Manifest("background.bmp", "layer.bmp", "opacity.bmp").Layers[0] with { X = 1, Width = 2 }]
            });
            Check(ArtworkSceneAssets.LoadOptional(interfaceRoot, "01MERCEN", message => diagnostic = message) is null, "out-of-canvas layer selects fallback");
            Check(diagnostic is not null, "malformed visual geometry reports the fallback");
            return "Artwork manifest validation passed (safe paths, bounded decode, mask, identity and fallback diagnostics).";
        }
        finally
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string fullRoot = Path.GetFullPath(root);
            if (!fullRoot.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Refusing to clean a non-temporary artwork test path.");
            Directory.Delete(fullRoot, recursive: true);
        }
    }

    private static ArtworkSceneManifest Manifest(string background, string color, string opacity) => new()
    {
        Version = 1,
        ResourceId = "01MERCEN",
        Width = 2,
        Height = 2,
        Background = background,
        Layers = [new ArtworkLayerManifest
        {
            Name = "guard",
            Color = color,
            Opacity = opacity,
            FrameWidth = 2,
            FrameHeight = 2,
            Columns = 1,
            FrameCount = 1,
            X = 0,
            Y = 0,
            Width = 2,
            Height = 2
        }]
    };

    private static void WriteManifest(string directory, ArtworkSceneManifest manifest) =>
        File.WriteAllBytes(Path.Combine(directory, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(manifest));

    private static byte[] Bmp24(int width, int height, byte[] bgr)
    {
        int stride = (width * 3 + 3) & ~3;
        byte[] bytes = new byte[54 + stride * height];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), -height);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 24);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(34), (uint)(stride * height));
        for (int i = 0; i < width * height; i++) bgr.AsSpan().CopyTo(bytes.AsSpan(54 + (i / width) * stride + (i % width) * 3, 3));
        return bytes;
    }

    private static byte[] Bmp8(int width, int height, byte[] values)
    {
        int stride = (width + 3) & ~3, offset = 54 + 256 * 4;
        byte[] bytes = new byte[offset + stride * height];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), (uint)offset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), -height);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(34), (uint)(stride * height));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(46), 256);
        for (int i = 0; i < 256; i++) bytes[54 + i * 4] = bytes[54 + i * 4 + 1] = bytes[54 + i * 4 + 2] = (byte)i;
        for (int i = 0; i < values.Length; i++) bytes[offset + (i / width) * stride + i % width] = values[i];
        return bytes;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Artwork: " + message);
    }
}
