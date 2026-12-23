using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Recoloring;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Colors;

/// <summary>
/// Images whose pixels have at most 8 bits are recolored through a table of their few colors (fuzz run 49326226119, color-convert:
/// a 5100 x 6600 1-bit scan converted to RGB color by color took over 10 s instrumented). The table must give every pixel exactly
/// what converting it alone gives, through the Decode mapping (ISO 32000-2 §8.9.5.2) and the target's conversion, for pixels that
/// fill a byte (1, 2, 4 and 8 bits) and pixels that straddle bytes (3 and 6), and a warm recolorer still allocates nothing.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class ImageRecolorLookupTests
{
    public static TheoryData<string, int, DeviceColorModel, bool> Cases => new()
    {
        { "Gray", 1, DeviceColorModel.Rgb, false },
        { "Gray", 1, DeviceColorModel.Cmyk, true },
        { "Gray", 2, DeviceColorModel.Cmyk, true },
        { "Gray", 4, DeviceColorModel.Gray, false },
        { "Gray", 8, DeviceColorModel.Rgb, true },
        { "Cmyk", 1, DeviceColorModel.Rgb, false },
        { "Cmyk", 2, DeviceColorModel.Gray, true },
        { "Rgb", 1, DeviceColorModel.Cmyk, false },
        { "Rgb", 2, DeviceColorModel.Gray, true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_pixel_gets_the_color_it_converts_to_alone(string spaceName, int bits, DeviceColorModel model, bool inverted)
    {
        const int width = 37;
        const int height = 29;
        PdfColorSpace space = spaceName switch
        {
            "Gray" => PdfDeviceGrayColorSpace.Instance,
            "Rgb" => PdfDeviceRgbColorSpace.Instance,
            _ => PdfDeviceCmykColorSpace.Instance,
        };
        int components = space.ComponentCount;
        using PdfDocument document = PdfDocument.Create();
        var layout = new PdfImageLayout(width, height, space, bits);
        int stride = (int)(((width * components * bits) + 7) / 8);
        byte[] samples = new byte[stride * height];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)((i * 151) ^ (i >> 3));
        }

        PdfImage image = document.CreateImage(samples, layout, PdfImageCompression.Flate);
        using DecodedImage decoded = image.Decode()!;
        double[] decode = new double[2 * components];
        for (int c = 0; c < components; c++)
        {
            decode[2 * c] = inverted ? 1 : 0;
            decode[(2 * c) + 1] = inverted ? 0 : 1;
        }

        ImageDecodeMap map = ImageDecodeMap.Create(decode, components, bits);
        var target = new ColorTarget(document, model, new PdfColorConversionOptions());
        PdfColorConverter converter = target.GetConverter(space, PdfDefaultColorSpaces.None, null);
        using var recolorer = new ImageRecolorer();
        byte[] output = new byte[width * height * target.Components];

        recolorer.Recolor(decoded, map, defaultDecode: !inverted, converter, target, output);

        float[] values = new float[components];
        float[] color = new float[4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < components; c++)
                {
                    int bit = (((x * components) + c) * bits) + (y * stride * 8);
                    int raw = 0;
                    for (int b = 0; b < bits; b++, bit++)
                    {
                        raw = (raw << 1) | ((samples[bit >> 3] >> (7 - (bit & 7))) & 1);
                    }

                    values[c] = map.Map(c, raw);
                }

                target.Convert(converter, values, color);
                for (int o = 0; o < target.Components; o++)
                {
                    byte expected = (byte)Math.Clamp((int)MathF.Round(color[o] * 255f), 0, 255);
                    Assert.True(
                        expected == output[(((y * width) + x) * target.Components) + o],
                        $"Pixel ({x}, {y}) component {o}: expected {expected}, got {output[(((y * width) + x) * target.Components) + o]}.");
                }
            }
        }

        long allocated = Allocations.Measure(() => recolorer.Recolor(decoded, map, defaultDecode: !inverted, converter, target, output));
        Assert.Equal(0, allocated);
    }
}
