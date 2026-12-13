using System.Text.Json;
using System.Text.Json.Serialization;
using Atria.Core.Resources;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Describes one safe-to-load raster layer in a platform-independent artwork scene.</summary>
public sealed record ArtworkLayerManifest
{
    public required string Name { get; init; }
    public required string Color { get; init; }
    public required string Opacity { get; init; }
    public required int FrameWidth { get; init; }
    public required int FrameHeight { get; init; }
    public required int Columns { get; init; }
    public required int FrameCount { get; init; }
    public int AnimationSlot { get; init; } = -1;
    /// <summary>Positive values step through the artwork timeline independently of the original sprite cursor.</summary>
    public int FrameTicks { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public int[]? FrameMap { get; init; }
}

/// <summary>Describes a fixed-size background and ordered, independently animated image layers.</summary>
public sealed record ArtworkSceneManifest
{
    public required int Version { get; init; }
    public required string ResourceId { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string Background { get; init; }
    public required ArtworkLayerManifest[] Layers { get; init; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(ArtworkSceneManifest))]
[JsonSerializable(typeof(WaterLayout))]
internal partial class ArtworkSceneJsonContext : JsonSerializerContext
{
}

/// <summary>Owns decoded artwork for one active scene; it does not retain platform or game-mode state.</summary>
public sealed class ArtworkSceneAssets
{
    private const int MaximumFileBytes = 64 * 1024 * 1024;
    private const int MaximumCanvasPixels = 3840 * 2160;
    private const int MaximumDecodedPixels = 24_000_000;
    private ArtworkSceneAssets(ArtworkSceneManifest manifest, uint[] background, ArtworkRasterLayer[] layers)
    {
        Manifest = manifest;
        Background = background;
        Layers = layers;
    }

    public ArtworkSceneManifest Manifest { get; }
    public uint[] Background { get; }
    public ArtworkRasterLayer[] Layers { get; }
    internal WaterSurface? Water { get; private init; }

