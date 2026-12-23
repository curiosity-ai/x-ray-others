using System.Text;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Colors;

/// <summary>
/// <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/>: every color-bearing construct
/// is rewritten in the target device space, through the same conversion rendering uses, and what cannot be converted is kept and
/// recorded. ISO 32000-2 §8.6.8, §8.6.5.6, §8.6.6, §8.7.3, §8.7.4, §8.9.5, §11.6.5 and §11.6.6.
/// </summary>
public sealed class ColorConversionRewriteTests
{
    private const string Fill = " 0 0 10 10 re f\n";
    private const string Stroke = " 0 0 10 10 re S\n";

    [Theory]
    [InlineData(DeviceColorModel.Rgb, PdfColorSpaceFamily.DeviceRgb)]
    [InlineData(DeviceColorModel.Gray, PdfColorSpaceFamily.DeviceGray)]
    [InlineData(DeviceColorModel.Cmyk, PdfColorSpaceFamily.DeviceCmyk)]
    public void Every_operator_form_is_written_in_the_target_space_with_the_color_rendering_shows(DeviceColorModel target, PdfColorSpaceFamily family)
    {
        string content = "0.5 g" + Fill + "0.25 G" + Stroke + "1 0 0 rg" + Fill + "0 1 0 RG" + Stroke
            + "0 1 0 0 k" + Fill + "0 0 1 0 K" + Stroke + "/DeviceRGB cs 0 0 1 sc" + Fill + "/DeviceCMYK CS 0 0 0 1 SC" + Stroke
            + "/Lab cs 50 20 -30 scn" + Fill + "/Lab CS 70 -10 10 SCN" + Stroke + "/DeviceGray cs" + Fill;
        byte[] file = ColorTesting.Page("<< /ColorSpace << /Lab [/Lab << /WhitePoint [0.9505 1 1.089] >>] >> >>", content);
        List<Recorded> before = Record(file);

        (byte[] converted, PdfColorConversionResult result) = Convert(file, target);
        List<Recorded> after = Record(converted);

        Assert.Equal(before.Count, after.Count);
        int components = target == DeviceColorModel.Cmyk ? 4 : target == DeviceColorModel.Gray ? 1 : 3;
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(family, after[i].Fill.ColorSpace.Family);
            Assert.Equal(family, after[i].Stroke.ColorSpace.Family);
            Assert.Equal(components, after[i].Fill.ComponentCount);
            if (target != DeviceColorModel.Cmyk)
            {
                // RGB and gray: what renders is the original's RGB (or its luma), to the 4 decimals content is written with.
                ColorTesting.Near(target == DeviceColorModel.Rgb ? before[i].FillRgb : [Luma(before[i].FillRgb)], after[i].FillRgb.AsSpan(0, components), 2e-4);
            }
        }

        Assert.True(result.OperatorsRewritten >= 11);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Colors_already_in_the_target_space_are_left_as_they_were()
    {
        byte[] file = ColorTesting.Page("<< >>", "1 0 0 rg 0 1 0 RG" + Fill + "/DeviceRGB cs 0 0 1 sc" + Fill);
        using PdfDocument document = PdfDocument.Open(file);
        CosObject contents = document.Pages[0].Dictionary[KnownNames.Contents];

        PdfColorConversionResult result = document.ConvertColors(DeviceColorModel.Rgb);

        Assert.Equal(0, result.OperatorsRewritten);
        Assert.Same(contents, document.Pages[0].Dictionary[KnownNames.Contents]);
    }

