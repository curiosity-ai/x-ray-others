using XRay.Pdf.Filters;
using XRay.Pdf.Images;

namespace XRay.Pdf.Rendering;

/// <summary>How <see cref="PdfThumbnailExtensions"/> renders and writes page thumbnail images (<c>Thumb</c>).</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.3.4. The defaults are 128 pixels on the longest side, RGB, DCT at quality 75: about 3 to 6 KB per page. Flate is
/// lossless and several times larger; gray is about a third of RGB with either.
/// </para>
/// <para>Each <c>With*</c> method sets its property and returns this instance; the extensions copy the values when they start.</para>
/// </remarks>
public sealed class ThumbnailWritingOptions
{
    /// <summary>The default <see cref="MaxSize"/>: 128 pixels.</summary>
    public const int DefaultMaxSize = 128;

    /// <summary>The smallest <see cref="MaxSize"/>: 8 pixels.</summary>
    public const int MinMaxSize = 8;

    /// <summary>The largest <see cref="MaxSize"/>: 1024 pixels.</summary>
    public const int MaxMaxSize = 1024;

    private int _maxSize = DefaultMaxSize;
    private PdfImageCompression _compression = PdfImageCompression.Dct;
    private int _quality = DctEncoder.DefaultQuality;

    /// <summary>Gets or sets the length in pixels of a thumbnail's longest side, 8 to 1024. The default is 128.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 8 or above 1024.</exception>
    /// <remarks>ISO 32000-2 §12.3.4. The page's crop box, turned by its rotation, is scaled so its longest side is this many pixels.</remarks>
    public int MaxSize
    {
        get => _maxSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinMaxSize);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxMaxSize);
            _maxSize = value;
        }
    }

    /// <summary>Gets or sets a value indicating whether thumbnails are <c>DeviceGray</c> rather than <c>DeviceRGB</c>. The default is false.</summary>
    /// <remarks>ISO 32000-2 §12.3.4. Gray is ITU-R BT.601 luminance of the page composited over white.</remarks>
    public bool Grayscale { get; set; }

    /// <summary>Gets or sets how thumbnails are compressed. The default is <see cref="PdfImageCompression.Dct"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined compression.</exception>
    /// <remarks>ISO 32000-2 §7.4.8 (DCTDecode) and §7.4.4 (FlateDecode).</remarks>
    public PdfImageCompression Compression
    {
        get => _compression;
        set => _compression = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a defined PdfImageCompression.");
    }

    /// <summary>Gets or sets the DCT quality, 1 to 100, used when <see cref="Compression"/> is <see cref="PdfImageCompression.Dct"/>. The default is 75.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 1 or above 100.</exception>
    /// <remarks>ITU-T T.81 Annex K.1, as <see cref="DctEncoder.Quality"/>.</remarks>
    public int Quality
    {
        get => _quality;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            _quality = value;
        }
    }

    /// <summary>Sets <see cref="MaxSize"/>.</summary>
    /// <param name="maxSize">The length in pixels of the longest side, 8 to 1024.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSize"/> is below 8 or above 1024.</exception>
    /// <remarks>ISO 32000-2 §12.3.4.</remarks>
    public ThumbnailWritingOptions WithMaxSize(int maxSize)
    {
        MaxSize = maxSize;
        return this;
    }

    /// <summary>Sets <see cref="Grayscale"/>.</summary>
    /// <param name="grayscale">Whether thumbnails are gray.</param>
    /// <returns>This instance.</returns>
    /// <remarks>ISO 32000-2 §12.3.4.</remarks>
    public ThumbnailWritingOptions WithGrayscale(bool grayscale)
    {
        Grayscale = grayscale;
        return this;
    }

    /// <summary>Sets <see cref="Compression"/>.</summary>
    /// <param name="compression">How thumbnails are compressed.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="compression"/> is not a defined compression.</exception>
    /// <remarks>ISO 32000-2 §7.4.8 and §7.4.4.</remarks>
    public ThumbnailWritingOptions WithCompression(PdfImageCompression compression)
    {
        Compression = compression;
        return this;
    }

    /// <summary>Sets <see cref="Quality"/>.</summary>
    /// <param name="quality">The DCT quality, 1 to 100.</param>
    /// <returns>This instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quality"/> is below 1 or above 100.</exception>
    /// <remarks>ITU-T T.81 Annex K.1.</remarks>
    public ThumbnailWritingOptions WithQuality(int quality)
    {
        Quality = quality;
        return this;
    }

    internal ThumbnailWritingOptions Copy() => new() { MaxSize = MaxSize, Grayscale = Grayscale, Compression = Compression, Quality = Quality };
}
