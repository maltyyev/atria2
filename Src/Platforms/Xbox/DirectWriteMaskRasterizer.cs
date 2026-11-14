using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Presentation.UI;

namespace Atria.Platforms.Xbox;

/// <summary>Shapes localized menu text with DirectWrite and writes glyph coverage without GDI.</summary>
public sealed unsafe partial class DirectWriteMaskRasterizer : ITextRasterizer
{
    private const int Failure = unchecked((int)0x80004005);
    private const int NoInterface = unchecked((int)0x80004002);
    private const int NotImplemented = unchecked((int)0x80004001);
    private const int Padding = TextMask.Padding;
    private const int MaximumLayoutWidth = 4096;
    private const int MaximumLayoutHeight = 1024;
    private const uint FontWeightNormal = 400, FontWeightBold = 700, FontStyleNormal = 0, FontStretchNormal = 5;
    private const uint RenderModeNatural = 4, MeasuringModeNatural = 0, TextureClearType = 1, ReadingDirectionRightToLeft = 1;
    private static readonly Guid factoryId = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    private static readonly Guid rendererId = new("ef8a8135-5cc6-45fe-8825-c5a0724eb819");
    private static readonly Guid snappingId = new("eaf3a2da-ecf4-4d24-b644-b34f6842024b");
    private static readonly Guid unknownId = new("00000000-0000-0000-c000-000000000046");
    private static readonly nint callbacks = CreateCallbacks();
    private nint factory;

    public DirectWriteMaskRasterizer()
    {
        Guid id = factoryId;
        nint created = 0;
        Check(DWriteCreateFactory(0, &id, &created), nameof(DWriteCreateFactory));
        factory = created;
    }

