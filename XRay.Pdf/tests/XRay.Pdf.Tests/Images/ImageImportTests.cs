using System.Text;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary><see cref="PdfDocument.CreateImages"/> and <see cref="PdfImagePageExtensions"/>: the format by signature, and scan-to-PDF pages.</summary>
public sealed class ImageImportTests
{
    [Theory]
    [InlineData("multipage.tif", 3)]
    [InlineData("gif-256.gif", 1)]
    [InlineData("bmp-24.bmp", 1)]
    [InlineData("gif-animated.gif", 5)]
    [InlineData("webp-lossy.webp", 1)]
    [InlineData("webp-animated.webp", 4)]
    public void Create_images_reads_each_format_by_its_signature(string file, int count)
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.Equal(count, document.CreateImages(ImportTesting.File(file)).Count);
    }

    [Fact]
    public void Create_images_reads_png_and_jpeg_as_their_own_methods_do()
    {
        byte[] png = PngSamples.Rgb(8, 8, alpha: false, interlaced: false);
        using PdfDocument document = PdfDocument.Create();

        Assert.Same(document.CreateImageFromPng(png).Stream, Assert.Single(document.CreateImages(png)).Stream);
        Assert.Throws<ArgumentException>(() => document.CreateImages("plain text"u8));
    }

    [Fact]
    public void Append_image_pages_sizes_each_page_by_its_resolution()
    {
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(ImportTesting.File("bilevel-g4.tif"));
        document.AppendImagePages(ImportTesting.File("gif-2.gif"));

        Assert.Equal(first + 2, document.Pages.Count);
        PdfRectangle scan = document.Pages[first].MediaBox;
        Assert.Equal(203 * 72 / 200.0, scan.Width, 6);
        Assert.Equal(97 * 72 / 100.0, scan.Height, 6);
        Assert.Equal(45, document.Pages[first + 1].MediaBox.Width, 6);
        Assert.Contains(Invariant(203 * 72 / 200.0) + " 0 0 " + Invariant(97 * 72 / 100.0) + " 0 0 cm", Content(document, first), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 300, 150, 300, 150)]
    [InlineData(2, 100, 100, 254, 254)]
    [InlineData(0, 2, 1, 72, 72)]
    public void Append_image_pages_sizes_jpeg_pages_by_the_jfif_density(int units, int x, int y, double dpiX, double dpiY)
    {
        byte[] jpeg = ImportTesting.JpegFile();
        byte[] jfif = [0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, 1, 2, (byte)units, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, 0, 0];
        byte[] file = [.. jpeg[..2], .. jfif, .. jpeg[2..]];
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(file);

        PdfImage image = document.CreateImageFromJpeg(file);
        Assert.Equal(image.Width * 72 / dpiX, document.Pages[first].MediaBox.Width, 6);
        Assert.Equal(image.Height * 72 / dpiY, document.Pages[first].MediaBox.Height, 6);
    }

    [Theory]
    [InlineData(1, 11811, 5906, 11811 * 0.0254, 5906 * 0.0254)]
    [InlineData(0, 3, 1, 72, 72)]
    public void Append_image_pages_sizes_png_pages_by_the_phys_chunk(byte unit, uint x, uint y, double dpiX, double dpiY)
    {
        byte[] body = new byte[9];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body, x);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(4), y);
        body[8] = unit;
        byte[] png = PngSamples.WithChunk(PngSamples.Rgb(30, 20, alpha: false, interlaced: false), "pHYs", body);
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(png);

        Assert.Equal(30 * 72 / dpiX, document.Pages[first].MediaBox.Width, 6);
        Assert.Equal(20 * 72 / dpiY, document.Pages[first].MediaBox.Height, 6);
    }

    [Fact]
    public void Append_image_pages_makes_a_page_per_animation_frame()
    {
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(ImportTesting.File("webp-animated.webp"));
        document.AppendImagePages(ImportTesting.File("gif-animated.gif"));

        Assert.Equal(first + 9, document.Pages.Count);
        Assert.Equal(64, document.Pages[first].MediaBox.Width, 6);
        Assert.Equal(32, document.Pages[first + 4].MediaBox.Width, 6);
    }

    [Fact]
    public void Append_image_pages_applies_the_orientation_by_the_matrix()
    {
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(ImportTesting.File("bilevel-orientation6.tif"));

        PdfRectangle box = document.Pages[first].MediaBox;
        double width = 97 * 72 / 100.0;
        double height = 203 * 72 / 200.0;
        Assert.Equal(width, box.Width, 6);
        Assert.Equal(height, box.Height, 6);
        Assert.Contains("0 " + Invariant(-height) + " " + Invariant(width) + " 0 0 " + Invariant(height) + " cm", Content(document, first), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(3, 1, 0)]
    [InlineData(4, 0, 0)]
    public void Placement_puts_the_first_pixel_where_the_orientation_says(int orientation, double x, double y)
    {
        // The image's first pixel is the unit square's top-left corner (0, 1).
        XRay.Pdf.Graphics.Matrix matrix = PdfImagePageExtensions.Placement(orientation, 1, 1);

        Assert.Equal(x, matrix.C + matrix.E, 6);
        Assert.Equal(y, matrix.D + matrix.F, 6);
    }

    [Fact]
    public void Every_tiff_page_becomes_a_page_and_a_saved_file_reopens()
    {
        using PdfDocument document = PdfDocument.Create();
        int first = document.Pages.Count;

        document.AppendImagePages(ImportTesting.File("multipage.tif"));
        using var output = new MemoryStream();
        document.Save(output);
        using PdfDocument reopened = PdfDocument.Open(output.ToArray());

        Assert.Equal(first + 3, reopened.Pages.Count);
        Assert.Empty(reopened.Diagnostics);
    }

    private static string Invariant(double value) => value.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);

    private static string Content(PdfDocument document, int page)
    {
        CosObject contents = document.Resolve(document.Pages[page].Dictionary[new CosName("Contents")]);
        IEnumerable<CosObject> streams = contents is CosArray array ? array : [contents];
        return string.Concat(streams.Select(s => Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(s)).Span)));
    }
}
