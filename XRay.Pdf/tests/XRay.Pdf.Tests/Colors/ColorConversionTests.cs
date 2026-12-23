using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using static XRay.Pdf.Tests.Colors.ColorTesting;

namespace XRay.Pdf.Tests.Colors;

/// <summary>
/// Conversion to device colours through <see cref="PdfColorConverter"/> and the managed colour management: the device formulas of
/// ISO 32000-2 §10.4.2 (with the clause's own example), the CIE-based spaces of §8.6.5 against sRGB reference values, and the
/// special spaces of §8.6.6.
/// </summary>
public sealed class ColorConversionTests
{
    /// <summary>The sRGB (IEC 61966-2-1) primaries as a CalRGB Matrix with the D65 white: linear CalRGB values are linear sRGB.</summary>
    private const string SrgbCalRgb = "[/CalRGB << /WhitePoint [0.95047 1 1.08883] /Matrix [0.4124564 0.2126729 0.0193339 0.3575761 0.7151522 0.1191920 0.1804375 0.0721750 0.9503041] >>]";

    /// <summary>sRGB encoding of linear 0.5 (IEC 61966-2-1: 1.055 × 0.5^(1/2.4) − 0.055).</summary>
    private const float HalfLinear = 0.7353570f;

    [Fact]
    public void Gray_and_RGB_convert_by_the_formulas_of_10_4_2_2()
    {
        using PdfDocument document = PdfDocument.Create();
        float[] gray = new float[1];

        Near([0.4f, 0.4f, 0.4f], document.Rgb(PdfDeviceGrayColorSpace.Instance, 0.4f));
        document.GetColorConverter(PdfDeviceRgbColorSpace.Instance, new ColorConversion { Target = DeviceColorModel.Gray }).Convert([0.2f, 0.7f, 0.4f], gray);
        Near([0.517f], gray);
    }

    [Fact]
    public void RGB_to_CMYK_follows_the_example_of_10_4_2_3_before_black_generation_and_undercolour_removal()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFunction zero = document.GetFunction(Cos("<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1 >>"))!;
        float[] cmyk = new float[4];

        var none = new ColorConversion { Target = DeviceColorModel.Cmyk, BlackGeneration = zero, UndercolorRemoval = zero };
        document.GetColorConverter(PdfDeviceRgbColorSpace.Instance, none).Convert([0.2f, 0.7f, 0.4f], cmyk);
        Near([0.8f, 0.3f, 0.6f, 0f], cmyk);

