using System.Text.RegularExpressions;
using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;
using StbImageSharp;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Figures of the HTML export rasterized by <see cref="HtmlRenderingExtensions.UseFigureRasterizer(HtmlSaveOptions)"/>:
/// vector figures rendered at twice their size, single images written at their own resolution, undecodable images left out.
/// ISO 32000-2 §14.8.4.8.5, §8.9; ISO/IEC 15948.
/// </summary>
public sealed partial class HtmlFigureTests
{
    private static readonly HtmlSaveOptions Options = new HtmlSaveOptions().WithFragment(true).UseFigureRasterizer();

    [Fact]
    public void A_vector_figure_is_its_region_rendered_at_twice_its_size()
    {
        using PdfDocument document = PdfDocument.Open(FigureSamples.Vector());

        string html = document.ExtractHtml(Options);

        ImageResult png = SingleImage(html);
        Assert.Equal((400, 200), (png.Width, png.Height));
        Assert.Contains("alt=\"A bar chart\" width=\"267\" height=\"133\">", html, StringComparison.Ordinal);

        // The tallest bar (red, x 142 to 182, up to y 590) is drawn; above the shortest bar (green, to y 530) is white.
        Assert.Equal((204, 51, 51), Pixel(png, (162 - 72) * 2, (600 - 560) * 2));
        Assert.Equal((255, 255, 255), Pixel(png, (222 - 72) * 2, (600 - 560) * 2));
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void The_rasterizer_needs_options()
    {
        Assert.Throws<ArgumentNullException>(() => HtmlRenderingExtensions.UseFigureRasterizer(null!));
    }

    [Fact]
    public void A_single_image_that_is_not_a_jpeg_is_written_as_a_png_at_its_own_resolution()
    {
        string image = FigureSamples.ImageObject([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255], "/Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8");
        using PdfDocument document = PdfDocument.Open(FigureSamples.Image(image));

        ImageResult png = SingleImage(document.ExtractHtml(Options));

        Assert.Equal((2, 2), (png.Width, png.Height));
        Assert.Equal((255, 0, 0), Pixel(png, 0, 0));
        Assert.Equal((255, 255, 255), Pixel(png, 1, 1));
    }

    [Fact]
    public void An_image_that_cannot_be_decoded_is_left_out_with_its_diagnostic_and_the_figure_keeps_its_alt()
    {
        string image = FigureSamples.ImageObject("not a JPEG codestream"u8, "/Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode");
        using PdfDocument document = PdfDocument.Open(FigureSamples.Image(image));

        string html = document.ExtractHtml(Options);

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("<figure>\n<p>A photo</p>\n<figcaption>Figure 1. A sample.</figcaption>\n</figure>", html, StringComparison.Ordinal);
        Assert.NotEmpty(document.Diagnostics);
    }

    [Fact]
    public void External_mode_writes_each_rendered_figure_to_a_png_file()
    {
        using PdfDocument document = PdfDocument.Open(FigureSamples.Vector(alt: null));
        var files = new Dictionary<string, byte[]>();

        string html = document.ExtractHtml(Options.WithImages(HtmlImageMode.External).WithImageSink(image => new CapturingStream(bytes => files.Add(image.FileName, bytes))));

        Assert.Contains("<img src=\"page-1-figure-1.png\" alt=\"\" data-missing-alt=\"\"", html, StringComparison.Ordinal);
        Assert.Equal((400, 200), (Decode(files["page-1-figure-1.png"]).Width, Decode(files["page-1-figure-1.png"]).Height));
    }

    [Fact]
    public void Detected_figures_of_an_untagged_page_are_rendered_and_the_page_writes_conforming_html()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-figures.pdf"));

        string html = document.ExtractHtml(new HtmlSaveOptions().UseFigureRasterizer());

        Assert.True(ImagePattern().Count(html) >= 3, html);
        foreach (Match match in ImagePattern().Matches(html))
        {
            ImageResult png = Decode(Convert.FromBase64String(match.Groups["data"].Value));
            Assert.True(png.Width > 0 && png.Height > 0);
        }

        Assert.Empty(HtmlConformance.Check(html));
    }

    private static ImageResult SingleImage(string html) => Decode(Convert.FromBase64String(Assert.Single(ImagePattern().Matches(html)).Groups["data"].Value));

    private static ImageResult Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return PngSnapshots.Decode(stream);
    }

    private static (byte R, byte G, byte B) Pixel(ImageResult image, int x, int y)
    {
        int offset = ((y * image.Width) + x) * 4;
        return (image.Data[offset], image.Data[offset + 1], image.Data[offset + 2]);
    }

    [GeneratedRegex("src=\"data:image/png;base64,(?<data>[A-Za-z0-9+/=]+)\"")]
    private static partial Regex ImagePattern();

    private sealed class CapturingStream(Action<byte[]> closed) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closed(ToArray());
            }

            base.Dispose(disposing);
        }
    }
}
