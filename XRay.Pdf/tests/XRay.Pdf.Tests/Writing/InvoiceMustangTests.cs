using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// Factur-X and ZUGFeRD 2.x e-invoices validated whole by the Mustang validator: the PDF/A-3 file, the
/// <c>fx</c> XMP properties and their extension schema (ISO 19005-3 §6.6), the associated file (ISO 32000-2 §14.13.3, ISO 19005-3
/// §6.8) and the CII XML of each profile. Skipped when Mustang is absent (<see cref="Mustang"/>); CI's <c>mustang</c> job runs them.
/// </summary>
[Trait("Category", "Mustang")]
public sealed class InvoiceMustangTests
{
    [Theory]
    [InlineData(PdfInvoiceProfile.Minimum, PdfAConformance.PdfA3b)]
    [InlineData(PdfInvoiceProfile.BasicWl, PdfAConformance.PdfA3b)]
    [InlineData(PdfInvoiceProfile.Basic, PdfAConformance.PdfA3b)]
    [InlineData(PdfInvoiceProfile.EN16931, PdfAConformance.PdfA3b)]
    [InlineData(PdfInvoiceProfile.EN16931, PdfAConformance.PdfA3u)]
    [InlineData(PdfInvoiceProfile.Extended, PdfAConformance.PdfA3b)]
    [InlineData(PdfInvoiceProfile.XRechnung, PdfAConformance.PdfA3b)]
    public void An_e_invoice_of_each_profile_passes_mustang(PdfInvoiceProfile profile, PdfAConformance conformance)
    {
        using PdfDocument document = Invoice(profile);

        byte[] saved = PdfA2u3bConformanceTests.Save(document, conformance);

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Empty(Mustang.Errors(saved));
    }

    [Fact]
    public void An_e_invoice_replaced_by_an_incremental_update_passes_mustang()
    {
        using PdfDocument document = Invoice(PdfInvoiceProfile.Basic);
        using PdfDocument reopened = PdfDocument.Open(PdfA2u3bConformanceTests.Save(document, PdfAConformance.PdfA3b));
        reopened.AttachInvoice(CiiInvoices.For(PdfInvoiceProfile.EN16931), new PdfInvoiceOptions().WithProfile(PdfInvoiceProfile.EN16931));

        byte[] updated = PdfA2u3bConformanceTests.Save(reopened, PdfAConformance.PdfA3b, incremental: true);

        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Empty(Mustang.Errors(updated));
    }

    [Theory]
    [InlineData(PdfInvoiceProfile.Minimum)]
    [InlineData(PdfInvoiceProfile.BasicWl)]
    [InlineData(PdfInvoiceProfile.Basic)]
    [InlineData(PdfInvoiceProfile.EN16931)]
    [InlineData(PdfInvoiceProfile.Extended)]
    [InlineData(PdfInvoiceProfile.XRechnung)]
    public void Each_sample_invoice_is_accepted_and_read_back_with_its_profile(PdfInvoiceProfile profile)
    {
        // Runs everywhere (no Mustang): the samples the Mustang job validates are well-formed CII that AttachInvoice accepts.
        using PdfDocument document = Invoice(profile);

        using PdfDocument reopened = PdfDocument.Open(PdfA2u3bConformanceTests.Save(document, PdfAConformance.PdfA3b));

        PdfInvoiceAttachment invoice = reopened.ExtractInvoice()!;
        Assert.Equal(profile, invoice.Profile);
        Assert.Equal(CiiInvoices.For(profile), invoice.GetXml().ToArray());
    }

    private static PdfDocument Invoice(PdfInvoiceProfile profile)
    {
        PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Invoice INV-2026-0042";
        PdfA2u3bConformanceTests.DrawRgbSquare(document);
        document.AttachInvoice(CiiInvoices.For(profile), new PdfInvoiceOptions().WithProfile(profile));
        return document;
    }
}
