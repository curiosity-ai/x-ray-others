namespace XRay.Pdf.Layout;

/// <summary>
/// Options for writing a layout tree as HTML (<see cref="LayoutTree.SaveHtml"/>). Immutable: each <c>With*</c> and <c>Use*</c> member
/// returns a changed copy, so one instance is safe to share between threads.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 (the standard structure types the HTML elements stand for), §14.9.2 (languages) and §14.9.3 (alternate
/// descriptions). The output targets the WHATWG HTML living standard.
/// </remarks>
public sealed class HtmlSaveOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HtmlSaveOptions"/> class with the defaults: a whole document with the built-in
    /// stylesheet, embedded images, emphasis written, no page anchors.
    /// </summary>
    public HtmlSaveOptions()
    {
    }

    private HtmlSaveOptions(HtmlSaveOptions other)
    {
        Images = other.Images;
        ImageSink = other.ImageSink;
        IncludeStyles = other.IncludeStyles;
        Fragment = other.Fragment;
        PageAnchors = other.PageAnchors;
        InlineEmphasis = other.InlineEmphasis;
        FigureRenderer = other.FigureRenderer;
    }

    /// <summary>Gets how figures' images are written. Default <see cref="HtmlImageMode.Embedded"/>.</summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.5.</remarks>
    public HtmlImageMode Images { get; private init; }

    /// <summary>
    /// Gets what opens the stream each image file is written to in <see cref="HtmlImageMode.External"/> mode: it is called once per
    /// image, the image is written to the stream it returns, and the stream is then disposed. <see langword="null"/> by default.
    /// </summary>
    public Func<HtmlImage, Stream>? ImageSink { get; private init; }

    /// <summary>Gets a value indicating whether a small built-in stylesheet is written in the document's head. Default <see langword="true"/>; ignored for a fragment.</summary>
    public bool IncludeStyles { get; private init; } = true;

    /// <summary>
    /// Gets a value indicating whether only the content of the body is written, without the document type, <c>html</c>, <c>head</c>
    /// and <c>body</c> elements, for inclusion in another page. Default <see langword="false"/>.
    /// </summary>
    public bool Fragment { get; private init; }

    /// <summary>
    /// Gets a value indicating whether an empty <c>&lt;span id="page-n"&gt;</c> (n from 1) is written before the first block of each
    /// page that has content, so <c>#page-n</c> links to it. Default <see langword="false"/>.
    /// </summary>
    public bool PageAnchors { get; private init; }

    /// <summary>
    /// Gets a value indicating whether bold and italic text is written in <c>strong</c> and <c>em</c> elements, read from the fonts of
    /// each word's glyphs. Default <see langword="true"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.8.2 (Table 121, <c>ForceBold</c> and <c>Italic</c>) and §9.8.1 (Table 120, <c>FontWeight</c>, <c>ItalicAngle</c>).</remarks>
    public bool InlineEmphasis { get; private init; } = true;

    /// <summary>
    /// Gets what writes a figure's image as a PNG file when the core cannot: a figure drawn with paths, several images, or an image
    /// that is not a baseline JPEG it can pass through. It returns <see langword="false"/> when it writes nothing. <see langword="null"/>
    /// by default; <c>XRay.Pdf.Rendering</c>'s <c>UseFigureRasterizer</c> sets the software rasterizer.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.5 and §8.9.</remarks>
    public Func<HtmlFigure, Stream, bool>? FigureRenderer { get; private init; }

    /// <summary>Returns a copy that writes figures' images as <paramref name="mode"/> says.</summary>
    /// <param name="mode">How to write images.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined value.</exception>
    /// <remarks>ISO 32000-2 §14.8.4.8.5.</remarks>
    public HtmlSaveOptions WithImages(HtmlImageMode mode)
    {
        if (mode is not (HtmlImageMode.Embedded or HtmlImageMode.External or HtmlImageMode.None))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a defined image mode.");
        }

        return new(this) { Images = mode };
    }

    /// <summary>Returns a copy that writes each image file, in <see cref="HtmlImageMode.External"/> mode, to the stream <paramref name="sink"/> returns.</summary>
    /// <param name="sink">Opens the stream for an image; the stream is disposed once the image is written.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
    public HtmlSaveOptions WithImageSink(Func<HtmlImage, Stream> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        return new(this) { ImageSink = sink };
    }

    /// <summary>Returns a copy that writes, or does not write, the built-in stylesheet.</summary>
    /// <param name="include">Whether to write the stylesheet.</param>
    /// <returns>The changed copy.</returns>
    public HtmlSaveOptions WithStyles(bool include) => new(this) { IncludeStyles = include };

    /// <summary>Returns a copy that writes only the body's content, or a whole document.</summary>
    /// <param name="fragment">Whether to write a fragment.</param>
    /// <returns>The changed copy.</returns>
    public HtmlSaveOptions WithFragment(bool fragment) => new(this) { Fragment = fragment };

    /// <summary>Returns a copy that writes, or does not write, an anchor before the first block of each page.</summary>
    /// <param name="include">Whether to write page anchors.</param>
    /// <returns>The changed copy.</returns>
    public HtmlSaveOptions WithPageAnchors(bool include) => new(this) { PageAnchors = include };

    /// <summary>Returns a copy that writes, or does not write, bold and italic emphasis.</summary>
    /// <param name="include">Whether to write emphasis.</param>
    /// <returns>The changed copy.</returns>
    /// <remarks>ISO 32000-2 §9.8.</remarks>
    public HtmlSaveOptions WithInlineEmphasis(bool include) => new(this) { InlineEmphasis = include };

    /// <summary>
    /// Returns a copy that asks <paramref name="renderer"/> for the PNG image of each figure the core cannot write itself. The renderer
    /// writes the PNG file to the stream it is given and returns <see langword="true"/>, or returns <see langword="false"/>, when the
    /// figure keeps no image. It may be called from several threads when several trees are written at once.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §14.8.4.8.5 and §8.9.</remarks>
    public HtmlSaveOptions UseFigureRenderer(Func<HtmlFigure, Stream, bool> renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return new(this) { FigureRenderer = renderer };
    }
}
