using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The color filter runs inside the rasterizer's hot path (spec #33 viewer capability 9): a warm dark-mode or grayscale render, images and their
/// covered area included, allocates nothing per pixel, row or image.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class ColorFilterAllocationTests
{
    [Theory]
    [InlineData("paths", ColorFilter.DarkMode)]
    [InlineData("images", ColorFilter.DarkMode)]
    [InlineData("paths", ColorFilter.Grayscale)]
    [InlineData("images", ColorFilter.Grayscale)]
    public void A_filtered_render_allocates_nothing_once_warm(string content, ColorFilter filter)
    {
        using PdfDocument document = PdfDocument.Open(content == "paths"
            ? ContentSamples.OnePage(ContentSamples.PathHeavy(64 * 1024))
            : ContentSamples.ImageHeavy());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions();
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer { ColorFilter = filter };
        Action render = () =>
        {
            bitmap.Pixels.Fill(byte.MaxValue);
            rasterizer.Render(list, bitmap, device);
        };

        long allocated = Allocations.Measure(render, warmUpCalls: 5);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value is not 0 and not 255);
    }
}
