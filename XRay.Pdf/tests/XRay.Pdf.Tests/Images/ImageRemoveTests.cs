using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.Tests.Images.ImageEditSamples;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Removing images from existing content: a <c>Do</c>, an inline image, a marked-content sequence the image is alone in
/// with its structure reference and the <c>Figure</c> element left empty, and every use of an image XObject across the document.
/// ISO 32000-2 §8.9.5, §8.9.7, §14.6 and §14.7.5.
/// </summary>
public sealed class ImageRemoveTests
{
    [Fact]
    public void Removing_a_placement_removes_its_Do_and_keeps_the_rest()
    {
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q 0 0 5 5 re f q 50 0 0 50 200 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        IReadOnlyList<ExtractedImage> before = page.ExtractImages();

        page.RemoveImage(before[0]);

        ExtractedImage left = Assert.Single(page.ExtractImages());
        Assert.Equal(Entries(before[1].Ctm), Entries(left.Ctm));
        string content = PageContent(document);
        Assert.Contains("0 0 5 5 re f", content, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(content, "Do"));
    }

    [Fact]
    public void Removing_an_inline_image_removes_it_whole()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("inline-image.pdf"));
        PdfPage page = document.Pages[0];

        page.RemoveImage(Assert.Single(page.ExtractImages()));

        Assert.Empty(page.ExtractImages());
        string content = PageContent(document);
        Assert.DoesNotContain("BI", content, StringComparison.Ordinal);
        Assert.DoesNotContain("EI", content, StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_alone_in_a_marked_content_sequence_takes_the_sequence_its_reference_and_the_empty_Figure_along()
    {
        using PdfDocument document = PdfDocument.Open(TaggedFile());
        PdfPage page = document.Pages[0];
        Assert.Equal(["Document", "Figure", "P"], ElementTypes(document));

        page.RemoveImage(Assert.Single(page.ExtractImages()));

        string content = PageContent(document);
        Assert.DoesNotContain("Figure", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Do", content, StringComparison.Ordinal);
        Assert.Contains("/P <</MCID 1>> BDC 0 0 10 10 re f EMC", content, StringComparison.Ordinal);
        Assert.Equal(["Document", "P"], ElementTypes(document));
        Assert.True(document.StructureTree!.ParentTree!.TryGetValue(0, out CosObject? parents));
        Assert.IsType<CosNull>(((CosArray)document.Resolve(parents))[0]);
    }

    [Fact]
    public void An_image_sharing_its_marked_content_sequence_leaves_the_sequence()
    {
        using PdfDocument document = Open("/Figure <</MCID 0>> BDC q 100 0 0 100 0 0 cm /Im0 Do Q 0 0 5 5 re f EMC");
        PdfPage page = document.Pages[0];

        page.RemoveImage(Assert.Single(page.ExtractImages()));

        Assert.Matches(@"^/Figure <</MCID 0>> BDC q 100 0 0 100 0 0 cm\s+Q 0 0 5 5 re f EMC$", PageContent(document));
    }

    [Fact]
    public void Removing_an_image_document_wide_removes_every_paint_and_entry()
    {
        // Painted on the page, alone in a sequence, and inside a form; the form's other content stays.
        using PdfDocument document = Open(
            "/Artifact BMC q 100 0 0 100 0 0 cm /Im0 Do Q EMC /Fm0 Do 0 0 5 5 re f",
            "/XObject << /Im0 5 0 R /Fm0 6 0 R >>",
            Form("0 0 1 1 re f q 100 0 0 50 0 0 cm /Im0 Do Q"));
        PdfPage page = document.Pages[0];
        PdfImage image = page.ExtractImages(new ImageExtractionOptions().WithArtifacts())[0].Image;

        Assert.Equal(2, document.RemoveImage(image));

        Assert.Empty(page.ExtractImages(new ImageExtractionOptions().WithArtifacts()));
        Assert.Matches(@"^\s*/Fm0 Do 0 0 5 5 re f$", PageContent(document));
        Assert.Null(XObject(document, page.Resources!, "Im0"));
        var form = (CosStream)XObject(document, page.Resources!, "Fm0")!;
        Assert.Matches(@"^0 0 1 1 re f q 100 0 0 50 0 0 cm\s+Q$", System.Text.Encoding.Latin1.GetString(document.DecodeStream(form).Span));
    }

    /// <summary>A tagged page: a <c>Figure</c> (MCID 0) holding only the image, then a <c>P</c> (MCID 1) holding a rectangle.</summary>
    private static byte[] TaggedFile() => ContentSamples.File(
    [
        "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R /StructParents 0 >>",
        ContentSamples.Stream("/Figure <</MCID 0>> BDC q 100 0 0 100 72 600 cm /Im0 Do Q EMC /P <</MCID 1>> BDC 0 0 10 10 re f EMC"),
        Image,
        "<< /Type /StructTreeRoot /K [7 0 R] /ParentTree << /Nums [0 [8 0 R 9 0 R]] >> >>",
        "<< /Type /StructElem /S /Document /P 6 0 R /K [8 0 R 9 0 R] >>",
        "<< /Type /StructElem /S /Figure /P 7 0 R /Pg 3 0 R /K 0 /Alt (A logo) >>",
        "<< /Type /StructElem /S /P /P 7 0 R /Pg 3 0 R /K 1 >>",
    ]);
}