    [Fact]
    public void Default_spaces_are_honored_and_the_targets_own_default_is_removed()
    {
        byte[] file = Corpus.Bytes("default-colorspaces.pdf");
        List<Recorded> before = Record(file);

        (byte[] converted, PdfColorConversionResult result) = Convert(file, DeviceColorModel.Rgb);

        using PdfDocument document = PdfDocument.Open(converted);
        CosDictionary spaces = (CosDictionary)document.Resolve(document.Pages[0].Resources![new CosName("ColorSpace")]);
        Assert.False(spaces.ContainsKey(new CosName("DefaultRGB")));
        List<Recorded> after = Record(converted);
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, after[0].Fill.ColorSpace.Family);
        ColorTesting.Near(before[0].FillRgb, after[0].FillRgb, 2e-4); // 0.5 0.5 0.5 rg through DefaultRGB (CalRGB): 188, not 128
        ColorTesting.Near(before[1].FillRgb, after[1].FillRgb, 2e-4); // 0.5 g through DefaultGray
        Assert.True(result.OperatorsRewritten >= 2);
    }

    [Fact]
    public void An_indexed_space_and_image_keep_their_codes_over_a_converted_table()
    {
        byte[] file = ColorTesting.Page(
            "<< /ColorSpace << /I0 [/Indexed /DeviceRGB 1 <FF0000 0000FF>] >> /XObject << /Im0 5 0 R >> >>",
            "/I0 cs 1 sc" + Fill + "q 10 0 0 10 0 0 cm /Im0 Do Q",
            "<< /Type /XObject /Subtype /Image /Width 2 /Height 1 /BitsPerComponent 8 /ColorSpace [/Indexed /DeviceRGB 1 <FF0000 0000FF>] /Length 2 >>\nstream\n\u0000\u0001\nendstream");

        (byte[] converted, PdfColorConversionResult result) = Convert(file, DeviceColorModel.Cmyk);

        using PdfDocument document = PdfDocument.Open(converted);
        var space = (PdfIndexedColorSpace)document.ColorSpaces.Get(Sub(document, document.Pages[0].Resources!, "ColorSpace")[new CosName("I0")]);
        Assert.Equal(PdfColorSpaceFamily.DeviceCmyk, space.Base.Family);
        Assert.Equal(1, space.HighValue);
        PdfImage image = PdfImage.Create(document, Sub(document, document.Pages[0].Resources!, "XObject")[new CosName("Im0")])!;
        Assert.IsType<PdfIndexedColorSpace>(image.ColorSpace);
        Assert.Equal(PdfColorSpaceFamily.DeviceCmyk, ((PdfIndexedColorSpace)image.ColorSpace!).Base.Family);
        using DecodedImage decoded = image.Decode()!;
        Assert.Equal(new byte[] { 0, 1 }, decoded.Samples.ToArray()); // the codes are unchanged
        Assert.Equal(1, result.ImagesConverted);
        Assert.Equal(PdfColorSpaceFamily.Indexed, Record(converted)[0].Fill.ColorSpace.Family);
    }

    [Fact]
    public void An_iccbased_image_is_decoded_converted_and_written_again_with_flate()
    {
        byte[] profile = PdfIccBasedColorSpace.CreateSrgbProfileData();
        byte[] samples = [255, 0, 0, 0, 128, 255];
        byte[] file = ImagePage("[/ICCBased 6 0 R]", samples, "/Width 2 /Height 1 /BitsPerComponent 8", profile);

        (byte[] converted, PdfColorConversionResult result) = Convert(file, DeviceColorModel.Gray);

        using PdfDocument document = PdfDocument.Open(converted);
        PdfImage image = PdfImage.Create(document, Sub(document, document.Pages[0].Resources!, "XObject")[new CosName("Im0")])!;
        Assert.Equal(PdfColorSpaceFamily.DeviceGray, image.ColorSpace!.Family);
        Assert.Equal(8, image.BitsPerComponent);
        Assert.Equal("FlateDecode", ((CosName)image.Dictionary[FilterNames.Filter]).Value);
        using DecodedImage decoded = image.Decode()!;
        Assert.InRange(decoded.Samples[0], 76, 78); // luma of red
        Assert.InRange(decoded.Samples[1], 102, 106); // luma of (0, 128, 255)
        Assert.Equal(1, result.ImagesConverted);
    }

    [Fact]
    public void A_dct_image_is_encoded_again_with_dct_and_its_masks_stay()
    {
        (byte[] converted, PdfColorConversionResult result) = Convert(Corpus.Bytes("dct-cmyk.pdf"), DeviceColorModel.Rgb);

        using PdfDocument document = PdfDocument.Open(converted);
        CosDictionary xobjects = Sub(document, document.Pages[0].Resources!, "XObject");
        foreach (CosObject value in xobjects.Values)
        {
            PdfImage image = PdfImage.Create(document, value)!;
            Assert.Equal(PdfColorSpaceFamily.DeviceRgb, image.ColorSpace!.Family);
            Assert.Equal("DCTDecode", ((CosName)document.Resolve(image.Dictionary[FilterNames.Filter])).Value);
            Assert.False(image.Dictionary.ContainsKey(new CosName("Decode")));
            Assert.NotNull(image.Decode());
        }

        Assert.Equal(2, result.ImagesConverted);
    }

    [Fact]
    public void An_axial_shading_gets_a_sampled_function_in_the_target_space()
    {
        (byte[] converted, PdfColorConversionResult result) = Convert(Corpus.Bytes("shading-type2-axial.pdf"), DeviceColorModel.Cmyk);

        using PdfDocument document = PdfDocument.Open(converted);
        foreach (PdfShading shading in Shadings(document))
        {
            Assert.Equal(PdfColorSpaceFamily.DeviceCmyk, shading.ColorSpace.Family);
            Assert.Equal(PdfFunctionType.Sampled, Assert.Single(shading.Functions).FunctionType);
            Assert.Equal(4, shading.Functions[0].OutputCount);
        }

        Assert.True(result.ShadingsConverted >= 1);
    }

    [Fact]
    public void A_mesh_without_a_function_gets_its_vertex_colors_converted()
    {
        (byte[] converted, PdfColorConversionResult result) = Convert(Corpus.Bytes("shading-type6-coons.pdf"), DeviceColorModel.Gray);

        using PdfDocument original = PdfDocument.Open(Corpus.Bytes("shading-type6-coons.pdf"));
        using PdfDocument document = PdfDocument.Open(converted);
        var before = (PdfPatchMeshShading)Shadings(original).First(static shading => shading is PdfPatchMeshShading);
        var after = (PdfPatchMeshShading)Shadings(document).First(static shading => shading is PdfPatchMeshShading);
        Assert.Equal(PdfColorSpaceFamily.DeviceGray, after.ColorSpace.Family);
        Assert.Equal(before.PatchCount, after.PatchCount);
        Assert.Equal(16, after.BitsPerComponent);
        for (int i = 0; i < before.ControlPoints.Length; i++)
        {
            Assert.Equal(before.ControlPoints[i].X, after.ControlPoints[i].X, 3);
            Assert.Equal(before.ControlPoints[i].Y, after.ControlPoints[i].Y, 3);
        }

        Assert.True(result.ShadingsConverted >= 1);
    }

    [Fact]
    public void A_colored_tiling_cell_is_rewritten_and_an_uncolored_patterns_underlying_space_converted()
    {
        byte[] file = ColorTesting.Page(
            "<< /Pattern << /P0 5 0 R /P1 6 0 R >> /ColorSpace << /U [/Pattern /DeviceRGB] >> >>",
            "/Pattern cs /P0 scn" + Fill + "/U cs 1 0 0 /P1 scn" + Fill,
            "<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 5 5] /XStep 5 /YStep 5 /Resources << >> /Length 21 >>\nstream\n1 0 0 rg 0 0 5 5 re f\nendstream",
            "<< /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 5 5] /XStep 5 /YStep 5 /Resources << >> /Length 12 >>\nstream\n0 0 5 5 re f\nendstream");

        (byte[] converted, _) = Convert(file, DeviceColorModel.Cmyk);

        using PdfDocument document = PdfDocument.Open(converted);
        CosDictionary patterns = Sub(document, document.Pages[0].Resources!, "Pattern");
        string cell = Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(patterns[new CosName("P0")])).Span);
        Assert.Contains(" k", cell);
        Assert.DoesNotContain("rg", cell);
        var underlying = (PdfPatternColorSpace)document.ColorSpaces.Get(Sub(document, document.Pages[0].Resources!, "ColorSpace")[new CosName("U")]);
        Assert.Equal(PdfColorSpaceFamily.DeviceCmyk, underlying.Underlying!.Family);
        Recorded uncolored = Record(converted)[1];
        Assert.Equal(4, uncolored.Fill.ComponentCount);
    }

    [Fact]
    public void A_transparency_group_takes_the_target_space_and_a_luminosity_masks_backdrop_is_converted()
    {
        byte[] file = new TestPdf().Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Group << /S /Transparency /CS /DeviceRGB >> /Resources << /ExtGState << /GS0 << /SMask 5 0 R >> >> >> /Contents 4 0 R >>",
            "<< /Length 25 >>\nstream\n/GS0 gs 1 0 0 rg 0 0 9 9 re f\nendstream",
            "<< /Type /Mask /S /Luminosity /BC [1 0 0] /G 6 0 R >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /CS /DeviceRGB >> /Length 21 >>\nstream\n0 1 0 rg 0 0 5 5 re f\nendstream",
        ]);

        (byte[] converted, _) = Convert(file, DeviceColorModel.Gray);

        using PdfDocument document = PdfDocument.Open(converted);
        Assert.Equal("DeviceGray", ((CosName)Group(document, document.Pages[0].Dictionary)[new CosName("CS")]).Value);
        CosDictionary state = Sub(document, Sub(document, document.Pages[0].Resources!, "ExtGState"), "GS0");
        var mask = (CosDictionary)document.Resolve(state[new CosName("SMask")]);
        var backdrop = (CosArray)document.Resolve(mask[new CosName("BC")]);
        Assert.Equal(0.30, ((CosNumber)Assert.Single(backdrop)).ToDouble(), 2);
        var group = (CosStream)document.Resolve(mask[new CosName("G")]);
        Assert.Equal("DeviceGray", ((CosName)Group(document, group.Dictionary)[new CosName("CS")]).Value);
        Assert.Contains(" g", Encoding.Latin1.GetString(document.DecodeStream(group).Span));
    }

    [Fact]
    public void Spot_colors_are_kept_and_recorded_by_default_and_converted_through_their_alternate_when_asked()
    {
        byte[] file = ColorTesting.Page(
            "<< /ColorSpace << /S0 [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0] /N 1 >>] >> >>",
            "/S0 cs 0.5 scn" + Fill);
        List<Recorded> before = Record(file);

        (byte[] kept, PdfColorConversionResult keptResult) = Convert(file, DeviceColorModel.Rgb);
        (byte[] converted, PdfColorConversionResult convertedResult) = Convert(file, DeviceColorModel.Rgb, new PdfColorConversionOptions().WithConvertSpotColors(true));

        Assert.Equal(PdfColorSpaceFamily.Separation, Record(kept)[0].Fill.ColorSpace.Family);
        Assert.Equal(ColorDiagnostics.ColorConversionSpotKept.Name, Assert.Single(keptResult.Diagnostics).Code);
        Recorded after = Record(converted)[0];
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, after.Fill.ColorSpace.Family);
        ColorTesting.Near(before[0].FillRgb, after.FillRgb, 2e-4);
        Assert.Empty(convertedResult.Diagnostics);
    }

    [Fact]
    public void A_separation_of_none_stays_because_it_paints_nothing()
    {
        (byte[] converted, _) = Convert(Corpus.Bytes("separation-special.pdf"), DeviceColorModel.Rgb, new PdfColorConversionOptions().WithConvertSpotColors(true));

        List<Recorded> after = Record(converted);
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, after[0].Fill.ColorSpace.Family); // the 0.8 gray band
        Assert.True(after[2].PaintsNothing); // /None
        Assert.True(after[3].PaintsNothing); // DeviceN of None
    }

    [Fact]
    public void An_image_that_cannot_be_decoded_is_kept_and_recorded()
    {
        byte[] file = ColorTesting.Page(
            "<< /XObject << /Im0 5 0 R >> >>",
            "q 10 0 0 10 0 0 cm /Im0 Do Q",
            "<< /Type /XObject /Subtype /Image /Width 2 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceRGB /Filter /NoSuchFilter /Length 6 >>\nstream\nabcdef\nendstream");

        (byte[] converted, PdfColorConversionResult result) = Convert(file, DeviceColorModel.Gray);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == ColorDiagnostics.ColorConversionImageKept.Name);
        Assert.Equal(0, result.ImagesConverted);
        using PdfDocument document = PdfDocument.Open(converted);
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, PdfImage.Create(document, Sub(document, document.Pages[0].Resources!, "XObject")[new CosName("Im0")])!.ColorSpace!.Family);
    }

    [Fact]
    public void In_strict_mode_the_first_kept_object_throws_before_anything_changes()
    {
        byte[] file = ColorTesting.Page(
            "<< /ColorSpace << /S0 [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0] /N 1 >>] >> >>",
            "1 0 0 rg" + Fill + "/S0 cs 0.5 scn" + Fill);
        using PdfDocument document = PdfDocument.Open(file, new PdfOptions().UseStrict());
        CosObject contents = document.Pages[0].Dictionary[KnownNames.Contents];

        DiagnosticException exception = Assert.Throws<DiagnosticException>(() => document.ConvertColors(DeviceColorModel.Cmyk));

        Assert.Equal(ColorDiagnostics.ColorConversionSpotKept.Name, exception.Diagnostic.Code);
        Assert.Same(contents, document.Pages[0].Dictionary[KnownNames.Contents]);
    }

    [Fact]
    public void With_a_page_range_what_another_page_shares_is_copied_first()
    {
        byte[] file = new TestPdf().Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            "<< /Length 7 >>\nstream\n/Fm0 Do\nendstream",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Length 21 >>\nstream\n1 0 0 rg 0 0 5 5 re f\nendstream",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
        ]);

        (byte[] converted, _) = Convert(file, DeviceColorModel.Cmyk, new PdfColorConversionOptions().WithPages(0..1));

        Assert.Equal(PdfColorSpaceFamily.DeviceCmyk, Record(converted, page: 0)[0].Fill.ColorSpace.Family);
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, Record(converted, page: 1)[0].Fill.ColorSpace.Family);
    }

    [Fact]
    public void Type_3_glyphs_with_d0_are_converted_and_those_with_d1_left_alone()
    {
        byte[] file = ColorTesting.Page(
            "<< /Font << /F0 5 0 R >> >>",
            "BT /F0 1 Tf 10 0 0 10 0 0 Tm (ab) Tj ET",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /CharProcs << /a 6 0 R /b 7 0 R >> /Encoding << /Differences [97 /a /b] >> /FirstChar 97 /LastChar 98 /Widths [1 1] >>",
            "<< /Length 31 >>\nstream\n1 0 d0 1 0 0 rg 0 0 1 1 re f\nendstream",
            "<< /Length 32 >>\nstream\n1 0 0 0 1 1 d1 0 0 1 1 re f\nendstream");

        (byte[] converted, _) = Convert(file, DeviceColorModel.Gray);

        using PdfDocument document = PdfDocument.Open(converted);
        var procs = (CosDictionary)document.Resolve(((CosDictionary)document.Resolve(Sub(document, document.Pages[0].Resources!, "Font")[new CosName("F0")]))[new CosName("CharProcs")]);
        Assert.Contains(" g", Glyph(document, procs, "a"));
        Assert.Equal("1 0 0 0 1 1 d1 0 0 1 1 re f", Glyph(document, procs, "b").Trim());
    }

    [Fact]
    public void An_inline_image_is_replaced_with_one_in_the_target_space()
    {
        string content = "q 10 0 0 10 0 0 cm BI /W 2 /H 1 /CS /RGB /BPC 8 ID " + Encoding.Latin1.GetString([255, 0, 0, 0, 0, 255]) + " EI Q";
        byte[] file = ColorTesting.Page("<< >>", content);

        (byte[] converted, PdfColorConversionResult result) = Convert(file, DeviceColorModel.Gray);

        Assert.Equal(1, result.ImagesConverted);
        using PdfDocument document = PdfDocument.Open(converted);
        var images = new InlineImages();
        document.Pages[0].ProcessContent(images);
        PdfImage image = Assert.Single(images.Images);
        Assert.Equal(PdfColorSpaceFamily.DeviceGray, image.ColorSpace!.Family);
        using DecodedImage decoded = image.Decode()!;
        Assert.Equal(new byte[] { 77, 28 }, decoded.Samples.ToArray());
    }

    [Fact]
    public void Annotation_appearances_are_converted_unless_left_out()
    {
        byte[] file = new TestPdf().Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [5 0 R] /Contents 4 0 R >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            "<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] /AP << /N 6 0 R >> >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Length 21 >>\nstream\n1 0 0 rg 0 0 5 5 re f\nendstream",
        ]);

        (byte[] converted, _) = Convert(file, DeviceColorModel.Cmyk);
        (byte[] untouched, _) = Convert(file, DeviceColorModel.Cmyk, new PdfColorConversionOptions().WithIncludeAnnotations(false));

        Assert.Contains(" k", Appearance(converted));
        Assert.Contains("1 0 0 rg", Appearance(untouched));
    }

    [Fact]
    public void An_output_intent_is_added_before_converting_and_needs_a_profile_for_cmyk()
    {
        byte[] file = ColorTesting.Page("<< >>", "0 1 0 0 k" + Fill);
        using PdfDocument document = PdfDocument.Open(file);

        Assert.Throws<InvalidOperationException>(() => document.ConvertColors(DeviceColorModel.Cmyk, new PdfColorConversionOptions().WithAddOutputIntent()));
        Assert.Empty(document.OutputIntents);
        document.ConvertColors(DeviceColorModel.Rgb, new PdfColorConversionOptions().WithAddOutputIntent());

        PdfOutputIntent intent = Assert.Single(document.OutputIntents);
        Assert.Equal(3, intent.DestinationProfile!.ComponentCount);
    }

    private static float Luma(float[] rgb) => ((77f * rgb[0]) + (151f * rgb[1]) + (28f * rgb[2])) / 256f;

    private static (byte[] File, PdfColorConversionResult Result) Convert(byte[] file, DeviceColorModel target, PdfColorConversionOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(file);
        PdfColorConversionResult result = document.ConvertColors(target, options ?? new PdfColorConversionOptions());
        using var stream = new MemoryStream();
        document.Save(stream);
        return (stream.ToArray(), result);
    }

    private static byte[] ImagePage(string colorSpace, byte[] samples, string entries, byte[] profile) => new TestPdf().Build(
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
        "<< /Length 28 >>\nstream\nq 10 0 0 10 0 0 cm /Im0 Do Q\nendstream",
        $"<< /Type /XObject /Subtype /Image {entries} /ColorSpace {colorSpace} /Length {samples.Length} >>\nstream\n{Encoding.Latin1.GetString(samples)}\nendstream",
        $"<< /N 3 /Length {profile.Length} >>\nstream\n{Encoding.Latin1.GetString(profile)}\nendstream",
    ]);

    private static CosDictionary Sub(PdfDocument document, CosDictionary dictionary, string key) => (CosDictionary)document.Resolve(dictionary[new CosName(key)]);

    private static CosDictionary Group(PdfDocument document, CosDictionary owner) => (CosDictionary)document.Resolve(owner[new CosName("Group")]);

    private static IEnumerable<PdfShading> Shadings(PdfDocument document)
    {
        CosDictionary resources = document.Pages[0].Resources!;
        if (document.Resolve(resources.GetValueOrDefault(new CosName("Shading"))) is CosDictionary shadings)
        {
            foreach (CosObject value in shadings.Values)
            {
                yield return document.GetShading(value)!;
            }
        }

        if (document.Resolve(resources.GetValueOrDefault(new CosName("Pattern"))) is CosDictionary patterns)
        {
            foreach (CosObject value in patterns.Values)
            {
                if (document.Resolve(value) is CosDictionary pattern && pattern.ContainsKey(new CosName("Shading")))
                {
                    yield return document.GetShading(pattern[new CosName("Shading")])!;
                }
            }
        }
    }

    private static string Glyph(PdfDocument document, CosDictionary procs, string name) =>
        Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(procs[new CosName(name)])).Span);

    private static string Appearance(byte[] file)
    {
        using PdfDocument document = PdfDocument.Open(file);
        var annotation = (CosDictionary)document.Resolve(((CosArray)document.Resolve(document.Pages[0].Dictionary[new CosName("Annots")]))[0]);
        var appearances = (CosDictionary)document.Resolve(annotation[new CosName("AP")]);
        return Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(appearances[new CosName("N")])).Span);
    }

    private static List<Recorded> Record(byte[] file, int page = 0)
    {
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new Recorder();
        document.Pages[page].ProcessContent(recorder);
        return recorder.Paints;
    }

    /// <summary>What a path paint saw: the fill and stroke colors and the RGB the fill renders as.</summary>
    private sealed record Recorded(PdfColor Fill, PdfColor Stroke, float[] FillRgb, bool PaintsNothing);

    private sealed class Recorder : ContentProcessor
    {
        public List<Recorded> Paints { get; } = [];

        public override ContentEvents Events => ContentEvents.Paths | ContentEvents.Forms;

        public override void PaintPath(in PathEvent path, ContentContext context)
        {
            PdfColor fill = context.State.FillColor;
            PdfColorConverter converter = context.Document.GetColorConverter(fill.ColorSpace, ColorConversion.FromState(context.State, DeviceColorModel.Rgb), context.DefaultColorSpaces);
            float[] rgb = new float[3];
            converter.Convert(fill, rgb);
            Paints.Add(new Recorded(fill, context.State.StrokeColor, rgb, converter.PaintsNothing));
        }
    }

    private sealed class InlineImages : ContentProcessor
    {
        public List<PdfImage> Images { get; } = [];

        public override ContentEvents Events => ContentEvents.Operators;

        public override void VisitOperator(in ContentOperator op, ContentContext context)
        {
            if (context.GetInlineImage(op) is { } image)
            {
                Images.Add(image);
            }
        }
    }
}
