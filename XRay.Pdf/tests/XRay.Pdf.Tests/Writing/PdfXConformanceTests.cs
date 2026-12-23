using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Colors;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// Saving as PDF/X-1a:2003 and PDF/X-4: the <c>GTS_PDFX</c> output intent, the page boxes, the identification and the
/// version each level allows; what a level forbids is reported under its rule and the file saved without the identification, or
/// refused in strict mode. ISO 15930-4 and ISO 15930-7 are not in the repository: the rules follow the Ghent Workgroup's public
/// descriptions and are not checked against the ISO text.
/// </summary>
public sealed class PdfXConformanceTests
{
    private static readonly string NonConformant = SavingDiagnostics.PdfXNonConformant.Name;

    /// <summary>The made-up v2.1 CMYK press profile of <c>output-intent-cmyk.pdf</c>.</summary>
    internal static byte[] CmykProfile()
    {
        using PdfDocument corpus = PdfDocument.Open(Corpus.Bytes("output-intent-cmyk.pdf"));
        return corpus.DecodeStream(corpus.OutputIntents[0].DestinationProfile!.Stream).ToArray();
    }

    internal static PdfXOutputIntent Press() => new()
    {
        OutputConditionIdentifier = "Custom",
        OutputCondition = "Broadside made-up press",
        DestinationProfile = CmykProfile(),
    };

    /// <summary>A one-page document with a title, a trim box and a CMYK square, ready for a PDF/X save.</summary>
    internal static PdfDocument CmykDocument()
    {
        PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Print";
        PdfPage page = document.Pages[0];
        page.TrimBox = new PdfRectangle(36, 36, 400, 600);
        page.BleedBox = new PdfRectangle(27, 27, 409, 609);
        using PdfCanvas canvas = page.CreateCanvas();
        canvas.SetFillColor(PdfColor.FromCmyk(0.1f, 0.6f, 0.9f, 0.05f));
        canvas.Rectangle(72, 300, 200, 200);
        canvas.Fill();
        return document;
    }

