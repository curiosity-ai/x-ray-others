using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// PDF/X validation of a file as read, without saving: the level the file claims or the one asked for, the rules it
/// breaks, and nothing changed. ISO 15930-4 and ISO 15930-7 are not in the repository: the rules follow the Ghent Workgroup's public
/// descriptions and are not checked against the ISO text.
/// </summary>
public sealed class PdfXValidationTests
{
    [Fact]
    public void A_pdf_x_1a_corpus_file_validates_as_the_level_it_claims_without_changing_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));
        string before = CosSnapshot.Of(document);

        PdfXValidation validation = document.ValidatePdfX();

        Assert.Equal(PdfXConformance.PdfX1a2003, validation.Conformance);
        Assert.True(validation.IsClaimed);
        Assert.True(validation.IsConformant);
        Assert.NotEmpty(validation.RulesNotChecked);
        Assert.Equal(before, CosSnapshot.Of(document));
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_pdf_x_4_corpus_file_with_icc_colour_and_transparency_passes_pdf_x_4_and_fails_pdf_x_1a()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("pdfx-rgb-transparency.pdf"));

        PdfXValidation x4 = document.ValidatePdfX();
        PdfXValidation x1a = document.ValidatePdfX(PdfXConformance.PdfX1a2003);

        Assert.Equal(PdfXConformance.PdfX4, x4.Conformance);
        Assert.True(x4.IsClaimed);
        Assert.Empty(x4.Violations);
        Assert.False(x1a.IsClaimed);
        Assert.Equal(
            ["color-2", "identification-1", "transparency-2", "transparency-5", "version-1"],
            x1a.Violations.Select(violation => violation.Rule).Distinct().Order(StringComparer.Ordinal));
        Assert.All(x1a.Violations, violation => Assert.Equal(violation.Rule[..violation.Rule.LastIndexOf('-')], violation.Clause));
    }

    [Fact]
    public void A_plain_file_validated_as_pdf_x_4_lists_its_missing_boxes_output_intent_and_identification()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("color-operators.pdf"));

        IReadOnlyList<string> rules = [.. document.ValidatePdfX(PdfXConformance.PdfX4).Violations.Select(violation => violation.Rule)];

        Assert.Contains("boxes-1", rules);
        Assert.Contains("output-intent-1", rules);
        Assert.Contains("identification-1", rules);
        Assert.Contains("identification-2", rules);
    }

    [Fact]
    public void Boxes_outside_the_bleed_and_media_boxes_and_both_a_trim_and_an_art_box_are_reported()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));
        CosDictionary page = document.Pages[0].Dictionary;
        page[new CosName("ArtBox")] = Rectangle(36, 36, 576, 756);
        page[new CosName("TrimBox")] = Rectangle(20, 20, 600, 780);
        page[new CosName("BleedBox")] = Rectangle(30, 30, 700, 800);

        IReadOnlyList<string> rules = [.. document.ValidatePdfX().Violations.Select(violation => violation.Rule)];

        Assert.Equal(["boxes-2", "boxes-3", "boxes-4"], rules.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Javascript_post_script_and_unembedded_fonts_are_reported()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));
        document.Catalog[new CosName("OpenAction")] = new CosDictionary { [new CosName("S")] = new CosName("JavaScript"), [new CosName("JS")] = new CosString("app.alert(1)"u8.ToArray()) };
        CosDictionary resources = document.Pages[0].Resources!;
        resources[new CosName("Font")] = new CosDictionary
        {
            [new CosName("F1")] = new CosDictionary { [new CosName("Type")] = new CosName("Font"), [new CosName("Subtype")] = new CosName("Type1"), [new CosName("BaseFont")] = new CosName("Helvetica") },
        };
        resources[new CosName("XObject")] = new CosDictionary
        {
            [new CosName("P1")] = document.AddObject(new CosStream(new CosDictionary { [new CosName("Type")] = new CosName("XObject"), [new CosName("Subtype")] = new CosName("PS") }, "%!"u8.ToArray())),
        };

        IReadOnlyList<string> rules = [.. document.ValidatePdfX().Violations.Select(violation => violation.Rule)];

        Assert.Equal(["actions-1", "fonts-1", "postscript-1"], rules.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_file_claiming_no_pdf_x_or_an_unknown_level_needs_one_and_none_is_rejected()
    {
        using PdfDocument plain = PdfDocument.Open(Corpus.Bytes("color-operators.pdf"));
        using PdfDocument other = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));
        CosDictionary info = (CosDictionary)other.Resolve(other.Trailer[KnownNames.Info]);
        info[new CosName("GTS_PDFXVersion")] = new CosString("PDF/X-3:2002"u8.ToArray());

        Assert.Throws<InvalidOperationException>(() => plain.ValidatePdfX());
        Assert.Throws<NotSupportedException>(() => other.ValidatePdfX());
        Assert.Throws<ArgumentOutOfRangeException>(() => plain.ValidatePdfX(PdfXConformance.None));
        Assert.Contains(other.ValidatePdfX(PdfXConformance.PdfX1a2003).Violations, violation => violation.Rule == "identification-1");
    }

    private static CosArray Rectangle(int left, int bottom, int right, int top) =>
        new([new CosInteger(left), new CosInteger(bottom), new CosInteger(right), new CosInteger(top)]);
}
