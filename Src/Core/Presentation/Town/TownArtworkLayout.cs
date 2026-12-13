using System.Text.Json;
using System.Text.Json.Serialization;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Scenes;

namespace Atria.Core.Presentation.Town;

/// <summary>Defines selection regions and label anchors over one redrawn town plate.</summary>
public sealed record TownArtworkLayoutManifest
{
    public required int Version { get; init; }
    public required string ResourceId { get; init; }
    public required TownArtworkObject[] Objects { get; init; }
}

/// <summary>Maps one stable SOD object index to its HD hit rectangle and label anchor.</summary>
public sealed record TownArtworkObject
{
    public required int Index { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int LabelX { get; init; }
    public required int LabelY { get; init; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(TownArtworkLayoutManifest))]
internal partial class TownArtworkLayoutJsonContext : JsonSerializerContext { }

/// <summary>Loads bounded town-only interaction data kept separate from generic artwork rendering.</summary>
public sealed class TownArtworkLayout
{
    private TownArtworkLayout(TownArtworkLayoutManifest manifest) => Manifest = manifest;
    public TownArtworkLayoutManifest Manifest { get; }

    /// <summary>Loads town geometry next to a generic scene manifest; absent or invalid data uses legacy hit-testing.</summary>
    public static TownArtworkLayout? LoadOptional(string interfaceRoot, string resourceId, int width, int height, Action<string>? diagnostic = null)
    {
        string stableId = ArtworkSceneAssets.NormalizeResourceId(resourceId);
        string directory = Path.Combine(Path.GetFullPath(interfaceRoot), "Artwork", stableId);
        string path = Path.Combine(directory, "town-layout.json");
        if (!File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > 64 * 1024) throw new InvalidDataException("Town layout file size is outside its limit.");
            var manifest = JsonSerializer.Deserialize(File.ReadAllBytes(path), TownArtworkLayoutJsonContext.Default.TownArtworkLayoutManifest)
                ?? throw new InvalidDataException("Town layout is empty.");
            if (manifest.Version != 1 || !string.Equals(ArtworkSceneAssets.NormalizeResourceId(manifest.ResourceId), stableId, StringComparison.Ordinal)
                || manifest.Objects is null || manifest.Objects.Length is < 1 or > 64)
                throw new InvalidDataException("Town layout version, identity, or object count is invalid.");
            var indices = new HashSet<int>();
            foreach (TownArtworkObject item in manifest.Objects)
            {
                if (item is null || item.Index < 0 || !indices.Add(item.Index) || item.X < 0 || item.Y < 0 || item.Width < 1 || item.Height < 1
                    || (long)item.X + item.Width > width || (long)item.Y + item.Height > height
                    || (uint)item.LabelX >= (uint)width || (uint)item.LabelY >= (uint)height)
                    throw new InvalidDataException("Town artwork hit geometry is outside the scene.");
            }
            return new(manifest);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            diagnostic?.Invoke($"Town artwork layout '{stableId}' was rejected; using legacy hit-testing: {error.Message}");
            return null;
        }
    }

    /// <summary>Returns the stable object index under an artwork-space point, or -1 on empty space.</summary>
    public int HitTest(int x, int y)
    {
        foreach (TownArtworkObject item in Manifest.Objects)
            if (x >= item.X && y >= item.Y && x < item.X + item.Width && y < item.Y + item.Height) return item.Index;
        return -1;
    }

    /// <summary>Returns the configured visual layout for one stable object index.</summary>
    public TownArtworkObject? Find(int index) => Manifest.Objects.FirstOrDefault(item => item.Index == index);

    /// <summary>Checks art cursors against the selected town's existing simulation animation slots.</summary>
    public static bool IsAnimationCompatible(ArtworkSceneManifest manifest, int townId, out string error)
    {
        var effects = TownEffectCatalog.Records.ToArray().Where(effect => effect.Town == townId).ToArray();
        var slots = new HashSet<int>();
        foreach (ArtworkLayerManifest layer in manifest.Layers)
        {
            if (layer.AnimationSlot < 0) continue;
            if (layer.AnimationSlot >= 5 || !effects.Any(effect => effect.Slot == layer.AnimationSlot))
            {
                error = $"Layer '{layer.Name}' references unavailable town animation slot {layer.AnimationSlot}.";
                return false;
            }
            TownEffect effect = effects.First(item => item.Slot == layer.AnimationSlot);
            if (layer.FrameTicks == 0 && (layer.FrameMap is { } map ? map.Length != effect.FrameCount : layer.FrameCount < effect.FrameCount))
            {
                error = $"Layer '{layer.Name}' does not cover all {effect.FrameCount} native cursor positions.";
                return false;
            }
            slots.Add(layer.AnimationSlot);
        }

        foreach (int slot in effects.Select(effect => effect.Slot).Distinct())
        {
            if (!slots.Contains(slot))
            {
                error = $"Town effect slot {slot} has no artwork layer.";
                return false;
            }
        }
        error = "";
        return true;
    }
}
