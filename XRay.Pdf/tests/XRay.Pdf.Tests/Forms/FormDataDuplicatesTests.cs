using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// Form data options the viewers use: keeping an annotation of the same name instead of replacing it, exporting only some
/// annotations, and the source file a file names (ISO 32000-2 §12.7.8.3.1 and §12.7.8.3.4).
/// </summary>
public sealed class FormDataDuplicatesTests
{
    private static PdfFormDataOptions Annotations() => new PdfFormDataOptions().WithFields(false).WithAnnotations();

    [Fact]
    public void A_duplicate_name_is_skipped_with_its_popup_and_replies_attach_to_the_annotation_kept()
    {
        using PdfDocument document = FormDataFixture.Create();
        byte[] file = Corpus.Bytes("form-data.xfdf");
        _ = FormDataFixture.Import(document, file, Annotations());
        int count = document.Pages[0].Annotations.Count;
        PdfAnnotation note = document.Pages[0].Annotations.Single(annotation => annotation.Name == "note-1");

        PdfFormDataImport import = FormDataFixture.Import(document, file, Annotations().WithReplaceExisting(false));

        Assert.Equal(["note-1", "reply-1", "highlight-1", "ink-1"], import.AnnotationsSkipped.Select(annotation => annotation.Name));
        Assert.Empty(import.AnnotationsAdded);
        Assert.Empty(import.AnnotationsReplaced);
        Assert.Equal(count, document.Pages[0].Annotations.Count); // the note's pop-up went with it
        Assert.Same(note.Dictionary, document.Pages[0].Annotations.Single(annotation => annotation.Name == "note-1").Dictionary);
        Assert.All(import.Diagnostics, diagnostic => Assert.Equal((FormDiagnostics.FormDataAnnotationSkipped.Name, DiagnosticSeverity.Information), (diagnostic.Code, diagnostic.Severity)));
        Assert.Equal("form.pdf", import.SourceFile);
    }

    [Fact]
    public void A_reply_in_the_file_to_a_skipped_annotation_replies_to_the_one_kept()
    {
        using PdfDocument document = FormDataFixture.Create();
        _ = FormDataFixture.Import(document, Corpus.Bytes("form-data.fdf"), Annotations().WithFormat(PdfFormDataFormat.Fdf));
        PdfAnnotation note = document.Pages[0].Annotations.Single(annotation => annotation.Name == "note-1");
        foreach (PdfAnnotation reply in document.Pages[0].Annotations.Where(annotation => annotation.Name != "note-1" && annotation is PdfMarkupAnnotation).ToList())
        {
            document.Pages[0].RemoveAnnotation(reply);
        }

        PdfFormDataImport import = FormDataFixture.Import(document, Corpus.Bytes("form-data.fdf"), Annotations().WithFormat(PdfFormDataFormat.Fdf).WithReplaceExisting(false));

        Assert.Equal(["note-1"], import.AnnotationsSkipped.Select(annotation => annotation.Name));
        PdfMarkupAnnotation added = Assert.IsAssignableFrom<PdfMarkupAnnotation>(Assert.Single(import.AnnotationsAdded));
        Assert.Same(note.Dictionary, added.InReplyTo?.Dictionary);
        Assert.Equal("form.pdf", import.SourceFile);
    }

    [Theory]
    [InlineData(PdfFormDataFormat.Xfdf)]
    [InlineData(PdfFormDataFormat.Fdf)]
    public void An_annotation_filter_exports_only_what_it_accepts_with_the_popups_of_those(PdfFormDataFormat format)
    {
        using PdfDocument source = FormDataFixture.Create();
        _ = FormDataFixture.Import(source, Corpus.Bytes("form-data.xfdf"), Annotations());

        byte[] file = FormDataFixture.Export(source, Annotations().WithFormat(format).WithAnnotationFilter(annotation => annotation.Name == "note-1"));

        using PdfDocument target = FormDataFixture.Create();
        PdfFormDataImport import = FormDataFixture.Import(target, file, Annotations().WithFormat(format));
        Assert.Equal(["Text", "Popup"], import.AnnotationsAdded.Select(annotation => annotation.Kind.ToString()).Order(StringComparer.Ordinal).Reverse());
        Assert.Null(import.SourceFile);
        Assert.DoesNotContain("highlight-1", Encoding.Latin1.GetString(file), StringComparison.Ordinal);
    }
}
