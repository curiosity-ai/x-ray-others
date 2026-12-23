using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// A large upright image is converted to pixels a band of rows at a time (<see cref="ImageBand"/>), and drawn exactly as when it is
/// converted whole, which a rasterizer that shares its converted images still does. ISO 32000-2 §8.9.5.
/// </summary>
public sealed class LargeImageBandTests
{
    private const int Width = 1200;
    private const int Height = 1000;

    public static TheoryData<string, string> Draws => new()
    {
        { "500 0 0 400 50 50 cm", "" },
        { "500 0 0 -400 50 450 cm", "" },
        { "-500 0 0 400 550 50 cm", "" },
        { "500 0 60 400 20 50 cm", "" },
        { "3000 0 0 2500 -900 -800 cm", "" },
        { "3000 0 0 -2500 -900 1700 cm", "/Interpolate true" },
        { "500 0 0 400 50 50 cm", "/SMask 6 0 R" },
        { "3000 0 0 2500 -900 -800 cm", "/SMask 6 0 R" },
        { "0 500 -400 0 450 50 cm", "" }, // turned: not banded
    };

    [Theory]
    [MemberData(nameof(Draws))]
    public void A_large_image_is_drawn_by_bands_as_it_is_drawn_whole(string transform, string entries)
    {
        using PdfDocument document = Open($"q {transform} /Im1 Do Q", entries);

        Assert.Equal(Render(document, whole: true, out _), Render(document, whole: false, out _));
    }

    [Fact]
    public void An_image_drawn_again_and_again_is_drawn_the_same_each_time()
    {
        // More often than bands pay off, so the image is converted whole on the way; turned about to go up its rows as well as down.
        var content = new StringBuilder();
        for (int i = 0; i < 8; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"q 120 0 0 {(i % 2 == 0 ? 90 : -90)} {10 + (i * 60)} {100 + (i * 60)} cm /Im1 Do Q\n");
        }

        using PdfDocument document = Open(content.ToString(), "");

        Assert.Equal(Render(document, whole: true, out _), Render(document, whole: false, out _));
    }

    [Fact]
    public void Drawing_a_large_image_takes_no_buffer_of_its_size()
    {
        using PdfDocument document = Open("q 500 0 0 400 50 50 cm /Im1 Do Q", "");

        Render(document, whole: false, out long allocated);

        // 4.8 MB of pixels when converted whole; 1 MB for a band.
        Assert.InRange(allocated, 0, 3 << 20);
    }

    private static PdfDocument Open(string content, string entries)
    {
        var random = new Random(7);
        byte[] color = new byte[Width * Height * 3];
        byte[] mask = new byte[Width * Height];
        random.NextBytes(color);
        random.NextBytes(mask);
        return PdfDocument.Open(ContentSamples.OnePage(
            Encoding.ASCII.GetBytes(content),
            "/XObject << /Im1 5 0 R >>",
            ContentSamples.Stream(Encoding.Latin1.GetString(color), $"/Type /XObject /Subtype /Image /Width {Width} /Height {Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 {entries}"),
            ContentSamples.Stream(Encoding.Latin1.GetString(mask), $"/Type /XObject /Subtype /Image /Width {Width} /Height {Height} /ColorSpace /DeviceGray /BitsPerComponent 8")));
    }

    private static byte[] Render(PdfDocument document, bool whole, out long allocated)
    {
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList(DisplayLayers.Content);
        RenderOptions options = new RenderOptions().WithDpi(72);
        PixelSize size = options.GetPixelSize(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer { ShareConvertedImages = whole };
        long before = GC.GetAllocatedBytesForCurrentThread();
        rasterizer.Render(list, bitmap, options.GetDeviceTransform(page));
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return bitmap.Pixels.ToArray();
    }
}
