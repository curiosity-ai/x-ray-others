using XRay.Pdf.Tests.Content;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>
/// Extraction allocates nothing per glyph beyond its output (CLAUDE.md, "Code conventions"): an extractor reused for a page
/// allocates nothing once its buffers have grown. <c>TextExtractionBenchmarks</c> in <c>bench/XRay.Pdf.Benchmarks</c> is the
/// measuring half.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class TextExtractionAllocationTests
{
    private const int WarmUp = 50;

    [Fact]
    public void Extracting_ten_thousand_glyphs_again_into_a_reused_extractor_allocates_nothing()
    {
        string lines = System.Text.Encoding.ASCII.GetString(ContentSamples.TextHeavy(10_000));
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, $"{lines} /Artifact BMC {lines} EMC", ContentPdf.Helvetica));
        var extractor = new TextExtractor(new TextExtractionOptions().WithArtifacts());

        long allocated = Measure(document.Pages[0], extractor);

        Assert.True(extractor.Glyphs.Length >= 20_000, $"Only {extractor.Glyphs.Length} glyphs.");
        Assert.Equal(0, allocated);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Assembling_words_lines_and_plain_text_again_in_a_reused_extractor_allocates_nothing()
    {
        string lines = System.Text.Encoding.ASCII.GetString(ContentSamples.TextHeavy(10_000));
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, lines, ContentPdf.Helvetica));
        var extractor = new TextExtractor();
        int assembled = 0;

        long allocated = Allocations.Measure(
            () =>
            {
                extractor.Clear();
                document.Pages[0].ProcessContent(extractor);
                assembled = extractor.Words.Length + extractor.Lines.Length + extractor.PlainText.Length;
            },
            WarmUp);

        Assert.True(extractor.Words.Length >= 1_000 && extractor.Lines.Length > 1, $"Only {extractor.Words.Length} words, {extractor.Lines.Length} lines.");
        Assert.True(assembled > extractor.PlainText.Length);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void An_ActualText_replacement_allocates_its_string_once_per_sequence_whatever_the_number_of_glyphs_it_covers()
    {
        string many = System.Text.Encoding.ASCII.GetString(ContentSamples.TextHeavy(10_000));
        const string few = "BT /F1 10 Tf (ab) Tj ET";
        using PdfDocument small = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, $"/Span << /ActualText (replacement) >> BDC {few} EMC", ContentPdf.Helvetica));
        using PdfDocument large = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, $"/Span << /ActualText (replacement) >> BDC {many} EMC", ContentPdf.Helvetica));
        var extractor = new TextExtractor();

        long forFew = Measure(small.Pages[0], extractor);
        long forMany = Measure(large.Pages[0], extractor);

        Assert.True(extractor.Glyphs.Length >= 10_000, $"Only {extractor.Glyphs.Length} glyphs.");
        Assert.Equal("replacement", extractor.Text.ToString());
        Assert.True(forFew > 0, "The replacement string is expected to be allocated.");
        Assert.Equal(forFew, forMany);
    }

    [Fact]
    public void Extracting_a_page_of_ten_thousand_glyphs_allocates_its_text_page_and_little_more()
    {
        string lines = System.Text.Encoding.ASCII.GetString(ContentSamples.TextHeavy(10_000));
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, lines, ContentPdf.Helvetica));
        PdfPage page = document.Pages[0];
        TextPage? extracted = null;

        long allocated = Allocations.Measure(() => extracted = page.ExtractText(), WarmUp);

        Assert.True(extracted!.Glyphs.Count >= 10_000, $"Only {extracted.Glyphs.Count} glyphs.");
        long output = TextPageSize.Extracted(extracted);
        Assert.InRange(allocated, output, output + PageOverhead);
    }

    [Fact]
    public void Extracting_a_page_and_reading_its_words_lines_and_plain_text_allocates_them_and_little_more()
    {
        string lines = System.Text.Encoding.ASCII.GetString(ContentSamples.TextHeavy(10_000));
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(ContentPdf.HelveticaResources, lines, ContentPdf.Helvetica));
        PdfPage page = document.Pages[0];
        TextPage? extracted = null;

        long allocated = Allocations.Measure(
            () =>
            {
                extracted = page.ExtractText();
                _ = extracted.Words.Count + extracted.Lines.Count + extracted.PlainText.Length;
            },
            WarmUp);

        Assert.True(extracted!.Words.Count >= 1_000 && extracted.Lines.Count > 1, $"Only {extracted.Words.Count} words, {extracted.Lines.Count} lines.");
        long output = TextPageSize.Assembled(extracted);
        Assert.InRange(allocated, output, output + PageOverhead);
    }

    /// <summary>
    /// The budget of <see cref="PdfPage.ExtractText()"/> beyond the arrays and strings it returns: the page object, the
    /// assembled words-and-lines record and the content run's own small objects, whatever the number of glyphs.
    /// </summary>
    private const long PageOverhead = 1024;

    private static long Measure(PdfPage page, TextExtractor extractor) => Allocations.Measure(
        () =>
        {
            extractor.Clear();
            page.ProcessContent(extractor);
        },
        WarmUp);
}
