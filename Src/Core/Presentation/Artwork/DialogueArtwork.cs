using Atria.Core.Game.Dialogue;
using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Draws a complete, mirrored as needed, portrait between the scene and the dialogue panel.</summary>
public sealed class DialogueArtwork(string directory)
{
    private const int CanvasWidth = 2560, CanvasHeight = 1440;
    private int loadedId = -1;
    private ArtworkRaster? portrait;
    private int side, offset, portraitHeight;
    private uint[]? scene;
    private bool composed;
    public bool Visible { get; private set; }
    internal (int Id, int Side, int Offset)? Pose => Visible ? (loadedId, side, offset) : null;

    public void Clear() => Visible = false;

    public bool Prepare(DialogueRequest request, int openingOffset, ReadOnlySpan<ushort> background, bool paintedScene)
    {
        if (request.Placement is not (0 or 1) || request.Face < 0) return false;
        int id = Math.Max(1, request.Face);
        if (id != loadedId)
        {
            loadedId = id;
            portrait = ArtworkRaster.Load(Path.Combine(directory, $"{id}.bgra"), 960, 2048);
            portraitHeight = portrait is null ? 0 : FindBottom(portrait);
        }
        if (portrait is null) return false;
        side = request.Placement;
        offset = openingOffset;
        Visible = true;
        if (!paintedScene)
        {
            scene ??= new uint[CanvasWidth * CanvasHeight];
            Array.Clear(scene);
            composed = false;
            const int scale = CanvasHeight / OverlaySurface.Height;
            int left = (CanvasWidth - scale * OverlaySurface.Width) / 2;
            for (int y = 0; y < OverlaySurface.Height; y++)
            {
                var row = scene.AsSpan(y * scale * CanvasWidth + left, scale * OverlaySurface.Width);
                for (int x = 0; x < OverlaySurface.Width; x++)
                    row.Slice(x * scale, scale).Fill(SpriteRaster.ToBgra32(background[y * OverlaySurface.Width + x]));
                for (int i = 1; i < scale; i++)
                    row.CopyTo(scene.AsSpan((y * scale + i) * CanvasWidth + left));
            }
        }
        return true;
    }

    /// <summary>Anchor the bust on the screen edge, ignoring transparent padding and isolated alpha specks.</summary>
    private static int FindBottom(ArtworkRaster image)
    {
        for (int y = image.Height - 1; y >= 0; y--)
        {
            int opaque = 0;
            foreach (uint pixel in image.Pixels.AsSpan(y * image.Width, image.Width))
                if ((pixel >> 24) >= 192 && ++opaque > image.Width / 12) return y + 1;
        }
        return image.Height;
    }

    public ReadOnlySpan<uint> Composite(ReadOnlySpan<uint> ui, out int width, out int height)
    {
        width = CanvasWidth;
        height = CanvasHeight;
        if (composed) return scene;
        Draw(scene, width, height);
        OverlaySurface.CompositeCenteredUi(scene, width, height, ui);
        composed = true;
        return scene;
    }

    internal void Draw(Span<uint> target, int width, int height, ReadOnlySpan<bool> changedRows = default)
    {
        if (!Visible || portrait is null) return;
        const int logicalHeight = 210;
        int h = Math.Min(height * logicalHeight / OverlaySurface.Height, width / 3 * portraitHeight / portrait.Width);
        int w = portrait.Width * h / portraitHeight;
        int y0 = height - h + offset * height / OverlaySurface.Height;
        for (int y = Math.Max(0, -y0); y < h && y0 + y < height; y++)
        {
            if (!changedRows.IsEmpty && !changedRows[(y0 + y) * OverlaySurface.Height / height]) continue;
            int source = y * portraitHeight / h * portrait.Width;
            int destination = (y0 + y) * width;
            for (int x = 0; x < w; x++)
            {
                uint color = portrait.Pixels[source + x * portrait.Width / w];
                int at = side == 0 ? w - x - 1 : width - w + x;
                OverlaySurface.Blend(target, destination + at, color, (byte)(color >> 24));
            }
        }
    }
}
