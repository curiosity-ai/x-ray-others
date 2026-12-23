using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Reviewed renders of corpus pages after <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/>,
/// at 72 DPI, compared pixel for pixel (<see cref="PngSnapshots"/>): what a converted file looks like, in each target.
/// </summary>
public sealed class ColorConversionSnapshotTests
{
    [Theory]
    [InlineData("color-operators.pdf", DeviceColorModel.Cmyk)]
    [InlineData("colorspace-families.pdf", DeviceColorModel.Gray)]
    [InlineData("shading-type6-coons.pdf", DeviceColorModel.Cmyk)]
    [InlineData("transparency-soft-masks.pdf", DeviceColorModel.Gray)]
    [InlineData("dct-cmyk.pdf", DeviceColorModel.Rgb)]
    public async Task A_converted_page_matches_its_reviewed_snapshot(string fileName, DeviceColorModel target)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes(fileName), TestContext.Current.CancellationToken);
        document.ConvertColors(target);
        using PdfDocument converted = ColorConversionParityTests.Reopen(document);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(converted.Pages[0]);
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        await Verify(png, "png").UseParameters(Path.GetFileNameWithoutExtension(fileName), target);
    }
}
