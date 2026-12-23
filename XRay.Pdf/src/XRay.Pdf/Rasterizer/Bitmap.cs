using System.Buffers;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Pixels the software rasterizer draws into: premultiplied BGRA, 8 bits per channel, rows top to bottom, in a buffer the caller
/// provides or one rented from a pool and returned on <see cref="Dispose"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each pixel is four bytes in memory order blue, green, red, alpha; colour channels are premultiplied by alpha (each is at most the
/// alpha), the layout of <c>BGRA8888</c> premultiplied surfaces on Windows, Apple platforms, Skia and the HTML canvas after a swizzle.
/// A pixel covers the half-open square of device space from its integer coordinates (ISO 32000-2 §10.7.4).
/// </para>
/// <para>Not thread-safe: one writer at a time. A bitmap over caller memory never frees it; disposing only detaches it.</para>
/// <para>ISO 32000-2 §10.7.1.</para>
/// </remarks>
public sealed class Bitmap : IDisposable
{
    private byte[]? _rented;
    private Memory<byte> _pixels;

    /// <summary>Initializes a new instance of the <see cref="Bitmap"/> class over a pooled buffer, every pixel transparent black.</summary>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is not positive, or the bitmap would exceed the largest array.</exception>
    public Bitmap(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        long length = (long)width * height * 4;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Array.MaxLength, nameof(width));
        _rented = ArrayPool<byte>.Shared.Rent((int)length);
        _pixels = _rented.AsMemory(0, (int)length);
        _pixels.Span.Clear();
        Width = width;
        Height = height;
        Stride = width * 4;
    }

    /// <summary>Initializes a new instance of the <see cref="Bitmap"/> class over memory the caller owns; its contents are kept.</summary>
    /// <param name="pixels">At least <c>(height − 1) × stride + width × 4</c> bytes.</param>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="stride">The bytes from the start of one row to the start of the next, at least <c>width × 4</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is not positive, the stride is too small, or the memory too short.</exception>
    public Bitmap(Memory<byte> pixels, int width, int height, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfLessThan((long)stride, (long)width * 4, nameof(stride));
        ArgumentOutOfRangeException.ThrowIfLessThan((long)pixels.Length, ((long)(height - 1) * stride) + ((long)width * 4), nameof(pixels));
        _pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>Gets the bytes from the start of one row to the start of the next.</summary>
    public int Stride { get; private set; }

    /// <summary>Gets every row, <see cref="Stride"/> bytes apart, premultiplied BGRA.</summary>
    /// <exception cref="ObjectDisposedException">The bitmap was disposed.</exception>
    public Span<byte> Pixels
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pixels.IsEmpty, this);
            return _pixels.Span;
        }
    }

    /// <summary>Returns the <see cref="Width"/> × 4 bytes of one row.</summary>
    /// <param name="y">The row, 0 at the top.</param>
    /// <returns>The row's pixels.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is outside the bitmap.</exception>
    public Span<byte> GetRow(int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        return Pixels.Slice(y * Stride, Width * 4);
    }

    /// <summary>Writes the bitmap as a PNG image: 8-bit RGB when every pixel is opaque, otherwise 8-bit RGBA with alpha un-premultiplied.</summary>
    /// <param name="stream">The stream to write to.</param>
    /// <remarks>
    /// PNG (ISO/IEC 15948, W3C Portable Network Graphics Specification, third edition): IHDR, one zlib-compressed IDAT with an
    /// adaptive filter per row, IEND. A colour channel <c>c</c> of alpha <c>a</c> is written as <c>round(c × 255 / a)</c>, which
    /// premultiplying again with rounding returns exactly.
    /// </remarks>
    public void SavePng(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        PngEncoder.Write(this, stream);
    }

    /// <summary>Writes the bitmap as a PNG image to the file at <paramref name="path"/>, replacing it.</summary>
    /// <param name="path">The file path.</param>
    /// <remarks>ISO/IEC 15948 (PNG). As <see cref="SavePng(Stream)"/>.</remarks>
    public void SavePng(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.Create(path);
        SavePng(stream);
    }

    /// <summary>
    /// Writes the bitmap as a baseline JPEG image: 8-bit YCbCr with 4:2:0 chroma subsampling at quality
    /// <see cref="XRay.Pdf.Filters.DctEncoder.DefaultQuality"/> (75), transparent pixels composited over opaque white.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <remarks>
    /// ITU-T T.81 (ISO/IEC 10918-1) baseline sequential process; ISO 32000-2 §7.4.8 and §8.9.1. JPEG carries no alpha channel, so a pixel of
    /// premultiplied colour <c>c</c> and alpha <c>a</c> is composited over white as <c>c + 255 − a</c>.
    /// </remarks>
    public void SaveJpeg(Stream stream) => SaveJpeg(stream, XRay.Pdf.Filters.DctEncoder.DefaultQuality);

    /// <summary>
    /// Writes the bitmap as a baseline JPEG image at <paramref name="quality"/>: 8-bit YCbCr with 4:2:0 chroma subsampling,
    /// transparent pixels composited over opaque white.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="quality">The quality, 1 (smallest) to 100 (highest fidelity).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quality"/> is outside 1 to 100.</exception>
    /// <remarks>ITU-T T.81 (ISO/IEC 10918-1); ISO 32000-2 §7.4.8. As <see cref="SaveJpeg(Stream)"/>.</remarks>
    public void SaveJpeg(Stream stream, int quality)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        BitmapJpegEncoder.Write(this, stream, quality);
    }

    /// <summary>
    /// Writes the bitmap as a baseline JPEG image to the file at <paramref name="path"/>, replacing it, at quality
    /// <see cref="XRay.Pdf.Filters.DctEncoder.DefaultQuality"/> (75).
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <remarks>ITU-T T.81 (ISO/IEC 10918-1); ISO 32000-2 §7.4.8. As <see cref="SaveJpeg(Stream)"/>.</remarks>
    public void SaveJpeg(string path) => SaveJpeg(path, XRay.Pdf.Filters.DctEncoder.DefaultQuality);

    /// <summary>Writes the bitmap as a baseline JPEG image to the file at <paramref name="path"/>, replacing it, at <paramref name="quality"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="quality">The quality, 1 (smallest) to 100 (highest fidelity).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quality"/> is outside 1 to 100.</exception>
    /// <remarks>ITU-T T.81 (ISO/IEC 10918-1); ISO 32000-2 §7.4.8. As <see cref="SaveJpeg(Stream, int)"/>.</remarks>
    public void SaveJpeg(string path, int quality)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        using FileStream stream = File.Create(path);
        SaveJpeg(stream, quality);
    }

    /// <summary>Writes the bitmap as a single-page TIFF file: LZW-compressed 8-bit RGB at 72 DPI, composited over white.</summary>
    /// <param name="stream">The stream to write to; one that cannot seek gets the file through a memory buffer.</param>
    /// <remarks>TIFF 6.0 (Adobe, 1992). As <see cref="SaveTiff(Stream, TiffOptions?)"/> with the default options.</remarks>
    public void SaveTiff(Stream stream) => SaveTiff(stream, null);

    /// <summary>Writes the bitmap as a single-page TIFF file to the file at <paramref name="path"/>, replacing it, with the default options.</summary>
    /// <param name="path">The file path.</param>
    /// <remarks>TIFF 6.0. As <see cref="SaveTiff(Stream, TiffOptions?)"/>.</remarks>
    public void SaveTiff(string path) => SaveTiff(path, null);

    /// <summary>
    /// Writes the bitmap as a single-page TIFF file: LZW-compressed 8-bit RGB at 72 DPI by default, composited over white, or as
    /// <paramref name="options"/> asks (compression, gray or bitonal color, binarization, resolution, alpha).
    /// </summary>
    /// <param name="stream">The stream to write to; one that cannot seek gets the file through a memory buffer.</param>
    /// <param name="options">How the page is written, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">The options cannot be combined, or JPEG and a side longer than 65535 pixels.</exception>
    /// <remarks>TIFF 6.0 (Adobe, 1992); ITU-T T.6 for Group 4. As <see cref="TiffWriter"/>.</remarks>
    public void SaveTiff(Stream stream, TiffOptions? options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.CanSeek && stream.CanWrite)
        {
            using var writer = new TiffWriter(stream, options);
            writer.AddPage(this);
            writer.Complete();
            return;
        }

        using var buffer = new MemoryStream();
        using (var writer = new TiffWriter(buffer, options))
        {
            writer.AddPage(this);
            writer.Complete();
        }

        buffer.Position = 0;
        buffer.CopyTo(stream);
    }

    /// <summary>Writes the bitmap as a single-page TIFF file to the file at <paramref name="path"/>, replacing it.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">How the page is written, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">The options cannot be combined, or JPEG and a side longer than 65535 pixels.</exception>
    /// <remarks>TIFF 6.0. As <see cref="SaveTiff(Stream, TiffOptions?)"/>.</remarks>
    public void SaveTiff(string path, TiffOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (options is not null && TiffWriter.Invalid(options.Compression, options.Color, options.Alpha) is { } problem)
        {
            throw new ArgumentException(problem, nameof(options));
        }

        using FileStream stream = File.Create(path);
        SaveTiff(stream, options);
    }

    /// <summary>
    /// Writes the bitmap as a Windows BMP file: 24-bit bottom-up BGR when every pixel is opaque, otherwise 32-bit BGRA with straight
    /// alpha (<c>BITMAPV4HEADER</c>, bit fields, sRGB).
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <remarks>Microsoft Windows GDI <c>BITMAPFILEHEADER</c>, <c>BITMAPINFOHEADER</c> and <c>BITMAPV4HEADER</c>; 72 DPI.</remarks>
    public void SaveBmp(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        BmpEncoder.Write(this, stream);
    }

    /// <summary>Writes the bitmap as a Windows BMP file to the file at <paramref name="path"/>, replacing it.</summary>
    /// <param name="path">The file path.</param>
    /// <remarks>Microsoft Windows GDI bitmap formats. As <see cref="SaveBmp(Stream)"/>.</remarks>
    public void SaveBmp(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.Create(path);
        SaveBmp(stream);
    }

    /// <summary>
    /// Writes the bitmap as a single-frame GIF89a file for thumbnails: at most 256 colors from a median-cut quantizer, pixels less
    /// than half opaque transparent.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <exception cref="ArgumentException">A side is longer than 65535 pixels.</exception>
    /// <remarks>GIF89a (CompuServe, 1990) §17 to §27 and Appendix F; Heckbert's median cut (1982). Not animated; no dithering.</remarks>
    public void SaveGif(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        GifEncoder.Write(this, stream);
    }

    /// <summary>Writes the bitmap as a single-frame GIF89a file to the file at <paramref name="path"/>, replacing it.</summary>
    /// <param name="path">The file path.</param>
    /// <exception cref="ArgumentException">A side is longer than 65535 pixels.</exception>
    /// <remarks>GIF89a. As <see cref="SaveGif(Stream)"/>.</remarks>
    public void SaveGif(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.Create(path);
        SaveGif(stream);
    }

    /// <summary>Points this bitmap, over caller memory, at other memory: a renderer's reusable scratch surface (tiling-pattern cells).</summary>
    /// <param name="pixels">At least <c>(height − 1) × stride + width × 4</c> bytes; their contents are kept.</param>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="stride">The bytes from the start of one row to the start of the next, at least <c>width × 4</c>.</param>
    internal void Attach(Memory<byte> pixels, int width, int height, int stride)
    {
        System.Diagnostics.Debug.Assert(_rented is null, "Only a bitmap over caller memory is re-attached.");
        _pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
    }

    /// <summary>Returns a pooled buffer to its pool. A bitmap over caller memory leaves the memory alone.</summary>
    public void Dispose()
    {
        _pixels = Memory<byte>.Empty;
        if (_rented is { } rented)
        {
            _rented = null;
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
