using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Sprites;

namespace Atria.Core.Presentation.Combat;

/// <summary>Composites live battle sprites over a scrolling painting at three output pixels per logical pixel.</summary>
public sealed class CombatArtwork
{
    private const int Width = 640, WorldHeight = 400, Height = 480, Scale = 3;
    public const int OutputWidth = 2560, OutputHeight = Height * Scale;
    // Trim one output pixel on each side of the 854-column field to reach exactly 16:9.
    internal const int WorldWidth = (OutputWidth + Scale - 1) / Scale;
    private const int Margin = (WorldWidth - Width) / 2;
    private const int UiLeft = (OutputWidth - Width * Scale) / 2;

    private readonly ArtworkRaster painting;
    private readonly WaterSurface? water;
    private uint? waterTick;
    internal PanelArtwork? Panels { get; private init; }
    private readonly ushort[] underlay = new ushort[WorldWidth * WorldHeight];
    internal readonly ushort[] World = new ushort[WorldWidth * WorldHeight];
    internal int ActorOffset { get; private set; }
    private readonly CombatSpriteScaler scaler = new();
    private readonly int[] columns = new int[OutputWidth];
    private readonly int[] rows = new int[OutputHeight];
    private readonly uint[] output = new uint[OutputWidth * OutputHeight];
    private readonly int span;
    private int left = -1;

    private CombatArtwork(ArtworkRaster painting, WaterSurface? water)
    {
        this.painting = painting;
        this.water = water;
        // Short paintings fill the frame uniformly. Keep the floor and crop only above it.
        span = Math.Min(painting.Width, OutputWidth * 3 / 2);
        for (int x = 0; x < columns.Length; x++) columns[x] = x * span / OutputWidth;
    }

