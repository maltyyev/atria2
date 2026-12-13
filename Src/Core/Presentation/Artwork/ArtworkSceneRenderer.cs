namespace Atria.Core.Presentation.Artwork;

/// <summary>Draws one loaded artwork scene into a caller-owned surface without per-frame allocations.</summary>
public sealed class ArtworkSceneRenderer
{
    private readonly ArtworkSceneAssets assets;

    public ArtworkSceneRenderer(ArtworkSceneAssets loadedAssets) => assets = loadedAssets ?? throw new ArgumentNullException(nameof(loadedAssets));

    /// <summary>Samples timed layers at the logical scene tick and legacy layers at their game cursors.</summary>
    public void Draw(Span<uint> target, ReadOnlySpan<int> animationCursors, bool drawAnimatedLayers = true, uint sceneTick = 0)
    {
        if (target.Length != assets.Background.Length)
            throw new ArgumentException("Artwork target dimensions do not match its manifest.");
        assets.Background.CopyTo(target);
        DrawLayers(target, animationCursors, drawAnimatedLayers, sceneTick);
    }

    internal void DrawLayers(Span<uint> target, ReadOnlySpan<int> animationCursors, bool drawAnimatedLayers, uint sceneTick)
    {
        ArtworkSceneManifest manifest = assets.Manifest;
        if (drawAnimatedLayers) assets.Water?.Draw(target, sceneTick);
        for (int i = 0; i < assets.Layers.Length; i++)
        {
            ArtworkLayerManifest layer = assets.Layers[i].Manifest;
            if (!drawAnimatedLayers && layer.AnimationSlot >= 0) continue;
            if (layer.AnimationSlot >= animationCursors.Length)
                throw new ArgumentException("Artwork layer references an unavailable animation cursor.");
            int frame = layer.AnimationSlot < 0 ? 0 : animationCursors[layer.AnimationSlot];
            if (layer.FrameTicks > 0)
            {
                int length = layer.FrameMap?.Length ?? layer.FrameCount;
                frame = (int)(sceneTick / (uint)layer.FrameTicks % (uint)length);
            }
            DrawLayer(assets.Layers[i], target, manifest.Width, manifest.Height, frame);
        }
    }

    private static void DrawLayer(ArtworkRasterLayer layer, Span<uint> target, int canvasWidth, int canvasHeight, int cursor)
    {
        ArtworkLayerManifest item = layer.Manifest;
        int sourceFrame;
        if (item.FrameMap is { } map)
        {
            if ((uint)cursor >= (uint)map.Length) throw new InvalidDataException("Artwork cursor is outside its frame map.");
            sourceFrame = map[cursor];
        }
        else
        {
            sourceFrame = cursor;
        }
        if ((uint)sourceFrame >= (uint)item.FrameCount || canvasWidth <= 0 || canvasHeight <= 0 || (long)canvasWidth * canvasHeight > target.Length)
            throw new InvalidDataException("Artwork layer frame or target is outside its bounds.");

        int frameX = sourceFrame % item.Columns * item.FrameWidth;
        int frameY = sourceFrame / item.Columns * item.FrameHeight;
        if (item.Width == item.FrameWidth && item.Height == item.FrameHeight)
        {
            DrawUnscaled(layer, target, canvasWidth, frameX, frameY);
            return;
        }

        for (int y = 0; y < item.Height; y++)
        {
            double sourceY = Math.Clamp((y + 0.5) * item.FrameHeight / item.Height - 0.5, 0, item.FrameHeight - 1);
            int y0 = (int)Math.Floor(sourceY);
            int y1 = Math.Min(y0 + 1, item.FrameHeight - 1);
            double fy = sourceY - y0;
            int targetY = item.Y + y;
            for (int x = 0; x < item.Width; x++)
            {
                double sourceX = Math.Clamp((x + 0.5) * item.FrameWidth / item.Width - 0.5, 0, item.FrameWidth - 1);
                int x0 = (int)Math.Floor(sourceX);
                int x1 = Math.Min(x0 + 1, item.FrameWidth - 1);
                double fx = sourceX - x0;
                double a = 0, red = 0, green = 0, blue = 0;
                Accumulate(layer, (frameY + y0) * layer.AtlasWidth + frameX + x0, (1 - fx) * (1 - fy), ref a, ref red, ref green, ref blue);
                Accumulate(layer, (frameY + y0) * layer.AtlasWidth + frameX + x1, fx * (1 - fy), ref a, ref red, ref green, ref blue);
                Accumulate(layer, (frameY + y1) * layer.AtlasWidth + frameX + x0, (1 - fx) * fy, ref a, ref red, ref green, ref blue);
                Accumulate(layer, (frameY + y1) * layer.AtlasWidth + frameX + x1, fx * fy, ref a, ref red, ref green, ref blue);
                if (a <= 0) continue;
                byte alpha = (byte)Math.Clamp((int)Math.Round(a), 0, 255);
                uint color = 0xff000000u | (uint)(Math.Clamp((int)Math.Round(red / a), 0, 255) << 16
                    | Math.Clamp((int)Math.Round(green / a), 0, 255) << 8
                    | Math.Clamp((int)Math.Round(blue / a), 0, 255));
                if (alpha != 0) OverlaySurface.Blend(target, targetY * canvasWidth + item.X + x, color, alpha);
            }
        }
    }

    /// <summary>Pre-sized atlases need only a single sample per pixel.</summary>
    private static void DrawUnscaled(ArtworkRasterLayer layer, Span<uint> target, int stride, int frameX, int frameY)
    {
        var item = layer.Manifest;
        for (int y = 0; y < item.Height; y++)
        {
            int source = (frameY + y) * layer.AtlasWidth + frameX;
            int destination = (item.Y + y) * stride + item.X;
            for (int x = 0; x < item.Width; x++)
            {
                byte opacity = layer.Opacity[source + x];
                if (opacity != 0)
                    OverlaySurface.Blend(target, destination + x, layer.Color[source + x], opacity);
            }
        }
    }

    private static void Accumulate(ArtworkRasterLayer layer, int index, double weight, ref double alpha, ref double red, ref double green, ref double blue)
    {
        int opacity = layer.Opacity[index];
        if (opacity == 0 || weight == 0) return;
        double covered = opacity * weight;
        uint color = layer.Color[index];
        alpha += covered;
        red += (color >> 16 & 255) * covered;
        green += (color >> 8 & 255) * covered;
        blue += (color & 255) * covered;
    }
}
