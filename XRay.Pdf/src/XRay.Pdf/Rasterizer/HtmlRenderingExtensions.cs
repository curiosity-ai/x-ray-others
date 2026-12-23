using XRay.Pdf.Layout;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Gives the HTML export (<see cref="LayoutTree.SaveHtml"/>) the software rasterizer, so figures drawn with paths, figures of several
/// images and images that are not a baseline JPEG are written as PNG images too.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>), §14.8.5.4.3 (<c>BBox</c>), §8.9 (images); ISO/IEC 15948 (PNG). Each figure is rendered into
/// its own bitmap by its own <see cref="SoftwareRasterizer"/>, so trees can be written from several threads at once.
/// </remarks>
public static class HtmlRenderingExtensions
{
    /// <summary>Device pixels per point a figure's region is rendered at: 2, 144 DPI, sharp on high-density screens.</summary>
    private const double Scale = 2;

    /// <summary>
    /// Returns a copy of <paramref name="options"/> that writes each figure the core cannot pass through as a PNG image: a single
    /// upright image at its own resolution (<see cref="PdfImageRenderingExtensions.SavePng(Images.ExtractedImage, Stream)"/>), any
    /// other figure its region of the page rendered at twice its size (144 DPI), on white with the page's annotations.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// ISO 32000-2 §14.8.4.8.5 and §8.9; ISO/IEC 15948. An image that cannot be decoded writes nothing, with its diagnostic recorded on
    /// the document, and its figure keeps its alternate description.
    /// </remarks>
    public static HtmlSaveOptions UseFigureRasterizer(this HtmlSaveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.UseFigureRenderer(Render);
    }

    private static bool Render(HtmlFigure figure, Stream stream)
    {
        if (figure.Image is { } image)
        {
            return image.SavePng(stream);
        }

        if (figure.Region.Width <= 0 || figure.Region.Height <= 0)
        {
            return false;
        }

        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(figure.Page, new RenderOptions().WithScale(Scale).WithRegion(figure.Region));
        if (bitmap.Width == 0 || bitmap.Height == 0)
        {
            return false;
        }

        bitmap.SavePng(stream);
        return true;
    }
}
