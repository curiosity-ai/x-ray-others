using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering.Icc;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.Rendering.Tests.Icc.IccProfiles;

namespace XRay.Pdf.Rendering.Tests.Icc;

/// <summary>
/// The DToB and BToD tags (ICC.1:2022 §8.10.2 a), §9.2.9 to §9.2.12, §9.2.25 to §9.2.28, §10.16 multiProcessElementsType): the
/// profiles of <c>tests/XRay.Pdf.Fuzz/Seeds/icc-profile/</c> converted through the public document API (ISO 32000-2 §8.6.5.5) and
/// to and from the profile connection space through <see cref="IccProfile"/>, against Little CMS
/// (<see cref="IccMultiProcessReferences"/>); and tags built here for what a reference cannot show: the precedence of the tags, the
/// ICC-absolute PCS of <c>DToB3</c> and <c>BToD3</c>, and tags that cannot be used.
/// </summary>
public sealed class IccMultiProcessTests
{
    private static readonly PdfOptions Icc = new PdfOptions().UseIccColorManagement();

    /// <summary>The media white of the profiles built here: not the PCS white, so the ICC-absolute intent differs from the media-relative one.</summary>
    private static readonly float[] Paper = [0.9f, 0.93f, 0.74f];

    private static readonly float[] D50 = [0.9642f, 1f, 0.8249f];

    /// <summary>The sRGB primaries adapted to D50, rows X, Y, Z: the colorants of <see cref="IccProfiles.Rgb"/>.</summary>
    private static readonly float[] Colorants = [0.4361f, 0.3851f, 0.1431f, 0.2225f, 0.7169f, 0.0606f, 0.0139f, 0.0971f, 0.7141f];

    public static TheoryData<string, byte[]> UnusableTags => new()
    {
        { "is of the undefined type 78797A77h", MultiProcess(3, 3, [.. "xyzw"u8, 0, 0, 0, 0, 0, 3, 0, 3]) },
        { "it is not a multiProcessElementsType", Gamma(1) },
        { "its last element gives 4 channels, not 3", MultiProcess(3, 3, MatrixElement(3, 4, new float[16])) },
        { "takes 4 channels to 3 where 3 arrive", MultiProcess(3, 3, MatrixElement(4, 3, new float[15])) },
        { "its D2B1 tag takes 4 channels to 3, not 3 to 3", MultiProcess(4, 3, MatrixElement(4, 3, new float[15])) },
        { "is a CLUT with 1 grid points for input 2", MultiProcess(3, 3, ClutElement([2, 1, 2], 3, new float[12])) },
        { "is a CLUT of 24 values that run past the tag", MultiProcess(3, 3, ClutElement([2, 2, 2], 3, new float[23])) },
        { "is a matrix of 12 values that run past the tag", MultiProcess(3, 3, MatrixElement(3, 3, new float[11])) },
        { "its break-points decrease or are not numbers", MultiProcess(3, 3, Curves(SegmentedCurve([0.5f, 0.25f], Line(1), Line(2), Line(3)))) },
        { "its break-points decrease or are not numbers", MultiProcess(3, 3, Curves(SegmentedCurve([float.NaN], Line(1), Line(2)))) },
        { "its segment 1 is sampled", MultiProcess(3, 3, Curves(SegmentedCurve([0.5f], Sampled(0.1f, 0.2f), Line(1)))) },
        { "its segment 2 is sampled", MultiProcess(3, 3, Curves(SegmentedCurve([0.5f], Line(1), Sampled(0.1f, 0.2f)))) },
        { "its segment 2 holds 0 entries", MultiProcess(3, 3, Curves(SegmentedCurve([0.25f, 0.5f], Line(1), Sampled(), Line(1)))) },
        { "has function type 3, which is not one of Table 60", MultiProcess(3, 3, Curves(SegmentedCurve([], Formula(3, 1, 1, 0, 0, 0)))) },
        { "its segment 1 is neither a formula nor a sampled segment", MultiProcess(3, 3, Curves(SegmentedCurve([], Gamma(1)))) },
        { "it is not a segmented curve", MultiProcess(3, 3, Curves(Gamma(1))) },
        { "is a curve set of 3 channels to 2", MultiProcess(3, 2, [.. "cvst"u8, 0, 0, 0, 0, 0, 3, 0, 2, .. new byte[24]]) },
        { "passes 3 channels through as 2", MultiProcess(3, 2, [.. "bACS"u8, 0, 0, 0, 0, 0, 3, 0, 2, 0, 0, 0, 0]) },
        { "it has 0 processing elements", MultiProcess(3, 3) },
        { "it has 65 processing elements", MultiProcess(3, 3, [.. Enumerable.Repeat(MatrixElement(3, 3, new float[12]), 65)]) },
        { "its element 1 lies outside it", [.. "mpet"u8, 0, 0, 0, 0, 0, 3, 0, 3, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 12] },
        { "its positions table runs past it", [.. "mpet"u8, 0, 0, 0, 0, 0, 3, 0, 3, 0, 0, 0, 2, 0, 0, 0, 32, 0, 0, 0, 12] },
        { "it has 3 input and 16 output channels", [.. "mpet"u8, 0, 0, 0, 0, 0, 3, 0, 16, 0, 0, 0, 1, 0, 0, 0, 24, 0, 0, 0, 12] },
    };

