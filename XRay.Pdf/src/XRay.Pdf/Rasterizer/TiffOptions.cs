namespace XRay.Pdf.Rendering;

/// <summary>
/// How <see cref="TiffWriter"/>, <see cref="Bitmap.SaveTiff(Stream, TiffOptions?)"/> and
/// <see cref="PdfDocumentTiffExtensions"/> write pages: compression, color, binarization, resolution and alpha.
/// </summary>
/// <remarks>
/// <para>
/// TIFF 6.0 (Adobe, 1992) tags 259 (<c>Compression</c>), 262 (<c>PhotometricInterpretation</c>), 282/283/296 (<c>XResolution</c>,
/// <c>YResolution</c>, <c>ResolutionUnit</c>) and 338 (<c>ExtraSamples</c>). The defaults are LZW, RGB, a threshold of 128 and 72
/// dots per inch, without alpha.
/// </para>
/// <para>
/// Combinations a TIFF file cannot carry are refused when a writer is created (<see cref="ArgumentException"/>): Group 4 needs
/// <see cref="TiffColor.Bitonal"/>; JPEG cannot be bitonal; alpha is kept only for RGB and gray pages without JPEG. Each
/// <c>With*</c> method sets its property and returns this instance; a writer copies the values when it is created.
/// </para>
/// </remarks>
public sealed class TiffOptions
{
    /// <summary>The default <see cref="Threshold"/>: 128, the middle of the 8-bit range.</summary>
    public const byte DefaultThreshold = 128;

    /// <summary>The default <see cref="Dpi"/>: 72 dots per inch, one pixel per point.</summary>
    public const double DefaultDpi = 72;

    /// <summary>The largest <see cref="Dpi"/>: one million dots per inch.</summary>
    public const double MaxDpi = 1_000_000;

    private TiffCompression _compression = TiffCompression.Lzw;
    private TiffColor _color = TiffColor.Rgb;
    private Binarization _binarization = Binarization.Threshold;
    private double _dpi = DefaultDpi;

    /// <summary>Gets or sets how each page's strips are compressed. The default is <see cref="TiffCompression.Lzw"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined compression.</exception>
    /// <remarks>TIFF 6.0 tag 259.</remarks>
    public TiffCompression Compression
    {
        get => _compression;
        set => _compression = Defined(value);
    }

    /// <summary>Gets or sets the samples written per pixel. The default is <see cref="TiffColor.Rgb"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined color.</exception>
    /// <remarks>TIFF 6.0 tags 258, 262 and 277.</remarks>
    public TiffColor Color
    {
        get => _color;
        set => _color = Defined(value);
    }

    /// <summary>Gets or sets how <see cref="TiffColor.Bitonal"/> pages are reduced to black and white. The default is <see cref="Rendering.Binarization.Threshold"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined method.</exception>
    /// <remarks>TIFF 6.0 §4 (bilevel images).</remarks>
    public Binarization Binarization
    {
        get => _binarization;
        set => _binarization = Defined(value);
    }

    /// <summary>Gets or sets the luminance below which a pixel of a bitonal page is black, 0 to 255. The default is 128.</summary>
    /// <remarks>TIFF 6.0 §4 (bilevel images).</remarks>
    public byte Threshold { get; set; } = DefaultThreshold;

    /// <summary>Gets or sets the resolution written to <c>XResolution</c> and <c>YResolution</c>, in dots per inch. The default is 72.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number above zero and at most <see cref="MaxDpi"/>.</exception>
    /// <remarks>
    /// TIFF 6.0 tags 282, 283 and 296 (<c>ResolutionUnit</c> 2, inch). <see cref="PdfDocumentTiffExtensions"/> renders at this resolution
    /// when it is given no render options, and records the render options' resolution when it is.
    /// </remarks>
    public double Dpi
    {
        get => _dpi;
        set
        {
            if (!double.IsFinite(value) || value <= 0 || value > MaxDpi)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be a finite number above zero and at most one million.");
            }

            _dpi = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether transparency is kept as an unassociated alpha sample (<c>ExtraSamples</c> 2) instead of
    /// compositing the page over white. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>TIFF 6.0 tag 338; colors are un-premultiplied from the bitmap's premultiplied pixels.</remarks>
    public bool Alpha { get; set; }

    /// <summary>Sets <see cref="Compression"/>.</summary>
    /// <param name="compression">The compression.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="compression"/> is not defined.</exception>
    public TiffOptions WithCompression(TiffCompression compression)
    {
        Compression = compression;
        return this;
    }

    /// <summary>Sets <see cref="Color"/>.</summary>
    /// <param name="color">The samples per pixel.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="color"/> is not defined.</exception>
    public TiffOptions WithColor(TiffColor color)
    {
        Color = color;
        return this;
    }

    /// <summary>Sets <see cref="Binarization"/>.</summary>
    /// <param name="method">The method.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="method"/> is not defined.</exception>
    public TiffOptions WithBinarization(Binarization method)
    {
        Binarization = method;
        return this;
    }

    /// <summary>Sets <see cref="Threshold"/>.</summary>
    /// <param name="threshold">The luminance below which a pixel is black.</param>
    /// <returns>This instance.</returns>
    public TiffOptions WithThreshold(byte threshold)
    {
        Threshold = threshold;
        return this;
    }

    /// <summary>Sets <see cref="Dpi"/>.</summary>
    /// <param name="dpi">The resolution in dots per inch.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is not a finite number above zero and at most <see cref="MaxDpi"/>.</exception>
    public TiffOptions WithDpi(double dpi)
    {
        Dpi = dpi;
        return this;
    }

    /// <summary>Sets <see cref="Alpha"/>.</summary>
    /// <param name="alpha">Whether to keep transparency.</param>
    /// <returns>This instance.</returns>
    public TiffOptions WithAlpha(bool alpha)
    {
        Alpha = alpha;
        return this;
    }

    private static T Defined<T>(T value)
        where T : struct, Enum => Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, $"Not a defined {typeof(T).Name}.");
}
