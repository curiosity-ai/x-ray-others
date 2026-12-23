using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.Tests.Document;

namespace XRay.Pdf.Tests.Security;

/// <summary>
/// ISO 32000-2 Table 31: a page's <c>Contents</c> array is one stream split in parts, so every reader holds its joined data to
/// MaxDecodedLength like one stream (§7.4). Each test gives one reader an array that names one stream many times (issue 934 upstream, after
/// the flatten fuzz finding of the fifth 1.1.0-rc.1 run): the readers that join or walk the array take no more than the limit and
/// record a <c>ContentStreamInvalid</c> diagnostic; the readers that only pass the array's references on decode nothing.
/// </summary>
public sealed class ContentsArrayLimitTests
{
    private const int Limit = 100_000;

    /// <summary>Far below what the unbounded join took (100 MB and the copies of it), far above what a bounded reader needs.</summary>
    private const long AllocationBound = 20_000_000;

    [Fact]
    public void A_form_made_from_a_page_takes_no_more_content_than_the_decoded_length_limit()
    {
        using PdfDocument source = Open();
        using PdfDocument target = PdfDocument.Create();

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfFormXObject form = target.CreateFormXObject(source.Pages[0], new PdfPageFormOptions());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // The content, cut at the limit, and the line feed that ends it.
        Assert.InRange(target.DecodeStream(form.Stream).Length, Limit, Limit + 16);
        Assert.InRange(allocated, 0, AllocationBound);
        AssertTruncationReported(source);
    }

    [Fact]
    public void Embedding_fonts_scans_no_more_content_than_the_decoded_length_limit()
    {
        using PdfDocument document = Open();

        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = document.EmbedFonts();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, AllocationBound);
        AssertTruncationReported(document);
    }

    [Fact]
    public void The_tagged_content_walk_reads_no_more_content_than_the_decoded_length_limit()
    {
        // The PDF/UA and PDF/A level A checks share the walk. It read each part on its own, 2,000 times over, without a diagnostic.
        using PdfDocument document = Open();

        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = document.ValidatePdfUA(PdfUAConformance.PdfUA1);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, AllocationBound);
        AssertTruncationReported(document);
    }

    [Fact]
    public void Converting_to_PDF_A_reads_a_stream_named_many_times_once()
    {
        // The conversion and the check behind it scan each content stream once however often the array names it, so they need no
        // join and report no truncation.
        using PdfDocument document = Open();

        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = document.ConvertToPdfA(PdfAConformance.PdfA2b);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, AllocationBound);
    }

    [Fact]
    public void Reshaping_a_page_and_drawing_on_it_pass_the_parts_on_without_decoding_them()
    {
        using PdfDocument document = Open();
        PdfPage page = document.Pages[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        page.ScaleContent(0.5);
        using (PdfCanvas canvas = page.CreateCanvas())
        {
            canvas.Rectangle(0, 0, 10, 10);
            canvas.Fill();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // The 2,000 references, "q cm" and "Q" around them, then "q" and "Q" and the new drawing around those.
        var contents = Assert.IsType<CosArray>(document.Resolve(page.Dictionary[new CosName("Contents")]));
        Assert.Equal(Parts + 4, contents.Count);
        Assert.InRange(allocated, 0, AllocationBound);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentStreamInvalid");
    }

    [Fact]
    public void The_truncation_is_the_problem_a_run_reports_when_the_array_also_has_an_element_that_is_not_a_stream()
    {
        // A run reports one ContentStreamInvalid problem: content left out at the limit matters more than an element skipped.
        string parts = string.Join(' ', Enumerable.Repeat("4 0 R", 1000));
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Contents [7 {parts}] >>",
            "<< /Length 3 >>\nstream\nq Q\nendstream");
        using PdfDocument document = PdfDocument.Open(file, new PdfOptions().WithMaxDecodedLength(400));
        var processor = new RecordingProcessor();

        document.Pages[0].ProcessContent(processor);

        Assert.Equal(100, processor.Lines.Count(static line => line == "Op q"));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentStreamInvalid" && diagnostic.Message.Contains("limit of 400 bytes", StringComparison.Ordinal));
    }

    private const int Parts = 2000;

    /// <summary>
    /// One page whose <c>Contents</c> array names one 50,000-byte stream 2,000 times: 100 MB joined without a limit, 100,000 bytes
    /// with the limit the document is opened with. The stream shows text in a font that is not embedded.
    /// </summary>
    private static PdfDocument Open()
    {
        string content = "BT /F1 12 Tf (A) Tj ET".PadRight(49_999);
        string parts = string.Join(' ', Enumerable.Repeat("4 0 R", Parts));
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents [{parts}] >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /TrueType /BaseFont /Arial /FirstChar 65 /LastChar 65 /Widths [667] /Encoding /WinAnsiEncoding >>");
        return PdfDocument.Open(file, new PdfOptions().WithMaxDecodedLength(Limit));
    }

    private static void AssertTruncationReported(PdfDocument document) =>
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentStreamInvalid" && diagnostic.Message.Contains("limit of 100000 bytes", StringComparison.Ordinal));
}
