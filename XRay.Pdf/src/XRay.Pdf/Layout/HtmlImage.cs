using XRay.Pdf.Images;

namespace XRay.Pdf.Layout;

/// <summary>An image file <see cref="LayoutTree.SaveHtml"/> writes in <see cref="HtmlImageMode.External"/> mode, handed to <see cref="HtmlSaveOptions.ImageSink"/>.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>).</remarks>
public sealed class HtmlImage
{
    internal HtmlImage(string fileName, string mediaType, int pageIndex)
    {
        FileName = fileName;
        MediaType = mediaType;
        PageIndex = pageIndex;
    }

    /// <summary>
    /// Gets the name the <c>img</c> element's <c>src</c> attribute gives: <c>page-n-figure-k.png</c> or <c>.jpg</c>, n the page number
    /// from 1 and k counting the figures of page n from 1, as the Markdown export names them.
    /// </summary>
    public string FileName { get; }

    /// <summary>Gets the image's media type: <c>image/png</c> or <c>image/jpeg</c>.</summary>
    public string MediaType { get; }

    /// <summary>Gets the index, from 0, of the page the figure is on.</summary>
    public int PageIndex { get; }

    /// <inheritdoc/>
    public override string ToString() => FileName;
}

/// <summary>
/// A figure whose image a figure renderer (<see cref="HtmlSaveOptions.UseFigureRenderer"/>) is asked to write as a PNG file: the part
/// of the page the figure covers and, when the figure is one upright image, that image.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>), §14.8.5.4.3 (<c>BBox</c>) and §8.9 (images).</remarks>
public sealed class HtmlFigure
{
    internal HtmlFigure(PdfPage page, PdfRectangle region, ExtractedImage? image)
    {
        Page = page;
        Region = region;
        Image = image;
    }

    /// <summary>Gets the page the figure is on.</summary>
    public PdfPage Page { get; }

    /// <summary>Gets the figure's bounds in default user space (<see cref="LayoutFigure.BoundingBox"/>).</summary>
    /// <remarks>ISO 32000-2 §14.8.5.4.3 and §8.3.2.3.</remarks>
    public PdfRectangle Region { get; }

    /// <summary>
    /// Gets the image when the figure is a single image painted upright, to be written at its own resolution; otherwise
    /// <see langword="null"/>, and the region is to be rendered.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.9.4 and §8.9.5.</remarks>
    public ExtractedImage? Image { get; }
}
