using System.Text;
using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// The Markdown of every tagged file of <c>tests/Corpus/</c>, and of untagged real-world pages laid out by detection, snapshotted
///. ISO 32000-2 §14.8.4; ISO/TS 32005.
/// </summary>
public sealed class MarkdownSnapshotTests
{
    private static readonly MarkdownSaveOptions Options = new MarkdownSaveOptions().WithPageBreaks(true);

    public static TheoryData<string> TaggedFiles => [.. Corpus.WellFormedFileNames.Where(IsTagged).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(TaggedFiles))]
    public async Task A_tagged_corpus_file_writes_the_expected_markdown(string fileName)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Path(fileName), TestContext.Current.CancellationToken);

        string markdown = document.ExtractMarkdown(Options);

        await Verify(markdown).UseParameters(fileName);
    }

    private static bool IsTagged(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        return document.StructureTree is not null;
    }
}
