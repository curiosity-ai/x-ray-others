using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Graphics;
using XRay.Pdf.Tests.Writing;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Annotations;

/// <summary>
/// Creating caret, file attachment and custom-appearance stamp annotations. ISO 32000-2 §12.5.6.11 (Table 183),
/// §12.5.6.12 (Table 184), §12.5.6.15 (Table 187) and §12.5.5.
/// </summary>
public sealed class AnnotationCreatorTests
{
    private static readonly PdfEngine Strict = new(new PdfOptions().UseStrict());
    private static readonly PdfRectangle Box = new(300, 250, 500, 350);

    [Theory]
    [InlineData(PdfCaretSymbol.None, "None")]
    [InlineData(PdfCaretSymbol.Paragraph, "P")]
    public void A_caret_writes_its_symbol_and_zero_differences_and_draws_a_blue_caret(PdfCaretSymbol symbol, string name)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCaretAnnotation caret = document.Pages[0].AddCaretAnnotation(new PdfRectangle(100, 600, 120, 620), symbol, new PdfAnnotationOptions().WithTitle("Editor"));

        Assert.Equal(new CosName(name), caret.Dictionary[new CosName("Sy")]);
        Assert.Equal(new PdfDeviceColor(0, 0, 1), caret.Color);
        Assert.False(caret.Dictionary.ContainsKey(new CosName("BS")));
        string content = Content(caret);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        // The wedge alone, or the wedge and the pilcrow's four shapes.
        Assert.Equal(symbol == PdfCaretSymbol.Paragraph ? 5 : 1, Fills(content));

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfCaretAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal(symbol, read.Symbol);
        Assert.Equal(new PdfRectangleDifferences(0, 0, 0, 0), read.RectangleDifferences);
        Assert.Equal("Editor", read.Title);
        Assert.Equal(new PdfRectangle(100, 600, 120, 620), read.Rect);
        Assert.Equal(content, Content(read));
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void The_caret_overload_without_a_symbol_writes_none_and_an_undefined_symbol_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        Assert.Equal(PdfCaretSymbol.None, page.AddCaretAnnotation(new PdfRectangle(10, 10, 20, 20)).Symbol);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddCaretAnnotation(new PdfRectangle(10, 10, 20, 20), (PdfCaretSymbol)7));
        Assert.Single(page.Annotations);
    }

    [Theory]
    [InlineData("PushPin")]
    [InlineData("Graph")]
    [InlineData("Paperclip")]
    [InlineData("Tag")]
    public void A_file_attachment_writes_its_file_and_icon_and_draws_a_20_point_icon(string icon)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFileSpecification file = document.CreateEmbeddedFile("data.csv", "a,b\n1,2\n"u8, new PdfEmbeddedFileOptions().WithMediaType("text/csv").WithDescription("The figures"));
        PdfFileAttachmentAnnotation attachment = document.Pages[0].AddFileAttachmentAnnotation(new PdfRectangle(50, 700, 70, 720), file, icon);

        Assert.Same(file.Reference, attachment.Dictionary[new CosName("FS")]);
        Assert.Equal("The figures", attachment.Contents);
        PdfFormXObject appearance = attachment.GetAppearance()!;
        Assert.Equal(new PdfRectangle(0, 0, 20, 20), appearance.BoundingBox);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfFileAttachmentAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal(icon, read.IconName);
        Assert.Equal("data.csv", read.FileSpecification!.FileName);
        Assert.Equal("a,b\n1,2\n"u8.ToArray(), read.FileSpecification.EmbeddedFile!.Decode().ToArray());
        Assert.Equal("The figures", read.Contents);
        Assert.Equal(new Matrix(1, 0, 0, 1, 50, 700), read.GetAppearanceMatrix(read.GetAppearance()!));
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void Each_standard_icon_draws_differently_and_another_name_is_kept_and_drawn_as_the_push_pin()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFileSpecification file = document.CreateEmbeddedFile("notes.txt", "notes"u8);
        PdfPage page = document.Pages[0];
        string[] icons = ["PushPin", "Graph", "Paperclip", "Tag"];
        string[] drawn = [.. icons.Select(icon => Content(page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, icon)))];
        Assert.Equal(icons.Length, drawn.Distinct().Count());

        PdfFileAttachmentAnnotation custom = page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, "Spreadsheet");
        Assert.Equal("Spreadsheet", custom.IconName);
        Assert.Equal(drawn[0], Content(custom));

        PdfFileAttachmentAnnotation pin = page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file);
        Assert.Equal("PushPin", pin.IconName);
        // No description: the contents are the file's name.
        Assert.Equal("notes.txt", pin.Contents);
    }

    [Fact]
    public void The_options_contents_win_over_the_files_description()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFileSpecification file = document.CreateEmbeddedFile("notes.txt", "notes"u8, new PdfEmbeddedFileOptions().WithDescription("Described"));
        PdfFileAttachmentAnnotation attachment = document.Pages[0].AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, "PushPin", new PdfAnnotationOptions().WithContents("Mine"));
        Assert.Equal("Mine", attachment.Contents);
    }

    [Fact]
    public void An_empty_or_missing_icon_name_or_file_is_refused_and_nothing_changes()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFileSpecification file = document.CreateEmbeddedFile("notes.txt", "notes"u8);
        PdfPage page = document.Pages[0];
        Assert.Throws<ArgumentException>(() => page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, ""));
        Assert.Throws<ArgumentNullException>(() => page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, (string)null!));
        Assert.Throws<ArgumentNullException>(() => page.AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), null!));
        Assert.Empty(page.Annotations);
    }

    [Fact]
    public void A_file_specification_of_another_document_is_copied()
    {
        using PdfDocument source = PdfDocument.Create();
        PdfFileSpecification file = source.CreateEmbeddedFile("report.txt", "report"u8, new PdfEmbeddedFileOptions().WithDescription("Report"));
        using PdfDocument document = PdfDocument.Create();
        PdfFileAttachmentAnnotation attachment = document.Pages[0].AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file, "Paperclip");

        var reference = Assert.IsType<CosReference>(attachment.Dictionary[new CosName("FS")]);
        Assert.NotSame(file.Dictionary, document.Resolve(reference));
        Assert.Equal("Report", attachment.Contents);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfFileAttachmentAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal("report"u8.ToArray(), read.FileSpecification!.EmbeddedFile!.Decode().ToArray());
        Assert.Equal("Report", read.FileSpecification.Description);
    }

    [Fact]
    public void An_image_stamp_on_pdf_2_0_writes_the_stamp_image_intent_and_no_name()
    {
        using PdfDocument document = PdfDocument.Create();
        Assert.Equal(new PdfVersion(2, 0), document.Version);
        PdfImage image = Image(document, 4, 2);
        PdfStampAnnotation stamp = document.Pages[0].AddImageStampAnnotation(Box, image, new PdfAnnotationOptions().WithSubject("Signed"));

        Assert.Equal(new CosName("StampImage"), stamp.Intent);
        Assert.False(stamp.Dictionary.ContainsKey(new CosName("Name")));
        // 4 by 2 into 200 by 100: the whole rectangle.
        Assert.Contains("200 0 0 100 300 250 cm", Content(stamp), StringComparison.Ordinal);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfStampAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal(new CosName("StampImage"), read.Intent);
        Assert.Null(read.IconName);
        Assert.Equal("Signed", read.Subject);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void An_image_stamp_on_pdf_1_7_writes_neither_intent_nor_name_and_does_not_raise_the_version()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        Assert.Equal(new PdfVersion(1, 7), document.Version);
        PdfStampAnnotation stamp = document.Pages[0].AddImageStampAnnotation(Box, Image(document, 1, 1));

        Assert.Null(stamp.Intent);
        Assert.False(stamp.Dictionary.ContainsKey(new CosName("Name")));
        // 1 by 1 into 200 by 100: 100 square, centered across.
        Assert.Contains("100 0 0 100 350 250 cm", Content(stamp), StringComparison.Ordinal);

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document));
        Assert.Equal(new PdfVersion(1, 7), reopened.Version);
        Assert.Null(Assert.IsType<PdfStampAnnotation>(Assert.Single(reopened.Pages[0].Annotations)).Intent);
    }

    [Fact]
    public void Regenerating_a_custom_stamp_keeps_its_appearance_and_a_named_stamp_draws_its_name()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        PdfStampAnnotation image = document.Pages[0].AddImageStampAnnotation(Box, Image(document, 1, 1));
        CosStream before = image.GetAppearance()!.Stream;
        Assert.False(image.RegenerateAppearance());
        Assert.Same(before, image.GetAppearance()!.Stream);

        PdfStampAnnotation named = document.Pages[0].AddStampAnnotation(Box, "NotApproved");
        Assert.Contains("(NOT APPROVED) Tj", Content(named), StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_mask_is_painted_in_the_annotation_color()
    {
        using PdfDocument document = PdfDocument.Create();
        var mask = new CosStream(
            new CosDictionary
            {
                [KnownNames.Type] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Image"),
                [new CosName("Width")] = new CosInteger(8),
                [new CosName("Height")] = new CosInteger(1),
                [new CosName("ImageMask")] = CosBoolean.True,
            },
            new byte[] { 0x0F });
        PdfImage image = PdfImage.Create(document, document.AddObject(mask))!;
        Assert.True(image.IsImageMask);

        PdfStampAnnotation stamp = document.Pages[0].AddImageStampAnnotation(Box, image, new PdfAnnotationOptions().WithColor(new PdfDeviceColor(0, 0.5, 0)));

        string content = Content(stamp);
        Assert.True(content.IndexOf("0 0.5 0 rg", StringComparison.Ordinal) is >= 0 and var fill && fill < content.IndexOf(" Do", StringComparison.Ordinal), content);
    }

    [Fact]
    public void An_image_of_another_document_is_copied_and_an_inline_image_is_refused()
    {
        using PdfDocument source = PdfDocument.Create();
        PdfImage image = Image(source, 2, 2);
        using PdfDocument document = PdfDocument.Create();
        PdfStampAnnotation stamp = document.Pages[0].AddImageStampAnnotation(Box, image);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        PdfFormXObject appearance = Assert.Single(reopened.Pages[0].Annotations).GetAppearance()!;
        var images = (CosDictionary)reopened.Resolve(appearance.Resources![new CosName("XObject")]);
        var copied = Assert.IsType<CosStream>(reopened.Resolve(Assert.Single(images).Value));
        Assert.Equal(new CosInteger(2), copied.Dictionary[new CosName("Width")]);
        Assert.NotNull(stamp.GetAppearance());
    }

    [Fact]
    public void A_form_stamp_uses_the_form_and_maps_a_foreign_bounding_box_onto_the_rectangle()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFormXObject form = document.CreateFormXObject(new PdfRectangle(-50, -25, 50, 25));
        using (PdfCanvas canvas = form.CreateCanvas())
        {
            canvas.SetFillColor(PdfColor.FromRgb(0, 0, 1));
            canvas.Rectangle(-50, -25, 100, 50);
            canvas.Fill();
        }

        PdfStampAnnotation stamp = document.Pages[0].AddFormStampAnnotation(Box, form, new PdfAnnotationOptions().WithTitle("Clerk").WithOpacity(0.5));

        Assert.Same(form.Reference, ((CosDictionary)stamp.Dictionary[new CosName("AP")])[new CosName("N")]);
        Assert.False(stamp.Dictionary.ContainsKey(new CosName("Name")));
        Assert.False(stamp.Dictionary.ContainsKey(new CosName("IT")));

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfStampAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Matrix matrix = read.GetAppearanceMatrix(read.GetAppearance()!)!.Value;
        Assert.Equal(new PathPoint(300, 250), matrix.Transform(-50, -25));
        Assert.Equal(new PathPoint(500, 350), matrix.Transform(50, 25));
        Assert.Equal(("Clerk", 0.5), (read.Title, read.StrokingOpacity));
        Assert.False(read.RegenerateAppearance());
    }

    [Fact]
    public void A_form_of_another_document_is_copied_and_a_form_without_area_is_refused()
    {
        using PdfDocument source = PdfDocument.Create();
        PdfFormXObject form = source.CreateFormXObject(new PdfRectangle(0, 0, 10, 10));
        using PdfDocument document = PdfDocument.Create();
        PdfStampAnnotation stamp = document.Pages[0].AddFormStampAnnotation(Box, form);
        PdfFormXObject appearance = stamp.GetAppearance()!;
        Assert.NotSame(form.Stream, appearance.Stream);
        Assert.Equal(new PdfRectangle(0, 0, 10, 10), appearance.BoundingBox);

        PdfFormXObject flat = document.CreateFormXObject(new PdfRectangle(0, 0, 10, 0));
        Assert.Throws<ArgumentException>(() => document.Pages[0].AddFormStampAnnotation(Box, flat));
        Assert.Single(document.Pages[0].Annotations);
    }

    [Fact]
    public void A_rectangle_without_area_is_refused_by_every_new_creator()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        var flat = new PdfRectangle(10, 10, 10, 30);
        PdfFileSpecification file = document.CreateEmbeddedFile("notes.txt", "notes"u8);
        Assert.Throws<InvalidOperationException>(() => page.AddCaretAnnotation(flat));
        Assert.Throws<InvalidOperationException>(() => page.AddFileAttachmentAnnotation(flat, file));
        Assert.Throws<InvalidOperationException>(() => page.AddImageStampAnnotation(flat, Image(document, 1, 1)));
        Assert.Throws<InvalidOperationException>(() => page.AddFormStampAnnotation(flat, document.CreateFormXObject(new PdfRectangle(0, 0, 1, 1))));
        Assert.Empty(page.Annotations);
    }

    [Fact]
    public void A_pdf_a_2b_save_reports_the_embedded_file_of_a_file_attachment()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfFileSpecification file = document.CreateEmbeddedFile("notes.txt", "notes"u8);
        document.Pages[0].AddFileAttachmentAnnotation(new PdfRectangle(10, 10, 30, 30), file);

        CanvasTests.Save(document, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));

        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name && diagnostic.Message.Contains("veraPDF rule 6.8-5,", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_new_creation_on_one_page_passes_qpdf_and_the_corpus_file_reads_as_before()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        page.AddCaretAnnotation(new PdfRectangle(10, 10, 20, 20), PdfCaretSymbol.Paragraph);
        page.AddFileAttachmentAnnotation(new PdfRectangle(30, 10, 50, 30), document.CreateEmbeddedFile("notes.txt", "notes"u8), "Tag");
        page.AddImageStampAnnotation(Box, Image(document, 3, 2));
        page.AddFormStampAnnotation(new PdfRectangle(100, 100, 200, 150), document.CreateFormXObject(new PdfRectangle(0, 0, 1, 1)));

        (int exitCode, string output) = ExternalTool.Run("qpdf", CanvasTests.Saved(document), "--check");
        Assert.True(exitCode == 0, output);

        using PdfDocument corpus = PdfDocument.Open(Corpus.Path("annotations-subtypes.pdf"));
        Assert.Equal(PdfCaretSymbol.Paragraph, corpus.Pages[0].Annotations.OfType<PdfCaretAnnotation>().Single().Symbol);
        Assert.NotNull(corpus.Pages[0].Annotations.OfType<PdfFileAttachmentAnnotation>().Single().FileSpecification);
    }

    private static PdfImage Image(PdfDocument document, int width, int height) =>
        document.CreateImage(new byte[width * height * 3], new PdfImageLayout(width, height, PdfDeviceRgbColorSpace.Instance, 8), PdfImageCompression.Flate);

    private static string Content(PdfAnnotation annotation) => Encoding.Latin1.GetString(annotation.GetAppearance()!.Decode().Span);

    private static int Fills(string content) => content.Split('\n', ' ').Count(token => token == "f");
}