    /// <summary>Returns null when no scene manifest exists; invalid installed data is logged and falls back.</summary>
    public static ArtworkSceneAssets? LoadOptional(string interfaceRoot, string resourceId, Action<string>? diagnostic = null)
    {
        string stableId = NormalizeResourceId(resourceId);
        string sceneDirectory = Path.GetFullPath(Path.Combine(interfaceRoot, "Artwork", stableId));
        string manifestPath = Path.Combine(sceneDirectory, "manifest.json");
        if (!File.Exists(manifestPath)) return null;

        try
        {
            var file = new FileInfo(manifestPath);
            if (file.Length is <= 0 or > MaximumFileBytes) throw new InvalidDataException("Artwork manifest size is outside its limit.");
            var manifest = JsonSerializer.Deserialize(File.ReadAllBytes(manifestPath), ArtworkSceneJsonContext.Default.ArtworkSceneManifest)
                ?? throw new InvalidDataException("Artwork manifest is empty.");
            ValidateManifest(manifest, stableId);

            uint[] background = LoadBmp(ResolveAssetPath(sceneDirectory, manifest.Background), 24, manifest.Width, manifest.Height).Pixels;
            var layers = new ArtworkRasterLayer[manifest.Layers.Length];
            for (int i = 0; i < layers.Length; i++)
            {
                ArtworkLayerManifest layer = manifest.Layers[i];
                long atlasWidth = (long)layer.FrameWidth * layer.Columns;
                int rows = (layer.FrameCount + layer.Columns - 1) / layer.Columns;
                long atlasHeight = (long)layer.FrameHeight * rows;
                var color = LoadBmp(ResolveAssetPath(sceneDirectory, layer.Color), 24, checked((int)atlasWidth), checked((int)atlasHeight));
                var opacity = LoadBmp(ResolveAssetPath(sceneDirectory, layer.Opacity), 8, checked((int)atlasWidth), checked((int)atlasHeight));
                var alpha = new byte[opacity.Pixels.Length];
                for (int pixel = 0; pixel < alpha.Length; pixel++)
                {
                    uint gray = opacity.Pixels[pixel];
                    byte red = (byte)(gray >> 16), green = (byte)(gray >> 8), blue = (byte)gray;
                    if (red != green || green != blue) throw new InvalidDataException("Artwork opacity BMP must use a grayscale palette.");
                    alpha[pixel] = red;
                }
                layers[i] = new(layer, color.Width, color.Height, color.Pixels, alpha);
            }

            return new(manifest, background, layers)
            {
                Water = WaterSurface.LoadOptional(interfaceRoot, stableId, manifest.Width, manifest.Height, background, diagnostic)
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException)
        {
            diagnostic?.Invoke($"HD artwork '{stableId}' was rejected; using the original scene: {error.Message}");
            return null;
        }
    }

    /// <summary>Normalizes an archive member ID for a single safe artwork directory name.</summary>
    public static string NormalizeResourceId(string resourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        string name = Path.GetFileNameWithoutExtension(resourceId.Trim()).ToUpperInvariant();
        if (name.Length is 0 or > 32 || name.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-')))
            throw new ArgumentException("Artwork resource ID is not a stable ASCII identifier.", nameof(resourceId));
        return name;
    }

    private static void ValidateManifest(ArtworkSceneManifest manifest, string stableId)
    {
        if (manifest.Version != 1 || !string.Equals(NormalizeResourceId(manifest.ResourceId), stableId, StringComparison.Ordinal))
            throw new InvalidDataException("Artwork manifest version or resource identity is invalid.");
        if (manifest.Width is < 1 or > 4096 || manifest.Height is < 1 or > 2160 || (long)manifest.Width * manifest.Height > MaximumCanvasPixels)
            throw new InvalidDataException("Artwork canvas dimensions exceed their limit.");
        if (manifest.Layers is null || manifest.Layers.Length > 12)
            throw new InvalidDataException("Artwork layer count is outside its limit.");

        long decodedPixels = (long)manifest.Width * manifest.Height;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (ArtworkLayerManifest layer in manifest.Layers)
        {
            if (layer is null || string.IsNullOrWhiteSpace(layer.Name) || !names.Add(layer.Name))
                throw new InvalidDataException("Artwork layer names must be unique and nonempty.");
            if (layer.FrameWidth is < 1 or > 4096 || layer.FrameHeight is < 1 or > 4096 || layer.Columns is < 1 or > 16 || layer.FrameCount is < 1 or > 128 || layer.AnimationSlot is < -1 or > 31)
                throw new InvalidDataException("Artwork layer frame geometry is outside its limit.");
            if (layer.FrameTicks < 0 || (layer.FrameTicks > 0 && layer.AnimationSlot < 0))
                throw new InvalidDataException("Timed artwork requires a valid animation slot and a positive interval.");
            if (layer.FrameMap is { } frameMap && (frameMap.Length is < 1 or > 4096 || frameMap.Any(frame => (uint)frame >= (uint)layer.FrameCount)))
                throw new InvalidDataException("Artwork frame map is outside its atlas.");
            int rows = (layer.FrameCount + layer.Columns - 1) / layer.Columns;
            decodedPixels = checked(decodedPixels + (long)layer.FrameWidth * layer.Columns * layer.FrameHeight * rows * 2);
            if (decodedPixels > MaximumDecodedPixels) throw new InvalidDataException("Artwork decoded-pixel budget exceeded.");
            if (layer.X < 0 || layer.Y < 0 || layer.Width < 1 || layer.Height < 1
                || (long)layer.X + layer.Width > manifest.Width || (long)layer.Y + layer.Height > manifest.Height)
                throw new InvalidDataException("Artwork layer destination is outside the scene canvas.");
        }
    }

    private static string ResolveAssetPath(string sceneDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Artwork asset path must be relative.");
        string root = Path.GetFullPath(sceneDirectory) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(sceneDirectory, relativePath));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Artwork asset path escapes its scene directory.");
        var file = new FileInfo(path);
        if (file.Length is <= 0 or > MaximumFileBytes) throw new InvalidDataException("Artwork asset size is outside its limit.");
        return path;
    }

    private static BmpImage LoadBmp(string path, ushort bits, int width, int height)
    {
        var file = new FileInfo(path);
        if (file.Length is <= 54 or > MaximumFileBytes) throw new InvalidDataException("Artwork BMP file size is outside its limit.");
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 54 || !bytes.AsSpan(0, 2).SequenceEqual("BM"u8)
            || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(14)) != 40
            || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26)) != 1
            || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28)) != bits
            || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(30)) != 0)
            throw new InvalidDataException("Artwork BMP has the wrong pixel format.");
        int bmpWidth = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        int signedHeight = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
        if (bmpWidth != width || signedHeight == 0 || signedHeight == int.MinValue || Math.Abs(signedHeight) != height)
            throw new InvalidDataException("Artwork BMP dimensions do not match the manifest.");
        BmpImage image = BmpImage.Decode(bytes);
        return image;
    }
}

/// <summary>One predecoded color atlas and grayscale opacity atlas with fixed frame geometry.</summary>
public sealed record ArtworkRasterLayer(ArtworkLayerManifest Manifest, int AtlasWidth, int AtlasHeight, uint[] Color, byte[] Opacity);
