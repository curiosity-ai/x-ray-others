using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;
using XRay.Pdf.Signatures;
using XRay.Pdf.Tests.Signatures;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// A save limited to a PDF version (<see cref="PdfSaveOptions.MaximumVersion"/>, issue 687 upstream): the header is lowered to the limit, and
/// a feature, conformance level or incremental update that needs a later version is refused in either mode, never rewritten.
/// ISO 32000-2 §7.5.2, §7.7.2 Table 29, §7.5.6, §7.12; ADR 0003.
/// </summary>
public sealed class VersionCeilingTests
{
    private static readonly PdfVersion Pdf13 = new(1, 3);
    private static readonly PdfVersion Pdf14 = new(1, 4);
    private static readonly PdfVersion Pdf16 = new(1, 6);
    private static readonly PdfVersion Pdf17 = new(1, 7);
    private static readonly PdfVersion Pdf20 = new(2, 0);
    private static readonly CosName Info = new("Info");

    [Fact]
    public void A_new_canvas_drawn_document_saved_with_a_ceiling_of_1_4_has_header_1_4_and_a_classic_cross_reference_table()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(document);
        document.Properties.Title = "Ceiling";

        byte[] saved = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf14));

        Assert.Equal("1.4", HeaderVersion(saved));
        string text = Encoding.Latin1.GetString(saved);
        Assert.Contains("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/XRef", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/ObjStm", text, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(Pdf14, reopened.Version);
        Assert.Null(reopened.CatalogVersion);
        Assert.Empty(reopened.Diagnostics);

        // The PDF 1.7 metadata layout PDF/A-2 uses: the title is in the Info dictionary again, beside the packet, and the dates
        // have the terminating apostrophe of PDF 1.7 and earlier (§7.9.4).
        var info = (CosDictionary)reopened.Resolve(reopened.Trailer[Info]);
        Assert.Equal("Ceiling", ((CosString)reopened.Resolve(info[new CosName("Title")])).DecodeText());
        string modified = Encoding.ASCII.GetString(((CosString)reopened.Resolve(info[new CosName("ModDate")])).Bytes);
        Assert.True(modified.EndsWith('\'') || modified.EndsWith('Z'), modified);
        Assert.Equal("Ceiling", reopened.Properties.Title);
    }

    [Fact]
    public void The_1_4_output_passes_qpdf_check()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(document);

        byte[] saved = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf14));

        (int exitCode, string output) = ExternalTool.Run("qpdf", saved, "--check");
        Assert.True(exitCode == 0, output);
        Assert.Contains("PDF Version: 1.4", output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_cross_reference_stream_under_1_4_is_refused_naming_the_layout_that_avoids_it()
    {
        using PdfDocument document = PdfDocument.Create();
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(
            output,
            new PdfSaveOptions().WithMaximumVersion(Pdf14).WithCrossReferenceLayout(PdfCrossReferenceLayout.StreamWithObjectStreams)));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains("a cross-reference stream", refused.Message, StringComparison.Ordinal);
        Assert.Contains("object streams", refused.Message, StringComparison.Ordinal);
        Assert.Contains("PdfCrossReferenceLayout.Table", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_aes_256_document_under_1_6_is_refused_in_either_mode_naming_aes_256(bool strict)
    {
        PdfOptions options = strict ? new PdfOptions().UseStrict() : new PdfOptions();
        using PdfDocument document = PdfDocument.Create(options);
        PdfA2u3bConformanceTests.DrawRgbSquare(document);
        string before = CosSnapshot.Of(document);
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(
            output,
            new PdfSaveOptions().WithMaximumVersion(Pdf16).WithEncryption(new PdfEncryptionOptions("user", "owner"))));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, refused.Diagnostic.Severity);
        Assert.Contains("AES-256 encryption (V 5) (ISO 32000-2 §7.6.2, Table 20) needs PDF 2.0", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AES-128", refused.Message, StringComparison.Ordinal);
        Assert.Contains("PDF 1.6", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        Assert.Equal(before, CosSnapshot.Of(document));
    }

    [Fact]
    public void Aes_128_under_1_6_is_written_with_header_1_6()
    {
        using PdfDocument document = PdfDocument.Create();

        byte[] saved = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf16)
            .WithEncryption(new PdfEncryptionOptions("user", "owner").WithAlgorithm(PdfEncryptionAlgorithm.Aes128)));

        Assert.Equal("1.6", HeaderVersion(saved));
        using PdfDocument reopened = new PdfEngine().Open(saved, new PdfPassword("user"));
        Assert.Equal(Pdf16, reopened.Version);
    }

    [Fact]
    public void A_transparency_group_under_1_3_is_refused()
    {
        using PdfDocument document = PdfDocument.Open(new Document.TestPdf { Header = "%PDF-1.3" }.Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Square /Rect [72 600 172 650] /CA 0.5 /AP << /N 5 0 R >> >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Resources << >> /Length 24 >>\nstream\n0 0 1 rg 0 0 100 50 re f\nendstream"));
        Assert.True(document.Flatten(new PdfFlattenOptions().WithAnnotations(true)));
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(output, new PdfSaveOptions().WithMaximumVersion(Pdf13)));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains("a transparency group (Group) (ISO 32000-2 §11.6.6; Tables 31 and 93) needs PDF 1.4", refused.Message, StringComparison.Ordinal);
        Assert.Contains("transparency parameters", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == "VersionRaised");
    }

    [Fact]
    public void A_ceiling_above_the_features_keeps_a_read_document_and_raises_as_without_one()
    {
        using PdfDocument document = PdfDocument.Open(Document.TestPdf.OnePage("/MediaBox [0 0 612 792]", header: "%PDF-1.3"));
        document.Pages[0].AddCaretAnnotation(new PdfRectangle(72, 700, 272, 724), XRay.Pdf.Annotations.PdfCaretSymbol.Paragraph);

        byte[] saved = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf17).WithUpdateModificationDate(false));

        Assert.Equal("1.5", HeaderVersion(saved));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "VersionRaised");
    }

    [Fact]
    public void A_read_document_is_lowered_to_the_ceiling_and_a_later_catalog_version_is_taken_out()
    {
        using PdfDocument document = PdfDocument.Open(Document.TestPdf.OnePage("/MediaBox [0 0 612 792]", "/Version /2.0", header: "%PDF-1.4"));
        Assert.Equal(Pdf20, document.Version);

        byte[] saved = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf17).WithUpdateModificationDate(false));

        Assert.Equal("1.7", HeaderVersion(saved));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Null(reopened.CatalogVersion);
        Assert.Equal(Pdf17, reopened.Version);
    }

    [Fact]
    public void The_ceiling_with_pdf_a_2b_and_1_6_gives_header_1_6()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(document);

        byte[] saved = Save(document, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithMaximumVersion(Pdf16));

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Equal("1.6", HeaderVersion(saved));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(Pdf16, reopened.Version);
        string packet = Encoding.UTF8.GetString(reopened.DecodeStream(reopened.Metadata!.Stream).Span);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", packet, StringComparison.Ordinal);
        Assert.Equal("GTS_PDFA1", Assert.Single(reopened.OutputIntents).Subtype);
    }

    [Fact]
    public void Pdf_a_2b_under_1_3_is_refused_for_what_pdf_a_writes()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(document);
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(
            output,
            new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithMaximumVersion(Pdf13)));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains("needs PDF 1.4", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData("PDF/A-4")]
    [InlineData("PDF/UA-2")]
    [InlineData("WTPDF")]
    public void A_pdf_2_0_conformance_under_1_7_is_refused(string level)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(document);
        PdfSaveOptions options = new PdfSaveOptions().WithMaximumVersion(Pdf17);
        _ = level switch
        {
            "PDF/A-4" => options.WithPdfAConformance(PdfAConformance.PdfA4),
            "PDF/UA-2" => options.WithPdfUAConformance(PdfUAConformance.PdfUA2),
            _ => options.WithWellTaggedConformance(PdfWellTaggedConformance.Reuse),
        };
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(output, options));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains($"{level} (PdfSaveOptions.", refused.Message, StringComparison.Ordinal);
        Assert.Contains("needs PDF 2.0", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void An_incremental_update_refuses_to_lower_a_document_already_above_the_ceiling()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("empty-page.pdf"));
        Assert.Equal(Pdf17, document.Version);
        document.Properties.Title = "Update";
        string before = CosSnapshot.Of(document);
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(
            output,
            new PdfSaveOptions().WithIncrementalUpdate(true).WithMaximumVersion(Pdf16)));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains("already PDF 1.7", refused.Message, StringComparison.Ordinal);
        Assert.Contains("§7.5.6", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        Assert.Equal(before, CosSnapshot.Of(document));
    }

    [Fact]
    public void An_incremental_update_within_the_ceiling_raises_the_catalog_version_and_one_above_it_is_refused()
    {
        using PdfDocument within = PdfDocument.Open(Document.TestPdf.OnePage("/MediaBox [0 0 612 792]", header: "%PDF-1.4"));
        within.Pages[0].AddCaretAnnotation(new PdfRectangle(72, 700, 272, 724), XRay.Pdf.Annotations.PdfCaretSymbol.Paragraph);
        using PdfDocument above = PdfDocument.Open(Document.TestPdf.OnePage("/MediaBox [0 0 612 792]", header: "%PDF-1.4"));
        above.Pages[0].AddCaretAnnotation(new PdfRectangle(72, 700, 272, 724), XRay.Pdf.Annotations.PdfCaretSymbol.Paragraph);
        using var output = new MemoryStream();

        byte[] updated = Save(within, new PdfSaveOptions().WithIncrementalUpdate(true).WithMaximumVersion(Pdf17));
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => above.Save(
            output,
            new PdfSaveOptions().WithIncrementalUpdate(true).WithMaximumVersion(Pdf14)));

        using PdfDocument reopened = PdfDocument.Open(updated);
        Assert.Equal(new PdfVersion(1, 5), reopened.CatalogVersion);
        Assert.Equal(Pdf14, reopened.HeaderVersion);
        Assert.Contains("Caret annotation", refused.Message, StringComparison.Ordinal);
        Assert.Contains("needs PDF 1.5", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        Assert.Null(above.CatalogVersion);
    }

    [Fact]
    public void A_sha_3_signature_extension_counts_its_base_version()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSignedEcdsa("CN=ECDSA signer", ECCurve.NamedCurves.nistP256);
        byte[] signed;
        using (PdfDocument document = PdfDocument.Open(Corpus.Bytes("empty-page.pdf")))
        using (var signing = new MemoryStream())
        {
            document.Sign(signing, new PdfCertificateSigner(certificate), new PdfSignatureOptions().WithDigestAlgorithm(new HashAlgorithmName("SHA3-256")));
            signed = signing.ToArray();
        }

        using PdfDocument reopened = PdfDocument.Open(signed);
        Assert.Contains(reopened.Extensions, extension => extension.Prefix.Value == "ISO_" && extension.ExtensionLevel == 32001);
        using var output = new MemoryStream();

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => reopened.Save(output, new PdfSaveOptions().WithMaximumVersion(Pdf17)));
        byte[] kept = Save(reopened, new PdfSaveOptions().WithMaximumVersion(Pdf20));

        Assert.Equal(SavingDiagnostics.VersionCeilingExceeded.Name, refused.Diagnostic.Code);
        Assert.Contains("the ISO_ developer extension level 32001 (ISO 32000-2 §7.12.4) needs PDF 2.0", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        using PdfDocument again = PdfDocument.Open(kept);
        Assert.Equal(Pdf20, again.Version);
        Assert.Contains(again.Extensions, extension => extension.Prefix.Value == "ISO_" && extension.ExtensionLevel == 32001);
    }

    [Fact]
    public void An_extension_of_pdf_1_7_is_kept_under_1_7_and_refused_under_1_6()
    {
        const string extensions = "/Extensions << /ADBE << /Type /DeveloperExtensions /BaseVersion /1.7 /ExtensionLevel 3 >> >>";
        using PdfDocument document = PdfDocument.Open(Document.TestPdf.OnePage("/MediaBox [0 0 612 792]", extensions, header: "%PDF-1.7"));
        using var output = new MemoryStream();

        byte[] kept = Save(document, new PdfSaveOptions().WithMaximumVersion(Pdf17).WithUpdateModificationDate(false));
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(output, new PdfSaveOptions().WithMaximumVersion(Pdf16)));

        Assert.Equal("1.7", HeaderVersion(kept));
        using PdfDocument reopened = PdfDocument.Open(kept);
        PdfDeveloperExtension extension = Assert.Single(reopened.Extensions);
        Assert.Equal((Pdf17, 3), (extension.BaseVersion!.Value, extension.ExtensionLevel!.Value));
        Assert.Contains("the ADBE developer extension level 3 (ISO 32000-2 §7.12.4) needs PDF 1.7", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Without_a_ceiling_a_new_document_stays_pdf_2_0()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.Equal("2.0", HeaderVersion(Save(document, new PdfSaveOptions())));
        Assert.Null(new PdfSaveOptions().MaximumVersion);
    }

    [Fact]
    public void A_ceiling_outside_1_0_to_2_0_is_rejected()
    {
        var options = new PdfSaveOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaximumVersion(new PdfVersion(0, 9)));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaximumVersion(new PdfVersion(2, 1)));
        Assert.Same(options, options.WithMaximumVersion(new PdfVersion(1, 0)));
        Assert.Null(options.WithMaximumVersion(null).MaximumVersion);
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    /// <summary>The version the header states, read from the bytes (§7.5.2).</summary>
    private static string HeaderVersion(byte[] file)
    {
        string text = Encoding.Latin1.GetString(file, 0, 16);
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        return text[5..8];
    }
}
