using XRay.Pdf.GoldenImages;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The grayscale preview (<see cref="ColorFilter.Grayscale"/>): every rendered pixel, images included, becomes its luma
/// Y = 0.30 R + 0.59 G + 0.11 B, after compositing, without changing the display list.
/// </summary>
public sealed class ColorFilterGrayscaleTests
{
    [Theory]
    [InlineData("color-operators.pdf")]
    [InlineData("image-smask.pdf")]
    [InlineData("paths-fill-rules.pdf")]
    public void Every_pixel_images_included_is_the_unfiltered_pixel_mapped_to_its_luma(string file)
    {
        using PdfDocument document = GoldenCorpus.Open(file);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap color = rasterizer.Render(document.Pages[0]);
        using Bitmap gray = rasterizer.Render(document.Pages[0], new RenderOptions().WithColorFilter(ColorFilter.Grayscale));

        for (int y = 0; y < color.Height; y++)
        {
            for (int x = 0; x < color.Width; x++)
            {
                Assert.Equal(Luma(color.At(x, y)), gray.At(x, y));
            }
        }
    }

    [Fact]
    public void Images_are_filtered_too_and_the_paper_stays_white()
    {
        using PdfDocument document = PdfDocument.Open(ColorFilterRenderingTests.MixedPage());
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap gray = rasterizer.Render(document.Pages[0], new RenderOptions().WithColorFilter(ColorFilter.Grayscale));

        Assert.Equal(new Rgba(255, 255, 255, 255), gray.At(550, 100)); // the paper
        Assert.Equal(new Rgba(81, 81, 81, 255), gray.At(320, 400)); // the image's (200, 30, 30) sample
        Assert.Equal(new Rgba(77, 77, 77, 255), gray.At(150, 742)); // pure red: 77 of 256 of 255
        Assert.Equal(new Rgba(14, 14, 14, 255), gray.At(50, 742)); // dark blue (0, 0, 128): 0.11 of 128
    }

    [Fact]
    public void Transparent_pixels_keep_their_alpha_and_luma_never_exceeds_it()
    {
        using PdfDocument document = PdfDocument.Open(ColorFilterRenderingTests.MixedPage());
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap gray = rasterizer.Render(document.Pages[0], new RenderOptions().WithTransparentBackground(true).WithColorFilter(ColorFilter.Grayscale));

        Assert.Equal(0, gray.At(550, 100).A);
        for (int i = 0; i < gray.Pixels.Length; i += 4)
        {
            Assert.True(gray.Pixels[i] <= gray.Pixels[i + 3]);
        }
    }

    [Fact]
    public void A_cached_display_list_drawn_with_the_filter_equals_the_filtered_page_render()
    {
        using PdfDocument document = PdfDocument.Open(ColorFilterRenderingTests.MixedPage());
        PdfPage page = document.Pages[0];
        var options = new RenderOptions();
        DisplayList list = page.CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap expected = rasterizer.Render(page, new RenderOptions().WithColorFilter(ColorFilter.Grayscale));
        PixelSize size = options.GetPixelSize(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        bitmap.Pixels.Fill(byte.MaxValue);

        rasterizer.ColorFilter = ColorFilter.Grayscale;
        rasterizer.Render(list, bitmap, options.GetDeviceTransform(page));

        Assert.Equal(expected.Pixels.ToArray(), bitmap.Pixels.ToArray());
    }

    /// <summary>The luma of a premultiplied pixel in 8-bit fixed point: (77 R + 151 G + 28 B + 128) / 256.</summary>
    internal static Rgba Luma(Rgba pixel)
    {
        byte y = (byte)(((77 * pixel.R) + (151 * pixel.G) + (28 * pixel.B) + 128) >> 8);
        return new Rgba(y, y, y, pixel.A);
    }
}