    [Theory]
    [MemberData(nameof(IccMultiProcessReferences.Srgb), MemberType = typeof(IccMultiProcessReferences))]
    public void Profiles_with_DToB_tags_convert_to_sRGB_within_one_delta_E_2000_of_Little_CMS(string file, float[] components, float[] expected)
    {
        using PdfDocument document = PdfDocument.Create(Icc);
        PdfColorSpace space = document.GetColorSpace(Space(Seed(file), components.Length));
        float[] rgb = new float[3];

        document.GetColorConverter(space, IccTesting.WithoutCompensation).Convert(components, rgb);

        float[] rgb255 = [rgb[0] * 255, rgb[1] * 255, rgb[2] * 255];
        double difference = ColorDifference.DeltaE2000(ColorDifference.LabOfSrgb(rgb255), ColorDifference.LabOfSrgb(expected));
        Assert.True(difference <= 1.0, $"ΔE2000 {difference:F3}: ({string.Join(", ", rgb255)}) against ({string.Join(", ", expected)})");
        Assert.Empty(document.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(IccMultiProcessReferences.ConnectionSpace), MemberType = typeof(IccMultiProcessReferences))]
    public void DToB_tags_convert_to_the_connection_space_by_intent_within_one_delta_E_2000_of_Little_CMS(
        string file, RenderingIntent intent, float[] components, float[] expected)
    {
        IccProfile profile = Parse(Seed(file));
        float[] pcs = new float[3];

        Assert.True(profile.TryConvertToConnectionSpace(components, pcs, intent));

        double difference = ColorDifference.DeltaE2000(Lab(profile, pcs), Lab(profile, expected));
        Assert.True(difference <= 1.0, $"ΔE2000 {difference:F3}: ({string.Join(", ", pcs)}) against ({string.Join(", ", expected)})");
    }

