using XRay.Pdf.Graphics;

namespace XRay.Pdf;

/// <summary>How <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/> converts a document's colors.</summary>
/// <remarks>
/// ISO 32000-2 §8.6.5.8 (rendering intents), §8.6.5.9 (black point compensation), §8.6.6.4 and §8.6.6.5 (Separation and DeviceN),
/// §12.5.5 (appearance streams) and §14.11.5 (output intents). The defaults convert every page and annotation appearance with the
/// relative colorimetric intent and black point compensation, keep spot colors and add no output intent.
/// </remarks>
public sealed class PdfColorConversionOptions
{
    /// <summary>Gets or sets the 0-based pages to convert, such as <c>0..3</c>; every page when <see langword="null"/> (the default).</summary>
    /// <remarks>
    /// Resources, forms, patterns and fonts that a converted page shares with a page outside the range are copied first, so the pages
    /// outside it keep their colors.
    /// </remarks>
    public Range? Pages { get; set; }

    /// <summary>Gets or sets the rendering intent of every conversion; <see cref="RenderingIntent.RelativeColorimetric"/> by default.</summary>
    /// <remarks>ISO 32000-2 §8.6.5.8.</remarks>
    public RenderingIntent Intent { get; set; } = RenderingIntent.RelativeColorimetric;

    /// <summary>Gets or sets whether conversions compensate for black points; <see langword="true"/> by default.</summary>
    /// <remarks>ISO 32000-2 §8.6.5.9. Never applied with the absolute colorimetric intent.</remarks>
    public bool BlackPointCompensation { get; set; } = true;

    /// <summary>
    /// Gets or sets whether Separation and DeviceN colors are converted through their alternate space too; <see langword="false"/>
    /// by default, which keeps them and lists each in the result as <c>ColorConversionSpotKept</c>.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.6.6.4 and §8.6.6.5. A Separation of the colorant <c>None</c> paints nothing and is always kept.</remarks>
    public bool ConvertSpotColors { get; set; }

    /// <summary>Gets or sets whether the appearance streams of the pages' annotations are converted too; <see langword="true"/> by default.</summary>
    /// <remarks>ISO 32000-2 §12.5.5.</remarks>
    public bool IncludeAnnotations { get; set; } = true;

    /// <summary>
    /// Gets or sets whether an output intent describing the target device is added to the catalog; <see langword="false"/> by default.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.11.5 (PDF 1.4). The output intent (<c>GTS_PDFX</c>) carries <see cref="OutputIntentProfile"/>, or for an RGB
    /// target without one the built-in sRGB profile. Nothing is added when the document already has an output intent whose profile
    /// has the target's number of components. It is added before the colors are converted, so a color management that uses output
    /// intents (<c>UseIccColorManagement</c>) converts to its profile.
    /// </remarks>
    public bool AddOutputIntent { get; set; }

    /// <summary>
    /// Gets or sets the ICC profile of the target device that <see cref="AddOutputIntent"/> writes: a gray, RGB or CMYK output
    /// profile with as many components as the target; empty (the default) for none.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 401 (<c>DestOutputProfile</c>).</remarks>
    public ReadOnlyMemory<byte> OutputIntentProfile { get; set; }

    /// <summary>Sets <see cref="Pages"/>.</summary>
    /// <param name="pages">The 0-based pages, or <see langword="null"/> for every page.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithPages(Range? pages)
    {
        Pages = pages;
        return this;
    }

    /// <summary>Sets <see cref="Intent"/>.</summary>
    /// <param name="intent">The rendering intent.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithIntent(RenderingIntent intent)
    {
        Intent = intent;
        return this;
    }

    /// <summary>Sets <see cref="BlackPointCompensation"/>.</summary>
    /// <param name="compensate">Whether to compensate for black points.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithBlackPointCompensation(bool compensate = true)
    {
        BlackPointCompensation = compensate;
        return this;
    }

    /// <summary>Sets <see cref="ConvertSpotColors"/>.</summary>
    /// <param name="convert">Whether to convert Separation and DeviceN colors.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithConvertSpotColors(bool convert = true)
    {
        ConvertSpotColors = convert;
        return this;
    }

    /// <summary>Sets <see cref="IncludeAnnotations"/>.</summary>
    /// <param name="include">Whether to convert annotation appearances.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithIncludeAnnotations(bool include = true)
    {
        IncludeAnnotations = include;
        return this;
    }

    /// <summary>Sets <see cref="AddOutputIntent"/>.</summary>
    /// <param name="add">Whether to add an output intent.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithAddOutputIntent(bool add = true)
    {
        AddOutputIntent = add;
        return this;
    }

    /// <summary>Sets <see cref="OutputIntentProfile"/>.</summary>
    /// <param name="profile">The ICC profile's bytes, or empty for none.</param>
    /// <returns>This instance.</returns>
    public PdfColorConversionOptions WithOutputIntentProfile(ReadOnlyMemory<byte> profile)
    {
        OutputIntentProfile = profile;
        return this;
    }
}
