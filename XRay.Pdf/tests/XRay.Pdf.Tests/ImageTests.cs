using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using XRay.Pdf.Internal;

namespace XRay.Pdf.Tests;

public class ImageTests
{
    private static byte[] OnePage(byte[] image, bool applyOrientation = false) => Samples.Write(pdf =>
    {
        PdfImage added = pdf.AddImage(image);
        pdf.AddPage(100, 100).DrawImage(added, new PdfBox(10, 20, 30, 40), applyOrientation);
    });

    [Fact]
    public void A_jpeg_is_carried_unchanged_and_placed_from_the_top()
    {
        byte[] jpeg = Samples.Jpeg();
        using var pdf = PdfDocument.Open(OnePage(jpeg));
        var image = Assert.Single(pdf.GetPage(1).GetImages());

        Assert.Equal(jpeg, image.RawBytes.ToArray());
        Assert.Equal((40, 30), (image.WidthInSamples, image.HeightInSamples));
        Assert.Equal((10, 40, 40, 80), (image.BoundingBox.Left, image.BoundingBox.Bottom, image.BoundingBox.Right, image.BoundingBox.Top));
    }

    [Fact]
    public void Cmyk_from_photoshop_is_inverted()
    {
        Assert.Contains("/DeviceCMYK /BitsPerComponent 8 /Decode [1 0 1 0 1 0 1 0]", Encoding.Latin1.GetString(OnePage(Samples.Jpeg(components: 4, adobe: true))));
        Assert.DoesNotContain("/Decode [", Encoding.Latin1.GetString(OnePage(Samples.Jpeg(components: 4))));
    }

    [Theory]
    [InlineData(0xC3, 8)] // lossless
    [InlineData(0xC9, 8)] // arithmetic coding
    [InlineData(0xC1, 12)]
    public void A_jpeg_that_a_pdf_cannot_carry_is_refused(byte frame, byte precision) =>
        Assert.Throws<PdfWriterException>(() => OnePage(Samples.Jpeg(frame: frame, precision: precision)));

    [Fact]
    public void Orientation_is_reported_and_applied_only_when_asked()
    {
        byte[] jpeg = Samples.Jpeg(orientation: 6);
        Samples.Write(pdf =>
        {
            Assert.Equal(6, pdf.AddImage(jpeg).Orientation);
            pdf.AddPage(1, 1);
        });

        Assert.Equal("1 0 0 1 0 0", Turn(OnePage(jpeg)));
        Assert.Equal("0 -1 1 0 0 1", Turn(OnePage(jpeg, applyOrientation: true)));

        static string Turn(byte[] file)
        {
            using var pdf = PdfDocument.Open(file);
            string content = Encoding.ASCII.GetString(pdf.GetPage(1).ContentOf());
            string[] parts = content.Split(" cm ");
            return parts.Length > 2 ? parts[1] : "1 0 0 1 0 0";
        }
    }