    [Theory]
    [MemberData(nameof(IccMultiProcessReferences.FromConnectionSpace), MemberType = typeof(IccMultiProcessReferences))]
    public void BToD_tags_convert_from_the_connection_space_as_Little_CMS_does(string file, RenderingIntent intent, float[] connection, float[] expected)
    {
        IccProfile profile = Parse(Seed(file));
        float[] device = new float[expected.Length];

        Assert.True(profile.TryConvertFromConnectionSpace(connection, device, intent));

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.InRange(device[i], expected[i] - 0.005f, expected[i] + 0.005f);
        }
    }

    [Fact]
    public void DToB_and_BToD_tags_take_precedence_and_without_them_conversion_is_unchanged()
    {
        // §8.10.2 a) before b): mpe-cmyk.icc's DToB1 and BToD1 describe a darker press than its AToB1 and BToA1. With the DToB and
        // BToD tags renamed to private tags, the profile converts as one that never had them.
        byte[] data = Seed("mpe-cmyk.icc");
        IccProfile with = Parse(data);
        IccProfile without = Parse(Rename(Rename(data, "D2B1", "d2b1"), "B2D1", "b2d1"));
        float[] black = [0, 0, 0, 1];
        float[] through = new float[3];
        float[] table = new float[3];
        float[] deviceThrough = new float[4];
        float[] deviceTable = new float[4];

        Assert.True(with.TryConvertToConnectionSpace(black, through));
        Assert.True(without.TryConvertToConnectionSpace(black, table));
        Assert.True(with.TryConvertFromConnectionSpace([50, 0, 0], deviceThrough));
        Assert.True(without.TryConvertFromConnectionSpace([50, 0, 0], deviceTable));

        // Little CMS gives L* 43.76 through DToB1; the AToB1 press's black is paper 0.98 through 0.6 of black ink, L* 68.9.
        Assert.InRange(through[0], 43.5f, 44f);
        Assert.InRange(table[0], 68.5f, 69.3f);

        // BToD1 holds 0.9 of BToA1's separation.
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(0.9f * deviceTable[i], deviceThrough[i], 0.005f));
        Assert.Equal(IccProfileModel.LookupTable, with.Model);
        Assert.Equal(IccProfileModel.LookupTable, without.Model);
        Assert.Null(with.Warning);
        Assert.Null(without.Warning);
    }

    [Theory]
    [MemberData(nameof(UnusableTags))]
    public void A_malformed_DToB_tag_gives_way_to_the_next_tag_with_IccProfileInvalid(string reason, byte[] tag)
    {
        using PdfDocument document = PdfDocument.Create(Icc);
        PdfColorSpace broken = document.GetColorSpace(Space(RgbWith(("D2B1", tag)), 3));
        PdfColorSpace plain = document.GetColorSpace(Space(RgbWith(), 3));

        float[] rgb = document.Rgb(broken, 0.5f, 0.25f, 0.75f);

        // §8.10.2 and §10.16.1: the tag is not used, and d) applies: the matrix/TRC tags.
        Diagnostic diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal("IccProfileInvalid", diagnostic.Code);
        Assert.Contains("D2B1", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(document.Rgb(plain, 0.5f, 0.25f, 0.75f), rgb);
    }

    [Fact]
    public void A_malformed_DToB_tag_gives_way_to_the_AToB_tag_of_the_intent()
    {
        // mpe-cmyk.icc with the signature of DToB1's first element (a curve set) overwritten: §10.16.1, an undefined element type.
        byte[] data = Seed("mpe-cmyk.icc");
        byte[] damaged = Rename(data, "cvst", "cvsx");
        using PdfDocument document = PdfDocument.Create(Icc);
        PdfColorSpace broken = document.GetColorSpace(Space(damaged, 4));
        PdfColorSpace table = document.GetColorSpace(Space(Rename(data, "D2B1", "d2b1"), 4));

        float[] rgb = document.Rgb(broken, 0.2f, 0.4f, 0.6f, 0.1f);

        Diagnostic diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal("IccProfileInvalid", diagnostic.Code);
        Assert.Contains("its D2B1 tag is unusable: its element 1 is of the undefined type 63767378h", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(document.Rgb(table, 0.2f, 0.4f, 0.6f, 0.1f), rgb);
    }

    [Fact]
    public void A_malformed_BToD_tag_gives_way_to_the_BToA_tag_of_the_intent()
    {
        // B2D1's CLUT is the profile's last "clut" element; its signature is overwritten.
        byte[] data = Seed("mpe-cmyk.icc");
        byte[] damaged = [.. data];
        "clux"u8.CopyTo(damaged.AsSpan(data.AsSpan().LastIndexOf("clut"u8)));
        IccProfile broken = Parse(damaged);
        IccProfile table = Parse(Rename(data, "B2D1", "b2d1"));
        float[] device = new float[4];
        float[] expected = new float[4];

        Assert.True(broken.TryConvertFromConnectionSpace([75, 20, -30], device));
        Assert.True(table.TryConvertFromConnectionSpace([75, 20, -30], expected));

        Assert.Equal(expected, device);
        Assert.Equal("its B2D1 tag is unusable: its element 2 is of the undefined type 636C7578h", broken.Warning);
    }

    [Fact]
    public void A_DToB3_tag_gives_ICC_absolute_values_and_the_media_white_point_is_not_applied_to_them()
    {
        // §6.2.3: a matrix/TRC profile, and the same with a DToB3 tag that holds what Equation 4 gives for it (the colorants times
        // the media white over the PCS white), convert alike under the ICC-absolute intent; a DToB3 tag that holds the
        // media-relative values shows that the media white point is not applied a second time.
        IccProfile plain = Parse(RgbWith());
        IccProfile absolute = Parse(RgbWith(("D2B3", MultiProcess(3, 3, Power(2), Matrix(Colorants, rowScale: Ratio(Paper, D50))))));
        IccProfile relative = Parse(RgbWith(("D2B3", MultiProcess(3, 3, Power(2), Matrix(Colorants, rowScale: [1, 1, 1])))));
        IccProfile cmyk = Parse(Seed("mpe-cmyk.icc"));
        float[] colors = [1, 1, 1, 0.5f, 0.25f, 0.75f, 0.1f, 0.9f, 0.3f];
        float[] white = [1, 1, 1];
        float[] pcs = new float[3];

        Assert.True(absolute.TryConvertToConnectionSpace(white, pcs, RenderingIntent.AbsoluteColorimetric));
        Assert.All(Enumerable.Range(0, 3), i => Assert.Equal(Paper[i], pcs[i], 0.001f));
        Assert.True(relative.TryConvertToConnectionSpace(white, pcs, RenderingIntent.AbsoluteColorimetric));
        Assert.All(Enumerable.Range(0, 3), i => Assert.Equal(D50[i], pcs[i], 0.001f));

        // The other intents do not use DToB3.
        Assert.True(relative.TryConvertToConnectionSpace(white, pcs, RenderingIntent.RelativeColorimetric));
        Assert.All(Enumerable.Range(0, 3), i => Assert.Equal(D50[i], pcs[i], 0.001f));

        foreach (IccProfile destination in new[] { IccProfile.Srgb, cmyk })
        {
            float[] expected = Convert(plain, destination, RenderingIntent.AbsoluteColorimetric, colors);
            float[] actual = Convert(absolute, destination, RenderingIntent.AbsoluteColorimetric, colors);

            Assert.All(Enumerable.Range(0, expected.Length), i => Assert.Equal(expected[i], actual[i], 0.002f));
            float[] other = Convert(relative, destination, RenderingIntent.AbsoluteColorimetric, colors);
            Assert.Contains(Enumerable.Range(0, expected.Length), i => Math.Abs(expected[i] - other[i]) > 0.01f);
        }
    }

    [Fact]
    public void A_BToD3_tag_takes_ICC_absolute_values()
    {
        // §6.2.3, the other direction: the inverse colorant matrix with its columns divided by the media white over the PCS white.
        float[] inverse = Invert(Colorants);
        float[] scaled = [.. inverse];
        float[] ratio = Ratio(D50, Paper);
        for (int i = 0; i < 9; i++)
        {
            scaled[i] *= ratio[i % 3];
        }

        IccProfile plain = Parse(RgbWith());
        IccProfile absolute = Parse(RgbWith(("B2D3", MultiProcess(3, 3, MatrixElement(3, 3, [.. scaled, 0, 0, 0]), Power(0.5f)))));
        float[] colors = [1, 1, 1, 0.5f, 0.25f, 0.75f, 0.1f, 0.9f, 0.3f];
        float[] device = new float[3];

        Assert.True(absolute.TryConvertFromConnectionSpace(Paper, device, RenderingIntent.AbsoluteColorimetric));
        Assert.All(device, value => Assert.Equal(1f, value, 0.001f));
        Assert.False(absolute.TryConvertFromConnectionSpace(Paper, device, RenderingIntent.RelativeColorimetric));

        float[] expected = Convert(IccProfile.Srgb, plain, RenderingIntent.AbsoluteColorimetric, colors);
        float[] actual = Convert(IccProfile.Srgb, absolute, RenderingIntent.AbsoluteColorimetric, colors);
        Assert.All(Enumerable.Range(0, expected.Length), i => Assert.Equal(expected[i], actual[i], 0.002f));
    }

    [Fact]
    public void Segmented_curves_take_the_first_segment_that_holds_the_input_and_sampled_segments_start_from_the_one_before()
    {
        // §10.16.2.2: Y = 2 X up to 0.25; two samples up to 0.75 (0.6 at 0.5, 0.8 at 0.75), interpolated from the first segment's
        // value at 0.25, which is 0.5 and is not stored; 0.9 above. The 1 to 3 matrix copies the value to X, Y and Z.
        byte[] curve = SegmentedCurve([0.25f, 0.75f], Formula(0, 1, 2, 0, 0), Sampled(0.6f, 0.8f), Formula(0, 1, 0, 0, 0.9f));
        IccProfile profile = Parse(Profile("mntr", "GRAY", [("D2B1", MultiProcess(1, 3, CurveSet(curve), MatrixElement(1, 3, 1, 1, 1, 0, 0, 0)))]));
        float[] pcs = new float[3];

        foreach ((float input, float expected) in new[] { (0f, 0f), (0.1f, 0.2f), (0.25f, 0.5f), (0.375f, 0.55f), (0.5f, 0.6f), (0.625f, 0.7f), (0.75f, 0.8f), (0.8f, 0.9f), (1f, 0.9f) })
        {
            Assert.True(profile.TryConvertToConnectionSpace([input], pcs));
            Assert.All(pcs, value => Assert.Equal(expected, value, 0.0001f));
        }
    }

    [Fact]
    public void A_formula_segment_is_its_constant_where_the_formula_is_undefined_and_results_are_clipped_to_the_PCS_encoding()
    {
        // (X − 0.5)^2.2 + 0.1 has a negative base below 0.5; log10(X − 0.5) − 0.2 the logarithm of a value that is not positive;
        // 5 X leaves the range of the PCSXYZ encoding (§6.3.4.1, Table 11).
        byte[] curves = CurveSet(FormulaCurve(0, 2.2f, 1, -0.5f, 0.1f), FormulaCurve(1, 1, 1, 1, -0.5f, -0.2f), FormulaCurve(0, 1, 5, 0, 0));
        IccProfile profile = Parse(RgbWith(("D2B1", MultiProcess(3, 3, curves))));
        float[] pcs = new float[3];

        Assert.True(profile.TryConvertToConnectionSpace([0.25f, 0.25f, 0.25f], pcs));
        Assert.Equal([0.1f, 0f, 1.25f], pcs);
        Assert.True(profile.TryConvertToConnectionSpace([1f, 1f, 1f], pcs));
        Assert.Equal(0.1f + MathF.Pow(0.5f, 2.2f), pcs[0], 0.0001f);
        Assert.Equal(0f, pcs[1]);
        Assert.Equal(1 + (32767f / 32768f), pcs[2]);
    }

    [Fact]
    public void A_profile_whose_only_tag_is_DToB0_converts_by_it_under_every_intent()
    {
        // Lenient: §8.10.2 orders DToB0 for the perceptual intent only, but the profile has nothing else to convert by.
        byte[] tag = MultiProcess(3, 3, [.. "bACS"u8, 0, 0, 0, 0, 0, 3, 0, 3, 0, 0, 0, 0], Matrix(Colorants, rowScale: [1, 1, 1]));
        IccProfile profile = Parse(Profile("scnr", "RGB ", [("wtpt", Xyz(0.9642, 1, 0.8249)), ("D2B0", tag)]));
        float[] pcs = new float[3];

        Assert.Equal(IccProfileModel.LookupTable, profile.Model);
        foreach (RenderingIntent intent in Enum.GetValues<RenderingIntent>())
        {
            Assert.True(profile.TryConvertToConnectionSpace([1, 0, 0], pcs, intent));
            Assert.All(Enumerable.Range(0, 3), i => Assert.Equal(Colorants[3 * i], pcs[i], 0.0001f));
        }

        Assert.All(Convert(profile, IccProfile.Srgb, RenderingIntent.Saturation, [1, 1, 1]), value => Assert.Equal(1f, value, 0.002f));
    }

    [Fact]
    public void A_profile_whose_only_tag_is_DToB3_is_refused_and_a_Lab_color_space_profile_s_DToB_tags_are_not_read()
    {
        byte[] tag = MultiProcess(3, 3, Matrix(Colorants, rowScale: [1, 1, 1]));

        Assert.False(IccProfile.TryParse(Profile("scnr", "RGB ", [("D2B3", tag)]), out _, out string? problem));
        Assert.Equal("its rTRC tag is missing", problem);
        Assert.True(IccProfile.TryParse(Profile("spac", "Lab ", [("D2B0", tag), ("D2B1", Gamma(1))]), out IccProfile? lab, out _));
        Assert.Equal(IccProfileModel.Other, lab.Model);
        Assert.Null(lab.Warning);
    }

    /// <summary>A profile of <c>tests/XRay.Pdf.Fuzz/Seeds/icc-profile/</c>, written by <c>tools/IccReference/mpe_reference.py</c>.</summary>
    private static byte[] Seed(string file) => File.ReadAllBytes(Path.Combine(CorpusLocator.CorpusDirectory, "fuzz-findings", "icc-profile", file));

    private static IccProfile Parse(byte[] data)
    {
        Assert.True(IccProfile.TryParse(data, out IccProfile? profile, out string? problem), problem);
        return profile;
    }

    /// <summary>The data with every occurrence of a four-byte signature replaced.</summary>
    private static byte[] Rename(byte[] data, string from, string to)
    {
        byte[] renamed = [.. data];
        byte[] signature = System.Text.Encoding.ASCII.GetBytes(from);
        int at = 0;
        int count = 0;
        while (renamed.AsSpan(at).IndexOf(signature) is >= 0 and int found)
        {
            System.Text.Encoding.ASCII.GetBytes(to).CopyTo(renamed, at + found);
            at += found + 4;
            count++;
        }

        Assert.NotEqual(0, count);
        return renamed;
    }

    /// <summary>A matrix/TRC input profile (gamma 2, the sRGB colorants, the paper white) with more tags.</summary>
    private static byte[] RgbWith(params (string Signature, byte[] Data)[] tags) => Profile("scnr", "RGB ",
    [
        ("wtpt", Xyz(Paper[0], Paper[1], Paper[2])),
        ("rXYZ", Xyz(Colorants[0], Colorants[3], Colorants[6])),
        ("gXYZ", Xyz(Colorants[1], Colorants[4], Colorants[7])),
        ("bXYZ", Xyz(Colorants[2], Colorants[5], Colorants[8])),
        ("rTRC", Gamma(2)),
        ("gTRC", Gamma(2)),
        ("bTRC", Gamma(2)),
        .. tags,
    ]);

    /// <summary>A curve set of three curves Y = X^<paramref name="gamma"/>.</summary>
    private static byte[] Power(float gamma) => Curves(FormulaCurve(0, gamma, 1, 0, 0));

    /// <summary>A curve set of one curve three times.</summary>
    private static byte[] Curves(byte[] curve) => CurveSet(curve, curve, curve);

    /// <summary>The formula segment Y = X + <paramref name="offset"/>.</summary>
    private static byte[] Line(float offset) => Formula(0, 1, 1, 0, offset);

    /// <summary>A 3 × 3 matrix element with each row scaled and no offsets.</summary>
    private static byte[] Matrix(float[] rows, float[] rowScale)
    {
        float[] values = new float[12];
        for (int i = 0; i < 9; i++)
        {
            values[i] = rows[i] * rowScale[i / 3];
        }

        return MatrixElement(3, 3, values);
    }

    private static float[] Ratio(float[] numerator, float[] denominator) => [numerator[0] / denominator[0], numerator[1] / denominator[1], numerator[2] / denominator[2]];

    private static float[] Invert(float[] m)
    {
        double[] inverse = Colorimetry.Invert([.. m.Select(static value => (double)value)])!;
        return [.. inverse.Select(static value => (float)value)];
    }

    private static float[] Convert(IccProfile source, IccProfile destination, RenderingIntent intent, float[] colors)
    {
        IccTransform transform = IccTransform.Create(source, destination, intent, blackPointCompensation: false);
        int count = colors.Length / transform.InputCount;
        float[] converted = new float[count * transform.OutputCount];
        transform.Convert(colors, converted, count);
        return converted;
    }

    /// <summary>PCS values as L*a*b*: as they are for a PCSLAB profile, converted from XYZ for a PCSXYZ one.</summary>
    private static double[] Lab(IccProfile profile, float[] pcs) =>
        profile.Header.ConnectionSpace == "Lab " ? [pcs[0], pcs[1], pcs[2]] : ColorDifference.LabOfPcsXyz([pcs[0], pcs[1], pcs[2]]);
}
