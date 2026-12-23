namespace XRay.Pdf.Rendering;

/// <summary>How <see cref="SvgBackend"/> writes text.</summary>
/// <remarks>ISO 32000-2 §9.4.3 (glyphs painted as outlines) and §9.10.2 (the Unicode text of a code, for selectable text).</remarks>
public enum SvgTextMode
{
    /// <summary>Glyphs as filled and stroked outlines only; the SVG has no text a reader can select.</summary>
    Paths,

    /// <summary>Glyphs as outlines, plus invisible <c>&lt;text&gt;</c> over them with their Unicode text, for selection and search.</summary>
    PathsWithSelectableText,
}

/// <summary>
/// Options of <see cref="SvgBackend"/> and <see cref="PdfPageSvgExtensions"/>: text, images, number precision, raster fallbacks and the
/// page's layers. Immutable: every <c>With*</c> member returns a changed copy.
/// </summary>
/// <remarks>ISO 32000-2 §8 (graphics) and §9 (text) through the display list; SVG 2 is the output format.</remarks>
public sealed class SvgOptions
{
    /// <summary>The default <see cref="Precision"/>: three decimals, a thousandth of a point.</summary>
    public const int DefaultPrecision = 3;

    /// <summary>The default <see cref="RasterDpi"/>: twice the page's 72 units per inch.</summary>
    public const double DefaultRasterDpi = 144;

    /// <summary>Gets how text is written; <see cref="SvgTextMode.Paths"/> by default.</summary>
    public SvgTextMode Text { get; private set; }

    /// <summary>
    /// Gets a value indicating whether images are embedded in the SVG as <c>data:</c> URIs (<see langword="true"/>, the default). When
    /// <see langword="false"/> each image goes to <see cref="ImageSink"/>, and is left out when there is none.
    /// </summary>
    public bool EmbedImages { get; private set; } = true;

    /// <summary>
    /// Gets the receiver of image files when <see cref="EmbedImages"/> is off: it opens the stream for the image numbered by its first
    /// argument (from 0) with the file extension of its second (<c>png</c> or <c>jpg</c>); the backend writes the file and disposes the stream.
    /// </summary>
    public Func<int, string, Stream>? ImageSink { get; private set; }

    /// <summary>Gets the reference the SVG writes for the image numbered by its argument when it goes to <see cref="ImageSink"/>; <c>image-{n}.png</c> (or <c>.jpg</c>) by default.</summary>
    public Func<int, string, string>? ImageHref { get; private set; }

    /// <summary>Gets the number of decimals coordinates are written with, in SVG pixels (points); <see cref="DefaultPrecision"/> by default.</summary>
    public int Precision { get; private set; } = DefaultPrecision;

    /// <summary>Gets the resolution, in pixels per inch, of the parts the backend rasterizes because SVG cannot express them; <see cref="DefaultRasterDpi"/> by default.</summary>
    public double RasterDpi { get; private set; } = DefaultRasterDpi;

    /// <summary>Gets a value indicating whether the page is left transparent; <see langword="false"/> (a white page, as a viewer shows it) by default.</summary>
    public bool TransparentBackground { get; private set; }

    /// <summary>Gets the layers <see cref="PdfPageSvgExtensions"/> writes; <see cref="DisplayLayers.All"/> by default.</summary>
    /// <remarks>ISO 32000-2 §12.5 and §12.7.</remarks>
    public DisplayLayers Layers { get; private set; } = DisplayLayers.All;

    /// <summary>Gets what the SVG is for, which decides the annotations drawn and the optional content shown; <see cref="DisplayIntent.View"/> by default.</summary>
    /// <remarks>ISO 32000-2 §12.5.3 and §8.11.4.4.</remarks>
    public DisplayIntent Intent { get; private set; }