    public static CombatArtwork? Load(string root, string member, int width, int height)
    {
        if (height != Height || width is < Width or > 1280) return null;
        string id = member.ToUpperInvariant() switch
        {
            "FIELD1" => "FIELD01",
            "MOUNT_~1" or "MOUNT__1" => "MOUNT_F5",
            _ => member.ToUpperInvariant()
        };
        if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) return null;
        string ui = Path.Combine(root, "..", "interface");
        string path = Path.Combine(ui, "Artwork", "Battles", id + ".bgra");
        var raster = ArtworkRaster.Load(path, 2160, 5760, width * 9 / 2);
        if (raster is null) return null;
        var water = WaterSurface.LoadOptional(ui, id, raster.Width, raster.Height, raster.Pixels, Console.WriteLine);
        return new(raster, water) { Panels = PanelArtwork.Open(root) };
    }

    /// <summary>Follow the existing simulation camera until either edge of the wider viewport reaches the arena boundary.</summary>
    internal void DrawBackdrop(int x, int y, int shake = 0, uint tick = 0)
    {
        Panels?.BeginFrame();
        int width = painting.Width * 2 / 9;
        int camera = width < WorldWidth ? (width - WorldWidth) / 2 : Math.Clamp(x - Margin, 0, width - WorldWidth);
        ActorOffset = x - camera;
        int view = camera + (shake < camera ? -shake : shake);
        int top = y * 9 / 2;
        int start = Math.Clamp(view * 9 / 2 + 1, 0, Math.Max(0, painting.Width - OutputWidth * 3 / 2))
            + top * painting.Width;
        bool moved = start != left;
        if (moved) ProjectCamera(start, top);
        if (water is not null && waterTick != tick)
        {
            water.Draw(painting.Pixels, tick);
            waterTick = tick;
            SampleBackdrop(moved ? null : water);
        }
        else if (moved) SampleBackdrop(null);
        underlay.CopyTo(World, 0);
    }

    private void ProjectCamera(int start, int top)
    {
        left = start;
        for (int y = 0; y < WorldHeight * Scale; y++)
            rows[y] = (WorldHeight * 9 / 2 - 1 - (WorldHeight * Scale - 1 - y) * span / OutputWidth) * painting.Width;
        for (int y = WorldHeight * Scale; y < OutputHeight; y++)
            rows[y] = (WorldHeight * 9 / 2 + (y - WorldHeight * Scale) * span / OutputWidth) * painting.Width;

        // If the camera reaches the bottom, fit the remaining floor across the last two panel heights.
        const int floorStart = OutputHeight - 2 * (Height - WorldHeight) * Scale;
        int firstRow = rows[floorStart] / painting.Width;
        int available = painting.Height - top - firstRow;
        if (rows[^1] / painting.Width >= painting.Height - top)
        {
            for (int y = floorStart; y < OutputHeight; y++)
                rows[y] = (firstRow + (y - floorStart) * available / (OutputHeight - floorStart)) * painting.Width;
        }
    }

    /// <summary>Between camera moves, refresh only rows intersecting the animated water.</summary>
    private void SampleBackdrop(WaterSurface? changed)
    {
        int first = (changed?.Top ?? 0) * painting.Width;
        uint count = (uint)((changed?.Height ?? painting.Height) * painting.Width);
        for (int y = WorldHeight * Scale; y < OutputHeight; y++)
        {
            int source = left + rows[y];
            if ((uint)(source - first) >= count) continue;
            int destination = y * OutputWidth;
            for (int x = 0; x < UiLeft; x++)
            {
                int right = OutputWidth - UiLeft + x;
                output[destination + x] = painting.Pixels[source + columns[x]];
                output[destination + right] = painting.Pixels[source + columns[right]];
            }
        }

        for (int row = 0; row < WorldHeight; row++)
        {
            int source = left + rows[row * Scale + 1];
            if ((uint)(source - first) >= count) continue;
            for (int col = 0; col < WorldWidth; col++)
            {
                uint color = painting.Pixels[source + columns[col * Scale]];
                underlay[row * WorldWidth + col] = (ushort)(((color >> 8) & 0xf800) | ((color >> 5) & 0x7e0) | ((color >> 3) & 31));
            }
        }
    }

    /// <summary>Keep the existing 640-wide HUD and modal drawing coordinates independent of the camera.</summary>
    internal void CopyCenter(Span<ushort> target)
    {
        for (int y = 0; y < WorldHeight; y++)
            World.AsSpan(y * WorldWidth + Margin, Width).CopyTo(target[(y * Width)..]);
    }

    public ReadOnlySpan<uint> Compose(ReadOnlySpan<ushort> completed, ReadOnlySpan<uint> ui = default)
    {
        for (int y = 0; y < WorldHeight * Scale; y++)
        {
            int source = left + rows[y];
            int destination = y * OutputWidth;
            for (int x = 0; x < OutputWidth; x++)
                output[destination + x] = painting.Pixels[source + columns[x]];
        }
        scaler.Draw(World, underlay, output);
        // Changes after CopyCenter belong to the HUD, selection dialog and global messages.
        for (int y = 0; y < WorldHeight; y++)
        for (int x = 0; x < Width; x++)
        {
            ushort pixel = completed[y * Width + x];
            if (pixel != World[y * WorldWidth + Margin + x])
                Fill((y * OutputWidth + x) * Scale + UiLeft, pixel);
        }

        DrawMenu(completed);
        Panels?.Composite(completed, output, OutputWidth);
        if (!ui.IsEmpty) OverlaySurface.CompositeCenteredUi(output, OutputWidth, OutputHeight, ui);
        return output;
    }

    /// <summary>Draw the complete original panel, including both ornamental edges, at the UI scale.</summary>
    private void DrawMenu(ReadOnlySpan<ushort> completed)
    {
        for (int y = WorldHeight; y < Height; y++)
        {
            int start = y * Scale * OutputWidth + UiLeft;
            for (int x = 0; x < Width; x++) Fill(start + x * Scale, completed[y * Width + x]);
        }
    }

    private void Fill(int at, ushort color)
    {
        uint value = SpriteRaster.ToBgra32(color);
        for (int i = 0; i < Scale; i++, at += OutputWidth)
            output[at] = output[at + 1] = output[at + 2] = value;
    }
}
