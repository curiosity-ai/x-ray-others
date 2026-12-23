using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// A save that asks for no PDF/A level of a document that already claims one: the save checks no PDF/A rule, so it
/// writes the claim unchanged and reports <c>PdfAClaimNotChecked</c>, an information diagnostic naming the level claimed and the
/// option that keeps it checked; strict mode does not throw on it, and a save that asks for a level or of an unclaimed document does
/// not report it.
/// </summary>
public sealed class PdfAClaimNotCheckedTests
{
    private static byte[] Archived(PdfAConformance level)
    {
        using PdfDocument created = PdfDocument.Create();
        created.Properties.Title = "Archive";
        return PdfXConformanceTests.Save(created, new PdfSaveOptions().WithPdfAConformance(level));
    }

    private static IEnumerable<Diagnostic> NotChecked(PdfDocument document) =>
        document.Diagnostics.Where(diagnostic => diagnostic.Code == SavingDiagnostics.PdfAClaimNotChecked.Name);

    [Fact]
    public void A_claimed_document_saved_without_a_level_keeps_the_claim_and_reports_it_once()
    {
        using PdfDocument document = PdfDocument.Open(Archived(PdfAConformance.PdfA2b));

        byte[] saved = PdfXConformanceTests.Save(document, new PdfSaveOptions());

        Diagnostic notChecked = Assert.Single(NotChecked(document));
        Assert.Equal(DiagnosticSeverity.Information, notChecked.Severity);
        Assert.Contains("keeps the document's PDF/A-2b identification", notChecked.Message, StringComparison.Ordinal);
        Assert.Contains("the PDF/A rules were not checked", notChecked.Message, StringComparison.Ordinal);
        Assert.Contains("Save with WithPdfAConformance(PdfAConformance.PdfA2b) to keep the claim checked", notChecked.Message, StringComparison.Ordinal);
        Assert.Contains("ValidatePdfA", notChecked.Message, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfAPart);
        Assert.Equal("B", reopened.Metadata.Packet.PdfAConformance);
    }

    [Fact]
    public void An_edit_that_breaks_the_claim_is_written_with_the_claim_and_the_diagnostic_points_at_it()
    {
        using PdfDocument document = PdfDocument.Open(Archived(PdfAConformance.PdfA2b));
        DrawStandard14Text(document);

        byte[] saved = PdfXConformanceTests.Save(document, new PdfSaveOptions());

        _ = Assert.Single(NotChecked(document));
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name || diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfAPart);
        Assert.NotEmpty(reopened.ValidatePdfA().Violations);
    }

    [Fact]
    public void The_suggested_level_is_the_one_claimed()
    {
        using PdfDocument document = PdfDocument.Open(Archived(PdfAConformance.PdfA4));

        _ = PdfXConformanceTests.Save(document, new PdfSaveOptions());

        Diagnostic notChecked = Assert.Single(NotChecked(document));
        Assert.Contains("keeps the document's PDF/A-4 identification", notChecked.Message, StringComparison.Ordinal);
        Assert.Contains("WithPdfAConformance(PdfAConformance.PdfA4)", notChecked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_incremental_update_of_a_claimed_document_reports_it_too()
    {
        using PdfDocument document = PdfDocument.Open(Archived(PdfAConformance.PdfA2b));
        document.Properties.Title = "Edited";

        byte[] saved = PdfXConformanceTests.Save(document, new PdfSaveOptions().WithIncrementalUpdate(true));

        _ = Assert.Single(NotChecked(document));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfAPart);
    }

    [Fact]
    public void Strict_mode_saves_and_reports_it_without_throwing()
    {
        using PdfDocument strict = PdfDocument.Open(Archived(PdfAConformance.PdfA2b), new PdfOptions().UseStrict());

        byte[] saved = PdfXConformanceTests.Save(strict, new PdfSaveOptions());

        _ = Assert.Single(NotChecked(strict));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfAPart);
    }

    [Fact]
    public void A_document_without_a_claim_reports_nothing()
    {
        using PdfDocument document = PdfDocument.Create();
        DrawStandard14Text(document);

        _ = PdfXConformanceTests.Save(document, new PdfSaveOptions());

        Assert.Empty(NotChecked(document));
    }

    [Fact]
    public void A_save_that_asks_for_a_level_does_not_report_it()
    {
        using PdfDocument conformant = PdfDocument.Open(Archived(PdfAConformance.PdfA2b));
        _ = PdfXConformanceTests.Save(conformant, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));
        Assert.Empty(NotChecked(conformant));

        using PdfDocument broken = PdfDocument.Open(Archived(PdfAConformance.PdfA2b));
        DrawStandard14Text(broken);
        _ = PdfXConformanceTests.Save(broken, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));
        Assert.Empty(NotChecked(broken));
        Assert.Contains(broken.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name);
    }

    private static void DrawStandard14Text(PdfDocument document)
    {
        using PdfCanvas canvas = document.Pages[0].CreateCanvas();
        canvas.BeginText();
        canvas.SetFont(document.GetStandard14Font(Standard14Font.Helvetica), 12);
        canvas.MoveText(72, 720);
        canvas.ShowText("Hello");
        canvas.EndText();
    }
}
