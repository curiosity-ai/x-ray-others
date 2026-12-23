using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// The HTML of every tagged file of <c>tests/Corpus/</c>, snapshotted and checked against the HTML content rules.
/// ISO 32000-2 §14.8.4; WHATWG HTML.
/// </summary>
public sealed class HtmlSnapshotTests
{
    private static readonly HtmlSaveOptions Options = new HtmlSaveOptions().WithStyles(false).WithPageAnchors(true);

    public static TheoryData<string> TaggedFiles => [.. Corpus.WellFormedFileNames.Where(IsTagged).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(TaggedFiles))]
    public async Task A_tagged_corpus_file_writes_the_expected_html(string fileName)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Path(fileName), TestContext.Current.CancellationToken);

        string html = document.ExtractHtml(Options);

        Assert.Empty(HtmlConformance.Check(html));
        await Verify(html, "html").UseParameters(fileName);
    }

    private static bool IsTagged(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        return document.StructureTree is not null;
    }
}
