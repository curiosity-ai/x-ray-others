using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering.Icc;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests.Icc;

/// <summary>
/// Converting image rows through an ICC profile is a hot path and allocates nothing per row once the converter exists (CLAUDE.md
/// "Code conventions"; ISO 32000-2 §8.9.5.2 through §8.6.5.5). The build-breaking half; <c>IccConversionBenchmarks</c> measures.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class IccAllocationTests
{
    [Fact]
    public void Image_rows_convert_through_matrix_TRC_profiles_without_allocating()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("icc-rgb-matrix.pdf"), new PdfOptions().UseIccColorManagement());
        PdfColorSpace rgb = IccTesting.Space(document, "CS0");
        PdfColorSpace gray = IccTesting.Space(document, "CS2");
        PdfColorConverter[] converters =
        [
            document.GetColorConverter(rgb),
            document.GetColorConverter(gray),
            document.GetColorConverter(rgb, new ColorConversion { Target = DeviceColorModel.Cmyk }),
            document.GetColorConverter(rgb, new ColorConversion { Intent = RenderingIntent.AbsoluteColorimetric }),
        ];
        byte[] row = new byte[4096 * 3];
        byte[] pixels = new byte[4096 * 4];
        float[] components = new float[256 * 3];
        float[] colors = new float[256 * 4];
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = (byte)(i * 7);
        }

        long allocated = Allocations.Measure(Run);

        Assert.Equal(0, allocated);

        void Run()
        {
            foreach (PdfColorConverter converter in converters)
            {
                converter.Convert(row, pixels, 4096 / converter.InputCount);
                converter.Convert(components, colors, 256 / converter.InputCount);
            }
        }
    }

    [Fact]
    public void Image_rows_convert_through_lookup_tables_without_allocating()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("icc-lut.pdf"), new PdfOptions().UseIccColorManagement());
        PdfColorConverter[] converters =
        [
            .. new[] { "CS0", "CS1", "CS2", "CS3", "CS4" }.Select(resource => document.GetColorConverter(IccTesting.Space(document, resource))),
            document.GetColorConverter(IccTesting.Space(document, "CS1"), new ColorConversion { Target = DeviceColorModel.Cmyk }),
            document.GetColorConverter(IccTesting.Space(document, "CS1"), new ColorConversion { Intent = RenderingIntent.AbsoluteColorimetric }),
        ];
        byte[] row = new byte[4096 * 4];
        byte[] pixels = new byte[4096 * 4];
        float[] components = new float[256 * 4];
        float[] colors = new float[256 * 4];
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = (byte)(i * 7);
            components[i % components.Length] = (i % 13) / 12f;
        }

        long allocated = Allocations.Measure(Run);

        Assert.Equal(0, allocated);

        void Run()
        {
            foreach (PdfColorConverter converter in converters)
            {
                converter.Convert(row, pixels, 4096);
                converter.Convert(components, colors, 256);
            }
        }
    }

    [Fact]
    public void Image_rows_convert_through_an_output_intent_with_black_point_compensation_without_allocating()
    {
        // Issue 119 upstream: DeviceCMYK through the output intent's profile to sRGB, every intent, compensated and not; and ICCBased RGB to
        // the output intent's CMYK device through its BToA tables.
        using PdfDocument document = PdfDocument.Open(Corpus.Path("output-intent-cmyk.pdf"), new PdfOptions().UseIccColorManagement());
        PdfOutputIntent intent = document.OutputIntents[0];
        PdfColorSpace rgb = document.GetColorSpace(IccProfiles.Space(IccProfiles.Rgb(), 3));
        PdfColorConverter[] converters =
        [
            .. Enum.GetValues<RenderingIntent>().Select(r => document.GetColorConverter(
                PdfDeviceCmykColorSpace.Instance, new ColorConversion { Intent = r, OutputIntent = intent })),
            document.GetColorConverter(PdfDeviceCmykColorSpace.Instance, new ColorConversion { BlackPointCompensation = BlackPointCompensation.Off, OutputIntent = intent }),
            document.GetColorConverter(rgb, new ColorConversion { Target = DeviceColorModel.Cmyk, OutputIntent = intent }),
        ];
        byte[] row = new byte[4096 * 4];
        byte[] pixels = new byte[4096 * 4];
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = (byte)(i * 7);
        }

        long allocated = Allocations.Measure(Run);

        Assert.Equal(0, allocated);

        void Run()
        {
            foreach (PdfColorConverter converter in converters)
            {
                converter.Convert(row, pixels, 4096 / converter.InputCount);
            }
        }
    }

    [Fact]
    public void Image_rows_convert_through_processing_elements_without_allocating()
    {
        // Issue 522 upstream: the DToB tags of the three profiles of tests/XRay.Pdf.Fuzz/Seeds/icc-profile (curve sets with formula and
        // sampled segments, matrices, three- and four-input CLUTs), to RGB and CMYK and under each intent; and sRGB to the RGB and
        // CMYK profiles through their BToD tags, the ICC-absolute BToD3 included.
        using PdfDocument document = PdfDocument.Create(new PdfOptions().UseIccColorManagement());
        byte[] rgbData = Seed("mpe-rgb.icc");
        byte[] cmykData = Seed("mpe-cmyk.icc");
        PdfColorSpace rgb = document.GetColorSpace(IccProfiles.Space(rgbData, 3));
        PdfColorSpace cmyk = document.GetColorSpace(IccProfiles.Space(cmykData, 4));
        PdfColorSpace gray = document.GetColorSpace(IccProfiles.Space(Seed("mpe-gray.icc"), 1));
        PdfColorConverter[] converters =
        [
            .. Enum.GetValues<RenderingIntent>().Select(intent => document.GetColorConverter(rgb, new ColorConversion { Intent = intent })),
            document.GetColorConverter(rgb, new ColorConversion { Target = DeviceColorModel.Cmyk }),
            document.GetColorConverter(cmyk),
            document.GetColorConverter(cmyk, new ColorConversion { Intent = RenderingIntent.AbsoluteColorimetric }),
            document.GetColorConverter(gray),
        ];
        Assert.True(IccProfile.TryParse(rgbData, out IccProfile? rgbProfile, out _));
        Assert.True(IccProfile.TryParse(cmykData, out IccProfile? cmykProfile, out _));
        IccTransform[] transforms =
        [
            IccTransform.Create(IccProfile.Srgb, rgbProfile, RenderingIntent.Perceptual, blackPointCompensation: true),
            IccTransform.Create(IccProfile.Srgb, rgbProfile, RenderingIntent.AbsoluteColorimetric, blackPointCompensation: false),
            IccTransform.Create(IccProfile.Srgb, cmykProfile, RenderingIntent.RelativeColorimetric, blackPointCompensation: true),
            IccTransform.Create(cmykProfile, rgbProfile, RenderingIntent.RelativeColorimetric, blackPointCompensation: false),
        ];
        Assert.Empty(document.Diagnostics);
        byte[] row = new byte[4096 * 4];
        byte[] pixels = new byte[4096 * 4];
        float[] components = new float[256 * 4];
        float[] colors = new float[256 * 4];
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = (byte)(i * 7);
            components[i % components.Length] = (i % 13) / 12f;
        }

        long allocated = Allocations.Measure(Run);

        Assert.Equal(0, allocated);

        void Run()
        {
            foreach (PdfColorConverter converter in converters)
            {
                converter.Convert(row, pixels, 4096);
                converter.Convert(components, colors, 256);
            }

            foreach (IccTransform transform in transforms)
            {
                transform.Convert(components, colors, 256);
            }
        }
    }

    private static byte[] Seed(string file) => File.ReadAllBytes(Path.Combine(CorpusLocator.CorpusDirectory, "fuzz-findings", "icc-profile", file));
}