    /// <summary>
    /// Gets how much nested content (forms, tiling pattern cells, Type 3 glyph descriptions, soft masks and appearances) the page's
    /// display-list build may run, as <see cref="Content.ContentOptions.MaxNestedContentLength"/> does;
    /// <see cref="Content.ContentOptions.DefaultMaxNestedContentLength"/> (64 MiB) by default.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.10.1. Lower it to write untrusted files in less time and memory; past it the further nested streams are not run,
    /// with one <c>ContentNestedLengthExceeded</c> diagnostic.
    /// </remarks>
    public long MaxNestedContentLength { get; private set; } = Content.ContentOptions.DefaultMaxNestedContentLength;

    /// <summary>Returns a copy with <see cref="Text"/> set.</summary>
    /// <param name="mode">How text is written.</param>
    /// <returns>The copy.</returns>
    public SvgOptions WithText(SvgTextMode mode)
    {
        SvgOptions copy = Copy();
        copy.Text = mode;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="EmbedImages"/> set.</summary>
    /// <param name="embed">Whether images are embedded as <c>data:</c> URIs.</param>
    /// <returns>The copy.</returns>
    public SvgOptions WithEmbeddedImages(bool embed)
    {
        SvgOptions copy = Copy();
        copy.EmbedImages = embed;
        return copy;
    }

    /// <summary>Returns a copy that writes images to <paramref name="sink"/> instead of embedding them.</summary>
    /// <param name="sink">Opens the stream for the image numbered by its first argument, with the file extension of its second.</param>
    /// <param name="href">
    /// The reference written for an image, from its number and file extension (<c>png</c> or <c>jpg</c>); <see langword="null"/> for
    /// <c>image-{n}.{extension}</c>.
    /// </param>
    /// <returns>The copy, with <see cref="EmbedImages"/> off.</returns>
    public SvgOptions WithImageSink(Func<int, string, Stream> sink, Func<int, string, string>? href = null)
    {
        ArgumentNullException.ThrowIfNull(sink);
        SvgOptions copy = Copy();
        copy.ImageSink = sink;
        copy.ImageHref = href;
        copy.EmbedImages = false;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="Precision"/> set.</summary>
    /// <param name="decimals">The number of decimals, from 0 to 8.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is outside 0 to 8.</exception>
    public SvgOptions WithPrecision(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 8);
        SvgOptions copy = Copy();
        copy.Precision = decimals;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="RasterDpi"/> set.</summary>
    /// <param name="dpi">The resolution of rasterized parts, from 18 to 2400 pixels per inch.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is outside 18 to 2400.</exception>
    public SvgOptions WithRasterDpi(double dpi)
    {
        if (!(dpi >= 18 && dpi <= 2400))
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "The raster resolution must be from 18 to 2400 pixels per inch.");
        }

        SvgOptions copy = Copy();
        copy.RasterDpi = dpi;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="TransparentBackground"/> set.</summary>
    /// <param name="transparent">Whether the page is left transparent instead of white.</param>
    /// <returns>The copy.</returns>
    public SvgOptions WithTransparentBackground(bool transparent)
    {
        SvgOptions copy = Copy();
        copy.TransparentBackground = transparent;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="Layers"/> set.</summary>
    /// <param name="layers">The layers written.</param>
    /// <returns>The copy.</returns>
    public SvgOptions WithLayers(DisplayLayers layers)
    {
        SvgOptions copy = Copy();
        copy.Layers = layers;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="Intent"/> set.</summary>
    /// <param name="intent">Screen or print.</param>
    /// <returns>The copy.</returns>
    public SvgOptions WithIntent(DisplayIntent intent)
    {
        SvgOptions copy = Copy();
        copy.Intent = intent;
        return copy;
    }

    /// <summary>Returns a copy with <see cref="MaxNestedContentLength"/> set.</summary>
    /// <param name="maxNestedContentLength">The nested content the page's build may run, in bytes.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public SvgOptions WithMaxNestedContentLength(long maxNestedContentLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxNestedContentLength);
        SvgOptions copy = Copy();
        copy.MaxNestedContentLength = maxNestedContentLength;
        return copy;
    }

    private SvgOptions Copy() => (SvgOptions)MemberwiseClone();
}
