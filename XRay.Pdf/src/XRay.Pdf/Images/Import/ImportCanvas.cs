using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// An RGBA canvas (four bytes per pixel, not premultiplied) on which the frames of an animated GIF or WebP file are composited, and
/// from which each composited frame becomes an <see cref="ImportedImage"/>.
/// </summary>
/// <remarks>
/// The canvas starts transparent, as browsers and libwebp's animation decoder show it: GIF89a §23 and RFC 9649 §2.7.1.1 let the
/// background color be ignored. The buffer is pooled; dispose the canvas to return it.
/// <para>ISO 32000-2 §8.9.5 and §11.6.5.2 (the image XObject and soft mask each frame becomes).</para>
/// </remarks>
internal sealed class ImportCanvas : IDisposable
{
    private byte[] _pixels;

    /// <summary>Initializes a new instance of the <see cref="ImportCanvas"/> class, transparent.</summary>
    public ImportCanvas(int width, int height)
    {
        Width = width;
        Height = height;
        _pixels = ArrayPool<byte>.Shared.Rent(Math.Max(width * height * 4, 1));
        Pixels.Clear();
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the pixels, row by row, R G B A.</summary>
    public Span<byte> Pixels => _pixels.AsSpan(0, Width * Height * 4);

    /// <summary>Returns the pooled buffer.</summary>
    public void Dispose()
    {
        if (_pixels.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_pixels);
            _pixels = [];
        }
    }

    /// <summary>Makes a rectangle, clipped to the canvas, transparent black.</summary>
    public void Clear(int left, int top, int width, int height)
    {
        (int x0, int x1) = Clip(left, width, Width);
        (int y0, int y1) = Clip(top, height, Height);
        for (int y = y0; y < y1; y++)
        {
            Pixels.Slice(((y * Width) + x0) * 4, (x1 - x0) * 4).Clear();
        }
    }

    /// <summary>
    /// Draws a frame of RGBA pixels at (<paramref name="left"/>, <paramref name="top"/>), clipped to the canvas: alpha-blended over
    /// what is there (RFC 9649 §2.7.1.1, non-premultiplied, in libwebp's integer arithmetic) or replacing it.
    /// </summary>
    public void Draw(ReadOnlySpan<byte> frame, int width, int height, int left, int top, bool blend)
    {
        (int x0, int x1) = Clip(left, width, Width);
        (int y0, int y1) = Clip(top, height, Height);
        Span<byte> canvas = Pixels;
        for (int y = y0; y < y1; y++)
        {
            ReadOnlySpan<byte> source = frame.Slice((((y - top) * width) + (x0 - left)) * 4, (x1 - x0) * 4);
            Span<byte> target = canvas.Slice(((y * Width) + x0) * 4, (x1 - x0) * 4);
            if (!blend)
            {
                source.CopyTo(target);
                continue;
            }

            for (int i = 0; i < source.Length; i += 4)
            {
                int sourceAlpha = source[i + 3];
                if (sourceAlpha == 0)
                {
                    continue;
                }

                if (sourceAlpha == 255)
                {
                    source.Slice(i, 4).CopyTo(target[i..]);
                    continue;
                }

                int targetAlpha = target[i + 3];
                int targetFactor = (targetAlpha * (256 - sourceAlpha)) >> 8;
                int alpha = sourceAlpha + targetFactor;
                uint scale = (1u << 24) / (uint)alpha;
                for (int c = 0; c < 3; c++)
                {
                    uint unscaled = (uint)((source[i + c] * sourceAlpha) + (target[i + c] * targetFactor));
                    target[i + c] = (byte)((unscaled * scale) >> 24);
                }

                target[i + 3] = (byte)alpha;
            }
        }
    }

    /// <summary>
    /// Returns whether one more composited frame, after the <paramref name="frames"/> already made, would take the animation's
    /// decoded samples (four bytes a pixel: RGB and alpha) past <paramref name="maxBytes"/> (<see cref="PdfOptions.MaxDecodedLength"/>),
    /// and if so the repair that ends the animation there. The first frame is always made; its size is bounded by
    /// <see cref="PdfOptions.MaxImagePixels"/>.
    /// </summary>
    public static bool ExceedsBudget(int frames, int width, int height, long maxBytes, [NotNullWhen(true)] out string? repair)
    {
        long frameBytes = (long)width * height * 4;
        if (frames == 0 || (frames + 1) * frameBytes <= maxBytes)
        {
            repair = null;
            return false;
        }

        repair = string.Create(
            CultureInfo.InvariantCulture,
            $"The animation stops after frame {frames}: its {width} x {height} frames would decode to more than the {maxBytes} bytes allowed (PdfOptions.MaxDecodedLength).");
        return true;
    }

    /// <summary>Copies the canvas into <paramref name="other"/>, a canvas of the same size.</summary>
    public void CopyTo(ImportCanvas other) => Pixels.CopyTo(other.Pixels);

    /// <summary>Returns the canvas as an 8-bit RGB image with its alpha as a separate plane, dropped when every pixel is opaque.</summary>
    public ImportedImage ToImage() => FromRgba(Pixels, Width, Height);

    /// <summary>Returns RGBA pixels as an 8-bit RGB image with its alpha as a separate plane, dropped when every pixel is opaque.</summary>
    public static ImportedImage FromRgba(ReadOnlySpan<byte> rgba, int width, int height)
    {
        var image = new ImportedImage(width, height, 8, ImportedColor.Rgb);
        try
        {
            Span<byte> color = image.RentColor();
            Span<byte> alpha = image.RentAlpha();
            int count = width * height;
            for (int i = 0; i < count; i++)
            {
                color[3 * i] = rgba[4 * i];
                color[(3 * i) + 1] = rgba[(4 * i) + 1];
                color[(3 * i) + 2] = rgba[(4 * i) + 2];
                alpha[i] = rgba[(4 * i) + 3];
            }

            image.DropOpaqueAlpha();
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static (int Start, int End) Clip(int start, int length, int limit)
    {
        long end = Math.Min((long)start + length, limit);
        int clipped = Math.Clamp(start, 0, limit);
        return (clipped, (int)Math.Max(end, clipped));
    }
}