        // Without BG and UCR in the graphics state, X-Ray.Pdf removes all of the undercolour and replaces it by black.
        document.GetColorConverter(PdfDeviceRgbColorSpace.Instance, new ColorConversion { Target = DeviceColorModel.Cmyk }).Convert([0.2f, 0.7f, 0.4f], cmyk);
        Near([0.5f, 0f, 0.3f, 0.3f], cmyk);
    }

    [Fact]
    public void Gray_and_CMYK_convert_by_the_formulas_of_10_4_2_4()
    {
        using PdfDocument document = PdfDocument.Open(Page("<< >>", string.Empty), new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));
        float[] cmyk = new float[4];
        float[] gray = new float[1];

        document.GetColorConverter(PdfDeviceGrayColorSpace.Instance, new ColorConversion { Target = DeviceColorModel.Cmyk }).Convert([0.25f], cmyk);
        Near([0f, 0f, 0f, 0.75f], cmyk);
        document.GetColorConverter(PdfDeviceCmykColorSpace.Instance, new ColorConversion { Target = DeviceColorModel.Gray }).Convert([0.2f, 0.3f, 0.4f, 0.5f], gray);
        Near([0.219f], gray);
    }

    [Fact]
    public void Classic_CMYK_to_RGB_is_the_formula_of_10_4_2_5()
    {
        using PdfDocument document = PdfDocument.Open(Page("<< >>", string.Empty), new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));

        Near([0f, 1f, 1f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 1, 0, 0, 0));
        Near([0.3f, 0.2f, 0.1f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 0.2f, 0.3f, 0.4f, 0.5f));
        Near([0f, 0f, 0f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 0, 0, 0, 1));
    }

    [Fact]
    public void The_default_CMYK_conversion_approximates_SWOP_printing()
    {
        using PdfDocument document = PdfDocument.Create();

        // Paper stays exactly white; process cyan is the (0, 0.68, 0.94) viewers show, not the formula's (0, 1, 1); solid black is
        // the SWOP black measured in CGATS TR 001 (L* 24, about 54/255), as no black point compensation is applied.
        Near([1f, 1f, 1f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 0, 0, 0, 0), 0);
        Near([0f, 0.68f, 0.94f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 1, 0, 0, 0), 0.03);
        Near([0.21f, 0.21f, 0.21f], document.Rgb(PdfDeviceCmykColorSpace.Instance, 0, 0, 0, 1), 0.03);
    }

    [Fact]
    public void CalRGB_with_the_sRGB_primaries_and_gamma_1_reproduces_sRGB()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace space = document.GetColorSpace(Cos(SrgbCalRgb));

        Near([1f, 1f, 1f], document.Rgb(space, 1, 1, 1), 2e-3);
        Near([HalfLinear, 0f, 0f], document.Rgb(space, 0.5f, 0, 0), 2e-3);
        Near([HalfLinear, HalfLinear, HalfLinear], document.Rgb(space, 0.5f, 0.5f, 0.5f), 2e-3);
    }

    [Fact]
    public void CalGray_maps_Y_to_sRGB_gray()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace space = document.GetColorSpace(Cos("[/CalGray << /WhitePoint [0.95047 1 1.08883] /Gamma 2 >>]"));

        Near([HalfLinear, HalfLinear, HalfLinear], document.Rgb(space, MathF.Sqrt(0.5f)), 2e-3);
        Near([0f, 0f, 0f], document.Rgb(space, 0));
    }

    [Fact]
    public void Lab_with_a_D50_white_is_adapted_to_the_sRGB_white()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace space = document.GetColorSpace(Cos("[/Lab << /WhitePoint [0.9642 1 0.8249] >>]"));

        // L* 50 is Y 0.1842, sRGB 119/255 (CIE 15 and IEC 61966-2-1).
        Near([1f, 1f, 1f], document.Rgb(space, 100, 0, 0), 2e-3);
        Near([0.4663f, 0.4663f, 0.4663f], document.Rgb(space, 50, 0, 0), 2e-3);
        Near([0f, 0f, 0f], document.Rgb(space, 0, 0, 0), 2e-3);

        // Absolute colorimetric keeps the D50 white's colour: warmer than the sRGB white.
        float[] absolute = new float[3];
        document.GetColorConverter(space, new ColorConversion { Intent = RenderingIntent.AbsoluteColorimetric }).Convert([100f, 0, 0], absolute);
        Assert.True(absolute[2] < absolute[0] - 0.05, $"Expected a warm white, got [{string.Join(", ", absolute)}].");
    }

    /// <summary>
    /// A CalGray BlackPoint (here 0.7, as in pdf.js's calgray.pdf) neither clips the values below it to black nor darkens the rest:
    /// with the equal-energy white and gamma 1, A is the luminance, so each value is the sRGB encoding of A (IEC 61966-2-1), with
    /// black point compensation on, off or left to the processor.
    /// </summary>
    [Theory]
    [InlineData(BlackPointCompensation.Default)]
    [InlineData(BlackPointCompensation.On)]
    [InlineData(BlackPointCompensation.Off)]
    public void A_CalGray_BlackPoint_keeps_the_tonal_ramp_on_both_sides_of_it(BlackPointCompensation compensation)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace space = document.GetColorSpace(Cos("[/CalGray << /WhitePoint [1 1 1] /BlackPoint [0.7 0.7 0.7] >>]"));
        PdfColorConverter converter = document.GetColorConverter(space, new ColorConversion { BlackPointCompensation = compensation });

        (float A, float Srgb)[] ramp = [(0f, 0f), (0.01f, 0.0999f), (0.35f, 0.6262f), (0.69f, 0.8489f), (0.7f, 0.8543f), (0.71f, 0.8597f), (1f, 1f)];
        foreach ((float a, float srgb) in ramp)
        {
            Near([srgb, srgb, srgb], converter.ConvertOne(a), 2e-3);
        }
    }

    [Fact]
    public void An_ICC_Lab_profile_converts_as_Lab_and_another_profile_through_its_alternate()
    {
        using PdfDocument document = PdfDocument.Open(Page(
            "<< >>",
            string.Empty,
            IccProfiles.Stream(IccProfiles.Header("spac", "Lab "), "/N 3 /Alternate /DeviceRGB"),
            IccProfiles.Stream(IccProfiles.Header("mntr", "RGB "), "/N 3 /Alternate " + SrgbCalRgb + " /Range [0 1 0 1 0 0.5]")));
        PdfColorSpace lab = document.GetColorSpace(Cos("[/ICCBased 5 0 R]"));
        PdfColorSpace rgb = document.GetColorSpace(Cos("[/ICCBased 6 0 R]"));

        Near([0.4663f, 0.4663f, 0.4663f], document.Rgb(lab, 50, 0, 0), 2e-3);
        Near([HalfLinear, 0f, HalfLinear], document.Rgb(rgb, 0.5f, 0f, 1f), 2e-3);
    }

    [Fact]
    public void Eight_bit_samples_of_an_ICCBased_space_with_a_device_alternate_convert_as_their_components_do()
    {
        // With 0..1 ranges and the alternate in the target model, the samples are copied; a narrower range still clips.
        using PdfDocument document = PdfDocument.Open(Page(
            "<< >>",
            string.Empty,
            IccProfiles.Stream(IccProfiles.Header("mntr", "RGB "), "/N 3 /Alternate /DeviceRGB"),
            IccProfiles.Stream(IccProfiles.Header("mntr", "RGB "), "/N 3 /Alternate /DeviceRGB /Range [0 1 0 1 0 0.5]")));
        foreach ((string reference, double blue) in (ReadOnlySpan<(string, double)>)[("[/ICCBased 5 0 R]", 1), ("[/ICCBased 6 0 R]", 0.5)])
        {
            PdfColorConverter converter = document.GetColorConverter(document.GetColorSpace(Cos(reference)));
            byte[] samples = new byte[3 * 256];
            float[] components = new float[3 * 256];
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = (byte)((i / 3) + (85 * (i % 3)));
                components[i] = (float)(samples[i] * (i % 3 == 2 ? blue : 1) / 255);
            }

            byte[] bytes = new byte[samples.Length];
            float[] colors = new float[samples.Length];
            converter.Convert(samples, bytes, 256);
            converter.Convert(components, colors, 256);

            Assert.Equal(colors.Select(static value => (byte)((Math.Clamp((double)value, 0, 1) * 255) + 0.5)), bytes);
        }
    }

    [Fact]
    public void Indexed_colours_come_from_the_table_scaled_to_the_base_ranges()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace rgb = document.GetColorSpace(Cos("[/Indexed /DeviceRGB 1 <FF0000 0000FF>]"));
        PdfColorSpace lab = document.GetColorSpace(Cos("[/Indexed [/Lab << /WhitePoint [0.9642 1 0.8249] >>] 0 <FF8080>]"));
        byte[] bytes = new byte[6];

        Near([0f, 0f, 1f], document.Rgb(rgb, 1));
        Near([0f, 0f, 1f], document.Rgb(rgb, 7.6f));
        Near([1f, 0f, 0f], document.Rgb(rgb, 0.4f));
        document.GetColorConverter(rgb).Convert(new byte[] { 1, 0 }, bytes, 2);
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 0 }, bytes);
        Near([1f, 1f, 1f], document.Rgb(lab, 0), 5e-3);
    }

    [Fact]
    public void Separation_tints_go_through_the_tint_transform_to_the_alternate()
    {
        using PdfDocument document = PdfDocument.Open(Page("<< >>", string.Empty), new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));
        PdfColorSpace gold = document.GetColorSpace(Cos("[/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0] /N 1 >>]"));
        byte[] bytes = new byte[6];

        Near([1f, 0.8f, 0f], document.Rgb(gold, 1));
        Near([1f, 0.9f, 0.5f], document.Rgb(gold, 0.5f));
        document.GetColorConverter(gold).Convert(new byte[] { 255, 0 }, bytes, 2);
        Assert.Equal(new byte[] { 255, 204, 0, 255, 255, 255 }, bytes);
    }

    [Fact]
    public void Repeated_tints_convert_exactly_as_each_tint_alone_and_two_spaces_do_not_share_results()
    {
        // Tint transforms are remembered per thread: a batch with repeated tints, and two spaces whose transforms
        // differ converted in turn on one thread, must give bit for bit what each colour gives alone on a fresh thread.
        const string warmCode = "{ 2 copy mul 3 1 roll 0.5 mul exch 0.25 mul 0 }";
        const string coolCode = "{ exch 0.75 mul 0 3 -1 roll 0.5 mul }";
        using PdfDocument document = PdfDocument.Open(
            Page("<< >>", string.Empty, Function(warmCode), Function(coolCode)),
            new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));
        PdfColorConverter warm = document.GetColorConverter(document.GetColorSpace(Cos("[/DeviceN [/A /B] /DeviceCMYK 5 0 R]")));
        PdfColorConverter cool = document.GetColorConverter(document.GetColorSpace(Cos("[/DeviceN [/A /B] /DeviceCMYK 6 0 R]")));
        float[] tints = [0.1f, 0.9f, 0.4f, 0.4f, 0.1f, 0.9f, 1, 0, 0.4f, 0.4f, 0.1f, 0.9f];
        int count = tints.Length / 2;

        float[] warmBatch = new float[count * 3];
        float[] coolBatch = new float[count * 3];
        float[] warmAgain = new float[count * 3];
        warm.Convert(tints, warmBatch, count);
        cool.Convert(tints, coolBatch, count);
        warm.Convert(tints, warmAgain, count);

        float[] warmAlone = new float[count * 3];
        float[] coolAlone = new float[count * 3];
        for (int i = 0; i < count; i++)
        {
            int at = i;
            var thread = new Thread(() =>
            {
                warm.Convert(tints.AsSpan(at * 2, 2), warmAlone.AsSpan(at * 3, 3), 1);
                cool.Convert(tints.AsSpan(at * 2, 2), coolAlone.AsSpan(at * 3, 3), 1);
            });
            thread.Start();
            thread.Join();
        }

        Assert.Equal(warmAlone, warmBatch);
        Assert.Equal(warmAlone, warmAgain);
        Assert.Equal(coolAlone, coolBatch);
        Assert.NotEqual(warmBatch, coolBatch);

        static string Function(string code) =>
            $"<< /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1 0 1] /Length {code.Length} >>\nstream\n{code}\nendstream";
    }

    [Fact]
    public void A_tint_transform_removed_as_an_object_is_seen_by_the_converter_built_before()
    {
        using PdfDocument document = PdfDocument.Open(
            Page("<< >>", string.Empty, "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0] /C1 [1 0 0] /N 1 >>"),
            new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));
        PdfColorSpace spot = document.GetColorSpace(Cos("[/Separation /Spot /DeviceRGB 5 0 R]"));
        Near([1f, 0f, 0f], document.Rgb(spot, 1));

        // §7.3.10: the tint transform now resolves to null, so subtractive ink applies (§8.6.6.4); the array is unchanged.
        Assert.True(document.RemoveObject(new CosReference(5, 0)));

        Near([0.75f, 0.75f, 0.75f], document.Rgb(spot, 0.25f));
    }

    [Fact]
    public void A_missing_tint_transform_is_replaced_by_subtractive_ink_on_the_alternate()
    {
        using PdfDocument document = PdfDocument.Open(Page("<< >>", string.Empty), new PdfOptions().UseColorManagement(ManagedColorManagement.Classic));

        Near([0.75f, 0.75f, 0.75f], document.Rgb(document.GetColorSpace(Cos("[/Separation /S /DeviceRGB 0]")), 0.25f));
        Near([0.75f, 0.75f, 0.75f], document.Rgb(document.GetColorSpace(Cos("[/Separation /S /DeviceCMYK /Identity]")), 0.25f));
        Near([0.4f, 0.4f, 0.4f], document.Rgb(document.GetColorSpace(Cos("[/DeviceN [/A /B] /DeviceGray 0]")), 0.6f, 0.1f));
    }

    [Fact]
    public void All_marks_every_colourant_and_None_paints_nothing()
    {
        using PdfDocument document = PdfDocument.Create();
        const string tint = "<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1 >>";
        PdfColorSpace all = document.GetColorSpace(Cos($"[/Separation /All /DeviceGray {tint}]"));
        PdfColorSpace none = document.GetColorSpace(Cos($"[/Separation /None /DeviceGray {tint}]"));
        PdfColorSpace allNone = document.GetColorSpace(Cos("[/DeviceN [/None /None] /DeviceGray << /FunctionType 4 /Domain [0 1 0 1] /Range [0 1] /Length 5 >>]"));
        float[] cmyk = new float[4];

        Near([0.7f, 0.7f, 0.7f], document.Rgb(all, 0.3f));
        document.GetColorConverter(all, new ColorConversion { Target = DeviceColorModel.Cmyk }).Convert([0.3f], cmyk);
        Near([0.3f, 0.3f, 0.3f, 0.3f], cmyk);
        Assert.False(document.GetColorConverter(all).PaintsNothing);
        Assert.True(document.GetColorConverter(none).PaintsNothing);
        Assert.True(document.GetColorConverter(allNone).PaintsNothing);
        Near([1f, 1f, 1f], document.Rgb(none, 1));
    }

    [Fact]
    public void An_uncoloured_pattern_converts_through_its_underlying_space()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorSpace space = document.GetColorSpace(Cos("[/Pattern /DeviceRGB]"));

        Near([0f, 1f, 0f], document.Rgb(space, 0, 1, 0));
        Assert.Equal(3, document.GetColorConverter(space).InputCount);
    }

    [Fact]
    public void A_converter_is_shared_and_rebuilt_when_its_space_changes()
    {
        using PdfDocument document = PdfDocument.Create();
        var array = (CosArray)Cos("[/CalGray << /WhitePoint [0.95047 1 1.08883] /Gamma 1 >>]");
        PdfColorSpace space = document.GetColorSpace(array);
        PdfColorConverter converter = document.GetColorConverter(space);

        Assert.Same(converter, document.GetColorConverter(space));
        Near([HalfLinear, HalfLinear, HalfLinear], document.Rgb(space, 0.5f), 2e-3);
        ((CosDictionary)array[1])[new CosName("Gamma")] = new CosReal(2);
        Assert.NotSame(converter, document.GetColorConverter(space));
        Near([0.5371f, 0.5371f, 0.5371f], document.Rgb(space, 0.5f), 2e-3);
    }

    [Fact]
    public void Components_are_clipped_into_their_ranges_before_conversion()
    {
        using PdfDocument document = PdfDocument.Create();

        Near([1f, 0f, 1f], document.Rgb(PdfDeviceRgbColorSpace.Instance, 7, -3, float.MaxValue));
    }

    [Theory]
    [InlineData("rgb")]
    [InlineData("cmyk")]
    public void Eight_bit_samples_of_a_device_space_converted_to_its_own_model_are_the_samples(string family)
    {
        using PdfDocument document = PdfDocument.Create();
        (PdfColorSpace space, DeviceColorModel model) = family == "rgb"
            ? ((PdfColorSpace)PdfDeviceRgbColorSpace.Instance, DeviceColorModel.Rgb)
            : (PdfDeviceCmykColorSpace.Instance, DeviceColorModel.Cmyk);
        PdfColorConverter converter = document.GetColorConverter(space, new ColorConversion { Target = model });
        byte[] samples = new byte[256 * converter.InputCount];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)((i * 37) + (i / 3));
        }

        byte[] converted = new byte[samples.Length];
        converter.Convert(samples, converted, 256);

        Assert.Equal(samples, converted);
    }

    [Fact]
    public void Runs_of_one_CMYK_colour_convert_to_the_same_bits_as_each_colour_alone()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfColorConverter converter = document.GetColorConverter(PdfDeviceCmykColorSpace.Instance, new ColorConversion());
        float[] colours = [0.1f, 0.2f, 0.3f, 0.4f, 0.1f, 0.2f, 0.3f, 0.4f, 0.1f, 0.2f, 0.3f, 0.5f, 0f, 0f, 0f, 0f, -0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f];
        float[] batch = new float[colours.Length / 4 * 3];
        converter.Convert(colours, batch, colours.Length / 4);

        for (int i = 0; i < colours.Length / 4; i++)
        {
            float[] alone = converter.ConvertOne(colours[(i * 4)..((i * 4) + 4)]);
            Assert.Equal(alone, batch[(i * 3)..((i * 3) + 3)]);
        }
    }
}
