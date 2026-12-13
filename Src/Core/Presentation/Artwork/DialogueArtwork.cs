using Atria.Core.Game.Dialogue;
using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Draws a complete, mirrored as needed, portrait between the scene and the dialogue panel.</summary>
public sealed class DialogueArtwork(string directory)
{
    private const int CanvasWidth = 2560, CanvasHeight = 1440;
    private Portrait? current, previous;
    private int side, offset;
    private uint[]? scene;
    private bool composed;
    public bool Visible { get; private set; }
    internal (int Id, int Side, int Offset)? Pose => Visible && current is not null ? (current.Id, side, offset) : null;

    public void Clear() => Visible = false;

    public bool Prepare(DialogueRequest request, int openingOffset, ReadOnlySpan<ushort> background, bool paintedScene)
    {
        if (request.Placement is not (0 or 1) || request.Face < 0) return false;
        int id = Math.Max(1, request.Face);
        if (current?.Id != id)
        {
            var next = previous?.Id == id ? previous : new Portrait(id, ArtworkRaster.Load(Path.Combine(directory, $"{id}.bgra"), 960, 2048));
            previous = current;
            current = next;
        }
        if (current.Image is null) return false;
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
        if (!Visible || current?.Image is not { } portrait) return;
        int portraitHeight = current.Height;
        const int logicalHeight = 210;
        int h = Math.Min(height * logicalHeight / OverlaySurface.Height, width / 3 * portraitHeight / portrait.Width);
        int w = portrait.Width * h / portraitHeight;
        int y0 = height - h + offset * height / OverlaySurface.Height;
        for (int y = Math.Max(0, -y0); y < h && y0 + y < height; y++)
        {
            if (!changedRows.IsEmpty && !changedRows[(y0 + y) * OverlaySurface.Height / height]) continue;
            int destination = (y0 + y) * width + (side == 0 ? 0 : width - w);
            OverlaySurface.BlendRow(target.Slice(destination, w), current.Row(y, w, h, side));
        }
    }

    /// <summary>Scale only newly revealed rows. Keep the last two speakers ready for alternating lines.</summary>
    private sealed class Portrait(int id, ArtworkRaster? image)
    {
        internal int Id => id;
        internal ArtworkRaster? Image => image;
        internal int Height { get; } = image is null ? 0 : FindBottom(image);
        private uint[] scaled = [];
        private int[] columns = [];
        private int scaledHeight, placement, ready;

        internal ReadOnlySpan<uint> Row(int row, int width, int height, int side)
        {
            var source = image!;
            if (scaledHeight != height || columns.Length != width || placement != side)
            {
                if (scaled.Length != width * height) scaled = GC.AllocateUninitializedArray<uint>(width * height);
                if (columns.Length != width) columns = new int[width];
                for (int x = 0; x < width; x++)
                    columns[side == 0 ? width - x - 1 : x] = x * source.Width / width;
                placement = side;
                scaledHeight = height;
                ready = 0;
            }
            while (ready <= row)
            {
                int start = ready * Height / height * source.Width;
                int output = ready * width;
                for (int x = 0; x < width; x++) scaled[output + x] = source.Pixels[start + columns[x]];
                ready++;
            }
            return scaled.AsSpan(row * width, width);
        }
    }
}
