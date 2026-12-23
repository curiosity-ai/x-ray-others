using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Recoloring;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Colors;

/// <summary>
/// Converting an image's samples for <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/> is a hot
/// path: a warm recolorer allocates nothing per pixel, row or image. The build-breaking half of
/// <c>ImageRecolorBenchmarks</c>.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class ImageRecolorAllocationTests
{
    [Theory]
    [InlineData(DeviceColorModel.Gray, 8)]
    [InlineData(DeviceColorModel.Gray, 16)]
    [InlineData(DeviceColorModel.Cmyk, 8)]
    [InlineData(DeviceColorModel.Cmyk, 16)]
    [InlineData(DeviceColorModel.Rgb, 4)]
    public void Recoloring_an_image_allocates_nothing_once_warm(DeviceColorModel model, int bits)
    {
        const int size = 64;
        using PdfDocument document = PdfDocument.Create();
        byte[] samples = new byte[(int)new PdfImageLayout(size, size, PdfDeviceCmykColorSpace.Instance, bits).Stride(4) * size];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i * 13);
        }

        PdfImage image = document.CreateImage(samples, new PdfImageLayout(size, size, PdfDeviceCmykColorSpace.Instance, bits), PdfImageCompression.Flate);
        using DecodedImage decoded = image.Decode()!;
        ImageDecodeMap map = image.CreateDecodeMap(decoded);
        var target = new ColorTarget(document, model, new PdfColorConversionOptions());
        PdfColorConverter converter = target.GetConverter(PdfDeviceCmykColorSpace.Instance, PdfDefaultColorSpaces.None, null);
        using var recolorer = new ImageRecolorer();
        byte[] output = new byte[size * size * target.Components];

        long allocated = Allocations.Measure(() => recolorer.Recolor(decoded, map, defaultDecode: true, converter, target, output));

        Assert.Equal(0, allocated);
        Assert.Contains(output, static value => value is not 0 and not 255);
    }
}
