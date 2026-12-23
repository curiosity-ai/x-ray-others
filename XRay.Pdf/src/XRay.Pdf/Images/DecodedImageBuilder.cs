using System.Buffers;

namespace XRay.Pdf.Images;

/// <summary>
/// Fills a <see cref="DecodedImage"/>: a codec writes rows into <see cref="Samples"/> (or <see cref="GetRow"/>), sets what it learned
/// about the samples, then calls <see cref="Build"/>. Get one from <see cref="Filters.ImageFilterContext.TryCreateImage"/>, which
/// checks the engine's image limits before any memory is rented.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.9.3: the layout is <see cref="DecodedImage"/>'s. The memory starts zeroed, so rows a codec never writes (truncated
/// data) read as zero; set <see cref="DecodedRows"/> to the rows actually decoded.
/// </para>
/// <para>One codec call on one thread uses a builder. Dispose it if <see cref="Build"/> is never called.</para>
/// </remarks>
public sealed class DecodedImageBuilder : IDisposable
{
    private byte[]? _buffer;
    private readonly int _length;
    private DecodedImageBuilder? _alpha;
    private int _decodedRows;
    private byte _reduction;

    internal DecodedImageBuilder(ImageGeometry geometry)
    {
        Geometry = geometry;
        StorageBits = ImageGeometry.StorageBits(geometry.BitsPerComponent);
        Stride = (int)ImageGeometry.Stride(geometry.Width, geometry.Components, StorageBits);
        _length = checked(Stride * geometry.Height);
        _buffer = WorkingArrays.Rent<byte>(Math.Max(1, _length));
        _buffer.AsSpan(0, _length).Clear();
        _decodedRows = geometry.Height;
    }

    /// <summary>A builder over samples that are decoded already, in an array of <see cref="WorkingArrays"/> it takes over; the rest is cleared.</summary>
    internal DecodedImageBuilder(ImageGeometry geometry, byte[] samples, int written)
    {
        Geometry = geometry;
        StorageBits = ImageGeometry.StorageBits(geometry.BitsPerComponent);
        Stride = (int)ImageGeometry.Stride(geometry.Width, geometry.Components, StorageBits);
        _length = checked(Stride * geometry.Height);
        _buffer = samples;
        _buffer.AsSpan(written, _length - written).Clear();
        _decodedRows = geometry.Height;
    }

    /// <summary>Gets the samples' geometry: samples per row, rows, components per sample and logical bits per component.</summary>
    /// <remarks>ISO 32000-2 §8.9.2, §8.9.5.2 (the Decode formula divides by 2^n − 1).</remarks>
    public ImageGeometry Geometry { get; }

    /// <summary>Gets the bits each component occupies in the buffer: 1, 2, 4, 8 or 16.</summary>
    /// <remarks>ISO 32000-2 §8.9.3.</remarks>
    public int StorageBits { get; }

    /// <summary>Gets the number of bytes in each row.</summary>
    /// <remarks>ISO 32000-2 §8.9.3: rows start on byte boundaries.</remarks>
    public int Stride { get; }

    /// <summary>Gets the whole buffer, for a codec that writes all rows at once.</summary>
    /// <exception cref="InvalidOperationException">The builder was built or disposed.</exception>
    /// <remarks>ISO 32000-2 §8.9.3.</remarks>
    public Span<byte> Samples => Buffer.AsSpan(0, _length);

