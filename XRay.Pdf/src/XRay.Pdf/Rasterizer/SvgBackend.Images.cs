using System.Buffers;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;

namespace XRay.Pdf.Rendering;

/// <summary>Images and raster fallbacks in the SVG backend: PNG (or the image's own JPEG) in <c>&lt;image&gt;</c> elements.</summary>
public sealed partial class SvgBackend
{
    /// <summary>The most pixels one embedded image or rasterized area may have; larger ones are written at a lower resolution.</summary>
    private const long MaxPixels = 16L * 1024 * 1024;

    private readonly Dictionary<(DisplayImage Image, PdfDefaultColorSpaces Defaults, ColorConversion Conversion), (int Id, int Width, int Height)> _images = [];
    private readonly Dictionary<(DisplayImageMask Mask, int Rgb), int> _stencils = [];
    private SoftwareRasterizer? _rasterizer;
    private int _imageFiles;

    private SoftwareRasterizer Rasterizer => _rasterizer ??= new SoftwareRasterizer();

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §8.9.4 to §8.9.6 and §11.6.5.2: the image's samples are decoded, mapped through Decode, converted to sRGB and their
    /// masks applied (by the software rasterizer, at the image's own resolution), then written once per image as a PNG — or, for an
    /// unmasked baseline JPEG in DeviceGray or DeviceRGB, as its own codestream — and placed on the unit square by the CTM.
    /// <c>image-rendering: pixelated</c> keeps enlarged samples sharp unless <c>Interpolate</c> is set (§8.9.5.3).
    /// </remarks>
    public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!WritesImages || _fillAlpha <= 0)
        {
            return;
        }

        var key = (image, defaultColorSpaces, conversion);
        if (!_images.TryGetValue(key, out (int Id, int Width, int Height) defined))
        {
            defined = DefineImage(image, defaultColorSpaces, conversion);
            _images.Add(key, defined);
        }

        UseImage(defined.Id, defined.Width, defined.Height, image.Interpolate);
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.9.6.2: the stencil painted in the fill colour (by the software rasterizer, at the mask's resolution), written once per mask and colour.</remarks>
    public void FillImageMask(DisplayImageMask mask, in DisplayColor color)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (!WritesImages || _fillAlpha <= 0 || !TryGetColor(color, out byte r, out byte g, out byte b))
        {
            return;
        }

        var key = (mask, (r << 16) | (g << 8) | b);
        if (!_stencils.TryGetValue(key, out int id))
        {
            (int width, int height) = Fit(mask.Width, mask.Height);
            using var bitmap = new Bitmap(width, height);
            IRenderingBackend raster = Rasterizer.BeginDirect(_document, bitmap, new Matrix(width, 0, 0, -height, 0, height));
            try
            {
                raster.FillImageMask(mask, color);
            }
            finally
            {
                Rasterizer.EndDirect();
            }

            id = NextId();
            _w.Write("<defs>");
            WriteImageElement(id, bitmap);
            _w.Write("</defs>\n");
            _stencils.Add(key, id);
        }

        UseImage(id, mask.Width, mask.Height, mask.Interpolate);
    }

    private bool WritesImages => _options.EmbedImages || _options.ImageSink is not null;

    /// <summary>
    /// Writes an image's definition, a unit square in image space (first row at the top), at the finest resolution among the image and
    /// its masks (§8.9.6.3, §11.6.5.2: each is sampled on its own grid); returns its id and pixel size.
    /// </summary>
    private (int Id, int Width, int Height) DefineImage(DisplayImage image, PdfDefaultColorSpaces defaults, ColorConversion conversion)
    {
        int id = NextId();
        if (TryGetJpeg(image, conversion, out ReadOnlyMemory<byte> jpeg))
        {
            _w.Write("<defs>");
            WriteImageElement(id, jpeg.Span, "jpeg", "jpg");
            _w.Write("</defs>\n");
            return (id, image.Geometry.Width, image.Geometry.Height);
        }

        int wide = Math.Max(image.Geometry.Width, Math.Max(image.Mask?.Width ?? 0, image.SoftMask?.Geometry.Width ?? 0));
        int high = Math.Max(image.Geometry.Height, Math.Max(image.Mask?.Height ?? 0, image.SoftMask?.Geometry.Height ?? 0));
        (int width, int height) = Fit(wide, high);
        using var bitmap = new Bitmap(width, height);
        IRenderingBackend raster = Rasterizer.BeginDirect(_document, bitmap, new Matrix(width, 0, 0, -height, 0, height));
        try
        {
            raster.DrawImage(image, defaults, conversion);
        }
        finally
        {
            Rasterizer.EndDirect();
        }

        _w.Write("<defs>");
        WriteImageElement(id, bitmap);
        _w.Write("</defs>\n");
        return (id, width, height);
    }

    /// <summary>Places image <paramref name="id"/> on the unit square under the CTM.</summary>
    private void UseImage(int id, int samplesWide, int samplesHigh, bool interpolate)
    {
        // Image space to the unit square: [1 0 0 -1 0 1] (§8.9.4), then the CTM.
        Matrix m = new Matrix(1, 0, 0, -1, 0, 1) * _toDevice;
        double across = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        double down = Math.Sqrt((m.C * m.C) + (m.D * m.D));
        bool wrapped = BeginWrap();
        _w.Write("<use href=\"#i");
        _w.Write(id);
        _w.Write("\" transform=\"");
        WriteMatrix(m);
        _w.Write('"');
        WriteOpacity(" opacity=\"", _fillAlpha);
        if (!interpolate && across >= samplesWide && down >= samplesHigh)
        {
            _w.Write(" style=\"image-rendering:pixelated\"");
        }

        if (!wrapped)
        {
            WriteEffects();
        }

        _w.Write("/>\n");
        EndWrap(wrapped);
    }

    /// <summary>Returns the image's JPEG codestream when a browser decodes it to the samples the rasterizer would paint.</summary>
    private static bool TryGetJpeg(DisplayImage image, in ColorConversion conversion, out ReadOnlyMemory<byte> data)
    {
        data = default;
        if (image.SoftMask is not null || image.Mask is not null || !image.ColorKey.IsEmpty || !image.Matte.IsEmpty
            || conversion.TransferFunction is not null
            || image.ColorSpace.Family is not (PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb))
        {
            return false;
        }

        ImageDecodeMap map = image.DecodeMap;
        int top = (1 << map.BitsPerComponent) - 1;
        for (int c = 0; c < map.Components; c++)
        {
            if (map.Map(c, 0) != 0 || map.Map(c, top) != 1)
            {
                return false;
            }
        }

        if (!image.TryGetPlatformData(PlatformImageFeatures.AppliesExifOrientation | PlatformImageFeatures.ConvertsEmbeddedProfiles, out PlatformImageRequest request, out data))
        {
            return false;
        }

        return request.Filter is { } filter && filter.Bytes.SequenceEqual("DCTDecode"u8) && !request.ArithmeticCoding && request.BitsPerComponent == 8 && request.Components is 1 or 3;
    }

    /// <summary>Scales a size down to at most <see cref="MaxPixels"/> pixels.</summary>
    private static (int Width, int Height) Fit(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        long pixels = (long)width * height;
        if (pixels <= MaxPixels)
        {
            return (width, height);
        }

        double k = Math.Sqrt((double)MaxPixels / pixels);
        return (Math.Max(1, (int)(width * k)), Math.Max(1, (int)(height * k)));
    }

    /// <summary>Writes a unit-square <c>&lt;image&gt;</c> of a bitmap, as PNG.</summary>
    private void WriteImageElement(int id, Bitmap bitmap)
    {
        using var png = new MemoryStream();
        PngEncoder.Write(bitmap, png);
        WriteImageElement(id, png.GetBuffer().AsSpan(0, (int)png.Length), "png", "png");
    }

    private void WriteImageElement(int id, ReadOnlySpan<byte> data, string mediaType, string extension)
    {
        _w.Write("<image id=\"i");
        _w.Write(id);
        _w.Write("\" width=\"1\" height=\"1\" preserveAspectRatio=\"none\" href=\"");
        WriteImageReference(data, mediaType, extension);
        _w.Write("\"/>");
    }

    /// <summary>Writes the <c>href</c> value of an image: a <c>data:</c> URI, or the file written to the image sink.</summary>
    private void WriteImageReference(ReadOnlySpan<byte> data, string mediaType, string extension)
    {
        if (!_options.EmbedImages && _options.ImageSink is { } sink)
        {
            int number = _imageFiles++;
            using (Stream stream = sink(number, extension))
            {
                stream.Write(data);
            }

            string href = _options.ImageHref?.Invoke(number, extension) ?? $"image-{number}.{extension}";
            _w.WriteEscaped(href);
            return;
        }

        _w.Write("data:image/");
        _w.Write(mediaType);
        _w.Write(";base64,");
        const int block = 3 * 4096;
        char[] chars = ArrayPool<char>.Shared.Rent(4 * 4096);
        try
        {
            for (int offset = 0; offset < data.Length; offset += block)
            {
                ReadOnlySpan<byte> slice = data.Slice(offset, Math.Min(block, data.Length - offset));
                Convert.TryToBase64Chars(slice, chars, out int written);
                _w.Write(chars.AsSpan(0, written));
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    /// <summary>
    /// Prepares the rasterization of an area in SVG units, cut to the clip and the page, at <see cref="SvgOptions.RasterDpi"/>:
    /// the bitmap and the transform from the current default user space to its pixels; null when nothing of it is visible.
    /// </summary>
    private Bitmap? BeginRaster(Bounds area, out Matrix device, out Bounds placed)
    {
        device = default;
        placed = default;
        Bounds visible = area.Intersect(_clipBounds).Intersect(new Bounds(0, 0, _width, _height));
        if (visible.IsEmpty || !double.IsFinite(visible.X0 + visible.X1 + visible.Y0 + visible.Y1))
        {
            return null;
        }

        double scale = _options.RasterDpi / 72;
        double pixels = (visible.X1 - visible.X0) * (visible.Y1 - visible.Y0) * scale * scale;
        if (pixels > MaxPixels)
        {
            scale *= Math.Sqrt(MaxPixels / pixels);
        }

        double x0 = Math.Floor(visible.X0 * scale);
        double y0 = Math.Floor(visible.Y0 * scale);
        double x1 = Math.Ceiling(visible.X1 * scale);
        double y1 = Math.Ceiling(visible.Y1 * scale);
        int width = (int)Math.Max(1, x1 - x0);
        int height = (int)Math.Max(1, y1 - y0);
        device = _device * new Matrix(scale, 0, 0, scale, -x0, -y0);
        placed = new Bounds(x0 / scale, y0 / scale, x1 / scale, y1 / scale);
        return new Bitmap(width, height);
    }

    /// <summary>Writes a rasterized area as an <c>&lt;image&gt;</c> with the current effects.</summary>
    private void EndRaster(Bitmap bitmap, in Bounds placed, BlendMode blend)
    {
        using var png = new MemoryStream();
        PngEncoder.Write(bitmap, png);
        BlendMode saved = _blend;
        _blend = blend;
        _w.Write("<image x=\"");
        _w.Write(placed.X0, _p);
        _w.Write("\" y=\"");
        _w.Write(placed.Y0, _p);
        _w.Write("\" width=\"");
        _w.Write(placed.X1 - placed.X0, _p);
        _w.Write("\" height=\"");
        _w.Write(placed.Y1 - placed.Y0, _p);
        _w.Write("\" preserveAspectRatio=\"none\"");
        WriteEffects();
        _blend = saved;
        _w.Write(" href=\"");
        WriteImageReference(png.GetBuffer().AsSpan(0, (int)png.Length), "png", "png");
        _w.Write("\"/>\n");
        Report();
    }
}
