namespace Atria.Core.Presentation.Artwork;

/// <summary>Retains composited rows until a scene layer, label or UI pixel changes them.</summary>
public sealed class ArtworkFrameBuffer
{
    private readonly ArtworkSceneAssets assets;
    private readonly ArtworkSceneRenderer renderer;
    private readonly bool[] dirty;
    private readonly bool[] changedUi = new bool[OverlaySurface.Height];
    private readonly uint[] previousUi = new uint[OverlaySurface.Width * OverlaySurface.Height];
    private readonly int[] boundaries = new int[OverlaySurface.Height + 1];
    private readonly uint[] pixels;
    private (int Id, int Side, int Offset)? previousPortrait;
    private bool waterVisible;
    public int Width => assets.Manifest.Width;
    public int Height => assets.Manifest.Height;

    public ArtworkFrameBuffer(ArtworkSceneAssets assets)
    {
        this.assets = assets;
        renderer = new(assets);
        pixels = assets.Background.ToArray();
        var manifest = assets.Manifest;
        dirty = new bool[manifest.Height];
        double scale = Math.Min((double)manifest.Width / OverlaySurface.Width, (double)manifest.Height / OverlaySurface.Height);
        int height = (int)(OverlaySurface.Height * scale);
        int top = (manifest.Height - height) / 2;
        for (int row = 0; row < boundaries.Length; row++)
            boundaries[row] = top + (row * height + OverlaySurface.Height - 1) / OverlaySurface.Height;
    }

    /// <summary>Marks the previous and upcoming label bounds for restoration from the clean plate.</summary>
    public void Invalidate(int top, int height)
    {
        int first = Math.Clamp(top, 0, dirty.Length);
        int end = Math.Clamp(top + height, first, dirty.Length);
        dirty.AsSpan(first, end - first).Fill(true);
    }

    /// <summary>Restores changed rows before drawing this frame's effects and selection label.</summary>
    public Span<uint> Begin(ReadOnlySpan<uint> ui, ReadOnlySpan<int> cursors, bool drawEffects, uint tick,
        DialogueArtwork? portraits = null)
    {
        var nextPortrait = portraits?.Pose;
        if (previousPortrait != nextPortrait)
        {
            Invalidate(Height / 2, Height);
            previousPortrait = nextPortrait;
        }
        foreach (var layer in assets.Layers)
            Invalidate(layer.Manifest.Y, layer.Manifest.Height);
        if (assets.Water is { } water)
        {
            // Water samples the clean plate directly. Restore whole rows only for overlaid UI or when it stops.
            if (drawEffects ? nextPortrait is not null || ui.ContainsAnyExcept(0u) : waterVisible)
                Invalidate(water.Top, water.Height);
            waterVisible = drawEffects;
        }

        for (int row = 0; row < changedUi.Length; row++)
        {
            int offset = row * OverlaySurface.Width;
            var previous = previousUi.AsSpan(offset, OverlaySurface.Width);
            var current = ui.Slice(offset, OverlaySurface.Width);
            var rows = dirty.AsSpan(boundaries[row], boundaries[row + 1] - boundaries[row]);
            changedUi[row] = rows.Contains(true) || !current.SequenceEqual(previous);
            if (!changedUi[row]) continue;
            rows.Fill(true);
            current.CopyTo(previous);
        }

        int width = assets.Manifest.Width;
        for (int row = 0; row < dirty.Length; row++)
        {
            if (!dirty[row]) continue;
            assets.Background.AsSpan(row * width, width).CopyTo(pixels.AsSpan(row * width));
            dirty[row] = false;
        }
        renderer.DrawLayers(pixels, cursors, drawEffects, tick);
        portraits?.Draw(pixels, Width, Height, changedUi);
        return pixels;
    }

    /// <summary>Applies the UI once, including translucent pixels over moving scenery.</summary>
    public ReadOnlySpan<uint> Finish()
    {
        OverlaySurface.CompositeCenteredUi(pixels, assets.Manifest.Width, assets.Manifest.Height, previousUi, changedUi);
        return pixels;
    }
}