    public TextMask Render(string text, float size, string family = "Segoe UI", bool bold = false, int wrapWidth = MaximumLayoutWidth)
    {
        ObjectDisposedException.ThrowIf(factory == 0, this);
        if (!float.IsFinite(size) || size is < 1 or > 128 || wrapWidth is < 1 or > MaximumLayoutWidth)
            throw new ArgumentOutOfRangeException(nameof(size));

        nint format = 0, layout = 0;
        try
        {
            fixed (char* fontName = family, locale = "ru-RU", value = text)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, char*, nint, uint, uint, uint, float, char*, nint*, int>)Method(factory, FactorySlots.CreateTextFormat))
                    (factory, fontName, 0, bold ? FontWeightBold : FontWeightNormal, FontStyleNormal, FontStretchNormal, size, locale, &format), "CreateTextFormat");
                if (IsRightToLeft(text))
                    Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Method(format, FormatSlots.SetReadingDirection))(format, ReadingDirectionRightToLeft), "SetReadingDirection");
                Check(((delegate* unmanaged[Stdcall]<nint, char*, uint, nint, float, float, nint*, int>)Method(factory, FactorySlots.CreateTextLayout))
                    (factory, value, (uint)text.Length, format, wrapWidth, MaximumLayoutHeight, &layout), "CreateTextLayout");
            }

            TextMetrics metrics;
            Check(((delegate* unmanaged[Stdcall]<nint, TextMetrics*, int>)Method(layout, LayoutSlots.GetMetrics))(layout, &metrics), "GetTextMetrics");
            int advance = Math.Clamp((int)Math.Ceiling(metrics.WidthIncludingTrailingWhitespace), 1, MaximumLayoutWidth);
            int width = advance + Padding * 2, height = Math.Clamp((int)Math.Ceiling(metrics.Height) + Padding * 2, 1, MaximumLayoutHeight + Padding * 2);
            byte[] coverage = new byte[checked(width * height)];
            fixed (byte* coveragePixels = coverage)
            {
                CallbackState renderer = new()
                {
                    Vtable = callbacks,
                    Factory = factory,
                    Coverage = (nint)coveragePixels,
                    Width = width,
                    Height = height,
                    OriginX = Padding - metrics.Left,
                    OriginY = Padding
                };
                int drawResult = ((delegate* unmanaged[Stdcall]<nint, nint, CallbackState*, float, float, int>)Method(layout, LayoutSlots.Draw))
                    (layout, 0, &renderer, renderer.OriginX, renderer.OriginY);
                Check(drawResult, "DrawTextLayout");
                if (renderer.Error != 0)
                    throw new InvalidOperationException("DirectWrite glyph coverage failed inside the renderer callback.");
                return new(width, height, advance, coverage, renderer.MissingGlyphs, (int)metrics.LineCount, -Padding, -Padding);
            }
        }
        finally
        {
            Release(ref layout);
            Release(ref format);
        }
    }

    public void Dispose() => Release(ref factory);

    private static bool IsRightToLeft(string text)
    {
        const uint characterDirection = 2;
        const ushort leftToRight = 1, rightToLeft = 2;
        var types = new ushort[text.Length];
        fixed (char* value = text)
        fixed (ushort* classifications = types)
        {
            if (!GetStringTypeW(characterDirection, value, text.Length, classifications)) return false;
        }
        foreach (ushort direction in types)
        {
            if (direction is leftToRight or rightToLeft)
                return direction == rightToLeft;
        }

        return false;
    }

    private static nint CreateCallbacks()
    {
        nint* methods = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DirectWriteMaskRasterizer), 10 * sizeof(nint));
        methods[0] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, Guid*, nint*, int>)&QueryInterface;
        methods[1] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, uint>)&Retain;
        methods[2] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, uint>)&Retain;
        methods[3] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, int*, int>)&DisableSnapping;
        methods[4] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, Matrix*, int>)&GetTransform;
        methods[5] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, float*, int>)&GetPixelsPerDip;
        methods[6] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, float, float, uint, GlyphRun*, nint, nint, int>)&DrawGlyphRun;
        methods[7] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, float, float, nint, nint, int>)&UnsupportedDecoration;
        methods[8] = methods[7];
        methods[9] = (nint)(delegate* unmanaged[Stdcall]<CallbackState*, nint, float, float, nint, int, int, nint, int>)&UnsupportedInlineObject;
        return (nint)methods;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(CallbackState* self, Guid* id, nint* result)
    {
        *result = 0;
        if (*id != unknownId && *id != rendererId && *id != snappingId)
            return NoInterface;
        *result = (nint)self;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Retain(CallbackState* self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DisableSnapping(CallbackState* self, nint context, int* disabled)
    {
        *disabled = 1;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetTransform(CallbackState* self, nint context, Matrix* value)
    {
        *value = new() { M11 = 1, M22 = 1 };
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetPixelsPerDip(CallbackState* self, nint context, float* value)
    {
        *value = 1;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DrawGlyphRun(CallbackState* self, nint context, float x, float y, uint mode, GlyphRun* run, nint description, nint effect)
    {
        nint analysis = 0;
        try
        {
            if (run->Indices is null)
                return 0;
            for (uint i = 0; i < run->Count; i++)
            {
                if (run->Indices[i] == 0)
                    self->MissingGlyphs++;
            }
            Check(((delegate* unmanaged[Stdcall]<nint, GlyphRun*, float, Matrix*, uint, uint, float, float, nint*, int>)Method(self->Factory, FactorySlots.CreateGlyphRunAnalysis))
                (self->Factory, run, 1, null, RenderModeNatural, MeasuringModeNatural, x, y, &analysis), "CreateGlyphRunAnalysis");
            Rect bounds;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, Rect*, int>)Method(analysis, GlyphAnalysisSlots.GetAlphaTextureBounds))(analysis, TextureClearType, &bounds), "GetAlphaTextureBounds");
            int left = Math.Max(0, bounds.Left), top = Math.Max(0, bounds.Top);
            int right = Math.Min(self->Width, bounds.Right), bottom = Math.Min(self->Height, bounds.Bottom);
            if (right <= left || bottom <= top) return 0;
            int textureWidth = bounds.Right - bounds.Left, textureHeight = bounds.Bottom - bounds.Top;
            byte[] texture = new byte[checked(textureWidth * textureHeight * 3)];
            fixed (byte* pixels = texture)
                Check(((delegate* unmanaged[Stdcall]<nint, uint, Rect*, byte*, uint, int>)Method(analysis, GlyphAnalysisSlots.CreateAlphaTexture))
                    (analysis, TextureClearType, &bounds, pixels, (uint)texture.Length), "CreateAlphaTexture");
            byte* output = (byte*)self->Coverage;
            for (int row = top; row < bottom; row++)
            {
                int source = ((row - bounds.Top) * textureWidth + left - bounds.Left) * 3;
                int destination = row * self->Width + left;
                for (int column = left; column < right; column++, source += 3)
                {
                    byte alpha = Math.Max(texture[source], Math.Max(texture[source + 1], texture[source + 2]));
                    if (alpha > output[destination]) output[destination] = alpha;
                    destination++;
                }
            }
            return 0;
        }
        catch
        {
            self->Error = 1;
            return Failure;
        }
        finally
        {
            Release(ref analysis);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int UnsupportedDecoration(CallbackState* self, nint context, float x, float y, nint decoration, nint effect) => NotImplemented;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int UnsupportedInlineObject(CallbackState* self, nint context, float x, float y, nint inline, int sideways, int rtl, nint effect) => NotImplemented;

    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new InvalidOperationException($"DirectWrite {operation} failed (HRESULT 0x{unchecked((uint)result):X8}).");
    }

    private static nint Method(nint instance, int slot) => ((nint**)instance)[0][slot];
    private static void Release(ref nint instance)
    {
        if (instance == 0) return;
        ((delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, ComSlots.Release))(instance);
        instance = 0;
    }

    [LibraryImport("dwrite.dll")]
    private static partial int DWriteCreateFactory(uint type, Guid* id, nint* factory);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetStringTypeW(uint type, char* text, int length, ushort* output);

    private static class ComSlots { public const int Release = 2; }
    private static class FactorySlots { public const int CreateTextFormat = 15, CreateTextLayout = 18, CreateGlyphRunAnalysis = 23; }
    private static class FormatSlots { public const int SetReadingDirection = 6; }
    private static class LayoutSlots { public const int Draw = 58, GetMetrics = 60; }
    private static class GlyphAnalysisSlots { public const int GetAlphaTextureBounds = 3, CreateAlphaTexture = 4; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackState
    {
        public nint Vtable, Factory, Coverage;
        public int Width, Height;
        public float OriginX, OriginY;
        public int MissingGlyphs, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Matrix
    {
        public float M11, M12, M21, M22, Dx, Dy;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphRun
    {
        public nint FontFace;
        public float Size;
        public uint Count;
        public ushort* Indices;
        public nint Advances, Offsets;
        public int Sideways;
        public uint BidiLevel;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TextMetrics
    {
        public float Left, Top, Width, WidthIncludingTrailingWhitespace, Height, LayoutWidth, LayoutHeight;
        public uint BidiDepth, LineCount;
    }
}
