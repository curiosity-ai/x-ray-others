using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Forms;

/// <summary>Copying AcroForm values into the XFA datasets of a hybrid form, and removing XFA (ISO 32000-2 Annex K; XFA 3.3 "Data Binding"; issue 692 upstream).</summary>
public sealed class XfaSynchronizeTests
{
    private static readonly string Datasets = Stream("<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><f><a>1</a></f></xfa:data></xfa:datasets>");

    [Theory]
    [InlineData("xfa-hybrid.pdf")]
    [InlineData("xfa-single-stream.pdf")]
    public void A_hybrid_form_filled_through_the_acroform_has_matching_datasets_values(string file)
    {
        byte[] saved;
        using (PdfDocument document = PdfDocument.Open(Corpus.Path(file)))
        {
            PdfAcroForm form = document.AcroForm!;
            ((PdfTextField)form.FindField("form1[0].name[0]")!).SetValue("Grace");
            ((PdfTextField)form.FindField("form1[0].city[0]")!).SetValue("Rome");
            ((PdfCheckBoxField)form.FindField("form1[0].agree[0]")!).SetChecked(false);
            ((PdfTextField)form.FindField("form1[0].notes[0]")!).SetValue("Final");
            ((PdfTextField)form.FindField("form1[0].#subform[0].phone[0]")!).SetValue("555");

            Assert.Equal(4, form.SynchronizeXfaData());

            PdfXfaData data = form.Xfa!.Data!;
            Assert.Equal("Grace", data.GetValue("form1.name"));
            Assert.Equal("Rome", data.GetValue("form1.address.city"));
            Assert.Equal("0", data.GetValue("form1.agree"));
            Assert.Equal("555", data.GetValue("form1.phone"));
            Assert.Equal("Draft", data.GetValue("form1.notes"));
            Assert.Null(data.GetValue("form1.city"));
            Diagnostic skipped = Assert.Single(document.Diagnostics, diagnostic => diagnostic.Code == "XfaDataNotSynchronized");
            Assert.Equal(DiagnosticSeverity.Information, skipped.Severity);
            Assert.Contains("form1[0].notes[0]", skipped.Message, StringComparison.Ordinal);

            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfXfaData reread = reopened.AcroForm!.Xfa!.Data!;
        Assert.Equal(["Grace", "Rome", "0", "Draft", "555"], reread.Paths.Select(reread.GetValue));
    }

    [Fact]
    public void A_form_already_in_sync_keeps_its_datasets_bytes()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf"));
        CosStream stream = document.AcroForm!.Xfa!.Packets[2].Stream;
        byte[] encoded = stream.EncodedData.ToArray();

        Assert.Equal(4, document.AcroForm.SynchronizeXfaData());

        Assert.Equal(encoded, stream.EncodedData.ToArray());
    }

    [Fact]
    public void Without_a_template_fields_match_data_by_name_and_a_missing_group_is_skipped()
    {
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Annots [7 0 R 8 0 R] >>",
            "<< /Fields [6 0 R 9 0 R] /XFA [(datasets) 5 0 R] >>",
            Datasets,
            "<< /T (f) /Kids [7 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [0 0 10 10] /P 3 0 R /Parent 6 0 R /FT /Tx /T (a) /V (2) >>",
            "<< /Type /Annot /Subtype /Widget /Rect [0 20 10 30] /P 3 0 R /Parent 9 0 R /FT /Tx /T (b) /V (3) >>",
            "<< /T (g) /Kids [8 0 R] >>");
        using PdfDocument document = PdfDocument.Open(file);

        Assert.Equal(1, document.AcroForm!.SynchronizeXfaData());

        Assert.Equal("2", document.AcroForm.Xfa!.Data!.GetValue("f.a"));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "XfaDataNotSynchronized");
    }

    [Fact]
    public void A_dynamic_form_is_not_synchronized_and_records_why()
    {
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R /NeedsRendering true >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>",
            "<< /Fields [] /XFA 5 0 R >>",
            Datasets);
        using PdfDocument document = PdfDocument.Open(file);
        PdfXfaForm xfa = document.AcroForm!.Xfa!;

        Assert.Equal(0, document.AcroForm.SynchronizeXfaData());
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "XfaDataNotSynchronized");

        xfa.Data!.SetValue("f.a", "2");
        Assert.Equal("2", document.AcroForm.Xfa!.Data!.GetValue("f.a"));
    }

    [Fact]
    public void Removing_xfa_drops_the_entry_and_needs_rendering_so_the_acroform_is_used()
    {
        byte[] saved;
        using (PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf")))
        {
            document.Catalog[new CosName("NeedsRendering")] = CosBoolean.False;
            document.AcroForm!.Xfa!.RemoveFromDocument();

            Assert.Null(document.AcroForm.Xfa);
            Assert.False(document.Catalog.ContainsKey(new CosName("NeedsRendering")));
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Null(reopened.AcroForm!.Xfa);
        Assert.Empty(reopened.Diagnostics);
        Assert.Equal("Ada", ((PdfTextField)reopened.AcroForm.FindField("form1[0].name[0]")!).Value);
    }

    private static string Stream(string data) => $"<< /Length {data.Length} >>\nstream\n{data}\nendstream";
}
