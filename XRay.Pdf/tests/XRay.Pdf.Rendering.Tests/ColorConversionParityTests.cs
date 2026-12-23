using XRay.Pdf.GoldenImages;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/> keeps pages looking the same: converted to
/// RGB, a page renders within 2 levels per channel of the original; converted to gray, within 2 levels of the original seen through
/// the grayscale filter (<see cref="ColorFilter.Grayscale"/>). Software rasterizer, 72 DPI.
/// </summary>
public sealed class ColorConversionParityTests
{
    public static TheoryData<string> Files { get; } =
    [
        "color-operators.pdf",
        "colorspace-families.pdf",
        "default-colorspaces.pdf",
        "dct-cmyk.pdf",
        "shading-type2-axial.pdf",
        "shading-type6-coons.pdf",
        "pattern-tiling-uncolored.pdf",
        "transparency-soft-masks.pdf",
        "separation-special.pdf",
    ];

    [Theory]
    [MemberData(nameof(Files))]
    public void Converted_to_rgb_a_page_renders_within_two_levels_of_the_original(string file)
    {
        using PdfDocument original = GoldenCorpus.Open(file);
        using PdfDocument converted = GoldenCorpus.Open(file);
        converted.ConvertColors(DeviceColorModel.Rgb, new PdfColorConversionOptions().WithConvertSpotColors(true));
        using PdfDocument reopened = Reopen(converted);
        using var rasterizer = new SoftwareRasterizer();
        for (int page = 0; page < original.Pages.Count; page++)
        {
            using Bitmap expected = rasterizer.Render(original.Pages[page]);
            using Bitmap actual = rasterizer.Render(reopened.Pages[page]);
            AssertWithin(expected, actual, 2, file, page);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Converted_to_gray_a_page_renders_within_two_levels_of_the_grayscale_filter(string file)
    {
        using PdfDocument original = GoldenCorpus.Open(file);
        using PdfDocument converted = GoldenCorpus.Open(file);
        converted.ConvertColors(DeviceColorModel.Gray, new PdfColorConversionOptions().WithConvertSpotColors(true));
        using PdfDocument reopened = Reopen(converted);
        using var rasterizer = new SoftwareRasterizer();
        for (int page = 0; page < original.Pages.Count; page++)
        {
            using Bitmap expected = rasterizer.Render(original.Pages[page], new RenderOptions().WithColorFilter(ColorFilter.Grayscale));
            using Bitmap actual = rasterizer.Render(reopened.Pages[page]);
            AssertWithin(expected, actual, 2, file, page);
        }
    }

    /// <summary>Saves and opens the converted document again, so what is rendered is what a file holds.</summary>
    internal static PdfDocument Reopen(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    internal static void AssertWithin(Bitmap expected, Bitmap actual, int tolerance, string file, int page)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        int worst = 0;
        (int X, int Y) at = default;
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Rgba e = expected.At(x, y);
                Rgba a = actual.At(x, y);
                int difference = Math.Max(Math.Max(Math.Abs(e.R - a.R), Math.Abs(e.G - a.G)), Math.Max(Math.Abs(e.B - a.B), Math.Abs(e.A - a.A)));
                if (difference > worst)
                {
                    worst = difference;
                    at = (x, y);
                }
            }
        }

        Assert.True(worst <= tolerance, $"{file} page {page}: a channel differs by {worst} at ({at.X}, {at.Y}): {expected.At(at.X, at.Y)} became {actual.At(at.X, at.Y)}.");
    }
}
