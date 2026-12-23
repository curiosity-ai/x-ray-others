namespace XRay.Pdf.Images;

/// <summary>
/// How <see cref="PdfPage.CompressScannedImages"/> splits a scanned page image into mixed raster content (MRC) layers: the
/// resolution of the bitonal text mask, the resolution of the background and foreground color layers, and their JPEG quality, set
/// fluently with <c>With*</c> methods.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.9.6.3 (explicit masking), §7.4.6 (<c>CCITTFaxDecode</c>, the mask) and §7.4.8 (<c>DCTDecode</c>, the color
/// layers). A layer is never stored above the scan's own resolution: these are caps, not targets.
/// </remarks>
public sealed class PdfMrcOptions
{
    private double _maskResolution = 300;
    private double _backgroundResolution = 100;
    private int _backgroundJpegQuality = 50;

    /// <summary>Gets or sets the most pixels per inch of the bitonal text mask. The default is 300.</summary>
    /// <remarks>ISO 32000-2 §8.9.6.3 and §7.4.6. The text stays as sharp as the mask; a scan above this resolution is reduced first.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number above 0.</exception>
    public double MaskResolution
    {
        get => _maskResolution;
        set => _maskResolution = CheckResolution(value);
    }

    /// <summary>Gets or sets the most pixels per inch of the background and foreground color layers. The default is 100.</summary>
    /// <remarks>ISO 32000-2 §8.9.5.3 and §7.4.8. Never above <see cref="MaskResolution"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number above 0.</exception>
    public double BackgroundResolution
    {
        get => _backgroundResolution;
        set => _backgroundResolution = CheckResolution(value);
    }

    /// <summary>Gets or sets the JPEG quality, 1 to 100, of the background and foreground color layers. The default is 50.</summary>
    /// <remarks>ISO 32000-2 §7.4.8.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 1 to 100.</exception>
    public int BackgroundJpegQuality
    {
        get => _backgroundJpegQuality;
        set => _backgroundJpegQuality = value is >= 1 and <= 100
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The JPEG quality shall be 1 to 100.");
    }

    /// <summary>Sets <see cref="MaskResolution"/>.</summary>
    /// <param name="dpi">The cap in pixels per inch.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is not a finite number above 0.</exception>
    /// <remarks>ISO 32000-2 §8.9.6.3.</remarks>
    public PdfMrcOptions WithMaskResolution(double dpi)
    {
        MaskResolution = dpi;
        return this;
    }

    /// <summary>Sets <see cref="BackgroundResolution"/>.</summary>
    /// <param name="dpi">The cap in pixels per inch.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is not a finite number above 0.</exception>
    /// <remarks>ISO 32000-2 §8.9.5.3.</remarks>
    public PdfMrcOptions WithBackgroundResolution(double dpi)
    {
        BackgroundResolution = dpi;
        return this;
    }

    /// <summary>Sets <see cref="BackgroundJpegQuality"/>.</summary>
    /// <param name="quality">The quality, 1 to 100.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quality"/> is not 1 to 100.</exception>
    /// <remarks>ISO 32000-2 §7.4.8.</remarks>
    public PdfMrcOptions WithBackgroundJpegQuality(int quality)
    {
        BackgroundJpegQuality = quality;
        return this;
    }

    private static double CheckResolution(double value) => double.IsFinite(value) && value > 0
        ? value
        : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution shall be a finite number of pixels per inch above 0.");
}
