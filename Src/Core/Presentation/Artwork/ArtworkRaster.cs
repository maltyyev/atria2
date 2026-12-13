using System.Runtime.InteropServices;

namespace Atria.Core.Presentation.Artwork;

/// <summary>Loads the top-down BGRA planes produced by the artwork packer.</summary>
public sealed record ArtworkRaster(int Width, int Height, uint[] Pixels)
{
    public static ArtworkRaster? Load(string path, int height, int maximumWidth, int? expectedWidth = null)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            int columnBytes = height * sizeof(uint);
            long width = stream.Length / columnBytes;
            if (width < 1 || width > maximumWidth || stream.Length % columnBytes != 0
                || expectedWidth.HasValue && width != expectedWidth)
                throw new InvalidDataException("Incorrect raster dimensions.");
            var data = GC.AllocateUninitializedArray<uint>((int)width * height);
            stream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
            return new((int)width, height, data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"Skipping artwork {path}: {error.Message}");
            return null;
        }
    }
}
