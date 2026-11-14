using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Presentation.Scenes;
using Windows.UI.Xaml.Media.Imaging;

namespace Atria.Platforms.Xbox;

/// <summary>Copies dirty native menu frames into the UWP image surface; XAML handles proportional fit.</summary>
public sealed class XboxMenuFramePresenter(WriteableBitmap bitmap) : IFramePresenter
{
    private int width, height;

    public void Resize(int width, int height) { }

    public void SetFrameSize(int width, int height)
    {
        if (width != MainMenuLayout.Width || height != MainMenuLayout.Height
            || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            throw new ArgumentOutOfRangeException(nameof(width), "The Xbox menu presenter accepts the native 2560x1440 menu frame.");
        this.width = width;
        this.height = height;
    }

    public void Present(ReadOnlySpan<uint> pixels)
    {
        if (pixels.Length != width * height)
            throw new ArgumentException("Frame dimensions do not match pixels.", nameof(pixels));

        using Stream stream = bitmap.PixelBuffer.AsStream();
        stream.Position = 0;
        stream.Write(MemoryMarshal.AsBytes(pixels));
        bitmap.Invalidate();
    }
}