    /// <summary>Gets or sets the number of rows actually decoded; the default is <see cref="ImageGeometry.Height"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or greater than <see cref="ImageGeometry.Height"/>.</exception>
    /// <remarks>ISO 32000-2 §8.9.3: the rows after these are zero.</remarks>
    public int DecodedRows
    {
        get => _decodedRows;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Geometry.Height);
            _decodedRows = value;
        }
    }

    /// <summary>
    /// Gets or sets the reduction the samples were decoded at, as a power of two: 0 for the image's full resolution, 1 for half, 2
    /// for a quarter, 3 for an eighth. A codec that honours <see cref="Filters.ImageFilterContext.Reduction"/> sets it to what it
    /// delivered, which may be less than was asked for.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or more than 15.</exception>
    /// <remarks>
    /// A reduction s = 2^n of a W × H image leaves ⌈W / s⌉ × ⌈H / s⌉ samples (the builder's <see cref="ImageGeometry.Width"/> and
    /// <see cref="ImageGeometry.Height"/>); sample i covers the source samples i·s to (i + 1)·s − 1, the last one only those that exist.
    /// </remarks>
    public int Reduction
    {
        get => _reduction;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, ImageGeometry.MaxReduction);
            _reduction = (byte)value;
        }
    }

    /// <summary>Gets or sets a value indicating whether the samples have the opposite polarity to the PDF convention (see <see cref="DecodedImage.SamplesInverted"/>).</summary>
    /// <remarks>ISO 32000-2 §8.9.5.2: the image layer folds an inversion into the Decode mapping.</remarks>
    public bool SamplesInverted { get; set; }

    /// <summary>Gets or sets the colour model of the samples.</summary>
    /// <remarks>ISO 32000-2 §7.4.9: used only when the image dictionary has no <c>ColorSpace</c>.</remarks>
    public ImageColorModel ColorModel { get; set; }

    /// <summary>Gets or sets the ICC profile the codestream carries.</summary>
    /// <remarks>ISO 32000-2 §7.4.9.</remarks>
    public ReadOnlyMemory<byte> IccProfile { get; set; }

    /// <summary>Gets or sets the palette left unapplied.</summary>
    /// <remarks>ISO 32000-2 §7.4.9 and §8.6.6.3.</remarks>
    public ReadOnlyMemory<byte> Palette { get; set; }

    /// <summary>Gets or sets the Adobe APP14 transform code, or <see langword="null"/> when there is no APP14 marker.</summary>
    /// <remarks>ISO 32000-2 §7.4.8, Table 13; Adobe Technical Note 5116.</remarks>
    public AdobeColorTransform? AdobeTransform { get; set; }

    /// <summary>Gets or sets a value indicating whether a YCbCr or YCCK transform was applied.</summary>
    /// <remarks>ISO 32000-2 §7.4.8, Table 13 (<c>ColorTransform</c>).</remarks>
    public bool ColorTransformApplied { get; set; }

    /// <summary>Gets a value indicating whether the colour was premultiplied by the alpha created with <see cref="TryCreateAlpha"/>.</summary>
    /// <remarks>ISO 32000-2 §8.9.5.1 Table 87 (<c>SMaskInData</c>).</remarks>
    public bool AlphaPremultiplied { get; private set; }

    /// <summary>Gets the alpha builder created with <see cref="TryCreateAlpha"/>, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §7.4.9 and §8.9.5.1 Table 87 (<c>SMaskInData</c>).</remarks>
    public DecodedImageBuilder? Alpha => _alpha;

    private byte[] Buffer => _buffer ?? throw new InvalidOperationException("The image was already built or disposed.");

    /// <summary>Returns row <paramref name="y"/> to write.</summary>
    /// <param name="y">The row, from 0 at the top.</param>
    /// <returns>The row's <see cref="Stride"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is not a row.</exception>
    /// <remarks>ISO 32000-2 §8.9.3.</remarks>
    public Span<byte> GetRow(int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Geometry.Height);
        return Buffer.AsSpan(y * Stride, Stride);
    }

    /// <summary>Creates the alpha plane: one component, the same width and height, at <paramref name="bitsPerComponent"/>.</summary>
    /// <param name="bitsPerComponent">The alpha's bits per component, 1 to 16.</param>
    /// <param name="premultiplied">Whether the colour samples are premultiplied by it (<c>SMaskInData 2</c>).</param>
    /// <param name="alpha">The alpha builder, filled like this one and built with it.</param>
    /// <returns><see langword="false"/> when an alpha plane exists already.</returns>
    /// <remarks>ISO 32000-2 §7.4.9, §8.9.5.1 Table 87 (<c>SMaskInData</c>).</remarks>
    public bool TryCreateAlpha(int bitsPerComponent, bool premultiplied, out DecodedImageBuilder alpha)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitsPerComponent, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitsPerComponent, 16);
        if (_alpha is not null)
        {
            alpha = _alpha;
            return false;
        }

        alpha = _alpha = new DecodedImageBuilder(Geometry with { Components = 1, BitsPerComponent = bitsPerComponent });
        AlphaPremultiplied = premultiplied;
        return true;
    }

    /// <summary>Freezes the samples into a <see cref="DecodedImage"/>, which takes over the memory.</summary>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidOperationException">The builder was built or disposed.</exception>
    public DecodedImage Build()
    {
        byte[] buffer = Buffer;
        DecodedImage? alpha = _alpha?.Build();
        _buffer = null;
        _alpha = null;
        return new DecodedImage(this, buffer, _length, alpha);
    }

    /// <summary>Returns the memory when the image was never built.</summary>
    public void Dispose()
    {
        byte[]? buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            WorkingArrays.Return(buffer);
        }

        _alpha?.Dispose();
        _alpha = null;
    }
}