    [Fact]
    public void Interlaced_png_gives_the_same_pixels_as_plain()
    {
        const int width = 13, height = 11;
        static byte Sample(int x, int y, int channel) => (byte)(x * 17 + y * 5 + channel * 60);

        var plain = new List<byte>();
        for (int y = 0; y < height; y++)
        {
            plain.Add(0);
            for (int x = 0; x < width; x++) for (int c = 0; c < 3; c++) plain.Add(Sample(x, y, c));
        }

        var interlaced = new List<byte>();
        foreach (var (startX, startY, stepX, stepY) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
        {
            for (int y = startY; y < height; y += stepY)
            {
                interlaced.Add(0);
                for (int x = startX; x < width; x += stepX) for (int c = 0; c < 3; c++) interlaced.Add(Sample(x, y, c));
            }
        }

        var token = TestContext.Current.CancellationToken;
        byte[] expected = PngImage.Read(Samples.Png(width, height, 8, 2, [.. plain]), 1000).Decode(token);
        Assert.Equal(expected, PngImage.Read(Samples.Png(width, height, 8, 2, [.. interlaced], interlaced: true), 1000).Decode(token));
        Assert.Equal(Sample(12, 10, 2), expected[^1]);
    }

    [Fact]
    public void Every_png_filter_is_undone()
    {
        // Rows of 10, 20, 30, 40, each written with another filter.
        byte[] rows = [0, 10, 20, 30, 40, 1, 10, 10, 10, 10, 2, 0, 0, 0, 0, 3, 5, 5, 5, 5, 4, 0, 0, 0, 0];
        byte[] pixels = PngImage.Read(Samples.Png(4, 5, 8, 0, rows), 1000).Decode(TestContext.Current.CancellationToken);
        for (int y = 0; y < 5; y++) Assert.Equal([10, 20, 30, 40], pixels[(y * 4)..(y * 4 + 4)]);
    }

    [Fact]
    public void Transparency_becomes_a_soft_mask_and_opaque_images_have_none()
    {
        byte[] seeThrough = Samples.Png(2, 1, 8, 6, [0, 1, 2, 3, 128, 4, 5, 6, 255]), opaque = Samples.Png(2, 1, 8, 6, [0, 1, 2, 3, 255, 4, 5, 6, 255]);
        Assert.Contains("/SMask", Encoding.Latin1.GetString(OnePage(seeThrough)));
        Assert.DoesNotContain("/SMask", Encoding.Latin1.GetString(OnePage(opaque)));
        Assert.Contains("/SMask", Encoding.Latin1.GetString(OnePage(Samples.Png(8, 1, 1, 3, [0, 0b1010_1010], palette: [0, 0, 0, 255, 255, 255], transparency: [0]))));
        Assert.Contains("/Mask [7 7]", Encoding.Latin1.GetString(OnePage(Samples.Png(1, 1, 8, 0, [0, 7], transparency: [0, 7]))));
    }

    [Theory]
    [InlineData(PdfPixelFormat.Gray1, 6, "/DeviceGray /BitsPerComponent 1")]
    [InlineData(PdfPixelFormat.Gray8, 27, "/DeviceGray /BitsPerComponent 8")]
    [InlineData(PdfPixelFormat.Rgb24, 81, "/DeviceRGB /BitsPerComponent 8")]
    [InlineData(PdfPixelFormat.Rgba32, 108, "/DeviceRGB /BitsPerComponent 8")]
    [InlineData(PdfPixelFormat.Bgra32, 108, "/DeviceRGB /BitsPerComponent 8")]
    public void Pixels_can_be_added(PdfPixelFormat format, int bytes, string expected)
    {
        byte[] file = Samples.Write(pdf =>
        {
            PdfImage image = pdf.AddImage(Enumerable.Repeat((byte)255, bytes).ToArray(), 9, 3, format);
            pdf.AddPage(9, 3).DrawImage(image, new PdfBox(0, 0, 9, 3));
            Assert.Throws<ArgumentException>(() => pdf.AddImage(new byte[bytes - 1], 9, 3, format, TestContext.Current.CancellationToken));
        });
        Assert.Contains(expected, Encoding.Latin1.GetString(file));
    }

    [Fact]
    public void Blue_and_red_change_places()
    {
        byte[] file = Samples.Write(pdf => pdf.AddPage(1, 1).DrawImage(pdf.AddImage([1, 2, 3, 255], 1, 1, PdfPixelFormat.Bgra32), new PdfBox(0, 0, 1, 1)));
        using var read = PdfDocument.Open(file);
        Assert.True(read.GetPage(1).GetImages().Single().TryGetBytesAsMemory(out var pixels));
        Assert.Equal([3, 2, 1], pixels.ToArray());
    }

    [Fact]
    public void A_header_cannot_ask_for_unlimited_memory()
    {
        Assert.Throws<PdfWriterException>(() => OnePage(Samples.Png(2_000_000_000, 2_000_000_000, 8, 6, [0])));
        Assert.Throws<PdfWriterException>(() => Samples.Write(pdf => pdf.AddImage(Samples.Jpeg(200, 200)), new PdfWriterOptions { MaxImagePixels = 39_999 }));
    }

    [Fact]
    public void Damaged_images_end_in_a_file_or_in_the_packages_exception()
    {
        byte[][] images =
        [
            Samples.Jpeg(orientation: 3, adobe: true),
            Samples.Png(5, 5, 8, 6, new byte[105], interlaced: true),
            Samples.Png(9, 2, 2, 3, new byte[8], palette: [1, 2, 3, 4, 5, 6], transparency: [9]),
        ];
        var random = new Random(1);
        foreach (byte[] image in images)
        {
            for (int length = 0; length < image.Length; length++) Try(image[..length]);
            for (int i = 0; i < 3000; i++)
            {
                byte[] copy = [.. image];
                for (int change = 0; change < 3; change++) copy[random.Next(copy.Length)] = (byte)random.Next(256);
                Try(copy);
            }
        }

        static void Try(byte[] data)
        {
            try { Samples.Write(pdf => pdf.AddPage(9, 9).DrawImage(pdf.AddImage(data), new PdfBox(0, 0, 9, 9)), new PdfWriterOptions { MaxImagePixels = 1_000_000 }); }
            catch (PdfWriterException) { }
        }
    }
}

internal static class PageExtensions
{
    /// <summary>The page's content stream.</summary>
    public static byte[] ContentOf(this UglyToad.PdfPig.Content.Page page) =>
        Encoding.ASCII.GetBytes(string.Join('\n', page.Operations.Select(operation =>
        {
            using var stream = new MemoryStream();
            operation.Write(stream);
            return Encoding.ASCII.GetString(stream.ToArray()).Trim();
        })).Replace(" cm\n", " cm "));
}