    internal static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var stream = new MemoryStream();
        document.Save(stream, options);
        return stream.ToArray();
    }

    private static IReadOnlyList<string> Rules(PdfDocument document) =>
        [.. document.Diagnostics.Where(diagnostic => diagnostic.Code == NonConformant).Select(diagnostic => diagnostic.Message)];

    [Fact]
    public void A_cmyk_canvas_document_saves_as_pdf_x_1a_with_a_1_4_header_a_gts_pdfx_intent_its_trim_box_and_the_identification()
    {
        using PdfDocument document = CmykDocument();

        byte[] saved = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()));

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.StartsWith("%PDF-1.4\n", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfOutputIntent intent = Assert.Single(reopened.OutputIntents);
        Assert.Equal("GTS_PDFX", intent.Subtype);
        Assert.Equal("Custom", intent.OutputConditionIdentifier);
        Assert.Equal("Broadside made-up press", intent.OutputCondition);
        Assert.Equal("http://www.color.org", intent.RegistryName);
        Assert.Equal(CmykProfile(), reopened.DecodeStream(intent.DestinationProfile!.Stream).ToArray());
        Assert.Equal(new PdfRectangle(36, 36, 400, 600), reopened.Pages[0].TrimBox);
        CosDictionary info = (CosDictionary)reopened.Resolve(reopened.Trailer[KnownNames.Info]);
        Assert.Equal("PDF/X-1a:2003", ((CosString)reopened.Resolve(info[new CosName("GTS_PDFXVersion")])).DecodeText());
        Assert.Equal(PdfTrapped.False, reopened.Information!.Trapped);
        Assert.NotNull(reopened.Information.CreationDate);
        Assert.NotNull(reopened.Information.ModificationDate);
        PdfXValidation validation = reopened.ValidatePdfX();
        Assert.Equal(PdfXConformance.PdfX1a2003, validation.Conformance);
        Assert.True(validation.IsClaimed);
        Assert.Empty(validation.Violations);
    }

    [Fact]
    public void Rgb_content_fails_pdf_x_1a_and_the_file_is_saved_without_the_identification()
    {
        using PdfDocument document = CmykDocument();
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.SetFillColor(PdfColor.FromRgb(0.9f, 0.1f, 0.1f));
            canvas.Rectangle(72, 72, 50, 50);
            canvas.Fill();
        }

        byte[] saved = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()));

        Assert.Contains(Rules(document), message => message.Contains("PDF/X rule color-1;", StringComparison.Ordinal) && message.Contains("PDF/X-1a:2003", StringComparison.Ordinal));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfXNotIdentified.Name);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Empty(reopened.OutputIntents);
        Assert.Throws<InvalidOperationException>(() => reopened.ValidatePdfX());
        Assert.Contains(reopened.ValidatePdfX(PdfXConformance.PdfX1a2003).Violations, violation => violation.Rule == "color-1");
    }

    [Fact]
    public void Transparency_fails_pdf_x_1a_and_passes_pdf_x_4()
    {
        using PdfDocument document = CmykDocument();
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.SetFillAlpha(0.5);
            canvas.SetFillColor(PdfColor.FromCmyk(1, 0, 0, 0));
            canvas.Rectangle(150, 350, 200, 200);
            canvas.Fill();
        }

        _ = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()));
        Assert.Contains(Rules(document), message => message.Contains("PDF/X rule transparency-2;", StringComparison.Ordinal));

        using PdfDocument fresh = PdfDocument.Open(Save(document, new PdfSaveOptions()));
        byte[] saved = Save(fresh, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));

        Assert.Empty(Rules(fresh));
        string text = Encoding.Latin1.GetString(saved);
        Assert.True(text.StartsWith("%PDF-1.7\n", StringComparison.Ordinal) || text.StartsWith("%PDF-1.6\n", StringComparison.Ordinal), text[..9]);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Contains("<pdfxid:GTS_PDFXVersion>PDF/X-4</pdfxid:GTS_PDFXVersion>", PdfA4ConformanceTests.Packet(reopened), StringComparison.Ordinal);
        PdfXValidation validation = reopened.ValidatePdfX();
        Assert.Equal(PdfXConformance.PdfX4, validation.Conformance);
        Assert.True(validation.IsClaimed);
        Assert.Empty(validation.Violations);
    }

    [Fact]
    public void A_new_pdf_2_0_document_saved_as_pdf_x_4_is_lowered_to_1_7_and_a_pdf_1_4_one_raised_to_1_6()
    {
        using PdfDocument created = CmykDocument();
        byte[] lowered = Save(created, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));
        using PdfDocument old = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));
        byte[] raised = Save(old, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));

        Assert.StartsWith("%PDF-1.7\n", Encoding.Latin1.GetString(lowered), StringComparison.Ordinal);
        Assert.StartsWith("%PDF-1.6\n", Encoding.Latin1.GetString(raised), StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(raised);
        Assert.Single(reopened.OutputIntents);
        Assert.Empty(reopened.ValidatePdfX(PdfXConformance.PdfX4).Violations);
    }

    [Fact]
    public void A_missing_trim_box_fails_and_strict_mode_refuses_with_the_document_left_as_it_was()
    {
        using PdfDocument lenient = PdfDocument.Create();
        lenient.Properties.Title = "Print";
        _ = Save(lenient, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));
        Assert.Contains(Rules(lenient), message => message.Contains("PDF/X rule boxes-1;", StringComparison.Ordinal));

        using PdfDocument strict = PdfDocument.Open(Save(lenient, new PdfSaveOptions()), new PdfOptions().UseStrict());
        string before = CosSnapshot.Of(strict);
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => Save(strict, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press())));

        Assert.Equal(NonConformant, refused.Diagnostic.Code);
        Assert.Contains("boxes-1", refused.Diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(before, CosSnapshot.Of(strict));
    }

    [Fact]
    public void Encryption_is_refused()
    {
        using PdfDocument document = CmykDocument();
        PdfSaveOptions options = new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()).WithEncryption(new PdfEncryptionOptions("user", "owner"));

        _ = Save(document, options);
        Assert.Contains(Rules(document), message => message.Contains("PDF/X rule encryption-1;", StringComparison.Ordinal));

        using PdfDocument plain = CmykDocument();
        using PdfDocument strict = PdfDocument.Open(Save(plain, new PdfSaveOptions()), new PdfOptions().UseStrict());
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => Save(strict, options));
        Assert.Contains("encryption-1", refused.Diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_a_2b_and_pdf_x_4_together_share_one_profile_and_both_validate()
    {
        using PdfDocument document = CmykDocument();
        PdfSaveOptions options = new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithPdfXConformance(PdfXConformance.PdfX4, Press());

        byte[] saved = Save(document, options);

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.StartsWith("%PDF-1.7\n", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(["GTS_PDFA1", "GTS_PDFX"], reopened.OutputIntents.Select(intent => intent.Subtype).Order(StringComparer.Ordinal));
        Assert.Same(
            reopened.Resolve(reopened.OutputIntents[0].Dictionary[new CosName("DestOutputProfile")]),
            reopened.Resolve(reopened.OutputIntents[1].Dictionary[new CosName("DestOutputProfile")]));
        string packet = PdfA4ConformanceTests.Packet(reopened);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", packet, StringComparison.Ordinal);
        Assert.Contains("<pdfxid:GTS_PDFXVersion>PDF/X-4</pdfxid:GTS_PDFXVersion>", packet, StringComparison.Ordinal);
        Assert.Contains("http://www.npes.org/pdfx/ns/id/", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("pdf:Trapped", packet, StringComparison.Ordinal);
        Assert.Equal(PdfTrapped.False, reopened.Information!.Trapped);
        Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA2b).Violations);
        Assert.Empty(reopened.ValidatePdfX(PdfXConformance.PdfX4).Violations);
    }

    [Fact]
    public void Pdf_a_and_pdf_x_with_a_profile_other_than_the_kept_pdf_a_intent_s_report_pdf_a_rule_6_2_3_2_and_strict_mode_refuses()
    {
        using PdfDocument created = PdfDocument.Create();
        created.Properties.Title = "Print";
        created.Pages[0].TrimBox = new PdfRectangle(36, 36, 400, 600);
        byte[] archived = Save(created, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));
        PdfSaveOptions both = new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithPdfXConformance(PdfXConformance.PdfX4, Press());
        using PdfDocument lenient = PdfDocument.Open(archived);

        _ = Save(lenient, both);

        Assert.Contains(lenient.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name && diagnostic.Message.Contains("veraPDF rule 6.2.3-2,", StringComparison.Ordinal));
        Assert.Contains(lenient.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name);
        using PdfDocument strict = PdfDocument.Open(archived, new PdfOptions().UseStrict());
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => Save(strict, both));
        Assert.Contains("6.2.3-2", refused.Diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pdf_x_save_of_a_pdf_a_file_with_another_profile_is_refused_and_the_file_stays_pdf_a()
    {
        using PdfDocument created = PdfDocument.Create();
        created.Properties.Title = "Print";
        created.Pages[0].TrimBox = new PdfRectangle(36, 36, 400, 600);
        byte[] archived = Save(created, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));
        PdfSaveOptions print = new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press());
        using PdfDocument lenient = PdfDocument.Open(archived);

        byte[] saved = Save(lenient, print);

        Assert.Contains(Rules(lenient), message => message.Contains("PDF/X rule output-intent-6;", StringComparison.Ordinal));
        Assert.Contains(lenient.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfXNotIdentified.Name);
        using (PdfDocument reopened = PdfDocument.Open(saved))
        {
            Assert.Equal(["GTS_PDFA1"], reopened.OutputIntents.Select(intent => intent.Subtype));
            Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA2b).Violations);
        }

        using PdfDocument strict = PdfDocument.Open(archived, new PdfOptions().UseStrict());
        string before = CosSnapshot.Of(strict);
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => Save(strict, print));
        Assert.Contains("output-intent-6", refused.Diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(before, CosSnapshot.Of(strict));
    }

    [Fact]
    public void A_pdf_x_save_of_a_pdf_a_file_with_the_same_profile_succeeds_and_both_validate()
    {
        using PdfDocument created = CmykDocument();
        byte[] both = Save(created, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithPdfXConformance(PdfXConformance.PdfX4, Press()));
        using PdfDocument document = PdfDocument.Open(both);

        byte[] saved = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));

        Assert.Empty(Rules(document));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(["GTS_PDFA1", "GTS_PDFX"], reopened.OutputIntents.Select(intent => intent.Subtype).Order(StringComparer.Ordinal));
        Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA2b).Violations);
        Assert.Empty(reopened.ValidatePdfX(PdfXConformance.PdfX4).Violations);
    }

    [Fact]
    public void A_save_without_an_output_intent_or_a_title_reports_them()
    {
        // The sink keeps one diagnostic of a code per object, so each save shows the first rule it breaks; ValidatePdfX lists them all.
        using PdfDocument untitled = CmykDocument();
        untitled.Properties.Title = null;
        using PdfDocument noIntent = CmykDocument();

        _ = Save(untitled, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press()));
        _ = Save(noIntent, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, null));

        Assert.Contains(Rules(untitled), message => message.Contains("PDF/X rule identification-3;", StringComparison.Ordinal));
        Assert.Contains(Rules(noIntent), message => message.Contains("PDF/X rule output-intent-1;", StringComparison.Ordinal));
    }

    [Fact]
    public void Pdf_x_4_without_a_destination_profile_and_pdf_x_1a_with_an_rgb_one_are_reported()
    {
        using PdfDocument x4 = CmykDocument();
        _ = Save(x4, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, new PdfXOutputIntent { OutputConditionIdentifier = "FOGRA39" }));
        using PdfDocument x1a = CmykDocument();
        byte[] rgb = IccProfiles.Header("prtr", "RGB ");
        _ = Save(x1a, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, new PdfXOutputIntent { OutputConditionIdentifier = "Custom", DestinationProfile = rgb }));
        using PdfDocument registered = CmykDocument();
        _ = Save(registered, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, new PdfXOutputIntent { OutputConditionIdentifier = "FOGRA39" }));

        Assert.Contains(Rules(x4), message => message.Contains("PDF/X rule output-intent-2;", StringComparison.Ordinal));
        Assert.Contains(Rules(x1a), message => message.Contains("PDF/X rule output-intent-4;", StringComparison.Ordinal));
        Assert.Empty(Rules(registered));
    }

    [Fact]
    public void A_feature_later_than_pdf_1_4_fails_pdf_x_1a()
    {
        using PdfDocument document = CmykDocument();

        _ = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()).WithCrossReferenceLayout(PdfCrossReferenceLayout.Stream));

        Assert.Contains(Rules(document), message => message.Contains("PDF/X rule version-1;", StringComparison.Ordinal));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfXNotIdentified.Name);
    }

    [Fact]
    public void A_document_s_own_gts_pdfx_intent_is_replaced_by_the_one_given()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("pdfx-cmyk-trimbox.pdf"));

        byte[] saved = Save(document, new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, Press()));

        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfOutputIntent intent = Assert.Single(reopened.OutputIntents);
        Assert.Equal("Broadside made-up press", intent.OutputCondition);
        Assert.Empty(reopened.ValidatePdfX().Violations);
    }

    [Fact]
    public void The_options_reject_an_undefined_level()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfSaveOptions().PdfXConformance = (PdfXConformance)9);
        PdfSaveOptions options = new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX4, Press());
        Assert.Equal(PdfXConformance.PdfX4, options.PdfXConformance);
        Assert.Equal("Custom", options.PdfXOutputIntent!.OutputConditionIdentifier);
    }
}
